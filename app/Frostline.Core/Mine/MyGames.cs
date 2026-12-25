using System.Text.Json;
using System.Text.Json.Serialization;
using Frostline.Configuration;
using Frostline.Stats;

namespace Frostline.Mine;

[JsonConverter(typeof(JsonStringEnumConverter<Outcome>))]
public enum Outcome
{
    [JsonStringEnumMemberName("win")] Win,
    [JsonStringEnumMemberName("loss")] Loss,
    /// <summary>不到 5 分鐘就結束，不算輸贏。</summary>
    [JsonStringEnumMemberName("remake")] Remake,
}

/// <summary>自己打過的一場。只有自己的東西：沒有帳號，也沒有同場任何人的名字。</summary>
/// <param name="Id">對局編號。斷線重連、霜線中途重開、去對戰紀錄裡找，都靠它認同一場</param>
/// <param name="At">開打的時間，Unix 毫秒</param>
public sealed record MyGame(long Id, long At, int Champion)
{
    /// <summary>打了幾秒。沒看到打完、對戰紀錄也還沒補上是 null。</summary>
    public int? Length { get; init; }
    /// <summary>沒聽到輸贏、對戰紀錄也還沒補上是 null。</summary>
    public Outcome? Result { get; init; }
    /// <summary>流派代號，和出裝建議同一套。買不到三件成品、分不出來是 null。</summary>
    public string? Style { get; init; }
    /// <summary>照選的順序。對戰紀錄補上之前，只有看畫面認出來的那幾張。</summary>
    public IReadOnlyList<int> Augments { get; init; } = [];
    /// <summary>最後身上的裝備，照買到的順序。</summary>
    public IReadOnlyList<int> Items { get; init; } = [];
    /// <summary>每次看到的新裝備是一批，照時間排；認流派用，不給畫面。</summary>
    public IReadOnlyList<IReadOnlyList<int>> Bought { get; init; } = [];
    /// <summary>擊殺、傷害這些數字。只有對戰紀錄裡有，還沒補上是 null；有了，這一筆就是準的，不會再變。</summary>
    public Score? Score { get; init; }
}

/// <summary>一場的兩隊。</summary>
/// <param name="Me">自己是第幾位</param>
public sealed record Table(int Me, IReadOnlyList<Fighter> Fighters);

/// <summary>
/// 自己的戰績小本子。對局當下先記看得到的（英雄、裝備、輸贏、浮窗認出來的海克斯），
/// 打完再照自己的對戰紀錄改成準的，見 <see cref="CatchUp"/>。
/// 不查別人的戰績，也不拿來影響推薦。看不到的就留空，不猜。
/// </summary>
/// <param name="style">拿認流派的方法，見 <see cref="IStatsSource.GetStyleOfAsync"/></param>
public sealed class MyGames : IAsyncDisposable
{
    /// <summary>刪掉的編號留這麼多個。對戰紀錄只給最近約 20 場，更早的不會再冒出來。</summary>
    const int KeepGone = 200;

    readonly string _file, _tables; // 兩隊的數字一場一個檔，點開才讀，平常不佔記憶體
    readonly Func<Task<StyleOf?>> _style;
    readonly Lock _gate = new();
    readonly Dictionary<long, MyGame> _games = [];
    readonly bool _unread;                             // 檔案在、卻讀不到：這次開啟不寫檔，免得把舊的蓋掉
    readonly Dictionary<long, MyGame> _removed = [];   // 這次開霜線刪掉的，關掉之前都能復原。檔案裡已經沒有了
    readonly HashSet<long> _gone = [];                 // 刪掉的編號。要一直記著，不然去讀對戰紀錄時又會補回來
    long _playing, _ended;                             // 正在打的、結算畫面上的那一場；沒有是 0
    IReadOnlyList<int> _before = [];                   // 接回同一場之前就選好的海克斯
    bool _dirty, _writing;
    Task _writer = Task.CompletedTask;

    public MyGames(string file, Func<Task<StyleOf?>> style)
    {
        (_file, _tables, _style) = (Path.GetFullPath(file), Path.ChangeExtension(Path.GetFullPath(file), null), style);
        try
        {
            var book = Load();
            foreach (var game in book.Games) _games[game.Id] = game;
            _gone.UnionWith(book.Gone ?? []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _unread = true;
            Log.Warn("戰績小本子打不開，這次開啟期間記的不會存", e);
        }
    }

    /// <summary>由新到舊，不含正在打的那一場。</summary>
    public IReadOnlyList<MyGame> All { get { lock (_gate) return [.. _games.Values.Where(g => g.Id != _playing).OrderByDescending(g => g.At)]; } }
    /// <summary>結算畫面上的那一場；不在結算畫面、或沒有記到是 null。</summary>
    public long? Ended { get { lock (_gate) return _games.ContainsKey(_ended) ? _ended : null; } }
    /// <summary>All 或 Ended 變了。在背景執行緒觸發。</summary>
    public event Action? Changed;

    /// <summary>客戶端的狀況有變化。可以一直呼叫，不會卡住。</summary>
    public void Follow(GameSnapshot now)
    {
        var (told, done) = (false, false);
        lock (_gate)
        {
            // 離開了，或已經是下一場：上一場就停在最後看到的樣子
            if (_playing != 0 && (now.Phase is not (GamePhase.Loading or GamePhase.Game) || now.GameId != 0 && now.GameId != _playing)) Close();
            if (now is { Phase: GamePhase.Game, Supported: true, GameId: > 0, MyChampionId: > 0, StartedAt: > 0 } && !_gone.Contains(now.GameId)) told |= Note(now);
            if (now.Over is { } over && _games.TryGetValue(now.GameId, out var game) && game.Score is null)
            {
                Outcome? result = over.Seconds < OwnMatch.Remade ? Outcome.Remake : over.Won switch { true => Outcome.Win, false => Outcome.Loss, null => null };
                if ((game.Length, game.Result) != (over.Seconds, result))
                {
                    _games[game.Id] = game with { Length = over.Seconds, Result = result };
                    Save();
                    told = true;
                }
                if (_playing == game.Id) Close();
            }
            var ended = now.Phase == GamePhase.Ended ? now.GameId : 0;
            told |= ended != _ended;
            _ended = ended;
        }
        if (told) Changed?.Invoke();
        if (done) _ = FillStylesAsync();

        void Close()
        {
            (_playing, told, done) = (0, true, true);
            Save();   // 最後賣掉、換掉的裝備平常不急著寫
        }
    }

    /// <summary>浮窗認出來選了哪幾張。</summary>
    public void Follow(LiveState live)
    {
        lock (_gate)
        {
            if (live.Phase != GamePhase.Game || !_games.TryGetValue(_playing, out var game)) return;
            IReadOnlyList<int> picked = [.. _before, .. live.Picked];
            if (picked.SequenceEqual(game.Augments)) return;
            _games[game.Id] = game with { Augments = picked };
            Save();
        }
    }

    /// <returns>清單上的一場是不是又打起來了（霜線或客戶端中途重開）</returns>
    bool Note(GameSnapshot now)
    {
        var known = _games.TryGetValue(now.GameId, out var game);
        game ??= new(now.GameId, now.StartedAt, now.MyChampionId);
        var again = now.Over is null && _playing != now.GameId;
        if (again) (_playing, _before) = (now.GameId, game.Augments);

        List<int> order = [.. game.Bought.SelectMany(b => b)], fresh = [.. now.Worn.Except(order)];
        order.AddRange(fresh);
        var next = game with { Champion = now.MyChampionId, Bought = fresh.Count > 0 ? [.. game.Bought, fresh] : game.Bought };
        // 賣光的那一下不算，留著最後一次有東西的樣子
        if (now.Worn.Count > 0) next = next with { Items = [.. now.Worn.OrderBy(order.IndexOf)] };
        _games[game.Id] = next;
        if (!known || fresh.Count > 0 || next.Champion != game.Champion) Save();
        return again && known;
    }

    // ───────────── 照對戰紀錄改成準的 ─────────────

    public bool Knows(long id) { lock (_gate) return _games.ContainsKey(id); }

    /// <summary>這幾場裡，還沒有兩隊數字的。正在打的、刪掉的不算。</summary>
    public IReadOnlyList<long> Lacking(IEnumerable<long> ids) { lock (_gate) return [.. ids.Distinct().Where(id => Wants(id, true))]; }

    /// <summary>在 _gate 裡呼叫。寫好的對戰紀錄不會再變，讀過的就不用再讀。</summary>
    bool Wants(long id, bool full) =>
        id != _playing && !_gone.Contains(id) && (!_games.TryGetValue(id, out var game) || game.Score is null || full && game.Score.TeamDamage is null);

    /// <summary>
    /// 照自己的對戰紀錄改成準的：輸贏、長度、海克斯、裝備都以它為準，加上擊殺和傷害；沒記到的場次補上一筆。
    /// </summary>
    public void Learn(IEnumerable<OwnMatch> matches)
    {
        var told = false;
        foreach (var match in matches)
        {
            lock (_gate) if (!Wants(match.Id, match.Full)) continue;
            // 兩隊的數字要真的存好了，才算這一場讀過了
            var kept = match.Full && Try(() => Put(TableFile(match.Id), new Table(match.Me, match.Fighters)), "這一場兩隊的數字");
            lock (_gate)
            {
                if (!Wants(match.Id, kept)) continue; // 存檔的時候剛好被刪掉
                var mine = match.Fighters[match.Me];
                var was = _games.GetValueOrDefault(match.Id) ?? new(match.Id, match.At, mine.Champion);
                List<int> order = [.. was.Bought.SelectMany(b => b)];
                if (was is { Score: null, Bought.Count: > 0 })
                    Log.Info($"補上對戰紀錄：海克斯看畫面認出 {was.Augments.Count(mine.Augments.Contains)} 張，實際選了 {mine.Augments.Count} 張{(was.Result is null ? "；輸贏原本不知道" : "")}");
                _games[match.Id] = was with
                {
                    Champion = mine.Champion, Length = match.Seconds, Result = match.Result,
                    Augments = mine.Augments.Count > 0 ? mine.Augments : was.Augments,
                    // 照買到的順序；沒看到它是什麼時候買的排後面
                    Items = [.. mine.Items.OrderBy(id => order.IndexOf(id) is var at and >= 0 ? at : int.MaxValue)],
                    Score = kept ? match.Score : match.Score with { TeamKills = null, TeamDamage = null, Best = [] },
                };
                Save();
                told = true;
            }
        }
        if (told) Changed?.Invoke();
    }

    /// <summary>那一場的兩隊。還沒讀到、已經刪掉的是 null。</summary>
    public Table? TableOf(long id)
    {
        lock (_gate) if (_games.GetValueOrDefault(id)?.Score?.TeamDamage is null) return null;
        try
        {
            byte[] bytes = [];
            Swap.Patiently(() => bytes = File.ReadAllBytes(TableFile(id)));
            return JsonSerializer.Deserialize<Table>(bytes, Json.Options) is { Fighters: { Count: > 0 } people } table && table.Me < people.Count ? table : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn("這一場兩隊的數字讀不出來", e);
            return null;
        }
    }

    string TableFile(long id) => Path.Combine(_tables, $"{id}.json");

    /// <summary>還不知道是哪一派的都再看一次。打完那時候可能還沒有裝備資料，之後打開戰績再補。</summary>
    public async Task FillStylesAsync()
    {
        try
        {
            lock (_gate) if (!Blank().Any()) return;
            if (await _style() is not { } style) return;
            var filled = false;
            lock (_gate)
            {
                foreach (var game in Blank().ToList())
                    if (style(game.Bought) is { } key) { _games[game.Id] = game with { Style = key }; filled = true; }
                if (filled) Save();
            }
            if (filled) Changed?.Invoke();
        }
        catch (Exception e) { Log.Warn("看這幾場是哪一派時出錯", e); }

        IEnumerable<MyGame> Blank() => _games.Values.Where(g => g is { Style: null, Bought.Count: > 0 } && g.Id != _playing);
    }

    /// <summary>刪掉這幾場，之後讀對戰紀錄也不會再補回來。正在打的那一場不能刪。</summary>
    public void Remove(IEnumerable<long> ids) => Move(ids, _games, _removed, id => _gone.Add(id));
    /// <summary>復原剛才刪掉的。</summary>
    public void Restore(IEnumerable<long> ids) => Move(ids, _removed, _games, id => _gone.Remove(id));

    void Move(IEnumerable<long> ids, Dictionary<long, MyGame> from, Dictionary<long, MyGame> to, Action<long> note)
    {
        var moved = false;
        lock (_gate)
        {
            foreach (var id in ids)
                if (id != _playing && from.Remove(id, out var game)) { to[id] = game; note(id); moved = true; }
            if (moved) Save();
        }
        if (moved) Changed?.Invoke();
    }

    // ───────────── 存檔 ─────────────

    sealed record Book(IReadOnlyList<MyGame> Games, IReadOnlyList<long>? Gone = null);

    Book Load()
    {
        if (!File.Exists(_file)) return new([]);
        byte[] bytes = [];
        Swap.Patiently(() => bytes = File.ReadAllBytes(_file));
        try
        {
            if (JsonSerializer.Deserialize<Book>(bytes, Json.Options) is { Games: { } games } book)
                return book with { Games = [.. games.Where(g => g is { Id: > 0, Champion: > 0, Augments: not null, Items: not null, Bought: not null, Score: null or { Best: not null } } && g.Bought.All(b => b is not null))] };
        }
        catch (JsonException) { }
        var broken = Path.ChangeExtension(_file, $".壞掉-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        Swap.File(_file, broken);
        Log.Warn($"戰績小本子讀不懂，從空的開始記；原檔留在 {Path.GetFileName(broken)}");
        return new([]);
    }

    /// <summary>在 _gate 裡呼叫。寫檔在背景做，寫的時候又有變化就再寫一次最新的。</summary>
    void Save()
    {
        if (_unread) return;
        _dirty = true;
        if (_writing) return;
        _writing = true;
        _writer = Task.Run(Write);
    }

    void Write()
    {
        while (true)
        {
            Book book;
            lock (_gate)
            {
                if (!_dirty) { _writing = false; return; }
                _dirty = false;
                book = new([.. _games.Values.OrderBy(g => g.At)], [.. _gone.OrderDescending().Take(KeepGone)]);
            }
            if (Try(() => Put(_file, book), "戰績小本子")) continue;
            lock (_gate) (_dirty, _writing) = (true, false); // 下次有變化或結束時再試
            return;
        }
    }

    static void Put<T>(string file, T content)
    {
        var temp = file + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, content, Json.Options);
            stream.Flush(true); // 先確定寫進磁碟再取代，突然斷電才不會留下空檔
        }
        Swap.File(temp, file);
    }

    static bool Try(Action write, string what)
    {
        try { write(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn(what + "存不進檔案，之後再試", e); return false; }
    }

    /// <summary>等最後一次寫完，再把刪掉的那幾場的數字也真的刪掉。</summary>
    public async ValueTask DisposeAsync()
    {
        Task last;
        long[] gone;
        lock (_gate)
        {
            if (_playing != 0 || _dirty) Save();
            last = _writer;
            gone = _unread ? [] : [.. _gone];
        }
        await last;
        foreach (var id in gone) Try(() => File.Delete(TableFile(id)), "刪掉的那一場");
    }
}
