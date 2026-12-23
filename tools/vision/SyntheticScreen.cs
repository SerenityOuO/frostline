// 依照台服公開截圖量到的版面、顏色與亮度，畫出假的「海克斯選擇畫面」，拿來測辨識率與速度。
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Frostline.Vision;

public enum BackgroundKind
{
    /// <summary>和真實截圖一樣：卡片內側是接近全黑的深青色。</summary>
    Real,
    /// <summary>刻意刁難：花背景透進卡片、再加雜訊。真實畫面沒有這麼糟。</summary>
    Harsh,
}

public sealed record TextStyle(string Key, string Font, FontStyle Style, Color Color, BackgroundKind Background, string Note);

public static class SyntheticScreen
{
    public static readonly TextStyle[] Styles =
    {
        new("細白", "Microsoft JhengHei Light", FontStyle.Regular, Color.FromArgb(214, 220, 214), BackgroundKind.Real, "最接近台服實際字體（細黑體、白字）"),
        new("儷細黑", "華康儷細黑", FontStyle.Regular, Color.FromArgb(214, 220, 214), BackgroundKind.Real, "另一套細黑體"),
        new("一般白", "Microsoft JhengHei", FontStyle.Regular, Color.FromArgb(225, 228, 222), BackgroundKind.Real, "筆畫較粗"),
        new("粗金", "Microsoft JhengHei", FontStyle.Bold, Color.FromArgb(240, 217, 144), BackgroundKind.Real, "金色粗體"),
        new("思源金", "Noto Sans TC", FontStyle.Regular, Color.FromArgb(200, 170, 110), BackgroundKind.Real, "暗金色一般字重"),
        // 「驗證」兩種是中途才加入的對照；「全新」那種在誤認表定稿之後才第一次跑，拿來看有沒有只對舊字體有效
        new("全新-華康細黑", "華康細黑體", FontStyle.Regular, Color.FromArgb(214, 220, 214), BackgroundKind.Real, "定稿後才測的細黑體"),
        new("驗證-思源細", "Noto Sans TC Light", FontStyle.Regular, Color.FromArgb(214, 220, 214), BackgroundKind.Real, "驗證用細黑體"),
        new("驗證-超研澤", "超研澤中黑黑", FontStyle.Regular, Color.FromArgb(214, 220, 214), BackgroundKind.Real, "驗證用中黑體"),
        new("刁難", "Microsoft JhengHei Light", FontStyle.Regular, Color.FromArgb(200, 204, 198), BackgroundKind.Harsh, "花背景透入＋雜訊"),
    };

    public sealed record Panel(byte[] Bgra, int Width, int Height);

    /// <param name="titles">三或四個標題。</param>
    public static Panel Render(int w, int h, string[] titles, AugmentRarity[] rarity, TextStyle style, int seed, bool newBadge = false, int hover = -1, bool cards = true)
    {
        var rnd = new Random(seed);
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            Background(g, w, h, rnd, cards ? 0.42 : 1.0);
            if (cards)
                for (int i = 0; i < titles.Length; i++)
                    Card(g, w, h, i, titles.Length, titles[i], rarity[i], style, rnd, newBadge && i == 0, i == hover);
        }
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        var px = new byte[w * h * 4];
        Marshal.Copy(data.Scan0, px, 0, px.Length);
        bmp.UnlockBits(data);
        return new Panel(px, w, h);
    }

    private static void Background(Graphics g, int w, int h, Random rnd, double bright)
    {
        Color C(int r, int gg, int b) => Color.FromArgb((int)(r * bright), (int)(gg * bright), (int)(b * bright));
        using (var lg = new LinearGradientBrush(new Rectangle(0, 0, w, h), C(40, 55, 95), C(95, 70, 60), 35f)) g.FillRectangle(lg, 0, 0, w, h);
        for (int i = 0; i < 90; i++)
        {
            int s = rnd.Next(h / 40, h / 4), x = rnd.Next(-s, w), y = rnd.Next(-s, h);
            using var b = new SolidBrush(Color.FromArgb(rnd.Next(30, 130), C(rnd.Next(20, 235), rnd.Next(20, 215), rnd.Next(30, 245))));
            if (i % 3 == 0) g.FillEllipse(b, x, y, s, s);
            else if (i % 3 == 1) g.FillPolygon(b, new[] { new Point(x, y), new Point(x + s, y + rnd.Next(s)), new Point(x + rnd.Next(s), y + s) });
            else g.FillRectangle(b, x, y, s, Math.Max(2, s / 6));
        }
    }

    // 外框由上到下變暗，數字量自公開截圖（y = 0.20、0.30、0.40、0.50、0.60 H）
    private static readonly Dictionary<AugmentRarity, Color[]> Frame = new()
    {
        [AugmentRarity.Silver] = new[] { Color.FromArgb(224, 224, 224), Color.FromArgb(180, 181, 182), Color.FromArgb(121, 121, 121), Color.FromArgb(82, 85, 84), Color.FromArgb(63, 64, 64) },
        [AugmentRarity.Gold] = new[] { Color.FromArgb(240, 228, 200), Color.FromArgb(216, 193, 157), Color.FromArgb(160, 132, 106), Color.FromArgb(130, 106, 89), Color.FromArgb(115, 89, 73) },
        [AugmentRarity.Prismatic] = new[] { Color.FromArgb(243, 220, 248), Color.FromArgb(206, 223, 201), Color.FromArgb(176, 183, 230), Color.FromArgb(179, 155, 238), Color.FromArgb(195, 166, 227) },
    };

    private static void Card(Graphics g, int w, int h, int i, int n, string title, AugmentRarity rarity, TextStyle style, Random rnd, bool badge, bool hover)
    {
        RectD c = AugmentPanelLayout.Card(i, n, w, h);
        float fw = 0.0185f * h;
        var colors = Frame[rarity == AugmentRarity.Unknown ? AugmentRarity.Silver : rarity];
        using (var lg = new LinearGradientBrush(new RectangleF((float)c.Left, (float)c.Top - 1, (float)c.Width, (float)c.Height + 2), colors[0], colors[^1], 90f))
        {
            var blend = new ColorBlend(5) { Colors = hover ? colors.Select(x => Lighten(x, 45)).ToArray() : colors, Positions = new[] { 0f, .25f, .46f, .66f, 1f } };
            lg.InterpolationColors = blend;
            using var outer = Round(new RectangleF((float)c.Left, (float)c.Top, (float)c.Width, (float)c.Height), 0.02f * h);
            g.FillPath(lg, outer);
        }
        var inner = new RectangleF((float)c.Left + fw, (float)c.Top + fw, (float)c.Width - 2 * fw, (float)c.Height - 2 * fw);
        using (var path = Round(inner, 0.012f * h))
        using (var dark = new SolidBrush(style.Background == BackgroundKind.Real ? Color.FromArgb(0, 13, 18) : Color.FromArgb(206, 0, 13, 18)))
        {
            if (style.Background == BackgroundKind.Harsh)
            {
                using var clip = new Region(path); g.Clip = clip;
                Background(g, w, h, rnd, 0.75);
                g.FillPath(dark, path);
                using var speck = new SolidBrush(Color.FromArgb(70, 160, 170, 180));
                for (int k = 0; k < 260; k++) g.FillRectangle(speck, inner.X + (float)rnd.NextDouble() * inner.Width, inner.Y + (float)rnd.NextDouble() * inner.Height, h / 900f, h / 900f);
                g.ResetClip();
            }
            else g.FillPath(dark, path);
        }
        float cx = (float)c.CenterX;
        // 圖示
        using (var pen = new Pen(Color.FromArgb(150, colors[1]), 0.006f * h)) g.DrawArc(pen, cx - 0.055f * h, 0.232f * h, 0.11f * h, 0.11f * h, 20, 290);
        using (var b = new SolidBrush(colors[0])) g.FillPolygon(b, new[] { new PointF(cx, 0.25f * h), new PointF(cx + 0.03f * h, 0.29f * h), new PointF(cx, 0.325f * h), new PointF(cx - 0.03f * h, 0.29f * h) });
        // 標題：字寬約 0.0185H
        DrawCentered(g, title, style.Font, style.Style, 0.0185f * h, style.Color, cx, (float)(AugmentPanelLayout.TitleTop + AugmentPanelLayout.TitleBottom) / 2 * h);
        // 標籤（淺底深字）
        string tag = new[] { "輔助", "傷害", "韌性", "速度", "一般", "隊友" }[rnd.Next(6)];
        using (var b = new SolidBrush(Color.FromArgb(150, 150, 140)))
            g.FillRectangle(b, cx - 0.0145f * h, (float)AugmentPanelLayout.TagTop * h, 0.029f * h, (float)(AugmentPanelLayout.TagBottom - AugmentPanelLayout.TagTop) * h);
        DrawCentered(g, tag, "Microsoft JhengHei", FontStyle.Regular, 0.0105f * h, Color.FromArgb(20, 24, 26), cx, (float)(AugmentPanelLayout.TagTop + AugmentPanelLayout.TagBottom) / 2 * h);
        // 說明
        DrawCentered(g, "對敵方英雄造成傷害時，獲得額外效果。", "Microsoft JhengHei Light", FontStyle.Regular, 0.0115f * h, Color.FromArgb(190, 196, 190), cx, 0.4755f * h);
        DrawCentered(g, "持續5秒，可堆疊。", "Microsoft JhengHei Light", FontStyle.Regular, 0.0115f * h, Color.FromArgb(190, 196, 190), cx, 0.4893f * h);
        if (badge)
        {
            DrawCentered(g, "全新！", "Microsoft JhengHei Light", FontStyle.Regular, 0.0148f * h, Color.FromArgb(170, 150, 90), cx - 0.055f * h, 0.391f * h);
            using var pen = new Pen(Color.FromArgb(120, 214, 170, 60), 0.0018f * h);
            g.DrawLine(pen, cx - 0.11f * h, 0.3875f * h, cx + 0.09f * h, 0.3895f * h);
        }
        // 重骰按鈕
        using (var b = new SolidBrush(Color.FromArgb(92, 60, 28)))
            g.FillRectangle(b, cx - (float)AugmentPanelLayout.RerollWidth / 2 * h, (float)AugmentPanelLayout.RerollTop * h, (float)AugmentPanelLayout.RerollWidth * h, (float)(AugmentPanelLayout.RerollBottom - AugmentPanelLayout.RerollTop) * h);
    }

    private static Color Lighten(Color c, int d) => Color.FromArgb(Math.Min(255, c.R + d), Math.Min(255, c.G + d), Math.Min(255, c.B + d));

    private static void DrawCentered(Graphics g, string text, string font, FontStyle fs, float em, Color color, float cx, float cy)
    {
        using var family = new FontFamily(font);
        using var f = new Font(family, em, family.IsStyleAvailable(fs) ? fs : FontStyle.Regular, GraphicsUnit.Pixel);
        using var b = new SolidBrush(color);
        using var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip };
        // 置中時要用字面的實際範圍，不同字體的上下留白不一樣
        SizeF size = g.MeasureString(text, f, 10000, sf);
        using var path = new GraphicsPath();
        path.AddString(text, family, (int)f.Style, em, new PointF(0, 0), sf);
        RectangleF box = path.GetBounds();
        g.DrawString(text, f, b, cx - size.Width / 2, cy - (box.Top + box.Height / 2), sf);
    }

    private static GraphicsPath Round(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Save(Panel p, string path, Rectangle? crop = null)
    {
        using var bmp = new Bitmap(p.Width, p.Height, PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, p.Width, p.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(p.Bgra, 0, data.Scan0, p.Bgra.Length);
        bmp.UnlockBits(data);
        if (crop is { } r) { using var part = bmp.Clone(r, PixelFormat.Format24bppRgb); part.Save(path, ImageFormat.Png); }
        else bmp.Save(path, ImageFormat.Png);
    }
}
