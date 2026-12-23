using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Frostline.Stats;

/// <summary>AramHex 的資料倉庫：讀目錄檔、核對雜湊、把兩個大檔縮成和台服一樣的小檔。格式變了就丟例外，由呼叫的人退回舊資料。</summary>
static class AramHexFiles
{
    /// <param name="Seq">每次出新資料就加一</param>
    /// <param name="Date">只拿來顯示，來源沒寫是 null</param>
    /// <param name="Path">統計檔放在哪個資料夾，例如 patches/16.24/normal</param>
    /// <param name="Hashes">鍵是資料夾底下的檔名，值是 SHA-256</param>
    public sealed record Index(string Version, long Seq, string? Date, string Path, Dictionary<string, string> Hashes);

    public static Index ReadIndex(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new(Text("patch"), root.GetProperty("seq").GetInt64(), root.TryGetProperty("snapshot_at", out var at) && at.ValueKind == JsonValueKind.String ? at.GetString()!.Split('T')[0] : null,
            Text("path"), root.GetProperty("files").EnumerateObject().ToDictionary(f => f.Name, f => f.Value.GetProperty("sha256").GetString()!));

        string Text(string name) => root.GetProperty(name).GetString() ?? throw new FormatException($"目錄檔的 {name} 是空的");
    }

    /// <summary>檔案和來源公布的雜湊一不一樣。</summary>
    public static bool Matches(string file, string sha256)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>總表寫成 summary.json，每位英雄寫成 champion/編號.json。</summary>
    public static void Shrink(string heroes, string augments, Index index, string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "champion"));
        var buffer = new ArrayBufferWriter<byte>(16 * 1024);
        using var writer = new Utf8JsonWriter(buffer);
        int champions = 0, written = 0;
        writer.WriteStartObject();
        writer.WriteString("version", index.Version);
        writer.WriteString("date", index.Date);
        writer.WriteNumber("seq", index.Seq);
        writer.WriteStartObject("champions");
        TaiwanFiles.ReadRows(heroes, (_, id, row) => { WriteRow(writer, id, row); champions++; });
        writer.WriteEndObject();
        Save("summary.json");
        TaiwanFiles.ReadRows(augments, (_, champion, rows) =>
        {
            writer.WriteStartObject();
            foreach (var row in rows.EnumerateObject()) { WriteRow(writer, row.Name, row.Value); written++; }
            Save(Path.Combine("champion", champion + ".json"));
        });
        if (champions == 0 || written == 0) throw new JsonException("AramHex 的格式變了");

        void Save(string file)
        {
            writer.WriteEndObject();
            writer.Flush();
            File.WriteAllBytes(Path.Combine(folder, file), buffer.WrittenSpan);
            buffer.ResetWrittenCount();
            writer.Reset();
        }
    }

    static void WriteRow(Utf8JsonWriter writer, string id, JsonElement row)
    {
        if (row.GetProperty("win_rate").GetDouble() is < 0 or > 1) throw new FormatException("勝率應該是 0～1");
        writer.WriteStartObject(id);
        writer.WritePropertyName("games");
        row.GetProperty("games").WriteTo(writer);
        writer.WritePropertyName("winRate");
        row.GetProperty("win_rate").WriteTo(writer);
        writer.WriteEndObject();
    }
}
