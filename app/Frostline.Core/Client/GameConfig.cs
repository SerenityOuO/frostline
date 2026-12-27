using System.Text.RegularExpressions;

namespace Frostline.Client;

/// <summary>遊戲自己的視窗模式，順序和 game.cfg 裡的數字一樣。</summary>
public enum WindowMode { FullScreen, Window, Borderless }

/// <summary>遊戲的設定檔。只讀，不改。</summary>
public static partial class GameConfig
{
    /// <summary>遊戲開成哪一種視窗。還不知道遊戲裝在哪、檔案讀不到、或看不懂時是 null。</summary>
    public static WindowMode? ModeOf(string? installDirectory)
    {
        if (installDirectory is null) return null;
        try
        {
            using var file = new FileStream(Path.Combine(installDirectory, "Config", "game.cfg"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            return int.TryParse(Line().Match(reader.ReadToEnd()).Groups[1].Value, out var mode) && Enum.IsDefined((WindowMode)mode) ? (WindowMode)mode : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"^\s*WindowMode\s*=\s*(\d{1,3})\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Line();
}
