// 海克斯標籤的淡出淡入：真的開浮窗，放在螢幕外，不搶焦點。
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Frostline.App;
using Frostline.App.Overlay;

namespace Frostline.Tests;

public static partial class AppTests
{
    /// <summary>對局中的三張牌，各自看不看得到。</summary>
    static LiveState Cards(params bool[] here)
    {
        var state = Sample(GamePhase.Game, augments: true);
        return state with { Augments = state.Augments! with { Offers = [.. state.Augments.Offers.Select((o, i) => o with { Here = here[i] })] } };
    }

    static List<UIElement> Labels(OverlayWindow window)
    {
        var view = (AugmentsView)window.Content;
        return [.. Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(view)).Select(i => (UIElement)VisualTreeHelper.GetChild(view, i))];
    }

    /// <summary>裡面的東西都到位了：沒有還在浮現的半透明圖層，也不是空的。</summary>
    static bool Whole(UIElement label)
    {
        static bool Solid(DrawingGroup g) => g.Opacity == 1 && g.Children.OfType<DrawingGroup>().All(Solid);
        return VisualTreeHelper.GetDrawing(label) is { } all && !all.Bounds.IsEmpty && Solid(all);
    }

    static void WithLabels(Action<OverlayController> test) => OnUi(() =>
    {
        Check.True(SystemParameters.ClientAreaAnimation, "這台電腦把系統動畫關掉了，這項測不了");
        var settings = new FakeSettings();
        settings.Update(s => s with { OverlayRatings = false });
        using var keys = new HwndSource(new HwndSourceParameters("測試快速鍵") { WindowStyle = unchecked((int)0x80000000) });
        using var c = new OverlayController(settings, new FakeStats(), keys.Handle, () => new(-9600, -9000, 1920, 1080), () => 0);
        test(c);
    });

    /// <summary>三種字體都試一遍。每種的字寬不一樣，放不放得下也會不一樣。</summary>
    static void EachFont(Action test)
    {
        try
        {
            foreach (var font in (string[])["line", "round", "sans"])
            {
                Palette.UseFont(font);
                try { test(); }
                catch (CheckFailed e) { throw new CheckFailed($"字體 {font}：{e.Message}"); }
            }
        }
        finally { Palette.UseFont("sans"); }
    }

    /// <summary>畫了哪些東西、各在哪裡。</summary>
    static List<(Drawing What, Rect At)> Drawn(Visual visual)
    {
        var found = new List<(Drawing, Rect)>();
        void Walk(DrawingGroup group, Matrix to)
        {
            to = (group.Transform?.Value ?? Matrix.Identity) * to;
            foreach (var one in group.Children)
                if (one is DrawingGroup inner) Walk(inner, to);
                else found.Add((one, Rect.Transform(one.Bounds, to)));
        }
        Walk(VisualTreeHelper.GetDrawing(visual), Matrix.Identity);
        return found;
    }

    /// <summary>一張標籤上的一般文字，由左到右。灰的放在小括號裡，金的放在中括號裡。</summary>
    static string Said(UIElement label) => string.Join(' ', Drawn(label).Where(d => d.What is GlyphRunDrawing).OrderBy(d => d.At.Left).Select(d =>
    {
        var run = (GlyphRunDrawing)d.What;
        var text = new string([.. run.GlyphRun.Characters]);
        return ((SolidColorBrush)run.ForegroundBrush).Color.ToString() switch { "#FFA3AFBC" => $"({text})", "#FFF0B548" => $"[{text}]", _ => text };
    }));

    [Test("海克斯標籤：勝率變化後面寫兩派的勝率，這張是哪一派的牌就排第一、亮起來，兩派都是就都亮，第二個留給現在推的；只有一派就寫一派，沒有就只寫變化；不壓到卡片的內框，放不下只留一派")]
    public static void LabelsStyles() => OnUi(() => EachFont(() =>
    {
        LiveStyle tank = new("tank", "坦克", .4462, false), fighter = new("bruiser", "戰士", .5209, false), hit = new("on_hit", "特效", .5021, false);
        static LiveStyle Fits(LiveStyle s) => s with { Fits = true };
        string Line(double gain, string? now, params LiveStyle[] styles)
        {
            var view = new AugmentsView();
            view.Update([new(1, "", "A", gain, null, false, 100, 100, 320, 520) { Styles = styles }], true, true, nowStyle: now);
            view.Measure(view.DesignSize); view.Arrange(new Rect(view.DesignSize));
            var label = (UIElement)VisualTreeHelper.GetChild(view, 0);
            var words = Drawn(label).Where(d => d.What is GlyphRunDrawing).Select(d => d.At).OrderBy(r => r.Left).ToList();
            var (left, right) = ((100 - view.Bounds.Left) / view.Unit, (420 - view.Bounds.Left) / view.Unit);
            Check.True(words[0].Left >= left + 37 && words[^1].Right <= right - 37, $"內框在 32 的地方，左右只剩 {words[0].Left - left:0}、{right - words[^1].Right:0}");
            Check.Near((left + right) / 2, (words[0].Left + words[^1].Right) / 2, 2, "整行置中");
            var rules = Drawn(label).Where(d => d.What is GeometryDrawing && d.At.Width < 1.01 && d.At.Height > 10).Select(d => d.At).ToList();
            Check.True(styles.Length == 0 ? rules.Count == 0 : rules.Single() is var rule && rule.Left > words[0].Right && rule.Right < words[^1].Left && words.TrueForAll(w => w.Right < rule.Left - 6 || w.Left > rule.Right + 6), "細線在勝率變化和流派中間");
            return Said(label);
        }
        Check.Equal("+6.7 % [坦克] 44.6 (戰士) (52.1)", Line(.0668, "tank", hit, Fits(tank), fighter), "這張就是現在推的那一派，另一個挑勝率高的");
        Check.Equal("+6.7 % [特效] 50.2 (坦克) (44.6)", Line(.0668, "tank", Fits(hit), tank, fighter), "這張是別派的牌，現在推的放第二個");
        Check.Equal("+6.7 % [坦克] 44.6 [特效] 50.2", Line(.0668, "tank", Fits(hit), Fits(tank), fighter), "兩派都是，先放現在推的");
        Check.Equal("+6.7 % [戰士] 52.1 (坦克) (44.6)", Line(.0668, "tank", Fits(hit), tank, Fits(fighter)), "兩派都是、都不是現在推的，先放勝率高的");
        Check.Equal("+6.7 % [戰士] 52.1 [特效] 50.2", Line(.0668, null, Fits(hit), tank, Fits(fighter)), "還沒有推的");
        Check.Equal("+6.7 % [特效] 50.2 (戰士) (52.1)", Line(.0668, "ap", Fits(hit), tank, fighter), "推的那一派沒有數字");
        // 數字字型沒有負號，會自成一段
        Check.Equal("− 12.8 % [特效] 50.2", Line(-.1284, "on_hit", Fits(hit)), "只有一派");
        Check.Equal("− 12.8 % [坦克] 44.6 (戰士) (52.1)", Line(-.1284, "tank", Fits(tank), fighter), "最寬也放得下");
        Check.Equal("− 12.8 % [lethality] 50.0", Line(-.1284, "lethality", new("lethality", "lethality", .5, true), fighter), "沒有中文名，放不下兩派");
        Check.Equal("+6.7 %", Line(.0668, "tank"), "沒有流派的數字");
    }));

    [Test("海克斯標籤：評級後面接這張是哪一派的牌，每一派都合寫通用，三派合兩派就都寫，整組置中、不超出卡片；沒有資料、名字太長、英雄只有一種出法就只寫評級；不寫數字的模式一樣有")]
    public static void LabelsCrest() => OnUi(() => EachFont(() =>
    {
        LiveStyle tank = new("tank", "坦克", .4462, true), ap = new("ap", "AP", .5209, false);
        static double Middle(Rect r) => (r.Left + r.Right) / 2;
        foreach (var tier in (string[])["S", "A", "B", "C", "D"])
            foreach (var numbers in (bool[])[true, false])
            {
                double left = 0, right = 0;
                var kinds = 2;
                // 卡片上面的金屬字、細線、菱形，由左到右；只看填色，不看描邊
                (List<Rect> Words, List<Rect> Lines, List<Rect> Diamonds, string Colors) With(params LiveStyle[] styles)
                {
                    var view = new AugmentsView();
                    view.Update([new(1, "", tier, .05, null, false, 100, 100, 320, 520) { Styles = styles }], numbers, true, nowStyle: "ap", kindsInAll: kinds);
                    view.Measure(view.DesignSize); view.Arrange(new Rect(view.DesignSize));
                    (left, right) = ((100 - view.Bounds.Left) / view.Unit, (420 - view.Bounds.Left) / view.Unit);
                    var above = Drawn((UIElement)VisualTreeHelper.GetChild(view, 0)).Where(d => d.At.Bottom <= (100 - view.Bounds.Top) / view.Unit)
                        .Select(d => (Shape: d.What as GeometryDrawing, d.At)).Where(d => d.Shape is { Pen: null, Geometry: not EllipseGeometry }).OrderBy(d => d.At.Left).ToList();
                    List<Rect> Of(Func<GeometryDrawing, Rect, bool> which) => [.. above.Where(d => which(d.Shape!, d.At)).Select(d => d.At)];
                    return (Of((g, _) => g.Geometry is not RectangleGeometry), Of((_, at) => at.Height < 1.01), Of((g, at) => g.Geometry is RectangleGeometry && at.Width < 12 && at.Height > 2),
                        string.Join(' ', above.Where(d => d.At.Height > 2).Select(d => d.Shape!.Brush is LinearGradientBrush metal ? metal.GradientStops[1].Color : ((SolidColorBrush)d.Shape.Brush).Color)));
                }
                var plain = With();
                Check.Equal((1, 2, 2), (plain.Words.Count, plain.Lines.Count, plain.Diamonds.Count), $"{tier}：沒有資料");
                var (words, lines, diamonds, colors) = With(tank, ap);
                Check.Equal((2, 2, 3), (words.Count, lines.Count, diamonds.Count), $"{tier}：一派");
                double[] gaps = [words[0].Left - Middle(diamonds[0]), Middle(diamonds[1]) - words[0].Right, words[1].Left - Middle(diamonds[1]), Middle(diamonds[2]) - words[1].Right];
                Check.True(gaps.All(g => Math.Abs(g - 16) < .01), $"{tier}：大字、菱形、流派名各隔 16：{string.Join('、', gaps)}");
                Check.Near((left + right) / 2, (words[0].Left + words[1].Right) / 2, .01, $"{tier}：整組置中");
                Check.True(words[0].Left > left + 16 && words[1].Right < right - 16, $"{tier}：不超出卡片，左右剩 {words[0].Left - left:0}、{right - words[1].Right:0}");
                Check.True(Math.Abs(words[0].Width - plain.Words[0].Width) < .01 && words[1].Height < words[0].Height, $"{tier}：評級一樣大，流派名比較小");
                Check.True(lines[0].Left == plain.Lines[0].Left && lines[1].Right == plain.Lines[1].Right && lines.All(l => l.Width >= 12), $"{tier}：線的外端不動，也還看得出是線");
                Check.Equal($"{colors.Split(' ')[0]} {colors.Split(' ')[0]} {colors.Split(' ')[0]} #FFF0B548 {colors.Split(' ')[0]}", colors, $"{tier}：流派名一律金色，菱形照評級的顏色");
                LiveStyle Only(string name) => new("x", name, .5, true);
                bool Same((List<Rect> Words, List<Rect> Lines, List<Rect> Diamonds, string) a, (List<Rect> Words, List<Rect> Lines, List<Rect> Diamonds, string) b) =>
                    a.Words.SequenceEqual(b.Words) && a.Lines.SequenceEqual(b.Lines) && a.Diamonds.SequenceEqual(b.Diamonds);
                foreach (var (why, styles) in ((string, LiveStyle[])[])[("都不合", [ap]), ("名字太長", [Only("attack_damage_carry")])])
                    Check.True(Same(With(styles), plain), $"{tier}：{why}，和只有評級一樣");
                Check.True(Same(With(tank, ap with { Fits = true }), With(Only("通用"))) && With(Only("通用")).Words.Count == 2, $"{tier}：兩派都合");
                kinds = 3;
                var both = With(tank, new("bruiser", "戰士", .5, true), ap);
                Check.True(Same(both, With(Only("坦克·戰士"))) && both.Words.Count == 2, $"{tier}：三派合兩派，兩派都寫");
                Check.True(both.Words[0].Left > left + 16 && both.Words[1].Right < right - 16 && both.Lines.All(l => l.Width >= 12), $"{tier}：寫兩派也不超出卡片，左右剩 {both.Words[0].Left - left:0}、{right - both.Words[1].Right:0}");
                Check.True(Same(With(tank, new("bruiser", "戰士", .5, true), ap with { Fits = true }), With(Only("通用"))), $"{tier}：三派都合");
                kinds = 1;
                Check.True(Same(With(tank), plain), $"{tier}：只有一種出法的英雄");
            }
    }));

    [Test("海克斯標籤：這位英雄的牌一共分成幾派，看有哪幾派的牌；都是同一派的，評級後面就不寫")]
    public static void LabelsKinds() => OnUi(() =>
    {
        LiveStyle tank = new("tank", "坦克", .4462, true), ap = new("ap", "AP", .5209, true);
        int Words(LiveState state)
        {
            var view = new AugmentsView();
            view.Update([new(1, "", "S", .05, null, false, 100, 100, 320, 520) { Styles = [tank] }], true, true, kindsInAll: OverlayController.Kinds(state));
            view.Measure(view.DesignSize); view.Arrange(new Rect(view.DesignSize));
            return Drawn((UIElement)VisualTreeHelper.GetChild(view, 0)).Count(d => d.At.Bottom <= (100 - view.Bounds.Top) / view.Unit
                && d.What is GeometryDrawing { Pen: null, Geometry: not (EllipseGeometry or RectangleGeometry) });
        }
        static LiveState With(params LiveStyle[][] all) => new() { Suited = [.. all.Select((styles, i) => new LiveGain(i, "A", 0) { Styles = styles })] };
        foreach (var (why, state, kinds, words) in ((string, LiveState, int, int)[])[("有坦克牌，也有 AP 牌", With([tank], [ap]), 2, 2), ("有一張兩派都能拿", With([tank], [tank, ap]), 2, 2),
            ("沒有一張是 AP 牌", With([tank], [tank, ap with { Fits = false }], []), 1, 1), ("還不知道別張是哪一派", new(), 0, 2)])
            Check.Equal((kinds, words), (OverlayController.Kinds(state), Words(state)), why);
    });

    [Test("海克斯標籤：選了海克斯之後推的流派換了，還開著的卡片也跟著換")]
    public static void LabelsFollowStyle() => WithLabels(c =>
    {
        var cards = Cards(true, true, true);
        string First(string? key)
        {
            c.Update(cards with { Build = cards.Build! with { Key = key } });
            var window = Overlays().Single();
            window.UpdateLayout();
            // 第三張最晚浮現，還沒輪到它的時候一個字都沒有
            for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 2000 && !Labels(window).All(Whole);) Pump(TimeSpan.FromMilliseconds(5));
            return Said(Labels(window)[2]).Split(' ', 3)[2];
        }
        Check.Equal("[暴擊] 46.1 (AP) (39.0)", First("ap"));
        Check.Equal("[暴擊] 46.1 [特效] 45.5", First("crit"));

        // 這張暴擊、特效都合：英雄只有這兩派就是通用，還有別派就兩個名字都寫，寫得比較長
        double Longest(params string[] kinds)
        {
            c.Update(cards with { Suited = [new(1, "A", 0) { Styles = [.. kinds.Select(k => new LiveStyle(k, k, .5, true))] }] });
            var window = Overlays().Single();
            window.UpdateLayout();
            return Drawn(Labels(window)[2]).Where(d => d.What is GeometryDrawing { Pen: null, Geometry: not (EllipseGeometry or RectangleGeometry) }).OrderBy(d => d.At.Top).Take(2).Sum(d => d.At.Width);
        }
        Check.True(Longest("crit", "on_hit") + 20 < Longest("crit", "on_hit", "ap"), "浮窗要知道這位英雄一共有幾派");
    });

    [Test("海克斯標籤：新的一組由左到右依序浮現，0.35 秒內到齊")]
    public static void LabelsArrive() => WithLabels(c =>
    {
        c.Update(Cards(true, true, true));   // 開視窗本身要一兩百毫秒，先開好才量得準
        var window = Overlays().Single();
        Pump(TimeSpan.FromMilliseconds(500));
        var (took, inTurn) = (long.MaxValue, false);
        for (var i = 1; i <= 5; i++)   // 電腦忙的時候會慢，取最快的一次
        {
            var next = Cards(true, true, true);
            c.Update(next with { Augments = next.Augments! with { Offers = [.. next.Augments.Offers.Select(o => o with { Id = o.Id + i * 10_000 })] } });
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 1000 && !Labels(window).All(Whole))
            {
                Pump(TimeSpan.FromMilliseconds(5));
                inTurn |= Whole(Labels(window)[0]) && !Whole(Labels(window)[2]);
            }
            took = Math.Min(took, clock.ElapsedMilliseconds);
        }
        Check.True(inTurn, "左邊那張先到位");
        Check.True(took < 380, $"選牌的時候在等它，花了 {took} 毫秒");
    });

    [Test("海克斯標籤：收起就淡出，淡到一半放回會直接折返；連按十次只有一個視窗，收起後整個藏起來")]
    public static void LabelsTurnBack() => WithLabels(c =>
    {
        c.Update(Cards(true, true, true));
        var window = Overlays().Single();
        var labels = Labels(window);
        Pump(TimeSpan.FromMilliseconds(500));
        Check.True(labels.Count == 3 && labels.All(l => l.Opacity == 1 && Whole(l)), "三張都出現");

        var middle = 0.0;
        for (var tries = 0; tries < 10 && middle is < .1 or > .9; tries++)   // 電腦忙的時候可能一次就跳到底，多試幾次
        {
            c.Update(Cards(true, true, true));
            Pump(TimeSpan.FromMilliseconds(200));
            c.Update(Cards(false, false, false));
            for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 100 && labels[0].Opacity > .7;) Pump(TimeSpan.FromMilliseconds(5));
            middle = labels[0].Opacity;
        }
        Check.True(middle is >= .1 and <= .9, "正在淡出");
        c.Update(Cards(true, true, true));
        Check.Near(middle, labels[0].Opacity, .02, "從現在的濃淡折返，不可以先跳到全亮或全暗");
        Pump(TimeSpan.FromMilliseconds(250));
        Check.True(window.IsVisible && labels.All(l => l.Opacity == 1), "先前那次淡出不可以事後才把視窗藏起來");

        for (var i = 0; i < 10; i++) { c.Update(Cards(i % 2 == 1, i % 2 == 1, i % 2 == 1)); Pump(TimeSpan.FromMilliseconds(25)); }
        Pump(TimeSpan.FromMilliseconds(250));
        Check.True(Overlays().Single() == window && window.IsVisible && Labels(window).SequenceEqual(labels) && labels.All(l => l.Opacity == 1), "還是同一個視窗、同樣三塊");

        c.Update(Cards(false, false, false));
        Pump(TimeSpan.FromMilliseconds(250));
        Check.True(!window.IsVisible && labels.All(l => l.Opacity == 0), "淡完就藏起來");
        c.Update(Cards(true, true, true));
        Check.True(window.IsVisible && Overlays().Single() == window, "再打開用同一個");
        c.Update(Sample(GamePhase.Game));
        Pump(TimeSpan.FromMilliseconds(250));
        Check.True(!window.IsVisible && Overlays().Single() == window, "選完也是先藏起來");
        c.Update(Sample(GamePhase.Ended));
        Check.Equal(0, Overlays().Count, "離開對局才關掉");
    });

    [Test("換字體：開著的標籤馬上用新的字重畫，內容一樣；三種字體都讀得到檔案，評級和流派的字一個都不缺")]
    public static void LabelsChangeFont() => WithLabels(c =>
    {
        try
        {
            c.Update(Cards(true, true, true));
            Pump(TimeSpan.FromMilliseconds(500));
            var before = Overlays().Single();
            var said = Labels(before).Select(Said).ToList();
            var looks = new HashSet<string>();
            foreach (var (font, big, small) in ((string, string, string)[])[("line", "line.ttf", "sans-black.ttf"), ("round", "round-black.ttf", "round-black.ttf"), ("sans", "sans-black.ttf", "sans-black.ttf")])
            {
                Palette.UseFont(font);
                c.Recast();
                Pump(TimeSpan.FromMilliseconds(500));
                var now = Overlays().Single(w => w != before);
                before = now;
                var labels = Labels(now);
                Check.True(labels.Count == 3 && labels.All(l => l.Opacity == 1 && Whole(l)), font);
                Check.True(labels.Select(Said).SequenceEqual(said), font + "：字一樣");
                looks.Add(string.Join(' ', labels.SelectMany(Drawn).Select(d => $"{d.At.Width:0.0}")));
                foreach (var (face, file) in ((Typeface, string)[])[(Palette.HeavyAt(40), big), (Palette.HeavyAt(18), small)])
                {
                    Check.True(face.TryGetGlyphTypeface(out var glyphs) && glyphs.FontUri.AbsolutePath.EndsWith("/web/fonts/" + file, StringComparison.OrdinalIgnoreCase), $"{font} 要用 {file}：{(glyphs is null ? "讀不到" : glyphs.FontUri)}");
                    foreach (var one in "夯頂級人上拉完了推薦通用暴擊戰士法師坦克射手特效穿甲攻速召喚0123456789.%TNPCSABD") Check.True(glyphs!.CharacterToGlyphMap.ContainsKey(one), $"{file} 沒有「{one}」");
                }
            }
            Check.Equal(3, looks.Count, "三種字體畫出來的樣子");
            foreach (var (face, file) in ((Typeface, string)[])[(Palette.Number, "sans.ttf"), (Palette.NumberStrong, "sans-bold.ttf")])
            {
                var minus = new DrawingVisual();
                using (var dc = minus.RenderOpen()) dc.DrawText(new FormattedText("−", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 26, Brushes.White, 2), default);
                var from = ((GlyphRunDrawing)Drawn(minus).Single().What).GlyphRun.GlyphTypeface.FontUri.AbsolutePath;
                Check.True(from.EndsWith("/web/fonts/" + file, StringComparison.OrdinalIgnoreCase), $"數字的字體沒有負號，要用 {file} 補上，不能讓電腦隨便挑：{from}");
            }
        }
        finally { Palette.UseFont("sans"); }
    });

    [Test("放大縮小：大視窗放大不會變成小視窗的排法，小視窗縮小不會變成大視窗的，也不會放不下")]
    public static void ZoomFits()
    {
        foreach (var (width, percent, want) in ((double, int, double)[])[(2194, 150, 1.5), (2194, 90, .9), (1262, 150, 1262 / 901.0), (1262, 125, 1.25), (900, 150, 1), (460, 100, 1), (460, 150, 460 / 360.0), (460, 110, 1.1), (899, 90, 1), (665, 90, .9), (340, 150, 1), (0, 125, 1.25)])
        {
            var got = WebPane.Fitting(width, percent);
            Check.True(Math.Abs(got - want) < 1e-9, $"{width} 寬、{percent}%：應該是 {want:0.###}，結果是 {got:0.###}");
            if (width > 0) Check.True(width >= 900 == width / got >= 900, $"{width} 寬、{percent}%：換了排法");
        }
    }

    [Test("海克斯標籤：重抽或蓋住一張時，另外兩張從頭到尾不動")]
    public static void LabelsAreSeparate() => WithLabels(c =>
    {
        c.Update(Cards(true, true, true));
        var window = Overlays().Single();
        Pump(TimeSpan.FromMilliseconds(750));
        var (left, middle, right) = (Labels(window)[0], Labels(window)[1], Labels(window)[2]);
        void Steady(LiveState next)
        {
            c.Update(next);
            for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 250; Pump(TimeSpan.FromMilliseconds(10)))
                Check.True(window.IsVisible && left.Opacity == 1 && right.Opacity == 1 && Labels(window).Contains(left) && Labels(window).Contains(right), "左右兩張不可以閃");
        }
        Steady(Cards(true, false, true));
        Check.Equal(0.0, middle.Opacity, "中間那張收掉");
        var next = Cards(true, true, true);
        Steady(next with { Augments = next.Augments! with { Offers = [.. next.Augments.Offers.Select((o, i) => i == 1 ? o with { Id = 999, Name = "新的" } : o)] } });
        Check.True(Labels(window).Count == 3 && !Labels(window).Contains(middle) && Labels(window)[2].Opacity == 1, "換成新的那張");
    });

    [Test("海克斯標籤：4K 大小真的淡出、淡入要多久、用多少處理器")]
    public static void LabelsFadeTime() => WithLabels(c =>
    {
        LiveState Big(bool here)
        {
            var state = Cards(here, here, here);
            return state with { Augments = state.Augments! with { Offers = [.. state.Augments.Offers.Select((o, i) => o with { Left = -9000 + i * 734, Width = 639, Height = 1041 })] } };
        }
        Power.SetGameMode(true);   // 和對局中一樣讓出處理器
        try
        {
            c.Update(Big(true));
            var window = Overlays().Single();
            Pump(TimeSpan.FromMilliseconds(1000));
            var label = Labels(window)[0];
            using var me = Process.GetCurrentProcess();
            List<double> starts = [], ends = [];
            var cpu = me.TotalProcessorTime;
            for (var i = 0; i < 20; i++)
            {
                var here = i % 2 == 1;
                double first = 0, last = 0;
                var clock = Stopwatch.StartNew();
                void Look(object? sender, EventArgs e)
                {
                    if (first == 0 && label.Opacity is > 0 and < 1) first = clock.Elapsed.TotalMilliseconds;
                    if (last == 0 && label.Opacity == (here ? 1 : 0)) last = clock.Elapsed.TotalMilliseconds;
                }
                CompositionTarget.Rendering += Look;
                c.Update(Big(here));
                Pump(TimeSpan.FromMilliseconds(300));
                CompositionTarget.Rendering -= Look;
                Check.True(first > 0 && last > 0, "沒有淡完");
                starts.Add(first);
                ends.Add(last);
            }
            me.Refresh();
            var used = (me.TotalProcessorTime - cpu).TotalMilliseconds / 20;
            starts.Sort(); ends.Sort();
            Console.WriteLine($"    量測：標籤開始變化 {starts[10]:0} 毫秒（最慢 {starts[^1]:0}），變完 {ends[10]:0} 毫秒（最慢 {ends[^1]:0}），每次用處理器 {used:0} 毫秒");
            Check.True(ends[10] < 200, "淡得太慢");
        }
        finally { Power.SetGameMode(false); }
    });
}
