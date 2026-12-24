using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Frostline.Update;

/// <summary>網頁看到的樣子。From、To 是版本線的兩端，沒有新版是 null。</summary>
/// <param name="State">none 沒有新版 | checking | downloading | ready 下載好了 | failed 上次沒換成 | done 剛換好、還沒看過改了什麼 | dev 開發版，不更新自己</param>
/// <param name="Seen">「沒有更新成功」已經看過了，標題列不用再提</param>
public sealed record UpdateView(string State, string Version, string? From = null, string? To = null, double Progress = 0, IReadOnlyList<Change>? Changes = null, string? Problem = null, bool Seen = false, string? Busy = null);

/// <summary>
/// 找新版、下載、核對，並記住換到哪一步。只負責把安裝檔準備好；什麼時候換由 App 的 Updating 決定，換檔是安裝檔自己做（tools/installer/Update.cs）。
/// 東西都放在 data/update：update.json 是這裡記的，result.json 是安裝檔留下的結果，讀完就刪。
/// </summary>
public sealed class Updater : IDisposable
{
    const string Repository = "SerenityOuO/frostline";
    const int Switches = 3;       // 一次下載最多換幾條連線
    const long Enough = 1 << 20;  // 每秒不到這麼多就算太慢
    const long Room = 500L << 20; // 安裝檔約 80 MB，解開約 200 MB，再留一點
    static readonly TimeSpan Stall = TimeSpan.FromSeconds(30), Rest = TimeSpan.FromHours(12), Fresh = TimeSpan.FromDays(3);

    /// <summary>要跨過重開記住的事。舊版寫、新版讀，所以欄位只能加，不能改意思。</summary>
    sealed record Saved
    {
        public Release? Release { get; init; }     // 查到的新版
        public string? ETag { get; init; }
        public string? Sha { get; init; }          // 有值代表安裝檔下載好、核對過
        public string? Told { get; init; }         // 通知過的版本
        public int Tries { get; init; }            // 這一版換過幾次
        public DateTime Tried { get; init; }
        public string? Problem { get; init; }      // 上次為什麼沒換成
        public bool Again { get; init; }           // 晚點再試有機會成功
        public bool Asked { get; init; }           // 是使用者自己按的
        public bool Seen { get; init; }
        public Version? Skip { get; init; }        // 換完版本對不上的那一版，不要一直換
        public Finished? Done { get; init; }
    }
    sealed record Finished(Version From, Version To, IReadOnlyList<Change> Changes, DateTime At);
    sealed record Result(bool Ok = false, string? From = null, string? To = null, bool Asked = false, string? Problem = null, bool Again = false);

    readonly Version current;
    readonly string folder, api, files;
    readonly HttpClient http;
    readonly Lock gate = new();
    readonly SemaphoreSlim working = new(1), wake = new(0);
    readonly CancellationTokenSource gone = new();
    CancellationTokenSource online = new();
    Saved saved = new();
    Version? confirmed; // 這次打開之後，親自問到「最新的就是它」的那一版。放了好幾天的安裝檔不能直接裝：那一版可能已經收回了
    double? progress;
    bool checking, unfinished, unproven;
    string? trouble;

    public event Action? Changed;
    /// <summary>這次是換完檔才打開的：從哪一版到哪一版、有沒有換成。</summary>
    public (Version From, Version To, bool Ok)? Arrived { get; private set; }
    /// <summary>設定關著時不找新版。</summary>
    public Func<bool> Enabled { get; init; } = () => true;
    /// <summary>現在的網路是計量付費的。</summary>
    public Func<bool> Metered { get; init; } = () => false;
    public TimeSpan First { get; init; } = TimeSpan.FromSeconds(15);
    internal TimeSpan Every { get; init; } = TimeSpan.FromHours(6);
    internal TimeSpan Later { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>每隔這麼久看一次下載快不快。</summary>
    internal TimeSpan Watch { get; init; } = TimeSpan.FromSeconds(8);

    /// <param name="from">測試時換成這台電腦上的假發行頁</param>
    /// <param name="unproven">剛換完檔打開的：呼叫 Settle 之前什麼紀錄都不動。這一版萬一開不起來會換回舊版，舊版要靠這些紀錄知道試過了，不然會一直重複換</param>
    public Updater(Version current, string folder, HttpMessageHandler? handler = null, Uri? from = null, bool unproven = false)
    {
        if (from is not null && !(from.Host == "127.0.0.1" && from.Scheme == "http")) throw new ArgumentException("測試用的發行頁只能在 127.0.0.1");
        (this.current, this.folder, this.unproven) = (current, folder, unproven);
        (api, files) = from is null ? ($"https://api.github.com/repos/{Repository}/releases/latest", $"https://github.com/{Repository}/releases/download/") : (new Uri(from, "latest").AbsoluteUri, from.AbsoluteUri);
        http = new(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10), UseCookies = false, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30) }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 4 << 20 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Frostline"); // GitHub 規定要有名稱
        Load();
    }

    string Setup(Release release) => Path.Combine(folder, $"Frostline-Setup-{release.Version}.exe");
    Release? Next => saved.Release is { } r && r.Version > current && r.Version != saved.Skip ? r : null;
    bool Downloaded => saved.Sha is not null && Next is { } r && File.Exists(Setup(r));
    /// <summary>自動換的時候，晚點再試就會好的先不說，試了三次都不行才說。</summary>
    bool Failed => Next is not null && saved.Problem is not null && (saved.Asked || !saved.Again || saved.Tries >= 3);

    /// <summary>安裝檔準備好了，而且確定還是最新的。</summary>
    public bool Ready { get { lock (gate) return Downloaded && confirmed == Next!.Version; } }
    /// <summary>可以不問使用者就換：準備好了，而且不是剛失敗過。</summary>
    public bool MayApply { get { lock (gate) return Ready && !Failed && (saved.Tries == 0 || DateTime.UtcNow - saved.Tried >= Rest); } }

    public UpdateView View
    {
        get
        {
            lock (gate)
            {
                var mine = current.ToString(3);
                if (Next is { } next && (Failed || Ready || progress is not null || unfinished))
                    return new(Failed ? "failed" : Ready ? "ready" : "downloading", mine, mine, next.Version.ToString(3), progress ?? 0, next.Changes, Failed ? trouble ?? $"{saved.Problem}。現在還是 {mine}，設定和紀錄都在。" : null, Failed && saved.Seen);
                if (checking) return new("checking", mine);
                return saved.Done is { } done && done.To == current && DateTime.UtcNow - done.At < Fresh
                    ? new("done", mine, done.From.ToString(3), mine, 1, done.Changes) : new("none", mine, Problem: trouble);
            }
        }
    }

    // ── 什麼時候找 ──

    /// <summary>開始自己定時找新版，有就先下載好。</summary>
    public void Start() => _ = LoopAsync();

    async Task LoopAsync()
    {
        var due = DateTime.UtcNow + First;
        try
        {
            while (true)
            {
                var idle = Paused || !Enabled();
                var left = due - DateTime.UtcNow;
                await wake.WaitAsync(idle ? Timeout.InfiniteTimeSpan : left > TimeSpan.Zero ? left : TimeSpan.Zero, gone.Token);
                if (Paused || !Enabled() || DateTime.UtcNow < due && !unfinished) continue;
                unfinished = false;
                due = DateTime.UtcNow + (await AskAsync() && await FetchAsync() ? Every : Later);
            }
        }
        catch (Exception) when (gone.IsCancellationRequested) { }
    }

    /// <summary>設定改了，或可以連網了，重新看一次該不該找。</summary>
    public void Wake() => wake.Release();

    /// <summary>選角和對局中設為真：立刻中斷下載，之後都不連網；設回假就接著做。</summary>
    public bool Paused
    {
        get => online.IsCancellationRequested;
        set
        {
            if (value == Paused) return;
            if (value) online.Cancel();
            else { online = new(); Wake(); }
        }
    }

    // ── 找新版 ──

    /// <summary>問 GitHub 最新是哪一版。</summary>
    /// <param name="asked">使用者自己按的，連不上要說</param>
    public async Task<bool> AskAsync(bool asked = false)
    {
        await working.WaitAsync(gone.Token);
        try
        {
            if (Paused) { unfinished = true; if (asked) trouble = "打完再檢查"; return false; }
            var ct = online.Token;
            (trouble, checking) = (null, asked);
            if (asked) Changed?.Invoke();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, gone.Token);
            limit.CancelAfter(Stall);
            using var request = new HttpRequestMessage(HttpMethod.Get, api);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            if (saved is { ETag: { } tag, Release: not null }) request.Headers.TryAddWithoutValidation("If-None-Match", tag);
            using var reply = await http.SendAsync(request, limit.Token);
            if (reply.StatusCode != HttpStatusCode.NotModified)
            {
                reply.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await reply.Content.ReadAsByteArrayAsync(limit.Token));
                Found(Release.Read(json.RootElement, files), reply.Headers.ETag?.ToString());
            }
            lock (gate) confirmed = saved.Release?.Version;
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException or OperationCanceledException && !gone.IsCancellationRequested)
        {
            if (Paused) unfinished = true;
            else Log.Info($"這次沒有問到有沒有新版（{e.GetType().Name}）");
            if (asked) trouble = "現在連不上 GitHub，晚點再試";
            return false;
        }
        finally { checking = false; working.Release(); Changed?.Invoke(); }
    }

    void Found(Release? release, string? etag)
    {
        lock (gate)
        {
            var old = saved.Release;
            if (release is null || release.Version <= current)
            {
                if (old is null) return;
                saved = saved with { Release = null, ETag = null, Sha = null, Tries = 0, Problem = null };
                Log.Info("沒有新版了");
            }
            else if (release.Version != old?.Version)
            {
                saved = saved with { Release = release, ETag = etag, Sha = null, Tries = 0, Problem = null, Seen = false };
                Log.Info($"有新版 {release.Version}");
            }
            // 同一版重新上傳過檔案的話，手上的就不能用了
            else saved = saved with { Release = release, ETag = etag, Sha = (release.Size, release.Digest) == (old.Size, old.Digest) ? saved.Sha : null };
            Clean();
            Save();
        }
    }

    // ── 下載 ──

    /// <summary>有新版而且還沒下載就下載、核對。沒有事要做也算成功。</summary>
    public async Task<bool> FetchAsync(bool asked = false)
    {
        await working.WaitAsync(gone.Token);
        try
        {
            if (Paused) { unfinished = true; return false; }
            var ct = online.Token;
            if (Next is not { } release || Downloaded || confirmed != release.Version) return true;
            if (!asked && Metered()) { Log.Info("現在是計量付費的網路，先不下載新版"); return true; }
            if (!HasRoom()) { Log.Warn("磁碟空間不夠，沒有下載新版"); if (asked) trouble = "磁碟剩不到 500 MB，先空出一點再更新"; return true; }
            (progress, trouble) = (0, null);
            Changed?.Invoke();
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, gone.Token);
            try
            {
                var sha = await LoadAsync(release, both.Token);
                lock (gate) { saved = saved with { Sha = sha }; Save(); }
                Log.Info($"新版 {release.Version} 下載好了，檢查碼正確");
                return true;
            }
            catch (InvalidDataException)
            {
                if (asked) trouble = "下載的檔案不對，這次先不更新";
                return true; // 馬上再試多半還是不對，等下一次再看
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { unfinished = true; return false; }
            catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException)
            {
                Log.Info($"新版沒有下載完，晚點接著下載（{e.GetType().Name}）");
                if (asked) trouble = "下載到一半斷了，晚點會接著下載";
                return false;
            }
        }
        finally { progress = null; working.Release(); Changed?.Invoke(); }
    }

    static InvalidDataException Unusable(string why)
    {
        Log.Warn($"下載的新版不能用：{why}");
        return new(why);
    }

    /// <summary>下載到 .part，核對過才改成正式的檔名。回傳檢查碼。</summary>
    async Task<string> LoadAsync(Release release, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Stall);
        string list;
        try { list = await http.GetStringAsync(release.Sums, limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new HttpRequestException("等太久沒有回應"); }
        var want = Release.Sum(list, Release.SetupName) ?? throw Unusable("沒有附檢查碼");
        if (release.Digest is { } digest && digest != want) throw Unusable("兩份檢查碼不一樣");

        Directory.CreateDirectory(folder);
        var part = Setup(release) + ".part";
        for (var attempt = 0; ; attempt++)
        {
            await DownloadAsync(release, part, ct);
            if (await HashAsync(part, ct) == want) break;
            await FreeAsync(() => { File.Delete(part); return true; }, ct); // 接續的那一半可能是壞的，從頭再抓一次
            if (attempt > 0) throw Unusable("檢查碼對不上");
        }
        Swap.File(part, Setup(release));
        return want;
    }

    /// <summary>GitHub 偶爾會有一條連線中途變得很慢，另開一條就正常。太慢就換一條接著下載；換了幾次都一樣，就是網路本來就慢，不再換。</summary>
    async Task DownloadAsync(Release release, string part, CancellationToken ct)
    {
        for (var left = Switches; !await PullAsync(release, part, left > 0, ct); left--) Log.Info("下載新版的連線太慢，換一條接著下載");
    }

    /// <summary>用一條連線下載，從已經有的地方接著。太慢、該換一條時回假。</summary>
    async Task<bool> PullAsync(Release release, string part, bool picky, CancellationToken ct)
    {
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have == release.Size) return true;
        if (have > release.Size) have = 0;
        var begun = false; // 開始有資料了
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            stall.CancelAfter(Stall);
            using var request = new HttpRequestMessage(HttpMethod.Get, release.Setup);
            if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
            using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            reply.EnsureSuccessStatusCode();
            if (reply.StatusCode != HttpStatusCode.PartialContent || reply.Content.Headers.ContentRange?.From != have) have = 0;
            await using var from = await reply.Content.ReadAsStreamAsync(stall.Token);
            await using var to = await FreeAsync(() => new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read), stall.Token);
            begun = true;
            picky &= have > 0 || reply.Headers.AcceptRanges.Contains("bytes"); // 不能接續的話，換一條就要從頭來
            var patience = picky ? Watch : Stall;
            var buffer = new byte[128 << 10];
            var (told, since, mark) = (Environment.TickCount64, Environment.TickCount64, have);
            stall.CancelAfter(patience);
            for (int read; (read = await from.ReadAsync(buffer, stall.Token)) > 0;)
            {
                if ((have += read) > release.Size) throw Unusable("檔案比說好的大");
                await to.WriteAsync(buffer.AsMemory(0, read), ct);
                stall.CancelAfter(patience);
                progress = (double)have / release.Size;
                var now = Environment.TickCount64;
                if (picky && now - since >= Watch.TotalMilliseconds)
                {
                    var got = have - mark;
                    if (got * 1000 < Enough * (now - since) && release.Size - have > got) return false; // 再一下就好了的話不換
                    (since, mark) = (now, have);
                }
                if (now - told < 200) continue;
                told = now;
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (picky && begun) return false;
            throw new HttpRequestException("等太久沒有資料");
        }
        if (have < release.Size) throw new HttpRequestException("下載到一半斷了");
        return true;
    }

    /// <summary>防毒會打開剛寫好的檔案來掃，約 50 毫秒，這時會說被別人占著，等一下再試就好。換連線時剛關好就要再打開，特別容易碰到。</summary>
    static async Task<T> FreeAsync<T>(Func<T> what, CancellationToken ct)
    {
        for (var left = 50; ; left--)
        {
            try { return what(); }
            catch (Exception e) when (left > 0 && (e.HResult & 0xFFFF) is 5 or 32 or 33) { }
            await Task.Delay(100, ct);
        }
    }

    static async Task<string> HashAsync(string file, CancellationToken ct = default)
    {
        await using var stream = await FreeAsync(() => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan), ct);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }

    bool HasRoom()
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace > Room; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return true; } // 看不出來就試試看
    }

    // ── 要換檔了 ──

    /// <summary>交出安裝檔的位置：確定還是最新的，內容也再核對一次。少了什麼就先補；不行就是 null，原因在 View 裡。</summary>
    public async Task<string?> TakeAsync()
    {
        if (!Ready && !(await AskAsync(true) && await FetchAsync(true)) || !Ready) return null;
        var (release, sha) = (saved.Release!, saved.Sha);
        try { if (await HashAsync(Setup(release)) == sha) return Setup(release); }
        catch (IOException) { }
        Log.Warn("下載好的新版內容變了，重新下載");
        lock (gate) { saved = saved with { Sha = null }; Clean(); Save(); }
        return null;
    }

    /// <summary>真的要開始換了。安裝檔中途被關掉、沒留下結果時，靠這個知道試過。</summary>
    public void Trying()
    {
        lock (gate) { saved = saved with { Tries = saved.Tries + 1, Tried = DateTime.UtcNow, Problem = null, Seen = false }; Save(); }
    }

    /// <summary>安裝檔根本沒跑起來。</summary>
    public void Blocked(string why, bool asked)
    {
        Log.Warn($"沒有更新成功：{why}");
        lock (gate) { saved = saved with { Problem = why, Again = false, Asked = asked, Seen = false }; Save(); }
        Changed?.Invoke();
    }

    /// <summary>每個新版只回一次真：該通知使用者了。</summary>
    public bool Tell()
    {
        lock (gate)
        {
            if (!Ready || Failed || saved.Told == $"{Next!.Version}") return false;
            saved = saved with { Told = $"{Next.Version}" };
            Save();
            return true;
        }
    }

    /// <summary>使用者看過了：「已更新」收起來，「沒有更新成功」不再掛在標題列。</summary>
    public void Look()
    {
        lock (gate) { saved = saved with { Done = null, Seen = true }; Save(); }
        Changed?.Invoke();
    }

    // ── 記錄 ──

    string Notebook => Path.Combine(folder, "update.json");
    string Report => Path.Combine(folder, "result.json");

    void Load()
    {
        saved = Read<Saved>(Notebook) ?? new();
        if (Read<Result>(Report) is not { } last) return;
        Version.TryParse(last.From, out var from);
        Version.TryParse(last.To, out var to);
        if (from is null || to is null) return;
        Arrived = (from, to, last.Ok);
        if (last.Ok && to == current)
        {
            Log.Info($"從 {from} 更新到 {to}");
            saved = new() { Done = last.Asked ? null : new(from, to, saved.Release?.Version == to ? saved.Release.Changes : [], DateTime.UtcNow) };
        }
        else if (last.Ok) saved = saved with { Skip = to }; // 換好了，版本卻不是說好的那個
        else if (from == current)
        {
            Log.Warn($"沒有更新到 {to}：{last.Problem}");
            saved = saved.Release?.Version == to ? saved with { Problem = last.Problem ?? "不知道哪裡出錯", Again = last.Again, Asked = last.Asked, Seen = false }
                : saved with { Skip = to }; // 之前的紀錄不見了，不知道試過幾次。寧可跳過這一版，也不要一直重複換
        }
        if (!unproven) Settle();
    }

    /// <summary>這一版確定開得起來了，把換檔的結果記下來。</summary>
    public void Settle()
    {
        lock (gate)
        {
            unproven = false;
            Save();
            try { File.Delete(Report); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // 下次再讀到也是同樣的結果
        }
    }

    static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(file), Json.Options) : null; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    void Save()
    {
        if (unproven) return;
        try
        {
            Directory.CreateDirectory(folder);
            var temp = Notebook + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(saved, Json.Options));
            Swap.File(temp, Notebook);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"更新的進度沒有存到：{e.GetType().Name}"); }
    }

    /// <summary>留著要用的那一份，其他版本的安裝檔都刪掉。還有刪不掉的就回假。</summary>
    public bool Clean()
    {
        if (unproven || !Directory.Exists(folder)) return true;
        var clean = true;
        string? keep, name;
        lock (gate) keep = Next is { } r ? Path.GetFileName(Setup(r)) : null;
        foreach (var file in Directory.GetFiles(folder, "Frostline-Setup-*"))
        {
            if (keep is not null && (name = Path.GetFileName(file)) is not null && (name == keep || name == keep + ".part")) continue;
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { clean = false; }
        }
        return clean;
    }

    public void Dispose()
    {
        gone.Cancel();
        online.Cancel();
        http.Dispose();
    }
}
