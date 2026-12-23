using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Frostline.Vision;

/// <summary>認到的一個字，X、Y 是它的中心。</summary>
internal readonly record struct OcrWord(string Text, double X, double Y);

/// <summary>讀一張灰階圖裡的字。</summary>
internal delegate Task<IReadOnlyList<OcrWord>> Recognize(byte[] gray, int width, int height);

/// <summary>Windows 內建的文字辨識。只吃記憶體裡的像素，不存檔、不連網。</summary>
internal static class WindowsOcr
{
    /// <summary>載入繁體中文引擎；系統沒有安裝時回 null。</summary>
    public static Recognize? Load() => OcrEngine.TryCreateFromLanguage(new Language("zh-Hant-TW")) is { } engine
        ? (gray, width, height) => ReadAsync(engine, gray, width, height)
        : null;

    static async Task<IReadOnlyList<OcrWord>> ReadAsync(OcrEngine engine, byte[] gray, int width, int height)
    {
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(gray.AsBuffer(), BitmapPixelFormat.Gray8, width, height);
        var result = await engine.RecognizeAsync(bitmap);
        return [.. result.Lines.SelectMany(line => line.Words).Select(w =>
            new OcrWord(w.Text, w.BoundingRect.X + w.BoundingRect.Width / 2, w.BoundingRect.Y + w.BoundingRect.Height / 2))];
    }
}
