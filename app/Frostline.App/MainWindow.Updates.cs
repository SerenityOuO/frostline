using System.Globalization;
using System.Windows;

namespace Frostline.App;

/// <summary>換成新版時，讓換檔程式的畫面剛好接在這個視窗的位置上。</summary>
sealed partial class MainWindow
{
    public bool InFront => Native.GetForegroundWindow() == handle;

    /// <summary>視窗和那條線在螢幕上的位置（實際像素），給換檔程式照著畫。沒有畫面可以接就是 null。</summary>
    public string[]? Stage(UpdateLine line)
    {
        if (!IsVisible || WindowState == WindowState.Minimized || web is not { Loaded: true }) return null;
        var scale = Native.GetDpiForWindow(handle) / 96.0;
        var (frame, page) = (Native.Frame(handle), web.View.PointToScreen(default));
        string N(double n) => n.ToString("0.###", CultureInfo.InvariantCulture);
        List<string> made = [$"/window:{frame.Left},{frame.Top},{frame.Width},{frame.Height}", $"/line:{N(page.X + line.X * scale)},{N(page.Y + line.Y * scale)},{N(line.Width * scale)},{N(scale)}", $"/over:{handle}"];
        if (InFront) made.Add("/front");
        if (!Palette.IsDark(settings.Current.Theme)) made.Add("/light");
        if (WindowState == WindowState.Maximized) made.Add("/square");
        if (settings.Current.Motion == "off" || !SystemParameters.ClientAreaAnimation) made.Add("/still");
        return [.. made];
    }

    /// <summary>重開之前就縮在工作列的，照樣縮著。平常要等第一次畫好才現身，縮著不會畫，工作列上就會沒有它。</summary>
    public void Shrink()
    {
        WindowState = WindowState.Minimized;
        Native.SetDwm(handle, Native.DwmOption.Cloak, 0);
    }

    /// <summary>關掉時不要系統的淡出，換檔程式已經蓋在上面了。</summary>
    public void Still() => Native.SetDwm(handle, Native.DwmOption.NoTransitions, 1);

    /// <summary>排到換檔程式的正下面，它讓開之後才看得到。</summary>
    public void GoUnder(nint window) => Native.SetWindowPos(handle, window, 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);
}
