using System.Security.Cryptography;
using System.Text;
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

/// <summary>自己打過的一場。只有自己的東西：沒有帳號編號，也沒有同場任何人的名字。</summary>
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
    /// <summary>哪個帳號打的，見 <see cref="CodeOf"/>。分帳號以前記的、還沒認出來的是 null。</summary>
    public string? By { get; init; }
    /// <summary>還沒認出來的這一場，確定不是這幾個帳號打的。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? Not { get; init; }

    /// <summary>帳號的代碼：只看得出是不是同一個帳號，還原不回帳號編號。</summary>
    public static string CodeOf(string puuid) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("frostline " + puuid)))[..16];
}

/// <summary>一場的兩隊。</summary>
/// <param name="Me">自己是第幾位</param>
public sealed record Table(int Me, IReadOnlyList<Fighter> Fighters);

/// <summary>
/// 自己的戰績小本子。對局當下先記看得到的（英雄、裝備、輸贏、浮窗認出來的海克斯），
/// 打完再照自己的對戰紀錄改成準的，見 <see cref="CatchUp"/>。
/// 不查別人的戰績，也不拿來影響推薦。看不到的就留空，不猜。
/// 每個帳號分開：看得到、刪得掉的都只有現在這個帳號的；客戶端沒開時是最後登入的那一個。
/// </summary>
/// <param name="style">拿認流派的方法，見 <see cref="IStatsSource.GetStyleOfAsync"/></param>
public sealed class MyGames : IAsyncDisposable
{
    /// <summary>刪掉的編號留這麼多個。對戰紀錄只給最近約 20 場，更早的不會再冒出來。</summary>
    const int KeepGone = 200;

    readonly string _file, _tables; // 兩隊的數字一場一個檔，點開才讀，平常不佔記憶體
    readonly Func<Task<StyleOf?>> _style;
    readonly Lock _gate = new();
    readonly Dictionary<(string? By, long Id), MyGame> _games = []; // 兩個帳號可能打過同一場，各記各的
    readonly bool _unread;                             // 檔案在、卻讀不到：這次開啟不寫檔，免得把舊的蓋掉
    readonly Dictionary<(string? By, long Id), MyGame> _removed = [];   // 這次開霜線刪掉的，關掉之前都能復原。檔案裡已經沒有了
    readonly HashSet<long> _gone = [];                 // 刪掉的編號。要一直記著，不然去讀對戰紀錄時又會補回來
    string? _puuid, _me;                               // 現在的帳號、它的代碼。一次都沒登入過是 null，這時看到的是還沒分帳號的
    readonly HashSet<long> _unknown = [];              // 問過客戶端，還是不知道是不是這個帳號打的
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
            foreach (var game in book.Games) _games[(game.By, game.Id)] = game;
            _me = book.Me;
            _gone.UnionWith(book.Gone ?? []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _unread = true;
            Log.Warn("戰績小本子打不開，這次開啟期間記的不會存", e);
        }
    }

    /// <summary>由新到舊，不含正在打的那一場。</summary>
    public IReadOnlyList<MyGame> All { get { lock (_gate) return [.. _games.Values.Where(g => g.By == _me && g.Id != _playing).OrderByDescending(g => g.At)]; } }
    /// <summary>問過客戶端，還是不知道是不是這個帳號打的，要問使用者。由新到舊。</summary>
    public IReadOnlyList<MyGame> Unsure { get { lock (_gate) return [.. Loose().Where(g => _unknown.Contains(g.Id)).OrderByDescending(g => g.At)]; } }
    /// <summary>還沒問過客戶端是誰打的。</summary>
    public IReadOnlyList<long> Unasked { get { lock (_gate) return [.. Loose().Where(g => !_unknown.Contains(g.Id)).OrderByDescending(g => g.At).Select(g => g.Id)]; } }
    /// <summary>結算畫面上的那一場；不在結算畫面、或沒有記到是 null。</summary>
    public long? Ended { get { lock (_gate) return _games.ContainsKey((_me, _ended)) ? _ended : null; } }
    /// <summary>All 或 Ended 變了。在背景執行緒觸發。</summary>
    public event Action? Changed;

    /// <summary>在 _gate 裡呼叫。不知道是誰打的，而且可能是現在這個帳號。</summary>
    IEnumerable<MyGame> Loose() => _me is null ? [] : _games.Values.Where(g => g.By is null && g.Id != _playing && MayBe(g, _me) && !_games.ContainsKey((_me, g.Id)));
    static bool MayBe(MyGame loose, string? by) => by is null || loose.Not?.Contains(by) != true;
    /// <summary>在 _gate 裡呼叫。這個帳號的那一場；沒有的話，還不知道是誰打的那一場。</summary>
    MyGame? Find(string? by, long id) => _games.GetValueOrDefault((by, id)) ?? (_games.GetValueOrDefault((null, id)) is { } loose && MayBe(loose, by) ? loose : null);
    /// <summary>在 _gate 裡呼叫。換掉那一筆；帳號可能剛剛才知道。</summary>
    void Set(MyGame? was, MyGame game)
    {
        if (was is not null && was.By != game.By) _games.Remove((was.By, was.Id));
        _games[(game.By, game.Id)] = game;
    }

    /// <summary>客戶端的狀況有變化。可以一直呼叫，不會卡住。</summary>
    public void Follow(GameSnapshot now)
    {
        var (told, done) = (false, false);
        lock (_gate)
        {
            if (now.MyPuuid is { } puuid && puuid != _puuid)
            {
                _puuid = puuid;
                if (MyGame.CodeOf(puuid) is var code && code != _me)
                {
                    _me = code;
                    _unknown.Clear();
                    if (_games.Count > 0) Save();
                    told = true;
                }
            }
            // 離開了，或已經是下一場：上一場就停在最後看到的樣子
            if (_playing != 0 && (now.Phase is not (GamePhase.Loading or GamePhase.Game) || now.GameId != 0 && now.GameId != _playing)) Close();
            if (now is { Phase: GamePhase.Game, Supported: true, GameId: > 0, MyChampionId: > 0, StartedAt: > 0 } && !_gone.Contains(now.GameId)) told |= Note(now);
            if (now.Over is { } over && Find(_me, now.GameId) is { Score: null } game)
            {
                Outcome? result = over.Seconds < OwnMatch.Remade ? Outcome.Remake : over.Won switch { true => Outcome.Win, false => Outcome.Loss, null => null };
                if ((game.Length, game.Result) != (over.Seconds, result))
                {
                    Set(game, game with { Length = over.Seconds, Result = result });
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
            if (live.Phase != GamePhase.Game || Find(_me, _playing) is not { } game) return;
            IReadOnlyList<int> picked = [.. _before, .. live.Picked];
            if (picked.SequenceEqual(game.Augments)) return;
            Set(game, game with { Augments = picked });
            Save();
        }
    }

    /// <returns>清單上的一場是不是又打起來了（霜線或客戶端中途重開）</returns>
    bool Note(GameSnapshot now)
    {
        var was = Find(_me, now.GameId);
        var (known, game) = (was is not null, was ?? new(now.GameId, now.StartedAt, now.MyChampionId));
        var again = now.Over is null && _playing != now.GameId;
        if (again) (_playing, _before) = (now.GameId, game.Augments);

        List<int> order = [.. game.Bought.SelectMany(b => b)], fresh = [.. now.Worn.Except(order)];
        order.AddRange(fresh);
        // 霜線在對局中才開的，要過一下才問得到是哪個帳號，先不寫
        var next = game with { By = now.MyPuuid is null ? game.By : _me, Champion = now.MyChampionId, Bought = fresh.Count > 0 ? [.. game.Bought, fresh] : game.Bought };
        // 賣光的那一下不算，留著最後一次有東西的樣子
        if (now.Worn.Count > 0) next = next with { Items = [.. now.Worn.OrderBy(order.IndexOf)] };
        Set(was, next);
        if (!known || fresh.Count > 0 || next.Champion != game.Champion || next.By != game.By) Save();
        return again && known;
    }

    // ───────────── 照對戰紀錄改成準的 ─────────────

    public bool Knows(long id) { lock (_gate) return Find(_me, id) is not null; }

    /// <summary>這幾場裡，這個帳號還沒有兩隊數字的、還不知道是誰打的。正在打的、刪掉的不算。</summary>
    public IReadOnlyList<long> Lacking(IEnumerable<long> ids) { lock (_gate) return [.. ids.Distinct().Where(id => Wants(_me, id, true))]; }

    /// <summary>在 _gate 裡呼叫。寫好的對戰紀錄不會再變，讀過的就不用再讀。</summary>
    bool Wants(string? by, long id, bool full) =>
        id != _playing && !_gone.Contains(id) && (!_games.TryGetValue((by, id), out var game) || game.Score is null || full && game.Score.TeamDamage is null);

    /// <summary>
    /// 照自己的對戰紀錄改成準的：輸贏、長度、海克斯、裝備都以它為準，加上擊殺和傷害；沒記到的場次補上一筆。
    /// </summary>
    public void Learn(IEnumerable<OwnMatch> matches)
    {
        var told = false;
        foreach (var match in matches)
        {
            lock (_gate) if (!Wants(match.By, match.Id, match.Full)) continue;
            // 兩隊的數字要真的存好了，才算這一場讀過了
            var kept = match.Full && Try(() => Put(TableFile(match.Id), new Table(match.Me, match.Fighters)), "這一場兩隊的數字");
            lock (_gate)
            {
                if (!Wants(match.By, match.Id, kept)) continue; // 存檔的時候剛好被刪掉
                var mine = match.Fighters[match.Me];
                var found = Find(match.By, match.Id);
                if (found is { By: null, Score: not null } && match.By is not null && found.Champion != mine.Champion)
                {
                    Set(found, found with { Not = [.. found.Not ?? [], match.By] }); // 同一場，是另一個帳號那時候記的
                    found = null;
                }
                var was = (found ?? new(match.Id, match.At, mine.Champion)) with { By = match.By, Not = null };
                if (found is { By: null, Score: { } full } && (full.TeamDamage is not null || !kept))
                {
                    Set(found, was); // 早就讀過了，只差是誰打的
                    Save();
                    told = true;
                    continue;
                }
                List<int> order = [.. was.Bought.SelectMany(b => b)];
                if (was is { Score: null, Bought.Count: > 0 })
                    Log.Info($"補上對戰紀錄：海克斯看畫面認出 {was.Augments.Count(mine.Augments.Contains)} 張，實際選了 {mine.Augments.Count} 張{(was.Result is null ? "；輸贏原本不知道" : "")}");
                Set(found, was with
                {
                    Champion = mine.Champion, Length = match.Seconds, Result = match.Result,
                    Augments = mine.Augments.Count > 0 ? mine.Augments : was.Augments,
                    // 照買到的順序；沒看到它是什麼時候買的排後面
                    Items = [.. mine.Items.OrderBy(id => order.IndexOf(id) is var at and >= 0 ? at : int.MaxValue)],
                    Score = kept ? match.Score : match.Score with { TeamKills = null, TeamDamage = null, Best = [] },
                });
                Save();
                told = true;
            }
        }
        if (told) Changed?.Invoke();
    }

    /// <summary>那一場的兩隊。還沒讀到、已經刪掉的是 null。</summary>
    public Table? TableOf(long id)
    {
        MyGame? game;
        lock (_gate) game = _games.GetValueOrDefault((_me, id));
        if (game?.Score is not { TeamDamage: not null } score) return null;
        try
        {
            byte[] bytes = [];
            Swap.Patiently(() => bytes = File.ReadAllBytes(TableFile(id)));
            return JsonSerializer.Deserialize<Table>(bytes, Json.Options) is { Fighters: { Count: > 0 } people } table && table.Me < people.Count
                // 兩個帳號打過同一場時共用一個檔，自己是第幾位照自己的成績找
                ? people.ToList().FindIndex(f => (f.Champion, f.Damage, f.Taken) == (game.Champion, score.Damage, score.Taken)) is var at and >= 0 ? table with { Me = at } : table
                : null;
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
                    if (style(game.Bought) is { } key) { Set(game, game with { Style = key }); filled = true; }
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

    void Move(IEnumerable<long> ids, Dictionary<(string? By, long Id), MyGame> from, Dictionary<(string? By, long Id), MyGame> to, Action<long> note)
    {
        var moved = false;
        lock (_gate)
        {
            foreach (var id in ids)
                if (id != _playing && from.Remove((_me, id), out var game)) { to[(_me, id)] = game; note(id); moved = true; }
            if (moved) Save();
        }
        if (moved) Changed?.Invoke();
    }

    // ───────────── 分帳號以前記的，是誰打的 ─────────────

    /// <summary>問過客戶端：這幾場裡沒有現在這個帳號。留給下一個登入的帳號認。</summary>
    public void Deny(IEnumerable<long> ids) => Settle(ids, false);
    /// <summary>客戶端也不知道這幾場，只好問使用者。</summary>
    public void GiveUp(IEnumerable<long> ids)
    {
        bool more;
        lock (_gate) { var before = _unknown.Count; _unknown.UnionWith(ids); more = _unknown.Count > before; }
        if (more) Changed?.Invoke();
    }

    /// <param name="mine">是現在這個帳號打的；不是；null 是收回剛才的回答，變回不知道</param>
    public void Settle(IEnumerable<long> ids, bool? mine)
    {
        var told = false;
        lock (_gate)
        {
            if (_me is not { } me) return;
            foreach (var id in ids)
            {
                var game = _games.GetValueOrDefault((null, id));
                if (mine is null) game = _games.GetValueOrDefault((me, id)) ?? game;
                if (game is null || id == _playing || mine is not null && (!MayBe(game, me) || _games.ContainsKey((me, id)))) continue;
                List<string> not = [.. (game.Not ?? []).Where(by => by != me)];
                Set(game, mine == true ? game with { By = me, Not = null } : game with { By = null, Not = mine == false ? [.. not, me] : not.Count > 0 ? not : null });
                if (mine is null) _unknown.Add(id);
                told = true;
            }
            if (told) Save();
        }
        if (told) Changed?.Invoke();
    }

    // ───────────── 存檔 ─────────────

    /// <param name="Me">最後登入的帳號的代碼</param>
    sealed record Book(IReadOnlyList<MyGame> Games, IReadOnlyList<long>? Gone = null, string? Me = null);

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
                book = new([.. _games.Values.OrderBy(g => g.At)], [.. _gone.OrderDescending().Take(KeepGone)], _me);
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
            gone = _unread ? [] : [.. _gone.Except(_games.Keys.Select(k => k.Id))]; // 另一個帳號還留著的不刪
        }
        await last;
        foreach (var id in gone) Try(() => File.Delete(TableFile(id)), "刪掉的那一場");
    }
}
