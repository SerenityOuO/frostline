using System.Text.Json;

namespace Frostline.Stats;

/// <summary>把 champion-details 變成浮窗與出裝要用的建議。挑法要和網頁一樣，不然遊戲裡看到的會跟英雄頁對不起來。</summary>
static class AdviceBuilder
{
    // 修正樣本多寡用的常數，拿 15 位英雄的真實資料估出來的：
    // 單一英雄和全部英雄之間大約差 2.2 個百分點，同一位英雄第幾次選之間只差 0.8 個百分點
    const double FromEveryone = 500, FromChampion = 4000, Carry = .82;
    /// <summary>至少這麼多比例的人這樣出，才算常見。</summary>
    const double Common = .05;
    /// <summary>滿這麼多場，勝率才拿來比高低。</summary>
    public const int Plenty = 10_000;
    /// <summary>差不到 1 個百分點就不換。</summary>
    const double Better = .01;
    /// <summary>這一次選的樣本不到這個數，ARAMKit 給的評級不可靠，訂分界時不看。</summary>
    const int EnoughForTier = 1000;

    /// <summary>一個海克斯在某一層的樣子，都是和同一層的平均比。</summary>
    /// <param name="Raw">各站平均的結果；null 代表這一層沒有自己的資料</param>
    /// <param name="Edge">Raw 再修正過樣本多寡</param>
    /// <param name="Evidence">相當於幾場的份量；這一層沒有自己的資料時，它和場數都是 0</param>
    readonly record struct Row(double? Raw, double Edge, long Samples, double Evidence, bool General);

    /// <param name="Offset">這一層的平均 − 這位英雄平常的勝率</param>
    sealed record Layer(Dictionary<int, Row> Rows, double Offset);

    /// <param name="Everyone">全部英雄的海克斯，已經換算成對單一英雄的份量</param>
    sealed record Layers(Layer Everyone, Layer All, Layer[] Stages);

    /// <param name="items">商店裡有的裝備</param>
    /// <param name="styles">流派代號對中文名</param>
    /// <param name="details">ARAMKit 的 champion-details；拿不到是 null，就沒有出裝</param>
    /// <param name="sites">有參加平均的站。沒有參加的是 null</param>
    /// <param name="taiwan">精簡過的台服單一英雄資料；沒有、或版本和目前看的不同時是 null</param>
    public static AdviceDetail Build(int id, string name, string icon, IReadOnlyDictionary<int, AugmentInfo> augments, IReadOnlyDictionary<int, ItemInfo> items,
        IReadOnlyDictionary<string, string> styles, JsonElement? details, BySite<SiteData> sites, JsonElement? taiwan)
    {
        var (winRate, _) = Averages.Mix(sites.Aramkit?.Champion ?? default, sites.Aramhex?.Champion ?? default, sites.Arammeta?.Champion ?? default);
        var mixed = Stack(sites);

        // 評級的分界從 ARAMKit 自己的分級來：先只用它的資料算一次，看哪個數字開始換級，再套到平均後的數字
        var alone = Stack(sites with { Aramhex = null, Arammeta = null });
        static IEnumerable<Cell> Graded(Layer layer, IEnumerable<KeyValuePair<int, Cell>>? own) => own?.Select(o => o.Value with { Rate = layer.Rows[o.Key].Edge }) ?? [];
        var everyone = Averages.Cuts(Graded(alone.Everyone, sites.Aramkit?.Everyone));
        var all = Averages.Cuts(Graded(alone.All, sites.Aramkit?.All), everyone);

        return new(new ChampionAdvice(id, name, icon, winRate, Named(mixed.All, all, 0),
            Enumerable.Range(1, 4).ToDictionary(n => n, n => Named(mixed.Stages[n - 1],
                Averages.Cuts(Graded(alone.Stages[n - 1], sites.Aramkit?.Stages[n - 1].Where(c => c.Value.Games >= EnoughForTier)), all), n)),
            details is { } one ? ReadBuilds(one, items, styles) : []) { Styles = styles },
            new(Rate(sites.Aramkit), Rate(sites.Aramhex), Rate(sites.Arammeta)),
            Enumerable.Range(0, 5).ToDictionary(n => n, n => Apart(sites, site => n == 0 ? site.All : site.Stages[n - 1])));

        IReadOnlyDictionary<int, AugmentAdvice> Named(Layer layer, double[]? cuts, int stage) =>
            layer.Rows.Where(r => augments.ContainsKey(r.Key)).ToDictionary(r => r.Key, r =>
            {
                var (info, row) = (augments[r.Key], r.Value);
                var value = row.Edge + layer.Offset;
                var gain = row.Raw + layer.Offset ?? value;
                return new AugmentAdvice(r.Key, info.Name, info.Rarity, info.IconPath, Averages.Grade(row.Edge, cuts) ?? "", winRate + gain, gain, row.Samples,
                    TaiwanGain(taiwan, r.Key, stage), value, row.General) { Evidence = row.Evidence };
            });

        static SiteRate? Rate(SiteData? site) => site is { Champion: { Games: > 0 } champion } ? new(champion.Rate, champion.Games) : null;
    }

    /// <summary>
    /// 由粗到細三層：全部英雄 → 這位英雄 → 這位英雄的第幾次選。
    /// 每一層都把樣本少的往上一層拉，自己沒有資料的直接用上一層，所以每個海克斯都有評級。
    /// </summary>
    static Layers Stack(BySite<SiteData> sites)
    {
        var general = Refine(sites, s => s.Everyone, new([], 0), 0);
        var everyone = new Layer(general.Rows.ToDictionary(g => g.Key, g => new Row(null, Carry * g.Value.Edge, 0, 0, true)), 0);
        var all = Refine(sites, s => s.All, everyone, FromEveryone);
        var above = all with { Rows = all.Rows.ToDictionary(o => o.Key, o => new Row(null, o.Value.Edge, 0, 0, o.Value.General)) };
        return new(everyone, all, [.. Enumerable.Range(0, 4).Select(n => Refine(sites, s => s.Stages[n], above, FromChampion))]);
    }

    /// <summary>疊上一層比較細的資料。</summary>
    /// <param name="pull">相當於上一層有這麼多場的份量</param>
    static Layer Refine(BySite<SiteData> sites, Func<SiteData, Dictionary<int, Cell>> pick, Layer above, double pull)
    {
        var (kit, hex, taiwan) = (Centre(sites.Aramkit), Centre(sites.Aramhex), Centre(sites.Arammeta));
        var rows = new Dictionary<int, Row>(above.Rows);
        foreach (var id in kit.Edges.Keys.Union(hex.Edges.Keys).Union(taiwan.Edges.Keys))
        {
            var (a, b, c) = (kit.Edges.GetValueOrDefault(id), hex.Edges.GetValueOrDefault(id), taiwan.Edges.GetValueOrDefault(id));
            var (raw, evidence) = Averages.Mix(a, b, c);
            rows[id] = new Row(raw, evidence + pull > 0 ? (evidence * raw + pull * above.Rows.GetValueOrDefault(id).Edge) / (evidence + pull) : 0, a.Games + b.Games + c.Games, evidence, false);
        }
        // 三站在這一層都沒有資料時，不知道差多少，沿用上一層的
        var (offset, known) = Averages.Mix(kit.Offset, hex.Offset, taiwan.Offset);
        return new(rows, known > 0 ? offset : above.Offset);

        // 每一次選的平均勝率本來就不同（撐到第四次的局比較長），各站的英雄強弱也不同，所以都和同一站同一層的平均比
        (Dictionary<int, Cell> Edges, Cell Offset) Centre(SiteData? site)
        {
            var cells = site is null ? [] : pick(site);
            var games = cells.Values.Sum(c => c.Games);
            var average = games > 0 ? cells.Values.Sum(c => c.Rate * c.Games) / games : 0;
            return (cells.ToDictionary(c => c.Key, c => c.Value with { Rate = c.Value.Rate - average }),
                site is { Champion: { Games: > 0 } champion } ? new(games, average - champion.Rate) : default);
        }
    }

    /// <summary>各站自己的提升，沒有平均、也沒有修正。</summary>
    static IReadOnlyDictionary<int, BySite<SiteGain>> Apart(BySite<SiteData> sites, Func<SiteData, Dictionary<int, Cell>> pick)
    {
        var all = new[] { sites.Aramkit, sites.Aramhex, sites.Arammeta }.OfType<SiteData>().SelectMany(s => pick(s).Keys).Distinct();
        return all.ToDictionary(id => id, id => new BySite<SiteGain>(Gain(sites.Aramkit, id), Gain(sites.Aramhex, id), Gain(sites.Arammeta, id)));

        SiteGain? Gain(SiteData? site, int id) =>
            site is { Champion: { Games: > 0 } champion } && pick(site).TryGetValue(id, out var cell) ? new(cell.Rate - champion.Rate, cell.Games) : null;
    }

    static double? TaiwanGain(JsonElement? taiwan, int augment, int stage)
    {
        if (taiwan is not { } all || !all.TryGetProperty($"{augment}", out var row)) return null;
        var games = "games";
        if (stage > 0)
        {
            // 某一次選完全沒有資料時，來源會放 null 或少一格
            if (row.GetProperty("slots") is not { ValueKind: JsonValueKind.Array } slots || slots.GetArrayLength() < stage) return null;
            row = slots[stage - 1];
            games = "g";
        }
        return row.ValueKind == JsonValueKind.Object
            && row.TryGetProperty(games, out var count) && count.ValueKind == JsonValueKind.Number && count.GetDouble() >= 200
            && row.TryGetProperty("lift", out var lift) && lift.ValueKind == JsonValueKind.Number ? lift.GetDouble() : null;
    }

    // 從這裡到 Reliable() 都對應 web/js/ui/build.js：ReadBuilds() 挑流派是 styles()，Usual() 是 profiles() 排序後的第一套，其他是 route() 的第一種購買順序

    /// <summary>
    /// 寫哪幾派，最多三派，第一派是平常該出的。至少 5% 的人這樣出才寫；排除聯動那份少算了拿到相關海克斯的人（法洛士的特效只剩一半），所以全部的對局有 5% 也算。
    /// 來源排第一的一定有，別派要滿 1 萬場、勝率又高 1 個百分點以上才取代它當第一派。其他的滿 1 萬場的優先，再照勝率。
    /// </summary>
    public static List<BuildAdvice> ReadBuilds(JsonElement details, IReadOnlyDictionary<int, ItemInfo> items, IReadOnlyDictionary<string, string> names)
    {
        var skill = Reliable(details.GetProperty("skills"))?.GetProperty("order").GetString() ?? "";
        IEnumerable<JsonElement> Listed(string people) => details.GetProperty("builds").GetProperty(people).GetProperty("archetypes").EnumerateArray();
        static bool Often(JsonElement style) => style.Rate("pickRate") >= Common;
        List<BuildAdvice> all = [.. Listed("filtered").Where((a, i) => i == 0 || Often(a) || Listed("unfiltered").Any(u => Key(u) == Key(a) && Often(u)))
            .Select(a => ReadBuild(a, skill, items, names)).OfType<BuildAdvice>()];
        if (all is not [var first, ..]) return [];

        all = [.. all.OrderByDescending(b => b.Samples >= Plenty).ThenByDescending(b => b.WinRate)];
        var lead = all[0].Samples >= Plenty && all[0].WinRate - first.WinRate >= Better ? all[0] : first;
        List<BuildAdvice> three = [lead, .. all.Where(b => b != lead).Take(2)];
        if (!three.Contains(first)) three[2] = first;
        return three;
    }

    /// <summary>一派用哪一套來代表：這一派至少 5% 的人這樣出、也滿 1 萬場的裡面，勝率最高的；沒有滿 1 萬場的，就是最多人出的。</summary>
    public static T? Usual<T>(IEnumerable<T> sets, Func<T, double> share, Func<T, long> games, Func<T, double> rate)
    {
        return sets.OrderByDescending(Solid).ThenByDescending(s => Solid(s) ? rate(s) : games(s)).FirstOrDefault();
        bool Solid(T set) => share(set) >= Common && games(set) >= Plenty;
    }

    static BuildAdvice? ReadBuild(JsonElement style, string skill, IReadOnlyDictionary<int, ItemInfo> items, IReadOnlyDictionary<string, string> names)
    {
        var profile = Usual(style.GetProperty("profiles").EnumerateArray(), p => p.Rate("pickRate"), Games, p => p.Rate("winRate"));
        if (profile.ValueKind != JsonValueKind.Object) return null;
        BuildAdvice Make(List<int> starters, List<int> core, int? boots, List<int> later) => new(Key(style), names.GetValueOrDefault(Key(style), Key(style)),
            starters, core, boots, later, skill, profile.Rate("winRate"), Games(profile), [.. core.Where(items.ContainsKey).Select(id => items[id].IconPath)]);

        var route = profile.GetProperty("routes").EnumerateArray().FirstOrDefault();
        if (route.ValueKind != JsonValueKind.Object) return Make([], Ids(profile.GetProperty("itemSet")), null, []);

        var starters = Reliable(route.GetProperty("starters"));
        var boots = Reliable(route.GetProperty("boots"))?.GetProperty("item").GetProperty("id").GetInt32();
        var later = route.GetProperty("laterItems").EnumerateArray().Where(x => x.Rate("pickRate") >= .03)
            .Select(x => x.GetProperty("item").GetProperty("id").GetInt32()).Where(items.ContainsKey).Take(6);
        // 編號 0 是來源自己加的「不買鞋」，商店裡沒有這件東西
        return Make(starters is { } s ? Ids(s.GetProperty("items")) : [], Ids(route.GetProperty("purchaseOrder")), boots is 0 ? null : boots, [.. later]);
    }

    // 對應 web/js/ui/things.js 的 reliable()：至少一成的人這樣選，其中勝率最高；都不到一成就挑最多人用的
    static JsonElement? Reliable(JsonElement list)
    {
        var all = list.EnumerateArray().ToList();
        if (all.Count == 0) return null;
        var common = all.Where(x => x.Rate("pickRate") >= .1).ToList();
        return common.Count > 0 ? common.MaxBy(x => x.Rate("winRate")) : all.MaxBy(x => x.Rate("pickRate"));
    }

    static List<int> Ids(JsonElement list) => [.. list.EnumerateArray().Select(x => x.GetProperty("id").GetInt32())];
    static double Rate(this JsonElement row, string name) => row.GetProperty(name).GetDouble();
    static long Games(JsonElement row) => row.GetProperty("sampleCount").GetInt64();
    static string Key(JsonElement style) => style.GetProperty("key").GetString()!;
}
