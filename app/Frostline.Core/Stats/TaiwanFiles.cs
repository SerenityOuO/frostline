using System.Buffers;
using System.IO.MemoryMappedFiles;
using System.Text.Json;
using Frostline.Client;

namespace Frostline.Stats;

/// <summary>把 AramMeta 的兩個大檔縮成網頁要的格式，和 tools/devserver 的 taiwan() 一致。格式變了就丟例外，由呼叫的人退回舊資料。</summary>
static class TaiwanFiles
{
    static readonly string[] Rarities = ["kPrismatic", "kGold", "kSilver"];

    /// <summary>縮小後的格式多了欄位就加一，手上那份舊格式的總表才會重拿一次。2：英雄多了 physical、magic，最後多了 lineup。</summary>
    public const string Format = "2";

    /// <summary>全部英雄與海克斯的總表。最後的 lineup 是五個人搭不搭的規則，只有程式自己用，開發伺服器沒有。</summary>
    public static void WriteSummary(string source, string target)
    {
        byte[]? lineup = null;
        var buffer = new ArrayBufferWriter<byte>(64 * 1024);
        using var writer = new Utf8JsonWriter(buffer);
        var sections = new List<string>();
        writer.WriteStartObject();
        var (version, date) = ReadRows(source, (section, id, row) =>
        {
            if (sections.LastOrDefault() != section)
            {
                if (sections.Count > 0) writer.WriteEndObject();
                writer.WriteStartObject(section == "augs" ? "augments" : "champions");
                sections.Add(section);
            }
            WriteRow(writer, id, row);
        }, model => lineup = ShrinkLineup(model));
        if (version is null || !sections.Contains("champs") || !sections.Contains("augs")) throw new JsonException("台服總表的格式變了");
        writer.WriteEndObject();
        writer.WriteString("version", version);
        if (date is not null) writer.WriteString("date", date);
        if (lineup is not null)
        {
            writer.WritePropertyName("lineup");
            writer.WriteRawValue(lineup);
        }
        writer.WriteEndObject();
        writer.Flush();
        File.WriteAllBytes(target, buffer.WrittenSpan);
    }

    /// <summary>
    /// 只留 Lineup 要用的：每一項算幾分、不到多少算缺、每位英雄各有多少。原檔還有每位英雄自己的強弱，這裡不留，改用各站平均的勝率。
    /// 不是原本那種算法、或少了東西就回 null，總表的其他部分照樣能用，只是選角時說不出誰最配隊友。
    /// </summary>
    static byte[]? ShrinkLineup(JsonElement model)
    {
        if (model.Text("kind") != "composition_lr") return null;
        var names = model.List("feature_names").Select(n => n.GetString()!).ToList();
        var values = model.List("coef").ToList();
        if (names.Count == 0 || names.Count != values.Count) return null;

        var buffer = new ArrayBufferWriter<byte>(32 * 1024);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteStartObject("terms");
        foreach (var (name, value) in names.Zip(values).Where(t => !t.First.StartsWith("champion:"))) Write(name, value);
        writer.WriteEndObject();
        writer.WriteStartObject("least");
        foreach (var least in model.At("meta").At("lack_thresholds").Fields()) Write(least.Name.Replace("_score", ""), least.Value);
        writer.WriteEndObject();
        writer.WriteStartObject("champions");
        foreach (var hero in model.At("profiles").Fields())
        {
            JsonElement[] row = [.. Lineup.Scores.Select(s => hero.Value.At("scores").At(s + "_score")), .. Lineup.Roles.Select(r => hero.Value.At("roles").At(char.ToUpperInvariant(r[0]) + r[1..])),
                hero.Value.At("physical_dpm"), hero.Value.At("magic_dpm"), hero.Value.At("true_dpm")];
            if (row.Any(v => v.ValueKind != JsonValueKind.Number)) continue;
            writer.WriteStartArray(hero.Name);
            foreach (var value in row) value.WriteTo(writer);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();

        void Write(string name, JsonElement value)
        {
            writer.WritePropertyName(name);
            value.WriteTo(writer);
        }
    }

    /// <summary>每位英雄寫成一個小檔。</summary>
    public static void SplitChampions(string source, string folder)
    {
        Directory.CreateDirectory(folder);
        var buffer = new ArrayBufferWriter<byte>(64 * 1024);
        using var writer = new Utf8JsonWriter(buffer);
        var written = 0;
        ReadRows(source, (_, champion, data) =>
        {
            buffer.ResetWrittenCount();
            writer.Reset();
            writer.WriteStartObject();
            foreach (var rarity in Rarities)
                if (data.TryGetProperty(rarity, out var augments))
                    foreach (var row in augments.EnumerateArray())
                        if (WriteRow(writer, row.GetProperty("id").GetRawText(), row)) written++;
            writer.WriteEndObject();
            writer.Flush();
            File.WriteAllBytes(Path.Combine(folder, champion + ".json"), buffer.WrittenSpan);
        });
        if (written == 0) throw new JsonException("台服每位英雄的資料格式變了");
    }

    /// <summary>
    /// 找出所有「編號：內容」，一次只把一筆放進記憶體。原檔有 1 MB 和 9 MB，直接對應檔案來讀，讀完不留大塊垃圾。
    /// 開發伺服器也接受英雄多包一層 champs 或 champions 的寫法，所以這幾個名字要走進去看。
    /// </summary>
    /// <param name="model">總表裡五個人搭不搭的規則；不要就不給，會跳過</param>
    /// <returns>檔案裡寫的版本號與資料日期，沒有就是 null</returns>
    public static unsafe (string? Version, string? Date) ReadRows(string source, Action<string, string, JsonElement> visit, Action<JsonElement>? model = null)
    {
        using var map = MemoryMappedFile.CreateFromFile(source, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* start = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
        try
        {
            var reader = new Utf8JsonReader(new ReadOnlySpan<byte>(start, checked((int)new FileInfo(source).Length)));
            string section = "";
            string? version = null, date = null;
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName) continue;
                var name = reader.GetString()!;
                if (name is "champs" or "champions" or "augs") section = name;
                else if (name == "patch_prefix" && reader.Read()) version = reader.GetString();
                else if (name == "draftModel" && model is not null && reader.Read())
                {
                    using var rules = JsonDocument.ParseValue(ref reader);
                    model(rules.RootElement);
                }
                // 例如 "20261222-9de28592bd4b"，前八碼是產生這份資料的日期
                else if (name == "detailVersion" && reader.Read())
                {
                    date = reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: >= 8 } text && text[..8].All(char.IsAsciiDigit) ? $"{text[..4]}-{text[4..6]}-{text[6..8]}" : null;
                    reader.Skip();
                }
                else if (!name.All(char.IsAsciiDigit)) reader.Skip();
                else
                {
                    reader.Read();
                    using var row = JsonDocument.ParseValue(ref reader);
                    visit(section, name, row.RootElement);
                }
            }
            return (version, date);
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    static bool WriteRow(Utf8JsonWriter writer, string id, JsonElement row)
    {
        if (!row.TryGetProperty("g", out var games) || !row.TryGetProperty("wr", out var winRate)) return false;
        writer.WriteStartObject(id);
        Write("games", games);
        Write("winRate", winRate);
        Write("lift", row.TryGetProperty("lift", out var lift) ? lift : default);
        Write("slots", row.TryGetProperty("slots", out var slots) ? slots : default);
        if (row.TryGetProperty("comp", out var comp) && comp.TryGetProperty("phys", out var physical) && comp.TryGetProperty("magic", out var magic))
        {
            Write("physical", physical);
            Write("magic", magic);
        }
        writer.WriteEndObject();
        return true;

        void Write(string name, JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Undefined) { writer.WriteNull(name); return; }
            writer.WritePropertyName(name);
            value.WriteTo(writer);
        }
    }
}
