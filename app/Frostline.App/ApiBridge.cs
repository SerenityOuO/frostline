using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Frostline.Mine;

namespace Frostline.App;

public sealed record ApiReply(int Status, string ContentType, byte[] Body, string Cache = "no-cache")
{
    public string Headers => $"Content-Type: {ContentType}\r\nCache-Control: {Cache}" + (ContentType.StartsWith("text/html") ? "\r\nContent-Security-Policy: " + Policy : "");
    // 網頁只跟主程式拿東西。WebSocket 之類的連線攔截不到，靠這條擋
    const string Policy = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'";
}

/// <summary>主程式會變動、又不屬於任何服務的東西，由 AppHost 給。</summary>
public sealed record ApiSources(Func<LiveState> Live, Func<(bool Running, int Today)> Fill, Func<string?> MyPuuid, Func<long> MemoryBytes, Broadcast? Broadcast = null, Updating? Updates = null, MyGames? Games = null);

/// <summary>https://frostline.local/ 的內容：web/ 的檔案，加上 docs/架構.md 第 3 節的 /api。不碰 WebView2，方便測試。</summary>
public sealed partial class ApiBridge(string webRoot, ISettingsStore settings, IStatsSource stats, IRatingService ratings, ApiSources sources)
{
    const string JsonType = "application/json; charset=utf-8", Forever = "max-age=31536000, immutable";
    static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8", [".js"] = "text/javascript; charset=utf-8",
        [".json"] = JsonType, [".svg"] = "image/svg+xml", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".webp"] = "image/webp", [".woff2"] = "font/woff2",
    };
    [GeneratedRegex("^[A-Za-z0-9._/-]+$")] private static partial Regex SafePath();
    [ThreadStatic] static bool patching;

    /// <summary>目前這次設定變更是不是網頁自己送來的。是的話就不用再通知網頁。</summary>
    public static bool FromPage => patching;

    public async Task<ApiReply> HandleAsync(string method, Uri uri, byte[] body)
    {
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        try { return path.StartsWith("/api/") ? await Api(method, path[5..], uri, body) : await WebFile(path); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return Unreachable(); }
        catch (Exception e)
        {
            // 只記是哪一類路徑：後半段可能是玩家代號或名字，不可以寫進紀錄檔
            Log.Warn($"處理網頁要求（{(path.StartsWith("/api/") ? path[5..].Split('/')[0] : "檔案")}）時出錯：{e.GetType().Name}");
            return Problem(500, "程式處理這筆資料時出錯");
        }
    }

    async Task<ApiReply> WebFile(string path)
    {
        var file = Path.GetFullPath(Path.Combine(webRoot, path == "/" ? "index.html" : path.TrimStart('/')));
        if (!file.StartsWith(Path.GetFullPath(webRoot) + Path.DirectorySeparatorChar) || !File.Exists(file)) return Problem(404, "沒有這個檔案");
        return new(200, Types.GetValueOrDefault(Path.GetExtension(file), "application/octet-stream"), await File.ReadAllBytesAsync(file));
    }

    async Task<ApiReply> Api(string method, string path, Uri uri, byte[] body)
    {
        var wanted = path switch { "settings" when method == "PUT" => "PUT", "rating/wipe" or "broadcast/live" or "broadcast/sound" or "update/check" or "update/apply" or "update/seen" or "games/remove" or "games/restore" => "POST", _ => "GET" };
        if (method != wanted) return Problem(405, "這個路徑不支援這種要求");
        var (area, rest) = path.IndexOf('/') is var cut and > 0 ? (path[..cut], path[(cut + 1)..]) : (path, "");
        switch (area)
        {
            case "ak":
                return Safe(rest) && rest.EndsWith(".json") ? Raw(await stats.GetJsonAsync(rest)) : Problem(400, "路徑不正確");
            case "img":
                return Safe(rest) && rest.StartsWith("assets/") ? Asset(await stats.GetAssetAsync(rest)) : Problem(400, "路徑不正確");
            case "splash":
                return int.TryParse(rest, out var champion) && champion > 0 ? Asset(await stats.GetSplashAsync(champion)) : Problem(400, "編號不正確");
            case "avg":
                return await AverageAsync(rest);
            case "sources" when rest == "":
                return Ok(new { bracket = settings.Current.Bracket, sources = await stats.GetSourcesAsync(), stats.Updating });
            case "settings" when rest == "":
                return method == "GET" ? Ok(settings.Current) : Patch(body);
            case "live" when rest == "":
                return Ok(sources.Live());
            case "about" when rest == "":
                return Ok(new { version = Version, cacheMB = Megabytes(stats.CacheBytes), memoryMB = Megabytes(sources.MemoryBytes()) });
            case "rating" when Features.Ratings:
                return Rating(rest, uri);
            case "broadcast" when sources.Broadcast is { } broadcast:
                return Live(broadcast, rest, body);
            case "update" when sources.Updates is { } updates:
                return await Renew(updates, rest, body);
            case "games" when sources.Games is { } games:
                return Mine(games, rest, body);
            default:
                return Problem(404, "沒有這個介面");
        }
    }

    ApiReply Patch(byte[] body)
    {
        patching = true;
        try
        {
            using var patch = JsonDocument.Parse(body);
            return patch.RootElement.ValueKind == JsonValueKind.Object ? Ok(settings.Patch(patch.RootElement)) : Problem(400, "設定的格式不正確");
        }
        catch (JsonException) { return Problem(400, "設定的格式不正確"); }
        finally { patching = false; }
    }

    sealed record Ask(bool On, string Name = "", int Process = 0, bool Only = false);

    /// <summary>直播的開關和聲音清單。改完一律回最新的樣子。</summary>
    static ApiReply Live(Broadcast broadcast, string rest, byte[] body)
    {
        if (rest != "")
        {
            Ask? ask;
            try { ask = JsonSerializer.Deserialize<Ask>(body, Json.Options); }
            catch (JsonException) { ask = null; }
            if (ask is null) return Problem(400, "要求的格式不正確");
            if (rest == "live") broadcast.Switch(ask.On);
            else if (rest != "sound") return Problem(404, "沒有這個介面");
            else if (ask.Name is { Length: > 0 and <= 260 }) broadcast.SetSound(ask.Name, ask.Process, ask.Only, ask.On);
            else return Problem(400, "要求的格式不正確");
        }
        return Ok(new { broadcast.Running, sounds = Broadcast.CanCarrySound ? broadcast.Sounds() : null });
    }

    sealed record Chosen(IReadOnlyList<long>? Ids);

    /// <summary>自己的戰績。刪除、復原完一律回最新的整份。</summary>
    static ApiReply Mine(MyGames games, string rest, byte[] body)
    {
        if (rest is not ("" or "remove" or "restore")) return Problem(404, "沒有這個介面");
        if (rest == "") _ = games.FillStylesAsync();   // 補到了會再通知網頁來拿
        else
        {
            Chosen? chosen;
            try { chosen = JsonSerializer.Deserialize<Chosen>(body, Json.Options); }
            catch (JsonException) { chosen = null; }
            if (chosen?.Ids is not { } ids) return Problem(400, "要求的格式不正確");
            if (rest == "remove") games.Remove(ids);
            else games.Restore(ids);
        }
        return Ok(new { games = games.All.Select(g => new { g.Id, g.At, g.Length, g.Champion, g.Style, g.Augments, g.Items, g.Result }), games.Ended });
    }

    /// <summary>霜線自己的更新。一律回最新的狀況；下載在背景繼續，有變化會另外通知網頁。</summary>
    static async Task<ApiReply> Renew(Updating updates, string rest, byte[] body)
    {
        if (rest is not ("" or "check" or "apply" or "seen")) return Problem(404, "沒有這個介面");
        if (updates.Updater is { } updater)
        {
            if (rest == "check" && await updater.AskAsync(asked: true)) _ = updater.FetchAsync(asked: true);
            if (rest == "seen") updater.Look();
            if (rest == "apply")
            {
                UpdateLine? line;
                try { line = JsonSerializer.Deserialize<UpdateLine>(body, Json.Options); }
                catch (JsonException) { line = null; }
                if (line is null) return Problem(400, "要求的格式不正確");
                if (updates.HandOver is not { } go || !await go(line)) return Problem(409, "現在不能更新");
            }
        }
        var (now, show, arriving) = updates.Look();
        return Ok(new { now.State, now.Version, now.From, now.To, now.Progress, now.Changes, now.Problem, now.Seen, now.Busy, show, arriving });
    }

    /// <summary>各站平均後的數字，加上每一站自己的。和浮窗用的是同一次計算，提升就是浮窗上寫的那個。</summary>
    async Task<ApiReply> AverageAsync(string rest)
    {
        // 這份是用哪些站的哪一份資料算的。要在算之前問：中間剛好換了新資料，網頁頂多多問一次，不會把舊數字當成新的
        var made = await stats.GetSourcesAsync();
        if (rest == "champions")
        {
            var all = await stats.GetChampionAveragesAsync();
            return all.Count == 0 ? Unreachable() : Ok(new { sources = made, champions = Ranked(all) });
        }
        if (rest == "augments")
        {
            var lists = await stats.GetAugmentAveragesAsync();
            return lists.All(l => l.Count == 0) ? Unreachable() : Ok(new { sources = made, all = Ranked(lists[0]), stages = Enumerable.Range(1, 4).ToDictionary(n => $"{n}", n => Ranked(lists[n])) });
        }
        if (!rest.StartsWith("champion/")) return Problem(404, "沒有這個介面");
        if (!int.TryParse(rest[9..], out var id) || id <= 0) return Problem(400, "編號不正確");
        if (await stats.GetAdviceDetailAsync(id) is not { } one) return Problem(404, "沒有這份資料");
        return Ok(new
        {
            sources = made, id, one.Advice.WinRate, one.Sites,
            augments = new { all = Rows(one.Advice.Augments, 0), stages = one.Advice.AugmentsByStage.ToDictionary(s => $"{s.Key}", s => Rows(s.Value, s.Key)) },
        });

        static IEnumerable<object> Ranked(IReadOnlyDictionary<int, ChampionAverage> list) => list.OrderBy(r => r.Value.Average.Rank)
            .Select(r => new { id = r.Key, r.Value.Average.Rank, r.Value.Average.Tier, r.Value.Average.WinRate, r.Value.Average.Samples, r.Value.Evidence, r.Value.Sites });

        IEnumerable<object> Rows(IReadOnlyDictionary<int, AugmentAdvice> list, int stage) => list.Values.OrderByDescending(a => a.Value).Select(a => new
        {
            a.Id, tier = a.Tier == "" ? null : a.Tier, gain = a.Value, a.Samples, a.Evidence, a.General,
            sites = one.Augments[stage].GetValueOrDefault(a.Id) ?? new(null, null, null),
        });
    }

    ApiReply Rating(string rest, Uri uri)
    {
        if (rest == "overview")
        {
            // 閒時補資料的進度在 LiveCoordinator，不在 RatingService，所以在這裡併進去
            var overview = JsonSerializer.SerializeToNode(ratings.GetOverview(sources.MyPuuid()), Json.Options)!.AsObject();
            var (running, today) = sources.Fill();
            overview["fill"] = new JsonObject { ["enabled"] = settings.Current.IdleFill, ["running"] = running, ["today"] = today };
            return Ok(overview);
        }
        if (rest == "wipe") { ratings.Wipe(); return Ok(new { }); }
        if (rest == "find")
        {
            var text = uri.Query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith("q="))?[2..] ?? "";
            return Ok(ratings.Find(Uri.UnescapeDataString(text.Replace('+', ' ')).Trim()));
        }
        if (rest.StartsWith("player/")) return ratings.GetPlayer(rest[7..]) is { } player ? Ok(player) : Problem(404, "這台電腦沒有存過這位玩家");
        return Problem(404, "沒有這個介面");
    }

    public static string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
    static bool Safe(string path) => SafePath().IsMatch(path) && !path.Contains("..");
    static long Megabytes(long bytes) => (long)Math.Round(bytes / 1048576.0);
    static ApiReply Ok(object value) => new(200, JsonType, JsonSerializer.SerializeToUtf8Bytes(value, Json.Options));
    static ApiReply Raw(byte[]? json) => json is null ? Problem(404, "沒有這份資料") : new(200, JsonType, json);
    static ApiReply Asset(AssetFile? file) => file is null ? Problem(404, "沒有這張圖") : new(200, file.ContentType, file.Bytes, Forever);
    static ApiReply Unreachable() => Problem(502, "資料網站暫時連不上，請稍後再試");
    static ApiReply Problem(int status, string why) => new(status, JsonType, JsonSerializer.SerializeToUtf8Bytes(new { error = why }, Json.Options));
}
