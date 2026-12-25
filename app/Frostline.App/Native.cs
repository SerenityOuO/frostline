// 呼叫 Windows 的地方全部集中在這裡。
using System.Runtime.InteropServices;

namespace Frostline.App;

[StructLayout(LayoutKind.Sequential)]
public struct PixelRect
{
    public int Left, Top, Right, Bottom;
    public PixelRect(int left, int top, int width, int height) => (Left, Top, Right, Bottom) = (left, top, left + width, top + height);
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
}

[StructLayout(LayoutKind.Sequential)]
public struct PixelPoint { public int X, Y; }

static unsafe class Native
{
    // ── 視窗 ──
    public const int WM_CLOSE = 0x10, WM_SETTINGCHANGE = 0x1A, WM_WINDOWPOSCHANGING = 0x46, WM_CONTEXTMENU = 0x7B, WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84, WM_SYSCOMMAND = 0x112, WM_HOTKEY = 0x312, WM_APP = 0x8000;
    public const int WM_NCLBUTTONDOWN = 0xA1, WM_POPUPSYSTEMMENU = 0x313, HTCAPTION = 2;
    public const int SC_MAXIMIZE = 0xF030, SC_RESTORE = 0xF120;
    [DllImport("user32.dll")] public static extern bool PostMessageW(nint window, int message, nint w, nint l);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    /// <summary>左鍵現在真的按著。問的是實體按鍵，所以要看左右鍵有沒有對調。</summary>
    public static bool LeftIsDown => GetAsyncKeyState(GetSystemMetrics(23) != 0 ? 2 : 1) < 0;
    /// <summary>滑鼠現在的位置，包成視窗訊息要的樣子。</summary>
    public static nint CursorParam() => GetCursorPos(out var at) ? (nint)((at.Y & 0xFFFF) << 16 | (at.X & 0xFFFF)) : 0;
    public const int HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;
    public const int GWL_EXSTYLE = -20, GWL_STYLE = -16;
    public const nint WS_FRAME = 0xC40000; // WS_CAPTION | WS_THICKFRAME
    public const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
    public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20, SWP_NOOWNERZORDER = 0x200;
    public const int SM_CXSMICON = 49, SM_CYSIZEFRAME = 33, SM_CXPADDEDBORDER = 92;

    [DllImport("user32.dll")] public static extern nint DefWindowProcW(nint window, int message, nint w, nint l);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint window, out PixelRect rect);
    [DllImport("user32.dll")] public static extern bool GetClientRect(nint window, out PixelRect rect);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(nint window, ref PixelPoint point);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out PixelPoint point);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(PixelPoint point);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint window, uint which);
    [DllImport("user32.dll")] public static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindowExW(nint parent, nint after, string kind, string? title);
    [DllImport("user32.dll")] static extern nint GetWindow(nint window, uint which);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] public static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")] public static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint window, char* text, int max);
    [DllImport("user32.dll")] public static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("shell32.dll")] static extern nint SHAppBarMessage(uint message, ref AppBarData data);

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPos { public nint Window, After; public int X, Y, Width, Height; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    struct AppBarData { public int Size; public nint Window; public uint Message, Edge; public PixelRect Rect; public nint State; }

    public static void SetDwm(nint window, DwmOption option, int value) => DwmSetWindowAttribute(window, (int)option, ref value, sizeof(int));
    public enum DwmOption { NoTransitions = 3, Cloak = 13, DarkFrame = 20, CornerStyle = 33 }
    /// <summary>系統沒有把它畫出來，例如在別的虛擬桌面。這時 IsWindowVisible 仍然是真的。</summary>
    public static bool IsCloaked(nint window) => DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out var why, sizeof(int)) == 0 && why != 0;

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int DwmGetFrame(nint window, int attribute, out PixelRect rect, int size);
    /// <summary>看得見的外框。GetWindowRect 還包含左右下看不見的抓取範圍。</summary>
    public static PixelRect Frame(nint window) => DwmGetFrame(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var seen, sizeof(PixelRect)) == 0 || GetWindowRect(window, out seen) ? seen : default;

    /// <summary>疊在這個視窗正上面的那一個；已經是最上面就回 0。</summary>
    public static nint Above(nint window) => GetWindow(window, 3 /* GW_HWNDPREV */);

    public static bool TaskbarAutoHides()
    {
        var data = new AppBarData { Size = sizeof(AppBarData) };
        return (SHAppBarMessage(4 /* ABM_GETSTATE */, ref data) & 1 /* ABS_AUTOHIDE */) != 0;
    }
    public static string ClassName(nint window)
    {
        var text = stackalloc char[64];
        return new string(text, 0, GetClassNameW(window, text, 64));
    }

    // ── 螢幕 ──
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public PixelRect Whole, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern nint MonitorFromRect(ref PixelRect rect, uint fallback);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    /// <summary>這個視窗所在的整個螢幕，包含工作列。</summary>
    public static PixelRect Screen(nint window)
    {
        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        GetMonitorInfoW(ScreenOf(window), ref info);
        return info.Whole;
    }

    /// <summary>這個位置所在螢幕扣掉工作列後的範圍；不在任何螢幕上就回 null。</summary>
    public static PixelRect? WorkArea(PixelRect rect)
    {
        var monitor = MonitorFromRect(ref rect, 0);
        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        return monitor != 0 && GetMonitorInfoW(monitor, ref info) ? info.Work : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Placement { public int Size, Flags, Show; public PixelPoint Min, Max; public PixelRect Normal; }
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(nint window, ref Placement placement);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(nint window, ref Placement placement);
    /// <summary>一次換好位置和「是不是最大化」。最大化時 place 是還原後要回去的地方。</summary>
    public static void Place(nint window, PixelRect place, bool maximized)
    {
        var now = new Placement { Size = sizeof(Placement) };
        GetWindowPlacement(window, ref now);
        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        GetMonitorInfoW(MonitorFromRect(ref place, 1), ref info);
        int dx = info.Work.Left - info.Whole.Left, dy = info.Work.Top - info.Whole.Top; // 這裡的座標從工作區的左上角算起，工作列在上面或左邊時才有差
        (now.Flags, now.Show, now.Normal) = (0, maximized ? 3 /* SW_SHOWMAXIMIZED */ : 4 /* SW_SHOWNOACTIVATE */, new(place.Left - dx, place.Top - dy, place.Width, place.Height));
        SetWindowPlacement(window, ref now);
    }

    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, uint fallback);
    /// <summary>視窗在哪個螢幕。縮小的看縮小前的位置；沒有這個視窗時是主螢幕。</summary>
    public static nint ScreenOf(nint window) => MonitorFromWindow(window, 1 /* MONITOR_DEFAULTTOPRIMARY */);

    // ── 看視窗自己畫的內容 ──
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo { public int Size, Width, Height; public short Planes, BitCount; public int Compression, ImageSize, PixelsPerMeterX, PixelsPerMeterY, ColorsUsed, ColorsImportant; }
    [DllImport("user32.dll")] static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out byte* bits, nint section, uint offset);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();

    /// <summary>把視窗裡的一塊複製到 pixels 開頭（BGRA，列與列之間沒有補齊）。被別的視窗蓋住也讀得到，和一般截圖軟體同一種做法。</summary>
    public static bool CopyWindow(nint window, PixelRect part, byte[] pixels)
    {
        // 系統一律從視窗左上角畫起，不能只要中間一塊；圖只開到需要的右下角，比整個視窗快三倍
        var info = new BitmapInfo { Size = sizeof(BitmapInfo), Width = part.Right, Height = -part.Bottom, Planes = 1, BitCount = 32 };
        nint dc = CreateCompatibleDC(0), bitmap = CreateDIBSection(dc, ref info, 0, out var bits, 0, 0);
        try
        {
            if (bitmap == 0 || SelectObject(dc, bitmap) == 0 || !PrintWindow(window, dc, 2 /* 連顯示卡畫的內容一起 */)) return false;
            GdiFlush();
            var line = part.Width * 4;
            for (var y = 0; y < part.Height; y++)
                new ReadOnlySpan<byte>(bits + ((part.Top + y) * part.Right + part.Left) * 4, line).CopyTo(pixels.AsSpan(y * line));
            return true;
        }
        finally
        {
            DeleteDC(dc);
            DeleteObject(bitmap);
        }
    }

    // ── 視窗變動的通知與快速鍵 ──
    public delegate void WinEventHandler(nint hook, uint what, nint window, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] public static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventHandler handler, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint window, int id);

    // ── 系統匣與選單 ──
    [StructLayout(LayoutKind.Sequential)]
    public struct NotifyIconData
    {
        public uint Size; public nint Window; public uint Id, Flags, Callback; public nint Icon;
        public fixed char Tip[128]; public uint State, StateMask; public fixed char Info[256]; public uint Version;
        public fixed char InfoTitle[64]; public uint InfoFlags; public Guid Guid; public nint BalloonIcon;
    }
    [DllImport("shell32.dll")] public static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] public static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool AppendMenuW(nint menu, uint flags, nint id, string? text);
    [DllImport("user32.dll")] public static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint reserved);
    [DllImport("user32.dll")] public static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] public static extern nint CreateIconFromResourceEx(byte[] data, int size, bool icon, uint version, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(nint icon);

    // ── 現在方不方便 ──
    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public int Size; public uint Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

    /// <summary>多久沒有人動滑鼠鍵盤。</summary>
    public static TimeSpan Away()
    {
        var info = new LastInput { Size = sizeof(LastInput) };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.Zero;
    }

    /// <summary>有程式佔滿整個螢幕：遊戲、影片、簡報。</summary>
    public static bool FullScreen() => SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;

    [ComImport, Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface INetworkCostManager { void GetCost(out uint cost, nint destination); }

    /// <summary>計量付費、漫遊或超過流量上限的網路。看不出來就當作不是。</summary>
    public static bool Metered()
    {
        try
        {
            var manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!)!;
            ((INetworkCostManager)manager).GetCost(out var cost, 0);
            Marshal.FinalReleaseComObject(manager);
            return (cost & 0x50006 /* 固定額度 | 依用量計費 | 超過上限 | 漫遊 */) != 0;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return false; }
    }

    // ── 行程 ──
    [StructLayout(LayoutKind.Sequential)]
    public struct PowerThrottling { public uint Version, ControlMask, StateMask; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryCounters
    {
        public uint Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, QuotaPeakPaged, QuotaPaged, QuotaPeakNonPaged, QuotaNonPaged, Pagefile, PeakPagefile, Private, PrivateWorkingSet;
        public ulong SharedCommit;
    }
    [DllImport("kernel32.dll")] public static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] public static extern bool SetProcessInformation(nint process, int kind, ref PowerThrottling value, int size);
    [DllImport("kernel32.dll")] public static extern bool SetProcessWorkingSetSize(nint process, nint min, nint max);
    [DllImport("kernel32.dll")] public static extern bool K32GetProcessMemoryInfo(nint process, ref MemoryCounters counters, uint size);
    [DllImport("kernel32.dll")] public static extern nint OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] public static extern bool AttachConsole(int processId);
}
