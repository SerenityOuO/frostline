using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.App;
using Frostline.Client;
using Frostline.Mine;

namespace Frostline.Tests;

/// <summary>戰績依帳號分開：登入哪個就只看哪個；分帳號以前記的，能認的自己認，認不出來的才問。</summary>
public static partial class MyGamesTests
{
    const string Other = "f057c0de-0002-4000-8000-000000000002";
    static GameSnapshot At(string? puuid, GamePhase phase = GamePhase.Idle) => new() { Phase = phase, MyPuuid = puuid };
    static OwnMatch Of(string puuid, OwnMatch match) => match with { By = MyGame.CodeOf(puuid) };
    static string Ids(MyGames games) => List2(games.All.Select(g => g.Id));

    [Test("兩個帳號各看各的、各刪各的；客戶端關了還是看最後那一個，重開霜線也一樣；檔案裡看不出是哪個帳號")]
    public static async Task AccountsApart()
    {
        var file = NewFile();
        var games = Open(file);
        games.Follow(At(Me));
        games.Learn([Of(Me, Match(1)), Of(Me, Match(2)), Of(Other, Match(3))]);
        Check.Equal("2,1", Ids(games), "第一個帳號");
        var told = 0;
        games.Changed += () => told++;
        games.Follow(At(Other));
        games.Follow(At(Other, GamePhase.Lobby));
        Check.Equal(("3", 1), (Ids(games), told), "換帳號，只通知一次");
        games.Remove([1, 2, 3]);
        Check.Equal("", Ids(games), "只刪得到自己的");
        games.Restore([1, 2, 3]);
        games.Follow(At(null, GamePhase.Offline));
        Check.Equal("3", Ids(games), "客戶端關了");
        await games.DisposeAsync();

        var later = Open(file);
        Check.Equal("3", Ids(later), "重開霜線，還沒登入");
        later.Follow(At(Me));
        Check.Equal("2,1", Ids(later), "換回來，一場都沒少");
        Check.True(later.TableOf(2) is not null && later.TableOf(3) is null, "別的帳號的點不開");
        await later.DisposeAsync();   // 寫完了才讀得到
        foreach (var no in Private) Check.True(!File.ReadAllText(file).Contains(no, StringComparison.OrdinalIgnoreCase), $"檔案裡有「{no}」");
    }

    [Test("兩個帳號打過同一場：各記一筆，點開各自認得出自己；一個刪了，另一個的還在")]
    public static async Task AccountsSameMatch()
    {
        var file = NewFile();
        var mine = Match(1);
        var theirs = mine with { Me = 7, Score = mine.Score with { Damage = mine.Fighters[7].Damage, Taken = mine.Fighters[7].Taken }, Result = Outcome.Loss };
        var games = Open(file);
        games.Follow(At(Me));
        games.Learn([Of(Me, mine), Of(Other, theirs)]);
        Check.Equal((Yasuo, Outcome.Win, 0), (games.All[0].Champion, games.All[0].Result!.Value, games.TableOf(1)!.Me), "自己的");
        games.Remove([1]);
        await games.DisposeAsync();
        await using var later = Open(file);
        later.Follow(At(Other));
        Check.Equal((Yasuo + 7, Outcome.Loss, 7), (later.All[0].Champion, later.All[0].Result!.Value, later.TableOf(1)!.Me), "另一個帳號的");
    }

    /// <summary>分帳號以前留下的檔案：1、2、3、4 都沒寫是誰打的。</summary>
    static async Task<string> OldFileAsync()
    {
        var file = NewFile();
        await using (var games = Open(file)) games.Learn([Match(1), Match(2), Match(3), Match(4)]);
        var book = JsonNode.Parse(File.ReadAllText(file))!;
        foreach (var game in book["games"]!.AsArray()) { game!.AsObject().Remove("by"); game.AsObject().Remove("not"); }
        book.AsObject().Remove("me");
        File.WriteAllText(file, book.ToJsonString());
        return file;
    }

    /// <summary>誰登入，就照誰的回答。</summary>
    sealed class Records(Func<string> me) : IOwnHistory
    {
        public readonly Dictionary<long, string> Owners = [];
        public readonly List<long> Asked = [];
        public Task<IReadOnlyList<OwnMatch>?> RecentAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OwnMatch>?>([.. Owners.Where(o => o.Key == 4 && o.Value == me()).Select(o => Of(me(), Match(o.Key, people: 1)))]);
        public Task<OwnAnswer> GetAsync(long id, CancellationToken ct = default)
        {
            lock (Asked) Asked.Add(id);
            return Task.FromResult(!Owners.TryGetValue(id, out var owner) ? default : owner == me() ? new(Of(owner, Match(id))) : new OwnAnswer(null, true));
        }
    }

    [Test("分帳號以前記的：還沒登入時照舊全部看得到；登入後照編號認出自己的，不是自己的留給下一個帳號，都不知道的才問；答完、收回、重開都對")]
    public static async Task OldGamesFindTheirOwner()
    {
        var file = await OldFileAsync();
        var me = Me;
        var records = new Records(() => me) { Owners = { [1] = Me, [2] = Other, [4] = Me } };   // 3 連客戶端也查不到
        var games = Open(file);
        Check.Equal(("4,3,2,1", 0, 0), (Ids(games), games.Unsure.Count, games.Unasked.Count), "還沒登入過");
        var up = new CatchUp(records, games) { Waits = [.. Enumerable.Repeat(.05, 20)], Gap = TimeSpan.Zero };
        void Now(GameSnapshot now) { games.Follow(now); up.Follow(now); }

        Now(At(Me));
        Check.Equal("4,3,2,1", List2(games.Unasked), "剛登入，都還沒認");
        await ClientTests.Wait(() => games.Unsure.Count > 0, "認完了");
        Check.Equal(("4,1", "3", 0), (Ids(games), List2(games.Unsure.Select(g => g.Id)), games.Unasked.Count), "自己的、要問的");
        lock (records.Asked) Check.Equal((0, 1, 1, 4), (records.Asked.Count(i => i == 4), records.Asked.Count(i => i == 1), records.Asked.Count(i => i == 2), records.Asked.Count(i => i == 3)), "清單上有的不用再問，知道答案的只問一次，查不到的多試幾次");
        Check.Equal(10, Check.NotNull(games.TableOf(1)).Fighters.Count, "兩隊的數字還在");

        games.Settle([3, 2], true);
        Check.Equal("4,3,1", Ids(games), "確定不是自己的，答是也不算");
        games.Settle([3], null);
        Check.Equal(("4,1", 1), (Ids(games), games.Unsure.Count), "收回");
        games.Settle([3], false);
        Check.Equal(("4,1", 0, 0), (Ids(games), games.Unsure.Count, games.Unasked.Count), "不是，就不再問");
        await up.DisposeAsync();
        await games.DisposeAsync();

        games = Open(file);
        up = new CatchUp(records, games) { Waits = [.. Enumerable.Repeat(.05, 20)], Gap = TimeSpan.Zero };
        Now(At(Me));
        Check.Equal((0, 0), (games.Unsure.Count, games.Unasked.Count), "重開後答過的不再問");
        Now(At(null, GamePhase.Offline));
        me = Other;
        Now(At(Other));
        await ClientTests.Wait(() => games.Unsure.Count > 0, "換帳號，再認一次");
        Check.Equal(("2", "3"), (Ids(games), List2(games.Unsure.Select(g => g.Id))), "另一個帳號");
        games.Settle([3], true);
        await up.DisposeAsync();
        await games.DisposeAsync();
        Check.Equal("3,2", List2(Stored(file).Select(g => g.Id)), "重開後還是他的");
    }

    [Test("霜線在對局中才開、還問不到是哪個帳號：先照記，不會算到上次那個帳號；知道了就歸過去，裝備不會斷")]
    public static async Task AccountKnownLate()
    {
        var file = NewFile();
        await using (var before = Open(file)) { before.Follow(At(Me)); before.Learn([Of(Me, Match(1))]); }
        await using var games = Open(file);
        games.Follow(Playing(9) with { Worn = [3031] });
        games.Follow(new LiveState { Phase = GamePhase.Game, Picked = [1305] });
        Check.Equal("1", Ids(games), "還在打");
        games.Follow(Playing(9) with { Worn = [3031, 3006], MyPuuid = Other });
        games.Follow(At(Other));
        Check.Equal(("9", "3031,3006", "1305", 0), (Ids(games), List(games.All[0].Items), List(games.All[0].Augments), games.Unasked.Count), "歸給現在這個帳號");
        games.Follow(At(Me));
        Check.Equal("1", Ids(games), "上次那個帳號沒有多一場");
    }

    [Test("一場裡有沒有自己：十個人都寫了是誰、都不是自己，才算不是；少寫一個就不知道")]
    public static void MatchWithoutMe()
    {
        bool Without(string me, Action<JsonNode>? change = null)
        {
            var game = JsonNode.Parse(Fixtures.Bytes("lcu/lcu-game.9900000500.json"))!;
            change?.Invoke(game);
            return OwnMatch.Without(JsonSerializer.SerializeToElement(game), me);
        }
        Check.True(!Without(Me) && Without("someone"), "有自己、沒有自己");
        Check.True(!Without("someone", g => g["participantIdentities"]![3]!["player"]!["puuid"] = "00000000-0000-0000-0000-000000000000"), "有人沒寫");
        Check.True(!Without("someone", g => g["participantIdentities"] = new JsonArray()) && !OwnMatch.Without(default, Me), "整段沒有");
        Check.True(MyGame.CodeOf(Me) is { Length: 16 } code && code == MyGame.CodeOf(Me) && code != MyGame.CodeOf(Other), "代碼");
    }

    [Test("網頁介面：認不出的另外列；回答和收回都回最新的整份，不帶帳號代碼")]
    public static async Task ApiAccounts()
    {
        await using var games = Open(await OldFileAsync());
        games.Follow(At(Me));
        var bridge = new ApiBridge(Fixtures.Root, null!, null!, null!, new(null!, null!, null!, null!, Games: games));
        async Task<string> Call(string path, string? body = null)
        {
            var text = Encoding.UTF8.GetString((await bridge.HandleAsync(body is null ? "GET" : "POST", new("https://frostline.local/api/" + path), Encoding.UTF8.GetBytes(body ?? ""))).Body);
            Check.True(!text.Contains(MyGame.CodeOf(Me)), "帶了代碼");
            var now = JsonNode.Parse(text)!;
            string Of(string key) => List2(now[key]!.AsArray().Select(g => (long)g!["id"]!));
            return $"{Of("games")}|{Of("unsure")}|{now["asking"]}";
        }
        Check.Equal("||4", await Call("games"), "還在認");
        games.GiveUp([1, 2, 3, 4]);
        Check.Equal("|4,3,2,1|0", await Call("games"), "要問的");
        Check.Equal("2,1|4,3|0", await Call("games/mine", """{"ids":[1,2]}"""), "是");
        Check.Equal("2,1|4|0", await Call("games/other", """{"ids":[3]}"""), "不是");
        Check.Equal("1|4,3,2|0", await Call("games/unsure", """{"ids":[2,3]}"""), "收回");
    }
}
