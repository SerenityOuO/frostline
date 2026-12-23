using System.Numerics;

namespace Frostline.Vision;

/// <param name="Centers">每張卡的中心，從遊戲畫面左緣算起的像素</param>
/// <param name="Rarity">從外框顏色猜的稀有度；外框被擋住是 null</param>
internal sealed record PanelProbe(double[] Centers, string?[] Rarity, double Confidence);

/// <summary>便宜地判斷選擇畫面有沒有開：只看一條兩像素高的橫線，不做文字辨識。</summary>
internal static class AugmentPanelProbe
{
    public const int Rows = 2;
    /// <summary>外框比卡片內側至少要亮這麼多（0～255）。真實截圖最低 94，一般遊戲畫面很少六根都超過 45。</summary>
    const double MinContrast = 45;
    /// <summary>卡片內側的平均亮度上限。真實截圖是 12～17。</summary>
    const double MaxInner = 45;
    static readonly Vector3 LumaWeights = new(0.114f, 0.587f, 0.299f);   // 藍、綠、紅

    /// <summary>要截的範圍（遊戲畫面內的像素），涵蓋四張卡最外側的外框。</summary>
    public static (int X, int Y, int Width) Line(int gameWidth, int gameHeight)
    {
        var half = (1.5 * AugmentPanelLayout.SpacingFour + AugmentPanelLayout.FrameOffset + AugmentPanelLayout.FrameSearch + 0.006) * gameHeight;
        var left = Math.Max(0, (int)Math.Floor(gameWidth / 2.0 - half));
        var right = Math.Min(gameWidth, (int)Math.Ceiling(gameWidth / 2.0 + half));
        return (left, (int)Math.Round(AugmentPanelLayout.ProbeLine * gameHeight), right - left);
    }

    /// <summary>沒開回 null。</summary>
    /// <param name="bgra">探測線的像素，共 <see cref="Rows"/> 列</param>
    /// <param name="left">探測線從遊戲畫面的哪個橫向位置開始</param>
    public static PanelProbe? Analyze(ReadOnlySpan<byte> bgra, int width, int left, int gameWidth, int gameHeight)
    {
        var line = new Vector3[width];
        for (var row = 0; row < Rows; row++)
            for (var x = 0; x < width; x++)
            {
                var k = (row * width + x) * 4;
                line[x] += new Vector3(bgra[k], bgra[k + 1], bgra[k + 2]) / Rows;
            }
        var three = Try(3, line, left, gameWidth, gameHeight);
        var four = Try(4, line, left, gameWidth, gameHeight);
        return four?.Confidence > (three?.Confidence ?? 0) ? four : three;
    }

    static PanelProbe? Try(int count, Vector3[] line, int left, int gameWidth, double h)
    {
        var smooth = Math.Max(1, (int)Math.Round(0.0045 * h));   // 外框寬約 0.018H，取中間一小段平均
        var step = Math.Max(1, (int)h / 540);
        var centers = new double[count];
        var rarity = new string?[count];
        var good = 0;
        var contrasts = 0.0;
        for (var i = 0; i < count; i++)
        {
            var middle = gameWidth / 2.0 + AugmentPanelLayout.CardOffset(i, count) * h - left;
            var inner = Inner(line, middle, AugmentPanelLayout.InnerHalf * h, step);
            if (inner > MaxInner) return null;

            var frame = Vector3.Zero;
            var sides = 0;
            for (var side = -1; side <= 1; side += 2)
            {
                var (at, color) = Brightest(line, middle + side * AugmentPanelLayout.FrameOffset * h, AugmentPanelLayout.FrameSearch * h, smooth, step);
                centers[i] += at / 2;
                var contrast = Vector3.Dot(color, LumaWeights) - inner;
                contrasts += Math.Clamp(contrast, 0, 120);
                if (contrast >= MinContrast) { sides++; frame += color; }
            }
            good += sides;
            centers[i] += left;
            rarity[i] = sides > 0 ? FrameRarity(frame / sides) : null;
        }
        // 允許一根外框被游標或特效擋住
        return good < count * 2 - 1 ? null : new(centers, rarity, 0.5 * good / (count * 2) + 0.5 * contrasts / (count * 2 * 120));
    }

    static double Inner(Vector3[] line, double middle, double half, int step)
    {
        double sum = 0;
        var n = 0;
        for (var x = (int)(middle - half); x <= middle + half; x += step)
            if ((uint)x < (uint)line.Length) { sum += Vector3.Dot(line[x], LumaWeights); n++; }
        return n > 0 ? sum / n : 255;
    }

    /// <summary>附近最亮的一小段。外框有寬度，一樣亮的地方取正中間，卡片位置才不會偏一邊。</summary>
    static (double At, Vector3 Color) Brightest(Vector3[] line, double middle, double search, int smooth, int step)
    {
        var color = Vector3.Zero;
        double most = -1, from = middle, to = middle;
        for (var x = (int)(middle - search); x <= middle + search; x += step)
        {
            if (x - smooth < 0 || x + smooth >= line.Length) continue;
            var sum = Vector3.Zero;
            var n = 0;
            for (var t = -smooth; t <= smooth; t += step) { sum += line[x + t]; n++; }
            var luma = Vector3.Dot(sum, LumaWeights) / n;
            if (luma > most + 1) (most, from, to, color) = (luma, x, x, sum / n);
            else if (luma > most - 1) to = x;
        }
        return ((from + to) / 2, color);
    }

    /// <summary>藍色按鈕要截的範圍。</summary>
    public static (int X, int Y, int Width) Button(int gameWidth, int gameHeight)
    {
        var half = (int)Math.Ceiling(AugmentPanelLayout.ButtonTo * gameHeight);
        return (gameWidth / 2 - half, (int)Math.Round(AugmentPanelLayout.ButtonLine * gameHeight), half * 2);
    }

    /// <summary>遊戲畫面裡的這一點在不在藍色按鈕的範圍。</summary>
    public static bool OnButton(int x, int y, int gameWidth, double h) =>
        Math.Abs(x - gameWidth / 2.0) <= AugmentPanelLayout.ButtonHalf * h && y >= AugmentPanelLayout.ButtonTop * h && y <= AugmentPanelLayout.ButtonBottom * h;

    /// <summary>
    /// 藍色按鈕還在不在。平常、滑鼠移上去、按下去深淺都不同，開不開 HDR 也不同，但都是幾乎沒有紅色的純色，中間的圖示明顯不一樣。
    /// 實錄裡只有被「選項」視窗蓋住時認不到。
    /// </summary>
    public static bool HasButton(Band line, double h)
    {
        double middle = line.Width / 2.0, part = (AugmentPanelLayout.ButtonTo - AugmentPanelLayout.ButtonFrom) / 2;
        (double B, double G, double R) Mean(double from, double to) => line.Mean(middle + from * h, middle + to * h);
        var (b, g, r) = Mean(-AugmentPanelLayout.ButtonTo, -AugmentPanelLayout.ButtonTo + part);
        double Off((double B, double G, double R) c) => Math.Max(Math.Abs(c.B - b), Math.Max(Math.Abs(c.G - g), Math.Abs(c.R - r)));
        return b >= 30 && b > g && g >= 3 * r
            && ((double[])[-AugmentPanelLayout.ButtonTo + part, AugmentPanelLayout.ButtonFrom, AugmentPanelLayout.ButtonFrom + part]).All(at => Off(Mean(at, at + part)) <= 4)
            && Off(Mean(-AugmentPanelLayout.ButtonIconHalf, AugmentPanelLayout.ButtonIconHalf)) >= 20;
    }

    /// <summary>銀是灰、金偏紅黃、稜鏡偏紫。只供參考，不能拿來排除候選。</summary>
    static string FrameRarity(Vector3 bgr) => (bgr.Z - bgr.X) switch { >= 14 => "gold", <= -22 => "prismatic", _ => "silver" };
}
