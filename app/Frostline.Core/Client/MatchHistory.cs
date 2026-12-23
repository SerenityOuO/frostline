using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace Frostline.Client;

/// <summary>
/// 對戰紀錄。直接問 SGP，一次請求 20 局、每局 10 人；連續失敗才退回客戶端介面。
/// 進入對局後，進行中與新的查詢一律丟 OperationCanceledException，直到對局結束。
/// </summary>
public sealed class MatchHistory : IMatchHistory, IDisposable
{
    static readonly Uri RealServer = new("https://apse1-red.pp.sgp.pvp.net");
    const string Product = "/match-history-query/v1/products/lol/";
    const int GapMs = 500, KeepMatches = 400;

    readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip,
        AllowAutoRedirect = false, // 轉址可能把權杖帶到別的主機
    }) { Timeout = Timeout.InfiniteTimeSpan };
    readonly Uri _server;
    readonly LcuHttp _lcu;
    readonly SemaphoreSlim _slots = new(2), _tokenGate = new(1);
    readonly object _gate = new();
    readonly ConcurrentDictionary<long, MatchRecord> _known = new();
    readonly HiddenSlots _hidden = new();

    CancellationTokenSource _open = new();
    bool _paused;
    string? _token;
    DateTime _tokenUntil;
    long _nextTurn, _waitUntil, _skipServerUntil;
    int _failures;

    internal MatchHistory(ClientOptions options, LcuHttp lcu)
    {
        _server = options.Checked().SgpBase ?? RealServer;
        _lcu = lcu;
    }

    /// <summary>查完一個人：puuid 與戰績裡的名字，沒有戰績時名字是 null。</summary>
    internal event Action<string, string?, string?>? Answered;

    // ── 對局中暫停 ──

    internal void Pause()
    {
        lock (_gate)
        {
            if (_paused) return;
            _paused = true;
            _ = _open.CancelAsync(); // 不在這裡直接執行等待者的後續程式，呼叫的人可能正拿著鎖
        }
    }

    internal void Resume()
    {
        lock (_gate)
        {
            if (!_paused) return;
            _paused = false;
            _open = new();
        }
    }

    CancellationTokenSource Enter(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_paused) throw new OperationCanceledException("對局中不查戰績");
            return CancellationTokenSource.CreateLinkedTokenSource(ct, _open.Token);
        }
    }

    // ── 查詢 ──

    public async Task<HistoryResult> GetRecentAsync(string puuid, int startIndex = 0, int count = 20, CancellationToken ct = default)
    {
        if (!Features.Ratings) return new(HistoryStatus.Failed, []);
        if (Roster.IsBlank(puuid)) return new(HistoryStatus.Empty, []);
        using var scope = Enter(ct);
        var who = Uri.EscapeDataString(puuid);
        IReadOnlyList<MatchRecord>? games = null;
        var hidden = false;
        if (await AskServerAsync($"player/{who}/SUMMARY?startIndex={startIndex}&count={count}&tag=q_2400", scope.Token) is { } answer)
            (games, hidden) = (answer.Games, answer.AnyPrivate);
        else if (ServerIsDown)
        {
            var list = await _lcu.ReadAsync($"/lol-match-history/v1/products/lol/{who}/matches?begIndex={startIndex}&endIndex={startIndex + count - 1}", scope.Token);
            if (list.ValueKind == JsonValueKind.Object) games = [.. list.At("games").List("games").Select(ClientMatches.FromGame)];
        }

        MatchRecord[] kept = [.. (games ?? []).Where(m => Modes.IsMayhem(m.QueueId)).Select(Keep)];
        var name = kept.SelectMany(m => m.Players).FirstOrDefault(p => p.Puuid == puuid && p.Name is not null);
        Answered?.Invoke(puuid, name?.Name, name?.Tag);
        return new(games is null ? HistoryStatus.Failed : kept.Length > 0 ? HistoryStatus.Ok : hidden ? HistoryStatus.Private : HistoryStatus.Empty, kept);
    }

    public async Task<MatchRecord?> GetMatchAsync(long gameId, CancellationToken ct = default)
    {
        if (!Features.Ratings) return null;
        using var scope = Enter(ct);
        if (_known.TryGetValue(gameId, out var known) && known.Players.Count == 10) return known;
        if (await AskServerAsync($"TW2_{gameId}/SUMMARY", scope.Token) is { } answer) return answer.Games.Select(Keep).FirstOrDefault();
        if (!ServerIsDown) return null;
        var game = await _lcu.ReadAsync($"/lol-match-history/v1/games/{gameId}", scope.Token);
        return game.ValueKind == JsonValueKind.Object ? Keep(ClientMatches.FromGame(game)) : null;
    }

    /// <summary>一起排的人歷史局重疊很多，同一局只留一份。</summary>
    MatchRecord Keep(MatchRecord match)
    {
        match = Mask(match);
        if (match.Players.Count < 10) return match;
        if (_known.Count >= KeepMatches) _known.Clear();
        return _known.GetOrAdd(match.GameId, match);
    }

    /// <summary>對局中隱藏的人，打完後戰績會有身分，在這裡拿掉：puuid 變空字串、名字變 null。</summary>
    internal MatchRecord Mask(MatchRecord match) => _hidden.In(match.GameId) is { } slots
        ? match with { Players = [.. match.Players.Select(p => slots.Contains(p.ChampionId) ? p with { Puuid = "", Name = null, Tag = null } : p)] } : match;

    internal void Hide(long gameId, IEnumerable<int> champions) => _hidden.Add(gameId, champions);
    internal int[]? HiddenIn(long gameId) => _hidden.In(gameId);

    // ── 對 SGP 的請求 ──

    bool ServerIsDown => Environment.TickCount64 < Interlocked.Read(ref _skipServerUntil);

    /// <summary>試過仍失敗回 null；查無資料回空的結果。</summary>
    async Task<MatchParser?> AskServerAsync(string path, CancellationToken ct)
    {
        if (ServerIsDown) return null;
        await _slots.WaitAsync(ct);
        try
        {
            var (renewed, retries, waits) = (false, 0, 0);
            while (true)
            {
                await WaitTurnAsync(ct);
                if (await TokenAsync(ct) is not { } token) return Fail("還拿不到登入權杖");
                var (status, answer, wait) = await SendAsync(path, token, ct);
                switch (status)
                {
                    case 200 or 404:
                        Interlocked.Exchange(ref _failures, 0);
                        return answer ?? new();
                    case 401 or 403 when !renewed:
                        renewed = true;
                        ForgetToken(token);
                        break;
                    case 429 when waits++ < 2:
                        Log.Warn($"戰績伺服器要求稍等 {wait.TotalSeconds:0} 秒");
                        Interlocked.Exchange(ref _waitUntil, Environment.TickCount64 + (long)wait.TotalMilliseconds);
                        break;
                    case 0 or 500 or 502 or 503 or 504 when retries < 2:
                        await Task.Delay(TimeSpan.FromSeconds(++retries), ct);
                        break;
                    default:
                        return Fail(status == 0 ? "連不上或逾時" : $"狀態 {status}");
                }
            }
        }
        finally { _slots.Release(); }
    }

    MatchParser? Fail(string reason)
    {
        Log.Warn("查戰績失敗，" + reason);
        // 客戶端介面每查一人會多吃 8～10 MB 又不還，所以只在 SGP 真的不能用時頂替，5 分鐘後再試回來
        if (Interlocked.Increment(ref _failures) >= 3)
        {
            Interlocked.Exchange(ref _failures, 0);
            Interlocked.Exchange(ref _skipServerUntil, Environment.TickCount64 + 5 * 60_000);
            Log.Warn("連續 3 次失敗，先改用客戶端的戰績");
        }
        return null;
    }

    /// <summary>每次請求至少隔半秒；被要求稍等的期間全部一起停。</summary>
    async Task WaitTurnAsync(CancellationToken ct)
    {
        while (true)
        {
            long wait;
            lock (_slots)
            {
                var now = Environment.TickCount64;
                wait = Math.Max(_nextTurn, Interlocked.Read(ref _waitUntil)) - now;
                if (wait <= 0) { _nextTurn = now + GapMs; return; }
            }
            await Task.Delay((int)wait, ct);
        }
    }

    async Task<(int Status, MatchParser? Answer, TimeSpan Wait)> SendAsync(string path, string token, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var uri = new Uri(_server, Product + path);
        if (!MayCarryToken(uri)) throw new InvalidOperationException("權杖不可以送到這個主機");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Accept.Add(new("application/json"));
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var retry = response.Headers.RetryAfter;
            var wait = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(60);
            if (response.StatusCode != HttpStatusCode.OK) return ((int)response.StatusCode, null, wait);
            await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
            return (200, await MatchParser.ReadAsync(body, limit.Token), default);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException) { return (0, null, default); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (0, null, default); }
    }

    /// <summary>權杖只能送到 Riot 的 SGP；本機只有模擬模式會用到，因為真的位址是寫死的。</summary>
    public static bool MayCarryToken(Uri uri) =>
        (uri.Scheme == "https" && uri.Host.EndsWith(".sgp.pvp.net", StringComparison.OrdinalIgnoreCase)) || ClientOptions.IsLoopback(uri);

    // ── 權杖：只放記憶體 ──

    async Task<string?> TokenAsync(CancellationToken ct)
    {
        if (!Features.Ratings) return null;
        await _tokenGate.WaitAsync(ct);
        try
        {
            if (_token is not null && DateTime.UtcNow < _tokenUntil) return _token;
            var answer = await _lcu.ReadAsync("/entitlements/v1/token", ct);
            _token = answer.Text("accessToken") is { Length: > 0 } token ? token : null;
            if (_token is not null) _tokenUntil = ExpiryOf(_token) is { } end ? end.AddMinutes(-5) : DateTime.UtcNow.AddMinutes(45);
            return _token;
        }
        finally { _tokenGate.Release(); }
    }

    /// <summary>JWT 裡的到期時間；不是 JWT 就回 null。</summary>
    public static DateTime? ExpiryOf(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) return null;
        try
        {
            var body = parts[1].Replace('-', '+').Replace('_', '/');
            var claims = JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(body.PadRight((body.Length + 3) / 4 * 4, '=')));
            return claims.Number("exp") is { } seconds ? DateTime.UnixEpoch.AddSeconds(seconds) : null;
        }
        catch (Exception e) when (e is FormatException or JsonException) { return null; }
    }

    /// <summary>忘掉權杖。有指定時，只在它還是目前這一個才忘，免得把別的查詢剛換好的丟掉。</summary>
    internal void ForgetToken(string? onlyIf = null)
    {
        if (onlyIf is null || onlyIf == _token) _token = null;
    }

    /// <summary>重新連上客戶端：可能換了帳號，前面的失敗也不算數。</summary>
    internal void Reset()
    {
        ForgetToken();
        Interlocked.Exchange(ref _failures, 0);
        Interlocked.Exchange(ref _skipServerUntil, 0);
    }

    public void Dispose()
    {
        Pause();
        _http.Dispose();
    }
}

/// <summary>
/// 記得哪一局的哪位英雄是隱藏玩家，打完後的戰績才能照樣遮住。只存對局編號與英雄編號；
/// 存檔是因為中途關掉程式再打開時，那一局會變成普通的歷史戰績。
/// </summary>
internal sealed class HiddenSlots
{
    readonly string _file = Path.Combine(Path.GetDirectoryName(Paths.SettingsFile)!, "hidden-slots.json");
    readonly ConcurrentDictionary<long, int[]> _slots = new();

    public HiddenSlots()
    {
        try
        {
            if (File.Exists(_file)) _slots = new(JsonSerializer.Deserialize<Dictionary<long, int[]>>(File.ReadAllBytes(_file)) ?? []);
        }
        catch (Exception e) when (e is IOException or JsonException) { Log.Warn($"隱藏玩家的記號讀不出來，之後重新記：{e.GetType().Name}"); }
    }

    public int[]? In(long gameId) => _slots.GetValueOrDefault(gameId);

    public void Add(long gameId, IEnumerable<int> champions)
    {
        int[] all = [.. champions.Union(In(gameId) ?? []).Order()];
        if (all.Length == 0 || all.AsSpan().SequenceEqual(In(gameId))) return;
        _slots[gameId] = all;
        try { File.WriteAllBytes(_file, JsonSerializer.SerializeToUtf8Bytes(_slots)); }
        catch (IOException e) { Log.Warn($"隱藏玩家的記號存不進去：{e.GetType().Name}"); }
    }
}
