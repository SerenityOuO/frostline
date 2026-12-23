// 比真實畫面更差的條件。SyntheticScreen 畫的是乾淨、完整顯示的標題，只用它會高估；這裡專門找會認錯或誤判的情況。
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Frostline.Vision;

public static class StressTests
{
    /// <param name="Clean">原本的高橫帶</param>
    /// <param name="Before">同一個位置、重骰前的標題</param>
    /// <param name="Empty">選擇畫面還沒出現時的背景</param>
    /// <param name="Centers">卡片中心在橫帶裡的橫向位置</param>
    private sealed record Shot(byte[] Clean, byte[] Before, byte[] Empty, int W, int H, double[] Centers, int GameH, Random Rnd);

    private static readonly (string Name, Func<Shot, byte[]> Make)[] Cases =
    {
        ("原樣", s => s.Clean),
        ("JPEG 品質 40", s => Jpeg(s.Clean, s.W, s.H, 40)),
        ("縮一半再放大（模糊）", s => Blur(s.Clean, s.W, s.H, 0.5)),
        ("亮度剩四成", s => Tone(s.Clean, v => v * 0.4)),
        ("亮度剩兩成", s => Tone(s.Clean, v => v * 0.2)),
        ("過亮 1.6 倍", s => Tone(s.Clean, v => v * 1.6)),
        ("整體發白", s => Tone(s.Clean, v => 70 + v * 0.72)),
        ("淡入到 40%", s => Mix(s.Empty, s.Clean, 0.4)),
        ("淡入到 70%", s => Mix(s.Empty, s.Clean, 0.7)),
        ("重骰換字，舊字還有 50%", s => Mix(s.Clean, s.Before, 0.5)),
        ("重骰換字，舊字還有 25%", s => Mix(s.Clean, s.Before, 0.25)),
        ("標題旁 12 個火花", s => Sparks(s.Clean, s.W, s.H, s.Centers, s.GameH, 12, s.Rnd)),
        ("光線橫過標題", s => Paint(s.Clean, s.W, s.H, g =>
        {
            foreach (double c in s.Centers)
            {
                using var pen = new Pen(Color.FromArgb(150, 230, 190, 90), 0.0022f * s.GameH);
                float y = (float)(s.H * (0.40 + 0.2 * s.Rnd.NextDouble()));
                g.DrawLine(pen, (float)(c - 0.11 * s.GameH), y, (float)(c + 0.11 * s.GameH), y);
            }
        })),
        ("游標蓋住一個字", s => Paint(s.Clean, s.W, s.H, g =>
        {
            float x = (float)(s.Centers[s.Rnd.Next(s.Centers.Length)] + (s.Rnd.NextDouble() - 0.5) * 0.05 * s.GameH), y = s.H * 0.42f, d = 0.03f * s.GameH;
            using var brush = new SolidBrush(Color.FromArgb(230, 190, 90));
            g.FillPolygon(brush, new[] { new PointF(x, y), new PointF(x, y + d), new PointF(x + d * .3f, y + d * .75f), new PointF(x + d * .7f, y + d * .7f) });
        })),
    };

    public static async Task Ocr(Context ctx)
    {
        var reader = new AugmentPanelReader(WindowsOcr.TryCreate() ?? throw new InvalidOperationException("沒有 zh-Hant-TW 的 Windows OCR"), new AugmentNameMatcher(ctx.Augments));
        bool loo = ctx.Arg("loo", "0") == "1"; string only = ctx.Arg("only", "");
        TextStyle style = SyntheticScreen.Styles.First(s => s.Key == ctx.Arg("styles", "細白"));
        var cases = Cases.Where(c => c.Name.Contains(only)).ToArray();
        foreach (var (w, h) in new[] { (3840, 2160), (1920, 1080) })
        {
            var rnd = new Random(5); var order = ctx.Augments.OrderBy(a => a.Id).OrderBy(_ => rnd.Next()).ToArray();
            var tally = cases.ToDictionary(c => c.Name, _ => (Right: 0, Wrong: 0, Old: 0, Unsure: 0, Notes: new List<string>()));
            int panels = order.Length / 3; var sw = Stopwatch.StartNew();
            for (int i = 0; i < panels; i++)
            {
                var now = order.Skip(i * 3).Take(3).ToArray(); var before = Enumerable.Range(0, 3).Select(_ => order[rnd.Next(order.Length)]).ToArray();
                var rarity = now.Select(a => a.Rarity).ToArray();
                var (x, y, bw, bh) = OcrTests.BandArea(w, h, 3, tall: true);
                byte[] Shoot(AugmentEntry[] cards, bool open) => Crop(SyntheticScreen.Render(w, h, cards.Select(a => a.Name).ToArray(), rarity, style, 40 + i, i % 5 == 0, -1, open).Bgra, w, x, y, bw, bh);
                double[] truth = Enumerable.Range(0, 3).Select(k => w / 2.0 + AugmentPanelLayout.CardCenterOffset(k, 3) * h - x).ToArray();
                byte[] clean = Shoot(now, true), old = Shoot(before, true), empty = Shoot(now, false);
                // 探測線給的卡片中心最多會差 0.005H，不能用正確答案
                double[] centers = truth.Select((c, k) => c + (new Random(i * 11 + k).NextDouble() - 0.5) * 0.01 * h).ToArray();
                foreach (var (name, make) in cases)
                {
                    byte[] px = make(new Shot(clean, old, empty, bw, bh, truth, h, new Random(i * 7 + 1)));
                    AlignedBand band = TitleAligner.Align(px, bw, bh, centers, h);
                    var hide = loo ? now.Select(a => (IReadOnlySet<int>?)new HashSet<int> { a.Id }).ToArray() : null;
                    PanelReading read = await reader.ReadAsync(band.Bgra, bw, band.Height, centers, h, rarity, excluded: hide);
                    var t = tally[name];
                    for (int k = 0; k < 3; k++)
                    {
                        AugmentMatch m = read.Cards[k];
                        if (m.Verdict != MatchVerdict.Accepted) t.Unsure++;
                        else if (m.Augment!.Id == now[k].Id) t.Right++;
                        else if (name.StartsWith("重骰") && m.Augment.Id == before[k].Id) t.Old++;
                        else { t.Wrong++; t.Notes.Add($"{now[k].Name}→{m.Augment.Name}"); }
                    }
                    tally[name] = t;
                }
                Progress.Show($"{h}p 較差條件", i + 1, panels, sw);
            }
            foreach (var (name, t) in tally)
                Console.WriteLine($"{h}p\t{name}\t正確 {100.0 * t.Right / (panels * 3):F1}%｜認錯 {t.Wrong}｜讀到舊字 {t.Old}｜沒把握 {t.Unsure}\t{string.Join("、", t.Notes.Take(8))}");
        }
    }

    /// <summary>名單沒收錄的名稱長什麼樣子沒人知道，拿道具、技能、英雄名稱代替，連文字辨識一起測。</summary>
    public static async Task Others(Context ctx)
    {
        var reader = new AugmentPanelReader(WindowsOcr.TryCreate() ?? throw new InvalidOperationException("沒有 zh-Hant-TW 的 Windows OCR"), new AugmentNameMatcher(ctx.Augments));
        var known = ctx.Augments.Select(a => AugmentNameMatcher.Normalize(a.Name)).ToHashSet();
        var names = Directory.GetFiles(ctx.Data, "res-*.json").Where(f => !f.Contains("augment")).SelectMany(AugmentData.AllNames)
            .Where(s => s.Length is >= 2 and <= 9 && s.All(c => c is >= '一' and <= '鿿' or '！' or '：') && !known.Contains(AugmentNameMatcher.Normalize(s))).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToArray();
        foreach (var (w, h) in new[] { (3840, 2160), (1920, 1080) })
        {
            int total = 0; var bad = new List<string>(); var sw = Stopwatch.StartNew();
            for (int i = 0; i + 3 <= names.Length; i += 3)
            {
                OcrTests.Band b = OcrTests.MakeBand(w, h, names[i..(i + 3)], Enumerable.Repeat(AugmentRarity.Gold, 3).ToArray(), SyntheticScreen.Styles[0], i);
                PanelReading read = await reader.ReadAsync(b.Bgra, b.W, b.H, b.Centers, h, b.Rarity);
                for (int k = 0; k < 3; k++) { total++; if (read.Cards[k].Verdict == MatchVerdict.Accepted) bad.Add($"{names[i + k]}→{read.Cards[k].Augment!.Name}"); }
                Progress.Show($"{h}p 不是海克斯的名稱", i / 3 + 1, names.Length / 3, sw);
            }
            Console.WriteLine($"{h}p：{total} 個不是海克斯的名稱，被當成海克斯 {bad.Count} 個（{100.0 * bad.Count / total:F2}%）：{string.Join("、", bad)}");
        }
    }

    /// <summary>探測線的容許範圍，以及長得像介面的反例。</summary>
    public static void Probe(Context ctx)
    {
        const int w = 1920, h = 1080, each = 20, many = 200_000;
        var rnd = new Random(9); var (x0, y0, pw, rows) = AugmentPanelProbe.ProbeArea(w, h);
        bool Open(byte[] screen) => AugmentPanelProbe.Analyze(Crop(screen, w, x0, y0, pw, rows), pw, rows, x0, w, h).IsOpen;
        byte[] Screen(int seed, bool open)
        {
            var g = Enumerable.Range(0, 3).Select(k => ctx.Augments[(seed * 7 + k) % ctx.Augments.Count]).ToArray();
            return SyntheticScreen.Render(w, h, g.Select(a => a.Name).ToArray(), g.Select(a => a.Rarity).ToArray(), SyntheticScreen.Styles[0], seed, cards: open).Bgra;
        }
        string Table(IEnumerable<double> values, Func<int, double, byte[]> make) =>
            string.Join("、", values.Select(v => $"{v}→{Enumerable.Range(0, each).Count(i => Open(make(i, v)))}/{each}"));
        Console.WriteLine("介面縮放：" + Table(new[] { 0.92, 0.94, 0.96, 1, 1.04, 1.06, 1.08 }, (i, v) => Zoom(Screen(i, true), w, h, v)));
        Console.WriteLine("淡入程度：" + Table(new[] { 0.3, 0.4, 0.5, 0.6, 0.8 }, (i, v) => Mix(Screen(i, false), Screen(i, true), v)));
        Console.WriteLine("整體亮度：" + Table(new[] { 0.3, 0.4, 0.5, 0.7, 1.5, 2 }, (i, v) => Tone(Screen(i, true), p => p * v)));

        // 暗底、亮邊、等寬並排的面板：商店、計分板那一類介面的樣子，寬度與間距隨機
        var line = new byte[pw * rows * 4]; var row = new byte[w]; int bad = 0, look = 0; var sw = Stopwatch.StartNew();
        for (int i = 0; i < many; i++)
        {
            Array.Fill(row, (byte)rnd.Next(60)); byte inner = (byte)rnd.Next(40), edge = (byte)rnd.Next(60, 250);
            int n = rnd.Next(2, 9); double cw = 0.08 + rnd.NextDouble() * 0.4, gap = rnd.NextDouble() * 0.12, thick = (0.001 + rnd.NextDouble() * 0.02) * h, off = rnd.Next(2) == 0 ? 0 : (rnd.NextDouble() - 0.5) * 0.8;
            for (int k = 0; k < n; k++)
            {
                double c = w / 2.0 + (off + (k - (n - 1) / 2.0) * (cw + gap)) * h, left = c - cw / 2 * h, right = c + cw / 2 * h;
                for (int x = Math.Max(0, (int)left); x < Math.Min(w, right); x++) row[x] = x < left + thick || x > right - thick ? edge : inner;
            }
            for (int r = 0; r < rows; r++) for (int x = 0; x < pw; x++) { int k = (r * pw + x) * 4; line[k] = line[k + 1] = line[k + 2] = row[x + x0]; }
            if (AugmentPanelProbe.Analyze(line, pw, rows, x0, w, h).IsOpen) { bad++; if (Math.Abs(cw - AugmentPanelLayout.CardWidth) < 0.04 && Math.Abs(cw + gap - AugmentPanelLayout.SpacingThree) < 0.03) look++; }
            Progress.Show("並排面板", i + 1, many, sw);
        }
        Console.WriteLine($"隨機並排面板 {many} 種：誤判 {bad}（{100.0 * bad / many:F1}%），其中 {look} 種的尺寸本來就和選擇畫面差不多");
    }

    /// <summary>標題附近的小亮點（真實截圖裡新的海克斯會有）。</summary>
    public static byte[] Sparks(byte[] px, int w, int h, double[] centers, int gameH, int count, Random rnd) => Paint(px, w, h, g =>
    {
        foreach (double c in centers)
            for (int k = 0; k < count; k++)
            {
                float d = (float)((0.001 + 0.002 * rnd.NextDouble()) * gameH);
                using var brush = new SolidBrush(Color.FromArgb(rnd.Next(120, 255), 255, 225, 150));
                g.FillEllipse(brush, (float)(c + (rnd.NextDouble() - 0.5) * 0.16 * gameH), (float)(rnd.NextDouble() * h), d, d);
            }
    });

    // ---- 影像小工具 --------------------------------------------------------------

    private static byte[] Tone(byte[] px, Func<double, double> f)
    {
        byte[] map = Enumerable.Range(0, 256).Select(i => (byte)Math.Clamp(f(i), 0, 255)).ToArray();
        return px.Select(v => map[v]).ToArray();
    }

    private static byte[] Mix(byte[] a, byte[] b, double t) { var o = new byte[a.Length]; for (int i = 0; i < a.Length; i++) o[i] = (byte)(a[i] * (1 - t) + b[i] * t); return o; }

    private static byte[] Crop(byte[] px, int stride, int x, int y, int w, int h) { var o = new byte[w * h * 4]; for (int r = 0; r < h; r++) Buffer.BlockCopy(px, ((y + r) * stride + x) * 4, o, r * w * 4, w * 4); return o; }

    private static byte[] Paint(byte[] px, int w, int h, Action<Graphics> draw)
    {
        using Bitmap b = ToBitmap(px, w, h);
        using (var g = Graphics.FromImage(b)) { g.SmoothingMode = SmoothingMode.AntiAlias; draw(g); }
        return ToPixels(b);
    }

    private static byte[] Jpeg(byte[] px, int w, int h, long quality)
    {
        using Bitmap b = ToBitmap(px, w, h); using var file = new MemoryStream(); using var options = new EncoderParameters(1);
        options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        b.Save(file, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), options);
        using var read = new Bitmap(file); using Bitmap copy = read.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format32bppRgb);
        return ToPixels(copy);
    }

    private static byte[] Blur(byte[] px, int w, int h, double scale)
    {
        using Bitmap b = ToBitmap(px, w, h), small = new((int)(w * scale), (int)(h * scale), PixelFormat.Format32bppRgb), back = new(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(b, 0, 0, small.Width, small.Height); }
        using (var g = Graphics.FromImage(back)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(small, 0, 0, w, h); }
        return ToPixels(back);
    }

    /// <summary>以畫面正中央為準放大縮小，像是改了遊戲的介面縮放。</summary>
    private static byte[] Zoom(byte[] px, int w, int h, double scale)
    {
        using Bitmap b = ToBitmap(px, w, h), o = new(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(o)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(b, (float)(w * (1 - scale) / 2), (float)(h * (1 - scale) / 2), (float)(w * scale), (float)(h * scale)); }
        return ToPixels(o);
    }

    private static Bitmap ToBitmap(byte[] px, int w, int h)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppRgb); BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(px, 0, d.Scan0, w * h * 4); b.UnlockBits(d); return b;
    }

    private static byte[] ToPixels(Bitmap b)
    {
        BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb); var px = new byte[b.Width * b.Height * 4];
        Marshal.Copy(d.Scan0, px, 0, px.Length); b.UnlockBits(d); return px;
    }
}
