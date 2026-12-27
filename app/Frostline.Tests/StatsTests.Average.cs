using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.App;
using Frostline.Live;
using Frostline.Stats;

namespace Frostline.Tests;

/// <summary>三個網站的平均、版本核對，和 AramHex 的下載。</summary>
public static partial class StatsTests
{
    const string HexLatest = "hex:latest.json", HexFolder = "hex:patches/16.24/normal/";

    // ───────────── 小樣本 ─────────────

    static string Rankings(params (int Id, string Tier, long Games, double Rate)[] rows) => JsonSerializer.Serialize(new { rows = rows.Select(Row) });
    static object Row((int Id, string Tier, long Games, double Rate) r, int i) => new { id = r.Id, rank = i + 1, tier = r.Tier, winRate = r.Rate, sampleCount = r.Games };

    static string Details(int id, long games, double rate, (int, string, long, double)[] all, (int, string, long, double)[] first) => JsonSerializer.Serialize(new
    {
        champion = new { id, stats = new { winRate = rate, sampleCount = games } },
        skills = Array.Empty<object>(),
        augments = new { all = all.Select(Row), stages = new Dictionary<string, object> { ["1"] = first.Select(Row), ["2"] = Array.Empty<object>(), ["3"] = Array.Empty<object>(), ["4"] = Array.Empty<object>() } },
        builds = new { filtered = new { archetypes = Array.Empty<object>() } },
    });

    static string HexTable(params (int Id, long Games, double Rate)[] rows) =>
        JsonSerializer.Serialize(rows.ToDictionary(r => $"{r.Id}", r => new { games = r.Games, wins = 0, win_rate = r.Rate, low_sample = r.Games < 3000 }));

    /// <summary>AramHex 的目錄檔與兩個統計檔。broken 是真的有這個檔、但雜湊對不上。</summary>
    static void AddAramHex(FakeWeb web, string heroes, string augments, int seq = 28, string version = "16.24", bool broken = false, string? highHeroes = null)
    {
        static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var folder = $"patches/{version}/normal";
        var latest = JsonSerializer.Serialize(new
        {
            patch = version, path = folder, seq, snapshot_at = "2026-12-18T01:00:00+08:00", matches = 5,
            files = new Dictionary<string, object>
            {
                ["heroes.json"] = new { sha256 = Hash(heroes), size = heroes.Length },
                ["hero_augments.json"] = new { sha256 = broken ? Hash("別的內容") : Hash(augments), size = augments.Length },
                ["bands/high/heroes.json"] = new { sha256 = Hash(highHeroes ?? heroes), size = 1 },
                ["bands/high/hero_augments.json"] = new { sha256 = Hash(augments), size = 1 },
            },
        });
        web.Bodies[HexLatest] = (latest, $"\"{Hash(latest)}\"");
        web.Bodies[$"hex:{folder}/heroes.json"] = (heroes, "\"h\"");
        web.Bodies[$"hex:{folder}/hero_augments.json"] = (augments, "\"a\"");
        web.Bodies[$"hex:{folder}/bands/high/heroes.json"] = (highHeroes ?? heroes, "\"hh\"");
        web.Bodies[$"hex:{folder}/bands/high/hero_augments.json"] = (augments, "\"ha\"");
    }

    static void AddTaiwanTable(FakeWeb web, (int Id, long Games, double Rate)[] champions, (int Id, long Games, double Rate)[]? augments = null, string? perChampion = null, string version = "16.24")
    {
        static Dictionary<string, object> Table((int Id, long Games, double Rate)[] rows) => rows.ToDictionary(r => $"{r.Id}", r => (object)new { g = r.Games, wr = r.Rate });
        AddTaiwan(web, JsonSerializer.Serialize(new { patch_prefix = version, detailVersion = "20261222-9de28592bd4b", champs = Table(champions), augs = Table(augments ?? [(3048, 500, .5)]) }),
            perChampion ?? """{"157":{"kGold":[{"id":3048,"g":500,"wr":0.5}]}}""");
    }

    static readonly (int, string, long, double)[] KitChampions = [(157, "S", 1_000_000, .60), (54, "S", 100_000, .59), (99, "A", 1000, .52), (22, "A", 1000, .51), (1, "B", 1000, .48), (2, "B", 1000, .47)];
    static readonly (int, long, double)[] HexChampions = [(157, 1_000_000, .60), (54, 300_000, .57), (1, 3000, .48), (3, 3000, .50)];
    static readonly (int, long, double)[] TaiwanChampions = [(157, 1_000_000, .50), (99, 11300, .56), (22, 1130, .49), (3, 3000, .46)];
    const string HexNothing = """{"157":{"3048":{"games":1000,"win_rate":0.5}}}""";

    /// <summary>三站都有、每位英雄的場數與勝率都不同的英雄排行。</summary>
    static void AddThree(Box box)
    {
        box.Web.Bodies[Ranking] = (Rankings(KitChampions), "\"r\"");
        AddAramHex(box.Web, HexTable(HexChampions), HexNothing);
        AddTaiwanTable(box.Web, TaiwanChampions);
    }

    static string Told(IReadOnlyDictionary<int, ChampionRank> ranks) => string.Join(' ', ranks.OrderBy(r => r.Value.Rank).Select(r => $"{r.Key}{r.Value.Tier}"));
    static string Told(IEnumerable<SourceInfo> sources) => string.Join(' ', sources.Select(s => $"{s.Id}:{s.Version ?? "無"}:{(s.Used ? "用" : s.Reason)}"));

    // ───────────── 算法 ─────────────

    [Test("平均：國服兩站照場數；台服場數越少比重越低，最多一半；只有一站就是那一站的數字")]
    public static void Mixing()
    {
        Check.Near(.575, Averages.Mix(new(100, .5), new(300, .6), default).Rate);
        double Weight(long games) => Averages.Mix(new(500_000, 0), default, new(games, 1)).Rate;
        Check.Near(.5, Weight(11300));
        Check.Near(.5, Weight(5_000_000), why: "再多也只占一半");
        Check.Near(1130 / 12430.0, Weight(1130));
        long[] games = [100, 500, 2000, 8000, 11300];
        Check.True(games.Zip(games.Skip(1)).All(g => Weight(g.First) < Weight(g.Second)), "場數少時比重要下降");

        Check.Equal((.6051, 1594441.0), Averages.Mix(new(1594441, .6051), default, default), "只有 ARAMKit");
        Check.Equal((.6051, 1594441.0), Averages.Mix(default, new(1594441, .6051), default), "只有 AramHex");
        Check.Equal((.6051, 77.0), Averages.Mix(default, default, new(77, .6051)), "只有台服，場數再少也只能用它");
        Check.Equal((0.0, 0.0), Averages.Mix(default, default, default));

        Check.Near(300, Averages.Mix(new(100, .5), new(300, .6), default).Evidence, why: "國服兩站大多是同一批對局，份量不可以相加");
        Check.Near(1 / (.25 / 11300 + .25 / 50_000), Averages.Mix(new(50_000, .5), default, new(11300, .6)).Evidence);
    }

    [Test("分界：原分級照數字排時是上下兩級的中點；不照數字排時對不上的最少；數字高的評級一定不會比較低")]
    public static void Cutting()
    {
        static IEnumerable<Cell> Rows(params (double Rate, string Tier)[] rows) => rows.Select(r => new Cell(1, r.Rate, r.Tier));
        var clean = Averages.Cuts(Rows((.60, "S"), (.58, "S"), (.55, "A"), (.52, "A"), (.51, "B"), (.46, "C"), (.40, "D")))!;
        foreach (var (want, got) in new[] { .565, .515, .485, .43 }.Zip(clean)) Check.Near(want, got);
        Check.Equal("S S A B D", string.Join(' ', new[] { .7, .57, .55, .5, .1 }.Select(x => Averages.Grade(x, clean))));

        // 沒有 S 也沒有 D：有備用的就用備用的，沒有就當作不會出現
        var middle = Rows((.55, "A"), (.52, "B"), (.48, "C")).ToList();
        Check.Equal("A A C C", string.Join(' ', new[] { .9, .55, .48, .1 }.Select(x => Averages.Grade(x, Averages.Cuts(middle)))));
        Check.Equal("S A C D", string.Join(' ', new[] { .9, .55, .48, .1 }.Select(x => Averages.Grade(x, Averages.Cuts(middle, clean)))));
        Check.True(Averages.Cuts([]) is null && Averages.Cuts(Rows((.6, "S+"), (.5, ""))) is null && Averages.Grade(.5, null) is null, "沒有認得的分級");
        Check.True(ReferenceEquals(clean, Averages.Cuts([], clean)));

        var random = new Random(7);
        for (var round = 0; round < 200; round++)
        {
            var rows = Enumerable.Range(0, 30).Select(_ => random.Next(40, 60) / 100.0)
                .Select(rate => new Cell(1, rate, $"{"SABCD"[Math.Clamp((int)((.6 - rate) * 25 + random.NextDouble() * 2 - 1), 0, 4)]}")).ToList();
            var cuts = Averages.Cuts(rows)!;
            Check.True(cuts.Zip(cuts.Skip(1)).All(c => c.First >= c.Second), "分界要由高到低");
            for (var k = 0; k < 4; k++)
            {
                int Wrong(double cut) => rows.Count(r => "SABCD".IndexOf(r.Tier![0]) <= k != r.Rate >= cut);
                Check.Equal(Enumerable.Range(40, 21).Append(99).Min(c => Wrong(c / 100.0 - .005)), Wrong(cuts[k]), "用暴力法逐一試過的最少誤判");
            }
        }
    }

    // ───────────── 英雄排行 ─────────────

    [Test("英雄排行：三站都在時取平均，名次與 T 級照平均重排，場數是合計，也拿得到各站自己的數字")]
    public static async Task RanksOfThree()
    {
        using var box = new Box();
        AddThree(box);
        var source = box.Open();
        var ranks = await source.GetChampionRanksAsync();
        // 答案是另外用 Python 照規則文字算的。犽宿原本第 1 名 T0，被台服拉下來
        Check.Equal("54T0 157T1 99T1 22T1 3T2 1T2 2T2", Told(ranks));
        foreach (var (id, rate, games) in new[] { (54, .575, 400_000L), (157, .55, 3_000_000), (99, .54, 12_300), (22, .5081818182, 2130), (3, .4916083916, 6000), (1, .48, 4000), (2, .47, 1000) })
        {
            Check.Near(rate, ranks[id].WinRate, 1e-9, $"{id}");
            Check.Equal(games, ranks[id].Samples);
        }

        var averages = await source.GetChampionAveragesAsync();
        Check.True(averages.All(a => a.Value.Average == ranks[a.Key]) && averages.Count == ranks.Count, "同一次計算");
        Check.Equal(new BySite<SiteRate>(new(.60, 1_000_000), new(.60, 1_000_000), new(.50, 1_000_000)), averages[157].Sites);
        Check.Equal(new BySite<SiteRate>(null, new(.50, 3000), new(.46, 3000)), averages[3].Sites, "ARAMKit 沒有的英雄");
        Check.Equal("aramkit:16.24:用 aramhex:16.24:用 arammeta:16.24:用", Told(await source.GetSourcesAsync()));
    }

    [Test("英雄排行：少一站就用剩下的，連 ARAMKit 的排行都沒有也一樣，不丟例外")]
    public static async Task RanksMissingSite()
    {
        async Task<string> Without(Func<string, bool> missing, bool offline)
        {
            using var box = new Box();
            AddThree(box);
            box.Web.Special = path => !missing(path) ? null : offline ? throw new HttpRequestException("沒有網路") : new HttpResponseMessage(HttpStatusCode.NotFound);
            var source = box.Open();
            return $"{Told(await source.GetChampionRanksAsync())}｜{Told(await source.GetSourcesAsync())}";
        }
        foreach (var offline in new[] { false, true })
        {
            Check.Equal("157T0 54T0 99T1 22T1 3T1 1T2 2T2｜aramkit:16.24:用 aramhex:16.24:用 arammeta:無:missing", await Without(p => p.StartsWith("tw:"), offline));
            Check.Equal("54T0 157T1 99T1 22T1 1T2 2T2 3T2｜aramkit:16.24:用 aramhex:無:missing arammeta:16.24:用", await Without(p => p.StartsWith("hex:"), offline));
            // 沒有 ARAMKit 就沒有分級可以參考，但勝率和名次還是有
            Check.Equal("54 99 157 3 22 1｜aramkit:16.24:missing aramhex:16.24:用 arammeta:16.24:用", await Without(p => p == Ranking, offline));
        }
    }

    [Test("版本不同的站不參加平均；看舊版本時只用 ARAMKit，也不為了別站連線")]
    public static async Task OtherVersions()
    {
        using var late = new Box();
        AddThree(late);
        AddTaiwanTable(late.Web, TaiwanChampions, version: "16.23");
        var source = late.Open();
        Check.Equal("157T0 54T0 99T1 22T1 3T1 1T2 2T2", Told(await source.GetChampionRanksAsync()));
        Check.Equal("aramkit:16.24:用 aramhex:16.24:用 arammeta:16.23:version", Told(await source.GetSourcesAsync()));
        Check.True((await source.GetChampionAveragesAsync()).Values.All(a => a.Sites.Arammeta is null), "沒參加的不給數字，免得被拿去比");

        using var early = new Box();
        AddThree(early);
        AddAramHex(early.Web, HexTable(HexChampions), HexNothing, version: "16.25");
        Check.Equal("aramkit:16.24:用 aramhex:16.25:version arammeta:16.24:用", Told(await early.Open().GetSourcesAsync()));

        // 使用者選 16.23，台服剛好也還停在 16.23：一樣不用
        const string old = "data/16.23-20261209-679f8ff296a6/stats/all/champion-rankings.json";
        late.Web.Bodies[old] = (Rankings([(157, "S", 10, .7), (54, "A", 10, .6)]), "\"o\"");
        late.Set("""{"version":"16.23"}""");
        Check.Equal("157T0 54T1", Told(await source.GetChampionRanksAsync()));
        Check.Equal(new ChampionRank(1, "T0", .7, 10), (await source.GetChampionRanksAsync())[157]);
        Check.Equal("aramkit:16.23:用 aramhex:16.24:old arammeta:16.23:old", Told(await source.GetSourcesAsync()));
        using var fresh = new Box();
        AddThree(fresh);
        fresh.Web.Bodies[old] = late.Web.Bodies[old];
        fresh.Set("""{"version":"16.23"}""");
        Check.Equal(2, (await fresh.Open().GetChampionRanksAsync()).Count);
        Check.True(!fresh.Web.Calls.Any(c => c.Path.StartsWith("tw:") || c.Path.StartsWith("hex:")), "看舊版本時不該問別站");
        fresh.Set("""{"version":"16.24"}""");
        Check.Equal(7, (await fresh.Open().GetChampionRanksAsync()).Count, "明確選了最新版，和選「最新」一樣");
    }

    [Test("各站狀況：版本、資料日期、場數，跟著分段換")]
    public static async Task Sources()
    {
        using var box = new Box();
        AddThree(box);
        AddAramHex(box.Web, HexTable(HexChampions), HexNothing, highHeroes: HexTable((157, 5000, .6)));
        var source = box.Open();
        var all = await source.GetSourcesAsync();
        Check.Equal(new SourceInfo("aramkit", "ARAMKit", "國服", "16.24", "2026-12-20", 49582740, true, null), all[0]);
        Check.Equal(new SourceInfo("aramhex", "AramHex", "國服", "16.24", "2026-12-18", 130_600, true, null), all[1], "十個人算一場");
        Check.Equal(new SourceInfo("arammeta", "AramMeta", "台服", "16.24", "2026-12-22", 101_543, true, null), all[2]);
        box.Set("""{"bracket":"high"}""");
        var high = await source.GetSourcesAsync();
        Check.Equal((12395685L, 500L, 101_543L), (high[0].Matches!.Value, high[1].Matches!.Value, high[2].Matches!.Value));
        Check.Equal("aramkit:16.24:用 aramhex:16.24:用 arammeta:16.24:bracket", Told(high), "台服只有全部玩家的數字，看高分段時不混進來");
        Check.True((await source.GetChampionAveragesAsync()).Values.All(a => a.Sites.Arammeta is null));

        using var empty = new Box();
        empty.Web.Offline = true;
        Check.Equal("aramkit:無:missing aramhex:無:missing arammeta:無:missing", Told(await empty.Open().GetSourcesAsync()), "什麼都沒有也不丟例外");
    }

    // ───────────── 海克斯 ─────────────

    /// <summary>三站都有犽宿的小樣本。3170 只有別站有；1001 只有台服全部英雄的；2080 只有 99 場，等於沒有。</summary>
    static void AddYasuo(Box box)
    {
        box.Web.Bodies[Yasuo] = (Details(157, 1_000_000, .58, [(3048, "S", 100_000, .66), (3078, "A", 200_000, .60), (1206, "B", 300_000, .55)],
            [(3048, "S", 20_000, .70), (3078, "S", 900, .50), (1206, "B", 30_000, .56)]), "\"y\"");
        // 不給全部英雄合在一起的表，才看得出每一站各補了什麼
        box.Web.Bodies[Data + "/stats/all/augment-rankings.json"] = ("""{"all":[],"stages":{"1":[],"2":[],"3":[],"4":[]}}""", "\"n\"");
        AddAramHex(box.Web, HexTable((157, 2_000_000, .57)), $$"""{"157":{{HexTable((3048, 300_000, .64), (3170, 200_000, .56), (2080, 99, .99))}}}""");
        AddTaiwanTable(box.Web, [(157, 300_000, .55)], [(1001, 500_000, .52), (3048, 400_000, .50), (3170, 100_000, .49)], """
            {"157":{"kGold":[{"id":3048,"g":11300,"wr":0.62,"slots":[{"g":5000,"wr":0.65,"show":1},{"g":5000,"wr":0.9,"show":0},null]},
             {"id":3078,"g":1130,"wr":0.52,"slots":[]},{"id":3170,"g":500,"wr":0.53,"slots":[{"g":5000,"wr":0.50,"show":1}]}]}}
            """);
    }

    [Test("海克斯：平均的是各站和自己那一層比的提升；AramHex 只進不分次的那一層；ARAMKit 沒有的由別站補")]
    public static async Task AdviceOfThree()
    {
        using var box = new Box();
        AddYasuo(box);
        var detail = Check.NotNull(await box.Open().GetAdviceDetailAsync(157));
        var advice = detail.Advice;
        // 答案是另外用 Python 照規則文字算的
        Check.Near(.5616666667, advice.WinRate, 1e-9);
        void Same(IReadOnlyDictionary<int, AugmentAdvice> got, params (int Id, double Value, double Gain, long Samples)[] want)
        {
            Check.True(got.Keys.Order().SequenceEqual(want.Select(w => w.Id).Order()), string.Join(",", got.Keys));
            foreach (var w in want)
            {
                Check.Near(w.Value, got[w.Id].Value, 1e-9, $"{w.Id} 修正後");
                Check.Near(w.Gain, got[w.Id].Gain, 1e-9, $"{w.Id} 修正前");
                Check.Near(advice.WinRate + w.Gain, got[w.Id].WinRate, 1e-9);
                Check.Equal(w.Samples, got[w.Id].Samples, $"{w.Id} 場數合計");
            }
        }
        Same(advice.Augments, (3048, .0659793418, .066375, 411_300), (3078, .0445143224, .0445465092, 201_130), (1206, .0039484142, .0038901779, 300_000),
            (3170, -.0102345678, -.0103717016, 200_500), (1001, .0479101779, .0479101779, 0));
        Same(advice.AugmentsByStage[1], (3048, .1042775875, .1124087274, 25_000), (3078, .0134092939, -.0842013706, 900), (1206, -.0219652347, -.0242013706, 30_000),
            (3170, -.0337523382, -.0452524512, 5000), (1001, .0387675488, .0387675488, 0));
        foreach (var (id, evidence) in new[] { (3048, 1 / (.25 / 11300 + .25 / 300_000)), (1206, 300_000), (1001, 0) })
            Check.Near(evidence, advice.Augments[id].Evidence, 1e-6, $"{id} 的份量：國服兩站不相加，估的沒有份量");
        foreach (var n in new[] { 2, 3, 4 })
            foreach (var a in advice.AugmentsByStage[n].Values)
            {
                Check.Near(advice.Augments[a.Id].Value, a.Value, 1e-12, $"第 {n} 次三站都沒有資料，{a.Id} 要和不分次的一樣");
                Check.Equal((0L, 0.0), (a.Samples, a.Evidence), $"第 {n} 次的 {a.Id} 是估的，不可以帶別層的場數");
            }
        Check.True(advice.Augments.Values.All(a => a.General == (a.Id == 1001)), "別站有這位英雄的資料，就不算用全部英雄的補");

        // 彈跳蜜蜂平均後剩 0.027，過不了 ARAMKit 的 S 與 A 中間那條（0.045）
        Check.Equal("3048A 1001A 3078A 1206B 3170B", Graded(advice.Augments));
        Check.Equal("3048S 1001B 3078B 1206B 3170B", Graded(advice.AugmentsByStage[1]), "這一次選有自己的分界");
        Check.True(advice.AugmentsByStage.Values.All(s => s.Values.All(a => a.Tier != "")), "每一次、每個海克斯都有評級");

        Check.Equal(new BySite<SiteRate>(new(.58, 1_000_000), new(.57, 2_000_000), new(.55, 300_000)), detail.Sites);
        var (bees, metal) = (detail.Augments[0][3048], detail.Augments[0][3170]);
        Check.Near(.08, bees.Aramkit!.Gain);
        Check.Near(.07, bees.Aramhex!.Gain);
        Check.Near(.07, bees.Arammeta!.Gain);
        Check.True(metal is { Aramkit: null, Aramhex.Games: 200_000, Arammeta.Games: 500 });
        Check.True(detail.Augments[1][3048] is { Aramkit.Games: 20_000, Aramhex: null, Arammeta.Games: 5000 }, "AramHex 沒有第幾次的資料");
        Check.True(detail.Augments[2].Count == 0, "show 不是 1 的不用");
        Check.True(!detail.Augments[0].ContainsKey(2080) && !detail.Augments[0].ContainsKey(1001));
    }

    [Test("海克斯：少一站、版本不同、ARAMKit 沒有這位英雄時用剩下的")]
    public static async Task AdviceMissingSite()
    {
        async Task<AdviceDetail?> With(Action<Box> change)
        {
            using var box = new Box();
            AddYasuo(box);
            change(box);
            return await box.Open().GetAdviceDetailAsync(157);
        }
        static HttpResponseMessage? Gone(bool gone) => gone ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;

        var china = Check.NotNull(await With(b => b.Web.Special = p => Gone(p.StartsWith("tw:"))));
        Check.Near((.58 + 2 * .57) / 3, china.Advice.WinRate);
        Check.True(china.Advice.Augments.ContainsKey(3170) && !china.Advice.Augments.ContainsKey(1001) && china.Sites.Arammeta is null);
        var older = Check.NotNull(await With(b => AddTaiwanTable(b.Web, [(157, 300_000, .55)], version: "16.23")));
        Check.True(older.Sites.Arammeta is null && older.Advice.WinRate == china.Advice.WinRate && older.Advice.Augments.Values.SequenceEqual(china.Advice.Augments.Values), "版本不同等於沒有這一站");

        var alone = Check.NotNull(await With(b => b.Web.Special = p => Gone(p.StartsWith("tw:") || p.StartsWith("hex:"))));
        Check.Equal((.58, "3048S 3078A 1206B"), (alone.Advice.WinRate, Graded(alone.Advice.Augments)));

        // 只缺 ARAMKit 的這位英雄：排行裡還有他的勝率，兩邊要一樣
        double ranked = 0;
        var others = Check.NotNull(await With(b =>
        {
            b.Web.Special = p => Gone(p == Yasuo);
            ranked = b.Open().GetChampionRanksAsync().Result[157].WinRate;
        }));
        Check.True(others.Advice is { Builds.Count: 0 } advice && advice.WinRate == ranked && advice.Augments.Keys.Order().SequenceEqual([1001, 3048, 3078, 3170]), "沒有出裝，但海克斯還是有");
        // 三站都只有勝率、沒有這位英雄的海克斯：連不分次的那一層都是空的
        var bare = Check.NotNull(await With(b =>
        {
            OnlyRates(b);
            AddTaiwanTable(b.Web, [(157, 300_000, .55)], [(1001, 500_000, .52), (3048, 400_000, .50)], """{"54":{"kGold":[{"id":3048,"g":500,"wr":0.5}]}}""");
        }));
        foreach (var layer in bare.Advice.AugmentsByStage.Values.Append(bare.Advice.Augments))
            Check.True(layer.Count == 2 && layer.Values.All(a => a.General && Math.Abs(a.Value) < .02), $"差距應該是全部英雄的那一份，不是減掉整個勝率：{string.Join("、", layer.Values.Select(a => a.Value))}");
        static void OnlyRates(Box b)
        {
            b.Web.Bodies[Yasuo] = (Details(157, 1_000_000, .58, [], []), "\"y0\"");
            b.Web.Special = p => Gone(p.StartsWith("hex:"));
        }

        Check.True(await With(b => b.Web.Special = p => Gone(p == Yasuo || p.StartsWith("tw:") || p.StartsWith("hex:"))) is null, "三站都沒有");
    }

    static string Graded(IReadOnlyDictionary<int, AugmentAdvice> layer) => string.Join(' ', layer.Values.OrderByDescending(a => a.Value).Select(a => $"{a.Id}{a.Tier}"));

    /// <summary>拿真的 ARAMKit 樣本當底，另外兩站照著它加上一點固定的亂數。</summary>
    static void AddNoisy(Box box, int seed)
    {
        box.Web.Bodies[Data + "/stats/all/augment-rankings.json"] = (Encoding.UTF8.GetString(Fixtures.Bytes("aramkit/augment-rankings.json")), "\"e\"");
        using var sample = JsonDocument.Parse(Fixtures.Bytes("aramkit/champ157.json"));
        var augments = sample.RootElement.GetProperty("augments");
        var random = new Random(seed);
        double Shift(JsonElement row, double by) => Math.Clamp(row.GetProperty("winRate").GetDouble() + (random.NextDouble() - .5) * by, 0, 1);
        var hex = new JsonObject();
        var taiwan = new JsonArray();
        var stages = Enumerable.Range(1, 4).Select(n => augments.GetProperty("stages").GetProperty($"{n}").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetInt32())).ToList();
        foreach (var row in augments.GetProperty("all").EnumerateArray())
        {
            var (id, games) = (row.GetProperty("id").GetInt32(), row.GetProperty("sampleCount").GetInt64());
            hex[$"{id}"] = new JsonObject { ["games"] = games, ["win_rate"] = Shift(row, .004) };
            var slots = new JsonArray();
            foreach (var stage in stages)
                slots.Add(stage.TryGetValue(id, out var one) ? new JsonObject { ["g"] = one.GetProperty("sampleCount").GetInt64() / 20 + 1, ["wr"] = Shift(one, .04) - .04, ["show"] = 1 } : null);
            taiwan.Add(new JsonObject { ["id"] = id, ["g"] = games / 20 + 1, ["wr"] = Shift(row, .03) - .04, ["slots"] = slots });
        }
        AddAramHex(box.Web, HexTable((157, 6_000_000, .592)), new JsonObject { ["157"] = hex }.ToJsonString());
        AddTaiwanTable(box.Web, [(157, 284_700, .549)], [(3048, 500_000, .55), (3078, 500_000, .50)], new JsonObject { ["157"] = new JsonObject { ["kGold"] = taiwan } }.ToJsonString());
    }

    [Test("評級和數字方向一致：同一層裡提升比較高的，評級一定不會比較低")]
    public static async Task TiersFollowNumbers()
    {
        for (var seed = 1; seed <= 3; seed++)
        {
            using var box = new Box();
            AddNoisy(box, seed);
            var advice = Check.NotNull(await box.Open().GetAdviceAsync(157));
            foreach (var layer in advice.AugmentsByStage.Values.Append(advice.Augments))
            {
                var grades = layer.Values.OrderByDescending(a => a.Value).Select(a => "SABCD".IndexOf(a.Tier, StringComparison.Ordinal)).ToList();
                Check.True(grades.Count > 200 && grades.All(g => g >= 0) && grades.Zip(grades.Skip(1)).All(g => g.First <= g.Second), string.Concat(grades));
                Check.Equal(5, grades.Distinct().Count(), "S～D 都要有");
            }
        }
    }

    [Test("只有 ARAMKit 時，新分界和它原本的分級大多一致")]
    public static async Task SameAsOriginalTiers()
    {
        using var box = new Box();
        foreach (var (bracket, file) in new[] { ("all", "augment-rankings.json"), ("high", "high-augment-rankings.json") })
            box.Web.Bodies[$"{Data}/stats/{bracket}/augment-rankings.json"] = (Encoding.UTF8.GetString(Fixtures.Bytes("aramkit/" + file)), "\"e\"");
        var source = box.Open();
        foreach (var (id, bracket, file) in new[] { (157, "all", "champ157"), (54, "all", "all-champion-details-54-malphite-tank"), (99, "all", "all-champion-details-99-lux-mage"), (157, "high", "high-champion-details-157") })
        {
            box.Set($$"""{"bracket":"{{bracket}}"}""");
            var advice = Check.NotNull(await source.GetAdviceAsync(id));
            using var sample = JsonDocument.Parse(Fixtures.Bytes($"aramkit/{file}.json"));
            var augments = sample.RootElement.GetProperty("augments");
            (double Same, int Far) Compare(JsonElement rows, IReadOnlyDictionary<int, AugmentAdvice> got)
            {
                // 樣本太少的那幾個，原本就不採用它的分級
                var gaps = rows.EnumerateArray().Where(r => r.GetProperty("sampleCount").GetInt64() >= 1000)
                    .Select(r => Math.Abs("SABCD".IndexOf(r.GetProperty("tier").GetString()![0]) - "SABCD".IndexOf(got[r.GetProperty("id").GetInt32()].Tier[0]))).ToList();
                return (gaps.Count(g => g == 0) / (double)gaps.Count, gaps.Count(g => g > 1));
            }
            var all = Compare(augments.GetProperty("all"), advice.Augments);
            var stages = advice.AugmentsByStage.Select(s => Compare(augments.GetProperty("stages").GetProperty($"{s.Key}"), s.Value)).ToList();
            Console.WriteLine($"    {advice.Name}（{(bracket == "high" ? "高分段" : "全部")}）：不分次 {all.Same:P1}、第 1～4 次 {string.Join("、", stages.Select(s => s.Same.ToString("P1")))}；差兩級以上 {all.Far + stages.Sum(s => s.Far)} 個");
            Check.True(all.Same > .9 && stages.All(s => s.Same > .78) && all.Far + stages.Sum(s => s.Far) <= 1, "大多一樣，差到兩級的不可以多");
        }
    }

    // ───────────── AramHex 的檔案 ─────────────

    [Test("AramHex：一天最多問一次目錄；seq 沒變就不重抓；高分段用另一組檔")]
    public static async Task AramHexDaily()
    {
        using var box = new Box();
        AddThree(box);
        AddAramHex(box.Web, HexTable(HexChampions), HexNothing, highHeroes: HexTable((157, 5000, .7)));
        int Asked(string part) => box.Web.Calls.Count(c => c.Path.StartsWith("hex:") && c.Path.Contains(part));
        for (var i = 0; i < 3; i++) await box.Open().GetChampionRanksAsync();
        Check.Equal((1, 2), (Asked("latest"), Asked("/normal/")), "同一天內");
        Check.True(!Directory.Exists(Path.Combine(box.Cache, "hex", "all.new")), "原檔用完要刪掉");
        Check.True(!new DirectoryInfo(Path.Combine(box.Cache, "hex")).EnumerateFiles("hero*", SearchOption.AllDirectories).Any(), "只留縮小過的");

        box.Set("""{"bracket":"high"}""");
        var source = box.Open();
        Check.Equal(new SiteRate(.7, 5000), (await source.GetChampionAveragesAsync())[157].Sites.Aramhex);
        Check.Equal((1, 2), (Asked("latest"), Asked("bands/high/")), "換分段只抓那一組，不再問目錄");

        box.Set("""{"bracket":"all"}""");
        var etag = box.Web.Bodies[HexLatest].ETag;
        box.MakeOld("hex/latest.json.etag", 25);
        await box.Open().GetChampionRanksAsync();
        Check.Equal((etag, 2), (box.Web.Calls.Last(c => c.Path == HexLatest).ETag, Asked("latest")), "隔天帶 ETag 再問");
        Check.Equal(4, Asked("/normal/"), "304 不用重抓");
        box.MakeOld("hex/latest.json.etag", 25);
        box.Web.Bodies[HexLatest] = (box.Web.Bodies[HexLatest].Body, "\"換了標記\"");
        await box.Open().GetChampionRanksAsync();
        Check.Equal(4, Asked("/normal/"), "內容重寫過但 seq 沒變，也不用重抓");

        box.MakeOld("hex/latest.json.etag", 25);
        AddAramHex(box.Web, HexTable((157, 4000, .1)), HexNothing, seq: 29);
        source = box.Open();
        Check.Equal(new SiteRate(.1, 4000), (await source.GetChampionAveragesAsync())[157].Sites.Aramhex, "seq 變了才換");
        Check.True((await source.GetChampionAveragesAsync())[54].Sites.Aramhex is null, "上一份的英雄不該留著");
        Check.Equal(6, Asked("/normal/"));
    }

    [Test("自己更新：每一站照自己的間隔問，時間沒到不連線；來源出了新的，總表和名稱都先拿好")]
    public static async Task RefreshAlone()
    {
        using var box = new Box();
        AddThree(box);
        await box.Open().RefreshAsync();
        var asked = box.Web.Calls.Count;
        await box.Open().RefreshAsync();
        Check.Equal(asked, box.Web.Calls.Count, "時間還沒到");
        box.MakeOld("ak/data/versions.json.etag", 7);
        box.MakeOld("hex/latest.json.etag", 25);
        await box.Open().RefreshAsync();
        Check.Equal(asked + 2, box.Web.Calls.Count, "兩站各問一次，都沒有新的就不抓；台服還不到四天");

        const string fresh = "data/16.24-20261223-0123456789ab";
        box.Web.Bodies[Versions] = (Encoding.UTF8.GetString(Fixtures.Bytes("aramkit/versions.json")).Replace(Data, fresh).Replace("2026-12-20", "2026-12-23"), "\"v2\"");
        box.Web.Special = path => path.StartsWith(fresh) ? FakeWeb.Ok(Fixtures.Bytes(path.Contains("champion") ? "aramkit/champion-rankings.json" : "aramkit/augment-rankings.json")) : null;
        box.MakeOld("ak/data/versions.json.etag", 7);
        await box.Open().RefreshAsync();
        Check.Equal(asked + 5, box.Web.Calls.Count, "問一次清單，拿兩份新的總表");
        box.Web.Offline = true;
        var source = box.Open();
        Check.Equal(("2026-12-23", true), ((await source.GetSourcesAsync())[0].Date, (await source.GetSourcesAsync())[0].Used));
        Check.True((await source.GetChampionRanksAsync()).Count > 100 && (await source.GetAugmentAveragesAsync())[0].Count > 100
            && (await source.GetAugmentsAsync()).Count > 100 && (await source.GetChampionNamesAsync()).Count > 100, "斷線了也看得到新的");
        Check.Equal(asked + 5, box.Web.Calls.Count);
    }

    [Test("按了更新數據：三站馬上各問一次，有新的等換好才回來；十分鐘內再按不重問；對局中不問")]
    public static async Task RenewNow()
    {
        using var box = new Box();
        AddThree(box);
        var source = box.Open();
        await source.RefreshAsync();
        var asked = box.Web.Calls.Count;
        void HalfHourAgo() { foreach (var stamp in (string[])["ak/data/versions.json.etag", "hex/latest.json.etag", "tw/etags.txt"]) box.MakeOld(stamp, .5); }
        async Task Press(int more, string why, bool all = true)
        {
            Check.Equal(all, await source.RenewAsync(), why);
            Check.Equal(asked += more, box.Web.Calls.Count, why);
        }
        HalfHourAgo();
        await source.RefreshAsync();
        Check.Equal(asked, box.Web.Calls.Count, "自己更新的還沒到時間");
        await Press(4, "都沒有新的：台服兩個檔、另外兩站各一個");
        await Press(0, "馬上又按一次");

        HalfHourAgo();
        AddTaiwan(box.Web, TierList.Replace("284700", "300000"), AugmentStats, "\"b\"");
        box.Web.Delay = TimeSpan.FromSeconds(4.4); // 平常等四秒就先用舊的
        box.Web.Slow = path => path == StatsUrl;
        await Press(4, "台服有新的，抓很久也等它");
        box.Web.Delay = TimeSpan.Zero;
        Check.Equal(300_000, (await source.GetChampionAveragesAsync())[157].Sites.Arammeta?.Games, "回來的時候已經換好了");

        HalfHourAgo();
        source.Suspended = true;
        await Press(0, "對局中", false);
        source.Suspended = false;
        await source.RefreshAsync();
        Check.Equal(asked + 4, box.Web.Calls.Count, "對局中按的，打完就補上，不用再按一次");
    }

    [Test("按了更新數據卻連不上：說沒問到，舊的照樣用；網路好了再按就真的去問，不用等五分鐘")]
    public static async Task RenewOffline()
    {
        using var box = new Box();
        AddThree(box);
        var source = box.Open();
        await source.RefreshAsync();
        foreach (var stamp in (string[])["ak/data/versions.json.etag", "hex/latest.json.etag", "tw/etags.txt"]) box.MakeOld(stamp, 1);
        box.Web.Offline = true;
        Check.True(!await source.RenewAsync(), "三站都連不上");
        Check.True((await source.GetSourcesAsync()).All(s => s.Used), "舊的還在");
        box.Web.Offline = false;
        box.Web.Special = path => path.StartsWith("hex:") ? new(System.Net.HttpStatusCode.InternalServerError) : null;
        Check.True(!await source.RenewAsync(), "只有一站有問題也要說");
        box.Web.Special = _ => null;
        var asked = box.Web.Calls.Count;
        Check.True(await source.RenewAsync());
        Check.Equal(1, box.Web.Calls.Count - asked, "剛剛問到的兩站不重問，只補問那一站");
    }

    [Test("AramHex：雜湊不符、格式變了就不換檔，當天不重抓；沒有舊的就少這一站；斷線不算問過")]
    public static async Task AramHexBroken()
    {
        using var box = new Box();
        AddThree(box);
        await box.Open().GetChampionRanksAsync();
        int Files() => box.Web.Calls.Count(c => c.Path.StartsWith(HexFolder));
        var before = File.ReadAllBytes(Path.Combine(box.Cache, "hex", "all", "summary.json"));
        foreach (var (seq, augments, broken) in new[] { (29, HexNothing, true), (30, "{}", false), (31, """{"157":{"3048":{"games":1000,"win_rate":50.0}}}""", false), (32, "<html>", false) })
        {
            box.MakeOld("hex/latest.json.etag", 25);
            AddAramHex(box.Web, HexTable((157, 4000, .1)), augments, seq, broken: broken);
            var asked = Files();
            for (var i = 0; i < 2; i++) Check.Equal(new SiteRate(.6, 1_000_000), (await box.Open().GetChampionAveragesAsync())[157].Sites.Aramhex, $"{seq}：用舊的那份");
            Check.Equal(asked + 2, Files(), "壞掉的那份當天只抓一次");
            Check.True(File.ReadAllBytes(Path.Combine(box.Cache, "hex", "all", "summary.json")).SequenceEqual(before) && !Directory.Exists(Path.Combine(box.Cache, "hex", "all.new")), "舊檔要原封不動");
        }
        AddAramHex(box.Web, HexTable((157, 4000, .1)), HexNothing, 32);
        box.MakeOld("hex/latest.json.etag", 25);
        box.MakeOld("hex/all.tried", 25);
        Check.Equal(new SiteRate(.1, 4000), (await box.Open().GetChampionAveragesAsync())[157].Sites.Aramhex, "隔天來源修好就換");

        using var none = new Box();
        AddThree(none);
        AddAramHex(none.Web, HexTable(HexChampions), HexNothing, broken: true);
        Check.Equal("aramkit:16.24:用 aramhex:無:missing arammeta:16.24:用", Told(await none.Open().GetSourcesAsync()));

        using var bad = new Box();
        AddThree(bad);
        bad.Web.Bodies[HexLatest] = (bad.Web.Bodies[HexLatest].Body.Replace("patches/16.24/normal", "../../別人的"), "\"p\"");
        Check.True((await bad.Open().GetSourcesAsync())[1] is { Used: false } && bad.Web.Calls.Count(c => c.Path.StartsWith("hex:")) == 1, "路徑奇怪時不送請求");

        using var down = new Box();
        AddThree(down);
        down.Web.Special = path => path.StartsWith("hex:") ? throw new HttpRequestException("沒有網路") : null;
        var source = down.Open();
        for (var i = 0; i < 3; i++) await source.GetChampionRanksAsync();
        Check.Equal(3, down.Web.Count(HexLatest), "一次加兩次重試，之後先不再問");
        down.Web.Special = _ => null;
        Check.True((await down.Open().GetSourcesAsync())[1].Used, "恢復後要能拿到");
    }

    [Test("對局中：別站也一次請求都不送，存過的照樣參加平均")]
    public static async Task AverageSuspended()
    {
        using var box = new Box();
        AddThree(box);
        AddYasuo(box);
        var empty = box.Open();
        empty.Suspended = true;
        Check.Equal("aramkit:無:missing aramhex:無:missing arammeta:無:missing", Told(await empty.GetSourcesAsync()));
        Check.True((await empty.GetChampionAveragesAsync()).Count == 0 && await empty.GetAdviceDetailAsync(157) is null);
        Check.Equal(0, box.Web.Calls.Count);

        empty.Suspended = false;
        var ranks = await empty.GetChampionRanksAsync();
        var advice = Check.NotNull(await empty.GetAdviceAsync(157));
        var before = box.Web.Calls.Count;
        foreach (var stamp in new[] { "ak/data/versions.json.etag", "tw/etags.txt", "hex/latest.json.etag" }) box.MakeOld(stamp, 700);
        AddAramHex(box.Web, HexTable((157, 4000, .1)), HexNothing, 29);
        var source = box.Open();
        source.Suspended = true;
        Check.Equal(Told(ranks), Told(await source.GetChampionRanksAsync()));
        Check.True((await source.GetAdviceAsync(157))!.Augments.Values.SequenceEqual(advice.Augments.Values));
        Check.True((await source.GetSourcesAsync()).All(s => s.Used), "存過的三站都在");
        Check.Equal(before, box.Web.Calls.Count, "對局中的請求數");
        source.Suspended = false;
        Check.Equal(new SiteRate(.1, 4000), (await source.GetChampionAveragesAsync())[157].Sites.Aramhex, "打完才更新");
    }

    [Test("別站很慢時不卡住：先給手上有的，更新留在背景做完")]
    public static async Task SlowSites()
    {
        using var box = new Box();
        AddThree(box);
        await box.Open().GetJsonAsync(Ranking);
        await box.Open().GetJsonAsync(Versions);
        box.Web.Delay = TimeSpan.FromSeconds(20);
        var source = box.Open();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Check.Equal("157T0 54T0 99T1 22T1 1T2 2T2", Told(await source.GetChampionRanksAsync()));
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(6.5), $"等了 {clock.ElapsedMilliseconds} 毫秒，兩站要一起等，不是一站一站等");
    }

    [Test("別站很慢時，ARAMKit 的檔案照樣馬上抓得到，不用排在它們後面")]
    public static async Task SlowSitesDoNotBlockAramkit()
    {
        using var box = new Box();
        AddThree(box);
        (box.Web.Delay, box.Web.Slow) = (TimeSpan.FromSeconds(20), path => path.StartsWith("hex:") || path.StartsWith("tw:"));
        var source = box.Open();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Check.Equal("157T0 54T0 99T1 22T1 1T2 2T2", Told(await source.GetChampionRanksAsync()));
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(6.5), $"英雄排行等了 {clock.ElapsedMilliseconds} 毫秒");
        clock.Restart();
        Check.True(Check.NotNull(await source.GetAdviceAsync(157)).Builds.Count > 0);
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(9), $"建議出裝等了 {clock.ElapsedMilliseconds} 毫秒");
    }

    // ───────────── ARAMKit 掛掉或很慢 ─────────────

    /// <summary>當作過了這麼久：五分鐘、一天這種不再問的時間不能在測試裡真的等。</summary>
    static void Later(StatsSource source, TimeSpan time)
    {
        var quiet = (System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>)typeof(StatsSource)
            .GetField("_quietUntil", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(source)!;
        foreach (var (key, until) in quiet) quiet[key] = until - time;
    }

    /// <summary>名稱與版本都存過，只差統計檔。</summary>
    static async Task<Box> Named()
    {
        var box = new Box();
        AddThree(box);
        AddYasuo(box);
        await box.Open().GetAdviceAsync(157);
        Directory.Delete(Path.Combine(box.Cache, "ak", "data", "16.24-20261220-90cf685f75ee"), true);
        return box;
    }

    [Test("ARAMKit 很慢：統計檔只等幾秒就用另外兩站，接著不再等；背景抓到後就補上")]
    public static async Task SlowAramkit()
    {
        using var box = await Named();
        (box.Web.Delay, box.Web.Slow) = (TimeSpan.FromSeconds(8), path => path.StartsWith("data/"));
        var source = box.Open();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var first = await source.GetChampionAveragesAsync();
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(7) && first.Count == 1 && first.Values.All(a => a.Sites.Aramkit is null), $"等了 {clock.ElapsedMilliseconds} 毫秒、{first.Count} 位");
        Check.True(source.Updating, "還有一站沒抓完");

        clock.Restart();
        var advice = Check.NotNull(await source.GetAdviceDetailAsync(157), "另外兩站還是有");
        Check.True(advice is { Sites.Aramkit: null, Advice.Builds.Count: 0 } && advice.Advice.Augments.ContainsKey(3170));
        await source.GetChampionRanksAsync();
        await source.GetAugmentAveragesAsync();
        await Throws<HttpRequestException>(() => source.GetJsonAsync(Yasuo));
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"等過一次就不再等，卻花了 {clock.ElapsedMilliseconds} 毫秒");
        Check.Equal(1, box.Web.Count(Ranking), "只問了一次");

        await ClientTests.Wait(() => !source.Updating, "背景抓完");
        Check.True((await source.GetChampionAveragesAsync())[157].Sites.Aramkit is not null, "背景抓到了");
        box.Web.Delay = TimeSpan.Zero;
        Check.True((await source.GetAdviceDetailAsync(157))!.Augments[0].TryGetValue(3078, out var only) && only.Aramkit is not null, "其他檔也恢復了，先前少一站的那份沒有留下來");
    }

    [Test("ARAMKit 掛掉：五分鐘內不再問，時間到了才再試；另外兩站照常")]
    public static async Task AramkitDown()
    {
        foreach (var status in new HttpStatusCode?[] { null, HttpStatusCode.ServiceUnavailable })
        {
            using var box = await Named();
            box.Web.Special = path => !path.StartsWith("data/") ? null : status is { } code ? new HttpResponseMessage(code) : throw new HttpRequestException("沒有網路");
            var source = box.Open();
            int Asked() => box.Web.Calls.Count(c => c.Path.StartsWith("data/"));
            Check.Equal(1, (await source.GetChampionRanksAsync()).Count);
            var asked = Asked();
            for (var i = 0; i < 3; i++)
            {
                Check.True((await source.GetChampionRanksAsync()).Count == 1 && await source.GetAdviceAsync(157) is { Builds.Count: 0 });
                await Throws<HttpRequestException>(() => source.GetJsonAsync(Yasuo));
            }
            Check.Equal(asked, Asked(), "失敗過就不再問");
            box.Web.Special = _ => null;
            Check.Equal(1, (await source.GetChampionRanksAsync()).Count);
            Later(source, TimeSpan.FromMinutes(6));
            Check.True((await source.GetChampionRanksAsync()).Count == 6 && (await source.GetAdviceDetailAsync(157))!.Sites.Aramkit is not null, "過了五分鐘就恢復");
        }
    }

    [Test("另外兩站很慢：等過一次就不再等，還沒抓完之前照樣先給 ARAMKit 的")]
    public static async Task SlowOthersOnce()
    {
        using var box = new Box();
        AddThree(box);
        (box.Web.Delay, box.Web.Slow) = (TimeSpan.FromSeconds(30), path => path.StartsWith("hex:") || path.StartsWith("tw:"));
        var source = box.Open();
        Check.True((await source.GetChampionRanksAsync()).Count > 0);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 3; i++) Check.True((await source.GetChampionRanksAsync()).Count > 0);
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(3) && source.Updating, $"又等了 {clock.ElapsedMilliseconds} 毫秒");
    }

    [Test("ARAMKit 的版本清單很慢：先用舊的，而且只等一次")]
    public static async Task SlowVersionsOnce()
    {
        using var box = await Named();
        box.MakeOld("ak/data/versions.json.etag", 7);
        (box.Web.Delay, box.Web.Slow) = (TimeSpan.FromSeconds(30), path => path.StartsWith("data/"));
        var source = box.Open();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 3; i++) Check.Equal(1, (await source.GetChampionRanksAsync()).Count);
        Check.NotNull(await source.GetAdviceAsync(157));
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(7), $"等了 {clock.ElapsedMilliseconds} 毫秒");
    }

    [Test("全部英雄的海克斯那一份這次沒拿到：建議不會一直少一層")]
    public static async Task MissingEveryone()
    {
        using var box = new Box();
        const string everyone = Data + "/stats/all/augment-rankings.json";
        box.Web.Bodies[Yasuo] = (Details(157, 1_000_000, .58, [(3048, "S", 100_000, .66)], []), "\"y\"");
        box.Web.Special = path => path == everyone ? throw new HttpRequestException("沒有網路") : null;
        var source = box.Open();
        Check.Equal(1, (await source.GetAdviceAsync(157))!.Augments.Count);
        box.Web.Special = _ => null;
        Later(source, TimeSpan.FromMinutes(6));
        Check.True((await source.GetAdviceAsync(157))!.Augments.Count > 200, "之後拿到了就要補上");
    }

    [Test("看哪一版換得很快：還在等的那一次照原本要的版本算，不會存成別版的")]
    public static async Task QuickSwitch()
    {
        using var box = new Box();
        AddThree(box);
        box.Web.Bodies["data/16.23-20261209-679f8ff296a6/stats/all/champion-rankings.json"] = (Rankings([(157, "S", 10, .7), (54, "A", 10, .6)]), "\"o\"");
        box.Web.Delay = TimeSpan.FromMilliseconds(300);
        var source = box.Open();
        var latest = source.GetChampionRanksAsync();
        box.Set("""{"version":"16.23"}""");
        var older = source.GetChampionRanksAsync();
        Check.Equal((7, 2), ((await latest).Count, (await older).Count));
    }

    [Test("網頁看得出平均是用哪幾站算的、還有沒有在更新；抓完之後說法會變")]
    public static async Task PageKnowsWhatChanged()
    {
        using var box = new Box();
        AddThree(box);
        AddYasuo(box);
        box.Web.Bodies.Remove(Data + "/stats/all/augment-rankings.json");
        (box.Web.Delay, box.Web.Slow) = (TimeSpan.FromSeconds(3), path => path.StartsWith("tw:"));   // 兩個檔一前一後，共六秒
        var source = box.Open();
        var bridge = new ApiBridge(Fixtures.Root, box.Settings, source, null!, null!);
        async Task<JsonElement> Ask(string path) => JsonSerializer.Deserialize<JsonElement>((await bridge.HandleAsync("GET", new("https://frostline.local/api/" + path), [])).Body);
        static string Made(JsonElement reply) => reply.GetProperty("sources").GetRawText();

        var now = await Ask("sources");
        Check.True(now.GetProperty("updating").GetBoolean() && !now.GetProperty("sources")[2].GetProperty("used").GetBoolean());
        var pages = new[] { "avg/champions", "avg/augments", "avg/champion/157" };
        foreach (var page in pages) Check.Equal(Made(now), Made(await Ask(page)), page);
        await ClientTests.Wait(() => !source.Updating, "背景抓完");
        var after = await Ask("sources");
        Check.True(!after.GetProperty("updating").GetBoolean() && after.GetProperty("sources")[2].GetProperty("used").GetBoolean() && Made(after) != Made(now));
        foreach (var page in pages) Check.Equal(Made(after), Made(await Ask(page)), page);

        using var none = new Box();
        none.Web.Offline = true;
        var empty = new ApiBridge(Fixtures.Root, none.Settings, none.Open(), null!, null!);
        foreach (var page in pages[..2])
        {
            var reply = await empty.HandleAsync("GET", new("https://frostline.local/api/" + page), []);
            Check.True(reply.Status == 502 && Encoding.UTF8.GetString(reply.Body).Contains("暫時連不上"), page);
        }
    }

    // ───────────── 台服換檔 ─────────────

    [Test("台服兩份檔一次換：換不上去就全部留舊的，不算問過，之後會再試")]
    public static async Task TaiwanSwapsTogether()
    {
        using var box = new Box();
        AddTaiwan(box.Web);
        await box.Open().GetTaiwanAsync("summary");
        box.MakeOld("tw/etags.txt", 24 * 7 + 1);
        AddTaiwan(box.Web, TierList.Replace("284700", "300000"), AugmentStats.Replace("11366", "22222"), "\"b\"");
        var source = box.Open();
        async Task<(bool, bool)> Fresh() => (Encoding.UTF8.GetString((await source.GetTaiwanAsync("summary"))!).Contains("300000"), Encoding.UTF8.GetString((await source.GetTaiwanAsync("champion/157"))!).Contains("22222"));
        using (new FileStream(Path.Combine(box.Cache, "tw", "champion", "54.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            for (var i = 0; i < 2; i++) Check.Equal((false, false), await Fresh(), "兩份都要是舊的");
        Check.True(File.GetLastWriteTimeUtc(Path.Combine(box.Cache, "tw", "etags.txt")) < DateTime.UtcNow.AddDays(-7), "沒換成功不可以記成問過了");
        Check.Equal(4, box.Web.Calls.Count, "也不可以一直重抓");
        Later(source, TimeSpan.FromMinutes(6));
        Check.Equal((true, true), await Fresh(), "過一下再試就換好了");
        Check.Equal("champion etags.txt summary.json", string.Join(' ', new DirectoryInfo(Path.Combine(box.Cache, "tw")).EnumerateFileSystemInfos().Select(f => f.Name).Order()));
        Check.True(Directory.GetDirectories(box.Cache).All(d => Path.GetExtension(d) == ""), "用完的暫存要刪掉");

        // 只有一份換新時，另一份照舊
        box.MakeOld("tw/etags.txt", 24 * 7 + 1);
        box.Web.Bodies[ListUrl] = (TierList.Replace("284700", "400000"), "\"c\"");
        source = box.Open();
        Check.True(Encoding.UTF8.GetString((await source.GetTaiwanAsync("summary"))!).Contains("400000") && Encoding.UTF8.GetString((await source.GetTaiwanAsync("champion/157"))!).Contains("22222"));
        SameJson(WantMalphite, await source.GetTaiwanAsync("champion/54"));
    }

    [Test("台服的大檔一直斷線：三次之後今天就不再從頭抓；完全沒網路不算")]
    public static async Task TaiwanKeepsCutting()
    {
        using var box = new Box();
        AddTaiwan(box.Web);
        var source = box.Open();
        async Task Again(int times) { for (var i = 0; i < times; i++) { await source.GetTaiwanAsync("summary"); Later(source, TimeSpan.FromMinutes(6)); } }
        box.Web.Offline = true;
        await Again(4);
        Check.Equal(12, box.Web.Count(ListUrl), "沒網路時每五分鐘試一次");
        box.Web.Offline = false;
        box.Web.Special = path => path == StatsUrl ? throw new HttpRequestException("斷線") : null;
        await Again(6);
        Check.Equal(9, box.Web.Count(StatsUrl), "三次，每次含兩次重試");
        box.Web.Special = _ => null;
        Later(source, TimeSpan.FromDays(1));
        Check.NotNull(await source.GetTaiwanAsync("summary"), "隔天再試");
    }

    [Test("台服總表存壞了：不帶舊的 ETag，重抓一份好的")]
    public static async Task TaiwanHalfSaved()
    {
        using var box = new Box();
        AddTaiwan(box.Web);
        await box.Open().GetTaiwanAsync("summary");
        var file = Path.Combine(box.Cache, "tw", "summary.json");
        File.WriteAllBytes(file, File.ReadAllBytes(file)[..60]);
        box.MakeOld("tw/etags.txt", 25);
        SameJson(WantSummary, await box.Open().GetTaiwanAsync("summary"));
        Check.Equal("", box.Web.Calls.Last(c => c.Path == ListUrl).ETag);
    }

    // ───────────── 某一站壞掉 ─────────────

    /// <summary>把樣本 JSON 改幾個欄位。</summary>
    static string Changed(string json, Action<JsonNode> change)
    {
        var node = JsonNode.Parse(json)!;
        change(node);
        return node.ToJsonString();
    }

    [Test("某一站的內容出錯：只少那一站，不丟例外，當天也不重問")]
    public static async Task BrokenSiteAlone()
    {
        async Task Broken(string why, string part, int asked, string sources, Action<FakeWeb> breaks)
        {
            using var box = new Box();
            AddThree(box);
            breaks(box.Web);
            for (var i = 0; i < 2; i++)
            {
                var source = box.Open();
                Check.True((await source.GetChampionRanksAsync()).Count == 7 && await source.GetAdviceAsync(157) is { Builds.Count: > 0 }, why);
                Check.Equal("aramkit:16.24:用 " + sources, Told(await source.GetSourcesAsync()), why);
            }
            Check.Equal(asked, box.Web.Calls.Count(c => c.Path.StartsWith(part)), $"{why}：當天的請求數");
        }
        Task Latest(string why, string aramhex, Func<string, string> change, int files = 0) => Broken(why, "hex:", 1 + files, aramhex + " arammeta:16.24:用",
            web => web.Bodies[HexLatest] = (change(web.Bodies[HexLatest].Body), "\"x\""));

        await Latest("路徑是 null", "aramhex:無:missing", json => Changed(json, n => n["path"] = null));
        await Latest("版本是 null", "aramhex:無:missing", json => Changed(json, n => n["patch"] = null));
        await Latest("檔案清單是陣列", "aramhex:無:missing", json => Changed(json, n => n["files"] = new JsonArray()));
        await Latest("檔名重複", "aramhex:無:missing", json => json.Replace("\"files\":{", "\"files\":{\"heroes.json\":{\"sha256\":\"0\"},"));
        await Latest("沒有日期照樣能用", "aramhex:16.24:用", json => Changed(json, n => n["snapshot_at"] = null), files: 2);
        await Broken("台服回了空的內容", "tw:", 2, "aramhex:16.24:用 arammeta:無:missing", web => web.Bodies[ListUrl] = ("", "\"x\""));
        await Broken("台服的日期不是文字", "tw:", 2, "aramhex:16.24:用 arammeta:16.24:用", web => web.Bodies[ListUrl] = (Changed(web.Bodies[ListUrl].Body, n => n["detailVersion"] = 20261222), "\"x\""));
    }

    [Test("標記檔被防毒軟體占住寫不進去：排行照樣完整，也不會因此一直重問")]
    public static async Task LockedStamps()
    {
        using var box = new Box();
        AddThree(box);
        await box.Open().GetChampionRanksAsync();
        int Asked(string part) => box.Web.Calls.Count(c => c.Path.StartsWith(part));
        FileStream Hold(string file, FileShare share) => new(Path.Combine(box.Cache, file), FileMode.Open, FileAccess.Read, share);
        foreach (var (share, more) in new[] { (FileShare.None, 0), (FileShare.Read, 1) })
        {
            foreach (var stamp in new[] { "tw/etags.txt", "hex/latest.json.etag" }) box.MakeOld(stamp, 24 * 7 + 1);
            var source = box.Open();
            using (Hold("tw/etags.txt", share))
            using (Hold("hex/latest.json.etag", share))
                for (var i = 0; i < 3; i++)
                {
                    Check.Equal("54T0 157T1 99T1 22T1 3T2 1T2 2T2", Told(await source.GetChampionRanksAsync()), $"{share}");
                    Check.True((await source.GetSourcesAsync()).All(s => s.Used) && await source.GetAdviceAsync(157) is not null);
                }
            Check.Equal((2 + 2 * more, 1 + more), (Asked("tw:"), Asked(HexLatest)), $"{share} 時的請求數");
        }

        AddAramHex(box.Web, HexTable((157, 4000, .1)), HexNothing, 29, broken: true);
        box.MakeOld("hex/latest.json.etag", 25);
        await box.Open().GetChampionRanksAsync();
        box.MakeOld("hex/all.tried", 25);
        var (last, before) = (box.Open(), Asked(HexFolder));
        using (Hold("hex/all.tried", FileShare.Read))
            for (var i = 0; i < 3; i++) Check.Equal("54T0 157T1 99T1 22T1 3T2 1T2 2T2", Told(await last.GetChampionRanksAsync()));
        Check.Equal(before + 2, Asked(HexFolder), "壞掉的那份只再抓一次");
    }

    [Test("拿不到 ARAMKit 的版本清單：排行用剩下的兩站算，原因不會寫成版本不同")]
    public static async Task NoVersionList()
    {
        async Task<string> Without(bool offline, string taiwan = "16.24", string chosen = "latest")
        {
            using var box = new Box();
            AddThree(box);
            AddTaiwanTable(box.Web, TaiwanChampions, version: taiwan);
            box.Set($$"""{"version":"{{chosen}}"}""");
            box.Web.Special = path => path != Versions ? null : offline ? throw new HttpRequestException("沒有網路") : new HttpResponseMessage(HttpStatusCode.NotFound);
            var source = box.Open();
            Check.True(await source.GetAdviceAsync(157) is null, "名稱與出裝只有 ARAMKit 有");
            return $"{Told(await source.GetChampionRanksAsync())}｜{Told(await source.GetSourcesAsync())}";
        }
        foreach (var offline in new[] { false, true })
            Check.Equal("54 99 157 3 22 1｜aramkit:無:missing aramhex:16.24:用 arammeta:16.24:用", await Without(offline));
        Check.Equal("157 54 3 1｜aramkit:無:missing aramhex:16.24:用 arammeta:16.9:version", await Without(true, "16.9"), "兩站不同版就用比較新的");
        Check.Equal("｜aramkit:無:missing aramhex:16.24:version arammeta:16.24:version", await Without(true, chosen: "16.23"), "使用者選的是別的版本");
    }

    [Test("ARAMKit 版本清單的場數或日期壞掉：只是少顯示那一項，其他照舊")]
    public static async Task OddVersionList()
    {
        using var box = new Box();
        AddThree(box);
        box.Web.Bodies[Versions] = (Changed(Encoding.UTF8.GetString(Fixtures.Bytes("aramkit/versions.json")), n =>
        {
            var first = n["versions"]![0]!;
            (first["allMatches"], first["highMatches"], first["dataDate"]) = (null, "很多", 20261220);
        }), "\"o\"");
        foreach (var bracket in new[] { "all", "high" })
        {
            box.Set($$"""{"bracket":"{{bracket}}"}""");
            var source = box.Open();
            Check.Equal(new SourceInfo("aramkit", "ARAMKit", "國服", "16.24", null, null, true, null), (await source.GetSourcesAsync())[0]);
            Check.True((await source.GetChampionRanksAsync()).Count >= 7);
        }
    }

    [Test("AramHex：存到一半的舊檔會重抓，不會一直壞下去")]
    public static async Task AramHexHalfSaved()
    {
        using var box = new Box();
        AddThree(box);
        await box.Open().GetChampionRanksAsync();
        void Cut(string file) => File.WriteAllBytes(Path.Combine(box.Cache, file), File.ReadAllBytes(Path.Combine(box.Cache, file))[..60]);
        async Task<bool> Used() => (await box.Open().GetSourcesAsync())[1].Used;

        Cut("hex/all/summary.json");
        Check.True(await Used() && box.Web.Count(HexLatest) == 1, "總表壞掉，當天就重抓，不用再問目錄");
        Cut("hex/latest.json");
        Check.True(await Used() && box.Web.Count(HexLatest) == 1, "目錄壞掉，先用手上的");
        box.MakeOld("hex/latest.json.etag", 25);
        AddAramHex(box.Web, HexTable((157, 4000, .1)), HexNothing, 28);
        Check.True(await Used());
        Check.Equal("", box.Web.Calls.Last(c => c.Path == HexLatest).ETag, "手上的目錄不能用，就不能帶 ETag，不然只會拿到 304");
        using var latest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(box.Cache, "hex", "latest.json")));
        Check.Equal(28, latest.RootElement.GetProperty("seq").GetInt32());
    }

    [Test("AramHex：同一天內來源換了下一份才切換分段，改拿目錄寫的那一份的標籤")]
    public static async Task AramHexTag()
    {
        using var box = new Box();
        AddThree(box);
        AddAramHex(box.Web, HexTable(HexChampions), HexNothing, highHeroes: HexTable((157, 5000, .7)));
        await box.Open().GetChampionRanksAsync();
        foreach (var name in new[] { "heroes.json", "hero_augments.json" })
            box.Web.Bodies[$"hex:data-v28/patches/16.24/normal/bands/high/{name}"] = box.Web.Bodies[$"{HexFolder}bands/high/{name}"];
        AddAramHex(box.Web, HexTable((157, 4000, .1)), HexNothing, seq: 29, highHeroes: HexTable((157, 4000, .2)));

        box.Set("""{"bracket":"high"}""");
        for (var i = 0; i < 2; i++) Check.Equal(new SiteRate(.7, 5000), (await box.Open().GetChampionAveragesAsync())[157].Sites.Aramhex, "28 的內容，不是 29 的");
        Check.Equal((1, 2, 1), (box.Web.Count(HexLatest), box.Web.Calls.Count(c => c.Path.StartsWith(HexFolder + "bands")), box.Web.Calls.Count(c => c.Path.StartsWith("hex:data-v"))), "只有對不上的那個檔才拿標籤的");
    }

    // ───────────── 海克斯排行，和台服多久問一次 ─────────────

    [Test("海克斯排行：ARAMKit 和台服取平均，不分第幾次和第 1～4 次各算各的")]
    public static async Task AugmentRanks()
    {
        static object Rows(params (int, string, long, double)[] rows) => rows.Select(Row).ToArray();
        using var box = new Box();
        AddThree(box);
        box.Web.Bodies[Data + "/stats/all/augment-rankings.json"] = (JsonSerializer.Serialize(new
        {
            all = Rows((1, "S", 1_000_000, .60), (2, "A", 1_000_000, .50), (3, "B", 1000, .40)),
            stages = new Dictionary<string, object> { ["1"] = Rows((1, "S", 1_000_000, .62), (2, "A", 1_000_000, .48)), ["2"] = Rows(), ["3"] = Rows(), ["4"] = Rows() },
        }), "\"g\"");
        AddTaiwan(box.Web, """
            {"patch_prefix":"16.24","champs":{"157":{"g":1000,"wr":0.5}},
             "augs":{"1":{"g":1000000,"wr":0.52,"slots":[[1000000,0.42,0,1],[50,0.9,0,0]]},"2":{"g":1000000,"wr":0.58},"4":{"g":5000,"wr":0.47}}}
            """);
        var lists = await box.Open().GetAugmentAveragesAsync();
        string Order(int n) => string.Join(' ', lists[n].OrderBy(r => r.Value.Average.Rank).Select(r => $"{r.Key}{r.Value.Average.Tier}"));
        Check.Equal("1S 2A 4A 3B｜1A 2A｜｜｜", string.Join('｜', Enumerable.Range(0, 5).Select(Order)), "來源說樣本太少的那格不算");
        Check.Near(.56, lists[0][1].Average.WinRate, 1e-9);
        Check.Near(.52, lists[1][1].Average.WinRate, 1e-9);
        Check.Equal(2_000_000L, lists[0][1].Average.Samples);
        Check.Equal(new BySite<SiteRate>(new(.60, 1_000_000), null, new(.52, 1_000_000)), lists[0][1].Sites);
        Check.Equal(new BySite<SiteRate>(null, null, new(.47, 5000)), lists[0][4].Sites, "只有台服有的");

        using var late = new Box();
        AddThree(late);
        AddTaiwanTable(late.Web, TaiwanChampions, version: "16.23");
        Check.True((await late.Open().GetAugmentAveragesAsync())[0] is { Count: > 200 } only && only.Values.All(a => a.Sites.Arammeta is null), "版本不同就不參加");
        using var empty = new Box();
        empty.Web.Offline = true;
        Check.True(await empty.Open().GetAugmentAveragesAsync() is { Count: 5 } none && none.All(l => l.Count == 0), "什麼都沒有也不丟例外");
    }

    [Test("台服還沒跟上新版本時隔天再問，白問三次就改回四天一次；自己按的不算；又有更新的版本時重新算")]
    public static async Task TaiwanBehind()
    {
        using var box = new Box();
        AddTaiwan(box.Web, TierList.Replace("16.24", "16.23"));
        var before = 0; // 自己按的那幾次
        async Task Asked(double hours, int times, string why)
        {
            if (hours > 0) box.MakeOld("tw/etags.txt", hours);
            await box.Open().GetChampionRanksAsync();
            Check.Equal(times + before, box.Web.Count(ListUrl), why);
        }
        await Asked(0, 1, "第一次");
        await Asked(23, 1, "同一天");
        for (; before < 3; before++)
        {
            box.MakeOld("tw/etags.txt", 2);
            await box.Open().RenewAsync();
        }
        await Asked(25, 2, "隔天：自己按了三次，還是照常問");
        await Asked(25, 3, "再隔天");
        await Asked(25, 3, "白問三次了");
        await Asked(24 * 4 + 1, 4, "改成四天一次");
        await Asked(24 * 4 - 1, 4, "還沒到四天");

        box.Web.Bodies[Versions] = (Changed(Encoding.UTF8.GetString(Fixtures.Bytes("aramkit/versions.json")), n => n["versions"]![0]!["version"] = "16.25"), "\"n\"");
        box.MakeOld("ak/data/versions.json.etag", 7);
        await Asked(25, 5, "ARAMKit 又有新版本，重新算");
        AddTaiwan(box.Web, TierList.Replace("16.24", "16.25"), etag: "\"b\"");
        await Asked(25, 6, "跟上的那一次");
        await Asked(24 * 4 - 1, 6, "跟上了就四天一次");

        File.WriteAllText(Path.Combine(box.Cache, "tw", "etags.txt"), "\"b\"\r\n\"b\"\r\n");
        await Asked(1, 7, "以前存的只有兩行，總表是舊格式，剛問過也要重拿");
        Check.Equal(("", "\"b\""), (box.Web.Calls.Last(c => c.Path == ListUrl).ETag, box.Web.Calls.Last(c => c.Path == StatsUrl).ETag), "大檔的標籤還能用");
    }

    // ───────────── 網頁與浮窗 ─────────────

    [Test("網頁的 /api/avg 和浮窗拿到同一組數字；/api/sources 給得出每站狀況")]
    public static async Task PageMatchesOverlay()
    {
        using var box = new Box();
        AddThree(box);
        AddNoisy(box, 5);
        box.Web.Bodies[Ranking] = (Rankings(KitChampions), "\"r\"");
        var source = box.Open();
        var bridge = new ApiBridge(Fixtures.Root, box.Settings, source, null!, null!);
        async Task<JsonElement> Ask(string path, int status = 200)
        {
            var reply = await bridge.HandleAsync("GET", new("https://frostline.local/api/" + path), []);
            Check.Equal(status, reply.Status, path);
            return JsonSerializer.Deserialize<JsonElement>(reply.Body);
        }

        // 選角：網頁的英雄排行和選角畫面的每一張
        var page = (await Ask("avg/champions")).GetProperty("champions");
        var ids = page.EnumerateArray().Select(c => c.GetProperty("id").GetInt32()).ToList();
        var round = new Round(new HashSet<string>(), default) { Supported = true, Ranks = await source.GetChampionRanksAsync() };
        var shown = LiveView.Compose(new() { Phase = GamePhase.Select, Supported = true, Cards = ids, GameVersion = "16.24" }, round);
        Check.Equal(ids.Count, shown.Cards.Count);
        foreach (var (want, got) in shown.Cards.Zip(page.EnumerateArray()))
            Check.Equal((want.Id, want.Tier, want.WinRate, want.Rank), (got.GetProperty("id").GetInt32(), got.GetProperty("tier").GetString(), got.GetProperty("winRate").GetDouble(), got.GetProperty("rank").GetInt32()));
        Check.True(page.EnumerateArray().Select(c => c.GetProperty("rank").GetInt32()).SequenceEqual(Enumerable.Range(1, ids.Count)), "照名次排好");
        var yasuo = page.EnumerateArray().First(c => c.GetProperty("id").GetInt32() == 157).GetProperty("sites");
        double Rate(string site) => yasuo.GetProperty(site).GetProperty("winRate").GetDouble();
        Check.Equal((.6, .592, .549), (Rate("aramkit"), Rate("aramhex"), Rate("arammeta")));

        // 對局：每一次選、每一張
        var detail = await Ask("avg/champion/157");
        round.Advice = Check.NotNull(await source.GetAdviceAsync(157));
        Check.Near(round.Advice.WinRate, detail.GetProperty("winRate").GetDouble());
        for (var stage = 1; stage <= 4; stage++)
        {
            var rows = detail.GetProperty("augments").GetProperty("stages").GetProperty($"{stage}").EnumerateArray().ToList();
            Check.True(rows.Count > 200);
            foreach (var three in rows.Chunk(3))
            {
                (round.Stage, round.Seen) = (stage, [.. three.Select(r => new SeenAugment(r.GetProperty("id").GetInt32(), 1, 0, 0, 1, 1))]);
                var offers = LiveView.Compose(new() { Phase = GamePhase.Game, Supported = true }, round).Augments!.Offers;
                foreach (var (offer, row) in offers.Zip(three))
                    Check.Equal((offer.Tier, offer.Gain), (row.GetProperty("tier").GetString(), row.GetProperty("gain").GetDouble()), offer.Name);
            }
        }
        // 對局頁的清單：手上和身上都還空著時，就是英雄頁那份
        round.Fit = FitOf("champ157.json", "all-champion-details-157-single-augments.trimmed.json");
        var own = detail.GetProperty("augments").GetProperty("all").EnumerateArray().Where(r => !r.GetProperty("general").GetBoolean())
            .OrderByDescending(r => r.GetProperty("gain").GetDouble()).Select(r => (r.GetProperty("id").GetInt32(), r.GetProperty("tier").GetString()!, r.GetProperty("gain").GetDouble())).ToList();
        var list = Check.NotNull(LiveView.Compose(new() { Phase = GamePhase.Loading, Supported = true }, round).Suited);
        Check.True(own.Count > 100 && list.Count == own.Count && own.Count < detail.GetProperty("augments").GetProperty("all").GetArrayLength(), $"通用的不列：{own.Count}");
        Check.True(list.OrderByDescending(a => a.Gain).ThenBy(a => a.Id).Select(a => (a.Id, a.Tier, a.Gain)).SequenceEqual(own.OrderByDescending(a => a.Item3).ThenBy(a => a.Item1)), "同一組數字");

        var bees = detail.GetProperty("augments").GetProperty("all").EnumerateArray().First(r => r.GetProperty("id").GetInt32() == 3048).GetProperty("sites");
        Check.Near(.7051 - .5934, bees.GetProperty("aramkit").GetProperty("gain").GetDouble());
        Check.Equal(221031, bees.GetProperty("aramkit").GetProperty("games").GetInt32());
        var both = detail.GetProperty("augments").GetProperty("all").EnumerateArray().First(r => r.GetProperty("id").GetInt32() == 3048);
        Check.True(both.GetProperty("evidence").GetDouble() is > 0 and var evidence && evidence < both.GetProperty("samples").GetInt64() && evidence == round.Advice.Augments[3048].Evidence, "份量比三站場數相加小");

        var (augments, everyone) = (await Ask("avg/augments"), await source.GetAugmentAveragesAsync());
        Check.True(everyone[0].Count > 0 && augments.GetProperty("all").GetArrayLength() == everyone[0].Count, "海克斯排行");
        Check.Equal("id rank tier winRate samples evidence sites", string.Join(' ', augments.GetProperty("all")[0].EnumerateObject().Select(p => p.Name)));
        Check.Equal("1 2 3 4", string.Join(' ', augments.GetProperty("stages").EnumerateObject().Select(p => p.Name)));

        var sources = await Ask("sources");
        var renewed = await bridge.HandleAsync("POST", new("https://frostline.local/api/sources/renew"), "{}"u8.ToArray());
        using (var told = JsonDocument.Parse(renewed.Body)) Check.True(renewed.Status == 200 && told.RootElement.GetProperty("asked").GetBoolean() && !told.RootElement.GetProperty("paused").GetBoolean() && told.RootElement.GetProperty("sources").GetArrayLength() == 3, "更新數據");
        await Ask("sources/renew", 405);
        Check.Equal(("all", 3), (sources.GetProperty("bracket").GetString(), sources.GetProperty("sources").GetArrayLength()));
        var taiwan = sources.GetProperty("sources")[2];
        Check.Equal("id name server version date matches used reason", string.Join(' ', taiwan.EnumerateObject().Select(p => p.Name)));
        Check.Equal(("arammeta", "台服", "16.24", "2026-12-22", 28470L, true), (taiwan.GetProperty("id").GetString(), taiwan.GetProperty("server").GetString(), taiwan.GetProperty("version").GetString(),
            taiwan.GetProperty("date").GetString(), taiwan.GetProperty("matches").GetInt64(), taiwan.GetProperty("used").GetBoolean()));
        await Ask("avg/champion/99999", 404);
        await Ask("avg/champion/abc", 400);
        await Ask("avg/champion/0", 400);
        await Ask("avg/nothing", 404);
    }
}
