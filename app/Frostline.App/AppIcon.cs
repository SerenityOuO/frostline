using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Frostline.App;

/// <summary>程式圖示。要換圖示只要換掉 frostline.ico，裡面每個尺寸各有一張。</summary>
static class AppIcon
{
    static readonly byte[] file = Read();

    static byte[] Read()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("frostline.ico")!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>視窗用的。整份交出去，標題列和工作列會各自挑合適的大小。</summary>
    public static ImageSource ForWindow() => BitmapFrame.Create(new MemoryStream(file), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

    /// <summary>系統匣用的圖示代碼，用完要 DestroyIcon。挑剛好夠大的那一張，都不夠大就用最大的。</summary>
    public static nint CreateHandle(int size)
    {
        // 檔頭 6 位元組，後面每張圖一筆 16 位元組的目錄：第 0 個是寬（256 寫成 0），第 8 個起是長度，第 12 個起是位置
        var images = Enumerable.Range(0, BitConverter.ToUInt16(file, 4)).Select(i => 6 + 16 * i)
            .Select(at => (Width: file[at] == 0 ? 256 : file[at], Length: BitConverter.ToInt32(file, at + 8), Start: BitConverter.ToInt32(file, at + 12))).OrderBy(i => i.Width).ToArray();
        var (_, length, start) = images.FirstOrDefault(i => i.Width >= size, images[^1]);
        return Native.CreateIconFromResourceEx(file[start..(start + length)], length, true, 0x30000, size, size, 0);
    }

    public static byte[] Png(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
