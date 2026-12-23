// 用 GDI 從螢幕複製一小塊畫面。和一般截圖軟體一樣讀的是螢幕，不碰遊戲行程、不注入、不掛鉤。
using System.Runtime.InteropServices;

namespace Frostline.Vision;

public sealed unsafe class ScreenGrabber : IDisposable
{
    private readonly IntPtr _screen;
    private readonly IntPtr _memory;
    private IntPtr _bitmap, _previous;
    private byte* _bits;
    private int _width, _height;

    public ScreenGrabber()
    {
        _screen = GetDC(IntPtr.Zero);
        _memory = CreateCompatibleDC(_screen);
    }

    /// <summary>截取螢幕上的一塊（實體像素）。回傳的記憶體在下一次截圖時會被覆寫。</summary>
    public ReadOnlySpan<byte> Grab(int left, int top, int width, int height, bool captureLayered = false)
    {
        if (width != _width || height != _height) Allocate(width, height);
        if (!BitBlt(_memory, 0, 0, width, height, _screen, left, top, captureLayered ? 0x40CC0020u : 0x00CC0020u))
            throw new InvalidOperationException("BitBlt 失敗：" + Marshal.GetLastWin32Error());
        GdiFlush();
        return new ReadOnlySpan<byte>(_bits, width * height * 4);
    }

    private void Allocate(int width, int height)
    {
        Free();
        var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        _bitmap = CreateDIBSection(_memory, ref info, 0, out void* bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection 失敗");
        _bits = (byte*)bits;
        _previous = SelectObject(_memory, _bitmap);
        (_width, _height) = (width, height);
    }

    private void Free()
    {
        if (_bitmap == IntPtr.Zero) return;
        SelectObject(_memory, _previous);
        DeleteObject(_bitmap);
        _bitmap = IntPtr.Zero;
        (_width, _height) = (0, 0);
    }

    public void Dispose()
    {
        Free();
        DeleteDC(_memory);
        ReleaseDC(IntPtr.Zero, _screen);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant, Color;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out void* bits, IntPtr section, uint offset);
}
