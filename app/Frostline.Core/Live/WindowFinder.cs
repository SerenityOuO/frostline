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

    /// <summary>這個視窗是不是在最前面。不在的話看不到它的畫面。</summary>
    public static bool IsFront(nint window) => GetForegroundWindow() == window;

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
}
