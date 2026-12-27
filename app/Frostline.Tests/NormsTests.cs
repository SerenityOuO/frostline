using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Frostline.App;
using Frostline.Mine;
using Frostline.Stats;

namespace Frostline.Tests;

/// <summary>大家的平均：只拿自己玩過的英雄，一位一版只拿一次；拿不到、還沒拿到都不擋住畫面。</summary>
public static class NormsTests
{
    /// <summary>假的 ARAMKit：記下問過哪些檔。</summary>
    sealed class Kit
    {
        public ConcurrentQueue<string> Asked { get; } = new();
        public string Version = "16.24", Path = "data/a";
        public Func<int, object?> Give = id => One(id);
        public bool Offline, Paused;
        public SemaphoreSlim? Gate;
        public string Details => string.Join(',', Asked.Where(p => p.Contains("champion-details")).Select(p => System.IO.Path.GetFileNameWithoutExtension(p)));

        public Norms Open(string file) => new(file, GetAsync, () => Paused);

        public static object One(int id, double games = 50_000) => new
        {
            champion = new { id, stats = new { sampleCount = games, gameDuration = 1000.0 + id, damageShare = .2, killParticipation = .6, deaths = 10, damageTaken = 30000, timeCcingOthers = 25.5, damageDealtToTurrets = 1500 } },
        };
        public async Task<byte[]?> GetAsync(string path)
        {
            Asked.Enqueue(path);
            if (Offline) throw new HttpRequestException("沒有網路");
            if (path == "data/versions.json") return JsonSerializer.SerializeToUtf8Bytes(new { latest = Version, versions = new[] { new { version = Version, dataPath = Path }, new { version = "16.1", dataPath = "data/old" } } });
            if (Gate is not null) await Gate.WaitAsync();
            if (Paused || !path.StartsWith(Path + "/stats/all/champion-details/")) return null;
            return Give(int.Parse(System.IO.Path.GetFileNameWithoutExtension(path))) is { } one ? JsonSerializer.SerializeToUtf8Bytes(one) : null;
        }
    }

    static string NewFile() => System.IO.Path.Combine(Directory.CreateDirectory(System.IO.Path.Combine(Paths.Data, "norms-" + Guid.NewGuid().ToString("N")[..8])).FullName, "norms.json");
    static async Task Until(Func<bool> ok, string what)
    {
        for (var i = 0; !ok(); i++) { if (i > 400) throw new CheckFailed("等不到：" + what); await Task.Delay(20); }
    }
    static string Has(Norms norms, params int[] ids) => string.Join(',', norms.Look(ids).Known.Keys);

    [Test("大家的平均：手上有的馬上給，沒有的照順序在背景拿，拿到一位通知一次；重開霜線不用再拿")]
    public static async Task FillsInBehind()
    {
        var (file, kit) = (NewFile(), new Kit { Gate = new(0) });
        var norms = kit.Open(file);
        var told = 0;
        norms.Changed += () => Interlocked.Increment(ref told);
        var (known, busy) = norms.Look([3, 1, 2]);
        Check.Equal((0, true), (known.Count, busy), "一開始是空的，正在拿");
        kit.Gate.Release();
        await Until(() => Volatile.Read(ref told) == 1, "第一位");
        Check.Equal("3", Has(norms, 1, 2, 3), "玩最多的先");
        kit.Gate.Release(2);
        await Until(() => Has(norms, 1, 2, 3) == "1,2,3", "全部");
        Check.True(!norms.Look([1, 2, 3]).Busy, "拿齊了");
        var one = norms.Look([3]).Known[3];
        Check.Equal(new Norm("16.24", 50_000, 1003, .2, .6, 10, 30000, 25.5, 1500), one);

        await Until(() => File.Exists(file), "存檔");
        var again = new Kit();
        var later = again.Open(file);
        Check.Equal("1,2,3", Has(later, 1, 2, 3), "重開霜線");
        await Until(() => !again.Asked.IsEmpty, "看一次是不是同一版");
        await Task.Delay(150);
        Check.Equal("", again.Details, "一位都不用再拿");
    }

    [Test("大家的平均：每天換一份新的不重抓，改版才重抓；新的到之前先用舊的，新版場數太少也先用舊的")]
    public static async Task OncePerVersion()
    {
        var (file, kit) = (NewFile(), new Kit());
        var norms = kit.Open(file);
        norms.Look([1, 2]);
        await Until(() => Has(norms, 1, 2) == "1,2", "第一次");
        kit.Path = "data/b";   // 隔天的資料，同一版
        norms.Look([1, 2]);
        await Task.Delay(200);
        Check.Equal("1,2", kit.Details, "同一版只拿一次");

        (kit.Version, kit.Path, kit.Give) = ("16.25", "data/c", id => Kit.One(id, id == 1 ? 9_999 : 80_000));
        Check.Equal((50_000L, false), (norms.Look([1, 2]).Known[2].Games, norms.Look([1, 2]).Busy), "先給舊的，畫面不用等");
        await Until(() => norms.Look([1, 2]).Known[2].Games == 80_000, "換成新版的");
        Check.Equal("16.24", norms.Look([1, 2]).Known[1].Of, "不到一萬場，留著上一版的");
        var asked = kit.Details;
        norms.Look([1, 2]);
        await Task.Delay(200);
        Check.Equal(asked, kit.Details, "同一份不夠的不再問");
        kit.Path = "data/d";
        kit.Give = id => Kit.One(id, 20_000);
        norms.Look([1, 2]);
        await Until(() => norms.Look([1, 2]).Known[1].Of == "16.25", "隔天夠多了就換");
        Check.Equal(80_000L, norms.Look([1, 2]).Known[2].Games, "已經是這一版的不動");
    }

    [Test("大家的平均：連不上、對局中、沒有這位的資料、來源改格式，都會說不用再等，也不會一直重問")]
    public static async Task GivesUpQuietly()
    {
        foreach (var (name, make) in new (string, Func<Kit>)[]
        {
            ("連不上", () => new Kit { Offline = true }),
            ("沒有這位的資料", () => new Kit { Give = _ => null }),
            ("改了格式", () => new Kit { Give = _ => new { hero = 1 } }),
            ("對局中", () => new Kit { Paused = true }),
        })
        {
            var kit = make();
            var norms = kit.Open(NewFile());
            norms.Changed += () => norms.Look([7]);   // 網頁收到通知就會再問一次
            norms.Look([7]);
            await Until(() => !norms.Look([7]).Busy, name + "：不用再等");
            var asked = kit.Asked.Count;
            await Task.Delay(200);
            Check.True(kit.Asked.Count(p => p.Contains("details")) <= 1 && kit.Asked.Count < asked + 5, $"{name}：問了 {kit.Asked.Count} 次");
            Check.Equal("", Has(norms, 7), name);
        }
        var paused = new Kit { Paused = true };
        var waits = paused.Open(NewFile());
        waits.Look([7]);
        Check.True(paused.Asked.IsEmpty, "對局中什麼都不問");
        paused.Paused = false;
        waits.Look([7]);
        await Until(() => Has(waits, 7) == "7", "打完就接著拿");

        var broken = NewFile();
        File.WriteAllText(broken, "{壞掉");
        var fresh = new Kit().Open(broken);
        fresh.Look([7]);
        await Until(() => Has(fresh, 7) == "7", "存的檔壞了就重拿");
    }

    [Test("/api/norms：只給自己打過、有輸贏的英雄，玩最多的先拿，正在看的那一位排最前面")]
    public static async Task Route()
    {
        static OwnMatch Of(long id, int champion, Outcome result) => new(id, 2400, 1_790_000_000_000 + id, 1200, result, new(18, 5, 4, 3, 100, 50, 30, 20, 90, 80, 7, 60, 9000, 0, 0), 0, [new(champion, true, 18, 5, 4, 3, 100, 90, 80, 7, 60, 9000)]);
        await using var games = new MyGames(NewFile(), () => Task.FromResult<StyleOf?>(null));
        games.Learn([Of(1, 157, Outcome.Win), Of(2, 13, Outcome.Win), Of(3, 13, Outcome.Loss), Of(4, 99, Outcome.Remake), Of(5, 22, Outcome.Loss)]);
        var kit = new Kit { Gate = new(0) };
        var bridge = new ApiBridge(Fixtures.Root, null!, null!, null!, new(null!, null!, null!, null!, Games: games, Norms: kit.Open(NewFile())));
        async Task<(int Status, JsonElement Body)> Ask(string path)
        {
            var reply = await bridge.HandleAsync("GET", new("https://frostline.local/api/" + path), []);
            return (reply.Status, JsonDocument.Parse(Encoding.UTF8.GetString(reply.Body)).RootElement);
        }
        Check.True((await Ask("norms")).Body.GetProperty("busy").GetBoolean(), "正在拿");
        await Until(() => kit.Details != "", "開始拿");
        await Ask("norms/22");
        kit.Gate.Release(9);
        await Until(() => Ask("norms").Result.Body.GetProperty("champions").EnumerateObject().Count() == 3, "三位");
        Check.Equal("13,22,157", kit.Details, "最常玩的先；中途點開 22，下一個就拿他；重開的那一場不算");
        var body = (await Ask("norms")).Body;
        Check.Equal("{\"of\":\"16.24\",\"games\":50000,\"length\":1022,\"share\":0.2,\"join\":0.6,\"deaths\":10,\"taken\":30000,\"held\":25.5,\"towers\":1500}", body.GetProperty("champions").GetProperty("22").GetRawText());
        Check.Equal((400, 400), ((await Ask("norms/abc")).Status, (await Ask("norms/0")).Status));
    }

    [Test("大家的平均：真的格式讀得懂，數字和來源一樣")]
    public static async Task RealFile()
    {
        var real = JsonDocument.Parse(Fixtures.Bytes("aramkit/champ157.json")).RootElement.Clone();
        var norms = new Kit { Give = _ => real }.Open(NewFile());
        norms.Look([157]);
        await Until(() => Has(norms, 157) == "157", "犽宿");
        var (one, stats) = (norms.Look([157]).Known[157], real.GetProperty("champion").GetProperty("stats"));
        double Of(string name) => stats.GetProperty(name).GetDouble();
        Check.Equal(new Norm("16.24", (long)Of("sampleCount"), Of("gameDuration"), Of("damageShare"), Of("killParticipation"), Of("deaths"), Of("damageTaken"), Of("timeCcingOthers"), Of("damageDealtToTurrets")), one);
    }
}
