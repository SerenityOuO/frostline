using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Frostline.Client;

/// <summary>
/// 把出裝放進商店。客戶端只能整包取代，漏掉的方案會消失，所以：讀不到或看起來還沒載入好就不寫、寫前備份、
/// 只動自己的那幾份（使用者改過的不算），不論客戶端回什麼都再讀回來核對，不對就還原。
/// </summary>
internal sealed partial class ItemSets(LcuHttp lcu, TimeSpan lookAgain)
{
    const string Mine = "frostline-";
    const int MaxBytes = 60 * 1024, KeepBackups = 30, Looks = 5;
    static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly SemaphoreSlim _one = new(1);
    string? _stopped;   // 核對失敗過就停到下次開程式，免得每一場都寫壞又還原
    DateTime? _blankSince; // 本來有方案的人，從什麼時候開始只讀得到空白的預設值

    /// <returns>成功回 null，否則是原因</returns>
    public async Task<string?> WriteAsync(long summonerId, ChampionAdvice advice, CancellationToken ct)
    {
        if (advice.Builds.Count == 0) return "這位英雄還沒有出裝資料";
        await _one.WaitAsync(ct);
        try
        {
            if (_stopped is not null) return _stopped;
            var path = $"/lol-item-sets/v1/item-sets/{summonerId}/sets";
            var who = Print($"{summonerId}");
            var (original, sets) = await ReadAsync(path, ct);
            // 讀不到，或以前有方案、這次一套都沒有：可能是客戶端還沒載入好，這時寫下去他的方案會全部消失，所以多看幾次
            for (var i = 0; i < Looks && (sets is null || Others(sets).Count == 0 && HadOthers(who)); i++)
            {
                await Task.Delay(lookAgain, ct);
                (original, sets) = await ReadAsync(path, ct);
            }
            if (sets is null) return "讀不到現有的出裝方案，為了安全沒有寫入";

            var others = Others(sets);
            // 連帳號編號都沒有的是客戶端的預設值，分不出是刪光了還是沒載入好。這一場先不寫，十分鐘後還是這樣才相信
            if (others.Count > 0 || !HadOthers(who)) _blankSince = null;
            else if (sets["accountId"]?.ToJsonString() is null or "0" && DateTime.UtcNow - (_blankSince ??= DateTime.UtcNow) < lookAgain * 300)
                return "客戶端的出裝方案還沒載入好，為了安全沒有寫入";
            var taken = List(sets).Where(s => !IsMine(s)).Select(IdOf).ToHashSet();
            var fresh = advice.Builds.Select((build, i) => Create(advice, build, i == 0 ? "" : "-" + build.Key, taken)).ToList();
            if (!Merge(sets, fresh)) return null; // 每次寫入遊戲都會多留一個檔案，內容一樣就不要寫
            var merged = JsonSerializer.SerializeToUtf8Bytes(sets, Plain);
            if (merged.Length > MaxBytes) return "商店裡的出裝方案太多，超過客戶端能存的大小";
            if (!Backup(original, others, who)) return "備份不了現有的出裝方案，為了安全沒有寫入";

            // 開始寫之後就做到底，不要停在寫了一半沒核對的狀態。逾時不代表沒寫進去，所以不管回什麼都再讀一次
            var (status, _) = await lcu.SendAsync(HttpMethod.Put, path, merged, CancellationToken.None);
            var (_, now) = await ReadAsync(path, CancellationToken.None);
            if (now is null) return "已送出，但讀不回來核對";
            var written = fresh.Select(IdOf).ToHashSet();
            if (Others(now, written).SequenceEqual(others))
                return written.IsSubsetOf(List(now).Select(IdOf)) ? null : $"客戶端沒有收下出裝方案（狀態 {status}）";

            await lcu.SendAsync(HttpMethod.Put, path, original, CancellationToken.None);
            (_, now) = await ReadAsync(path, CancellationToken.None);
            _stopped = now is not null && Others(now).SequenceEqual(others)
                ? "寫入後核對不符，已還原成原本的方案" : "寫入後核對不符，也還原不回去。原本的方案備份在 data 裡的 backups";
            Log.Warn(_stopped);
            return _stopped;
        }
        finally { _one.Release(); }
    }

    async Task<(byte[] Body, JsonObject? Sets)> ReadAsync(string path, CancellationToken ct)
    {
        var (status, body) = await lcu.GetAsync(path, ct);
        return (body, status == 200 ? Parse(body) : null);
    }

    static JsonObject? Parse(byte[] body)
    {
        try { return JsonNode.Parse(body) is JsonObject root && root["itemSets"] is JsonArray ? root : null; }
        catch (JsonException) { return null; }
    }

    static JsonArray List(JsonObject sets) => sets["itemSets"]!.AsArray();
    static string? IdOf(JsonNode? set) => set is JsonObject o && o["uid"] is JsonValue v && v.TryGetValue(out string? id) ? id : null;

    /// <summary>自己寫的，而且內容還和寫的時候一樣。編號最後面是內容的指紋，對不上就是使用者在客戶端改過，那一份就算他的了。</summary>
    static bool IsMine(JsonNode? set) => IdOf(set) is { } id && id.StartsWith(Mine, StringComparison.Ordinal)
        && (Fingerprint.Match(id) is not { Success: true } m || m.Groups[1].Value == Print(Content(set!)));   // 舊版寫的沒有指紋

    [GeneratedRegex("-x([0-9a-f]{8})$")] private static partial Regex Fingerprint { get; }
    static string Print(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8];

    // map、sortrank 等欄位會被客戶端改寫，只比我們在意的
    static string Content(JsonNode set) => JsonSerializer.Serialize(new object?[]
    {
        set["title"], set["associatedChampions"], set["associatedMaps"],
        (set["blocks"] as JsonArray)?.Select(block => new object?[]
        {
            block?["type"], (block?["items"] as JsonArray)?.Select(i => new[] { i?["id"], i?["count"] }),
        }),
    });

    /// <summary>不是自己寫的那些，照順序。written 是剛寫進去的編號，核對時不管內容都算自己的。</summary>
    static List<string> Others(JsonObject sets, HashSet<string?>? written = null) =>
        [.. List(sets).Where(s => !IsMine(s) && written?.Contains(IdOf(s)) != true).Select(s => s is null ? "" : IdOf(s) + Content(s))];

    /// <summary>自己的那幾份整組換掉，其他人的原物件、原順序都不動。內容本來就一樣時回 false。</summary>
    static bool Merge(JsonObject sets, List<JsonObject> fresh)
    {
        var list = List(sets);
        var mine = list.Where(IsMine).ToList();
        if (mine.Count == fresh.Count && fresh.All(f => mine.Exists(m => IdOf(m) == IdOf(f)))) return false; // 編號裡有內容的指紋
        var place = mine.Count > 0 ? list.IndexOf(mine[0]) : list.Count;
        foreach (var old in mine) list.Remove(old);
        foreach (var one in fresh) list.Insert(place++, one);
        return true;
    }

    /// <param name="taken">別人用掉的編號。使用者改過我們放的那份之後，它還留著原本的編號</param>
    static JsonObject Create(ChampionAdvice advice, BuildAdvice build, string suffix, HashSet<string?> taken)
    {
        var skills = build.SkillOrder.Split('>') is [var main, var next, ..] ? $"（主 {main} 副 {next}）" : "";
        var blocks = new JsonArray();
        void Block(string title, IEnumerable<int> items)
        {
            JsonNode?[] entries = [.. items.GroupBy(id => id).Select(g => new JsonObject { ["id"] = g.Key.ToString(), ["count"] = g.Count() })];
            if (entries.Length > 0)
                blocks.Add(new JsonObject { ["type"] = title, ["hideIfSummonerSpell"] = "", ["showIfSummonerSpell"] = "", ["items"] = new JsonArray(entries) });
        }
        Block("出門裝" + skills, build.Starters);
        Block("核心裝備，照順序", build.Core);
        Block("鞋子", build.Boots is { } boots ? [boots] : []);
        Block("後面可以選", build.Later);
        var set = new JsonObject
        {
            ["title"] = advice.Title(build),
            ["type"] = "custom", ["map"] = "any", ["mode"] = "any", ["startedFrom"] = "blank", ["sortrank"] = 0,
            ["associatedChampions"] = new JsonArray(advice.ChampionId),
            ["associatedMaps"] = new JsonArray(12), // 三張大混戰地圖都是 12
            ["preferredItemSlots"] = new JsonArray(),
            ["blocks"] = blocks,
        };
        var print = Print(Content(set));
        string id;
        for (var n = 1; taken.Contains(id = $"{Mine}{advice.ChampionId}-2400{suffix}{(n > 1 ? $"-{n}" : "")}-x{print}"); n++) { }
        set["uid"] = id;
        return set;
    }

    // ───────────── 備份 ─────────────

    static IEnumerable<string> Backups() => Directory.GetFiles(Paths.Backups, "item-sets-*.json").OrderByDescending(File.GetLastWriteTimeUtc);

    /// <summary>上一次幫這個人備份時，有沒有不是我們寫的方案。</summary>
    static bool HadOthers(string who)
    {
        foreach (var file in Backups().Where(f => Path.GetFileName(f).Contains($"-{who}-", StringComparison.Ordinal)))
            try { if (Parse(File.ReadAllBytes(file)) is { } old) return Others(old).Count > 0; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>使用者自己的方案和備份過的都不一樣時才多存一份。所以換再多次英雄，也不會把最初的原稿擠掉。</summary>
    static bool Backup(byte[] original, List<string> others, string who)
    {
        try
        {
            var name = $"-{who}-{Print(string.Join('\n', others))}.json";
            if (Backups().FirstOrDefault(f => f.EndsWith(name, StringComparison.Ordinal)) is { } same)
            {
                // 已經有一樣的了，時間改不了（防毒正在看它）也算備份好
                try { File.SetLastWriteTimeUtc(same, DateTime.UtcNow); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return true;
            }
            File.WriteAllBytes(Path.Combine(Paths.Backups, $"item-sets-{DateTime.Now:yyyyMMdd-HHmmss-fff}{name}"), original);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"出裝方案備份失敗：{e.GetType().Name}"); return false; }

        // 這次的備份已經存好了；舊的清不掉就留到下次
        foreach (var old in Backups().Skip(KeepBackups))
            try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return true;
    }
}
