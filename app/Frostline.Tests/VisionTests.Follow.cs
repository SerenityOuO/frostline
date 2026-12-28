// 標籤要跟著卡片走：收起、放回、重抽、被別的視窗蓋住時，每一次看都要說得準哪幾張還看得到。
using Frostline.Vision;

namespace Frostline.Tests;

public static partial class VisionTests
{
    static readonly string[] Three = ["斗內", "閃光俠", "寶石手套"];

    [Test("收起：剛開始變淡就說看不到；放回來：快停好就說看得到，不必重讀")]
    public static async Task FoldAndUnfold()
    {
        foreach (var (w, h) in Sizes)
        {
            var desk = new Desk(w, h);
            desk.Screen.Show(Three);
            await desk.ExpectAsync("剛開", Three);
            desk.Screen.AddButton(FakeScreen.Blues[0]);
            var calls = desk.Ocr.Calls;
            for (var again = 0; again < 3; again++)
            {
                async Task StepAsync(double fade, double rims, bool here)
                {
                    desk.Screen.Fade(fade);
                    desk.Screen.Rims = rims;
                    var seen = await desk.LookAsync(.06);
                    Check.True(seen.Count == 3, "還是那三張");
                    Check.Equal(here ? string.Join("、", Three) : "", Here(seen), $"{w}×{h} 第 {again + 1} 次，剩 {fade:P0}、外框 {rims:P0}");
                }
                foreach (var fade in new[] { .96, .91, .8, .65, .3, 0, 0 }) await StepAsync(fade, again == 0 ? 1 : fade, false);   // 外框比旁邊的東西還暗，也不可以忘記是哪三張
                // 實錄：外框到四成時，標題已經九成清楚了
                foreach (var (fade, rims) in new[] { (.15, .3), (.5, .3), (.93, .45), (.96, .57) }) await StepAsync(fade, rims, false);
                foreach (var (fade, rims) in new[] { (.97, .75), (1, 1), (1, 1) }) await StepAsync(fade, rims, true);
            }
            Check.Equal(calls, desk.Ocr.Calls, "同一組牌，不必再辨識");
        }
    }

    [Test("開著的時候整個畫面忽明忽暗：標籤最多跟著收一次，之後不會一直閃；真的收起來還是照樣收")]
    public static async Task BrightnessPulses()
    {
        foreach (var deep in new[] { .04, .1, .2 })
        {
            var desk = new Desk(3840, 2160);
            desk.Screen.AddButton(FakeScreen.Blues[0]);
            desk.Screen.Show(Three);
            await desk.ExpectAsync("剛開", Three);
            int hidden = 0, blinks = 0;
            var here = true;
            for (var i = 1; i <= 200; i++)   // 12 秒，每 1.2 秒暗一次
            {
                desk.Screen.Fade(1 - deep * (1 - Math.Cos(i * Math.PI / 10)) / 2);
                var now = Here(await desk.LookAsync(.06)) != "";
                if (!now) hidden++;
                if (now != here) blinks++;
                here = now;
            }
            Check.True(blinks <= 2 && hidden <= 20, $"暗 {deep:P0}：收放 {blinks} 次、{hidden} 次看不到");
            desk.Screen.Fade(1);
            for (var i = 0; i < 5; i++) await desk.LookAsync(.06);
            foreach (var fade in new[] { .8, .55, .3 }) { desk.Screen.Fade(fade); await desk.LookAsync(.06); }
            Check.Equal("", Here(await desk.LookAsync(.06)), "真的收起來");
        }
    }

    [Test("開著的時候畫面整個變暗就停在那裡：半秒左右標籤就回來，不必把面板收起來再打開")]
    public static async Task BrightnessSettles()
    {
        foreach (var level in new[] { .95, .85, .75 })
        {
            var desk = new Desk(3840, 2160);
            desk.Screen.Show(Three);
            await desk.ExpectAsync("剛開", Three);
            var calls = desk.Ocr.Calls;
            desk.Screen.Fade(level);
            for (var i = 0; i < 12; i++) await desk.LookAsync(.06);
            Check.Equal(string.Join("、", Three), Here(await desk.LookAsync(.06)), $"剩 {level:P0}");
            Check.Equal(calls, desk.Ocr.Calls, "還是同一組，不必重讀");
            desk.Screen.Fade(1);
            for (var i = 0; i < 12; i++) await desk.LookAsync(.06);
            Check.Equal(string.Join("、", Three), Here(await desk.LookAsync(.06)), "亮回來");
        }
    }

    [Test("卡片真的換了位置，一秒後就跟過去")]
    public static async Task MovesAlong()
    {
        var desk = new Desk(3840, 2160);
        desk.Screen.Show(Three);
        await desk.ExpectAsync("剛開", Three);
        desk.Screen.Aside = .01;
        for (var i = 0; i < 25; i++) await desk.LookAsync(.06);
        var seen = await desk.LookAsync(.06);
        Check.Equal(string.Join("、", Three), Here(seen));
        Check.Near(1920 + (.01 - .148) * 2160, seen[1].Left, 6);
    }

    [Test("一張在翻牌或被蓋住，另外兩張一直看得到；換好了才報新的那張")]
    public static async Task EachCardAlone()
    {
        var desk = new Desk(3840, 2160);
        desk.Screen.Show(Three);
        await desk.ExpectAsync("剛開", Three);
        var calls = desk.Ocr.Calls;
        async Task StepAsync(string why, params string[] names) => Check.Equal(string.Join("、", names), Here(await desk.LookAsync(.06)), why);

        desk.Screen.Above.Add((0, .37, .3, .1, (60, 50, 40)));
        for (var i = 0; i < 5; i++) await StepAsync("中間那張被蓋住", "斗內", "寶石手套");
        desk.Screen.Above.Clear();
        await StepAsync("又回來了", Three);
        Check.Equal(calls, desk.Ocr.Calls, "還是同一張，不必重讀");

        desk.Screen.Show("斗內", "", "寶石手套");
        for (var i = 0; i < 5; i++) await StepAsync("翻到背面", "斗內", "寶石手套");
        desk.Screen.Show("斗內", "巨像之勇氣", "寶石手套");
        await StepAsync("剛翻過來，還不知道停好了沒", "斗內", "寶石手套");
        await StepAsync("停好了", "斗內", "巨像之勇氣", "寶石手套");
        Check.Equal(1, desk.Ocr.CardsIn(calls), "只讀換掉的那張");
    }

    [Test("滑鼠移到卡片上，整張蓋過一層金光又退掉：標籤都不動，也不必重讀")]
    public static async Task HoverChangesNothing()
    {
        foreach (var (w, h) in Sizes)
        {
            var desk = new Desk(w, h);
            desk.Screen.Show(Three);
            await desk.ExpectAsync("剛開", Three);
            var calls = desk.Ocr.Calls;
            for (var card = 0; card < 3; card++)
                foreach (var amount in new[] { .03, .08, .15, .15, .1, .05, .01, .01, 0 })
                {
                    desk.Screen.Shine = (card, amount);
                    Check.Equal(string.Join("、", Three), Here(await desk.LookAsync(.06)), $"{w}×{h} 第 {card + 1} 張 {amount:P0}");
                }
            Check.Equal(calls, desk.Ocr.Calls);
        }
    }

    [Test("重抽的那張認出新的之前先留著舊的，讀過確定認不出來才拿掉")]
    public static async Task KeepsOldUntilRead()
    {
        var desk = new Desk { List = Without("溢流") };
        desk.Screen.Show(Three);
        await desk.ExpectAsync("剛開", Three);
        desk.Screen.Show("斗內", "", "寶石手套");
        for (var i = 0; i < 40; i++) Check.True(await desk.LookAsync(.06) is [{ Here: true, Whole: true }, { Here: false }, { Here: true }], "還在翻");
        desk.Screen.Show("斗內", "溢流", "寶石手套");
        await desk.LookAsync(.06);
        Check.True(await desk.LookAsync(.06) is [{ Here: true, Whole: false }, { Here: true, Whole: false }], "名單沒有這張，剩兩張，而且要說不是整排都認得");
    }

    [Test("別的視窗蓋住時都不算看得到，但牌還在；關掉視窗馬上回來，不必重讀")]
    public static async Task CoveredByWindow()
    {
        // 實錄的「選項」和「離開遊戲」：都蓋住中間那張，和左右兩張靠內側的外框。大的那個連藍色按鈕也蓋住
        foreach (var (top, high) in new[] { (.12, .72), (.37, .16) })
        {
            var desk = new Desk(3840, 2160);
            desk.Screen.AddButton(FakeScreen.Blues[0]);
            desk.Screen.Show(Three);
            await desk.ExpectAsync("剛開", Three);
            var calls = desk.Ocr.Calls;
            desk.Screen.Above.Add((0, top, .46, high, (43, 43, 18)));
            for (var i = 0; i < 80; i++) Check.True(await desk.LookAsync(.06) is { Count: 3 } seen && Here(seen) == "", "蓋住了");
            desk.Screen.Above.RemoveAt(2);
            Check.Equal(string.Join("、", Three), Here(await desk.LookAsync(.06)), "關掉視窗");
            desk.Screen.Above.Add((.17, top, .1, high, (43, 43, 18)));
            Check.Equal("斗內", Here(await desk.LookAsync(.06)), "只蓋到中間和右邊相鄰的外框，標題都還露著，也算蓋住");
            desk.Screen.Above.RemoveAt(2);
            Check.Equal(string.Join("、", Three), Here(await desk.LookAsync(.06)), "又關掉");
            Check.Equal(calls, desk.Ocr.Calls, "不必重讀");
        }
    }

    [Test("藍色按鈕還在就只是收起來；按鈕也不見才說面板沒了。沒開過面板時不看按鈕")]
    public static async Task ButtonMeansFolded()
    {
        foreach (var (w, h) in Sizes)
        {
            var desk = new Desk(w, h);
            foreach (var blue in FakeScreen.Blues)
            {
                desk.Screen.AddButton(blue);
                Check.Equal(0, (await desk.LookAsync()).Count, "這場還沒開過");
                desk.Screen.Above.Clear();
            }
            Check.Equal(FakeScreen.Blues.Length, desk.Screen.Lines, "只看一條線");
            desk.Screen.Show(Three);
            await desk.ExpectAsync("剛開", Three);
            desk.Screen.Hide();
            foreach (var blue in FakeScreen.Blues)
            {
                desk.Screen.AddButton(blue);
                Check.True(await desk.LookAsync() is { Count: 3 } seen && Here(seen) == "", $"{w}×{h} 按鈕 {blue}");
                desk.Screen.Above.Clear();
                Check.Equal(0, (await desk.LookAsync()).Count, "按鈕也不見了");
            }
        }
    }

    [Test("花花綠綠的遊戲畫面、一整塊藍色都不會被當成藍色按鈕")]
    public static void NoFalseButton()
    {
        for (var round = 0; round < 60; round++)
        {
            var (w, h) = Sizes[round % 3];
            var screen = new FakeScreen(w, h, seed: round);
            Check.True(!Look(), $"第 {round} 張背景");
            foreach (var blue in FakeScreen.Blues)
            {
                screen.Above.Add((0, .7, .5, .2, blue.Flat));
                Check.True(!Look(), "沒有中間的圖示");
                screen.Above.Clear();
            }
            screen.AddButton(FakeScreen.Blues[round % FakeScreen.Blues.Length]);
            Check.True(Look(), "真的按鈕要認得");

            bool Look()
            {
                var (x, y, width) = AugmentPanelProbe.Button(w, h);
                var line = new byte[width * AugmentPanelProbe.Rows * 4];
                screen.Copy(x, y, width, AugmentPanelProbe.Rows, line);
                return AugmentPanelProbe.HasButton(new(line, 0, width, AugmentPanelProbe.Rows), h);
            }
        }
    }

    [Test("按在藍色按鈕上才算按到收起；按鈕不在、按在旁邊、遊戲視窗不在都不算")]
    public static async Task PressOnButton()
    {
        foreach (var (w, h) in Sizes)
        {
            var desk = new Desk(w, h);
            (desk.Screen.Left, desk.Screen.Top) = (-w, 70);
            Task<bool> PressAsync(double x, double y) => desk.Reader.IsFoldButtonAsync(1, (int)(w * -.5 + x * h), (int)(70 + y * h));
            Check.True(!await PressAsync(0, .79), "沒有按鈕");
            foreach (var blue in FakeScreen.Blues)
            {
                desk.Screen.AddButton(blue);
                foreach (var (x, y) in new[] { (0, .79), (-.09, .77), (.09, .815) }) Check.True(await PressAsync(x, y), $"{w}×{h} {blue} 按在 {x},{y}");
                foreach (var (x, y) in new[] { (0, .755), (0, .835), (-.105, .79), (.105, .79) }) Check.True(!await PressAsync(x, y), $"{w}×{h} 按在旁邊 {x},{y}");
                desk.Screen.InFront = false;
                Check.True(!await PressAsync(0, .79), "看不到遊戲視窗");
                desk.Screen.InFront = true;
                desk.Screen.Above.Clear();
            }
        }
    }

    [Test("第一次出現：翻牌和淡進來的時候不讀，停好的那一刻才報，不等下一次")]
    public static async Task WaitsUntilSettled()
    {
        var desk = new Desk(3840, 2160);
        await desk.ExpectAsync("還沒開");
        var from = desk.Clock.Now;
        desk.Screen.OnLook = () =>
        {
            var t = (desk.Clock.Now - from).TotalSeconds;
            desk.Screen.Show(t < .3 ? ["", "", ""] : Three);
            desk.Screen.Fade(1, [.. Enumerable.Repeat(Math.Min(1, t < .3 ? .9 + t : .3 + (t - .3) * 3.5), 3)]);
        };
        Check.Equal(string.Join("、", Three), Here(await desk.LookAsync(0)));
        Check.Near(.55, (desk.Clock.Now - from).TotalSeconds, .051, "0.5 秒停好");
        Check.Equal(1, desk.Ocr.Calls, "沒有去讀翻到一半的字");
    }

    [Test("第一次出現：三張先後停好，也是一起報，推薦才不會跳來跳去；有一張一直在動就不等它")]
    public static async Task AppearTogether()
    {
        var desk = new Desk();
        await desk.ExpectAsync("還沒開");
        async Task OpenAsync(string why, double third, params string[] names)
        {
            var from = desk.Clock.Now;
            desk.Screen.OnLook = () =>
            {
                var t = (desk.Clock.Now - from).TotalSeconds;
                desk.Screen.Show(t < .1 ? "" : Three[0], t < .25 ? "" : Three[1], t < third ? "" : Three[2]);
            };
            Check.Equal(string.Join("、", names), Here(await desk.LookAsync(0)), why);
            desk.Screen.OnLook = null;
            desk.Screen.Hide();
            await desk.ExpectAsync("關了");
        }
        await OpenAsync("0.4 秒時一起報", .4, Three);
        desk = new();
        await OpenAsync("第三張要 5 秒才停好", 5, "斗內", "閃光俠");
    }

    [Test("收起來時，畫面有一瞬間像四張卡、或截圖剛好失敗一次：還記得原本那三張。一直失敗才重來")]
    public static async Task HiccupWhileFolded()
    {
        var desk = new Desk(3840, 2160);
        desk.Screen.Show(Three);
        await desk.ExpectAsync("剛開", Three);
        desk.Screen.Hide();
        desk.Screen.AddButton(FakeScreen.Blues[0]);
        async Task KnowsAsync(int count, string why) => Check.Equal(count, (await desk.LookAsync(.06)).Count, why);
        await KnowsAsync(3, "收起來");
        for (var i = 0; i < 4; i++)   // 四段暗的，左右各一條亮的
        {
            var middle = (i - 1.5) * .3556;
            desk.Screen.Above.AddRange([(middle, .44, .25, .03, (20, 20, 20)), (middle - .139, .44, .02, .03, (170, 170, 170)), (middle + .139, .44, .02, .03, (170, 170, 170))]);
        }
        await KnowsAsync(3, "像四張卡的那一瞬間");
        desk.Screen.Above.RemoveRange(2, 12);
        await KnowsAsync(3, "又只剩按鈕");
        desk.Screen.Broken = true;
        await KnowsAsync(0, "截圖失敗");
        desk.Screen.Broken = false;
        await KnowsAsync(3, "又截得到了");
        desk.Screen.Broken = true;
        for (var i = 0; i < 20; i++) await KnowsAsync(0, "一直失敗");
        desk.Screen.Broken = false;
        await KnowsAsync(0, "失敗超過一秒就不沿用");
    }

    [Test("張數真的變了，0.2 秒後就跟過去")]
    public static async Task ThreeToFour()
    {
        var desk = new Desk(3840, 2160);
        desk.Screen.Show(Three);
        await desk.ExpectAsync("剛開", Three);
        string[] four = [.. Three, "巨像之勇氣"];
        desk.Screen.Show(four);
        IReadOnlyList<SeenAugment> seen = [];
        for (var i = 0; i < 6; i++) seen = await desk.LookAsync(.06);
        Check.Equal(string.Join("、", four), Here(seen));
    }

    [Test("下一組是比較暗的稀有度，外框只剩上一組的四成多：每一張都讀得到")]
    public static async Task DimmerRarity()
    {
        string[] bright = ["巨像之勇氣", "寶石手套", "大地覺醒"], plain = ["蠻力重擊", "手腳麻利", "急救箱"];   // 稜彩、銀
        foreach (var (w, h) in Sizes)
            foreach (int[] lit in new int[][] { [1], [0, 1, 2] })   // 讀上一組時，滑鼠停在中間那張上；或三張都特別亮
            {
                var desk = new Desk(w, h);
                desk.Screen.Show(bright);
                desk.Screen.Glow = (lit, 1.25);
                await desk.ExpectAsync("上一組", bright);
                desk.Screen.Glow = ([], 1);
                desk.Screen.Hide();
                await desk.ExpectAsync("選完了");
                desk.Screen.Show(plain);
                IReadOnlyList<SeenAugment> seen = [];
                for (var i = 0; i < 8; i++) seen = await desk.LookAsync(.06);
                Check.Equal(string.Join("、", plain), Here(seen), $"{w}×{h}，上一組亮了 {lit.Length} 張");
            }
    }

    [Test("同一個位置換成名字很像的另一張，不會當成原本那張")]
    public static async Task LooksAlikeIsAnother()
    {
        foreach (var (w, h) in Sizes)
        {
            var desk = new Desk(w, h);
            desk.Screen.Show("斗內", "閃光俠", "寶石手鍊");
            await desk.ExpectAsync("剛開", "斗內", "閃光俠", "寶石手鍊");
            desk.Screen.Hide();
            await desk.ExpectAsync("選完了");
            desk.Screen.Show("雪爆", "閃光彈", "寶石手套");
            await desk.ExpectAsync($"{w}×{h} 下一組", "雪爆", "閃光彈", "寶石手套");
        }
    }
}
