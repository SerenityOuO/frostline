// 看對面的傷害、配隊友：兩項都是照規則推估，只影響推薦哪一件、哪一張、哪一位，不改任何數字。規則本身的測試在 StatsTests.Foes.cs、StatsTests.Lineup.cs
using System.Text.Json;
using Frostline.Live;
using Frostline.Stats;

namespace Frostline.Tests;

public static partial class LiveTests
{
    // ───────────────────────── 對面的傷害 ─────────────────────────

    /// <summary>對面五位（105～109 號）平常各打出多少物理、魔法。我方五位都是全魔法，算進去就會看出來。</summary>
    static Dictionary<int, ChampionDamage> Dealt(params (double Physical, double Magic)[] foes) =>
        Enumerable.Range(100, 5).ToDictionary(id => id, _ => new ChampionDamage(0, 900)).Concat(foes.Select((f, i) => KeyValuePair.Create(105 + i, new ChampionDamage(f.Physical, f.Magic)))).ToDictionary();
    static readonly (double, double)[] Sharp = [(1000, 0), (700, 300), (600, 100), (500, 200), (200, 400)]; // 物理 3000、魔法 1000
    static readonly (double, double)[] Arcane = [.. Sharp.Select(f => (f.Item2, f.Item1))];

    /// <summary>六格裝備，因為對面換上的加 *。</summary>
    static string Six(Rig rig) => string.Join(' ', rig.Live.Current.Build!.Items.Select(i => $"{i}{(rig.Live.Current.Foes?.Guards.Contains(i) == true ? "*" : "")}"));
    const string Everyday = "3032 3085 3094 3006 3036 3072";

    [Test("看對面傷害：一進載入畫面就算好，對面五位加起來算、我方不算；後面的防禦裝和鞋子換成擋得住的，勝率不變；整場都是同一個數字")]
    public static async Task FoesFromLoading()
    {
        await using var rig = await Rig.StartAsync();
        (rig.Stats.Fit, rig.Stats.Damage) = (_ => StatsTests.Guarded(), Dealt(Sharp));
        await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true));
        await rig.PassAsync(3000);
        Check.Equal((true, Everyday), (rig.Live.Current.Foes is null, Six(rig)), "選角時還不知道對面是誰");
        var rate = rig.Live.Current.Ways!.Single().Rate;

        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22));
        await rig.PassAsync(200);
        void Same(string when)
        {
            var foes = Check.NotNull(rig.Live.Current.Foes, when);
            Check.Near(.75, foes.Physical, 1e-9, when);
            Check.Equal(("3032 3085 3094 3047* 3143* 3036", 2), (Six(rig), foes.Icons.Count(i => i.Length > 0)), when);
            var way = rig.Live.Current.Ways!.Single();
            Check.Equal(("3047,3143", rate), (string.Join(',', way.Guards), way.Rate), $"{when}：流派那一排也標，勝率不變");
        }
        Same("載入");
        await rig.EnterGameAsync();
        await rig.PassAsync(1000);
        Same("開打後");

        await rig.WearAsync(3047, 1001);
        Check.Equal("3032 3085 3094 3047 3143* 3036", Six(rig), "買了就不用再標");
        await rig.WearAsync(3006);
        Check.Equal("3032 3085 3094 3006 3143* 3036", Six(rig), "買了別雙鞋就不再叫他換鞋");
        await rig.PushAsync(Snap(GamePhase.Lobby));
        Check.True(rig.Live.Current.Foes is null, "下一局重新算");
    }

    [Test("看對面傷害：對局中才開程式也算得出來；偏魔法時換另一種；差不多的不換；知道的不到四位就不說")]
    public static async Task FoesKnown()
    {
        async Task<(double?, string)> With(params (double, double)[] foes)
        {
            await using var rig = await Rig.StartAsync();
            (rig.Stats.Fit, rig.Stats.Damage) = (_ => StatsTests.Guarded(), Dealt(foes));
            await rig.EnterGameAsync();   // 第一次看到這一局就已經開打了
            await rig.PassAsync(3000);
            return (rig.Live.Current.Foes?.Physical, Six(rig));
        }
        Check.Equal((.75, "3032 3085 3094 3047* 3143* 3036"), await With(Sharp));
        Check.Equal((.25, "3032 3085 3094 3111* 3065* 3036"), await With(Arcane), "偏魔法");
        Check.Equal((.5, Everyday), await With((500, 500), (500, 500), (500, 500), (500, 500), (500, 500)), "差不多：比例照給，不換");
        Check.Equal((1.0, "3032 3085 3094 3047* 3143* 3036"), await With(Sharp[0], Sharp[0], Sharp[0], Sharp[0]), "少一位還說得準");
        Check.Equal((null, Everyday), await With(Sharp[0], Sharp[0], Sharp[0]), "少兩位就不說");
        Check.Equal((null, Everyday), await With(Sharp[0], Sharp[0], Sharp[0], (0, 0), (0, 0)), "沒有傷害資料的也算不知道");
        Check.Equal((null, Everyday), await With());
    }

    [Test("看對面傷害：關掉設定馬上變回平常的，打開又換回來，不用等下一局")]
    public static async Task FoesSetting()
    {
        await using var rig = await Rig.StartAsync();
        (rig.Stats.Fit, rig.Stats.Damage) = (_ => StatsTests.Guarded(), Dealt(Sharp));
        await rig.EnterGameAsync();
        await rig.PassAsync(3000);
        Check.Equal("3032 3085 3094 3047* 3143* 3036", Six(rig));
        rig.Settings.Update(s => s with { FoeDamage = false });
        await rig.PassAsync(200);
        Check.Equal((true, Everyday), (rig.Live.Current.Foes is null, Six(rig)));
        rig.Settings.Update(s => s with { FoeDamage = true });
        await rig.PassAsync(200);
        Check.Equal("3032 3085 3094 3047* 3143* 3036", Six(rig));
    }

    [Test("看對面傷害：只擋一種傷害的那兩張海克斯，擋得住的先推、擋錯的往後排，差太多就不動；寫的數字和評級都不變")]
    public static async Task FoesAugments()
    {
        const int plating = 3265, arcanist = 3264, other = 3; // 全面強化擋物理、祕術衛士擋魔法
        async Task<string> With((double, double)[] foes, double first, double second, double third)
        {
            AugmentAdvice A(int id, double value) => new(id, $"海克斯{id}", "gold", "", "A", .5, 9, 1, .01, value);
            await using var rig = await Rig.StartAsync();
            rig.Stats.Damage = Dealt(foes);
            rig.Stats.Advice = id => Stats.Make(id) with { Augments = new Dictionary<int, AugmentAdvice> { [plating] = A(plating, first), [arcanist] = A(arcanist, second), [other] = A(other, third) } };
            await rig.EnterGameAsync();
            await rig.PassAsync(3000);
            rig.Reader.Now = [plating, arcanist, other];
            await rig.MomentAsync(new(2, 7, true, true));
            await rig.PassAsync(1000);
            var offers = Check.NotNull(rig.Live.Current.Augments).Offers;
            Check.Equal((first, second, third), (offers[0].Gain, offers[1].Gain, offers[2].Gain), "數字不變");
            Check.True(offers.All(o => o.Tier == "A"), "評級不變");
            return $"{offers.Single(o => o.Best).Id}";
        }
        (double, double)[] even = [(500, 500), (500, 500), (500, 500), (500, 500), (500, 500)];
        Check.Equal("3264", await With(even, .030, .038, .035), "差不多時只看數字");
        Check.Equal("3265", await With(Sharp, .030, .038, .035), "偏物理：擋物理的多算 1 個百分點、擋魔法的扣掉");
        Check.Equal("3", await With(Sharp, .020, .038, .035), "擋物理的那張差太多，擋魔法的也不推");
        Check.Equal("3264", await With(Arcane, .044, .036, .035), "偏魔法");
        Check.Equal("3264", await With(Sharp, .030, .060, .035), "擋錯的還是好很多就照樣推");
    }

    // ───────────────────────── 配隊友 ─────────────────────────

    /// <summary>
    /// 我（100 號）和四位隊友（101～104 號）都沒有前排、都打物理，少了前排要扣 .2（大約 5 個百分點）。
    /// 10 號是坦克但勝率最低，20 號、30 號只是勝率比較高。
    /// </summary>
    static void Pairing(Rig rig)
    {
        StatsTests.Trait blade = new(Front: 0, Physical: 1000, Magic: 0);
        rig.Stats.Lineup = StatsTests.LineupOf(new(Enumerable.Range(100, 5).Concat([20, 30]).ToDictionary(id => id, _ => blade)) { [10] = blade with { Front = 6 } }, new() { ["lack_frontline_score"] = -.2 });
        rig.Stats.Ranks = Enumerable.Range(100, 5).ToDictionary(id => id, id => new ChampionRank(id, "T2", .5, 1000));
        foreach (var (id, rate) in ((int, double)[])[(10, .49), (20, .51), (30, .535)]) rig.Stats.Ranks[id] = new(id, "T3", rate, 1000);
    }

    /// <summary>卡片或候補席｜手上｜每個人該換誰｜缺什麼。* 是推薦的，＋ 是因為最配隊友。</summary>
    static string Pairs(Rig rig)
    {
        var now = rig.Live.Current;
        static string One(LiveChampion? c) => c is null ? "－" : $"{c.Id}{(c.Best ? "*" : "")}{(c.Fits ? "＋" : "")}";
        return $"{string.Join(' ', now.Cards.Concat(now.Bench).Select(One))}｜{One(rig.Player("我").Champion)}｜{string.Join(' ', now.Teams[0].Players.Select(p => p.Swap?.Id ?? 0))}｜{string.Join(',', now.Lacks)}";
    }

    [Test("配隊友：選定後從候補席加手上這位挑最配的，說得出隊友缺什麼；換到手上之後就是手上這位；候補席變了跟著變")]
    public static async Task PairBench()
    {
        await using var rig = await Rig.StartAsync(s => s with { FitMates = false });
        Pairing(rig);
        await rig.PushAsync(Picked(100, 20, 10, 30));
        await rig.PassAsync(200);
        Check.Equal("20 10*＋ 30｜100｜0 0 0 0 0｜magic,frontline", Pairs(rig), "勝率最低的坦克最配");
        await rig.PushAsync(Picked(10, 20, 100, 30));
        await rig.PassAsync(200);
        Check.Equal("20 100 30｜10*＋｜0 0 0 0 0｜magic,frontline", Pairs(rig), "換過去了");
        await rig.PushAsync(Picked(100, 20, 30));
        await rig.PassAsync(200);
        Check.Equal("20 30*＋｜100｜0 0 0 0 0｜magic,frontline", Pairs(rig), "坦克被隊友拿走");
        await rig.PushAsync(Picked(100, 77));
        await rig.PassAsync(200);
        Check.Equal("77｜100*＋｜0 0 0 0 0｜magic,frontline", Pairs(rig), "候補席只有沒資料的");
        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 100));
        await rig.PassAsync(200);
        Check.True(rig.Live.Current is { Lacks.Count: 0 } && rig.Live.Current.Teams.SelectMany(t => t.Players).All(p => p.Swap is null && p.Champion is null), "載入後都收掉");
    }

    [Test("配隊友：看自己、看隊友是兩個開關，預設都開；改了馬上變，不用等下一局；不必換的隊友也說得出來")]
    public static async Task PairSettings()
    {
        await using var rig = await Rig.StartAsync();
        Pairing(rig);
        await rig.PushAsync(Picked(100, 20, 10, 30));
        async Task<string> With(bool mine, bool mates)
        {
            rig.Settings.Update(s => s with { FitMine = mine, FitMates = mates });
            await rig.PassAsync(200);
            return Pairs(rig);
        }
        // 手上這位就最配，不必換的隊友
        string Stays() => string.Join(' ', rig.Live.Current.Teams[0].Players.Select(p => p.Champion is { Fits: true } ? 1 : 0));
        await rig.PassAsync(200);
        Check.Equal((true, true), (rig.Settings.Current.FitMine, rig.Settings.Current.FitMates), "預設");
        Check.Equal(("20 10*＋ 30｜100｜0 30 20 0 0｜magic,frontline", "0 0 0 1 1"), (Pairs(rig), Stays()), "兩個都開：自己先拿坦克，隊友再拿勝率高的，剩下的不必換");
        Check.Equal(("20 10 30*｜100｜0 30 20 0 0｜", "0 0 0 1 1"), (await With(false, true), Stays()), "只看隊友：自己的退回只看勝率，隊友不拿勝率比手上低的坦克");
        Check.Equal(("20 10 30*｜100｜0 0 0 0 0｜", "0 0 0 0 0"), (await With(false, false), Stays()), "都關：和以前一樣");
        Check.Equal(("20 10*＋ 30｜100｜0 0 0 0 0｜magic,frontline", "0 0 0 0 0"), (await With(true, false), Stays()), "只看自己");

        rig.Settings.Update(s => s with { FitMates = true });
        await rig.PassAsync(200);
        var shown = JsonSerializer.SerializeToElement(rig.Live.Current, Json.Options);
        Check.Equal((true, """["magic","frontline"]"""), (shown.GetProperty("bench")[1].GetProperty("fits").GetBoolean(), shown.GetProperty("lacks").GetRawText()), "網頁看到的欄位");
        Check.Equal("""{"id":30,"name":"英雄30","tier":"T3","winRate":0.535,"rank":30,"best":false,"fits":false}""", shown.GetProperty("teams")[0].GetProperty("players")[1].GetProperty("swap").GetRawText());
    }

    [Test("配隊友：還在選卡片時挑最配的那張，只要隊友都選定了；點過的那張先被當成手上的也一樣，也還不叫隊友換")]
    public static async Task PairCards()
    {
        await using var rig = await Rig.StartAsync();
        Pairing(rig);
        await rig.PushAsync(Picking(30, 10));
        await rig.PassAsync(200);
        Check.Equal("30 10*＋｜－｜0 0 0 0 0｜magic,frontline", Pairs(rig));
        await rig.PushAsync(Picked(30) with { Cards = [30, 10], MyPickLocked = false });
        await rig.PassAsync(200);
        Check.True(Pairs(rig).StartsWith("30 10*＋｜30｜0 0 0 0 0｜"), Pairs(rig));
    }

    [Test("配隊友：隊友還在挑、不到五個人、沒有規則、有人沒有資料，都說不準，退回只看勝率")]
    public static async Task PairUnsure()
    {
        async Task<string> With(Action<Rig> change, Func<GameSnapshot, GameSnapshot>? now = null)
        {
            await using var rig = await Rig.StartAsync();
            Pairing(rig);
            change(rig);
            var picked = Picked(100, 20, 10, 30);
            await rig.PushAsync(now?.Invoke(picked) ?? picked);
            await rig.PassAsync(200);
            return Pairs(rig);
        }
        const string byRate = "20 10 30*｜100｜0 0 0 0 0｜";
        Check.Equal("20 10*＋ 30｜100｜0 30 20 0 0｜magic,frontline", await With(_ => { }));
        Check.Equal(byRate, await With(_ => { }, s => s with { Players = [.. s.Players.Select((p, i) => i == 3 ? p with { Picking = true } : p)] }), "隊友還在挑");
        Check.Equal(byRate, await With(_ => { }, s => s with { Players = [.. s.Players.Select((p, i) => i == 3 ? p with { ChampionId = 0 } : p)] }), "隊友還沒有英雄");
        Check.Equal("20 10 30*｜100｜0 0 0 0｜", await With(_ => { }, s => s with { Players = [.. s.Players.Take(4)] }), "四個人");
        Check.Equal(byRate, await With(r => r.Stats.Lineup = null), "沒有規則");
        Check.Equal(byRate, await With(r => r.Stats.Ranks.Remove(103)), "有一位隊友沒有勝率");
        Check.Equal(byRate, await With(_ => { }, s => s with { Players = [.. s.Players.Select(p => p with { Me = false })] }), "名單裡找不到自己");
    }
}
