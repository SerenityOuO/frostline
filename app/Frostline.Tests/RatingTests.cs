using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Frostline.Rating;

namespace Frostline.Tests;

/// <summary>推估隱藏分。玩家都是編號變出來的假識別碼，沒有真人資料。</summary>
public static class RatingTests
{
    // ───────────── 共用 ─────────────

    static string Id(int n) => new Guid(n, 0, 0, [1, 2, 3, 4, 5, 6, 7, 8]).ToString();
    static JsonElement Fixture(string name) => JsonDocument.Parse(Fixtures.Bytes($"rating/{name}.json")).RootElement;
    static JsonElement View(object value) => JsonSerializer.SerializeToElement(value, Json.Options);
    static string NewFile()
    {
        var folder = Path.Combine(Paths.Data, "rating");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, $"{Guid.NewGuid():N}.db");
    }

    /// <summary>讓測試直接指定選擇分數的權重表：英雄編號 1000 + n 的分數就是 n / 32。訊號強弱設成換算後剛好是 RatingConfig.RankingsOnly。</summary>
    static readonly ChoiceWeights Direct = new(1, ChoiceWeights.CurrentFormula, "測試", new(Enumerable.Range(-127, 255).ToDictionary(n => 1000 + n, n => n / 32.0), .21219, .21227), new([], 0, 0), new(0, 0));

    static MatchRecord Match(long id, long startMs, bool blueWon, int[] players, int[] champions, int[]? augments = null) =>
        new(id, 2400, startMs, 900, 1, true, [.. players.Select((p, k) => new MatchPlayer(p == 0 ? "" : Id(p), $"玩家{p}", "TW2", champions[k], k < 5, k < 5 == blueWon,
            k, 2, 3, 100, 100, 100, augments ?? [], [3031, 0], [4, 32]))]);

    static MatchRecord FromVector(JsonElement g)
    {
        var x = g[4].ValueKind == JsonValueKind.Null ? new int[10] : Numbers(g[4]);
        return Match(g[0].GetInt64(), g[1].GetInt64() * 60_000, g[2].GetInt32() == 1, People(g[3]), [.. x.Select(v => 1000 + v)]);
    }
    static int[] Numbers(JsonElement list) => [.. list.EnumerateArray().Select(v => v.GetInt32())];
    /// <summary>向量裡的玩家從 0 編起，這裡 0 代表隱藏，所以一律加 1；負數（不知道是誰）不變。</summary>
    static int[] People(JsonElement list) => [.. Numbers(list).Select(p => p < 0 ? p : p + 1)];

    static RatingService WithDirect(string file, IEnumerable<MatchRecord>? matches = null, TimeProvider? time = null)
    {
        using (var store = new MatchStore(file)) store["weights"] = JsonSerializer.Serialize(Direct);
        var service = new RatingService(file, new StatsFake { Offline = true }, time);
        if (matches is not null) service.AddMatches(matches);
        return service;
    }

    sealed class StatsFake : IStatsSource
    {
        public bool Offline, NoTaiwan;
        public string Version = "16.24";
        public List<string> Asked = [];
        static readonly byte[][] Rankings = [.. new[] { "champion-rankings", "high-champion-rankings", "augment-rankings", "high-augment-rankings" }.Select(n => Fixtures.Bytes($"aramkit/{n}.json"))];

        public Task<byte[]?> GetJsonAsync(string path, CancellationToken ct = default)
        {
            Asked.Add(path);
            if (Offline) throw new System.Net.Http.HttpRequestException("連不上");
            return Task.FromResult<byte[]?>(path switch
            {
                "data/versions.json" => Encoding.UTF8.GetBytes($$"""{"latest":"{{Version}}","versions":[{"version":"舊的","dataPath":"data/old"},{"version":"{{Version}}","dataPath":"data/new"}]}"""),
                "data/new/stats/all/champion-rankings.json" => Rankings[0],
                "data/new/stats/high/champion-rankings.json" => Rankings[1],
                "data/new/stats/all/augment-rankings.json" => Rankings[2],
                "data/new/stats/high/augment-rankings.json" => Rankings[3],
                _ => throw new CheckFailed($"不該要 {path}"),
            });
        }
        public Task<AssetFile?> GetAssetAsync(string path, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AssetFile?> GetSplashAsync(int championId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<byte[]?> GetTaiwanAsync(string path, CancellationToken ct = default)
        {
            Asked.Add($"台服 {path}");
            return Task.FromResult(NoTaiwan ? null : Encoding.UTF8.GetBytes("""{"version":"16.24","champions":{"22":{"games":700},"157":{"games":300}},"augments":{"1134":{"games":2500},"2517":{"games":1500}}}"""));
        }
        public Task<ChampionAdvice?> GetAdviceAsync(int championId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Frostline.Stats.Fit?> GetFitAsync(int championId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, AugmentInfo>> GetAugmentsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, (string Name, string IconPath)>> GetChampionNamesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, ChampionRank>> GetChampionRanksAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, ChampionAverage>> GetChampionAveragesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IReadOnlyDictionary<int, ChampionAverage>>> GetAugmentAveragesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AdviceDetail?> GetAdviceDetailAsync(int championId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SourceInfo>> GetSourcesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public long CacheBytes => 0;
        public bool Suspended { get; set; }
    }

    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>小型配對世界：朋友會一起排、水準相近的人同場、選擇分數跟著實力偏。signal 是 0 時選擇和實力無關。</summary>
    static List<MatchRecord> World(int seed, int games, int days, double signal, double winBeta = 1.15, int people = 1500)
    {
        var random = new Random(seed);
        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        var skill = new List<double>(); var friends = new List<int[]>();
        while (skill.Count < people)
        {
            double circle = Gauss(); int size = random.Next(1, 6);
            int[] ids = [.. Enumerable.Range(skill.Count, size)];
            foreach (var _ in ids) { skill.Add(Math.Sqrt(.35) * circle + Math.Sqrt(.65) * Gauss()); friends.Add(ids); }
        }
        var result = new List<MatchRecord>();
        long step = days * 86_400_000L * 10 / games, now = 1_790_000_000_000;
        while (result.Count < games)
        {
            now += step;
            var units = new List<List<int>>(); var busy = new HashSet<int>();
            for (int i = 0; i < 150; i++)
            {
                var first = random.Next(skill.Count);
                if (!busy.Add(first)) continue;
                units.Add([first, .. friends[first].Where(f => f != first && !busy.Contains(f) && random.NextDouble() < .5)]);
                busy.UnionWith(units[^1]);
            }
            List<int> blue = [], red = [];
            foreach (var unit in units.Select(u => (u, At: u.Average(p => skill[p]) + .4 * Gauss())).OrderBy(u => u.At).Select(u => u.u))
            {
                if (blue.Count + unit.Count <= 5 && blue.Count <= red.Count) blue.AddRange(unit);
                else if (red.Count + unit.Count <= 5) red.AddRange(unit);
                else if (blue.Count + unit.Count <= 5) blue.AddRange(unit);
                if (blue.Count < 5 || red.Count < 5) continue;
                var gap = blue.Average(p => skill[p]) - red.Average(p => skill[p]);
                double shift = .14 * Gauss();
                int[] all = [.. blue, .. red];
                result.Add(Match(5_000_000_000 + result.Count, now + result.Count % 10, random.NextDouble() < 1 / (1 + Math.Exp(-winBeta * gap)), [.. all.Select(p => p + 1)],
                    [.. all.Select(p => 1000 + (int)Math.Clamp(Math.Round(32 * (signal * skill[p] + shift + .61 * Gauss())), -127, 127))]));
                (blue, red) = ([], []);
            }
        }
        return result[..games];
    }

    static void SameJson(JsonElement want, JsonElement got, string why) => Check.Equal(want.GetRawText(), got.GetRawText(), why);

    // ───────────── 演算法向量 ─────────────

    [Test("各步驟的公式和 Python 一致")]
    public static void Primitives()
    {
        var v = Fixture("primitives"); var f = new RatingConfig();
        foreach (var field in typeof(RatingConfig).GetFields())
            Check.Near(v.GetProperty("default_cfg").GetProperty(JsonNamingPolicy.SnakeCaseLower.ConvertName(field.Name)).GetDouble(), Convert.ToDouble(field.GetValue(f)), 1e-12, $"預設參數 {field.Name}");
        foreach (var c in v.GetProperty("through").EnumerateArray())
        {
            var (i, o) = (c.GetProperty("in"), c.GetProperty("out"));
            var (j, h) = RatingEngine.Through(i[0].GetDouble(), i[1].GetDouble(), i[2].GetDouble(), i[3].GetDouble());
            Check.Near(o[0].GetDouble(), j, 1e-9); Check.Near(o[1].GetDouble(), h, 1e-9);
        }
        foreach (var c in v.GetProperty("style_evidence").EnumerateArray())
        {
            var (i, o) = (c.GetProperty("in"), c.GetProperty("out"));
            var (j, h) = RatingEngine.StyleEvidence(i[0].GetInt32(), i[1].GetDouble(), f);
            Check.Near(o[0].GetDouble(), j, 1e-9); Check.Near(o[1].GetDouble(), h, 1e-9);
        }
        foreach (var c in v.GetProperty("party_corr2").EnumerateArray()) Check.Near(c.GetProperty("out").GetDouble(), RatingEngine.PartyCorr2(c.GetProperty("in").GetInt32(), f), 1e-9);
        foreach (var c in v.GetProperty("cholesky_inverse").EnumerateArray())
        {
            static double[] Flat(JsonElement m) => [.. m.EnumerateArray().SelectMany(r => r.EnumerateArray()).Select(x => x.GetDouble())];
            foreach (var (want, got) in Flat(c.GetProperty("out")).Zip(RatingEngine.CholeskyInverse(Flat(c.GetProperty("in")), 3))) Check.Near(want, got, 1e-9);
        }
    }

    [Test("組隊判定和 Python 一致")]
    public static void PartyVectors()
    {
        foreach (var c in Fixture("parties").GetProperty("cases").EnumerateArray())
        {
            var pairs = new Dictionary<ulong, (int s, int o)>();
            foreach (var p in c.GetProperty("same").EnumerateArray()) pairs[RatingEngine.PairKey(p[0].GetInt32(), p[1].GetInt32())] = (p[2].GetInt32(), 0);
            foreach (var p in c.GetProperty("opp").EnumerateArray())
            {
                var key = RatingEngine.PairKey(p[0].GetInt32(), p[1].GetInt32());
                pairs[key] = (pairs.GetValueOrDefault(key).s, p[2].GetInt32());
            }
            var players = Numbers(c.GetProperty("players")); var unit = new int[10];
            RatingEngine.Parties(players, pairs, new(), c.GetProperty("include_self").GetInt32(), unit);
            var got = Enumerable.Range(0, 10).GroupBy(k => unit[k]).OrderBy(g => g.Key).Select(g => string.Join(',', g.Select(k => players[k])));
            Check.Equal(string.Join('|', c.GetProperty("units").EnumerateArray().Select(u => string.Join(',', Numbers(u)))), string.Join('|', got), c.GetProperty("note").GetString()!);
        }
    }

    static RatingConfig Config(JsonElement changes, RatingConfig usual)
    {
        double Of(string name, double value) => changes.TryGetProperty(name, out var changed) ? changed.GetDouble() : value;
        return usual with { StyleGain = Of("style_gain", usual.StyleGain), StyleNoise = Of("style_noise", usual.StyleNoise), StylePersonal = Of("style_personal", usual.StylePersonal),
            GameNoise = Of("game_noise", usual.GameNoise), XCenter = Of("x_center", usual.XCenter), WinBeta = Of("win_beta", usual.WinBeta) };
    }

    static LobbyEstimate Rate(JsonElement example, RatingConfig f)
    {
        using var store = new MatchStore(NewFile());
        store.Atomically(() => example.GetProperty("games").EnumerateArray().Count(g => store.Add(FromVector(g), g[4].ValueKind == JsonValueKind.Null ? null : Direct)));
        int[] seats = [.. People(example.GetProperty("lobby")).Select((p, k) => p > 0 && store.IdOf(Id(p)) is > 0 and var id ? id : -1 - k)];
        var games = seats.Where(p => p > 0).SelectMany(p => store.Seats(p, f.MaxHist).ToList()).Select(s => s.Game).Distinct().ToList().ConvertAll(store.Game).ToArray();
        Array.Sort(games, GameRecord.ByTime);
        return RatingEngine.Rate(seats, games, p => p < 0 ? default : store.Totals(p), f);
    }

    [Test("整場推估經過資料庫之後和 Python 一致（誤差 1e-9）")]
    public static void Lobbies()
    {
        double worst = 0;
        foreach (var c in Fixture("lobbies").GetProperty("cases").EnumerateArray())
        {
            var name = c.GetProperty("name").GetString()!;
            var got = Rate(c, Config(c.GetProperty("cfg"), new()));
            var want = c.GetProperty("expected");
            for (int k = 0; k < 10; k++)
            {
                var (w, g) = (want.GetProperty("players")[k], got.Players[k]);
                Check.Near(w.GetProperty("z").GetDouble(), g.Z, 1e-9, $"{name} 第 {k} 位 z");
                Check.Near(w.GetProperty("sd").GetDouble(), g.Sd, 1e-9, $"{name} 第 {k} 位 sd");
                worst = Math.Max(worst, Math.Max(Math.Abs(w.GetProperty("z").GetDouble() - g.Z), Math.Abs(w.GetProperty("sd").GetDouble() - g.Sd)));
                Check.Equal(w.GetProperty("own_games").GetInt32(), g.OwnGames, name);
                Check.Equal(w.GetProperty("sufficiency").GetString()!, g.Level.ToString().ToLowerInvariant(), name);
                Check.Equal(w.GetProperty("score").ValueKind == JsonValueKind.Null ? null : w.GetProperty("score").GetInt32(), g.Score, name);
                Check.Equal(w.GetProperty("margin80").ValueKind == JsonValueKind.Null ? null : w.GetProperty("margin80").GetInt32(), g.Margin80, name);
                Check.Equal(w.GetProperty("party").GetInt32(), g.Party, name);
            }
            Check.Near(want.GetProperty("lobby").GetProperty("z").GetDouble(), got.LobbyZ, 1e-9, name);
            Check.Near(want.GetProperty("lobby").GetProperty("sd").GetDouble(), got.LobbySd, 1e-9, name);
        }
        Console.WriteLine($"    量測：和 Python 的最大差距 {worst:E1}");
    }

    [Test("排行檔參數：服務算出來的整場分數和引擎一致")]
    public static void RankingsOnlyMode()
    {
        var c = Fixture("lobbies").GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "排行檔模式的參數");
        Check.Equal(RatingConfig.RankingsOnly(), Config(c.GetProperty("cfg"), new()) with { XCenter = 0 }, "固定的那組參數");
        var wanted = Rate(c, RatingConfig.RankingsOnly()).Players;
        using var service = WithDirect(NewFile(), c.GetProperty("games").EnumerateArray().Select(FromVector));
        var lobby = People(c.GetProperty("lobby"));
        var rated = service.RateLobby([.. lobby.Select((p, k) => new LobbyMember(Id(p), 1000, k < 5))]);
        for (int k = 0; k < 10; k++)
        {
            var (want, got) = (wanted[k], rated.Ratings.GetValueOrDefault(Id(lobby[k])));
            Check.Equal(want.Level.ToString().ToLowerInvariant(), got?.Coverage ?? "none", $"第 {k} 位");
            if (got is null) continue;
            Check.Near(want.Score!.Value, got.Score, 1, $"第 {k} 位");   // 測試用的權重表換算出來的參數差在小數第四位，四捨五入可能差 1
            Check.Near(want.Margin80!.Value, got.Error, 1, $"第 {k} 位");
        }
        Check.True(rated.Ratings.Count >= 5, "要有夠多人算得出來才測得到");
        Check.Equal("trial", rated.Trust);
        Check.Equal(10, rated.Records.Count);
        var parties = c.GetProperty("expected").GetProperty("parties").EnumerateArray().Select(People).ToList();
        Check.Equal(parties.Sum(p => p.Length), rated.Parties.Count, "一起排的人數");
        foreach (var party in parties) Check.Equal(1, party.Select(p => rated.Parties[Id(p)]).Distinct().Count(), "同一隊要同一個編號");
    }

    [Test("權重公式和 Python 一致，真實排行檔算出來的也一樣")]
    public static void WeightVectors()
    {
        var v = Fixture("weights"); var want = v.GetProperty("expected");
        static Dictionary<int, long> Counts(JsonElement rows, Func<JsonElement, int> key) => rows.EnumerateArray().ToDictionary(key, r => r.GetProperty("sampleCount").GetInt64());
        static int Simple(JsonElement r) => r.GetProperty("id").GetInt32();
        static int Spells(JsonElement r) => r.GetProperty("spells").EnumerateArray().Select(Simple).Order().Aggregate((a, b) => a * 1000 + b);
        static void Same(JsonElement want, ChoiceTable got, string what, Func<string, int>? key = null)
        {
            Check.Equal(want.EnumerateObject().Count(), got.Weights.Count, what);
            foreach (var p in want.EnumerateObject()) Check.Near(p.Value.GetDouble(), got.Weights[(key ?? int.Parse)(p.Name)], 1e-9, $"{what} {p.Name}");
        }
        var (all, high) = (v.GetProperty("all"), v.GetProperty("high"));
        var detail = want.GetProperty("detail").GetProperty("51");
        Same(detail.GetProperty("spell"), ChoiceWeights.Table(Counts(all.GetProperty("summoners"), Spells), Counts(high.GetProperty("summoners"), Spells)), "技能",
            s => s.Split('-').Select(int.Parse).Aggregate((a, b) => a * 1000 + b));
        Same(detail.GetProperty("augment"), ChoiceWeights.Table(Counts(all.GetProperty("augments").GetProperty("all"), Simple), Counts(high.GetProperty("augments").GetProperty("all"), Simple)), "海克斯");
        Same(detail.GetProperty("item"), ChoiceWeights.Table(Counts(all.GetProperty("items").GetProperty("filtered").GetProperty("all"), Simple), Counts(high.GetProperty("items").GetProperty("filtered").GetProperty("all"), Simple)), "裝備");
        static Dictionary<int, long> Plain(JsonElement map) => map.EnumerateObject().ToDictionary(p => int.Parse(p.Name), p => p.Value.GetInt64());
        var champions = ChoiceWeights.Table(Plain(v.GetProperty("champion_counts").GetProperty("all")), Plain(v.GetProperty("champion_counts").GetProperty("high")));
        Same(want.GetProperty("champion"), champions, "英雄");

        // 分數：排行檔模式沒有英雄明細，所以只核對向量裡沒有明細的那幾位
        var weights = new ChoiceWeights(1, 1, "", champions, new(new() { [1001] = .1, [1002] = -.05 }, 0, 0), null);
        foreach (var c in v.GetProperty("scores").EnumerateArray().Where(c => c.GetProperty("in").GetProperty("champion").GetInt32() != 51))
            Check.Equal((sbyte)Math.Round(c.GetProperty("x").GetDouble() * 32), weights.Score(c.GetProperty("in").GetProperty("champion").GetInt32(), Numbers(c.GetProperty("in").GetProperty("augments"))));

        // 一般台服玩家的分數，以及照訊號強弱換算的參數
        var local = v.GetProperty("local_center");
        string Games(string kind) => string.Join(',', local.GetProperty(kind).EnumerateObject().Select(p => $"\"{p.Name}\":{{\"games\":{p.Value}}}"));
        var habits = weights.Habits(Encoding.UTF8.GetBytes($"{{\"champions\":{{{Games("champion_games")}}},\"augments\":{{{Games("augment_games")}}}}}"))!;
        Check.Near(local.GetProperty("out")[0].GetDouble(), habits.Center, 1e-9); Check.Near(local.GetProperty("out")[1].GetDouble(), habits.AugmentsPerGame, 1e-9);
        var centered = v.GetProperty("scores_with_center");
        foreach (var c in centered.GetProperty("scores").EnumerateArray().Where(c => c.GetProperty("in").GetProperty("champion").GetInt32() != 51))
            Check.Equal((sbyte)Math.Round(c.GetProperty("x").GetDouble() * 32), (weights with { Taiwan = new(0, centered.GetProperty("x_center").GetDouble()) })
                .Score(c.GetProperty("in").GetProperty("champion").GetInt32(), Numbers(c.GetProperty("in").GetProperty("augments"))), "先扣零點");
        Check.True(weights.Habits("{\"champions\":{},\"augments\":{}}"u8.ToArray()) is null, "空的總表不能用");
        var r = v.GetProperty("rankings_config"); var signal = r.GetProperty("signal");
        ChoiceTable Signal(string kind) => new([], signal.GetProperty(kind)[0].GetDouble(), signal.GetProperty(kind)[1].GetDouble());
        var (got, expected) = (new ChoiceWeights(1, 1, "", Signal("champion"), Signal("augment_each"), new(r.GetProperty("augments_per_game").GetDouble(), 0)).Config(), Config(r.GetProperty("out"), new()));
        foreach (var field in typeof(RatingConfig).GetFields()) Check.Near(Convert.ToDouble(field.GetValue(expected)), Convert.ToDouble(field.GetValue(got)), 1e-9, field.Name);

        var real = Fixture("weights-16.24-sample23");
        static Dictionary<int, long> File(string name, string rows) => ChoiceWeights.Samples(Fixtures.Bytes($"aramkit/{name}.json"), rows);
        void Real(string kind, string strength, ChoiceTable table)
        {
            Same(real.GetProperty(kind), table, kind);
            var want = real.GetProperty("rankings_signal").GetProperty(strength);
            Check.Near(want[0].GetDouble(), table.Gap, 1e-5, strength); Check.Near(want[1].GetDouble(), table.Variance, 1e-5, strength);
        }
        Real("champion", "champion", ChoiceWeights.Table(File("champion-rankings", "rows"), File("high-champion-rankings", "rows")));
        Real("global_augment", "augment_each", ChoiceWeights.Table(File("augment-rankings", "all"), File("high-augment-rankings", "all")));
    }

    // ───────────── 自我檢驗 ─────────────

    static List<GameRecord> Records(IEnumerable<MatchRecord> matches)
    {
        using var store = new MatchStore(NewFile());
        store.Atomically(() => matches.Count(m => store.Add(m, Direct)));
        return store.Latest(int.MaxValue);
    }

    [Test("自我檢驗的數字和 Python 一致")]
    public static void SelfCheckVectors()
    {
        var v = Fixture("selfcheck"); var want = v.GetProperty("expected");
        var got = SelfCheck.Run(Records(v.GetProperty("games").EnumerateArray().Select(FromVector)));
        Check.Equal(want.GetProperty("games").GetInt32(), got.Games);
        Check.Equal(want.GetProperty("pairs").GetInt32(), got.Pairs);
        Check.Equal(want.GetProperty("days").GetInt32(), got.Days);
        Check.Near(want.GetProperty("corr_same_game_own").GetDouble(), got.OwnCorrelation!.Value, 1e-9);
        Check.Near(want.GetProperty("corr_same_game_net").GetDouble(), got.Correlation!.Value, 1e-9);
        Check.Equal(want.GetProperty("win_direction").GetProperty("games").GetInt32(), got.WinGames);
        Check.Near(want.GetProperty("win_direction").GetProperty("hit").GetDouble(), got.StrongerWins!.Value, 1e-9);
        Check.Near(want.GetProperty("x_mean").GetDouble(), got.MeanX, 1e-9);
        var fit = want.GetProperty("suggest");
        Check.Near(fit.GetProperty("style_gain").GetDouble(), got.Fitted!.Gain, 1e-9);
        Check.Near(fit.GetProperty("style_noise").GetDouble(), got.Fitted.Noise, 1e-9);
        Check.Near(fit.GetProperty("style_personal").GetDouble(), got.Fitted.Personal, 1e-9);
        Check.Near(fit.GetProperty("game_noise").GetDouble(), got.Fitted.Shared, 1e-9);
        Check.Equal("few", got.Status, "只有一天的資料不能下結論");

        foreach (var c in v.GetProperty("judge").EnumerateArray())
        {
            (double, double) Range(string name) => (c.GetProperty(name)[0].GetDouble(), c.GetProperty(name)[1].GetDouble());
            var verdict = SelfCheck.Judge(c.GetProperty("pairs").GetInt32(), c.GetProperty("days").GetInt32(), Range("own"), Range("net"), Range("dnet"), c.GetProperty("win_games").GetInt32(), c.GetProperty("win_hit").GetDouble());
            Check.Equal(c.GetProperty("verdict").GetString()!, verdict switch { "few" => "資料不夠", "unsure" => "還不能確定", "passed" => "通過", _ => "不通過" }, c.GetProperty("note").GetString()!);
        }
    }

    [Test("自我檢驗的結論：有效會通過、無效不會、高低顛倒要收起來")]
    public static void SelfCheckVerdicts()
    {
        Check.Equal("passed", SelfCheck.Run(Records(World(1, 4000, 12, .2))).Status, "選擇跟著實力走");
        foreach (var seed in (int[])[2, 3, 4])
            Check.True(SelfCheck.Run(Records(World(seed, 4000, 12, 0))).Status is "failed" or "unsure", "選擇和實力無關時不可以通過");
        Check.Equal("failed", SelfCheck.Run(Records(World(2, 4000, 12, 0))).Status, "選擇和實力無關而且資料夠多");
        var reversed = SelfCheck.Run(Records(World(5, 4000, 12, .2, winBeta: -3)));
        Check.Equal("failed", reversed.Status, "分數高的一隊反而常輸");
        Check.True(reversed.StrongerWins < .5 && reversed.Correlation > .1);
        Check.Equal("few", SelfCheck.Run([]).Status);
    }

    [Test("檢驗：滿 500 場才跑、結論存起來、通過才換參數、不通過收起分數")]
    public static void CheckFlow()
    {
        var world = World(1, 4000, 12, .2); var file = NewFile();
        LobbyMember[] lobby = [.. world[^1].Players.Select(p => new LobbyMember(p.Puuid, p.ChampionId, p.Blue))];
        LobbyRating before;
        using (var service = WithDirect(file, world[..499]))
        {
            Check.True(!service.RunCheckIfDue(), "499 場還不用跑");
            Check.Equal(0, View(service.GetOverview(null)).GetProperty("check").GetProperty("pairs").GetInt32());
            service.AddMatches(world);
            before = service.RateLobby(lobby);
            Check.Equal("trial", before.Trust);

            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try { service.RunCheckIfDue(cancelled.Token); throw new CheckFailed("取消要丟 OperationCanceledException"); } catch (OperationCanceledException) { }
            Check.Equal("trial", service.RateLobby(lobby).Trust, "取消不可以留下結論");

            Check.True(service.RunCheckIfDue(), "結論變了");
            Check.True(!service.RunCheckIfDue(), "沒有新對局就不重跑");
        }
        using (var service = new RatingService(file, new StatsFake { Offline = true }))
        {
            var after = service.RateLobby(lobby);
            Check.Equal("passed", after.Trust, "重開之後結論還在");
            Check.True(before.Ratings.Values.Zip(after.Ratings.Values).Any(p => p.First != p.Second), "通過後改用反推的參數");
            var check = View(service.GetOverview(null)).GetProperty("check");
            Check.Equal("passed,True,True,True,True", $"{check.GetProperty("status").GetString()},{check.GetProperty("pairs").GetInt32() > 3000},{check.GetProperty("days").GetInt32() >= 8},{check.GetProperty("correlation").GetDouble() > .1},{check.GetProperty("strongerWins").GetDouble() > .5}");
        }

        var bad = World(2, 4000, 12, 0); var who = bad[^1].Players[0].Puuid;
        using var failed = WithDirect(NewFile(), bad);
        Check.True(failed.RunCheckIfDue());
        var rated = failed.RateLobby([.. bad[^1].Players.Select(p => new LobbyMember(p.Puuid, p.ChampionId, p.Blue))]);
        Check.Equal(("failed", 0, 10), (rated.Trust, rated.Ratings.Count, rated.Records.Count));
        var overview = View(failed.GetOverview(who)); var player = overview.GetProperty("me").GetProperty("player");
        Check.Equal("off", player.GetProperty("ratingState").GetString()!);
        Check.Equal(JsonValueKind.Null, player.GetProperty("rating").ValueKind);
        Check.True(player.GetProperty("record").GetProperty("games").GetInt32() > 0, "戰績還是要顯示");
        Check.Equal(0, overview.GetProperty("me").GetProperty("history").GetArrayLength());
        Check.True(View(failed.GetPlayer(who)!).GetProperty("matches").EnumerateArray().All(m => m.GetProperty("score").ValueKind == JsonValueKind.Null), "每場的分數也要收起來");
    }

    // ───────────── 存與查 ─────────────

    [Test("重複與不能算分的對局略過")]
    public static void Duplicates()
    {
        var games = World(6, 60, 1, .2);
        using var service = WithDirect(NewFile());
        Check.Equal(40, service.AddMatches(games[..40]));
        Check.Equal(20, service.AddMatches(games.Concat(games)), "同一批裡重複的也只算一次");
        Check.Equal(0, service.AddMatches([games[0] with { GameId = 1, Counts = false }, games[1] with { GameId = 2, Players = [.. games[1].Players.Take(9)] }]));
        var before = View(service.GetOverview(games[0].Players[0].Puuid));
        Check.Equal(60, before.GetProperty("stored").GetProperty("matches").GetInt32());
        service.AddMatches(games);
        SameJson(before, View(service.GetOverview(null)), "重複加入不影響任何數字");
    }

    [Test("隱藏的位置：不存成人、列不出、查不到、補資料不選")]
    public static void Hidden()
    {
        int[] champions = [.. Enumerable.Repeat(1000, 10)];
        var games = Enumerable.Range(0, 12).Select(i => Match(100 + i, 1_790_000_000_000 + i * 3_600_000L, true, [1, 2, 3, 0, 5, 6, 0, 8 + i, 9 + 50 * i, 10 + 90 * i], champions)).ToList();
        var file = NewFile();
        using (var service = WithDirect(file, games))
        {
            var overview = View(service.GetOverview(Id(1)));
            Check.Equal(games.SelectMany(g => g.Players).Select(p => p.Puuid).Where(p => p != "").Distinct().Count(), overview.GetProperty("stored").GetProperty("players").GetInt32());
            foreach (var p in overview.GetProperty("recent").EnumerateArray()) Check.True(p.GetProperty("key").GetString() != "" && p.GetProperty("name").GetString() != "玩家0", "隱藏的人不可以列出來");
            Check.Equal(0, View(service.Find("玩家0")).GetProperty("players").GetArrayLength(), "找不到隱藏的人");
            Check.True(service.GetPlayer("") is null && !service.NextToFill(1000).Contains(""));
            var rated = service.RateLobby([new("", 1, true), new("", 2, true), new(Id(1), 1000, true), new(Id(404), 3, false)]);
            Check.Equal(Id(1), string.Join(',', rated.Records.Keys), "只有存過的人有戰績");
        }
        using var store = new MatchStore(file);
        var hidden = games.SelectMany(g => { var r = store.Game(g.GameId); return ((ReadOnlySpan<int>)r.Players).ToArray(); }).Where(p => p < 0).ToList();
        Check.Equal((24, 24), (hidden.Count, hidden.Distinct().Count()), "每一格都是不同的負數，不會被當成同一個人");
        Check.True(!hidden.Any(p => p >= -10), "不可以和目前這場的空位撞號");
    }

    static async Task<bool> Prepares(RatingService service)
    {
        try { await service.PrepareAsync(); return true; }
        catch (HttpRequestException) { return false; }
    }

    [Test("沒有權重表先存，之後補算的結果和一開始就有一樣；同版本不重抓")]
    public static async Task WeightsLater()
    {
        var games = Realistic(1, 300, 300); var me = games[^1].Players[0].Puuid; var file = NewFile();
        var stats = new StatsFake { Offline = true };
        using var early = new RatingService(NewFile(), new StatsFake());
        await early.PrepareAsync();
        early.AddMatches(games);
        using (var late = new RatingService(file, stats))
        {
            Check.True(!await Prepares(late), "連不上要說，呼叫的人才知道要晚點再試");
            late.AddMatches(games);
            Check.Equal(0, View(late.GetOverview(me)).GetProperty("me").GetProperty("history").GetArrayLength(), "沒有權重表時不給分數");
            stats.Offline = false; stats.Asked.Clear();
            await late.PrepareAsync();
            Check.Equal(6, stats.Asked.Count, "版本清單＋4 個排行檔＋台服總表");
            SameJson(View(early.GetOverview(me)), View(late.GetOverview(me)), "補算");
            Check.True(View(late.GetOverview(me)).GetProperty("me").GetProperty("history").GetArrayLength() > 0);
        }
        stats.Asked.Clear();
        using (var again = new RatingService(file, stats))
        {
            await again.PrepareAsync();
            Check.Equal("data/versions.json", string.Join(',', stats.Asked), "同版本只問版本清單");
            SameJson(View(early.GetOverview(me)), View(again.GetOverview(me)), "重開");
            stats.Version = "16.25";
            await again.PrepareAsync();
            Check.Equal(7, stats.Asked.Count, "換版本才重抓");
            SameJson(View(early.GetOverview(me)), View(again.GetOverview(me)), "換版本不重算舊對局");
        }
        // 假裝這張表是舊公式算的：要重抓，而且全部重算
        using (var store = new MatchStore(file))
        {
            store["weights"] = store["weights"]!.Replace("\"Formula\":1", "\"Formula\":0");
            store.ForgetScores();
        }
        stats.Asked.Clear();
        using var renewed = new RatingService(file, stats);
        await renewed.PrepareAsync();
        Check.Equal(6, stats.Asked.Count, "公式改了要重抓");
        SameJson(View(early.GetOverview(me)), View(renewed.GetOverview(me)), "公式改了全部重算");

        // 台服總表晚一步才拿到：先照樣給分數，之後只補問總表
        var slow = new StatsFake { NoTaiwan = true };
        using var center = new RatingService(NewFile(), slow);
        await center.PrepareAsync();
        center.AddMatches(games);
        Check.True(View(center.GetOverview(me)).GetRawText() != View(early.GetOverview(me)).GetRawText(), "零點不同，分數就不同");
        slow.NoTaiwan = false; slow.Asked.Clear();
        await center.PrepareAsync();
        Check.Equal("data/versions.json,台服 summary", string.Join(',', slow.Asked));
        SameJson(View(early.GetOverview(me)), View(center.GetOverview(me)), "補到總表之後");
    }

    [Test("資料庫壞掉：改名留著、重建、照常使用")]
    public static void Broken()
    {
        var games = World(6, 400, 2, .2);
        foreach (var (how, from) in new[] { ("整個不是資料庫", 0.0), ("只剩開頭", .02), ("後半段壞了", .5) })
        {
            var file = NewFile();
            using (var service = WithDirect(file, games)) { }
            var bytes = File.ReadAllBytes(file);
            bytes.AsSpan((int)(bytes.Length * from)).Fill(0x5A);
            File.WriteAllBytes(file, bytes);

            string[] Kept() => Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + ".壞掉-*");
            using var again = new RatingService(file, new StatsFake { Offline = true });
            if (from == .5) Check.Equal(0, Kept().Length, "這種壞法開啟時看不出來，要到用的時候才發現");
            Check.Equal(0, View(again.GetOverview(games[0].Players[0].Puuid)).GetProperty("stored").GetProperty("matches").GetInt32(), how);
            Check.Equal(400, again.AddMatches(games), how);
            Check.Equal((1, true), (Kept().Length, File.ReadAllBytes(Kept()[0]).AsSpan().SequenceEqual(bytes)), "壞掉的檔案要原封不動留著");
        }
    }

    [Test("開啟時檔案剛好被別的程式占住：等它放開，不會變成只能讀")]
    public static async Task Held()
    {
        var games = World(6, 40, 1, .2); var file = NewFile();
        using (var service = WithDirect(file, games[..20])) { }
        var other = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);   // 像防毒掃描那樣：別人可以讀、暫時不能寫
        var release = Task.Delay(300).ContinueWith(_ => other.Dispose());
        using var again = new RatingService(file, new StatsFake { Offline = true });
        Check.True(release.IsCompleted, "要等到對方放開");
        Check.Equal(20, again.AddMatches(games));
        await release;
    }

    [Test("每場分數只用當時以前的紀錄，之後補進來的對局不會改變它")]
    public static void NoPeeking()
    {
        List<MatchRecord> games = [.. World(7, 900, 9, .2, people: 300).OrderBy(g => g.StartMs)]; var cut = 600;   // 產生的順序和時間差幾毫秒，要照時間切
        var me = games.Take(cut).SelectMany(g => g.Players).CountBy(p => p.Puuid).MaxBy(p => p.Value).Key;
        using var full = WithDirect(NewFile(), games);
        using var past = WithDirect(NewFile(), games[..cut]);
        static Dictionary<long, string> Points(RatingService s, string me) =>
            View(s.GetOverview(me)).GetProperty("me").GetProperty("history").EnumerateArray().ToDictionary(p => p.GetProperty("at").GetInt64(), p => p.GetRawText());
        var (now, then) = (Points(full, me), Points(past, me));
        Check.True(then.Count >= 10 && now.Count > then.Count, $"場次要夠多才測得到（{then.Count}、{now.Count}）");
        foreach (var (at, point) in then) Check.Equal(point, now[at], "走勢");

        static Dictionary<long, string> Briefs(RatingService s, string who) =>
            View(s.GetPlayer(who)!).GetProperty("matches").EnumerateArray().ToDictionary(m => m.GetProperty("gameId").GetInt64(), m => m.GetRawText());
        var (nowBriefs, thenBriefs) = (Briefs(full, me), Briefs(past, me));
        foreach (var (id, brief) in thenBriefs.Where(b => nowBriefs.ContainsKey(b.Key))) Check.Equal(brief, nowBriefs[id], "對戰列表");

        // 最後一場的「當時分數」就是目前的分數
        var overview = View(past.GetOverview(me)).GetProperty("me");
        var last = overview.GetProperty("history")[then.Count - 1];
        var others = games[..cut].Where(g => g.StartMs > last.GetProperty("at").GetInt64()).SelectMany(g => g.Players).Select(p => p.Puuid).ToHashSet();
        if (!games[..cut].Where(g => g.Players.Any(p => p.Puuid == me)).SelectMany(g => g.Players).Any(p => others.Contains(p.Puuid)))
            Check.Equal(overview.GetProperty("player").GetProperty("rating").GetProperty("score").GetInt32(), last.GetProperty("score").GetInt32());
    }

    [Test("清空：什麼人都不剩、權重表留著、檔案變小")]
    public static async Task Wipe()
    {
        var games = Realistic(2, 1500, 3000); var file = NewFile(); var stats = new StatsFake();
        using (var service = new RatingService(file, stats))
        {
            await service.PrepareAsync();
            service.AddMatches(games);
            service.RunCheckIfDue();
            service.GetOverview(games[0].Players[0].Puuid);
            long Size() => new FileInfo(file).Length + new FileInfo(file + "-wal").Length;   // 還沒併回主檔的寫入紀錄也占空間
            var size = Size();
            service.Wipe();
            Check.True(size > 1_000_000 && Size() < size / 10, $"{size} → {Size()}");
            var overview = View(service.GetOverview(null));
            Check.Equal("""{"me":null,"recent":[],"check":{"status":"few","pairs":0,"days":0,"correlation":null,"strongerWins":null},"stored":{"players":0,"matches":0}}""", overview.GetRawText());
            Check.True(service.GetPlayer(games[0].Players[0].Puuid) is null);
            stats.Asked.Clear();
            await service.PrepareAsync();
            Check.Equal(1, stats.Asked.Count, "權重表還在，不用重抓");
            Check.Equal(3, service.AddMatches(games[..3]), "清空後可以繼續存");
        }
        using (var service = new RatingService(file, stats)) service.Wipe();
        Check.True(File.ReadAllBytes(file).AsSpan().IndexOf("玩家"u8) < 0, "檔案裡不可以殘留名字");
    }

    [Test("總覽與玩家頁的格式")]
    public static void Shapes()
    {
        var games = World(8, 1200, 6, .2, people: 300);
        var me = games[^1].Players[0].Puuid;
        using var service = WithDirect(NewFile(), games);
        var overview = View(service.GetOverview(me));
        static string Keys(JsonElement e) => string.Join(',', e.EnumerateObject().Select(p => p.Name));
        Check.Equal("me,recent,check,stored", Keys(overview));
        Check.Equal("status,pairs,days,correlation,strongerWins", Keys(overview.GetProperty("check")));
        var player = overview.GetProperty("me").GetProperty("player");
        Check.Equal("key,name,tag,me,rating,record,ratingState,seen,lastSeen", Keys(player));
        Check.Equal((me, true, "ready"), (player.GetProperty("key").GetString()!, player.GetProperty("me").GetBoolean(), player.GetProperty("ratingState").GetString()!));
        Check.Equal("score,error,percentile,coverage", Keys(player.GetProperty("rating")));
        Check.Equal("games,recent,winRate,championGames,championWinRate", Keys(player.GetProperty("record")));

        var mine = games.Where(g => g.Players.Any(p => p.Puuid == me)).OrderBy(g => g.StartMs).ToList();
        var record = player.GetProperty("record");
        Check.Equal(string.Join(',', mine.TakeLast(20).Select(g => g.Players.Single(p => p.Puuid == me).Win ? 1 : 0)), string.Join(',', Numbers(record.GetProperty("recent"))), "舊到新");
        Check.Equal(mine.Count, record.GetProperty("games").GetInt32());
        Check.Near(Numbers(record.GetProperty("recent")).Average(), record.GetProperty("winRate").GetDouble(), 1e-4);

        var history = overview.GetProperty("me").GetProperty("history");
        Check.Equal("at,score,error,win,championId", Keys(history[0]));
        Check.True(history.GetArrayLength() <= 60 && history.EnumerateArray().Select(p => p.GetProperty("at").GetInt64()).SequenceEqual(history.EnumerateArray().Select(p => p.GetProperty("at").GetInt64()).Order()));

        var recent = overview.GetProperty("recent").EnumerateArray().ToList();
        Check.Equal(40, recent.Count);
        Check.True(recent.Zip(recent.Skip(1)).All(p => p.First.GetProperty("lastSeen").GetInt64() >= p.Second.GetProperty("lastSeen").GetInt64()), "新到舊");
        foreach (var p in recent)
        {
            var together = mine.Where(g => g.Players.Any(q => q.Puuid == p.GetProperty("key").GetString())).ToList();
            Check.Equal((together.Count, together[^1].StartMs, false), (p.GetProperty("seen").GetInt32(), p.GetProperty("lastSeen").GetInt64(), p.GetProperty("me").GetBoolean()));
        }

        var page = View(service.GetPlayer(recent[0].GetProperty("key").GetString()!)!);
        Check.Equal("player,matches", Keys(page));
        SameJson(recent[0], page.GetProperty("player"), "總覽和玩家頁說的要一樣");
        var match = page.GetProperty("matches")[0];
        Check.Equal("gameId,at,duration,championId,win,kills,deaths,assists,augments,score", Keys(match));
        var original = games.Single(g => g.GameId == match.GetProperty("gameId").GetInt64()); var seat = original.Players.Single(p => p.Puuid == recent[0].GetProperty("key").GetString());
        Check.Equal((original.StartMs, 900, seat.ChampionId, seat.Win, seat.Kills), (match.GetProperty("at").GetInt64(), match.GetProperty("duration").GetInt32(), match.GetProperty("championId").GetInt32(), match.GetProperty("win").GetBoolean(), match.GetProperty("kills").GetInt32()));
        Check.True(page.GetProperty("matches").GetArrayLength() <= 40 && service.GetPlayer(Id(999_999)) is null);

        var champion = seat.ChampionId;
        var rated = service.RateLobby([new(seat.Puuid, champion, false)]).Records[seat.Puuid];
        var same = games.SelectMany(g => g.Players).Where(p => p.Puuid == seat.Puuid && p.ChampionId == champion).ToList();
        Check.Equal((same.Count, Math.Round(same.Average(p => p.Win ? 1 : 0), 4)), (rated.ChampionGames, rated.ChampionWinRate!.Value), "這位英雄的場次與勝率");
        Check.True(service.RateLobby([new(seat.Puuid, 7, false)]).Records[seat.Puuid] is { ChampionGames: 0, ChampionWinRate: null });
    }

    [Test("找名字：不分大小寫與全半形、名字換過用最近的、最多 20 人")]
    public static void Find()
    {
        int[] champions = [.. Enumerable.Repeat(1000, 10)];
        MatchRecord Named(long id, int t, params (int Player, string Name)[] names) => Match(id, t * 3_600_000L, true, [1, 2, 3, 4, 5, 6, 7, 8, 9, (int)id + 100], champions) is var m
            ? m with { Players = [.. m.Players.Select((p, k) => names.FirstOrDefault(n => n.Player == k + 1) is { Name: { } name } ? p with { Name = name } : p)] } : null!;
        using var service = WithDirect(NewFile());
        service.AddMatches([Named(1, 10, (2, "Ｆrost 霜線"), (3, "新名字")), Named(2, 5, (3, "舊名字"))]);
        service.GetOverview(Id(1));
        string Who(string q) => string.Join(',', View(service.Find(q)).GetProperty("players").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        Check.Equal("Ｆrost 霜線", Who("fROST"));
        Check.Equal("Ｆrost 霜線", Who("ｆｒｏｓｔ霜"), "空白不影響");
        Check.Equal("新名字,", Who("新名字") + "," + Who("舊名字"), "補進來的舊對局不可以蓋掉新名字");
        Check.Equal("Ｆrost 霜線", Who("霜線#tw"));
        Check.Equal("", Who("tw2"), "只比名字，沒打 # 不比標籤");
        Check.Equal(",", Who(" ") + "," + Who("%"));
        service.AddMatches(Enumerable.Range(10, 40).Select(i => Named(i, 100 + i)));
        Check.Equal(20, View(service.Find("玩家")).GetProperty("players").GetArrayLength());
    }

    [Test("閒時補資料：最近同場、場次少、三天內沒問過")]
    public static void Fill()
    {
        int[] champions = [.. Enumerable.Repeat(1000, 10)];
        // 2～5 每場都在（場次夠多），其他人各出現一次；最後一場是別人的
        var games = Enumerable.Range(0, 12).Select(i => Match(i + 1, i * 3_600_000L, true, [1, 2, 3, 4, 5, 100 + i, 200 + i, 300 + i, 400 + i, 500 + i], champions)).ToList();
        games.Add(Match(99, 99 * 3_600_000L, true, [.. Enumerable.Range(900, 10)], champions));
        var clock = new Clock();
        using var service = WithDirect(NewFile(), games, clock);
        Check.Equal(string.Join(',', ((int[])[111, 211, 311]).Select(Id)), string.Join(',', service.NextToFill(3)), "還沒開過總覽也知道該查誰；最近的先");
        service.GetOverview(Id(1));
        Check.Equal(string.Join(',', ((int[])[411, 511, 110]).Select(Id)), string.Join(',', service.NextToFill(3)), "問過的不再給");
        Check.Equal(60 - 6, service.NextToFill(1000).Count, "只有跟我同場過、場次少的人");
        Check.Equal(0, service.NextToFill(10).Count);
        clock.Now += TimeSpan.FromDays(3) + TimeSpan.FromMinutes(1);
        Check.Equal(Id(111), service.NextToFill(1).Single(), "三天後可以再問");
        Check.True(service.NextToFill(5, Id(905)).Contains(Id(900)) && service.NextToFill(5).Contains(Id(906)), "換了帳號就查新帳號遇到的人，之後也記得");
    }

    [Test("紀錄檔裡沒有識別碼與名字")]
    public static async Task Quiet()
    {
        var lines = new List<string>(); var before = Log.Echo;
        Log.Echo = lines.Add;
        try
        {
            var games = Realistic(3, 600, 200); var file = NewFile(); var stats = new StatsFake { Offline = true };
            File.WriteAllText(file, "壞掉的檔案".PadRight(5000, '壞'));
            using var service = new RatingService(file, stats);
            await Prepares(service); stats.Offline = false; await service.PrepareAsync();
            service.AddMatches(games); service.RunCheckIfDue();
            service.GetOverview(games[0].Players[0].Puuid); service.GetPlayer(games[0].Players[1].Puuid); service.Find("玩家1"); service.NextToFill(5); service.Wipe();
            Check.True(lines.Count >= 4, "要有紀錄");
            foreach (var line in lines) Check.True(!line.Contains("玩家1") && !games.SelectMany(g => g.Players).Any(p => line.Contains(p.Puuid)), line);
        }
        finally { Log.Echo = before; }
    }

    [Test("很多執行緒同時用不會出錯；關閉後再用會明確拒絕")]
    public static async Task Threads()
    {
        var games = World(9, 1200, 9, .2); var me = games[^1].Players[0].Puuid;
        LobbyMember[] lobby = [.. games[^1].Players.Select(p => new LobbyMember(p.Puuid, p.ChampionId, p.Blue))];
        var service = WithDirect(NewFile());
        var added = 0;
        await Parallel.ForAsync(0, 48, async (i, ct) =>
        {
            await Task.Yield();
            switch (i % 8)
            {
                case 0 or 1 or 2 or 3: Interlocked.Add(ref added, service.AddMatches(games.Skip(i / 8 * 200).Take(200))); break;
                case 4: service.RateLobby(lobby); break;
                case 5: service.GetOverview(me); break;
                case 6: service.RunCheckIfDue(ct); break;
                default: service.Find("玩家1"); service.GetPlayer(me); service.NextToFill(2); await Prepares(service); break;
            }
        });
        Check.Equal((1200, 1200), (added, View(service.GetOverview(me)).GetProperty("stored").GetProperty("matches").GetInt32()));
        service.Dispose(); service.Dispose();
        try { service.RateLobby(lobby); throw new CheckFailed("應該拒絕"); } catch (ObjectDisposedException) { }
    }

    // ───────────── 速度與大小 ─────────────

    /// <summary>
    /// 用真實排行檔的英雄與海克斯編號造的對局：第 1 位在最後 regulars 場都出現（帶兩個固定朋友），其他人從 pool 裡隨機。
    /// </summary>
    static List<MatchRecord> Realistic(int seed, int games, int pool, int regulars = 200)
    {
        var random = new Random(seed);
        int[] champions = [.. ChoiceWeights.Samples(Fixtures.Bytes("aramkit/champion-rankings.json"), "rows").Keys], augments = [.. ChoiceWeights.Samples(Fixtures.Bytes("aramkit/augment-rankings.json"), "all").Keys];
        return [.. Enumerable.Range(0, games).Select(i =>
        {
            var strangers = new HashSet<int>();
            while (strangers.Count < 10) strangers.Add(random.Next(10, pool + 10));
            int[] people = [.. strangers];
            if (i % Math.Max(1, games / regulars) == 0) (people[0], people[1], people[2]) = (1, 2, 3);
            var match = Match(7_000_000_000 + i, 1_790_000_000_000 + i * 600_000L, random.Next(2) == 0, people, [.. people.Select(_ => random.GetItems(champions, 1)[0])]);
            return match with { Players = [.. match.Players.Select(p => p with { Augments = random.GetItems(augments, 4), Items = [3031, 3036, 6672, 3094, 3006, 126697, 0] })] };
        })];
    }

    static double Median(int times, Action work)
    {
        var ms = new List<double>();
        for (int i = 0; i < times; i++) { var clock = Stopwatch.StartNew(); work(); ms.Add(clock.Elapsed.TotalMilliseconds); }
        return ms.Order().ElementAt(times / 2);
    }

    [Test("速度：5000 場的資料庫")]
    public static async Task Speed()
    {
        // 現在這場的 10 人各 50 場、每場同場的都是沒重複的陌生人：即時算分最吃力的情況。另外補到 5000 場
        var random = new Random(1); var next = 100_000;
        var filler = Realistic(4, 4500, 2_500, 500); var template = filler[0];   // 其他人平均每人約 20 場，像補過資料的樣子
        var lobbyGames = Enumerable.Range(0, 500).Select(i => template with
        {
            GameId = 8_000_000_000 + i, StartMs = 1_790_000_000_000 + i * 5_000_000L,
            Players = [.. template.Players.Select((p, k) => p with { Puuid = k == i % 2 * 5 ? Id(50_000 + i % 10) : Id(next++), ChampionId = filler[random.Next(filler.Count)].Players[k].ChampionId })],
        }).ToList();
        var file = NewFile();
        using (var service = new RatingService(file, new StatsFake()))
        {
            await service.PrepareAsync();
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var memory = Process.GetCurrentProcess().PrivateMemorySize64;
            var batches = filler.Concat(lobbyGames).Chunk(200).Select(b => (IReadOnlyList<MatchRecord>)b).ToList();
            var queue = new Queue<IReadOnlyList<MatchRecord>>(batches);
            var adding = Median(batches.Count, () => service.AddMatches(queue.Dequeue()));

            LobbyMember[] lobby = [.. Enumerable.Range(0, 10).Select(k => new LobbyMember(Id(50_000 + k), 1, k < 5))];
            var first = Stopwatch.StartNew(); var rated = service.RateLobby(lobby); var cold = first.Elapsed.TotalMilliseconds;
            Check.Equal((10, 50), (rated.Records.Count, rated.Records.Values.Min(r => r.Games)));
            var rating = Median(15, () => service.RateLobby(lobby));
            first.Restart(); var overview = View(service.GetOverview(Id(1))); var coldOverview = first.Elapsed.TotalMilliseconds;
            Check.True(overview.GetProperty("me").GetProperty("history").GetArrayLength() > 0 && overview.GetProperty("recent").GetArrayLength() == 40);
            var overviewing = Median(9, () => service.GetOverview(Id(1)));
            var playing = Median(9, () => service.GetPlayer(Id(1)));
            var finding = Median(9, () => service.Find("玩家1"));
            var filling = Median(9, () => service.NextToFill(1));
            first.Restart(); service.RunCheckIfDue(); var checking = first.Elapsed.TotalMilliseconds;
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using var process = Process.GetCurrentProcess();
            Console.WriteLine($"    量測：加入 200 場 {adding:F1} 毫秒；十人算分 {rating:F1}（第一次 {cold:F1}）；總覽 {overviewing:F1}（第一次 {coldOverview:F1}）；玩家頁 {playing:F1}；找人 {finding:F1}；選補資料的人 {filling:F2}；自我檢驗 {checking:F0}");
            Console.WriteLine($"    量測：資料庫 {new FileInfo(file).Length / 1048576.0:F1} MB（另有寫入紀錄 {new FileInfo(file + "-wal").Length / 1048576.0:F1} MB）；{overview.GetProperty("stored")}；私有記憶體增加 {(process.PrivateMemorySize64 - memory) / 1048576.0:F1} MB");
            Check.True(rating < 50, $"十人算分 {rating:F1} 毫秒");
            Check.True(overviewing < 200, $"總覽 {overviewing:F1} 毫秒");
        }
    }
}
