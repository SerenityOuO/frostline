using System.Text.Json;
using System.Text.RegularExpressions;

namespace Frostline.Update;

/// <summary>這一版改了什麼的其中一條。About 是滑過去才看得到的說明。</summary>
public sealed record Change(string Name, string? About);

/// <summary>GitHub 上最新的那一版。</summary>
/// <param name="Setup">安裝檔的網址。安裝版和免安裝版都用它更新，裡面包的是同一份</param>
/// <param name="Digest">GitHub 自己算的 SHA-256；沒有就是 null</param>
public sealed partial record Release(Version Version, string Setup, string Sums, long Size, string? Digest, IReadOnlyList<Change> Changes)
{
    internal const string SetupName = "Frostline-Setup.exe", SumsName = "SHA256SUMS.txt";

    /// <summary>讀 GitHub 的回答。還沒正式發布、版本看不懂、檔案還沒傳齊，都當作沒有。</summary>
    /// <param name="files">檔案只能從這個網址底下抓</param>
    internal static Release? Read(JsonElement json, string files)
    {
        if (json.ValueKind != JsonValueKind.Object || Is("draft") || Is("prerelease")) return null;
        if (!Version.TryParse(Text(json, "tag_name")?.TrimStart('v'), out var tag) || tag.Build < 0) return null;
        if (!json.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        var (setup, sums) = (Find(SetupName), Find(SumsName));
        if (Address(setup) is not { } from || Address(sums) is not { } list || !setup.TryGetProperty("size", out var bytes) || !bytes.TryGetInt64(out var size) || size <= 0) return null;
        var digest = Text(setup, "digest") is { } d && d.StartsWith("sha256:") ? d[7..].ToLowerInvariant() : null;
        return new(new(tag.Major, tag.Minor, tag.Build), from, list, size, digest, Notes(Text(json, "body") ?? ""));

        bool Is(string name) => json.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;
        JsonElement Find(string name) => assets.EnumerateArray().FirstOrDefault(a => Text(a, "name") == name);
        string? Address(JsonElement asset) => Text(asset, "browser_download_url") is { } url && url.StartsWith(files, StringComparison.Ordinal) ? url : null;
    }

    static string? Text(JsonElement json, string name) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>發行說明「改了什麼」底下的每一條：粗體是名稱，後面是說明。</summary>
    internal static IReadOnlyList<Change> Notes(string body)
    {
        var lines = body.ReplaceLineEndings("\n").Split('\n');
        var from = Array.FindIndex(lines, l => l.StartsWith('#') && l.Contains("改了什麼"));
        return [.. (from < 0 ? [] : lines.Skip(from + 1).TakeWhile(l => !l.StartsWith('#'))).Select(l => Bullet().Match(l)).Where(m => m.Success).Take(8).Select(m =>
        {
            var bold = Bold().Match(m.Groups[1].Value);
            return bold.Success ? new Change(Plain(bold.Groups[1].Value), Plain(bold.Groups[2].Value) is { Length: > 0 } about ? about : null) : new Change(Plain(m.Groups[1].Value), null);
        }).Where(c => c.Name != "")];
    }

    static string Plain(string text) => Link().Replace(text, "$1").Replace("**", "").Replace("`", "").Trim();
    [GeneratedRegex(@"^[-*]\s+(.+)$")] private static partial Regex Bullet();
    [GeneratedRegex(@"^\*\*(.+?)\*\*[：:]?(.*)$")] private static partial Regex Bold();
    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")] private static partial Regex Link();

    /// <summary>從 SHA256SUMS.txt 找出這個檔案的檢查碼。</summary>
    internal static string? Sum(string list, string name) => list.Split('\n').Select(l => SumLine().Match(l.TrimEnd())).FirstOrDefault(m => m.Success && m.Groups[2].Value == name)?.Groups[1].Value.ToLowerInvariant();
    [GeneratedRegex(@"^([0-9a-fA-F]{64}) [ *](.+)$")] private static partial Regex SumLine();
}
