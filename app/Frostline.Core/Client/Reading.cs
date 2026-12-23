using System.Text.Json;

namespace Frostline.Client;

/// <summary>讀客戶端 JSON 的小工具：欄位不見或型別不同時給預設值，改版時才不會整個壞掉。</summary>
internal static class Reading
{
    public static JsonElement At(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var value) ? value : default;

    public static string? Text(this JsonElement e, string name) =>
        e.At(name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    public static double? Number(this JsonElement e, string name) =>
        e.At(name) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;

    public static long Long(this JsonElement e, string name) =>
        e.At(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : 0;

    public static int Int(this JsonElement e, string name) => (int)e.Long(name);

    public static bool Flag(this JsonElement e, string name) => e.At(name).ValueKind == JsonValueKind.True;

    public static IEnumerable<JsonElement> List(this JsonElement e, string name) => e.At(name).Items();

    public static IEnumerable<JsonElement> Items(this JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];

    public static IEnumerable<JsonProperty> Fields(this JsonElement e) => e.ValueKind == JsonValueKind.Object ? e.EnumerateObject() : [];
}
