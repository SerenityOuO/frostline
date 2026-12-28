// 對局協調的測試：全部用假的介面實作與手動時鐘，不連任何客戶端、伺服器，也不真的等。
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Frostline.Client;
using Frostline.Live;
using Frostline.Vision;

namespace Frostline.Tests;

public static partial class LiveTests
{
    // ───────────────────────── 查詢 ─────────────────────────

    [Test("連上客戶端就查自己最近 20 場存起來，只查一次；重連再查")]
    public static async Task QueriesMeOnConnect()
    {
        await using var rig = await Rig.StartAsync(first: Snap(GamePhase.Idle));
        Check.Equal("我", rig.History.Asked, "客戶端由這裡啟動，啟動時的第一筆不可以漏掉");
        await rig.PushAsync(Snap(GamePhase.Lobby));
        await rig.PushAsync(Snap(GamePhase.Queue));
        await rig.PassAsync(100);
        Check.Equal("我", rig.History.Asked);
        Check.True(rig.Rating.Stored.Contains("我"), "自己的紀錄要存進資料庫");
        Check.Equal(1, rig.RatingsChanged, "有新紀錄要通知");
        await rig.PushAsync(new GameSnapshot());
        await rig.PushAsync(Snap(GamePhase.Idle));
        Check.Equal("我,我", rig.History.Asked);
    }

    [Test("隱藏分關著：從連上、選角、載入、對局到打完，一次都不查戰績、不準備權重、不檢驗、不閒時補；海克斯和出裝照常，自己打開「閒時補資料」也沒用")]
    public static async Task RatingsOff()
    {
        Features.Ratings = false;
        try
        {
            await using var rig = await Rig.StartAsync(s => s with { IdleFill = true, OverlayRatings = true }, first: Snap(GamePhase.Idle));
            rig.Rating.ToFill = ["路人1", "路人2"];
            await rig.PassAsync(60_000);
            await rig.PushAsync(Snap(GamePhase.Lobby));
            await rig.PushAsync(Snap(GamePhase.Select, Mine()));
            await rig.PassAsync(5000);
            Check.True(rig.Live.Current.Teams[0].Players.All(p => p is { RatingState: "off" or "hidden", Rating: null, Record: null }), "選角時沒有分數也沒有戰績");
            await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
            await rig.PassAsync(5000);
            Check.True(rig.Live.Current.Teams.All(t => t.Rating is null && t.Players.All(p => p.Rating is null && p.Record is null)), "載入時也是");
            await rig.EnterGameAsync();
            await rig.PassAsync(5000);
            await rig.PushAsync(Snap(GamePhase.Ended, Ten()));
            await rig.PassAsync(90_000);
            await rig.PushAsync(Snap(GamePhase.Idle));
            await rig.PassAsync(7 * 3_600_000);
            Check.Equal(("", 0, 0, 0, 0, 0), (rig.History.Asked, rig.History.MatchCalls.Count, rig.Rating.Prepared.Count, rig.Rating.Checks.Count, rig.Rating.Added, rig.Rating.Lobbies.Count));
        }
        finally { Features.Ratings = true; }
    }

    [Test("遊戲開成全螢幕：標籤會被蓋住，要說；改成無邊框就不說。標籤關掉、還不知道遊戲在哪、檔案怪怪的也不說")]
    public static async Task CoveredByFullScreen()
    {
        var folder = Path.Combine(Paths.Data, "game-" + Guid.NewGuid().ToString("N")[..8]);
        void Write(string mode) { Directory.CreateDirectory(Path.Combine(folder, "Config")); File.WriteAllText(Path.Combine(folder, "Config", "game.cfg"), $"[General]\r\nHeight=1080\r\n{mode}\r\nWaitForVerticalSync=0\r\n"); }
        Check.True(GameConfig.ModeOf(null) is null && GameConfig.ModeOf(folder) is null, "沒有檔案");
        foreach (var (text, want) in new (string, WindowMode?)[] { ("WindowMode=0", WindowMode.FullScreen), ("WindowMode=1", WindowMode.Window), ("windowmode = 2", WindowMode.Borderless), ("WindowMode=9", null), ("WindowMode=", null), ("OldWindowMode=0", null) })
        { Write(text); Check.Equal(want, GameConfig.ModeOf(folder), text); }

        Write("WindowMode=0");
        await using var rig = await Rig.StartAsync(s => s with { InstallDirectory = folder }, first: Snap(GamePhase.Idle));
        await rig.PassAsync(200);
        Check.True(rig.Live.Current.Covered, "一打開就知道");
        rig.Settings.Update(s => s with { OverlayAugments = false });
        await rig.PassAsync(200);
        Check.True(!rig.Live.Current.Covered, "標籤關著就不用提醒");
        rig.Settings.Update(s => s with { OverlayAugments = true });
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PassAsync(200);
        Check.True(rig.Live.Current.Covered, "選角時也要說");
        Write("WindowMode=2");
        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.PassAsync(200);
        Check.True(!rig.Live.Current.Covered, "改好了就不再說");

        await using var unknown = await Rig.StartAsync(first: Snap(GamePhase.Idle));
        Check.True(!unknown.Live.Current.Covered, "不知道遊戲在哪");
    }

    [Test("查詢次序是自己→我方→對手，同時最多兩個，同一局同一人只查一次")]
    public static async Task QueryOrder()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.Hold = true;
        // 名單故意把自己排在最後，確認次序不是照名單
        await rig.PushAsync(Snap(GamePhase.Select, [.. Mine().Reverse()]));
        Check.Equal(2, rig.History.Waiting.Count, "同時查的人數");
        Check.True(rig.Player("我").RatingState == "loading" && rig.Player("友4").RatingState == "loading", "還沒查到的都是計算中");
        while (rig.History.Waiting.Count > 0) { Check.True(rig.History.Waiting.Count <= 2); await rig.AnswerAsync(rig.History.Waiting.Keys.First()); }
        Check.Equal("我,友4,友3,友2,友1", rig.History.Asked);
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
        while (rig.History.Waiting.Count > 0) await rig.AnswerAsync(rig.History.Waiting.Keys.First());
        Check.Equal("我,友4,友3,友2,友1,敵1,敵2,敵3,敵4,敵5", rig.History.Asked);
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()) with { GameProcessId = 7 });
        Check.Equal(10, rig.History.Calls.Count, "同一局不重查");
        await rig.PassAsync(100);
        Check.True(rig.Live.Current.Teams.SelectMany(t => t.Players).All(p => p.RatingState == "ready"), "十個人都有分數");
    }

    [Test("載入畫面才出現的對手排在還沒查完的隊友後面")]
    public static async Task EnemiesAfterTeam()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.Hold = true;
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PushAsync(Snap(GamePhase.Loading, [.. Ten().Reverse()]));
        while (rig.History.Waiting.Count > 0) await rig.AnswerAsync(rig.History.Waiting.Keys.First());
        Check.Equal("我,友1,友4,友3,友2,敵5,敵4,敵3,敵2,敵1", rig.History.Asked);
    }

    [Test("每查到一人就重算全場並更新，先到先顯示")]
    public static async Task ShowsAsTheyArrive()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.Hold = true;
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.AnswerAsync("友1");
        await rig.PassAsync(100);
        Check.Equal("ready", rig.Player("友1").RatingState);
        Check.Equal("loading", rig.Player("我").RatingState);
        Check.True(rig.Rating.Lobbies.All(l => l.Count == 5), "每次都是整個名單一起算");
    }

    [Test("散場就取消沒查完的，晚到的結果不會存也不會出現")]
    public static async Task DodgeCancels()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.Hold = true;
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        var late = rig.History.Waiting["友1"];
        await rig.PushAsync(Snap(GamePhase.Queue));
        Check.True(late.Token.IsCancellationRequested, "要取消");
        await rig.PassAsync(100);
        Check.Equal(0, rig.Live.Current.Teams.Count, "名單要清掉");
        rig.History.IgnoreCancel = true;   // 對方不理會取消，硬是回了結果
        await rig.PushAsync(Snap(GamePhase.Select, [Me(), P("新友")]) with { GameId = 2 });
        var same = rig.History.Waiting["新友"];
        late = rig.History.Waiting["我"];
        await rig.TogetherAsync(() => { rig.Client.Push(Snap(GamePhase.Lobby)); same.Source.SetResult(History.Found("新友")); });   // 散場和結果同一瞬間到
        late.Source.SetResult(History.Found("我"));
        await rig.PassAsync(1000);
        Check.Equal(0, rig.Rating.Stored.Count, "取消後的結果不可以存");
        Check.Equal(0, rig.Live.Current.Teams.Count);
    }

    [Test("快速連續換階段不會留下上一局的資料")]
    public static async Task FastPhasesLeaveNothing()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.Hold = true;
        rig.Client.Push(Snap(GamePhase.Select, Mine(), champion: 22, locked: true));
        rig.Client.Push(Snap(GamePhase.Ready));
        rig.Client.Push(Snap(GamePhase.Select, [Me(), P("甲")]) with { GameId = 2 });
        rig.Client.Push(Snap(GamePhase.Select, [Me(), P("乙")]) with { GameId = 3 });   // 中間的階段沒收到，只有對局編號變了
        rig.Client.Push(Snap(GamePhase.Loading, [Me(), P("丙")]) with { GameId = 4 });
        await rig.PassAsync(3000);
        Check.Equal("我,丙", string.Join(',', rig.Live.Current.Teams.Single().Players.Select(p => p.Key)));
        Check.True(rig.Live.Current.Build is null, "上一局的出裝不可以留著");
        Check.Equal(0, rig.Client.Written.Count, "散場的那局不可以寫入出裝");
        Check.Equal("丙,我", string.Join(',', rig.History.Waiting.Where(w => !w.Value.Token.IsCancellationRequested).Select(w => w.Key).Order(StringComparer.Ordinal)), "還在查的只剩這一局的人");
    }

    [Test("進入對局：統計暫停、查詢全部停止；結束後恢復")]
    public static async Task GameStopsEverything()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.Hold = true;
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
        Check.Equal(0, rig.Suspended.Count, "載入時還不用停");
        var waiting = rig.History.Waiting["我"];
        await rig.PushAsync(Snap(GamePhase.Game, Ten()));
        Check.True(waiting.Token.IsCancellationRequested, "進行中的查詢要取消");
        var before = rig.History.Calls.Count;
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));   // 斷線重連
        await rig.PassAsync(200);
        Check.Equal("few", rig.Player("敵1").RatingState, "重連時不會再查，不可以說計算中");
        await rig.PushAsync(Snap(GamePhase.Game, Ten()));
        await rig.PassAsync(600_000);
        Check.Equal(before, rig.History.Calls.Count, "對局中零查詢");
        Check.Equal("True", string.Join(',', rig.Suspended));
        Check.Equal("few", rig.Player("敵1").RatingState, "來不及查的人不可以一直停在計算中，也不算查詢出錯");
        await rig.PushAsync(Snap(GamePhase.Ended));
        Check.Equal("True,False", string.Join(',', rig.Suspended));
    }

    [Test("對局中才開程式：零查詢，本機存過的人直接有分數")]
    public static async Task StartedMidGame()
    {
        await using var rig = await Rig.StartAsync(s => s with { IdleFill = true });
        rig.Rating.Stored.UnionWith(["我", "友1", "友2"]);
        await rig.PushAsync(Snap(GamePhase.Game, Ten(), champion: 22));
        await rig.PassAsync(60_000);
        Check.Equal(0, rig.History.Calls.Count + rig.History.MatchCalls.Count, "對局中零查詢");
        Check.Equal("ready", rig.Player("友1").RatingState);
        Check.True(rig.Player("敵1") is { RatingState: "few", Record: null });
        Check.Equal(0, rig.Client.Written.Count, "開打後不寫入出裝");
        Check.Equal("對局已經開始，這場不寫入出裝", rig.Live.Current.Build?.Problem);
    }

    [Test("不是有統計的大混戰：不查、不寫、不列名單")]
    public static async Task Unsupported()
    {
        await using var rig = await Rig.StartAsync();
        var other = Snap(GamePhase.Select, Mine(), champion: 22, locked: true) with { Supported = false, QueueId = 450 };
        await rig.PushAsync(other);
        await rig.PushAsync(other with { Phase = GamePhase.Game });
        await rig.PushAsync(other with { Phase = GamePhase.Ended });
        await rig.PassAsync(3000);
        Check.True(rig.History.Asked is "我" && rig.History.MatchCalls.Count == 0, "只有結束後補查自己");
        Check.Equal(0, rig.Client.Written.Count + rig.Stats.AdviceCalls.Count);
        Check.True(rig.Live.Current is { Supported: false, Teams.Count: 0 });
        await rig.PushAsync(Snap(GamePhase.Idle) with { Supported = false, QueueId = 450 });
        Check.True(rig.Live.Current.Supported is null, "閒置時不該說這場不是大混戰");
    }

    // ───────────────────────── 分數狀態 ─────────────────────────

    [Test("第二輪：每人 20 場都查完、還在選角或載入，才各補第 21～40 場；對手的第一輪優先")]
    public static async Task LooksFurther()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.Answers["友2"] = new(HistoryStatus.Failed, []);
        rig.History.Answers["友3"] = new(HistoryStatus.Private, []);
        rig.History.Hold = true;
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        foreach (var name in (string[])["我", "友1", "友2", "友3"]) await rig.AnswerAsync(name);
        Check.Equal(0, rig.History.Further.Count, "還有人沒查完，不可以搶在前面");
        await rig.AnswerAsync("友4");
        Check.Equal("我,友1", string.Join(',', rig.History.Further), "沒查到和不公開的人不補");
        await rig.PassAsync(200);
        var (before, stored) = (rig.Rating.Lobbies.Count, rig.Rating.Added);
        await rig.AnswerAsync("我+");
        await rig.PassAsync(200);
        Check.Equal((before + 1, stored + 1), (rig.Rating.Lobbies.Count, rig.Rating.Added), "補到就重算");
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
        while (rig.History.Waiting.Count > 0) await rig.AnswerAsync(rig.History.Waiting.Keys.First());
        Check.Equal("我,友1,友4,敵1,敵2,敵3,敵4,敵5", string.Join(',', rig.History.Further));
        Check.Equal(10, rig.History.Calls.Count, "每人各查一次");
    }

    [Test("第二輪：補查失敗不影響已經有的分數；進入對局立刻停")]
    public static async Task FurtherLookIsOptional()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.FurtherFails = true;
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PassAsync(1000);
        Check.True(rig.History.Further.Count == 5 && rig.Live.Current.Teams[0].Players.All(p => p.RatingState == "ready"));

        rig.History.FurtherFails = false;
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
        rig.History.Hold = true;
        await rig.PushAsync(Snap(GamePhase.Select, Mine()) with { GameId = 2 });
        foreach (var p in Mine()) await rig.AnswerAsync(p.Puuid!);
        var waiting = rig.History.Waiting["我+"];
        var asked = rig.History.Further.Count;
        await rig.PushAsync(Snap(GamePhase.Game, Ten()) with { GameId = 2 });
        await rig.PassAsync(60_000);
        Check.True(waiting.Token.IsCancellationRequested, "進行中的要取消");
        Check.Equal(asked, rig.History.Further.Count, "對局中零補查");
        Check.Equal("ready", rig.Player("友1").RatingState);
    }

    [Test("戰績那邊先一步因為進入對局而取消：不算沒查到，也不寫紀錄")]
    public static async Task CancelledIsNotFailed()
    {
        var lines = new List<string>();
        var old = Log.Echo;
        Log.Echo = line => { lock (lines) lines.Add(line); };
        try
        {
            await using var rig = await Rig.StartAsync();
            rig.History.Closed = true;
            await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
            await rig.PassAsync(200);
            Check.Equal("loading", rig.Player("友1").RatingState);
            await rig.PushAsync(Snap(GamePhase.Game, Ten()));
            await rig.PassAsync(1000);
            Check.True(rig.Live.Current.Teams.SelectMany(t => t.Players).All(p => p.RatingState == "few"));
            rig.History.Match = null;
            await rig.PushAsync(Snap(GamePhase.Ended));
            await rig.PassAsync(70_000);
        }
        finally { Log.Echo = old; }
        Check.Equal(0, lines.Count(l => l.Contains("失敗")), string.Join('\n', lines));
    }

    [Test("信任狀態：試算中和通過都給分數；不通過就收起來、只留戰績")]
    public static async Task TrustStates()
    {
        foreach (var trust in (string[])["trial", "passed", "failed"])
        {
            await using var rig = await Rig.StartAsync();
            rig.Rating.Trust = trust;
            rig.History.Answers["友1"] = new(HistoryStatus.Private, []);
            rig.History.Answers["友2"] = new(HistoryStatus.Failed, []);
            await rig.PushAsync(Snap(GamePhase.Loading, [.. Mine()[..4], P("藏", hidden: true), .. Enemies()]));
            await rig.PassAsync(200);
            Check.Equal(trust, rig.Live.Current.Trust);
            var states = string.Join(',', rig.Live.Current.Teams[0].Players.Select(p => p.RatingState));
            Check.Equal(trust == "failed" ? "off,private,error,off,hidden" : "ready,private,error,ready,hidden", states, trust);
            Check.Equal(trust == "failed" ? 0 : 7, rig.Live.Current.Teams.SelectMany(t => t.Players).Count(p => p.Rating is not null), trust);
            Check.Equal(7, rig.Live.Current.Teams.SelectMany(t => t.Players).Count(p => p.Record is not null), "戰績不管有沒有通過都要給");
            Check.Equal(trust == "failed", rig.Live.Current.Teams.All(t => t.Rating is null), "隊伍平均");
        }
    }

    [Test("戰績不公開、但本機存過：照樣有戰績和分數")]
    public static async Task PrivateButKnown()
    {
        await using var rig = await Rig.StartAsync();
        rig.Rating.Stored.UnionWith(["友1", "友2"]);
        rig.Rating.TooFew.Add("友2");
        foreach (var name in (string[])["友1", "友2", "友3"]) rig.History.Answers[name] = new(HistoryStatus.Private, []);
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PassAsync(200);
        Check.True(rig.Player("友1") is { RatingState: "ready", Rating: not null, Record: not null });
        Check.True(rig.Player("友2") is { RatingState: "few", Rating: null, Record: not null }, "場次太少也要帶戰績");
        Check.True(rig.Player("友3") is { RatingState: "private", Rating: null, Record: null });
    }

    [Test("分數狀態：隱藏、計算中、場次太少、不公開、沒查到、有分數")]
    public static async Task RatingStates()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.Answers["友1"] = new(HistoryStatus.Empty, []);
        rig.History.Answers["友2"] = new(HistoryStatus.Failed, []);
        rig.History.Answers["友3"] = new(HistoryStatus.Private, []);
        rig.History.Throws.Add("敵1");
        await rig.PushAsync(Snap(GamePhase.Loading, [.. Mine()[..4], P("藏", hidden: true), .. Enemies()]));
        await rig.PassAsync(200);
        string State(string key) => rig.Player(key).RatingState;
        Check.Equal("ready,few,error,private,error,ready", string.Join(',', new[] { "我", "友1", "友2", "友3", "敵1", "敵2" }.Select(State)));
        var hidden = rig.Live.Current.Teams[0].Players[4];
        Check.True(hidden is { Hidden: true, RatingState: "hidden", Name: null, Rating: null, Record: null } && !hidden.Key.Contains('藏'), "隱藏的人不能露出任何身分");
        Check.True(rig.Live.Current.Teams.SelectMany(t => t.Players).All(p => (p.RatingState == "ready") == (p.Rating is not null)));
    }

    [Test("這次沒查到、但本機存過：標沒查到，分數照給")]
    public static async Task FailedButKnown()
    {
        await using var rig = await Rig.StartAsync();
        rig.Rating.Stored.Add("友1");
        rig.History.Answers["友1"] = new(HistoryStatus.Failed, []);
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PassAsync(200);
        Check.True(rig.Player("友1") is { RatingState: "error", Rating: not null, Record: not null });
    }

    [Test("隱藏的玩家從選角到結算、到閒時補資料，都不會被查、不會被算、不會被回填")]
    public static async Task HiddenNeverQueried()
    {
        await using var rig = await Rig.StartAsync(s => s with { IdleFill = true });
        RosterPlayer[] mine = [.. Mine()[..4], P("藏", hidden: true)];
        await rig.PushAsync(Snap(GamePhase.Select, mine));
        mine[4] = P("藏") with { Hidden = true };   // 就算哪裡漏給了識別碼和名字，標了隱藏就當作沒看到
        await rig.PushAsync(Snap(GamePhase.Loading, [.. mine, .. Enemies()]));
        await rig.PassAsync(200);
        await rig.PushAsync(Snap(GamePhase.Game, [.. mine, .. Enemies()]));
        rig.History.Match = Match(1, [.. Mine()[..4].Select(p => p.Puuid!), "藏", .. Enemies().Select(p => p.Puuid!)]);
        await rig.PushAsync(Snap(GamePhase.Ended, Ten()));   // 結算畫面公布了所有人
        await rig.PassAsync(10_000);
        Check.True(rig.Rating.Stored.Contains("藏"), "前提：打完的紀錄裡看得到他");
        Check.Equal("hidden", rig.Live.Current.Teams[0].Players[4].RatingState, "結算後不回填");
        rig.Rating.ToFill = ["藏", "路人"];
        await rig.PushAsync(Snap(GamePhase.Lobby));
        await rig.PassAsync(60_000);
        Check.True(rig.History.Calls.Contains("路人") && !rig.History.Calls.Contains("藏"), "閒時也不補隱藏的人");
        Check.True(rig.Rating.Lobbies.SelectMany(l => l).All(m => m.Puuid != "藏"));
        Check.True(rig.Changes.All(c => !JsonSerializer.Serialize(c.State, Json.Options).Contains('藏')), "任何一次更新都不能出現他");
    }

    [Test("載入名單沒有名字時，用他自己戰績裡的名字")]
    public static async Task NameFromHistory()
    {
        await using var rig = await Rig.StartAsync();
        await rig.PushAsync(Snap(GamePhase.Loading, [.. Ten().Select(p => p with { Name = null, Tag = null })]));
        await rig.PassAsync(200);
        Check.Equal("敵1的名字", rig.Player("敵1").Name);
    }

    // ───────────────────────── 組隊與隊伍平均 ─────────────────────────

    [Test("組隊：客戶端給的編號算確定，組號依出現順序")]
    public static async Task PremadeSure()
    {
        await using var rig = await Rig.StartAsync();
        int[] ids = [9, 4, 9, 4, 3, 7, 8, 8, 5, 6];
        rig.Rating.Parties = new() { ["友4"] = 1, ["我"] = 1, ["敵1"] = 2, ["敵5"] = 2 };   // 客戶端說不是一起的，推測就不算
        await rig.PushAsync(Snap(GamePhase.Loading, [.. Ten().Select((p, i) => p with { PremadeId = ids[i] })]));
        await rig.PassAsync(200);
        Check.Equal("1+,2+,1+,2+,-|-,1+,1+,-,-", rig.PartyText);
    }

    [Test("組隊：沒有編號用近期同隊推測；十個人同一個編號當作沒填；對面的不算同組")]
    public static async Task PremadeGuess()
    {
        await using var rig = await Rig.StartAsync();
        rig.Rating.Parties = new() { ["友1"] = 1, ["友3"] = 1, ["友4"] = 5, ["敵1"] = 5, ["敵2"] = 6, ["敵3"] = 6 };
        await rig.PushAsync(Snap(GamePhase.Loading, [.. Ten().Select(p => p with { PremadeId = 1 })]));
        await rig.PassAsync(200);
        Check.Equal("-,1?,-,1?,-|-,1?,1?,-,-", rig.PartyText);
    }

    [Test("組隊：自己大廳的同伴算確定，也不會再被推測成別組")]
    public static async Task LobbyPartySure()
    {
        await using var rig = await Rig.StartAsync();
        rig.Rating.Parties = new() { ["我"] = 1, ["友1"] = 1, ["友3"] = 1, ["友4"] = 1 };
        await rig.PushAsync(Snap(GamePhase.Lobby, [Me(), P("友2")]));
        await rig.PushAsync(Snap(GamePhase.Queue));
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PassAsync(200);
        Check.Equal("1+,2?,1+,2?,2?", rig.PartyText);
    }

    [Test("隊伍平均：有分數的人平均，誤差是平方和開根號除以人數；不到三人不給")]
    public static async Task TeamAverage()
    {
        await using var rig = await Rig.StartAsync();
        rig.Rating.Score = puuid => puuid switch { "我" => (1600, 30), "友1" => (1500, 40), "友2" => (1400, 120), _ => (1500, 50) };
        foreach (var few in (string[])["友3", "友4", "敵1", "敵2", "敵3"]) rig.History.Answers[few] = new(HistoryStatus.Empty, []);
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
        await rig.PassAsync(200);
        var (mine, their) = (rig.Live.Current.Teams[0], rig.Live.Current.Teams[1]);
        Check.Near(1500, mine.Rating!.Score);
        Check.Near(130 / 3.0, mine.Rating.Error, why: "√(30²＋40²＋120²)÷3");
        Check.True(their.Rating is null, "只有兩個人有分數");
        Check.True(mine is { Side: "blue", Mine: true } && their is { Side: "red", Mine: false });
    }

    // ───────────────────────── 選角 ─────────────────────────

    /// <summary>編號:T 級:勝率:名次，最佳的後面加 *；沒有資料的寫 －。</summary>
    static string Text(params IEnumerable<LiveChampion?> champions) =>
        string.Join(' ', champions.Select(c => c is null ? "無" : $"{c.Id}:{c.Tier ?? "－"}:{c.WinRate?.ToString() ?? "－"}:{c.Rank?.ToString() ?? "－"}{(c.Best ? "*" : "")}"));

    static void SetRanks(Rig rig) => rig.Stats.Ranks = new()
    {
        [10] = new(60, "T2", .51, 1000), [20] = new(5, "T0", .56, 1000), [30] = new(170, "T4", .44, 1000), [40] = new(20, "T1", .54, 1000),
        [101] = new(90, "T3", .49, 1000),
    };

    static GameSnapshot Picking(params int[] cards) => Snap(GamePhase.Select, [Me() with { ChampionId = 0 }, .. Mine()[1..]]) with { Cards = cards };
    static GameSnapshot Picked(int champion, params int[] bench) =>
        Snap(GamePhase.Select, [Me() with { ChampionId = champion }, .. Mine()[1..]], champion, locked: true) with { Bench = bench };

    [Test("選角卡片：兩張、三張都照順序帶出名字、T 級、勝率、名次，勝率最高的一位標最佳")]
    public static async Task SelectCards()
    {
        await using var rig = await Rig.StartAsync();
        SetRanks(rig);
        await rig.PushAsync(Picking(10, 20));
        await rig.PassAsync(200);
        Check.Equal("10:T2:0.51:60 20:T0:0.56:5*", Text(rig.Live.Current.Cards));
        Check.Equal("英雄10,英雄20", string.Join(',', rig.Live.Current.Cards.Select(c => c.Name)));
        Check.Equal(0, rig.Live.Current.Bench.Count);
        Check.Equal("無 101:T3:0.49:90 102:－:－:－", Text(rig.Live.Current.Teams[0].Players.Take(3).Select(p => p.Champion)), "自己還沒選；隊友有資料的給資料");

        var choosing = Picking(10, 20);
        await rig.PushAsync(choosing with { Players = [choosing.Players[0], choosing.Players[1] with { Picking = true }, .. choosing.Players.Skip(2)] });
        await rig.PassAsync(200);
        Check.True(rig.Live.Current.Teams[0].Players[1] is { ChampionId: 101, Champion: null }, "隊友還在挑時先不寫，那可能只是他正在看的那一張");

        await rig.PushAsync(Picking(40, 30, 10));
        await rig.PassAsync(200);
        Check.Equal("40:T1:0.54:20* 30:T4:0.44:170 10:T2:0.51:60", Text(rig.Live.Current.Cards));
        Check.Equal(1, rig.Stats.RankCalls, "一局只讀一次");

        var shown = JsonSerializer.SerializeToElement(rig.Live.Current, Json.Options);
        Check.Equal("""{"id":40,"name":"英雄40","tier":"T1","winRate":0.54,"rank":20,"best":true,"fits":false}""", shown.GetProperty("cards")[0].GetRawText(), "網頁看到的欄位");
        Check.Equal("T3", shown.GetProperty("teams")[0].GetProperty("players")[1].GetProperty("champion").GetProperty("tier").GetString());
    }

    [Test("選定後卡片變候補席：最佳改成候補席加自己手上的一起比，換英雄後跟著換")]
    public static async Task SelectBench()
    {
        await using var rig = await Rig.StartAsync();
        SetRanks(rig);
        LiveChampion? InHand() => rig.Player("我").Champion;
        await rig.PushAsync(Picking(10, 20));
        await rig.PushAsync(Picked(10, 20));
        await rig.PassAsync(200);
        Check.Equal(("", "20:T0:0.56:5*", "10:T2:0.51:60"), (Text(rig.Live.Current.Cards), Text(rig.Live.Current.Bench), Text(InHand())), "候補席的比較好");
        await rig.PushAsync(Picked(20, 10));
        await rig.PassAsync(200);
        Check.Equal(("10:T2:0.51:60", "20:T0:0.56:5*"), (Text(rig.Live.Current.Bench), Text(InHand())), "換到手上之後，最佳就是自己這位");
        await rig.PushAsync(Picked(30, 77, 40, 10));   // 20 被隊友拿走
        await rig.PassAsync(200);
        Check.Equal(("77:－:－:－ 40:T1:0.54:20* 10:T2:0.51:60", "30:T4:0.44:170"), (Text(rig.Live.Current.Bench), Text(InHand())), "沒有資料的英雄照列，不參加比較");
    }

    [Test("選角的資料不帶到載入和下一局；別的模式不顯示")]
    public static async Task SelectDoesNotLinger()
    {
        await using var rig = await Rig.StartAsync();
        SetRanks(rig);
        await rig.PushAsync(Picked(10, 20));
        await rig.PassAsync(200);
        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 10));
        await rig.PassAsync(200);
        Check.True(rig.Live.Current is { Cards.Count: 0, Bench.Count: 0 } && rig.Live.Current.Teams.SelectMany(t => t.Players).All(p => p.Champion is null), "載入");
        await rig.PushAsync(Snap(GamePhase.Lobby));

        rig.Stats.Ranks = [];
        await rig.PushAsync(Picking(10, 20) with { GameId = 2 });
        await rig.PassAsync(200);
        Check.Equal("10:－:－:－ 20:－:－:－", Text(rig.Live.Current.Cards), "上一局讀到的不沿用");

        SetRanks(rig);
        var calls = rig.Stats.RankCalls;
        await rig.PushAsync(Snap(GamePhase.Lobby));
        await rig.PushAsync(Picked(10, 20) with { GameId = 3, QueueId = 2450, Supported = false });
        await rig.PassAsync(200);
        Check.True(rig.Live.Current is { Supported: false, Cards.Count: 0, Bench.Count: 0 } && rig.Stats.RankCalls == calls, "沒有統計的模式");
    }

    [Test("拿不到英雄資料：不丟例外，英雄照列、數值是空的、沒有最佳；之後拿到就補上")]
    public static async Task SelectWithoutRanks()
    {
        await using var rig = await Rig.StartAsync();
        rig.Stats.RanksFail = true;
        await rig.PushAsync(Picking(10, 20));
        await rig.PassAsync(200);
        Check.Equal("10:－:－:－ 20:－:－:－", Text(rig.Live.Current.Cards), "丟例外");
        (rig.Stats.RanksFail, rig.Stats.Ranks) = (false, []);
        await rig.PushAsync(Picked(10, 20));
        await rig.PassAsync(200);
        Check.Equal("20:－:－:－ 10:－:－:－", Text([.. rig.Live.Current.Bench, rig.Player("我").Champion]), "回空的");
        SetRanks(rig);
        await rig.PushAsync(Picked(20, 10));
        await rig.PassAsync(200);
        Check.Equal("10:T2:0.51:60 20:T0:0.56:5*", Text([.. rig.Live.Current.Bench, rig.Player("我").Champion]), "恢復之後補上");
    }

    [Test("只有英雄名稱沒拿到：勝率先顯示，名字之後補上，補到就不再讀")]
    public static async Task SelectWithoutNames()
    {
        await using var rig = await Rig.StartAsync();
        SetRanks(rig);
        rig.Stats.NamesFail = true;
        await rig.PushAsync(Picking(10, 20));
        await rig.PassAsync(200);
        Check.Equal(("10:T2:0.51:60 20:T0:0.56:5*", true), (Text(rig.Live.Current.Cards), rig.Live.Current.Cards.All(c => c.Name is null)));
        rig.Stats.NamesFail = false;
        await rig.PushAsync(Picked(10, 20));
        await rig.PassAsync(200);
        Check.Equal("英雄20", rig.Live.Current.Bench.Single().Name);
        var calls = rig.Stats.RankCalls;
        await rig.PushAsync(Picked(20, 10));
        await rig.PassAsync(200);
        Check.Equal(calls, rig.Stats.RankCalls);
    }

    [Test("選角中換了分段或版本，勝率要重讀，才會和網頁的排行榜一樣；改別的設定不重讀")]
    public static async Task SelectFollowsSettings()
    {
        await using var rig = await Rig.StartAsync();
        SetRanks(rig);
        await rig.PushAsync(Picking(10, 20));
        await rig.PassAsync(200);
        rig.Settings.Update(s => s with { TierNames = "letters" });
        await rig.PassAsync(200);
        Check.Equal(("10:T2:0.51:60 20:T0:0.56:5*", 1), (Text(rig.Live.Current.Cards), rig.Stats.RankCalls), "英雄分級不跟著海克斯的叫法換");
        rig.Stats.Ranks = new() { [10] = new(1, "T0", .6, 1000), [20] = new(2, "T1", .55, 1000) };
        rig.Settings.Update(s => s with { Bracket = "high" });
        await rig.PassAsync(200);
        Check.Equal("10:T0:0.6:1* 20:T1:0.55:2", Text(rig.Live.Current.Cards));
    }

    [Test("選定後換了分段或版本，建議和商店裡的出裝都換成新的；開打後才換就維持原本的，也不連線")]
    public static async Task BuildFollowsSettings()
    {
        await using var rig = await Rig.StartAsync();
        SetRanks(rig);
        await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true));
        await rig.PassAsync(3000);
        rig.Settings.Update(s => s with { Bracket = "high" });
        await rig.PassAsync(3000);
        Check.Equal(("22,22", "22,22"), (string.Join(',', rig.Stats.AdviceCalls), string.Join(',', rig.Client.Written)), "換分段");
        rig.Settings.Update(s => s with { Version = "16.23" });
        await rig.PassAsync(3000);
        Check.Equal(("22,22,22", "22,22,22"), (string.Join(',', rig.Stats.AdviceCalls), string.Join(',', rig.Client.Written)), "換版本");
        Check.True(rig.Live.Current.Build is { Written: true });

        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22));
        await rig.PushAsync(Snap(GamePhase.Game, Ten(), champion: 22));
        var ranks = rig.Stats.RankCalls;
        rig.Settings.Update(s => s with { Bracket = "all" });
        await rig.PassAsync(3000);
        Check.Equal((3, 3, ranks), (rig.Stats.AdviceCalls.Count, rig.Client.Written.Count, rig.Stats.RankCalls), "開打後");
        Check.True(rig.Live.Current.Build is { Written: true }, "原本的還在");
    }

    [Test("進選角那一刻還以為是大混戰，客戶端接著說是別的模式就照它的；只是少寫模式時不變")]
    public static async Task ModeCorrected()
    {
        await using var rig = await Rig.StartAsync();
        await rig.PushAsync(Snap(GamePhase.Select) with { GameId = 0 });
        Check.True(rig.Live.Current.Supported is true);
        await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true) with { QueueId = 2450, Supported = false });
        await rig.PassAsync(3000);
        Check.True(rig.Live.Current is { Supported: false, Teams.Count: 0 });
        Check.Equal(0, rig.Stats.AdviceCalls.Count + rig.Client.Written.Count);

        await rig.PushAsync(Snap(GamePhase.Lobby));
        await rig.PushAsync(Snap(GamePhase.Select, Mine()) with { GameId = 2 });
        await rig.PushAsync(Snap(GamePhase.Loading) with { GameId = 2, QueueId = 0, Supported = false });
        Check.True(rig.Live.Current.Supported is true, "沒寫模式就維持");
    }

    // ───────────────────────── 出裝 ─────────────────────────

    [Test("選定英雄後讀建議、2 秒沒再換才寫入；同一局同一英雄只寫一次")]
    public static async Task WritesBuildOnce()
    {
        await using var rig = await Rig.StartAsync();
        await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22));
        await rig.PassAsync(5000);
        Check.Equal(0, rig.Stats.AdviceCalls.Count, "還沒選定不讀");
        await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true));
        Check.Equal("22", string.Join(',', rig.Stats.AdviceCalls), "選定就預先載入");
        await rig.PassAsync(1900);
        Check.Equal(0, rig.Client.Written.Count);
        await rig.PassAsync(200);
        await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true) with { Bench = [1, 2] });
        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22));
        await rig.PushAsync(Snap(GamePhase.Game, Ten(), champion: 22));
        await rig.PassAsync(5000);
        Check.Equal("22", string.Join(',', rig.Client.Written));
        var shown = Check.NotNull(rig.Live.Current.Build);
        Check.True(shown is { Written: true, Key: "crit", Problem: null, Next: null });
        Check.Equal("31,32,33,9,41,42", string.Join(',', shown.Items), "核心、鞋子、後續補滿六格");
    }

    [Test("換英雄會重寫，換回來也會；2 秒內換掉的不寫；同一局同一英雄只差勝率不重寫")]
    public static async Task RewritesOnSwap()
    {
        await using var rig = await Rig.StartAsync();
        rig.Stats.Advice = id => Stats.Make(id) with { Builds = [Stats.Make(id).Builds[0] with { Key = $"{id}", WinRate = .5 + rig.Stats.AdviceCalls.Count / 100.0 }] };
        Task Lock(int champion, int wait) => rig.PushAsync(Snap(GamePhase.Select, Mine(), champion, locked: true)).ContinueWith(_ => rig.PassAsync(wait)).Unwrap();
        await Lock(22, 3000);
        await Lock(99, 1000);
        Check.True(rig.Live.Current.Build is null, "換英雄後不可以還顯示上一隻的出裝");
        await Lock(22, 3000);
        Check.Equal("22", string.Join(',', rig.Client.Written), "商店裡還是 22 的，不必再寫");
        Check.True(rig.Live.Current.Build is { Written: true, Key: "22" });
        await Lock(99, 3000);
        await Lock(22, 3000);
        Check.Equal("22,99,22", string.Join(',', rig.Client.Written));
    }

    [Test("出裝的各種狀況：設定關閉、寫入失敗、例外、沒有資料、連不上、選角中才打開")]
    public static async Task BuildProblems()
    {
        async Task<LiveBuild> TryAsync(Action<Rig> prepare, bool write = true)
        {
            await using var rig = await Rig.StartAsync(s => s with { WriteBuilds = write });
            prepare(rig);
            await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true));
            await rig.PassAsync(3000);
            return Check.NotNull(rig.Live.Current.Build);
        }
        Check.True(await TryAsync(r => r.Client.Problem = "讀不到商店的設定") is { Written: false, Problem: "讀不到商店的設定", Items.Count: 6 });
        Check.Equal("寫入出裝時出錯，這場沒有放進商店", (await TryAsync(r => r.Client.Fails = true)).Problem);
        Check.Equal("這位英雄還沒有統計資料，沒有建議出裝", (await TryAsync(r => r.Stats.Advice = _ => null)).Problem);
        Check.Equal("統計資料連不上，這場沒有建議出裝", (await TryAsync(r => r.Stats.Advice = _ => throw new HttpRequestException("連不上"))).Problem);
        Check.True(await TryAsync(_ => { }, write: false) is { Written: false, Problem: null, Items.Count: 6 }, "設定關閉只給建議");

        await using var late = await Rig.StartAsync(s => s with { WriteBuilds = false });
        await late.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true));
        await late.PassAsync(3000);
        Check.Equal(0, late.Client.Written.Count);
        late.Settings.Update(s => s with { WriteBuilds = true });
        await late.PassAsync(3000);
        Check.True(late.Client.Written.Count == 1 && late.Live.Current.Build is { Written: true }, "選角中才打開也要寫");
    }

    // ───────────────────────── 海克斯 ─────────────────────────

    [Test("海克斯：平常半秒看一次，面板開了改成 50 毫秒；連兩次同一組才顯示，不見 1.25 秒才回報選完")]
    public static async Task AugmentPanel()
    {
        await using var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        await rig.MomentAsync(new(1, 3, false, false));
        var early = rig.Reader.Looks;
        await rig.PassAsync(5000);
        Check.Equal(early, rig.Reader.Looks, "還沒到選海克斯的時候不看");
        await rig.MomentAsync(new(1, 3, true, true));
        await rig.PassAsync(1500);
        Check.Equal(4, rig.Reader.Looks - early, "面板還沒開，半秒一次");
        rig.Reader.Now = [1, 2, 3];
        await rig.PassAsync(500);
        Check.True(rig.Reader.Looks - early == 5 && rig.Live.Current.Augments is null, "第一次看到先不顯示");
        rig.Reader.Now = [1, 2, 4];   // 重骰
        await rig.PassAsync(50);
        Check.True(rig.Live.Current.Augments is null, "兩次不一樣不顯示");
        await rig.PassAsync(50);
        Check.Equal("1,2,4", rig.Offers);
        Check.Equal(7, rig.Reader.Looks - early, "面板開了就看得密");
        Check.Equal((nint)4321, rig.Reader.Window);

        rig.Reader.Now = [];
        await rig.PassAsync(1000);
        rig.Reader.Now = [1, 2, 4];   // 只是被擋住一下
        await rig.PassAsync(500);
        await rig.ClickAsync(0);
        rig.Reader.Now = [];
        await rig.PassAsync(1200);
        Check.True(rig.Offers == "1,2,4" && rig.Client.Picked == 0, "中間又看到過，要從頭算");
        await rig.PassAsync(100);
        Check.True(rig.Live.Current.Augments is null && rig.Client.Picked == 1);
        await rig.PassAsync(5000);
        Check.Equal(1, rig.Client.Picked, "只回報一次");
        await rig.MomentAsync(new(1, 3, false, false));
        var looks = rig.Reader.Looks;
        await rig.PassAsync(5000);
        Check.Equal(looks, rig.Reader.Looks, "選完就停");
    }

    [Test("海克斯：在另一個螢幕點 Discord，遊戲還看得到：標籤留著、重骰照樣跟上，選完也知道；這時不看滑鼠")]
    public static async Task AugmentBesideDiscord()
    {
        await using var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        rig.Reader.Now = [1, 2, 3];
        await rig.MomentAsync(new(1, 3, true, true));
        await rig.PassAsync(1000);

        (rig.Front, rig.Seen) = (false, true);
        await rig.PassAsync(200);
        var reads = rig.MouseReads;
        await rig.PassAsync(10_000);
        Check.True(rig.Offers == "1,2,3" && rig.Live.Current.Augments!.Offers.All(o => o.Here), "標籤一直都在");
        rig.Reader.Now = [1, 2, 4];
        await rig.PassAsync(500);
        Check.Equal("1,2,4", rig.Offers, "重骰照樣跟上");
        Check.Equal(reads, rig.MouseReads, "在用別的程式，不看滑鼠");

        rig.Reader.Now = [];
        await rig.PassAsync(2000);
        Check.True(rig.Live.Current.Augments is null && rig.Client.Picked == 1, "選完照樣算");
    }

    [Test("海克斯：切去別的視窗再回來，不看也不算選完，還是同一次的評級")]
    public static async Task AugmentLookAway()
    {
        await using var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        rig.Reader.Now = [1, 2, 3];
        await rig.MomentAsync(new(1, 3, true, true));
        await rig.PassAsync(1000);
        Check.True(rig.Offers == "1,2,3" && rig.Live.Current.Augments!.Stage == 1);

        // 實機抓到的錯：看影片時切走，回來同三張牌變成用第 2 次的數據
        (rig.Front, rig.Reader.Now) = (false, []);
        await rig.PassAsync(500);
        var looks = rig.Reader.Looks;
        await rig.PassAsync(60_000);
        Check.Equal(looks, rig.Reader.Looks, "不在最前面就不看");
        Check.True(rig.Offers == "1,2,3" && rig.Client.Picked == 0, "不能當成選完");

        (rig.Front, rig.Reader.Now) = (true, [1, 2, 3]);
        await rig.PassAsync(1500);
        Check.True(rig.Offers == "1,2,3" && rig.Live.Current.Augments!.Stage == 1 && rig.Client.Picked == 0, "回來還是第 1 次");

        rig.Reader.Now = [];
        await rig.PassAsync(2000);
        Check.True(rig.Live.Current.Augments is null && rig.Client.Picked == 1, "真的選完還是要算");
    }

    [Test("海克斯：把面板收起來再打開，同樣三張牌要收回「選完」；換了牌才是下一次")]
    public static async Task AugmentFoldPanel()
    {
        await using var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        rig.Reader.Now = [1, 2, 3];
        await rig.MomentAsync(new(1, 3, true, true));
        await rig.PassAsync(1000);
        for (var i = 0; i < 2; i++)   // 收兩次也一樣
        {
            rig.Reader.Now = [];
            await rig.PassAsync(5000);
            Check.True(rig.Live.Current.Augments is null && rig.Client.Picked == 1);
            await rig.MomentAsync(new(2, 3, false, true));
            rig.Reader.Now = [1, 2, 3];
            await rig.PassAsync(3000);
            Check.True(rig.Offers == "1,2,3" && rig.Live.Current.Augments!.Stage == 1 && rig.Client.Picked == 0, "同一組，還是第 1 次");
        }
        rig.Reader.Now = [];
        await rig.PassAsync(5000);
        await rig.MomentAsync(new(2, 7, true, true));
        rig.Reader.Now = [4, 5, 6];
        await rig.PassAsync(3000);
        Check.True(rig.Offers == "4,5,6" && rig.Live.Current.Augments!.Stage == 2 && rig.Client.Picked == 1, "換了牌就是第 2 次");
    }

    [Test("海克斯：沒有待選時也看，改成每秒一次；人復活了面板還開著，就看到它消失再回報選完")]
    public static async Task AugmentSlowAndRevive()
    {
        await using var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        await rig.MomentAsync(new(3, 8, false, true));
        var looks = rig.Reader.Looks;
        await rig.PassAsync(5000);
        Check.Equal(5, rig.Reader.Looks - looks, "沒有待選：每秒一次");
        await rig.MomentAsync(new(3, 11, true, true));
        await rig.PassAsync(1000);
        looks = rig.Reader.Looks;
        await rig.PassAsync(5000);
        Check.Equal(10, rig.Reader.Looks - looks, "有待選：半秒一次");

        rig.Reader.Now = [1, 2, 3];
        await rig.PassAsync(1000);
        await rig.MomentAsync(new(3, 11, true, false));   // 復活超過 20 秒，面板還開著
        await rig.PassAsync(30_000);
        Check.True(rig.Offers == "1,2,3" && rig.Client.Picked == 0, "還沒選就繼續標");
        rig.Reader.Now = [];
        await rig.PassAsync(2000);
        Check.True(rig.Live.Current.Augments is null && rig.Client.Picked == 1);
        await rig.MomentAsync(new(3, 11, false, false));
        looks = rig.Reader.Looks;
        await rig.PassAsync(50_000);
        Check.True(rig.Reader.Looks - looks > 900, "沒有點卡片就不見，可能只是收起來，再盯一分鐘");
        await rig.PassAsync(15_000);
        looks = rig.Reader.Looks;
        await rig.PassAsync(30_000);
        Check.Equal(looks, rig.Reader.Looks, "之後就停");
    }

    [Test("海克斯：連續選兩次，面板閃一下就整組換掉要算選完一次；一直都在畫面上的三張全換是重骰")]
    public static async Task AugmentTwiceInARow()
    {
        await using var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        rig.Reader.Now = [1, 2, 3];
        await rig.MomentAsync(new(2, 11, true, true));
        await rig.PassAsync(1000);
        rig.Reader.Now = [4, 5, 6];
        await rig.PassAsync(1000);
        Check.True(rig.Offers == "4,5,6" && rig.Client.Picked == 0 && rig.Live.Current.Augments!.Stage == 2, "重骰");

        rig.Reader.Now = [];
        await rig.PassAsync(500);
        rig.Reader.Now = [4, 5, 7];
        await rig.PassAsync(1000);
        Check.True(rig.Offers == "4,5,7" && rig.Client.Picked == 0, "只換掉一張，還是同一次");

        rig.Reader.Now = [];
        await rig.PassAsync(500);
        rig.Reader.Now = [8, 9, 10];
        await rig.PassAsync(50);
        Check.Equal("4,5,7", rig.Offers, "看到兩次才確定");
        await rig.PassAsync(50);
        Check.True(rig.Offers == "8,9,10" && rig.Client.Picked == 1, "上一次選完了");
        Check.Equal(3, rig.Live.Current.Augments!.Stage, "客戶端那邊的次數還沒跟上，先自己加一");
        await rig.MomentAsync(new(3, 11, true, true));
        rig.Reader.Now = [];
        await rig.PassAsync(3000);
        Check.Equal(2, rig.Client.Picked);

        await rig.MomentAsync(new(5, 18, false, true));   // 多送的那一次
        rig.Reader.Now = [1, 2, 3];
        await rig.PassAsync(3000);
        Check.Equal(4, rig.Live.Current.Augments!.Stage, "超過四次用第四次的資料");
    }

    [Test("海克斯：面板被商店或計分板擋久了再出現，同一組不算下一次")]
    public static async Task AugmentPanelCovered()
    {
        await using var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        rig.Reader.Now = [1, 2, 3];
        await rig.MomentAsync(new(2, 7, true, true));
        await rig.PassAsync(1000);
        rig.Reader.Now = [];
        await rig.PassAsync(5000);
        Check.True(rig.Live.Current.Augments is null && rig.Client.Picked == 1, "擋太久，先當作選完");
        await rig.MomentAsync(new(3, 7, false, true));
        rig.Reader.Now = [1, 2, 3];
        await rig.PassAsync(3000);
        Check.True(rig.Offers == "1,2,3" && rig.Live.Current.Augments!.Stage == 2, "還是第 2 次");
        rig.Reader.Now = [];
        await rig.PassAsync(5000);
        Check.True(rig.Live.Current.Augments is null && rig.Client.Picked == 1, "同一次只算一次");
        rig.Reader.Now = [4, 5, 6];
        await rig.PassAsync(3000);
        Check.Equal(3, rig.Live.Current.Augments!.Stage, "不同的三張才是下一次");
    }

    [Test("海克斯：載入畫面先準備辨識引擎，對局結束或關掉設定就釋放")]
    public static async Task ReaderLifetime()
    {
        await using var rig = await Rig.StartAsync();
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        Check.Equal("", rig.Reader.Life, "選角時還用不到");
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
        await rig.EnterGameAsync();
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));   // 斷線重連
        Check.Equal("準備", rig.Reader.Life, "一場只準備一次");
        await rig.PushAsync(Snap(GamePhase.Ended));
        Check.Equal("準備 釋放", rig.Reader.Life);
        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()) with { GameId = 2 });
        rig.Settings.Update(s => s with { OverlayAugments = false });
        await rig.SettleAsync();
        Check.Equal("準備 釋放 準備 釋放", rig.Reader.Life);
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()) with { GameId = 3, Supported = false });
        rig.Settings.Update(s => s with { OverlayAugments = true });
        await rig.SettleAsync();
        Check.Equal("準備 釋放 準備 釋放", rig.Reader.Life, "別的模式不準備");
        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.EnterGameAsync();   // 對局中才開程式
        await rig.Live.DisposeAsync();
        Check.Equal("準備 釋放 準備 釋放 準備 釋放", rig.Reader.Life, "結束程式也要釋放");
    }

    [Test("海克斯：設定關閉、離開對局、找不到視窗都不看；位置小幅抖動不更新")]
    public static async Task AugmentPanelOff()
    {
        await using var rig = await Rig.StartAsync(s => s with { OverlayAugments = false });
        rig.Reader.Now = [1, 2, 3];
        await rig.EnterGameAsync();
        await rig.MomentAsync(new(1, 3, true, true));
        await rig.PassAsync(3000);
        Check.Equal(0, rig.Reader.Looks);
        rig.Settings.Update(s => s with { OverlayAugments = true });
        await rig.PassAsync(1000);
        Check.Equal("1,2,3", rig.Offers);
        var changes = rig.Changes.Count;
        rig.Reader.Shift = 3;
        await rig.PassAsync(2000);
        Check.Equal(changes, rig.Changes.Count, "差幾個像素不算有變");
        rig.Reader.Shift = 200;
        await rig.PassAsync(2000);
        Check.True(rig.Changes.Count == changes + 1 && rig.Live.Current.Augments!.Offers[0].Left == 200, "真的移動要跟上");
        rig.Settings.Update(s => s with { OverlayAugments = false });
        await rig.PassAsync(100);
        Check.True(rig.Live.Current.Augments is null && rig.Client.Picked == 0, "關掉就收起，不能當成選完");
        rig.Settings.Update(s => s with { OverlayAugments = true });
        await rig.PushAsync(Snap(GamePhase.Ended));
        var looks = rig.Reader.Looks;
        await rig.PassAsync(3000);
        Check.Equal(looks, rig.Reader.Looks);

        await using var lost = await Rig.StartAsync(window: 0);
        await lost.EnterGameAsync();
        await lost.MomentAsync(new(1, 3, true, true));
        await lost.PassAsync(3000);
        Check.Equal(0, lost.Reader.Looks, "視窗還沒出現就先不看");
    }

    [Test("海克斯：選擇時點比階段先到也不會漏看；下一局不沿用上一局的")]
    public static async Task AugmentMomentEarly()
    {
        await using var rig = await Rig.StartAsync();
        rig.Reader.Now = [1, 2, 3];
        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22));
        await rig.MomentAsync(new(1, 3, true, true));
        await rig.PassAsync(3000);
        Check.Equal(0, rig.Reader.Looks, "載入中不看");
        await rig.EnterGameAsync();
        await rig.PassAsync(1000);
        Check.Equal("1,2,3", rig.Offers);
        rig.Reader.Now = [];
        await rig.PushAsync(Snap(GamePhase.Game, Ten(), champion: 22) with { GameId = 2 });
        Check.True(rig.Live.Current.Augments is null, "上一局的海克斯不可以留著");
        await rig.PassAsync(3000);
        Check.Equal(0, rig.Client.Picked, "換了一局，不是選完");
    }

    [Test("用真的時鐘跑一小段：會通知，閒著的時候不吃 CPU", Quiet = true)]
    public static async Task RealClock()
    {
        var (client, changes) = (new ClientFake(), new List<LiveState>());
        await using var live = new LiveCoordinator(new SettingsFake(), new Stats(), client, new History(new ManualTime()), new RatingFake(), new ReaderFake());
        live.Changed += s => { lock (changes) changes.Add(s); };
        live.Start();
        client.Push(Snap(GamePhase.Select, Mine()));
        await Task.Delay(400);
        Check.True(live.Current.Teams.Single().Players.All(p => p.RatingState == "ready") && changes.Count is >= 1 and <= 4);
        var before = Process.GetCurrentProcess().TotalProcessorTime;
        await Task.Delay(2000);
        var used = Process.GetCurrentProcess().TotalProcessorTime - before;
        Console.WriteLine($"    閒著 2 秒用掉 CPU {used.TotalMilliseconds:0} 毫秒");
        Check.True(used < TimeSpan.FromMilliseconds(200));
    }

    [Test("海克斯評價：用第幾次的資料，推薦修正後最好的一張；都沒資料不推薦")]
    public static async Task AugmentAdviceByStage()
    {
        await using var rig = await Rig.StartAsync();
        AugmentAdvice A(int id, double value) => new(id, $"海克斯{id}", "gold", "", "A", .5, 9, 1, .01, value);
        rig.Stats.Advice = id => Stats.Make(id) with
        {
            Augments = new Dictionary<int, AugmentAdvice> { [1] = A(1, .01), [2] = A(2, .05), [3] = A(3, .046) },
            AugmentsByStage = new Dictionary<int, IReadOnlyDictionary<int, AugmentAdvice>> { [2] = new Dictionary<int, AugmentAdvice> { [1] = A(1, .07), [2] = A(2, .03), [3] = A(3, .02) } },
        };
        await rig.EnterGameAsync();
        async Task<string> ShowAsync(int stage, int[] ids)
        {
            rig.Reader.Now = [];
            await rig.MomentAsync(new(stage, 7, true, true));
            await rig.PassAsync(2000);
            rig.Reader.Now = ids;
            await rig.PassAsync(1000);
            var shown = Check.NotNull(rig.Live.Current.Augments);
            Check.Equal(stage, shown.Stage);
            return string.Join(',', shown.Offers.Select(o => $"{o.Id}:{o.Gain}{(o.Best ? "*" : "")}"));
        }
        Check.Equal("1:0.07*,2:0.03,3:0.02", await ShowAsync(2, [1, 2, 3]), "第二次");
        Check.Equal("1:0.01,7:,3:0.046*", await ShowAsync(4, [1, 7, 3]), "其中一張沒有資料，照樣推薦");
        Check.Equal("1:0.01,2:0.05*,3:0.046", await ShowAsync(1, [1, 2, 3]), "第一次沒有分次資料");
        rig.Reader.Lacks = true;
        Check.Equal("2:0.05,3:0.046", await ShowAsync(1, [2, 3]), "有一張沒認出來，就都不推薦");
        rig.Reader.Lacks = false;
        Check.Equal("7:,8:,9:", await ShowAsync(3, [7, 8, 9]), "都沒有資料");
        Check.True(rig.Live.Current.Augments!.Offers[0] is { Name: "清單上的7", Tier: null, TaiwanGain: null });
    }

    // ───────────────────────── 對局結束 ─────────────────────────

    [Test("對局結束：10、20、40、60 秒各試一次，抓到就存、重算、通知；先離開結算畫面也照抓")]
    public static async Task SavesFinishedMatch()
    {
        await using var rig = await Rig.StartAsync();
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
        await rig.PushAsync(Snap(GamePhase.Game, Ten()));
        await rig.PassAsync(1000);
        await rig.PushAsync(Snap(GamePhase.Ended));
        var ended = rig.Time.Now;
        Check.Equal(10, rig.Live.Current.Teams.Sum(t => t.Players.Count), "結算畫面還看得到大家的分數");
        await rig.PassAsync(20_000);
        await rig.PushAsync(Snap(GamePhase.Lobby));
        rig.History.Match = Match(1, ["我", "敵1"]);
        var (changed, stored) = (rig.RatingsChanged, rig.Rating.Added);
        await rig.PassAsync(19_000);
        Check.Equal(stored, rig.Rating.Added);
        await rig.PassAsync(100_000);
        Check.Equal("10,20,40", string.Join(',', rig.History.MatchCalls.Select(c => (c.At - ended).TotalSeconds)));
        Check.True(rig.History.MatchCalls.All(c => c.GameId == 1) && rig.Rating.Added == stored + 1 && rig.RatingsChanged == changed + 1);
    }

    [Test("對局結束：抓到時還在結算畫面就重算一次；四次都沒抓到改查一次自己")]
    public static async Task FinishedMatchRerates()
    {
        await using var rig = await Rig.StartAsync();
        rig.History.Match = Match(1, ["我"]);
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()));
        await rig.PushAsync(Snap(GamePhase.Game, Ten()));
        await rig.PushAsync(Snap(GamePhase.Ended));
        await rig.PassAsync(5000);
        var rated = rig.Rating.Lobbies.Count;
        await rig.PassAsync(6000);
        Check.Equal(rated + 1, rig.Rating.Lobbies.Count);

        await using var never = await Rig.StartAsync();
        await never.PushAsync(Snap(GamePhase.Loading, Ten()));
        await never.PushAsync(Snap(GamePhase.Game, Ten()));
        await never.PushAsync(Snap(GamePhase.Idle));   // 沒有經過結算畫面
        var asked = never.History.Calls.Count;
        await never.PassAsync(61_000);
        Check.True(never.History.MatchCalls.Count == 4 && never.History.Calls.Count == asked + 1 && never.History.Calls[^1] == "我");
    }

    // ───────────────────────── 隱藏分的準備與檢驗 ─────────────────────────

    [Test("權重表：啟動就準備，之後每 6 小時等閒下來再做；失敗 10 分鐘後再試；對局中不做")]
    public static async Task PreparesWeights()
    {
        const double hour = 3_600_000;
        await using var rig = await Rig.StartAsync();
        Check.Equal(1, rig.Rating.Prepared.Count, "啟動時，客戶端還沒開也要準備");
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PassAsync(7 * hour);
        Check.Equal(1, rig.Rating.Prepared.Count, "到時間了但正在選角，先不做");
        await rig.PushAsync(Snap(GamePhase.Lobby));
        Check.Equal(2, rig.Rating.Prepared.Count, "閒下來就做");
        rig.Rating.PrepareFails = true;
        await rig.PassAsync(6 * hour);
        Check.Equal(3, rig.Rating.Prepared.Count);
        rig.Rating.PrepareFails = false;
        await rig.PassAsync(hour);
        Check.Equal(4, rig.Rating.Prepared.Count, "失敗後十分鐘再試一次，成功就回到 6 小時");

        await using var late = await Rig.StartAsync(first: Snap(GamePhase.Game, Ten()));
        Check.Equal(0, late.Rating.Prepared.Count, "對局中才開程式：這時不可以連外");
        await late.PushAsync(Snap(GamePhase.Ended));
        await late.PushAsync(Snap(GamePhase.Idle));
        Check.Equal(1, late.Rating.Prepared.Count, "打完馬上補做");

        await using var picking = await Rig.StartAsync(first: Snap(GamePhase.Select, Mine()));
        Check.Equal(1, picking.Rating.Prepared.Count, "選角中才開程式：沒有權重就沒有分數，馬上準備");
    }

    [Test("統計自己更新：啟動時一次，之後每小時看一次；選角、對局中不做，打完馬上補")]
    public static async Task RenewsStats()
    {
        const double hour = 3_600_000;
        await using var rig = await Rig.StartAsync();
        Check.Equal(1, rig.Stats.Renewed.Count, "啟動時，客戶端還沒開也要更新");
        await rig.PassAsync(hour);
        Check.Equal(2, rig.Stats.Renewed.Count, "一小時後再看一次");
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PassAsync(3 * hour);
        await rig.PushAsync(Snap(GamePhase.Game, Ten()));
        await rig.PassAsync(hour);
        Check.Equal(2, rig.Stats.Renewed.Count, "選角和對局中不做");
        await rig.PushAsync(Snap(GamePhase.Ended));
        Check.Equal(3, rig.Stats.Renewed.Count, "打完馬上補");

        rig.Stats.Renew = _ => throw new HttpRequestException("祕密");
        await rig.PassAsync(hour);
        rig.Stats.Renew = ct => Task.Delay(Timeout.Infinite, ct);
        await rig.PassAsync(hour);
        Check.Equal((5, false), (rig.Stats.Renewed.Count, rig.Stats.Renewed[^1].IsCancellationRequested), "失敗了，一小時後照樣再看");
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        Check.True(rig.Stats.Renewed[^1].IsCancellationRequested, "做到一半開始選角就停下來");
        rig.Stats.Renew = null;
        await rig.PushAsync(Snap(GamePhase.Lobby));
        Check.Equal(6, rig.Stats.Renewed.Count, "沒做完的，閒下來再做");

        await using var late = await Rig.StartAsync(first: Snap(GamePhase.Game, Ten()));
        Check.Equal(0, late.Stats.Renewed.Count, "對局中才開程式：這時不可以連外");
    }

    [Test("自我檢驗：閒置時才問，有新對局才再問；結論變了就通知，離開閒置就取消")]
    public static async Task RunsCheckWhenIdle()
    {
        await using var rig = await Rig.StartAsync();
        Check.Equal(0, rig.Rating.Checks.Count, "客戶端還沒開");
        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.PassAsync(1000);
        await rig.UntilAsync(() => rig.Rating.Checks.Count == 2, "閒置時問一次，查到自己的新對局再問一次");
        await rig.PassAsync(1000);
        var told = rig.RatingsChanged;
        await rig.PassAsync(60_000);
        Check.Equal((2, told), (rig.Rating.Checks.Count, rig.RatingsChanged), "沒有新對局就不再問，結論沒變就不通知");

        await rig.PushAsync(Snap(GamePhase.Select, [Me(), P("新友")]));
        await rig.PassAsync(1000);
        Check.Equal(2, rig.Rating.Checks.Count, "選角中不算");
        using var gate = rig.Rating.CheckGate = new(false);
        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.UntilAsync(() => rig.Rating.Checks.Count == 3, "閒下來再問");
        await rig.PushAsync(Snap(GamePhase.Lobby));
        Check.True(rig.Rating.Checks[^1].IsCancellationRequested, "離開閒置就取消");
        await rig.PassAsync(1000);
        told = rig.RatingsChanged;
        rig.Rating.CheckGate = null;
        rig.Rating.Verdict = true;
        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.UntilAsync(() => rig.RatingsChanged == told + 1, "被取消的下次閒置要補做，結論變了要通知");
        Check.Equal(4, rig.Rating.Checks.Count);
    }

    // ───────────────────────── 閒時補資料 ─────────────────────────

    [Test("閒時補資料：預設關閉，一次都不查")]
    public static async Task FillOffByDefault()
    {
        await using var rig = await Rig.StartAsync();
        rig.Rating.ToFill = ["路人1", "路人2"];
        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.PassAsync(3_600_000);
        Check.Equal("我", rig.History.Asked, "只有連上時查自己");
        Check.Equal((false, 0), rig.Live.Fill);
    }

    [Test("閒時補資料：每 5 秒一人，關掉設定或進入配對立刻停，次數記在檔案")]
    public static async Task FillPaceAndStop()
    {
        await using var rig = await Rig.StartAsync();
        rig.Rating.ToFill = [.. Enumerable.Range(1, 1000).Select(i => $"路人{i}")];
        await rig.PushAsync(Snap(GamePhase.Idle));
        rig.Settings.Update(s => s with { IdleFill = true });
        await rig.PassAsync(4900);
        Check.Equal(1, rig.History.Calls.Count);
        await rig.PassAsync(10_200);
        Check.Equal("我,路人1,路人2,路人3", rig.History.Asked, "一次只要一個人，沒有人被白白跳過");
        Check.Equal((true, 3), rig.Live.Fill);
        rig.Settings.Update(s => s with { IdleFill = false });
        await rig.PassAsync(60_000);
        Check.Equal((false, 3), rig.Live.Fill);

        rig.Settings.Update(s => s with { IdleFill = true });
        rig.History.Hold = true;
        await rig.PushAsync(Snap(GamePhase.Lobby));
        await Task.Delay(300);   // 測試裡幾秒的份量一瞬間寫完，防毒軟體可能還抓著檔案；這一次要真的存到
        await rig.PassAsync(5000);
        var waiting = rig.History.Waiting["路人4"];
        await rig.PushAsync(Snap(GamePhase.Queue));
        Check.True(waiting.Token.IsCancellationRequested, "進入配對要取消進行中的");
        await rig.PassAsync(60_000);
        Check.Equal(5, rig.History.Calls.Count);

        await using var again = await Rig.StartAsync(folder: rig.Folder);
        Check.Equal(4, again.Live.Fill.Today, "重開程式後次數還在");
    }

    [Test("閒時補資料：一天最多 300 人，隔天重新算")]
    public static async Task FillDailyLimit()
    {
        await using var rig = await Rig.StartAsync(s => s with { IdleFill = true });
        rig.Rating.ToFill = [.. Enumerable.Range(1, 1000).Select(i => $"路人{i}")];
        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.PassAsync(4 * 3_600_000);   // 時鐘從早上八點開始，還沒跨日
        Check.Equal(301, rig.History.Calls.Count, "300 人加上自己");
        Check.Equal(300, rig.Live.Fill.Today);
        await rig.PassAsync(13 * 3_600_000);
        Check.True(rig.History.Calls.Count > 400, "隔天繼續");
        Check.Equal(rig.History.Calls.Count, rig.History.Calls.Distinct().Count(), "同一個人不重複補");
    }

    // ───────────────────────── 通知、錯誤與收尾 ─────────────────────────

    [Test("內容沒變不通知；連續變化合併，間隔至少 100 毫秒，最後一筆一定會到")]
    public static async Task CoalescesChanges()
    {
        await using var rig = await Rig.StartAsync(s => s with { WriteBuilds = false });
        await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PassAsync(1000);
        var count = rig.Changes.Count;
        for (var i = 0; i < 20; i++) await rig.PushAsync(Snap(GamePhase.Select, Mine()));
        await rig.PassAsync(1000);
        Check.Equal(count, rig.Changes.Count, "內容一樣");
        for (var i = 1; i <= 50; i++) { await rig.PushAsync(Snap(GamePhase.Select, Mine()) with { Bench = [i] }); await rig.PassAsync(10); }
        await rig.PassAsync(200);
        Check.True(rig.Changes.Count - count is >= 5 and <= 7, $"半秒內 50 次變化只通知了 {rig.Changes.Count - count} 次");
        Check.Equal(50, rig.Changes[^1].State.Bench.Single().Id);
        Check.True(rig.Changes.Zip(rig.Changes.Skip(1)).All(x => x.Second.At - x.First.At >= TimeSpan.FromMilliseconds(100)), "間隔太短");
        Check.True(rig.Live.Current == rig.Changes[^1].State);
    }

    [Test("別的部分丟例外不會當掉，紀錄檔裡沒有 puuid 與名字")]
    public static async Task SurvivesFailures()
    {
        var lines = new List<string>();
        var old = Log.Echo;
        Log.Echo = line => { lock (lines) lines.Add(line); };
        try
        {
            await using var rig = await Rig.StartAsync(s => s with { IdleFill = true });
            rig.Rating.Fails = rig.Stats.AugmentsFail = rig.Stats.RanksFail = rig.Client.Fails = true;
            rig.History.Throws.UnionWith(Ten().Select(p => p.Puuid!));
            await rig.PushAsync(Snap(GamePhase.Idle));
            await rig.PassAsync(20_000);
            await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true));
            await rig.PassAsync(3000);
            await rig.EnterGameAsync();
            await rig.MomentAsync(new(1, 3, true, true));
            await rig.PushAsync(Snap(GamePhase.Ended));
            await rig.PassAsync(70_000);
            Check.Equal(GamePhase.Ended, rig.Live.Current.Phase, "畫面還是要跟著更新");
            Check.Equal("error", rig.Player("友1").RatingState);
        }
        finally { Log.Echo = old; }
        Check.True(lines.Count > 5, "例外要寫進紀錄");
        Check.True(!lines.Any(l => Ten().Any(p => l.Contains(p.Puuid!) || l.Contains(p.Name!)) || l.Contains("祕密")), "紀錄不可以有身分資料");
    }

    [Test("收掉之後不再有任何動作，進行中的查詢會取消")]
    public static async Task DisposeStopsEverything()
    {
        var rig = await Rig.StartAsync(s => s with { IdleFill = true });
        rig.Rating.ToFill = ["路人1", "路人2"];
        rig.History.Hold = true;
        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true));
        var waiting = rig.History.Waiting["友1"];
        rig.Client.Push(Snap(GamePhase.Loading, Ten()));   // 收掉的那一刻還有東西在排隊
        await rig.Live.DisposeAsync();
        Check.True(waiting.Token.IsCancellationRequested);
        var before = (rig.History.Calls.Count, rig.Changes.Count, rig.Client.Written.Count, rig.Stats.AdviceCalls.Count, rig.Suspended.Count);
        rig.Client.Push(Snap(GamePhase.Game, Ten()));
        rig.Client.Moment(new(1, 3, true, true));
        rig.Settings.Update(s => s with { OverlayAugments = false });
        await rig.PassAsync(100_000);
        Check.Equal(before, (rig.History.Calls.Count, rig.Changes.Count, rig.Client.Written.Count, rig.Stats.AdviceCalls.Count, rig.Suspended.Count));
        Check.Equal(0, rig.Time.Timers, "不可以留下計時器");
        await rig.Live.DisposeAsync();   // 重複收掉也沒事
    }

    [Test("產生的 JSON 和網頁用的範例欄位一致")]
    public static async Task MatchesFixture()
    {
        await using var rig = await Rig.StartAsync();
        rig.Rating.Parties = new() { ["友1"] = 1, ["友2"] = 1 };
        (rig.Stats.Advice, rig.Stats.Fit, rig.Stats.Damage) = (_ => Ashe.Value.Advice, _ => Ashe.Value.Fit, Dealt(Sharp));
        rig.Reader.Now = [Dual, 2, 3];
        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22));
        await rig.PassAsync(3000);
        await rig.EnterGameAsync();
        await rig.WearAsync(3032);
        await rig.MomentAsync(new(2, 7, true, true));
        await rig.PassAsync(1000);
        var ours = JsonSerializer.SerializeToElement(rig.Live.Current, Json.Options);
        var example = JsonDocument.Parse(Fixtures.Bytes("ui/live.json")).RootElement;
        static void Same(JsonElement want, JsonElement got, string where)
        {
            if (want.ValueKind == JsonValueKind.Object)
                foreach (var p in want.EnumerateObject())
                {
                    Check.True(got.ValueKind == JsonValueKind.Object && got.TryGetProperty(p.Name, out _), $"缺少 {where}.{p.Name}");
                    Same(p.Value, got.GetProperty(p.Name), $"{where}.{p.Name}");
                }
            else if (want.ValueKind == JsonValueKind.Array && want.GetArrayLength() > 0 && got.GetArrayLength() > 0) Same(want[0], got[0], where + "[]");
        }
        Same(example, ours, "live");
    }

    [Test("找遊戲視窗：找得到有畫面的行程，找不到回 0，而且很快")]
    public static void FindsWindow()
    {
        Check.Equal((nint)0, WindowFinder.Find(int.MaxValue));
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 50; i++) WindowFinder.Find(int.MaxValue);
        Console.WriteLine($"    找視窗一次平均 {clock.Elapsed.TotalMilliseconds / 50:0.000} 毫秒");
        var shell = Process.GetProcessesByName("explorer").Select(p => WindowFinder.Find(p.Id)).FirstOrDefault(w => w != 0);
        Check.True(shell != 0, "檔案總管一定有看得到的視窗（工作列）");
    }

    // ───────────────────────── 量測 ─────────────────────────

    [Test("量測：完整一場的通知次數與查詢次數，以及算分以外的額外時間")]
    public static async Task Measure()
    {
        await using var rig = await Rig.StartAsync();
        var parts = new List<string>();
        async Task Part(string name, Func<Task> run)
        {
            var (from, rated, asked, further) = (rig.Changes.Count, rig.Rating.Lobbies.Count, rig.History.Calls.Count, rig.History.Further.Count);
            await run();
            parts.Add($"{name} {rig.Changes.Count - from} 次（算分 {rig.Rating.Lobbies.Count - rated}、查第一輪 {rig.History.Calls.Count - asked}、第二輪 {rig.History.Further.Count - further}）");
        }
        rig.History.Takes = TimeSpan.FromSeconds(1);   // 每次查詢約 1 秒，照文件的估計
        await Part("連上到找到對局", async () =>
        {
            foreach (var phase in (GamePhase[])[GamePhase.Idle, GamePhase.Lobby, GamePhase.Queue, GamePhase.Ready]) { await rig.PushAsync(Snap(phase)); await rig.PassAsync(5000); }
        });
        await Part("選角", async () =>
        {
            await rig.PushAsync(Snap(GamePhase.Select, Mine()));
            await rig.PassAsync(20_000);
            await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 99, locked: true) with { Bench = [22] });
            await rig.PassAsync(10_000);
            await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true) with { Bench = [99] });
            await rig.PassAsync(20_000);
        });
        await Part("載入", async () => { await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22)); await rig.PassAsync(30_000); });
        await Part("對局中（選四次海克斯）", async () =>
        {
            await rig.EnterGameAsync();
            for (var stage = 1; stage <= 4; stage++)
            {
                rig.Reader.Now = [stage, stage + 1, stage + 2];
                await rig.MomentAsync(new(stage, stage * 4, true, true));
                await rig.PassAsync(8000);
                rig.Reader.Now = [];
                await rig.PassAsync(2000);
                await rig.MomentAsync(new(stage, stage * 4, false, false));
                await rig.PassAsync(180_000);
            }
        });
        rig.History.Match = Match(1, ["我"]);
        await Part("結算", async () => { await rig.PushAsync(Snap(GamePhase.Ended)); await rig.PassAsync(15_000); });
        Console.WriteLine($"    完整一場共通知 {rig.Changes.Count} 次、查戰績 {rig.History.Calls.Count + rig.History.Further.Count} 次、抓這場 {rig.History.MatchCalls.Count} 次、看畫面 {rig.Reader.Looks} 次");
        foreach (var part in parts) Console.WriteLine("      " + part);
        Check.True(rig.Changes.Count < 70, "通知太多次");
        Check.Equal(20, rig.History.Calls.Count + rig.History.Further.Count - 1, "十個人各兩次，加上連上時查自己一次");

        // 額外時間：十個人都有分數時，做一次「比對名單＋排畫面＋轉 JSON 比對＋通知」
        await rig.PushAsync(Snap(GamePhase.Loading, Ten()) with { GameId = 9 });
        await rig.PassAsync(30_000);
        var publish = typeof(LiveCoordinator).GetMethod("PublishNow", BindingFlags.NonPublic | BindingFlags.Instance)!.CreateDelegate<Action>(rig.Live);
        for (var i = 0; i < 2000; i++) publish();
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 2000; i++) publish();
        var each = clock.Elapsed.TotalMilliseconds / 2000;
        Console.WriteLine($"    算分以外，每次更新的額外計算 {each * 1000:0} 微秒");
        Check.True(each < 5, "額外計算太久");
    }

    // ───────────────────────── 假資料 ─────────────────────────

    static RosterPlayer P(string name, bool mine = true, int slot = 0, bool hidden = false) =>
        new(hidden ? null : name, hidden ? null : $"{name}的名字", "TW", hidden, name == "我", mine, 100 + slot, slot, 0);
    static RosterPlayer Me() => P("我");
    static RosterPlayer[] Mine() => [Me(), .. Enumerable.Range(1, 4).Select(i => P($"友{i}", slot: i))];
    static RosterPlayer[] Enemies() => [.. Enumerable.Range(1, 5).Select(i => P($"敵{i}", mine: false, slot: 4 + i))];
    static RosterPlayer[] Ten() => [.. Mine(), .. Enemies()];

    static GameSnapshot Snap(GamePhase phase, RosterPlayer[]? players = null, int champion = 0, bool locked = false) => new()
    {
        Phase = phase, QueueId = 2400, Supported = true, GameId = phase >= GamePhase.Select ? 1 : 0, MapId = 1, MySide = "blue", MyPuuid = "我",
        MyChampionId = champion, MyPickLocked = locked, Players = players ?? [], GameProcessId = phase == GamePhase.Game ? 77 : 0,
    };

    static MatchRecord Match(long id, string[] puuids) => new(id, 2400, 0, 1200, 1, true,
        [.. puuids.Select(p => new MatchPlayer(p, $"{p}的名字", "TW", 1, true, true, 1, 1, 1, 1, 1, 1, [], [], []))]);

    /// <summary>把協調器和一組假的零件接好，並用它自己的排程當柵欄，確定背景都做完了才檢查。</summary>
    sealed class Rig : IAsyncDisposable
    {
        public ManualTime Time { get; } = new();
        public SettingsFake Settings { get; } = new();
        public Stats Stats { get; } = new();
        public ClientFake Client { get; } = new();
        public History History { get; }
        public RatingFake Rating { get; } = new();
        public ReaderFake Reader { get; } = new();
        /// <summary>遊戲視窗在不在最前面。</summary>
        public bool Front { get; set; } = true;
        /// <summary>看不看得到遊戲；沒指定就和 Front 一樣。</summary>
        public bool? Seen { get; set; }
        /// <summary>左鍵有沒有按著、游標在哪。</summary>
        public (bool Down, int X, int Y) Mouse { get; set; }
        public int MouseReads { get; private set; }
        public LiveCoordinator Live { get; }
        public List<(TimeSpan At, LiveState State)> Changes { get; } = [];
        public List<bool> Suspended => Stats.Switches;
        public int RatingsChanged;
        public string Folder { get; }
        readonly TaskScheduler turn;

        Rig(nint window, string? folder)
        {
            History = new(Time);
            var data = Paths.Data;
            Paths.Data = Folder = folder ?? Path.Combine(data, "live-" + Guid.NewGuid().ToString("N")[..8]);
            Live = new(Settings, Stats, Client, History, Rating, Reader, Time, _ => window, _ => Front, () => { MouseReads++; return Mouse; }, _ => Seen ?? Front);
            Paths.Data = data;
            Live.Changed += s => Changes.Add((Time.Now, s));
            Live.RatingsChanged += () => RatingsChanged++;
            turn = (TaskScheduler)typeof(LiveCoordinator).GetField("turn", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Live)!;
        }

        public static async Task<Rig> StartAsync(Func<Settings, Settings>? change = null, nint window = 4321, string? folder = null, GameSnapshot? first = null)
        {
            var rig = new Rig(window, folder);
            if (first is not null) rig.Client.First = first;
            if (change is not null) rig.Settings.Update(change);
            rig.Live.Start();
            await rig.SettleAsync();
            return rig;
        }

        public async Task SettleAsync()
        {
            do
            {
                while (Reader.Busy) await Task.Delay(1);
                for (var i = 0; i < 40; i++) await Task.Factory.StartNew(() => { }, CancellationToken.None, TaskCreationOptions.None, turn);
            } while (Reader.Busy);   // 等的時候才開始看畫面的，也要等它看完，不然假的時間會先跳過去
        }
        /// <summary>等不在協調器排程上的工作（自我檢驗在背景執行緒算），等的時候假的時鐘也往前走。</summary>
        public async Task UntilAsync(Func<bool> ok, string what)
        {
            for (var clock = Stopwatch.StartNew(); !ok(); await PassAsync(100))
            {
                if (clock.ElapsedMilliseconds > 15_000) throw new CheckFailed($"等不到：{what}");
                await Task.Delay(5);
            }
        }
        /// <summary>讓幾件事在協調器眼中同一瞬間發生：先卡住它的排程，做完再放開。</summary>
        public async Task TogetherAsync(Action act)
        {
            using var gate = new ManualResetEventSlim();
            var blocked = Task.Factory.StartNew(gate.Wait, CancellationToken.None, TaskCreationOptions.None, turn);
            act();
            gate.Set();
            await blocked;
            await SettleAsync();
        }
        public Task PushAsync(GameSnapshot s) { Client.Push(s); return SettleAsync(); }
        public Task MomentAsync(AugmentMoment m) { Client.Moment(m); return SettleAsync(); }
        public Task AnswerAsync(string puuid) { History.Answer(puuid); return SettleAsync(); }
        public Task EnterGameAsync() => PushAsync(Snap(GamePhase.Game, Ten(), champion: 22));
        /// <summary>身上變成這幾件。通知會攢一下才送，所以多等一會兒。</summary>
        public async Task WearAsync(params int[] worn)
        {
            Client.Push(Client.Current with { Worn = worn });
            await PassAsync(100);
        }
        /// <summary>假的卡片：第 card 張（從 0 算）左上角在 (card × 100, 50)，寬 80、高 120。</summary>
        public Task ClickAsync(int card) => ClickAsync(card * 100 + 40, 100);
        public async Task ClickAsync(int x, int y)
        {
            Mouse = (true, x, y);
            await PassAsync(60);
            Mouse = (false, x, y);
            await PassAsync(60);
        }
        /// <summary>面板跳出來、點第 card 張、面板不見。</summary>
        public async Task PickAsync(int stage, int[] cards, int card)
        {
            Reader.Now = cards;
            await MomentAsync(new(stage, stage * 4, true, true));
            await PassAsync(3000);
            await ClickAsync(card);
            Reader.Now = [];
            await PassAsync(3000);
        }

        /// <summary>讓時間過去：一個計時器一個計時器地走，每走一步都等背景做完。</summary>
        public async Task PassAsync(double ms)
        {
            await SettleAsync();
            var target = Time.Now + TimeSpan.FromMilliseconds(ms);
            while (Time.Next is { } next && next <= target) { Time.JumpTo(next); await SettleAsync(); }
            Time.JumpTo(target);
            await SettleAsync();
        }

        public LivePlayer Player(string key) => Live.Current.Teams.SelectMany(t => t.Players).Single(p => p.Key == key);
        public string Offers => string.Join(',', Live.Current.Augments?.Offers.Select(o => o.Id) ?? []);
        /// <summary>每人的組號，＋是確定、？是推測、－是沒有；兩隊用 | 隔開。</summary>
        public string PartyText => string.Join('|', Live.Current.Teams.Select(t => string.Join(',', t.Players.Select(p => p.Party is { } n ? $"{n}{(p.PartySure ? "+" : "?")}" : "-"))));

        public ValueTask DisposeAsync() => Live.DisposeAsync();
    }

    sealed class SettingsFake : ISettingsStore
    {
        public Settings Current { get; private set; } = new();
        public event Action<Settings, Settings>? Changed;
        public Settings Patch(JsonElement patch) => throw new NotSupportedException();
        public Settings Update(Func<Settings, Settings> change)
        {
            var old = Current;
            Current = change(old);
            Changed?.Invoke(old, Current);
            return Current;
        }
    }

    sealed class Stats : IStatsSource
    {
        public List<int> AdviceCalls { get; } = [];
        public List<bool> Switches { get; } = [];
        public bool Suspended { get => Switches.LastOrDefault(); set => Switches.Add(value); }
        public Func<int, ChampionAdvice?> Advice { get; set; } = Make;
        public bool AugmentsFail { get; set; }
        public IReadOnlyDictionary<int, AugmentInfo> AugmentList { get; set; } = Enumerable.Range(1, 20).ToDictionary(i => i, i => new AugmentInfo(i, $"清單上的{i}", "gold", ""));
        public Dictionary<int, ChampionRank> Ranks { get; set; } = Enumerable.Range(1, 200).ToDictionary(i => i, i => new ChampionRank(i, "T2", .5, 1000));
        public bool RanksFail { get; set; }
        public bool NamesFail { get; set; }
        public int RankCalls { get; private set; }
        public List<CancellationToken> Renewed { get; } = [];
        public Func<CancellationToken, Task>? Renew { get; set; }
        public Task RefreshAsync(CancellationToken ct = default) { Renewed.Add(ct); return Renew?.Invoke(ct) ?? Task.CompletedTask; }
        public static ChampionAdvice Make(int id) => new(id, $"英雄{id}", "", .5, new Dictionary<int, AugmentAdvice>(),
            new Dictionary<int, IReadOnlyDictionary<int, AugmentAdvice>>(), [new("crit", "暴擊", [1, 2], [31, 32, 33], 9, [33, 41, 42, 43], "QWE", .52, 1000, ["31.webp"])]);
        public List<int> FitCalls { get; } = [];
        public Func<int, Frostline.Stats.Fit?> Fit { get; set; } = _ => null;
        public IReadOnlyDictionary<int, ChampionDamage> Damage { get; set; } = new Dictionary<int, ChampionDamage>();
        public Frostline.Stats.Lineup? Lineup { get; set; }
        public List<string> Images { get; } = [];

        public Task<ChampionAdvice?> GetAdviceAsync(int championId, CancellationToken ct = default) { AdviceCalls.Add(championId); return Task.FromResult(Advice(championId)); }
        public Task<Frostline.Stats.Fit?> GetFitAsync(int championId, CancellationToken ct = default) { FitCalls.Add(championId); return Task.FromResult(Fit(championId)); }
        public Task<IReadOnlyDictionary<int, ChampionDamage>> GetDamageAsync(CancellationToken ct = default) => Task.FromResult(Damage);
        public Task<Frostline.Stats.Lineup?> GetLineupAsync(CancellationToken ct = default) => Task.FromResult(Lineup);
        public Task<IReadOnlyDictionary<int, AugmentInfo>> GetAugmentsAsync(CancellationToken ct = default) => AugmentsFail ? throw new HttpRequestException("祕密") : Task.FromResult(AugmentList);
        public long CacheBytes => 0;
        public Task<byte[]?> GetJsonAsync(string path, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AssetFile?> GetAssetAsync(string path, CancellationToken ct = default) { Images.Add(path); return Task.FromResult<AssetFile?>(null); }
        public Task<AssetFile?> GetSplashAsync(int championId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<byte[]?> GetTaiwanAsync(string path, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, (string Name, string IconPath)>> GetChampionNamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<int, (string, string)>>(Enumerable.Range(1, NamesFail ? 0 : 200).ToDictionary(i => i, i => ($"英雄{i}", "")));
        public Task<IReadOnlyDictionary<int, ChampionRank>> GetChampionRanksAsync(CancellationToken ct = default)
        {
            RankCalls++;
            return RanksFail ? throw new HttpRequestException("祕密") : Task.FromResult<IReadOnlyDictionary<int, ChampionRank>>(Ranks);
        }
        public Task<IReadOnlyDictionary<int, ChampionAverage>> GetChampionAveragesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IReadOnlyDictionary<int, ChampionAverage>>> GetAugmentAveragesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AdviceDetail?> GetAdviceDetailAsync(int championId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SourceInfo>> GetSourcesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    sealed class ClientFake : IGameClient
    {
        public List<int> Written { get; } = [];
        public int Picked { get; private set; }
        public string? Problem { get; set; }
        public bool Fails { get; set; }
        public GameSnapshot Current { get; private set; } = new();
        public event Action<GameSnapshot>? Changed;
        public event Action<AugmentMoment>? AugmentMomentChanged;
        public GameSnapshot First { get; set; } = new();
        public void Start() => Push(First);
        public void Push(GameSnapshot s) { Current = s; Changed?.Invoke(s); }
        public void Moment(AugmentMoment m) => AugmentMomentChanged?.Invoke(m);
        public void MarkAugmentPicked() => Picked++;
        public void UndoAugmentPicked() => Picked--;
        public Task<string?> WriteBuildAsync(ChampionAdvice advice, CancellationToken ct = default)
        {
            if (Fails) throw new IOException("祕密");
            Written.Add(advice.ChampionId);
            return Task.FromResult(Problem);
        }
        public ValueTask DisposeAsync() => default;
    }

    sealed class History(ManualTime time) : IMatchHistory
    {
        /// <summary>第一輪（從第 0 場開始）問過誰。</summary>
        public List<string> Calls { get; } = [];
        public string Asked => string.Join(',', Calls);
        /// <summary>第二輪（從第 20 場開始）問過誰。</summary>
        public List<string> Further { get; } = [];
        public bool FurtherFails { get; set; }
        /// <summary>已經進入對局：和真的一樣丟取消，但對方的取消權杖還沒取消。</summary>
        public bool Closed { get; set; }
        public List<(long GameId, TimeSpan At)> MatchCalls { get; } = [];
        public Dictionary<string, HistoryResult> Answers { get; } = [];
        public HashSet<string> Throws { get; } = [];
        public MatchRecord? Match { get; set; }
        public TimeSpan Takes { get; set; }
        public bool Hold { get; set; }
        public bool IgnoreCancel { get; set; }
        /// <summary>鍵是 puuid，第二輪的後面加一個「+」。</summary>
        public Dictionary<string, (TaskCompletionSource<HistoryResult> Source, CancellationToken Token)> Waiting { get; } = [];

        public static HistoryResult Found(string key) => new(HistoryStatus.Ok, [LiveTests.Match(key.GetHashCode(), [key.TrimEnd('+')])]);
        public void Answer(string key) { Waiting.Remove(key, out var w); w.Source.SetResult(Answers.GetValueOrDefault(key) ?? Found(key)); }

        public async Task<HistoryResult> GetRecentAsync(string puuid, int startIndex = 0, int count = 20, CancellationToken ct = default)
        {
            Check.True(startIndex is 0 or 20 && count == 20);
            (startIndex == 0 ? Calls : Further).Add(puuid);
            if (Closed) throw new OperationCanceledException("對局中不查戰績");
            if (Throws.Contains(puuid) || startIndex > 0 && FurtherFails) throw new HttpRequestException($"祕密 {puuid}");
            var key = startIndex == 0 ? puuid : puuid + "+";
            if (Hold)
            {
                var source = new TaskCompletionSource<HistoryResult>();
                Waiting[key] = (source, ct);
                return await (IgnoreCancel ? source.Task : source.Task.WaitAsync(ct));
            }
            await Task.Delay(Takes, time, ct);
            return Answers.GetValueOrDefault(key) ?? Found(key);
        }
        public Task<MatchRecord?> GetMatchAsync(long gameId, CancellationToken ct = default)
        {
            MatchCalls.Add((gameId, time.Now));
            return Closed ? throw new OperationCanceledException("對局中不查戰績") : Task.FromResult(Match);
        }
    }

    /// <summary>有存過紀錄的人就有分數。</summary>
    sealed class RatingFake : IRatingService
    {
        public HashSet<string> Stored { get; } = [];
        public int Added { get; private set; }
        public List<IReadOnlyList<LobbyMember>> Lobbies { get; } = [];
        public Dictionary<string, int> Parties { get; set; } = [];
        public Func<string, (double, double)> Score { get; set; } = _ => (1500, 50);
        public string[] ToFill { get; set; } = [];
        public bool Fails { get; set; }
        public string Trust { get; set; } = "trial";
        /// <summary>有戰績、但場次少到估不準的人。</summary>
        public HashSet<string> TooFew { get; } = [];
        public List<CancellationToken> Prepared { get; } = [];
        public bool PrepareFails { get; set; }
        public List<CancellationToken> Checks { get; } = [];
        public bool Verdict { get; set; }
        /// <summary>設了就讓檢驗停在這裡，直到放行或被取消。</summary>
        public ManualResetEventSlim? CheckGate { get; set; }
        readonly HashSet<long> known = [];

        public Task PrepareAsync(CancellationToken ct = default)
        {
            Prepared.Add(ct);
            return Fails || PrepareFails ? Task.FromException(new HttpRequestException("祕密")) : Task.CompletedTask;
        }
        public bool RunCheckIfDue(CancellationToken ct = default)
        {
            Checks.Add(ct);
            if (Fails) throw new InvalidOperationException("祕密");
            CheckGate?.Wait(ct);
            return Verdict;
        }
        public int AddMatches(IEnumerable<MatchRecord> matches)
        {
            if (Fails) throw new InvalidOperationException("祕密");
            var all = matches.Where(m => known.Add(m.GameId)).ToList();
            Stored.UnionWith(all.SelectMany(m => m.Players).Select(p => p.Puuid));
            Added += all.Count;
            return all.Count;
        }
        public LobbyRating RateLobby(IReadOnlyList<LobbyMember> lobby)
        {
            if (Fails) throw new InvalidOperationException("祕密");
            Lobbies.Add(lobby);
            var stored = lobby.Select(m => m.Puuid).Where(Stored.Contains).ToList();
            return new(stored.Where(p => Trust != "failed" && !TooFew.Contains(p)).ToDictionary(p => p, p =>
            {
                var (score, error) = Score(p);
                return new PlayerRating(score, error, .5, "high");
            }), stored.ToDictionary(p => p, _ => new PlayerRecord(100, [.. Enumerable.Repeat(1, 20)], .5, 3, .5)), Parties, Trust);
        }
        readonly HashSet<string> given = [];
        public IReadOnlyList<string> NextToFill(int count, string? myPuuid = null)
        {
            if (Fails) throw new InvalidOperationException("祕密");
            Check.Equal("我", myPuuid, "要說自己是誰");
            return [.. ToFill.Where(given.Add).Take(count)];   // 和真的一樣：給過就算問過，沒用到也不再給
        }
        public object GetOverview(string? myPuuid) => throw new NotSupportedException();
        public object? GetPlayer(string puuid) => throw new NotSupportedException();
        public object Find(string text) => throw new NotSupportedException();
        public void Wipe() { }
        public void Dispose() { }
    }

    sealed class ReaderFake : IAugmentReader
    {
        public int[] Now { get; set; } = [];
        /// <summary>第幾張（從 0 算）這一刻看不到。面板收起來就是每一張。</summary>
        public int[] Away { get; set; } = [];
        public int Shift { get; set; }
        /// <summary>同一排還有一張認不出來。</summary>
        public bool Lacks { get; set; }
        /// <summary>看一次要多久。電腦忙的時候會變慢。</summary>
        public (ManualTime Time, double Milliseconds)? Slow { get; set; }
        public int Looks { get; private set; }
        public nint Window { get; private set; }
        readonly List<string> life = [];
        public string Life => string.Join(' ', life);
        public Task PrepareAsync(CancellationToken ct = default) { life.Add("準備"); return Task.CompletedTask; }
        public void Release() => life.Add("釋放");
        public async Task<IReadOnlyList<SeenAugment>> ReadAsync(nint gameWindow, IReadOnlyDictionary<int, AugmentInfo> known, CancellationToken ct = default)
        {
            Check.True(known.Count > 0, "要先有海克斯清單才看");
            (Looks, Window) = (Looks + 1, gameWindow);
            if (real is null)
            {
                SeenAugment[] now = [.. Now.Select((id, i) => new SeenAugment(id, .9, Shift + i * 100, 50, 80, 120, !Away.Contains(i), !Lacks))];
                if (Slow is var (time, wait)) await Task.Delay(TimeSpan.FromMilliseconds(wait), time, ct);
                return now;
            }
            return await LookAsync(() => real.ReadAsync(gameWindow, known, ct), ct);
        }

        /// <summary>收起面板的藍色按鈕，只要面板開過就在。</summary>
        public static readonly (int X, int Y) Button = (140, 400);
        public Task<bool> IsFoldButtonAsync(nint gameWindow, int x, int y, CancellationToken ct = default) =>
            real is null ? Task.FromResult(Now.Length > 0 && (x, y) == Button) : LookAsync(() => real.IsFoldButtonAsync(gameWindow, x, y, ct), ct);

        AugmentReader? real;
        Pace? pace;
        ManualTime? clock;
        int reading;
        /// <summary>改用真的讀取程式去看假的畫面。</summary>
        public void Watch(IGameScreen screen, Func<Recognize?> ocr, ManualTime time) => real = new(screen, ocr, pace = new(clock = time));

        Task<T> LookAsync<T>(Func<Task<T>> look, CancellationToken ct)
        {
            // 自己交結果，不用 async 直接回傳：交出去那一刻，等的人都已經排進協調器的排程，那之後才算忙完。
            // 先算忙完再交的話，電腦忙的時候會停在這中間，假的時間就先跳過去了
            var told = new TaskCompletionSource<T>();
            _ = GoAsync();
            return told.Task;

            async Task GoAsync()
            {
                try { await Task.Delay(TimeSpan.FromMilliseconds(30), clock!, ct); }   // 截圖要等螢幕更新，系統的計時器也會慢一點
                catch (OperationCanceledException) { told.TrySetCanceled(ct); return; }
                Interlocked.Increment(ref reading);
                try { told.TrySetResult(await look()); }
                catch (OperationCanceledException) { told.TrySetCanceled(ct); }
                catch (Exception e) { told.TrySetException(e); }
                finally { Interlocked.Decrement(ref reading); }
            }
        }
        /// <summary>真的讀取程式正在背景執行緒上忙，不是在等時間。</summary>
        public bool Busy => reading > 0 && pace!.Waiting == 0;

        /// <summary>跟著手動的時鐘走，另外記著有沒有人在等時間。</summary>
        sealed class Pace(ManualTime time) : TimeProvider
        {
            int waiting;
            public int Waiting => waiting;
            public override long TimestampFrequency => time.TimestampFrequency;
            public override long GetTimestamp() => time.GetTimestamp();
            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new Wait(this, time, callback, state, dueTime, period);

            /// <summary>時間到了，或等到一半取消，都不再算在等。</summary>
            sealed class Wait : ITimer
            {
                readonly Pace pace;
                readonly ITimer timer;
                int over;
                public Wait(Pace pace, ManualTime time, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
                {
                    Interlocked.Increment(ref pace.waiting);
                    (this.pace, timer) = (pace, time.CreateTimer(s => { Over(); callback(s); }, state, dueTime, period));
                }
                void Over() { if (Interlocked.Exchange(ref over, 1) == 0) Interlocked.Decrement(ref pace.waiting); }
                public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(dueTime, period);
                public void Dispose() { Over(); timer.Dispose(); }
                public ValueTask DisposeAsync() { Dispose(); return default; }
            }
        }
    }

    /// <summary>手動往前走的時鐘，從台灣時間早上八點開始。</summary>
    sealed class ManualTime : TimeProvider
    {
        static readonly DateTimeOffset Start = new(2026, 12, 21, 23, 0, 0, TimeSpan.Zero);
        readonly List<ManualTimer> timers = [];
        public TimeSpan Now { get; private set; } = TimeSpan.FromHours(1);
        public int Timers { get { lock (timers) return timers.Count; } }
        public TimeSpan? Next { get { lock (timers) return timers.Count == 0 ? null : timers.Min(t => t.Due); } }

        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("測試", TimeSpan.FromHours(8), "測試", "測試");
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
        public override DateTimeOffset GetUtcNow() => Start + Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            return timer;
        }
        public void JumpTo(TimeSpan to)
        {
            Now = to;
            List<ManualTimer> due;
            lock (timers) { due = [.. timers.Where(t => t.Due <= to)]; timers.RemoveAll(due.Contains); }
            foreach (var t in due) t.Fire();
        }

        sealed class ManualTimer(ManualTime owner, Action fire) : ITimer
        {
            public TimeSpan Due { get; private set; }
            public void Fire() => fire();
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner.timers)
                {
                    owner.timers.Remove(this);
                    if (dueTime == Timeout.InfiniteTimeSpan) return true;
                    Due = owner.Now + dueTime;
                    owner.timers.Add(this);
                }
                return true;
            }
            public void Dispose() { lock (owner.timers) owner.timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return default; }
        }
    }
}
