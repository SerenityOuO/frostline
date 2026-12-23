// Windows 內建 OCR 的薄包裝。只吃記憶體裡的像素，不存檔、不連網。
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Frostline.Vision;

public readonly record struct OcrWordBox(string Text, double X, double Y, double W, double H)
{
    public double CenterX => X + W / 2;
    public double CenterY => Y + H / 2;
}

public sealed class WindowsOcr
{
    private readonly OcrEngine _engine;

    private WindowsOcr(OcrEngine engine) => _engine = engine;

    public string Language => _engine.RecognizerLanguage.LanguageTag;

    public static WindowsOcr? TryCreate(string tag = "zh-Hant-TW")
    {
        var lang = new Language(tag);
        if (!OcrEngine.IsLanguageSupported(lang)) return null;
        var engine = OcrEngine.TryCreateFromLanguage(lang);
        return engine is null ? null : new WindowsOcr(engine);
    }

    public Task<List<OcrWordBox>> ReadGrayAsync(byte[] gray, int width, int height) => ReadAsync(gray, BitmapPixelFormat.Gray8, width, height);

    public Task<List<OcrWordBox>> ReadBgraAsync(byte[] bgra, int width, int height) => ReadAsync(bgra, BitmapPixelFormat.Bgra8, width, height);

    private async Task<List<OcrWordBox>> ReadAsync(byte[] pixels, BitmapPixelFormat format, int width, int height)
    {
        using var bitmap = format == BitmapPixelFormat.Gray8
            ? SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), format, width, height)
            : SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), format, width, height, BitmapAlphaMode.Ignore);
        OcrResult result = await _engine.RecognizeAsync(bitmap);
        var words = new List<OcrWordBox>();
        foreach (OcrLine line in result.Lines)
            foreach (OcrWord w in line.Words)
                words.Add(new OcrWordBox(w.Text, w.BoundingRect.X, w.BoundingRect.Y, w.BoundingRect.Width, w.BoundingRect.Height));
        return words;
    }

    /// <summary>疊好的標題圖一次讀完。回傳每張卡、每一份重複各讀到什麼（卡片由左到右）。</summary>
    public async Task<string[][]> ReadTitlesAsync(StackedTitles s)
    {
        var parts = s.Slices.Select(x => Enumerable.Range(0, Math.Max(1, x.Copies)).Select(_ => new List<OcrWordBox>()).ToArray()).ToArray();
        if (s.Slices.Any(x => x.Copies > 0))
            foreach (var w in await ReadGrayAsync(s.Gray, s.Width, s.Height))
            {
                var (card, copy) = TitleStacker.Locate(s, w.CenterX, w.CenterY);
                parts[card][copy].Add(w);
            }
        return parts.Select(card => card.Select(p => string.Concat(p.OrderBy(w => w.X).Select(w => w.Text))).ToArray()).ToArray();
    }
}
