// 便宜的「選擇畫面有沒有開」判斷：只看一條兩像素高的橫線，不做文字辨識。
namespace Frostline.Vision;

public sealed record PanelProbe(bool IsOpen, int CardCount, double Confidence, double[] CenterX, AugmentRarity[] Rarity)
{
    public static readonly PanelProbe Closed = new(false, 0, 0, Array.Empty<double>(), Array.Empty<AugmentRarity>());
}

public static class AugmentPanelProbe
{
    public const int Rows = 2;
    /// <summary>外框比卡片內側至少要亮這麼多（0~255）。真實截圖最低 94，一般遊戲畫面很少六根都超過 45。</summary>
    public const double MinContrast = 45;
    /// <summary>卡片內側的平均亮度上限。真實截圖是 12~17。</summary>
    public const double MaxInner = 45;

    /// <summary>探測線要截的範圍（遊戲畫面內的像素）：涵蓋四張卡的最外側外框。</summary>
    public static (int X, int Y, int Width, int Height) ProbeArea(int gameWidth, int gameHeight)
    {
        double half = (1.5 * AugmentPanelLayout.SpacingFour + AugmentPanelLayout.FrameOffset + AugmentPanelLayout.FrameSearch + 0.006) * gameHeight;
        int x0 = Math.Max(0, (int)Math.Floor(gameWidth / 2.0 - half));
        int x1 = Math.Min(gameWidth, (int)Math.Ceiling(gameWidth / 2.0 + half));
        return (x0, (int)Math.Round(AugmentPanelLayout.ProbeLine * gameHeight), x1 - x0, Rows);
    }

    /// <param name="bgra">探測線的像素（BGRA，列高為 rows，沒有補齊位元組）。</param>
    public static PanelProbe Analyze(ReadOnlySpan<byte> bgra, int width, int rows, int originX, int gameWidth, int gameHeight)
    {
        Span<float> b = width <= 6000 ? stackalloc float[width] : new float[width];
        Span<float> g = width <= 6000 ? stackalloc float[width] : new float[width];
        Span<float> r = width <= 6000 ? stackalloc float[width] : new float[width];
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < width; x++)
            {
                int k = (y * width + x) * 4;
                b[x] += bgra[k]; g[x] += bgra[k + 1]; r[x] += bgra[k + 2];
            }
        float inv = 1f / rows;
        for (int x = 0; x < width; x++) { b[x] *= inv; g[x] *= inv; r[x] *= inv; }

        PanelProbe three = Try(3, b, g, r, originX, gameWidth, gameHeight);
        PanelProbe four = Try(4, b, g, r, originX, gameWidth, gameHeight);
        PanelProbe best = four.Confidence > three.Confidence ? four : three;
        return best;
    }

    private static PanelProbe Try(int count, ReadOnlySpan<float> b, ReadOnlySpan<float> g, ReadOnlySpan<float> r, int originX, int gameWidth, int gameHeight)
    {
        double h = gameHeight;
        int smooth = Math.Max(1, (int)Math.Round(0.0045 * h));           // 外框寬約 0.018H，取中間一小段平均
        int step = Math.Max(1, gameHeight / 540);
        var centers = new double[count];
        var rarity = new AugmentRarity[count];
        int good = 0, darkCards = 0;
        double contrastSum = 0;
        Span<double> peakX = stackalloc double[2];
        for (int i = 0; i < count; i++)
        {
            double cx = gameWidth / 2.0 + AugmentPanelLayout.CardCenterOffset(i, count) * h - originX;
            double sum = 0; int n = 0;
            for (int x = (int)(cx - AugmentPanelLayout.InnerHalf * h); x <= cx + AugmentPanelLayout.InnerHalf * h; x += step)
                if ((uint)x < (uint)b.Length) { sum += Luma(b[x], g[x], r[x]); n++; }
            double inner = n > 0 ? sum / n : 255;
            if (inner <= MaxInner) darkCards++;

            double pb = 0, pg = 0, pr = 0;
            int sides = 0;
            for (int side = 0; side < 2; side++)
            {
                double mid = cx + (side == 0 ? -1 : 1) * AugmentPanelLayout.FrameOffset * h;
                double bestL = -1, bestX = mid, bb = 0, bg = 0, br = 0;
                for (int x = (int)(mid - AugmentPanelLayout.FrameSearch * h); x <= mid + AugmentPanelLayout.FrameSearch * h; x += step)
                {
                    if (x - smooth < 0 || x + smooth >= b.Length) continue;
                    double sb = 0, sg = 0, sr = 0; int m = 0;
                    for (int t = -smooth; t <= smooth; t += step) { sb += b[x + t]; sg += g[x + t]; sr += r[x + t]; m++; }
                    double l = Luma(sb / m, sg / m, sr / m);
                    if (l > bestL) { bestL = l; bestX = x; bb = sb / m; bg = sg / m; br = sr / m; }
                }
                peakX[side] = bestX;
                double contrast = bestL - inner;
                if (contrast >= MinContrast && inner <= MaxInner) { good++; sides++; pb += bb; pg += bg; pr += br; }
                contrastSum += Math.Max(0, Math.Min(contrast, 120));
            }
            centers[i] = (peakX[0] + peakX[1]) / 2 + originX;
            rarity[i] = sides > 0 ? ClassifyFrame(pr / sides, pg / sides, pb / sides) : AugmentRarity.Unknown;
        }
        int total = count * 2;
        // 允許一根外框被游標、特效擋住；但每張卡的內側都必須是暗的
        bool open = good >= total - 1 && darkCards == count;
        double confidence = open ? 0.5 * good / total + 0.5 * contrastSum / (total * 120) : 0;
        return open ? new PanelProbe(true, count, confidence, centers, rarity) : PanelProbe.Closed;
    }

    /// <summary>外框顏色：銀＝灰（三色接近）、金＝偏紅黃、稜鏡＝偏紫。只供參考，不能拿來排除候選。</summary>
    public static AugmentRarity ClassifyFrame(double r, double g, double b)
    {
        if (r - b >= 14) return AugmentRarity.Gold;
        if (b - r >= 22) return AugmentRarity.Prismatic;
        return AugmentRarity.Silver;
    }

    private static double Luma(double b, double g, double r) => 0.299 * r + 0.587 * g + 0.114 * b;
}
