using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Frostline.App.Overlay;

/// <summary>貼在卡片上的兩個浮窗（海克斯、選角）共用的畫法：金屬字、推薦的金框與小標、依序浮現。</summary>
abstract class GildedView : OverlayView
{
    protected const double Rise = 9;    // 出現時往上飄多少

    static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double), typeof(GildedView),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    double Progress => (double)GetValue(ProgressProperty);

    protected void Reveal(bool animate, double ms = 620, int frames = 30)
    {
        BeginAnimation(ProgressProperty, null);
        if (!animate) return;
        var reveal = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)) { FillBehavior = FillBehavior.Stop };
        Timeline.SetDesiredFrameRate(reveal, frames);
        BeginAnimation(ProgressProperty, reveal);
    }

    /// <summary>由左到右、由上到下依序浮現：第 card 張卡片上排在第 late 個的東西，現在出現了幾成。</summary>
    protected double Shown(double card, double late) => 1 - Math.Pow(1 - Math.Clamp((Progress * 6 - card * .8 - late * .6) / 2.4, 0, 1), 3);

    /// <summary>評級：金屬色的大字，左右各一條淡出的細線，線的外端離中心 reach。</summary>
    /// <param name="style">是哪個流派的牌，用菱形隔開接在大字後面，整組置中；太長就不寫</param>
    protected static void Crest(DrawingContext dc, string text, double size, Metal metal, double x, double y, double reach, string style = "")
    {
        const double apart = 16;
        double word = Shape(text, size).Bounds.Width, half = word / 2 + apart;
        // 放不下先縮小一點，還是放不下就不寫
        foreach (var small in style.Length == 0 ? [] : (double[])[25, 21])
        {
            var wider = (word + Shape(style, small).Bounds.Width) / 2 + 2 * apart;
            if (wider > reach - 12) continue;
            half = wider;
            Diamond(dc, metal.Line, x - half + word + 2 * apart, y, 3.2);
            Word(dc, style, small, Metal.Of("A"), x + half - apart, y, Side.Right);
            break;
        }
        Word(dc, text, size, metal, x - half + apart, y, Side.Left);
        dc.DrawRectangle(metal.FadeLeft, null, new Rect(x - reach, y - .5, reach - half, 1));
        dc.DrawRectangle(metal.FadeRight, null, new Rect(x + half, y - .5, reach - half, 1));
        Diamond(dc, metal.Line, x - half, y, 3.2);
        Diamond(dc, metal.Line, x + half, y, 3.2);
    }

    /// <summary>只有「數字 %」，置中。</summary>
    protected static void Figure(DrawingContext dc, string text, Brush ink, double x, double y)
    {
        double number = Wide(text, Palette.NumberStrong, 30), left = x - (number + 3 + Wide("%", Palette.Number, 16)) / 2;
        Write(dc, text, Palette.NumberStrong, 30, ink, left, y);
        Write(dc, "%", Palette.Number, 16, ink, left + number + 3, y + 4);
    }

    protected static double Wide(string text, Typeface face, double size) =>
        new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 2).Width;

    // 光是一圈一圈疊出來的。用模糊特效會讓整個浮窗改走很慢的軟體繪圖
    protected static void Glow(DrawingContext dc, Rect card)
    {
        foreach (var (pen, grow) in Halo) dc.DrawRoundedRectangle(null, pen, Rect.Inflate(card, grow, grow), 15 + grow, 15 + grow);
    }

    /// <summary>金色小標，兩頭削尖，和遊戲的按鈕同一種形狀。x、y 是正中間，half 是半寬。</summary>
    protected static void Ribbon(DrawingContext dc, double x, double y, string text = "推薦", double half = 50, double size = 17)
    {
        double high = size * 14 / 17, cut = size * 11 / 17;
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(x - half, y), true, true);
            g.PolyLineTo([new(x - half + cut, y - high), new(x + half - cut, y - high), new(x + half, y), new(x + half - cut, y + high), new(x - half + cut, y + high)], true, true);
        }
        shape.Freeze();
        dc.DrawGeometry(Gold, Edge, shape);
        Write(dc, text, Palette.Strong, size, Dark, x, y, Side.Center);
    }

    /// <summary>金屬字：先描一圈深色讓它在任何背景上都清楚，再填上漸層。回傳字寬。</summary>
    protected static double Word(DrawingContext dc, string text, double size, Metal metal, double x, double y, Side side = Side.Center, Typeface? face = null)
    {
        var shape = Shape(text, size, face);
        var box = shape.Bounds;
        dc.PushTransform(new TranslateTransform(x - box.X - side switch { Side.Center => box.Width / 2, Side.Right => box.Width, _ => 0 }, y - box.Y - box.Height / 2));
        dc.DrawGeometry(null, Outline, shape);
        dc.DrawGeometry(metal.Face, null, shape);
        dc.Pop();
        return box.Width;
    }

    /// <summary>Word 寫出來有多寬。</summary>
    protected static double WordWide(string text, double size) => Shape(text, size).Bounds.Width;

    static Geometry Shape(string text, double size, Typeface? face = null) =>
        new FormattedText(text, CultureInfo.GetCultureInfo("zh-TW"), FlowDirection.LeftToRight, face ?? Palette.HeavyAt(size), size, Brushes.White, 2).BuildGeometry(default);

    protected static void Diamond(DrawingContext dc, Brush brush, double x, double y, double r)
    {
        dc.PushTransform(new RotateTransform(45, x, y));
        dc.DrawRectangle(brush, null, new Rect(x - r, y - r, 2 * r, 2 * r));
        dc.Pop();
    }

    protected static readonly Brush Shade = Radial();
    static readonly Brush Dark = Palette.Solid("#2A1B08"), Gold = Palette.Fade(90, "#FFF3CF", "#EDBE62", "#B97F2A");
    static readonly Pen Outline = Round(Palette.Solid("#C0080B10"), 5), Edge = Frozen(Palette.Solid("#FFF7DF"), 1);
    static readonly (Pen, double)[] Halo = [.. new (string Color, double Width, double Grow)[] { ("#12FFD98A", 22, 5), ("#20FFD98A", 14, 4), ("#46FFE0A0", 7, 2.5), ("#FFFFEBC0", 2.5, 1) }
        .Select(h => (Frozen(Palette.Solid(h.Color), h.Width), h.Grow))];

    static Pen Round(Brush brush, double width) { var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round }; pen.Freeze(); return pen; }
    static Brush Radial()
    {
        var brush = new RadialGradientBrush([new(Color.FromArgb(0xC8, 8, 11, 16), 0), new(Color.FromArgb(0x90, 8, 11, 16), .45), new(Color.FromArgb(0, 8, 11, 16), 1)]);
        brush.Freeze();
        return brush;
    }

    /// <summary>每一級一種金屬。順序照「從夯到拉」排行圖的慣例：紅、橘、黃、米、白，只是把顏色壓沉。</summary>
    protected sealed record Metal(Brush Face, Brush Line, Brush FadeLeft, Brush FadeRight)
    {
        static readonly Metal S = Make("#FFD9C2", "#F25A43", "#A81E17"), A = Make("#FFF4D0", "#F0B548", "#A8691A"), B = Make("#FFFDF0", "#E3D6A6", "#9A8A5C"),
            C = Make("#FFFFFF", "#B4C0CA", "#6C7A87"), D = Make("#B9BCBF", "#84888C", "#55595D");
        /// <summary>海克斯是 S～D，英雄是 T0～T4，同一個位置用同一種金屬。</summary>
        public static Metal Of(string? tier) => tier switch { "S" or "T0" => S, "A" or "T1" => A, "B" or "T2" => B, "C" or "T3" => C, _ => D };
        static Metal Make(string light, string main, string deep) => new(Palette.Fade(90, light, main, deep), Palette.Solid(main),
            Palette.Fade(0, "#00" + main[1..], "#B0" + main[1..]), Palette.Fade(0, "#B0" + main[1..], "#00" + main[1..]));
    }
}
