using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Frostline.App.Overlay;

/// <summary>浮窗的外殼：透明、滑鼠穿過去、不搶焦點、不進工作列與 Alt+Tab。平常在最上層，也可以改成緊貼在某個視窗上面。</summary>
sealed class OverlayWindow : Window
{
    static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(320);
    readonly OverlayView view;
    readonly nint handle;
    readonly HwndSource source;
    PixelRect place;
    double unit = 1;
    nint host; // 緊貼在哪個視窗上面；0 是永遠最上層
    bool leaving;

    public OverlayWindow(OverlayView view)
    {
        this.view = view;
        Title = "霜線浮窗";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = null;
        Topmost = true;
        ShowActivated = ShowInTaskbar = Focusable = IsHitTestVisible = false;
        Content = view;
        handle = new WindowInteropHelper(this).EnsureHandle();
        var style = Native.GetWindowLongPtrW(handle, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtrW(handle, Native.GWL_EXSTYLE, style | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        source = HwndSource.FromHwnd(handle)!;
        source.AddHook(Hold);
    }

    /// <summary>
    /// 位置和大小只聽 Place 的，而且永遠不搶焦點。換到縮放不同的螢幕時，WPF 會自己照比例改視窗大小，
    /// 內容會被切掉，主視窗正在用的話焦點也會被搶走。
    /// </summary>
    unsafe nint Hold(nint window, int message, nint w, nint l, ref bool handled)
    {
        if (message != Native.WM_WINDOWPOSCHANGING) return 0;
        ref var next = ref *(Native.WindowPos*)l;
        next.Flags |= Native.SWP_NOACTIVATE;
        if ((next.Flags & Native.SWP_NOMOVE) == 0) (next.X, next.Y) = (place.Left, place.Top);
        if ((next.Flags & Native.SWP_NOSIZE) == 0) (next.Width, next.Height) = (place.Width, place.Height);
        return 0;
    }

    public nint Handle => handle;

    /// <summary>放到螢幕上的位置（實際像素）。pixelsPerUnit 是 1080p 的 1 像素等於幾個實際像素。</summary>
    /// <param name="on">緊貼在這個視窗的正上面一層，別的視窗蓋住它時浮窗也一起被蓋住；不給就是永遠最上層</param>
    public void Place(PixelRect rect, double pixelsPerUnit, nint on = 0)
    {
        host = on;
        Topmost = on == 0;
        unit = pixelsPerUnit;
        if (!rect.Equals(place))
        {
            place = rect;
            Stack(move: true);
        }
        else if (on != 0) Stack();
        Fit(source.CompositionTarget!.TransformToDevice.M22); // 藏著的時候 VisualTreeHelper.GetDpi 還是上一個螢幕的
    }

    void Fit(double scale) => view.Scale = unit / scale;

    protected override void OnDpiChanged(DpiScale before, DpiScale now)
    {
        base.OnDpiChanged(before, now);
        Fit(now.DpiScaleY);
    }

    public void Appear(bool animate)
    {
        if (IsVisible) return;
        view.BeginAnimation(OpacityProperty, animate ? Fading(0, 1) : null);
        Show();
        // 遊戲剛切到前景時可能排到我們上面，每次出現都重新排一次
        Stack();
    }

    void Stack(bool move = false)
    {
        var flags = Native.SWP_NOACTIVATE | (move ? 0 : Native.SWP_NOMOVE | Native.SWP_NOSIZE);
        // 接在「原本貼著它的那一個」後面，就剛好夾在中間。不能設成它的附屬視窗：兩個程式的滑鼠鍵盤處理會綁在一起，我們一忙客戶端就卡住
        var after = host == 0 ? -1 /* 最上層 */ : Native.Above(host);
        if (after == handle) (after, flags) = (0, flags | Native.SWP_NOZORDER);
        if (host != 0) flags |= Native.SWP_NOOWNERZORDER; // WPF 替浮窗配了一個隱形的主人視窗，不要讓它跟著插進中間
        Native.SetWindowPos(handle, after, place.Left, place.Top, place.Width, place.Height, flags);
    }

    /// <summary>淡出後整個關掉，不留透明視窗。</summary>
    public void Leave(bool animate)
    {
        if (leaving) return;
        leaving = true;
        if (!animate || !IsVisible) { Close(); return; }
        var fade = Fading(null, 0);
        fade.Completed += (_, _) => Close();
        view.BeginAnimation(OpacityProperty, fade);
    }

    static DoubleAnimation Fading(double? from, double to)
    {
        var fade = new DoubleAnimation { From = from, To = to, Duration = Fade, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Timeline.SetDesiredFrameRate(fade, 30); // 淡入淡出每一格都要重畫整塊，30 格看起來一樣，省一半 CPU
        return fade;
    }
}
