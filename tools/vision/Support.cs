// 測試工具共用的小東西：讀海克斯清單、量時間與 CPU、統計認錯的字。
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Frostline.Vision;

public static class AugmentData
{
    public static List<AugmentEntry> Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var list = new List<AugmentEntry>();
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            string rarity = p.Value.TryGetProperty("rarity", out var r) ? r.GetString() ?? "" : "";
            list.Add(new AugmentEntry(int.Parse(p.Name), p.Value.GetProperty("name").GetString() ?? "", rarity switch
            {
                "silver" => AugmentRarity.Silver, "gold" => AugmentRarity.Gold, "prismatic" => AugmentRarity.Prismatic, _ => AugmentRarity.Unknown,
            }));
        }
        return list;
    }

    /// <summary>把任何 ARAMKit 資源檔裡所有的 name 欄位抓出來（英雄、道具、技能），拿來當「不是海克斯」的文字。</summary>
    public static IEnumerable<string> AllNames(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var found = new HashSet<string>();
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String && (p.Name is "name" or "title" or "label"))
                        found.Add(p.Value.GetString()!);
                    else Walk(p.Value);
                }
            else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Walk(x);
        }
        Walk(doc.RootElement);
        return found;
    }
}

/// <summary>量一段工作的經過時間與整個行程用掉的 CPU 時間（用週期數，比工作管理員的 15.6 毫秒刻度準）。</summary>
public sealed class Meter
{
    private static readonly double CyclesPerMs = Calibrate();
    private readonly long _t0 = Stopwatch.GetTimestamp();
    private readonly ulong _c0 = Cycles();

    public (double WallMs, double CpuMs) Stop() =>
        (Stopwatch.GetElapsedTime(_t0).TotalMilliseconds, (Cycles() - _c0) / CyclesPerMs);

    private static ulong Cycles() { QueryProcessCycleTime(Process.GetCurrentProcess().Handle, out ulong c); return c; }

    private static double Calibrate()
    {
        // 單一執行緒空轉，換算每毫秒幾個週期；中途被別的程式插隊會偏低，所以量十次取最大
        double best = 0;
        for (int i = 0; i < 10; i++)
        {
            long t = Stopwatch.GetTimestamp();
            QueryThreadCycleTime(GetCurrentThread(), out ulong a);
            while (Stopwatch.GetElapsedTime(t).TotalMilliseconds < 15) Thread.SpinWait(50);
            QueryThreadCycleTime(GetCurrentThread(), out ulong b);
            best = Math.Max(best, (b - a) / Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        }
        return best;
    }

    [DllImport("kernel32.dll")] private static extern bool QueryProcessCycleTime(IntPtr h, out ulong c);
    [DllImport("kernel32.dll")] private static extern bool QueryThreadCycleTime(IntPtr h, out ulong c);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
}

public static class Stats
{
    public static string Summary(List<double> v)
    {
        if (v.Count == 0) return "-";
        var s = v.OrderBy(x => x).ToArray();
        return $"中位 {s[s.Length / 2]:F1}／平均 {s.Average():F1}／95% {s[(int)(s.Length * 0.95)]:F1}／最大 {s[^1]:F1}";
    }

    public static double Median(IEnumerable<double> v) { var s = v.OrderBy(x => x).ToArray(); return s.Length == 0 ? 0 : s[s.Length / 2]; }
}

public static class Progress
{
    /// <summary>長時間步驟的進度列。</summary>
    public static void Show(string name, int done, int total, Stopwatch sw)
    {
        if (done != total && done % Math.Max(1, total / 20) != 0) return;
        double left = done == 0 ? 0 : sw.Elapsed.TotalSeconds / done * (total - done);
        Console.Error.WriteLine($"  {name} {done}/{total}（{100.0 * done / total:F0}%），剩約 {left:F0} 秒");
    }
}
