using System.Runtime.InteropServices;
using Frostline.Live;

namespace Frostline.App.Stream;

/// <summary>這台電腦現在開著哪些視窗。</summary>
static unsafe class Programs
{
    /// <summary>目前開著的視窗，最近用過的在前面；同一個程式的同一份只列一次，自己和系統外殼不列。</summary>
    public static List<OpenWindow> OpenWindows()
    {
        var all = Processes.Snapshot();
        HashSet<int> seen = [Environment.ProcessId]; // 直播視窗是自己的子行程，往上找到的也是自己
        List<OpenWindow> found = [];
        EnumWindows((window, _) =>
        {
            if (!Native.IsWindowVisible(window) || Title(window) is not { Length: > 0 } title || Native.IsCloaked(window)) return true;
            var style = Native.GetWindowLongPtrW(window, Native.GWL_EXSTYLE);
            if ((style & 0x40000 /* WS_EX_APPWINDOW */) == 0 && ((style & Native.WS_EX_TOOLWINDOW) != 0 || !IsInAltTab(window))) return true;

            Native.GetWindowThreadProcessId(window, out var owner);
            switch (Native.ClassName(window))
            {
                case "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow": return true;
                // 商店程式的外框是系統的，真正的程式在裡面
                case "ApplicationFrameWindow": owner = InnerProcess(window, owner); break;
            }
            var id = (int)owner;
            if (id <= 0 || !all.TryGetValue(id, out var program) || program.Name.Length == 0 || Processes.Same(program.Name, "ApplicationFrameHost")) return true;

            var root = Processes.Root(id, all);
            if (seen.Add(root)) found.Add(new(root, program.Name, title));
            return true;
        }, 0);
        return found;
    }

    static string Title(nint window)
    {
        var text = new char[GetWindowTextLengthW(window) + 1];
        return new string(text, 0, GetWindowTextW(window, text, text.Length)).Trim();
    }

    /// <summary>會不會出現在 Alt+Tab：一串互相擁有的視窗裡，只有最後作用的那一個會。</summary>
    static bool IsInAltTab(nint window)
    {
        var walk = GetAncestor(window, 3 /* GA_ROOTOWNER */);
        if (walk == 0) return true;
        for (var i = 0; i < 32; i++)
        {
            var last = GetLastActivePopup(walk);
            if (last == walk || Native.IsWindowVisible(last)) return last == window;
            walk = last;
        }
        return walk == window;
    }

    static uint InnerProcess(nint frame, uint host)
    {
        var found = 0u;
        EnumChildWindows(frame, (child, _) =>
        {
            Native.GetWindowThreadProcessId(child, out var id);
            if (id == 0 || id == host) return true;
            found = id;
            return false;
        }, 0);
        return found;
    }

    delegate bool WindowVisitor(nint window, nint data);

    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visitor, nint data);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint parent, WindowVisitor visitor, nint data);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint window, [Out] char[] text, int max);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint which);
    [DllImport("user32.dll")] static extern nint GetLastActivePopup(nint window);
}
