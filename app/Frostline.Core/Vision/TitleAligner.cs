namespace Frostline.Vision;

/// <summary>一塊截下來的畫面：BGRA，列與列之間沒有補齊。Pixels 是重複使用的緩衝區，可能比這一塊大。</summary>
/// <param name="Start">從第幾個位元組開始</param>
internal readonly record struct Band(byte[] Pixels, int Start, int Width, int Height)
{
    public int Luma(int x, int y)
    {
        var k = Start + (y * Width + x) * 4;
        return (Pixels[k] * 29 + Pixels[k + 1] * 150 + Pixels[k + 2] * 77) >> 8;
    }

    public Band Rows(int top, int height) => this with { Start = Start + top * Width * 4, Height = Math.Min(height, Height - top) };

    /// <summary>橫向一段的平均顏色；超出畫面的部分不算，全都在外面就是黑的。</summary>
    public (double B, double G, double R) Mean(double from, double to)
    {
        int left = Math.Max(0, (int)Math.Ceiling(from)), right = Math.Min(Width, (int)to + 1), n = Math.Max(1, (right - left) * Height);
        long b = 0, g = 0, r = 0;
        for (var y = 0; y < Height; y++)
            for (var x = left; x < right; x++)
            {
                var k = Start + (y * Width + x) * 4;
                (b, g, r) = (b + Pixels[k], g + Pixels[k + 1], r + Pixels[k + 2]);
            }
        return ((double)b / n, (double)g / n, (double)r / n);
    }

    /// <summary>從 left 開始的 count 欄，每一欄由上到下的平均亮度。超出畫面的當成黑的。</summary>
    public byte[] Columns(int left, int count)
    {
        var line = new byte[count];
        for (var i = 0; i < count; i++)
        {
            if ((uint)(left + i) >= (uint)Width) continue;
            var sum = 0;
            for (var y = 0; y < Height; y++) sum += Luma(left + i, y);
            line[i] = (byte)(sum / Height);
        }
        return line;
    }
}

/// <summary>
/// 遊戲改版時，卡片裡的標題可能上下移一點（台服 2026 年春天就往下移過 0.0115H），差 0.004H 就會讀不好。
/// 所以截高一點的橫帶，自己找出標題那一行在哪裡。
/// </summary>
internal static class TitleAligner
{
    /// <summary>要截的高橫帶。</summary>
    public const double TallTop = 0.3700, TallBottom = 0.4450;
    /// <summary>最多往上、往下找這麼多。往下不能太多，否則會碰到標籤（輔助、傷害…）。</summary>
    const double MaxUp = 0.0160, MaxDown = 0.0100;
    /// <summary>標題上下緊鄰的空隙。</summary>
    const double Gap = 0.0035;

    /// <summary>標題比預期位置往下移多少（單位 H）；沒有像標題的一行字時是 null。</summary>
    /// <param name="centers">每張卡中心在橫帶裡的橫向位置</param>
    public static double? Align(Band tall, IReadOnlyList<double> centers, double h)
    {
        var ink = RowInk(tall, centers, h);
        var sum = new double[tall.Height + 1];
        for (var y = 0; y < tall.Height; y++) sum[y + 1] = sum[y] + ink[y];
        int Row(double at) => Math.Clamp((int)Math.Round((at - TallTop) * h), 0, tall.Height);
        double Ink(double top, double bottom) => sum[Row(bottom)] - sum[Row(top)];

        // 標題那一行：裡面有字、緊鄰的上下兩條空隙沒有字
        double best = 0, shift = 0, inside = 0;
        for (var d = -MaxUp; d <= MaxDown + 1e-9; d += 1 / h)
        {
            double top = AugmentPanelLayout.TitleTop + d, bottom = AugmentPanelLayout.TitleBottom + d;
            var text = Ink(top, bottom);
            var score = text - 3 * (Ink(top - Gap, top) + Ink(bottom, bottom + Gap)) - Math.Abs(d) * text * 4;   // 一樣好的時候，選離預期位置近的
            if (score > best) (best, shift, inside) = (score, d, text);
        }
        // 每張卡平均至少要有大約一個字的筆畫
        var glyph = AugmentPanelLayout.GlyphWidth * h;
        return best > 0 && inside >= glyph * glyph * 0.12 * centers.Count ? shift : null;
    }

    /// <summary>從高橫帶切出標題橫帶。</summary>
    public static Band Crop(Band tall, double shift, double h) => tall.Rows(
        Math.Clamp((int)Math.Round((AugmentPanelLayout.TitleBandTop + shift - TallTop) * h), 0, tall.Height - 1),
        (int)Math.Round((AugmentPanelLayout.TitleBandBottom - AugmentPanelLayout.TitleBandTop) * h));

    /// <summary>每一列有多少亮點。金色的「全新！」和光線比白色標題暗，用較高的門檻濾掉大半。</summary>
    static double[] RowInk(Band tall, IReadOnlyList<double> centers, double h)
    {
        var rows = new double[tall.Height];
        var half = (int)(AugmentPanelLayout.TitleHalfWidth * h * 0.92);
        Span<int> histogram = stackalloc int[256];
        foreach (var center in centers)
        {
            int left = Math.Max(0, (int)center - half), right = Math.Min(tall.Width, (int)center + half);
            histogram.Clear();
            for (var y = 0; y < tall.Height; y++) for (var x = left; x < right; x++) histogram[tall.Luma(x, y)]++;
            var (dark, bright) = TitleStacker.Levels(histogram, 0.003);
            if (bright - dark < 40) continue;
            var cut = dark + (int)((bright - dark) * 0.45);
            for (var y = 0; y < tall.Height; y++) for (var x = left; x < right; x++) if (tall.Luma(x, y) > cut) rows[y]++;
        }
        // 太零星的亮點（火花）不算
        var floor = AugmentPanelLayout.GlyphWidth * h * 0.12 * centers.Count;
        for (var y = 0; y < rows.Length; y++) rows[y] = Math.Max(0, rows[y] - floor);
        return rows;
    }
}
