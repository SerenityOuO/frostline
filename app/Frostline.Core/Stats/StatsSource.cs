using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Frostline.Client;

namespace Frostline.Stats;

/// <summary>
/// 統計資料與圖片。抓過的檔案存在 data/cache，ARAMKit 的路徑帶雜湊、內容不會變，所以存過就不再問。
/// 英雄排行與海克斯是 ARAMKit、AramHex（國服）和 AramMeta（台服）的平均，算法在 Averages；少了哪一站就用剩下的。
/// 連不上時：GetJson、GetAsset、GetSplash 丟例外；英雄建議、名稱表與台服資料回 null 或空的，原因寫進紀錄。
/// </summary>
public sealed partial class StatsSource : IStatsSource, IDisposable
{
    const string Aramkit = "https://data.aramkit.com/", Taiwan = "https://arammeta.com/api/";
    const string AramHex = "https://raw.githubusercontent.com/czgreat/aramhex-data/";
    const string VersionsPath = "data/versions.json";
    /// <summary>拿了每一張海克斯的人各自的成績，一位英雄 5～11 MB。</summary>
    const string SingleAugments = "-single-augments.json";
    const int KeptChampions = 3;
    static readonly TimeSpan VersionsEvery = TimeSpan.FromHours(6), AramHexEvery = TimeSpan.FromDays(1);
    // AramMeta 的條款只允許每版問幾次：跟上 ARAMKit 的版本後每 4 天問一次，一版三、四次；還沒跟上時每天問，白問三次就也改回 4 天
    static readonly TimeSpan TaiwanEvery = TimeSpan.FromDays(4), TaiwanSoon = TimeSpan.FromDays(1);
    /// <summary>使用者按「更新數據」時，這段時間內問過的就算剛問過。AramMeta 自己也說十分鐘內不會變。</summary>
    static readonly TimeSpan JustAsked = TimeSpan.FromMinutes(10);
    const int TaiwanTries = 3;
    /// <summary>大檔抓到一半斷掉、或換不上去，連續幾次就今天不再抓。來源每次都要從頭給 9 MB。</summary>
    const int TaiwanCuts = 3;
    static readonly TimeSpan MissingFor = TimeSpan.FromHours(1), OfflineFor = TimeSpan.FromMinutes(5);
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(4);
    // ARAMKit 的檔手上沒有時最多等多久：統計檔少了還有另外兩站；名稱和版本少了整頁都出不來，多等一下
    static readonly TimeSpan StatsPatience = TimeSpan.FromSeconds(6), NamesPatience = TimeSpan.FromSeconds(20);
    static readonly Dictionary<string, string> ImageTypes = new()
    {
        [".webp"] = "image/webp", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".svg"] = "image/svg+xml",
    };

    /// <param name="Old">不是清單裡最新的那一版</param>
    sealed record Release(string Version, string DataPath, string ResourcePath, string? Date, long? AllMatches, long? HighMatches, bool Old = false);

    /// <summary>ARAMKit 以外的一站：狀況、總表。沒有參加平均的，總表是空的。</summary>
    /// <param name="Folder">縮小過的檔案放在快取的哪裡</param>
    /// <param name="Time">這份資料的時間，換過就會變；更新還沒做完時不知道，是 default</param>
    /// <param name="Augments">全部英雄的海克斯：第 0 份不分第幾次選，後面四份是第 1～4 次</param>
    sealed record Other(SourceInfo Info, string Folder, DateTime Time, Dictionary<int, Cell> Champions, Dictionary<int, Cell>[] Augments);

    readonly ISettingsStore _settings;
    readonly Downloader _downloader;
    readonly string _root = Paths.Cache;
    readonly Dictionary<string, Task> _running = [];
    readonly ConcurrentDictionary<string, DateTime> _quietUntil = new(); // 404 與連不上的網址、寫不進去的標記檔，過了這個時間才再問
    readonly ConcurrentDictionary<string, bool> _late = new(); // 等過了還沒做完、留在背景的更新
    readonly ConcurrentDictionary<string, (string Path, object Data)> _resources = new();
    readonly List<(string Key, AdviceDetail Advice)> _recent = [];
    int _taiwanCuts;
    long _pressed; // 使用者什麼時候按了「更新數據」。在那之前十分鐘內問過的還算問過，沒問成的不算
    readonly ConcurrentDictionary<string, bool> _failed = new(); // 上次沒問到、或給的東西不能用的那幾站（記的是標記檔）

    /// <param name="polite">對真的網站要隔一下再問；只有測試的假網路不用</param>
    public StatsSource(ISettingsStore settings, HttpMessageHandler? handler = null, bool polite = true)
    {
        _settings = settings;
        _downloader = new Downloader(handler, polite);
    }

    /// <summary>對局中設為真：下載中的立刻中斷，之後只用存過的檔案，沒有就回 null。</summary>
    public bool Suspended { get => _downloader.Suspended; set => _downloader.Suspended = value; }

    public bool Updating => !_late.IsEmpty;

    public long CacheBytes => new DirectoryInfo(_root)
        .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Sum(f => f.Length);

    public void Dispose() => _downloader.Dispose();

    // ───────────── 檔案 ─────────────

    public Task<byte[]?> GetJsonAsync(string path, CancellationToken ct = default) =>
        !SafePath.IsMatch(path) || !path.EndsWith(".json", StringComparison.Ordinal) ? Task.FromResult<byte[]?>(null)
        : path == VersionsPath ? Once(path, VersionsAsync, ct)
        : Once(path, () => AramkitAsync(path), ct);

    public Task<AssetFile?> GetAssetAsync(string path, CancellationToken ct = default) =>
        SafePath.IsMatch(path) && path.StartsWith("assets/", StringComparison.Ordinal) && ImageTypes.TryGetValue(Path.GetExtension(path), out var type)
            ? ImageAsync(Aramkit + path, InCache("ak", path), type, ct) : Task.FromResult<AssetFile?>(null);

    public Task<AssetFile?> GetSplashAsync(int championId, CancellationToken ct = default) =>
        championId > 0 ? ImageAsync($"https://cdn.communitydragon.org/latest/champion/{championId}/splash-art/centered", InCache("splash", $"{championId}.jpg"), "image/jpeg", ct)
            : Task.FromResult<AssetFile?>(null);

    Task<AssetFile?> ImageAsync(string url, string file, string type, CancellationToken ct) =>
        Once(url, async () => await FetchAsync(url, file, image: true) is { } bytes ? new AssetFile(bytes, type) : null, ct);

    async Task<byte[]?> FetchAsync(string url, string file, bool image = false)
    {
        if (Read(file, image) is { } saved) return saved;
        if (IsQuiet(url)) return null;
        var (answer, _) = await _downloader.SaveAsync(url, file, image);
        var bytes = Read(file, image);
        if (bytes is null && answer != Answer.Paused) _quietUntil[url] = DateTime.UtcNow + MissingFor;
        return bytes;
    }

    /// <summary>ARAMKit 的檔案。連不上或太慢時，五分鐘內不再為了沒存過的檔等它；背景只要有一個檔抓到了就恢復。</summary>
    async Task<byte[]?> AramkitAsync(string path)
    {
        var file = InCache("ak", path);
        if (Read(file) is { } saved) return saved;
        if (IsQuiet(Aramkit) && !Suspended) throw new HttpRequestException("ARAMKit 剛剛連不上，等一下再問");
        // 最大的那種檔沒有人在畫面前等。抓得久不代表連不上，不可以害別的檔五分鐘內都不問
        return await InTimeAsync("ak/" + path, DownloadAsync,
            path.EndsWith(SingleAugments, StringComparison.Ordinal) ? Timeout.InfiniteTimeSpan : path.Contains("/stats/") ? StatsPatience : NamesPatience);

        async Task<byte[]?> DownloadAsync()
        {
            try
            {
                var bytes = await FetchAsync(Aramkit + path, file);
                if (bytes is not null) _quietUntil.TryRemove(Aramkit, out _);
                return bytes;
            }
            catch (HttpRequestException e) when (e.StatusCode is null or >= System.Net.HttpStatusCode.InternalServerError) { AramkitDown(); throw; }
        }
    }

    void AramkitDown() => _quietUntil[Aramkit] = DateTime.UtcNow + OfflineFor;

    /// <summary>手上沒有舊資料可用時的等法：過了時間當作連不上。</summary>
    async Task<T> InTimeAsync<T>(string key, Func<Task<T>> work, TimeSpan patience)
    {
        var (done, result) = await WaitAsync(key, work, patience);
        if (done) return result!;
        AramkitDown();
        throw new HttpRequestException("等太久沒有回應");
    }

    /// <summary>等一下就好，沒做完的留在背景。做完以前，後來的人不用再等一次。</summary>
    async Task<(bool Done, T? Result)> WaitAsync<T>(string key, Func<Task<T>> work, TimeSpan patience)
    {
        var running = Once(key, work);
        if (_late.ContainsKey(key) && !running.IsCompleted) return (false, default);
        try { return (true, await running.WaitAsync(patience)); }
        catch (TimeoutException)
        {
            _late[key] = true;
            _ = running.ContinueWith(_ => _late.TryRemove(key, out bool _), TaskContinuationOptions.ExecuteSynchronously);
            return (false, default);
        }
    }

    /// <summary>同一件事同時有很多人要，只做一次。做的人不跟著其中一位取消，因為下載完存了檔，下次就用得到。</summary>
    Task<T> Once<T>(string key, Func<Task<T>> work, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);
        lock (_running)
        {
            if (_running.TryGetValue(key, out var running)) return ((Task<T>)running).WaitAsync(ct);
            var task = Task.Run(work, CancellationToken.None);
            _running[key] = task;
            task.ContinueWith(_ => { lock (_running) _running.Remove(key); }, TaskContinuationOptions.ExecuteSynchronously);
            return task.WaitAsync(ct);
        }
    }

    string InCache(string kind, string path) => Path.Combine(_root, kind, path.Replace('/', Path.DirectorySeparatorChar));

    // 突然斷電可能留下內容全是 0 的檔案。存檔是永久的，所以開頭不對就當作沒有，讓它重抓
    static byte[]? Read(string file, bool image = false)
    {
        if (!File.Exists(file)) return null;
        // 允許刪除：背景更新可能剛好要換掉這個檔
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes.Length > 0 && (image ? bytes[0] != 0 : bytes[0] is (byte)'{' or (byte)'[') ? bytes : null;
    }

    bool IsQuiet(string url) => _quietUntil.TryGetValue(url, out var until) && DateTime.UtcNow < until;

    // 標記檔的內容是 ETag，修改時間是上次問到的時間
    bool AskedWithin(string stamp, TimeSpan time)
    {
        if (IsQuiet(stamp)) return true;
        if (!File.Exists(stamp)) return false;
        var asked = File.GetLastWriteTimeUtc(stamp);
        return asked.Ticks >= Interlocked.Read(ref _pressed) - (_failed.ContainsKey(stamp) ? 0 : JustAsked.Ticks) && (DateTime.UtcNow - asked).Duration() < time;
    }

    /// <summary>記下「問過了」。寫不進去（例如防毒軟體占住）就記在記憶體，不然每次都會重問。</summary>
    void Stamp(string stamp, string text, TimeSpan time)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stamp)!);
            File.WriteAllText(stamp, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"{Path.GetFileName(stamp)} 寫不進去，先記在記憶體：{e.GetType().Name}");
            _quietUntil[stamp] = DateTime.UtcNow + time;
        }
    }

    // 連不上、檔案暫時動不了，或來源改了格式
    static bool IsUnavailable(Exception e) => e is HttpRequestException or IOException or UnauthorizedAccessException
        or JsonException or KeyNotFoundException or InvalidOperationException or FormatException;

    // ───────────── 版本 ─────────────

    async Task<byte[]?> VersionsAsync()
    {
        var file = InCache("ak", VersionsPath);
        var old = Read(file);
        if (IsQuiet(Aramkit + VersionsPath) || (old is not null && (IsQuiet(Aramkit) || AskedWithin(file + ".etag", VersionsEvery)))) return old;
        if (old is null) return await InTimeAsync("versions", RefreshVersionsAsync, NamesPatience);
        var (done, fresh) = await WaitAsync("versions", RefreshVersionsAsync, Patience);
        if (!done) AramkitDown();
        return done ? fresh : old;
    }

    async Task<byte[]?> RefreshVersionsAsync()
    {
        const string url = Aramkit + VersionsPath;
        var file = InCache("ak", VersionsPath);
        string stamp = file + ".etag", incoming = file + ".new";
        var old = Read(file);
        try
        {
            var (answer, etag) = await _downloader.SaveAsync(url, incoming, etag: old is not null && File.Exists(stamp) ? File.ReadAllText(stamp) : "");
            if (answer == Answer.Missing) (_failed[stamp], _quietUntil[url]) = (true, DateTime.UtcNow + MissingFor);
            if (answer is Answer.Missing or Answer.Paused) return old;
            if (answer == Answer.Saved)
            {
                var releases = ReadReleases(File.ReadAllBytes(incoming));
                if (releases.Count == 0) throw new JsonException("版本清單裡沒有可用的版本");
                Swap.File(incoming, file);
                Log.Info($"ARAMKit 出了新的一份：{releases[0].Version} 版，資料到 {releases[0].Date}");
                DeleteOldReleases(releases);
            }
            File.WriteAllText(stamp, etag);
            _quietUntil.TryRemove(Aramkit, out _);
            _failed.TryRemove(stamp, out _);
            return Read(file);
        }
        catch (Exception e) when (old is not null && IsUnavailable(e))
        {
            _failed[stamp] = true;
            Log.Warn($"拿不到最新的版本清單，先用上次的：{e.GetType().Name}");
            _quietUntil[url] = DateTime.UtcNow + OfflineFor;
            if (e is HttpRequestException { StatusCode: null }) AramkitDown();
            return old;
        }
    }

    static List<Release> ReadReleases(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        return [.. from v in doc.RootElement.GetProperty("versions").EnumerateArray()
                   let release = new Release(Text(v, "version"), Text(v, "dataPath"), Text(v, "resourcePath"),
                       Text(v, "dataDate") is { Length: > 0 } date ? date : null, Number(v, "allMatches"), Number(v, "highMatches"))
                   where release.Version != "" && release.DataPath != "" && release.ResourcePath != ""
                   select release];

        // 日期與場數只拿來顯示，寫壞了不可以連整份清單都不能用
        static string Text(JsonElement row, string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        static long? Number(JsonElement row, string name) => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;
    }

    void DeleteOldReleases(List<Release> releases)
    {
        var keep = releases.SelectMany(r => new[] { InCache("ak", r.DataPath), InCache("ak", r.ResourcePath) }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in new[] { InCache("ak", "data"), InCache("ak", "resources") }.Where(Directory.Exists))
            foreach (var folder in Directory.GetDirectories(kind).Where(f => !keep.Contains(f))) Delete(folder);
    }

    static void Delete(string folder)
    {
        try { Swap.Remove(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"舊的統計檔正在使用，下次更新再刪：{e.GetType().Name}"); }
    }

    // 和網頁的 pickVersion() 一樣：設定的版本不在清單裡就用第一個
    async Task<Release?> CurrentReleaseAsync(string wanted)
    {
        if (await GetJsonAsync(VersionsPath) is not { } json) return null;
        var releases = ReadReleases(json);
        return releases.Find(r => r.Version == wanted) is { } chosen ? chosen with { Old = chosen != releases[0] } : releases.FirstOrDefault();
    }

    /// <summary>更新 ARAMKit 以外的一站。不管出什麼錯都只影響那一站，先用手上的檔案。</summary>
    /// <returns>目前這份資料的時間，換過就會變</returns>
    async Task<DateTime> ReadyAsync(string key, Func<Task<DateTime>> refresh)
    {
        try { return (await WaitAsync(key, refresh, Patience)).Result; }
        catch (Exception e) { Log.Warn($"{key} 這次更新不了：{e.GetType().Name}"); return default; }
    }

    // ───────────── 台服（AramMeta） ─────────────

    public async Task<byte[]?> GetTaiwanAsync(string path, CancellationToken ct = default)
    {
        if (!TaiwanPath.IsMatch(path)) return null;
        await TaiwanReadyAsync().WaitAsync(ct);
        return Read(InCache("tw", path + ".json"));
    }

    public Task<IReadOnlyDictionary<int, ChampionDamage>> GetDamageAsync(CancellationToken ct = default)
    {
        var found = new Dictionary<int, ChampionDamage>();
        try
        {
            using var all = JsonDocument.Parse(Read(InCache("tw", "summary.json")) ?? "{}"u8.ToArray());
            if (all.RootElement.At("champions") is { ValueKind: JsonValueKind.Object } champions)
                foreach (var (id, row) in Rows(champions))
                    if (row.Number("physical") is { } physical && row.Number("magic") is { } magic) found[id] = new(physical, magic);
        }
        catch (Exception e) when (IsUnavailable(e)) { Log.Warn($"讀不到各英雄打的是哪種傷害，先不看對面：{e.GetType().Name}"); }
        return Task.FromResult<IReadOnlyDictionary<int, ChampionDamage>>(found);
    }

    public Task<Lineup?> GetLineupAsync(CancellationToken ct = default)
    {
        try
        {
            using var all = JsonDocument.Parse(Read(InCache("tw", "summary.json")) ?? "{}"u8.ToArray());
            return Task.FromResult(Lineup.Read(all.RootElement));
        }
        catch (Exception e) when (IsUnavailable(e)) { Log.Warn($"讀不到台服的陣容規則，選角先只看勝率：{e.GetType().Name}"); return Task.FromResult<Lineup?>(null); }
    }

    Task<DateTime> TaiwanReadyAsync() => ReadyAsync("tw", RefreshTaiwanAsync);

    /// <summary>兩個檔一起拿、都成功才整個資料夾一次換掉，因為每位英雄的檔裡沒有版本號，只能靠總表判斷。</summary>
    async Task<DateTime> RefreshTaiwanAsync()
    {
        string folder = Path.Combine(_root, "tw"), stamp = Path.Combine(folder, "etags.txt"), incoming = folder + ".new", ready = Path.Combine(incoming, "ready");
        string summary = Path.Combine(folder, "summary.json"), champions = Path.Combine(folder, "champion"), freshSummary = Path.Combine(ready, "summary.json"), freshChampions = Path.Combine(ready, "champion");
        // 前兩行是兩個檔的 ETag，第三行是「為了等哪一版、白問過幾次、總表縮成哪一種格式」
        var notes = File.Exists(stamp) ? File.ReadAllLines(stamp) : [];
        var current = notes.Length == 3 && notes[2].Split(' ') is [_, _, TaiwanFiles.Format];
        if (Suspended || IsQuiet(Taiwan) || current && AskedWithin(stamp, TaiwanSoon)) return File.GetLastWriteTimeUtc(stamp);

        var newest = NewestVersion() ?? "?";
        var tries = notes.Length == 3 && notes[2].Split(' ') is [var awaited, var count, ..] && awaited == newest && int.TryParse(count, out var number) ? number : 0;
        if (current && (tries >= TaiwanTries || !Behind(notes[0])) && AskedWithin(stamp, TaiwanEvery)) return File.GetLastWriteTimeUtc(stamp);

        // 一天內又問的是使用者自己按的，不算白問一次，不然自動的會太早放棄
        var pressed = current && (DateTime.UtcNow - File.GetLastWriteTimeUtc(stamp)).Duration() < TaiwanSoon;
        // 總表存壞了、或是舊格式，就不能帶 ETag，不然只會拿到 304，一直都是那一份
        string[] etags = notes.Length >= 2 && Mine() is not null && Directory.Exists(champions) ? [current ? notes[0] : "", notes[1]] : ["", ""];
        var (listed, cut) = (false, false);
        try
        {
            string listFile = Path.Combine(incoming, "tier-list.json"), statsFile = Path.Combine(incoming, "augment-stats.json");
            var list = await _downloader.SaveAsync(Taiwan + "tier-list.json", listFile, etag: etags[0]);
            listed = true;
            var stats = await _downloader.SaveAsync(Taiwan + "champions/augment-stats.json", statsFile, etag: etags[1]);
            if (list.Answer == Answer.Paused || stats.Answer == Answer.Paused) return File.GetLastWriteTimeUtc(stamp);
            if (list.Answer == Answer.Missing || stats.Answer == Answer.Missing) throw new HttpRequestException("來源沒有這份資料了", null, System.Net.HttpStatusCode.NotFound);

            if (list.Answer == Answer.Saved || stats.Answer == Answer.Saved)
            {
                Directory.CreateDirectory(freshChampions);
                if (list.Answer == Answer.Saved) TaiwanFiles.WriteSummary(listFile, freshSummary);
                else File.Copy(summary, freshSummary);
                if (stats.Answer == Answer.Saved) TaiwanFiles.SplitChampions(statsFile, freshChampions);
                else foreach (var file in Directory.GetFiles(champions)) File.Copy(file, Path.Combine(freshChampions, Path.GetFileName(file)));
                try { Replace(ready, folder); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { cut = true; throw; }
                Log.Info("台服統計換成新的一份");
            }
            (etags, _taiwanCuts) = ([list.ETag, stats.ETag], 0);
            _failed.TryRemove(stamp, out _);
        }
        catch (Exception e)
        {
            _failed[stamp] = true;
            Log.Warn($"台服統計這次更新不了，有舊的就先用舊的：{e.GetType().Name}");
            if (cut || e is HttpRequestException { StatusCode: null })
            {
                // 都不算問過。總表拿得到、大檔卻一直斷，就不要整天從頭抓
                if (listed) _taiwanCuts++;
                _quietUntil[Taiwan] = DateTime.UtcNow + (_taiwanCuts < TaiwanCuts ? OfflineFor : TaiwanSoon);
                if (_taiwanCuts >= TaiwanCuts) _taiwanCuts = 0;
                return File.GetLastWriteTimeUtc(stamp);
            }
        }
        finally { Delete(incoming); }
        // 走到這裡代表對方有回應，不管內容能不能用，今天都不再問
        Stamp(stamp, string.Join(Environment.NewLine, [.. etags, $"{newest} {(Behind(etags[0]) ? tries + (pressed ? 0 : 1) : 0)} {TaiwanFiles.Format}"]), TaiwanSoon);
        return File.GetLastWriteTimeUtc(stamp);

        string? Mine() => Look("arammeta", "AramMeta", "台服", "tw", default).Info.Version;
        // 沒有總表的 ETag，就是現在的格式還沒拿到過，和還沒跟上新版本一樣，隔天再問
        bool Behind(string etag) => etag == "" || Mine() is not { } mine || Version.TryParse(newest, out var wanted) && Version.TryParse(mine, out var have) && have < wanted;
    }

    /// <summary>整個資料夾一次換掉。換不上去就把舊的放回原位，不會一半新一半舊。</summary>
    static void Replace(string ready, string folder)
    {
        var old = folder + ".old";
        if (Directory.Exists(folder)) Swap.Folder(folder, old);
        try { Swap.Folder(ready, folder); }
        catch { if (Directory.Exists(old)) Swap.Folder(old, folder); throw; }
        Delete(old);
    }

    /// <summary>手上那份 ARAMKit 版本清單裡最新的一版；還沒抓過、或讀不了是 null。</summary>
    string? NewestVersion()
    {
        try { return Read(InCache("ak", VersionsPath)) is { } json ? ReadReleases(json).FirstOrDefault()?.Version : null; }
        catch (Exception e) when (IsUnavailable(e)) { return null; }
    }

    // ───────────── 國服第二站（AramHex） ─────────────

    Task<DateTime> AramHexReadyAsync(string bracket) => ReadyAsync("hex/" + bracket, () => RefreshAramHexAsync(bracket));

    /// <summary>目錄檔裡的 seq 變了才下載。兩個檔都拿到、雜湊都對，才整組換掉舊的。</summary>
    async Task<DateTime> RefreshAramHexAsync(string bracket)
    {
        string folder = InCache("hex", bracket), summary = Path.Combine(folder, "summary.json"), tried = folder + ".tried", incoming = folder + ".new";
        if (Suspended || IsQuiet(AramHex)) return File.GetLastWriteTimeUtc(summary);
        var seq = "";
        try
        {
            if (await Once("hex/latest", AramHexIndexAsync) is not { } index) return File.GetLastWriteTimeUtc(summary);
            seq = $"{index.Seq}";
            if (Read(summary) is { } old && HasSeq(old, index.Seq))
            {
                _failed.TryRemove(tried, out _);
                return File.GetLastWriteTimeUtc(summary);
            }
            // 內容有問題的那一份，當天不再重抓
            if (AskedWithin(tried, AramHexEvery) && (IsQuiet(tried) || File.ReadAllText(tried) == seq)) return File.GetLastWriteTimeUtc(summary);
            if (!SafePath.IsMatch(index.Path)) throw new FormatException("AramHex 的路徑不正確");

            var kind = bracket == "high" ? "bands/high/" : "";
            string heroes = Path.Combine(incoming, "heroes.json"), augments = Path.Combine(incoming, "hero_augments.json"), ready = Path.Combine(incoming, "ready");
            foreach (var file in new[] { heroes, augments })
            {
                var answer = await AramHexFileAsync(index, kind + Path.GetFileName(file), file);
                if (answer == Answer.Paused) return File.GetLastWriteTimeUtc(summary);
                if (answer == Answer.Missing) throw new FormatException("檔案沒了，或和目錄寫的雜湊不同");
            }
            AramHexFiles.Shrink(heroes, augments, index, ready);
            Swap.Folder(ready, folder);
            _failed.TryRemove(tried, out _);
            Log.Info($"AramHex 換成新的一份：{index.Version} 版，資料到 {index.Date}");
        }
        catch (Exception e)
        {
            _failed[tried] = true;
            Log.Warn($"AramHex 統計這次更新不了，有舊的就先用舊的：{e.GetType().Name}");
            if (e is HttpRequestException { StatusCode: null }) _quietUntil[AramHex] = DateTime.UtcNow + OfflineFor;
            else if (seq != "") Stamp(tried, seq, AramHexEvery);
        }
        finally { Delete(incoming); }
        return File.GetLastWriteTimeUtc(summary);

        static bool HasSeq(byte[] json, long seq)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.GetProperty("seq").GetInt64() == seq;
            }
            catch (Exception e) when (IsUnavailable(e)) { return false; } // 存到一半的舊檔，重新下載才會好
        }
    }

    /// <summary>抓一個檔並核對雜湊。目錄一天只問一次，main 上的檔可能已經換成下一份，對不上時改拿這一份自己的標籤。</summary>
    /// <returns>Missing 代表兩邊都沒有對得上的</returns>
    async Task<Answer> AramHexFileAsync(AramHexFiles.Index index, string name, string file)
    {
        foreach (var branch in new[] { "main", $"data-v{index.Seq}" })
        {
            var (answer, _) = await _downloader.SaveAsync($"{AramHex}{branch}/{index.Path}/{name}", file);
            if (answer == Answer.Paused || (answer == Answer.Saved && AramHexFiles.Matches(file, index.Hashes[name]))) return answer;
        }
        return Answer.Missing;
    }

    /// <summary>目錄檔，一天最多問一次。對方有回應就算問過，不管內容能不能用。</summary>
    async Task<AramHexFiles.Index?> AramHexIndexAsync()
    {
        string file = InCache("hex", "latest.json"), stamp = file + ".etag", incoming = file + ".new";
        if (!AskedWithin(stamp, AramHexEvery))
        {
            var etag = File.Exists(stamp) && Saved() is not null ? File.ReadAllText(stamp) : "";
            try
            {
                var (answer, fresh) = await _downloader.SaveAsync(AramHex + "main/latest.json", incoming, etag: etag);
                if (answer == Answer.Paused) return null;
                if (answer == Answer.Missing) throw new HttpRequestException("來源沒有這份資料了", null, System.Net.HttpStatusCode.NotFound);
                if (answer == Answer.Saved)
                {
                    AramHexFiles.ReadIndex(File.ReadAllBytes(incoming));
                    Swap.File(incoming, file);
                }
                etag = fresh;
                _failed.TryRemove(stamp, out _);
            }
            catch (Exception e) when (e is not HttpRequestException { StatusCode: null })
            {
                _failed[stamp] = true;
                Log.Warn($"AramHex 的目錄檔不能用，先用上次的：{e.GetType().Name}");
            }
            Stamp(stamp, etag, AramHexEvery);
        }
        return Saved();

        // 存到一半的當作沒有，明天才會不帶 ETag 重新拿一份
        AramHexFiles.Index? Saved()
        {
            try { return Read(file) is { } json ? AramHexFiles.ReadIndex(json) : null; }
            catch (Exception e) when (IsUnavailable(e)) { return null; }
        }
    }

    // ───────────── 哪幾站參加平均 ─────────────

    /// <summary>ARAMKit 以外的兩站。看舊版本時只用 ARAMKit，就不為了它們連線。</summary>
    /// <param name="wanted">設定裡選的版本</param>
    async Task<(Other AramHex, Other AramMeta)> OthersAsync(Release? release, string bracket, string wanted)
    {
        DateTime[] times = release is { Old: true } ? [default, default] : await Task.WhenAll(AramHexReadyAsync(bracket), TaiwanReadyAsync());
        Other hex = Look("aramhex", "AramHex", "國服", "hex/" + bracket, times[0]), taiwan = Look("arammeta", "AramMeta", "台服", "tw", times[1]);
        // 拿不到 ARAMKit 的版本清單時沒有對象可以比：照使用者選的版本，沒選就用兩站中比較新的
        var version = release?.Version ?? (wanted != "latest" ? wanted
            : new[] { hex.Info.Version, taiwan.Info.Version }.MaxBy(v => Version.TryParse(v, out var number) ? number : null));
        return (Join(hex), Join(taiwan));

        // 版本要和正在看的一樣才能參加；AramMeta 只有全部玩家的數字，看高分段時不能混進來。不能參加的總表清空
        Other Join(Other site)
        {
            var reason = site.Info.Version is null ? "missing" : release is { Old: true } ? "old" : site.Info.Version != version ? "version"
                : bracket == "high" && site.Info.Id == "arammeta" ? "bracket" : null;
            return reason is null ? site : site with { Info = site.Info with { Used = false, Reason = reason }, Champions = [], Augments = SiteData.ByStage(null) };
        }
    }

    /// <summary>讀手上的總表，還沒決定這一站能不能參加。</summary>
    Other Look(string id, string name, string server, string folder, DateTime time)
    {
        string? version = null, date = null;
        Dictionary<int, Cell> champions = [];
        var augments = SiteData.ByStage(null);
        try
        {
            if (Read(InCache(folder, "summary.json")) is { } json)
            {
                using var doc = JsonDocument.Parse(json);
                champions = SiteData.Cells(doc.RootElement.GetProperty("champions"));
                if (doc.RootElement.TryGetProperty("augments", out var all)) augments = SiteData.ByStage(all);
                if (doc.RootElement.TryGetProperty("date", out var day)) date = day.GetString();
                version = doc.RootElement.GetProperty("version").GetString();
            }
        }
        catch (Exception e) { Log.Warn($"{name} 的總表讀不了，這次不用它：{e.GetType().Name}"); }

        // 每場十個人
        var info = new SourceInfo(id, name, server, version, date, version is null ? null : champions.Values.Sum(c => c.Games) / 10, true, null);
        return new(info, folder, time, champions, augments);
    }

    /// <summary>另一站對這位英雄的資料；沒有參加平均、或沒有這位英雄是 null。只有海克斯讀不了的話，勝率還是要算進去，才會和英雄排行一樣。</summary>
    (SiteData? Data, JsonElement? Augments) OtherChampion(Other site, int id)
    {
        if (!site.Champions.TryGetValue(id, out var champion)) return (null, null);
        try
        {
            if (Read(InCache(site.Folder, $"champion/{id}.json")) is { } json && JsonSerializer.Deserialize<JsonElement>(json) is var rows)
                return (SiteData.FromOther(champion, site.Augments[0], rows), rows);
        }
        catch (Exception e) { Log.Warn($"{site.Info.Name} 的英雄資料讀不了，這次不用它的海克斯：{e.GetType().Name}"); }
        return (SiteData.FromOther(champion, site.Augments[0], null), null);
    }

    public Task<IReadOnlyList<SourceInfo>> GetSourcesAsync(CancellationToken ct = default)
    {
        var settings = _settings.Current;
        return Once<IReadOnlyList<SourceInfo>>($"sources/{settings.Bracket}/{settings.Version}", async () =>
        {
            var release = await ReleaseOrNullAsync(settings.Version);
            var others = OthersAsync(release, settings.Bracket, settings.Version);
            var used = release is not null && await AramkitRanksAsync(release, settings.Bracket) is { Count: > 0 };
            var (hex, taiwan) = await others;
            return [new("aramkit", "ARAMKit", "國服", release?.Version, release?.Date, settings.Bracket == "high" ? release?.HighMatches : release?.AllMatches,
                used, used ? null : "missing"), hex.Info, taiwan.Info];
        }, ct);
    }

    // 出了新的一份時，第一個要用的人才不用等：總表和名稱先拿好，每位英雄的等真的要看才拿
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await GetChampionRanksAsync(ct);
        await GetAugmentAveragesAsync(ct);
        await QuietlyAsync("名稱", async release =>
        {
            await ChampionsAsync(release);
            await AugmentsAsync(release);
            await StylesAsync(release);
            return await ItemsAsync(release);
        });
    }

    public async Task<bool> RenewAsync(CancellationToken ct = default)
    {
        _quietUntil.Clear(); // 剛剛連不上的也再試一次
        Interlocked.Exchange(ref _pressed, DateTime.UtcNow.Ticks);
        if (Suspended) return false; // 打完之後第一次自己更新就會去問，不用再按一次
        var (online, bracket, all) = (_downloader.Online, _settings.Current.Bracket, true);
        // 平常每一站最多等四秒，沒做完就先用舊的；現在有人在等結果，要等到真的做完。版本清單先問，台服要看它才知道跟上了沒
        var versions = InCache("ak", VersionsPath) + ".etag";
        if (!AskedWithin(versions, VersionsEvery)) await Finish("versions", RefreshVersionsAsync);
        await Task.WhenAll(Finish("hex/" + bracket, () => RefreshAramHexAsync(bracket)), Finish("tw", RefreshTaiwanAsync));
        await RefreshAsync(ct);
        string[] stamps = [versions, InCache("hex", "latest.json") + ".etag", InCache("hex", bracket) + ".tried", Path.Combine(_root, "tw", "etags.txt")];
        return all && !online.IsCancellationRequested && !stamps.Any(_failed.ContainsKey);

        async Task Finish<T>(string key, Func<Task<T>> work)
        {
            try { await Once(key, work, ct); }
            catch (Exception e) when (IsUnavailable(e)) { all = false; Log.Warn($"{key} 這次更新不了：{e.GetType().Name}"); }
        }
    }

    // ───────────── 整理好的資料 ─────────────

    public Task<IReadOnlyDictionary<int, AugmentInfo>> GetAugmentsAsync(CancellationToken ct = default) =>
        Once<IReadOnlyDictionary<int, AugmentInfo>>("augments", async () => await QuietlyAsync("海克斯名稱", AugmentsAsync) ?? [], ct);

    public Task<StyleOf?> GetStyleOfAsync(CancellationToken ct = default) =>
        QuietlyAsync<StyleOf>("裝備", async release => await ItemsAsync(release) is { } shop ? bought => CoreStyle.Of(bought, shop) : null);

    public Task<IReadOnlyDictionary<int, (string Name, string IconPath)>> GetChampionNamesAsync(CancellationToken ct = default) =>
        Once<IReadOnlyDictionary<int, (string Name, string IconPath)>>("champions", async () => await QuietlyAsync("英雄名稱", ChampionsAsync) ?? [], ct);

    public async Task<IReadOnlyDictionary<int, ChampionRank>> GetChampionRanksAsync(CancellationToken ct = default) =>
        (await GetChampionAveragesAsync(ct)).ToDictionary(c => c.Key, c => c.Value.Average);

    public Task<IReadOnlyDictionary<int, ChampionAverage>> GetChampionAveragesAsync(CancellationToken ct = default)
    {
        var settings = _settings.Current;
        return Once<IReadOnlyDictionary<int, ChampionAverage>>($"ranks/{settings.Bracket}/{settings.Version}",
            async () => await RanksAsync(await ReleaseOrNullAsync(settings.Version), settings.Bracket, settings.Version), ct);
    }

    /// <param name="release">拿不到 ARAMKit 的版本清單是 null，只算另外兩站</param>
    async Task<Dictionary<int, ChampionAverage>> RanksAsync(Release? release, string bracket, string wanted)
    {
        var others = OthersAsync(release, bracket, wanted);
        var aramkit = release is null ? [] : await AramkitRanksAsync(release, bracket);
        var (hex, taiwan) = await others;
        return Rank(aramkit, hex.Champions, taiwan.Champions, TierOf);
    }

    public Task<IReadOnlyList<IReadOnlyDictionary<int, ChampionAverage>>> GetAugmentAveragesAsync(CancellationToken ct = default)
    {
        var settings = _settings.Current;
        return Once<IReadOnlyList<IReadOnlyDictionary<int, ChampionAverage>>>($"augment-ranks/{settings.Bracket}/{settings.Version}", async () =>
        {
            var release = await ReleaseOrNullAsync(settings.Version);
            var others = OthersAsync(release, settings.Bracket, settings.Version);
            var aramkit = release is null ? SiteData.ByStage(null) : await AramkitAugmentsAsync(release, settings.Bracket);
            var (_, taiwan) = await others;
            return [.. aramkit.Select((cells, n) => Rank(cells, [], taiwan.Augments[n], grade => grade))];
        }, ct);
    }

    /// <summary>名次照平均勝率重排，分級的分界從 ARAMKit 這次的分級推出來，再套到平均勝率上。</summary>
    /// <param name="tier">S～D 要怎麼叫</param>
    static Dictionary<int, ChampionAverage> Rank(Dictionary<int, Cell> aramkit, Dictionary<int, Cell> hex, Dictionary<int, Cell> taiwan, Func<string?, string?> tier)
    {
        var cuts = Averages.Cuts(aramkit.Values);
        var all = from id in aramkit.Keys.Union(hex.Keys).Union(taiwan.Keys)
                  let a = aramkit.GetValueOrDefault(id)
                  let b = hex.GetValueOrDefault(id)
                  let c = taiwan.GetValueOrDefault(id)
                  let mixed = Averages.Mix(a, b, c)
                  orderby mixed.Rate descending
                  select (Id: id, WinRate: mixed.Rate, mixed.Evidence, Samples: a.Games + b.Games + c.Games, Sites: new BySite<SiteRate>(Rate(a), Rate(b), Rate(c)));
        return all.Select((x, i) => (x.Id, Average: new ChampionAverage(new(i + 1, tier(Averages.Grade(x.WinRate, cuts)), x.WinRate, x.Samples), x.Sites, x.Evidence)))
            .ToDictionary(x => x.Id, x => x.Average);

        static SiteRate? Rate(Cell cell) => cell.Games > 0 ? new(cell.Rate, cell.Games) : null;
    }

    /// <summary>ARAMKit 自己的英雄排行；拿不到是空的，不影響另外兩站。</summary>
    async Task<Dictionary<int, Cell>> AramkitRanksAsync(Release release, string bracket)
    {
        using var ranking = await StatsAsync(release, bracket, "champion-rankings", "英雄排行");
        try { return SiteData.Graded(ranking?.RootElement.GetProperty("rows")); }
        catch (Exception e) when (IsUnavailable(e)) { Log.Warn($"ARAMKit 的英雄排行格式變了：{e.GetType().Name}"); return []; }
    }

    /// <summary>ARAMKit 自己的海克斯排行，份數和 SiteData.ByStage 一樣；拿不到都是空的。</summary>
    async Task<Dictionary<int, Cell>[]> AramkitAugmentsAsync(Release release, string bracket)
    {
        using var ranking = await StatsAsync(release, bracket, "augment-rankings", "海克斯排行");
        try
        {
            if (ranking?.RootElement is not { } root) return SiteData.ByStage(null);
            var stages = root.GetProperty("stages");
            return [SiteData.Graded(root.GetProperty("all")), .. Enumerable.Range(1, 4).Select(n => SiteData.Graded(stages.GetProperty($"{n}")))];
        }
        catch (Exception e) when (IsUnavailable(e)) { Log.Warn($"ARAMKit 的海克斯排行格式變了：{e.GetType().Name}"); return SiteData.ByStage(null); }
    }

    /// <summary>來源的英雄分級是 S～D，玩家習慣講 T0～T4。</summary>
    static string? TierOf(string? letter) => letter switch { "S" => "T0", "A" => "T1", "B" => "T2", "C" => "T3", "D" => "T4", _ => null };

    public async Task<ChampionAdvice?> GetAdviceAsync(int championId, CancellationToken ct = default) => (await GetAdviceDetailAsync(championId, ct))?.Advice;

    public Task<AdviceDetail?> GetAdviceDetailAsync(int championId, CancellationToken ct = default)
    {
        var settings = _settings.Current;
        return Once($"advice/{championId}/{settings.Bracket}/{settings.Version}",
            () => QuietlyAsync("英雄建議", release => AdviceAsync(release, championId, settings.Bracket), settings.Version), ct);
    }

    Task<Release?> ReleaseOrNullAsync(string version) => QuietlyAsync("版本清單", release => Task.FromResult<Release?>(release), version);

    /// <param name="version">要看哪一版；不給就照現在的設定。要用設定當鍵的一定要給，等待期間設定可能又換了</param>
    async Task<T?> QuietlyAsync<T>(string what, Func<Release, Task<T?>> work, string? version = null) where T : class
    {
        try { return await CurrentReleaseAsync(version ?? _settings.Current.Version) is { } release ? await work(release) : null; }
        catch (Exception e) when (IsUnavailable(e)) { Log.Warn($"拿不到{what}：{e.GetType().Name}"); return null; }
    }

    async Task<AdviceDetail?> AdviceAsync(Release release, int id, string bracket)
    {
        // 另外兩站換新資料之後鍵會跟著變，留在記憶體的舊建議就不會再被用到
        var (hex, taiwan) = await OthersAsync(release, bracket, release.Version);
        var key = $"{id}/{bracket}/{release.DataPath}/{release.Old}/{hex.Time.Ticks}/{taiwan.Time.Ticks}";
        lock (_recent)
        {
            var at = _recent.FindIndex(x => x.Key == key);
            if (at >= 0)
            {
                var hit = _recent[at];
                _recent.RemoveAt(at);
                _recent.Add(hit);
                return hit.Advice;
            }
        }

        if (await ChampionsAsync(release) is not { } champions || !champions.TryGetValue(id, out var champion)) return null;
        if (await AugmentsAsync(release) is not { } augments || await ItemsAsync(release) is not { } items) return null;
        var styles = await StylesAsync(release);
        using var details = await StatsAsync(release, bracket, $"champion-details/{id}", "這位英雄的詳情");
        using var ranking = await StatsAsync(release, bracket, "augment-rankings", "海克斯排行");
        var usual = details is null ? (await AramkitRanksAsync(release, bracket)).GetValueOrDefault(id) : default;
        var (hexData, _) = OtherChampion(hex, id);
        var (taiwanData, taiwanRows) = OtherChampion(taiwan, id);
        if (details is null && hexData is null && taiwanData is null) return null;
        var sites = new BySite<SiteData>(SiteData.FromAramkit(details?.RootElement, ranking?.RootElement, usual), hexData, taiwanData);
        var advice = AdviceBuilder.Build(id, champion.Name, champion.IconPath, augments, items, styles, details?.RootElement, sites, taiwanRows);
        // 少了一份、或有一站還在更新的不留，下次再試
        if (details is null || ranking is null || (!release.Old && (hex.Time == default || taiwan.Time == default))) return advice;
        lock (_recent)
        {
            _recent.Add((key, advice));
            if (_recent.Count > KeptChampions) _recent.RemoveAt(0);
        }
        return advice;
    }

    public Task<Fit?> GetFitAsync(int championId, CancellationToken ct = default)
    {
        var settings = _settings.Current;
        return Once($"fit/{championId}/{settings.Bracket}/{settings.Version}", async () =>
        {
            var fit = await QuietlyAsync("各種搭配的成績", release => FitAsync(release, championId, settings.Bracket), settings.Version);
            // 接著就要打一場，程式閒著的時候可能很久都不回收。先離開讀檔的那一串呼叫，不然整份原始資料還被抓著，放不掉
            await Task.Yield();
            GC.Collect();
            return fit;
        }, ct);
    }

    async Task<Fit?> FitAsync(Release release, int id, string bracket)
    {
        using var details = await StatsAsync(release, bracket, $"champion-details/{id}", "這位英雄的詳情");
        if (details is null || await ItemsAsync(release) is not { } items) return null;
        try
        {
            if (await GetJsonAsync($"{release.DataPath}/stats/{bracket}/champion-details/{id}{SingleAugments}") is { } single) return Fit.Read(details.RootElement, single, items);
        }
        catch (Exception e) when (IsUnavailable(e)) { Log.Warn($"拿不到各張海克斯底下的成績，先只看兩張一起拿的：{e.GetType().Name}"); }
        return Fit.Read(details.RootElement, null, items);
    }

    /// <summary>ARAMKit 的統計檔。拿不到是 null，不影響另外兩站。</summary>
    async Task<JsonDocument?> StatsAsync(Release release, string bracket, string file, string what)
    {
        try { return await GetJsonAsync($"{release.DataPath}/stats/{bracket}/{file}.json") is { } json ? JsonDocument.Parse(json) : null; }
        catch (Exception e) when (IsUnavailable(e)) { Log.Warn($"拿不到 ARAMKit 的{what}，先用其他站的：{e.GetType().Name}"); return null; }
    }

    Task<Dictionary<int, AugmentInfo>?> AugmentsAsync(Release release) => ResourceAsync(release, "augments", all =>
        Rows(all).ToDictionary(x => x.Id, x => new AugmentInfo(x.Id, Name(x.Row), x.Row.GetProperty("rarity").GetString()!, Icon(x.Row))));

    Task<Dictionary<int, (string Name, string IconPath)>?> ChampionsAsync(Release release) => ResourceAsync(release, "champions", all =>
        Rows(all).ToDictionary(x => x.Id, x => (Name(x.Row), Icon(x.Row))));

    Task<Dictionary<int, ItemInfo>?> ItemsAsync(Release release) => ResourceAsync(release, "items", all => Rows(all).ToDictionary(x => x.Id, x => ItemInfo.Read(x.Row)));

    /// <summary>流派的中文名。拿不到就先用代號，不要因此整份建議都沒有。</summary>
    async Task<Dictionary<string, string>> StylesAsync(Release release)
    {
        try { return await ResourceAsync(release, "archetypes", all => all.EnumerateObject().ToDictionary(x => x.Name, x => Name(x.Value))) ?? []; }
        catch (Exception e) when (IsUnavailable(e)) { Log.Warn($"拿不到流派的名稱：{e.GetType().Name}"); return []; }
    }

    static IEnumerable<(int Id, JsonElement Row)> Rows(JsonElement all) => all.EnumerateObject().Select(x => (int.Parse(x.Name), x.Value));
    static string Name(JsonElement row) => row.GetProperty("name").GetString()!.Trim();
    static string Icon(JsonElement row) => row.GetProperty("icon").GetString()!;

    /// <summary>資源檔整理成小表留在記憶體，每種只留一個版本。</summary>
    async Task<T?> ResourceAsync<T>(Release release, string name, Func<JsonElement, T> convert) where T : class
    {
        var path = $"{release.ResourcePath}/zh-TW/resources/{name}.json";
        if (_resources.TryGetValue(name, out var kept) && kept.Path == path) return (T)kept.Data;
        if (await GetJsonAsync(path) is not { } json) return null;
        using var doc = JsonDocument.Parse(json);
        var data = convert(doc.RootElement);
        _resources[name] = (path, data);
        return data;
    }

    // 每一段都不能是空的、也不能用點開頭：擋掉 ..、開頭的斜線與隱藏檔
    [GeneratedRegex(@"\A(?!.*\.\.)[A-Za-z0-9_-][A-Za-z0-9._-]*(/[A-Za-z0-9_-][A-Za-z0-9._-]*)*\z")]
    private static partial Regex SafePath { get; }

    [GeneratedRegex(@"\A(summary|champion/[0-9]{1,6})\z")]
    private static partial Regex TaiwanPath { get; }
}
