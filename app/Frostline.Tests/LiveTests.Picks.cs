// 知道選了哪一張海克斯之後的事：評級、清單和出裝跟著換，賽後核對。
using System.Collections.Concurrent;
using System.Text.Json;
using Frostline.Live;

namespace Frostline.Tests;

public static partial class LiveTests
{
    // ───────────────────────── 選了哪一張 ─────────────────────────

    static string Held(Rig rig) => string.Join(',', rig.Live.Current.Picked);

    [Test("選了哪一張：最後點的是卡片、面板跟著不見才算；點完面板還在、剛點過別處、沒點都當作不知道")]
    public static async Task PickedCard()
    {
        static async Task<string> TryAsync(Func<Rig, Task> act)
        {
            await using var rig = await Rig.StartAsync();
            await rig.EnterGameAsync();
            rig.Reader.Now = [1, 2, 3];
            await rig.MomentAsync(new(1, 3, true, true));
            await rig.PassAsync(5000);
            await act(rig);
            rig.Reader.Now = [];
            await rig.PassAsync(3000);
            Check.Equal(1, rig.Client.Picked, "知不知道是哪一張，都算選完一次");
            return Held(rig);
        }
        Check.Equal("1", await TryAsync(r => r.ClickAsync(0)));
        Check.Equal("3", await TryAsync(r => r.ClickAsync(2)));
        Check.Equal("2", await TryAsync(async r => { await r.ClickAsync(1); await r.ClickAsync(1); }), "同一張點兩下");
        Check.Equal("2", await TryAsync(async r => { await r.ClickAsync(40, 300); await r.PassAsync(3000); await r.ClickAsync(1); }), "很久以前點過別處");
        Check.Equal("2", await TryAsync(r => { r.Mouse = (true, 140, 100); return r.PassAsync(100); }), "按下去就算，不必等放開");
        Check.Equal("", await TryAsync(_ => Task.CompletedTask), "沒有點");
        Check.Equal("", await TryAsync(r => r.ClickAsync(90, 100)), "點在兩張卡中間的縫");
        Check.Equal("", await TryAsync(async r => { await r.ClickAsync(1); await r.PassAsync(3000); }), "點完面板還在，那一下不是在選");
        Check.Equal("", await TryAsync(async r => { await r.ClickAsync(1); await r.ClickAsync(40, 300); }), "最後點的是關掉面板");
        Check.Equal("", await TryAsync(async r => { await r.ClickAsync(40, 300); await r.ClickAsync(1); }), "剛點過重骰");
        Check.Equal("", await TryAsync(async r => { await r.ClickAsync(0); await r.ClickAsync(1); }), "兩張都點過");
    }

    [Test("選了哪一張：收起面板再打開就收回；重骰後算新的牌；連續兩次各記一張；下一局重新算")]
    public static async Task PickedTakenBack()
    {
        await using var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        await rig.PickAsync(1, [1, 2, 3], 0);
        Check.Equal("1", Held(rig));

        await rig.MomentAsync(new(2, 8, true, true));
        rig.Reader.Now = [1, 2, 3];
        await rig.PassAsync(3000);
        Check.Equal("", Held(rig), "同樣的牌又回來，剛才那一下沒選到");
        rig.Reader.Now = [4, 5, 6];
        await rig.PassAsync(3000);
        await rig.ClickAsync(1);
        rig.Reader.Now = [];
        await rig.PassAsync(500);
        rig.Reader.Now = [7, 8, 9];
        await rig.PassAsync(1000);
        Check.Equal("5", Held(rig), "面板閃一下就換成下一次");
        await rig.PickAsync(3, [7, 8, 9], 2);
        Check.Equal("5,9", Held(rig));

        rig.Reader.Now = [10, 11, 12];
        await rig.PassAsync(3000);
        rig.Reader.Now = [];
        await rig.PassAsync(3000);
        rig.Reader.Now = [10, 11, 12];
        await rig.PassAsync(3000);
        Check.Equal("5,9", Held(rig), "不知道選哪張的那一次又出現，不可以把前一次的收回");

        await rig.PushAsync(Snap(GamePhase.Lobby));
        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22) with { GameId = 2 });
        await rig.PassAsync(1000);
        Check.Equal("", Held(rig), "下一局");
    }

    [Test("滑鼠：面板沒開、遊戲不在最前面、設定關掉時完全不讀；面板開著約 50 毫秒讀一次；切回遊戲的那一下、面板跳出來之前就按著的都不算")]
    public static async Task MouseOnlyWhenOpen()
    {
        await using var rig = await Rig.StartAsync();
        async Task<int> ReadsAsync(double ms) { var before = rig.MouseReads; await rig.PassAsync(ms); return rig.MouseReads - before; }
        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22));
        await rig.PassAsync(5000);
        await rig.EnterGameAsync();
        await rig.MomentAsync(new(1, 3, true, true));
        Check.Equal(0, await ReadsAsync(10_000) + rig.MouseReads, "在等面板出現，還沒開");

        rig.Reader.Now = [1, 2, 3];
        await rig.PassAsync(1000);
        Check.Near(20, await ReadsAsync(1000), 1, "一秒約 20 次");
        rig.Front = false;
        await rig.PassAsync(100);
        Check.Equal(0, await ReadsAsync(5000), "切去別的視窗");
        rig.Mouse = (true, 140, 100);   // 點遊戲畫面切回來，剛好點在卡片上
        rig.Front = true;
        await rig.PassAsync(100);
        rig.Mouse = default;
        rig.Reader.Now = [];
        await rig.PassAsync(3000);
        Check.Equal((1, ""), (rig.Client.Picked, Held(rig)), "切回遊戲的那一下");
        Check.Equal(0, await ReadsAsync(5000), "選完就停");

        rig.Mouse = (true, 140, 100);
        rig.Reader.Now = [4, 5, 6];
        await rig.PassAsync(1000);
        Check.True(rig.Live.Current.Augments is not null, "面板要先認出來，下面才測得到");
        rig.Mouse = default;
        rig.Reader.Now = [];
        await rig.PassAsync(3000);
        Check.Equal((2, ""), (rig.Client.Picked, Held(rig)), "面板跳出來之前就按著的");

        rig.Reader.Now = [7, 8, 9];
        await rig.PassAsync(1000);
        Check.True(await ReadsAsync(1000) > 0);
        rig.Settings.Update(s => s with { OverlayAugments = false });
        await rig.PassAsync(100);
        Check.Equal(0, await ReadsAsync(5000), "設定關掉");
    }

    // ───────────────────────── 跟著手上和身上的東西換 ─────────────────────────

    // 用艾希的真資料：加減多少、該出哪一套，StatsTests.Fit.cs 另外核對過。平常是雲陶狂箭那套，拿了大法師換成惡意那套
    static readonly Lazy<(ChampionAdvice Advice, Frostline.Stats.Fit Fit)> Ashe = new(StatsTests.AsheForGame);
    const int Mage = 2087, Loop = 1388, PureMage = 2018, Dual = 1225, Flurry = 2072, Spring = 1105, Nimble = 1205; // 大法師、無限循環、純粹 - 法師、雙刀流、法術逬裂、溫泉加速、靈活轉換
    const string Usual = "3032,3085,3031|3032,3085,3031,3008,6672,3036||", ForMage = "3118,4005,4628|3118,4005,4628,3115,3003,3089||3118";

    static async Task<Rig> StartAsheAsync(Func<int, Frostline.Stats.Fit?>? fit = null, bool rate = true)
    {
        var rig = await Rig.StartAsync(s => s with { OverlayAugments = rate });
        (rig.Stats.Advice, rig.Stats.Fit) = (_ => Ashe.Value.Advice with { Styles = StyleNames }, fit ?? (_ => Ashe.Value.Fit));
        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22));
        await rig.PassAsync(1000);
        await rig.EnterGameAsync();
        return rig;
    }
    /// <summary>故意少一個特效，沒有中文名的要用代號。</summary>
    static readonly Dictionary<string, string> StyleNames = new() { ["crit"] = "暴擊", ["ap"] = "AP", ["tank"] = "坦克" };
    /// <summary>核心|六件|已買|下一件</summary>
    static string Outfit(Rig rig)
    {
        var build = Check.NotNull(rig.Live.Current.Build);
        Check.Equal(build.Core.Count, build.Icons.Count, "每件核心都要有圖");
        return $"{string.Join(',', build.Core)}|{string.Join(',', build.Items)}|{string.Join(',', build.Bought)}|{build.Next}";
    }
    static string Listed(Rig rig) => rig.Live.Current.Suited is { } list ? string.Join(',', list.Select(a => a.Id)) : "沒有";
    /// <summary>平常的順序。</summary>
    static string Plain => string.Join(',', Ashe.Value.Advice.Augments.Values.Where(a => !a.General).OrderByDescending(a => a.Value).Select(a => a.Id));
    /// <summary>面板打開，看每張卡的提升與評級，再把它關掉（沒有點，所以不算選了哪張）。</summary>
    static async Task<Dictionary<int, LiveOffer>> ShowAsync(Rig rig, params int[] cards)
    {
        rig.Reader.Now = cards;
        await rig.MomentAsync(new(2, 8, true, true));
        await rig.PassAsync(1000);
        var shown = Check.NotNull(rig.Live.Current.Augments).Offers;
        rig.Reader.Now = [];
        await rig.PassAsync(5000);
        return shown.ToDictionary(o => o.Id);
    }

    [Test("跟著換：手上有海克斯、身上有裝備時，卡片的提升、評級、推薦都照現在的算；沒有資料的還是沒有")]
    public static async Task SuitsCards()
    {
        await using var rig = await StartAsheAsync();
        int[] cards = [Loop, Dual, 20];
        static string Best(Dictionary<int, LiveOffer> shown) => string.Join(',', shown.Values.Where(o => o.Best).Select(o => o.Id));
        var usual = await ShowAsync(rig, cards);
        var plain = Ashe.Value.Advice.AugmentsByStage[2];
        foreach (var id in (int[])[Loop, Dual]) Check.Equal((plain[id].Value, plain[id].Tier), (usual[id].Gain!.Value, usual[id].Tier!), "什麼都還沒有時，和英雄頁一樣");
        Check.Equal($"{Dual}", Best(usual));

        await rig.PickAsync(1, [Mage, 4, 5], 0);
        Check.Equal($"{Mage}", Held(rig));
        var held = await ShowAsync(rig, cards);
        Check.Near(.2293869, held[Loop].Gain!.Value - usual[Loop].Gain!.Value, 1e-6, "無限循環和大法師很搭");
        Check.Near(-.0549894, held[Dual].Gain!.Value - usual[Dual].Gain!.Value, 1e-6, "雙刀流靠普攻");
        Check.Equal(($"{Loop}", "S", (string?)null, (double?)null), (Best(held), held[Loop].Tier, held[20].Tier, held[20].Gain));
        Check.True("SABCD".IndexOf(held[Dual].Tier!) > "SABCD".IndexOf(usual[Dual].Tier!), $"雙刀流的評級要變差：{usual[Dual].Tier} → {held[Dual].Tier}");

        await rig.WearAsync(4005);
        var worn = await ShowAsync(rig, cards);
        Check.Near(.2111946, worn[Loop].Gain!.Value - usual[Loop].Gain!.Value, 1e-6, "再買一件帝王命令，就當作會照現在推的那一套買完");
        Check.Near(-.0777880, worn[Dual].Gain!.Value - usual[Dual].Gain!.Value, 1e-6);
    }

    [Test("跟著換：對局頁的海克斯清單和卡片是同一份數字，由好到壞、已經拿的不列；手上和身上都沒東西時就是平常那份；卡片開著、時間過去都不重送")]
    public static async Task SuitsList()
    {
        await using var rig = await StartAsheAsync();
        Check.Equal(Plain, Listed(rig), "一進遊戲就有");
        Check.True(rig.Live.Current.Suited!.All(a => (a.Gain, a.Tier) == (Ashe.Value.Advice.Augments[a.Id].Value, Ashe.Value.Advice.Augments[a.Id].Tier) && a.Styles.Count > 0), "數字和平常一樣，也有流派的勝率");
        await rig.WearAsync(3118, 4005, 4628);
        Check.Equal("2087,2072,2018,1030,1388,1105,1373,1205,3131,1225,1081,1206", Listed(rig), "身上三件 AP");
        await rig.WearAsync();
        await rig.PickAsync(1, [Mage, 4, 5], 0);
        Check.Equal("1388,1030,2018,1373,2072,1105,1205,3131,1081,1225,1206", Listed(rig), "手上有大法師");
        var (alone, now) = (Ashe.Value.Advice.Augments[Loop], rig.Live.Current.Suited!.Single(a => a.Id == Loop));
        Check.Near(.2293869, now.Gain - alone.Value, 1e-6);
        Check.Equal("S", now.Tier);

        var before = rig.Changes.Count;
        await rig.PushAsync(rig.Client.Current with { });
        await rig.PassAsync(30_000);
        Check.Equal(before, rig.Changes.Count, "東西沒變就不重送");
    }

    [Test("跟著換：選了海克斯，出裝換成合得來的那一套；買了的標起來、下一件往後跳；剛才那張其實還沒選就換回來")]
    public static async Task SuitsBuild()
    {
        await using var rig = await StartAsheAsync();
        Check.Equal(Usual, Outfit(rig), "開場照商店裡的第一套，還不用框下一件");
        await rig.PickAsync(1, [Mage, 4, 5], 0);
        Check.Equal(ForMage, Outfit(rig));
        rig.Reader.Now = [Mage, 4, 5];
        await rig.PassAsync(3000);
        Check.Equal(("", Usual, Plain), (Held(rig), Outfit(rig), Listed(rig)), "收起來看地圖再打開，那一張還沒選");
        await rig.ClickAsync(0);
        rig.Reader.Now = [];
        await rig.PassAsync(3000);
        Check.Equal(ForMage, Outfit(rig));

        await rig.WearAsync(3118);
        Check.Equal("3118,4005,4628|3118,4005,4628,3115,3003,3089|3118|4005", Outfit(rig), "買了第一件");
        await rig.WearAsync(3020, 3118, 1026);
        Check.Equal("3118,4005,4628|3118,4005,4628,3020,3115,3003|3118,3020|4005", Outfit(rig), "買了鞋子和半成品");
        await rig.WearAsync(3020, 3118, 4005, 4628);
        Check.Equal("3118,4005,4628|3118,4005,4628,3020,3115,3003|3118,4005,4628,3020|3115", Outfit(rig), "核心買齊了");
    }

    [Test("自己的出法：照著買的不算，之後推薦換了也不算；買了推薦裡沒有的成裝就一直記著。推薦跟得上的照樣框下一件；跟不上的不框，才不會一直停在同一件；賣掉又恢復")]
    public static async Task OwnWay()
    {
        await using var rig = await StartAsheAsync();
        (bool, int?) Now() => (rig.Live.Current.Build!.OwnWay, rig.Live.Current.Build.Next);
        void Ways(string why) => Check.Equal(Now().Item2, rig.Live.Current.Ways!.Single(w => w.Key == rig.Live.Current.Build!.Key).Next, $"{why}：各流派裡的那一套也一樣");
        await rig.WearAsync(1038, 3177);
        Check.Equal((false, 3032), Now(), "半成品和起手裝");
        await rig.WearAsync(3008, 3085);
        Check.Equal((false, 3032), Now(), "照著買");
        await rig.PickAsync(1, [Mage, 4, 5], 0);
        Check.Equal((false, "ap", 3118), (Now().Item1, rig.Live.Current.Build!.Key!, Now().Item2!.Value), "推薦自己換了，之前照著買的不能算他沒照著買");

        await rig.WearAsync(3008, 3085, 3084);
        Check.Equal((true, null), Now(), "買了雄心之鋼，哪一套都用不到，不要一直叫他買惡意");
        Ways("跟不上");
        Check.True(rig.Live.Current.Build!.Items.Contains(3118) && rig.Live.Current.Ways!.All(w => w.Next is null), "出裝還在，只是不框");
        await rig.WearAsync(3008, 3085);
        Check.Equal((true, 3118), Now(), "賣掉了，這一場還是記得");
        Ways("賣掉了");

        // 推的是暴擊，他買了法術那套的：推薦會跟過去，跟得上就照樣框
        await using var other = await StartAsheAsync();
        await other.WearAsync(3118);
        Check.Equal((true, "ap", 4005), (other.Live.Current.Build!.OwnWay, other.Live.Current.Build.Key!, other.Live.Current.Build.Next!.Value), "推薦跟著他換了一套");
    }

    [Test("流派：每個流派各一套，現在推的在裡面而且和出裝一樣，有中文名和勝率；選海克斯、買裝備都跟著換；手上和身上都空時不框下一件")]
    public static async Task Ways()
    {
        await using var rig = await StartAsheAsync();
        void Fits(int[] held, int[] worn, string why)
        {
            var ways = Check.NotNull(rig.Live.Current.Ways, why);
            var now = ways.Single(w => w.Key == rig.Live.Current.Build!.Key);
            Check.Equal(Outfit(rig), $"{string.Join(',', now.Core)}|{string.Join(',', now.Items)}|{string.Join(',', now.Bought)}|{now.Next}", $"{why}：和出裝同一套");
            var want = Ashe.Value.Fit.Ways(held, worn, Ashe.Value.Fit.Choose(held, worn));
            Check.Equal(string.Join(' ', want.Select(w => $"{StyleNames.GetValueOrDefault(w.Key, w.Key)}{w.Rate}")), string.Join(' ', ways.Select(w => $"{w.Name}{w.Rate}")), $"{why}：順序、名字、勝率");
            Check.True(ways.Count > 1 && ways.All(w => w.Rate is > .3 and < .8), $"{why}：{ways.Count} 套");
        }
        Fits([], [], "開場");
        Check.True(rig.Live.Current.Ways!.All(w => w.Next is null), "手上和身上都空");
        foreach (var b in Ashe.Value.Advice.Builds)
            Check.True(rig.Live.Current.Ways!.Any(w => (w.Key, w.Rate) == (b.Key, b.WinRate) && w.Core.SequenceEqual(b.Core)), $"寫進商店的 {b.Key} {b.WinRate}：對局頁也要是這一套、這個勝率");
        await rig.WearAsync(3008);
        Fits([], [3008], "買了鞋子");
        Check.True(rig.Live.Current.Ways!.All(w => w.Next is not null && w.Bought.SequenceEqual([3008])), "每一套都標出買過的和下一件");
        string List() => string.Join('|', rig.Live.Current.Suited!.Select(a => $"{a.Id} {string.Join(',', a.Styles.Select(s => s.Rate))}"));
        var before = List();
        await rig.PickAsync(1, [Mage, 4, 5], 0);
        Fits([Mage], [3008], "選了大法師");
        Check.Equal("ap", rig.Live.Current.Build!.Key);
        rig.Reader.Now = [Mage, 4, 5];
        await rig.PassAsync(3000);
        Fits([], [3008], "剛才那張其實還沒選");
        Check.Equal(before, List(), "清單上每一張走各派的勝率也要回到選之前");
    }

    [Test("流派：清單和三選一的每一張都寫再拿它之後走哪幾派、各贏多少、是哪一派的牌，先後和出裝那幾套一樣，手上已經有的也算進去；沒有資料的是空的；東西沒變就不重送")]
    public static async Task StyleRates()
    {
        await using var rig = await StartAsheAsync();
        static string Say(IReadOnlyList<LiveStyle> styles) => string.Join(' ', styles.Select(s => $"{s.Name}{s.Rate}{(s.Fits ? "*" : "")}"));
        // 照同樣的先後一步一步算：每一派都是差不多好就繼續用原來那一套，直接跳到最後會不一樣
        static string Want(int augment, params (int[] Held, int[] Worn)[] steps)
        {
            var (fit, shown, ways) = (Ashe.Value.Fit, (Frostline.Stats.Outfit?)null, (IReadOnlyList<Frostline.Stats.Outfit>)[]);
            foreach (var (held, worn) in steps) (shown, ways) = (fit.Choose(held, worn, shown), fit.Ways(held, worn, shown, ways));
            return string.Join(' ', fit.Styles(augment, steps[^1].Held, ways).Select(s => $"{StyleNames.GetValueOrDefault(s.Key, s.Key)}{s.Rate}{(s.Fits ? "*" : "")}"));
        }
        async Task Cards(int[] held, string why)
        {
            rig.Reader.Now = [Flurry, Dual, 20];
            await rig.MomentAsync(new(held.Length + 1, 8, true, true));
            await rig.PassAsync(1000);
            var shown = Check.NotNull(rig.Live.Current.Augments).Offers;
            Check.Equal($"{Want(Flurry, ([], []), (held, []))}|{Want(Dual, ([], []), (held, []))}|", string.Join('|', shown.Select(o => Say(o.Styles))), why);
            foreach (var o in shown) Check.Equal(string.Join(' ', rig.Live.Current.Ways!.Select(w => w.Name).Where(name => o.Styles.Any(s => s.Name == name))), string.Join(' ', o.Styles.Select(s => s.Name)), $"{why}：都是出裝那幾套的流派，先後也一樣");
            Check.True(JsonSerializer.Serialize(shown[0].Styles, Json.Options) is var sent && sent.Contains("\"fits\":true") && sent.Contains("\"fits\":false"), $"{why}：網頁看得到是哪一派的牌：{sent}");
            var before = rig.Changes.Count;
            await rig.PushAsync(rig.Client.Current with { });
            await rig.PassAsync(5000);
            Check.Equal(before, rig.Changes.Count, $"{why}：卡片一直開著、東西沒變");
            await rig.PushAsync(rig.Client.Current with { GameVersion = why });
            Check.True(rig.Changes.Count > before && rig.Live.Current.Augments!.Offers.SequenceEqual(shown), $"{why}：變的是別的東西，卡片還是同一份，浮窗才不用重畫");
            rig.Reader.Now = [];
            await rig.PassAsync(5000);
        }
        await Cards([], "手上和身上都還空的");
        await rig.PickAsync(1, [Mage, 4, 5], 0);
        Check.True(Want(Flurry, ([Mage], [])) != Want(Flurry, ([], [])), "範例裡手上有沒有大法師要真的有差");
        await Cards([Mage], "手上有大法師");
        await rig.WearAsync(3118);
        var list = Check.NotNull(rig.Live.Current.Suited);
        Check.True(list.Count == 11 && list.All(a => a.Styles.Count > 0), "清單");
        foreach (var a in list) Check.Equal(Want(a.Id, ([], []), ([Mage], []), ([Mage], [3118])), Say(a.Styles), $"清單的 {a.Id}");
    }

    [Test("跟著換：差不多好就不換來換去；收回選擇時每一派都回到選之前的那一套，不會停在差不多好的別套")]
    public static async Task SuitsSteady()
    {
        await using var rig = await StartAsheAsync();
        await rig.PickAsync(1, [Spring, 4, 5], 0);
        await rig.PickAsync(2, [Flurry, 6, 7], 0);
        Check.Equal("3032,3085,3031", Outfit(rig).Split('|')[0], "惡意那套只好 0.8 個百分點");
        await rig.PickAsync(3, [Mage, 8, 9], 0);
        Check.Equal("3118,4005,4628", Outfit(rig).Split('|')[0]);
        rig.Reader.Now = [Mage, 8, 9];
        await rig.PassAsync(3000);
        Check.Equal(($"{Spring},{Flurry}", "3032,3085,3031"), (Held(rig), Outfit(rig).Split('|')[0]));

        // 沒在推的那幾派也一樣：拿了雙刀流換的那套暴擊，再拿靈活轉換還是留著。從頭挑會是別套
        await using var third = await StartAsheAsync();
        string Crit() => string.Join(',', third.Live.Current.Ways!.Single(w => w.Key == "crit").Core);
        await third.PickAsync(1, [Dual, 4, 5], 0);
        var kept = Crit();
        await third.PickAsync(2, [Nimble, 6, 7], 0);
        Check.Equal(($"{Dual},{Nimble}", kept), (Held(third), Crit()));
        int[] both = [Dual, Nimble];
        var fresh = string.Join(',', Ashe.Value.Fit.Ways(both, [], Ashe.Value.Fit.Choose(both, [])).Single(w => w.Key == "crit").Core);
        Check.True(third.Live.Current.Build!.Key != "crit" && fresh != kept, $"範例裡要真的有差，而且不是現在推的：從頭挑是 {fresh}");

        // 收回也一樣：純粹 - 法師讓法術那一派換了一套，收回之後兩套差不多好
        await using var other = await StartAsheAsync();
        string Cores() => string.Join('｜', other.Live.Current.Ways!.Select(w => $"{w.Key} {string.Join(',', w.Core)}"));
        await other.PickAsync(1, [Spring, 4, 5], 0);
        var before = Cores();
        await other.PickAsync(2, [PureMage, 6, 7], 0);
        Check.True(Cores() != before, $"範例裡要真的有換：{before}");
        other.Reader.Now = [PureMage, 6, 7];
        await other.PassAsync(3000);
        Check.Equal(($"{Spring}", before), (Held(other), Cores()));
    }

    [Test("各種搭配的成績：選定 2 秒沒再換才讀，進載入畫面還沒讀就馬上讀，只讀一次；換英雄重讀；可能會畫的圖也先存好")]
    public static async Task ReadsFit()
    {
        await using var rig = await Rig.StartAsync();
        (rig.Stats.Advice, rig.Stats.Fit) = (_ => Ashe.Value.Advice, _ => Ashe.Value.Fit);
        async Task<string> LockAsync(int champion, int wait)
        {
            await rig.PushAsync(Snap(GamePhase.Select, Mine(), champion, locked: true));
            await rig.PassAsync(wait);
            return string.Join(',', rig.Stats.FitCalls);
        }
        Check.Equal("", await LockAsync(22, 1900), "還不到 2 秒");
        Check.Equal("", await LockAsync(99, 1000), "換掉了，22 的不用讀");
        Check.Equal("99", await LockAsync(99, 1100));
        Check.Equal("99,22", await LockAsync(22, 3000), "換英雄");
        var images = Ashe.Value.Fit.Icons.Concat(Ashe.Value.Advice.Augments.Values.Where(a => !a.General).Select(a => a.IconPath)).ToList();
        Check.True(images.Count > 40 && images.All(rig.Stats.Images.Contains), "換上去的圖，開打後不能再抓");
        await rig.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22));
        await rig.EnterGameAsync();
        await rig.PassAsync(60_000);
        Check.Equal("99,22", string.Join(',', rig.Stats.FitCalls), "進遊戲不必再讀一次");

        await using var quick = await Rig.StartAsync();
        quick.Stats.Advice = Stats.Make;
        await quick.PushAsync(Snap(GamePhase.Select, Mine(), champion: 22, locked: true));
        await quick.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22));
        Check.Equal("22", string.Join(',', quick.Stats.FitCalls), "選定不到 2 秒就進載入畫面；只有一套出裝也要讀");
    }

    [Test("各種搭配的成績：評級關掉照樣讀，對局頁的出裝和流派跟著身上的裝備換；別的模式、沒有建議都不讀；讀不到就照平常的，一局只試一次")]
    public static async Task WithoutFit()
    {
        await using (var off = await StartAsheAsync(rate: false))
        {
            await off.WearAsync(3118, 4005);
            Check.Equal(("22", "ap", 12), (string.Join(',', off.Stats.FitCalls), off.Live.Current.Build!.Key!, off.Live.Current.Suited!.Count), "評級關掉");
            Check.True(off.Live.Current.Ways is { Count: > 1 } && off.Reader.Looks == 0, "畫面照樣不看");
        }
        foreach (var (why, supported, advice) in ((string, bool, Func<int, ChampionAdvice?>)[])[("別的模式", false, Stats.Make), ("沒有建議", true, _ => null)])
        {
            await using var other = await Rig.StartAsync();
            other.Stats.Advice = advice;
            await other.PushAsync(Snap(GamePhase.Loading, Ten(), champion: 22) with { Supported = supported });
            await other.PassAsync(5000);
            Check.Equal(0, other.Stats.FitCalls.Count, why);
        }
        foreach (var fit in (Func<int, Frostline.Stats.Fit?>[])[_ => null, _ => throw new HttpRequestException("祕密")])
        {
            await using var rig = await StartAsheAsync(fit);
            await rig.PickAsync(1, [Mage, 4, 5], 0);
            await rig.WearAsync(3118, 3020);
            Check.Equal(($"{Mage}", Usual, 1), (Held(rig), Outfit(rig), rig.Stats.FitCalls.Count));
            var plain = Ashe.Value.Advice.AugmentsByStage[2][Loop];
            var shown = await ShowAsync(rig, Loop, Dual, 20);
            Check.Equal((plain.Value, plain.Tier), (shown[Loop].Gain!.Value, shown[Loop].Tier!));
            Check.True(rig.Live.Current is { Ways: null, Suited: null } && shown.Values.All(o => o.Styles.Count == 0), "沒有流派可以寫，網頁照英雄頁的資料畫");
        }
    }

    [Test("身上有統計裡沒有的裝備就記進紀錄檔，同一件一場只記一次；認得的、半成品都不記")]
    public static async Task NotesUnknownItems()
    {
        var (lines, echo) = (new ConcurrentQueue<string>(), Log.Echo);
        Log.Echo = lines.Enqueue;
        try
        {
            await using var rig = await StartAsheAsync();
            foreach (var worn in (int[][])[[3032, 1026], [3032, 1026, 990001], [990001], [], [3032, 990001, 990002]]) { await rig.WearAsync(worn); await rig.PassAsync(1000); }
            Check.Equal("990001,990002", string.Join(',', lines.Where(l => l.Contains("統計裡沒有的裝備")).Select(l => l[^6..])));
        }
        finally { Log.Echo = echo; }
    }

    // ───────────────────────── 賽後核對 ─────────────────────────

    [Test("賽後核對：寫「n 次對 m 次」，不寫是誰；一次都沒判斷出來就不寫，看不出選哪一張時留一行線索")]
    public static async Task ChecksPicksAfterGame()
    {
        static async Task<(string Told, string Clue)> PlayAsync(int click)
        {
            var (lines, echo) = (new ConcurrentQueue<string>(), Log.Echo);
            Log.Echo = lines.Enqueue;
            try
            {
                await using var rig = await StartAsheAsync();
                var match = Match(1, ["敵1", "我"]);
                rig.History.Match = match with { Players = [match.Players[0] with { Augments = [9] }, match.Players[1] with { Augments = [1, 6, 8] }] };
                await rig.PickAsync(1, [1, 2, 3], click);
                await rig.PickAsync(2, [7, 8, 9], click + 1);
                await rig.PickAsync(3, [4, 5, 6], click + 1);
                await rig.PushAsync(Snap(GamePhase.Ended));
                await rig.PassAsync(15_000);
                Check.True(rig.Rating.Added > 0);
                return (string.Join('\n', lines.Where(l => l.Contains("海克斯判斷"))), lines.FirstOrDefault(l => l.Contains("看不出是哪一張")) ?? "");
            }
            finally { Log.Echo = echo; }
        }
        var (told, clue) = await PlayAsync(0);
        Check.True(told.EndsWith("海克斯判斷：3 次對 2 次") && told.Count(c => c == '\n') == 0, told);
        Check.True(!told.Contains("我") && !told.Contains("敵1"), "不寫是誰");
        Check.Equal("", clue, "都認得出來就不用線索");
        (told, clue) = await PlayAsync(7);
        Check.Equal("", told, "點的都不是卡片");
        Check.True(clue.EndsWith("秒前點了旁邊"), clue);
    }
}
