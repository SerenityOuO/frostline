using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.App;
using Frostline.Client;
using Frostline.Mine;
using Frostline.Mock;

namespace Frostline.Tests;

/// <summary>去讀自己的對戰紀錄，把小本子改成準的。</summary>
public static partial class MyGamesTests
{
    const string Me = "f057c0de-0001-4000-8000-000000000001";
    /// <summary>素材裡自己打過的大混戰，新到舊。9900000213 是經典風，不算。</summary>
    static readonly long[] Before = [9900000220, 9900000219, 9900000218, 9900000199];
    static readonly string[] Private = ["f057c0de", "霜線測試員", "雪球", "Frost", "不該出現的名字", "假人", "puuid", "gameName", "summoner"];

    static OwnMatch? ReadLast(Action<JsonNode>? change = null)
    {
        var game = JsonNode.Parse(Fixtures.Bytes("lcu/lcu-game.9900000500.json"))!;
        change?.Invoke(game);
        return OwnMatch.Read(JsonSerializer.SerializeToElement(game), Me);
    }

    /// <summary>自己編的一場：自己在第一位，紅方的最後一位什麼都是最高的。</summary>
    static OwnMatch Match(long id, Outcome result = Outcome.Win, int people = 10, int[]? augments = null, int[]? items = null) =>
        new(id, 2400, 1_798_000_000_000 + id, 1001, result, new(18, 5, 4, 3, 100, 50, 30, 20, 90, 80, 7, 60, 9000, 0, 0) { TeamKills = people > 1 ? 25 : null, TeamDamage = people > 1 ? 500 : null },
            0, [.. Enumerable.Range(0, people).Select(i => new Fighter(Yasuo + i, i < 5, 18, 5 + i, 4, 3, 100 + i, 90, 80, 7, 60, 9000) { Augments = i == 0 ? augments ?? [1134, 1201] : [1007], Items = i == 0 ? items ?? [3031] : [3006] })]);

    [Test("讀一場對戰紀錄：輸贏、擊殺、傷害、海克斯、裝備、兩隊加起來都對；名字和帳號編號完全沒有留下")]
    public static void ReadMatch()
    {
        var match = Check.NotNull(ReadLast());
        Check.Equal((Id, 2400, 1797940800000, 1082, Outcome.Loss, 0, 10), (match.Id, match.Queue, match.At, match.Seconds, match.Result, match.Me, match.Fighters.Count), "這一場");
        Check.Equal("""{"level":18,"kills":7,"deaths":4,"assists":9,"damage":40796,"physical":30872,"magic":5954,"pure":3970,"taken":29713,"healed":14221,"held":42,"towers":1631,"gold":15644,"quadras":0,"pentas":0,"teamKills":23,"teamDamage":175422,"best":[]}""",
            JsonSerializer.Serialize(match.Score, Json.Options), "自己的成績");
        var last = match.Fighters[^1];
        Check.Equal((86, false, 7, 2, 21, 32029, "1390,1018,2026,2018"), (last.Champion, last.Blue, last.Kills, last.Deaths, last.Assists, last.Damage, List(last.Augments)), "最後一位");
        Check.Equal("3006,6657,6662,3157,6694", List(match.Fighters[0].Items), "空格和飾品不算");
        var text = JsonSerializer.Serialize(match, Json.Options);
        foreach (var no in Private) Check.True(!text.Contains(no, StringComparison.OrdinalIgnoreCase), $"留下了「{no}」");
    }

    [Test("讀一場對戰紀錄：不到 5 分鐘、提早結束算重開；最高的那幾項寫得出來、都是零不算；認不出自己、沒寫輸贏、格式不對的整場不要")]
    public static void ReadOddMatch()
    {
        JsonNode Mine(JsonNode game) => game["participants"]![0]!["stats"]!;
        Check.Equal(Outcome.Remake, ReadLast(g => g["gameDuration"] = 299)!.Result, "不到 5 分鐘");
        Check.Equal(Outcome.Remake, ReadLast(g => Mine(g)["gameEndedInEarlySurrender"] = true)!.Result, "提早結束");
        Check.Equal(Outcome.Win, ReadLast(g => Mine(g)["win"] = true)!.Result, "贏了");
        Check.Equal("damage,held", string.Join(',', ReadLast(g => { Mine(g)["totalDamageDealtToChampions"] = 99999; Mine(g)["timeCCingOthers"] = 43; })!.Score.Best), "傷害最高，控場和別人並列最久");
        Check.Equal("", string.Join(',', ReadLast(g => { foreach (var p in g["participants"]!.AsArray()) p!["stats"]!["damageDealtToTurrets"] = 0; })!.Score.Best), "大家都沒打塔，不算最高");
        var alone = ReadLast(g => { foreach (var part in new[] { "participants", "participantIdentities" }) g[part] = new JsonArray(g[part]![0]!.DeepClone()); })!;
        Check.Equal((false, null, null, 0), (alone.Full, alone.Score.TeamKills, alone.Score.TeamDamage, alone.Score.Best.Count), "清單裡只有自己，不知道整隊");
        Check.True(ReadLast(g => g["participantIdentities"]![0]!["player"]!["puuid"] = "someone") is null, "認不出自己");
        Check.True(ReadLast(g => Mine(g).AsObject().Remove("win")) is null, "沒寫輸贏，不要當成輸");
        Check.True(ReadLast(g => g["participants"] = "壞掉") is null && OwnMatch.Read(default, Me) is null, "格式不對");
    }

    [Test("打完去讀自己的對戰紀錄：自己先離開、沒聽到輸贏也補得回來；漏看、看錯的海克斯改成準的；裝備照買的順序；查到就不再問")]
    public static async Task CatchUpAfterGame()
    {
        await using var desk = await Desk.PlayingAsync(100, m => (m.Filed, m.Worn) = (false, []), waits: [.. Enumerable.Repeat(.15, 40)]);
        await desk.WearAsync(3157);
        await desk.WearAsync(3006, 3157);
        desk.Pick(1180, 1134);   // 第二張看錯了，後面兩次沒認出來
        await desk.EndAsync(null, 1080);
        Check.Equal((null, "1180,1134"), (desk.Of(Id).Result, List(desk.Of(Id).Augments)), "剛打完只知道看到的");
        var asked = desk.Read().Count;
        await ClientTests.Wait(() => desk.Read().Count > asked + 4, "還查不到就再問");
        Check.True(desk.Of(Id).Score is null, "還是空的");

        desk.Mock.Filed = true;
        await ClientTests.Wait(() => desk.Games.Lacking([Id]).Count == 0, "補好了");
        var game = desk.Of(Id);
        Check.Equal((Outcome.Loss, 1082, 40796, 23), (game.Result!.Value, game.Length!.Value, game.Score!.Damage, game.Score.TeamKills!.Value), "照對戰紀錄");
        Check.Equal("1180,1323,3085,3063 3157,3006,6657,6662,6694", $"{List(game.Augments)} {List(game.Items)}", "海克斯、裝備");
        Check.Equal(Id, desk.Games.Ended, "還是結算畫面上的那一場");
        var table = Check.NotNull(desk.Games.TableOf(Id));
        Check.Equal((0, 10, 54345), (table.Me, table.Fighters.Count, table.Fighters.Max(f => f.Damage)), "兩隊");

        await Task.Delay(300);
        var total = desk.Read().Count;
        await Task.Delay(700);
        Check.Equal(total, desk.Read().Count, "查到就不再問");
        await desk.Up!.DisposeAsync();
        await desk.Games.DisposeAsync();
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(desk.File)!, "*", SearchOption.AllDirectories))
            foreach (var no in Private) Check.True(!File.ReadAllText(file).Contains(no, StringComparison.OrdinalIgnoreCase), $"{Path.GetFileName(file)} 裡有「{no}」");
        Check.True(!desk.Mock.Requests.Any(r => r.Path.Contains("match-history-query") || r.Path.Contains("entitlements") || Uri.UnescapeDataString(r.Path + r.Query).Contains("f057c0de")), "沒有拿權杖，也沒有指名查任何人");
        Check.Equal(JsonSerializer.Serialize(desk.Games.All), JsonSerializer.Serialize(Stored(desk.File)), "重開後讀回來一模一樣");
    }

    [Test("沒開霜線時打的也補得回來，別的模式不補；刪掉的不會再跑回來，重開霜線也一樣，復原的留著")]
    public static async Task CatchUpMissed()
    {
        var mock = new MockServer();
        await using var desk = new Desk(mock, waits: [0]);
        desk.Client.Start();
        await ClientTests.Wait(() => desk.Games.Lacking(Before).Count == 0, "一連上就補好");
        Check.Equal(List2(Before), List2(desk.Games.All.Select(g => g.Id)), "四場大混戰");
        Check.Equal("Win 84 14/6/38 3085,2127,2126,1018 1494", desk.Of(9900000220) is var g ? $"{g.Result} {g.Champion} {g.Score!.Kills}/{g.Score.Deaths}/{g.Score.Assists} {List(g.Augments)} {g.Length}" : "", "其中一場");
        Check.Equal(1797912973968, desk.Of(9900000220).At, "沒看到開打，用配好的時間");
        Check.Equal("list,9900000220,9900000219,9900000218,9900000199", string.Join(',', desk.Read()), "清單問一次，一場問一次，新的先問");

        desk.Games.Remove([Before[0], Before[1]]);
        desk.Games.Restore([Before[1]]);
        Check.Equal(10, Check.NotNull(desk.Games.TableOf(Before[1])).Fighters.Count, "復原的，兩隊還在");
        Check.True(desk.Games.TableOf(Before[0]) is null, "刪掉的看不到");
        await using var later = await desk.ReopenAsync([0]);
        await ClientTests.Wait(() => desk.Read().Count(r => r == "list") == 2, "重開又讀了一次");
        await Task.Delay(400);
        Check.Equal(List2(Before[1..]), List2(later.Games.All.Select(g => g.Id)), "刪掉的沒有跑回來");
        Check.Equal(6, desk.Read().Count, "都補好了就不用再一場一場問");
        Check.Equal("9900000199,9900000218,9900000219", string.Join(',', Directory.GetFiles(Path.ChangeExtension(desk.File, null)).Select(Path.GetFileNameWithoutExtension).Order()), "刪掉的那一場，兩隊的數字也刪了");
    }

    static string List2(IEnumerable<long> ids) => string.Join(',', ids);

    /// <summary>不經過客戶端的對戰紀錄。Recent 是 null 就是清單還問不到。</summary>
    sealed class Shelf : IOwnHistory
    {
        public OwnMatch[]? Recent;
        public OwnMatch[] Known = [];
        readonly List<string> _asked = [];
        public int Count { get { lock (_asked) return _asked.Count; } }
        /// <summary>上次看過以後又問了什麼：清單是 list，單局是編號。</summary>
        public string Asked() { lock (_asked) { var all = string.Join(',', _asked); _asked.Clear(); return all; } }
        public Task<IReadOnlyList<OwnMatch>?> RecentAsync(CancellationToken ct = default) { lock (_asked) _asked.Add("list"); return Task.FromResult<IReadOnlyList<OwnMatch>?>(Recent); }
        public Task<OwnAnswer> GetAsync(long id, CancellationToken ct = default) { lock (_asked) _asked.Add($"{id}"); return Task.FromResult(new OwnAnswer(Known.FirstOrDefault(m => m.Id == id))); }
    }

    [Test("記過、但已經被擠出最近 20 場的：照編號一樣補得回來；連編號都問不到的只問一次，重新連上客戶端才再試；清單還問不到時先不問")]
    public static async Task CatchUpPushedOut()
    {
        await using var games = Open(NewFile());
        foreach (var id in new long[] { 1, 2, 3 })   // 自己先離開的，都不知道輸贏
        {
            games.Follow(Playing(id));
            games.Follow(new GameSnapshot { Phase = GamePhase.Idle });
        }
        Check.Equal("3,2,1", List2(games.Lacking(games.All.Select(g => g.Id))), "三場都是空的");
        var shelf = new Shelf { Known = [Match(1), Match(3, Outcome.Loss)] };
        await using var up = new CatchUp(shelf, games) { Waits = [.. Enumerable.Repeat(.1, 30)], Gap = TimeSpan.Zero };
        GameSnapshot idle = new() { Phase = GamePhase.Idle, MyPuuid = Me }, loading = idle with { Phase = GamePhase.Loading }, offline = new() { Phase = GamePhase.Offline };
        // 至少會問幾次的，等到問了再多看一下，確定沒有多問
        async Task<string> After(GameSnapshot now, int least = 0)
        {
            up.Follow(now);
            await ClientTests.Wait(() => shelf.Count >= least, "去問了");
            await Task.Delay(500);
            return shelf.Asked();
        }

        var early = await After(idle, 3);
        Check.True(early.Split(',') is { Length: > 2 } tries && tries.All(a => a == "list"), $"客戶端還沒準備好，只問清單：{early}");
        shelf.Recent = [Match(3, Outcome.Loss, people: 1)];
        await ClientTests.Wait(() => games.Lacking([1, 3]).Count == 0, "補好了");
        await Task.Delay(400);
        Check.True(shelf.Asked().EndsWith("list,3,2,1"), "清單上的先問，再問更早的；都問過就停");
        Check.Equal("Loss, ,Win", string.Join(',', games.All.Select(g => $"{g.Result?.ToString() ?? " "}")), "查得到的補好了，查不到的留空");
        await After(loading);
        Check.Equal("list", await After(idle, 1), "又打完一場，查不到的不再問");
        await After(offline);
        Check.Equal("list,2", await After(idle, 2), "重新連上，再試一次");
    }

    [Test("一進對局就停下來，對局中一次都不問；打完再補，連上一場沒補到的一起")]
    public static async Task CatchUpNeverInGame()
    {
        var mock = new MockServer { Filed = false };
        mock.Fail("/lol-match-history/", 500);
        await mock.SetPhaseAsync("ChampSelect");
        await using var desk = new Desk(mock, waits: [.. Enumerable.Repeat(.1, 200)]);
        desk.Client.Start();
        await ClientTests.Wait(() => desk.Read().Count > 3, "選角時一直問不到，一直再試");
        mock.Game = (3, false, 40);
        await mock.SetPhaseAsync("InProgress");
        await desk.Until(s => s.Phase == GamePhase.Game, "開打");
        await Task.Delay(100);   // 開打前一刻送出的，要一點時間才會到
        mock.Recover();
        var asked = desk.Read().Count;
        await Task.Delay(1500);
        Check.Equal(asked, desk.Read().Count, "對局中");
        Check.True(await desk.Client.Own.RecentAsync() is null && await desk.Client.Own.GetAsync(Id) == default && desk.Read().Count == asked, "有人來要也不問");
        await desk.EndAsync("Win", 900);
        mock.Filed = true;
        await ClientTests.Wait(() => desk.Games.Lacking([Id, .. Before]).Count == 0, "打完都補好");
        Check.Equal((5, Outcome.Loss), (desk.Games.All.Count, desk.Of(Id).Result!.Value), "輸贏以對戰紀錄為準");
    }

    [Test("照對戰紀錄改過以後就不會再變：結果晚到、只有自己的那一份、再讀一次都不動它；正在打的不碰；沒有海克斯時留著看到的")]
    public static async Task LearnOnce()
    {
        var file = NewFile();
        await using var games = Open(file);
        games.Follow(Playing(1) with { Worn = [3031] });
        games.Follow(new LiveState { Phase = GamePhase.Game, Picked = [1305] });
        games.Learn([Match(1)]);
        Check.Equal((0, 0), (games.All.Count, games.Lacking([1]).Count), "還在打");
        games.Follow(new GameSnapshot { Phase = GamePhase.Lobby });
        var told = 0;
        games.Changed += () => told++;

        games.Learn([Match(1, people: 1, augments: [])]);
        Check.Equal(("1305", Outcome.Win, null, 1), (List(games.All[0].Augments), games.All[0].Result!.Value, games.All[0].Score!.TeamKills, games.Lacking([1]).Count), "清單先補上自己的；海克斯那裡沒寫就留著看到的");
        games.Learn([Match(1, people: 1)]);
        Check.Equal(1, told, "同一份不用再改");
        games.Learn([Match(1), Match(1), Match(2, Outcome.Loss)]);
        Check.Equal(("1134,1201", 25, 2), (List(games.All[1].Augments), games.All[1].Score!.TeamKills!.Value, told), "兩隊都在的那一份再補一次");
        games.Follow(Playing(1) with { Phase = GamePhase.Ended, Over = new(false, 990) });
        Check.Equal((Outcome.Win, 1001, 1L), (games.All[1].Result!.Value, games.All[1].Length!.Value, games.Ended!.Value), "晚到的結果不蓋掉準的");
        Check.True(games.TableOf(3) is null && games.TableOf(1) is { Me: 0, Fighters.Count: 10 }, "兩隊");
    }

    [Test("兩隊的數字存不進去：先補上自己的，下次再補一次；檔案壞了、不見了，那一場就是沒有，其他照常")]
    public static async Task TableTrouble()
    {
        var file = NewFile();
        var folder = Path.ChangeExtension(file, null);
        await using var games = Open(file);
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        File.WriteAllText(folder, "同名的檔案擋著，資料夾建不起來");
        games.Learn([Match(1)]);
        Check.Equal((Outcome.Win, null, 1), (games.All[0].Result!.Value, games.All[0].Score!.TeamDamage, games.Lacking([1]).Count), "自己的先有");
        await ClientTests.Wait(() => { try { File.Delete(folder); return true; } catch (IOException) { return false; } }, "刪得掉，防毒可能還在掃");
        games.Learn([Match(1), Match(2)]);
        Check.Equal((500, 0), (games.All[1].Score!.TeamDamage!.Value, games.Lacking([1, 2]).Count), "補好了");
        File.WriteAllText(Path.Combine(folder, "1.json"), "{\"me\":0,");
        File.Delete(Path.Combine(folder, "2.json"));
        Check.True(games.TableOf(1) is null && games.TableOf(2) is null && games.All.Count == 2, "壞掉、不見的");
        await games.DisposeAsync();
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"best\":[]", "\"best\":null"));
        Check.Equal(0, Stored(file).Length, "成績缺了一塊的那一筆不要，免得畫面壞掉");
    }

    [Test("網頁介面：成績跟著每一場一起給；一場的兩隊另外拿")]
    public static async Task ApiTable()
    {
        await using var games = Open(NewFile());
        games.Learn([Match(7)]);
        var bridge = new ApiBridge(Fixtures.Root, null!, null!, null!, new(null!, null!, null!, null!, Games: games));
        async Task<JsonNode> Get(string path) => JsonNode.Parse((await bridge.HandleAsync("GET", new("https://frostline.local/api/" + path), [])).Body)!;
        var one = (await Get("games"))["games"]![0]!;
        Check.Equal("5/4/3 100 500", $"{one["score"]!["kills"]}/{one["score"]!["deaths"]}/{one["score"]!["assists"]} {one["score"]!["damage"]} {one["score"]!["teamDamage"]}", "成績");
        var table = await Get("games/7");
        Check.Equal("""{"champion":157,"blue":true,"level":18,"kills":5,"deaths":4,"assists":3,"damage":100,"taken":90,"healed":80,"held":7,"towers":60,"gold":9000,"augments":[1134,1201],"items":[3031]}""",
            table["fighters"]![(int)table["me"]!]!.ToJsonString(), "自己那一位");
        Check.Equal(10, table["fighters"]!.AsArray().Count, "兩隊");
    }
}
