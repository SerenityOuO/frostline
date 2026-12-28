using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Frostline.Vision;

namespace Frostline.Tests;

public static partial class VisionTests
{
    static readonly (int W, int H)[] Sizes = [(3840, 2160), (2560, 1440), (1920, 1080)];

    internal static readonly Dictionary<int, AugmentInfo> Known = JsonDocument.Parse(Fixtures.Bytes("aramkit/res-augments.json")).RootElement.EnumerateObject()
        .Select(p => new AugmentInfo(int.Parse(p.Name), p.Value.GetProperty("name").GetString()!, p.Value.GetProperty("rarity").GetString()!, "")).ToDictionary(a => a.Id);

    static AugmentInfo Named(string name) => Known.Values.Single(a => a.Name == name);
    static Dictionary<int, AugmentInfo> Without(params string[] names) => Known.Values.Where(a => !names.Contains(a.Name)).ToDictionary(a => a.Id);

    /// <summary>一台假電腦：假的遊戲畫面、真的文字辨識、手動往前走的時鐘。</summary>
    sealed class Desk
    {
        public readonly FakeScreen Screen;
        public readonly CountingOcr Ocr = new();
        public readonly Clock Clock = new();
        public readonly AugmentReader Reader;
        public IReadOnlyDictionary<int, AugmentInfo> List = Known;

        public Desk(int width = 1920, int height = 1080, int left = 0, int top = 0)
        {
            Screen = new(width, height, left, top);
            Reader = new(Screen, Ocr.Load, Clock);
        }

        /// <summary>過半秒看一次，和正式的呼叫節奏一樣。</summary>
        public async Task<IReadOnlyList<SeenAugment>> LookAsync(double seconds = .5)
        {
            Clock.Now += TimeSpan.FromSeconds(seconds);
            return await Reader.ReadAsync(1, List);
        }

        public async Task ExpectAsync(string why, params string[] names) => Check.Equal(string.Join("、", names), Here(await LookAsync()), why);
    }

    /// <summary>這一刻看得到的那幾張。</summary>
    static string Here(IEnumerable<SeenAugment> seen) => string.Join("、", seen.Where(s => s.Here).Select(s => Known[s.Id].Name));

    // ───────────────────────── 比對 ─────────────────────────

    [Test("比對：固定測試資料全部符合")]
    public static void MatcherCases()
    {
        var matcher = new AugmentNameMatcher(Known.Values);
        using var cases = JsonDocument.Parse(Fixtures.Bytes("vision/matcher-cases.json"));
        List<string> wrong = [];
        void Compare(string[] texts, string[] want)
        {
            CardReading[] cards = [.. texts.Select(t => new CardReading(matcher.Match([t]), [t], null))];
            string[] got = [.. matcher.ResolveDuplicates(cards).Select(m => m.Verdict switch { MatchVerdict.Accepted => m.Augment!.Name, MatchVerdict.Uncertain => "?", _ => "" })];
            if (!got.SequenceEqual(want)) wrong.Add($"「{string.Join("、", texts)}」應該是「{string.Join("、", want)}」，結果是「{string.Join("、", got)}」");
        }
        static string[] Strings(JsonElement e) => [.. e.EnumerateArray().Select(x => x.GetString()!)];
        var single = cases.RootElement.GetProperty("single").EnumerateArray().ToList();
        var panel = cases.RootElement.GetProperty("panel").EnumerateArray().ToList();
        foreach (var c in single) Compare([c.GetProperty("text").GetString()!], [c.GetProperty("expect").GetString()!]);
        foreach (var c in panel) Compare(Strings(c.GetProperty("texts")), Strings(c.GetProperty("expect")));
        Check.True(single.Count + panel.Count >= 50, "固定測試資料不應該變少");
        Check.Equal("", string.Join(Environment.NewLine, wrong));
    }

    [Test("比對：換字高重讀，字不一樣但指向同一個才算數")]
    public static void MatcherCombine()
    {
        var matcher = new AugmentNameMatcher(Known.Values);
        MatchVerdict Read(params string[] passes) => AugmentNameMatcher.Combine([.. passes.Select(p => matcher.Match([p]))]).Verdict;
        Check.Equal(MatchVerdict.Accepted, Read("升級無盡之刀", "升級無盡之刀", "升級無盡之刀"), "刀和刃太像，每次都讀成一樣也要認得");
        Check.Equal(MatchVerdict.Uncertain, Read("大招覺醒", "大招覺醒"), "每次都讀成同一串，可能是名單沒有的新海克斯");
        Check.Equal(MatchVerdict.Accepted, Read("巨像之勇哭", "巨像之勇乞"), "每次錯的字不一樣，就是讀錯");
        Check.Equal(MatchVerdict.None, AugmentNameMatcher.Combine([]).Verdict, "沒有字可讀");
    }

    // ───────────────────────── 整條路 ─────────────────────────

    [Test("開啟時讀到三張與位置，關閉後回空清單")]
    public static async Task OpenAndClose()
    {
        foreach (var (w, h) in Sizes)
        {
            // 遊戲在主螢幕左上方的另一台螢幕，座標是負的
            var desk = new Desk(w, h, -w - 40, -300);
            await desk.ExpectAsync("還沒開");
            desk.Screen.Show("質變：稜鏡", "巨像之勇氣", "能力值堆堆堆起來！");
            var seen = await desk.LookAsync();
            Check.Equal("質變：稜鏡、巨像之勇氣、能力值堆堆堆起來！", string.Join("、", seen.Select(s => Known[s.Id].Name)), $"{w}×{h}");
            for (var i = 0; i < 3; i++)
            {
                Check.Near(-w - 40 + w / 2.0 + (i - 1) * .34 * h - .148 * h, seen[i].Left, .005 * h, "左緣");
                Check.Near(-300 + .18 * h, seen[i].Top, 1, "上緣");
                Check.Near(.296 * h, seen[i].Width, 1, "寬");
                Check.Near(.482 * h, seen[i].Height, 1, "高");
                Check.True(seen[i].Confidence is > .6 and <= 1, "把握要在 0～1");
            }
            desk.Screen.Hide();
            await desk.ExpectAsync("關了");
        }
    }

    [Test("沒開面板時只看一條線，連辨識引擎都不載入")]
    public static async Task ClosedIsCheap()
    {
        var desk = new Desk();
        for (var i = 0; i < 20; i++) await desk.ExpectAsync("沒開");
        Check.Equal(20, desk.Screen.Lines, "每次看一條線");
        Check.Equal(0, desk.Screen.Bands, "不截標題");
        Check.Equal(0, desk.Ocr.Loads, "不載入引擎");
    }

    [Test("標題沒變就不重讀，每次只看兩條線")]
    public static async Task ReadsOnlyWhenNeeded()
    {
        var desk = new Desk();
        desk.Screen.Show("斗內", "閃光俠", "寶石手套");
        await desk.ExpectAsync("剛開", "斗內", "閃光俠", "寶石手套");
        var (calls, lines, bands) = (desk.Ocr.Calls, desk.Screen.Lines, desk.Screen.Bands);
        for (var i = 0; i < 20; i++) await desk.ExpectAsync("沒變", "斗內", "閃光俠", "寶石手套");
        Check.Equal((calls, lines + 40, bands), (desk.Ocr.Calls, desk.Screen.Lines, desk.Screen.Bands), "不辨識、不截整塊標題");
        Check.Equal(1, desk.Ocr.Loads, "引擎只載入一次");
    }

    [Test("重骰一張只重讀那一張")]
    public static async Task Reroll()
    {
        var desk = new Desk(3840, 2160);
        desk.Screen.Show("縮小光線", "全部都給你", "寶石手鍊");
        await desk.ExpectAsync("剛開", "縮小光線", "全部都給你", "寶石手鍊");
        var calls = desk.Ocr.Calls;

        desk.Screen.Show("縮小光線", "", "寶石手鍊");
        await desk.ExpectAsync("翻牌中，中間那張還沒有字", "縮小光線", "寶石手鍊");
        Check.Equal(calls, desk.Ocr.Calls, "沒有字就不用辨識");

        desk.Screen.Show("縮小光線", "輕舞飛揚", "寶石手鍊");
        await desk.ExpectAsync("翻好了", "縮小光線", "輕舞飛揚", "寶石手鍊");
        Check.Equal(1, desk.Ocr.CardsIn(calls), "只讀換掉的那張");
    }

    [Test("同畫面兩張一樣的海克斯都要留著")]
    public static async Task SameTwice()
    {
        var desk = new Desk(2560, 1440);
        desk.Screen.Show("縮小光線", "全部都給你", "縮小光線");
        await desk.ExpectAsync("一開始就兩張一樣", "縮小光線", "全部都給你", "縮小光線");
        desk.Screen.Show("縮小光線", "縮小光線", "縮小光線");
        await desk.ExpectAsync("重骰成一樣的", "縮小光線", "縮小光線", "縮小光線");
    }

    [Test("四張卡，三種解析度")]
    public static async Task FourCards()
    {
        string[] names = ["坦克引擎", "彈珠台", "黎明使者之決意", "升級狂怒九頭蛇"];
        foreach (var (w, h) in Sizes)
        {
            var desk = new Desk(w, h);
            desk.Screen.Show(names);
            await desk.ExpectAsync($"{w}×{h}", names);
            var seen = await desk.LookAsync();
            for (var i = 0; i < 4; i++) Check.Near(w / 2.0 + (i - 1.5) * .3556 * h - .148 * h, seen[i].Left, .005 * h, "左緣");
        }
    }

    [Test("全部名稱 × 三種解析度：不可以認錯")]
    public static async Task EveryName()
    {
        foreach (var (w, h) in Sizes)
        {
            var desk = new Desk(w, h);
            string[] names = [.. Known.Values.OrderBy(a => a.Id * 7919 % 1009).Select(a => a.Name)];   // 固定的亂序，相近的名稱才不會老是同組
            int right = 0;
            List<string> wrong = [], missed = [];
            for (var i = 0; i < names.Length; i += 3)
            {
                string[] three = [names[i], names[(i + 1) % names.Length], names[(i + 2) % names.Length]];
                desk.Screen.Show(three, badge: i % 5 == 0);
                var seen = (await desk.LookAsync()).Where(s => s.Here).ToList();
                desk.Screen.Hide();
                await desk.ExpectAsync("換下一組之前先關掉");
                for (var k = 0; k < 3; k++)
                {
                    var here = seen.FirstOrDefault(s => Math.Abs(s.Left - (w / 2.0 + (k - 1) * .34 * h - .148 * h)) < .1 * h);
                    if (here is null) missed.Add(three[k]);
                    else if (Known[here.Id].Name == three[k]) right++;
                    else wrong.Add($"{three[k]}→{Known[here.Id].Name}");
                }
            }
            var total = right + wrong.Count + missed.Count;
            Console.WriteLine($"    {w}×{h}：{total} 個標題認對 {right}、認錯 {wrong.Count}、沒把握 {missed.Count}（{string.Join("、", missed)}）");
            Check.Equal("", string.Join("、", wrong), "認錯");
            Check.True(right >= total * .97, "認對的太少");
        }
    }

    [Test("讀不出來或名單沒有的，不可以硬給")]
    public static async Task NeverGuesses()
    {
        var desk = new Desk(3840, 2160) { List = Without("溢流", "大地覺醒") };
        desk.Screen.Show("溢流", "閃光彈", "大地覺醒");
        for (var i = 0; i < 8; i++) await desk.ExpectAsync("名單沒有兩邊那兩個", "閃光彈");

        // 拿英雄名字當標題：都不是海克斯
        using var file = JsonDocument.Parse(Fixtures.Bytes("aramkit/res-champions.json"));
        string[] champions = [.. file.RootElement.EnumerateObject().Select(p => p.Value.GetProperty("name").GetString()!).Where(n => Known.Values.All(a => a.Name != n)).Take(90)];
        List<string> guessed = [];
        foreach (var three in champions.Chunk(3))
        {
            desk.Screen.Show(three);
            await desk.LookAsync();   // 第一次只會說原本的牌不見了，接著才讀新的
            guessed.AddRange((await desk.LookAsync()).Where(s => s.Here).Select(s => $"{string.Join("／", three)}→{Known[s.Id].Name}"));
        }
        Check.True(champions.Length == 90, "英雄名單讀不到");
        Check.Equal("", string.Join("、", guessed), "把英雄名字認成海克斯");

        desk.Screen.Show("", "", "");
        desk.Screen.Scribble();
        await desk.ExpectAsync("標題的位置是亂畫的線");
    }

    [Test("一直讀不出來的卡不會每次都重讀")]
    public static async Task GivesUpForAWhile()
    {
        var desk = new Desk { List = Without("溢流") };
        desk.Screen.Show("溢流", "閃光彈", "大地覺醒");
        for (var i = 0; i < 6; i++) await desk.LookAsync();
        var calls = desk.Ocr.Calls;
        for (var i = 0; i < 6; i++) await desk.ExpectAsync("", "閃光彈", "大地覺醒");
        Check.True(desk.Ocr.Calls - calls <= 4, "3 秒內最多重讀一輪（四種字高各一次）");
    }

    [Test("標題上下移動也找得到，第一次沒讀到不影響後面")]
    public static async Task FindsMovedTitles()
    {
        foreach (var moved in new[] { -.0115, -.004, .004, .009 })
        {
            var desk = new Desk(3840, 2160);
            desk.Screen.TitleShift = moved;
            desk.Screen.Show("", "", "");
            await desk.ExpectAsync("卡片還在翻");
            desk.Screen.Show("巨像之勇氣", "純粹 - 法師", "斗內");
            await desk.ExpectAsync($"移動 {moved}H", "巨像之勇氣", "純粹 - 法師", "斗內");
            desk.Screen.Hide();
            await desk.ExpectAsync("關了");
            desk.Screen.Show("質變：金級", "雪爆", "大師鑄造");
            await desk.ExpectAsync("同一場第二次開", "質變：金級", "雪爆", "大師鑄造");
        }
    }

    [Test("花花綠綠的遊戲畫面和亮直條不會被當成選擇畫面")]
    public static void ProbeStaysClosed()
    {
        var random = new Random(5);
        for (var round = 0; round < 60; round++)
        {
            var (w, h) = Sizes[round % 3];
            var screen = new FakeScreen(w, h, seed: round);
            var (x, y, width) = AugmentPanelProbe.Line(w, h);
            var line = new byte[width * AugmentPanelProbe.Rows * 4];
            screen.Copy(x, y, width, AugmentPanelProbe.Rows, line);
            Check.True(AugmentPanelProbe.Analyze(line, width, x, w, h) is null, $"第 {round} 張背景");

            for (var i = 0; i < line.Length; i++) line[i] = 20;
            for (var bars = random.Next(4, 26); bars > 0; bars--)
            {
                int at = random.Next(width - 40), wide = random.Next(4, 30);
                for (var row = 0; row < AugmentPanelProbe.Rows; row++) Array.Fill(line, (byte)random.Next(80, 255), (row * width + at) * 4, wide * 4);
            }
            Check.True(AugmentPanelProbe.Analyze(line, width, x, w, h) is null, $"第 {round} 張直條");
        }
    }

    [Test("探測線在各種解析度都抓得到三張與四張")]
    public static async Task ProbeEverySize()
    {
        foreach (var (w, h) in new[] { (1920, 1200), (3440, 1440), (1600, 900), (1280, 1024) })
            foreach (var count in new[] { 3, 4 })
            {
                if (w == 1280 && count == 4) continue;   // 四張卡在 5:4 的畫面放不下
                var desk = new Desk(w, h);
                string[] names = ["閃光彈", "巨像之勇氣", "寶石手套", "大師鑄造"];
                desk.Screen.Show(names[..count]);
                Check.Equal(count, (await desk.LookAsync()).Count, $"{w}×{h} {count} 張");
            }
    }

    // ───────────────────────── 狀態與例外 ─────────────────────────

    [Test("遊戲不在前景、大小異常、名單是空的，都不看畫面")]
    public static async Task IgnoresOddWindows()
    {
        foreach (var (w, h) in new[] { (0, 0), (200, 100), (800, 500), (1080, 1920) })
        {
            var odd = new Desk(w, h);
            await odd.ExpectAsync($"{w}×{h}");
            Check.Equal(0, odd.Screen.Lines, "不用截圖");
        }
        var desk = new Desk();
        desk.Screen.Show("斗內", "閃光俠", "寶石手套");
        desk.Screen.InFront = false;
        await desk.ExpectAsync("切出去了");
        desk.Screen.InFront = true;
        await desk.ExpectAsync("切回來", "斗內", "閃光俠", "寶石手套");
        desk.List = new Dictionary<int, AugmentInfo>();
        await desk.ExpectAsync("還沒有名單");

        var real = new GameScreen();
        Check.True(real.Find(0) is null && real.Find(0x7FFFFFF0) is null, "視窗不存在");
    }

    [Test("視窗移動時位置跟著走，改大小會重新對位")]
    public static async Task WindowMoves()
    {
        var desk = new Desk();
        desk.Screen.Show("斗內", "閃光俠", "寶石手套");
        var before = await desk.LookAsync();
        var calls = desk.Ocr.Calls;
        (desk.Screen.Left, desk.Screen.Top) = (500, -70);
        var after = await desk.LookAsync();
        Check.True(before.Zip(after).All(x => x.Second.Left - x.First.Left == 500 && x.Second.Top - x.First.Top == -70 && x.First.Id == x.Second.Id), "位置要跟著視窗");
        Check.Equal(calls, desk.Ocr.Calls, "只是移動，不用重讀");
        desk.Screen.Resize(2560, 1440);
        desk.Screen.Show("斗內", "閃光俠", "寶石手套");
        Check.True((await desk.LookAsync()) is [{ Width: 426 }, _, _], "改用新的大小");
    }

    [Test("名單有變才重建比對表")]
    public static async Task ListChanges()
    {
        var desk = new Desk { List = Without("閃光俠") };
        desk.Screen.Show("斗內", "閃光俠", "寶石手套");
        await desk.ExpectAsync("名單還是舊的", "斗內", "寶石手套");
        desk.List = Known;
        await desk.ExpectAsync("名單更新了", "斗內", "閃光俠", "寶石手套");
        var calls = desk.Ocr.Calls;
        desk.List = new Dictionary<int, AugmentInfo>(Known);
        await desk.ExpectAsync("換了一份內容相同的名單", "斗內", "閃光俠", "寶石手套");
        Check.Equal(calls, desk.Ocr.Calls, "內容一樣就不用重來");
    }

    [Test("系統沒有繁體中文辨識：說一次，之後都回空清單")]
    public static async Task NoChineseOcr()
    {
        var loads = 0;
        var screen = new FakeScreen(1920, 1080);
        screen.Show("斗內", "閃光俠", "寶石手套");
        var reader = new AugmentReader(screen, () => { loads++; return null; }, new Clock());
        var log = await LoggedAsync(async () =>
        {
            await reader.PrepareAsync();
            for (var i = 0; i < 3; i++) Check.Equal(0, (await reader.ReadAsync(1, Known)).Count);
            reader.Release();
            for (var i = 0; i < 3; i++) Check.Equal(0, (await reader.ReadAsync(1, Known)).Count);
        });
        Check.Equal(1, loads, "只試一次");
        Check.Equal(1, log.Count, "只記一次");
        Check.True(log[0].Contains("沒有繁體中文的文字辨識"), log[0]);
        Check.Equal(0, screen.Lines, "不用再看畫面");
    }

    [Test("截圖或辨識失敗都回空清單，恢復後繼續用")]
    public static async Task SurvivesFailures()
    {
        var desk = new Desk();
        desk.Screen.Show("斗內", "閃光俠", "寶石手套");
        var log = await LoggedAsync(async () =>
        {
            desk.Screen.Broken = true;
            for (var i = 0; i < 4; i++) await desk.ExpectAsync("截圖失敗");
            desk.Screen.Broken = false;
            desk.Ocr.Broken = true;
            for (var i = 0; i < 4; i++) await desk.ExpectAsync("辨識失敗");
            await desk.Reader.PrepareAsync();
        });
        Check.Equal(1, log.Count, "同一場只記一次");
        desk.Ocr.Broken = false;
        await desk.ExpectAsync("恢復", "斗內", "閃光俠", "寶石手套");
    }

    [Test("取消會丟取消例外，下一次照常")]
    public static async Task Cancels()
    {
        var desk = new Desk();
        desk.Screen.Show("斗內", "閃光俠", "寶石手套");
        using var stop = new CancellationTokenSource();
        desk.Ocr.During = stop.Cancel;
        var before = desk.List;
        desk.List = Without("斗內");   // 讀不出「斗內」就會想再讀一輪，這時要發現已經取消
        await Cancelled(desk.Reader.ReadAsync(1, desk.List, stop.Token));
        await Cancelled(desk.Reader.ReadAsync(1, desk.List, stop.Token));
        await Cancelled(desk.Reader.PrepareAsync(stop.Token));
        (desk.Ocr.During, desk.List) = (null, before);
        await desk.ExpectAsync("取消之後", "斗內", "閃光俠", "寶石手套");

        static async Task Cancelled(Task task)
        {
            try { await task; } catch (OperationCanceledException) { return; }
            throw new CheckFailed("應該要丟取消例外");
        }
    }

    [Test("同時呼叫也一次只做一件；讀到一半放掉也沒事")]
    public static async Task OneAtATime()
    {
        var desk = new Desk();
        desk.Screen.Show("斗內", "閃光俠", "寶石手套");
        desk.Ocr.During = () => Thread.Sleep(30);
        desk.Clock.Now += TimeSpan.FromSeconds(4);   // 先撥好再排隊：讀到一半時間突然往前跳，會被當成等太久
        var looks = Enumerable.Range(0, 6).Select(_ => desk.Reader.ReadAsync(1, Known)).ToList();
        desk.Reader.Release();
        looks.AddRange(Enumerable.Range(0, 3).Select(_ => desk.Reader.ReadAsync(1, Known)));
        foreach (var seen in await Task.WhenAll(looks)) Check.Equal(3, seen.Count);
        Check.Equal(1, desk.Ocr.MostAtOnce, "同時最多一件");
        Check.Equal(2, desk.Ocr.Loads, "放掉之後要重新載入引擎");
    }

    [Test("先準備好，第一次就不用等載入")]
    public static async Task PrepareLoadsEngine()
    {
        var desk = new Desk();
        await desk.Reader.PrepareAsync();
        Check.Equal(1, desk.Ocr.Loads, "載入引擎");
        Check.True(desk.Ocr.Calls > 0, "空跑一次");
        Check.Equal(0, desk.Screen.Lines, "準備時不看畫面");
        desk.Screen.Show("斗內", "閃光俠", "寶石手套");
        await desk.ExpectAsync("準備後第一次", "斗內", "閃光俠", "寶石手套");
        Check.Equal(1, desk.Ocr.Loads, "沿用同一個引擎");
    }

    [Test("看 1000 次之後，系統繪圖資源沒有增加")]
    public static async Task NoGdiLeak()
    {
        // 真的去複製螢幕，但內容換成假的選擇畫面，兩種截圖（一條線、標題橫帶）都會跑到
        // 每看一次都要等螢幕更新，所以分給四個一起看，一人 250 次
        var screens = Enumerable.Range(0, 4).Select(_ => new FakeScreen(1920, 1080)).ToList();
        var readers = screens.Select(s => new AugmentReader(new RealCopy(s), new CountingOcr().Load, new Clock())).ToList();
        async Task LookAsync(int who, int times)
        {
            var (fake, reader) = (screens[who], readers[who]);
            for (var i = 0; i < times; i++)
            {
                if (i % 20 == 0) fake.Hide(); else if (i % 20 == 10) fake.Show(i % 40 == 10 ? "巨像之勇氣" : "斗內", "閃光俠", "寶石手套");
                await reader.ReadAsync(1, Known);
            }
        }
        await Task.WhenAll(Enumerable.Range(0, 4).Select(who => Task.Run(() => LookAsync(who, 50))));
        var (drawing, user) = (GetGuiResources(-1, 0), GetGuiResources(-1, 1));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(who => Task.Run(() => LookAsync(who, 250))));
        Check.True(screens.Sum(s => s.Bands) >= 50, "標題橫帶也要有截到");
        Check.True(GetGuiResources(-1, 0) <= drawing, $"繪圖物件從 {drawing} 變成 {GetGuiResources(-1, 0)}");
        // 每條用過螢幕的執行緒，系統會替它留一個，執行緒收掉就還；真的有漏的話會多上千個
        Check.True(GetGuiResources(-1, 1) <= user + Environment.ProcessorCount, $"視窗物件從 {user} 變成 {GetGuiResources(-1, 1)}");
    }

    [Test("看一次的時間：真的截圖加真的辨識，4K 畫面，每種情況的中位數都在 60 毫秒內；開著沒變的時候不到 3% 的處理器", Quiet = true)]
    public static async Task CostPerLook()
    {
        var perMs = CyclesPerMs();
        var (fake, clock) = (new FakeScreen(3840, 2160), new Clock());
        var reader = new AugmentReader(new RealCopy(fake), new CountingOcr().Load, clock);
        await reader.PrepareAsync();
        async Task<double> MeasureAsync(string what, Action before)
        {
            List<double> times = [], used = [];
            for (var i = 0; i < 60; i++)
            {
                before();
                var (from, already) = (Stopwatch.GetTimestamp(), Cycles());
                await reader.ReadAsync(1, Known);
                times.Add(Stopwatch.GetElapsedTime(from).TotalMilliseconds);
                used.Add((Cycles() - already) / perMs);
            }
            times.Sort();
            used.Sort();
            Console.WriteLine($"    量測：{what} 中位數 {times[30]:0.0} 毫秒，最久 {times[^1]:0.0}，其中處理器 {used[30]:0.00}");
            Check.True(times[30] < 60, $"{what} 要 {times[30]:0} 毫秒");
            return used[30];
        }
        string[][] sets = [["斗內", "閃光俠", "寶石手套"], ["質變：稜鏡", "巨像之勇氣", "能力值堆堆堆起來！"]];
        var turn = 0;
        await MeasureAsync("這場還沒開過面板（只看一條線）", () => { });
        fake.Show(sets[1]);
        await reader.ReadAsync(1, Known);
        await MeasureAsync("整組換掉（讀三張）", () => { fake.Show(sets[turn++ % 2]); clock.Now += TimeSpan.FromSeconds(1); });
        var open = await MeasureAsync("開著沒變", () => { });
        fake.Hide();
        fake.AddButton(FakeScreen.Blues[0]);
        var folded = await MeasureAsync("收起來，只剩按鈕", () => { });
        Check.True(Math.Max(open, folded) / 62 < .03, "每 62 毫秒看一次，要在單核心 3% 以內");
    }

    [DllImport("kernel32.dll")] static extern bool QueryProcessCycleTime(nint process, out ulong cycles);
    [DllImport("kernel32.dll")] static extern bool QueryThreadCycleTime(nint thread, out ulong cycles);
    /// <summary>這個程式用掉的處理器週期。系統給的處理器時間每 15 毫秒才抽樣一次，一次只跑零點幾毫秒的工作量不準。</summary>
    internal static ulong Cycles() { QueryProcessCycleTime(-1, out var all); return all; }
    /// <summary>一毫秒有多少週期：空轉一小段量出來，中途被打斷的會比較少，取最多的那次。</summary>
    internal static double CyclesPerMs() => Enumerable.Range(0, 5).Max(_ =>
    {
        QueryThreadCycleTime(-2, out var from);
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 10) { }
        QueryThreadCycleTime(-2, out var to);
        return (to - from) / clock.Elapsed.TotalMilliseconds;
    });

    static async Task<List<string>> LoggedAsync(Func<Task> work)
    {
        List<string> lines = [];
        var echo = Log.Echo;
        Log.Echo = lines.Add;
        try { await work(); } finally { Log.Echo = echo; }
        return lines;
    }

    // ───────────────────────── 假的零件 ─────────────────────────

    sealed class Clock : TimeProvider
    {
        public TimeSpan Now { get; set; } = TimeSpan.FromHours(1);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
        /// <summary>要等多久就直接往前走多久。</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Now += dueTime;
            callback(state);
            return new Rung();
        }
        sealed class Rung : ITimer { public bool Change(TimeSpan dueTime, TimeSpan period) => true; public void Dispose() { } public ValueTask DisposeAsync() => default; }
    }

    /// <summary>真的 Windows 辨識，外加記錄被叫了幾次、每次送幾張卡。</summary>
    internal sealed class CountingOcr
    {
        readonly List<int> heights = [];
        int running;
        public int Loads { get; private set; }
        public int Calls => heights.Count;
        public int MostAtOnce { get; private set; }
        public bool Broken { get; set; }
        public Action? During { get; set; }

        /// <summary>第 call 次辨識（字高 32）的圖疊了幾張卡：最上面留 18 列，每張 53～55 列。</summary>
        public int CardsIn(int call) => (int)Math.Round((heights[call] - 18) / 54.0);

        public Recognize? Load()
        {
            Loads++;
            var real = Check.NotNull(WindowsOcr.Load(), "這台電腦沒有繁體中文辨識，這項測不了");
            return async (gray, width, height) =>
            {
                MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref running));
                try
                {
                    if (Broken) throw new InvalidOperationException("辨識壞了");
                    heights.Add(height);
                    During?.Invoke();
                    return await real(gray, width, height);
                }
                finally { Interlocked.Decrement(ref running); }
            };
        }
    }

    sealed class RealCopy(FakeScreen fake) : IGameScreen
    {
        readonly GameScreen real = new();
        public GameArea? Find(nint window) => fake.Find(window);
        public void Copy(int left, int top, int width, int height, byte[] pixels)
        {
            real.Copy(left, top, width, height, pixels);
            fake.Copy(left, top, width, height, pixels);
        }
    }

    /// <summary>
    /// 假的遊戲畫面。版面、外框顏色、字體大小照台服公開截圖量到的數字畫（tools/vision/SyntheticScreen.cs 的簡化版）。
    /// </summary>
    internal sealed class FakeScreen : IGameScreen
    {
        // 外框由上到下的顏色（0.20、0.30、0.40、0.50、0.60 H），藍綠紅
        static readonly Dictionary<string, (int B, int G, int R)[]> Frames = new()
        {
            ["silver"] = [(224, 224, 224), (182, 181, 180), (121, 121, 121), (84, 85, 82), (64, 64, 63)],
            ["gold"] = [(200, 228, 240), (157, 193, 216), (106, 132, 160), (89, 106, 130), (73, 89, 115)],
            ["prismatic"] = [(248, 220, 243), (201, 223, 206), (230, 183, 176), (238, 155, 179), (227, 166, 195)],
        };

        /// <summary>實錄裡藍色按鈕的顏色：平常、滑鼠移上去、按著。</summary>
        public static readonly ((int B, int G, int R) Flat, (int B, int G, int R) Icon)[] Blues =
        [
            ((102, 84, 7), (165, 126, 45)), ((139, 102, 18), (174, 131, 46)), ((48, 39, 5), (152, 117, 46)),          // 開著 HDR
            ((152, 125, 18), (221, 184, 64)), ((204, 152, 33), (232, 191, 67)), ((74, 60, 11), (203, 170, 63)),       // 沒開
        ];

        readonly int seed;
        byte[] world = [], dimmed = [], pixels = [];
        float[]? fade;
        int width, height, count;
        public int Left { get; set; }
        public int Top { get; set; }
        public bool InFront { get; set; } = true;
        public bool Broken { get; set; }
        public double TitleShift { get; set; }
        double aside;
        /// <summary>整排卡片往右移多少（單位是畫面高度）。</summary>
        public double Aside { get => aside; set { aside = value; Show(shown); } }
        string[] shown = [];
        public int Lines { get; private set; }
        public int Bands { get; private set; }
        /// <summary>每次要看之前先做的事，用來讓畫面跟著時間變。</summary>
        public Action? OnLook { get; set; }
        /// <summary>外框剩幾成亮。面板打開時，外框比標題慢一點才全亮。</summary>
        public double Rims { get; set; } = 1;
        /// <summary>這幾張的外框亮幾倍。滑鼠停在卡上時實錄是 1.25。</summary>
        public (int[] Cards, double Times) Glow { get; set; } = ([], 1);
        /// <summary>滑鼠移到第幾張上：整張蓋一層金光，有多濃。</summary>
        public (int Card, double Amount)? Shine { get; set; }
        /// <summary>疊在最上面的方塊（藍色按鈕、別的視窗）：中心離畫面中央多遠、上緣、寬、高，單位都是畫面高度。</summary>
        public List<(double Middle, double Top, double Wide, double High, (int B, int G, int R) Color)> Above { get; } = [];
        public void AddButton(((int, int, int) Flat, (int, int, int) Icon) blue) => Above.AddRange([(0, .762, .194, .063, blue.Flat), (0, .785, .024, .016, blue.Icon)]);

        public FakeScreen(int width, int height, int left = 0, int top = 0, int seed = 1)
        {
            (Left, Top, this.seed) = (left, top, seed);
            Resize(width, height);
        }

        public void Resize(int width, int height)
        {
            (this.width, this.height) = (width, height);
            world = new byte[width * height * 4];
            pixels = new byte[width * height * 4];
            var random = new Random(seed);
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x += 8) Fill(world, x, y, 8, 1, (95 - 35 * x / width, 55 + 15 * y / height, 40 + 55 * x / width));
            for (var i = 0; i < 90 && height > 100; i++)
            {
                var side = random.Next(height / 40, height / 4);
                Fill(world, random.Next(-side, width), random.Next(-side, height), side, i % 3 == 0 ? side / 6 : side, (random.Next(30, 245), random.Next(20, 215), random.Next(20, 235)));
            }
            dimmed = [];
            Hide();
        }

        public GameArea? Find(nint window)
        {
            OnLook?.Invoke();
            return InFront ? new(Left, Top, width, height) : null;
        }

        public void Copy(int left, int top, int wide, int high, byte[] to)
        {
            if (Broken) throw new InvalidOperationException("螢幕被鎖住了");
            if (high == AugmentPanelProbe.Rows) Lines++; else Bands++;
            (left, top) = (left - Left, top - Top);
            for (var y = 0; y < high; y++)
            {
                int from = ((top + y) * width + left) * 4, at = y * wide * 4;
                if (fade is null) Buffer.BlockCopy(pixels, from, to, at, wide * 4);
                else for (var k = 0; k < wide * 4; k++) to[at + k] = (byte)(world[from + k] + (pixels[from + k] - world[from + k]) * fade[left + k / 4]);
            }
            for (var i = 0; i < count * 2 && Rims < 1; i++)
            {
                var rim = (int)(Middle(i / 2) + (i % 2 == 0 ? -.148 : .1295) * height) - left;
                for (int x = Math.Max(0, rim), end = Math.Min(wide, rim + (int)(.0185 * height)); x < end; x++)
                    for (var y = 0; y < high; y++)
                        for (var c = 0; c < 3; c++) to[(y * wide + x) * 4 + c] = (byte)(to[(y * wide + x) * 4 + c] * Rims);
            }
            foreach (var rim in from i in Glow.Cards from side in new[] { -.148, .1295 } select (int)(Middle(i) + side * height) - left)
                for (int x = Math.Max(0, rim), end = Math.Min(wide, rim + (int)(.0185 * height)); x < end; x++)
                    for (var y = 0; y < high; y++)
                        for (var c = 0; c < 3; c++) to[(y * wide + x) * 4 + c] = (byte)Math.Min(255, to[(y * wide + x) * 4 + c] * Glow.Times);
            if (Shine is var (card, amount))
                for (int x = Math.Max(0, (int)(Middle(card) - .148 * height) - left), end = Math.Min(wide, (int)(Middle(card) + .148 * height) - left); x < end; x++)
                    for (var y = 0; y < high; y++)
                        for (var c = 0; c < 3; c++) to[(y * wide + x) * 4 + c] += (byte)((new[] { 60, 190, 240 }[c] - to[(y * wide + x) * 4 + c]) * amount);
            var pane = MemoryMarshal.Cast<byte, uint>(to);
            foreach (var (middle, above, across, tall, color) in Above)
            {
                int x = (int)Math.Round(width / 2.0 + (middle - across / 2) * height) - left, y = (int)Math.Round(above * height) - top;
                int x0 = Math.Max(0, x), x1 = Math.Min(wide, x + (int)(across * height));
                for (var row = Math.Max(0, y); row < Math.Min(high, y + (int)(tall * height)) && x1 > x0; row++) pane.Slice(row * wide + x0, x1 - x0).Fill(Pack(color));
            }
        }

        static uint Pack((int B, int G, int R) c) => (uint)(c.B | c.G << 8 | c.R << 16);

        public void Hide() { world.CopyTo(pixels, 0); fade = null; }

        /// <summary>選擇畫面淡到剩幾成，各張卡還可以自己更淡。和遊戲一樣，淡掉的部分透出底下的畫面。</summary>
        public void Fade(double all, params double[] cards)
        {
            fade = new float[width];
            Array.Fill(fade, (float)all);
            for (var i = 0; i < cards.Length; i++)
                for (int x = (int)(Middle(i) - .15 * height), end = (int)(Middle(i) + .15 * height); x < end; x++) fade[x] = (float)(all * cards[i]);
        }

        double Middle(int card) => width / 2.0 + ((card - (count - 1) / 2.0) * (count == 4 ? .3556 : .34) + aside) * height;
        public void Show(params string[] titles) => Show(titles, false);

        public void Show(string[] titles, bool badge)
        {
            if (dimmed.Length == 0) dimmed = [.. world.Select(v => (byte)(v * 107 >> 8))];   // 選擇畫面開著時背景會變暗
            dimmed.CopyTo(pixels, 0);
            (count, fade, shown) = (titles.Length, null, titles);
            double h = height;
            for (var i = 0; i < titles.Length; i++)
            {
                var middle = Middle(i);
                var colors = Frames[Known.Values.FirstOrDefault(a => a.Name == titles[i])?.Rarity ?? "gold"];
                for (var y = .18; y < .662; y += 1 / h)
                {
                    var at = Math.Clamp((y - .2) / .1, 0, 3.999);
                    var (a, b, t) = (colors[(int)at], colors[(int)at + 1], at % 1);
                    int Mix(int p, int q) => (int)(p + (q - p) * t);
                    Bar(middle, y, .296, 1 / h, (Mix(a.B, b.B), Mix(a.G, b.G), Mix(a.R, b.R)));
                }
                Bar(middle, .1985, .259, .445, (18, 13, 0));
                Bar(middle, .25, .04, .075, colors[0]);                                       // 圖示
                Write(titles[i], .0185, middle, .41025 + TitleShift, (214, 220, 214));
                if (badge && i == 0) Write("全新！", .0148, middle - .055 * h, .391 + TitleShift, (90, 150, 170));
                Bar(middle, .4296, .029, .0121, (140, 150, 150));                              // 標籤
                Write("輔助", .0105, middle, .43565, (26, 24, 20));
                Write("對敵方英雄造成傷害時，獲得額外效果。", .0115, middle, .4755, (190, 196, 190));
                Bar(middle, .689, .063, .0355, (28, 60, 92));                                  // 重骰
            }
        }

        /// <summary>在標題的位置亂畫幾條線。</summary>
        public void Scribble()
        {
            var random = new Random(9);
            for (var i = 0; i < 120; i++)
                Bar(width / 2.0 + (random.Next(3) - 1) * .34 * height + random.Next(-height / 20, height / 20), .402 + random.NextDouble() * .015, random.NextDouble() * .012, .0012, (210, 215, 210));
        }

        /// <summary>置中的長方形；除了 middle 是像素，其他單位都是畫面高度。</summary>
        void Bar(double middle, double top, double wide, double high, (int, int, int) color) =>
            Fill(pixels, (int)Math.Round(middle - wide / 2 * height), (int)Math.Round(top * height), (int)Math.Round(wide * height), (int)Math.Round(high * height), color);

        void Fill(byte[] to, int left, int top, int wide, int high, (int B, int G, int R) color)
        {
            var all = MemoryMarshal.Cast<byte, uint>(to);
            int from = Math.Max(0, left), until = Math.Min(width, left + wide);
            for (var y = Math.Max(0, top); y < Math.Min(height, top + high) && until > from; y++)
                all.Slice(y * width + from, until - from).Fill(Pack(color));
        }

        void Write(string text, double size, double middle, double line, (int B, int G, int R) color)
        {
            if (text.Length == 0) return;
            var ink = Ink.Draw(text, (int)Math.Round(size * height));
            int left = (int)Math.Round(middle - ink.Width / 2.0), top = (int)Math.Round(line * height - ink.Height / 2.0);
            for (var y = 0; y < ink.Height; y++)
                for (var x = 0; x < ink.Width; x++)
                {
                    int k = ((top + y) * width + left + x) * 4, a = ink.Mask[y * ink.Width + x];
                    pixels[k] = (byte)((pixels[k] * (255 - a) + color.B * a) / 255);
                    pixels[k + 1] = (byte)((pixels[k + 1] * (255 - a) + color.G * a) / 255);
                    pixels[k + 2] = (byte)((pixels[k + 2] * (255 - a) + color.R * a) / 255);
                }
        }
    }

    /// <summary>用 GDI 畫字，裁到剛好有字的範圍。</summary>
    sealed unsafe partial record Ink(byte[] Mask, int Width, int Height)
    {
        static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, int), Ink> Drawn = [];   // 可能好幾個一起畫

        public static Ink Draw(string text, int size)
        {
            if (Drawn.TryGetValue((text, size), out var known)) return known;
            int width = size * (text.Length + 2), height = size * 2;
            var info = stackalloc int[11] { 40, width, -height, 1 | 32 << 16, 0, 0, 0, 0, 0, 0, 0 };
            uint* bits;
            var dc = CreateCompatibleDC(0);
            var bitmap = CreateDIBSection(dc, info, 0, &bits, 0, 0);
            var font = CreateFontW(-size, 0, 0, 0, 300, 0, 0, 0, 1, 0, 0, 4 /* 灰階平滑 */, 0, "Microsoft JhengHei Light");   // 最接近台服的細黑體
            var (oldBitmap, oldFont) = (SelectObject(dc, bitmap), SelectObject(dc, font));
            SetTextColor(dc, 0xFFFFFF);
            SetBkMode(dc, 1);
            Check.True(TextOutW(dc, size / 2, size / 4, text, text.Length) != 0, "畫字失敗");
            GdiFlush();
            int left = width, top = height, right = 0, bottom = 0;
            for (var i = 0; i < width * height; i++)
                if ((bits[i] & 0xFF) > 0) (left, top, right, bottom) = (Math.Min(left, i % width), Math.Min(top, i / width), Math.Max(right, i % width + 1), Math.Max(bottom, i / width + 1));
            var mask = new byte[(right - left) * (bottom - top)];
            for (var y = top; y < bottom; y++) for (var x = left; x < right; x++) mask[(y - top) * (right - left) + x - left] = (byte)bits[y * width + x];
            SelectObject(dc, oldBitmap);
            SelectObject(dc, oldFont);
            DeleteObject(bitmap);
            DeleteObject(font);
            DeleteDC(dc);
            return Drawn[(text, size)] = new(mask, right - left, bottom - top);
        }

        [LibraryImport("gdi32")] private static partial nint CreateCompatibleDC(nint dc);
        [LibraryImport("gdi32")] private static partial int DeleteDC(nint dc);
        [LibraryImport("gdi32")] private static partial nint CreateDIBSection(nint dc, int* info, uint usage, uint** bits, nint section, uint offset);
        [LibraryImport("gdi32")] private static partial nint SelectObject(nint dc, nint item);
        [LibraryImport("gdi32")] private static partial int DeleteObject(nint item);
        [LibraryImport("gdi32")] private static partial uint SetTextColor(nint dc, uint color);
        [LibraryImport("gdi32")] private static partial int SetBkMode(nint dc, int mode);
        [LibraryImport("gdi32")] private static partial int GdiFlush();
        [LibraryImport("gdi32", StringMarshalling = StringMarshalling.Utf16)] private static partial int TextOutW(nint dc, int x, int y, string text, int length);
        [LibraryImport("gdi32", StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitch, string face);
    }

    [LibraryImport("user32")] private static partial int GetGuiResources(nint process, int kind);
}
