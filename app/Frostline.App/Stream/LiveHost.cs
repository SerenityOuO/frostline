using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Frostline.App.Stream;

/// <summary>直播停下來的原因，由直播行程寫到標準輸出。Error 給使用者看，Detail 寫進紀錄。</summary>
sealed record LiveReport(string Error, string Detail);

/// <summary>
/// 直播行程（Frostline.exe --live）：把主螢幕縮成 1280×720 畫在一個看不到的視窗，給 Discord 分享。
/// Discord 免費版上限就是 720p，來源剛好這麼大，它就不用自己縮。使用者的螢幕完全不受影響。
/// 標準輸入每一行是「要帶的聲音」整份清單；標準輸入關閉就自己結束。
/// </summary>
static unsafe class LiveHost
{
    public const int Width = 1280, Height = 720;
    const int RestoreMessage = Native.WM_APP;

    static readonly Dictionary<LiveSound, LiveAudio> sounds = [];
    static nint window;
    static Thread? render;
    static volatile bool stopping, screensChanged;
    static LiveReport? failure;

    public static int Run()
    {
        try
        {
            KeepFullSpeed();
            Open();
            new Thread(FollowParent) { IsBackground = true }.Start();
            while (GetMessageW(out var message, 0, 0, 0) > 0) DispatchMessageW(message);
            SetSounds([]);
        }
        catch (Exception e) { failure = Describe(e); }
        if (failure is null) return 0;
        using var output = Console.OpenStandardOutput();
        output.Write(JsonSerializer.SerializeToUtf8Bytes(failure));
        return 1;
    }

    static LiveReport Describe(Exception e) => e is LiveFailure known ? new(known.Message, known.Detail)
        : new("直播出了狀況，先停下來了。再開一次通常就會好。", $"{e.GetType().Name}：{e.Message}");

    /// <summary>霜線在對局中會降優先權，這時開直播會一起被降下來；視窗又整個看不到，系統會當成可以省電的程式。兩個都要講明不要。</summary>
    static void KeepFullSpeed()
    {
        using var me = Process.GetCurrentProcess();
        me.PriorityClass = ProcessPriorityClass.Normal;
        const uint speed = 1, timer = 4; // 不省電、不理會畫面被蓋住就放慢計時器的規則
        var throttling = new Native.PowerThrottling { Version = 1, ControlMask = speed | timer };
        Native.SetProcessInformation(me.Handle, 4 /* ProcessPowerThrottling */, ref throttling, sizeof(Native.PowerThrottling));
    }

    /// <summary>主程式要求停止、結束或當掉時標準輸入都會關閉，直播不可以自己留下來。</summary>
    static void FollowParent()
    {
        using var input = new StreamReader(Console.OpenStandardInput());
        try { while (input.ReadLine() is { } line) SetSounds(JsonSerializer.Deserialize<LiveSound[]>(line)!); }
        catch (IOException) { }
        PostMessageW(window, Native.WM_CLOSE, 0, 0);
        Thread.Sleep(5000);
        Process.GetCurrentProcess().Kill(); // 顯示卡卡住、關不掉
    }

    static void SetSounds(LiveSound[] wanted)
    {
        lock (sounds)
        {
            foreach (var gone in sounds.Keys.Except(wanted).ToList())
                if (sounds.Remove(gone, out var audio)) audio.Stop();
            foreach (var sound in wanted)
                if (!sounds.ContainsKey(sound)) sounds[sound] = new(sound);
        }
    }

    // ── 視窗 ──

    static void Open()
    {
        var module = GetModuleHandleW(null);
        fixed (char* name = "FrostlineLive")
        {
            var kind = new WindowClass { Size = (uint)sizeof(WindowClass), Handler = &Handle, Module = module, Icon = LoadIconW(module, 32512 /* exe 的圖示 */), Name = name };
            RegisterClassExW(&kind);
        }
        // 無邊框：Discord 抓到的就是整張 720p，不會多出標題列。要算進工作列，Discord 的清單才會列出來
        window = CreateWindowExW(0x40000 /* WS_EX_APPWINDOW */, "FrostlineLive", LiveStream.WindowTitle, 0x80000000 /* WS_POPUP */, 0, 0, Width, Height, 0, 0, module, 0);
        if (window == 0) throw new LiveFailure("直播視窗打不開，再開一次試試。", $"建立視窗失敗（{Marshal.GetLastWin32Error()}）");
        Native.SetDwm(window, Native.DwmOption.CornerStyle, 1); // Windows 11 不要圓角，四個角才不會缺
        Place();
        ShowWindow(window, 4 /* SW_SHOWNOACTIVATE */);
        render = new(Render) { IsBackground = true };
        render.Start();
    }

    /// <summary>
    /// 放在所有螢幕最右下角的外側（只重疊工作列底下 8 像素）並壓在最底層：
    /// 使用者看不到，Discord 仍會列在「應用程式」而且抓得到完整的 1280×720。
    /// </summary>
    static void Place()
    {
        if (Screens() is not { Count: > 0 } screens) return; // 螢幕全都關掉的那一刻，等回來時會再通知
        var corner = screens.MaxBy(r => (r.Right, r.Bottom));
        Native.SetWindowPos(window, Bottommost, corner.Right - 8, corner.Bottom - 8, Width, Height, Native.SWP_NOACTIVATE);
    }

    static List<PixelRect> Screens()
    {
        List<PixelRect> found = [];
        EnumDisplayMonitors(0, 0, (nint _, nint _, ref PixelRect rect, nint _) => { found.Add(rect); return true; }, 0);
        return found;
    }

    const nint Bottommost = 1;

    [UnmanagedCallersOnly]
    static nint Handle(nint hwnd, int message, nint w, nint l)
    {
        switch (message)
        {
            case Native.WM_WINDOWPOSCHANGING:
                var position = (Native.WindowPos*)l;
                position->After = Bottommost;
                position->Flags &= ~Native.SWP_NOZORDER;
                break;
            case 0x14 /* WM_ERASEBKGND */: return 1;
            case 0x05 /* WM_SIZE */ when w == 1 /* 縮到工作列 */: PostMessageW(hwnd, RestoreMessage, 0, 0); break; // 縮著的時候直播會停住
            case RestoreMessage: ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */); return 0;
            case 0x7E /* WM_DISPLAYCHANGE */: Place(); screensChanged = true; break;
            case Native.WM_CLOSE:
                stopping = true;
                render?.Join(2000);
                DestroyWindow(hwnd);
                return 0;
            case 0x02 /* WM_DESTROY */: PostQuitMessage(0); return 0;
        }
        return Native.DefWindowProcW(hwnd, message, w, l);
    }

    static void Render()
    {
        var running = false;
        while (!stopping)
            try
            {
                using var scaler = new ScreenScaler(window, Width, Height);
                running = true;
                scaler.Run(() => stopping || screensChanged && !(screensChanged = false) && scaler.IsStale());
            }
            catch (NoScreen) when (running) { Thread.Sleep(500); } // 螢幕全拔掉或正在切換，等它回來
            catch (Exception e)
            {
                if (stopping) return;
                failure = Describe(e);
                PostMessageW(window, Native.WM_CLOSE, 0, 0);
                return;
            }
    }

    delegate bool ScreenVisitor(nint monitor, nint dc, ref PixelRect rect, nint data);

    [StructLayout(LayoutKind.Sequential)]
    struct WindowClass
    {
        public uint Size, Style;
        public delegate* unmanaged<nint, int, nint, nint, nint> Handler;
        public int ClassExtra, WindowExtra;
        public nint Module, Icon, Cursor, Background;
        public char* Menu, Name;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public PixelPoint Point; public uint Private; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")] static extern nint LoadIconW(nint module, nint id);
    [DllImport("user32.dll")] static extern ushort RegisterClassExW(WindowClass* kind);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateWindowExW(uint extended, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint data);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int how);
    [DllImport("user32.dll")] static extern int GetMessageW(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] static extern nint DispatchMessageW(in Message message);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint window, int message, nint w, nint l);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc, nint clip, ScreenVisitor visitor, nint data);
}
