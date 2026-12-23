using System.IO;
using System.Text.Json;

namespace Frostline.App;

/// <summary>視窗自己要記的小事，和使用者設定分開存。位置是實際像素：前四個是寬版的，Small 是小視窗的，還沒用過就沒有。</summary>
public sealed record UiState(int Left = 0, int Top = 0, int Width = 0, int Height = 0, bool Maximized = false, bool TrayHintShown = false, bool Wide = false, UiPlace? Small = null)
{
    static string StateFile => Path.Combine(Paths.Data, "window.json");

    public static UiState Load()
    {
        try { return JsonSerializer.Deserialize<UiState>(File.ReadAllBytes(StateFile), Json.Options) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Paths.Data);
            File.WriteAllBytes(StateFile, JsonSerializer.SerializeToUtf8Bytes(this, Json.Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"視窗位置沒有存到：{e.GetType().Name}"); }
    }

    /// <summary>把記住的位置放進目前的螢幕：太大就縮、跑出去就推回來。</summary>
    public static PixelRect Fit(PixelRect saved, PixelRect work)
    {
        int width = Math.Min(saved.Width, work.Width), height = Math.Min(saved.Height, work.Height);
        return new(Math.Clamp(saved.Left, work.Left, work.Right - width), Math.Clamp(saved.Top, work.Top, work.Bottom - height), width, height);
    }

    /// <summary>第一次用這種大小要開在哪：和另一種大小的右上角對齊；都沒開過就靠螢幕右邊，不擋到置中的遊戲客戶端。</summary>
    public static PixelRect First(PixelRect? other, PixelRect work, int width, int height) => other is { } o
        ? new(o.Right - width, o.Top, width, height) : new(work.Right - width - work.Width / 40, work.Top + (work.Height - height) / 2, width, height);
}

public sealed record UiPlace(int Left, int Top, int Width, int Height);
