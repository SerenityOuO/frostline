using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.Stats;

namespace Frostline.Tests;

// 手上的海克斯、身上的裝備，讓建議怎麼變。素材是艾希的兩份真檔裁小的：只留 12 張海克斯、30 件裝備，數字一個都沒改。
// 期望值是另外用 Python 照同一組公式算的，沒有參考 C# 的寫法。
// 真檔裡沒有的情況（任務海克斯、一定要買的那件……）用下面的小型假資料，只寫和那一題有關的，期望值用手就算得出來
public static partial class StatsTests
{
    const string Ashe = "all-champion-details-22.trimmed.json", AsheSingle = "all-champion-details-22-single-augments.trimmed.json";
    const int Mage = 2087, Loop = 1388, PureMage = 2018, Dual = 1225, Flurry = 2072, Spring = 1105; // 大法師、無限循環、純粹 - 法師、雙刀流、法術逬裂、溫泉加速
    static readonly int[] ThreeAp = [4628, 4005, 3118]; // 視界專注、帝王命令、惡意

    static JsonElement Raw(string file) => JsonDocument.Parse(Fixtures.Bytes("aramkit/" + file)).RootElement;
    static Dictionary<int, ItemInfo> Shop() => Raw("res-items.json").EnumerateObject().ToDictionary(x => int.Parse(x.Name), x => ItemInfo.Read(x.Value));

    static List<BuildAdvice> Builds(JsonElement details) => AdviceBuilder.ReadBuilds(details, Shop(), new Dictionary<string, string>());

    static Fit FitOf(string details, string? single) => FitOf(Raw(details), single is null ? null : Fixtures.Bytes("aramkit/" + single));
    static Fit FitOf(JsonElement details, byte[]? single) => Fit.Read(details, single, Shop());

    /// <summary>對局測試用的艾希：平常的建議、會怎麼跟著換。</summary>
    internal static (ChampionAdvice Advice, Fit Fit) AsheForGame()
    {
        var (details, names) = (Raw(Ashe), Raw("res-augments.json").EnumerateObject().ToDictionary(x => int.Parse(x.Name), x => x.Value));
        var augments = names.ToDictionary(x => x.Key, x => new AugmentInfo(x.Key, x.Value.GetProperty("name").GetString()!, x.Value.GetProperty("rarity").GetString()!, x.Value.GetProperty("icon").GetString()!));
        return (AdviceBuilder.Build(22, "艾希", "", augments, Shop(), new Dictionary<string, string>(), details, new(SiteData.FromAramkit(details, null, default), null, null), null).Advice, FitOf(Ashe, AsheSingle));
    }

    /// <summary>艾希的每一張由好到壞，不含手上的。</summary>
    static string Order(Fit fit, int[] held, int[] worn)
    {
        var all = Raw(Ashe).GetProperty("augments").GetProperty("all").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetInt32(), r => r.GetProperty("winRate").GetDouble());
        return string.Join(' ', all.Keys.Except(held).OrderByDescending(id => all[id] + fit.Extra(id, held, worn)));
    }

    /// <summary>核心|六格|已買|下一件</summary>
    static string Say(Outfit? outfit) => outfit is null ? "沒有" : $"{string.Join(',', outfit.Core)}|{string.Join(',', outfit.Items)}|{string.Join(',', outfit.Bought)}|{outfit.Next}";
    static string Core(Outfit? outfit) => string.Join(',', Check.NotNull(outfit).Core);

    /// <summary>照著「下一件」一件一件買到滿，烏莉特的法帽的材料湊齊就收走換成獎勵。中間出現過的核心、最後身上有什麼</summary>
    static (string Cores, string Worn) Walk(Fit fit, int[] held, params int[] worn)
    {
        var (body, cores, shown) = (worn.ToList(), new List<string>(), (Outfit?)null);
        for (var step = 0; step < 12; step++)
        {
            shown = Check.NotNull(fit.Choose(held, body, shown));
            if (cores.LastOrDefault() != Core(shown)) cores.Add(Core(shown));
            if (shown.Next is not { } next) return (string.Join(" → ", cores), string.Join(',', body));
            body.Add(next);
            if (held.Contains(Hat) && body.Contains(3089) && body.Contains(3157)) body = [.. body.Where(i => i is not (3089 or 3157)), 228002];
        }
        throw new CheckFailed("買了十二件還沒買完");
    }

    /// <summary>小型假資料裡的一套。</summary>
    /// <param name="Games">全部的人是一百萬場，拿了同一張海克斯的人是十萬場</param>
    /// <param name="Later">核心之後接什麼、多少比例的人這樣接、勝率</param>
    /// <param name="Held">拿了哪一張海克斯的人；0 是全部的人</param>
    /// <param name="Shop">排除聯動的那份寫的勝率，商店照它挑；沒寫的兩份一樣</param>
    /// <param name="Linked">拿了相關海克斯的人才這樣出，排除聯動的那份沒有</param>
    /// <param name="Boots">穿哪一雙；0 是不買鞋</param>
    internal sealed record Toy(string Key, int[] Core, double Rate, long Games, (int Item, double Share, double Rate)[]? Later = null, int Held = 0, double? Shop = null, bool Linked = false, int Boots = 3006);

    /// <summary>假的英雄。英雄、海克斯、裝備平常都是 50%，海克斯和裝備放在一起也不多不少；有寫的才不一樣。第一個流派裡勝率最高的就是平常該出的。</summary>
    /// <param name="augments">每張海克斯平常的勝率</param>
    /// <param name="bought">拿了這張的人，多少比例買這件、勝率</param>
    /// <param name="common">平常多少比例的人買這件，沒寫的是一成</param>
    static Fit Small(Toy[] sets, Dictionary<int, double> augments, (int Held, int Item, double Share, double Rate)[]? bought = null, Dictionary<int, double>? common = null)
    {
        const long everyone = 1_000_000, crowd = 100_000;
        static object Thing(int id) => new { id };
        static long Part(long all, double share) => (long)Math.Round(all * share);
        static object Row(int id, long all, double share, double rate) => new { id, sampleCount = Part(all, share), pickRate = share, winRate = rate };
        static object Choice(int id, long all, double share, double rate) => new { item = Thing(id), sampleCount = Part(all, share), pickRate = share, winRate = rate };
        object Builds(int held, long all, bool shop = false) => new
        {
            augmentId = held, sampleCount = all,
            archetypes = sets.Where(s => s.Held == held && !(shop && s.Linked)).GroupBy(s => s.Key).Select(style => new
            {
                key = style.Key, sampleCount = style.Sum(s => s.Games), pickRate = (double)style.Sum(s => s.Games) / all,
                profiles = style.Select(s => new
                {
                    sampleCount = s.Games, pickRate = (double)s.Games / style.Sum(x => x.Games), winRate = shop ? s.Shop ?? s.Rate : s.Rate, itemSet = s.Core.Select(Thing),
                    routes = new[]
                    {
                        new { sampleCount = s.Games, purchaseOrder = s.Core.Select(Thing), starters = Array.Empty<object>(), boots = s.Boots == 0 ? [] : new[] { Choice(s.Boots, s.Games, .9, .5) }, laterItems = (s.Later ?? []).Select(x => Choice(x.Item, s.Games, x.Share, x.Rate)) },
                    },
                }),
            }),
        };
        var items = sets.SelectMany(s => s.Core.Concat((s.Later ?? []).Select(x => x.Item))).Concat((bought ?? []).Select(x => x.Item)).Concat(sets.Select(s => s.Boots).Where(b => b != 0)).Append(3006).Distinct();
        var details = new
        {
            champion = new { stats = new { winRate = .5 } }, skills = Array.Empty<object>(),
            augments = new { all = augments.Select(a => Row(a.Key, everyone, .1, a.Value)) },
            items = new { unfiltered = new { all = items.Select(i => Row(i, everyone, common is not null && common.TryGetValue(i, out var share) ? share : .1, .5)) } },
            builds = new { filtered = Builds(0, everyone, shop: true), unfiltered = Builds(0, everyone) },
        };
        var single = new
        {
            items = augments.Keys.Select(a => new { augmentId = a, sampleCount = crowd, all = (bought ?? []).Where(x => x.Held == a).Select(x => Row(x.Item, crowd, x.Share, x.Rate)) }),
            builds = augments.Keys.Select(a => Builds(a, crowd)),
        };
        return FitOf(JsonSerializer.SerializeToElement(details), JsonSerializer.SerializeToUtf8Bytes(single));
    }

    const int Hat = 1156, Giant = 1195; // 烏莉特的法帽、巨人殺手
    // 雲陶狂箭、芮蘭颶風箭、衝擊火炮；後面接多明尼克的問候、海妖殺手、嗜血者。鞋子一律是狂戰士護脛 3006
    static readonly Toy Crit = new("crit", [3032, 3085, 3094], .52, 300_000, [(3036, .3, .5), (6672, .2, .5), (3072, .1, .5)]);
    // 惡意、帝王命令、視界專注
    static readonly Toy Magic = new("ap", [3118, 4005, 4628], .52, 200_000);

    [Test("跟著換：還沒選海克斯也沒買裝備時，每一張都不調；每個流派的出裝、勝率和商店裡那幾套一字不差，只差在同類的不會列兩件")]
    public static void FitEmpty()
    {
        foreach (var (file, single) in ((string, string?)[])[(Ashe, AsheSingle), ("champ157.json", "all-champion-details-157-single-augments.trimmed.json"),
            ("high-champion-details-157.json", null), ("all-champion-details-145.trimmed.json", null), ("all-champion-details-54-malphite-tank.json", null), ("all-champion-details-99-lux-mage.json", null)])
        {
            var (details, fit) = (Raw(file), FitOf(file, single));
            foreach (var augment in details.GetProperty("augments").GetProperty("all").EnumerateArray()) Check.Equal(0.0, fit.Extra(augment.GetProperty("id").GetInt32(), [], []), file);
            var (store, ways) = (Builds(details), fit.Ways([], []));
            foreach (var build in store)
            {
                IEnumerable<int> boots = build.Boots is { } id ? [id] : [];
                var six = new List<int>();
                foreach (var item in build.Core.Concat(boots).Concat(build.Later).Distinct()) if (six.Count < 6 && !six.Exists(i => OneOnly.Any(kind => kind.Contains(i) && kind.Contains(item)))) six.Add(item);
                var way = Check.NotNull(ways.SingleOrDefault(w => w.Key == build.Key));
                Check.Equal($"{string.Join(',', build.Core)}|{string.Join(',', six)}||{build.Core[0]}", Say(way), $"{file} {build.Key}");
                Check.Equal(build.WinRate, way.Rate!.Value, $"{file} {build.Key}");
            }
            Check.Equal(Say(ways.Single(w => w.Key == store[0].Key)), Say(fit.Choose([], [])), file);
            Check.Equal(store[0].Key, fit.Choose([], [])!.Key);
        }
        // 商店的名稱上寫「戰士 64.9%」，流派那一排也要是這一套、這個數字
        var yasuo = FitOf("champ157.json", "all-champion-details-157-single-augments.trimmed.json").Ways([], []).Single(w => w.Key == "bruiser");
        Check.Equal("123430,6333,3065 64.9", $"{Core(yasuo)} {100 * yasuo.Rate:0.0}", "殞落之祭、死亡之舞、振奮盔甲");
        var kaisa = FitOf("all-champion-details-145.trimmed.json", null).Ways([], []).Single(w => w.Key == "on_hit");
        Check.Equal("3087,4645,3115 48.1", $"{Core(kaisa)} {100 * kaisa.Rate:0.0}", "史提克彈簧刀、黯影之炎、納什之牙");
        Check.Equal("crit 3032,3085,3094", Say(Small([Crit with { Games = 900 }, Magic with { Games = 800 }], new() { [Mage] = .5 }).Ways([], [])), "很少人玩的英雄，商店那一套場數再少也要在");
        var ashe = FitOf(Ashe, AsheSingle);
        Check.Equal("2087 3131 1081 2072 1225 2018 1388 1206 1030 1105 1373 1205", Order(ashe, [], []));
        Check.Equal(Say(ashe.Choose([], [])), Say(ashe.Choose([], [], ashe.Choose([Mage], []))), "看錯的那張收回去之後，要回到平常那一套");
    }

    // 遊戲規定同一類只能買一件的，另外抄一份，不拿 Fit 自己的來對
    static readonly int[][] OneOnly = [[2510, 3078, 3100, 3508, 6662], [2525, 3003, 3053, 3156, 6673], [3074, 3748, 6631, 6698, 226668], [3068, 6664, 223069], [3102, 3814], [3033, 3036, 3071, 3302, 6694], [3135, 3137, 3302, 8010]];

    [Test("跟著換：艾希拿了大法師，合得來的無限循環、純粹 - 法師往前，靠普攻的往後；手上兩張都往同一邊時不直接相加")]
    public static void FitHeld()
    {
        var fit = FitOf(Ashe, AsheSingle);
        Check.Equal("1388 1030 2018 1373 2072 1105 1205 3131 1081 1225 1206", Order(fit, [Mage], []));

        Check.Near(.2293869, fit.Extra(Loop, [Mage], []), why: "一起拿過 7,211 場，差不多就是真實多贏的");
        Check.Near(.0274681, fit.Extra(1205, [Mage], []), why: "靈活轉換沒有一起拿的資料，從兩張會出的裝備推");
        Check.Near(-.0549894, fit.Extra(Dual, [Mage], []));
        Check.Near(.2304532, fit.Extra(Loop, [Mage, PureMage], []));
        Check.Near(-.0706222, fit.Extra(Dual, [PureMage, Mage, Mage], []), why: "順序和重複不影響");
        Check.Equal(fit.Extra(Loop, [Mage], []), fit.Extra(Mage, [Loop], []), "反過來也一樣");
    }

    [Test("跟著換：身上買了三件 AP，靠普攻的往後；鞋子、半成品、沒看過的不算；進化過的和六位數編號都認得")]
    public static void FitWorn()
    {
        var fit = FitOf(Ashe, AsheSingle);
        Check.Equal("2087 2072 2018 1388 1030 1105 1373 1205 3131 1225 1081 1206", Order(fit, [], ThreeAp));
        Check.Near(-.0696656, fit.Extra(Dual, [], ThreeAp));
        Check.Near(.0153373, fit.Extra(PureMage, [], ThreeAp));
        Check.Near(-.0574300, fit.Extra(Dual, [Mage], [4005]), why: "買了一件：裝備和手上的海克斯各看一半");
        Check.Near(.2199553, fit.Extra(Loop, [Mage], [4005]), why: "真的一起拿過多贏的，不因為買了裝備就少算");

        Check.Equal(0.0, fit.Extra(Dual, [], [3020]), "只有鞋子");
        Check.Equal(fit.Extra(Dual, [Mage], []), fit.Extra(Dual, [Mage], [3020, 1026, 2003, 999999]), "鞋子、半成品、藥水、沒看過的");
        Check.Equal(fit.Extra(Dual, [], ThreeAp), fit.Extra(Dual, [], [3118, 223118, 224005, 4628, 3020]), "大亂鬥的六位數編號是同一件，不重複算");
        Check.Near(.0317199, fit.Extra(PureMage, [], [3040]), why: "熾天使的擁抱是大天使之杖進化來的");
    }

    [Test("跟著換：拿了大法師出裝換成 AP 那套；買了的都留著，剩幾格才排幾件，標出下一件；照著買就不會變，買了別的就跟著它走")]
    public static void FitOutfit()
    {
        var fit = FitOf(Ashe, AsheSingle);
        Check.Equal("3032,3085,3031|3032,3085,3031,3008,6672,3036||3032", Say(fit.Choose([], [])));
        var shown = fit.Choose([Mage], []);
        Check.Equal("3118,4005,4628|3118,4005,4628,3115,3003,3089||3118", Say(shown));
        Check.Equal("3118,4005,4628|3118,4005,4628,3020,3115,3003|3118,3020|4005", Say(fit.Choose([Mage], [3118, 3020], shown)), "買了鞋子就放進來");
        Check.Equal("3118,4005,4628|3118,4005,4628,3020,3115,3003|3118,4005,4628,3020|3115", Say(fit.Choose([Mage], [3118, 3020, 4005, 4628], shown)), "核心買齊了接後續成裝");
        Check.Equal("3118,4005,4628|3118,4005,4628,3115,3003,3089|3118,4005,4628,3115,3003,3089|", Say(fit.Choose([Mage], [3118, 4005, 4628, 3040, 3089, 3115], shown)), "六件都買齊");
        Check.Equal("4005,3118,3089|4005,3118,3089,3020,3115,3003|4005,3118,3089,3020,3115,3003|", Say(fit.Choose([Mage], [3118, 4005, 3040, 3089, 3115, 3020], shown)), "六格滿了，不再叫人買");
        Check.Equal("3118,4005,2512|3118,4005,2512,3020,3115,3073|3118,2512,3020,3073|4005", Say(fit.Choose([Mage], [3118, 2512, 3073, 3020], shown)), "自己買了獵魔弩箭，換成也用得到它的那套；用不到的那件一樣佔一格，排在最後");

        Check.Equal("3032,3085,3031|3032,3085,3031,3008,6672,3302|3032|3085", Say(fit.Choose([Mage], [3032])), "已經買了雲陶狂箭才拿到大法師");
        Check.Equal("4005,3118,3089|4005,3118,3089,3115,4646,3003|3118|4005", Say(fit.Choose([], [3118])), "沒有海克斯，但是自己先買了惡意");
        Check.Equal("3032,3085,3031|3032,3085,3031,3020,6672,3036|3020|3032", Say(fit.Choose([], [3020])), "只買鞋子，那一套不變");
    }

    [Test("跟著換：場數少的那套看起來好不算數，場數夠多就看真實成績；後續成裝也照手上的海克斯重排")]
    public static void FitTrust()
    {
        var fit = FitOf(Ashe, AsheSingle);
        Check.Equal("3085,3032,3031|3085,3032,3031,3008,6672,3302||3085", Say(fit.Choose([1081], [])), "輕舞飛揚：殞落王者之劍那套場數少。拿了的人多半先買芮蘭颶風箭");
        Check.Equal("3118,4005,6696|3118,4005,6696,3003,3089,4629||3118", Say(fit.Choose([1205], [])), "靈活轉換：真實成績比從裝備推的好");
        Check.Equal("3115,4005,3118|3115,4005,3118,3089,3003,4645|3115|4005", Say(fit.Choose([PureMage], [3115])), "只有拿了純粹 - 法師的人常出的那套");
        Check.Equal("3085,3153,3032|3085,3153,3032,3008,3036,3031|3153,3032|3085", Say(fit.Choose([1081], [3153, 3032])));
        Check.Near(.5484098, fit.Styles(Mage, [], fit.Ways([], [])).Single().Rate, 1e-6, "大法師底下的真實成績，要和原始那份的平常勝率比；拿商店那份來比會少 0.06 個百分點");
    }

    [Test("跟著換：同類只能買一件的不會一起出現；和身上買的完全不搭的那套也不給")]
    public static void FitClash()
    {
        var fit = FitOf(Ashe, AsheSingle);
        // 單看勝率，臨界點和多明尼克的問候在這一套後面正好排第一和第二
        Check.Equal("3153,3085,3031|3153,3085,3031,3008,3302,3032|3153,3031|3085", Say(fit.Choose([Dual], [3153, 3031])));
        Check.Equal("3153,3085,3031|3153,3085,3031,3008,3036,3032|3153,3031,3036|3085", Say(fit.Choose([Dual], [3153, 3031, 3036])), "已經買了多明尼克的問候，就不再給臨界點");
        Check.Equal("4005,3118,3089|4005,3118,3089,3115,4646,3003|3115|4005", Say(fit.Choose([], [3115])), "先買了納什之牙，沒有人再接雲陶狂箭那套");

        // 拿掉海妖殺手，讓來源自己把兩件同類的排在一起：手上和身上都還沒有東西時也一樣要擋
        var json = JsonNode.Parse(Fixtures.Bytes("aramkit/" + Ashe))!;
        json["builds"]!["filtered"]!["archetypes"]![0]!["profiles"]![1]!["routes"]![0]!["laterItems"]!.AsArray().RemoveAt(0);
        var odd = FitOf(JsonDocument.Parse(json.ToJsonString()).RootElement, Fixtures.Bytes("aramkit/" + AsheSingle));
        Check.Equal("3032,3085,3031|3032,3085,3031,3008,3036,3153||3032", Say(odd.Choose([], [])));
        Check.Equal("3032,3085,3031|3032,3085,3031,3008,3036,3153|3032|3085", Say(odd.Choose([], [3032])));

        // 多明尼克的問候、致死宣告都沒有當過核心，資料裡看不出來不能一起買
        var both = Small([Crit with { Later = [(3036, .3, .5), (3033, .2, .5), (3072, .1, .5)] }], []);
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3036,3072||3032", Say(both.Choose([], [])));
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3033,3072|3033|3032", Say(both.Choose([], [3033])));

        // 多明尼克的問候、海妖殺手都是後面才買：來源不會寫它們有沒有一起買過，不能當成不搭
        var later = Small([Crit, new("crit", [3036, 3031, 3072], .45, 20_000)], []);
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3036,6672|3036|3032", Say(later.Choose([], [3036])));

        // 身上有巫妖之禍，常見的兩套都有同類的（三相之力、奪魄之鐮）：改推少人出、但是三件都買得了的那套
        var none = Small([new("crit", [3078, 3085, 3094], .52, 300_000), new("ap", [3508, 3118, 4005], .52, 200_000), new("ad", [3032, 3031, 3072], .5, 20_000)],
            new() { [Dual] = .5 }, [(Dual, 3100, .3, .5)], new() { [3100] = .02 });
        Check.Equal("3078,3085,3094", Core(none.Choose([], [])));
        Check.Equal("3032,3031,3072|3032,3031,3072,3006,3100|3100|3032", Say(none.Choose([], [3100])));
    }

    [Test("跟著換：任務海克斯先湊材料，平常比較多人買的先；湊齊換成獎勵就回到原本那三件，也不再叫人買材料")]
    public static void FitQuest()
    {
        const int Good = 2018; // 配死亡之帽特別好的一張
        // 做完的人材料已經變成獎勵，還留著材料的是沒做完的，勝率特別低
        (int, int, double, double)[] bought = [(Hat, 3089, .05, .3), (Hat, 3157, .05, .3), (Hat, 228002, .8, .6), (Good, 3089, .3, .6)];
        var fit = Small([Crit, new("crit", [3036, 3031, 3072], .45, 20_000)], new() { [Hat] = .55, [Good] = .5 }, bought, new() { [3157] = .2 });
        Check.Equal("3157,3089,3032|3157,3089,3032,3006,3085,3094||3157", Say(fit.Choose([Hat], [])));
        Check.Equal("3157,3089,3032|3157,3089,3032,3006,3085,3094|3157|3089", Say(fit.Choose([Hat], [3157])), "買了一件，該先買的三件不變");
        Check.Equal(("3157,3089,3032 → 3032,3085,3094", "228002,3032,3085,3094,3006,3036"), Walk(fit, [Hat]), "整場只有湊齊那一刻才換");
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3036,6672|3032,3085,3094,3006,3036|6672", Say(fit.Choose([Hat], [3032, 3085, 3094, 3006, 3036])), "只剩一格，湊不成就不叫人湊");

        Check.Equal(0.0, fit.Extra(Hat, [], [3157, 3089]), "還留著材料的人輸得多，不是材料不合");
        Check.True(fit.Extra(Good, [Hat], []) > .03, "拿了法帽的人幾乎都買過死亡之帽，只是收走了");

        // 原本那三件裡就有材料：做完了要跳過、往後補
        var magic = Small([new("ap", [3118, 3089, 4645], .52, 300_000, [(3157, .3, .5), (3135, .2, .5)])], new() { [Hat] = .55 });
        Check.Equal("3089,3157,3118|3089,3157,3118,3006,4645,3135||3089", Say(magic.Choose([Hat], [])));
        Check.Equal("3118,4645,3135|3118,4645,3135,3006,228002|228002|3118", Say(magic.Choose([Hat], [228002])));
        Check.Equal(("3089,3157,3118 → 3118,4645,3135", "228002,3118,4645,3135,3006"), Walk(magic, [Hat]));

        // 究極九頭蛇和步履破壞者同類：還在湊的時候就要避開有步履破壞者的那套，不要湊齊了才換
        const int Hydra = 2141;
        var smash = Small([new("bruiser", [6631, 3053, 3071], .52, 300_000), Crit with { Rate = .51, Games = 200_000 }], new() { [Hydra] = .5 });
        Check.Equal("6631,3053,3071", Core(smash.Choose([], [])));
        Check.Equal("3074,3748,6698|3074,3748,6698,3006,3032,3085||3074", Say(smash.Choose([Hydra], [])));
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3036,226668|226668|3032", Say(smash.Choose([Hydra], [226668])));
    }

    [Test("跟著換：核心排進了任務材料，也認得出畫面上是哪一套，差不多好就不換")]
    public static void FitShown()
    {
        // 惡意那套平常差 1 個百分點，大法師讓它好 2.4、溫泉加速再拉回 1：算起來只贏 0.4，已經在用就不換、還沒用就不換過去
        var fit = Small([Crit, Magic with { Rate = .51 }], new() { [Mage] = .5, [Spring] = .5, [Hat] = .5 }, [(Mage, 3118, .3, .53), (Mage, 4005, .3, .53), (Spring, 3118, .3, .475)]);
        Check.Equal("3032,3085,3094", Core(fit.Choose([Mage, Spring], [])));
        var shown = fit.Choose([Mage, Spring], [], fit.Choose([Mage], []));
        Check.Equal("3118,4005,4628", Core(shown));
        shown = fit.Choose([Mage, Spring, Hat], [], shown);
        Check.Equal("3089,3157,3118|3089,3157,3118,3006,4005,4628||3089", Say(shown));
        Check.Equal("3089,3157,3118|3089,3157,3118,3006,4005,4628|3089|3157", Say(fit.Choose([Mage, Spring, Hat], [3089], shown)));
    }

    [Test("跟著換：拿了就該買的那件一定排進來：多半先買的排最前面，多半後買的排在核心和鞋子之後；買的人沒有比較會贏就不推")]
    public static void FitMust()
    {
        const int Edge = 1336, Glass = 1318, Sheen = 1996, Popular = 1205; // 升級無盡之刃、升級中婭沙漏、升級閃耀劍、大家都買同一件但沒有比較好的
        var fit = Small(
            [
                Crit with { Later = [.. Crit.Later!, (3031, .05, .5)] }, new("crit", [3031, 3032, 3072], .56, 900, Held: Edge), new("bruiser", [3078, 3032, 3085], .58, 900, Held: Sheen),
                Crit with { Rate = .57, Games = 50_000, Later = [(3157, .6, .5)], Held = Glass },
            ],
            new() { [Edge] = .55, [Glass] = .55, [Sheen] = .55, [Popular] = .5 },
            [
                (Edge, 3031, .8, .56), (Glass, 3157, .7, .56), (Popular, 3153, .9, .48),
                (Sheen, 3100, .3, .55), (Sheen, 3078, .2, .58), (Sheen, 3508, .05, .7), // 各買各的，沒有一件過半；奪魄之鐮太少人買，不算
            ],
            new() { [3100] = .02, [3078] = .02, [3508] = .02 });
        Check.Equal("3031,3032,3085|3031,3032,3085,3006,3094,3036||3031", Say(fit.Choose([Edge], [])));
        Check.Equal(("3031,3032,3085", "3031,3032,3085,3006,3094,3036"), Walk(fit, [Edge]), "買之前和買之後推的一樣");
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3157,3036||3032", Say(fit.Choose([Glass], [])));
        Check.Equal("3078,3032,3085", Core(fit.Choose([Sheen], [])));
        Check.Equal("3031,3032,3085|3031,3032,3085,3006,3094,3157||3031", Say(fit.Choose([Edge, Glass], [])));
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3036,3508|3508|3032", Say(fit.Choose([Sheen], [3508])), "已經有一件同類的，買不了就不推");
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3036,6672||3032", Say(fit.Choose([Popular], [])));
    }

    [Test("跟著換：平常沒有列的那套，從海克斯底下的成績推回去再加回來，要和真的成績差不多")]
    public static void FitGuess()
    {
        // 惡意那套只有拿大法師的人才出，10,000 場、70%。大法師自己多贏 10 個百分點，配這三件又多贏 6 個，不能再加一次
        var fit = Small([Crit, Magic with { Rate = .7, Games = 10_000, Held = Mage }], new() { [Mage] = .6 }, [(Mage, 3118, .3, .65), (Mage, 4005, .3, .65), (Mage, 4628, .3, .65)]);
        var magic = fit.Choose([Mage], [])!;
        Check.Equal("3118,4005,4628", Core(magic));
        Check.Near(.7, magic.Rate!.Value, .005);
    }

    [Test("跟著換：後續成裝照來源的順序，少人買的那件勝率再高也不會自己跳到前面；手上的海克斯真的合才往前")]
    public static void FitLater()
    {
        const int Weak = 2072, Strong = 1081; // 和海妖殺手只合一點點的、和嗜血者很合的
        var fit = Small([Crit with { Later = [(3036, .3, .52), (6672, .2, .51), (3072, .05, .6)] }], new() { [Weak] = .5, [Strong] = .5 }, [(Weak, 6672, .3, .505), (Strong, 3072, .3, .58)]);
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3036,6672||3032", Say(fit.Choose([Weak], [])));
        Check.Equal("3032,3085,3094|3032,3085,3094,3006,3072,3036||3032", Say(fit.Choose([Strong], [])));
    }

    [Test("跟著換：自己先買了別套的裝備，少人出但用得到它的那套也拿來比；差太多還是推原本的。加里歐拿巨人殺手、先買黎安卓的折磨")]
    public static void FitFollow()
    {
        // 雄心之鋼、好戰者鎧甲、峽谷製造者；全部的人只有 0.8% 出黯影之炎、黎安卓的折磨、死亡之帽，其中一點點人後面才接坦克裝。走法術的多半出雷霆風暴那套
        Fit Galio(double magic = .55, double other = .5, long rest = 20_000) => Small(
            [
                new("tank", [3084, 3083, 4633], .56, 300_000, [(2502, .5, .5), (3065, .3, .5)]), new("tank", [2502, 3084, 3083], other, 120_000, [(3065, .3, .5)]),
                new("ap", [4645, 6653, 3089], magic, 8_000, [(3135, .3, .5), (3084, .01, .5), (3083, .01, .5), (4633, .01, .5), (2502, .01, .5)]),
                new("ap", [4646, 4645, 3089], .5, rest),
            ], new() { [Giant] = .55 });
        Check.Equal("3084,3083,4633", Core(Galio().Choose([Giant], [])));
        Check.Equal("4645,6653,3089|4645,6653,3089,3006,3135|6653|4645", Say(Galio().Choose([Giant], [6653])));
        Check.Equal("4645,6653,3089", Walk(Galio(), [Giant], 6653).Cores);
        Check.Equal("3084,3083,4633", Core(Galio(magic: .47).Choose([Giant], [6653])), "差 9 個百分點，寧可浪費一件");
        Check.Equal("3084,3083,4633", Core(Galio(rest: 1_900).Choose([Giant], [6653])), "走法術的加起來不到 1 萬場，買了它的裝備也不推");
        // 無盡絕望在原本那套是後面才買的，只算浪費一半
        Check.Equal("3084,3083,4633", Core(Galio(other: .5).Choose([Giant], [2502])));
        Check.Equal("2502,3084,3083", Core(Galio(other: .535).Choose([Giant], [2502])));

        // 換了一套，用得到身上哪些也跟著變：第一次就要挑到底，不能同樣的情況再算一次又變
        // 中婭沙漏：現在這套和少人出的那套都是後面才買，中間那套幾乎沒人買
        var chain = Small([Crit with { Later = [(3157, .3, .5)] }, Magic with { Later = [(3157, .01, .5)] }, new("ap", [3118, 4005, 4645], .52, 5_000, [(3157, .3, .5)])],
            new() { [Mage] = .5 }, [(Mage, 3118, .3, .6), (Mage, 4005, .3, .6), (Mage, 4628, .3, .6), (Mage, 4645, .3, .58)]);
        var first = chain.Choose([Mage], [3157]);
        Check.Equal("3118,4005,4645", Core(first));
        Check.Equal(Say(first), Say(chain.Choose([Mage], [3157], first)));
    }

    [Test("跟著換：照某一套買了之後，海克斯看它和那一套合不合，高低和卡片上那一派的勝率一樣；真的成績只算一次")]
    public static void FitRoute()
    {
        // 出 AP 時無限循環很差、出坦克時很好；出 AP 的 8,000 場真的更差
        var fit = Small(
            [
                new("ap", [4645, 6653, 3089], .52, 300_000, [(3135, .3, .5)]), new("tank", [3084, 3083, 2502], .52, 250_000),
                new("ap", [4645, 6653, 3089], .50, 8_000, Held: Loop),
            ], new() { [Loop] = .58, [Mage] = .57, [Giant] = .55 },
            [(Loop, 4645, .3, .53), (Loop, 6653, .3, .53), (Loop, 3089, .3, .53), (Loop, 3084, .3, .63), (Loop, 3083, .3, .63), (Loop, 2502, .3, .63), (Giant, 6653, .3, .57), (Giant, 3118, .3, .5)]);
        var (magic, tank) = (fit.Choose([], [6653]), fit.Choose([], [3084]));
        Check.Equal("4645,6653,3089 3084,3083,2502", $"{Core(magic)} {Core(tank)}");
        // 從裝備推是 −5.94，真的是 −10；8,000 場各信一半
        Check.Near(-.0797, fit.Extra(Loop, [], [6653], magic), .0001);
        Check.Near(.0594, fit.Extra(Loop, [], [3084], tank), .0001);
        Check.Near(-.0495, fit.Extra(Loop, [], [6653]), .0001, "沒說現在是哪一套，就只看身上有的");
        foreach (var worn in (int[][])[[], [3006], [3084]]) Check.Equal(fit.Extra(Loop, [Mage], worn), fit.Extra(Loop, [Mage], worn, magic), "還沒買、只買鞋子、買的和這一套無關");
        Check.True(fit.Extra(Loop, [], [6653, 3084], magic) > fit.Extra(Loop, [], [6653], magic), "身上多買的也要算");

        // 評級的高低，要和卡片上現在這一派的勝率一樣
        var (ashe, rates) = (FitOf(Ashe, AsheSingle), Raw(Ashe).GetProperty("augments").GetProperty("all").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetInt32(), r => r.GetProperty("winRate").GetDouble()));
        foreach (var (held, worn) in ((int[], int[])[])[([], [3118]), ([Mage], [3118]), ([Mage, PureMage], [4005, 3118]), ([Spring], [3032, 3085])])
        {
            var now = ashe.Choose(held, worn)!;
            var ways = ashe.Ways(held, worn, now);
            var cards = rates.Keys.Except(held).Select(id => (Id: id, Card: ashe.Styles(id, held, ways).FirstOrDefault(s => s.Key == now.Key).Rate)).Where(x => x.Card > 0).ToList();
            Check.True(cards.Count > 5, $"{now.Key} 只有 {cards.Count} 張");
            Check.Equal(string.Join(' ', cards.OrderByDescending(x => x.Card).Select(x => x.Id)), string.Join(' ', cards.OrderByDescending(x => rates[x.Id] + ashe.Extra(x.Id, held, worn, now)).Select(x => x.Id)), $"手上 {string.Join(',', held)}");
        }
    }

    [Test("跟著換：每一排的勝率含海克斯自己的強弱，手上是空的就是平常；卡片上寫多少，選下去那一排就是多少")]
    public static void FitRate()
    {
        var ashe = FitOf(Ashe, AsheSingle);
        var ways = ashe.Ways([Mage], []);
        Check.True(ashe.Styles(Loop, [Mage], ways).First(s => s.Key == "ap").Rate is > .7 and < .85, "大法師和無限循環一起拿，真的是 80.3%");
        // 三張都很合的，直接加百分點會喊到 97%，換個順序又只剩 89%
        double Three(params int[] held) => ashe.Choose(held, [])!.Rate!.Value;
        Check.True(Three(Mage, Loop, PureMage) is > .8 and < .9, $"{Three(Mage, Loop, PureMage)}");
        Check.Near(Three(Mage, Loop, PureMage), Three(Loop, PureMage, Mage), .02, "拿的順序不同，差不多要一樣");
        var checks = 0;
        foreach (var augment in (int[])[3131, 1081, Flurry, Dual, PureMage, Loop, 1206, 1030, Spring, 1373, 1205])
        {
            var cards = ashe.Styles(augment, [Mage], ways).ToDictionary(s => s.Key, s => s.Rate);
            // 這三件都買齊了就不會換，所以一定是同一套
            foreach (var way in ways.Where(w => cards.ContainsKey(w.Key))) { Check.Near(cards[way.Key], ashe.Choose([Mage, augment], way.Core, way)!.Rate!.Value, 1e-9); checks++; }
        }
        Check.True(checks > 10, $"只比了 {checks} 個");

        // 比平均好 6 個百分點、和兩套都只差一點點的海克斯：每一排都要往上
        var toy = Small([Crit, Magic, new("tank", [3084, 3083, 2502], .5, 9_900)], new() { [Giant] = .56, [Hat] = .5 }, [(Giant, 3032, .3, .55), (Giant, 3118, .3, .55)]);
        var (before, after) = (toy.Ways([], []), toy.Ways([Giant], []));
        Check.Equal("crit ap", string.Join(' ', before.Select(w => w.Key)), "整派不到 1 萬場的不列");
        foreach (var way in after) Check.True(way.Rate > before.First(w => w.Key == way.Key).Rate + .05, way.Key);
    }

    [Test("跟著換：每個流派各給一套，勝率高的在前，現在推的那一套一定在裡面")]
    public static void FitWays()
    {
        const int Tank = 1353; // 坦克引擎
        // 芮蘭颶風箭那一派有兩套；坦克、AD 平常沒有列，只看得到拿坦克引擎的人出：坦克加起來滿 1 萬場才列，用最多人出的那一套
        var fit = Small(
            [
                Crit, Crit with { Core = [3032, 3085, 3031], Rate = .53, Games = 20_000, Shop = .5 }, Magic with { Rate = .55 },
                new("tank", [3084, 3083, 2502], .6, 4_900, Held: Tank), new("tank", [3084, 3083, 4401], .7, 1_200, Held: Tank), new("tank", [3084, 3083, 3143], .5, 4_000, Held: Tank), new("tank", [3084, 3083, 3065], .9, 900, Held: Mage),
                new("ad", [3074, 3072, 3031], .6, 9_900, Held: Tank),
            ], new() { [Tank] = .52, [Mage] = .5 }, [(Tank, 3084, .3, .57), (Tank, 3083, .3, .57)]);
        Check.Equal("ap 3118,4005,4628｜crit 3032,3085,3094", Say(fit.Ways([], [])), "暴擊那一派有一套平常就比較好，但不是手上的海克斯造成的，不換");
        Check.Equal("ap 3118,4005,4628｜crit 3032,3085,3094", Say(fit.Ways([Mage], [])), "拿了這張的人只有 900 場走坦克");
        var held = fit.Ways([Tank], []);
        Check.Equal("tank 3084,3083,2502｜ap 3118,4005,4628｜crit 3032,3085,3094", Say([.. held.OrderByDescending(w => w.Rate)]));
        Check.Equal(string.Join(' ', held.Select(w => w.Key)), string.Join(' ', held.OrderByDescending(w => w.Rate).Select(w => w.Key)));
        foreach (var worn in (int[][])[[], [3118], [3032, 3031], [3084]])
        {
            var now = fit.Choose([Tank], worn);
            Check.True(fit.Ways([Tank], worn).Any(w => Say(w) == Say(now)), string.Join(',', worn));
        }
    }

    [Test("跟著換：選牌時標出這張是哪幾派的牌。艾希的大法師只有法術、雙刀流只有暴擊，縮小引擎兩派都行，法術逬裂走暴擊也有勝率但不適合")]
    public static void FitKinds()
    {
        const int Tank = 1353, Hop = 1081; // 坦克引擎、輕舞飛揚
        var ashe = FitOf(Ashe, AsheSingle);
        foreach (var (augment, kinds) in ((int, string)[])[(Mage, "ap*"), (1030, "ap*"), (PureMage, "ap*"), (1205, "ap*"), (Dual, "crit*"), (3131, "crit*"), (1373, "crit* ap*"), (Flurry, "crit ap*"), (Spring, "crit* ap")])
            Check.Equal(kinds, Kinds(ashe, augment, [], ashe.Ways([], [])), $"{augment}");

        // 三件各自有多少人買，看中間那個：大法師的人都買惡意、帝王命令，只是很少買到第三件。坦克只有 2% 的人玩、商店沒有，拿了巨人殺手的人才常走
        var fit = Small(
            [
                Crit, Magic with { Rate = .5 }, new("tank", [3084, 3083, 2502], .5, 20_000), new("tank", [3084, 3083, 2502], .5, 10_000, Held: Giant),
            ], new() { [Mage] = .5, [Dual] = .5, [Spring] = .5, [Flurry] = .5, [Loop] = .5, [Tank] = .5, [Giant] = .5 },
            [
                (Mage, 3118, .4, .5), (Mage, 4005, .3, .5), (Mage, 4628, .0005, .5), .. Buy(Mage, .01, 3032, 3085, 3094),
                .. Buy(Dual, .3, 3032, 3085, 3094), .. Buy(Dual, .01, 3118, 4005, 4628),
                .. Buy(Spring, .3, 3032, 3085, 3094, 3118, 4628), (Spring, 4005, .3, .56),
                .. Buy(Flurry, .3, 3032, 3085, 3094, 3118, 4628), (Flurry, 4005, .3, .54),
                .. Buy(Loop, .3, 3085, 3094, 3118, 4005, 4628), (Loop, 3032, .3, .52),
                .. Buy(Tank, .3, 3084, 3083, 2502), .. Buy(Tank, .0005, 3032, 3085, 3094, 3118, 4005, 4628),
            ]);
        var ways = fit.Ways([], []);
        Check.Equal("crit ap tank", string.Join(' ', ways.Select(w => w.Key)));
        Check.Equal("ap 30000", string.Join(' ', fit.Styles(Mage, [], ways).Select(s => $"{s.Key} {s.Games}")), "這張走暴擊的只有走法術的三十分之一，不列");
        Check.Equal("crit*", Kinds(fit, Dual, [], ways));
        Check.Equal("crit ap*", Kinds(fit, Spring, [], ways), "走法術多合 2.4 個百分點，勝率也比較高");
        Check.Equal("crit* ap*", Kinds(fit, Flurry, [], ways), "走法術多合 1.6 個百分點，但走暴擊還是比較會贏");
        Check.Equal("crit* ap*", Kinds(fit, Loop, [], ways), "兩派差不到 1 個百分點");
        // 走法術平常就少贏 5 個百分點，拿哪一張都是走暴擊勝率比較高
        var weak = Small([Crit, Magic with { Rate = .47 }], new() { [Spring] = .5, [Loop] = .5 },
            [.. Buy(Spring, .3, 3032, 3085, 3094, 3118, 4628), (Spring, 4005, .3, .55), .. Buy(Loop, .3, 3032, 3085, 3094, 3118, 4628), (Loop, 4005, .3, .58)]);
        Check.Equal("crit* ap*", Kinds(weak, Spring, [], weak.Ways([], [])), "走法術多合 2 個百分點，走暴擊勝率還是比較高，兩派都行");
        Check.Equal("crit ap*", Kinds(weak, Loop, [], weak.Ways([], [])), "走法術多合 3 個百分點，就是法術的牌，走暴擊勝率比較高只是因為平常就高");
        Check.Equal("", Kinds(fit, Tank, [], ways), "走商店那兩派的都不到 100 場，整張不列");
        Check.Equal("tank*", Kinds(fit, Tank, [Giant], fit.Ways([Giant], [])), "手上那張的人常走坦克，就算一派");
        Check.Equal("tank", fit.Choose([], [3084, 3083])!.Key);
        Check.Equal("tank*", Kinds(fit, Tank, [], fit.Ways([], [3084, 3083])), "現在推的就是坦克");
        Check.Equal("", Kinds(fit, 1, [], ways), "沒看過的海克斯");

        // 小眾的那一派沒幾場，碰巧幾乎都拿這張：不能拿它當標準，不然正常的兩派都不見了
        var rare = Small([Crit, Magic, new("tank", [3084, 3083, 2502], .5, 20_000)], new() { [Dual] = .5, [Mage] = .5, [Hop] = .5 },
            [.. Buy(Dual, .3, 3032, 3085, 3094), .. Buy(Mage, .3, 3118, 4005, 4628), .. Buy(Hop, .01, 3032, 3085, 3094, 3118, 4005, 4628), .. Buy(Hop, .002, 3084, 3083, 2502)]);
        Check.Equal("ap crit tank", string.Join(' ', rare.Styles(Hop, [], rare.Ways([], [3084, 3083])).Select(s => s.Key).Order()));

        // 烏莉特的法帽做完，死亡之帽、中婭沙漏就被收走了，要看獎勵有多少人拿到
        var quest = Small([Crit, Magic with { Core = [6655, 3089, 3157] }], new() { [Hat] = .5, [Dual] = .5 }, [(Hat, 228002, .3, .6), .. Buy(Hat, .0005, 6655, 3089, 3157), .. Buy(Dual, .3, 3032, 3085, 3094)]);
        Check.Equal("ap*", Kinds(quest, Hat, [], quest.Ways([], [])));

        static string Kinds(Fit fit, int augment, int[] held, IReadOnlyList<Outfit> ways) => string.Join(' ', fit.Styles(augment, held, ways).Select(s => s.Key + (s.Fits ? "*" : "")));
        static IEnumerable<(int, int, double, double)> Buy(int held, double share, params int[] items) => items.Select(i => (held, i, share, .5));
    }

    [Test("跟著換：商店只寫得出一派的英雄，平常夠多人走的另外兩派也看，才分得出哪張是哪一派的；人太少的、第三名以後的不看，商店有兩派以上的照商店")]
    public static void FitOthers()
    {
        int[] bruiser = [6631, 3053, 3071], ad = [3074, 3072, 3031], tank = [3084, 3083, 2502];
        Toy few = Magic with { Games = 20_000 }, some = new("tank", tank, .5, 17_000);
        (int, int, double, double)[] bought = [.. Buy(Loop, .3, [3032, 3085, 3094, 3118, 4005, 4628, .. tank, .. bruiser, .. ad]), .. Buy(Dual, .3, 3032, 3085, 3094), .. Buy(Dual, .001, [3118, 4005, 4628, .. tank])];
        Dictionary<int, double> cards = new() { [Loop] = .5, [Dual] = .5 };
        var fit = Small([Crit, few, some, new("bruiser", bruiser, .5, 16_000), new("ad", ad, .5, 14_000)], cards, bought);
        Check.Equal("ad ap bruiser crit tank", Sorted(fit.Ways([], []).Select(w => w.Key)), "出裝那邊整派滿 1 萬場就列");
        Check.Equal("ap* crit* tank*", Seen(fit, Loop), "再補最多人走的兩派");
        Check.Equal("crit*", Seen(fit, Dual), "這張只有走暴擊的人在拿");
        Check.Equal("crit*", Seen(Small([Crit, few with { Games = 14_000 }], cards, bought), Loop), "平常走的人不到 1.5%");
        Check.Equal("ap* crit*", Seen(Small([Crit, Magic, some], cards, bought), Loop), "商店已經有兩派");

        static string Sorted(IEnumerable<string> all) => string.Join(' ', all.Order());
        static string Seen(Fit fit, int augment) => Sorted(fit.Styles(augment, [], fit.Ways([], [])).Select(s => s.Key + (s.Fits ? "*" : "")));
        static IEnumerable<(int, int, double, double)> Buy(int held, double share, params int[] items) => items.Select(i => (held, i, share, .5));
    }

    [Test("跟著換：每一派各自挑。平常是商店那一套，手上的海克斯讓別套好 1 個百分點才換，換了之後要再好 1 點才再換")]
    public static void FitOwn()
    {
        // 法術那一派：商店那套（惡意、帝王命令、視界專注），另外兩套平常勝率比較高，商店看的那份卻比較低
        int[] hat = [3118, 4628, 3089], staff = [3118, 4628, 3135];
        var fit = Small(
            [
                Crit, Magic with { Shop = .526 }, Magic with { Core = hat, Rate = .55, Games = 60_000, Shop = .5 }, Magic with { Core = staff, Rate = .555, Games = 60_000, Shop = .5 },
                new("tank", [3084, 3083, 2502], .48, 20_000), new("tank", [3084, 3083, 3065], .51, 10_000, Shop: .49), new("tank", [3084, 3083, 4401], .56, 9_000), new("tank", [3084, 3083, 3143], .57, 11_000, Linked: true),
                new("bruiser", [6631, 3053, 3071], .47, 12_000, Linked: true), new("ad", [3074, 3072, 3031], .6, 9_900),
            ], new() { [Giant] = .5, [Spring] = .5, [Mage] = .5 },
            // 兩張都讓暴擊那套好最多，所以推的一直是暴擊。溫泉加速讓死亡之帽那套好 1.2 點；巨人殺手讓死亡之帽那套再好 2.4、虛空之杖那套好 3.6；大法師只讓死亡之帽那套好 0.8
            [(Spring, 3032, .3, .55), (Spring, 3089, .3, .53), (Giant, 3032, .3, .58), (Giant, 3089, .3, .56), (Giant, 3135, .3, .59), (Mage, 3089, .3, .52)]);
        Check.Equal("ap 3118,4005,4628｜crit 3032,3085,3094｜tank 3084,3083,3065｜bruiser 6631,3053,3071", Say(fit.Ways([], [])), "商店沒有的坦克用滿 1 萬場裡勝率最高的；整派不到 1 萬場的不列");
        Check.Equal("0.526 0.52 0.49 0.47", string.Join(' ', fit.Ways([], []).Select(w => w.Rate)), "每一排都寫排除聯動那份的勝率，那份沒有這一派才看全部的對局");
        Check.Equal("3118,4005,4628", Ap([Mage]), "只好 0.8 個百分點");
        Check.Near(.526, fit.Ways([Mage], []).Single(w => w.Key == "ap").Rate!.Value, 1e-9, "這張和這一套不多不少，還是商店那個數字");
        Check.Equal("3118,4628,3089", Ap([Spring]));
        Check.Equal("3118,4628,3135", Ap([Spring, Giant]), "從頭挑的話，虛空之杖那套好 0.5 個百分點");
        Check.Equal("3118,4628,3089", Ap([Spring, Giant], fit.Ways([Spring], [])), "已經換成死亡之帽那套，好不到 1 個百分點就不換");
        Check.Equal("3118,4005,4628", Ap([], fit.Ways([Spring], [])), "看錯的那張收回去之後，要回到商店那一套");
        Check.Equal("crit", string.Join(' ', ((int[][])[[], [Mage], [Spring], [Spring, Giant]]).Select(held => fit.Choose(held, [])!.Key).Distinct()));

        string Ap(int[] held, IReadOnlyList<Outfit>? before = null) => Core(fit.Ways(held, [], null, before).Single(w => w.Key == "ap"));
    }

    [Test("跟著換：沒滿 1 萬場的不會寫得比推的還高。卡特蓮娜買了海妖殺手，戰士那一排不換成只有幾千場的那套；雷尼克頓的穿甲只有幾千場就不列")]
    public static void FitFew()
    {
        // 海妖殺手、殞落王者之劍、臨界點；戰士平常出雄心之鋼那套，用得到海妖殺手的那一套勝率高、場數少
        Fit Kata(long few) => Small(
            [
                new("on_hit", [6672, 3153, 3302], .52, 300_000), new("bruiser", [3084, 3153, 3748], .46, 20_000), new("bruiser", [6672, 2512, 6333], .58, few),
                new("lethality", [6696, 6699, 6333], .54, 6_600), new("lethality", [6696, 6676, 6333], .46, 4_800), new("ap", [3100, 4645, 3089], .5, 6_600), new("ap", [4646, 4645, 3089], .46, 4_800),
            ], new() { [Giant] = .5 });
        var fit = Kata(9_000);
        Check.Equal("on_hit 6672,3153,3302｜ap 3100,4645,3089｜bruiser 3084,3153,3748", Say(fit.Ways([], [])), "兩派都沒滿 1 萬場：穿甲寫得比推的高，不列；法術比較低，照列");
        Check.Equal("on_hit 6672,3153,3302｜ap 3100,4645,3089｜bruiser 3084,3153,3748", Say(fit.Ways([], [6672])), "戰士那一排還是平常那一套");
        Check.Equal("bruiser 6672,2512,6333｜on_hit 6672,3153,3302｜ap 3100,4645,3089", Say(Kata(10_000).Ways([], [6672])), "滿 1 萬場就跟著換");
        // 自己真的買了那一套的兩件，推的就是它，不看有沒有滿 1 萬場
        var mine = fit.Ways([], [6672, 2512]);
        Check.Equal("6672,2512,6333", Core(mine.Single(w => w.Key == "bruiser")));
        Check.Equal(Core(fit.Choose([], [6672, 2512])), Core(mine[0]));
        Check.Equal("3084,3153,3748", Core(fit.Ways([], [6672], null, mine).Single(w => w.Key == "bruiser")), "不推它了，那一排也要換回來");

        // 場數少的英雄：暴擊有 5.4% 的人走，寫進商店了，一套都沒滿 1 萬場也要列，不然商店有、這裡卻沒有
        var small = Small([new("on_hit", [6672, 3153, 3302], .52, 300_000), .. new[] { 3031, 3036, 3046, 3072, 3085, 3094 }.Select(i => new Toy("crit", [3032, 6673, i], .55, 9_000))], new() { [Giant] = .5 });
        Check.Equal("crit 3032,6673,3031｜on_hit 6672,3153,3302", Say(small.Ways([], [])));
    }

    static string Say(IReadOnlyList<Outfit> ways) => string.Join('｜', ways.Select(w => $"{w.Key} {Core(w)}"));

    [Test("跟著換：差不到 1 個百分點就維持原本那套；平常就比較好、不是手上的海克斯造成的也不換")]
    public static void FitSteady()
    {
        var fit = FitOf(Ashe, AsheSingle);
        var ap = fit.Choose([Flurry], []);
        Check.Equal("3118,4005,4628", Core(ap));
        Check.Equal("3032,3085,3031", Core(fit.Choose([Flurry, Spring], [])), "最好的那套只好 0.8 個百分點");
        Check.Equal("3118,4005,4628", Core(fit.Choose([Flurry, Spring], [], ap)), "畫面上已經是這套，別套只好 0.5 個百分點");

        // 讓公理弧刃那套不管拿什麼都多贏 9 個百分點，只有商店看的那份看不出來：平常不會因此換過去，拿了大法師才換
        var better = FitOf(JsonDocument.Parse(Raise(Ashe)).RootElement, Encoding.UTF8.GetBytes(Raise(AsheSingle)));
        Check.Equal("3032,3085,3031", Core(better.Choose([Spring], [])));
        Check.Equal("3118,4005,6696", Core(better.Choose([Mage], [])));

        static string Raise(string file)
        {
            var json = JsonNode.Parse(Fixtures.Bytes("aramkit/" + file))!;
            Look(json["builds"] is JsonObject everyone ? everyone["unfiltered"] : json["builds"]);
            return json.ToJsonString();
        }
        static void Look(JsonNode? node)
        {
            if (node is JsonArray list) foreach (var one in list) Look(one);
            if (node is not JsonObject row) return;
            if (row["itemSet"] is JsonArray set && string.Join(',', set.Select(x => (int)x!["id"]!).Order()) == "3118,4005,6696") row["winRate"] = (double)row["winRate"]! + .09;
            foreach (var (_, child) in row) Look(child);
        }
    }

    [Test("跟著換：說得出身上哪幾件是這一套用不到的。核心、後面接的、鞋子、半成品、起手裝、任務獎勵都不算；該湊的材料、該配的那件也不算；統計裡沒有的成裝一樣認得；進化過的寫進化前的編號")]
    public static void FitOdd()
    {
        var fit = Small([Crit, Magic], new() { [1] = .5, [Hat] = .5 });
        var crit = Check.NotNull(fit.Choose([], []));
        string Odd(int[] held, params int[] worn) => string.Join(',', fit.Odd(held, worn, crit));
        Check.Equal("", Odd([]), "身上是空的");
        Check.Equal("", Odd([], 3032, 3036, 3006, 3020, 1038, 3177, 228002, 2003), "核心、後面接的、鞋子、半成品、起手裝、任務獎勵、藥水");
        Check.Equal("3118", Odd([], 3032, 3118), "別套的核心");
        Check.Equal("2503,3084", Odd([], 2503, 3032, 3084), "統計裡沒有的成裝");
        Check.Equal("126697", Odd([], 126697), "大亂鬥自己的編號");
        Check.Equal("3089", Odd([], 3089), "手上沒有烏莉特的法帽");
        Check.Equal("", Odd([Hat], 3089, 3157), "任務要湊的材料");
        Check.Equal(0, fit.Odd([], [3118], crit with { From = null }).Count, "認不出是哪一套");

        var must = Small([Crit, Magic], new() { [1] = .55 }, [(1, 3118, .9, .6)]);
        var plain = Check.NotNull(must.Choose([], []));
        Check.Equal(("3118", ""), (string.Join(',', must.Odd([], [3118], plain)), string.Join(',', must.Odd([1], [3118], plain))), "拿了海克斯就該配的那件");

        var tear = Small([Crit, new("ap", [3003, 4005, 4628], .52, 200_000)], new() { [1] = .5 });
        var usual = Check.NotNull(tear.Choose([], []));
        Check.Equal("3003", string.Join(',', tear.Odd([], [3040], usual)), "大天使之杖疊滿，還是同一件");
    }

    [Test("跟著換：資料缺一塊就照原本的，不丟例外")]
    public static void FitMissing()
    {
        // 沒有大檔：只剩兩張一起拿的真實成績
        var fit = FitOf(Ashe, null);
        foreach (var (id, extra) in ((int, double)[])[(Loop, .2284939), (1030, .1731265), (PureMage, .1417925), (1373, .1008297), (Flurry, -.0123611)]) Check.Near(extra, fit.Extra(id, [Mage], []), why: $"大法師＋{id}");
        Check.Equal(0.0, fit.Extra(Dual, [Mage], ThreeAp));
        Check.Equal(Say(fit.Choose([], [])), Say(fit.Choose([Mage], [])));
        var few = JsonNode.Parse(Fixtures.Bytes("aramkit/" + Ashe))!;
        foreach (var pair in few["augmentCombinations"]!.AsArray()) pair!["sampleCount"] = 999;
        Check.Equal(0.0, FitOf(JsonDocument.Parse(few.ToJsonString()).RootElement, null).Extra(Loop, [Mage], []), "不到 1000 場的不看");

        // 手上那張、或眼前那張，這位英雄沒有資料
        var full = FitOf(Ashe, AsheSingle);
        Check.Equal(0.0, full.Extra(1, [Mage], ThreeAp));
        Check.Equal(full.Extra(Loop, [Mage], []), full.Extra(Loop, [1, Mage], []));
        Check.Equal(Say(full.Choose([], [])), Say(full.Choose([1], [])));

        // 詳情裡沒有兩張一起拿的，也沒有出裝
        var odd = JsonNode.Parse(Fixtures.Bytes("aramkit/" + Ashe))!;
        odd.AsObject().Remove("augmentCombinations");
        foreach (var kind in (string[])["filtered", "unfiltered"]) odd["builds"]![kind]!["archetypes"] = new JsonArray();
        var bare = FitOf(JsonDocument.Parse(odd.ToJsonString()).RootElement, Encoding.UTF8.GetBytes("""{"items":[],"builds":[]}"""));
        Check.Equal(0.0, bare.Extra(Loop, [Mage], []));
        Check.Equal("沒有", Say(bare.Choose([Mage], ThreeAp)));
        Check.Equal(0, bare.Ways([Mage], ThreeAp).Count);
        Check.Equal(0, bare.Styles(Loop, [Mage], []).Count);
    }
}
