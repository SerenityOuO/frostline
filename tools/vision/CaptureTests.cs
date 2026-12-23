// 比較三種截圖方法的成本，以及浮窗會不會被自己拍到。畫面只留在記憶體裡算平均值，不存檔、不輸出內容。
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Frostline.Vision;

public static class CaptureTests
{
    public static async Task Run(Context ctx)
    {
        int n = int.Parse(ctx.Arg("n", "60"));
        IntPtr monitor = MonitorFromPoint(0, 1);
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
        using var d3d = D3D.ForMonitor(monitor);
        Console.WriteLine($"主螢幕 {w}x{h}，HDR {(d3d.IsHdr ? "開" : "關")}（色彩空間 {d3d.ColorSpace}，每色 {d3d.BitsPerColor} 位元，最大亮度 {d3d.MaxLuminance:F0} nit）");
        var (px, py, pw, ph) = AugmentPanelProbe.ProbeArea(w, h);
        var (bx, by, bw, bh) = OcrTests.BandArea(w, h, 4);

        using (var grab = new ScreenGrabber())
        {
            grab.Grab(px, py, pw, ph);
            await Loop($"GDI 探測線 {pw}x{ph}", n, () => grab.Grab(px, py, pw, ph).Length);
            await Loop($"GDI 探測線＋分析", n, () => AugmentPanelProbe.Analyze(grab.Grab(px, py, pw, ph), pw, ph, px, w, h).CardCount);
            await Loop($"GDI 標題橫帶 {bw}x{bh}", n, () => grab.Grab(bx, by, bw, bh).Length);
            await Loop($"GDI 整張 {w}x{h}", Math.Min(n, 20), () => grab.Grab(0, 0, w, h).Length);
        }

        // DXGI Desktop Duplication：要一直佔著裝置，畫面有變才拿得到新的一格
        try
        {
            var open = new Meter();
            using var dup = d3d.Duplicate();
            var (openMs, openCpu) = open.Stop();
            Console.WriteLine($"DXGI 複製桌面：建立 {openMs:F1} ms（CPU {openCpu:F1}）");
            await Loop($"DXGI 探測線 {pw}x{ph}", n, () => dup.Grab(px, py, pw, ph));
            await Loop($"DXGI 標題橫帶 {bw}x{bh}", n, () => dup.Grab(bx, by, bw, bh));
        }
        catch (Exception e) { Console.WriteLine("DXGI 複製桌面失敗：" + e.Message); }

        // Windows.Graphics.Capture：沒有要求「免黃框」權限，螢幕邊緣會短暫出現黃框，所以只做五次
        try
        {
            var wall = new List<double>(); var cpu = new List<double>();
            for (int i = 0; i < 5; i++)
            {
                var m = new Meter();
                await d3d.CaptureOnceAsync(monitor, w, h, px, py, pw, ph);
                var (a, b) = m.Stop(); wall.Add(a); cpu.Add(b);
                await Task.Delay(200);
            }
            Console.WriteLine($"WGC 開啟→拿一格→關閉：耗時 {Stats.Summary(wall)} ms｜CPU {Stats.Summary(cpu)} ms");
            var (frames, ms, used) = await d3d.CaptureForAsync(monitor, w, h, TimeSpan.FromSeconds(3));
            Console.WriteLine($"WGC 一直開著 {ms / 1000:F1} 秒：收到 {frames} 格，CPU {used:F1} ms（單核 {100 * used / ms:F2}%）");
        }
        catch (Exception e) { Console.WriteLine("WGC 失敗：" + e.GetType().Name + " " + e.Message); }
    }

    /// <summary>每 50 毫秒做一次，模擬「偶爾截一次」而不是連續猛截。</summary>
    private static async Task Loop(string name, int n, Func<int> work)
    {
        var wall = new List<double>(); var cpu = new List<double>();
        for (int i = 0; i < n; i++)
        {
            var m = new Meter(); work(); var (a, b) = m.Stop();
            wall.Add(a); cpu.Add(b);
            await Task.Delay(50);
        }
        Console.WriteLine($"{name}：耗時 {Stats.Summary(wall)} ms｜CPU {Stats.Summary(cpu)} ms");
    }

    // ---- 浮窗會不會被拍到 ---------------------------------------------------------

    public static void Overlay(Context ctx)
    {
        var t = new Thread(OverlayThread); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
    }

    private static void OverlayThread()
    {
        // 底下：不透明的一般視窗，當作「遊戲畫面」；上面：和浮窗一樣的分層視窗
        var baseColor = Color.FromRgb(214, 220, 214); var topColor = Color.FromRgb(200, 30, 60);
        Window Make(Color c, bool layered)
        {
            var win = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                AllowsTransparency = layered, Left = 24, Top = 24, Width = 90, Height = 48, Background = new SolidColorBrush(c), Focusable = false,
            };
            win.SourceInitialized += (_, _) =>
            {
                IntPtr hwnd = new WindowInteropHelper(win).Handle;
                SetWindowLongPtr(hwnd, -20, GetWindowLongPtr(hwnd, -20) | 0x08000000 | 0x80 | (layered ? 0x20 : 0));   // 不搶焦點、不進工作列、滑鼠穿透
            };
            win.Show(); return win;
        }
        void Pump(int ms)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start(); System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        using var grab = new ScreenGrabber();
        string Read(Window win, bool layeredFlag)
        {
            var p = win.PointToScreen(new Point(45, 24));
            var px = grab.Grab((int)p.X, (int)p.Y, 1, 1, layeredFlag);
            return $"({px[2]},{px[1]},{px[0]})";
        }
        var bottom = Make(baseColor, false); Pump(400);
        Console.WriteLine($"一般視窗實際顏色 (214,220,214)，GDI 讀到 {Read(bottom, false)}");
        var top = Make(topColor, true); Pump(400);
        Console.WriteLine($"疊上分層浮窗 (200,30,60)：不帶 CAPTUREBLT 讀到 {Read(bottom, false)}；帶 CAPTUREBLT 讀到 {Read(bottom, true)}");
        IntPtr h = new WindowInteropHelper(top).Handle;
        bool ok = SetWindowDisplayAffinity(h, 0x11); Pump(400);
        Console.WriteLine($"浮窗設成「不給截圖」（{(ok ? "成功" : "失敗")}）：不帶 CAPTUREBLT 讀到 {Read(bottom, false)}；帶 CAPTUREBLT 讀到 {Read(bottom, true)}");
        top.Close(); bottom.Close();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Pt p, uint flags);
    private static IntPtr MonitorFromPoint(int v, uint flags) => MonitorFromPoint(new Pt { X = v, Y = v }, flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
}

/// <summary>只夠測試用的 Direct3D 11 包裝，直接呼叫函式表，不需要另外裝套件。</summary>
internal sealed class D3D : IDisposable
{
    private IntPtr _device, _context, _output, _staging;
    private int _sw, _sh; private uint _sf;
    public uint ColorSpace { get; private set; }
    public uint BitsPerColor { get; private set; }
    public float MaxLuminance { get; private set; }
    public bool IsHdr => ColorSpace == 12;   // DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020

    private static unsafe void** V(IntPtr p) => *(void***)p;
    private static void Release(ref IntPtr p) { if (p != IntPtr.Zero) Marshal.Release(p); p = IntPtr.Zero; }
    private static void Check(int hr, string what) { if (hr < 0) throw new COMException(what + $" 0x{hr:X8}", hr); }

    public static unsafe D3D ForMonitor(IntPtr monitor)
    {
        Guid iid = new("770aae78-f26f-4dba-a829-253c83d1b387");
        Check(CreateDXGIFactory1(ref iid, out IntPtr factory), "CreateDXGIFactory1");
        try
        {
            for (uint a = 0; ((delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)V(factory)[12])(factory, a, out IntPtr adapter) >= 0; a++)
            {
                for (uint o = 0; ((delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)V(adapter)[7])(adapter, o, out IntPtr output) >= 0; o++)
                {
                    byte* desc = stackalloc byte[160];
                    ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)V(output)[7])(output, desc);
                    if (*(IntPtr*)(desc + 88) != monitor) { Marshal.Release(output); continue; }
                    var d = new D3D { _output = output };
                    Guid six = new("068346e8-aaec-4b84-add7-137f513f77a1");
                    if (Marshal.QueryInterface(output, in six, out IntPtr o6) >= 0)
                    {
                        if (((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)V(o6)[27])(o6, desc) >= 0)
                        { d.BitsPerColor = *(uint*)(desc + 96); d.ColorSpace = *(uint*)(desc + 100); d.MaxLuminance = *(float*)(desc + 140); }
                        Marshal.Release(o6);
                    }
                    Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out d._device, out _, out d._context), "D3D11CreateDevice");
                    Marshal.Release(adapter);
                    return d;
                }
                Marshal.Release(adapter);
            }
        }
        finally { Marshal.Release(factory); }
        throw new InvalidOperationException("找不到主螢幕的顯示輸出");
    }

    /// <summary>從 GPU 貼圖抄一小塊回記憶體，回傳抄了幾個位元組。</summary>
    private unsafe int ReadBack(IntPtr texture, int x, int y, int w, int h)
    {
        uint* desc = stackalloc uint[11];
        ((delegate* unmanaged[Stdcall]<IntPtr, uint*, void>)V(texture)[10])(texture, desc);
        uint format = desc[4];
        if (_staging == IntPtr.Zero || _sw != w || _sh != h || _sf != format)
        {
            Release(ref _staging);
            uint* t = stackalloc uint[11] { (uint)w, (uint)h, 1, 1, format, 1, 0, 3, 0, 0x20000, 0 };
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr, out IntPtr, int>)V(_device)[5])(_device, t, IntPtr.Zero, out _staging), "CreateTexture2D");
            (_sw, _sh, _sf) = (w, h, format);
        }
        uint* box = stackalloc uint[6] { (uint)x, (uint)y, 0, (uint)(x + w), (uint)(y + h), 1 };
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, uint*, void>)V(_context)[46])(_context, _staging, 0, 0, 0, 0, texture, 0, box);
        byte* map = stackalloc byte[16];
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, byte*, int>)V(_context)[14])(_context, _staging, 0, 1, 0, map), "Map");
        byte* data = *(byte**)map; int pitch = *(int*)(map + 8), bytes = 0; long sum = 0;
        int bpp = format == 10 ? 8 : 4;
        for (int r = 0; r < h; r++) { byte* row = data + r * pitch; for (int c = 0; c < w * bpp; c += 4) sum += row[c]; bytes += w * bpp; }
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)V(_context)[15])(_context, _staging, 0);
        return sum == long.MinValue ? 0 : bytes;
    }

    public unsafe Duplication Duplicate()
    {
        Guid one = new("00cddea8-939b-4b83-a340-a685226666cc");
        Check(Marshal.QueryInterface(_output, in one, out IntPtr o1), "IDXGIOutput1");
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)V(o1)[22])(o1, _device, out IntPtr dup);
        Marshal.Release(o1);
        Check(hr, "DuplicateOutput");
        return new Duplication(this, dup);
    }

    public sealed class Duplication(D3D owner, IntPtr dup) : IDisposable
    {
        private IntPtr _dup = dup;
        /// <summary>等下一格（最多 100 毫秒；桌面靜止時會等到逾時）。</summary>
        public unsafe int Grab(int x, int y, int w, int h)
        {
            byte* info = stackalloc byte[64];
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, byte*, out IntPtr, int>)V(_dup)[8])(_dup, 100, info, out IntPtr res);
            if (hr == unchecked((int)0x887A0027)) return 0;
            Check(hr, "AcquireNextFrame");
            Guid tex = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            Check(Marshal.QueryInterface(res, in tex, out IntPtr texture), "ID3D11Texture2D");
            int bytes = owner.ReadBack(texture, x, y, w, h);
            Marshal.Release(texture); Marshal.Release(res);
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)V(_dup)[14])(_dup);
            return bytes;
        }
        public void Dispose() => Release(ref _dup);
    }

    // ---- Windows.Graphics.Capture ----

    private IDirect3DDevice WinRtDevice()
    {
        Guid dxgi = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        Check(Marshal.QueryInterface(_device, in dxgi, out IntPtr dev), "IDXGIDevice");
        Check(CreateDirect3D11DeviceFromDXGIDevice(dev, out IntPtr insp), "CreateDirect3D11DeviceFromDXGIDevice");
        Marshal.Release(dev);
        try { return MarshalInterface<IDirect3DDevice>.FromAbi(insp); } finally { Marshal.Release(insp); }
    }

    private static unsafe IntPtr TextureOf(IDirect3DSurface surface)
    {
        using var access = ((IWinRTObject)surface).NativeObject.As(new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"));
        IntPtr p = access.ThisPtr;
        Guid tex = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, out IntPtr, int>)V(p)[3])(p, &tex, out IntPtr texture), "GetInterface");
        return texture;
    }

    public async Task CaptureOnceAsync(IntPtr monitor, int sw, int sh, int x, int y, int w, int h)
    {
        var item = GraphicsCaptureItem.TryCreateFromDisplayId(new DisplayId { Value = (ulong)monitor }) ?? throw new InvalidOperationException("無法建立擷取來源");
        using var device = WinRtDevice();
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, new SizeInt32 { Width = sw, Height = sh });
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        var got = new TaskCompletionSource<Direct3D11CaptureFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        pool.FrameArrived += (p, _) => got.TrySetResult(p.TryGetNextFrame());
        session.StartCapture();
        await Task.WhenAny(got.Task, Task.Delay(2000));
        if (!got.Task.IsCompleted) throw new TimeoutException("兩秒內沒有畫面");
        using var frame = await got.Task;
        if (frame is null) return;
        IntPtr t = TextureOf(frame.Surface);
        ReadBack(t, x, y, w, h); Marshal.Release(t);
    }

    public async Task<(int Frames, double Ms, double Cpu)> CaptureForAsync(IntPtr monitor, int sw, int sh, TimeSpan time)
    {
        var item = GraphicsCaptureItem.TryCreateFromDisplayId(new DisplayId { Value = (ulong)monitor })!;
        using var device = WinRtDevice();
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, new SizeInt32 { Width = sw, Height = sh });
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        int frames = 0;
        pool.FrameArrived += (p, _) => { using var f = p.TryGetNextFrame(); if (f is not null) Interlocked.Increment(ref frames); };
        var m = new Meter();
        session.StartCapture();
        await Task.Delay(time);
        var (ms, cpu) = m.Stop();
        return (frames, ms, cpu);
    }

    public void Dispose() { Release(ref _staging); Release(ref _context); Release(ref _device); Release(ref _output); }

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr inspectable);
}
