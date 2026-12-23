using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Frostline.App.Stream;

/// <summary>這台電腦現在開著哪些程式和視窗。</summary>
static unsafe class Programs
{
    /// <summary>某一刻的全部行程：編號 → 上一層是誰、叫什麼（不含 .exe）。</summary>
    public static Dictionary<int, (int Parent, string Name)> Snapshot()
    {
        var all = new Dictionary<int, (int, string)>();
        var snapshot = CreateToolhelp32Snapshot(2 /* 行程 */, 0);
        if (snapshot is 0 or -1) return all;
        try
        {
            var entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
            for (var more = Process32FirstW(snapshot, &entry); more; more = Process32NextW(snapshot, &entry))
                all[(int)entry.Id] = ((int)entry.Parent, Path.GetFileNameWithoutExtension(new string(entry.File)));
        }
        finally { Native.CloseHandle(snapshot); }
        return all;
    }

    public static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    public static bool IsRunning(string name) => Snapshot().Values.Any(p => Same(p.Name, name));

    public static bool IsAlive(int process)
    {
        if (process <= 0) return false;
        var handle = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, process);
        if (handle == 0) return Marshal.GetLastWin32Error() == 5 /* 沒有權限，但它在 */ && Snapshot().ContainsKey(process);
        try { return GetExitCodeProcess(handle, out var code) && code == 259 /* STILL_ACTIVE */; }
        finally { Native.CloseHandle(handle); }
    }

    /// <summary>Chrome 這類程式的聲音由子程序發出，所以找最上層的那一個，連同底下全部一起抓。</summary>
    public static int FindRoot(string name)
    {
        var all = Snapshot();
        var roots = all.Where(p => Same(p.Value.Name, name) && !(all.TryGetValue(p.Value.Parent, out var parent) && Same(parent.Name, name))).Select(p => p.Key).ToList();
        return roots.Find(HasWindow) is > 0 and var shown ? shown : roots.FirstOrDefault();
    }

    static bool HasWindow(int process)
    {
        try { using var p = Process.GetProcessById(process); return p.MainWindowHandle != 0; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return false; } // 剛好結束了
    }

    /// <summary>這個行程和它底下的全部。</summary>
    public static HashSet<int> Tree(int root, Dictionary<int, (int Parent, string Name)> all)
    {
        var children = all.ToLookup(p => p.Value.Parent, p => p.Key);
        HashSet<int> tree = [root];
        var waiting = new Queue<int>(tree);
        while (waiting.TryDequeue(out var id))
            foreach (var child in children[id])
                if (tree.Add(child)) waiting.Enqueue(child);
        return tree;
    }

    /// <summary>目前開著的視窗，最近用過的在前面；同一個程式的同一份只列一次，自己和系統外殼不列。</summary>
    public static List<OpenWindow> OpenWindows()
    {
        var all = Snapshot();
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
            if (id <= 0 || !all.TryGetValue(id, out var program) || program.Name.Length == 0 || Same(program.Name, "ApplicationFrameHost")) return true;

            var root = Root(id, all);
            if (seen.Add(root)) found.Add(new(root, program.Name, title));
            return true;
        }, 0);
        return found;
    }

    /// <summary>往上找到同一個程式最上層的那一個。</summary>
    internal static int Root(int process, Dictionary<int, (int Parent, string Name)> all)
    {
        HashSet<int> visited = []; // 行程編號會被重複使用，往上找有可能繞回來
        while (visited.Add(process) && all.TryGetValue(all[process].Parent, out var parent) && Same(parent.Name, all[process].Name)) process = all[process].Parent;
        return process;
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

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        public fixed char File[260];
    }

    [DllImport("kernel32.dll")] static extern nint CreateToolhelp32Snapshot(uint what, uint process);
    [DllImport("kernel32.dll")] static extern bool Process32FirstW(nint snapshot, ProcessEntry* entry);
    [DllImport("kernel32.dll")] static extern bool Process32NextW(nint snapshot, ProcessEntry* entry);
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint OpenProcess(uint access, bool inherit, int process);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(nint process, out uint code);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visitor, nint data);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint parent, WindowVisitor visitor, nint data);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint window, [Out] char[] text, int max);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint which);
    [DllImport("user32.dll")] static extern nint GetLastActivePopup(nint window);
}
