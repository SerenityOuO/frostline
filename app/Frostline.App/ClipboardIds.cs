using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Frostline.Client;

namespace Frostline.App;

/// <summary>複製到英雄聯盟的 ID 時，把剪貼簿裡的字換成乾淨的格式。看到的內容不留存，也不寫進紀錄檔。</summary>
sealed unsafe class ClipboardIds : IDisposable
{
    const int WM_CLIPBOARDUPDATE = 0x31D, MaxTries = 10;
    const uint CF_UNICODETEXT = 13, GMEM_MOVEABLE = 2;
    const nuint MaxBytes = 16 * 1024; // 比 RiotId 收的最長文字還大得多；超過就不可能是 ID，連讀都不用讀

    readonly ISettingsStore settings;
    readonly HwndSource window = new(new HwndSourceParameters("霜線剪貼簿") { ParentWindow = -3 /* HWND_MESSAGE */, WindowStyle = 0, Width = 0, Height = 0 });
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    int tries;

    public ClipboardIds(ISettingsStore settings)
    {
        this.settings = settings;
        timer.Tick += (_, _) => Process();
        window.AddHook(OnMessage);
        if (!AddClipboardFormatListener(window.Handle)) Log.Warn("剪貼簿監聽失敗，自動轉換 ID 不會動作");
    }

    nint OnMessage(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        if (message != WM_CLIPBOARDUPDATE || !settings.Current.ConvertId) return 0;
        // 稍等一下再讀，讓來源程式先放開剪貼簿
        tries = 0;
        timer.Stop();
        timer.Start();
        return 0;
    }

    void Process()
    {
        timer.Stop();
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return;
        if (!OwnerAnswers() || !OpenClipboard(window.Handle))
        {
            if (++tries < MaxTries) timer.Start(); // 正被別的程式占用，或來源還在忙，稍後再試
            return;
        }
        // 讀和寫在同一次開啟裡做完，中間不會有別人放進新的東西又被蓋掉
        try { if (Read() is { } text && RiotId.Convert(text, settings.Current.IdTwoLines) is { } result) Write(result); }
        finally { CloseClipboard(); }
    }

    /// <summary>有些程式複製時只先登記，等別人要才給內容；它當掉的話，一讀就卡住 30 秒，浮窗和選單都不會動。所以先確定它會回應。</summary>
    static bool OwnerAnswers() => GetClipboardOwner() is var owner
        && (owner == 0 || SendMessageTimeoutW(owner, 0 /* WM_NULL */, 0, 0, 2 /* SMTO_ABORTIFHUNG */, 50, out _) != 0);

    static string? Read()
    {
        var memory = GetClipboardData(CF_UNICODETEXT);
        if (memory == 0 || GlobalSize(memory) is var size && size > MaxBytes) return null;
        var start = (char*)GlobalLock(memory);
        if (start is null) return null;
        try
        {
            var text = new ReadOnlySpan<char>(start, (int)size / sizeof(char));
            return new(text.IndexOf('\0') is >= 0 and var end ? text[..end] : text);
        }
        finally { GlobalUnlock(memory); }
    }

    /// <summary>只放 Unicode 純文字，和一般程式複製文字時相同。</summary>
    static void Write(string text)
    {
        var memory = GlobalAlloc(GMEM_MOVEABLE, (nuint)(text.Length + 1) * sizeof(char));
        if (memory == 0) return;
        var room = new Span<char>(GlobalLock(memory), text.Length + 1);
        text.CopyTo(room);
        room[^1] = '\0';
        GlobalUnlock(memory);
        // 放成功之後，這塊記憶體就歸系統管
        if (!EmptyClipboard() || SetClipboardData(CF_UNICODETEXT, memory) == 0) GlobalFree(memory);
    }

    public void Dispose()
    {
        timer.Stop();
        RemoveClipboardFormatListener(window.Handle);
        window.Dispose();
    }

    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(nint window);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(nint window);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] static extern nint SendMessageTimeoutW(nint window, int message, nint w, nint l, uint flags, uint milliseconds, out nint result);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll")] static extern void* GlobalLock(nint memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] static extern nint GlobalFree(nint memory);
}
