using System.Text.Json;
using System.Text.RegularExpressions;

namespace Frostline.Configuration;

/// <summary>使用者設定。讀檔和網頁送來的修改走同一套檢查，所以檔案裡某一欄寫錯時，只有那一欄回到預設值。</summary>
public sealed partial class SettingsStore : ISettingsStore
{
    static readonly JsonSerializerOptions Readable = new(Json.Options) { WriteIndented = true };

    readonly string _file;
    readonly Lock _gate = new();
    volatile Settings _current;

    public SettingsStore(string file)
    {
        _file = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        _current = Load();
    }

    public Settings Current => _current;
    public event Action<Settings, Settings>? Changed;

    public Settings Patch(JsonElement patch) => Update(now => Apply(now, patch));

    public Settings Update(Func<Settings, Settings> change)
    {
        Settings before, after;
        lock (_gate)
        {
            before = _current;
            after = change(before);
            if (after == before) return before;
            _current = after;
            Save(after);
        }
        // 在鎖外面通知：收到通知的人可能正等著另一條執行緒，而那條執行緒也要改設定
        Changed?.Invoke(before, after);
        return after;
    }

    Settings Load()
    {
        if (!File.Exists(_file)) return new Settings();
        try
        {
            var bytes = File.ReadAllBytes(_file).AsMemory();
            if (bytes.Span.StartsWith("\uFEFF"u8)) bytes = bytes[3..]; // 有些編輯器存檔時，開頭會多這個記號
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind == JsonValueKind.Object) return Apply(new Settings(), json.RootElement);
        }
        catch (JsonException) { }
        var broken = Path.ChangeExtension(_file, $".壞掉-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        Swap.File(_file, broken);
        Log.Warn($"設定檔讀不懂，改用預設值；原檔留在 {Path.GetFileName(broken)}");
        return new Settings();
    }

    void Save(Settings settings)
    {
        var temp = _file + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, settings, Readable);
                stream.Flush(true); // 先確定寫進磁碟再取代，突然斷電才不會留下空檔
            }
            Swap.File(temp, _file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("設定存不進檔案，這次開啟期間仍然有效", e);
        }
    }

    static Settings Apply(Settings settings, JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object) return settings;
        foreach (var field in patch.EnumerateObject()) settings = Apply(settings, field.Name, field.Value);
        return settings;
    }

    static Settings Apply(Settings s, string name, JsonElement value) => name switch
    {
        "theme" => s with { Theme = OneOf(value, "system", "dark", "light") ?? s.Theme },
        "motion" => s with { Motion = OneOf(value, "on", "off") ?? s.Motion },
        "font" => s with { Font = OneOf(value, "sans", "line", "round") ?? s.Font },
        "zoom" => s with { Zoom = OneOf(value, 90, 100, 110, 125, 150) ?? s.Zoom },
        "bracket" => s with { Bracket = OneOf(value, "all", "high") ?? s.Bracket },
        "augmentStyle" => s with { AugmentStyle = OneOf(value, "tier", "number") ?? s.AugmentStyle },
        "tierNames" => s with { TierNames = OneOf(value, "words", "letters") ?? s.TierNames },
        "version" => s with { Version = Text(value) is { } v && VersionPattern.IsMatch(v) ? v : s.Version },
        "autoAccept" => s with { AutoAccept = Flag(value) ?? s.AutoAccept },
        "writeBuilds" => s with { WriteBuilds = Flag(value) ?? s.WriteBuilds },
        "overlayAugments" => s with { OverlayAugments = Flag(value) ?? s.OverlayAugments },
        "overlayRatings" => s with { OverlayRatings = Flag(value) ?? s.OverlayRatings },
        "overlaySelect" => s with { OverlaySelect = Flag(value) ?? s.OverlaySelect },
        "fitMine" => s with { FitMine = Flag(value) ?? s.FitMine },
        "fitMates" => s with { FitMates = Flag(value) ?? s.FitMates },
        "foeDamage" => s with { FoeDamage = Flag(value) ?? s.FoeDamage },
        "idleFill" => s with { IdleFill = Flag(value) ?? s.IdleFill },
        "startWithWindows" => s with { StartWithWindows = Flag(value) ?? s.StartWithWindows },
        "sleepInGame" => s with { SleepInGame = Flag(value) ?? s.SleepInGame },
        "updates" => s with { Updates = OneOf(value, "auto", "ask", "off") ?? s.Updates },
        "convertId" => s with { ConvertId = Flag(value) ?? s.ConvertId },
        "idTwoLines" => s with { IdTwoLines = Flag(value) ?? s.IdTwoLines },
        "liveSounds" => s with { LiveSounds = Names(value) is { } names && !names.SequenceEqual(s.LiveSounds) ? names : s.LiveSounds },
        "clips" => s with { Clips = Flag(value) ?? s.Clips },
        "clipFolders" => s with { ClipFolders = Names(value) is { } folders && folders.All(Path.IsPathFullyQualified) && !folders.SequenceEqual(s.ClipFolders) ? folders : s.ClipFolders },
        "clipSounds" => s with { ClipSounds = Names(value) is { } names && !names.SequenceEqual(s.ClipSounds) ? names : s.ClipSounds },
        "clipMic" => s with { ClipMic = Flag(value) ?? s.ClipMic },
        "clipHeight" => s with { ClipHeight = OneOf(value, 1080, 1440, 2160) ?? s.ClipHeight },
        "clipStreak" => s with { ClipStreak = OneOf(value, 1, 2, 3, 4, 5) ?? s.ClipStreak },
        "clipLimit" => s with { ClipLimit = OneOf(value, 0, 10, 20, 50) ?? s.ClipLimit },
        "installDirectory" when value.ValueKind == JsonValueKind.Null => s with { InstallDirectory = null },
        "installDirectory" => s with { InstallDirectory = Text(value) is { } path && Path.IsPathFullyQualified(path) ? path : s.InstallDirectory },
        "overlayPosition" when value.ValueKind == JsonValueKind.Null => s with { OverlayPosition = null },
        "overlayPosition" => s with { OverlayPosition = Position(value) ?? s.OverlayPosition },
        _ => s,
    };

    static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    static string? OneOf(JsonElement value, params string[] allowed) => Text(value) is { } text && allowed.Contains(text) ? text : null;
    static int? OneOf(JsonElement value, params int[] allowed) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && allowed.Contains(number) ? number : null;
    static bool? Flag(JsonElement value) => value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    static double[]? Position(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2) return null;
        if (value.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number)) return null;
        double[] spot = [value[0].GetDouble(), value[1].GetDouble()];
        return spot.All(x => x is >= 0 and <= 1) ? spot : null;
    }

    /// <summary>程式名稱或資料夾的清單，大小寫不同算同一個。</summary>
    static string[]? Names(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 100) return null;
        string?[] names = [.. value.EnumerateArray().Select(Text)];
        return names.All(n => n?.Trim() is { Length: > 0 and <= 260 }) ? [.. names.Select(n => n!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)] : null;
    }

    [GeneratedRegex(@"\A(latest|[0-9]{1,3}\.[0-9]{1,3})\z")]
    private static partial Regex VersionPattern { get; }
}
