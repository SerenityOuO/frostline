using System.Text.Json;
using Frostline.Stats;

namespace Frostline.Tests;

// 對面偏物理或偏魔法時，核心之後的防禦裝和鞋子怎麼換。假資料的寫法見 StatsTests.Fit.cs。
// 規則是照防禦值推的：剛好六成五時，擋對的 50 點算多 1 個百分點、擋錯的算少 1 個，越偏越多，但最多只加 1 個
public static partial class StatsTests
{
    const int Randuin = 3143, Visage = 3065, Steelcaps = 3047, Treads = 3111; // 蘭頓之兆、振奮盔甲、鋼鐵護脛、水星之靴

    /// <summary>後面有一件擋物理的、一件擋魔法的，都排在別的後面；兩種鞋也都有人穿。</summary>
    internal static Fit Guarded(Toy? set = null, Dictionary<int, double>? common = null) => Small(
        [set ?? Crit with { Later = [(3036, .3, .5), (3072, .2, .5), (Randuin, .1, .5), (Visage, .1, .5)] }], new() { [Mage] = .5 }, [(Mage, Steelcaps, .1, .5), (Mage, Treads, .1, .5)], common);

    /// <summary>核心後面的三格，換上的加 *。</summary>
    static string After(Fit fit, double? physical, params int[] worn)
    {
        var outfit = Check.NotNull(fit.Choose([], worn, null, physical));
        Check.Equal("3032,3085,3094", string.Join(',', outfit.Core), "核心三件不因為對面而換");
        Check.Equal(outfit.Guards.Count, outfit.GuardIcons.Count);
        Check.True(outfit.Guards.All(outfit.Items.Contains) && !outfit.Guards.Any(outfit.Bought.Contains), "標出來的都在六格裡，而且還沒買");
        return string.Join(' ', outfit.Items.Except(outfit.Core).Select(i => $"{i}{(outfit.Guards.Contains(i) ? "*" : "")}"));
    }

    [Test("看對面傷害：每件裝備擋哪一種、擋多少，從說明裡列的數值讀；沒列防禦的是 0")]
    public static void FoeGuards()
    {
        var shop = Shop();
        foreach (var (item, want) in ((int, int)[])[(Steelcaps, 25), (Treads, -20), (Randuin, 75), (Visage, -50), (3157, 50), (1111, 5), (6665, 0), (3118, 0), (3006, 0)]) Check.Equal(want, shop[item].Guard, $"{item}");
        Check.Equal(0, ItemInfo.Read(JsonDocument.Parse("""{"icon":"a.webp"}""").RootElement).Guard, "沒有說明的");
    }

    [Test("看對面傷害：標物理、魔法用的四個小圖示也在要先存好的圖裡，排最前面；開打後就不能連線了")]
    public static void FoeSigns()
    {
        var icons = Guarded().Icons.ToList();
        Check.Equal("scalead scaleap scalearmor scalemr", string.Join(' ', icons.Take(4).Select(i => i.Split('/')[^1].Split('-')[0]).Order()));
        Check.Equal(icons.Count, icons.Distinct().Count(), "一張只存一次");
    }

    [Test("看對面傷害：六成五以上才算偏；越偏算越多，擋對的最多只加 1 個百分點，擋錯的照扣")]
    public static void FoeBlocks()
    {
        foreach (var (physical, guard, want) in ((double?, int, double)[])
            [(null, 50, 0), (.5, 75, 0), (.64, 75, 0), (.36, -50, 0), (.65, 25, .005), (.65, 50, .01), (.65, 75, .01), (.65, -50, -.01), (.8, -50, -.02), (.35, -50, .01), (.2, 75, -.03), (.2, -20, .008), (.9, 0, 0)])
            Check.Near(want, Fit.Blocks(physical, guard), 1e-9, $"物理 {physical}、防禦 {guard}");
    }

    [Test("看對面傷害：偏一種時，差不多好的防禦裝和鞋子換成擋得住的並標出來；不偏、不知道時一字不差；勝率和核心都不變")]
    public static void FoeSwaps()
    {
        var fit = Guarded();
        foreach (var physical in (double?[])[null, .36, .5, .64]) Check.Equal("3006 3036 3072", After(fit, physical), $"{physical}");
        Check.Equal("3047* 3143* 3036", After(fit, .65), "偏物理");
        Check.Equal("3111* 3065* 3036", After(fit, .35), "偏魔法");
        Check.Equal("3047* 3143* 3036", After(fit, 1), "再偏也只換這兩件");
        foreach (var physical in (double?[])[.65, .35, 1, 0])
        {
            Check.Equal(fit.Choose([Mage], [])!.Rate, fit.Choose([Mage], [], null, physical)!.Rate, "勝率");
            var (plain, facing) = (fit.Ways([], []), fit.Ways([], [], physical: physical));
            Check.Equal(string.Join(' ', plain.Select(w => $"{w.Key}{w.Rate}")), string.Join(' ', facing.Select(w => $"{w.Key}{w.Rate}")), "各流派的勝率");
            Check.Equal(After(fit, physical), string.Join(' ', facing[0].Items.Skip(3).Select(i => $"{i}{(facing[0].Guards.Contains(i) ? "*" : "")}")), "各流派那幾排也一樣換");
        }
    }

    [Test("看對面傷害：沒滿 1 萬場的不會因為對面變好，只會因為擋錯變差；差 2 個百分點的再偏也不換")]
    public static void FoeEnough()
    {
        Check.Equal("3047* 3036 3072", After(Guarded(common: new() { [Randuin] = .009 }), .65), "蘭頓之兆 9,000 場");
        Check.Equal("3047* 3143* 3036", After(Guarded(common: new() { [Randuin] = .01 }), .65), "剛好 1 萬場");
        Check.Equal("3006 3143* 3036", After(Guarded(common: new() { [Steelcaps] = .009 }), .65), "鋼鐵護脛 9,000 場");
        Check.Equal("3006 3143* 3036", After(Guarded(common: new() { [3006] = .009 }), .65), "平常那雙沒滿 1 萬場，比不出差多少");

        var worse = Guarded(Crit with { Later = [(3036, .3, .5), (3072, .2, .5), (Randuin, .1, .48)] });
        foreach (var physical in (double[])[.65, .8, 1]) Check.Equal("3047* 3036 3072", After(worse, physical), $"{physical}：少贏 2 個百分點的");
        var wrong = Guarded(Crit with { Later = [(3036, .3, .5), (Visage, .2, .5), (3072, .1, .48)] });
        Check.Equal("3047* 3036 3065", After(wrong, .65), "擋錯的只扣 1 個百分點，還是比較好");
        Check.Equal("3047* 3036 3072", After(wrong, .8), "扣到 2 個以上就換掉；換上的那件不擋，所以不標");
    }

    [Test("看對面傷害：已經買的不換、不標，也佔一格；平常不買鞋的不會因為對面去買")]
    public static void FoeWorn()
    {
        var fit = Guarded();
        Check.Equal("3006 3143* 3036", After(fit, .65, 3006), "已經穿了別雙");
        Check.Equal("3047 3143* 3036", After(fit, .65, Steelcaps), "已經穿了那雙");
        Check.Equal("3047* 3143 3036", After(fit, .65, Randuin), "已經買了那件");
        Check.Equal("3047* 3036 3072", After(fit, .65, 3036, 3072), "買了別的，只剩一格");
        Check.Equal("3143* 3036 3072", After(Guarded(Crit with { Later = [(3036, .3, .5), (3072, .2, .5), (6672, .2, .5), (Randuin, .1, .5)], Boots = 0 }), .65), "不買鞋");
        Check.Equal("3143 3036 3072", After(Guarded(Crit with { Later = [(3036, .3, .5), (3072, .2, .5), (Randuin, .1, .5)], Boots = 0 }), .65), "本來就在六格裡，只是早一點買，不算換上");
    }

    [Test("看對面傷害：核心三件裡就有擋得住的，也不會因為對面換過去")]
    public static void FoeKeepsCore()
    {
        var fit = Small([Magic, Magic with { Core = [3118, 3157, Randuin], Rate = .515 }], []);
        foreach (var physical in (double?[])[null, .65, .8, 1]) Check.Equal("3118,4005,4628", Core(fit.Choose([], [], null, physical)), $"{physical}");
    }

    [Test("看對面傷害：真檔裡從全魔法到全物理，核心、流派、勝率都不變；換上的都擋得住、還沒買；不偏時和平常一字不差")]
    public static void FoeRealFiles()
    {
        var shop = Shop();
        foreach (var (file, single) in ((string, string?)[])[(Ashe, AsheSingle), ("champ157.json", "all-champion-details-157-single-augments.trimmed.json"),
            ("high-champion-details-157.json", null), ("all-champion-details-145.trimmed.json", null), ("all-champion-details-54-malphite-tank.json", null), ("all-champion-details-99-lux-mage.json", null)])
        {
            var fit = FitOf(file, single);
            var usual = fit.Ways([], []);
            for (var step = 0; step <= 20; step++)
            {
                var physical = step / 20.0;
                var ways = fit.Ways([], [], physical: physical);
                string Same(IReadOnlyList<Outfit> some) => string.Join('｜', some.Select(w => $"{w.Key} {string.Join(',', w.Core)} {w.Rate} {string.Join(',', w.Icons)}"));
                Check.Equal(Same(usual), Same(ways), $"{file} 物理 {physical:P0}");
                foreach (var (before, after) in usual.Zip(ways))
                {
                    Check.True(after.Guards.All(i => shop[i].Guard * (physical - .5) > 0 && after.Items.Contains(i) && !before.Items.Contains(i)), $"{file} {after.Key} 標錯了");
                    Check.Equal(before.Items.Count, after.Items.Count, $"{file} {after.Key} 幾格");
                    if (Math.Abs(physical - .5) < .149) Check.Equal(string.Join(',', before.Items), string.Join(',', after.Items), $"{file} 物理 {physical:P0}，不夠偏");
                }
                Check.Equal(Say(ways.Single(w => w.Key == fit.Choose([], [])!.Key)), Say(fit.Choose([], [], null, physical)), $"{file} 物理 {physical:P0}，推的那一套和那一排寫的一樣");
            }
        }
    }
}
