using System.Runtime.InteropServices;

namespace Frostline.Vision;

/// <summary>遊戲畫面在螢幕上的範圍（實際像素，不含視窗外框）。在別的螢幕上時 Left、Top 可能是負的。</summary>
internal readonly record struct GameArea(int Left, int Top, int Width, int Height);

/// <summary>看畫面的地方。分出來是為了測試時可以換成假的畫面。</summary>
internal interface IGameScreen
{
    /// <summary>遊戲視窗現在的範圍；不在前景或縮到最小時是 null。</summary>
    GameArea? Find(nint window);
    /// <summary>把螢幕上的一塊複製到 pixels 開頭，BGRA，列與列之間沒有補齊。</summary>
    void Copy(int left, int top, int width, int height, byte[] pixels);
}

/// <summary>用 GDI 讀螢幕，和一般截圖軟體一樣：不碰遊戲行程、不注入、不掛鉤。</summary>
internal sealed unsafe partial class GameScreen : IGameScreen
{
    public GameArea? Find(nint window)
    {
        if (window == 0 || GetForegroundWindow() != window || IsIconic(window) != 0) return null;
        Rect client;
        Point corner = default;
        return GetClientRect(window, &client) != 0 && ClientToScreen(window, &corner) != 0 ? new(corner.X, corner.Y, client.Right, client.Bottom) : null;
    }

    /// <remarks>繪圖環境跟著建立它的執行緒生死，而背景執行緒隨時會換，所以每次用完就還，不留到下一次。</remarks>
    public void Copy(int left, int top, int width, int height, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, width * height * 4);
        nint screen = 0, memory = 0, bitmap = 0;
        try
        {
            void* bits;
            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };   // 高度給負的，第一列才會是最上面
            Need(screen = GetDC(0), "取得螢幕");
            Need(memory = CreateCompatibleDC(screen), "建立繪圖環境");
            Need(bitmap = CreateDIBSection(screen, &info, 0, &bits, 0, 0), "建立點陣圖");
            Need(SelectObject(memory, bitmap), "選用點陣圖");
            Need(BitBlt(memory, 0, 0, width, height, screen, left, top, 0x00CC0020 /* 原樣複製 */), "複製畫面");
            GdiFlush();
            new ReadOnlySpan<byte>(bits, width * height * 4).CopyTo(pixels);
        }
        finally
        {
            if (memory != 0) DeleteDC(memory);   // 先刪它，點陣圖才沒有人在用
            if (bitmap != 0) DeleteObject(bitmap);
            if (screen != 0) ReleaseDC(0, screen);
        }
    }

    static void Need(nint result, string what) { if (result == 0) throw new InvalidOperationException(what + "失敗"); }

    struct Rect { public int Left, Top, Right, Bottom; }
    struct Point { public int X, Y; }
    struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, ImageSize, PixelsPerMeterX, PixelsPerMeterY, ColorsUsed, ColorsImportant, Palette;
    }

    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial int IsIconic(nint window);
    [LibraryImport("user32")] private static partial int GetClientRect(nint window, Rect* client);
    [LibraryImport("user32")] private static partial int ClientToScreen(nint window, Point* point);
    [LibraryImport("user32")] private static partial nint GetDC(nint window);
    [LibraryImport("user32")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("gdi32")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32")] private static partial int DeleteDC(nint dc);
    [LibraryImport("gdi32")] private static partial nint CreateDIBSection(nint dc, BitmapInfo* info, uint usage, void** bits, nint section, uint offset);
    [LibraryImport("gdi32")] private static partial nint SelectObject(nint dc, nint item);
    [LibraryImport("gdi32")] private static partial int DeleteObject(nint item);
    [LibraryImport("gdi32")] private static partial int BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, uint operation);
    [LibraryImport("gdi32")] private static partial int GdiFlush();
}
