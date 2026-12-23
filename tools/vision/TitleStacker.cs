// 把三、四張卡的標題切出來，轉成黑字白底、放大到適合辨識的大小，直向疊成一張小圖，一次辨識。
//
// 為什麼不直接把整條橫帶丟給 OCR：
//   1. Windows OCR 會把同一橫排的三個標題當成同一行；
//   2. 圖越大越慢，橫帶裡九成以上是空白；
//   3. 「斗內」「溢流」這種兩個字的標題，單獨一行時常常整行讀不到。
// 所以每個標題先裁到剛好有字的範圍，再橫向重複貼幾次湊成夠長的一行。重複的幾份各自比對，還能互相佐證。
namespace Frostline.Vision;

public sealed record StackedTitles(byte[] Gray, int Width, int Height, int Pitch, int Gap, StackedTitles.Slice[] Slices)
{
    /// <param name="Copies">重複貼了幾次；0 表示這張卡的標題區沒有字。</param>
    /// <param name="Step">相鄰兩份的橫向間隔。</param>
    /// <param name="Fingerprint">標題的小指紋，用來便宜地判斷「標題有沒有換掉」。</param>
    public sealed record Slice(int Copies, double Left, double Step, double InkLeft, double InkRight, ulong Fingerprint);

    public int Count => Slices.Length;
}

public static class TitleStacker
{
    /// <summary>實測最準又最快的字高。</summary>
    public const double DefaultGlyph = 32;
    /// <summary>重複貼到至少這麼多個字寬。</summary>
    public const double MinRunGlyphs = 7;

    /// <param name="bgra">標題橫帶的像素（AugmentPanelLayout.TitleBandTop～TitleBandBottom，已含上下位移修正）。</param>
    /// <param name="centers">每張卡中心在橫帶裡的橫向位置。</param>
    /// <param name="sourceGlyph">來源畫面裡一個字的寬度，等於 0.0185H。</param>
    /// <param name="targetGlyph">要放大到多大。</param>
    public static StackedTitles Build(ReadOnlySpan<byte> bgra, int stride, int bandWidth, int bandHeight,
        ReadOnlySpan<double> centers, double halfWidth, double sourceGlyph, double targetGlyph = DefaultGlyph, double minRun = MinRunGlyphs)
    {
        double scale = targetGlyph / sourceGlyph;
        int count = centers.Length;
        int coreTop = (int)Math.Floor(bandHeight * AugmentPanelLayout.TitleCoreTop);
        int coreBottom = Math.Min(bandHeight, (int)Math.Ceiling(bandHeight * AugmentPanelLayout.TitleCoreBottom));
        int coreH = coreBottom - coreTop;
        int sliceH = (int)Math.Round(coreH * scale);
        int gap = (int)Math.Round(targetGlyph * 0.55);
        int pitch = sliceH + gap;
        int pad = (int)Math.Round(targetGlyph * 0.6);
        double between = targetGlyph * 0.35;

        int srcW = (int)(halfWidth * 2);
        var gray = new byte[srcW * coreH];
        var tiles = new (byte[] Pixels, int Width)[count];
        var slices = new StackedTitles.Slice[count];
        int widest = 0;
        for (int i = 0; i < count; i++)
        {
            int x0 = (int)Math.Round(centers[i] - halfWidth);
            ToGray(bgra, stride, bandWidth, x0, coreTop, srcW, coreH, gray);
            Stretch(gray);
            if (!FindInk(gray, srcW, coreH, sourceGlyph, out int a, out int b))
            {
                slices[i] = new StackedTitles.Slice(0, 0, 0, 0, 0, 0);
                tiles[i] = (Array.Empty<byte>(), 0);
                continue;
            }
            int margin = Math.Max(1, (int)(sourceGlyph * 0.08));
            a = Math.Max(0, a - margin); b = Math.Min(srcW, b + margin);
            int tw = Math.Max(4, (int)Math.Round((b - a) * scale));
            var tile = new byte[tw * sliceH];
            Resample(gray, srcW, coreH, a, scale, tile, tw, sliceH);
            tiles[i] = (tile, tw);
            double step = tw + between;
            int copies = Math.Clamp((int)Math.Ceiling(minRun * targetGlyph / step), 1, 4);
            if (copies == 1 && minRun > 0 && (b - a) < sourceGlyph * 7) copies = 2;
            slices[i] = new StackedTitles.Slice(copies, pad, step, x0 + a, x0 + b, Fingerprint(gray, srcW, coreH, a, b));
            widest = Math.Max(widest, (int)Math.Ceiling(pad * 2 + step * copies));
        }

        int width = Math.Max(widest, 64), height = gap + pitch * count;
        var dst = new byte[width * height];
        Array.Fill(dst, (byte)255);
        for (int i = 0; i < count; i++)
        {
            var (tile, tw) = tiles[i];
            int top = gap + i * pitch;
            for (int c = 0; c < slices[i].Copies; c++)
            {
                int left = (int)Math.Round(slices[i].Left + slices[i].Step * c);
                for (int y = 0; y < sliceH; y++)
                    for (int x = 0; x < tw && left + x < width; x++)
                        dst[(top + y) * width + left + x] = (byte)(255 - tile[y * tw + x]);
            }
        }
        return new StackedTitles(dst, width, height, pitch, gap, slices);
    }

    /// <summary>把辨識到的字分回「第幾張卡、第幾份」。</summary>
    public static (int Card, int Copy) Locate(StackedTitles s, double x, double y)
    {
        int card = Math.Clamp((int)Math.Floor((y - s.Gap / 2.0) / s.Pitch), 0, s.Count - 1);
        var slice = s.Slices[card];
        int copy = slice.Copies == 0 ? 0 : Math.Clamp((int)Math.Floor((x - slice.Left) / slice.Step), 0, slice.Copies - 1);
        return (card, copy);
    }

    /// <summary>只算每張卡標題的指紋，不做辨識。選擇畫面開著時用它便宜地看「有沒有人按重骰」。沒有字的卡回傳 0。</summary>
    public static ulong[] Fingerprints(ReadOnlySpan<byte> bgra, int stride, int bandWidth, int bandHeight, ReadOnlySpan<double> centers, double halfWidth, double sourceGlyph)
    {
        int coreTop = (int)Math.Floor(bandHeight * AugmentPanelLayout.TitleCoreTop);
        int coreH = Math.Min(bandHeight, (int)Math.Ceiling(bandHeight * AugmentPanelLayout.TitleCoreBottom)) - coreTop;
        int srcW = (int)(halfWidth * 2), margin = Math.Max(1, (int)(sourceGlyph * 0.08));
        var gray = new byte[srcW * coreH];
        var result = new ulong[centers.Length];
        for (int i = 0; i < result.Length; i++)
        {
            ToGray(bgra, stride, bandWidth, (int)Math.Round(centers[i] - halfWidth), coreTop, srcW, coreH, gray);
            Stretch(gray);
            if (FindInk(gray, srcW, coreH, sourceGlyph, out int a, out int b))
                result[i] = Fingerprint(gray, srcW, coreH, Math.Max(0, a - margin), Math.Min(srcW, b + margin));
        }
        return result;
    }

    /// <summary>
    /// 超過這個差距就重讀那一張。這只是「值得再讀一次」的提示，不能當成「標題換了」：
    /// 標題旁邊有火花時，同一個標題也常常超過；反過來，241 個名稱兩兩比有 0.2%～1.1% 不到這個差距。
    /// 所以標籤要等重讀出不同的名稱才換，另外固定時間整組重讀一次。
    /// </summary>
    public const int ChangedDistance = 8;

    /// <summary>兩個指紋差幾個位元。</summary>
    public static int Distance(ulong a, ulong b) => System.Numerics.BitOperations.PopCount(a ^ b);

    private static void ToGray(ReadOnlySpan<byte> src, int stride, int w, int x0, int y0, int gw, int gh, byte[] dst)
    {
        for (int y = 0; y < gh; y++)
            for (int x = 0; x < gw; x++)
            {
                int sx = x0 + x;
                if ((uint)sx >= (uint)w) { dst[y * gw + x] = 0; continue; }
                int k = (y0 + y) * stride + sx * 4;
                dst[y * gw + x] = (byte)((src[k] * 29 + src[k + 1] * 150 + src[k + 2] * 77) >> 8);
            }
    }

    /// <summary>把暗底拉到 0、最亮的筆畫拉到 255。底色取中位數，亮度取第 99.5 百分位。</summary>
    private static void Stretch(byte[] g)
    {
        Span<int> hist = stackalloc int[256];
        hist.Clear();
        foreach (byte v in g) hist[v]++;
        int n = g.Length, acc = 0, lo = 0, hi = 255;
        for (int i = 0; i < 256; i++) { acc += hist[i]; if (acc >= n / 2) { lo = i; break; } }
        acc = 0;
        for (int i = 255; i >= 0; i--) { acc += hist[i]; if (acc >= n * 0.005) { hi = i; break; } }
        lo = Math.Min(255, lo + 6);
        if (hi - lo < 40) hi = lo + 40;      // 幾乎沒有字：不要把雜訊放大
        Span<byte> lut = stackalloc byte[256];
        for (int i = 0; i < 256; i++) lut[i] = (byte)Math.Clamp((i - lo) * 255 / (hi - lo), 0, 255);
        for (int i = 0; i < n; i++) g[i] = lut[g[i]];
    }

    /// <summary>找出有字的左右範圍。離其他筆畫超過兩個字寬的小亮點（火花、光點）不算。</summary>
    private static bool FindInk(byte[] g, int w, int h, double glyph, out int left, out int right)
    {
        left = right = 0;
        int need = Math.Max(1, h / 14);
        Span<bool> ink = w <= 4096 ? stackalloc bool[w] : new bool[w];
        for (int x = 0; x < w; x++)
        {
            int n = 0;
            for (int y = 0; y < h; y++) if (g[y * w + x] > 96) n++;
            ink[x] = n >= need;
        }
        // 分段：間隔超過 2.6 個字寬就斷開（「純粹 - 法師」中間的空格接近兩個字寬，不能切斷），取有字欄數最多的一段（標題置中，通常只有一段）
        int maxGap = (int)(glyph * 2.6), bestCount = 0, start = -1, last = -1, cnt = 0;
        for (int x = 0; x <= w; x++)
        {
            bool on = x < w && ink[x];
            if (on) { if (start < 0) start = x; last = x; cnt++; }
            if (start >= 0 && (x == w || x - last > maxGap))
            {
                if (cnt > bestCount) { bestCount = cnt; left = start; right = last + 1; }
                start = -1; cnt = 0;
            }
        }
        return bestCount >= glyph * 0.5;
    }

    private static void Resample(byte[] src, int w, int h, int x0, double scale, byte[] dst, int dw, int dh)
    {
        double inv = 1 / scale;
        for (int y = 0; y < dh; y++)
        {
            double sy = Math.Clamp((y + 0.5) * inv - 0.5, 0, h - 1);
            int y0 = (int)sy, y1 = Math.Min(h - 1, y0 + 1);
            int fy = (int)((sy - y0) * 256);
            for (int x = 0; x < dw; x++)
            {
                double sx = Math.Clamp(x0 + (x + 0.5) * inv - 0.5, 0, w - 1);
                int xa = (int)sx, xb = Math.Min(w - 1, xa + 1);
                int fx = (int)((sx - xa) * 256);
                int top = src[y0 * w + xa] * (256 - fx) + src[y0 * w + xb] * fx;
                int bottom = src[y1 * w + xa] * (256 - fx) + src[y1 * w + xb] * fx;
                dst[y * dw + x] = (byte)((top * (256 - fy) + bottom * fy) >> 16);
            }
        }
    }

    /// <summary>16×4 格的平均亮度，亮於整體平均的格子記 1。</summary>
    private static ulong Fingerprint(byte[] g, int w, int h, int a, int b)
    {
        Span<long> cell = stackalloc long[64];
        long total = 0;
        for (int cy = 0; cy < 4; cy++)
            for (int cx = 0; cx < 16; cx++)
            {
                int xa = a + (b - a) * cx / 16, xb = Math.Max(xa + 1, a + (b - a) * (cx + 1) / 16);
                int ya = h * cy / 4, yb = Math.Max(ya + 1, h * (cy + 1) / 4);
                long s = 0;
                for (int y = ya; y < yb; y++) for (int x = xa; x < xb && x < w; x++) s += g[y * w + x];
                cell[cy * 16 + cx] = s * 1000 / ((xb - xa) * (yb - ya));
                total += cell[cy * 16 + cx];
            }
        long mean = total / 64;
        ulong bits = 0;
        for (int i = 0; i < 64; i++) if (cell[i] > mean) bits |= 1UL << i;
        return bits;
    }
}
