using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.Client;
using Frostline.Mock;

namespace Frostline.Tests;

/// <summary>客戶端連線與戰績。全部對著本機的模擬伺服器跑，不碰真的客戶端。</summary>
public static class ClientTests
{
    const string Sentinel = "不該出現的名字", Me = "f057c0de-0001-4000-8000-000000000001", HiddenId = "f057c0de-0001-4000-8000-000000000005";
    const string Obfuscated = "f057c0de-0009", Accept = "/lol-matchmaking/v1/ready-check/accept", Sgp = "/match-history-query/";
    const string SelectPath = "/lol-champ-select/v1/session", SessionPath = "/lol-gameflow/v1/session";
    const string CardsPath = "/lol-lobby-team-builder/champ-select/v1/subset-champion-list";
    static string Player(int n) => $"f057c0de-0001-4000-8000-{n:000000000000}";

    // ───────────── 測試用的零件 ─────────────

    internal sealed class FakeSettings(Settings start) : ISettingsStore
    {
        public Settings Current { get; private set; } = start;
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

    /// <summary>假的接受按鈕：不看真的畫面，按下去就等於使用者按了接受。</summary>
    internal sealed class FakeButton(MockServer mock) : IAcceptButton
    {
        public readonly ConcurrentQueue<DateTime> Looks = new();
        public volatile string? Missing; // 按鈕沒出現的原因；null 是有出現
        public volatile int Presses, Ignored; // 前幾次按下去沒有反應
        public volatile Action? OnLook; // 正在看畫面時發生的事
        public string? Look()
        {
            Looks.Enqueue(DateTime.UtcNow);
            OnLook?.Invoke();
            return Missing;
        }
        public string? Press()
        {
            if (++Presses > Ignored) mock.ReadyResponse = "Accepted";
            return null;
        }
    }

    /// <summary>一台模擬伺服器加一個連著它的 GameClient，並記下所有通知。</summary>
    internal sealed class Rig : IAsyncDisposable
    {
        public readonly MockServer Mock;
        public readonly FakeSettings Store;
        public readonly FakeButton Button;
        public readonly GameClient Client;
        public readonly ConcurrentQueue<GameSnapshot> Seen = new();
        public readonly ConcurrentQueue<AugmentMoment> Moments = new();

        public Rig(MockServer mock, Settings? settings = null, ClientOptions? options = null)
        {
            Mock = mock;
            Store = new(settings ?? new());
            Button = new(mock);
            Client = new(Store, options ?? mock.Options, Button);
            Client.Changed += Seen.Enqueue;
            Client.AugmentMomentChanged += Moments.Enqueue;
        }

        /// <summary>模擬客戶端先停在某個階段，再啟動我們的程式。</summary>
        public static async Task<Rig> AtAsync(string phase, Settings? settings = null, Action<MockServer>? prepare = null)
        {
            var rig = new Rig(new(), settings);
            prepare?.Invoke(rig.Mock);
            await rig.Mock.SetPhaseAsync(phase);
            rig.Client.Start();
            await rig.Until(s => s.Phase != GamePhase.Offline && s.MyPuuid is not null, "連上");
            return rig;
        }

        public Task Until(Func<GameSnapshot, bool> ok, string what, double seconds = 25) => Wait(() => ok(Client.Current), what, seconds);
        /// <summary>到現在一共通知幾次。通知排在後面送，電腦忙的時候會晚到，所以等最後一次通知就是現在的樣子才數。</summary>
        public async Task<int> SeenAsync() { await Wait(() => ReferenceEquals(Seen.LastOrDefault(), Client.Current), "通知都送完"); return Seen.Count; }
        public int Count(string path, string method = "GET") => Mock.Requests.Count(r => r.Method == method && r.Path.Contains(path));
        /// <summary>等它照假遊戲現在的樣子看過一輪：先問打了多久，再看自己（activeplayer）或名單（playerlist）。不要改成等幾秒，電腦忙的時候一輪會拖很久。</summary>
        public async Task LookedAsync(string at)
        {
            var before = Mock.Requests.Count;
            await Wait(() => Mock.Requests.Skip(before).SkipWhile(r => !r.Path.EndsWith("/gamestats")).Any(r => r.Path.EndsWith("/" + at)), "看過一輪");
            await Task.Delay(500);   // 送到、算完
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            await Mock.DisposeAsync();
        }
    }

    internal static async Task Wait(Func<bool> ok, string what, double seconds = 25)
    {
        for (var clock = Stopwatch.StartNew(); !ok(); await Task.Delay(20))
            if (clock.Elapsed.TotalSeconds > seconds) throw new CheckFailed($"等了 {seconds} 秒還沒有「{what}」");
    }

    static async Task<bool> Cancelled(Task task)
    {
        try { await task; return false; }
        catch (OperationCanceledException) { return true; }
    }

    static string Dump(object? value) => JsonSerializer.Serialize(value, Json.Options);

    // ───────────── 完整走一輪（好幾項測試共用同一次結果） ─────────────

    sealed record Tour(List<GameSnapshot> Snapshots, List<AugmentMoment> Moments, List<HistoryResult> Histories, MatchRecord? Final, List<MockRequest> Requests, string LogText);
    static readonly Lazy<Task<Tour>> OneTour = new(RunTourAsync);

    static async Task<Tour> RunTourAsync()
    {
        var log = new ConcurrentQueue<string>();
        var before = Log.Echo;
        Log.Echo = log.Enqueue;
        try
        {
            await using var rig = new Rig(new() { Password = "SECRET-PASSWORD", Token = "SECRET-TOKEN" }, new() { AutoAccept = true });
            var (client, histories, asked, asking) = (rig.Client, new ConcurrentQueue<HistoryResult>(), new ConcurrentDictionary<string, bool>(), new ConcurrentBag<Task>());
            // 和正式流程一樣：選角與載入時，每看到一個人就查他的戰績
            client.Changed += s =>
            {
                if (s.Phase is not (GamePhase.Select or GamePhase.Loading)) return;
                foreach (var p in s.Players)
                    if (p.Puuid is { } id && asked.TryAdd(id, true)) asking.Add(Task.Run(async () => histories.Enqueue(await client.History.GetRecentAsync(id))));
            };
            client.Start();
            await rig.Until(s => s.Phase == GamePhase.Idle, "連上");
            await Script.FullAsync(rig.Mock, TimeSpan.FromSeconds(1.5), _ => { });
            foreach (var task in asking) await Cancelled(task);
            var final = await client.History.GetMatchAsync(9900000500);
            histories.Enqueue(await client.History.GetRecentAsync(Me));
            return new([.. rig.Seen], [.. rig.Moments], [.. histories], final, [.. rig.Mock.Requests], string.Join('\n', log));
        }
        finally { Log.Echo = before; }
    }

    [Test("完整走一輪：階段順序正確，內容沒變就不通知", Together = "走一輪")]
    public static async Task FullRound()
    {
        var tour = await OneTour.Value;
        var phases = new List<GamePhase>();
        foreach (var s in tour.Snapshots) if (phases.Count == 0 || phases[^1] != s.Phase) phases.Add(s.Phase);
        Check.Equal("Idle Lobby Queue Ready Select Loading Game Ended Lobby", string.Join(' ', phases));
        for (var i = 1; i < tour.Snapshots.Count; i++) Check.True(Dump(tour.Snapshots[i - 1]) != Dump(tour.Snapshots[i]), $"第 {i} 次通知和前一次一樣");
        Check.True(tour.Snapshots.Count < 40, $"通知次數太多：{tour.Snapshots.Count}");
        Check.Equal(0, tour.Requests.Count(r => r.Path == Accept), "接受是按客戶端的按鈕，不送介面");
    }

    [Test("完整走一輪：每個階段的內容", Together = "走一輪")]
    public static async Task RoundContent()
    {
        var tour = await OneTour.Value;
        GameSnapshot Last(GamePhase phase) => tour.Snapshots.Last(s => s.Phase == phase);

        var queue = Last(GamePhase.Queue);
        Check.Equal((2400, true, 2), (queue.QueueId, queue.Supported, queue.Players.Count), "排隊");
        Check.True(queue.Players[0].Me && queue.Players.All(p => p.PremadeId == 1));

        var pick = tour.Snapshots.First(s => s.Phase == GamePhase.Select && s.Players.Count > 0);
        Check.Equal((0, false, 5), (pick.MyChampionId, pick.MyPickLocked, pick.Players.Count), "選卡片");
        var select = Last(GamePhase.Select);
        Check.Equal((157, true, 5, 9900000500L), (select.MyChampionId, select.MyPickLocked, select.Players.Count, select.GameId), "選角倒數");
        Check.Equal("16,63,45", string.Join(',', select.Bench));
        Check.Equal("1,1,0,0,0", string.Join(',', select.Players.Select(p => p.PremadeId)), "選角時只知道自己這組");

        var loading = Last(GamePhase.Loading);
        Check.Equal((10, 2, "blue", true), (loading.Players.Count, loading.MapId ?? 0, loading.MySide!, loading.Supported), "載入");
        Check.Equal("1,1,2,2,3,4,4,4,5,6", string.Join(',', loading.Players.Select(p => p.PremadeId)));
        Check.Equal(5, loading.Players.Count(p => p.Mine));
        Check.Equal("0,1,2,3,4,5,6,7,8,9", string.Join(',', loading.Players.Select(p => p.Slot)));

        var result = Check.NotNull(tour.Final);
        Check.Equal((9900000500L, 2400, 10, true, 1082), (result.GameId, result.QueueId, result.Players.Count, result.Counts, result.DurationSec));
        Check.Equal((7, 4, 9, false, true), (result.Players[0].Kills, result.Players[0].Deaths, result.Players[0].Assists, result.Players[0].Win, result.Players[0].Blue));
        Check.Equal(4, result.Players[0].Augments.Count);

        Check.True(tour.Moments.First() is { Stage: 1, ShouldLook: true }, "一開打就該看第 1 次海克斯");
        Check.True(!tour.Moments.Last().ShouldLook, "離開對局後不再看畫面");
    }

    [Test("隱藏的玩家：puuid 與名字一定是 null，哨兵名字不出現在任何地方", Together = "走一輪")]
    public static async Task HiddenPlayers()
    {
        var tour = await OneTour.Value;
        foreach (var s in tour.Snapshots)
            foreach (var p in s.Players.Where(p => p.Hidden)) Check.True(p is { Puuid: null, Name: null, Tag: null });
        Check.True(tour.Snapshots.Where(s => s.Phase is GamePhase.Loading or GamePhase.Game or GamePhase.Ended).All(s => s.Players[4] is { Hidden: true, ChampionId: 22 }), "5 號要標成隱藏");
        Check.Equal("", Check.NotNull(tour.Final).Players.Single(p => p.ChampionId == 22).Puuid, "打完後的完整紀錄也要遮住");
        Check.True(tour.Final is { Counts: true, Players.Count: 10 }, "遮住之後仍可以算分");
        Check.True(tour.Histories.Last().Matches.Any(m => m.GameId == 9900000500), "清單裡要有剛打完那局，才驗得到遮蔽");
        foreach (var secret in new[] { Sentinel, HiddenId, Obfuscated })
        {
            Check.True(!Dump(tour.Snapshots).Contains(secret), "快照");
            Check.True(!Dump(tour.Final).Contains(secret), "單局紀錄");
            Check.True(!Dump(tour.Histories).Contains(secret), "戰績清單");
            Check.True(!tour.Requests.Any(r => (r.Path + r.Query).Contains(secret)), "請求");
        }
    }

    [Test("隱藏的玩家：載入名單忽然帶出識別碼也不採用；中途關掉程式再開仍記得要遮")]
    public static async Task HiddenStaysHidden()
    {
        await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.Tweak = (path, json) =>
        {
            if (path != SessionPath || json["gameData"]!["teamOne"] is not JsonArray { Count: 5 } team) return;
            team[4]!["puuid"] = HiddenId;
            team[4]!.AsObject().Remove("nameVisibilityType");
        });
        await rig.Mock.FinishPicksAsync();
        await rig.Until(s => s.Players.Count == 5 && s.MyPickLocked, "選角名單");
        await rig.Mock.SetPhaseAsync("InProgress");
        await rig.Until(s => s.Players.Count == 10, "10 人名單");
        Check.True(rig.Client.Current.Players[4] is { Hidden: true, Puuid: null }, "5 號");
        await rig.Client.DisposeAsync();

        // 最後一刻換了英雄，也要認得出是同一格
        var data = JsonSerializer.Deserialize<JsonNode>(Fixtures.Bytes("lcu/gameflow-session.inprogress.json"))!["gameData"]!;
        (data["teamOne"]![4]!["puuid"], data["teamOne"]![4]!["nameVisibilityType"], data["teamOne"]![4]!["championId"]) = (HiddenId, "", 16);
        var select = Roster.FromSelect(JsonSerializer.Deserialize<JsonElement>(Fixtures.Bytes("lcu/champ-select-session.json")), []);
        var players = Roster.FromGame(JsonSerializer.SerializeToElement(data), Me, select);
        Check.True(players[4] is { Hidden: true, Puuid: null, ChampionId: 16 } && players.Count(p => p.Hidden) == 1, "只有 5 號隱藏");
        // 中途才啟動、沒看過選角：只靠名單自己的標記，標了 HIDDEN 就算帶著識別碼也不採用
        data["teamTwo"]![0]!["nameVisibilityType"] = "HIDDEN";
        data["teamTwo"]![1]!["puuid"] = "00000000-0000-0000-0000-000000000000";
        data["teamOne"]![4]!["puuid"] = "";
        var fresh = Roster.FromGame(JsonSerializer.SerializeToElement(data), Me, []);
        Check.Equal("4,5,6", string.Join(',', fresh.Where(p => p is { Hidden: true, Puuid: null, Name: null }).Select(p => p.Slot)), "三種隱藏方式");
        Check.Equal(3, fresh.Count(p => p.Hidden));

        await rig.Mock.SetPhaseAsync("WaitingForStats");
        await using var later = new GameClient(new FakeSettings(new()), rig.Mock.Options);
        later.Start();
        await Wait(() => later.Current.Phase == GamePhase.Ended, "重開後連上");
        var recent = await later.History.GetRecentAsync(Me);
        Check.True(recent.Matches.Any(m => m.GameId == 9900000500) && !Dump(recent).Contains(Sentinel), "重開後查歷史");
    }

    [Test("隱藏的玩家：客戶端把他從隊伍名單整個拿掉時，用英雄補回那一格；不讀他的識別碼，分不出哪一隊就不補")]
    public static void RosterDropped()
    {
        JsonNode Game() => JsonSerializer.Deserialize<JsonNode>(Fixtures.Bytes("lcu/gameflow-session.inprogress.json"))!["gameData"]!;
        var full = Roster.FromGame(JsonSerializer.SerializeToElement(Game()), Me, []);
        IReadOnlyList<RosterPlayer> Without(int[] gone, IReadOnlyList<RosterPlayer> before, Action<JsonNode>? change = null)
        {
            var data = Game();
            data["playerChampionSelections"] = new JsonArray([.. full.Select(p => (JsonNode)new JsonObject { ["championId"] = p.ChampionId, ["puuid"] = HiddenId })]);
            foreach (var slot in gone.OrderDescending()) data[slot < 5 ? "teamOne" : "teamTwo"]!.AsArray().RemoveAt(slot % 5);
            change?.Invoke(data);
            return Roster.FromGame(JsonSerializer.SerializeToElement(data), Me, before);
        }
        void Same(int[] gone, IReadOnlyList<RosterPlayer> got, string why)
        {
            Check.True(!Dump(got).Contains(HiddenId), why + "：沒有識別碼");
            Check.Equal("0,1,2,3,4,5,6,7,8,9", string.Join(',', got.Select(p => p.Slot)), why);
            foreach (var mine in new[] { true, false })
                Check.Equal(string.Join(',', full.Where(p => p.Mine == mine).Select(p => p.ChampionId).Order()), string.Join(',', got.Where(p => p.Mine == mine).Select(p => p.ChampionId).Order()), why + "：各隊的英雄");
            foreach (var slot in gone) Check.True(got.Single(p => p.ChampionId == full[slot].ChampionId) is { Hidden: true, Puuid: null, Name: null, Tag: null, Me: false }, why + "：標成隱藏");
        }
        var select = full.Where(p => p.Mine).ToList();
        Same([7], Without([7], []), "對面少一位");
        Same([3], Without([3], []), "隊友少一位，中途才開");
        Same([6, 8], Without([6, 8], []), "對面少兩位");
        Same([3, 8], Without([3, 8], select), "兩隊各少一位");
        Check.Equal(8, Without([3, 8], []).Count, "兩隊都少又沒看過選角，分不出來");
        Check.Equal(9, Without([7], [], d => d["playerChampionSelections"]!.AsArray().RemoveAt(0)).Count, "英雄清單自己也不完整");
        Check.Equal(9, Without([7], [], d => d["playerChampionSelections"]![0]!["championId"] = 0).Count, "英雄還沒填");
    }

    [Test("隱藏的玩家：從名單消失的人很快就補上，打完也照樣遮；只是還沒填的人，晚一點會換成真的")]
    public static async Task RosterDroppedLive()
    {
        foreach (var late in new[] { false, true })
        {
            var asked = 0;
            var game = 9900000700 + (late ? 1 : 0); // 要遮誰是照場次編號存檔的，不可以和別的測試共用
            await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.Tweak = (path, json) =>
            {
                if (path != SessionPath || json["gameData"]?["teamTwo"] is not JsonArray { Count: 5 } enemies) return;
                json["gameData"]!["gameId"] = game;
                var all = json["gameData"]!["teamOne"]!.AsArray().Concat(enemies).Select(p => (int)p!["championId"]!);
                json["gameData"]!["playerChampionSelections"] = new JsonArray([.. all.Select(id => (JsonNode)new JsonObject { ["championId"] = id, ["puuid"] = HiddenId })]);
                if (++asked == 1 || !late) enemies.RemoveAt(2);
            });
            await rig.Mock.FinishPicksAsync();
            await rig.Until(s => s.Players.Count == 5 && s.MyPickLocked, "選角名單");
            await rig.Mock.SetPhaseAsync("InProgress");
            await rig.Until(s => s.Players.Count == 10, "馬上就有 10 人");
            if (late) await rig.Until(s => s.Players.Count(p => !p.Mine && p.Hidden) == 0, "晚一點填好，換成真的");
            else
            {
                var gone = rig.Client.Current.Players.Single(p => !p.Mine && p.Hidden);
                await Wait(() => ((MatchHistory)rig.Client.History).HiddenIn(game)?.Contains(gone.ChampionId) == true, "記下來，打完要遮");
                Check.True(!Dump(rig.Client.Current).Contains(HiddenId), "沒有識別碼");
            }
        }
    }

    [Test("隱藏的玩家：載入畫面時重開還是不顯示；對面的識別碼晚一點才填，補得上來，不會整場都當成隱藏")]
    public static async Task RosterFillsLate()
    {
        var asked = 0;
        await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.Tweak = (path, json) =>
        {
            if (path != SessionPath || json["gameData"]?["teamOne"] is not JsonArray { Count: 5 } mine || json["gameData"]!["teamTwo"] is not JsonArray { Count: 5 } enemies) return;
            mine[4]!["puuid"] = HiddenId; // 隱藏的隊友忽然帶出識別碼
            mine[4]!.AsObject().Remove("nameVisibilityType");
            if (++asked == 1) foreach (var p in enemies) p!["puuid"] = "";
        });
        await rig.Mock.FinishPicksAsync();
        await rig.Until(s => s.Players.Count == 5 && s.MyPickLocked, "選角名單");
        await rig.Mock.SetPhaseAsync("InProgress");
        await rig.Until(s => s.Players.Count(p => !p.Mine && !p.Hidden) == 5, "對面五個人都補上");
        Check.True(rig.Client.Current.Players[4] is { Hidden: true, Puuid: null }, "隊友照樣隱藏");

        await using var again = new GameClient(new FakeSettings(new()), rig.Mock.Options);
        again.Start();
        await Wait(() => again.Current.Players.Count == 10, "重開後的名單");
        Check.Equal("4", string.Join(',', again.Current.Players.Where(p => p.Hidden).Select(p => p.Slot)), "重開後，隱藏的還是只有那一位");
    }

    [Test("選角名單：看得出誰還在挑；全部選定之後沒有人在挑")]
    public static void WhoIsPicking()
    {
        static string Cells(string file, Action<JsonNode>? change = null)
        {
            var session = JsonSerializer.Deserialize<JsonNode>(Fixtures.Bytes($"lcu/{file}.json"))!;
            change?.Invoke(session);
            return string.Join(',', Roster.FromSelect(JsonSerializer.SerializeToElement(session), []).Where(p => p.Picking).Select(p => p.Slot));
        }
        Check.Equal("0", Cells("champ-select-session.pick"), "只剩第一位還沒選定");
        Check.Equal("0,3", Cells("champ-select-session.pick", s => s["actions"]![0]![3]!["completed"] = false));
        Check.Equal("", Cells("champ-select-session"), "全部選定");
        Check.Equal("", Cells("champ-select-session", s => s["actions"]![0]![3]!["completed"] = false), "已經到最後階段，沒標完成也算選定");
        Check.Equal("", Cells("champ-select-session.pick", s => s.AsObject().Remove("actions")), "客戶端沒給動作時當作都選定");
    }

    [Test("紀錄檔裡沒有密碼、權杖、puuid 與名字", Together = "走一輪")]
    public static async Task LogIsClean()
    {
        var tour = await OneTour.Value;
        Check.True(tour.LogText.Contains("遊戲階段：對局中"), "紀錄應該有內容");
        using var roster = JsonDocument.Parse(Fixtures.Bytes("lcu/players.json"));
        var names = roster.RootElement.GetProperty("players").EnumerateArray().Select(p => p.GetProperty("gameName").GetString()!);
        var file = File.ReadAllText(Path.Combine(Paths.Logs, "frostline.log"));
        foreach (var secret in names.Concat(["SECRET", "FAKE", "f057c0de", Convert.ToBase64String("riot:SECRET-PASSWORD"u8)]))
            Check.True(!tour.LogText.Contains(secret) && !file.Contains(secret), $"紀錄檔出現了「{secret}」");
        Check.True(!new ClientOptions(new("http://127.0.0.1:1"), "SECRET").ToString().Contains("SECRET"));
    }

    [Test("寫紀錄不可以帶例外的文字：它可能夾著網址與玩家編號，只記種類和發生的位置")]
    public static void LogNeverQuotesExceptions()
    {
        List<string> bad = [], lines = [];
        var seen = 0;
        foreach (var part in (string[])["Frostline.Core", "Frostline.App"])
            foreach (var file in Directory.GetFiles(Path.Combine(Fixtures.Root, "app", part), "*.cs", SearchOption.AllDirectories))
                foreach (var line in File.ReadAllLines(file))
                {
                    if (line.Contains("Log.Warn(")) seen++;
                    if (QuotesException().IsMatch(line)) bad.Add($"{Path.GetFileName(file)}：{line.Trim()}");
                }
        Check.True(bad.Count == 0 && seen > 20, $"看了 {seen} 處\n" + string.Join('\n', bad));
        Check.True(QuotesException().IsMatch("""Log.Warn($"{e.Message}");""") && QuotesException().IsMatch("""Log.Info($"壞了 {ex}");"""), "這個檢查本身要有用");

        var before = Log.Echo;
        Log.Echo = lines.Add;
        try { throw new IOException("祕密"); }
        catch (IOException e) { Log.Warn("壞了", e); }
        finally { Log.Echo = before; }
        Check.True(lines is [var only] && only.Contains("壞了：IOException") && only.Contains(nameof(LogNeverQuotesExceptions)) && !only.Contains("祕密"), string.Join('\n', lines));
    }
    static System.Text.RegularExpressions.Regex QuotesException() => new(@"Log\.\w+\(.*(\.Message|\{(e|ex|error|exception)\})");

    // ───────────── 階段與名單 ─────────────

    [Test("經典風（2450）的 gameMode 也是 KIWI，但 Supported 是 false，也不追海克斯")]
    public static async Task ClassicIsNotSupported()
    {
        await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.Tweak = (path, json) =>
        {
            if (path == SelectPath) json["queueId"] = 2450;
            if (path == SessionPath) json["gameData"]!["queue"]!["id"] = 2450;
        });
        await rig.Until(s => s.QueueId == 2450, "選角");
        Check.True(!rig.Client.Current.Supported);
        await rig.Mock.SetPhaseAsync("InProgress");
        rig.Mock.Game = (3, false, 5);
        await rig.Until(s => s.Phase == GamePhase.Game && s.Players.Count == 10, "對局中");
        await Task.Delay(1500);
        Check.True(!rig.Client.Current.Supported);
        Check.Equal(0, rig.Moments.Count, "海克斯通知");
        Check.True(rig.Count("activeplayer") <= 1 && rig.Count("playerlist") <= 1 && rig.Client.Current.Worn.Count == 0, "只有核對陣營那一次，也不看身上的裝備");
    }

    [Test("中途才啟動：載入中、對局中都接得上；對局中不會先經過載入，也不送戰績請求")]
    public static async Task StartMidGame()
    {
        await using var loading = await Rig.AtAsync("InProgress");
        await loading.Until(s => s.Phase == GamePhase.Loading && s.Players.Count == 10 && s.Supported, "載入中接上");

        await using var game = await Rig.AtAsync("InProgress", prepare: m => m.Game = (12, false, 700));
        await game.Until(s => s.Phase == GamePhase.Game && s.Players.Count == 10, "對局中接上");
        Check.True(game.Seen.All(s => s.Phase == GamePhase.Game), "不該出現載入");
        Check.True(await Cancelled(game.Client.History.GetRecentAsync(Me)));
        await Wait(() => !game.Moments.IsEmpty, "看過一次");
        await Task.Delay(1200);
        Check.True(game.Moments.All(m => !m.ShouldLook), "之前的海克斯看不到，不補看");
        game.Mock.Game = (15, true, 900);
        await Wait(() => game.Moments.Any(m => m is { Stage: 4, ShouldLook: true }), "15 級陣亡時看第 4 次");

        await loading.Mock.SetPhaseAsync("Reconnect");
        await loading.Until(s => s.Phase == GamePhase.Game, "斷線可重連也算對局中");
    }

    [Test("中途才啟動：結算、選角也接得上；沒看過的階段當作待機")]
    public static async Task StartElsewhere()
    {
        await using var ended = await Rig.AtAsync("EndOfGame");
        await ended.Until(s => s.Phase == GamePhase.Ended && s.GameId == 9900000500 && s.Players.Count == 10, "結算");
        await using var select = await Rig.AtAsync("ChampSelect");
        await select.Until(s => s.Phase == GamePhase.Select && s.Players.Count == 5, "選角");
        await select.Mock.SetPhaseAsync("SomethingNew");
        await select.Until(s => s.Phase == GamePhase.Idle && s.Players.Count == 0, "沒看過的階段");
    }

    [Test("有人離開選角：隊友資料清掉，回到排隊只剩自己這組")]
    public static async Task Dodge()
    {
        await using var rig = await Rig.AtAsync("Lobby");
        await rig.Until(s => s.Players.Count == 2, "大廳");
        await rig.Mock.SetPhaseAsync("ChampSelect");
        await rig.Until(s => s.Players.Count == 5, "選角");
        Check.Equal(2, rig.Mock.Subscriptions.Count, "選角時多訂一個事件");
        await rig.Mock.SetPhaseAsync("Matchmaking");
        await rig.Until(s => s.Phase == GamePhase.Queue, "回到排隊");
        Check.Equal((2, 0, 0L, 0, 0), (rig.Client.Current.Players.Count, rig.Client.Current.MyChampionId, rig.Client.Current.GameId, rig.Client.Current.Bench.Count, rig.Client.Current.Cards.Count));
        await Wait(() => rig.Mock.Subscriptions.Count == 1, "選角事件要退訂");
    }

    [Test("選角事件收不到時，2 秒保底一次也會更新")]
    public static async Task SelectFallback()
    {
        await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.MuteSelectEvents = true);
        await rig.Until(s => s.Players.Count == 5, "進場讀一次");
        await rig.Mock.FinishPicksAsync();
        await rig.Until(s => s.MyChampionId == 157 && s.Bench.Count == 3, "保底更新", 3);
    }

    [Test("選角：問到一半有新的事件進來，晚到的舊回覆不會把候補席和手上的英雄蓋回去；之後照樣每 2 秒保底")]
    public static async Task SelectLateReply()
    {
        using var release = new ManualResetEventSlim();
        int hold = 0, emptied = 0;
        await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.Tweak = (path, json) =>
        {
            if (path != SelectPath) return;
            if (Interlocked.CompareExchange(ref hold, 2, 1) == 1) release.Wait(4000); // 內容是現在的，等一下才送到
            if (emptied == 1) json["benchChampions"]!.AsArray().Clear();
        });
        await rig.Until(s => s.Cards.Count == 3 && s.Players.Count == 5, "選卡片");
        static string Now(GameSnapshot s) => $"{s.MyChampionId}：{string.Join(',', s.Bench)}";
        hold = 1;
        await Wait(() => hold == 2, "下一次輪詢", 4);
        await rig.Mock.FinishPicksAsync();
        await rig.Until(s => s.MyPickLocked && s.Bench.Count == 3, "事件先到", 2);
        var want = Now(rig.Client.Current);
        rig.Seen.Clear();
        release.Set();
        await Task.Delay(500);
        Check.Equal(want, Now(rig.Client.Current));
        Check.True(rig.Seen.All(s => Now(s) == want), "中間也沒有退回去過");

        emptied = 1;
        await rig.Until(s => s.Bench.Count == 0, "保底更新", 5);
    }

    static string Cards(GameSnapshot s) => string.Join(',', s.Cards);

    [Test("在大廳裡改成別的模式再開始，不會說成大混戰；選角那份沒寫模式時，用這一場寫的")]
    public static async Task ModeChangedInLobby()
    {
        foreach (var written in (int[])[2450, 0])
        {
            var changed = false;
            await using var rig = await Rig.AtAsync("Lobby", prepare: m => m.Tweak = (path, json) =>
            {
                if (path == SelectPath) json["queueId"] = written;
                if (path == SessionPath && changed) json["gameData"]!["queue"]!["id"] = 2450;
            });
            await rig.Until(s => s is { Phase: GamePhase.Lobby, QueueId: 2400, Supported: true }, "大廳");
            changed = true;
            await rig.Mock.SetPhaseAsync("ChampSelect");
            await rig.Until(s => s.Phase == GamePhase.Select && s.Players.Count == 5, "選角");
            await Task.Delay(300);
            Check.Equal((2450, false), (rig.Client.Current.QueueId, rig.Client.Current.Supported), $"選角那份寫 {written}");
        }
        foreach (var queue in (int[])[2400, 2401, 2403, 2405]) Check.True(Modes.IsMayhem(queue) && Modes.Shows(queue), $"{queue}");
        Check.True(!Modes.Shows(2450) && !Modes.Shows(450) && !Modes.Shows(0));
    }

    [Test("自己開的大混戰自訂房：選角照樣有卡片可以標評級，但打完不計入戰績")]
    public static async Task CustomRoom()
    {
        await using var rig = await Rig.AtAsync("Lobby", prepare: m => m.Tweak = (path, json) =>
        {
            if (path == SelectPath) json["queueId"] = 3270;
            if (path == SessionPath) json["gameData"]!["queue"]!["id"] = 3270;
        });
        await rig.Mock.SetPhaseAsync("ChampSelect");
        await rig.Until(s => s is { Phase: GamePhase.Select, QueueId: 3270, Supported: true, Cards.Count: > 0 }, "選角");
        Check.True(!Modes.IsMayhem(3270) && !MatchParser.CanCount(3270, 1200, 10, false), "不計入");
    }

    [Test("開局卡片：照畫面由左到右，第三張（幸運卡）在中間；選定前每 2 秒重問；自己選定就清空，隊友還在選也一樣，之後變成候補席")]
    public static async Task CardsUntilPicked()
    {
        foreach (var (count, want) in new[] { (2, "157,24"), (3, "157,11,24") })
        {
            var picked = false;
            await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.Tweak = (path, json) =>
            {
                if (path == CardsPath && count == 2) json.AsArray().RemoveAt(2);
                if (path == SelectPath && picked) (json["actions"]![0]![0]!["completed"], json["myTeam"]![0]!["championId"]) = (true, 157);
            });
            await rig.Until(s => s.Cards.Count > 0, "卡片", 3);
            Check.Equal(want, Cards(rig.Client.Current));
            await Wait(() => rig.Count(CardsPath) > 1, "再問一次");
            await Task.Delay(300);
            Check.Equal(want, Cards(rig.Client.Current), "還沒選定就一直在");
            var at = rig.Mock.Requests.Where(r => r.Path == CardsPath).Select(r => r.At).ToList();
            Check.True(at.Zip(at.Skip(1)).All(p => p.Second - p.First > TimeSpan.FromSeconds(1.7)), "每 2 秒一次");

            picked = true;   // 階段還是 BAN_PICK，客戶端的卡片清單也還回舊的
            await rig.Until(s => s.MyChampionId == 157, "選定", 3);
            Check.True(rig.Client.Current is { Cards.Count: 0, MyPickLocked: false }, "選定就清空");
            var asked = rig.Count(CardsPath);
            await rig.Mock.FinishPicksAsync();
            await rig.Until(s => s.Bench.Count == 3, "候補席", 3);
            await Task.Delay(2200);
            Check.Equal((0, asked), (rig.Client.Current.Cards.Count, rig.Count(CardsPath)), "選完不再問也不再出現");
        }
    }

    [Test("開局卡片：客戶端一開始給上一場的，換成這一場的就跟著換；之後忽然問不到，留著手上的")]
    public static async Task CardsCorrected()
    {
        int[] now = [54, 99];
        await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.Tweak = (path, json) =>
        {
            if (path != CardsPath) return;
            json.AsArray().Clear();
            foreach (var id in now) json.AsArray().Add(id);
        });
        await rig.Until(s => Cards(s) == "54,99", "一開始", 3);
        now = [157, 24, 11];
        await rig.Until(s => Cards(s) == "157,11,24", "換成這一場的", 3);
        now = [];
        rig.Seen.Clear();
        await Task.Delay(2500);
        Check.Equal(("157,11,24", 0), (Cards(rig.Client.Current), rig.Seen.Count(s => s.Cards.Count == 0)));
    }

    [Test("開局卡片：一開始讀不到，2 秒後再試；中途才啟動、已經選完的不問第二次")]
    public static async Task CardsRetry()
    {
        await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.Fail(CardsPath, 404, times: 1));
        await rig.Until(s => s.Players.Count == 5, "名單");
        Check.Equal(0, rig.Client.Current.Cards.Count, "還沒拿到是空的，其他照樣更新");
        await rig.Until(s => s.Cards.Count == 3, "再試一次", 3);
        Check.Equal(2, rig.Count(CardsPath));

        await using var late = new Rig(new());
        await late.Mock.SetPhaseAsync("ChampSelect");
        await late.Mock.FinishPicksAsync();
        late.Mock.Fail(CardsPath, 404);
        late.Client.Start();
        await late.Until(s => s.Bench.Count == 3, "候補席");
        await Task.Delay(2500);
        Check.Equal((0, 1), (late.Client.Current.Cards.Count, late.Count(CardsPath)));
    }

    [Test("開局卡片：進入載入就清空；下一局拿到新的之前是空的，不會先出現上一局的")]
    public static async Task CardsNextRound()
    {
        var second = false;
        await using var rig = await Rig.AtAsync("ChampSelect", prepare: m => m.Tweak = (path, json) =>
        {
            if (path != CardsPath || !second) return;
            json.AsArray().Clear();
            foreach (var id in (int[])[22, 99]) json.AsArray().Add(id);
        });
        await rig.Until(s => s.Cards.Count == 3, "第一局的卡片", 3);
        await rig.Mock.SetPhaseAsync("GameStart");   // 時間到被系統選走，沒看到自己選定
        await rig.Until(s => s.Phase == GamePhase.Loading, "載入");
        Check.Equal(0, rig.Client.Current.Cards.Count);

        second = true;
        await rig.Mock.SetPhaseAsync("Lobby");
        await rig.Until(s => s.Phase == GamePhase.Lobby, "大廳");
        rig.Seen.Clear();
        rig.Mock.Fail(CardsPath, 404, times: 1);
        await rig.Mock.SetPhaseAsync("ChampSelect");
        await rig.Until(s => s.Cards.Count > 0, "第二局的卡片", 4);
        Check.True(rig.Seen.All(s => Cards(s) is "" or "22,99") && Cards(rig.Client.Current) == "22,99", "只有這一局的");

        await rig.Mock.FinishPicksAsync();
        await rig.Until(s => s is { MyPickLocked: true, Cards.Count: 0 }, "選完");
        await rig.Mock.SetPhaseAsync("Matchmaking");
        await rig.Until(s => s.Phase == GamePhase.Queue, "有人離開");
        await rig.Mock.SetPhaseAsync("ChampSelect");
        await rig.Until(s => Cards(s) == "22,99", "上一局選定過，這一局照樣要有卡片", 3);
    }

    [Test("一起排的組號：全部同一個值或超過 5 人同值就當沒有")]
    public static async Task PremadeIds()
    {
        static async Task<string> With(Func<int, int> id)
        {
            await using var rig = await Rig.AtAsync("InProgress", prepare: m => m.Tweak = (path, json) =>
            {
                if (path != SessionPath) return;
                var all = json["gameData"]!["teamOne"]!.AsArray().Concat(json["gameData"]!["teamTwo"]!.AsArray()).ToList();
                for (var i = 0; i < all.Count; i++) all[i]!["teamParticipantId"] = id(i);
            });
            await rig.Until(s => s.Players.Count == 10, "名單");
            return string.Join(',', rig.Client.Current.Players.Select(p => p.PremadeId));
        }
        Check.Equal("0,0,0,0,0,0,0,0,0,0", await With(_ => 7), "全部同值");
        Check.Equal("0,0,0,0,0,0,0,0,0,0", await With(i => i < 6 ? 1 : i), "6 人同值");
        Check.Equal("3,3,0,0,0,0,0,0,0,0", await With(i => i < 2 ? 3 : 0), "只填了一組，0 是沒填");
    }

    [Test("地圖：兩個欄位都讀；認不得或沒有欄位時不猜")]
    public static async Task Maps()
    {
        static async Task<int?> With(string? map, string? asset)
        {
            await using var rig = await Rig.AtAsync("InProgress", prepare: m => m.Tweak = (path, json) =>
            {
                if (path != SessionPath) return;
                json["map"]!["gameMutator"] = map;
                json["gameData"]!["queue"]!["assetMutator"] = asset;
            });
            await rig.Until(s => s.Players.Count == 10, "名單");
            return rig.Client.Current.MapId;
        }
        Check.Equal(3, await With("", "mapskin_ha_bilgewater"));
        Check.Equal(1, await With("", ""));
        Check.Equal(null, await With("mapskin_new", ""));
        Check.Equal(null, await With(null, null));
    }

    [Test("名字：對手的從查到的戰績補上，沒有戰績的人改問客戶端")]
    public static async Task Names()
    {
        await using var rig = await Rig.AtAsync("InProgress");
        await rig.Until(s => s.Players.Count == 10, "名單");
        Check.Equal(null, rig.Client.Current.Players[5].Name, "名單本身沒有名字");
        await rig.Client.History.GetRecentAsync(Player(6));
        await rig.Until(s => s.Players[5].Name == "三連骰大師傅", "從戰績補上");
        Check.Equal(0, rig.Count("/lol-summoner/v2/"), "戰績有名字就不用再問");
        Check.Equal(HistoryStatus.Empty, (await rig.Client.History.GetRecentAsync(Player(10))).Status);
        await rig.Until(s => s.Players[9].Name == "剛裝好遊戲", "問客戶端補上");
    }

    [Test("陣營：開打後用局內介面核對，和名單順序的慣例不同時以局內為準")]
    public static async Task SideIsVerified()
    {
        await using var rig = await Rig.AtAsync("InProgress", prepare: m => m.Tweak = (path, json) =>
        {
            if (path != SessionPath) return;
            var data = json["gameData"]!;
            (data["teamOne"], data["teamTwo"]) = (data["teamTwo"]!.DeepClone(), data["teamOne"]!.DeepClone());
        });
        await rig.Until(s => s.Players.Count == 10, "名單");
        Check.Equal("red", rig.Client.Current.MySide);
        Check.True(rig.Client.Current.Players.Where(p => p.Mine).All(p => p.Slot >= 5), "自己這隊看自己在哪裡，不看順序");
        rig.Mock.Game = (3, false, 1);
        await rig.Until(s => s.Phase == GamePhase.Game && s.MySide == "blue", "局內介面說是藍方");
    }

    // ───────────── 海克斯時機 ─────────────

    [Test("海克斯時機：開場、陣亡中、剛復活都要看；待選次數照 7、11、15 級另外算")]
    public static void AugmentTiming()
    {
        var t = new AugmentTracker();
        Check.True(!t.Moment.ShouldLook && !t.Moment.Pending, "還沒看過等級");
        t.Observe(3, false, 5);
        Check.Equal(new AugmentMoment(1, 3, true, true), t.Moment, "開場");
        t.MarkPicked();
        t.MarkPicked(); // 多按一次不會提前扣掉還沒開放的
        Check.Equal(new AugmentMoment(2, 3, false, true), t.Moment, "選完開場，但開場 120 秒內可能多送一次");
        t.Observe(4, false, 119);
        Check.True(t.Moment.ShouldLook, "119 秒");
        t.Observe(4, false, 120);
        Check.Equal(new AugmentMoment(2, 4, false, false), t.Moment, "120 秒");
        t.Observe(7, false, 300);
        Check.Equal(new AugmentMoment(2, 7, true, false), t.Moment, "7 級活著");
        t.Observe(11, true, 500);
        Check.True(t.Moment == new AugmentMoment(2, 11, true, true) && t.Pending == 2, "11 級才陣亡，要連選兩次");
        t.MarkPicked();
        t.Observe(11, false, 530);
        Check.Equal(new AugmentMoment(3, 11, true, true), t.Moment, "復活了還有一次沒選");
        t.Observe(11, false, 549);
        Check.True(t.Moment.ShouldLook, "復活 19 秒");
        t.Observe(11, false, 550);
        Check.Equal(new AugmentMoment(3, 11, true, false), t.Moment, "復活 20 秒");
        t.Observe(15, true, 900);
        t.MarkPicked();
        t.MarkPicked();
        Check.Equal(new AugmentMoment(4, 15, false, true), t.Moment, "四次都選完，陣亡時還是要看有沒有多送的");

        var fold = new AugmentTracker();
        fold.Observe(3, false, 5);
        fold.MarkPicked();
        fold.UndoPicked();
        fold.UndoPicked(); // 只能收回一次
        Check.Equal(new AugmentMoment(1, 3, true, true), fold.Moment, "收起面板又打開，還是第 1 次");
        fold.MarkPicked();
        fold.MarkPicked(); // 這次沒有真的加
        fold.UndoPicked();
        Check.Equal(new AugmentMoment(2, 3, false, true), fold.Moment, "沒加過就不能扣");

        var missed = new AugmentTracker();
        missed.Observe(3, false, 5);
        missed.Observe(5, false, 130);
        Check.Equal(new AugmentMoment(2, 5, false, false), missed.Moment, "開場時間過了就當作選完");
        var early = new AugmentTracker();
        early.Observe(3, true, 60);
        early.Observe(3, false, 70);
        early.Observe(3, false, 110);
        Check.True(early.Moment.ShouldLook, "開場就陣亡過，不可以因此提早停");
        var late = new AugmentTracker();
        late.Observe(12, true, 700);
        Check.Equal(new AugmentMoment(4, 12, false, true), late.Moment, "中途啟動：之前的當作選完，陣亡中照看");
    }

    [Test("海克斯時機：接上局內介面，沒有待選時每 4 秒、有待選時每 1 秒")]
    public static async Task AugmentLive()
    {
        await using var rig = await Rig.AtAsync("InProgress");
        rig.Mock.Game = (3, false, 5);
        await Wait(() => rig.Moments.Count == 1, "開場通知");
        Check.Equal(new AugmentMoment(1, 3, true, true), rig.Moments.Last());
        var (fast, clock) = (rig.Count("activeplayer"), Stopwatch.StartNew());
        await Wait(() => rig.Count("activeplayer") >= fast + 4, "一直有在看");
        Check.True(clock.Elapsed.TotalSeconds is > 2.5 and < 10, $"有待選時約每秒一次（看 4 次花了 {clock.Elapsed.TotalSeconds:0.0} 秒）");
        Check.Equal(1, rig.Moments.Count, "沒變化就不通知");
        rig.Client.MarkAugmentPicked();
        await Wait(() => rig.Moments.Last() == new AugmentMoment(2, 3, false, true), "選完就通知", 1);
        await Task.Delay(1200);
        var start = rig.Count("activeplayer");
        await Task.Delay(8000);
        var slow = rig.Count("activeplayer") - start;
        Check.True(slow is >= 1 and <= 3, $"沒有待選時約每 4 秒一次（8 秒內 {slow} 次）");
        rig.Mock.Game = (7, true, 330);
        await Wait(() => rig.Moments.Last() == new AugmentMoment(2, 7, true, true), "7 級陣亡");
        rig.Mock.Game = (7, false, 340);
        await rig.LookedAsync("activeplayer");
        Check.True(rig.Moments.Last().ShouldLook, "剛復活");
        rig.Mock.Game = (7, false, 361);
        await Wait(() => rig.Moments.Last() == new AugmentMoment(2, 7, true, false), "復活超過 20 秒", 3);
        rig.Mock.Game = (7, true, 400);
        await Wait(() => rig.Moments.Last().ShouldLook, "再次陣亡", 3);
        await rig.Mock.SetPhaseAsync("WaitingForStats");
        await rig.Until(s => s.Phase == GamePhase.Ended, "結束");
        Check.True(!rig.Moments.Last().ShouldLook, "對局結束就不用再看");
    }

    [Test("海克斯時機：陣亡那一刻吸到血，血量不是 0，還是要整段都看；活過來才開始倒數 20 秒")]
    public static async Task DeadWithHealth()
    {
        foreach (var (stuck, seconds, why) in ((double, int, string)[])[(157, 3, "血停在很低的地方"), (1210, 6, "血停在很高的地方，最慢 4 秒也要知道")])
        {
            await using var rig = await Rig.AtAsync("InProgress");
            rig.Mock.Tweak = (path, json) => { if (path == "activeplayer") json["championStats"]!["currentHealth"] = stuck; };
            rig.Mock.Game = (3, false, 130);
            await Wait(() => rig.Moments.Count > 0, "接上了");
            rig.Mock.Game = (7, false, 300);
            await Wait(() => rig.Moments.Last() is { Pending: true, ShouldLook: false }, "升到 7 級有得選，但還活著，不看", 6);
            rig.Mock.Game = (7, true, 330);
            await Wait(() => rig.Moments.Last().ShouldLook, why, seconds);
            rig.Mock.Game = (7, true, 380);
            await rig.LookedAsync("activeplayer");
            Check.True(rig.Moments.Last().ShouldLook, $"躺了 50 秒還是要看：{why}");
            rig.Mock.Game = (7, false, 381);
            await rig.LookedAsync("activeplayer");
            Check.True(rig.Moments.Last().ShouldLook, "剛復活");
            rig.Mock.Game = (7, false, 410);
            await Wait(() => !rig.Moments.Last().ShouldLook, "復活超過 20 秒", 3);
        }
    }

    [Test("身上的裝備：約 4 秒看一次，照編號排，不含藥水和飾品；換格子不算有變，讀不到、找不到自己時維持上一次的；評級關掉照樣看，對局頁要用；別的模式不看")]
    public static async Task Worn()
    {
        await using var rig = await Rig.AtAsync("InProgress");
        string Now() => string.Join(',', rig.Client.Current.Worn);
        rig.Mock.Worn = [6657, 3006, 2003];
        rig.Mock.Game = (3, false, 5);
        await rig.Until(s => s.Worn.Count > 0, "看到身上的裝備");
        Check.Equal("3006,6657", Now(), "照編號排，藥水不算");
        var (seen, asked) = (await rig.SeenAsync(), rig.Count("playerlist"));
        rig.Mock.Worn = [3006, 6657];
        await Task.Delay(8500);
        Check.True(seen == rig.Seen.Count, "只換了格子，不通知，卻多了：" + string.Join(" → ", rig.Seen.Skip(seen - 1).Select(Dump)));
        Check.True(rig.Count("playerlist") - asked <= 3, $"有待選的海克斯時也一樣 4 秒一次（8.5 秒內 {rig.Count("playerlist") - asked} 次）");
        await Wait(() => rig.Count("playerlist") - asked >= 2, "一直有在看", 6);
        rig.Mock.Worn = [3006, 6657, 1028, 0, 0, 0, 3340];
        await rig.Until(s => s.Worn.Count == 3, "多了半成品");
        Check.Equal("1028,3006,6657", Now(), "第七格是飾品");

        rig.Mock.Worn = [];
        rig.Mock.Tweak = (path, json) => { if (path == "playerlist") json.AsArray().RemoveAt(0); };
        await Task.Delay(4500);
        Check.Equal("1028,3006,6657", Now(), "名單裡沒有自己，不可以拿到別人的");
        rig.Mock.Tweak = null;
        rig.Mock.Fail("playerlist", 500, 1);
        await Task.Delay(1000);
        await rig.Until(s => s.Worn.Count == 0, "賣光了");
        rig.Store.Update(s => s with { OverlayAugments = false });
        rig.Mock.Worn = [6657];
        await rig.Until(s => s.Worn.SequenceEqual([6657]), "評級關掉");
    }

    [Test("附身：維爾戈附身時看到的是對方的裝備，最久 10 秒，不當成自己換的；陣亡時買的馬上算，活著時撐得比附身久才算；別的英雄一律馬上算")]
    public static void Possessing()
    {
        int[] own = [3134, 3177], foe = [3084, 3158], other = [2503], more = [3177, 126697];
        var (watch, known) = (new Possession(), own);
        bool Sees(int[] worn, double time, bool dead = false, int champion = 234)
        {
            var mine = watch.Mine(champion, worn, known, dead, time);
            if (mine) known = worn;
            return mine;
        }
        Check.True(Sees(own, 100), "沒有變");
        Check.True(!Sees(foe, 104) && !Sees(foe, 108) && !Sees(foe, 114), "附身中");
        Check.True(!Sees(other, 115) && !Sees(other, 125), "緊接著附身下一個人，重新算");
        Check.True(Sees(own, 127), "換回來了");
        Check.True(!Sees(foe, 128) && !Sees(foe, 138), "再附身同一個人，不可以接著上次的算");
        Check.True(Sees(own, 140) && known.SequenceEqual(own), "從頭到尾都是自己那一身");
        Check.True(Sees(more, 200, dead: true), "陣亡時買的");
        Check.True(!Sees([.. more, 1037], 210) && !Sees([.. more, 1037], 218) && Sees([.. more, 1037], 222), "復活後在泉水又買的，撐過附身的時間才算");
        Check.True(!Sees([], 300) && Sees(foe, 304, champion: 157), "別的英雄");
        Check.True(new Possession().Mine(234, [], [], false, 5), "剛開打，什麼都還沒買");
    }

    [Test("附身：維爾戈附身的那幾秒，狀況裡還是自己的裝備，也不多通知；撐得比附身久才當成自己換的")]
    public static async Task PossessingLive()
    {
        await using var rig = await Rig.AtAsync("InProgress", prepare: m => m.Tweak = (path, json) =>
        {
            if (path != SessionPath) return;
            foreach (var team in (string[])["teamOne", "teamTwo", "playerChampionSelections"])
                foreach (var one in json["gameData"]![team]!.AsArray()) if ((int)one!["championId"]! == 157) one["championId"] = 234;
        });
        string Now() => string.Join(',', rig.Client.Current.Worn);
        (rig.Mock.Worn, rig.Mock.Game) = ([3134, 3177], (3, true, 100));
        await rig.Until(s => s.MyChampionId == 234 && s.Worn.Count == 2, "陣亡時買的");
        rig.Mock.Game = (3, false, 110);
        await rig.LookedAsync("playerlist");   // 復活也會通知一次，等它過去
        var seen = await rig.SeenAsync();
        rig.Mock.Worn = [3084, 3158];
        await rig.LookedAsync("playerlist");
        Check.Equal("3134,3177", Now(), "附身中");
        rig.Mock.Game = (3, false, 118);
        await rig.LookedAsync("playerlist");
        Check.Equal(("3134,3177", seen), (Now(), rig.Seen.Count), "還在附身，沒有東西要通知");
        rig.Mock.Game = (3, false, 125);
        await rig.Until(s => s.Worn.SequenceEqual([3084, 3158]), "撐得比附身久，那就真的是自己換的");
    }

    // ───────────── 自動接受 ─────────────

    /// <summary>跑完一段流程，回傳這段期間自動接受寫進紀錄檔的句子。</summary>
    static async Task<string> AcceptLogAsync(Settings settings, Func<Rig, Task> run)
    {
        var lines = new ConcurrentQueue<string>();
        var before = Log.Echo;
        Log.Echo = lines.Enqueue;
        try { await using (var rig = await Rig.AtAsync("Matchmaking", settings)) await run(rig); }
        finally { Log.Echo = before; }
        string[] others = ["遊戲階段：", "已連上遊戲客戶端", "遊戲客戶端關閉了連線", "連不上遊戲客戶端或連線中斷"];
        return string.Join('、', lines.Where(l => !others.Any(l.Contains)).Select(l => l[(l.IndexOf(' ', 15) + 1)..]));
    }

    static int Asked(Rig rig) => rig.Count("ready-check");

    [Test("自動接受：關閉時不看畫面、不按、不問，也不寫紀錄")]
    public static async Task AcceptOff()
    {
        var log = await AcceptLogAsync(new() { AutoAccept = false }, async rig =>
        {
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Task.Delay(2600);
            Check.Equal((0, 0), (rig.Button.Looks.Count, Asked(rig)));
        });
        Check.Equal("", log);
    }

    [Test("自動接受：平常完全不看；配對到約 1 秒後按，客戶端確認後就停；下一次重新開始")]
    public static async Task AcceptOnce()
    {
        var log = await AcceptLogAsync(new() { AutoAccept = true }, async rig =>
        {
            await Task.Delay(1500);
            Check.Equal((0, 0), (rig.Button.Looks.Count, Asked(rig)), "還在排隊");
            for (var round = 1; round <= 2; round++)
            {
                var clock = Stopwatch.StartNew();
                await rig.Mock.SetPhaseAsync("ReadyCheck");
                await Wait(() => rig.Button.Presses == round, "按下", 3);
                Check.True(clock.ElapsedMilliseconds is >= 950 and < 1900, $"等了 {clock.ElapsedMilliseconds} 毫秒才按");
                await Task.Delay(2500);
                Check.Equal((round, round, round * 3), (rig.Button.Presses, rig.Button.Looks.Count, Asked(rig)), "看之前、按之前、按之後各問一次就停");
                await rig.Mock.SetPhaseAsync("Matchmaking");
            }
            Check.Equal(0, rig.Count(Accept, "POST"), "不送介面");
        });
        Check.Equal("配對到了、已自動接受（按了 1 次）、配對到了、已自動接受（按了 1 次）", log);
    }

    [Test("自動接受：按了沒生效，隔 1.2 秒再按，直到生效")]
    public static async Task AcceptAgain()
    {
        var log = await AcceptLogAsync(new() { AutoAccept = true }, async rig =>
        {
            rig.Button.Ignored = 2;
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Wait(() => rig.Button.Presses == 3, "按第三次", 6);
            await Task.Delay(2000);
            Check.Equal(3, rig.Button.Presses, "生效後就停");
            var looks = rig.Button.Looks.ToArray();
            for (var i = 1; i < looks.Length; i++) Check.True((looks[i] - looks[i - 1]).TotalMilliseconds is >= 1150 and < 2200, $"隔了 {(looks[i] - looks[i - 1]).TotalMilliseconds:0} 毫秒");
        });
        Check.Equal("配對到了、已自動接受（按了 3 次）", log);
    }

    [Test("自動接受：按鈕還沒出現就隔 0.3 秒再看，出現才按；一直沒出現就一次都不按")]
    public static async Task AcceptWaitsForButton()
    {
        var log = await AcceptLogAsync(new() { AutoAccept = true }, async rig =>
        {
            rig.Button.Missing = "看不到接受按鈕";
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Wait(() => rig.Button.Looks.Count == 4, "看第四次", 4);
            var looks = rig.Button.Looks.ToArray();
            Check.True((looks[3] - looks[0]).TotalMilliseconds is >= 880 and < 2400, "每次大約隔 0.3 秒");
            Check.Equal(0, rig.Button.Presses);
            rig.Button.Missing = null;
            await Wait(() => rig.Button.Presses == 1, "出現後按下", 1);
            await rig.Mock.SetPhaseAsync("ChampSelect"); // 還沒回頭確認就進選角
            await rig.Until(s => s.Phase == GamePhase.Select, "選角");

            rig.Button.Missing = "看不到接受按鈕";
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Task.Delay(2500);
            await rig.Mock.SetPhaseAsync("Lobby");
            await rig.Until(s => s.Phase == GamePhase.Lobby, "沒接到，回大廳");
            Check.Equal(1, rig.Button.Presses);
        });
        Check.Equal("配對到了、已自動接受（按了 1 次）、配對到了、看不到接受按鈕", log);
    }

    [Test("自動接受：使用者自己先拒絕或先接受就不按；按到一半才拒絕也不再按")]
    public static async Task AcceptRespectsUser()
    {
        var log = await AcceptLogAsync(new() { AutoAccept = true }, async rig =>
        {
            foreach (var answer in new[] { "Declined", "Accepted" })
            {
                await rig.Mock.SetPhaseAsync("ReadyCheck");
                await Task.Delay(400);
                rig.Mock.ReadyResponse = answer;
                await Task.Delay(2000);
                Check.Equal(0, rig.Button.Looks.Count, answer);
                await rig.Mock.SetPhaseAsync("Matchmaking");
            }
            rig.Button.Ignored = 9;
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Wait(() => rig.Button.Presses == 1, "按下", 3);
            rig.Mock.ReadyResponse = "Declined";
            await Task.Delay(2600);
            Check.Equal(1, rig.Button.Presses);
        });
        Check.Equal("配對到了、使用者已拒絕，不按、配對到了、使用者自己按了接受、配對到了、使用者已拒絕，不再按（之前按了 1 次）", log);
    }

    [Test("自動接受：等的時候關掉功能或換階段，馬上停；下一次配對照常")]
    public static async Task AcceptStops()
    {
        var log = await AcceptLogAsync(new() { AutoAccept = true }, async rig =>
        {
            async Task StillAsync(string why)
            {
                var looks = rig.Button.Looks.Count;
                await Task.Delay(1800);
                Check.Equal(looks, rig.Button.Looks.Count, why);
            }
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Task.Delay(500);
            rig.Store.Update(s => s with { AutoAccept = false });
            await StillAsync("第一秒內關掉");
            Check.Equal(0, rig.Button.Looks.Count);
            await rig.Mock.SetPhaseAsync("Matchmaking");
            rig.Store.Update(s => s with { AutoAccept = true });

            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Task.Delay(500);
            await rig.Mock.SetPhaseAsync("Matchmaking");
            await StillAsync("第一秒內換階段");
            Check.Equal(0, rig.Button.Looks.Count);

            rig.Button.Ignored = 9;
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Wait(() => rig.Button.Presses == 1, "按下", 3);
            rig.Store.Update(s => s with { AutoAccept = false });
            await StillAsync("按過之後關掉");
            await rig.Mock.SetPhaseAsync("Matchmaking");
            rig.Store.Update(s => s with { AutoAccept = true });

            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Wait(() => rig.Button.Presses == 2, "按下", 3);
            await rig.Mock.SetPhaseAsync("Matchmaking"); // 有人拒絕，回去排隊
            await rig.Until(s => s.Phase == GamePhase.Queue, "回去排隊");
            await StillAsync("按過之後換階段");
        });
        Check.Equal("配對到了、配對到了、配對到了、按了 1 次，還沒確認配對就結束了、配對到了、按了 1 次，還沒確認配對就結束了", log);
    }

    [Test("自動接受：正在看畫面時使用者拒絕、關掉功能或換階段，看到按鈕也不按")]
    public static async Task AcceptAsksBeforePress()
    {
        var log = await AcceptLogAsync(new() { AutoAccept = true }, async rig =>
        {
            Action[] changes =
            [
                () => rig.Mock.ReadyResponse = "Declined",
                () => rig.Store.Update(s => s with { AutoAccept = false }),
                () => rig.Mock.SetPhaseAsync("Lobby").Wait(),
            ];
            for (var i = 0; i < changes.Length; i++)
            {
                rig.Button.OnLook = changes[i];
                await rig.Mock.SetPhaseAsync("ReadyCheck");
                await Task.Delay(2000);
                Check.Equal((i + 1, 0), (rig.Button.Looks.Count, rig.Button.Presses), $"第 {i + 1} 種");
                await rig.Mock.SetPhaseAsync("Matchmaking");
                await rig.Until(s => s.Phase == GamePhase.Queue, "回去排隊");
                rig.Store.Update(s => s with { AutoAccept = true });
            }
        });
        Check.Equal("配對到了、使用者已拒絕，不按、配對到了、配對到了", log);
    }

    [Test("自動接受：客戶端卡住時換階段不用等它；它恢復後也不會補按")]
    public static async Task AcceptStuck()
    {
        await using var rig = await Rig.AtAsync("Matchmaking", new() { AutoAccept = true });
        var recovered = new ManualResetEventSlim();
        try
        {
            rig.Button.OnLook = recovered.Wait;
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Wait(() => rig.Button.Looks.Count == 1, "開始看", 3);
            await rig.Mock.SetPhaseAsync("ChampSelect");
            await rig.Until(s => s.Phase == GamePhase.Select && s.Players.Count > 0, "選角名單照樣出來", 1);
            recovered.Set();
            await Task.Delay(1500);
            Check.Equal((1, 0), (rig.Button.Looks.Count, rig.Button.Presses));
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Wait(() => rig.Button.Presses == 1, "下一次照常按", 3);
        }
        finally { recovered.Set(); }
    }

    [Test("自動接受：配對途中斷線又接回，還是同一次，紀錄不重複、次數接著算")]
    public static async Task AcceptReconnects()
    {
        var log = await AcceptLogAsync(new() { AutoAccept = true }, async rig =>
        {
            async Task DropAsync()
            {
                rig.Mock.DropSockets();
                await rig.Until(s => s.Phase == GamePhase.Offline, "斷線");
            }
            rig.Button.Ignored = 1;
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Wait(() => rig.Button.Presses == 1, "按下", 3);
            await DropAsync();
            await Wait(() => rig.Button.Presses == 2, "接回後再按", 6);
            await Task.Delay(1500);
            await DropAsync(); // 已經接受了才斷線
            await rig.Until(s => s.Phase == GamePhase.Ready, "接回");
            await Task.Delay(1500);
            Check.Equal(2, rig.Button.Presses);
            await rig.Mock.SetPhaseAsync("Matchmaking");

            rig.Button.Ignored = 9;
            await rig.Mock.SetPhaseAsync("ReadyCheck");
            await Wait(() => rig.Button.Presses == 3, "按下", 3);
            await DropAsync();
            await rig.Mock.SetPhaseAsync("Lobby"); // 斷線時配對就結束了
            await rig.Until(s => s.Phase == GamePhase.Lobby, "接回");
        });
        Check.Equal("配對到了、已自動接受（按了 2 次）、配對到了、按了 1 次，還沒確認配對就結束了", log);
    }

    [Test("自動接受：客戶端沒說在等回應就不看，問不到就再問")]
    public static async Task AcceptOnlyInProgress()
    {
        await using var rig = await Rig.AtAsync("Matchmaking", new() { AutoAccept = true });
        rig.Mock.Tweak = (path, json) => { if (path.EndsWith("ready-check")) json["state"] = "EveryoneReady"; };
        await rig.Mock.SetPhaseAsync("ReadyCheck");
        await Wait(() => Asked(rig) >= 3, "問了三次", 4);
        rig.Mock.Fail("ready-check", 500);
        rig.Mock.Tweak = null;
        var asked = Asked(rig);
        await Wait(() => Asked(rig) >= asked + 3, "失敗後照樣再問", 4);
        Check.Equal(0, rig.Button.Looks.Count);
        rig.Mock.Recover();
        await Wait(() => rig.Button.Presses == 1, "恢復後按下", 2);
    }

    [Test("自動接受：模擬模式不去找真的客戶端視窗")]
    public static async Task AcceptNotInMock()
    {
        await using var mock = new MockServer();
        await using var client = new GameClient(new FakeSettings(new() { AutoAccept = true }), mock.Options);
        client.Start();
        await mock.SetPhaseAsync("ReadyCheck");
        await Wait(() => client.Current.Phase == GamePhase.Ready, "找到對局");
        await Task.Delay(1500);
        Check.Equal(0, mock.Requests.Count(r => r.Path.Contains("ready-check")));
    }

    [Test("通知：處理的人出錯或在裡面回頭呼叫，都不影響後面的通知")]
    public static async Task NoticesAreIsolated()
    {
        await using var rig = new Rig(new());
        var (held, late) = (new object(), 0);
        rig.Client.Changed += s =>
        {
            lock (held) { }
            if (s.Phase == GamePhase.Lobby) throw new InvalidOperationException("故意出錯");
            if (s.Phase == GamePhase.Queue) late++;
        };
        rig.Client.Start();
        await rig.Mock.SetPhaseAsync("Lobby");
        await rig.Until(s => s.Phase == GamePhase.Lobby, "大廳");
        lock (held) // 對方拿著自己的鎖呼叫我們，同時通知也在等那把鎖
            Check.True(Task.Run(rig.Client.MarkAugmentPicked).Wait(1000), "不可以互相卡死");
        await rig.Mock.SetPhaseAsync("Matchmaking");
        await Wait(() => late > 0, "後面的通知照樣收到");
    }

    // ───────────── 出裝 ─────────────

    static ChampionAdvice Advice(params int[] core) => new(157, "犽宿", "", 0.5,
        new Dictionary<int, AugmentAdvice>(), new Dictionary<int, IReadOnlyDictionary<int, AugmentAdvice>>(),
        [new("crit", "暴擊", [2003, 1055, 2003], core.Length > 0 ? core : [6673, 3031], 3006, [3072], "Q>E>W", 0.5, 1000, [])]);

    static int BackupCount => Directory.GetFiles(Paths.Backups, "item-sets-*.json").Length;
    static void ForgetBackups()
    {
        foreach (var old in Directory.GetFiles(Paths.Backups, "item-sets-*.json"))
            for (var more = 30; ; more--) // 剛寫好的檔案，防毒會抓著看一下
                try { File.Delete(old); break; } catch (IOException) when (more > 0) { Thread.Sleep(100); }
    }
    static JsonNode[] SetsIn(Rig rig) => [.. JsonNode.Parse(rig.Mock.ItemSets)!["itemSets"]!.AsArray().Select(s => s!)];
    /// <summary>編號最後面的指紋跟著內容變，比對時拿掉。</summary>
    internal static string PlainId(JsonNode set) => System.Text.RegularExpressions.Regex.Replace(set["uid"]!.GetValue<string>(), "-x[0-9a-f]{8}$", "");

    [Test("出裝：只換自己的那份，別人的方案、順序與未知欄位都不變")]
    public static async Task BuildKeepsOthers()
    {
        ForgetBackups();
        await using var rig = await Rig.AtAsync("ChampSelect");
        var original = rig.Mock.ItemSets;
        var before = JsonNode.Parse(original)!["itemSets"]!.AsArray();
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice()), "寫入");
        var after = JsonNode.Parse(rig.Mock.ItemSets)!;
        var sets = after["itemSets"]!.AsArray();
        Check.Equal(4, sets.Count);
        for (var i = 0; i < 3; i++) Check.True(JsonNode.DeepEquals(before[i], sets[i]), $"第 {i + 1} 份被改到了");
        Check.Equal("me", sets[0]!["futureUnknownField"]!["keep"]!.GetValue<string>());
        Check.Equal(990000000001, after["accountId"]!.GetValue<long>());
        Check.Equal("frostline-157-2400", PlainId(sets[3]!));
        Check.Equal("""[{"id":"2003","count":2},{"id":"1055","count":1}]""", sets[3]!["blocks"]![0]!["items"]!.ToJsonString());
        Check.True(Encoding.UTF8.GetString(rig.Mock.ItemSets).Contains("霜線｜犽宿"), "中文不可以變成跳脫字元");
        Check.Equal(1, BackupCount, "寫前備份");

        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice()), "內容一樣");
        Check.Equal(1, rig.Count("item-sets", "PUT"), "內容一樣就不寫");
        for (var i = 0; i < 12; i++) Check.Equal(null, await rig.Client.WriteBuildAsync(Advice(3000 + i)));
        Check.Equal(4, JsonNode.Parse(rig.Mock.ItemSets)!["itemSets"]!.AsArray().Count, "自己的只留一份");
        Check.Equal(1, BackupCount, "使用者自己的方案沒變，換再多次英雄也只有那一份");
        Check.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllBytes(Directory.GetFiles(Paths.Backups, "item-sets-*.json").Single())), JsonNode.Parse(original)), "最初的原稿還在");
    }

    [Test("出裝：使用者自己的方案有變才多存一份備份，留 30 份；舊的刪不掉也照樣寫入")]
    public static async Task BuildKeepsBackups()
    {
        ForgetBackups();
        await using var rig = await Rig.AtAsync("ChampSelect");
        var oldest = "";
        for (var i = 0; i < 30; i++)
        {
            var file = Path.Combine(Paths.Backups, $"item-sets-20260101-0000{i:00}-000-0000{i:0000}.json");
            File.WriteAllText(file, "{}");
            File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, 1, 0, 0, i, DateTimeKind.Utc));
            if (i == 0) oldest = file;
        }
        void Rename(string title)
        {
            var sets = JsonNode.Parse(rig.Mock.ItemSets)!;
            sets["itemSets"]![0]!["title"] = title;
            rig.Mock.ItemSets = Encoding.UTF8.GetBytes(sets.ToJsonString());
        }
        using (File.Open(oldest, FileMode.Open, FileAccess.Read, FileShare.None))
            Check.Equal(null, await rig.Client.WriteBuildAsync(Advice(4000)), "舊備份刪不掉，也不影響這次寫入");
        Check.Equal(31, BackupCount, "刪不掉的留到下次");
        Rename("我改了名字");
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice(4001)));
        Check.Equal(30, BackupCount);
        Check.True(!File.Exists(oldest), "先刪最舊的");
        ForgetBackups();
    }

    [Test("出裝：放進去的那套被使用者改過就算他的，之後不換掉也不刪")]
    public static async Task BuildKeepsEdited()
    {
        await using var rig = await Rig.AtAsync("ChampSelect");
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice()));
        var sets = JsonNode.Parse(rig.Mock.ItemSets)!;
        var edited = sets["itemSets"]![3]!;
        edited["blocks"]![1]!["items"]!.AsArray().Add(new JsonObject { ["id"] = "3157", ["count"] = 1 }); // 使用者加了中婭
        edited["map"] = "HA"; // 客戶端自己會改的欄位，不影響判斷
        rig.Mock.ItemSets = Encoding.UTF8.GetBytes(sets.ToJsonString());

        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice() with { ChampionId = 22, Name = "艾希" }));
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice()), "推薦的內容和當初那份一樣，編號也不可以撞在一起");
        Check.Equal("frostline-157-2400、frostline-157-2400-2", string.Join('、', SetsIn(rig)[3..].Select(PlainId)));
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice(3000)));
        var after = SetsIn(rig);
        Check.True(JsonNode.DeepEquals(edited, after[3]), "使用者改過的那份要原封不動");
        Check.Equal(5, after.Length, "自己的另外放一份");
        Check.Equal("frostline-157-2400", PlainId(after[4]));
    }

    [Test("出裝：以前有方案、忽然一套都讀不到，多看幾次，等客戶端載入好才寫")]
    public static async Task BuildWaitsForSets()
    {
        ForgetBackups();
        await using var rig = await Rig.AtAsync("ChampSelect");
        var others = SetsIn(rig)[..3];
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice()), "先看過一次，知道他有自己的方案");
        var blank = 3;
        rig.Mock.Tweak = (path, json) => { if (path.Contains("item-sets") && blank-- > 0) json["itemSets"] = new JsonArray(); };
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice(3000)));
        Check.True(SetsIn(rig)[..3].Zip(others).All(x => JsonNode.DeepEquals(x.First, x.Second)), "使用者的方案都還在");

        // 真的客戶端沒載入好時給的是預設值，連帳號編號都沒有：分不出是不是刪光了，這一場先不寫
        rig.Mock.Tweak = (path, json) => { if (path.Contains("item-sets")) (json["itemSets"], json["accountId"]) = (new JsonArray(), 0); };
        Check.Equal("客戶端的出裝方案還沒載入好，為了安全沒有寫入", await rig.Client.WriteBuildAsync(Advice(3002)));
        Check.True(SetsIn(rig)[..3].Zip(others).All(x => JsonNode.DeepEquals(x.First, x.Second)), "沒載入好時一個字都不動");

        // 一直都是空的：真的是他自己刪光了，照樣幫他放
        rig.Mock.Tweak = null;
        rig.Mock.ItemSets = Encoding.UTF8.GetBytes("""{"accountId":990000000001,"itemSets":[],"timestamp":0}""");
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice(3001)));
        Check.Equal("frostline-157-2400", string.Join('、', SetsIn(rig).Select(PlainId)));

        // 從來沒有自己方案的人，空白就是空白，直接寫
        ForgetBackups();
        rig.Mock.ItemSets = Encoding.UTF8.GetBytes("""{"accountId":0,"itemSets":[],"timestamp":0}""");
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice(3003)));
        Check.Equal("frostline-157-2400", string.Join('、', SetsIn(rig).Select(PlainId)));
    }

    [Test("出裝：好幾套整組換掉，放在原本第一份的位置，別人的一個字都不動；名稱有流派和勝率，勝率變了還是換掉原本那幾份")]
    public static async Task BuildWritesSeveral()
    {
        await using var rig = await Rig.AtAsync("ChampSelect");
        JsonNode[] Sets() => [.. JsonNode.Parse(rig.Mock.ItemSets)!["itemSets"]!.AsArray().Select(s => s!)];
        static bool IsMine(JsonNode set) => set["uid"]!.GetValue<string>().StartsWith("frostline-");
        string Mine() => string.Join('、', Sets().Where(IsMine).Select(s => $"{PlainId(s)} {s["title"]}"));
        string Order() => string.Concat(Sets().Select(s => IsMine(s) ? "霜" : "別"));
        var others = Sets().Where(s => !IsMine(s)).ToList();
        void SameOthers() => Check.True(Sets().Where(s => !IsMine(s)).Zip(others).All(x => JsonNode.DeepEquals(x.First, x.Second)) && Sets().Count(s => !IsMine(s)) == others.Count, "別人的被改到了");
        Check.Equal("別別別霜", Order(), "範例裡自己的舊方案在最後面");

        var crit = Advice().Builds[0];
        var three = Advice() with { Builds = [crit with { WinRate = .66114 }, crit with { Key = "ap", Style = "AP", Core = [3089] }, crit with { Key = "tank", Style = "坦克", Core = [3068], Starters = [], WinRate = .4857 }] };
        Check.Equal(null, await rig.Client.WriteBuildAsync(three));
        Check.Equal("frostline-157-2400 霜線｜犽宿 暴擊 66.1%、frostline-157-2400-ap 霜線｜犽宿 AP 50.0%、frostline-157-2400-tank 霜線｜犽宿 坦克 48.6%", Mine());
        Check.Equal("別別別霜霜霜", Order());
        SameOthers();
        Check.Equal("[6673] [3089] [3068]", string.Join(' ', Sets().Where(IsMine).Select(s => $"[{s["blocks"]!.AsArray().First(b => b!["type"]!.GetValue<string>().StartsWith("核心"))!["items"]![0]!["id"]}]")));
        Check.True(Sets().Where(IsMine).All(s => s["associatedChampions"]!.ToJsonString() == "[157]"));

        // 使用者自己把方案搬到中間、順序也弄亂：內容一樣就不寫；內容變了就放回第一份的位置
        var mixed = JsonNode.Parse(rig.Mock.ItemSets)!;
        var list = mixed["itemSets"]!.AsArray();
        foreach (var (from, to) in ((int, int)[])[(5, 1), (4, 3)]) { var one = list[from]; list.RemoveAt(from); list.Insert(to, one); }
        rig.Mock.ItemSets = Encoding.UTF8.GetBytes(mixed.ToJsonString());
        Check.Equal("別霜別霜別霜", Order());
        var puts = rig.Count("item-sets", "PUT");
        Check.Equal(null, await rig.Client.WriteBuildAsync(three));
        Check.Equal(null, await rig.Client.WriteBuildAsync(three with { Builds = [three.Builds[0] with { WinRate = .66149 }, .. three.Builds.Skip(1)] }));
        Check.Equal(puts, rig.Count("item-sets", "PUT"), "內容一樣、勝率差不到 0.1 都不寫");
        Check.Equal(null, await rig.Client.WriteBuildAsync(three with { Builds = [three.Builds[1] with { WinRate = .5126 }, three.Builds[0]] }));
        Check.Equal("frostline-157-2400 霜線｜犽宿 AP 51.3%、frostline-157-2400-crit 霜線｜犽宿 暴擊 66.1%", Mine(), "多的那一套要拿掉");
        Check.Equal("別霜霜別別", Order());
        SameOthers();

        // 換成只有一套的英雄，再換成只差勝率的：都是換掉原本那一份，不會越放越多
        foreach (var (rate, title) in ((double, string)[])[(.579, "57.9%"), (.5812, "58.1%")])
        {
            Check.Equal(null, await rig.Client.WriteBuildAsync(Advice() with { ChampionId = 22, Name = "艾希", Builds = [crit with { WinRate = rate }] }));
            Check.Equal($"frostline-22-2400 霜線｜艾希 暴擊 {title}", Mine());
            Check.Equal("別霜別別", Order());
            SameOthers();
        }
    }

    [Test("出裝：讀不到、內容不對或太大，絕不寫入")]
    public static async Task BuildNeverWritesBlind()
    {
        await using var rig = await Rig.AtAsync("ChampSelect");
        rig.Mock.Fail("item-sets", 500, 6); // 第一次，加上再看五次
        Check.NotNull(await rig.Client.WriteBuildAsync(Advice()), "讀取失敗要回原因");
        rig.Mock.Tweak = (path, json) => { if (path.Contains("item-sets")) json.AsObject().Remove("itemSets"); };
        Check.NotNull(await rig.Client.WriteBuildAsync(Advice()), "沒有 itemSets 要回原因");
        rig.Mock.Tweak = (path, json) => { if (path.Contains("item-sets")) json["itemSets"]![0]!["title"] = new string('長', 25_000); };
        Check.True((await rig.Client.WriteBuildAsync(Advice()))?.Contains("太多") == true, "超過大小要回原因");
        Check.NotNull(await rig.Client.WriteBuildAsync(Advice() with { Builds = [] }), "沒有出裝資料要回原因");
        Check.Equal(0, rig.Count("item-sets", "PUT"));

        await using var offline = new GameClient(new FakeSettings(new()), rig.Mock.Options);
        Check.NotNull(await offline.WriteBuildAsync(Advice()), "沒連上要回原因");
    }

    [Test("出裝：寫完讀回來少了別人的方案，就用原本的內容還原")]
    public static async Task BuildRestores()
    {
        await using var rig = await Rig.AtAsync("ChampSelect");
        var original = JsonNode.Parse(rig.Mock.ItemSets);
        rig.Mock.Tweak = (path, json) => { if (path.Contains("item-sets") && rig.Count("item-sets", "PUT") == 1) json["itemSets"]!.AsArray().RemoveAt(1); };
        Check.True((await rig.Client.WriteBuildAsync(Advice()))?.Contains("還原") == true);
        Check.Equal(2, rig.Count("item-sets", "PUT"));
        Check.True(JsonNode.DeepEquals(original, JsonNode.Parse(rig.Mock.ItemSets)), "要回到原樣");
        Check.True((await rig.Client.WriteBuildAsync(Advice(3000)))?.Contains("還原") == true);
        Check.Equal(2, rig.Count("item-sets", "PUT"), "出過一次問題，這次開著的期間就不再寫");
    }

    [Test("出裝：寫入時客戶端回錯誤，還是讀回來看；真的沒寫進去才說沒收下，不多做還原")]
    public static async Task BuildChecksAfterError()
    {
        await using var rig = await Rig.AtAsync("ChampSelect");
        var original = JsonNode.Parse(rig.Mock.ItemSets);
        var armed = true;
        rig.Mock.Tweak = (path, _) => { if (path.Contains("item-sets") && armed) { armed = false; rig.Mock.Fail("item-sets", 500, 1); } }; // 讀完之後的那一次，就是寫入
        Check.True((await rig.Client.WriteBuildAsync(Advice()))?.Contains("500") == true);
        Check.Equal(1, rig.Count("item-sets", "PUT"), "不必還原");
        Check.True(JsonNode.DeepEquals(original, JsonNode.Parse(rig.Mock.ItemSets)));
        Check.Equal(null, await rig.Client.WriteBuildAsync(Advice()), "下一次照樣寫");
    }

    // ───────────── 戰績 ─────────────

    [Test("隱藏分關著：就算有程式去要戰績，也不拿登入權杖、不連戰績伺服器，也不改用客戶端的戰績")]
    public static async Task HistoryOff()
    {
        Features.Ratings = false;
        try
        {
            await using var rig = await Rig.AtAsync("ChampSelect");
            for (var i = 0; i < 4; i++) Check.Equal((HistoryStatus.Failed, 0), await rig.Client.History.GetRecentAsync(Me) is var r ? (r.Status, r.Matches.Count) : default);
            Check.True(await rig.Client.History.GetMatchAsync(9900000220) is null);
            await rig.Mock.SetPhaseAsync("InProgress");
            await rig.Until(s => s.Players.Count == 10, "名單照常");
            Check.Equal((0, 0, 0, 0), (rig.Count(Sgp), rig.Count("/entitlements/"), rig.Count("match-history"), rig.Count("/lol-summoner/v2/summoners/puuid")));
        }
        finally { Features.Ratings = true; }
    }

    [Test("戰績：20 局、每局 10 人，經典風濾掉，重開局不列入計算")]
    public static async Task HistoryBasics()
    {
        await using var rig = await Rig.AtAsync("Lobby");
        var first = await rig.Client.History.GetRecentAsync(Me);
        Check.Equal((HistoryStatus.Ok, 20), (first.Status, first.Matches.Count));
        Check.True(first.Matches.All(m => m.Players.Count == 10 && m.QueueId == 2400 && m.Players.Any(p => p.Puuid == Me)));
        var second = await rig.Client.History.GetRecentAsync(Me, 20);
        Check.True(second.Matches.Count is > 0 and < 20 && !second.Matches.Select(m => m.GameId).Intersect(first.Matches.Select(m => m.GameId)).Any(), "第二頁接著第一頁");
        Check.Equal(1, first.Matches.Concat(second.Matches).Count(m => !m.Counts && m.DurationSec < 300), "重開局");
        Check.Equal("?startIndex=0&count=20&tag=q_2400", rig.Mock.Requests.First(r => r.Path.StartsWith(Sgp)).Query);
        Check.Equal(1, rig.Count("/entitlements/"), "權杖只拿一次");
        Check.True(await rig.Client.History.GetMatchAsync(123) is null, "查無此局");
        var single = Check.NotNull(await rig.Client.History.GetMatchAsync(9900000220));
        Check.Equal((10, 3), (single.Players.Count, single.MapId ?? 0), "單局");
        var asked = rig.Count(Sgp);
        Check.Equal(HistoryStatus.Empty, (await rig.Client.History.GetRecentAsync("00000000-0000-0000-0000-000000000000")).Status);
        Check.Equal(asked, rig.Count(Sgp), "沒有識別碼不送請求");
    }

    [Test("戰績：401 換一次權杖再試；一直 403 就停，不會無限重試")]
    public static async Task HistoryRenewsToken()
    {
        await using var rig = await Rig.AtAsync("Lobby");
        await rig.Client.History.GetRecentAsync(Me);
        rig.Mock.Token = "NEW-TOKEN";
        Check.Equal(HistoryStatus.Ok, (await rig.Client.History.GetRecentAsync(Player(2))).Status);
        Check.Equal((2, 3), (rig.Count("/entitlements/"), rig.Count(Sgp)));
        Check.Equal("Bearer NEW-TOKEN", rig.Mock.Requests.Last(r => r.Path.StartsWith(Sgp)).Authorization);
        rig.Mock.Fail(Sgp, 403);
        Check.Equal(HistoryStatus.Failed, (await rig.Client.History.GetRecentAsync(Player(3))).Status);
        Check.Equal((3, 5), (rig.Count("/entitlements/"), rig.Count(Sgp)));
    }

    [Test("戰績：429 照 Retry-After 全部暫停；請求間隔至少半秒")]
    public static async Task HistoryWaits()
    {
        await using var rig = await Rig.AtAsync("Lobby");
        rig.Mock.Fail(Sgp, 429, 1, retryAfter: 2);
        var all = await Task.WhenAll(Enumerable.Range(1, 4).Select(n => rig.Client.History.GetRecentAsync(Player(n))));
        Check.True(all.All(r => r.Status == HistoryStatus.Ok));
        var times = rig.Mock.Requests.Where(r => r.Path.StartsWith(Sgp)).Select(r => r.At).ToList();
        Check.Equal(5, times.Count);
        var gaps = times.Zip(times.Skip(1), (a, b) => (b - a).TotalMilliseconds).ToList();
        var shown = $"實際間隔（毫秒）：{string.Join('、', gaps.Select(g => g.ToString("0")))}";
        Check.True(gaps[0] >= 1900, "被要求等 2 秒，" + shown);
        // 假伺服器忙的時候會晚記一點，那一格變長、下一格就變短。所以不看單獨一格，看每一個有沒有比最早可以送的時間還早
        Check.True(times.Skip(1).Select((at, i) => (at - times[0]).TotalMilliseconds >= 2000 + i * 500 - 200).All(ok => ok), shown);
    }

    [Test("戰績：伺服器很慢時，同時最多 2 個請求")]
    public static async Task HistoryIsLimited()
    {
        var (now, most, gate) = (0, 0, new object());
        await using var rig = await Rig.AtAsync("Lobby", prepare: m => m.OnHistory = async () =>
        {
            lock (gate) most = Math.Max(most, ++now);
            await Task.Delay(1800);
            lock (gate) now--;
        });
        await Task.WhenAll(Enumerable.Range(1, 5).Select(n => rig.Client.History.GetRecentAsync(Player(n))));
        Check.Equal(2, most);
    }

    [Test("戰績：5xx 會重試；連續 3 次失敗才退回客戶端介面")]
    public static async Task HistoryFallsBack()
    {
        await using var rig = await Rig.AtAsync("Lobby");
        rig.Mock.Fail(Sgp, 503, 2);
        Check.Equal(HistoryStatus.Ok, (await rig.Client.History.GetRecentAsync(Me)).Status, "重試後成功");
        rig.Mock.Fail(Sgp, 500);
        Check.Equal(HistoryStatus.Failed, (await rig.Client.History.GetRecentAsync(Me)).Status, "第 1 次失敗");
        Check.Equal(HistoryStatus.Failed, (await rig.Client.History.GetRecentAsync(Me)).Status, "第 2 次失敗");
        Check.Equal(0, rig.Count("/lol-match-history/"), "還不到 3 次，不碰客戶端介面");
        var third = await rig.Client.History.GetRecentAsync(Me);
        Check.Equal((HistoryStatus.Ok, 1), (third.Status, rig.Count("/lol-match-history/")), "第 3 次改用客戶端");
        Check.True(third.Matches.All(m => m.Players.Count == 1 && !m.Counts), "清單每局只有 1 人，不能拿來算分");
        var requests = rig.Count(Sgp);
        var single = Check.NotNull(await rig.Client.History.GetMatchAsync(9900000500));
        Check.Equal((10, true, requests), (single.Players.Count, single.Counts, rig.Count(Sgp)), "接下來先不再打擾戰績伺服器");
    }

    [Test("進入對局後：進行中的取消、新的拒絕、零戰績請求；結束後恢復")]
    public static async Task NoHistoryInGame()
    {
        await using var rig = await Rig.AtAsync("InProgress");
        await rig.Until(s => s.Players.Count == 10, "名單");
        var pending = Enumerable.Range(1, 9).Select(n => rig.Client.History.GetRecentAsync(Player(n))).ToList();
        rig.Mock.Game = (3, false, 1);
        await rig.Until(s => s.Phase == GamePhase.Game, "對局中");
        var entered = DateTime.UtcNow;
        var cancelled = 0;
        foreach (var task in pending) if (await Cancelled(task)) cancelled++;
        Check.True(cancelled > 0, "排隊中的應該被取消");
        Check.True((DateTime.UtcNow - entered).TotalSeconds < 1, "要馬上取消");
        Check.True(await Cancelled(rig.Client.History.GetRecentAsync(Me)) && await Cancelled(rig.Client.History.GetMatchAsync(1)), "新的查詢要拒絕");
        await rig.Mock.SetPhaseAsync("Reconnect");
        var connected = rig.Count("current-summoner");
        rig.Mock.DropSockets(); // 對局中客戶端斷線，也不可以趁機恢復
        await Task.Delay(300);
        Check.True(await Cancelled(rig.Client.History.GetRecentAsync(Me)), "斷線期間仍然拒絕");
        await Wait(() => rig.Count("current-summoner") > connected, "接回來");
        await Task.Delay(1500);
        Check.True(rig.Seen.SkipWhile(s => s.Phase != GamePhase.Game).All(s => s.Phase == GamePhase.Game), "接回來之前也一直算在對局中");
        Check.Equal(0, rig.Mock.Requests.Count(r => r.Path.StartsWith(Sgp) && r.At > entered.AddMilliseconds(50)), "對局中的戰績請求");
        await rig.Mock.SetPhaseAsync("WaitingForStats");
        await rig.Until(s => s.Phase == GamePhase.Ended, "結束");
        Check.Equal(HistoryStatus.Ok, (await rig.Client.History.GetRecentAsync(Me)).Status, "結束後恢復");
    }

    /// <summary>客戶端和局內介面分成兩台，才能只關掉其中一台。</summary>
    static async Task WithClientGoneAsync(Func<Rig, MockServer, Task> check)
    {
        await using var inGame = new MockServer { Game = (8, false, 300) };
        var lcu = new MockServer();
        var port = lcu.Base.Port;
        lcu.Tweak = (path, json) => { if (path == SessionPath && json["gameData"]?["teamOne"] is JsonArray { Count: 5 } team) team[4]!["nameVisibilityType"] = "HIDDEN"; };
        await lcu.SetPhaseAsync("InProgress");
        await using var rig = new Rig(lcu, options: lcu.Options with { InGameBase = inGame.Base });
        rig.Client.Start();
        await rig.Until(s => s.Phase == GamePhase.Game && s.Players.Count == 10 && s.Supported, "對局中");
        await lcu.DisposeAsync();
        await check(rig, inGame);
    }

    [Test("對局中客戶端被關掉：局內介面還有回應就維持對局、照樣看海克斯、零戰績請求；都沒了才算離線")]
    public static async Task ClientGoneMidGame()
    {
        await WithClientGoneAsync(async (rig, inGame) =>
        {
            var seen = await rig.SeenAsync();
            await Task.Delay(6000);
            Check.True(rig.Client.Current is { Phase: GamePhase.Game, Supported: true, Players.Count: 10, MyPuuid: Me }, "狀況要原封不動");
            Check.True(rig.Seen.Skip(seen).All(s => s.Phase == GamePhase.Game), "中間不可以閃成離線");
            Check.True(rig.Client.Current.Players[4] is { Hidden: true, Puuid: null, Name: null }, "隱藏的人還是隱藏");
            Check.True(await Cancelled(rig.Client.History.GetRecentAsync(Me)), "還在對局，不查戰績");
            inGame.Game = (11, true, 320);
            await Wait(() => rig.Moments.LastOrDefault() is { Pending: true, ShouldLook: true }, "陣亡時照樣通知", 6);
            inGame.Game = null;
            await rig.Until(s => s.Phase == GamePhase.Offline && s.Players.Count == 0, "局內介面也沒了");
            Check.True(!rig.Moments.Last().ShouldLook, "不用再看畫面");
            Check.True(await Cancelled(rig.Client.History.GetRecentAsync(Me)), "離線時還不知道打完了沒，先不恢復");
        });
    }

    [Test("對局中客戶端重開：先說自己閒著也不採信；接回同一局後隱藏的人照樣遮住，打完才照客戶端的狀態走")]
    public static async Task ClientReopensMidGame()
    {
        await WithClientGoneAsync(async (rig, inGame) =>
        {
            var games = await rig.SeenAsync();
            await using var again = new MockServer(rig.Mock.Base.Port);   // 剛開好的客戶端說的是 None
            // 接回來時名單忽然帶出身分，也不可以採用
            again.Tweak = (path, json) => { if (path == SessionPath && json["gameData"]?["teamOne"] is JsonArray { Count: 5 } team) { team[4]!["puuid"] = HiddenId; team[4]!.AsObject().Remove("nameVisibilityType"); } };
            await Wait(() => again.Requests.Any(r => r.Path.EndsWith("gameflow-phase")), "接上重開的客戶端", 20);
            await Task.Delay(3000);
            Check.Equal(GamePhase.Game, rig.Client.Current.Phase, "客戶端說閒著，但對局還在");
            await again.SetPhaseAsync("Reconnect");
            await again.SetPhaseAsync("InProgress");
            await Wait(() => again.Requests.Any(r => r.Path == SessionPath), "重讀名單");
            await Task.Delay(500);
            Check.True(rig.Seen.Skip(games).All(s => s.Phase == GamePhase.Game && s.Players[4] is { Hidden: true, Puuid: null }), "從頭到尾都在同一局、都遮住");
            Check.True(!Dump(rig.Seen).Contains(HiddenId), "隱藏的人的識別碼");
            Check.Equal(0, again.Requests.Count(r => r.Path.StartsWith(Sgp)), "對局中零戰績請求");

            await again.SetPhaseAsync("None");   // 沒有經過結算畫面就回到待機
            await Task.Delay(1500);
            Check.Equal(GamePhase.Game, rig.Client.Current.Phase, "遊戲視窗還開著");
            inGame.Game = null;
            await rig.Until(s => s.Phase == GamePhase.Idle && s.MyPuuid == Me, "局內介面沒了才照客戶端說的");
            await again.SetPhaseAsync("Lobby");
            await rig.Until(s => s.Phase == GamePhase.Lobby, "之後的階段照常跟");
        });
    }

    [Test("權杖只能送到 https 的 .sgp.pvp.net 或本機模擬伺服器")]
    public static void TokenHosts()
    {
        Check.True(MatchHistory.MayCarryToken(new("https://apse1-red.pp.sgp.pvp.net/x")));
        foreach (var bad in new[] { "http://apse1-red.pp.sgp.pvp.net/", "https://sgp.pvp.net.example.com/", "https://evilsgp.pvp.net/", "https://example.com/.sgp.pvp.net", "http://127.0.0.1.example.com/", "http://localhost/" })
            Check.True(!MatchHistory.MayCarryToken(new(bad)), bad);
        static bool Refused(string address)
        {
            try { ClientOptions.FromArguments(["--mock", address]); return false; }
            catch (ArgumentException) { return true; }
        }
        Check.True(Refused("http://example.com:5190") && Refused("ftp://127.0.0.1") && Refused("亂寫"), "模擬模式只准連本機");
        Check.Equal(new Uri("http://127.0.0.1:5190"), ClientOptions.FromArguments(["--mock", "http://127.0.0.1:5190"]).SgpBase!);
        Check.True(ClientOptions.FromArguments([]).LcuBase is null);

        static string Part(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Check.Equal(DateTime.UnixEpoch.AddSeconds(1797940800), MatchHistory.ExpiryOf($"{Part("{}")}.{Part("{\"exp\":1797940800,\"n\":\"測試>>>\"}")}.x"));
        Check.Equal(null, MatchHistory.ExpiryOf("FAKE-ACCESS-TOKEN"));
        Check.Equal(null, MatchHistory.ExpiryOf("a.b.c"));
    }

    // ───────────── 連線 ─────────────

    [Test("斷線重連：通道被切斷、整個客戶端重開，都會自己接回來")]
    public static async Task Reconnects()
    {
        var mock = new MockServer();
        await mock.SetPhaseAsync("Lobby");
        await using var rig = new Rig(mock);
        rig.Client.Start();
        await rig.Until(s => s.Phase == GamePhase.Lobby && s.Players.Count == 2, "大廳");
        mock.DropSockets();
        await rig.Until(s => s.Phase == GamePhase.Offline && s.Players.Count == 0, "離線", 3);
        await rig.Until(s => s.Phase == GamePhase.Lobby && s.Players.Count == 2, "接回來", 5);

        await mock.DisposeAsync();
        await rig.Until(s => s.Phase == GamePhase.Offline, "客戶端關閉");
        await Task.Delay(1500);
        await using var again = new MockServer(mock.Base.Port);
        await again.SetPhaseAsync("Matchmaking");
        await rig.Until(s => s.Phase == GamePhase.Queue, "重開後接回來", 15);
        await again.SetPhaseAsync("Lobby");
        await rig.Until(s => s.Phase == GamePhase.Lobby, "事件仍然收得到");
    }

    [Test("還沒登入完成時問不到自己是誰，之後會補上")]
    public static async Task LateLogin()
    {
        await using var rig = new Rig(new());
        rig.Mock.Fail("current-summoner", 404, 2);
        rig.Client.Start();
        await rig.Until(s => s.Phase == GamePhase.Idle && s.MyPuuid is null, "先連上");
        await rig.Until(s => s.MyPuuid == Me, "補上自己");
    }

    [Test("客戶端版本：只留前兩段；奇怪的內容、問不到都當作不知道，不影響其他事")]
    public static async Task ReadsGameVersion()
    {
        foreach (var (text, want) in new[] { ("16.24.8469498+branch.releases-16-24.content.release", "16.24"), ("16.9", "16.9"), ("", null), ("16", null), ("16.", null), (".24.1", null),
            ("v16.24.1", null), ("16.24+branch", null), ("１６.２４.1", null), ("16.24849.1", null), ("-1.24.1", null), ("16. 24.1", null) })
        {
            await using var rig = await Rig.AtAsync("Lobby", null, m => m.GameVersion = text);
            Check.Equal(want, rig.Client.Current.GameVersion, $"「{text}」");
        }
        await using var silent = await Rig.AtAsync("Lobby", null, m => m.Fail("game-version", 404, 99));
        Check.True(silent.Client.Current is { GameVersion: null, MyPuuid: Me }, "問不到版本，還是要知道自己是誰");
    }

    [Test("客戶端版本：換階段、對局中途才啟動都帶著，只問一次；客戶端更新後重開會換成新的")]
    public static async Task KeepsGameVersion()
    {
        await using (var middle = await Rig.AtAsync("InProgress", prepare: m => m.Game = (12, false, 700)))
            Check.True(middle.Client.Current is { Phase: GamePhase.Game, GameVersion: "16.24" });

        var mock = new MockServer();
        await mock.SetPhaseAsync("Lobby");
        await using var rig = new Rig(mock);
        rig.Client.Start();
        await rig.Until(s => s is { Phase: GamePhase.Lobby, GameVersion: "16.24" }, "大廳");
        foreach (var (raw, phase) in new[] { ("ChampSelect", GamePhase.Select), ("GameStart", GamePhase.Loading), ("Lobby", GamePhase.Lobby) })
        {
            await mock.SetPhaseAsync(raw);
            await rig.Until(s => s.Phase == phase, raw);
            Check.Equal("16.24", rig.Client.Current.GameVersion, raw);
        }
        Check.Equal(1, rig.Count("game-version"));

        await mock.DisposeAsync();
        await rig.Until(s => s is { Phase: GamePhase.Offline, GameVersion: null }, "客戶端關閉");
        await using var again = new MockServer(mock.Base.Port) { GameVersion = "16.25.1" };
        await again.SetPhaseAsync("Lobby");
        await rig.Until(s => s is { Phase: GamePhase.Lobby, GameVersion: "16.25" }, "更新後重開", 15);
    }

    [Test("lockfile：客戶端開了才出現也接得上；密碼換了會重讀；當掉留下的舊檔不理會")]
    public static async Task Lockfile()
    {
        var directory = Path.Combine(Paths.Data, "假的安裝目錄");
        Directory.CreateDirectory(directory);
        await using var mock = new MockServer();
        void Write(int pid)
        {
            // 先寫好再改名，免得讀到寫一半的內容
            var draft = Path.Combine(directory, "draft");
            File.WriteAllText(draft, $"LeagueClient:{pid}:{mock.Base.Port}:{mock.Password}:http");
            for (var tries = 0; ; tries++)
                try { File.Move(draft, Path.Combine(directory, "lockfile"), true); return; }
                catch (IOException) when (tries < 40) { Thread.Sleep(50); } // 防毒軟體偶爾會先開著剛寫好的檔案
        }
        Write(int.MaxValue - 1); // 這個行程不存在，等於當掉留下的檔案
        await using var client = new GameClient(new FakeSettings(new() { InstallDirectory = directory }), new() { SgpBase = mock.Base, InGameBase = mock.Base }, null);
        client.Start();
        await Task.Delay(800);
        Check.Equal((GamePhase.Offline, ""), (client.Current.Phase, string.Join('、', mock.Requests.Select(r => r.Path))), "舊檔不理會");

        await mock.SetPhaseAsync("Lobby");
        Write(Environment.ProcessId);
        await Wait(() => client.Current.Phase == GamePhase.Lobby && client.Current.Players.Count == 2, "檔案出現就接上", 3);

        mock.Password = "changed:with:colon";
        Write(Environment.ProcessId);
        var asked = mock.Requests.Count(r => r.Path.EndsWith("/lobby"));
        await mock.SetPhaseAsync("Matchmaking");
        await Wait(() => mock.Requests.Count(r => r.Path.EndsWith("/lobby")) == asked + 2, "401 之後用新密碼重試一次");
        Check.Equal(GamePhase.Queue, client.Current.Phase);
    }

    [Test("讀命令列：自己的行程讀得到；引號、空格與缺欄位都處理得了")]
    public static void CommandLine()
    {
        Check.True(ClientLocator.CommandLineOf(Environment.ProcessId)?.Contains("Frostline.Tests", StringComparison.OrdinalIgnoreCase) == true);
        Check.Equal(null, ClientLocator.CommandLineOf(int.MaxValue - 1));

        foreach (var text in new[]
        {
            """ "C:/Riot Games/League of Legends/LeagueClientUx.exe" "--riotclient-app-port=1" "--remoting-auth-token=pw" "--app-port=51234" "--install-directory=C:\Riot Games\League of Legends" "--region=TW2" """,
            """ LeagueClientUx.exe --app-port=51234 --install-directory="C:\Riot Games\League of Legends\" --remoting-auth-token=pw""",
            """ LeagueClientUx.exe --remoting-auth-token=pw --install-directory=C:/Riot Games/League of Legends --app-port=51234 """,
        })
        {
            var found = ClientLocator.ParseCommandLine(text) ?? throw new CheckFailed("讀不懂：" + text);
            Check.Equal((@"C:\Riot Games\League of Legends", new Uri("https://127.0.0.1:51234"), "pw"), (found.Directory, found.Endpoint.Base, found.Endpoint.Password));
        }
        Check.True(ClientLocator.ParseCommandLine("LeagueClientUx.exe --app-port=1") is null);
        foreach (var bad in new[] { "", "LeagueClient:1:2:3", "LeagueClient:x:2:pw:https", "LeagueClient:1:99999999:pw:https", "LeagueClient:1:2::https" })
            Check.True(ClientLocator.ParseLockfile(bad) is null, bad);
        Check.Equal((12, "a:b"), (ClientLocator.ParseLockfile("LeagueClient:12:345:a:b:https")!.Value.ProcessId, ClientLocator.ParseLockfile("LeagueClient:12:345:a:b:https")!.Value.Endpoint.Password));
    }

    /// <summary>在模擬伺服器前面加一層自簽憑證的 https，和真的客戶端一樣。</summary>
    static TcpListener StartTls(int target)
    {
        using var key = RSA.Create(2048);
        using var plain = new CertificateRequest("CN=frostline-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        var certificate = X509CertificateLoader.LoadPkcs12(plain.Export(X509ContentType.Pfx), null);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        async Task RelayAsync(TcpClient outside)
        {
            using var _ = outside;
            await using var secure = new SslStream(outside.GetStream());
            try
            {
                await secure.AuthenticateAsServerAsync(certificate);
                using var inside = new TcpClient();
                await inside.ConnectAsync(IPAddress.Loopback, target);
                var back = inside.GetStream().CopyToAsync(secure);
                var buffer = new byte[64 * 1024];
                while (await secure.ReadAsync(buffer) is > 0 and var n)
                {
                    // 模擬伺服器只認自己的埠
                    var text = Encoding.Latin1.GetString(buffer, 0, n).Replace($"127.0.0.1:{port}", $"127.0.0.1:{target}");
                    await inside.GetStream().WriteAsync(Encoding.Latin1.GetBytes(text));
                }
            }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or SocketException) { /* 對方拒絕憑證或先離開 */ }
        }
        _ = Task.Run(async () =>
        {
            try { while (true) _ = RelayAsync(await listener.AcceptTcpClientAsync()); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { /* 測試結束 */ }
        });
        return listener;
    }

    [Test("憑證：本機的自簽憑證只對客戶端放行，查戰績的連線照常檢查")]
    public static async Task Certificates()
    {
        await using var mock = new MockServer();
        await mock.SetPhaseAsync("Lobby");
        using var tls = StartTls(mock.Base.Port);
        var secure = new Uri($"https://127.0.0.1:{((IPEndPoint)tls.LocalEndpoint).Port}");
        await using var client = new GameClient(new FakeSettings(new()), new(secure, mock.Password, secure, mock.Base));
        client.Start();
        await Wait(() => client.Current.Phase == GamePhase.Lobby && client.Current.Players.Count == 2, "https 與 wss 都接得上");
        await mock.SetPhaseAsync("Matchmaking");
        await Wait(() => client.Current.Phase == GamePhase.Queue, "wss 收得到事件");
        Check.Equal(HistoryStatus.Failed, (await client.History.GetRecentAsync(Me)).Status, "自簽憑證的戰績伺服器要拒絕");
        Check.Equal(0, mock.Requests.Count(r => r.Path.StartsWith(Sgp)), "權杖不可以送出去");
    }

    // ───────────── 解析 ─────────────

    /// <summary>每次只給一點點，確認切在任何地方都讀得對。</summary>
    sealed class Trickle(byte[] data, int size) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => new(Read(buffer.Span[..Math.Min(size, buffer.Length)]));
    }

    [Test("解析：和整份讀進來的結果一致，切成小塊也一樣")]
    public static async Task ParserMatches()
    {
        foreach (var file in new[] { "lcu/sgp-world.compact.json", "lcu/sgp-match-history.SUMMARY.full.json" })
        {
            var bytes = Fixtures.Bytes(file);
            var got = (await MatchParser.ReadAsync(new MemoryStream(bytes), default)).Games;
            Check.Equal(Dump(got), Dump((await MatchParser.ReadAsync(new Trickle(bytes, 777), default)).Games), "切成小塊");
            using var whole = JsonDocument.Parse(bytes);
            var games = whole.RootElement.GetProperty("games").EnumerateArray().Select(g => g.GetProperty("json")).ToList();
            Check.Equal(games.Count, got.Count, file);
            foreach (var (want, record) in games.Zip(got))
            {
                Check.Equal((want.GetProperty("gameId").GetInt64(), want.GetProperty("gameDuration").GetInt32(), want.GetProperty("gameStartTimestamp").GetInt64()), (record.GameId, record.DurationSec, record.StartMs));
                Check.True(record.MapId is 1 or 2 or 3);
                var people = want.GetProperty("participants").EnumerateArray().ToList();
                Check.Equal(people.Count, record.Players.Count);
                foreach (var (p, r) in people.Zip(record.Players))
                {
                    int N(string name) => p.GetProperty(name).GetInt32();
                    string Filled(string name, int first) => string.Join(',', Enumerable.Range(first, 6).Select(i => N(name + i)).Where(i => i != 0));
                    Check.Equal((p.GetProperty("puuid").GetString(), p.GetProperty("riotIdGameName").GetString(), p.GetProperty("riotIdTagline").GetString()), (r.Puuid, r.Name, r.Tag));
                    Check.Equal((N("championId"), N("teamId") == 100, p.GetProperty("win").GetBoolean(), N("kills"), N("deaths"), N("assists")), (r.ChampionId, r.Blue, r.Win, r.Kills, r.Deaths, r.Assists));
                    Check.Equal((N("totalDamageDealtToChampions"), N("totalDamageTaken"), N("goldEarned")), (r.Damage, r.DamageTaken, r.Gold));
                    Check.Equal((Filled("playerAugment", 1), Filled("item", 0), $"{N("spell1Id")},{N("spell2Id")}"), (string.Join(',', r.Augments), string.Join(',', r.Items), string.Join(',', r.Spells)));
                }
            }
        }
    }

    [Test("解析：不公開的局不採用；內容是 null 的局跳過；斷在一半要報錯")]
    public static async Task ParserOddities()
    {
        static Task<MatchParser> Parse(string json) => MatchParser.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(json)), default);
        const string game = """{"gameId":9900000001,"queueId":2400,"gameDuration":900,"gameModeMutators":[],"participants":[{"puuid":"a","challenges":{"puuid":"b","kills":9},"kills":3.0}]}""";
        var hidden = await Parse($$$"""{"games":[{"metadata":{"private":true},"json":{{{game}}} },{"metadata":{},"json":null}]}""");
        Check.Equal((0, true), (hidden.Games.Count, hidden.AnyPrivate));
        var one = await Parse($$$"""{"games":[{"json":{{{game}}},"metadata":{"private":false}}]}""");
        Check.Equal((1, 1, "a", 3), (one.Games.Count, one.Games[0].MapId ?? 0, one.Games[0].Players[0].Puuid, one.Games[0].Players[0].Kills));
        var broken = false;
        try { await Parse("""{"games":[{"json":{"gameId":1"""); } catch (JsonException) { broken = true; }
        Check.True(broken, "收到一半的回應不可以當成功");
    }

    // ───────────── 量測 ─────────────

    [Test("量測：解析一次 20 局的時間與配置量")]
    public static async Task MeasureParse()
    {
        // 用完整欄位的 3 局重複成 20 局，大小接近真的回應
        using var full = JsonDocument.Parse(Fixtures.Bytes("lcu/sgp-match-history.SUMMARY.full.json"));
        var games = full.RootElement.GetProperty("games").EnumerateArray().Select(g => JsonSerializer.Serialize(g)).ToList();
        var bytes = Encoding.UTF8.GetBytes($$"""{"games":[{{string.Join(',', Enumerable.Range(0, 20).Select(i => games[i % 3]))}}]}""");
        double Once(out long allocated)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            var count = MatchParser.ReadAsync(new MemoryStream(bytes), default).GetAwaiter().GetResult().Games.Count;
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check.Equal(20, count);
            return clock.Elapsed.TotalMilliseconds;
        }
        var first = Once(out _);
        for (var i = 0; i < 40; i++) Once(out _);
        await Task.Delay(500); // 等背景編譯換上最佳化的版本
        var times = Enumerable.Range(0, 21).Select(_ => Once(out long _)).Order().ToList();
        Once(out long used);
        Console.WriteLine($"    量測：20 局共 {bytes.Length / 1048576.0:0.00} MB，第一次 {first:0.0} 毫秒，之後中位數 {times[10]:0.0} 毫秒，配置 {used / 1024.0:0} KB");
        Check.True(used < 512 * 1024, $"配置太多：{used} 位元組");
    }

    [Test("量測：閒置時不送請求、幾乎不用 CPU（用環境變數 FROSTLINE_IDLE_SECONDS 調整秒數）", Quiet = true)]
    public static async Task MeasureIdle()
    {
        var seconds = double.Parse(Environment.GetEnvironmentVariable("FROSTLINE_IDLE_SECONDS") ?? "5");
        await using var rig = await Rig.AtAsync("Lobby");
        await rig.Until(s => s.Players.Count == 2, "大廳");
        await Task.Delay(1000);
        var requests = rig.Mock.Requests.Count;
        using var self = Process.GetCurrentProcess();
        var before = self.TotalProcessorTime;
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        self.Refresh();
        var used = (self.TotalProcessorTime - before).TotalMilliseconds;
        Console.WriteLine($"    量測：連著客戶端停在大廳 {seconds} 秒，CPU 時間共 {used:0.0} 毫秒（含模擬伺服器），等於整台電腦的 {used / seconds / 10 / Environment.ProcessorCount:0.0000}%");
        Check.Equal(requests, rig.Mock.Requests.Count, "閒置時的請求數");
        Check.True(used < seconds * 10, $"CPU 應低於單核 1%，實際 {used} 毫秒");
    }
}
