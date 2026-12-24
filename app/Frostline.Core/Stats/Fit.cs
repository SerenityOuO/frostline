using System.Text.Json;
using Frostline.Client;

namespace Frostline.Stats;

/// <summary>現在該出的那一套。</summary>
/// <param name="Key">來源的流派代號，和 BuildAdvice 的一樣</param>
/// <param name="Core">該先買的三件，不含鞋子，已經買的也在裡面。平常就是核心；任務海克斯的材料、一定要買的那件會排到前面</param>
/// <param name="Icons">Core 的圖示路徑，順序一樣</param>
/// <param name="Items">最後的六格，照買的順序：Core、鞋子、後續成裝。自己買了別的，排在最後</param>
/// <param name="Bought">Items 裡已經買了的</param>
/// <param name="Next">下一件該買的；買齊了是 null</param>
/// <param name="Rate">手上有這些海克斯、把這一套買齊的勝率。手上是空的就是平常的勝率</param>
public sealed record Outfit(string Key, IReadOnlyList<int> Core, IReadOnlyList<string> Icons, IReadOnlyList<int> Items, IReadOnlyList<int> Bought, int? Next, double? Rate = null)
{
    /// <summary>Items 裡因為對面偏一種傷害才換上、而且擋得住的，還沒買的才列</summary>
    public IReadOnlyList<int> Guards { get; init; } = [];
    /// <summary>Guards 的圖示路徑，順序一樣</summary>
    public IReadOnlyList<string> GuardIcons { get; init; } = [];
    /// <summary>從哪一套排出來的。Core 會插進別的裝備，沒辦法拿來認</summary>
    internal string? From { get; init; }
    /// <summary>沒什麼人走的流派：平常不常見、拿了手上那幾張的人也不常走，又不是現在推的。選牌時不拿它來說這張是哪一派的</summary>
    internal bool Rare { get; init; }
}

/// <summary>商店裡的一件裝備。</summary>
/// <param name="Final">成品。半成品、藥水不是</param>
/// <param name="Before">進化前的編號，例如熾天使的擁抱是大天使之杖；不是進化來的是 0</param>
/// <param name="Sold">商店買得到。任務獎勵、進化來的不是</param>
/// <param name="Guard">物理防禦減掉魔法防禦：正的擋物理，負的擋魔法，兩種一樣多或都沒有是 0</param>
public readonly record struct ItemInfo(string IconPath, bool Boots, bool Final, int Before, bool Sold, int Guard = 0)
{
    static readonly string[] Marks = ["/scalead-", "/scaleap-", "/scalearmor-", "/scalemr-"];

    /// <summary>說明裡物攻、魔攻、物防、魔防的小圖示。對局頁標對面的傷害、換上的裝備擋哪一種，都是拿它們來畫</summary>
    internal IReadOnlyList<string> Signs { get; init; } = [];
    /// <summary>像哪幾派的裝備，認自己走哪一派用。</summary>
    internal Lean Lean { get; init; }

    // 除了圖示，少一欄都不影響別的功能，所以不強求
    internal static ItemInfo Read(JsonElement row)
    {
        var stats = Stats(row);
        int Much(string mark) => int.TryParse(stats.FirstOrDefault(s => s.Icon.Contains(mark)).Text, out var value) ? value : 0;
        return new(row.GetProperty("icon").GetString()!,
            row.List("categories").Any(c => c.ValueEquals("Boots")), row.Flag("isFinal"), row.Int("transformFrom"), row.Text("acquisition") == "shop",
            Much("/scalearmor-") - Much("/scalemr-"))
        {
            Signs = [.. stats.Select(s => s.Icon).Where(icon => Marks.Any(icon.Contains))],
            Lean = CoreStyle.Of(stats, row.List("categories").Any(c => c.ValueEquals("OnHit"))),
        };
    }

    /// <summary>說明裡列出來的數值，一行一個，前面是那種數值的圖示。</summary>
    static List<(string Icon, string Text)> Stats(JsonElement row) => [.. row.At("tooltip").List("blocks").Select(b => b.List("spans").Take(2).ToList())
        .Where(s => s.Count == 2 && s[0].Text("asset") is not null && s[1].Text("semantic") == "stat")
        .Select(s => (s[0].Text("asset")!, s[1].Text("text") ?? ""))];
}

/// <summary>
/// 手上的海克斯、身上的裝備，讓每張海克斯和每套出裝比平常多贏或少贏多少。
/// 勝率只看同一位英雄自己的對局：對面出什麼時該買什麼，沒有任何一站有統計。
/// 對面偏物理或偏魔法時，核心之後的防禦裝和鞋子，差不多好的會先挑擋得住的。這是照防禦值推的規則，不是統計，所以不換核心三件，也不改任何一個勝率。
/// </summary>
public sealed class Fit
{
    // 都拿十三位英雄的真實資料驗過。會影響準不準的，是比過好幾種才挑的
    const double Half = 300;                         // 場數剛好這麼多時只信一半：一張配一件、兩張一起拿
    const double SetHalf = 8000, SetGuess = 400;     // 一整套的真實成績要很多場，才比從三件裝備推的準
    const double Crowded = .75;                      // 效果不會一直加上去：三件是相加再除以 2.5
    const double LaterHalf = 1500, LaterShare = .6;  // 核心之後才買的，海克斯的影響比較小
    const double Common = .05, CommonLater = .03;    // 至少這麼多比例的人這樣出，才算常見
    const double Better = .01;                       // 差不到 1 個百分點就不換
    const double Stretch = .025;                     // 拿了多贏的差到 2.5 個百分點，就算走這一派勝率不比較低，也是別派的牌
    const double Wasted = .08;                       // 身上買了、這一套卻用不到的，一件扣 8 個百分點
    const double MustShare = .5, MustMore = .3;      // 一定要買的那件：拿了的人至少一半都買，而且比平常多 30 個百分點
    const double Leaning = 1 / 6.0, Main = .05;      // 一張海克斯列哪幾派：至少有最偏向的那一派的六分之一；找最偏向的那一派時，合計不到 5% 的小眾流派不算
    const double Lopsided = .15;                     // 對面的傷害有六成五以上是同一種，才算偏
    const double PerPoint = .01 / 50;                // 剛好六成五時，擋對的 50 點防禦算多 1 個百分點、擋錯的算少 1 個；越偏算越多
    const double Minor = .015;                       // 商店只寫得出一派的英雄，平常至少這麼多比例的人走的，也算常見的流派
    const int Enough = 1000, Few = 100, Slots = 6;

    /// <summary>
    /// 遊戲規定同一類只能買一件的，來源沒有寫。照 LoL Wiki 的 Item group（2026-12-09 版），進化後的會換回進化前的編號，不用列。
    /// 那張表還有法力流（3003、3004、3119），這裡故意不放：第一件進化後就能再買一件，真的有幾十萬場同時出大天使之杖和魔劍正宗。
    /// </summary>
    static readonly int[][] Kinds =
    [
        [2510, 3078, 3100, 3508, 6662],   // 閃耀劍合成的：暮夜與黎明、三相之力、巫妖之禍、奪魄之鐮、寒冰霸拳
        [2525, 3003, 3053, 3156, 6673],   // 快死時給護盾：原質馭帶、大天使之杖、史特拉克手套、魔提斯深淵、不朽盾弓
        [3074, 3748, 6631, 6698, 226668], // 九頭蛇：狂怒、泰坦、步履破壞者、瀆神、究極
        [3068, 6664, 223069],             // 獻祭：日炎聖盾、虛偽光彩、虛空獻祭
        [3102, 3814],                     // 擋一次技能：女妖面紗、夜色緣界
        [3033, 3036, 3071, 3302, 6694],   // 破甲：致死宣告、多明尼克的問候、黑色切割者、臨界點、席利妲咒怨
        [3135, 3137, 3302, 8010],         // 破魔防：虛空之杖、死墓之花、臨界點、血書詛咒
    ];

    /// <summary>身上湊齊材料就全部收走、換成獎勵的海克斯：烏莉特的法帽、伊卡西亞殞落、究極九頭蛇。</summary>
    sealed record Quest(int Augment, int Prize, int[] Needs);
    static readonly Quest[] Quests = [new(1156, 228002, [3089, 3157]), new(1361, 223069, [3068, 6664]), new(2141, 226668, [3074, 3748, 6698])];

    /// <param name="Name">三件的編號由小到大，一套一個</param>
    /// <param name="Rate">平常的勝率</param>
    /// <param name="Listed">這一派平常就是這一套時，平常寫的勝率，和商店名稱上的一樣；不是就是 null。只拿來顯示：它多半是排除聯動那份算的，和各張海克斯底下的比不準</param>
    /// <param name="Gains">手上有每一張海克斯時，這一套各多贏多少。不含那張自己的強弱</param>
    /// <param name="Games">全部的人裡，這樣出的有多少場</param>
    /// <param name="Common">平常就常有人這樣出</param>
    /// <param name="Fans">拿了哪些海克斯的人常這樣出</param>
    /// <param name="Crowds">拿了哪些海克斯的人這樣出的也夠多，各有多少場</param>
    /// <param name="Seen">拿了每一張海克斯的人，大約有多少場照這三件出：三件各自的場數，取中間那個</param>
    /// <param name="Boots">第一雙是平常穿的，不買鞋是 -1。後面是擋得住一種傷害、也夠多人穿的，比平常那雙多贏多少</param>
    sealed record Set(string Name, string Key, List<int> Core, double Rate, double? Listed, float[] Gains, long Games, bool Common, HashSet<int> Fans, List<(int Augment, long Games)> Crowds, long[] Seen, List<(int Item, double Ahead)> Boots, List<(int Item, double Rate)> Later)
    {
        /// <summary>全部海克斯的 Seen 加起來</summary>
        public long Met { get; } = Seen.Sum();
    }

    // 裡面一律用位置，不用編號
    readonly Dictionary<int, int> _augments, _items;
    readonly int[] _ids;
    readonly string[] _icons, _signs;   // _signs 是標對面傷害用的小圖示，不是裝備
    readonly bool[] _boots, _sold;      // 商店賣的成裝，不含鞋子。任務獎勵不是
    readonly int[] _guard;              // 正的擋物理，負的擋魔法
    readonly bool[] _plenty;            // 這位英雄買過的滿 1 萬場
    readonly double[] _own;             // 每張海克斯自己比平均多贏多少
    readonly HashSet<int> _parts;       // 半成品和藥水，這裡是編號
    readonly HashSet<int> _whole;       // 商店賣的成裝，不含鞋子，統計裡沒有的也算。這裡也是編號
    readonly float[,] _match;           // [海克斯, 裝備] 放在一起，比各自的提升加起來多贏多少
    readonly float[,] _likely, _proven; // [海克斯, 海克斯] 從兩張各自會出的裝備推的；真的常一起拿的，再多出多少
    readonly bool[,] _alike, _apart;    // 同類，只能買一件；從來沒有人一起買，多半是不搭
    readonly List<Quest> _quests;       // 材料照這位英雄平常比較多人買的排
    readonly (int Item, bool Early)?[] _must; // [海克斯] 拿了就一定要買的那件。Early 是多半的人前三件就買了
    readonly List<Set> _sets = [];
    readonly Set? _usual;
    readonly HashSet<string> _common;   // 常見的流派

    /// <param name="details">champion-details/{id}</param>
    /// <param name="single">champion-details/{id}-single-augments；拿不到是 null，就只剩兩張一起拿的真實成績</param>
    internal static Fit Read(JsonElement details, byte[]? single, IReadOnlyDictionary<int, ItemInfo> shop) =>
        new(details, single is null ? null : JsonSerializer.Deserialize<Source>(single, Json.Options), shop);

    Fit(JsonElement details, Source? single, IReadOnlyDictionary<int, ItemInfo> shop)
    {
        // 寫進商店的那幾套，一個流派一套。平常該出的就是第一套
        var store = AdviceBuilder.ReadBuilds(details, shop, new Dictionary<string, string>());
        var average = details.GetProperty("champion").GetProperty("stats").GetProperty("winRate").GetDouble();
        var augments = details.GetProperty("augments").GetProperty("all").Deserialize<List<Row>>(Json.Options)!;
        var listed = details.GetProperty("items").GetProperty("unfiltered").GetProperty("all").Deserialize<List<Row>>(Json.Options)!;
        // 任務的材料和獎勵，這位英雄沒有人買過也要認得，才推得出來、也才知道佔了一格
        List<Row> items = [.. listed, .. Quests.SelectMany(q => q.Needs.Append(q.Prize)).Except(listed.Select(r => r.Id)).Where(shop.ContainsKey).Select(id => new Row(id, 0, 0, average))];
        _augments = augments.Select((r, i) => (r.Id, i)).ToDictionary();
        _items = items.Select((r, i) => (r.Id, i)).ToDictionary();
        _ids = [.. items.Select(r => r.Id)];
        _icons = [.. items.Select(r => shop.GetValueOrDefault(r.Id).IconPath ?? "")];
        _signs = [.. shop.Values.SelectMany(item => item.Signs).Distinct()];
        _boots = [.. items.Select(r => shop.GetValueOrDefault(r.Id).Boots)];
        _sold = [.. items.Select(r => shop.GetValueOrDefault(r.Id) is { Sold: true, Boots: false })];
        _guard = [.. items.Select(r => shop.GetValueOrDefault(r.Id).Guard)];
        _plenty = [.. items.Select(r => r.SampleCount >= AdviceBuilder.Plenty)];
        _own = [.. augments.Select(r => r.WinRate - average)];
        _parts = [.. shop.Where(x => !x.Value.Final).Select(x => x.Key)];
        _whole = [.. shop.Where(x => x.Value is { Final: true, Sold: true, Boots: false }).Select(x => x.Key)];
        // 統計只列進化前的，對局裡看到的是進化後的
        foreach (var (id, item) in shop) if (_items.TryGetValue(item.Before, out var i)) _items.TryAdd(id, i);
        // 同一件在大亂鬥可能是另一個六位數編號，後四碼相同
        foreach (var (id, i) in _items.ToList()) _items.TryAdd(id % 10000, i);

        _alike = new bool[items.Count, items.Count];
        foreach (var kind in Kinds)
            foreach (var i in kind.Select(Find).Where(i => i >= 0))
                foreach (var j in kind.Select(Find).Where(j => j >= 0 && j != i)) _alike[i, j] = true;
        _quests = [.. Quests.Where(q => _augments.ContainsKey(q.Augment) && q.Needs.Append(q.Prize).All(id => Find(id) >= 0))
            .Select(q => new Quest(_augments[q.Augment], Find(q.Prize), [.. q.Needs.Select(Find).OrderByDescending(i => items[i].PickRate)]))];

        // 放在一起的勝率，比各自的提升加起來還多多少
        double Beyond(double together, double one, double two) => together - one - two + average;

        _match = new float[augments.Count, items.Count];
        var more = new float[augments.Count, items.Count]; // 拿了這張的人，買這件的比例多了多少
        var games = new long[augments.Count, items.Count]; // 有多少場買了這件
        foreach (var crowd in single?.Items ?? [])
        {
            if (!_augments.TryGetValue(crowd.AugmentId, out var a)) continue;
            foreach (var row in crowd.All)
            {
                if (!_items.TryGetValue(row.Id, out var i)) continue;
                _match[a, i] = (float)(Beyond(row.WinRate, augments[a].WinRate, items[i].WinRate) * Trust(row.SampleCount, Half));
                more[a, i] = (float)((double)row.SampleCount / crowd.SampleCount - items[i].PickRate);
                games[a, i] = row.SampleCount;
            }
            // 做完任務的人身上已經沒有材料：還留著的多半是沒做完的，那個勝率不能看；比平常多買多少、有多少場買過，要看做完的
            if (_quests.Find(q => q.Augment == a) is { } quest)
                foreach (var i in quest.Needs) (_match[a, i], more[a, i], games[a, i]) = (0, (float)(Share(crowd, _ids[i]) + Share(crowd, _ids[quest.Prize]) - items[i].PickRate), games[a, quest.Prize]);
        }

        var whole = Spread(items.Sum(r => r.PickRate)); // 平均一場買幾件
        _likely = new float[augments.Count, augments.Count];
        _proven = new float[augments.Count, augments.Count];
        for (var a = 0; a < augments.Count; a++)
            for (var b = 0; b < a; b++)
            {
                double ab = 0, ba = 0;
                for (var i = 0; i < items.Count; i++) { ab += more[a, i] * _match[b, i]; ba += more[b, i] * _match[a, i]; }
                _likely[a, b] = _likely[b, a] = (float)((ab + ba) / 2 / whole);
            }
        if (details.TryGetProperty("augmentCombinations", out var pairs) && pairs.ValueKind == JsonValueKind.Array)
            foreach (var pair in pairs.Deserialize<List<Pair>>(Json.Options)!)
                if (pair.SampleCount >= Enough && pair.AugmentIds is [var x, var y] && _augments.TryGetValue(x, out var a) && _augments.TryGetValue(y, out var b))
                    _proven[a, b] = _proven[b, a] = (float)((Beyond(pair.WinRate, augments[a].WinRate, augments[b].WinRate) - _likely[a, b]) * Trust(pair.SampleCount, Half));

        // 買法照排除聯動的那份，和商店裡寫的一樣；勝率看原始的那份，拿來和各張海克斯底下的比才準。所以排除聯動的要排前面
        var builds = details.GetProperty("builds");
        var (clean, full) = (builds.GetProperty("filtered").Deserialize<Crowd>(Json.Options)!, builds.GetProperty("unfiltered").Deserialize<Crowd>(Json.Options)!);
        List<Fact> raw = [.. Facts(full, -1)];
        List<Fact> all = [.. Facts(clean, -1), .. raw, .. (single?.Builds ?? []).Where(c => _augments.ContainsKey(c.AugmentId)).SelectMany(c => Facts(c, _augments[c.AugmentId]))];
        // 商店沒有的流派，整派滿 1 萬場才列、才推。來源一群人最多只列五派，沒列到的看拿了各張海克斯的人：他們也是全部的人裡的一部分
        var plenty = (single?.Builds ?? []).Append(full).SelectMany(c => c.Archetypes).Where(s => s.SampleCount >= AdviceBuilder.Plenty).Select(s => s.Key).Union(store.Select(b => b.Key)).ToHashSet();
        // 每一派平常用哪一套，和商店同一個規則。各派都看排除聯動的那份，勝率才比得起來；那份沒有的才看全部的對局。
        // 沒滿 1 萬場的勝率不拿來比高低，所以商店沒有的流派寫得比平常該出的還高就不列：雷尼克頓的穿甲只有 6,600 場
        var usual = clean.Archetypes.Concat(full.Archetypes).Where(s => s.Profiles.Count > 0).DistinctBy(s => s.Key)
            .Select(s => (s.Key, Set: AdviceBuilder.Usual(s.Profiles, p => p.PickRate, p => p.SampleCount, p => p.WinRate)!))
            .Where(s => s.Set.SampleCount >= AdviceBuilder.Plenty || store.Exists(b => b.Key == s.Key) || s.Set.WinRate < store.FirstOrDefault()?.WinRate).ToDictionary(s => s.Key, s => s.Set);
        foreach (var same in all.GroupBy(f => f.Name))
        {
            var (everyone, each) = (same.Where(f => f.Augment < 0).ToList(), same.Where(f => f.Augment >= 0).ToList());
            var (common, fans) = (everyone.Exists(f => f.Share >= Common), each.Where(f => f.Share >= Common).Select(f => f.Augment).ToHashSet());
            var source = everyone.FirstOrDefault() ?? each.MaxBy(f => f.Profile.SampleCount)!;
            var shown = usual.GetValueOrDefault(source.Style) is { } p && Name(p.ItemSet.Select(x => x.Id)) == same.Key ? p.WinRate : (double?)null;
            if (!plenty.Contains(source.Style) || !common && fans.Count == 0 && shown is null && !same.Any(f => f.Profile.SampleCount >= Enough)) continue;

            var route = source.Profile.Routes.FirstOrDefault();
            var core = (route?.PurchaseOrder ?? source.Profile.ItemSet).ConvertAll(x => Find(x.Id));
            if (core.Contains(-1)) continue;
            float[] gains = [.. augments.Select((_, a) => (float)Together(a, core))];
            // 平常沒有列的，從各張海克斯底下的成績推回去。那張和這一套合不合也要先扣掉：之後會照手上的加回來，不扣就算了兩次
            var rate = everyone.LastOrDefault()?.Profile.WinRate ?? (each.Sum(f => Beyond(f.Profile.WinRate, augments[f.Augment].WinRate, gains[f.Augment]) * f.Profile.SampleCount)
                + SetGuess * core.Average(i => items[i].WinRate)) / (each.Sum(f => f.Profile.SampleCount) + SetGuess);
            foreach (var f in each) gains[f.Augment] += (float)((Beyond(f.Profile.WinRate, rate, augments[f.Augment].WinRate) - gains[f.Augment]) * Trust(f.Profile.SampleCount, SetHalf));
            _sets.Add(new(same.Key, source.Style, core, rate, shown, gains, everyone.Select(f => f.Profile.SampleCount).DefaultIfEmpty().Max(), common, fans, [.. each.Where(f => f.Profile.SampleCount >= Enough).Select(f => (f.Augment, f.Profile.SampleCount))],
                [.. augments.Select((_, a) => core.Select(i => games[a, i]).Order().ElementAt(core.Count / 2))], Boots(route), Later(route, source.Augment)));
            if (shown is not null && source.Style == store.FirstOrDefault()?.Key) _usual = _sets[^1];
        }
        // 商店只寫得出一派的英雄，再補平常也夠多人走的兩派。卡特蓮娜走法術、出雄心之鋼的都有上萬場，只看特效的話每一張都是同一派
        _common = [.. store.Select(b => b.Key)];
        if (_common.Count == 1)
            _common.UnionWith(raw.Where(f => !_common.Contains(f.Style)).GroupBy(f => f.Style).Where(g => g.Sum(f => f.Share) >= Minor)
                .OrderByDescending(g => g.Sum(f => f.Share)).Take(2).Select(g => g.Key).ToList());
        _apart = Apart(all, items);
        _must = new (int, bool)?[augments.Count];
        foreach (var crowd in single?.Items ?? []) if (_augments.TryGetValue(crowd.AugmentId, out var a)) _must[a] = Must(crowd, augments[a].WinRate, all.Where(f => f.Augment == a), items);

        // 第一雙和 AdviceBuilder.Reliable 同一個規則。編號 0 是不買鞋。
        // 同一套裡穿別雙的多半沒幾場，所以差多少看這位英雄全部的對局，兩雙都要滿 1 萬場
        List<(int, double)> Boots(Route? route)
        {
            var usually = route?.Boots.Where(x => x.PickRate >= .1).ToList() ?? [];
            var first = Find((usually.Count > 0 ? usually.MaxBy(x => x.WinRate) : route?.Boots.OrderByDescending(x => x.PickRate).FirstOrDefault() ?? default).Item.Id);
            return [(first, 0), .. first < 0 || !_plenty[first] ? [] : Enumerable.Range(0, items.Count)
                .Where(i => i != first && _boots[i] && _guard[i] != 0 && _plenty[i]).Select(i => (i, items[i].WinRate - items[first].WinRate))];
        }

        // 場數少的往「這件平常的勝率」拉。只在某張海克斯底下才有的那幾套，先扣掉那張的影響，之後再照手上的加回來。
        // 排在後面的不會比前面的高：來源排的時候已經看過場數，後面那件勝率比較高多半是少人買、順風才買。手上的海克斯差得夠多才超得過去
        List<(int, double)> Later(Route? route, int augment)
        {
            var some = (route?.LaterItems ?? []).Where(x => x.PickRate >= CommonLater && Find(x.Item.Id) >= 0)
                .Select(x => (Item: Find(x.Item.Id), x.SampleCount, x.WinRate)).Select(x => augment < 0 ? x : x with { WinRate = x.WinRate - LaterShare * _match[augment, x.Item] }).ToList();
            var gap = some.Count == 0 ? 0 : some.Sum(x => x.SampleCount * (x.WinRate - items[x.Item].WinRate)) / some.Sum(x => x.SampleCount);
            var top = 1.0;
            return some.ConvertAll(x => (x.Item, top = Math.Min(top, items[x.Item].WinRate + gap + (x.WinRate - items[x.Item].WinRate - gap) * Trust(x.SampleCount, LaterHalf))));
        }
    }

    /// <summary>
    /// 拿了這張海克斯就該買的那一件，例如升級無盡之刃的無盡之刃。整類一起算：升級閃耀劍的人各買各的，沒有一件自己過半。
    /// 買的人勝率要不低於這張的平均，不然就只是大家愛買。
    /// </summary>
    (int Item, bool Early)? Must(Bought crowd, double average, IEnumerable<Fact> facts, List<Row> items)
    {
        var (best, item, unit) = (0.0, -1, Array.Empty<int>());
        foreach (var kind in Kinds.Concat(crowd.All.Where(r => !Kinds.Any(k => k.Contains(r.Id))).Select(r => new[] { r.Id })))
        {
            var rows = crowd.All.FindAll(r => kind.Contains(r.Id) && Find(r.Id) is >= 0 and var i && _sold[i]);
            var more = rows.Sum(r => Share(crowd, r.Id) - items[Find(r.Id)].PickRate);
            if (more < MustMore || more <= best || rows.Sum(r => Share(crowd, r.Id)) < MustShare) continue;
            // 有一件自己就過半的就是它；沒有的話，從一成以上的人買的挑勝率最高的
            var some = rows.FindAll(r => Share(crowd, r.Id) >= MustShare);
            if (some.Count == 0) some = rows.FindAll(r => Share(crowd, r.Id) >= .1);
            if (some.Count > 0 && some.MaxBy(r => r.WinRate) is var top && top.WinRate >= average) (best, item, unit) = (more, Find(top.Id), kind);
        }
        if (item < 0) return null;

        long early = 0, late = 0;
        foreach (var profile in facts.Select(f => f.Profile))
            if (profile.ItemSet.Exists(x => unit.Contains(x.Id))) early += profile.SampleCount;
            else late += profile.Routes.SelectMany(r => r.LaterItems).Where(x => unit.Contains(x.Item.Id)).Sum(x => x.SampleCount);
        return (item, early > late);
    }

    /// <summary>
    /// 沒有人一起買的兩件：其中一件當核心的對局夠多、另一件平常也常有人買，卻一次都沒有放在一起。
    /// 只看商店賣的，任務獎勵本來就不會列在出裝裡。
    /// </summary>
    bool[,] Apart(List<Fact> all, List<Row> items)
    {
        var (met, asCore, apart) = (new bool[items.Count, items.Count], new long[items.Count], new bool[items.Count, items.Count]);
        foreach (var f in all)
            foreach (var route in f.Profile.Routes)
                foreach (var i in f.Profile.ItemSet.Select(x => Find(x.Id)).Where(i => i >= 0))
                {
                    asCore[i] += route.SampleCount;
                    foreach (var j in f.Profile.ItemSet.Concat(route.LaterItems.Select(x => x.Item)).Select(x => Find(x.Id)).Where(j => j >= 0)) met[i, j] = met[j, i] = true;
                }
        for (var i = 0; i < items.Count; i++)
            for (var j = 0; j < items.Count; j++)
                apart[i, j] = i != j && !met[i, j] && _sold[i] && _sold[j]
                    && (asCore[i] >= Enough && items[j].PickRate >= CommonLater || asCore[j] >= Enough && items[i].PickRate >= CommonLater);
        return apart;
    }

    /// <summary>可能會畫出來的圖示：先是標對面傷害用的，再來是裝備，核心排前面。對局中不能連線，要先存好。</summary>
    public IEnumerable<string> Icons => _signs.Concat(_sets.SelectMany(s => s.Core).Concat(Enumerable.Range(0, _ids.Length)).Distinct().Select(i => _icons[i]).Where(icon => icon != ""));

    /// <summary>身上這些裡面，統計沒有的成品。編號可能和想的不一樣，要記下來核對。</summary>
    public IEnumerable<int> Unknown(IEnumerable<int> worn) => worn.Where(id => Find(id) < 0 && !_parts.Contains(id % 10000));

    /// <summary>
    /// 身上買來的成裝裡，這一套用不到的。半成品、起手裝、鞋子看不出想出什麼，任務獎勵不是買的，都不算。
    /// 任務要湊的材料、拿了海克斯就該配的那件也不算，那是推薦要他買的。進化過的寫進化前的編號。
    /// </summary>
    public IReadOnlyList<int> Odd(IEnumerable<int> held, IReadOnlyList<int> worn, Outfit outfit)
    {
        if (Shown(outfit) is not { } set) return [];
        var now = Look(held, worn);
        List<int> wanted = [.. now.Needs, .. now.First, .. now.Last];
        return [.. worn.Select(id => (Id: id, At: Find(id))).Where(x => x.At < 0 || Uses(set, x.At) == 0 && !wanted.Contains(x.At))
            .Select(x => x.At < 0 ? x.Id : _ids[x.At]).Where(id => _whole.Contains(id) || _whole.Contains(id % 10000))];
    }

    /// <summary>手上有這些海克斯、身上有這些裝備時，拿這一張比平常多贏多少。沒有資料是 0。</summary>
    /// <param name="now">畫面上現在推的那一套。身上已經照它買了，就當作會把它買完：評級的高低，會和 Styles 寫的這一派勝率一樣</param>
    public double Extra(int augment, IEnumerable<int> held, IEnumerable<int> worn, Outfit? now = null)
    {
        if (!_augments.TryGetValue(augment, out var b)) return 0;
        var (mine, core) = (Held(held), Worn(worn).FindAll(i => !_boots[i]));
        if (Shown(now) is { } set && core.Exists(i => Uses(set, i) > 0))
        {
            List<int> all = [.. set.Core.Union(core)];
            return set.Gains[b] + Together(b, all) - Together(b, set.Core) + Along(b, mine, 1.0 / (all.Count + 1));
        }
        // 買得越多，越看身上真的有什麼，越不猜會出什麼。不知道手上有什麼時沒得猜
        var guess = mine.Count == 0 ? 0 : 1.0 / (core.Count + 1);
        return (1 - guess) * Together(b, core) + Along(b, mine, guess);
    }

    /// <summary>這張和手上那幾張合不合。</summary>
    /// <param name="guess">從兩張各自會出的裝備推的，要算幾成</param>
    double Along(int b, IEnumerable<int> held, double guess)
    {
        double up = 0, down = 0;
        foreach (var a in held)
        {
            var extra = guess * _likely[a, b] + _proven[a, b];
            if (extra > 0) up += extra * extra; else down += extra * extra;
        }
        // 手上好幾張都往同一邊時不直接相加，不然會喊出真實對局從來沒有過的勝率
        return Math.Sqrt(up) - Math.Sqrt(down);
    }

    /// <summary>
    /// 手上有這些海克斯、把這一套買齊的勝率。照拿到的順序一張一張加：那張自己的強弱、和這一套合不合、和前面拿的合不合。
    /// 勝率越高越難再往上，所以換成勝負比才加：直接加百分點的話，艾希拿三張很合的會喊出 99%，同樣三張換個順序拿還會差 8 個百分點。
    /// </summary>
    double Rate(Set set, List<int> held)
    {
        var usual = set.Listed ?? set.Rate;
        if (held.Count == 0) return usual;
        var all = Odds(usual) + held.Select((a, n) => Odds(usual + _own[a] + set.Gains[a] + Along(a, held.Take(n), 1.0 / (set.Core.Count + 1))) - Odds(usual)).Sum();
        return 1 / (1 + Math.Exp(-all));

        static double Odds(double rate)
        {
            rate = Math.Clamp(rate, .01, .99);
            return Math.Log(rate / (1 - rate));
        }
    }

    /// <summary>現在該出的那一套。手上和身上都是空的，就是平常那一套；沒有出裝資料是 null。</summary>
    /// <param name="shown">畫面上現在的那一套。差不多好就繼續用它</param>
    /// <param name="physical">對面的傷害有幾成是物理；不知道是 null</param>
    public Outfit? Choose(IEnumerable<int> held, IEnumerable<int> worn, Outfit? shown = null, double? physical = null)
    {
        if (_usual is null) return null;
        var now = Look(held, worn);
        return Arrange(now, Pick(now, Shown(shown) ?? _usual, _usual, _sets), physical);
    }

    /// <summary>
    /// 每個流派各一套，勝率高的在前。Choose 選的那一套一定在裡面。其他流派各自從滿 1 萬場的裡面照同一個規則挑，手上和身上都空的時候就是平常那幾套，商店裡有的一樣。
    /// 平常沒有列的流派，拿了手上某一張的人至少要有 1,000 場這樣出，用他們最多人出的。沒有出裝資料是空的。
    /// </summary>
    /// <param name="shown">傳給 Choose 的那一套；傳 Choose 剛選出來的，結果也一樣</param>
    /// <param name="before">上一次的結果。每一派都是差不多好就繼續用原來那一套</param>
    public IReadOnlyList<Outfit> Ways(IEnumerable<int> held, IEnumerable<int> worn, Outfit? shown = null, IReadOnlyList<Outfit>? before = null, double? physical = null)
    {
        if (_usual is null) return [];
        var now = Look(held, worn);
        var pick = Pick(now, Shown(shown) ?? _usual, _usual, _sets);
        List<Outfit> rows = [Arrange(now, pick, physical)];
        foreach (var style in _sets.GroupBy(s => s.Key).Where(g => g.Key != pick.Key).Select(g => g.ToList()))
        {
            if ((style.Find(s => s.Listed is not null) ?? style.Where(s => Crowd(s) > 0).MaxBy(Crowd)) is not { } usual) continue;
            // 卡特蓮娜買了海妖殺手，戰士用得到它的那幾套只有兩、三千場，平常就高出 10 個百分點，那是出的人比較會玩。寫出來會比推的還高，所以別派滿 1 萬場的才跟著換
            var some = style.FindAll(s => s == usual || s.Games >= AdviceBuilder.Plenty);
            var set = Pick(now, Shown(before?.FirstOrDefault(o => o.Key == usual.Key)) ?? usual, usual, some);
            rows.Add(Arrange(now, set, physical) with { Rare = !_common.Contains(usual.Key) && !style.Exists(s => now.Held.Exists(s.Fans.Contains)) });
        }
        return [.. rows.OrderByDescending(o => o.Rate)];

        long Crowd(Set set) => set.Crowds.Where(c => now.Held.Contains(c.Augment)).Select(c => c.Games).DefaultIfEmpty().Max();
    }

    /// <summary>
    /// 這一張是哪幾派的牌、拿了走那一派會是多少勝率，順序和 Ways 一樣。勝率就是真的拿了之後那一排會寫的。
    /// 拿了這張的人很少走的那幾派不列；沒什麼人拿、或沒什麼人照任何一派出的，整張都不列。
    /// </summary>
    /// <returns>Games：拿了這張的人，大約有多少場照那三件出。Fits：這張適合那一派，差不多好的不只一派</returns>
    public IReadOnlyList<(string Key, double Rate, long Games, bool Fits)> Styles(int augment, IEnumerable<int> held, IReadOnlyList<Outfit> ways)
    {
        if (!_augments.TryGetValue(augment, out var b)) return [];
        // 走這一派的人裡，拿這張的占多少。直接比場數的話，每一張都是最多人走的那一派
        double Lean(Set s) => s.Seen[b] / Math.Max(1.0, s.Met);
        var some = ways.Where(w => !w.Rare).Select(Shown).OfType<Set>().ToList();
        var often = some.FindAll(s => s.Seen[b] >= Few);
        if (often.Count == 0) return [];
        var main = often.FindAll(s => s.Met >= Main * some.Sum(x => x.Met));
        var least = Leaning * (main.Count > 0 ? main : often).Max(Lean);
        List<int> then = [.. Held(held), b];
        var rows = some.FindAll(s => Lean(s) >= least).ConvertAll(s => (Set: s, Rate: Rate(s, then)));
        // 最合的那一派、和它差不多合的；合得少一點、但拿了勝率還是不比它低的也算，不然會以為那一派不該拿。
        // 少太多就不算：墨菲特的「純粹 - 法師」走坦克勝率比較高，只是因為坦克本來就高，那張還是法術的牌
        var best = rows.MaxBy(x => x.Set.Gains[b]);
        double Less(Set s) => best.Set.Gains[b] - s.Gains[b];
        return [.. rows.Select(x => (x.Set.Key, x.Rate, x.Set.Seen[b], Less(x.Set) < Better || Less(x.Set) < Stretch && x.Rate >= best.Rate))];
    }

    /// <summary>手上和身上現在的情況。</summary>
    sealed class State
    {
        public required List<int> Held { get; init; }   // 照拿到的順序
        public required List<int> Worn { get; init; }   // 已經完成的裝備
        public List<int> Kept { get; set; } = [];       // 裡面不會被任務收走的
        public List<int> Needs { get; } = [];           // 任務要湊的材料
        public HashSet<int> Gone { get; } = [];         // 最後不會在身上的：任務會收走的、做完任務就不用再買的
        public HashSet<int> Stay { get; } = [];         // 最後會在身上的：留著的、任務獎勵、一定要買的
        public List<int> First { get; } = [];           // 一定要買，多半的人前三件就買了
        public List<int> Last { get; } = [];            // 一定要買，多半的人核心之後才買
        public List<int> Spent { get; set; } = [];      // 買了、或馬上就要買的，這些要用得到
    }

    /// <summary>對面的傷害夠不夠偏。偏物理是正的、偏魔法是負的，乘上防禦值就是該加、該扣多少；不夠偏、不知道是 0。</summary>
    static double Against(double? physical) => physical is { } p && Math.Abs(p - .5) >= Lopsided ? (p - .5) / Lopsided * PerPoint : 0;

    /// <summary>
    /// 對面偏一種傷害時，這些防禦值算好多少、壞多少。防禦裝本來就是看對面買的，擋得住時的勝率已經在統計裡了，
    /// 所以最多只加到「差不多」的 1 個百分點；擋錯的那種情況統計裡很少，照防禦值扣。
    /// </summary>
    /// <param name="guard">物理防禦減掉魔法防禦</param>
    public static double Blocks(double? physical, int guard) => Math.Min(Against(physical) * guard, Better);

    /// <summary>這一件擋不擋得住對面。沒滿 1 萬場的只扣不加。</summary>
    double Stops(double? physical, int item) => Math.Min(Blocks(physical, _guard[item]), _plenty[item] ? Better : 0);

    State Look(IEnumerable<int> held, IEnumerable<int> worn)
    {
        var now = new State { Held = Held(held), Worn = Worn(worn) };
        foreach (var quest in _quests)
        {
            var others = now.Worn.Except(quest.Needs).ToList();
            if (now.Worn.Contains(quest.Prize)) now.Gone.UnionWith(quest.Needs.Except(now.Worn)); // 做完了，不再買材料
            // 格子不夠、身上有同類的就湊不成，不叫人湊
            else if (now.Held.Contains(quest.Augment) && others.Count + quest.Needs.Length <= Slots && !quest.Needs.Any(i => others.Exists(j => _alike[i, j])))
            {
                now.Needs.AddRange(quest.Needs);
                now.Gone.UnionWith(quest.Needs);
                now.Stay.Add(quest.Prize);
            }
        }
        now.Kept = [.. now.Worn.Except(now.Needs)];
        now.Stay.UnionWith(now.Kept);
        // 一定要買的那件，買得了就當成已經在身上，這樣買之前和買之後推的才會一樣
        foreach (var a in now.Held)
            if (_must[a] is { } must && Able(now, must.Item))
            {
                (must.Early ? now.First : now.Last).Add(must.Item);
                now.Stay.Add(must.Item);
            }
        now.Spent = [.. now.Kept.Union(now.First).Where(i => _sold[i])];
        return now;
    }

    /// <summary>這一件還買得了。</summary>
    bool Able(State now, int item) => now.Kept.Contains(item) || !now.Gone.Contains(item) && !now.Stay.Any(i => _alike[i, item]);
    /// <summary>這一套的三件都還買得了。</summary>
    bool Able(State now, Set set) => !set.Core.Exists(i => now.Gone.Contains(i) || now.Stay.Any(j => _alike[i, j] || _apart[i, j]));

    /// <summary>這一套用不用得到這件：核心就有是 1，後面才用得到是 .5。</summary>
    static double Uses(Set set, int item) => set.Core.Contains(item) ? 1 : set.Later.Exists(x => x.Item == item) ? .5 : 0;
    /// <summary>身上有幾件這一套用不到。</summary>
    static double Unused(State now, Set set) => now.Spent.Sum(i => 1 - Uses(set, i));
    /// <summary>手上的海克斯、身上的裝備讓這一套好多少。</summary>
    static double Suits(State now, Set set) => now.Held.Sum(a => (double)set.Gains[a]) - Wasted * Unused(now, set);
    static double Score(State now, Set set) => set.Rate + Suits(now, set);

    /// <summary>挑哪一套。換了一套，用得到身上哪些也跟著變，要再看一次，直到不再換。每次都要更好才換，所以不會繞圈，同樣的情況再算一次也一樣。</summary>
    /// <param name="shown">現在用的那一套</param>
    /// <param name="usual">平常出的那一套</param>
    /// <param name="all">從這些裡面挑：全部，或只有同一個流派的</param>
    Set Pick(State now, Set shown, Set usual, List<Set> all)
    {
        // 三件都買了就不換：換了也用不到，只會讓後面的跟著變
        if (shown.Core.TrueForAll(now.Kept.Contains)) return shown;
        // 平常就常有人這樣出的。不常見、但比現在這套更用得到身上裝備的，也拿來比；現在這套只要還用得到就留著
        var some = all.FindAll(s => s == usual || s.Common || now.Held.Exists(s.Fans.Contains)
            || (s == shown ? Unused(now, s) < now.Spent.Count : s.Games >= Enough && Unused(now, s) < Unused(now, shown)));
        // 每一套都有買不了的，就從全部裡面找。還是沒有就算了，買不了的那件之後會跳過
        var possible = some.FindAll(s => Able(now, s));
        if (possible.Count == 0) possible = all.FindAll(s => Able(now, s));
        if (possible.Count > 0) some = possible;
        // 核心就有一定要買的那件的優先，不必好過平常那一套
        var most = some.Max(Musts);
        some = some.FindAll(s => Musts(s) == most);
        // 有些套路平常就比較好，那是出的人比較會玩。要真的是手上的海克斯、身上的裝備讓它變好，才離開平常那一套
        if (some.Contains(usual)) some = some.FindAll(s => s == usual || Suits(now, s) - Suits(now, usual) >= Better);
        var best = some.MaxBy(s => Score(now, s))!;
        return best == shown || some.Contains(shown) && Score(now, best) - Score(now, shown) < Better ? shown : Pick(now, best, usual, all);

        int Musts(Set set) => set.Core.Count(now.First.Contains);
    }

    /// <summary>照買的順序排成六格：任務材料、一定要買的、這一套的三件，再來是核心之後才買的。</summary>
    /// <param name="physical">對面的傷害有幾成是物理；不知道是 null</param>
    Outfit Arrange(State now, Set set, double? physical)
    {
        var (core, list) = Plan(now, set, physical);
        // 和不看對面時排的比，多出來又擋得住的，就是因為對面才換上的
        List<int> guards = Against(physical) == 0 ? [] : [.. list.Except(Plan(now, set, null).List).Where(i => !now.Worn.Contains(i) && Blocks(physical, _guard[i]) > 0)];
        return new(set.Key, Ids(core), [.. core.Select(i => _icons[i])], Ids(list), Ids(list.Where(now.Worn.Contains)), list.Where(i => !now.Worn.Contains(i)).Select(i => (int?)_ids[i]).FirstOrDefault(), Rate(set, now.Held))
        {
            From = set.Name, Guards = Ids(guards), GuardIcons = [.. guards.Select(i => _icons[i])],
        };
    }

    (List<int> Core, List<int> List) Plan(State now, Set set, double? physical)
    {
        List<int> plan = [.. now.Needs.Union(now.First)];
        plan.AddRange(set.Core.FindAll(Fits));
        plan = [.. plan.Union(now.Last)];
        // 來源只列核心後面接什麼，後續彼此有沒有一起買過看不出來，所以不搭只拿來比不是這一套的
        var odd = now.Stay.Except(set.Core).Except(set.Later.Select(x => x.Item)).ToList();
        foreach (var (item, _) in set.Later.OrderByDescending(x => x.Rate + LaterShare * now.Held.Sum(a => (double)_match[a, x.Item]) + Stops(physical, x.Item)))
            if (Fits(item) && (now.Kept.Contains(item) || !odd.Exists(i => _apart[i, item]))) plan.Add(item);

        var core = plan[..Math.Min(set.Core.Count, plan.Count)];
        // 平常就不買鞋的不會因為對面去買
        var shoes = set.Boots.Count == 1 ? set.Boots[0].Item : set.Boots.Where((b, n) => n == 0 || Stops(physical, b.Item) > 0).MaxBy(b => b.Ahead + Stops(physical, b.Item)).Item;
        if (now.Worn.Where(i => _boots[i]).Append(shoes).First() is >= 0 and var boots) plan.Insert(core.Count, boots);
        // 買了的都佔一格，剩幾格才排幾件
        var room = Slots - now.Worn.Count;
        return (core, [.. plan.Union(now.Worn).Where(i => now.Worn.Contains(i) || room-- > 0)]);

        bool Fits(int item) => !plan.Contains(item) && Able(now, item) && !plan.Exists(i => _alike[i, item]);
    }

    Set? Shown(Outfit? outfit) => outfit?.From is { } name ? _sets.Find(s => s.Name == name) : null;
    double Together(int augment, List<int> core) => core.Count == 0 ? 0 : core.Sum(i => (double)_match[augment, i]) / Spread(core.Count);
    List<int> Held(IEnumerable<int> held) => [.. held.Distinct().Where(_augments.ContainsKey).Select(id => _augments[id])];
    /// <summary>身上已經完成的裝備。半成品、消耗品不在統計裡，自然不會算進來。</summary>
    List<int> Worn(IEnumerable<int> worn) => [.. worn.Select(Find).Where(i => i >= 0).Distinct()];
    int Find(int item) => _items.TryGetValue(item, out var i) || _items.TryGetValue(item % 10000, out i) ? i : -1;
    List<int> Ids(IEnumerable<int> items) => [.. items.Select(i => _ids[i])];

    static double Share(Bought crowd, int item) => (double)crowd.All.Find(r => r.Id == item).SampleCount / crowd.SampleCount;
    static double Trust(long games, double half) => games / (games + half);
    static double Spread(double items) => 1 + Crowded * (items - 1);
    static string Name(IEnumerable<int> set) => string.Join(',', set.Order());

    /// <param name="Augment">拿了哪一張海克斯的人；全部的人是 -1</param>
    /// <param name="Share">這群人裡有多少比例這樣出</param>
    sealed record Fact(string Name, int Augment, string Style, Profile Profile, double Share);
    static IEnumerable<Fact> Facts(Crowd crowd, int augment) => crowd.Archetypes.SelectMany(s => s.Profiles.Select(p =>
        new Fact(Name(p.ItemSet.Select(x => x.Id)), augment, s.Key, p, (double)p.SampleCount / crowd.SampleCount)));

    // ───────────── 來源的格式 ─────────────
    // 只收這幾欄：整份有 5～11 MB，全部讀進來會留下幾十 MB 的暫存區

    sealed record Source
    {
        public required List<Bought> Items { get; init; }
        public required List<Crowd> Builds { get; init; }
    }

    sealed record Bought
    {
        public required int AugmentId { get; init; }
        public required long SampleCount { get; init; }
        public required List<Row> All { get; init; }
    }

    /// <summary>一群人的出裝：全部的人（沒有 AugmentId），或拿了某張海克斯的人。</summary>
    sealed record Crowd
    {
        public int AugmentId { get; init; }
        public required long SampleCount { get; init; }
        public required List<Style> Archetypes { get; init; }
    }

    sealed record Style
    {
        public required string Key { get; init; }
        public required long SampleCount { get; init; }
        public required List<Profile> Profiles { get; init; }
    }

    sealed record Profile
    {
        public required long SampleCount { get; init; }
        public required double PickRate { get; init; }
        public required double WinRate { get; init; }
        public required List<Thing> ItemSet { get; init; }
        public required List<Route> Routes { get; init; }
    }

    sealed record Route
    {
        public required long SampleCount { get; init; }
        public required List<Thing> PurchaseOrder { get; init; }
        public required List<Choice> Boots { get; init; }
        public required List<Choice> LaterItems { get; init; }
    }

    sealed record Pair
    {
        public required List<int> AugmentIds { get; init; }
        public required long SampleCount { get; init; }
        public required double WinRate { get; init; }
    }

    readonly record struct Row(int Id, long SampleCount, double PickRate, double WinRate);
    readonly record struct Choice(Thing Item, long SampleCount, double PickRate, double WinRate);
    readonly record struct Thing(int Id);
}
