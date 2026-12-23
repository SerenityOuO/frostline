using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.Json;

namespace Frostline.Vision;

public static class OcrTests
{
    public static readonly (int W, int H)[] Sizes = { (3840, 2160), (2560, 1440), (1920, 1080) };

    /// <summary>一個合成畫面裡的標題橫帶，加上正確答案。</summary>
    public sealed record Band(byte[] Bgra, int X, int Y, int W, int H, int GameW, int GameH, string[] Titles, AugmentRarity[] Rarity, double[] Centers);

    public static Band MakeBand(int w, int h, string[] titles, AugmentRarity[] rarity, TextStyle style, int seed, bool badge = false, int hover = -1)
    {
        var p = SyntheticScreen.Render(w, h, titles, rarity, style, seed, badge, hover);
        var (x, y, bw, bh) = BandArea(w, h, titles.Length, AutoAlign);
        var px = new byte[bw * bh * 4];
        for (int r = 0; r < bh; r++) Buffer.BlockCopy(p.Bgra, ((y + r) * w + x) * 4, px, r * bw * 4, bw * 4);
        var centers = Enumerable.Range(0, titles.Length).Select(i => w / 2.0 + AugmentPanelLayout.CardCenterOffset(i, titles.Length) * h - x).ToArray();
        if (AutoAlign)
        {
            AlignedBand band = TitleAligner.Align(px, bw, bh, centers, h);
            lock (ShiftErrors) ShiftErrors.Add(band.Found ? Math.Abs(band.Shift - BandShift) : 9);
            (px, bh) = (band.Bgra, band.Height);
        }
        return new Band(px, x, y, bw, bh, w, h, titles, rarity, centers);
    }

    /// <summary>故意讓截圖位置上下移（單位 H），模擬改版後版面微調。</summary>
    public static double BandShift;
    /// <summary>真：和主程式第一次看到選擇畫面時一樣，截高橫帶再自動找標題高度。</summary>
    public static bool AutoAlign = true;

    public static (int X, int Y, int W, int H) BandArea(int w, int h, int cards, bool tall = false)
    {
        double half = (AugmentPanelLayout.CardCenterOffset(cards - 1, cards) + AugmentPanelLayout.TitleHalfWidth) * h;
        int x0 = Math.Max(0, (int)(w / 2.0 - half)), x1 = Math.Min(w, (int)(w / 2.0 + half) + 1);
        int y0 = (int)Math.Round(((tall ? TitleAligner.TallTop : AugmentPanelLayout.TitleBandTop) - BandShift) * h);
        int y1 = (int)Math.Round(((tall ? TitleAligner.TallBottom : AugmentPanelLayout.TitleBandBottom) - BandShift) * h);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    public static readonly List<double> ShiftErrors = new();

    public static StackedTitles Stack(Band b, double glyph, double run = TitleStacker.MinRunGlyphs) =>
        TitleStacker.Build(b.Bgra, b.W * 4, b.W, b.H, b.Centers, AugmentPanelLayout.TitleHalfWidth * b.GameH, AugmentPanelLayout.GlyphWidth * b.GameH, glyph, run);

    /// <summary>把整份名單分成三張一組；最後湊不滿的從頭補。每種畫面用不同的排列，避免同一組字一直相鄰。</summary>
    private static List<(string[], AugmentRarity[])> Panels(List<AugmentEntry> all, int seed, int per)
    {
        var order = all.OrderBy(a => a.Id).ToList();
        var rnd = new Random(seed);
        order = order.OrderBy(_ => rnd.Next()).ToList();
        var list = new List<(string[], AugmentRarity[])>();
        for (int i = 0; i < order.Count; i += per)
        {
            var g = Enumerable.Range(i, per).Select(k => order[k % order.Count]).ToArray();
            list.Add((g.Select(a => a.Name).ToArray(), g.Select(a => a.Rarity).ToArray()));
        }
        return list;
    }

    private static List<Band> RenderAll(Context ctx, int w, int h, TextStyle style, int seed, int per, string label)
    {
        var panels = Panels(ctx.Augments, seed, per);
        var bands = new Band[panels.Count];
        var sw = Stopwatch.StartNew(); int done = 0;
        Parallel.For(0, panels.Count, new ParallelOptions { MaxDegreeOfParallelism = 5 }, i =>
        {
            bands[i] = MakeBand(w, h, panels[i].Item1, panels[i].Item2, style, seed * 1000 + i, badge: i % 5 == 0, hover: i % 7 == 0 ? 1 : -1);
            Progress.Show("繪圖 " + label, Interlocked.Increment(ref done), panels.Count, sw);
        });
        return bands.ToList();
    }

    private sealed class Tally
    {
        public int Total, OcrExact, Right, Wrong, Uncertain, None;
        public void Add(AugmentMatch m, string truth)
        {
            Total++;
            if (m.Normalized == AugmentNameMatcher.Normalize(truth)) OcrExact++;
            if (m.Verdict == MatchVerdict.Accepted) { if (m.Augment!.Name == truth) Right++; else Wrong++; }
            else if (m.Verdict == MatchVerdict.Uncertain) Uncertain++;
            else None++;
        }
        public override string ToString() =>
            $"標題 {Total}｜OCR 全對 {P(OcrExact)}｜配對正確 {P(Right)}｜認錯 {Wrong}｜要重讀 {Uncertain}｜沒認出 {None}";
        private string P(int v) => $"{100.0 * v / Math.Max(1, Total):F1}%";
    }

    public static async Task Synth(Context ctx)
    {
        var ocr = WindowsOcr.TryCreate() ?? throw new InvalidOperationException("沒有 zh-Hant-TW 的 Windows OCR");
        var matcher = new AugmentNameMatcher(ctx.Augments);
        var reader = new AugmentPanelReader(ocr, matcher);
        int passes = int.Parse(ctx.Arg("passes", "4")), seed = int.Parse(ctx.Arg("seed", "11"));
        bool loo = ctx.Arg("loo", "0") == "1";
        var idOf = ctx.Augments.ToDictionary(a => a.Name, a => a.Id);
        var unknown = new List<string>();
        int per = int.Parse(ctx.Arg("cards", "3"));
        string only = ctx.Arg("styles", "");
        var misses = new List<object>();
        var confusion = new Dictionary<(char, char), int>();
        var table = new StringBuilder();
        foreach (var style in SyntheticScreen.Styles.Where(s => only == "" || only.Split(',').Contains(s.Key)))
            foreach (var (w, h) in Sizes)
            {
                var bands = RenderAll(ctx, w, h, style, seed + h, per, $"{style.Key} {h}p");
                var tally = new Tally();
                var wall = new List<double>(); var cpu = new List<double>();
                int retry = 0, unknownWrong = 0;
                foreach (var b in bands)
                {
                    var meter = new Meter();
                    PanelReading reading = await reader.ReadAsync(b.Bgra, b.W, b.H, b.Centers, b.GameH, b.Rarity, maxPasses: passes);
                    var (ms, c) = meter.Stop();
                    wall.Add(ms); cpu.Add(c);
                    if (reading.OcrCalls > 1) retry++;
                    for (int i = 0; i < reading.Cards.Length; i++)
                    {
                        AugmentMatch r = reading.Cards[i];
                        tally.Add(r, b.Titles[i]);
                        string truth = AugmentNameMatcher.Normalize(b.Titles[i]), got = r.Normalized;
                        if (got != truth || r.Verdict != MatchVerdict.Accepted || r.Augment!.Name != b.Titles[i])
                        {
                            misses.Add(new { style = style.Key, h, truth = b.Titles[i], read = r.RawText, verdict = r.Verdict.ToString(), matched = r.Augment?.Name, r.Score, r.Margin });
                            if (got.Length == truth.Length) for (int k = 0; k < got.Length; k++) if (got[k] != truth[k]) { var key = (truth[k], got[k]); confusion[key] = confusion.GetValueOrDefault(key) + 1; }
                        }
                    }
                    if (loo)
                    {
                        // 把正確答案從名單拿掉再讀一次：模擬「遊戲出了新海克斯，名單還沒更新」
                        var ex = b.Titles.Select(t => (IReadOnlySet<int>?)new HashSet<int> { idOf[t] }).ToArray();
                        var r2 = await reader.ReadAsync(b.Bgra, b.W, b.H, b.Centers, b.GameH, b.Rarity, excluded: ex, maxPasses: passes);
                        for (int i = 0; i < r2.Cards.Length; i++) if (r2.Cards[i].Verdict == MatchVerdict.Accepted) { unknownWrong++; unknown.Add($"{b.Titles[i]}→{r2.Cards[i].Augment!.Name}"); }
                    }
                }
                string line = $"{style.Key}\t{h}p\t{tally}\t需要重讀的畫面 {100.0 * retry / bands.Count:F0}%\t每次耗時 {Stats.Summary(wall)} ms\tCPU {Stats.Summary(cpu)} ms" + (loo ? $"\t名單外誤認 {unknownWrong}/{tally.Total}" : "");
                Console.WriteLine(line); table.AppendLine(line);
            }
        if (AutoAlign && ShiftErrors.Count > 0)
            Console.WriteLine($"自動找標題高度：{ShiftErrors.Count} 個畫面，誤差 中位 {Stats.Median(ShiftErrors):F4}H／最大 {ShiftErrors.Max():F4}H，超過 0.0025H 的 {ShiftErrors.Count(e => e > 0.0025)} 個（9＝沒找到）");
        if (loo) Console.WriteLine("名單外誤認：" + string.Join("、", unknown.GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => $"{g.Key}×{g.Count()}")));
        var opt = new JsonSerializerOptions { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        File.WriteAllLines(Path.Combine(ctx.OutDir, "synth-misses.jsonl"), misses.Select(m => JsonSerializer.Serialize(m, opt)));
        File.WriteAllText(Path.Combine(ctx.OutDir, "synth-summary.txt"), table.ToString());
        File.WriteAllLines(Path.Combine(ctx.OutDir, "synth-confusion.txt"), confusion.OrderByDescending(k => k.Value).Select(k => $"{k.Key.Item1}→{k.Key.Item2}\t{k.Value}"));
        Console.WriteLine($"細節寫到 {ctx.OutDir}");
    }

    /// <summary>同一批畫面，用不同方式送進 OCR。</summary>
    public static async Task Modes(Context ctx)
    {
        var ocr = WindowsOcr.TryCreate()!;
        var matcher = new AugmentNameMatcher(ctx.Augments);
        var style = SyntheticScreen.Styles.First(s => s.Key == ctx.Arg("styles", "細白"));
        foreach (var (w, h) in Sizes)
        {
            var bands = RenderAll(ctx, w, h, style, 7, 3, $"{h}p");
            async Task Measure(string name, Func<Band, Task<string[][]>> read)
            {
                var tally = new Tally(); var wall = new List<double>(); var cpu = new List<double>();
                foreach (var b in bands.Take(3)) await read(b);   // 暖機
                foreach (var b in bands)
                {
                    var meter = new Meter();
                    string[][] t = await read(b);
                    var (ms, c) = meter.Stop(); wall.Add(ms); cpu.Add(c);
                    var r = matcher.MatchPanel(t.Select((x, i) => new CardReading(x, b.Rarity[i])).ToArray());
                    for (int i = 0; i < r.Length; i++) tally.Add(r[i], b.Titles[i]);
                }
                Console.WriteLine($"{h}p\t{name}\t{tally}\t耗時 {Stats.Median(wall):F1} ms\tCPU {Stats.Median(cpu):F1} ms");
            }
            await Measure("整條橫帶（原色）", async b =>
            {
                var words = await ocr.ReadBgraAsync(b.Bgra, b.W, b.H);
                var parts = b.Centers.Select(_ => new List<OcrWordBox>()).ToArray();
                foreach (var x in words)
                {
                    int i = Array.IndexOf(b.Centers, b.Centers.MinBy(c => Math.Abs(c - x.CenterX)));
                    if (Math.Abs(b.Centers[i] - x.CenterX) < AugmentPanelLayout.TitleHalfWidth * b.GameH) parts[i].Add(x);
                }
                return parts.Select(p => new[] { string.Concat(p.OrderBy(x => x.X).Select(x => x.Text)) }).ToArray();
            });
            await Measure("逐張各讀一次", async b =>
            {
                var t = new string[b.Centers.Length][];
                for (int i = 0; i < t.Length; i++)
                    t[i] = (await ocr.ReadTitlesAsync(TitleStacker.Build(b.Bgra, b.W * 4, b.W, b.H, new[] { b.Centers[i] }, AugmentPanelLayout.TitleHalfWidth * b.GameH, AugmentPanelLayout.GlyphWidth * b.GameH)))[0];
                return t;
            });
            await Measure("疊圖 不重複貼", b => ocr.ReadTitlesAsync(Stack(b, TitleStacker.DefaultGlyph, 0)));
            foreach (double glyph in new[] { 24.0, 32, 40, 48, 56, 64 })
                await Measure($"疊圖 重複貼 字高 {glyph}", b => ocr.ReadTitlesAsync(Stack(b, glyph)));
        }
    }

    /// <summary>
    /// 真實字體測試。規格檔每行：圖檔 上緣 高度 字高 中心1,中心2,中心3 答案1|答案2|答案3
    /// 圖檔是瀏覽公開討論串時的畫面擷取（只看不下載原圖），不放進專案。
    /// </summary>
    public static async Task Strips(Context ctx)
    {
        var ocr = WindowsOcr.TryCreate()!;
        var matcher = new AugmentNameMatcher(ctx.Augments);
        string spec = ctx.Arg("spec", "");
        // 0＝實際採用的完整流程（字高 32 先讀，沒把握再換 48、24、64）
        double[] glyphs = ctx.Arg("glyph", "0,24,32,40,48,56,64").Split(',').Select(double.Parse).ToArray();
        var reader = new AugmentPanelReader(ocr, matcher);
        foreach (double glyph in glyphs)
        {
            var tally = new Tally(); var notes = new List<string>();
            foreach (string line in File.ReadAllLines(spec).Where(l => l.Trim() != "" && l[0] != '#'))
            {
                var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                using var bmp = new Bitmap(Path.Combine(Path.GetDirectoryName(spec)!, f[0]));
                int top = int.Parse(f[1]), height = int.Parse(f[2]); double size = double.Parse(f[3]);
                var centers = f[4].Split(',').Select(double.Parse).ToArray();
                var truth = f[5].Split('|');
                var px = new byte[bmp.Width * height * 4];
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < bmp.Width; x++) { var c = bmp.GetPixel(x, top + y); int k = (y * bmp.Width + x) * 4; px[k] = c.B; px[k + 1] = c.G; px[k + 2] = c.R; }
                double gameH = size / AugmentPanelLayout.GlyphWidth;
                if (glyph == 0)
                {
                    PanelReading full = await reader.ReadAsync(px, bmp.Width, height, centers, gameH);
                    for (int i = 0; i < full.Cards.Length; i++)
                    {
                        AugmentMatch c = full.Cards[i];
                        if (truth[i] == "-") { notes.Add($"名單外：讀到「{c.RawText}」→ {c.Verdict} {c.Augment?.Name}"); continue; }
                        tally.Add(c, truth[i]);
                        if (c.Normalized != AugmentNameMatcher.Normalize(truth[i])) notes.Add($"{truth[i]}→讀成「{c.RawText}」→{c.Verdict} {c.Augment?.Name} {c.Score:F2}（這個畫面讀了 {full.OcrCalls} 次）");
                    }
                    continue;
                }
                var s = TitleStacker.Build(px, bmp.Width * 4, bmp.Width, height, centers, AugmentPanelLayout.TitleHalfWidth * gameH, size, glyph, double.Parse(ctx.Arg("run", "7")));
                if (ctx.Arg("dump", "") != "") SaveGray(s, Path.Combine(ctx.OutDir, $"stack-{f[1]}.png"));
                string[][] texts = await ocr.ReadTitlesAsync(s);
                var r = matcher.MatchPanel(texts.Select(t => new CardReading(t)).ToArray());
                for (int i = 0; i < r.Length; i++)
                {
                    if (truth[i] == "-") { notes.Add($"名單外：讀到「{string.Join("｜", texts[i])}」→ {r[i].Verdict} {r[i].Augment?.Name}"); continue; }
                    tally.Add(r[i], truth[i]);
                    if (r[i].Normalized != AugmentNameMatcher.Normalize(truth[i])) notes.Add($"{truth[i]}→讀成「{string.Join("｜", texts[i])}」→{r[i].Verdict} {r[i].Augment?.Name} {r[i].Score:F2}");
                }
            }
            Console.WriteLine((glyph == 0 ? "完整流程" : $"只用字高 {glyph}") + $"：{tally}");
            foreach (string n in notes) Console.WriteLine("    " + n);
        }
    }

    private static void SaveGray(StackedTitles s, string path)
    {
        using var bmp = new Bitmap(s.Width, s.Height);
        for (int y = 0; y < s.Height; y++) for (int x = 0; x < s.Width; x++) { int v = s.Gray[y * s.Width + x]; bmp.SetPixel(x, y, Color.FromArgb(v, v, v)); }
        bmp.Save(path);
    }

    public static void Preview(Context ctx)
    {
        void One(string file, int w, int h, string[] titles, AugmentRarity[] rarity, TextStyle style, bool badge, int hover)
        {
            var p = SyntheticScreen.Render(w, h, titles, rarity, style, 5, badge, hover);
            using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            System.Runtime.InteropServices.Marshal.Copy(p.Bgra, 0, data.Scan0, p.Bgra.Length);
            bmp.UnlockBits(data);
            using (var g = Graphics.FromImage(bmp))
            using (var fill = new SolidBrush(Color.FromArgb(225, 18, 28, 40)))
            using (var pen = new Pen(Color.FromArgb(120, 200, 255), h / 720f))
                for (int i = 0; i < titles.Length; i++)
                {
                    RectD r = AugmentPanelLayout.Label(w / 2.0 + AugmentPanelLayout.CardCenterOffset(i, titles.Length) * h, h);
                    var box = new RectangleF((float)r.Left, (float)r.Top, (float)r.Width, (float)r.Height);
                    g.FillRectangle(fill, box); g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
                    using var f = new Font("Microsoft JhengHei", 0.02f * h, GraphicsUnit.Pixel);
                    g.DrawString($"浮窗標籤 {i + 1}", f, Brushes.White, box.X + 0.01f * h, box.Y + 0.01f * h);
                }
            bmp.Save(Path.Combine(ctx.OutDir, file), System.Drawing.Imaging.ImageFormat.Png);
        }
        One("preview-3.png", 1920, 1080, new[] { "質變：稜鏡", "巨像之勇氣", "能力值堆堆堆起來！" }, new[] { AugmentRarity.Gold, AugmentRarity.Prismatic, AugmentRarity.Silver }, SyntheticScreen.Styles[0], true, 1);
        One("preview-4.png", 1920, 1080, new[] { "坦克引擎", "彈珠台", "黎明使者之決意", "升級狂怒九頭蛇" }, Enumerable.Repeat(AugmentRarity.Gold, 4).ToArray(), SyntheticScreen.Styles[^1], false, -1);

        // 標籤不可以蓋到卡片與按鈕，也不可以互相重疊或超出畫面
        int bad = 0;
        foreach (var (w, h) in new[] { (3840, 2160), (2560, 1440), (1920, 1080), (1920, 1200), (3440, 1440), (1600, 900), (1280, 720), (1280, 1024) })
            foreach (int n in new[] { 3, 4 })
                for (int i = 0; i < n; i++)
                {
                    RectD r = AugmentPanelLayout.Label(w / 2.0 + AugmentPanelLayout.CardCenterOffset(i, n) * h, h), card = AugmentPanelLayout.Card(i, n, w, h);
                    bool next = i + 1 < n && r.Right >= AugmentPanelLayout.Label(w / 2.0 + AugmentPanelLayout.CardCenterOffset(i + 1, n) * h, h).Left;
                    if (r.Bottom > card.Top || r.Top < 0 || r.Left < 0 || r.Right > w || next) { bad++; Console.WriteLine($"  {w}x{h} {n} 張卡第 {i + 1} 張放不下"); }
                }
        Console.WriteLine($"浮窗位置檢查：{(bad == 0 ? "全部沒有蓋到卡片、沒有互相重疊、沒有超出畫面" : $"{bad} 處有問題")}");
        Console.WriteLine($"寫到 {ctx.OutDir}");
    }
}
