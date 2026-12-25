using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Frostline.Client;

namespace Frostline.Tests;

/// <summary>
/// 接受按鈕：比對畫面、找視窗、送點擊。視窗全是測試自己開的，用自己的類別名稱、放在螢幕外、不搶焦點，
/// 不會找到使用者正開著的客戶端，也不動滑鼠。
/// </summary>
public static unsafe class AcceptTests
{
    const string Kind = "FrostlineTestClient", Page = "Chrome_RenderWidgetHostHWND";
    static readonly string Title = $"霜線測試 {Environment.ProcessId}"; // 分成幾份同時跑時，才不會看到別份開的視窗

    // ───────────── 比對 ─────────────

    static readonly byte[] Template = ReadTemplate();
    static byte[] ReadTemplate()
    {
        using var stream = typeof(AcceptButton).Assembly.GetManifestResourceStream("accept.bin")!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>範本是灰階，三個顏色填一樣的值；darken 模擬畫面整個變暗。</summary>
    static byte[] Picture(double darken = 1)
    {
        var pixels = new byte[Template.Length * 4];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(Template[i / 4] * darken);
        return pixels;
    }

    static double Like(byte[] bgra, int width, int height) { fixed (byte* p = bgra) return AcceptButton.Similarity(p, width, height, width * 4); }

    [Test("接受按鈕比對：範本本身是 1；按下後的實拍仍然很像，所以要靠客戶端確認；其他畫面都不像")]
    public static void Compare()
    {
        var same = Like(Picture(), 100, 50);
        var dim = Like(Picture(.6), 100, 50);

        using var file = File.OpenRead(Fixtures.Path("accept/pressed.png"));
        var shot = new FormatConvertedBitmap(BitmapFrame.Create(file, default, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        var bgra = new byte[shot.PixelWidth * shot.PixelHeight * 4];
        shot.CopyPixels(bgra, shot.PixelWidth * 4, 0);
        var pressed = Like(bgra, shot.PixelWidth, shot.PixelHeight);

        var black = Like(new byte[400 * 200 * 4], 400, 200);
        var white = new byte[400 * 200 * 4];
        Array.Fill(white, (byte)255);
        var blank = Like(white, 400, 200);
        var noise = new byte[400 * 200 * 4];
        new Random(1).NextBytes(noise);
        var random = Like(noise, 400, 200);
        var upside = Picture();
        Array.Reverse(upside);
        var turned = Like(upside, 100, 50);
        Console.WriteLine($"    相似度：範本 {same:0.0000}、變暗的範本 {dim:0.0000}、按下後實拍 {pressed:0.0000}（{shot.PixelWidth}×{shot.PixelHeight}）、全黑 {black:0.0000}、全白 {blank:0.0000}、雜訊 {random:0.0000}、倒過來的範本 {turned:0.0000}");

        Check.Near(1, same, 1e-6, "範本");
        Check.True(dim > .99, "整體變暗不影響");
        Check.Near(.9145, pressed, .0005, "和原程式算出來的一樣");
        foreach (var other in new[] { black, blank, random, turned }) Check.True(other < .5, $"不是按鈕的畫面 {other:0.0000}");
    }

    // ───────────── 視窗與點擊 ─────────────

    static byte[]? shown; // 假客戶端現在畫的內容；null 是沒有按鈕
    static readonly List<(uint Message, nint Button, int X, int Y)> Clicks = [];
    static readonly Lazy<bool> Registered = new(() => Register(Kind) & Register(Page));

    static bool Register(string name)
    {
        fixed (char* text = name)
        {
            var kind = new WindowClass { Procedure = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&OnMessage, Name = text };
            return RegisterClassW(ref kind) != 0;
        }
    }

    [UnmanagedCallersOnly]
    static nint OnMessage(nint window, uint message, nint w, nint l)
    {
        if (message is >= 0x200 and <= 0x202) Clicks.Add((message, w, (short)(l & 0xFFFF), (short)(l >> 16 & 0xFFFF)));
        if (message != 0x0F /* 重畫 */) return DefWindowProcW(window, message, w, l);
        PaintInfo paint;
        var dc = BeginPaint(window, &paint);
        // 畫面子視窗比外框往右 8、往下 30，內容用外框的座標畫：1280×720 時按鈕那一塊是 (549,530)～(731,622)
        PatBlt(dc, 0, 0, 4000, 3000, 0x42 /* 全黑 */);
        if (shown is not null && GetParent(window) != 0) // 外框不畫，才不會抓到子視窗還沒蓋上去的樣子
            fixed (byte* pixels = shown)
            {
                var info = new BitmapInfo { Size = 40, Width = 100, Height = -50, Planes = 1, BitCount = 32 };
                StretchDIBits(dc, 549 - 8, 530 - 30, 731 - 549, 622 - 530, 0, 0, 100, 50, pixels, &info, 0, 0x00CC0020);
            }
        EndPaint(window, &paint);
        return 0;
    }

    /// <summary>1280×720 的假客戶端，裡面有一個顯示畫面的子視窗。</summary>
    static nint Open(bool visible = true, int width = 1280, int height = 720)
    {
        Check.True(Registered.Value, "註冊測試視窗");
        var window = CreateWindowExW(0x08000080 /* 不搶焦點、不上工作列 */, Kind, Title, unchecked((int)0x80000000), -9000, -8000, width, height, 0, 0, 0, 0);
        Check.True(window != 0);
        if (!visible) return window;
        CreateWindowExW(0, Page, "", 0x50000000, 8, 30, width - 16, height - 38, window, 0, 0, 0);
        ShowWindow(window, 4 /* 顯示但不取得焦點 */);
        Redraw(window);
        return window;
    }

    static void Redraw(nint window) => RedrawWindow(window, 0, 0, 0x185 /* 連子視窗立刻重畫 */);

    /// <summary>剛換的畫面要等系統合成好才抓得到，和正式流程一樣沒看到就再看。</summary>
    static string? PressSoon(AcceptButton button)
    {
        string? problem = null;
        for (var tries = 0; tries < 20 && (problem = button.Look()) is not null; tries++) Thread.Sleep(50);
        Check.Equal(0, Received().Count, "只看的時候不可以送點擊");
        return problem ?? button.Press();
    }

    static List<(uint, nint, int, int)> Received()
    {
        Message message;
        while (PeekMessageW(&message, 0, 0, 0, 1) != 0) DispatchMessageW(&message);
        var got = Clicks.ToList();
        Clicks.Clear();
        return got;
    }

    /// <summary>視窗用實際像素開，之後切回測試程式自己的模式，才驗得到座標換算與還原。</summary>
    static void AtRealPixels(Action<AcceptButton> run)
    {
        var before = SetThreadDpiAwarenessContext(-4);
        try { run(new(Kind, Title)); }
        finally { SetThreadDpiAwarenessContext(before); }
    }

    [Test("接受按鈕：找視窗時跳過同類別、看不見的小視窗")]
    public static void FindClient() => AtRealPixels(button =>
    {
        Check.Equal("找不到客戶端視窗", button.Look());
        Check.Equal("找不到客戶端視窗", button.Press());
        nint real = 0, small = Open(visible: false, 232, 64);
        try
        {
            Check.Equal(0, button.Find(), "只有看不見的那個");
            real = Open();
            var another = Open(visible: false, 232, 64); // 後開的會先被找到
            Check.Equal(real, button.Find());
            DestroyWindow(another);
        }
        finally { DestroyWindow(small); DestroyWindow(real); }
    });

    [Test("接受按鈕：看的時候不送點擊，按的時候送到正確座標；縮小時都不送")]
    public static void PressTestWindow() => AtRealPixels(button =>
    {
        shown = null;
        var window = Open();
        try
        {
            Received();
            Check.Equal("看不到接受按鈕", button.Look());

            shown = Picture();
            Redraw(window);
            // 以 1280×720 算：按鈕中心在外框的 (639,554)，扣掉子視窗的位置是 (631,524)
            (uint, nint, int, int)[] want = [(0x200, 0, 631, 524), (0x201, 1, 631, 524), (0x202, 0, 631, 524)];
            foreach (var mode in new nint[] { -4, -1 /* 不理會螢幕縮放的執行緒 */ })
            {
                SetThreadDpiAwarenessContext(mode);
                Check.Equal(null, PressSoon(button));
                Check.True(AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), mode) != 0, "執行緒的縮放模式要還原");
                SetThreadDpiAwarenessContext(-4);
                var got = Received();
                Check.True(got.SequenceEqual(want), $"模式 {mode} 收到 {string.Join('、', got)}");
                Check.True(GetForegroundWindow() != window, "不可以搶焦點");
            }

            ShowWindow(window, 7 /* 縮小但不取得焦點 */);
            Check.Equal("客戶端縮小著", button.Look());
            Check.Equal("客戶端縮小著", button.Press());
            Check.Equal(0, Received().Count, "縮小時不送點擊");
        }
        finally { DestroyWindow(window); }
    });

    [StructLayout(LayoutKind.Sequential)]
    struct WindowClass { public uint Style; public nint Procedure; public int ClassExtra, WindowExtra; public nint Instance, Icon, Cursor, Background; public char* Menu, Name; }
    struct BitmapInfo { public int Size, Width, Height; public short Planes, BitCount; public fixed int Rest[7]; }
    struct PaintInfo { public nint Dc; public int Erase, Left, Top, Right, Bottom, Restore, Update; public fixed byte Reserved[32]; }
    struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; }
    [DllImport("user32")] static extern ushort RegisterClassW(ref WindowClass kind);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(int ex, string kind, string title, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint extra);
    [DllImport("user32")] static extern bool DestroyWindow(nint window);
    [DllImport("user32")] static extern nint GetParent(nint window);
    [DllImport("user32")] static extern bool ShowWindow(nint window, int how);
    [DllImport("user32")] static extern bool RedrawWindow(nint window, nint area, nint region, uint flags);
    [DllImport("user32")] static extern nint DefWindowProcW(nint window, uint message, nint w, nint l);
    [DllImport("user32")] static extern nint BeginPaint(nint window, PaintInfo* paint);
    [DllImport("user32")] static extern bool EndPaint(nint window, PaintInfo* paint);
    [DllImport("user32")] static extern int PeekMessageW(Message* message, nint window, uint first, uint last, uint remove);
    [DllImport("user32")] static extern nint DispatchMessageW(Message* message);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32")] static extern nint GetThreadDpiAwarenessContext();
    [DllImport("user32")] static extern int AreDpiAwarenessContextsEqual(nint a, nint b);
    [DllImport("gdi32")] static extern bool PatBlt(nint dc, int x, int y, int width, int height, uint operation);
    [DllImport("gdi32")] static extern int StretchDIBits(nint dc, int x, int y, int width, int height, int fromX, int fromY, int fromWidth, int fromHeight, byte* pixels, BitmapInfo* info, uint usage, uint operation);
}
