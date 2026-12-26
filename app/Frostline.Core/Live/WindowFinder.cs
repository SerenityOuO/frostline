using System.Runtime.InteropServices;

namespace Frostline.Live;

/// <summary>用行程編號找遊戲主視窗。只看系統的視窗清單，不去開啟遊戲行程，免得碰到防作弊。</summary>
public static unsafe partial class WindowFinder
{
    struct Search { public uint Process; public nint Window; }

    public static nint Find(int processId)
    {
        var search = new Search { Process = (uint)processId };
        EnumWindows(&Visit, &search);
        return search.Window;
    }

    /// <summary>這個視窗是不是正在用的那一個。</summary>
    public static bool IsFront(nint window) => GetForegroundWindow() == window;

    /// <summary>
    /// 看不看得到遊戲放選牌卡片的那一塊。不必是正在用的視窗：遊戲在主螢幕開著、人在另一個螢幕點 Discord，卡片還是看得到。
    /// 只問系統視窗的位置和上下層，不碰遊戲。
    /// </summary>
    public static bool IsSeen(nint window)
    {
        if (window == 0 || IsIconic(window) != 0) return false;
        if (IsFront(window)) return true;
        Rect client;
        Point corner = default;
        if (IsWindowVisible(window) == 0 || IsCloaked(window) || GetClientRect(window, &client) == 0 || ClientToScreen(window, &corner) == 0) return false;
        // 四張卡加上標籤的範圍，單位是畫面高度，見 docs/海克斯辨識.md 第 2 節
        double middle = corner.X + client.Right / 2.0, half = Math.Min(client.Right / 2.0, .70 * client.Bottom);
        Rect cards = new() { Left = (int)(middle - half), Right = (int)(middle + half), Top = corner.Y + (int)(.10 * client.Bottom), Bottom = corner.Y + (int)(.70 * client.Bottom) };
        var above = window;
        for (var i = 0; i < 1000 && (above = GetWindow(above, 3 /* 上面那一個 */)) != 0; i++)
        {
            if (IsWindowVisible(above) == 0 || IsIconic(above) != 0) continue;
            // 滑鼠穿得過去的、不能點成正在用的，是 Discord、顯示卡和我們自己的浮窗，鋪滿整個螢幕但中間是空的
            if ((GetWindowLongPtrW(above, -20) & (0x20 | 0x08000000)) != 0) continue;
            Rect r;
            if (GetWindowRect(above, &r) == 0 || r.Left >= cards.Right || r.Right <= cards.Left || r.Top >= cards.Bottom || r.Bottom <= cards.Top) continue;
            if (!IsCloaked(above)) return false;
        }
        return true;
    }

    /// <summary>系統沒有把它畫出來，例如在別的虛擬桌面。這時仍然算「看得見的視窗」。</summary>
    static bool IsCloaked(nint window) { int why; return DwmGetWindowAttribute(window, 14, &why, sizeof(int)) == 0 && why != 0; }

    struct Rect { public int Left, Top, Right, Bottom; }
    struct Point { public int X, Y; }

    [UnmanagedCallersOnly]
    static int Visit(nint window, Search* search)
    {
        uint owner;
        GetWindowThreadProcessId(window, &owner);
        if (owner != search->Process || IsWindowVisible(window) == 0) return 1;
        search->Window = window;
        return 0;
    }

    [LibraryImport("user32")] private static partial int EnumWindows(delegate* unmanaged<nint, Search*, int> visit, Search* search);
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, uint* process);
    [LibraryImport("user32")] private static partial int IsWindowVisible(nint window);
    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial int IsIconic(nint window);
    [LibraryImport("user32")] private static partial int GetClientRect(nint window, Rect* client);
    [LibraryImport("user32")] private static partial int GetWindowRect(nint window, Rect* outer);
    [LibraryImport("user32")] private static partial int ClientToScreen(nint window, Point* point);
    [LibraryImport("user32")] private static partial nint GetWindow(nint window, uint which);
    [LibraryImport("user32")] private static partial nint GetWindowLongPtrW(nint window, int index);
    [LibraryImport("dwmapi")] private static partial int DwmGetWindowAttribute(nint window, int attribute, void* value, int size);
}
