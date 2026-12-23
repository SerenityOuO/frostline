namespace Frostline.Vision;

/// <summary>一張卡的標題：灰階，底色壓成全黑、筆畫拉到全白。</summary>
/// <param name="Left">有字的範圍從哪一欄開始</param>
/// <param name="Right">到哪一欄為止；0 代表這一塊沒有字</param>
internal sealed record Title(byte[] Gray, int Width, int Height, int Left, int Right);

/// <summary>
/// 把標題切出來，黑字白底、放大到適合辨識的大小，直向疊成一張小圖一次讀完。
/// 不直接把整條橫帶送去辨識，因為三個標題會被當成同一行；兩個字的標題單獨一行又常常整行讀不到，
/// 所以每個標題橫向重複貼幾次湊成夠長的一行，幾份還能互相佐證。
/// </summary>
internal static class TitleStacker
{
    /// <summary>重複貼到至少這麼多個字寬。</summary>
    const double RunGlyphs = 7;

    /// <param name="center">卡片中心在橫帶裡的橫向位置</param>
    public static Title Cut(Band band, double center, double h)
    {
        var glyph = AugmentPanelLayout.GlyphWidth * h;
        var half = AugmentPanelLayout.TitleHalfWidth * h;
        int width = (int)(half * 2), left = (int)Math.Round(center - half);
        var top = (int)Math.Floor(band.Height * AugmentPanelLayout.TitleCoreTop);
        var height = Math.Min(band.Height, (int)Math.Ceiling(band.Height * AugmentPanelLayout.TitleCoreBottom)) - top;

        var gray = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if ((uint)(left + x) < (uint)band.Width) gray[y * width + x] = (byte)band.Luma(left + x, top + y);
        Stretch(gray);
        var (from, to) = Ink(gray, width, height, glyph);
        if (to == 0) return new(gray, width, height, 0, 0);
        var margin = Math.Max(1, (int)(glyph * 0.08));
        return new(gray, width, height, Math.Max(0, from - margin), Math.Min(width, to + margin));
    }

    /// <summary>底色取中位數，最亮的筆畫取最高的一小部分。</summary>
    public static (int Dark, int Bright) Levels(ReadOnlySpan<int> histogram, double brightest)
    {
        var total = 0;
        foreach (var n in histogram) total += n;
        int dark = 0, bright = 255;
        for (var sum = histogram[0]; sum < total / 2; sum += histogram[dark]) dark++;
        for (var sum = histogram[255]; sum < total * brightest; sum += histogram[bright]) bright--;
        return (dark, bright);
    }

    static void Stretch(byte[] gray)
    {
        Span<int> histogram = stackalloc int[256];
        histogram.Clear();
        foreach (var v in gray) histogram[v]++;
        var (dark, bright) = Levels(histogram, 0.005);
        dark = Math.Min(255, dark + 6);
        bright = Math.Max(bright, dark + 40);   // 幾乎沒有字時，不要把雜訊放大
        Span<byte> map = stackalloc byte[256];
        for (var i = 0; i < 256; i++) map[i] = (byte)Math.Clamp((i - dark) * 255 / (bright - dark), 0, 255);
        foreach (ref var v in gray.AsSpan()) v = map[v];
    }

    /// <summary>有字的左右範圍；沒有字回 (0, 0)。離其他筆畫太遠的小亮點（火花）不算。</summary>
    static (int From, int To) Ink(byte[] gray, int width, int height, double glyph)
    {
        // 間隔超過 2.6 個字寬就斷開（「純粹 - 法師」中間接近兩個字寬，不能切斷），取筆畫最多的一段
        int need = Math.Max(1, height / 14), gap = (int)(glyph * 2.6);
        int from = 0, to = 0, most = 0, start = -1, last = -1, count = 0;
        for (var x = 0; x <= width; x++)
        {
            var lit = 0;
            if (x < width) for (var y = 0; y < height; y++) if (gray[y * width + x] > 96) lit++;
            if (lit >= need)
            {
                if (start < 0) start = x;
                last = x;
                count++;
            }
            if (start >= 0 && (x == width || x - last > gap))
            {
                if (count > most) (most, from, to) = (count, start, last + 1);
                (start, count) = (-1, 0);
            }
        }
        return most >= glyph * 0.5 ? (from, to) : (0, 0);
    }

    /// <param name="titles">每一張都要有字</param>
    /// <param name="target">一個字要縮放成幾像素</param>
    public static StackedTitles Stack(IReadOnlyList<Title> titles, double h, double target)
    {
        var glyph = AugmentPanelLayout.GlyphWidth * h;
        var scale = target / glyph;
        var rowHeight = (int)Math.Round(titles[0].Height * scale);
        int gap = (int)Math.Round(target * 0.55), side = (int)Math.Round(target * 0.6);
        var rows = new (byte[] Tile, int Width, int Copies, double Step)[titles.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            var t = titles[i];
            var ink = t.Right - t.Left;
            var tileWidth = Math.Max(4, (int)Math.Round(ink * scale));
            var step = tileWidth + target * 0.35;
            var copies = Math.Clamp((int)Math.Ceiling(RunGlyphs * target / step), ink < glyph * RunGlyphs ? 2 : 1, 4);
            rows[i] = (Resample(t, scale, tileWidth, rowHeight), tileWidth, copies, step);
        }

        var width = Math.Max(64, rows.Max(r => (int)Math.Ceiling(side * 2 + r.Step * r.Copies)));
        var height = gap + (rowHeight + gap) * rows.Length;
        var gray = new byte[width * height];
        Array.Fill(gray, (byte)255);
        for (var i = 0; i < rows.Length; i++)
            for (var copy = 0; copy < rows[i].Copies; copy++)
            {
                var left = (int)Math.Round(side + rows[i].Step * copy);
                for (var y = 0; y < rowHeight; y++)
                    for (var x = 0; x < rows[i].Width; x++)
                        gray[(gap + i * (rowHeight + gap) + y) * width + left + x] = (byte)(255 - rows[i].Tile[y * rows[i].Width + x]);
            }
        return new(gray, width, height, rowHeight + gap, gap, side, [.. rows.Select(r => (r.Copies, r.Step))]);
    }

    static byte[] Resample(Title t, double scale, int width, int height)
    {
        var result = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var sy = Math.Clamp((y + 0.5) / scale - 0.5, 0, t.Height - 1);
            int y0 = (int)sy, y1 = Math.Min(t.Height - 1, y0 + 1), fy = (int)((sy - y0) * 256);
            for (var x = 0; x < width; x++)
            {
                var sx = Math.Clamp(t.Left + (x + 0.5) / scale - 0.5, 0, t.Width - 1);
                int x0 = (int)sx, x1 = Math.Min(t.Width - 1, x0 + 1), fx = (int)((sx - x0) * 256);
                var upper = t.Gray[y0 * t.Width + x0] * (256 - fx) + t.Gray[y0 * t.Width + x1] * fx;
                var lower = t.Gray[y1 * t.Width + x0] * (256 - fx) + t.Gray[y1 * t.Width + x1] * fx;
                result[y * width + x] = (byte)((upper * (256 - fy) + lower * fy) >> 16);
            }
        }
        return result;
    }
}

/// <summary>疊好的圖，黑字白底。</summary>
/// <param name="Pitch">相鄰兩張卡差幾列</param>
/// <param name="Rows">每張卡重複貼了幾次、間隔多寬</param>
internal sealed record StackedTitles(byte[] Gray, int Width, int Height, int Pitch, int Gap, int Side, (int Copies, double Step)[] Rows)
{
    /// <summary>把認到的字分回第幾張卡、第幾份，再照左右順序接起來。</summary>
    public string[][] Split(IEnumerable<OcrWord> words)
    {
        var found = Rows.Select(r => Enumerable.Range(0, r.Copies).Select(_ => new List<OcrWord>()).ToArray()).ToArray();
        foreach (var word in words)
        {
            var row = Math.Clamp((int)Math.Floor((word.Y - Gap / 2.0) / Pitch), 0, Rows.Length - 1);
            found[row][Math.Clamp((int)Math.Floor((word.X - Side) / Rows[row].Step), 0, Rows[row].Copies - 1)].Add(word);
        }
        return [.. found.Select(row => row.Select(copy => string.Concat(copy.OrderBy(w => w.X).Select(w => w.Text))).ToArray())];
    }
}
