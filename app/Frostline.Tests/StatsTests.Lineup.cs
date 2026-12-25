using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.Stats;

namespace Frostline.Tests;

// 選角時誰該換成誰。規則來自 AramMeta 總表的 draftModel，原檔有 255 項，這裡用小型的假規則：平常每一項都是 0 分，只寫和那一題有關的。
// 真的規則另外用 Python 照原檔算過 1,200 隊，誰該換誰、缺什麼都一樣（2026-12-23），原檔照約定不放進專案。
//
// 大眾臉是編號 901～910 的十位，場次多到隨便抽四位隊友都是他們，每一項數值也都一樣。這樣「平常和隨便四個人一隊」就是和四張大眾臉一隊，期望值用手就算得出來。
// 分數是勝負比的對數：勝率 50% 是 0，51% 是 .040，53% 是 .120
public static partial class StatsTests
{
    static readonly string[] Bands = ["<35% AD", "35-45% AD", "45-55% AD", "55-65% AD", ">=65% AD"], Fronts = ["0 front", "1 front", "2+ front"], Jobs = ["assassin", "fighter", "mage", "marksman", "support", "tank"],
        Points = ["wave_clear", "cc", "engage", "damage", "poke", "sustain", "frontline"];

    /// <summary>一位英雄：七項分數都是 2，物理和魔法各半。有寫的才不一樣。</summary>
    internal sealed record Trait(double Wave = 2, double Control = 2, double Engage = 2, double Damage = 2, double Poke = 2, double Sustain = 2, double Front = 2, string Job = "Fighter", double Physical = 500, double Magic = 500);

    /// <summary>台服總表裡的 draftModel，原檔的寫法。</summary>
    /// <param name="heroes">大眾臉以外的英雄</param>
    /// <param name="terms">不是 0 分的那幾項</param>
    static object Model(Dictionary<int, Trait> heroes, Dictionary<string, double>? terms = null, string kind = "composition_lr", string? missing = null)
    {
        List<string> names = ["ad_share", "ad_ap_balance", "true_share", "front_count", "front_sum", "core_lacks_count", "all_lacks_count", "champion:157",
            .. Points.Select(p => $"sum_{p}_score"), .. Points.Select(p => $"lack_{p}_score"), .. Jobs.Select(j => "role_" + j), .. Jobs.SelectMany(j => Bands.Select(b => $"role_ad:{b}:{j}")),
            .. Fronts.SelectMany(f => Bands.Select(b => $"ad_front:{f}:{b}")), .. Fronts.SelectMany(f => new[] { "ok", "lack" }.Select(p => $"poke_front:{f}:poke {p}")),
            .. new[] { "ok", "lack" }.SelectMany(w => new[] { "ok", "lack" }.Select(e => $"wave_engage:wave {w}:engage {e}"))];
        foreach (var name in terms?.Keys.ToList() ?? []) Check.True(names.Contains(name), $"沒有「{name}」這一項");
        names.Remove(missing ?? "");
        return new
        {
            kind, feature_names = names, coef = names.Select(n => terms?.GetValueOrDefault(n) ?? 0),
            // 五張大眾臉合起來每項都是 10，四張是 8，都夠
            meta = new { lack_thresholds = Points.ToDictionary(p => p + "_score", _ => 5.0) },
            profiles = heroes.Concat(Enumerable.Range(901, 10).Select(id => KeyValuePair.Create(id, new Trait()))).ToDictionary(h => $"{h.Key}", h => new
            {
                scores = new Dictionary<string, double>
                {
                    ["wave_clear_score"] = h.Value.Wave, ["cc_score"] = h.Value.Control, ["engage_score"] = h.Value.Engage, ["damage_score"] = h.Value.Damage,
                    ["poke_score"] = h.Value.Poke, ["sustain_score"] = h.Value.Sustain, ["frontline_score"] = h.Value.Front,
                },
                roles = new[] { "Assassin", "Fighter", "Mage", "Marksman", "Support", "Tank" }.ToDictionary(r => r, r => r == h.Value.Job ? 1.0 : 0),
                physical_dpm = h.Value.Physical, magic_dpm = h.Value.Magic, true_dpm = 0.0,
            }),
        };
    }

    /// <summary>總表原檔：英雄、海克斯各幾筆，加上搭配的規則。</summary>
    static string Listed(object? model, IEnumerable<int> heroes) => JsonSerializer.Serialize(new
    {
        patch_prefix = "16.24",
        champs = heroes.ToDictionary(id => $"{id}", _ => new { g = 1, wr = .5 }).Concat(Enumerable.Range(901, 10).ToDictionary(id => $"{id}", _ => new { g = 1_000_000_000, wr = .5 })).ToDictionary(),
        draftModel = model, augs = new Dictionary<string, object> { ["1"] = new { g = 5, wr = .5 } },
    });

    /// <summary>照程式真的走的路讀進來：原檔縮成總表，再從總表讀。</summary>
    internal static Lineup? LineupOf(Dictionary<int, Trait> heroes, Dictionary<string, double>? terms = null, string kind = "composition_lr", string? missing = null)
    {
        using var all = JsonDocument.Parse(Shrunk(Listed(Model(heroes, terms, kind, missing), heroes.Keys)));
        return Lineup.Read(all.RootElement);
    }

    static byte[] Shrunk(string list)
    {
        string folder = Path.Combine(Paths.Data, "lineup-" + Guid.NewGuid().ToString("N")[..8]), source = Path.Combine(folder, "list.json"), target = Path.Combine(folder, "summary.json");
        Directory.CreateDirectory(folder);
        File.WriteAllText(source, list);
        TaiwanFiles.WriteSummary(source, target);
        return File.ReadAllBytes(target);
    }

    /// <summary>除了有寫的，每位英雄的勝率都是五成。</summary>
    static Func<int, double?> Rates(params (int Id, double? Rate)[] some) => id => some.Any(s => s.Id == id) ? some.First(s => s.Id == id).Rate : .5;

    static string Say(int[]? swaps) => swaps is null ? "說不準" : string.Join(' ', swaps);

    [Test("配隊友：只看勝率時，自己和隊友都是多 1 個百分點才叫他換；差一點點的不換")]
    public static void LineupWorth()
    {
        var lineup = Check.NotNull(LineupOf(new() { [1] = new(), [2] = new() }));
        int[] team = [901, 902, 903, 904, 905];
        string With(double rate, bool mates = true) => Say(lineup.Better(team, 1, [1], Rates((1, rate)), mine: !mates, mates));
        Check.Equal("0 1 0 0 0", With(.5101, mates: false), "自己多 1 個百分點");
        Check.Equal("0 0 0 0 0", With(.5095, mates: false));
        Check.Equal("1 0 0 0 0", With(.5101), "隊友也一樣；大家一樣好就從第一位開始");
        Check.Equal("0 0 0 0 0", With(.5095));
        Check.Equal("0 2 0 0 0", Say(lineup.Better(team, 1, [1, 2], Rates((1, .53), (2, .54)), mates: false)), "有得挑就拿最好的");
        Check.Equal("0 0 0 0 0", Say(lineup.Better(team, 1, [1, 2], Rates((1, .9)), mine: false, mates: false)), "兩個都沒開");
    }

    [Test("配隊友：隊伍缺什麼就補什麼，自己換成勝率低一點的也值得；隊友不換成勝率比手上低的；已經有了就不加分")]
    public static void LineupFills()
    {
        // 前排合計不到 5 要扣 .2，大約 5 個百分點
        var heroes = new Dictionary<int, Trait> { [1] = new(Front: 6, Job: "Tank"), [2] = new(Front: 0, Job: "Mage"), [11] = new(Front: 0), [12] = new(Front: 0), [13] = new(Front: 0), [14] = new(Front: 0) };
        var lineup = Check.NotNull(LineupOf(heroes, new() { ["lack_frontline_score"] = -.2 }));
        Check.Equal("1 0 0 0 0", Say(lineup.Better([2, 11, 12, 13, 14], 0, [1], Rates((1, .48), (2, .51)))), "隊友都沒有前排，換坦克");
        Check.Equal("0 0 0 0 0", Say(lineup.Better([2, 901, 902, 903, 904], 0, [1], Rates((1, .48), (2, .51)))), "隊友已經有前排，就看勝率");
        Check.Equal("1 0 0 0 0", Say(lineup.Better([0, 11, 12, 13, 14], 0, [2, 1], Rates((1, .48), (2, .51)), mates: false)), "還在選卡片");
        Check.Equal("2 0 0 0 0", Say(lineup.Better([0, 901, 902, 903, 904], 0, [2, 1], Rates((1, .48), (2, .51)), mates: false)));
        Check.Equal("0 1 0 0 0", Say(lineup.Better([2, 11, 12, 13, 14], 0, [1], Rates((1, .5), (2, .51)), mine: false)), "只看隊友時，換誰幫助都一樣就從第一位隊友開始");
        Check.Equal("0 0 1 0 0", Say(lineup.Better([2, 11, 12, 13, 14], 0, [1], Rates((1, .49), (2, .51), (12, .48)), mine: false)), "隊伍再缺，也只叫手上勝率沒有比較高的那位換");
        Check.Equal("0 0 0 0 0", Say(lineup.Better([2, 11, 12, 13, 14], 0, [1], Rates((1, .49), (2, .51)), mine: false)));
    }

    [Test("配隊友：在這套規則裡天生分數就高的英雄，和誰一隊都一樣高，那已經算在他的勝率裡，不會多算一次")]
    public static void LineupNotTwice()
    {
        var lineup = Check.NotNull(LineupOf(new() { [1] = new(Poke: 9), [2] = new() }, new() { ["sum_poke_score"] = .1, ["front_count"] = .3, ["role_ad:45-55% AD:fighter"] = .2 }));
        Check.Equal("0 0 0 0 0", Say(lineup.Better([2, 901, 902, 903, 904], 0, [1], Rates())), "消耗多 7 分、規則裡多 .7，還是不必換");
        Check.Equal("1 0 0 0 0", Say(lineup.Better([2, 901, 902, 903, 904], 0, [1], Rates((1, .511)))), "照樣看勝率");
    }

    [Test("配隊友：缺了主要的那四項另外扣分；前排要滿 2 分才算一位；角色和傷害偏哪一種一起看")]
    public static void LineupTerms()
    {
        // 每一題都是：1 號比 2 號差 3 個百分點（−.12），那一項要多 .2 才換得過去
        void Case(bool swaps, string term, double points, Trait one, Trait two, Trait mate, string why)
        {
            var heroes = new Dictionary<int, Trait> { [1] = one, [2] = two, [11] = mate, [12] = mate, [13] = mate, [14] = mate };
            string With(double value) => Say(Check.NotNull(LineupOf(heroes, new() { [term] = value })).Better([2, 11, 12, 13, 14], 0, [1], Rates((1, .47))));
            Check.Equal((swaps ? "1 0 0 0 0" : "0 0 0 0 0", "0 0 0 0 0"), (With(points), With(0)), why);
        }
        Trait weak = new(.5, .5, .5, .5, .5, .5, .5), bruiser = new(Front: 1, Physical: 1000, Magic: 0);
        Case(true, "core_lacks_count", -.2, weak with { Wave = 9 }, weak, weak, "清線、控場、開戰、輸出是主要的");
        Case(false, "core_lacks_count", -.2, weak with { Sustain = 9 }, weak, weak, "續航不是主要的");
        Case(true, "all_lacks_count", -.2, weak with { Sustain = 9 }, weak, weak, "續航算在全部裡");
        Case(true, "poke_front:1 front:poke ok", .2, new(Front: 2), new(Front: 0), new(Front: 0), "剛好 2 分就算一位前排");
        Case(false, "poke_front:1 front:poke ok", .2, new(Front: 1.9), new(Front: 0), new(Front: 0), "不到 2 分不算");
        Case(true, "poke_front:1 front:poke lack", .2, weak with { Front = 3 }, weak, weak, "有一位前排、缺消耗");
        Case(true, "wave_engage:wave ok:engage lack", .2, weak with { Wave = 9 }, weak, weak, "有清線、缺開戰");
        Case(true, "ad_ap_balance", .5, new(Physical: 0, Magic: 1000), new(Physical: 1000, Magic: 0), bruiser, "全是物理時加一位魔法");
        Case(true, "role_ad:>=65% AD:tank", .2, new(Job: "Tank"), new(), bruiser, "物理偏多時加一位坦克");
        Case(false, "role_ad:55-65% AD:tank", .2, new(Job: "Tank"), new(), bruiser, "別的比例那一格不算");
        Case(true, "ad_front:1 front:>=65% AD", .2, new(Front: 3), new(Front: 0), bruiser, "物理偏多時補一位前排");
        Case(false, "ad_front:2+ front:>=65% AD", .2, new(Front: 3), new(Front: 0), bruiser, "只有一位不算兩位");
    }

    [Test("配隊友：先讓自己換，再一次挑幫助最大的隊友；一個人最多換一次，兩個人不會搶同一位")]
    public static void LineupTurns()
    {
        var lineup = Check.NotNull(LineupOf(new() { [1] = new(), [2] = new(), [3] = new(), [11] = new(), [12] = new() }));
        var rate = Rates((1, .60), (2, .56), (3, .54), (11, .40), (12, .45));
        int[] team = [11, 901, 12, 902, 903];
        Check.Equal("2 1 3 0 0", Say(lineup.Better(team, 1, [3, 1, 2], rate)), "自己拿最好的 1 號，最弱的 11 號拿 2 號，12 號拿 3 號");
        Check.Equal("1 0 2 3 0", Say(lineup.Better(team, 1, [3, 1, 2], rate, mine: false)), "只標隊友：最弱的拿最好的，剩下的給下一位");
        Check.Equal("0 1 0 0 0", Say(lineup.Better(team, 1, [3, 1, 2], rate, mates: false)), "只標自己");
        Check.Equal("2 1 0 0 0", Say(lineup.Better(team, 1, [1, 2, 2, 11, 903], rate)), "重複的只算一位，已經在別人手上的不能拿");
    }

    [Test("配隊友：自己還沒選卡片時挑最好的那張，隊友先不看；不是五個人、不認得的英雄、沒有勝率的，都說不準")]
    public static void LineupUnknown()
    {
        var lineup = Check.NotNull(LineupOf(new() { [1] = new(), [2] = new() }));
        Check.Equal("0 0 2 0 0", Say(lineup.Better([901, 902, 0, 903, 904], 2, [1, 2], Rates((1, .4), (2, .41)))), "兩張都不好也要挑一張");
        Check.Equal("0 0 0 0 0", Say(lineup.Better([901, 902, 0, 903, 904], 2, [], Rates())), "還沒發卡片");
        Check.Equal("0 0 0 0 0", Say(lineup.Better([901, 902, 0, 903, 904], 2, [1, 2], Rates((1, .4), (2, .41)), mine: false)));
        Check.Equal("說不準", Say(lineup.Better([901, 902, 903, 904], 0, [1], Rates())), "四個人");
        Check.Equal("說不準", Say(lineup.Better([901, 902, 0, 903, 904], 0, [1], Rates())), "隊友還沒選");
        Check.Equal("說不準", Say(lineup.Better([901, 902, 777, 903, 904], 0, [1], Rates())), "規則裡沒有這位隊友");
        Check.Equal("說不準", Say(lineup.Better([901, 902, 903, 904, 905], 0, [1], Rates((904, null)))), "隊友沒有勝率");
        Check.Equal("2 0 0 0 0", Say(lineup.Better([901, 902, 903, 904, 905], 0, [777, 1, 2], Rates((1, null), (2, .52), (777, .9)))), "不認得的、沒有勝率的不拿來推薦");
        Check.Equal("", string.Join(',', lineup.Lacks([901, 902, 777, 904])) + string.Join(',', lineup.Lacks([901, 902, 903])));
    }

    [Test("配隊友：四位隊友缺什麼，先說傷害種類，再照固定的順序；剛好六成五就算偏")]
    public static void LineupLacks()
    {
        var some = new Dictionary<int, Trait>
        {
            [1] = new(Physical: 650, Magic: 350), [2] = new(Physical: 640, Magic: 360), [3] = new(Physical: 350, Magic: 650),
            [4] = new(Wave: 0, Control: 0, Engage: 0, Damage: 0, Poke: 0, Sustain: 0, Front: 0), [5] = new(Poke: 1.25, Front: 1.24), [6] = new(Physical: 0, Magic: 0),
        };
        foreach (var id in some.Keys.ToList()) for (var n = 1; n < 4; n++) some[id + 10 * n] = some[id];
        var lineup = Check.NotNull(LineupOf(some));
        string Of(int id) => string.Join(',', lineup.Lacks([id, id + 10, id + 20, id + 30]));
        Check.Equal(("magic", "", "physical"), (Of(1), Of(2), Of(3)), "傷害種類");
        Check.Equal("frontline,wave_clear,engage,cc,damage,poke,sustain", Of(4), "全部都缺");
        Check.Equal("frontline", Of(5), "剛好到門檻就不算缺");
        Check.Equal("physical", Of(6), "都沒有傷害也不當掉");
        Check.Equal("", string.Join(',', lineup.Lacks([901, 902, 903, 904])));
    }

    [Test("配隊友：抽樣每次都一樣，重開程式、先問誰後問誰，結果都不變")]
    public static void LineupSteady()
    {
        var random = new Random(7);
        double Some() => random.NextDouble() * 4;
        var heroes = Enumerable.Range(1, 60).ToDictionary(i => i, _ => new Trait(Some(), Some(), Some(), Some(), Some(), Some(), Some(), new[] { "Assassin", "Mage", "Tank" }[random.Next(3)], Some() * 300, Some() * 300));
        var terms = new Dictionary<string, double> { ["lack_frontline_score"] = -.2, ["ad_ap_balance"] = .4, ["core_lacks_count"] = -.05, ["sum_cc_score"] = .02, ["role_ad:<35% AD:mage"] = -.1 };
        Lineup Fresh()
        {
            // 這一題大家的場次都差不多，才會抽到各種隊友
            using var all = JsonDocument.Parse(Shrunk(Listed(Model(heroes, terms), heroes.Keys).Replace("1000000000", "1")));
            return Check.NotNull(Lineup.Read(all.RootElement));
        }
        var (one, two) = (Fresh(), Fresh());
        two.Better([50, 51, 52, 53, 54], 0, [.. Enumerable.Range(1, 30)], Rates());
        var swaps = 0;
        for (var n = 0; n < 200; n++)
        {
            int[] some = [.. Enumerable.Range(1, 60).OrderBy(_ => random.Next()).Take(13)];
            var rates = some.ToDictionary(id => id, _ => (double?)(.45 + random.NextDouble() / 10));
            string Ask(Lineup lineup) => Say(lineup.Better(some[..5], n % 5, some[5..], id => rates[id]));
            Check.Equal(Ask(one), Ask(two), $"第 {n} 隊");
            swaps += Ask(one).Split(' ').Count(x => x != "0");
        }
        Check.True(swaps > 200, $"每隊至少該有一個人要換，總共只有 {swaps}");
    }

    [Test("配隊友的規則：總表多存一段，只留用得到的；算法換了、少了一項就沒有這一段或讀不了，總表的其他部分照樣能用")]
    public static void LineupStored()
    {
        var heroes = new Dictionary<int, Trait> { [1] = new(Wave: 3, Physical: 700, Magic: 100), [2] = new() };
        JsonElement Stored(string list) => JsonDocument.Parse(Shrunk(list)).RootElement;
        var good = Stored(Listed(Model(heroes, new() { ["ad_share"] = .25, ["champion:157"] = 9 }), heroes.Keys));
        var rules = good.GetProperty("lineup");
        Check.Equal((82, .25, false), (rules.GetProperty("terms").EnumerateObject().Count(), rules.GetProperty("terms").GetProperty("ad_share").GetDouble(), rules.GetProperty("terms").TryGetProperty("champion:157", out _)), "英雄自己的強弱不留");
        Check.Equal("[3,2,2,2,2,2,2,0,1,0,0,0,0,700,100,0]", rules.GetProperty("champions").GetProperty("1").GetRawText());
        Check.Equal(string.Join(',', Points), string.Join(',', rules.GetProperty("least").EnumerateObject().Select(p => p.Name)));
        Check.True(Lineup.Read(good) is not null);

        var plain = Stored(Listed(null, heroes.Keys));
        Check.True(!plain.TryGetProperty("lineup", out _) && Lineup.Read(plain) is null, "原檔沒有規則");
        var other = Stored(Listed(Model(heroes, kind: "neural"), heroes.Keys));
        Check.True(!other.TryGetProperty("lineup", out _) && other.GetProperty("champions").EnumerateObject().Count() == 12 && other.GetProperty("augments").EnumerateObject().Count() == 1, "算法換了");
        Check.True(LineupOf(heroes, missing: "role_ad:<35% AD:mage") is null, "少一項");

        // 一位英雄少一項數值，就只少他一位；少到抽不出隊友就算沒有
        string Broken(params string[] ids) => Changed(Listed(Model(heroes), heroes.Keys), n => { foreach (var id in ids) n["draftModel"]!["profiles"]![id]!["scores"]!.AsObject().Remove("cc_score"); });
        var rest = Stored(Broken("1")).GetProperty("lineup").GetProperty("champions");
        Check.True(!rest.TryGetProperty("1", out _) && rest.EnumerateObject().Count() == 11, "只少一位");
        Check.True(Lineup.Read(Stored(Broken("1", "2"))) is not null && Lineup.Read(Stored(Broken("1", "2", "901"))) is null, "剩十位還抽得出來，九位不行");
    }

    [Test("台服總表換了格式：重開後總表不帶 ETag 重拿一次、大檔照樣帶；之後不再重問。離線、對局中先用舊的")]
    public static async Task TaiwanNewFormat()
    {
        using var box = new Box();
        AddTaiwan(box.Web, stats: AugmentStats);
        await box.Open().GetTaiwanAsync("summary");
        var stamp = Path.Combine(box.Cache, "tw", "etags.txt");
        var notes = File.ReadAllLines(stamp);
        Check.True(notes.Length == 3 && notes[2].EndsWith(" " + TaiwanFiles.Format), "第三行最後是格式");
        void Older() => File.WriteAllLines(stamp, [notes[0], notes[1], notes[2][..notes[2].LastIndexOf(' ')]]);
        (int, int) Asked() => (box.Web.Count(ListUrl), box.Web.Count(StatsUrl));

        Older();
        box.Web.Offline = true;
        Check.NotNull(await box.Open().GetTaiwanAsync("summary"), "沒有網路時用舊的");
        box.Web.Offline = false;
        Older();
        var paused = box.Open();
        paused.Suspended = true;
        var before = Asked();
        Check.NotNull(await paused.GetTaiwanAsync("summary"));
        Check.Equal(before, Asked(), "對局中不連線");

        await box.Open().GetTaiwanAsync("summary");
        Check.Equal((before.Item1 + 1, before.Item2 + 1), Asked(), "剛問過也要重拿一次");
        Check.Equal(("", notes[1]), (box.Web.Calls.Last(c => c.Path == ListUrl).ETag, box.Web.Calls.Last(c => c.Path == StatsUrl).ETag), "總表要整份，大檔沒變就不用");
        SameJson(WantYasuo, await box.Open().GetTaiwanAsync("champion/157"), "大檔的內容還在");
        await box.Open().GetTaiwanAsync("summary");
        Check.Equal((before.Item1 + 1, before.Item2 + 1), Asked(), "換過就不再問");
    }

    [Test("台服總表換了格式，重拿的那一次對方剛好出錯：先用舊的，隔天再試，不等四天；三次都不行才改成四天一次")]
    public static async Task TaiwanNewFormatFails()
    {
        using var box = new Box();
        AddTaiwan(box.Web);
        await box.Open().GetTaiwanAsync("summary");
        var stamp = Path.Combine(box.Cache, "tw", "etags.txt");
        var notes = File.ReadAllLines(stamp);
        File.WriteAllLines(stamp, [notes[0], notes[1], notes[2][..notes[2].LastIndexOf(' ')]]);
        async Task Asked(double hours, int times, string why)
        {
            if (hours > 0) box.MakeOld("tw/etags.txt", hours);
            SameJson(WantSummary, await box.Open().GetTaiwanAsync("summary"), why);
            Check.Equal(times, box.Web.Count(ListUrl), why);
        }

        box.Web.Special = path => path == ListUrl ? new(System.Net.HttpStatusCode.Forbidden) : null;
        await Asked(0, 2, "重拿，對方不給");
        await Asked(23, 2, "同一天不再問");
        await Asked(25, 3, "隔天再試");
        await Asked(25, 4, "再隔天");
        await Asked(25, 4, "三次都不行，改成四天一次");
        box.Web.Special = _ => null;
        await Asked(24 * 4 + 1, 5, "拿到了");
        Check.Equal("", box.Web.Calls.Last(c => c.Path == ListUrl).ETag, "還沒拿到之前都是要整份");
        await Asked(24 * 4 - 1, 5, "拿到了就四天一次");
        await Asked(24 * 4 + 1, 6, "滿四天");
        Check.True(box.Web.Calls.Last(c => c.Path == ListUrl).ETag != "", "之後都帶著標籤問");
    }

    [Test("台服總表的傷害種類和搭配規則：只讀存好的，不連線；沒有檔、檔案壞了、舊格式都不丟例外")]
    public static async Task TaiwanSaved()
    {
        using var box = new Box();
        box.Web.Offline = true;
        Check.True((await box.Open().GetDamageAsync()).Count == 0 && await box.Open().GetLineupAsync() is null, "什麼都還沒抓");
        Check.Equal(0, box.Web.Calls.Count, "不連線");

        box.Web.Offline = false;
        AddTaiwan(box.Web, Changed(Listed(Model(new() { [1] = new() }), [1]), n => n["champs"]!["1"]!["comp"] = JsonNode.Parse("""{"phys":612.5,"magic":88,"true":20}""")));
        await box.Open().GetTaiwanAsync("summary");
        var calls = box.Web.Calls.Count;
        var damage = await box.Open().GetDamageAsync();
        Check.Equal("1 612.5 88", string.Join(' ', damage.Select(d => $"{d.Key} {d.Value.Physical} {d.Value.Magic}")), "沒寫傷害的英雄不列");
        Check.Equal("0 0 0 0 0", Say(Check.NotNull(await box.Open().GetLineupAsync()).Better([901, 902, 903, 904, 905], 0, [1], Rates())));
        Check.Equal(calls, box.Web.Calls.Count, "都是讀存好的");

        var file = Path.Combine(box.Cache, "tw", "summary.json");
        foreach (var bad in new[] { "{", "[]", "{}", """{"champions":5,"lineup":7}""", """{"champions":{"1":{"physical":"x","magic":1}},"lineup":{"terms":{}}}""" })
        {
            File.WriteAllText(file, bad);
            Check.True((await box.Open().GetDamageAsync()).Count == 0 && await box.Open().GetLineupAsync() is null, bad);
        }
    }
}
