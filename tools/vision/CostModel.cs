// 用實際量到的每次成本，配上偵測節奏，估整場遊戲平均吃多少 CPU。
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Frostline.Vision;

public static class CostModel
{
    public static async Task Run(Context ctx)
    {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1), cores = Environment.ProcessorCount;
        var ocr = WindowsOcr.TryCreate()!;
        var reader = new AugmentPanelReader(ocr, new AugmentNameMatcher(ctx.Augments));
        var bands = Enumerable.Range(0, 12).Select(i => ctx.Augments.Skip(i * 7).Take(3).ToArray())
            .Select((g, i) => OcrTests.MakeBand(w, h, g.Select(x => x.Name).ToArray(), g.Select(x => x.Rarity).ToArray(), SyntheticScreen.Styles[0], 70 + i)).ToArray();
        GC.Collect(); GC.WaitForPendingFinalizers();
        long mem1 = PrivateMb();
        var first = new Meter();
        await reader.ReadAsync(bands[0].Bgra, bands[0].W, bands[0].H, bands[0].Centers, h);
        var (firstMs, firstCpu) = first.Stop();
        Console.WriteLine($"第一次辨識（含載入引擎）：{firstMs:F0} ms，CPU {firstCpu:F0} ms；辨識引擎多佔約 {PrivateMb() - mem1} MB 記憶體");

        var (px, py, pw, ph) = AugmentPanelProbe.ProbeArea(w, h);
        var (bx, by, bw, bh) = OcrTests.BandArea(w, h, 3);
        using var grab = new ScreenGrabber(); using var grabBand = new ScreenGrabber();

        foreach (bool eco in new[] { false, true })
        {
            if (eco) GoQuiet();
            double probe = await Mean(80, () => { AugmentPanelProbe.Analyze(grab.Grab(px, py, pw, ph), pw, ph, px, w, h); return Task.CompletedTask; });
            double watch = await Mean(60, () =>
            {
                var b = bands[0];
                grabBand.Grab(bx, by, bw, bh);
                TitleStacker.Fingerprints(b.Bgra, b.W * 4, b.W, b.H, b.Centers, AugmentPanelLayout.TitleHalfWidth * h, AugmentPanelLayout.GlyphWidth * h);
                return Task.CompletedTask;
            });
            int k = 0; var wall = new List<double>();
            double read = await Mean(60, async () => { var b = bands[k++ % bands.Length]; var t = Stopwatch.GetTimestamp(); await reader.ReadAsync(b.Bgra, b.W, b.H, b.Centers, h); wall.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds); });
            Console.WriteLine($"{(eco ? "低優先＋省電模式" : "一般優先")}：探測 {probe:F2} ms／看標題有沒有換 {watch:F2} ms／完整辨識 {read:F1} ms CPU（等待時間 {Stats.Summary(wall)} ms）");
            Simulate(probe, watch, read, cores);
            Console.WriteLine($"  對照：不先探測、每秒直接截橫帶＋辨識一次 → 單核 {100 * (watch + read) / 1000:F2}%，整顆 {100 * (watch + read) / 1000 / cores:F3}%");
        }
    }

    /// <summary>
    /// 一場 20 分鐘：陣亡 12 次、每次 25 秒；5 次選擇畫面、每次開 15 秒、每次重骰兩張，開著時每 3 秒整組重讀。
    /// 只算這個行程自己的 CPU；桌面合成器與系統核心為了截圖多做的事不在裡面。
    /// </summary>
    private static void Simulate(double probe, double watch, double read, int cores)
    {
        const double length = 1200, deadFor = 25, openFor = 15;
        double[] deaths = Enumerable.Range(0, 12).Select(i => 110.0 + i * 88).ToArray();
        double[] opens = { 12, 206, 470, 734, 998 };          // 開局一次，之後都在陣亡時跳出
        double t = 0, cpu = 0, lastRead = 0, openTime = 0; int probes = 0, reads = 0, picks = 0; bool wasOpen = false;
        while (t < length)
        {
            bool open = opens.Any(o => t >= o && t < o + openFor);
            if (wasOpen && !open) picks++;
            if (open && (!wasOpen || t - lastRead >= AugmentWatchPlan.RereadAll.TotalSeconds)) { reads++; cpu += read; lastRead = t; }
            if (wasOpen && !open) { reads += 2; cpu += read * 0.6 * 2; }   // 重骰兩次，每次只重讀一張
            wasOpen = open;
            var dead = deaths.Where(d => t >= d).DefaultIfEmpty(-1e9).Max();
            var state = new WatchState(true, t, Math.Min(18, 3 + (int)(t / 70)), t < dead + deadFor, t - (dead + deadFor) is var s && s >= 0 ? s : 1e9, picks, open);
            cpu += probe + (open ? watch : 0); probes++;
            double wait = AugmentWatchPlan.NextDelay(state)!.Value.TotalSeconds;
            if (open) openTime += wait;
            t += wait;
        }
        double one = 100 * cpu / (length * 1000);
        Console.WriteLine($"  模擬 20 分鐘：探測 {probes} 次、辨識 {reads} 次，共 {cpu:F0} ms CPU → 單核平均 {one:F3}%，整顆（{cores} 緒）平均 {one / cores:F4}%");
        // 最壞情況：標題旁邊一直有火花，指紋每次都不同，三張卡一直照最短間隔重讀
        double worst = cpu + (openTime / AugmentWatchPlan.RereadGap.TotalSeconds) * read;
        Console.WriteLine($"  最壞情況（火花不停，開著時每 {AugmentWatchPlan.RereadGap.TotalSeconds} 秒重讀三張）：共 {worst:F0} ms CPU → 單核平均 {100 * worst / (length * 1000):F3}%");
    }

    private static async Task<double> Mean(int n, Func<Task> work)
    {
        var cpu = new List<double>();
        for (int i = 0; i < n; i++) { var m = new Meter(); await work(); cpu.Add(m.Stop().CpuMs); await Task.Delay(40); }
        return cpu.Average();
    }

    private static long PrivateMb() { using var p = Process.GetCurrentProcess(); return p.PrivateMemorySize64 >> 20; }

    /// <summary>主程式偵測時建議的設定：低於一般優先權＋告訴系統可以用省電方式跑。</summary>
    private static void GoQuiet()
    {
        using var p = Process.GetCurrentProcess();
        p.PriorityClass = ProcessPriorityClass.BelowNormal;
        var s = new Throttle { Version = 1, Control = 1, State = 1 };
        if (!SetProcessInformation(p.Handle, 4, ref s, 12)) Console.WriteLine("省電模式設定失敗");
    }

    [StructLayout(LayoutKind.Sequential)] private struct Throttle { public uint Version, Control, State; }
    [DllImport("kernel32.dll")] private static extern bool SetProcessInformation(IntPtr h, int cls, ref Throttle s, int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
}
