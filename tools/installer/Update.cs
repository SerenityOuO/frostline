// 霜線更新自己時用的那一半。由執行中的霜線（app/Frostline.App/AppHost.Updates.cs）叫起來：
//   等它關好 → 把包在自己裡面的新版解開 → 換檔（data 不動）→ 打開新版 → 新版說「開好了」才算成功。
// 哪一步不對就換回舊版再打開。資料夾裡有 Frostline.exe，就代表裡面是完整的一版：換檔時最先拿走它、最後才放回去。
//   /update /dir:資料夾 /from:0.1.1 /to:0.2.0 /id:代號 [/asked] [/run:重開時的參數]… [/norun]
//   [/window:左,上,寬,高 /line:左,上,寬,倍率 [/over:視窗] [/front] [/light] [/square] [/still]]    有給才畫畫面，位置都是實際像素
// 叫它的是舊版，被它打開的是新版，所以參數、名稱和 result.json 的欄位只能加，不能改意思。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

static class Update
{
    /// <summary>解開的新版和拿下來的舊版先放這裡。要和程式同一顆磁碟，換檔才只是改名字。</summary>
    internal const string Folder = ".update";

    static string target, from = "", to = "", id = "", window, line;
    static bool asked, noRun, taken; // taken：已經說準備好了，霜線正在結束自己
    static Thread working; // 正在換檔的那一條執行緒，做完會通知 worked
    static readonly ManualResetEvent worked = new ManualResetEvent(false);
    static readonly List<string> run = new List<string>();
    static readonly List<string> gone = new List<string>(), placed = new List<string>(); // 換檔換到哪了
    static readonly double patience = double.Parse(Environment.GetEnvironmentVariable("FROSTLINE_PATIENCE") ?? "1", CultureInfo.InvariantCulture); // 測試時不用真的等那麼久
    static readonly string home = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); // 就是 data\update

    static string Exe { get { return Path.Combine(target, "Frostline.exe"); } }
    static string Fresh { get { return Path.Combine(target, Folder, "new"); } }
    static string Old { get { return Path.Combine(target, Folder, "old"); } }

    public static int Run(string[] args)
    {
        foreach (var a in args)
        {
            var cut = a.IndexOf(':');
            var value = cut < 0 ? "" : a.Substring(cut + 1);
            switch (cut < 0 ? a : a.Substring(0, cut))
            {
                case "/dir": target = Path.GetFullPath(value); break;
                case "/from": from = value; break;
                case "/to": to = value; break;
                case "/id": id = value; break;
                case "/asked": asked = true; break;
                case "/norun": noRun = true; break;
                case "/run": run.Add(value); break;
                case "/window": window = value; break;
                case "/line": line = value; break;
            }
        }
        if (target == null || id == "" || !File.Exists(Exe)) return 2;

        bool mine;
        var name = Name(target);
        using (new Mutex(true, name, out mine))
        using (var wanted = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".show"))
        {
            if (!mine) return 3; // 同一個資料夾已經有人在換
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e) { Rescue((Exception)e.ExceptionObject); };
            if (window != null && line != null) return Stage.Play(args, window, line, (go, handle) => Work(go, wanted, handle));
            Ready();
            return Work(delegate { }, wanted, 0) ? 0 : 1;
        }
    }

    // ── 和霜線約好的名稱（app/Frostline.App/Handover.cs 有一樣的一份）──

    static string Name(string folder)
    {
        using (var md5 = MD5.Create())
            return @"Local\Frostline.Updating." + BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(folder.TrimEnd('\\').ToUpperInvariant()))).Replace("-", "");
    }
    static string SignalName(string what) { return @"Local\Frostline.Update." + id + "." + what; }
    /// <summary>跟霜線說這邊準備好了，它就會開始結束自己。</summary>
    internal static void Ready()
    {
        taken = true;
        EventWaitHandle signal;
        if (EventWaitHandle.TryOpenExisting(SignalName("ready"), out signal)) using (signal) signal.Set();
    }

    // ── 換檔 ──

    /// <param name="go">（走到哪, 花幾秒走過去）；走到 -1 是退回去</param>
    /// <param name="stage">畫面的視窗，新版要開在它正下面</param>
    static bool Work(Action<double, double> go, EventWaitHandle wanted, long stage)
    {
        working = Thread.CurrentThread;
        try { return Change(go, wanted, stage); }
        finally { worked.Set(); }
    }

    static bool Change(Action<double, double> go, EventWaitHandle wanted, long stage)
    {
        Say("資訊", "從 " + from + " 換成 " + to);
        go(.07, 3);
        if (!Closed(40))
        {
            // 霜線自己收尾最多十幾秒，過了 40 秒就是卡住了。檔案都還沒動，把它關掉再打開原本的
            Halt();
            return GoBack("霜線沒有關好", true, go, wanted, stage);
        }
        string problem = null;
        var again = true;
        try
        {
            Remove(Path.Combine(target, Folder));
            Setup.Unpack(Fresh, percent => go(.07 + .0066 * percent, .4));
            Swap();
            go(.76, .4);
        }
        catch (Exception e) { problem = Explain(e); }

        if (problem == null)
        {
            Finish(true, null, false); // 新版一打開就會讀
            go(.95, 8);
            bool works;
            try { works = noRun ? Checks() : Opens(stage, wanted); }
            catch (Exception e) { Explain(e); works = false; } // 不管出什麼意外，都要換回打得開的那一版
            if (works)
            {
                Say("資訊", "換好了");
                go(1, .35);
                if (noRun)
                {
                    try { Remove(Path.Combine(target, Folder)); } catch (Exception e) { if (!Usual(e)) throw; } // 下次打開時霜線會再清一次
                    if (wanted.WaitOne(0)) Start(new string[0]);
                }
                return true;
            }
            problem = "新版打不開";
            again = false;
            Halt();
            try { Restore(60); }
            catch (Exception e) { return GiveUp(e); }
        }
        else if (gone.Count + placed.Count > 0) return GiveUp(null);
        return GoBack(problem, again, go, wanted, stage);
    }

    /// <summary>現在資料夾裡是完整的舊版。記下原因，再把它打開；使用者本來就是要結束霜線的話，不打開。</summary>
    static bool GoBack(string problem, bool again, Action<double, double> go, EventWaitHandle wanted, long stage)
    {
        Finish(false, problem, again);
        go(-1, .5);
        try { if (!noRun || wanted.WaitOne(0)) Opens(stage, wanted); }
        catch (Win32Exception e) { Explain(e); }
        return false;
    }

    /// <summary>等霜線和它的背景行程都結束。只等，不強制關。</summary>
    static bool Closed(int seconds)
    {
        for (var clock = Stopwatch.StartNew(); InUse(Exe); Thread.Sleep(100))
            if (clock.Elapsed.TotalSeconds > seconds * patience) return false;
        return true;
    }

    /// <summary>還有行程從這個執行檔跑著：在跑的執行檔不給寫入，不管是從哪條路徑、用什麼參數打開的。</summary>
    static bool InUse(string file)
    {
        try { using (new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException e) { return (Marshal.GetHRForException(e) & 0xFFFF) == 32; }
    }

    /// <summary>只換新版裡也有的東西：data 不動，使用者自己放進來的檔案也不動。失敗就先換回來再往外丟。</summary>
    static void Swap()
    {
        Directory.CreateDirectory(Old);
        var names = Directory.GetFileSystemEntries(Fresh).Select(Path.GetFileName).Where(n => !n.Equals("data", StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.Equals("Frostline.exe", StringComparison.OrdinalIgnoreCase)).ToList();
        if (names.Count == 0 || !names[names.Count - 1].Equals("Frostline.exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        try
        {
            foreach (var name in Enumerable.Reverse(names))
            {
                var here = Path.Combine(target, name);
                if (!File.Exists(here) && !Directory.Exists(here)) continue;
                Move(here, Path.Combine(Old, name), 6);
                gone.Add(name);
            }
            foreach (var name in names)
            {
                Move(Path.Combine(Fresh, name), Path.Combine(target, name), 6);
                placed.Add(name);
            }
        }
        catch { Restore(60); throw; }
    }

    static void Restore(int seconds)
    {
        while (placed.Count > 0) { var name = placed[placed.Count - 1]; Move(Path.Combine(target, name), Path.Combine(Fresh, name), seconds); placed.RemoveAt(placed.Count - 1); }
        while (gone.Count > 0) { var name = gone[gone.Count - 1]; Move(Path.Combine(Old, name), Path.Combine(target, name), seconds); gone.RemoveAt(gone.Count - 1); }
    }

    internal static void Move(string here, string there, int seconds) { Try(seconds, () => Directory.Move(here, there)); }
    internal static void Remove(string folder) { Try(6, () => { if (Directory.Exists(folder)) Directory.Delete(folder, true); }); }

    /// <summary>防毒常會打開剛寫好的檔案來掃，這時改名、刪除、覆寫都會失敗，等一下再試就好。</summary>
    internal static void Try(int seconds, Action what)
    {
        for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(100))
            try { what(); return; }
            catch (Exception e) { if (!Usual(e) || clock.Elapsed.TotalSeconds > seconds * patience) throw; }
    }

    static bool Usual(Exception e) { return e is IOException || e is UnauthorizedAccessException; }

    static string Explain(Exception e)
    {
        Say("注意", "換檔時出錯：" + e.GetType().Name + " 0x" + Marshal.GetHRForException(e).ToString("X8"));
        var code = Marshal.GetHRForException(e) & 0xFFFF;
        return code == 112 || code == 39 ? "磁碟空間不夠" : e is InvalidDataException ? "下載的檔案不完整" : Usual(e) ? "有檔案正被別的程式用著" : "換檔時出錯";
    }

    /// <summary>連舊版都放不回去：很少見，但一定要讓人知道怎麼救。</summary>
    static bool GiveUp(Exception e)
    {
        if (e != null) Explain(e);
        Say("注意", "舊版沒有放回去");
        if (MessageBox.Show("霜線更新到一半出錯，而且沒辦法自動換回來。\n重新下載安裝檔裝一次就好，設定和紀錄都還在。\n\n要打開下載頁嗎？", "霜線", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            Process.Start("https://github.com/SerenityOuO/frostline/releases/latest");
        return false;
    }

    // ── 打開霜線 ──

    static Process opened;

    /// <summary>打開霜線，等它說「開好了」。看得到視窗的，是它的網頁真的畫出來才算。</summary>
    static bool Opens(long stage, EventWaitHandle wanted)
    {
        using (var signal = new EventWaitHandle(false, EventResetMode.ManualReset, SignalName("opened")))
        {
            opened = Start(Again(stage, wanted));
            for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 60 * patience;)
            {
                if (signal.WaitOne(100)) return true;
                if (opened.HasExited) return opened.ExitCode == 0; // 0 是已經有別的霜線開著，它自己讓開了
            }
            return false;
        }
    }

    /// <summary>最後一道保險：這裡自己出了意外，也不可以讓霜線就這樣不見。</summary>
    static void Rescue(Exception e)
    {
        Say("注意", "更新程式意外停止：" + e.GetType().Name + Environment.NewLine + e.StackTrace);
        if (working != null && working != Thread.CurrentThread) worked.WaitOne(); // 出事的是畫面，檔案可能正搬到一半：讓它做完，它自己會打開霜線
        if (taken && !noRun && opened == null && Closed(30) && File.Exists(Exe)) Start(run.Concat(new[] { "--updated", id }));
    }

    /// <summary>不打開畫面，只確認新版跑得起來。結束霜線時順便更新用的。</summary>
    static bool Checks()
    {
        opened = Start(new[] { "--check" });
        return opened.WaitForExit(60000) && opened.ExitCode == 0;
    }

    static IEnumerable<string> Again(long stage, EventWaitHandle wanted)
    {
        foreach (var a in run) if (a != "--minimized" || !wanted.WaitOne(0)) yield return a; // 換的時候使用者又按了一次圖示，就把視窗打開
        yield return "--updated";
        yield return id;
        if (stage != 0) { yield return "--under"; yield return stage.ToString(CultureInfo.InvariantCulture); }
    }

    static Process Start(IEnumerable<string> args)
    {
        var text = string.Join(" ", args.Select(Quote));
        return Process.Start(new ProcessStartInfo(Exe, text) { WorkingDirectory = target, UseShellExecute = false });
    }

    /// <summary>照 Windows 拆參數的規則：引號前面的反斜線要加倍。</summary>
    static string Quote(string text)
    {
        if (text != "" && text.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return text;
        var made = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in text)
        {
            if (c == '\\') { slashes++; continue; }
            made.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return made.Append('\\', slashes * 2).Append('"').ToString();
    }

    /// <summary>把這個資料夾裡卡住的霜線關掉。只用在它自己關不掉，或新版打不開的時候。</summary>
    static void Halt()
    {
        for (var clock = Stopwatch.StartNew(); InUse(Exe) && clock.Elapsed.TotalSeconds < 10; Thread.Sleep(100))
            foreach (var p in Process.GetProcessesByName("Frostline"))
                using (p)
                    try { if (Setup.Is(p, Exe)) p.Kill(); }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
    }

    /// <summary>把剛打開的霜線拿到最前面。</summary>
    internal static IntPtr Opened()
    {
        try { if (opened != null && !opened.HasExited) { opened.Refresh(); return opened.MainWindowHandle; } }
        catch (InvalidOperationException) { }
        return IntPtr.Zero;
    }

    // ── 留下結果 ──

    static void Finish(bool ok, string problem, bool again)
    {
        if (problem != null) Say("注意", "沒有換成功：" + problem);
        var text = "{\"ok\":" + (ok ? "true" : "false") + ",\"from\":\"" + from + "\",\"to\":\"" + to + "\",\"asked\":" + (asked ? "true" : "false")
            + ",\"problem\":" + (problem == null ? "null" : "\"" + problem + "\"") + ",\"again\":" + (again ? "true" : "false") + "}";
        try { Try(6, () => File.WriteAllText(Path.Combine(home, "result.json"), text, new UTF8Encoding(false))); }
        catch (Exception e) { if (!Usual(e)) throw; }
    }

    static void Say(string level, string text)
    {
        try { File.AppendAllText(Path.Combine(home, "..", "logs", "frostline.log"), DateTime.Now.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + level + " 更新：" + text + Environment.NewLine); }
        catch (Exception e) { if (!Usual(e)) throw; }
    }
}

/// <summary>
/// 換檔時的畫面。和霜線網頁裡換檔的那一幕（web/css/update.css 的 .turning）同一個位置、同一個樣子：
/// 舊版畫到一半由它接手，新版打開後先畫一樣的畫面，它再讓開，所以看起來沒有換過程式。
/// 直接用 WPF 畫，因為 Windows 內建的 .NET Framework 就有，而且動畫不會被解壓縮拖慢。
/// </summary>
sealed class Stage : Window
{
    const double Text = 24, Gap = 16, Rail = 30, Dot = 14; // 和 .turning .track 一樣
    static bool still;

    readonly ScaleTransform stem = new ScaleTransform(0, 1);
    readonly TranslateTransform dot = new TranslateTransform();
    readonly Shape mark, trail;
    readonly double width;
    readonly Brush lost;
    readonly bool front;

    public static int Play(string[] args, string window, string line, Func<Action<double, double>, long, bool> work)
    {
        try { SetThreadDpiAwarenessContext(new IntPtr(-4)); } // 每個螢幕用自己的倍率，位置才會是實際像素
        catch (EntryPointNotFoundException) { }
        still = args.Contains("/still");
        var ok = false;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var stage = new Stage(args, Numbers(window), Numbers(line));
        stage.ContentRendered += delegate
        {
            Update.Ready();
            var handle = stage.Handle.ToInt64(); // 只有畫面執行緒問得到
            var worker = new Thread(delegate()
            {
                ok = work((v, seconds) => stage.Dispatcher.BeginInvoke(new Action(() => stage.Go(v, seconds))), handle);
                stage.Dispatcher.BeginInvoke(new Action(stage.Leave));
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        };
        stage.Show();
        app.Run();
        return ok ? 0 : 1;
    }

    static double[] Numbers(string text) { return text.Split(',').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray(); }
    static Brush Solid(byte r, byte g, byte b) { var made = new SolidColorBrush(Color.FromRgb(r, g, b)); made.Freeze(); return made; }
    IntPtr Handle { get { return new WindowInteropHelper(this).Handle; } }

    Stage(string[] args, double[] place, double[] line)
    {
        var light = args.Contains("/light");
        front = args.Contains("/front");
        // 顏色照 web/css/tokens.css
        Brush ground = light ? Solid(0xEF, 0xF2, 0xF5) : Solid(0x15, 0x1A, 0x21), ink = light ? Solid(0x18, 0x20, 0x2B) : Solid(0xE9, 0xEE, 0xF3), ink3 = light ? Solid(0x68, 0x75, 0x87) : Solid(0x86, 0x93, 0xA2),
            hair = light ? Solid(0xD3, 0xDA, 0xE1) : Solid(0x2A, 0x32, 0x3D), mine = light ? Solid(0x18, 0x20, 0x2B) : Solid(0xDC, 0xE6, 0xEF), gain = light ? Solid(0x17, 0x7A, 0x9E) : Solid(0x3C, 0x9F, 0xC4);
        lost = light ? Solid(0xBD, 0x52, 0x30) : Solid(0xD9, 0x76, 0x4F);

        Title = "霜線";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = front;
        Background = ground;
        using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location))
            Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());

        var handle = new WindowInteropHelper(this).EnsureHandle();
        Dwm(handle, 3, 1);                                         // 不要系統自己的淡入
        Dwm(handle, 20, light ? 0 : 1);
        Dwm(handle, 33, args.Contains("/square") ? 1 : 2);         // 圓角和霜線的視窗一樣
        var over = args.Where(a => a.StartsWith("/over:")).Select(a => new IntPtr(long.Parse(a.Substring(6), CultureInfo.InvariantCulture))).FirstOrDefault();
        // 排在霜線視窗的正上面，不蓋過使用者放在更上面的東西。顯示時順序可能會變，所以顯示後再排一次
        Action settle = delegate { SetWindowPos(handle, over == IntPtr.Zero ? IntPtr.Zero : GetWindow(over, 3), (int)place[0], (int)place[1], (int)place[2], (int)place[3], 0x10 | (front ? 4u : 0)); };
        settle();
        ContentRendered += delegate { if (!front) settle(); };

        var scale = line[3] / HwndSource.FromHwnd(handle).CompositionTarget.TransformToDevice.M11;
        width = line[2] / line[3];
        var canvas = new Canvas { Width = width, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, LayoutTransform = new ScaleTransform(scale, scale) };
        canvas.Margin = new Thickness((line[0] - place[0]) / line[3] * scale, (line[1] - place[1]) / line[3] * scale, 0, 0);
        TextOptions.SetTextFormattingMode(canvas, TextFormattingMode.Ideal);

        var tall = Text * 1.2;
        var was = Word(args, "/from:", ink3, FontWeights.Normal);
        var will = Word(args, "/to:", ink, FontWeights.SemiBold);
        Put(canvas, was, 0, 0);
        will.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Put(canvas, will, width - will.DesiredSize.Width, 0);
        var top = tall + Gap;
        Put(canvas, new Rectangle { Width = width, Height = 1, Fill = hair }, 0, top + Rail / 2 - .5);
        trail = new Rectangle { Width = width, Height = 2, Fill = gain, RenderTransform = stem };
        Put(canvas, trail, 0, top + Rail / 2 - 1);
        Put(canvas, new Rectangle { Width = 1.5, Height = Rail, Fill = mine }, 0, top);
        mark = new Ellipse { Width = Dot, Height = Dot, Fill = gain, RenderTransform = dot };
        Put(canvas, mark, .75 - Dot / 2, top + Rail / 2 - Dot / 2);
        Content = canvas;
    }

    /// <summary>和網頁的 .num 一樣：數字等寬，字和字之間多百分之一。WPF 沒有字距可以調，所以一個一個字排。</summary>
    static FrameworkElement Word(string[] args, string name, Brush color, FontWeight weight)
    {
        var word = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in args.Where(a => a.StartsWith(name)).Select(a => a.Substring(name.Length)).FirstOrDefault() ?? "")
        {
            var one = new TextBlock { Text = c.ToString(), FontFamily = new FontFamily("Bahnschrift, Noto Sans TC, Microsoft JhengHei UI"), FontSize = Text, FontWeight = weight, Foreground = color, LineHeight = Text * 1.2, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Margin = new Thickness(0, 0, Text * .01, 0) };
            System.Windows.Documents.Typography.SetNumeralAlignment(one, FontNumeralAlignment.Tabular);
            word.Children.Add(one);
        }
        return word;
    }
    static void Put(Canvas canvas, UIElement what, double x, double y) { what.SnapsToDevicePixels = true; Canvas.SetLeft(what, x); Canvas.SetTop(what, y); canvas.Children.Add(what); }

    /// <summary>點走過去。每次都從現在的位置接著走，所以進度一段一段來也看不出停頓。</summary>
    void Go(double v, double seconds)
    {
        if (v < 0) { mark.Fill = trail.Fill = lost; v = 0; }
        var time = new Duration(TimeSpan.FromSeconds(still ? 0 : seconds));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        stem.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(v, time) { EasingFunction = ease });
        dot.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(v * width, time) { EasingFunction = ease });
    }

    /// <summary>點走完就讓開，正下面是剛打開的霜線，它畫著一樣的畫面。</summary>
    void Leave()
    {
        var walk = new DispatcherTimer { Interval = TimeSpan.FromSeconds(still ? 0 : .5) };
        walk.Tick += delegate
        {
            walk.Stop();
            var below = Update.Opened();
            if (front && GetForegroundWindow() == Handle && below != IntPtr.Zero) SetForegroundWindow(below);
            Hide();
            Application.Current.Shutdown();
        };
        walk.Start();
    }

    static void Dwm(IntPtr window, int option, int value) { DwmSetWindowAttribute(window, option, ref value, 4); }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int option, ref int value, int size);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
}
