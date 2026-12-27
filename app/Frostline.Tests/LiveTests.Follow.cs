// 海克斯標籤要跟著卡片走：收起、放回、重抽、選完都要馬上反應，「是不是選完了」則要慢慢確定。
using Frostline.App.Overlay;
using Frostline.Live;

namespace Frostline.Tests;

public static partial class LiveTests
{
    /// <summary>現在的標籤，看不到的那幾張加括號。</summary>
    static string Labels(LiveState state) => string.Join(',', state.Augments?.Offers.Select(o => o.Here ? $"{o.Id}" : $"({o.Id})") ?? []);
    static string Labels(Rig rig) => Labels(rig.Live.Current);

    static async Task<Rig> StartOfferedAsync(int stage = 1)
    {
        var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        rig.Reader.Now = [1, 2, 3];
        await rig.MomentAsync(new(stage, 3, true, true));
        await rig.PassAsync(1000);
        Check.Equal("1,2,3", Labels(rig));
        return rig;
    }

    [Test("標籤：剛開打還問不到等級，牌先出現也看得到；問到了再更正是第幾次，那之前選完的也補報")]
    public static async Task BeforeLevelIsKnown()
    {
        await using var rig = await Rig.StartAsync();
        await rig.EnterGameAsync();
        await rig.PassAsync(3000);
        rig.Reader.Now = [1, 2, 3];
        await rig.PassAsync(600);
        Check.Equal(("1,2,3", 1), (Labels(rig), rig.Live.Current.Augments!.Stage), "先當成第 1 次");
        var from = rig.Changes.Count;
        await rig.MomentAsync(new(2, 7, true, true));
        await rig.PassAsync(1000);
        Check.True(rig.Live.Current.Augments!.Stage == 2 && rig.Changes.Skip(from).All(c => Labels(c.State) == "1,2,3"), "更正是第幾次，標籤不會斷");

        await rig.PushAsync(Snap(GamePhase.Idle));
        await rig.MomentAsync(new(2, 7, false, false));   // 客戶端離開對局之後才說的
        rig.Reader.Now = [4, 5, 6];
        await rig.EnterGameAsync();
        await rig.PassAsync(600);
        Check.Equal("4,5,6", Labels(rig), "上一場的不可以讓這一場變慢");
        await rig.PassAsync(200);
        await rig.ClickAsync(1);
        rig.Reader.Now = [];
        await rig.PassAsync(3000);
        Check.Equal(("(4),(5),(6)", 0), (Labels(rig), rig.Client.Picked), "標籤先收；現在報了，客戶端那邊不會收");
        await rig.MomentAsync(new(1, 3, true, true));
        await rig.PassAsync(100);
        Check.Equal(("", 1, "5"), (Labels(rig), rig.Client.Picked, Held(rig)), "問到了就補報");
    }

    [Test("標籤：收起、放回下一次看就跟著變，連按十次、收起再久都不算選完；真的選了才算一次")]
    public static async Task LabelsFollowFold()
    {
        await using var rig = await StartOfferedAsync();
        for (var i = 0; i < 10; i++)
        {
            rig.Reader.Away = [0, 1, 2];
            await rig.PassAsync(50);
            Check.Equal("(1),(2),(3)", Labels(rig), "收起");
            rig.Reader.Away = [];
            await rig.PassAsync(50);
            Check.Equal("1,2,3", Labels(rig), "放回");
        }
        rig.Reader.Away = [0, 1, 2];
        await rig.PassAsync(60_000);
        await rig.MomentAsync(new(1, 3, true, false));   // 復活很久了，沒有別的理由再看
        await rig.PassAsync(120_000);
        Check.Equal(("(1),(2),(3)", 0), (Labels(rig), rig.Client.Picked), "收起來看地圖，還是同一次");
        rig.Reader.Away = [];
        await rig.PassAsync(50);
        Check.Equal(("1,2,3", 1, 0), (Labels(rig), rig.Live.Current.Augments!.Stage, rig.Client.Picked), "收起很久再打開，一樣馬上出現");

        await rig.PassAsync(200);
        await rig.ClickAsync(1);
        rig.Reader.Now = [];
        await rig.PassAsync(50);
        Check.Equal(("(1),(2),(3)", 0), (Labels(rig), rig.Client.Picked), "標籤先收，選完了沒有晚一點再確定");
        await rig.PassAsync(1300);
        Check.Equal(("", 1, "2"), (Labels(rig), rig.Client.Picked, Held(rig)));
    }

    [Test("標籤：重抽或蓋住一張只影響那一張；全部被別的視窗蓋住也不算選完")]
    public static async Task LabelsEachAlone()
    {
        await using var rig = await StartOfferedAsync();
        var from = rig.Changes.Count;
        rig.Reader.Away = [1];
        await rig.PassAsync(600);
        Check.Equal("1,(2),3", Labels(rig), "中間那張在翻");
        (rig.Reader.Now, rig.Reader.Away) = ([1, 9, 3], []);
        await rig.PassAsync(50);
        Check.Equal(("1,9,3", 1, 0), (Labels(rig), rig.Live.Current.Augments!.Stage, rig.Client.Picked), "換好馬上就有，還是同一次");
        Check.True(rig.Changes.Skip(from).All(c => Labels(c.State).StartsWith("1,") && Labels(c.State).EndsWith(",3")), "另外兩張從頭到尾都在");

        rig.Reader.Away = [0, 1, 2];
        await rig.PassAsync(60_000);
        Check.Equal(("(1),(9),(3)", 0), (Labels(rig), rig.Client.Picked), "打開選項視窗");
        rig.Reader.Away = [];
        await rig.PassAsync(50);
        Check.Equal("1,9,3", Labels(rig));
    }

    [Test("標籤：點了卡片就算外框或按鈕慢一點消失也是選完；點收起面板的按鈕不是")]
    public static async Task PickedWhileFading()
    {
        await using var rig = await StartOfferedAsync();
        await rig.ClickAsync(ReaderFake.Button.X, ReaderFake.Button.Y);
        rig.Reader.Away = [0, 1, 2];
        await rig.PassAsync(10_000);
        Check.Equal(0, rig.Client.Picked, "收起來");
        rig.Reader.Away = [];
        await rig.PassAsync(3000);
        await rig.ClickAsync(2);
        rig.Reader.Away = [0, 1, 2];
        await rig.PassAsync(1300);
        Check.Equal((1, "3"), (rig.Client.Picked, Held(rig)));
    }

    [Test("標籤：按下收起按鈕就先收，不等卡片；打開時等卡片真的出現。按這兩下不影響之後認得選了哪一張")]
    public static async Task PressFoldsAtOnce()
    {
        await using var rig = await StartOfferedAsync();
        async Task PressAsync()
        {
            rig.Mouse = (true, ReaderFake.Button.X, ReaderFake.Button.Y);
            await rig.PassAsync(50);
            rig.Mouse = default;
        }
        await rig.ClickAsync(0);   // 按著又拖開，沒選成
        await PressAsync();
        Check.Equal("(1),(2),(3)", Labels(rig), "卡片還在，標籤先收");
        await rig.PassAsync(150);
        rig.Reader.Away = [0, 1, 2];
        await rig.PassAsync(150);
        await PressAsync();
        await rig.PassAsync(150);
        Check.Equal("(1),(2),(3)", Labels(rig), "卡片還沒回來，不可以先有字");
        rig.Reader.Away = [];
        await rig.PassAsync(50);
        Check.Equal(("1,2,3", 0), (Labels(rig), rig.Client.Picked), "卡片一回來就跟著出現");
        await rig.PassAsync(200);
        await rig.ClickAsync(1);
        rig.Reader.Now = [];
        await rig.PassAsync(1300);
        Check.Equal((1, "2"), (rig.Client.Picked, Held(rig)), "前面按的都不算");

        await using var rerolled = await StartOfferedAsync();
        rerolled.Reader.Away = [1];
        await rerolled.PassAsync(200);
        await rerolled.ClickAsync(ReaderFake.Button.X, ReaderFake.Button.Y);
        (rerolled.Reader.Now, rerolled.Reader.Away) = ([1, 9, 3], []);
        await rerolled.PassAsync(100);
        Check.Equal("(1),(9),(3)", Labels(rerolled), "按下收起的時候重骰的那張剛好換好，標籤不可以又跳出來");

        await using var folded = await StartOfferedAsync();
        await folded.ClickAsync(0);
        await folded.ClickAsync(ReaderFake.Button.X, ReaderFake.Button.Y);
        folded.Reader.Away = [0, 1, 2];
        await folded.PassAsync(10_000);
        Check.Equal(0, folded.Client.Picked, "點過卡片又按收起，是收起來，不是選了那張");
    }

    [Test("標籤：按了收起按鈕、面板卻沒收，標籤 1.2 秒後自己回來；這段時間選了卡片照樣算")]
    public static async Task PressWithoutFold()
    {
        await using var rig = await StartOfferedAsync();
        rig.Mouse = (true, ReaderFake.Button.X, ReaderFake.Button.Y);
        await rig.PassAsync(1100);
        Check.Equal(("(1),(2),(3)", 0), (Labels(rig), rig.Client.Picked));
        await rig.PassAsync(200);
        Check.Equal(("1,2,3", 0), (Labels(rig), rig.Client.Picked), "按著不放也一樣");
        rig.Mouse = default;
        await rig.PassAsync(100);
        await rig.ClickAsync(ReaderFake.Button.X, ReaderFake.Button.Y);
        await rig.ClickAsync(2);
        rig.Reader.Now = [];
        await rig.PassAsync(1300);
        Check.Equal(("", 1, "3"), (Labels(rig), rig.Client.Picked, Held(rig)));
    }

    [Test("標籤：點完一張馬上接著下一組，算選完一次，標籤直接換成新的；沒看到點哪張、過一陣子換成全新的也算")]
    public static async Task NextSetRightAway()
    {
        await using var rig = await StartOfferedAsync(2);
        await rig.ClickAsync(0);
        rig.Reader.Now = [4, 5, 6];
        await rig.PassAsync(100);
        Check.Equal(("4,5,6", 3, 1, "1"), (Labels(rig), rig.Live.Current.Augments!.Stage, rig.Client.Picked, Held(rig)));
        rig.Reader.Away = [0, 1, 2];
        await rig.PassAsync(2000);
        (rig.Reader.Now, rig.Reader.Away) = ([7, 8, 9], []);
        await rig.PassAsync(100);
        Check.Equal(("7,8,9", 4, 2, "1"), (Labels(rig), rig.Live.Current.Augments!.Stage, rig.Client.Picked, Held(rig)));
    }

    [Test("標籤：三張接連重骰，中間有一下子一張都看不到，新牌又先後翻好：不算選完")]
    public static async Task RerollAllThree()
    {
        foreach (var takes in new[] { 1.0, 20, 40, 60, 80, 100 })
            foreach (var gap in new[] { 60, 100, 150, 250 })
            {
                await using var rig = await StartOfferedAsync(2);
                rig.Reader.Slow = (rig.Time, takes);
                await rig.PassAsync(500);
                rig.Reader.Away = [0, 1, 2];
                await rig.PassAsync(700);
                foreach (var (now, away) in new (int[], int[])[] { ([4, 2, 3], [1, 2]), ([4, 5, 3], [2]), ([4, 5, 6], []) })
                {
                    (rig.Reader.Now, rig.Reader.Away) = (now, away);
                    await rig.PassAsync(gap);
                }
                await rig.PassAsync(2000);
                Check.Equal(("4,5,6", 2, 0), (Labels(rig), rig.Live.Current.Augments!.Stage, rig.Client.Picked), $"看一次 {takes} 毫秒，新牌相隔 {gap} 毫秒");
            }
    }

    [Test("標籤：先當成選完了，一分鐘內同一組又出現就馬上回來；過了一分鐘才不再盯著")]
    public static async Task ReturnsWithinAMinute()
    {
        await using var rig = await StartOfferedAsync();
        rig.Reader.Now = [];
        await rig.PassAsync(3000);
        Check.Equal(("", 1), (Labels(rig), rig.Client.Picked));
        await rig.MomentAsync(new(2, 3, false, false));
        await rig.PassAsync(50_000);
        rig.Reader.Now = [1, 2, 3];
        await rig.PassAsync(50);
        Check.Equal(("1,2,3", 1, 0), (Labels(rig), rig.Live.Current.Augments!.Stage, rig.Client.Picked), "不等第二次");
        rig.Reader.Now = [];
        await rig.PassAsync(3000);
        (rig.Reader.Now, rig.Reader.Away) = ([1, 2, 3], [1]);
        await rig.PassAsync(200);
        Check.Equal(("1,(2),3", 1, 0), (Labels(rig), rig.Live.Current.Augments!.Stage, rig.Client.Picked), "有一張剛好被蓋住，也是同一組");
        rig.Reader.Now = [];
        await rig.PassAsync(65_000);
        var looks = rig.Reader.Looks;
        await rig.PassAsync(10_000);
        Check.Equal((looks, 1), (rig.Reader.Looks, rig.Client.Picked));
    }

    [Test("標籤：收起時又打開選項視窗，連按鈕都蓋住而先當成選完；關掉視窗後會一直等到牌再打開")]
    public static async Task ButtonComesBack()
    {
        await using var rig = await StartOfferedAsync();
        rig.Reader.Away = [0, 1, 2];
        await rig.PassAsync(2000);
        rig.Reader.Now = [];
        await rig.PassAsync(3000);
        Check.Equal(1, rig.Client.Picked, "什麼都看不到了，先當成選完");
        await rig.MomentAsync(new(2, 3, false, false));
        rig.Reader.Now = [1, 2, 3];
        await rig.PassAsync(120_000);
        Check.Equal(("", 1), (Labels(rig), rig.Client.Picked), "只有按鈕，還不能確定是哪一次的");
        rig.Reader.Away = [];
        await rig.PassAsync(50);
        Check.Equal(("1,2,3", 1, 0), (Labels(rig), rig.Live.Current.Augments!.Stage, rig.Client.Picked));
    }

    // ───────────────────────── 從畫面到標籤要多久 ─────────────────────────

    // 實錄（4K）逐格量的：放開按鈕之後過幾秒，面板還剩幾成。打開時標題先亮，外框慢一點
    static readonly (double At, double Left)[] Folding = [(0, 1), (.1, .965), (.2, .915), (.3, .82), (.4, .69), (.6, .35), (1, 0)],
        Unfolding = [(0, 0), (.02, .64), (.05, .81), (.1, .86), (.2, .92), (.28, .98), (.4, 1)], Rims = [(0, .25), (.05, .29), (.07, .4), (.1, .52), (.12, .67), (.15, .81), (.2, .95), (.25, 1)];
    static double At((double At, double Left)[] curve, double t)
    {
        for (var i = 1; i < curve.Length; i++)
            if (t < curve[i].At) return curve[i - 1].Left + (curve[i].Left - curve[i - 1].Left) * (t - curve[i - 1].At) / (curve[i].At - curve[i - 1].At);
        return curve[^1].Left;
    }

    static void Draw(VisionTests.FakeScreen screen, (double At, double Left)[] curve, double t)
    {
        screen.Fade(At(curve, t));
        screen.Rims = curve == Unfolding ? Math.Min(1, At(Rims, t) / Math.Max(.01, At(curve, t))) : 1;
    }

    /// <summary>用真的讀取程式看假的遊戲畫面。每一次收起、放回都從不同的時刻開始，最慢的那次才量得到。</summary>
    static async Task FollowScreenAsync(Func<Rig, VisionTests.FakeScreen, Func<(double, double)[], double, bool, Task<double>>, Task> test)
    {
        await using var rig = await Rig.StartAsync();
        var screen = new VisionTests.FakeScreen(1920, 1080);
        rig.Stats.AugmentList = VisionTests.Known;
        rig.Reader.Watch(screen, new VisionTests.CountingOcr().Load, rig.Time);
        screen.Show("斗內", "閃光俠", "寶石手套");
        screen.AddButton(VisionTests.FakeScreen.Blues[0]);
        await rig.EnterGameAsync();
        await rig.MomentAsync(new(1, 3, true, true));
        await rig.PassAsync(2000);
        await rig.UntilAsync(() => rig.Live.Current.Augments is { Offers: [{ Here: true }, { Here: true }, { Here: true }] }, "一開始三張都有標籤");

        // 畫面照 curve 變，回報從「剩 seen 這麼多」（打開時看外框）到「每一張標籤都通知要變成 here」過了幾毫秒
        await test(rig, screen, async (curve, seen, here) =>
        {
            var from = rig.Time.Now;
            screen.OnLook = () => Draw(screen, curve, (rig.Time.Now - from).TotalSeconds);
            var start = Enumerable.Range(0, 1000).First(ms => here ? At(Rims, ms / 1000.0) >= seen : At(curve, ms / 1000.0) <= seen);
            await rig.PassAsync(1200);
            var told = rig.Changes.First(c => c.At > from && c.State.Augments!.Offers.All(o => o.Here == here)).At;
            Check.True(rig.Client.Picked == 0 && rig.Live.Current.Augments!.Offers.All(o => o.Here == here));
            return (told - from).TotalMilliseconds - start;
        });
    }

    static void CheckQuick(string what, List<double> took)
    {
        Console.WriteLine($"    量測：{what} 到標籤開始變化 {took.Min():0}～{took.Max():0} 毫秒，全部變完最慢 {took.Max() + AugmentsView.Fade.TotalMilliseconds:0} 毫秒");
        Check.True(took.Max() <= 100, "0.1 秒內要開始");
        Check.True(took.Max() + AugmentsView.Fade.TotalMilliseconds <= 250, "0.25 秒內要完成");
    }

    [Test("時間：第一次出現，三張都停好後半秒內標籤就一起出現，不必等等級")]
    public static async Task FirstIsQuick()
    {
        const double Settles = 570;   // 實錄：卡片亮起來到停好要 0.57 秒，中間讀不到字
        List<double> took = [];
        for (var phase = 0; phase < 500; phase += 100)
        {
            await using var rig = await Rig.StartAsync();
            var screen = new VisionTests.FakeScreen(1920, 1080);
            rig.Stats.AugmentList = VisionTests.Known;
            rig.Reader.Watch(screen, new VisionTests.CountingOcr().Load, rig.Time);
            await rig.EnterGameAsync();
            await rig.PassAsync(1000 + phase);
            var from = rig.Time.Now;
            screen.Show("斗內", "閃光俠", "寶石手套");
            screen.OnLook = () => screen.Fade(Math.Min(1, (rig.Time.Now - from).TotalMilliseconds / Settles));
            await rig.PassAsync(2000);
            took.Add((rig.Changes.First(c => c.State.Augments is { Offers.Count: 3 }).At - from).TotalMilliseconds - Settles);
        }
        Console.WriteLine($"    量測：第一次出現：三張都停好 到標籤出現 {took.Min():0}～{took.Max():0} 毫秒");
        Check.True(took.Min() >= 0 && took.Max() <= 500, "還沒開過的時候半秒才看一次，最慢就是這樣");
    }

    [Test("時間：按收起，卡片開始變淡 0.1 秒內標籤就開始淡出，0.25 秒內完成")]
    public static Task FoldIsQuick() => FollowScreenAsync(async (rig, _, change) =>
    {
        List<double> took = [];
        for (var phase = 0; phase < 80; phase += 10)
        {
            await rig.PassAsync(1000 + phase);
            took.Add(await change(Folding, .98, false));
            await change(Unfolding, 1, true);
        }
        CheckQuick("收起：卡片看得出變淡", took);
    });

    [Test("時間：從別的視窗切回遊戲馬上按收起，標籤 0.3 秒內就開始淡出")]
    public static Task FoldAfterComingBack() => FollowScreenAsync(async (rig, screen, change) =>
    {
        List<double> took = [];
        for (var phase = 0; phase < 500; phase += 70)
        {
            await rig.PassAsync(1000);
            rig.Front = false;
            await rig.PassAsync(3000 + phase);
            rig.Front = true;
            await rig.PassAsync(20);
            var from = rig.Time.Now;
            rig.Mouse = (true, 960, 855);
            await rig.PassAsync(100);
            rig.Mouse = default;
            screen.OnLook = () => Draw(screen, Folding, Math.Max(0, (rig.Time.Now - from).TotalSeconds - .15));
            await rig.PassAsync(2000);
            took.Add((rig.Changes.First(c => c.At > from && c.State.Augments!.Offers.All(o => !o.Here)).At - from).TotalMilliseconds);
            await change(Unfolding, 1, true);
        }
        Console.WriteLine($"    量測：切回遊戲馬上按收起，標籤 {took.Min():0}～{took.Max():0} 毫秒開始變化");
        Check.True(took.Max() <= 300 && rig.Client.Picked == 0, "0.3 秒內要開始，也不算選完");
    });

    [Test("時間：按下收起按鈕，卡片都還沒動，標籤 0.1 秒內就開始淡出，0.25 秒內完成")]
    public static Task PressIsQuick() => FollowScreenAsync(async (rig, screen, change) =>
    {
        List<double> took = [];
        for (var phase = 0; phase < 80; phase += 10)
        {
            await rig.PassAsync(1000 + phase);
            var from = rig.Time.Now;
            rig.Mouse = (true, 960, 855);
            await rig.PassAsync(110);
            rig.Mouse = default;
            took.Add((rig.Changes.First(c => c.At > from && c.State.Augments!.Offers.All(o => !o.Here)).At - from).TotalMilliseconds);
            screen.OnLook = () => Draw(screen, Folding, Math.Max(0, (rig.Time.Now - from).TotalSeconds - .15));
            await rig.PassAsync(3000);
            Check.True(rig.Client.Picked == 0 && rig.Live.Current.Augments!.Offers.All(o => !o.Here), "收起來之後就照卡片走");
            await change(Unfolding, 1, true);
        }
        CheckQuick("按下收起", took);
    });

    [Test("時間：按放回，卡片快停好才開始淡入，不會浮在空的地方；0.1 秒內開始、0.25 秒內完成")]
    public static Task UnfoldIsQuick() => FollowScreenAsync(async (rig, _, change) =>
    {
        List<double> took = [];
        for (var phase = 0; phase < 80; phase += 10)
        {
            await rig.PassAsync(1000 + phase);
            await change(Folding, .98, false);
            took.Add(await change(Unfolding, .65, true));
        }
        Check.True(took.Min() >= 0, "卡片還很淡的時候不可以出現");
        CheckQuick("放回：外框亮到六成五", took);
    });

    [Test("時間：重骰一張，舊的 0.1 秒內就開始淡；新的停好後 0.2 秒內出現；另外兩張從頭到尾都在")]
    public static Task RerollIsQuick() => FollowScreenAsync(async (rig, screen, _) =>
    {
        const double Settles = 600;   // 實錄：舊的一格內就不見，新的 0.6 秒才停好
        List<double> olds = [], news = [];
        for (var i = 0; i < 8; i++)
        {
            await rig.PassAsync(1000 + i * 10);
            var (from, seen, next) = (rig.Time.Now, rig.Changes.Count, new[] { "巨像之勇氣", "閃光俠" }[i % 2]);
            screen.OnLook = () =>
            {
                var t = (rig.Time.Now - from).TotalMilliseconds / Settles;
                screen.Show("斗內", t < .4 ? "" : next, "寶石手套");
                screen.Fade(1, 1, Math.Min(1, t < .4 ? .9 : .5 + (t - .4) / .6 * .5), 1);
            };
            await rig.PassAsync(1500);
            var changes = rig.Changes.Skip(seen).ToList();
            olds.Add((changes.First(c => !c.State.Augments!.Offers[1].Here).At - from).TotalMilliseconds);
            news.Add((changes.First(c => c.State.Augments!.Offers[1] is { Here: true } o && o.Name == next).At - from).TotalMilliseconds - Settles);
            Check.True(changes.All(c => c.State.Augments!.Offers is [{ Here: true, Name: "斗內" }, _, { Here: true, Name: "寶石手套" }]), "另外兩張不可以閃");
        }
        CheckQuick("重骰：舊的那張不見", olds);
        Console.WriteLine($"    量測：重骰：新的那張停好 到標籤出現 {news.Min():0}～{news.Max():0} 毫秒");
        Check.True(news.Min() >= 0 && news.Max() <= 200 && rig.Client.Picked == 0);
    });

    [Test("時間：點了一張，卡片開始消失 0.1 秒內標籤就開始淡出，0.25 秒內完成；之後才確定選完，而且記得是哪一張")]
    public static async Task PickIsQuick()
    {
        List<double> took = [];
        for (var phase = 0; phase < 80; phase += 20)
            await FollowScreenAsync(async (rig, screen, change) =>
            {
                await rig.PassAsync(phase);
                var card = rig.Live.Current.Augments!.Offers[1];
                rig.Mouse = (true, card.Left + 50, card.Top + 50);
                await rig.PassAsync(60);
                rig.Mouse = default;
                screen.Above.Clear();   // 選完了，按鈕也跟著不見
                took.Add(await change(Folding, .98, false));
                await rig.PassAsync(1500);
                Check.Equal((1, $"{card.Id}", true), (rig.Client.Picked, Held(rig), rig.Live.Current.Augments is null));
            });
        CheckQuick("選完：卡片看得出變淡", took);
    }
}
