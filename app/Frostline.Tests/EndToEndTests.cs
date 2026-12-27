using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.Client;
using Frostline.Configuration;
using Frostline.Live;
using Frostline.Mine;
using Frostline.Mock;
using Frostline.Rating;
using Frostline.Stats;

namespace Frostline.Tests;

/// <summary>
/// 把正式程式的零件全部接起來，對著模擬客戶端走完一整場：大廳、配對、選角、載入、選兩次海克斯、結算、回大廳。
/// 只有四樣是假的：統計網站（StatsTests.FakeWeb）、看畫面的辨識、遊戲視窗、客戶端的接受按鈕。時鐘是真的，所以要跑半分鐘左右。
/// </summary>
public static class EndToEndTests
{
    const string Me = "f057c0de-0001-4000-8000-000000000001", HiddenId = "f057c0de-0001-4000-8000-000000000005";
    const string HiddenName = "不該出現的名字", Obfuscated = "f057c0de-0009";
    const string Server = "/match-history-query/", ClientMatches = "/lol-match-history/", ItemSets = "/lol-item-sets/";
    const long GameId = 9900000500;
    /// <summary>兩次海克斯之間買的：狂戰士護脛、無盡之刃。</summary>
    static readonly int[] Bought = [3006, 3031];

    /// <summary>畫面上現在有哪幾張卡，由劇本決定。</summary>
    sealed class FakeReader : IAugmentReader
    {
        public volatile int[] Cards = [];
        /// <summary>左鍵按著，游標在中間那張卡上。</summary>
        public volatile bool Down;
        public readonly ConcurrentQueue<string> Life = new();
        public Task PrepareAsync(CancellationToken ct = default) { Life.Enqueue("準備"); return Task.CompletedTask; }
        public void Release() => Life.Enqueue("釋放");
        public Task<IReadOnlyList<SeenAugment>> ReadAsync(nint gameWindow, IReadOnlyDictionary<int, AugmentInfo> known, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SeenAugment>>([.. Cards.Select((id, i) => new SeenAugment(id, .9, 500 + i * 340, 180, 296, 482))]);
        public Task<bool> IsFoldButtonAsync(nint gameWindow, int x, int y, CancellationToken ct = default) => Task.FromResult(false);
    }

    /// <summary>走完一場之後留下的所有東西。</summary>
    sealed record Round(List<LiveState> States, LiveState Final, string Opening, string Second, List<MockRequest> Requests,
        (int History, int Web) BeforeGame, (int History, int Web) AfterGame, bool RefusedInGame, bool OfflineInGame,
        byte[] ItemSets, string Overview, string Player, string FoundHidden, object? HiddenPlayer, string Database, string LogText, string ReaderLife, int RatingsChanged, int Accepts, AdviceDetail Page, Fit Fit, MyGame Mine, MyGame Proven, string MineFile);

    static readonly Lazy<Task<Round>> OneRound = new(PlayAsync);

    static string Dump(object? value) => JsonSerializer.Serialize(value, Json.Options);
    static List<LivePlayer> Everyone(LiveState s) => [.. s.Teams.SelectMany(t => t.Players)];
    static bool Settled(LiveState s, int players) => Everyone(s) is var all && all.Count == players && all.All(p => p.RatingState != "loading");

    static async Task<Round> PlayAsync()
    {
        var (before, echo) = (Paths.Data, Log.Echo);
        var log = new ConcurrentQueue<string>();
        (Paths.Data, Log.Echo) = (Path.Combine(before, "end-to-end"), log.Enqueue);
        try
        {
            var web = new StatsTests.FakeWeb();
            StatsTests.AddTaiwan(web);
            await using var mock = new MockServer { Password = "SECRET-PASSWORD", Token = "SECRET-TOKEN", Worn = [], Filed = false };
            var settings = new SettingsStore(Paths.SettingsFile);
            settings.Update(s => s with { AutoAccept = true });
            using var stats = new StatsSource(settings, web, polite: false);
            var button = new ClientTests.FakeButton(mock);
            var client = new GameClient(settings, mock.Options, button);
            var ratings = new RatingService(Paths.RatingsFile, stats);
            var reader = new FakeReader();
            var live = new LiveCoordinator(settings, stats, client, client.History, ratings, reader, findWindow: _ => 1, inFront: _ => true, mouse: () => (reader.Down, 1000, 400));
            var games = new MyGames(Path.Combine(Paths.Data, "my-games.json"), () => stats.GetStyleOfAsync());
            var catchUp = new CatchUp(client.Own, games) { Waits = [0, .. Enumerable.Repeat(.3, 100)], Gap = TimeSpan.FromMilliseconds(50) };
            client.Changed += games.Follow;
            client.Changed += catchUp.Follow;
            live.Changed += games.Follow;
            var states = new ConcurrentQueue<LiveState>();
            var ratingsChanged = 0;
            live.Changed += states.Enqueue;
            live.RatingsChanged += () => ratingsChanged++;

            Task Until(Func<LiveState, bool> ok, string what, double seconds = 25) => ClientTests.Wait(() => ok(live.Current), what, seconds);
            (int, int) Sent() => (mock.Requests.Count(r => r.Path.Contains(Server) || r.Path.Contains(ClientMatches)), web.Calls.Count);
            async Task PickMiddleAsync()
            {
                await Task.Delay(200);
                reader.Down = true;
                await Task.Delay(200);
                (reader.Cards, reader.Down) = ([], false);
            }

            live.Start();
            await Until(s => s.Phase == GamePhase.Idle, "連上");
            await ClientTests.Wait(() => ratings.GetPlayer(Me) is not null, "自己的戰績存起來");
            await mock.SetPhaseAsync("Lobby");
            await Until(s => s.Phase == GamePhase.Lobby, "大廳");
            await mock.SetPhaseAsync("Matchmaking");
            await Until(s => s.Phase == GamePhase.Queue, "配對");
            await mock.SetPhaseAsync("ReadyCheck");
            await ClientTests.Wait(() => button.Presses > 0, "自動接受");
            await mock.SetPhaseAsync("ChampSelect");
            await Until(s => s.Phase == GamePhase.Select && Everyone(s).Count == 5, "選角名單");
            await mock.FinishPicksAsync();
            await Until(s => s.Build is { Written: true } && Settled(s, 5), "出裝與隊友的分數", 20);
            var page = Check.NotNull(await stats.GetAdviceDetailAsync(157)); // 英雄頁現在的數字
            var fit = Check.NotNull(await stats.GetFitAsync(157));
            await mock.SetPhaseAsync("GameStart");
            await mock.SetPhaseAsync("InProgress");
            await Until(s => s.Phase == GamePhase.Loading && Settled(s, 10), "十個人的分數", 20);

            // 第二輪補查還在排隊就開打：剛好驗證它們會停下來
            mock.Game = (3, false, 5);
            await Until(s => s.Phase == GamePhase.Game, "開打");
            await Task.Delay(100); // 開打前一刻送出的請求，要一點時間才會到伺服器
            var atStart = Sent();
            reader.Cards = [3048, 3078, 1058];
            await Until(s => s.Augments is not null, "第一次海克斯");
            var opening = Dump(live.Current.Augments);
            await PickMiddleAsync();
            await Until(s => s.Augments is null, "第一次選完");
            var refused = false;
            try { await client.History.GetRecentAsync(Me); }
            catch (OperationCanceledException) { refused = true; }
            var offline = await stats.GetJsonAsync("data/never-asked.json") is null && await stats.GetAssetAsync("assets/never-asked.webp") is null;
            mock.Worn = Bought;
            await Until(s => s.Build is { Bought.Count: 2 }, "看到買了什麼");
            mock.Game = (7, true, 330);
            reader.Cards = [3048, 1323, 1206];
            await Until(s => s.Augments is not null, "第二次海克斯");
            var second = Dump(live.Current.Augments);
            await PickMiddleAsync();
            await Until(s => s.Augments is null, "第二次選完");
            (mock.Game, mock.Result) = ((8, false, 350), "Win");
            await ClientTests.Wait(() => client.Current.Over?.Won is not null, "聽到贏了");
            await Task.Delay(500);
            var atEnd = Sent();

            foreach (var phase in (string[])["WaitingForStats", "PreEndOfGame", "EndOfGame"]) await mock.SetPhaseAsync(phase);
            await Until(s => s.Phase == GamePhase.Ended, "結算");
            await ClientTests.Wait(() => Dump(ratings.GetPlayer(Me)).Contains($"{GameId}"), "這場存進資料庫", 15);
            var mine = games.All.Single(g => g.Id == GameId); // 還查不到對戰紀錄，只有自己看到的
            mock.Filed = true;
            await ClientTests.Wait(() => games.Lacking([GameId]).Count == 0, "照自己的對戰紀錄補好");
            var final = live.Current;
            await mock.SetPhaseAsync("Lobby");
            await Until(s => s is { Phase: GamePhase.Lobby, Teams.Count: 0 }, "回到大廳");

            var (overview, player, found, hidden) = (Dump(ratings.GetOverview(Me)), Dump(ratings.GetPlayer(Me)), Dump(ratings.Find(HiddenName)), ratings.GetPlayer(HiddenId));
            await live.DisposeAsync();
            await catchUp.DisposeAsync();
            await client.DisposeAsync();
            await games.DisposeAsync();
            ratings.Dispose(); // 關掉之後才讀得到寫完整的檔案
            return new([.. states], final, opening, second, [.. mock.Requests], atStart, atEnd, refused, offline, mock.ItemSets, overview, player, found, hidden,
                Encoding.UTF8.GetString(File.ReadAllBytes(Paths.RatingsFile)), string.Join('\n', log) + File.ReadAllText(Path.Combine(Paths.Logs, "frostline.log")),
                string.Join(' ', reader.Life), ratingsChanged, button.Presses, page, fit,
                mine, games.All.Single(g => g.Id == GameId), File.ReadAllText(Path.Combine(Paths.Data, "my-games.json")));
        }
        finally { (Paths.Data, Log.Echo) = (before, echo); }
    }

    [Test("整場：階段順序正確，十個人最後的狀態都對", Together = "整場")]
    public static async Task TenPlayers()
    {
        var round = await OneRound.Value;
        var phases = new List<GamePhase>();
        foreach (var s in round.States) if (phases.Count == 0 || phases[^1] != s.Phase) phases.Add(s.Phase);
        Check.Equal("Idle Lobby Queue Ready Select Loading Game Ended Lobby", string.Join(' ', phases));

        var all = Everyone(round.Final);
        Check.Equal("ready ready ready ready hidden ready ready ready ready few", string.Join(' ', all.Select(p => p.RatingState)));
        Check.Equal("157 99 54 1 22 222 412 17 103 86", string.Join(' ', all.Select(p => p.ChampionId)));
        Check.True(all[0].Me && all.Count(p => p.Me) == 1 && all[0].Name == "霜線測試員" && all[6].Name == "ゆきだるま試験" && all[9].Name == "剛裝好遊戲", "名字");
        Check.True(all.Where(p => p.RatingState == "ready").All(p => p is { Rating: not null, Record.Games: >= 20 }), "有分數的人都有戰績");
        Check.True(Everyone(round.States.Last(s => s.Phase == GamePhase.Game))[9] is { RatingState: "few", Rating: null, Record: null }, "沒有戰績的新玩家不給分數");
        Check.True(all[9] is { Rating: null, Record.Games: 1 }, "打完這一場才有第一筆");
        Check.Equal("1 1 2 2 - 3 3 3 - -", string.Join(' ', round.Final.Teams.SelectMany(t => t.Players.Select(p => p.Party is { } n ? $"{(t.Mine ? n : n + 2)}" : "-"))), "組隊");
        Check.True(round.Final.Teams is [{ Side: "blue", Mine: true, Rating: not null }, { Side: "red", Mine: false, Rating: not null }] && round.Final.MapId == 2, "兩隊與地圖");
        Check.Equal(1, round.Accepts, "只接受一次");
    }

    [Test("整場：隱藏的玩家從頭到尾沒有名字與分數，也沒有被查或被存", Together = "整場")]
    public static async Task HiddenPlayer()
    {
        var round = await OneRound.Value;
        var seen = round.States.SelectMany(Everyone).Where(p => p.Hidden || p.ChampionId == 22).ToList();
        Check.True(seen.Count > 10 && seen.All(p => p is { Hidden: true, RatingState: "hidden", Name: null, Rating: null, Record: null }), "名單");
        Check.True(round.HiddenPlayer is null && round.FoundHidden == """{"players":[]}""", "用識別碼和名字都查不到");
        foreach (var secret in (string[])[HiddenName, HiddenId, Obfuscated])
        {
            Check.True(!Dump(round.States).Contains(secret), "畫面");
            Check.True(!round.Overview.Contains(secret) && !round.Player.Contains(secret), "隱藏分頁");
            Check.True(!round.Database.Contains(secret), "資料庫");
            Check.True(!round.Requests.Any(r => Uri.UnescapeDataString(r.Path + r.Query).Contains(secret)), "請求");
        }
        Check.True(round.Database.Contains(Me), "資料庫裡看得到其他人，上面的檢查才算數");
    }

    [Test("整場：對局中零戰績請求、零統計請求；進行中的補查停掉", Together = "整場")]
    public static async Task SilentInGame()
    {
        var round = await OneRound.Value;
        Check.Equal(round.BeforeGame, round.AfterGame, "開打到結束之間的請求（戰績，統計）");
        Check.True(round.BeforeGame is { History: > 8, Web: > 5 }, $"開打前真的有查過：{round.BeforeGame}");
        Check.True(round.RefusedInGame && round.OfflineInGame, "對局中有人來要也不送");
        var further = round.Requests.Count(r => r.Path.Contains(Server) && r.Query.Contains("startIndex=20"));
        Check.True(further < 8, $"第二輪應該還沒查完就停了，結果查了 {further} 人，這樣驗不到「停下來」");
    }

    [Test("整場：出裝只換自己的那一份，開打前寫一次，寫之前有備份", Together = "整場")]
    public static async Task Build()
    {
        var round = await OneRound.Value;
        static JsonNode[] Sets(byte[] json) => [.. JsonNode.Parse(json)!["itemSets"]!.AsArray().Select(s => s!)];
        var (before, after) = (Sets(Fixtures.Bytes("lcu/item-sets.json")), Sets(round.ItemSets));
        Check.Equal("me 霜線｜犽宿（舊）", $"{before[0]["futureUnknownField"]?["keep"]} {before[^1]["title"]}", "範例裡最後一份是以前放進去的");
        Check.Equal(before.Length + 1, after.Length, "一套換成兩套");
        for (var i = 0; i < before.Length - 1; i++) Check.True(JsonNode.DeepEquals(before[i], after[i]), $"第 {i + 1} 份是別人的");
        Check.Equal("frostline-157-2400 霜線｜犽宿 暴擊 66.1%、frostline-157-2400-bruiser 霜線｜犽宿 戰士 64.9%", string.Join('、', after[(before.Length - 1)..].Select(s => $"{ClientTests.PlainId(s)} {s["title"]}")));
        Check.Equal(1, round.Requests.Count(r => r.Method == "PUT" && r.Path.Contains(ItemSets)), "寫入次數");
        // 開場手上和身上都是空的，對局頁每一派要和商店裡那幾套一字不差：流派、勝率、核心照順序
        static string Core(JsonNode set) => string.Join(',', set["blocks"]!.AsArray().Single(b => $"{b!["type"]}".StartsWith("核心"))!["items"]!.AsArray().Select(i => i!["id"]));
        var opening = Check.NotNull(round.States.First(s => s.Phase == GamePhase.Game).Ways).Select(w => $"霜線｜犽宿 {w.Name} {w.Rate * 100:0.0}%｜{string.Join(',', w.Core)}").ToList();
        foreach (var set in after[(before.Length - 1)..]) Check.True(opening.Contains($"{set["title"]}｜{Core(set)}"), $"商店寫 {set["title"]}｜{Core(set)}，對局頁是 {string.Join('、', opening)}");
        var backups = Directory.GetFiles(Path.Combine(Paths.Data, "end-to-end", "backups"), "item-sets-*.json");
        Check.True(backups.Length == 1 && JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllBytes(backups[0])), JsonNode.Parse(Fixtures.Bytes("lcu/item-sets.json"))), "備份和原本的一樣");
        var played = round.States.Where(s => s.Phase == GamePhase.Game).ToList();
        Check.True(played[0].Build is { Written: true, Problem: null, Items.Count: 6, Key: "crit", Icons.Count: 3, Bought.Count: 0, Next: null }, Dump(played[0].Build));
        var last = Check.NotNull(played[^1].Build);
        Check.Equal(string.Join(',', Bought.Order()), string.Join(',', last.Bought.Order()), "身上的裝備");
        Check.True(last.Next is { } next && last.Items.Contains(next) && !Bought.Contains(next), Dump(last));
        Check.Equal(Dump(last.Items), Dump(Check.NotNull(played[^1].Ways).Single(w => w.Key == last.Key).Items), "各流派裡有現在推的那一套");
    }

    [Test("整場：海克斯標籤用對第幾次的資料，評價和英雄頁一致；引擎用完就放掉", Together = "整場")]
    public static async Task Augments()
    {
        var round = await OneRound.Value;
        var champion = JsonDocument.Parse(Fixtures.Bytes("aramkit/champ157.json")).RootElement;
        var usual = champion.GetProperty("champion").GetProperty("stats").GetProperty("winRate").GetDouble();
        // 第一次拿了轟鳴低音（3078）、又買了兩件，第二次的提升要照這些、和那時候推的那一套算
        var fit = round.Fit;
        var outfit = fit.Choose([3078], Bought, fit.Choose([3078], [], fit.Choose([], [])));
        double Worth(int stage, int id) => round.Page.Advice.AugmentsByStage[stage][id].Value + (stage == 1 ? 0 : fit.Extra(id, [3078], Bought, outfit));
        Check.True(Math.Abs(Worth(2, 3048) - round.Page.Advice.AugmentsByStage[2][3048].Value) > .01, "範例裡這兩張要真的有差");
        foreach (var (text, stage, ids) in ((string, int, int[])[])[(round.Opening, 1, [3048, 3078, 1058]), (round.Second, 2, [3048, 1323, 1206])])
        {
            var shown = JsonSerializer.Deserialize<LiveAugments>(text, Json.Options)!;
            Check.Equal(stage, shown.Stage);
            Check.Equal(string.Join(',', ids), string.Join(',', shown.Offers.Select(o => o.Id)));
            var rows = champion.GetProperty("augments").GetProperty("stages").GetProperty($"{stage}").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetInt32());
            foreach (var o in shown.Offers)
            {
                var same = round.Page.Advice.AugmentsByStage[stage][o.Id];
                Check.Equal((same.Name, Worth(stage, o.Id)), (o.Name, o.Gain!.Value), $"第 {stage} 次：和英雄頁一樣");
                Check.Equal((stage, o.Id) == (2, 3048) ? "S" : same.Tier, o.Tier, $"第 {stage} 次 {o.Name} 的評級");
                Check.Near(rows[o.Id].GetProperty("winRate").GetDouble() - usual, round.Page.Augments[stage][o.Id].Aramkit!.Gain, 1e-9, $"第 {stage} 次 {o.Name}：用對第幾次的資料");
            }
            Check.Equal(ids.MaxBy(id => Worth(stage, id)), shown.Offers.Single(o => o.Best).Id, "推薦平均後最好的那張");
        }
        Check.Equal("3078,1323", string.Join(',', round.Final.Picked), "兩次都點中間那張");
        var styles = JsonSerializer.Deserialize<LiveAugments>(round.Opening, Json.Options)!.Offers[1].Styles;
        Check.True(styles.Count > 0 && styles.All(s => s.Rate is > .4 and < .8), $"轟鳴低音走各流派：{Dump(styles)}");
        Check.Equal(string.Join(' ', round.States.First(s => s.Phase == GamePhase.Game).Ways!.Select(w => w.Name).Where(name => styles.Any(s => s.Name == name))), string.Join(' ', styles.Select(s => s.Name)), "都是出裝那幾套的流派，先後也一樣");
        Check.True(round.LogText.Contains("海克斯判斷：2 次對 1 次"), "這場的紀錄裡只有殘忍（1323）");
        Check.Near(.1565, JsonSerializer.Deserialize<LiveAugments>(round.Opening, Json.Options)!.Offers[0].TaiwanGain!.Value, why: "台服提升");
        Check.Equal("準備 釋放", round.ReaderLife);
    }

    [Test("整場：打完的這一場存進資料庫，網頁會收到通知，每人的戰績都算進去", Together = "整場")]
    public static async Task Stored()
    {
        var round = await OneRound.Value;
        var player = JsonDocument.Parse(round.Player).RootElement;
        var last = player.GetProperty("matches")[0];
        Check.Equal((GameId, 157), (last.GetProperty("gameId").GetInt64(), last.GetProperty("championId").GetInt32()), "最新的一場");
        var overview = JsonDocument.Parse(round.Overview).RootElement;
        Check.True(overview.GetProperty("me").GetProperty("player").GetProperty("me").GetBoolean());
        Check.Equal("few", overview.GetProperty("check").GetProperty("status").GetString(), "場次還少，檢驗還不能下結論");
        Check.True(overview.GetProperty("recent").EnumerateArray().Any(p => p.GetProperty("name").GetString() == "剛裝好遊戲"), "第一次遇到的人也列得出來");
        Check.True(round.RatingsChanged > 2, "資料有更新要通知");
    }

    [Test("整場：自己的小本子記到兩次海克斯、裝備和輸贏，打完再照對戰紀錄改成準的；檔案裡沒有任何人的名字", Together = "整場")]
    public static async Task Notebook()
    {
        var round = await OneRound.Value;
        var mine = round.Mine;
        Check.Equal((GameId, 157, 350, Outcome.Win), (mine.Id, mine.Champion, mine.Length!.Value, mine.Result!.Value), "這一場");
        Check.Equal("3078,1323 3006,3031", $"{string.Join(',', mine.Augments)} {string.Join(',', mine.Items)}", "選了什麼、買了什麼");
        Check.True(mine.Score is null, "還沒讀到對戰紀錄");
        Check.Equal((1082, Outcome.Loss, "1180,1323,3085,3063", 175422), (round.Proven.Length!.Value, round.Proven.Result!.Value, string.Join(',', round.Proven.Augments), round.Proven.Score!.TeamDamage!.Value), "素材那一場寫的，和上面演的不一樣，以它為準");
        var file = JsonDocument.Parse(round.MineFile).RootElement;
        Check.Equal("games,gone,me", string.Join(',', file.EnumerateObject().Select(p => p.Name)), "檔案");
        Check.Equal("id,at,champion,length,result,style,augments,items,bought,score,by", string.Join(',', file.GetProperty("games")[0].EnumerateObject().Select(p => p.Name)), "只有這些欄位");
        Check.True(round.MineFile.All(char.IsAscii), "沒有任何人的名字");
    }

    [Test("整場：紀錄檔沒有權杖、密碼、玩家編號與任何人的名字", Together = "整場")]
    public static async Task CleanLog()
    {
        var round = await OneRound.Value;
        Check.True(round.LogText.Contains("遊戲階段：對局中") && round.LogText.Contains("已自動接受（按了 1 次）"), "紀錄應該有內容");
        var world = JsonDocument.Parse(Fixtures.Bytes("lcu/sgp-world.compact.json")).RootElement.GetProperty("games").EnumerateArray()
            .SelectMany(g => g.GetProperty("json").GetProperty("participants").EnumerateArray()).Select(p => p.GetProperty("riotIdGameName").GetString()!);
        var known = JsonDocument.Parse(Fixtures.Bytes("lcu/players.json")).RootElement.GetProperty("players").EnumerateArray().Select(p => p.GetProperty("gameName").GetString()!);
        string[] names = [.. world.Concat(known).Where(n => n.Length > 0).Distinct()];
        Check.True(names.Length > 50, "要真的有名字可以對");
        foreach (var secret in names.Concat(["SECRET", "f057c0de", Convert.ToBase64String("riot:SECRET-PASSWORD"u8), "Bearer"]))
            Check.True(!round.LogText.Contains(secret), $"紀錄檔出現了「{secret}」");
    }
}
