using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Frostline.App.Overlay;

/// <summary>
/// 浮窗內容的共同底層。所有座標都用「遊戲畫面高 1080 時的像素」寫，Scale 再換成實際大小，
/// 所以遊戲是 1080p 視窗或 4K 全螢幕，浮窗占畫面的比例都一樣。
/// </summary>
abstract class OverlayView : FrameworkElement
{
    double scale = 1;
    public double Scale { get => scale; set { if (scale != value) { scale = value; InvalidateVisual(); } } }
    public abstract Size DesignSize { get; }

    protected sealed override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(scale, scale));
        Paint(dc);
        dc.Pop();
    }
    protected abstract void Paint(DrawingContext dc);

    public enum Side { Left, Center, Right }

    /// <summary>畫一行字。y 是這行字的垂直中心，maxWidth 放不下就用刪節號。回傳實際寬度。</summary>
    protected static double Write(DrawingContext dc, string text, Typeface face, double size, Brush brush, double x, double y, Side side = Side.Left, double maxWidth = 0)
    {
        var line = new FormattedText(text, CultureInfo.GetCultureInfo("zh-TW"), FlowDirection.LeftToRight, face, size, brush, 2) { MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        if (maxWidth > 0) line.MaxTextWidth = maxWidth;
        // 中文和數字字型的上下留白差很多，用實際筆畫範圍置中才會對齊
        var ink = line.BuildGeometry(default).Bounds;
        var width = line.Width;
        dc.DrawText(line, new Point(side switch { Side.Center => x - width / 2, Side.Right => x - width, _ => x }, y - (ink.IsEmpty ? line.Height / 2 : ink.Top + ink.Height / 2)));
        return width;
    }

    protected static void Panel(DrawingContext dc, Rect area, double radius)
    {
        dc.DrawRoundedRectangle(Palette.Glass, HairPen, new Rect(area.X + .5, area.Y + .5, area.Width - 1, area.Height - 1), radius, radius);
    }

    /// <summary>一個數字畫成偏離基準線的點：細莖、誤差橫條、點。誤差比偏離大就畫空心，代表不能肯定。</summary>
    protected static void Deviation(DrawingContext dc, double middle, double y, double half, double value, double error, double dot)
    {
        var color = value >= 0 ? Palette.Gain : Palette.Loss;
        double at = middle + Math.Clamp(value, -1, 1) * half;
        if (error > 0)
        {
            double from = Math.Max(middle - half, middle + (value - error) * half), to = Math.Min(middle + half, middle + (value + error) * half);
            if (to > from) dc.DrawRectangle(value >= 0 ? Palette.GainSoft : Palette.LossSoft, null, new Rect(from, y - 2.5, to - from, 5));
        }
        dc.DrawRectangle(color, null, new Rect(Math.Min(middle, at), y - 1, Math.Abs(at - middle), 2));
        dc.DrawEllipse(Palette.Ground, null, new Point(at, y), dot + 2, dot + 2);
        dc.DrawEllipse(color, null, new Point(at, y), dot, dot);
        if (error > Math.Abs(value)) dc.DrawEllipse(Palette.Ground, null, new Point(at, y), dot - 2, dot - 2);
    }

    protected static readonly Pen HairPen = Frozen(Palette.Hair, 1);
    protected static Pen Frozen(Brush brush, double width, params double[] dash)
    {
        var pen = new Pen(brush, width) { DashCap = PenLineCap.Flat };
        if (dash.Length > 0) pen.DashStyle = new DashStyle(dash, 0);
        pen.Freeze();
        return pen;
    }
}
