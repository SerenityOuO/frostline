using System.Runtime.InteropServices;

namespace Frostline.Client;

/// <summary>客戶端「找到對局」畫面上的接受按鈕。分出來是為了測試時可以換成假的按鈕。</summary>
internal interface IAcceptButton
{
    /// <summary>看得到按鈕回 null，看不到就回原因。客戶端卡住時，要等它恢復才會回來。</summary>
    string? Look();
    /// <summary>按一下，不再看畫面。按了回 null，沒按就回原因。</summary>
    string? Press();
}

/// <summary>
/// 請客戶端把自己的視窗畫一張出來，看按鈕那一塊和範本像不像；按的時候把點擊直接送進客戶端。
/// 不移動滑鼠、不搶焦點，被別的視窗蓋住也能按。位置、範本與數值都來自使用者自己的「LOL_ID轉換」，已經用在真的配對上，不要改。
/// </summary>
internal sealed unsafe partial class AcceptButton(string kind = "RCLIENT", string title = "League of Legends") : IAcceptButton
{
    const double Threshold = 0.85;          // 真實配對畫面 0.89 以上，其他畫面 0.4 以下
    const int Columns = 100, Rows = 50;     // 比對用的縮圖大小

    static readonly byte[] Template = LoadTemplate();

    static byte[] LoadTemplate()
    {
        using var stream = typeof(AcceptButton).Assembly.GetManifestResourceStream("accept.bin")!;
        var bytes = new byte[Columns * Rows];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public string? Look() => AtClient((window, area) => Likeness(window, area.Width, area.Height) < Threshold ? "看不到接受按鈕" : null);

    public string? Press() => AtClient((window, area) => Click(window, area.Left + (int)(area.Width * 0.4993), area.Top + (int)(area.Height * 0.7695)));

    string? AtClient(Func<nint, Rect, string?> work)
    {
        // 螢幕有縮放時，要用實際像素座標才會準。客戶端自己也是每個螢幕各自縮放，量到的大小和它畫出來的才會一樣。
        // 執行緒是共用的，用完要還原
        var before = SetThreadDpiAwarenessContext(-4);
        try
        {
            var window = Find();
            if (window == 0) return "找不到客戶端視窗";
            if (IsIconic(window) != 0) return "客戶端縮小著"; // 配對到時會自己跳出來
            Rect area;
            if (GetWindowRect(window, &area) == 0) return "找不到客戶端視窗";
            return area.Width < 600 || area.Height < 300 ? "看不到接受按鈕" : work(window, area);
        }
        finally { SetThreadDpiAwarenessContext(before); }
    }

    /// <summary>客戶端還有一個類別相同、看不見的小視窗，要跳過。</summary>
    internal nint Find()
    {
        nint window = 0;
        do window = FindWindowExW(0, window, kind, title);
        while (window != 0 && IsWindowVisible(window) == 0);
        return window;
    }

    /// <summary>「接受、拒絕」那一塊和範本有多像。</summary>
    static double Likeness(nint window, int width, int height)
    {
        int left = (int)Math.Round(width * 1200 / 2800.0), top = (int)Math.Round(height * 1160 / 1575.0);
        int right = (int)Math.Round(width * 1600 / 2800.0), bottom = (int)Math.Round(height * 1360 / 1575.0);
        nint memory = 0, bitmap = 0;
        try
        {
            void* bits;
            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            memory = CreateCompatibleDC(0);
            bitmap = CreateDIBSection(memory, &info, 0, &bits, 0, 0);
            if (bitmap == 0) return 0;
            SelectObject(memory, bitmap);
            PrintWindow(window, memory, 2 /* 連瀏覽器畫的內容一起 */);
            GdiFlush();
            return Similarity((byte*)bits + (top * width + left) * 4, right - left, bottom - top, width * 4);
        }
        finally
        {
            DeleteDC(memory);   // 先刪它，點陣圖才沒有人在用
            DeleteObject(bitmap);
        }
    }

    /// <summary>
    /// 縮成 100×50 灰階，和範本算相關係數，1 是一模一樣。
    /// 縮圖用 GDI+，和做出範本的方法相同，0.85 這條線才適用。
    /// </summary>
    /// <param name="pixels">BGRA</param>
    internal static double Similarity(byte* pixels, int width, int height, int stride)
    {
        var small = stackalloc byte[Columns * Rows * 4];
        nuint session = 0;
        nint from = 0, to = 0, graphics = 0;
        var input = new StartupInput { Version = 1 };
        GdiplusStartup(&session, &input, 0);
        try
        {
            GdipCreateBitmapFromScan0(width, height, stride, 0x22009 /* 不看透明度 */, pixels, &from);
            GdipCreateBitmapFromScan0(Columns, Rows, Columns * 4, 0x26200A /* 有透明度 */, small, &to);
            GdipGetImageGraphicsContext(to, &graphics);
            GdipSetInterpolationMode(graphics, 6 /* 高品質雙線性 */);
            GdipSetPixelOffsetMode(graphics, 4 /* 半格 */);
            GdipDrawImageRectI(graphics, from, 0, 0, Columns, Rows);
        }
        finally
        {
            GdipDeleteGraphics(graphics);
            GdipDisposeImage(to);
            GdipDisposeImage(from);
            GdiplusShutdown(session);
        }

        var gray = stackalloc double[Columns * Rows];
        double meanA = 0, meanB = 0, ab = 0, aa = 0, bb = 0;
        for (var i = 0; i < Template.Length; i++)
        {
            gray[i] = 0.299 * small[i * 4 + 2] + 0.587 * small[i * 4 + 1] + 0.114 * small[i * 4];
            meanA += gray[i];
            meanB += Template[i];
        }
        meanA /= Template.Length;
        meanB /= Template.Length;
        for (var i = 0; i < Template.Length; i++)
        {
            double a = gray[i] - meanA, b = Template[i] - meanB;
            ab += a * b;
            aa += a * a;
            bb += b * b;
        }
        return ab / (Math.Sqrt(aa * bb) + 1e-9);
    }

    /// <summary>把點擊送給客戶端裡顯示畫面的子視窗，使用者的滑鼠完全不動。</summary>
    static string? Click(nint window, int x, int y)
    {
        nint page = 0;
        EnumChildWindows(window, &Visit, &page);
        Rect area;
        if (page == 0 || GetWindowRect(page, &area) == 0) return "找不到客戶端的畫面";
        nint at = (y - area.Top) << 16 | (x - area.Left) & 0xFFFF;
        var sent = PostMessageW(page, 0x200 /* 移到按鈕上 */, 0, at) != 0;
        sent &= PostMessageW(page, 0x201 /* 左鍵按下 */, 1, at) != 0;
        Thread.Sleep(50);
        sent &= PostMessageW(page, 0x202 /* 左鍵放開 */, 0, at) != 0;
        return sent ? null : "點擊送不進客戶端";
    }

    [UnmanagedCallersOnly]
    static int Visit(nint window, nint* found)
    {
        var name = stackalloc char[64];
        var length = GetClassNameW(window, name, 64);
        if (!new ReadOnlySpan<char>(name, length).SequenceEqual("Chrome_RenderWidgetHostHWND") || IsWindowVisible(window) == 0) return 1;
        *found = window;
        return 0;
    }

    struct Rect { public int Left, Top, Right, Bottom; public readonly int Width => Right - Left; public readonly int Height => Bottom - Top; }
    struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, PixelsPerMeterX, PixelsPerMeterY, ColorsUsed, ColorsImportant, Palette;
    }
    struct StartupInput { public int Version; public nint DebugCallback; public int NoBackgroundThread, NoCodecs; }

    [LibraryImport("user32")] private static partial nint SetThreadDpiAwarenessContext(nint context);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowExW(nint parent, nint after, string kind, string title);
    [LibraryImport("user32")] private static partial int EnumChildWindows(nint parent, delegate* unmanaged<nint, nint*, int> visit, nint* found);
    [LibraryImport("user32")] private static partial int GetClassNameW(nint window, char* name, int size);
    [LibraryImport("user32")] private static partial int IsWindowVisible(nint window);
    [LibraryImport("user32")] private static partial int IsIconic(nint window);
    [LibraryImport("user32")] private static partial int GetWindowRect(nint window, Rect* area);
    [LibraryImport("user32")] private static partial int PrintWindow(nint window, nint dc, uint flags);
    [LibraryImport("user32")] private static partial int PostMessageW(nint window, uint message, nint w, nint l);
    [LibraryImport("gdi32")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32")] private static partial int DeleteDC(nint dc);
    [LibraryImport("gdi32")] private static partial nint CreateDIBSection(nint dc, BitmapInfo* info, uint usage, void** bits, nint section, uint offset);
    [LibraryImport("gdi32")] private static partial nint SelectObject(nint dc, nint item);
    [LibraryImport("gdi32")] private static partial int DeleteObject(nint item);
    [LibraryImport("gdi32")] private static partial int GdiFlush();
    [LibraryImport("gdiplus")] private static partial int GdiplusStartup(nuint* session, StartupInput* input, nint output);
    [LibraryImport("gdiplus")] private static partial void GdiplusShutdown(nuint session);
    [LibraryImport("gdiplus")] private static partial int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, void* pixels, nint* bitmap);
    [LibraryImport("gdiplus")] private static partial int GdipGetImageGraphicsContext(nint image, nint* graphics);
    [LibraryImport("gdiplus")] private static partial int GdipSetInterpolationMode(nint graphics, int mode);
    [LibraryImport("gdiplus")] private static partial int GdipSetPixelOffsetMode(nint graphics, int mode);
    [LibraryImport("gdiplus")] private static partial int GdipDrawImageRectI(nint graphics, nint image, int x, int y, int width, int height);
    [LibraryImport("gdiplus")] private static partial int GdipDeleteGraphics(nint graphics);
    [LibraryImport("gdiplus")] private static partial int GdipDisposeImage(nint image);
}
