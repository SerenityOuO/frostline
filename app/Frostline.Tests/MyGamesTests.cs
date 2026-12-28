using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.App;
using Frostline.Client;
using Frostline.Mine;
using Frostline.Mock;
using Frostline.Stats;
using Rig = Frostline.Tests.ClientTests.Rig;

namespace Frostline.Tests;

/// <summary>自己的戰績小本子。對局全部由模擬的客戶端演，不碰真的客戶端，也不連網。</summary>
public static partial class MyGamesTests
{
    const long Id = 9900000500;
    const int Yasuo = 157;

    // ───────────── 測試用的零件 ─────────────

    static readonly Lazy<Dictionary<int, ItemInfo>> Shop = new(() =>
        JsonDocument.Parse(Fixtures.Bytes("aramkit/res-items.json")).RootElement.EnumerateObject().ToDictionary(x => int.Parse(x.Name), x => ItemInfo.Read(x.Value)));

    static string NewFile() => Path.Combine(Paths.Data, "mine", Guid.NewGuid().ToString("N")[..8], "my-games.json");
    static MyGames Open(string file) => new(file, () => Task.FromResult<StyleOf?>(bought => CoreStyle.Of(bought, Shop.Value)));

    /// <summary>一個模擬的客戶端，加上接在後面的小本子。客戶端和局內介面平常是同一台，分成兩台才能只關掉其中一台。</summary>
    sealed class Desk : IAsyncDisposable
    {
        public readonly string File;
        public readonly MockServer Mock, Arena;
        public readonly GameClient Client;
        public readonly MyGames Games;
        /// <summary>打完去讀對戰紀錄的那一個。不測它的時候不接，才看得出小本子自己記到什麼。</summary>
        public readonly CatchUp? Up;
        public int Told;
        readonly bool _own;

        public Desk(MockServer mock, MockServer? arena = null, string? file = null, double justNow = 20, double[]? waits = null)
        {
            (Mock, Arena, File, _own) = (mock, arena ?? mock, file ?? NewFile(), file is null);
            Client = new(new ClientTests.FakeSettings(new()), mock.Options with { InGameBase = Arena.Base }) { JustNow = TimeSpan.FromSeconds(justNow) };
            Games = Open(File);
            Client.Changed += Games.Follow;
            if (waits is not null) Client.Changed += (Up = new(Client.Own, Games) { Waits = waits, Gap = TimeSpan.FromMilliseconds(20) }).Follow;
            Games.Changed += () => Interlocked.Increment(ref Told);
        }

        /// <summary>從選角一路走到開打。</summary>
        public static async Task<Desk> PlayingAsync(double time = 30, Action<MockServer>? prepare = null, double justNow = 20, double[]? waits = null)
        {
            var mock = new MockServer();
            prepare?.Invoke(mock);
            await mock.SetPhaseAsync("ChampSelect");
            var desk = new Desk(mock, justNow: justNow, waits: waits);
            desk.Client.Start();
            await desk.Until(s => s.Phase == GamePhase.Select, "選角");
            desk.Mock.Game = (3, false, time);   // 先放好，一進場就問得到，不用多等
            await desk.Mock.SetPhaseAsync("InProgress");
            await desk.Until(s => s is { Phase: GamePhase.Game, GameId: > 0, MyChampionId: > 0 }, "開打");
            await ClientTests.Wait(() => !desk.Client.Current.Supported || desk.Games.Knows(desk.Client.Current.GameId), "小本子也記下這一場");   // 小本子晚一點才聽到，這之前選的牌會被丟掉
            return desk;
        }

        /// <summary>同一個客戶端，把霜線關掉再開。</summary>
        public async Task<Desk> ReopenAsync(double[]? waits = null)
        {
            await CloseAsync();
            var desk = new Desk(Mock, Arena, File, waits: waits);
            desk.Client.Start();
            return desk;
        }

        public Task Until(Func<GameSnapshot, bool> ok, string what) => ClientTests.Wait(() => ok(Client.Current), what);
        public void Pick(params int[] picked) => Games.Follow(new LiveState { Phase = GamePhase.Game, Picked = picked });

        /// <summary>換上這幾件，等小本子看到。</summary>
        public async Task WearAsync(params int[] worn)
        {
            Arena.Worn = worn;
            await Until(s => s.Worn.Order().SequenceEqual(worn.Order()), "換好裝備");
        }

        /// <summary>主堡倒了，再回到結算畫面。</summary>
        public async Task EndAsync(string? result, double time)
        {
            var since = DateTime.UtcNow;
            (Arena.Game, Arena.Result) = ((18, false, time), result);
            if (result is not null) await Until(s => s.Over is not null, "聽到打完了");
            else await Until(_ => Arena.Requests.Any(r => r.Path.EndsWith("gamestats") && r.At > since), "看過最後的時間");
            await LeaveAsync();
        }

        public async Task LeaveAsync()
        {
            await Mock.SetPhaseAsync("EndOfGame");
            await ClientTests.Wait(() => Games.All.Count > 0 && Client.Current.Phase is not (GamePhase.Game or GamePhase.Loading), "離開對局");
            await Task.Delay(50);   // 通知排在後面送
        }

        public MyGame Of(long id) => Check.NotNull(Games.All.SingleOrDefault(g => g.Id == id), $"沒有 {id} 這一場");
        /// <summary>讀自己的對戰紀錄讀了幾次，照先後：清單是 list，單局是編號。</summary>
        public List<string> Read() => [.. Mock.Requests.Where(r => r.Path.StartsWith("/lol-match-history/")).Select(r => r.Path.EndsWith("/matches") ? "list" : r.Path[(r.Path.LastIndexOf('/') + 1)..])];
        public MyGame Only() => Games.All is [var one] ? one : throw new CheckFailed($"應該剛好一場，結果是 {Games.All.Count} 場");
        public int Asked(string path) => Arena.Requests.Count(r => r.Path.EndsWith(path));

        async Task CloseAsync()
        {
            if (Up is not null) await Up.DisposeAsync();
            await Client.DisposeAsync();
            await Games.DisposeAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await CloseAsync();
            if (_own) await Mock.DisposeAsync();
        }
    }

    static string List(IEnumerable<int> ids) => string.Join(',', ids);
    static MyGame[] Stored(string file)
    {
        var games = Open(file);
        return [.. games.All];
    }

    /// <summary>不經過客戶端，直接給小本子看的對局狀況。</summary>
    static GameSnapshot Playing(long id = Id, int champion = Yasuo) =>
        new() { Phase = GamePhase.Game, Supported = true, GameId = id, MyChampionId = champion, StartedAt = 1_798_000_000_000 + id };

    static MyGames With(string file, params long[] ids)
    {
        var games = Open(file);
        foreach (var id in ids)
        {
            games.Follow(Playing(id) with { Over = new(true, 900) });
            games.Follow(new GameSnapshot { Phase = GamePhase.Idle });
        }
        return games;
    }

    // ───────────── 是哪一派 ─────────────

    [Test("流派：來源自己標好的 382 組核心三件，照裝備看有 380 組一樣，照場數算超過 99.9%")]
    public static void StylesLikeTheSource()
    {
        var (all, same, games, right) = (0, 0, 0.0, 0.0);
        foreach (var row in JsonDocument.Parse(Fixtures.Bytes("aramkit/core-styles.json")).RootElement.EnumerateArray())
        {
            var (three, want, count) = (row.EnumerateArray().Take(3).Select(x => x.GetInt32()).ToArray(), row[3].GetString(), row[4].GetDouble());
            var hit = CoreStyle.Of(three.Select(id => new[] { id }), Shop.Value) == want;
            (all, games) = (all + 1, games + count);
            if (hit) (same, right) = (same + 1, right + count);
        }
        Check.Equal(382, all, "組數");
        Check.True(same >= 380, $"只有 {same} 組一樣");
        Check.True(right / games > .999, $"照場數只有 {right / games:P2}");
    }

    [Test("流派：看最早完成的三件，不算鞋子和零件；進化前後算同一件；分不出先後、有不認得的裝備時不猜")]
    public static void StyleFromPurchases()
    {
        static string? Of(params int[][] bought) => CoreStyle.Of(bought, Shop.Value);
        const int Infinity = 3031, Collector = 6676, Dominik = 3036, Boots = 3006, Sword = 1036, Heart = 3084, Sunfire = 3068, Thorn = 3075;

        Check.Equal("crit", Of([Boots], [Sword], [Infinity], [Collector], [Dominik]), "照順序買");
        Check.Equal("crit", Of([Boots, Infinity], [Collector, Dominik], [Heart], [Sunfire], [Thorn]), "後面改買坦裝不影響");
        Check.Equal("tank", Of([Heart], [Sunfire], [Thorn], [Infinity], [Collector], [Dominik]), "先買坦裝就是坦克");
        Check.Equal(null, Of([Boots], [Sword], [Infinity], [Collector]), "才兩件");
        Check.Equal(null, Of([]), "什麼都沒買");
        Check.Equal(null, Of([Infinity], [999999], [Collector], [Dominik]), "中間有一件不認得：不知道它算不算一件");
        Check.Equal("crit", Of([Infinity], [Collector], [Dominik], [999999]), "已經湊滿了才出現的不影響");
        Check.Equal(null, Of([Infinity, Collector, Dominik, Heart, Sunfire, Thorn]), "中途才開，六件一起看到：分不出來");
        Check.Equal("tank", Of([Boots, Heart, Sunfire, Thorn, 3143, 3065]), "六件一起看到，但怎麼挑都是坦克");
        Check.Equal(Of([3003], [3089], [3135]), Of([3003], [3040], [3089], [3135]), "大天使進化成熾天使，還是同一件");
        Check.Equal("ap", Of([3040], [3089], [3135]), "一開始看到的就是進化後的");
    }

    // ───────────── 記一場 ─────────────

    [Test("贏了一場：英雄、長度、輸贏、海克斯和裝備的順序、流派都對；檔案裡沒有任何人的名字和編號，也沒查過戰績")]
    public static async Task Win()
    {
        await using var desk = await Desk.PlayingAsync(30);
        Check.Equal(0, desk.Games.All.Count, "還在打的不列");
        await desk.WearAsync(3006);
        desk.Pick(1134);
        await desk.WearAsync(3006, 6676);
        await desk.WearAsync(3006, 6676, 3031);
        desk.Pick(1134, 1201);
        await desk.WearAsync(3006, 6676, 3031, 3036);
        await desk.EndAsync("Win", 1203.7);

        var game = desk.Only();
        Check.Equal((Id, Yasuo, 1203, Outcome.Win), (game.Id, game.Champion, game.Length!.Value, game.Result!.Value), "這一場");
        Check.Equal("1134,1201", List(game.Augments), "海克斯照選的順序");
        Check.Equal("3006,6676,3031,3036", List(game.Items), "裝備照買的順序");
        Check.Equal("crit", game.Style, "流派");
        Check.Near(DateTimeOffset.UtcNow.AddSeconds(-30).ToUnixTimeMilliseconds(), game.At, 25_000, "開打時間從遊戲時間推回去");
        Check.Equal(Id, desk.Games.Ended, "結算畫面上的是這一場");
        await desk.Mock.SetPhaseAsync("Lobby");
        await ClientTests.Wait(() => desk.Games.Ended is null, "離開結算畫面");

        await desk.Games.DisposeAsync();
        var text = File.ReadAllText(desk.File);
        foreach (var no in new[] { "f057c0de", "霜線測試員", "雪球", "FAKE", "Frost", "puuid", "name" }) Check.True(!text.Contains(no, StringComparison.OrdinalIgnoreCase), $"檔案裡有「{no}」");
        Check.True(!desk.Mock.Requests.Any(r => r.Path.Contains("match-history")), "沒有查戰績");
        Check.Equal(JsonSerializer.Serialize(game), JsonSerializer.Serialize(Stored(desk.File).Single()), "重開後讀回來一模一樣");
    }

    [Test("輸了、不到 5 分鐘就結束、聽到的結果看不懂、沒聽到結果：分別是輸、重開、留空、留空")]
    public static async Task OtherEndings()
    {
        foreach (var (result, time, want, length) in new[] { ("Lose", 900.0, (Outcome?)Outcome.Loss, 900), ("Lose", 190, Outcome.Remake, 190), ("Draw", 800, null, 800), (null, 700, null, 700) })
        {
            await using var desk = await Desk.PlayingAsync(time - 20);
            await desk.EndAsync(result, time);
            var game = desk.Only();
            Check.Equal(want, game.Result, $"{result} {time}");
            Check.Equal(length, game.Length, $"{result} 的長度");
        }
    }

    [Test("斷線：重連回來接回同一筆；沒回來就打完的，輸贏和長度留空")]
    public static async Task Disconnected()
    {
        await using var desk = await Desk.PlayingAsync(100, justNow: 1);
        await desk.WearAsync(3006);
        desk.Pick(1134);
        var before = desk.Client.Current.StartedAt;

        async Task DropAsync()
        {
            desk.Mock.Game = null;
            await desk.Mock.SetPhaseAsync("Reconnect");
            var asked = desk.Asked("gamestats");
            await ClientTests.Wait(() => desk.Asked("gamestats") > asked, "發現局內介面沒了");
            await Task.Delay(1200);
            Check.Equal((GamePhase.Game, 0), (desk.Client.Current.Phase, desk.Games.All.Count), "還沒打完，先不列");
        }
        await DropAsync();
        desk.Mock.Game = (9, false, 400);
        await desk.Mock.SetPhaseAsync("InProgress");
        desk.Pick(1134, 1201);   // 浮窗沒關過，給的是整場的
        await desk.WearAsync(3006, 3031);
        Check.Equal(before, desk.Client.Current.StartedAt, "開打時間不變");
        await DropAsync();
        await desk.LeaveAsync();
        var game = desk.Only();
        Check.Equal((null, null), (game.Result, game.Length), "沒看到後來怎麼了");
        Check.Equal("1134,1201 3006,3031", $"{List(game.Augments)} {List(game.Items)}", "斷線前後都在同一筆");
    }

    [Test("霜線中途關掉：再開接回同一筆，海克斯接在後面；沒再開的那一場留著看到的部分")]
    public static async Task FrostlineReopened()
    {
        await using var first = await Desk.PlayingAsync(100);
        await first.WearAsync(3006, 6676);
        first.Pick(1134, 1201);
        await using var second = await first.ReopenAsync();
        Check.Equal("1134,1201", List(second.Only().Augments), "剛開的時候先列著");
        first.Mock.Game = (12, false, 700);
        await second.Until(s => s is { Phase: GamePhase.Game, MyChampionId: > 0 }, "接回來");
        await ClientTests.Wait(() => second.Games.All.Count == 0 && second.Told > 0, "還在打，收起來，而且有通知");
        second.Pick();
        second.Pick(1305);
        await second.WearAsync(3006, 6676, 3031);
        await second.EndAsync("Lose", 1000);
        var game = second.Only();
        Check.Equal("1134,1201,1305 3006,6676,3031 Loss 1000", $"{List(game.Augments)} {List(game.Items)} {game.Result} {game.Length}", "同一筆");

        await using var alone = await Desk.PlayingAsync(100);
        await alone.WearAsync(3006, 6676);
        alone.Pick(1134);
        await alone.Client.DisposeAsync();
        await alone.Games.DisposeAsync();
        var left = Stored(alone.File).Single();
        Check.Equal("157 1134 3006,6676", $"{left.Champion} {List(left.Augments)} {List(left.Items)}{left.Result}{left.Length}{left.Style}", "只有看到的部分");
    }

    [Test("中途才開霜線：開打時間推得回去，一次看到的裝備不亂猜流派；客戶端中途被關掉，照樣聽得到輸贏")]
    public static async Task StartedLate()
    {
        await using var arena = new MockServer { Game = (14, false, 800), Worn = [3006, 3031, 6676, 3084, 3068] };
        var mock = new MockServer();
        await mock.SetPhaseAsync("InProgress");
        await using var desk = new Desk(mock, arena);
        desk.Client.Start();
        await desk.Until(s => s is { Phase: GamePhase.Game, GameId: > 0, Worn.Count: 5 }, "中途接上");
        Check.Near(DateTimeOffset.UtcNow.AddSeconds(-800).ToUnixTimeMilliseconds(), desk.Client.Current.StartedAt, 5000, "開打時間");

        await mock.DisposeAsync();   // 客戶端關了，遊戲還在打
        (arena.Game, arena.Result) = ((18, false, 1100), "Win");
        await ClientTests.Wait(() => desk.Games.All.Count == 1, "聽到輸贏");
        var game = desk.Only();
        Check.Equal((Outcome.Win, 1100, null), (game.Result!.Value, game.Length!.Value, game.Style), "流派分不出來就留空");
    }

    [Test("客戶端和遊戲一起被關掉：停在看到的樣子；都再開起來就接回同一筆")]
    public static async Task AllReopened()
    {
        await using var arena = new MockServer { Game = (8, false, 300), Worn = [3006] };
        var mock = new MockServer();
        await mock.SetPhaseAsync("InProgress");
        await using var desk = new Desk(mock, arena);
        desk.Client.Start();
        await desk.Until(s => s is { Phase: GamePhase.Game, GameId: > 0, Worn.Count: 1 }, "對局中");
        await mock.DisposeAsync();
        arena.Game = null;
        await desk.Until(s => s.Phase == GamePhase.Offline, "都關掉了");
        await ClientTests.Wait(() => desk.Games.All is [{ Result: null, Length: null }], "停在看到的樣子");

        await using var again = new MockServer(mock.Base.Port);
        arena.Game = (10, false, 500);
        await again.SetPhaseAsync("InProgress");
        await ClientTests.Wait(() => desk.Games.All.Count == 0, "又接上了", 25);
        (arena.Game, arena.Result) = ((18, false, 1100), "Lose");
        await ClientTests.Wait(() => desk.Games.All.Count == 1, "聽到輸贏");
        Check.Equal((Id, Outcome.Loss, 1100), (desk.Only().Id, desk.Only().Result!.Value, desk.Only().Length!.Value), "同一筆");
    }

    [Test("別的模式不記，也不去聽結果；聽結果每 2 秒一次，只要新的事件")]
    public static async Task OnlyMayhem()
    {
        await using (var other = await Desk.PlayingAsync(100, m => m.Tweak = (path, json) =>
        {
            if (path == "/lol-champ-select/v1/session") json["queueId"] = 2450;
            if (path == "/lol-gameflow/v1/session") json["gameData"]!["queue"]!["id"] = 2450;
        }))
        {
            (other.Mock.Game, other.Mock.Result) = ((18, false, 900), "Win");
            await Task.Delay(2500);
            await other.Mock.SetPhaseAsync("EndOfGame");
            await other.Until(s => s.Phase == GamePhase.Ended, "打完");
            Check.Equal((0, 0), (other.Games.All.Count, other.Asked("eventdata")), "沒記也沒問");
            Check.True(!File.Exists(other.File), "沒有檔案");
        }

        await using var desk = await Desk.PlayingAsync(100);
        await ClientTests.Wait(() => desk.Asked("eventdata") > 2, "一直有在聽");
        var asked = desk.Mock.Requests.Where(r => r.Path.EndsWith("eventdata")).ToList();
        Check.True(asked.Zip(asked.Skip(1)).All(p => p.Second.At - p.First.At > TimeSpan.FromSeconds(1.8)), "每 2 秒一次");
        Check.True(asked[0].Query.Contains("eventID=0") && asked[^1].Query.Contains("eventID=2"), $"{asked[0].Query} → {asked[^1].Query}");
        await desk.EndAsync("Win", 900);
        var total = desk.Asked("eventdata");
        Check.Equal(Outcome.Win, desk.Only().Result, "從看過的最後一件開始要，沒有漏掉");
        await Task.Delay(1500);
        Check.Equal(total, desk.Asked("eventdata"), "聽到之後就不再問");
    }

    // ───────────── 刪除與存檔 ─────────────

    [Test("刪除：檔案裡馬上沒有，這次開啟期間能復原；結算畫面還在更新也不會自己跑回來；正在打的刪不掉")]
    public static async Task RemoveAndRestore()
    {
        var file = NewFile();
        await using var games = With(file, 1, 2, 3);
        Check.Equal("3,2,1", string.Join(',', games.All.Select(g => g.Id)), "由新到舊");
        var told = 0;
        games.Changed += () => told++;

        games.Remove([2, 77]);
        await games.DisposeAsync();
        Check.Equal("3,1 1", $"{string.Join(',', games.All.Select(g => g.Id))} {told}", "刪掉一場");
        Check.Equal("3,1", string.Join(',', Stored(file).Select(g => g.Id)), "檔案裡也沒有了");
        games.Restore([2]);
        await games.DisposeAsync();
        Check.Equal("3,2,1", string.Join(',', Stored(file).Select(g => g.Id)), "復原");
        games.Remove([77]);
        Check.Equal(2, told, "沒有這一場就不用通知");

        var last = Playing(4) with { Over = new(true, 900) };
        games.Follow(Playing(4));
        games.Remove([1, 2, 3, 4]);
        games.Follow(last);
        Check.Equal("4", string.Join(',', games.All.Select(g => g.Id)), "全部清除時，正在打的那一場照樣記完");
        games.Remove([4]);
        games.Follow(last with { Worn = [3006] });
        games.Follow(last with { Phase = GamePhase.Ended });
        Check.Equal((0, null), (games.All.Count, games.Ended), "不會自己跑回來");
        games.Restore([4]);
        Check.Equal((4L, Outcome.Win), (games.Ended!.Value, games.All[0].Result!.Value), "復原後還是結算畫面上的那一場");
        await games.DisposeAsync();
        games.Remove([4]);
        await games.DisposeAsync();
        await using var again = Open(file);
        again.Restore([1, 2, 3, 4]);
        Check.Equal(0, again.All.Count, "關掉再開就真的沒了");
    }

    [Test("檔案讀不懂：原檔留著、從空的開始；檔案打不開：不寫，舊的紀錄還在；缺了欄位的那一筆不影響別筆")]
    public static async Task BrokenFile()
    {
        var file = NewFile();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{\"games\":[{\"id\":1,");
        await using (var games = With(file, 5)) Check.Equal(1, games.All.Count, "照常記");
        Check.Equal("5", string.Join(',', Stored(file).Select(g => g.Id)), "新的檔案");
        Check.Equal(1, Directory.GetFiles(Path.GetDirectoryName(file)!, "*壞掉*").Length, "原檔留著");

        var old = File.ReadAllBytes(file);
        MyGames locked;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) locked = With(file, 6);
        Check.Equal("6", string.Join(',', locked.All.Select(g => g.Id)), "這次開啟期間照樣看得到");
        locked.Follow(Playing(7) with { Over = new(false, 900) });
        await locked.DisposeAsync();
        Check.True(old.AsSpan().SequenceEqual(File.ReadAllBytes(file)), "沒有把舊的蓋掉");

        File.WriteAllText(file, """{"games":[{"id":1,"at":5,"champion":157},{"id":2},{"id":3,"at":6,"champion":22,"items":null},null,{"id":4,"at":7,"champion":99,"result":"loss","length":800}]}""");
        Check.Equal("4 Loss,1 ", string.Join(',', Stored(file).Select(g => $"{g.Id} {g.Result}")), "看得懂的都在");
    }

    [Test("存檔那一刻檔案被鎖住：不會當掉，結束之前會再寫一次")]
    public static async Task LockedWhileSaving()
    {
        var file = NewFile();
        await using var games = With(file, 1);
        await games.DisposeAsync();
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            games.Follow(Playing(2) with { Over = new(true, 900) });
            await games.DisposeAsync();   // 等它試完放棄
        }
        Check.Equal("1", string.Join(',', Stored(file).Select(g => g.Id)), "還沒寫進去");
        await games.DisposeAsync();
        Check.Equal("2,1", string.Join(',', Stored(file).Select(g => g.Id)), "補寫好了");
    }

    [Test("流派晚一點才補得上：打完時還沒有裝備資料，之後看戰績時補好並通知；分不出來的不會一直通知")]
    public static async Task StyleLater()
    {
        StyleOf? how = null;
        await using var games = new MyGames(NewFile(), () => Task.FromResult(how));
        games.Follow(Playing(1) with { Worn = [3031] });
        games.Follow(Playing(1) with { Worn = [3031, 6676] });
        games.Follow(Playing(1) with { Worn = [3031, 3036, 6676], Over = new(true, 900) });
        games.Follow(Playing(2) with { Worn = [3031], Over = new(true, 900) });
        await games.FillStylesAsync();
        Check.True(games.All.All(g => g.Style is null), "還沒有資料");
        how = bought => CoreStyle.Of(bought, Shop.Value);
        var told = 0;
        games.Changed += () => told++;
        await games.FillStylesAsync();
        await games.FillStylesAsync();
        Check.Equal(" crit 1", $"{games.All[0].Style} {games.All[1].Style} {told}", "補上一場，只通知一次");
    }

    // ───────────── 給網頁的介面 ─────────────

    [Test("網頁介面：清單、刪除、復原的樣子都對；格式不對、方法不對會擋")]
    public static async Task Api()
    {
        await using var games = With(NewFile(), 1, 2);
        games.Follow(Playing(3) with { Worn = [3031] });
        games.Follow(Playing(3) with { Worn = [3031], Phase = GamePhase.Ended, Over = new(false, 1000) });
        var bridge = new ApiBridge(Fixtures.Root, null!, null!, null!, new(null!, null!, null!, null!, Games: games));
        async Task<(int Status, JsonNode? Body)> Ask(string method, string path, string body = "")
        {
            var reply = await bridge.HandleAsync(method, new("https://frostline.local/api/" + path), Encoding.UTF8.GetBytes(body));
            return (reply.Status, reply.Status == 200 ? JsonNode.Parse(reply.Body) : null);
        }
        static string Ids(JsonNode? body) => string.Join(',', body!["games"]!.AsArray().Select(g => (long)g!["id"]!)) + "/" + body["ended"];

        var (status, all) = await Ask("GET", "games");
        Check.Equal("200 3,2,1/3", $"{status} {Ids(all)}", "清單");
        Check.Equal("""{"id":3,"at":1798000000003,"length":1000,"champion":157,"style":null,"augments":[],"items":[3031],"result":"loss","score":null}""", all!["games"]![0]!.ToJsonString(), "一場");
        Check.Equal("2,1/", Ids((await Ask("POST", "games/remove", """{"ids":[3]}""")).Body), "刪掉一場");
        Check.Equal("/", Ids((await Ask("POST", "games/remove", """{"ids":[1,2]}""")).Body), "全部清除");
        Check.Equal("3,2,1/3", Ids((await Ask("POST", "games/restore", """{"ids":[1,2,3]}""")).Body), "復原");
        foreach (var (method, path, body, want) in new[] { ("GET", "games/remove", "", 405), ("POST", "games", "", 405), ("POST", "games/remove", "[3]", 400), ("POST", "games/remove", "{}", 400), ("POST", "games/restore", "", 400), ("GET", "games/3", "", 404), ("GET", "games/hi", "", 404), ("POST", "games/3", "", 405) })
            Check.Equal(want, (await Ask(method, path, body)).Status, $"{method} {path} {body}");
    }
}
