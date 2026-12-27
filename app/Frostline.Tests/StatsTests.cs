using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Frostline.Configuration;
using Frostline.Stats;

namespace Frostline.Tests;

public static partial class StatsTests
{
    internal const string Data = "data/16.24-20261220-90cf685f75ee";
    const string Resources = "resources/16.24-19bc5a6bb36d/zh-TW/resources";
    const string Versions = "data/versions.json", Yasuo = Data + "/stats/all/champion-details/157.json";
    const string Ranking = Data + "/stats/all/champion-rankings.json";

    // ───────────── 假的網路 ─────────────

    /// <summary>照網址回樣本檔，並記下每一次請求。測試不會連到外面。</summary>
    internal sealed class FakeWeb : HttpMessageHandler
    {
        static readonly Dictionary<string, string> Files = new()
        {
            [Versions] = "versions.json",
            [Yasuo] = "champ157.json",
            [Data + "/stats/all/champion-details/54.json"] = "all-champion-details-54-malphite-tank.json",
            [Data + "/stats/all/champion-details/99.json"] = "all-champion-details-99-lux-mage.json",
            [Data + "/stats/high/champion-details/157.json"] = "high-champion-details-157.json",
            [Data + "/stats/all/champion-rankings.json"] = "champion-rankings.json",
            [Data + "/stats/high/champion-rankings.json"] = "high-champion-rankings.json",
            [Data + "/stats/all/augment-rankings.json"] = "augment-rankings.json",
            [Data + "/stats/high/augment-rankings.json"] = "high-augment-rankings.json",
            [Resources + "/champions.json"] = "res-champions.json",
            [Resources + "/augments.json"] = "res-augments.json",
            [Resources + "/items.json"] = "res-items.json",
            [Resources + "/archetypes.json"] = "res-archetypes.json",
            [Data + "/stats/all/champion-details/157-single-augments.json"] = "all-champion-details-157-single-augments.trimmed.json",
        };

        int _running;
        public ConcurrentQueue<(string Path, long Time, string ETag, string Agent, string[] Headers)> Calls { get; } = new();
        public int Peak { get; private set; }
        public bool Offline { get; set; }
        public TimeSpan Delay { get; set; }
        /// <summary>哪些網址要等 Delay 那麼久。</summary>
        public Func<string, bool> Slow { get; set; } = _ => true;
        /// <summary>要特別處理的網址；回 null 就照樣本檔回。</summary>
        public Func<string, HttpResponseMessage?> Special { get; set; } = _ => null;
        public Dictionary<string, (string Body, string ETag)> Bodies { get; } = [];

        public int Count(string path) => Calls.Count(c => c.Path == path);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            var path = url.Replace("https://data.aramkit.com/", "").Replace("https://arammeta.com/api/", "tw:").Replace("https://cdn.communitydragon.org/", "cd:")
                .Replace("https://raw.githubusercontent.com/czgreat/aramhex-data/main/", "hex:").Replace("https://raw.githubusercontent.com/czgreat/aramhex-data/", "hex:");
            var etag = request.Headers.IfNoneMatch.ToString();
            Calls.Enqueue((path, Stopwatch.GetTimestamp(), etag, request.Headers.UserAgent.ToString(), [.. request.Headers.Select(h => h.Key)]));
            lock (Calls) Peak = Math.Max(Peak, ++_running);
            try
            {
                if (Delay > TimeSpan.Zero && Slow(path)) await Task.Delay(Delay, ct);
                if (Offline) throw new HttpRequestException("沒有網路");
                if (Special(path) is { } special) return special;
                if (Bodies.TryGetValue(path, out var body))
                    return etag == body.ETag ? new HttpResponseMessage(HttpStatusCode.NotModified) : Ok(Encoding.UTF8.GetBytes(body.Body), body.ETag);
                if (!Files.TryGetValue(path, out var file)) return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("<html>404</html>") };
                return path == Versions && etag == "\"v1\"" ? new HttpResponseMessage(HttpStatusCode.NotModified) : Ok(Fixtures.Bytes("aramkit/" + file), path == Versions ? "\"v1\"" : null);
            }
            finally { lock (Calls) _running--; }
        }

        public static HttpResponseMessage Ok(byte[] body, string? etag = null)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
            if (etag is not null) response.Headers.TryAddWithoutValidation("ETag", etag);
            return response;
        }
    }

    /// <summary>每個測試用自己的快取資料夾。</summary>
    sealed class Box : IDisposable
    {
        readonly string _before = Paths.Data;
        readonly List<StatsSource> _opened = [];
        public FakeWeb Web { get; } = new();
        public SettingsStore Settings { get; }
        public string Cache { get; }

        public Box()
        {
            Paths.Data = Path.Combine(_before, "stats-" + Guid.NewGuid().ToString("N")[..8]);
            Cache = Paths.Cache;
            Settings = new SettingsStore(Paths.SettingsFile);
        }

        /// <summary>重複呼叫等於把程式關掉重開：記憶體是空的，檔案還在。</summary>
        /// <param name="polite">照正式版那樣隔 0.26 秒才問下一個。網路是假的，所以只有驗證間隔和重試的那幾項才要等</param>
        public StatsSource Open(bool polite = false)
        {
            var source = new StatsSource(Settings, Web, polite);
            _opened.Add(source);
            return source;
        }

        public void MakeOld(string stamp, double hours) => File.SetLastWriteTimeUtc(Path.Combine(Cache, stamp), DateTime.UtcNow.AddHours(-hours));
        public void Set(string json) => Settings.Patch(JsonDocument.Parse(json).RootElement);
        public void Dispose() { foreach (var s in _opened) s.Dispose(); Paths.Data = _before; }
    }

    static void SameJson(string want, byte[]? got, string why = "")
    {
        using var a = JsonDocument.Parse(want);
        using var b = JsonDocument.Parse(Check.NotNull(got, why + " 沒有資料"));
        Check.True(JsonElement.DeepEquals(a.RootElement, b.RootElement), $"{why} 內容不同：{Encoding.UTF8.GetString(got!)}");
    }

    static async Task<T> Throws<T>(Func<Task> work) where T : Exception
    {
        try { await work(); }
        catch (T e) { return e; }
        throw new CheckFailed($"應該丟出 {typeof(T).Name}");
    }

    // ───────────── 下載與存檔 ─────────────

    [Test("抓過的檔案不再請求，重開程式也一樣，內容和原檔一字不差")]
    public static async Task CacheHit()
    {
        using var box = new Box();
        box.Web.Special = path => path.EndsWith(".webp") ? FakeWeb.Ok([82, 73, 70, 70]) : path.StartsWith("cd:") ? FakeWeb.Ok([255, 216]) : null;
        foreach (var source in new[] { box.Open(), box.Open() })
            for (var i = 0; i < 2; i++)
            {
                Check.True(Check.NotNull(await source.GetJsonAsync(Yasuo)).AsSpan().SequenceEqual(Fixtures.Bytes("aramkit/champ157.json")));
                Check.Equal("image/webp", (await source.GetAssetAsync("assets/champion/157-617df344cd83.webp"))!.ContentType);
                Check.Equal("image/jpeg", (await source.GetSplashAsync(157))!.ContentType);
            }
        Check.Equal(3, box.Web.Calls.Count, "請求數");
        Check.Equal(1, box.Web.Count("cd:latest/champion/157/splash-art/centered"));
        Check.True(box.Web.Calls.All(c => c.Agent == "Frostline/0.1" && c.Headers is ["User-Agent"]), "除了程式名稱不應該帶別的標頭");
        Check.Equal(Fixtures.Bytes("aramkit/champ157.json").Length + 6L, box.Open().CacheBytes, "快取大小");
    }

    [Test("版本清單 6 小時內不再問；過期後帶 ETag，拿到 304 沿用")]
    public static async Task VersionsETag()
    {
        using var box = new Box();
        await box.Open().GetJsonAsync(Versions);
        await box.Open().GetJsonAsync(Versions);
        Check.Equal(1, box.Web.Calls.Count, "6 小時內的請求數");
        box.MakeOld("ak/data/versions.json.etag", 7);
        var source = box.Open();
        Check.True(Check.NotNull(await source.GetJsonAsync(Versions)).AsSpan().SequenceEqual(Fixtures.Bytes("aramkit/versions.json")));
        Check.Equal("\"v1\"", box.Web.Calls.Last().ETag, "帶出去的 ETag");
        await source.GetJsonAsync(Versions);
        Check.Equal(2, box.Web.Calls.Count, "304 之後又過 6 小時才再問");
    }

    [Test("離線時沿用舊的版本清單，而且不會每次都重試；完全沒有舊檔才丟例外")]
    public static async Task Offline()
    {
        using var box = new Box();
        box.Web.Offline = true;
        await Throws<HttpRequestException>(() => box.Open().GetJsonAsync(Versions));
        await Throws<HttpRequestException>(() => box.Open().GetJsonAsync(Yasuo));
        Check.True(await box.Open().GetAdviceAsync(157) is null, "完全沒資料時建議是空的，不丟例外");
        Check.Equal(0, (await box.Open().GetAugmentsAsync()).Count);
        Check.Equal(0, (await box.Open().GetChampionRanksAsync()).Count);

        box.Web.Offline = false;
        await box.Open().GetAdviceAsync(157);
        box.MakeOld("ak/data/versions.json.etag", 7);
        box.Web.Offline = true;
        var source = box.Open();
        var before = box.Web.Count(Versions);
        Check.NotNull(await source.GetAdviceAsync(157), "離線時應該用存過的檔案");
        Check.NotNull(await source.GetJsonAsync(Versions));
        Check.Equal(before + 3, box.Web.Count(Versions), "一次加兩次重試，之後先不再問");
    }

    [Test("來源很慢時先給舊的版本清單，更新留在背景做完")]
    public static async Task SlowRefresh()
    {
        using var box = new Box();
        await box.Open().GetJsonAsync(Versions);
        box.MakeOld("ak/data/versions.json.etag", 7);
        box.Web.Delay = TimeSpan.FromSeconds(5);
        var source = box.Open();
        var clock = Stopwatch.StartNew();
        Check.NotNull(await source.GetJsonAsync(Versions));
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(4.6), $"等了 {clock.ElapsedMilliseconds} 毫秒");
        await Task.Delay(1500);
        Check.NotNull(await source.GetJsonAsync(Versions));
        Check.Equal(2, box.Web.Calls.Count, "背景更新完成後不用再問");
    }

    [Test("404 回 null，而且短時間內不再問")]
    public static async Task NotFound()
    {
        using var box = new Box();
        var source = box.Open();
        for (var i = 0; i < 3; i++)
        {
            Check.True(await source.GetJsonAsync(Data + "/stats/all/champion-details/99999.json") is null);
            Check.True(await source.GetAssetAsync("assets/item/none.webp") is null);
        }
        Check.Equal(2, box.Web.Calls.Count);
        Check.True(await source.GetAdviceAsync(99999) is null, "沒有這位英雄");
    }

    [Test("同一個檔同時很多人要，只請求一次；其中一位取消不影響別人")]
    public static async Task Merge()
    {
        using var box = new Box();
        box.Web.Delay = TimeSpan.FromMilliseconds(200);
        var source = box.Open();
        using var cancel = new CancellationTokenSource(50);
        var quitter = source.GetJsonAsync(Yasuo, cancel.Token);
        var all = Task.WhenAll(Enumerable.Range(0, 20).Select(_ => source.GetJsonAsync(Yasuo)));
        await Throws<OperationCanceledException>(() => quitter);
        Check.True(!all.IsCompleted, "取消要馬上生效，不等下載");
        Check.True((await all).All(x => x is { Length: > 300_000 }));
        await Throws<OperationCanceledException>(() => source.GetJsonAsync(Versions, new CancellationToken(true)));
        Check.Equal(1, box.Web.Calls.Count);
    }

    [Test("路徑檢查擋掉 .. 與奇怪字元，一次請求都不送")]
    public static async Task BadPaths()
    {
        using var box = new Box();
        var source = box.Open();
        foreach (var path in new[]
        {
            "", "/", "../settings.json", "data/../../settings.json", "data/..json", "/data/versions.json", "data//versions.json", "C:/x.json", @"data\versions.json",
            "data/versions.json?x=1", "data/%2e%2e/x.json", "data/versions.json\n", "data/版本.json", "data/a b.json", "data/versions.txt", "data/versions", "./x.json", "data/.hidden.json",
        }) Check.True(await source.GetJsonAsync(path) is null, path);
        foreach (var path in new[] { "", "data/versions.json", "assets/../data/x.webp", "assets/x", "assets/x.exe", "assets/x.json", "/assets/x.webp", "Assets/x.webp", "assets//x.webp" })
            Check.True(await source.GetAssetAsync(path) is null, path);
        foreach (var path in new[] { "", "summary.json", "champion", "champion/", "champion/abc", "champion/1/2", "champion/../summary", "champion/１５７", "champion/157\n" })
            Check.True(await source.GetTaiwanAsync(path) is null, path);
        Check.True(await source.GetSplashAsync(0) is null && await source.GetSplashAsync(-1) is null);
        Check.Equal(0, box.Web.Calls.Count);
    }

    [Test("只有 429、5xx 與斷線會重試，最多 2 次")]
    public static async Task Retry()
    {
        using var box = new Box();
        var source = box.Open(polite: true);
        var left = 2;
        box.Web.Special = _ => left-- > 0 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        Check.NotNull(await source.GetJsonAsync(Yasuo));
        Check.Equal(3, box.Web.Calls.Count, "失敗兩次後成功");

        box.Web.Special = _ => new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        Check.Equal(HttpStatusCode.TooManyRequests, (await Throws<HttpRequestException>(() => source.GetJsonAsync("data/a.json"))).StatusCode);
        Check.Equal(3, box.Web.Count("data/a.json"));

        box.Web.Special = _ => new HttpResponseMessage(HttpStatusCode.Forbidden);
        await Throws<HttpRequestException>(() => source.GetJsonAsync("data/b.json"));
        Check.Equal(1, box.Web.Count("data/b.json"), "403 不重試");
    }

    [Test("JSON 間隔至少 250 毫秒、同時最多 2 個；圖片同時最多 6 個")]
    public static async Task Limits()
    {
        using var box = new Box();
        box.Web.Delay = TimeSpan.FromMilliseconds(700);
        box.Web.Special = path => FakeWeb.Ok(path.EndsWith(".json") ? "{}"u8.ToArray() : [1]);
        var source = box.Open(polite: true);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(i => source.GetJsonAsync($"data/{i}.json")));
        var times = box.Web.Calls.Select(c => c.Time).ToList();
        var gaps = times.Skip(1).Zip(times, (b, a) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds).ToList();
        Check.True(gaps.All(g => g >= 250), $"間隔 {string.Join("、", gaps.Select(g => g.ToString("0")))}");
        Check.Equal(2, box.Web.Peak, "JSON 同時幾個");

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => source.GetAssetAsync($"assets/{i}.webp")));
        Check.Equal(6, box.Web.Peak, "圖片同時幾個");
    }

    [Test("下載到一半斷掉不留下半個檔；存檔內容壞掉會重抓")]
    public static async Task HalfFile()
    {
        using var box = new Box();
        var source = box.Open();
        box.Web.Special = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) };
        await Throws<HttpRequestException>(() => source.GetJsonAsync(Yasuo));
        var file = Path.Combine(box.Cache, "ak", Yasuo);
        Check.True(!File.Exists(file), "不應該有半個檔");
        box.Web.Special = _ => null;
        Later(source, TimeSpan.FromMinutes(6)); // 斷過線，五分鐘內不再問
        Check.NotNull(await source.GetJsonAsync(Yasuo));

        File.WriteAllBytes(file, new byte[5000]);
        Check.Equal((byte)'{', Check.NotNull(await source.GetJsonAsync(Yasuo))[0]);
    }

    sealed class BrokenStream : MemoryStream
    {
        bool _sent;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_sent) throw new IOException("連線中斷");
            _sent = true;
            "{\"half\":"u8.CopyTo(buffer.Span);
            return ValueTask.FromResult(8);
        }
    }

    [Test("換新版本後，刪掉不在清單裡的舊資料夾，其他留著")]
    public static async Task DeleteOld()
    {
        using var box = new Box();
        await box.Open().GetAdviceAsync(157);
        string At(string path) => Path.Combine(box.Cache, "ak", path);
        foreach (var old in new[] { "data/16.21-old/stats", "resources/16.21-old/zh-TW", "data/16.23-20261209-679f8ff296a6/stats", "assets/champion" })
        {
            Directory.CreateDirectory(At(old));
            File.WriteAllText(Path.Combine(At(old), "x.json"), "{}");
        }
        box.MakeOld("ak/data/versions.json.etag", 7);
        box.Web.Bodies[Versions] = (Encoding.UTF8.GetString(Fixtures.Bytes("aramkit/versions.json")).Replace("16.22", "16.25"), "\"v2\"");
        await box.Open().GetJsonAsync(Versions);
        Check.True(!Directory.Exists(At("data/16.21-old")) && !Directory.Exists(At("resources/16.21-old")), "舊版還在");
        Check.True(Directory.Exists(At(Data)) && Directory.Exists(At("data/16.23-20261209-679f8ff296a6")) && Directory.Exists(At("assets/champion")), "不該刪的被刪了");

        box.MakeOld("ak/data/versions.json.etag", 7);
        box.Web.Bodies[Versions] = ("""{"versions":[]}""", "\"v3\"");
        Check.True(Check.NotNull(await box.Open().GetJsonAsync(Versions)).Length > 500, "壞掉的清單不可以蓋掉好的");
        Check.True(Directory.Exists(At(Data)));
    }

    // ───────────── 英雄建議 ─────────────

    [Test("犽宿的建議和樣本、網頁顯示的一樣")]
    public static async Task YasuoAdvice()
    {
        using var box = new Box();
        var advice = Check.NotNull(await box.Open().GetAdviceAsync(157));
        Check.Equal("犽宿", advice.Name);
        Check.Equal("assets/champion/157-617df344cd83.webp", advice.IconPath);
        Check.Near(0.5934, advice.WinRate);

        using var sample = JsonDocument.Parse(Fixtures.Bytes("aramkit/champ157.json"));
        var augments = sample.RootElement.GetProperty("augments");
        void Same(JsonElement rows, IReadOnlyDictionary<int, AugmentAdvice> got)
        {
            Check.True(got.Count >= rows.GetArrayLength(), "樣本有的都要在，沒有的用比較粗的資料補");
            foreach (var row in rows.EnumerateArray())
            {
                var one = got[row.GetProperty("id").GetInt32()];
                Check.Near(row.GetProperty("winRate").GetDouble(), one.WinRate);
                Check.Near(row.GetProperty("winRate").GetDouble() - 0.5934, one.Gain);
                Check.Equal(row.GetProperty("sampleCount").GetInt64(), one.Samples);
                Check.True(!one.General && (one.Samples < 100_000 || Math.Abs(one.Value - one.Gain) < .01), "樣本多的，修正後和原始差不多");
            }
        }
        Same(augments.GetProperty("all"), advice.Augments);
        Check.True(advice.AugmentsByStage.Keys.Order().SequenceEqual([1, 2, 3, 4]));
        foreach (var (stage, got) in advice.AugmentsByStage) Same(augments.GetProperty("stages").GetProperty($"{stage}"), got);
        foreach (var all in advice.AugmentsByStage.Values.Append(advice.Augments))
            Check.True(all.Count >= advice.Augments.Count && all.Values.All(a => "SABCD".Contains(a.Tier) && a.Tier != "" && double.IsFinite(a.Value)), "每一次、每個海克斯都有評級");

        var bees = advice.Augments[3048];
        Check.Equal(new AugmentAdvice(3048, "彈跳蜜蜂", "prismatic", "assets/augment/1337-508a6c4b3121.webp", "S", 0.7051, 0.7051 - 0.5934, 221031, null, bees.Value) { Evidence = 221031 }, bees);
        Check.Near(bees.Gain, bees.Value, .001, "22 萬場，幾乎不用修正");
        Check.Near(0.7265, advice.AugmentsByStage[1][3048].WinRate);

        // 下面這組是用網頁的 profiles() 與 reliable() 對同一個樣本算出來的
        SameBuild(advice, [1018, 1052, 1052], [123430, 3032, 6333], 3008, [3065, 2517, 3031, 3072, 3036, 3091], "E>Q>W", 0.6611, 684760);
    }

    static void SameBuild(ChampionAdvice? advice, int[] starters, int[] core, int? boots, int[] later, string skills, double winRate, long samples)
    {
        var build = Check.NotNull(advice?.Builds.FirstOrDefault(), "沒有出裝");
        Check.True(build.Starters.SequenceEqual(starters), $"出門裝 {string.Join(",", build.Starters)}");
        Check.True(build.Core.SequenceEqual(core), $"核心 {string.Join(",", build.Core)}");
        Check.Equal(boots, build.Boots, "鞋子");
        Check.True(build.Later.SequenceEqual(later), $"之後 {string.Join(",", build.Later)}");
        Check.Equal(skills, build.SkillOrder);
        Check.Near(winRate, build.WinRate);
        Check.Equal(samples, build.Samples);
    }

    [Test("坦克、法師與高分段的出裝也和網頁一樣；不買鞋時鞋子是空的")]
    public static async Task OtherBuilds()
    {
        using var box = new Box();
        var source = box.Open();
        SameBuild(await source.GetAdviceAsync(54), [1011, 1028], [3084, 2502, 3083], 3111, [3068, 6665, 4633, 2501, 6664, 3075], "W>E>Q", 0.512, 267320);
        SameBuild(await source.GetAdviceAsync(99), [3802], [6655, 3089, 4645], null, [4646, 4628, 3102, 3118, 3135, 3003], "E>Q>W", 0.4833, 436241);
        box.Set("""{"bracket":"high"}""");
        SameBuild(await source.GetAdviceAsync(157), [1018, 1052, 1052], [123430, 3032, 6333], 3008, [3065, 3072, 3031, 2517, 3036, 6665], "E>Q>W", 0.6478, 313943);
    }

    [Test("看舊版本時用那一版的路徑；版本不在清單裡就用最新的")]
    public static async Task ChosenVersion()
    {
        using var box = new Box();
        var source = box.Open();
        box.Set("""{"version":"16.23"}""");
        Check.True(await source.GetAdviceAsync(157) is null);
        Check.True(box.Web.Calls.Any(c => c.Path.StartsWith("resources/16.23-03419d3e6fdf/")));
        box.Set("""{"version":"15.1"}""");
        Check.Equal(157, (await source.GetAdviceAsync(157))!.ChampionId);
    }

    [Test("名稱表：241 個海克斯、173 位英雄，名稱去掉多餘空白")]
    public static async Task Names()
    {
        using var box = new Box();
        var source = box.Open();
        var augments = await source.GetAugmentsAsync();
        Check.Equal(241, augments.Count);
        Check.Equal(new AugmentInfo(3048, "彈跳蜜蜂", "prismatic", "assets/augment/1337-508a6c4b3121.webp"), augments[3048]);
        var champions = await source.GetChampionNamesAsync();
        Check.Equal(173, champions.Count);
        Check.Equal("犽宿", champions[157].Name);
        Check.True(champions.Values.All(x => x.Name == x.Name.Trim()) && augments.Values.All(x => x.Name == x.Name.Trim()));
    }

    [Test("只有 ARAMKit 時的英雄排行：勝率與分級和它的排行榜一樣，名次照勝率排；跟著設定的分段換；S～D 寫成 T0～T4")]
    public static async Task ChampionRanks()
    {
        using var box = new Box();
        var source = box.Open();
        foreach (var (bracket, file) in new[] { ("all", "champion-rankings.json"), ("high", "high-champion-rankings.json") })
        {
            box.Set($$"""{"bracket":"{{bracket}}"}""");
            var ranks = await source.GetChampionRanksAsync();
            using var sample = JsonDocument.Parse(Fixtures.Bytes("aramkit/" + file));
            var rows = sample.RootElement.GetProperty("rows");
            Check.Equal((173, 173), (rows.GetArrayLength(), ranks.Count));
            // 它的名次不完全照勝率，我們的照勝率：名次在前面的，勝率一定不會比較低
            foreach (var (row, at) in rows.EnumerateArray().OrderByDescending(r => r.GetProperty("winRate").GetDouble()).Select((r, i) => (r, i)))
                Check.Equal(new ChampionRank(at + 1, "T" + "SABCD".IndexOf(row.GetProperty("tier").GetString()!), row.GetProperty("winRate").GetDouble(), row.GetProperty("sampleCount").GetInt64()),
                    ranks[row.GetProperty("id").GetInt32()]);
            Check.Equal("T0 T1 T2 T3 T4", string.Join(' ', ranks.Values.Select(r => r.Tier).Distinct().Order()));
        }
        Check.Equal(new ChampionRank(1, "T0", .6051, 1594441), (await source.GetChampionRanksAsync())[157], "高分段的犽宿");
        var before = box.Web.Calls.Count;
        await box.Open().GetChampionRanksAsync();
        await source.GetJsonAsync(Ranking);
        Check.Equal(before, box.Web.Calls.Count, "存過就不再連線，網頁要的也是同一個檔");
    }

    [Test("英雄排行：檔案沒了或格式變了回空的，不丟例外；沒看過的分級留空")]
    public static async Task ChampionRanksBroken()
    {
        foreach (var body in (string?[])[null, "{}", """{"rows":[{"id":157}]}""", """{"rows":"""])
        {
            using var box = new Box();
            box.Web.Special = path => path != Ranking ? null : body is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : FakeWeb.Ok(Encoding.UTF8.GetBytes(body));
            Check.Equal(0, (await box.Open().GetChampionRanksAsync()).Count, body ?? "404");
        }
        using var odd = new Box();
        odd.Web.Bodies[Ranking] = ("""{"rows":[{"id":157,"rank":1,"tier":"S+","winRate":0.6,"sampleCount":9}]}""", "\"x\"");
        Check.Equal(new ChampionRank(1, null, .6, 9), (await odd.Open().GetChampionRanksAsync())[157]);
    }

    [Test("記憶體只留最近 3 位英雄")]
    public static async Task KeepThree()
    {
        using var box = new Box();
        var source = box.Open();
        var first = await source.GetAdviceAsync(157);
        await source.GetAdviceAsync(54);
        await source.GetAdviceAsync(99);
        Check.True(ReferenceEquals(first, await source.GetAdviceAsync(157)), "三位以內應該直接用記憶體的");
        await source.GetAdviceAsync(54);
        await source.GetAdviceAsync(99);
        box.Set("""{"bracket":"high"}""");
        await source.GetAdviceAsync(157);
        box.Set("""{"bracket":"all"}""");
        Check.True(!ReferenceEquals(first, await source.GetAdviceAsync(157)), "第四位進來後最舊的要放掉");
    }

    // ───────────── 台服 ─────────────

    const string TierList = """
        {"tiers":{"order":["OP"]},"patch_prefix":"16.24",
         "champs":{"157":{"name":"犽宿","g":284700,"wr":0.549,"rawWr":0.5493,"top":{"kGold":[{"id":3078,"g":5,"wr":0.6}]},"comp":{"phys":812.4,"magic":95.5,"true":31.2}},"54":{"g":1200,"wr":0.5,"comp":{"phys":300}}},
         "augs":{"3048":{"name":"彈跳蜜蜂","g":545935,"wr":0.5014,"lift":0.0022,"slots":[[1000,0.52,0.01,1],null,[30,0.4,-0.1,0]]},"1001":{"g":10,"wr":1,"lift":null}}}
        """;
    const string AugmentStats = """
        {"54":{"kSilver":[{"id":1206,"g":300,"wr":0.51,"lift":-0.02,"lcb":0.5,"slots":[]}]},
         "157":{"kPrismatic":[{"id":3048,"g":11366,"wr":0.674,"lift":0.1245,"score":0.1217,"slots":[{"g":5748,"wr":0.7068,"rawWr":0.7076,"lift":0.1565,"show":1},{"g":5139,"wr":0.649,"rawWr":0.6482,"lift":0.0986,"show":1},null,{"g":64,"wr":0.6214,"rawWr":0.5556,"lift":0.075,"show":0,"prev":0.719}]}],
          "kGold":[{"id":3078,"g":199,"wr":0.62,"lift":0.07,"pick":0.0818,"slots":[{"g":200,"wr":0.6541,"rawWr":0.6544,"lift":0.1038,"show":1},null,{"g":199,"wr":0.63,"rawWr":0.63,"lift":0.09,"show":1}]}]}}
        """;
    // 這三段是拿上面的小樣本給 tools/devserver/server.mjs 的 taiwan() 跑出來的結果
    const string WantSummary = """{"version":"16.24","champions":{"54":{"games":1200,"winRate":0.5,"lift":null,"slots":null},"157":{"games":284700,"winRate":0.549,"lift":null,"slots":null,"physical":812.4,"magic":95.5}},"augments":{"1001":{"games":10,"winRate":1,"lift":null,"slots":null},"3048":{"games":545935,"winRate":0.5014,"lift":0.0022,"slots":[[1000,0.52,0.01,1],null,[30,0.4,-0.1,0]]}}}""";
    const string WantYasuo = """{"3048":{"games":11366,"winRate":0.674,"lift":0.1245,"slots":[{"g":5748,"wr":0.7068,"rawWr":0.7076,"lift":0.1565,"show":1},{"g":5139,"wr":0.649,"rawWr":0.6482,"lift":0.0986,"show":1},null,{"g":64,"wr":0.6214,"rawWr":0.5556,"lift":0.075,"show":0,"prev":0.719}]},"3078":{"games":199,"winRate":0.62,"lift":0.07,"slots":[{"g":200,"wr":0.6541,"rawWr":0.6544,"lift":0.1038,"show":1},null,{"g":199,"wr":0.63,"rawWr":0.63,"lift":0.09,"show":1}]}}""";
    const string WantMalphite = """{"1206":{"games":300,"winRate":0.51,"lift":-0.02,"slots":[]}}""";
    const string ListUrl = "tw:tier-list.json", StatsUrl = "tw:champions/augment-stats.json";

    internal static void AddTaiwan(FakeWeb web, string list = TierList, string stats = AugmentStats, string etag = "\"a\"")
    {
        web.Bodies[ListUrl] = (list, etag);
        web.Bodies[StatsUrl] = (stats, etag);
    }

    [Test("台服精簡格式和開發伺服器一致，也接受英雄多包一層的寫法")]
    public static async Task TaiwanFormat()
    {
        foreach (var stats in new[] { AugmentStats, $$"""{"built":{"157":1},"champs":{{AugmentStats}}}""" })
        {
            using var box = new Box();
            AddTaiwan(box.Web, stats: stats);
            var source = box.Open();
            SameJson(WantSummary, await source.GetTaiwanAsync("summary"), "總表");
            SameJson(WantYasuo, await source.GetTaiwanAsync("champion/157"), "犽宿");
            SameJson(WantMalphite, await source.GetTaiwanAsync("champion/54"), "墨菲特");
            Check.True(await source.GetTaiwanAsync("champion/1") is null, "沒有資料的英雄");
            Check.Equal(2, box.Web.Calls.Count, "兩個檔各抓一次");
            Check.True(!Directory.Exists(Path.Combine(box.Cache, "tw", "new")), "原檔用完要刪掉");
        }
    }

    [Test("台服四天問一次並帶 ETag；換新資料時不會留下舊英雄")]
    public static async Task TaiwanDaily()
    {
        using var box = new Box();
        AddTaiwan(box.Web);
        await box.Open().GetTaiwanAsync("summary");
        box.MakeOld("tw/etags.txt", 24 * 4 - 1);
        await box.Open().GetTaiwanAsync("champion/157");
        Check.Equal(2, box.Web.Calls.Count, "四天內");

        box.MakeOld("tw/etags.txt", 24 * 4 + 1);
        SameJson(WantYasuo, await box.Open().GetTaiwanAsync("champion/157"), "304 之後");
        Check.Equal(4, box.Web.Calls.Count);
        Check.True(box.Web.Calls.Skip(2).All(c => c.ETag == "\"a\""), "應該帶 ETag");

        box.MakeOld("tw/etags.txt", 24 * 7 + 1);
        AddTaiwan(box.Web, TierList.Replace("16.24", "16.25"), """{"54":{"kSilver":[{"id":1206,"g":1,"wr":0.5}]}}""", "\"b\"");
        var source = box.Open();
        SameJson("""{"1206":{"games":1,"winRate":0.5,"lift":null,"slots":null}}""", await source.GetTaiwanAsync("champion/54"), "新資料");
        Check.True(await source.GetTaiwanAsync("champion/157") is null, "上一版的英雄不該留著");
    }

    [Test("台服格式變了或來源掛掉：安靜用舊的，沒有舊的回 null，當天不再問")]
    public static async Task TaiwanBroken()
    {
        foreach (var (list, stats) in new[] { ("{}", AugmentStats), (TierList, "[]"), (TierList, """{"157":{"kGold":[{"id":1,"games":3}]}}"""), ("<html>", "<html>"), (TierList, AugmentStats[..300]) })
        {
            using var box = new Box();
            AddTaiwan(box.Web, list, stats);
            var source = box.Open();
            Check.True(await source.GetTaiwanAsync("summary") is null && await source.GetTaiwanAsync("champion/157") is null, stats);
            await box.Open().GetTaiwanAsync("summary");
            Check.Equal(2, box.Web.Calls.Count, "當天只問一次");

            box.MakeOld("tw/etags.txt", 25);
            AddTaiwan(box.Web);
            SameJson(WantYasuo, await box.Open().GetTaiwanAsync("champion/157"), "隔天恢復");
            box.MakeOld("tw/etags.txt", 24 * 7 + 1);
            AddTaiwan(box.Web, list, stats, "\"c\"");
            source = box.Open();
            SameJson(WantYasuo, await source.GetTaiwanAsync("champion/157"), "又壞掉時用舊的");
            SameJson(WantSummary, await source.GetTaiwanAsync("summary"), "又壞掉時用舊的總表");
        }
        using var down = new Box();
        AddTaiwan(down.Web);
        down.Web.Offline = true;
        var offline = down.Open();
        var lines = new ConcurrentQueue<string>();
        var before = Log.Echo;
        Log.Echo = lines.Enqueue;
        try { Check.True(await offline.GetTaiwanAsync("summary") is null && await offline.GetTaiwanAsync("summary") is null); }
        finally { Log.Echo = before; }
        Check.True(!lines.IsEmpty && lines.All(l => l.Contains("HttpRequestException") && !l.Contains("沒有網路") && !l.Contains("http")), "紀錄只寫例外的種類，不寫內容");
        Check.Equal(3, down.Web.Calls.Count, "斷線時先不再問");
        down.Web.Offline = false;
        Check.NotNull(await down.Open().GetTaiwanAsync("summary"), "斷線不算問過，恢復後要能拿到");
    }

    [Test("台服提升：版本相同、滿 200 場才給，每一次選各看各的")]
    public static async Task TaiwanGain()
    {
        using var box = new Box();
        AddTaiwan(box.Web);
        var advice = Check.NotNull(await box.Open().GetAdviceAsync(157));
        Check.Equal(0.1245, advice.Augments[3048].TaiwanGain);
        Check.Equal(0.1565, advice.AugmentsByStage[1][3048].TaiwanGain);
        Check.Equal(0.0986, advice.AugmentsByStage[2][3048].TaiwanGain);
        Check.Equal(null, advice.Augments[3078].TaiwanGain, "199 場");
        Check.Equal(0.1038, advice.AugmentsByStage[1][3078].TaiwanGain, "剛好 200 場");
        Check.Equal(null, advice.AugmentsByStage[2][3078].TaiwanGain, "這次選沒有資料");
        Check.Equal(null, advice.AugmentsByStage[3][3078].TaiwanGain, "這次選 199 場");
        Check.Equal(null, advice.AugmentsByStage[4][3078].TaiwanGain, "少一格");
        Check.True(advice.Augments.Values.Count(a => a.TaiwanGain is not null) == 1);

        using var other = new Box();
        AddTaiwan(other.Web, TierList.Replace("16.24", "16.23"));
        Check.True((await other.Open().GetAdviceAsync(157))!.Augments.Values.All(a => a.TaiwanGain is null), "版本不同");
    }

    // ───────────── 對局中 ─────────────

    [Test("暫停時一次請求都不送：有存檔用存檔，沒有回 null")]
    public static async Task Suspended()
    {
        using var box = new Box();
        AddTaiwan(box.Web);
        var empty = box.Open();
        empty.Suspended = true;
        Check.True(await empty.GetJsonAsync(Versions) is null && await empty.GetJsonAsync(Yasuo) is null && await empty.GetAssetAsync("assets/a.webp") is null
            && await empty.GetSplashAsync(157) is null && await empty.GetTaiwanAsync("summary") is null && await empty.GetAdviceAsync(157) is null);
        Check.Equal(0, (await empty.GetAugmentsAsync()).Count + (await empty.GetChampionNamesAsync()).Count + (await empty.GetChampionRanksAsync()).Count);
        Check.Equal(0, box.Web.Calls.Count, "沒有存檔時的請求數");

        empty.Suspended = false;
        Check.NotNull(await empty.GetAdviceAsync(157), "恢復後要能連線");
        Check.Equal(173, (await empty.GetChampionRanksAsync()).Count);
        var before = box.Web.Calls.Count;
        box.MakeOld("ak/data/versions.json.etag", 700);
        box.MakeOld("tw/etags.txt", 700);
        var source = box.Open();
        source.Suspended = true;
        Check.Equal(0.1245, (await source.GetAdviceAsync(157))!.Augments[3048].TaiwanGain, "用存過的檔案");
        Check.Equal((241, 173), ((await source.GetAugmentsAsync()).Count, (await source.GetChampionRanksAsync()).Count));
        Check.NotNull(await source.GetTaiwanAsync("champion/157"));
        Check.Equal(before, box.Web.Calls.Count, "暫停後的請求數");
    }

    [Test("一設暫停，下載中的立刻中斷並回 null")]
    public static async Task SuspendCutsDownload()
    {
        using var box = new Box();
        box.Web.Delay = TimeSpan.FromSeconds(30);
        var source = box.Open();
        var waiting = Task.WhenAll(source.GetJsonAsync(Yasuo), source.GetJsonAsync("data/a.json"), source.GetJsonAsync("data/b.json"), source.GetJsonAsync(Versions));
        await Task.Delay(600);
        var clock = Stopwatch.StartNew();
        source.Suspended = true;
        Check.True((await waiting).All(x => x is null));
        Check.True(clock.ElapsedMilliseconds < 2000, $"花了 {clock.ElapsedMilliseconds} 毫秒");
        Check.Equal(2, box.Web.Calls.Count, "排隊中的不應該再送出");

        box.Web.Delay = TimeSpan.Zero;
        source.Suspended = false;
        Check.NotNull(await source.GetJsonAsync(Yasuo), "中斷不可以被記成找不到");
    }

    // ───────────── 量測 ─────────────

    [Test("量測：英雄建議的時間與記憶體")]
    public static async Task Measure()
    {
        using var box = new Box();
        AddTaiwan(box.Web);
        var warm = box.Open(); // 先把檔案存好，下面量的是不含網路的時間
        foreach (var id in new[] { 157, 54, 99 }) await warm.GetAdviceAsync(id);

        var source = box.Open();
        var clock = Stopwatch.StartNew();
        await source.GetAdviceAsync(157);
        var first = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        const int times = 200;
        for (var i = 0; i < times; i++) await source.GetAdviceAsync(157);
        var again = clock.Elapsed.TotalMilliseconds / times;

        var one = Weight(box, 157);
        var three = Weight(box, 157, 54, 99);
        Console.WriteLine($"    第一次 {first:0.0} 毫秒、之後 {again:0.00} 毫秒；記憶體：1 位英雄 {one / 1024} KB、3 位英雄 {three / 1024} KB（含名稱表）");
        Check.True(first < 1000 && again < 20, "太慢");
        Check.True(three is > 0 and < 3_000_000, "記憶體不對");
    }

    /// <summary>載入後放掉，看少了多少。直接比載入前後會混進系統留著重複使用的緩衝。</summary>
    static long Weight(Box box, params int[] ids)
    {
        var hold = new object?[1];
        Load(box, ids, hold);
        var with = Settled();
        hold[0] = null;
        return with - Settled();

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Load(Box box, int[] ids, object?[] hold)
        {
            var source = new StatsSource(box.Settings, box.Web, polite: false);
            foreach (var id in ids) Check.NotNull(Task.Run(() => source.GetAdviceAsync(id)).GetAwaiter().GetResult());
            hold[0] = source;
        }
        static long Settled()
        {
            for (var i = 0; i < 4; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            return GC.GetTotalMemory(true);
        }
    }
}
