// 直播模式。會真的開直播行程的測試：視窗在螢幕外、不搶焦點，也不帶任何聲音。
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Frostline.App;
using Frostline.App.Stream;
using Frostline.Live;

namespace Frostline.Tests;

public static class StreamTests
{
    static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "Frostline.exe");

    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int how);
    [DllImport("user32.dll")] static extern nint GetWindow(nint window, uint which);

    static nint LiveWindow(int process)
    {
        for (nint window = 0; (window = Native.FindWindowExW(0, window, "FrostlineLive", LiveStream.WindowTitle)) != 0;)
        {
            Native.GetWindowThreadProcessId(window, out var owner);
            if (owner == process && Native.IsWindowVisible(window)) return window;
        }
        return 0;
    }

    static void Until(Func<bool> ok, string why, int milliseconds = 8000)
    {
        for (var clock = Stopwatch.StartNew(); !ok(); Thread.Sleep(20)) Check.True(clock.ElapsedMilliseconds < milliseconds, why);
    }

    [Test("縮圖權重：每一點加起來是 1、左右對稱、大小一樣時原封不動")]
    public static void Weights()
    {
        foreach (var (from, to) in new[] { (3840, 1280), (2560, 1280), (1440, 720), (1080, 720), (1366, 1280), (800, 960) })
        {
            var (table, taps) = ScreenScaler.Weights(from, to);
            for (var p = 0; p < to; p++)
            {
                var mirror = to - 1 - p;
                double sum = 0, center = 0, mirrored = 0;
                for (var t = 1; t <= taps; t++)
                {
                    sum += table[t * to + p];
                    center += table[t * to + p] * (table[p] + t - 1);
                    mirrored += table[t * to + mirror] * (table[mirror] + t - 1);
                }
                Check.Near(1, sum, 1e-5, $"{from}→{to} 第 {p} 點的總和");
                Check.Near(from - 1, center + mirrored, 1e-2, $"{from}→{to} 第 {p} 點和對面那點");
            }
        }
        var (same, one) = ScreenScaler.Weights(720, 720);
        Check.Equal(1, one, "大小一樣時只看一點");
        for (var p = 0; p < 720; p++) Check.True(same[p] == p && same[720 + p] == 1, $"第 {p} 點");
    }

    [Test("等比例放進 1280×720：16:9 填滿，其他比例留黑邊")]
    public static void Fit()
    {
        Check.Equal((1280, 720), ScreenScaler.Fit(3840, 2160, 1280, 720));
        Check.Equal((1280, 720), ScreenScaler.Fit(1366, 768, 1280, 720));
        Check.Equal((1280, 536), ScreenScaler.Fit(3440, 1440, 1280, 720));
        Check.Equal((1152, 720), ScreenScaler.Fit(1920, 1200, 1280, 720));
        Check.Equal((960, 720), ScreenScaler.Fit(1024, 768, 1280, 720));
    }

    [Test("找最上層的行程：同名的往上找，不同名就停，繞圈也會停")]
    public static void Root()
    {
        var all = new Dictionary<int, (int Parent, string Name)>
        {
            [1] = (0, "explorer"), [10] = (1, "chrome"), [11] = (10, "Chrome"), [12] = (11, "chrome"), [13] = (99, "chrome"),
            [20] = (21, "loop"), [21] = (20, "loop"),
        };
        Check.Equal(10, Processes.Root(12, all));
        Check.Equal(13, Processes.Root(13, all), "上一層已經不在");
        Check.True(Processes.Root(20, all) is 20 or 21);
        Check.True(Processes.Tree(10, all).SetEquals([10, 11, 12]), "底下的全部");
    }

    [Test("行程還在不在、有沒有在跑")]
    public static void Alive()
    {
        using var me = Process.GetCurrentProcess();
        Check.True(LiveStream.IsAlive(me.Id) && LiveStream.IsRunning(me.ProcessName.ToUpperInvariant()));
        using var gone = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { CreateNoWindow = true })!;
        gone.WaitForExit();
        Check.True(!LiveStream.IsAlive(gone.Id) && !LiveStream.IsAlive(0) && !LiveStream.IsRunning("沒有這個程式"));
    }

    [Test("直播視窗：大小、最底層、不搶焦點、縮小會自己還原；停止後正常通知")]
    public static void Window()
    {
        var scaled = SetThreadDpiAwarenessContext(-4); // 測試程式預設拿到的是縮放過的大小，這裡要量實際像素
        try { WindowInPixels(); }
        finally { SetThreadDpiAwarenessContext(scaled); }
    }

    static void WindowInPixels()
    {
        var closed = new List<string?>();
        var front = Native.GetForegroundWindow();
        using var live = new LiveStream { Program = Exe, Sounds = [new("沒有這個程式")] };
        live.Closed += e => { lock (closed) closed.Add(e); };
        live.Start();
        live.Start(); // 連按兩次不會開兩個
        var id = live.ProcessId;
        Until(() => LiveWindow(id) != 0, "直播視窗沒有出現");
        var window = LiveWindow(id);

        Native.GetWindowRect(window, out var rect);
        Check.Equal((1280, 720), (rect.Width, rect.Height), "視窗大小");
        Check.True(Native.WorkArea(new(rect.Left + 8, rect.Top + 8, rect.Width - 8, rect.Height - 8)) is null, "除了角落 8 像素，不可以出現在任何螢幕上");
        for (var below = GetWindow(window, 2); below != 0; below = GetWindow(below, 2))
            Check.True(!Native.IsWindowVisible(below) || Native.ClassName(below) is "Progman" or "WorkerW", $"底下還有 {Native.ClassName(below)}");
        Check.True(LiveStream.OpenWindows().Any(w => w.Process == id && w.Title == LiveStream.WindowTitle), "要像一般程式一樣列得出來，Discord 才選得到");

        ShowWindow(window, 6); // 縮到工作列
        Until(() => !Native.IsIconic(window), "縮小後沒有自己還原");
        live.Sounds = [new("另一個沒有的程式", 0, true)];
        Check.True(live.Running && LiveStream.IsAlive(id), "換聲音後還在直播");
        Check.True(Native.GetForegroundWindow() != window, $"搶了焦點（原本是 {front}）");

        live.Stop();
        Check.True(!live.Running && !LiveStream.IsAlive(id), "停止後行程要真的結束");
        Until(() => { lock (closed) return closed.Count > 0; }, "沒有通知停止");
        lock (closed) Check.True(closed is [null], "正常停止只通知一次，而且沒有錯誤說明");
    }

    [Test("直播行程當掉會收到說明，之後可以再開；開不起來也會通知")]
    public static void Crash()
    {
        string? error = null;
        using var live = new LiveStream { Program = Exe };
        live.Closed += e => Volatile.Write(ref error, e ?? "正常");
        live.Start();
        using (var child = Process.GetProcessById(live.ProcessId)) child.Kill();
        Until(() => Volatile.Read(ref error) is not null, "沒有通知");
        Check.True(error!.Contains("再開一次") && !live.Running, error);
        live.Start();
        Check.True(live.Running, "當掉後再開");
        live.Stop();

        string? missing = null;
        using var none = new LiveStream { Program = Path.Combine(AppContext.BaseDirectory, "沒有這個檔.exe") };
        none.Closed += e => Volatile.Write(ref missing, e);
        none.Start();
        Until(() => Volatile.Read(ref missing) is not null, "開不起來時沒有通知");
        Check.True(!none.Running);
    }

    [Test("直播行程回報的錯誤，主程式讀得回來")]
    public static void Report()
    {
        var report = new LiveReport("找不到主螢幕", "代碼 1");
        Check.Equal(report, JsonSerializer.Deserialize<LiveReport>(Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(report))));
    }

    [Test("主程式突然不見，直播行程自己結束")]
    public static void Orphan()
    {
        using var child = Process.Start(new ProcessStartInfo(Exe, "--live") { RedirectStandardInput = true, RedirectStandardOutput = true })!;
        Until(() => LiveWindow(child.Id) != 0, "直播視窗沒有出現");
        child.StandardInput.Close(); // 主程式不管怎麼結束，系統都會關掉這一頭
        var ended = child.WaitForExit(6000);
        if (!ended) child.Kill();
        Check.True(ended, "主程式不見了還留著");
    }
}
