using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

[assembly: InternalsVisibleTo("Frostline.Tests")]

namespace Frostline.App;

public static class Program
{
    static AppHost? host;
    static bool told;
    static volatile bool unproven; // 剛換好的新版，還沒跟換檔程式說開好了

    [STAThread]
    public static int Main(string[] args) => args switch { ["--live"] => Stream.LiveHost.Run(), ["--check"] => Check(), ["--clips", ..] => ClipHost.Run(args), _ => Open(args) };

    // 和 Main 分開，直播和剪片的行程才不會載入用不到的 WPF
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Open(string[] args)
    {
        // 自己畫的東西很少，用 CPU 畫就好，不跟遊戲搶顯示卡。透明浮窗用顯示卡畫的話，畫完還要再搬回來
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        if (DevCommands.TryRun(args) is { } code) return code;

        unproven = args.Contains("--updated");
        // 正在換成新版：檔案正在搬，不能從這裡跑起來。跟換檔程式說一聲，換好就會把視窗打開
        var swapping = !unproven && Handover.InProgress(AppContext.BaseDirectory);
        if (swapping && !args.Contains("--minimized")) Handover.AskToShow(AppContext.BaseDirectory);
        if (swapping && !Handover.Exists(Running)) return 0;
        using var single = new Mutex(true, Running, out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, Showing);
        if (!first || swapping)
        {
            if (!args.Contains("--minimized")) { Native.AllowSetForegroundWindow(-1); show.Set(); }
            return 0;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { e.Handled = true; Report(e.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report((Exception)e.ExceptionObject, fatal: true);
        TaskScheduler.UnobservedTaskException += (_, e) => { e.SetObserved(); Log.Warn($"背景工作出錯：{e.Exception.GetBaseException().GetType().Name}"); };
        app.Startup += (_, _) =>
        {
            Log.Info($"霜線 {ApiBridge.Version} 啟動");
            try { host = new(app, args); }
            catch (Exception e) { Report(e, fatal: true); app.Shutdown(1); return; } // 不要留下一個什麼都沒有的行程
            var quiet = args.Contains("--minimized");
            if (!quiet) host.Reveal(activate: !args.Any(a => a is "--under" or "--quietly"));
            host.StartLive();
            if (quiet) _ = Task.Delay(10_000).ContinueWith(_ => Power.Trim()); // 啟動時用過的記憶體，常駐時用不到
        };
        var waiting = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(() => host?.Reveal()), null, Timeout.Infinite, false);
        var result = app.Run();
        waiting.Unregister(null);
        single.ReleaseMutex();
        return result;
    }

    // 測試時換個名字，才不會碰到使用者正在用的那一個
    static readonly string Side = Environment.GetEnvironmentVariable("FROSTLINE_SIDE") is { Length: > 0 } side ? "." + side : "";
    static readonly string Running = @"Local\Frostline.Running" + Side, Showing = @"Local\Frostline.Show" + Side;

    /// <summary>換好的新版已經開起來了，之後出錯照平常的方式說。</summary>
    internal static void Settled() => unproven = false;

    /// <summary>更新後不打開畫面時用的：需要的東西都載得起來就回 0。不碰設定、不開視窗。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Check()
    {
        try
        {
            _ = new Application();
            _ = Palette.Body;
            _ = typeof(Microsoft.Web.WebView2.Wpf.WebView2).Assembly;
            return Json.Options is not null && System.IO.File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "web", "index.html")) ? 0 : 1;
        }
        catch (Exception) { return 1; }
    }

    static void Report(Exception e, bool fatal = false)
    {
        // 例外的文字可能夾著網址裡的玩家編號，所以只記種類和發生的位置
        Log.Warn($"{(fatal ? "程式意外停止" : "處理畫面時出錯")}：{e.GetType().Name}{Environment.NewLine}{e.StackTrace}");
        if (fatal && unproven) Environment.Exit(1); // 換檔程式在等，馬上讓它換回舊版
        if (told && !fatal || host is { InGame: true }) return; // 同樣的話說一次就好；對局中絕不跳視窗搶焦點
        told = true;
        var what = fatal ? "霜線遇到沒辦法處理的問題，要關掉了。\n重新打開通常就會好。" : "霜線剛剛遇到一個問題，不過還可以繼續用。\n如果畫面怪怪的，請在右下角的圖示按右鍵、選「結束」，再重新打開。";
        MessageBox.Show($"{what}\n\n詳細原因寫在：\n{Paths.Logs}\\frostline.log", "霜線", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
