// 遊戲改版時，卡片裡的標題可能上下移一點（台服 2026 年春天就往下移過 0.0115H）。
// 第一次看到選擇畫面時，先截高一點的橫帶，自己找出標題那一行在哪裡，之後就沿用同一個偏移量。
namespace Frostline.Vision;

/// <param name="Shift">標題比預期位置往下移多少，單位是畫面高度 H。</param>
/// <param name="Found">有沒有找到像標題的一行字；沒找到時 Shift 是 0。</param>
/// <param name="Bgra">切好的標題橫帶，可以直接交給 AugmentPanelReader。</param>
public sealed record AlignedBand(double Shift, bool Found, byte[] Bgra, int Width, int Height);

public static class TitleAligner
{
    /// <summary>第一次要截的高橫帶範圍。</summary>
    public const double TallTop = 0.3700, TallBottom = 0.4450;
    /// <summary>往上最多找這麼多、往下最多找這麼多。往下不能太多，否則會碰到標籤（輔助、傷害…）。</summary>
    public const double MaxUp = 0.0160, MaxDown = 0.0100;

    /// <param name="bgra">高橫帶的像素（TallTop～TallBottom），列與列之間沒有補齊位元組。</param>
    /// <param name="centers">每張卡中心在橫帶裡的橫向位置。</param>
    public static AlignedBand Align(ReadOnlySpan<byte> bgra, int width, int height, ReadOnlySpan<double> centers, double gameHeight)
    {
        double[] rows = RowInk(bgra, width, height, centers, gameHeight);
        var sum = new double[height + 1];
        for (int y = 0; y < height; y++) sum[y + 1] = sum[y] + rows[y];
        double Ink(double top, double bottom)
        {
            int a = Math.Clamp((int)Math.Round((top - TallTop) * gameHeight), 0, height), b = Math.Clamp((int)Math.Round((bottom - TallTop) * gameHeight), a, height);
            return sum[b] - sum[a];
        }

        // 標題那一行：裡面有字、緊鄰的上下兩條空隙沒有字
        const double guard = 0.0035;
        double best = double.MinValue, shift = 0, inside = 0;
        double step = 1.0 / gameHeight;
        for (double d = -MaxUp; d <= MaxDown + 1e-9; d += step)
        {
            double t = AugmentPanelLayout.TitleTop + d, b = AugmentPanelLayout.TitleBottom + d;
            double ink = Ink(t, b), edge = Ink(t - guard, t) + Ink(b, b + guard);
            double score = ink - 3 * edge - Math.Abs(d) * ink * 4;    // 一樣好的時候，選離預期位置近的
            if (score > best) { best = score; shift = d; inside = ink; }
        }
        // 每張卡平均至少要有大約一個字的筆畫
        double oneGlyph = AugmentPanelLayout.GlyphWidth * gameHeight * AugmentPanelLayout.GlyphWidth * gameHeight * 0.12;
        bool found = best > 0 && inside >= oneGlyph * centers.Length;
        if (!found) shift = 0;

        int top = Math.Clamp((int)Math.Round((AugmentPanelLayout.TitleBandTop + shift - TallTop) * gameHeight), 0, height - 1);
        int bandH = Math.Min(height - top, (int)Math.Round((AugmentPanelLayout.TitleBandBottom - AugmentPanelLayout.TitleBandTop) * gameHeight));
        return new AlignedBand(shift, found, bgra.Slice(top * width * 4, bandH * width * 4).ToArray(), width, bandH);
    }

    /// <summary>每一列有多少亮點。金色的「全新！」和光線比白色標題暗，用較高的門檻濾掉大半。</summary>
    private static double[] RowInk(ReadOnlySpan<byte> bgra, int width, int height, ReadOnlySpan<double> centers, double gameHeight)
    {
        var rows = new double[height];
        int half = (int)(AugmentPanelLayout.TitleHalfWidth * gameHeight * 0.92);
        Span<int> hist = stackalloc int[256];
        foreach (double c in centers)
        {
            int x0 = Math.Max(0, (int)c - half), x1 = Math.Min(width, (int)c + half);
            hist.Clear();
            for (int y = 0; y < height; y++) for (int x = x0; x < x1; x++) hist[Luma(bgra, (y * width + x) * 4)]++;
            int n = (x1 - x0) * height, acc = 0, lo = 0, hi = 255;
            for (int i = 0; i < 256; i++) { acc += hist[i]; if (acc >= n / 2) { lo = i; break; } }
            acc = 0;
            for (int i = 255; i >= 0; i--) { acc += hist[i]; if (acc >= n * 0.003) { hi = i; break; } }
            if (hi - lo < 40) continue;
            int cut = lo + (int)((hi - lo) * 0.45);
            for (int y = 0; y < height; y++) { int k = 0; for (int x = x0; x < x1; x++) if (Luma(bgra, (y * width + x) * 4) > cut) k++; rows[y] += k; }
        }
        // 太零星的亮點（火花）不算
        double floor = AugmentPanelLayout.GlyphWidth * gameHeight * 0.12 * centers.Length;
        for (int y = 0; y < height; y++) rows[y] = Math.Max(0, rows[y] - floor);
        return rows;
    }

    private static int Luma(ReadOnlySpan<byte> p, int k) => (p[k] * 29 + p[k + 1] * 150 + p[k + 2] * 77) >> 8;
}
