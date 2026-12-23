// 測「選擇畫面有沒有開」的便宜判斷：該開的要抓到，遊戲畫面、漸層、直條紋不可以誤判。
using System.Diagnostics;

namespace Frostline.Vision;

public static class ProbeTests
{
    private static readonly (int W, int H)[] Screens =
        { (3840, 2160), (2560, 1440), (1920, 1080), (1920, 1200), (3440, 1440), (1600, 900), (1280, 720) };

    public static void Run(Context ctx)
    {
        var all = ctx.Augments;
        var rnd = new Random(7);
        var sw = Stopwatch.StartNew();
        int perScreen = 12, total = Screens.Length * 2 * perScreen, done = 0;
        int rarityOk = 0, rarityAll = 0; double centerWorst = 0;
        foreach (int cards in new[] { 3, 4 })
            foreach (var (w, h) in Screens)
            {
                int open = 0; double low = 1;
                for (int i = 0; i < perScreen; i++)
                {
                    var pick = Enumerable.Range(0, cards).Select(_ => all[rnd.Next(all.Count)]).ToArray();
                    // 真實畫面同一次三張通常同稀有度；這裡刻意混著測分類
                    var rarity = pick.Select(_ => (AugmentRarity)rnd.Next(1, 4)).ToArray();
                    TextStyle style = SyntheticScreen.Styles[i % 2 == 0 ? 0 : SyntheticScreen.Styles.Length - 1];
                    var p = SyntheticScreen.Render(w, h, pick.Select(a => a.Name).ToArray(), rarity, style, i * 31 + h, i % 3 == 0, i % 4 == 0 ? i / 4 % cards : -1);
                    // 台服截圖實測整體會偏右約 5 像素（1080p），這裡左右各偏 0.006H
                    int shift = (int)((i % 3 - 1) * 0.006 * h);
                    PanelProbe r = Probe(p.Bgra, w, h, shift);
                    if (r.IsOpen && r.CardCount == cards)
                    {
                        open++; low = Math.Min(low, r.Confidence);
                        for (int k = 0; k < cards; k++)
                        {
                            rarityAll++; if (r.Rarity[k] == rarity[k]) rarityOk++;
                            double truth = w / 2.0 + AugmentPanelLayout.CardCenterOffset(k, cards) * h - shift;
                            centerWorst = Math.Max(centerWorst, Math.Abs(r.CenterX[k] - truth) / h);
                        }
                    }
                    Progress.Show("合成選擇畫面", ++done, total, sw);
                }
                Console.WriteLine($"{cards} 張卡 {w}x{h}：抓到 {open}/{perScreen}，最低把握 {low:F2}");
            }
        Console.WriteLine($"稀有度顏色判斷正確 {rarityOk}/{rarityAll}；卡片中心誤差最大 {centerWorst:F4}H");

        // 沒有選擇畫面：花背景、直條紋、暗畫面
        int neg = 0, bad = 0, negTotal = 300; sw.Restart();
        for (int i = 0; i < negTotal; i++)
        {
            byte[] px = i % 3 == 0 ? Bars(1920, 1080, rnd) : SyntheticScreen.Render(1920, 1080, Array.Empty<string>(), Array.Empty<AugmentRarity>(), SyntheticScreen.Styles[0], 5000 + i, cards: false).Bgra;
            if (i % 5 == 4) for (int k = 0; k < px.Length; k++) px[k] = (byte)(px[k] / 3);
            neg++; if (Probe(px, 1920, 1080, 0).IsOpen) bad++;
            Progress.Show("沒有選擇畫面", i + 1, negTotal, sw);
        }
        Console.WriteLine($"沒有選擇畫面 {neg} 張，誤判成有開 {bad} 張");
        StressTests.Probe(ctx);

        Fingerprints(ctx);

        // 分析本身的成本
        var (ax, _, aw, rows) = AugmentPanelProbe.ProbeArea(3840, 2160);
        var line = new byte[aw * rows * 4]; rnd.NextBytes(line);
        for (int i = 0; i < 200; i++) AugmentPanelProbe.Analyze(line, aw, rows, ax, 3840, 2160);
        var meter = new Meter();
        for (int i = 0; i < 2000; i++) AugmentPanelProbe.Analyze(line, aw, rows, ax, 3840, 2160);
        Console.WriteLine($"4K 分析一次 {meter.Stop().CpuMs / 2000:F4} 毫秒 CPU（{aw}×{rows} 像素）");

        // 第一次看到選擇畫面時找標題高度的成本
        var (_, _, tw, th) = OcrTests.BandArea(3840, 2160, 3, tall: true);
        var tall = new byte[tw * th * 4]; rnd.NextBytes(tall);
        var centers = Enumerable.Range(0, 3).Select(i => tw / 2.0 + AugmentPanelLayout.CardCenterOffset(i, 3) * 2160).ToArray();
        for (int i = 0; i < 30; i++) TitleAligner.Align(tall, tw, th, centers, 2160);
        meter = new Meter();
        for (int i = 0; i < 100; i++) TitleAligner.Align(tall, tw, th, centers, 2160);
        Console.WriteLine($"4K 找標題高度一次 {meter.Stop().CpuMs / 100:F2} 毫秒 CPU（{tw}×{th} 像素，整場只做一次）");
    }

    /// <summary>
    /// 標題指紋能不能分辨「有沒有換掉」。不同標題要拿整份名單兩兩比：只比幾百組會以為有餘裕，其實有些標題很像。
    /// 同一個標題除了換亮度，也要試旁邊有火花、上下差一像素這些真的會發生的事。
    /// </summary>
    private static void Fingerprints(Context ctx)
    {
        var all = ctx.Augments; var rnd = new Random(3);
        var same = new List<int>(); var diff = new List<int>();
        foreach (var (w, h) in new[] { (3840, 2160), (1920, 1080) })
            for (int i = 0; i + 3 <= 120; i += 3)
            {
                var g = all.Skip(i).Take(3).ToArray();
                var names = g.Select(x => x.Name).ToArray(); var rare = g.Select(x => x.Rarity).ToArray();
                ulong[] Fp(OcrTests.Band b, double dim)
                {
                    var px = dim == 1 ? b.Bgra : b.Bgra.Select(v => (byte)(v * dim)).ToArray();
                    return TitleStacker.Fingerprints(px, b.W * 4, b.W, b.H, b.Centers, AugmentPanelLayout.TitleHalfWidth * h, AugmentPanelLayout.GlyphWidth * h);
                }
                TextStyle style = SyntheticScreen.Styles[^1];   // 有透明底、噪點的那種
                var a = Fp(OcrTests.MakeBand(w, h, names, rare, style, 900 + i), 1);
                var b = Fp(OcrTests.MakeBand(w, h, names, rare, style, 1900 + i, badge: true, hover: rnd.Next(3)), 0.7 + 0.3 * rnd.NextDouble());
                for (int k = 0; k < 3; k++) { same.Add(TitleStacker.Distance(a[k], b[k])); for (int q = k + 1; q < 3; q++) diff.Add(TitleStacker.Distance(a[k], a[q])); }
            }
        int t = TitleStacker.ChangedDistance;
        Console.WriteLine($"標題指紋（抽樣）：同標題換亮度差距最大 {same.Max()}（{same.Count(x => x > t)}/{same.Count} 會多讀一次）；不同標題差距最小 {diff.Min()}（{diff.Count(x => x <= t)}/{diff.Count} 會漏掉）");

        foreach (var (w, h) in new[] { (3840, 2160), (1920, 1080) })
        {
            var prints = new List<ulong>(); int spark = 0, moved = 0, checks = 0; var sw = Stopwatch.StartNew();
            for (int i = 0; i < all.Count; i += 3)
            {
                var g = Enumerable.Range(i, 3).Select(k => all[k % all.Count]).ToArray();
                OcrTests.Band b = OcrTests.MakeBand(w, h, g.Select(x => x.Name).ToArray(), g.Select(x => x.Rarity).ToArray(), SyntheticScreen.Styles[0], 40 + i);
                ulong[] Of(byte[] px) => TitleStacker.Fingerprints(px, b.W * 4, b.W, b.H, b.Centers, AugmentPanelLayout.TitleHalfWidth * h, AugmentPanelLayout.GlyphWidth * h);
                ulong[] clean = Of(b.Bgra), withSparks = Of(StressTests.Sparks(b.Bgra, b.W, b.H, b.Centers, h, 6, rnd)), down = Of(b.Bgra.Skip(b.W * 4).Concat(b.Bgra.Take(b.W * 4)).ToArray());
                for (int k = 0; k < 3; k++)
                {
                    if (i + k < all.Count) prints.Add(clean[k]);
                    checks++; if (TitleStacker.Distance(clean[k], withSparks[k]) > t) spark++; if (TitleStacker.Distance(clean[k], down[k]) > t) moved++;
                }
                Progress.Show($"{h}p 指紋", i / 3 + 1, (all.Count + 2) / 3, sw);
            }
            int pairs = 0, close = 0, least = 64;
            for (int i = 0; i < prints.Count; i++)
                for (int k = i + 1; k < prints.Count; k++) { int d = TitleStacker.Distance(prints[i], prints[k]); pairs++; least = Math.Min(least, d); if (d <= t) close++; }
            Console.WriteLine($"標題指紋（全部名稱）{h}p：不同標題 {pairs} 對，差距最小 {least}，會漏掉 {close} 對（{100.0 * close / pairs:F2}%）；同標題旁邊有火花 {spark}/{checks}、差一像素 {moved}/{checks} 會多讀一次");
        }
    }

    private static PanelProbe Probe(byte[] bgra, int w, int h, int shift)
    {
        var (x, y, pw, rows) = AugmentPanelProbe.ProbeArea(w, h);
        var line = new byte[pw * rows * 4];
        for (int r = 0; r < rows; r++)
            for (int i = 0; i < pw; i++)
            {
                int sx = Math.Clamp(x + i + shift, 0, w - 1);
                Buffer.BlockCopy(bgra, ((y + r) * w + sx) * 4, line, (r * pw + i) * 4, 4);
            }
        return AugmentPanelProbe.Analyze(line, pw, rows, x, w, h);
    }

    /// <summary>暗底加上隨機亮直條：最容易騙過探測線的畫面。</summary>
    private static byte[] Bars(int w, int h, Random rnd)
    {
        var px = new byte[w * h * 4];
        var row = new byte[w];
        Array.Fill(row, (byte)rnd.Next(5, 40));
        int n = rnd.Next(4, 26);
        for (int b = 0; b < n; b++)
        {
            int x = rnd.Next(w), t = rnd.Next(4, 30); byte v = (byte)rnd.Next(80, 255);
            for (int i = x; i < Math.Min(w, x + t); i++) row[i] = v;
        }
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int k = (y * w + x) * 4; px[k] = px[k + 1] = px[k + 2] = row[x]; }
        return px;
    }
}
