using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Frostline.Clips;
using Frostline.Mine;
using Frostline.Stats;

namespace Frostline.App;

/// <param name="Part">只給檔案的一段時，是哪一段（Content-Range）</param>
public sealed record ApiReply(int Status, string ContentType, byte[] Body, string Cache = "no-cache", string? Part = null)
{
    public string Reason => Status switch { 200 => "OK", 206 => "Partial Content", _ => "Error" };
    public string Headers => $"Content-Type: {ContentType}\r\nCache-Control: {Cache}" + (Part is null ? "" : $"\r\nAccept-Ranges: bytes\r\nContent-Range: {Part}")
        + (ContentType.StartsWith("text/html") ? "\r\nContent-Security-Policy: " + Policy : "");
    // 網頁只跟主程式拿東西。WebSocket 之類的連線攔截不到，靠這條擋
    const string Policy = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'";
}

/// <summary>主程式會變動、又不屬於任何服務的東西，由 AppHost 給。</summary>
public sealed record ApiSources(Func<LiveState> Live, Func<(bool Running, int Today)> Fill, Func<string?> MyPuuid, Func<long> MemoryBytes, Broadcast? Broadcast = null, Updating? Updates = null, MyGames? Games = null, Clipping? Clips = null, Norms? Norms = null);

/// <summary>https://frostline.local/ 的內容：web/ 的檔案，加上 docs/架構.md 第 3 節的 /api。不碰 WebView2，方便測試。</summary>
public sealed partial class ApiBridge(string webRoot, ISettingsStore settings, IStatsSource stats, IRatingService ratings, ApiSources sources)
{
    const string JsonType = "application/json; charset=utf-8", Forever = "max-age=31536000, immutable";
    static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8", [".js"] = "text/javascript; charset=utf-8",
        [".json"] = JsonType, [".svg"] = "image/svg+xml", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".webp"] = "image/webp", [".ttf"] = "font/ttf",
    };
    [GeneratedRegex("^[A-Za-z0-9._/-]+$")] private static partial Regex SafePath();
    [ThreadStatic] static bool patching;

    /// <summary>目前這次設定變更是不是網頁自己送來的。是的話就不用再通知網頁。</summary>
    public static bool FromPage => patching;

    /// <param name="range">影片播放器一次只要一段，寫在 Range 標頭</param>
    public async Task<ApiReply> HandleAsync(string method, Uri uri, byte[] body, string? range = null)
    {
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        try { return path.StartsWith("/api/") ? await Api(method, path[5..], uri, body, range) : await WebFile(path); }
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

    async Task<ApiReply> Api(string method, string path, Uri uri, byte[] body, string? range)
    {
        var wanted = path switch { "settings" when method == "PUT" => "PUT", "rating/wipe" or "sources/renew" or "broadcast/live" or "broadcast/sound" or "update/check" or "update/apply" or "update/seen" or "games/remove" or "games/restore" or "games/mine" or "games/other" or "games/unsure" or "clips/star" or "clips/delete" or "clips/restore" or "clips/tool" or "clips/trim" or "clips/open" or "clips/join" or "clips/unjoin" => "POST", _ => "GET" };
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
            case "sources" when rest is "" or "renew":
                var asked = rest == "" || await stats.RenewAsync();
                return Ok(new { bracket = settings.Current.Bracket, sources = await stats.GetSourcesAsync(), stats.Updating, asked, paused = stats.Suspended });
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
            case "norms" when sources is { Games: { } games, Norms: { } norms }:
                return Usual(games, norms, rest);
            case "clips" when sources.Clips is { } clips:
                return await Film(clips, rest, body, range);
            case "songs" when sources.Clips is { } clips:
                return await Song(clips.Songs, rest, range);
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

    /// <summary>現在這個帳號的戰績，後面接編號就是那一場的兩隊。刪除、復原、回答是誰打的，一律回最新的整份。</summary>
    static ApiReply Mine(MyGames games, string rest, byte[] body)
    {
        if (long.TryParse(rest, out var id)) return games.TableOf(id) is { } table ? Ok(table) : Problem(404, "這一場還沒有兩隊的數字");
        if (rest is not ("" or "remove" or "restore" or "mine" or "other" or "unsure")) return Problem(404, "沒有這個介面");
        if (rest == "") _ = games.FillStylesAsync();   // 補到了會再通知網頁來拿
        else
        {
            Chosen? chosen;
            try { chosen = JsonSerializer.Deserialize<Chosen>(body, Json.Options); }
            catch (JsonException) { chosen = null; }
            if (chosen?.Ids is not { } ids) return Problem(400, "要求的格式不正確");
            if (rest == "remove") games.Remove(ids);
            else if (rest == "restore") games.Restore(ids);
            else games.Settle(ids, rest switch { "mine" => true, "other" => false, _ => null });
        }
        return Ok(new { games = games.All.Select(Shown), games.Ended, unsure = games.Unsure.Select(Shown), asking = games.Unasked.Count });

        static object Shown(MyGame g) => new { g.Id, g.At, g.Length, g.Champion, g.Style, g.Augments, g.Items, g.Result, g.Score };
    }

    /// <summary>自己玩過的英雄，大家平均打成怎樣；玩最多的先拿。後面接編號是正在看的那一位，他排最前面。</summary>
    static ApiReply Usual(MyGames games, Norms norms, string rest)
    {
        var first = 0;
        if (rest != "" && (!int.TryParse(rest, out first) || first <= 0)) return Problem(400, "編號不正確");
        var (known, busy) = norms.Look([.. from g in games.All where g.Result is Outcome.Win or Outcome.Loss group g by g.Champion into own orderby own.Key == first descending, own.Count() descending select own.Key]);
        return Ok(new { champions = known, busy });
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

    /// <param name="Names">要刪的、或要照順序接起來的那幾段</param>
    sealed record ClipAsk(string? Name = null, IReadOnlyList<string>? Names = null, bool On = false, bool Tall = false, double From = 0, double To = 0, IReadOnlyList<string>? Cuts = null, string? Song = null);

    /// <summary>剪好的影片：清單、影片內容、收藏、縮短、刪除和還原、接成一支、裝 ffmpeg。</summary>
    static async Task<ApiReply> Film(Clipping clips, string rest, byte[] body, string? range)
    {
        if (rest == "") return Ok(new { problem = clips.Trouble, clips.Folder, clips.Joining, clips.Tool, clips = clips.List().Select(Shown) });
        if (rest == "sounds") { var (usual, others) = clips.Sounds(); return Ok(new { usual, others }); }
        if (rest.LastIndexOf('/') is > 0 and var cut)
        {
            if (clips.Find(rest[..cut]) is not { } clip) return Problem(404, "這支影片已經不在了");
            var (file, type) = rest[(cut + 1)..] switch
            {
                "wide" => (clip.Wide, "video/mp4"), "tall" => (clip.Tall, "video/mp4"), "poster" => (clip.Poster, "image/jpeg"), "strip" => (clip.Strip, "image/jpeg"), _ => ("", ""),
            };
            return File.Exists(file) ? await Piece(file, type, range) : Problem(404, "這支影片已經不在了");
        }
        ClipAsk? ask;
        try { ask = JsonSerializer.Deserialize<ClipAsk>(body, Json.Options); }
        catch (JsonException) { ask = null; }
        try
        {
            switch (rest)
            {
                case "star" when ask?.Name is { } name: clips.Star(name, ask.On); return Ok(new { });
                case "delete" when ask?.Names is { } names: clips.Delete(names); return Ok(new { });
                case "restore" when ask?.Names is { } names: return clips.Restore(names) ? Ok(new { }) : Problem(404, "已經在資源回收筒裡了");
                case "tool": clips.Install(); return Ok(new { });
                case "open" when ask is not null: clips.Show(ask.Name, ask.Tall); return Ok(new { });
                case "trim" when ask?.Name is { } name: return await clips.TrimAsync(name, ask.From, ask.To) is { } shorter ? Ok(Shown(shorter)) : Problem(404, "這支影片已經不在了");
                case "join" when ask is { Names: { } names, Cuts: { } cuts }: clips.Join(names, cuts, ask.Song, ask.From); return Ok(new { });
                case "unjoin": clips.StopJoining(); return Ok(new { });
                case "star" or "delete" or "restore" or "open" or "trim" or "join": return Problem(400, "要求的格式不正確");
                default: return Problem(404, "沒有這個介面");
            }
        }
        catch (StopException e) { return Problem(500, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Problem(500, "這支影片正被別的程式用著，關掉再試一次。"); }
    }

    static object Shown(Clip c) => new
    {
        id = c.Name, c.Champion, name = c.ChampionName, c.Label, c.Streak, c.At, c.Length, c.Star, c.Kills, c.Peak, c.Match, c.Parts, wide = File.Exists(c.Wide), tall = File.Exists(c.Tall),
        version = File.GetLastWriteTimeUtc(File.Exists(c.Wide) ? c.Wide : c.Tall).Ticks.ToString("x"), // 縮短後網址要跟著變，才不會放到舊的
    };

    /// <summary>配樂：有哪些歌、歌的內容。</summary>
    static async Task<ApiReply> Song(Songs songs, string rest, string? range)
    {
        if (rest == "") return Ok(songs.All().Select(f => new { id = f.Name, name = Path.GetFileNameWithoutExtension(f.Name), version = f.LastWriteTimeUtc.Ticks.ToString("x") }));
        if (songs.Find(rest) is not { } file) return Problem(404, "這首歌已經不在了");
        return await Piece(file, Path.GetExtension(file).ToLowerInvariant() switch { ".m4a" => "audio/mp4", ".aac" => "audio/aac", ".wav" => "audio/wav", ".flac" => "audio/flac", ".ogg" or ".opus" => "audio/ogg", _ => "audio/mpeg" }, range);
    }

    /// <summary>影片一支幾十 MB，一次最多給 4 MB，播放器會自己再要下一段。</summary>
    static async Task<ApiReply> Piece(string file, string type, string? range)
    {
        const int Most = 4 << 20;
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); // 正在看的也要刪得掉
        var (start, end) = (0L, stream.Length - 1);
        if (range is not null && RangePattern().Match(range) is { Success: true } asked)
        {
            if (asked.Groups[1].Length == 0) start = Math.Max(0, stream.Length - long.Parse(asked.Groups[2].Value)); // 最後那幾個位元組
            else (start, end) = (long.Parse(asked.Groups[1].Value), asked.Groups[2].Length == 0 ? end : Math.Min(end, long.Parse(asked.Groups[2].Value)));
            if (start > end) return new(416, type, [], Part: $"bytes */{stream.Length}");
            end = Math.Min(end, start + Most - 1);
        }
        var bytes = new byte[end - start + 1];
        stream.Position = start;
        await stream.ReadExactlyAsync(bytes);
        return new(range is null ? 200 : 206, type, bytes, type.StartsWith("image/") ? Forever : "no-store", range is null ? null : $"bytes {start}-{end}/{stream.Length}");
    }
    [GeneratedRegex(@"^bytes=(?=.*\d)(\d{0,15})-(\d{0,15})$")] private static partial Regex RangePattern();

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
