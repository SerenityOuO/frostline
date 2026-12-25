using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Frostline.App.Overlay;
using Microsoft.Web.WebView2.Core;

namespace Frostline.App;

/// <summary>
/// 主視窗。標題列由網頁畫，但保留 Windows 的左右下外框：圓角、陰影、靠邊排列、調整大小都是系統原本的行為。
/// 「休息」是把 WebView2 整個放掉，只留一個隱藏的空視窗。
/// </summary>
sealed partial class MainWindow : Window
{
    const double TopGrip = 4; // 最上面留一條細縫給滑鼠抓來調整高度；顏色和網頁一樣，看不出來
    // 小視窗擺在遊戲旁邊看對局，寬版用來查資料。網頁看寬度換版面（900 以上是寬版），所以兩種大小的範圍不能重疊
    static readonly Size SmallSize = new(460, 860), SmallMin = new(380, 560), WideSize = new(1280, 860), WideMin = new(960, 640);
    const double SmallMax = 880;
    static readonly TimeSpan RestAfter = TimeSpan.FromSeconds(30);

    readonly ISettingsStore settings;
    readonly ApiBridge bridge;
    readonly Border holder = new();
    readonly DispatcherTimer rest = new() { Interval = RestAfter };
    WebPane? web;
    string hash = "";
    nint handle, style;
    bool full;
    PixelRect beforeFull;

    public UiState State { get; private set; }
    public bool Quitting { get; set; }
    public WebPane? Web => web;
    public event Action<string, JsonElement>? Message;
    public event Action? HiddenToTray;

    /// <param name="page">一打開要看哪一頁（網址的 # 部分）</param>
    public MainWindow(ISettingsStore settings, ApiBridge bridge, string page = "")
    {
        (this.settings, this.bridge, hash) = (settings, bridge, page.StartsWith("#/") ? page : "");
        State = UiState.Load();
        Title = "霜線";
        Icon = AppIcon.ForWindow();
        Content = holder;
        rest.Tick += (_, _) => _ = RestAsync();
        ApplyTheme();
        RestorePlace();
        StateChanged += (_, _) =>
        {
            FitContent();
            if (WindowState == WindowState.Maximized && !State.Wide) Dispatcher.BeginInvoke(() => Resize(wide: true)); // 把小視窗拖到螢幕頂端，就是想看大的
        };
        Activated += (_, _) => web?.View.Focus(); // 一打開就能直接按 Ctrl+K
        FitContent();
    }

    // ── 位置與外框 ──

    void RestorePlace()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        handle = new WindowInteropHelper(this).EnsureHandle();
        var source = HwndSource.FromHwnd(handle)!;
        source.AddHook(OnWindowMessage);
        Native.SetDwm(handle, Native.DwmOption.CornerStyle, 2 /* 圓角 */);
        Native.SetDwm(handle, Native.DwmOption.Cloak, 1); // 第一次畫好之前先不現身，避免閃白
        ContentRendered += (_, _) => Native.SetDwm(handle, Native.DwmOption.Cloak, 0);
        ApplyTheme();

        Arrange();
        Native.SetWindowPos(handle, 0, 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
    }

    void Arrange()
    {
        var (size, min) = State.Wide ? (WideSize, WideMin) : (SmallSize, SmallMin);
        // 搬完才收緊範圍。先收的話，視窗會先被擠到界線上、再搬到位，整頁多排一次，看起來就是卡一下
        (MinWidth, MinHeight, MaxWidth) = (SmallMin.Width, SmallMin.Height, double.PositiveInfinity);
        PixelRect? wide = State.Width > 0 ? new(State.Left, State.Top, State.Width, State.Height) : null, small = State.Small is { } s ? new(s.Left, s.Top, s.Width, s.Height) : null;
        var (saved, other) = State.Wide ? (wide, small) : (small, wide);
        if ((saved ?? other) is not { } near || Native.WorkArea(near) is not { } work) (saved, other, work) = (null, null, Native.WorkArea(new(0, 0, 1, 1))!.Value); // 沒開過，或那個螢幕拔掉了
        // 直接用實際像素搬，不經過縮放換算。換到縮放不同的螢幕時系統會順手改大小，所以搬兩次
        for (var i = 0; i < 2; i++)
        {
            var scale = Native.GetDpiForWindow(handle) / 96.0;
            var place = UiState.Fit(saved ?? UiState.First(other, work, (int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale)), work);
            // 放到最大和小視窗之間也要一步到位，中間不能先變成平常的大視窗
            var most = State.Wide && State.Maximized;
            if (i == 0 && IsVisible && (most || WindowState != WindowState.Normal)) Native.Place(handle, place, most);
            if (WindowState == WindowState.Normal) Native.SetWindowPos(handle, 0, place.Left, place.Top, place.Width, place.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        (MinWidth, MinHeight, MaxWidth) = (min.Width, min.Height, State.Wide ? double.PositiveInfinity : SmallMax);
        if (State.Wide && State.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>在小視窗和寬版之間換，各自回到上次的位置。</summary>
    public void Resize(bool wide)
    {
        if (wide == State.Wide) return;
        SavePlace();
        State = State with { Wide = wide };
        if (!IsVisible) WindowState = WindowState.Normal;
        Arrange();
        State.Save();
    }

    public void SavePlace()
    {
        if (full || WindowState == WindowState.Minimized) return; // 全螢幕、縮到工作列時量到的不是真的位置
        if (State.Wide) State = State with { Maximized = WindowState == WindowState.Maximized };
        if (WindowState == WindowState.Normal && Native.GetWindowRect(handle, out var r))
            State = State.Wide ? State with { Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height } : State with { Small = new(r.Left, r.Top, r.Width, r.Height) };
        State.Save();
    }

    void FitContent() => holder.Padding = new Thickness(0, full || WindowState == WindowState.Maximized ? 0 : TopGrip, 0, 0);

    /// <summary>影片全螢幕：視窗蓋住整個螢幕，連工作列也蓋住；看完回到原本的位置和大小。</summary>
    void SetFull(bool on)
    {
        if (on == full) return;
        if (on)
        {
            SavePlace();
            Native.GetWindowRect(handle, out beforeFull);
            style = Native.GetWindowLongPtrW(handle, Native.GWL_STYLE);
        }
        full = on;
        MaxWidth = on || State.Wide ? double.PositiveInfinity : SmallMax;
        // 沒有外框的視窗蓋滿螢幕，系統才會當成全螢幕、把工作列放到後面
        Native.SetWindowLongPtrW(handle, Native.GWL_STYLE, on ? style & ~Native.WS_FRAME : style);
        Native.SetDwm(handle, Native.DwmOption.CornerStyle, on ? 1 : 2);
        FitContent();
        var place = on ? Native.Screen(handle) : beforeFull;
        Native.SetWindowPos(handle, 0, place.Left, place.Top, place.Width, place.Height, Native.SWP_FRAMECHANGED | Native.SWP_NOOWNERZORDER);
    }

    // ── 網頁畫的標題列：拖、按兩下、按右鍵，都交給系統照平常的標題列做。用寄的，不在網頁的訊息裡等它做完 ──

    /// <summary>從現在的滑鼠位置開始拖視窗。靠邊排列、把最大化的拖下來，都是系統原本的行為。</summary>
    public void Drag()
    {
        if (full || !Native.LeftIsDown) return; // 已經放開了還叫系統拖，視窗會黏在滑鼠上
        Native.ReleaseCapture();
        Native.PostMessageW(handle, Native.WM_NCLBUTTONDOWN, Native.HTCAPTION, Native.CursorParam());
    }
    public void TitleTwice() => Native.PostMessageW(handle, Native.WM_SYSCOMMAND, Native.IsZoomed(handle) ? Native.SC_RESTORE : Native.SC_MAXIMIZE, 0);
    public void TitleMenu() => Native.PostMessageW(handle, Native.WM_POPUPSYSTEMMENU, 0, Native.CursorParam());

    unsafe nint OnWindowMessage(nint window, int message, nint w, nint l, ref bool handled)
    {
        switch (message)
        {
            case Native.WM_NCCALCSIZE when w != 0 && full:
                handled = true;
                return 0;

            case Native.WM_NCCALCSIZE when w != 0:
                // 只拿掉上面的標題列，其他邊照系統算
                var rect = (PixelRect*)l;
                var top = rect->Top;
                Native.DefWindowProcW(window, message, w, l);
                rect->Top = top;
                if (Native.IsZoomed(window))
                {
                    var dpi = Native.GetDpiForWindow(window);
                    rect->Top += Native.GetSystemMetricsForDpi(Native.SM_CYSIZEFRAME, dpi) + Native.GetSystemMetricsForDpi(Native.SM_CXPADDEDBORDER, dpi);
                    if (Native.TaskbarAutoHides()) rect->Bottom -= 1; // 留一條縫，自動隱藏的工作列才叫得出來
                }
                handled = true;
                return 0;

            case Native.WM_NCHITTEST when !full && WindowState == WindowState.Normal && Native.GetWindowRect(window, out var bounds):
                int x = (short)(l & 0xFFFF), y = (short)(l >> 16 & 0xFFFF);
                var scale = Native.GetDpiForWindow(window) / 96.0;
                if (y < bounds.Top || y >= bounds.Top + TopGrip * scale) break;
                handled = true;
                return x < bounds.Left + 16 * scale ? Native.HTTOPLEFT : x >= bounds.Right - 16 * scale ? Native.HTTOPRIGHT : Native.HTTOP;

            case Native.WM_SYSCOMMAND when (w & 0xFFF0) == Native.SC_MAXIMIZE && !State.Wide:
                handled = true;
                Resize(wide: true); // 在小視窗的標題列按兩下
                return 0;

            case Native.WM_SETTINGCHANGE:
                ApplyTheme(); // 系統切換深淺色時會收到
                break;
        }
        return 0;
    }

    public void ApplyTheme()
    {
        var theme = settings.Current.Theme;
        var dark = Palette.IsDark(theme);
        Background = dark ? Palette.Ground : Palette.LightGround;
        holder.Background = Background;
        if (handle != 0)
        {
            Native.SetDwm(handle, Native.DwmOption.DarkFrame, dark ? 1 : 0);
            HwndSource.FromHwnd(handle)!.CompositionTarget.BackgroundColor = ((SolidColorBrush)Background).Color;
        }
        web?.SetTheme(theme);
    }

    // ── 顯示、收起、休息 ──

    public void Reveal(bool activate = true)
    {
        rest.Stop();
        var before = Native.GetForegroundWindow();
        ShowActivated = activate || WindowState == WindowState.Maximized; // WPF 規定最大化的視窗一定要搶焦點，所以下面再還回去
        Show();
        if (!activate && ShowActivated) Native.SetForegroundWindow(before);
        if (activate)
        {
            if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this); // 原本是最大化就回到最大化
            Activate();
            Native.SetForegroundWindow(handle);
        }
        _ = OpenWeb();
    }

    public void HideToTray()
    {
        SavePlace();
        Hide();
        rest.Start();
        HiddenToTray?.Invoke();
    }

    /// <summary>開著，而且擺在遊戲以外的螢幕：就是要邊打邊看，不用收。</summary>
    public bool BesideGame => IsVisible && WindowState != WindowState.Minimized && Native.ScreenOf(handle) != Native.ScreenOf(GameWindow.Find());

    /// <summary>收起來並放掉 WebView2，記住看到哪一頁。</summary>

    public async Task RestAsync()
    {
        rest.Stop();
        if (IsVisible) { SavePlace(); Hide(); }
        CloseWeb();
        // 剛關掉時還有收尾工作抓著 WebView2，馬上回收會漏掉，它的行程就一直留著。實測隔一秒再回收才會全部結束
        await Task.Delay(1000);
        if (web is null) Power.Trim();
    }

    async Task OpenWeb()
    {
        if (web is not null) return;
        var pane = web = new WebPane(bridge, Palette.IsDark(settings.Current.Theme)) { Zoom = settings.Current.Zoom };
        pane.Message += (type, data) => { if (type == "full") SetFull(data.ValueKind == JsonValueKind.True); else Message?.Invoke(type, data); };
        pane.Crashed += () => Dispatcher.BeginInvoke(() => { if (web == pane) { CloseWeb(); if (IsVisible) _ = OpenWeb(); } });
        holder.Child = pane.View;
        try { await pane.OpenAsync(hash, settings.Current.Theme); }
        catch (WebView2RuntimeNotFoundException) { Explain("這台電腦少了 Microsoft Edge WebView2，畫面開不出來。\n到微軟網站安裝「WebView2 Runtime」之後重新打開霜線就好。浮窗不受影響。"); }
        catch (Exception e)
        {
            Log.Warn($"主畫面開不出來：{e.GetType().Name}");
            Explain("畫面開不出來。\n請收起視窗再打開一次；還是不行的話，結束霜線再重新打開。浮窗不受影響。");
        }
    }

    void Explain(string text)
    {
        CloseWeb();
        holder.Child = new TextBlock
        {
            Text = text, Foreground = Palette.Ink3, FontFamily = Palette.Body.FontFamily, FontSize = 15, LineHeight = 26,
            TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    void CloseWeb()
    {
        if (web is null) return;
        hash = web.Hash;
        SetFull(false);
        holder.Child = null;
        web.Dispose();
        web = null;
    }

    public void NoteTrayHintShown() { State = State with { TrayHintShown = true }; State.Save(); }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!Quitting) { e.Cancel = true; HideToTray(); return; }
        if (IsVisible) SavePlace();
        CloseWeb();
    }
}
