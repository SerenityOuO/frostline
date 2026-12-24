using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Frostline.Live;

/// <summary>這台電腦現在開著哪些程式。直播和剪片用它找要錄誰的聲音；只問 Windows 有哪些行程，不碰行程裡面。</summary>
public static unsafe class Processes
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
        finally { CloseHandle(snapshot); }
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
        finally { CloseHandle(handle); }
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

    /// <summary>往上找到同一個程式最上層的那一個。</summary>
    public static int Root(int process, Dictionary<int, (int Parent, string Name)> all)
    {
        HashSet<int> visited = []; // 行程編號會被重複使用，往上找有可能繞回來
        while (visited.Add(process) && all.TryGetValue(all[process].Parent, out var parent) && Same(parent.Name, all[process].Name)) process = all[process].Parent;
        return process;
    }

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
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
}
