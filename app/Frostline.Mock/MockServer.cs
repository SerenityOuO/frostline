using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.Client;

namespace Frostline.Mock;

public sealed record MockRequest(DateTime At, string Method, string Path, string Query, string? Authorization, byte[] Body);

/// <summary>
/// 模擬的遊戲客戶端、戰績伺服器與局內介面，三種路徑在同一個埠。資料全部來自 tests/fixtures/lcu。
/// 只聽 127.0.0.1，而且用的是 http，不會和真的客戶端混在一起。
/// </summary>
public sealed class MockServer : IAsyncDisposable
{
    const string PhasePath = "/lol-gameflow/v1/gameflow-phase", SelectPath = "/lol-champ-select/v1/session", Products = "/match-history-query/v1/products/lol/";
    static readonly string[] AfterGame = ["WaitingForStats", "PreEndOfGame", "EndOfGame"];

    sealed record Client(WebSocket Socket, ConcurrentDictionary<string, bool> Events, SemaphoreSlim Sending);
    sealed record Fault(string PathPart, int Status, int? RetryAfter) { public int Left; }
    sealed record StoredMatch(string Id, HashSet<string> People, HashSet<string> Tags, string Json);

    readonly HttpListener _listener;
    readonly ConcurrentDictionary<Client, bool> _clients = new();
    readonly ConcurrentQueue<MockRequest> _requests = new();
    readonly List<Fault> _faults = [];
    List<StoredMatch> _matches = [.. Read("sgp-world.compact.json").GetProperty("games").EnumerateArray().Select(Store)];
    readonly Task _loop;
    string _selectFile = "champ-select-session.pick.json";
    byte[] _itemSets = Bytes("item-sets.json");
    bool _played; // 打完過一場

    public MockServer(int port = 0)
    {
        (_listener, Base) = Listen(port);
        _loop = Task.Run(ListenAsync);
    }

    static int _next = 20_000 + (int.TryParse(Environment.GetEnvironmentVariable("FROSTLINE_HAND"), out var hand) ? hand % 24 : Random.Shared.Next(24)) * 1000;

    /// <summary>
    /// 沒有指定埠號就自己挑一個，從頭到尾不重複。很多測試一起跑時每個行程各用一段，也避開系統自動分配的那一段：
    /// 不然關掉再用同一個埠號重開，中間會被別人分走；拿到別人剛用過的，會收到找那個人的請求。
    /// 系統有時會留著一段不給用（存取被拒），或剛好有人在用，換一個再試。
    /// </summary>
    public static (HttpListener, Uri) Listen(int port = 0)
    {
        for (var tries = 1; ; tries++)
        {
            var mine = port == 0 ? Interlocked.Increment(ref _next) : port;
            var (listener, address) = (new HttpListener(), new Uri($"http://127.0.0.1:{mine}"));
            listener.Prefixes.Add(address.ToString());
            try { listener.Start(); return (listener, address); }
            catch (HttpListenerException) when (port == 0 && tries < 50) { }
        }
    }

    public Uri Base { get; }
    public ClientOptions Options => new(Base, Password, Base, Base);
    /// <summary>改掉它就像客戶端重開：舊密碼會得到 401。</summary>
    public string Password { get; set; } = ClientOptions.MockPassword;
    /// <summary>目前有效的戰績權杖。改掉它，手上拿舊權杖的人就會得到 401。</summary>
    public string Token { get; set; } = "FAKE-ACCESS-TOKEN";
    public string Phase { get; private set; } = "None";
    public string GameVersion { get; set; } = "16.24.8469498+branch.releases-16-24.content.release";
    public IReadOnlyCollection<MockRequest> Requests => _requests;
    public byte[] ItemSets { get => _itemSets; set => _itemSets = value; }
    /// <summary>送出客戶端的 JSON 之前改一下內容：（路徑，內容）。</summary>
    public Action<string, JsonNode>? Tweak { get; set; }
    /// <summary>回覆戰績之前先等這個，用來模擬很慢的伺服器。</summary>
    public Func<Task>? OnHistory { get; set; }
    /// <summary>真的客戶端可能不送選角事件，用這個模擬。</summary>
    public bool MuteSelectEvents { get; set; }
    /// <summary>對「找到對局」的回應：None、Accepted、Declined。每次找到對局都從 None 開始。</summary>
    public string ReadyResponse { get; set; } = "None";
    /// <summary>局內：null 代表局內介面還沒好。</summary>
    public (int Level, bool Dead, double Time)? Game { get; set; }
    /// <summary>局內：自己身上的裝備，照格子排；null 就照素材裡的。</summary>
    public IReadOnlyList<int>? Worn { get; set; }
    /// <summary>局內：打完時事件裡寫的結果，例如 Win、Lose。null 是還沒打完。</summary>
    public string? Result { get; set; }
    /// <summary>剛打完的那一場，自己的對戰紀錄裡查得到了沒。真的客戶端要過一陣子才有。</summary>
    public bool Filed { get; set; } = true;

    // ── 控制 ──

    public async Task SetPhaseAsync(string raw)
    {
        Phase = raw;
        if (raw == "ReadyCheck") ReadyResponse = "None";
        if (raw == "ChampSelect") _selectFile = "champ-select-session.pick.json";
        if (raw is not ("InProgress" or "Reconnect")) Game = null;
        if (raw is "ChampSelect" or "GameStart") Result = null;
        _played |= AfterGame.Contains(raw);
        if (AfterGame.Contains(raw) && _matches[0].Id != "TW2_9900000500") _matches = [Store(Read("sgp-game.TW2_9900000500.json")), .. _matches];
        await SendEventAsync(PhasePath, JsonSerializer.Serialize(raw));
        if (raw == "ChampSelect" && !MuteSelectEvents) await SendSelectAsync();
    }

    /// <summary>選完卡片，進入可以換替補席的倒數。</summary>
    public async Task FinishPicksAsync()
    {
        _selectFile = "champ-select-session.json";
        if (!MuteSelectEvents) await SendSelectAsync();
    }

    Task SendSelectAsync() => SendEventAsync(SelectPath, Encoding.UTF8.GetString(Tweaked(SelectPath, Bytes(_selectFile))));

    /// <summary>路徑含這段文字的請求，接下來幾次都回這個狀態。</summary>
    public void Fail(string pathPart, int status, int times = int.MaxValue, int? retryAfter = null)
    {
        lock (_faults) _faults.Add(new(pathPart, status, retryAfter) { Left = times });
    }

    public void Recover() { lock (_faults) _faults.Clear(); }

    /// <summary>突然切斷所有事件通道，不道別。</summary>
    public void DropSockets()
    {
        foreach (var client in _clients.Keys) client.Socket.Abort();
    }

    public int Sockets => _clients.Count;

    // ── 伺服器 ──

    async Task ListenAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(async () =>
            {
                try { await (context.Request.IsWebSocketRequest ? TalkAsync(context) : AnswerAsync(context)); }
                catch (Exception e) when (e is HttpListenerException or WebSocketException or IOException or ObjectDisposedException or InvalidOperationException) { /* 對方先離開 */ }
            });
        }
    }

    string BasicAuth => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + Password));

    async Task AnswerAsync(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        var body = new MemoryStream();
        await request.InputStream.CopyToAsync(body);
        var path = request.Url!.AbsolutePath;
        _requests.Enqueue(new(DateTime.UtcNow, request.HttpMethod, path, request.Url.Query, request.Headers["Authorization"], body.ToArray()));

        Fault? fault;
        lock (_faults) { fault = _faults.FirstOrDefault(f => f.Left > 0 && path.Contains(f.PathPart)); if (fault is not null) fault.Left--; }
        if (fault?.RetryAfter is { } seconds) response.Headers["Retry-After"] = seconds.ToString();
        var (status, json) = fault is not null ? (fault.Status, null)
            : path.StartsWith("/liveclientdata/") ? InGame(path["/liveclientdata/".Length..], int.TryParse(request.QueryString["eventID"], out var from) ? from : 0)
            : path.StartsWith(Products) ? request.Headers["Authorization"] == "Bearer " + Token ? History(path[Products.Length..], request) : (401, null)
            : request.Headers["Authorization"] == BasicAuth ? ClientApi(request.HttpMethod, path, body.ToArray()) : (401, null);

        if (path.StartsWith(Products) && OnHistory is { } slow) await slow();
        response.StatusCode = status;
        response.ContentType = "application/json";
        if (json is not null && request.Headers["Accept-Encoding"]?.Contains("gzip") == true)
        {
            response.Headers["Content-Encoding"] = "gzip";
            await using var zip = new GZipStream(response.OutputStream, CompressionLevel.Fastest);
            await zip.WriteAsync(json);
        }
        else if (json is not null) await response.OutputStream.WriteAsync(json);
        response.Close();
    }

    // ── 客戶端介面 ──

    (int, byte[]?) ClientApi(string method, string path, byte[] body)
    {
        if (path.StartsWith("/lol-item-sets/v1/item-sets/"))
        {
            if (method != "PUT") return (200, Tweaked(path, _itemSets));
            _itemSets = body;
            return (201, null);
        }
        if (path == "/lol-patch/v1/game-version") return (200, JsonSerializer.SerializeToUtf8Bytes(GameVersion));
        const string byPuuid = "/lol-summoner/v2/summoners/puuid/", games = "/lol-match-history/v1/games/", lists = "/lol-match-history/v1/products/lol/";
        if (path.StartsWith(byPuuid)) return Person(path[byPuuid.Length..]);
        if (path.StartsWith(games)) return Match(path[games.Length..]) is { } match ? (200, JsonSerializer.SerializeToUtf8Bytes(match)) : (404, null);
        if (path.StartsWith(lists)) return (200, JsonSerializer.SerializeToUtf8Bytes(Recent()));

        var file = path switch
        {
            PhasePath => null,
            SessionPath => Phase switch
            {
                "ChampSelect" => "gameflow-session.champselect.json",
                "GameStart" => "gameflow-session.loading.json",
                "InProgress" or "Reconnect" => "gameflow-session.inprogress.json",
                _ when AfterGame.Contains(Phase) => "gameflow-session.endofgame.json",
                _ => "",
            },
            SelectPath => Phase == "ChampSelect" ? _selectFile : "",
            "/lol-lobby-team-builder/champ-select/v1/subset-champion-list" => Phase == "ChampSelect" ? "subset-champion-list.json" : "",
            "/lol-matchmaking/v1/ready-check" => Phase == "ReadyCheck" ? "ready-check.json" : "",
            "/lol-lobby/v2/lobby" => Phase is "Lobby" or "Matchmaking" or "ReadyCheck" or "ChampSelect" ? "lobby.json" : "",
            "/lol-summoner/v1/current-summoner" => "current-summoner.json",
            "/entitlements/v1/token" => "entitlements-token.json",
            "/lol-league-session/v1/league-session-token" => "league-session-token.json",
            _ => "",
        };
        return file switch
        {
            null => (200, JsonSerializer.SerializeToUtf8Bytes(Phase)),
            "" => (404, Bytes("champ-select-session.404.json")),
            _ => (200, Tweaked(path, Bytes(file))),
        };
    }

    /// <summary>自己最近幾場，每一場只有自己。打完的那一場查得到以後也會在裡面。</summary>
    JsonNode Recent()
    {
        var list = JsonNode.Parse(Bytes("lcu-match-history.list.json"))!;
        if (!_played || Match("9900000500") is not { } last) return list;
        foreach (var part in new[] { "participants", "participantIdentities" }) last[part] = new JsonArray(last[part]![0]!.DeepClone());
        list["games"]!["games"]!.AsArray().Insert(0, last);
        return list;
    }

    /// <summary>自己打過的一場，十個人都在。清單上的那幾場只有自己的數字，其他九個人借素材那一場的。</summary>
    JsonNode? Match(string id)
    {
        var match = JsonNode.Parse(Bytes("lcu-game.9900000500.json"))!;
        if (id == "9900000500") return Filed ? match : null;
        if (JsonNode.Parse(Bytes("lcu-match-history.list.json"))!["games"]!["games"]!.AsArray().FirstOrDefault(g => $"{g!["gameId"]}" == id) is not { } mine) return null;
        foreach (var name in new[] { "gameId", "queueId", "gameCreation", "gameDuration", "gameModeMutators" }) match[name] = mine[name]!.DeepClone();
        // 自己坐的位置每一場不一樣，把素材那一場的第一位換過去
        var at = (int)mine["participants"]![0]!["participantId"]! - 1;
        var who = match["participantIdentities"]!;
        (who[at]!["player"], who[0]!["player"]) = (who[0]!["player"]!.DeepClone(), who[at]!["player"]!.DeepClone());
        match["participants"]![at] = mine["participants"]![0]!.DeepClone();
        return match;
    }

    const string SessionPath = "/lol-gameflow/v1/session";

    byte[] Tweaked(string path, byte[] json)
    {
        var node = JsonNode.Parse(json)!;
        if (path == "/lol-matchmaking/v1/ready-check") node["playerResponse"] = ReadyResponse;
        if (path == "/entitlements/v1/token") node["accessToken"] = Token;
        Tweak?.Invoke(path, node);
        return JsonSerializer.SerializeToUtf8Bytes(node);
    }

    static (int, byte[]?) Person(string puuid)
    {
        var found = Read("players.json").GetProperty("players").EnumerateArray()
            .FirstOrDefault(p => p.GetProperty("puuid").GetString() == puuid && !p.GetProperty("hidden").GetBoolean());
        return found.ValueKind != JsonValueKind.Object ? (404, null) : (200, JsonSerializer.SerializeToUtf8Bytes(new
        {
            puuid, gameName = found.GetProperty("gameName").GetString(), tagLine = found.GetProperty("tagLine").GetString(),
        }));
    }

    // ── 戰績伺服器 ──

    static StoredMatch Store(JsonElement match)
    {
        var meta = match.GetProperty("metadata");
        HashSet<string> Texts(string name) => [.. meta.GetProperty(name).EnumerateArray().Select(e => e.GetString()!)];
        return new(meta.GetProperty("match_id").GetString()!, Texts("participants"), Texts("tags"), match.GetRawText());
    }

    (int, byte[]?) History(string path, HttpListenerRequest request)
    {
        var parts = path.Split('/');
        if (parts is [var id, "SUMMARY"])
            return _matches.Find(m => m.Id == id) is { } one ? (200, Encoding.UTF8.GetBytes(one.Json)) : (404, null);
        if (parts is not ["player", var puuid, "SUMMARY"]) return (404, null);
        var (start, count, tag) = (int.Parse(request.QueryString["startIndex"] ?? "0"), int.Parse(request.QueryString["count"] ?? "20"), request.QueryString["tag"]);
        var found = _matches.Where(m => m.People.Contains(puuid) && (tag is null || m.Tags.Contains(tag))).Skip(start).Take(count);
        return (200, Encoding.UTF8.GetBytes($$"""{"games":[{{string.Join(',', found.Select(m => m.Json))}}]}"""));
    }

    // ── 局內介面 ──

    (int, byte[]?) InGame(string path, int from)
    {
        var end = Result;   // 先看結果、再看時間：測試是先改時間才改結果，反過來讀會把結果配到改之前的時間
        if (Game is not { } game) return (404, null);
        var all = JsonNode.Parse(Bytes("liveclientdata.allgamedata.json"))!;
        var node = path switch { "gamestats" => all["gameData"], "activeplayer" => all["activePlayer"], "playerlist" => all["allPlayers"], "eventdata" => all["events"], _ => null };
        if (path == "gamestats") node!["gameTime"] = game.Time;
        if (path == "activeplayer")
        {
            node!["level"] = game.Level;
            if (game.Dead) node["championStats"]!["currentHealth"] = 0.0;
        }
        var mine = path == "playerlist" ? node!.AsArray().First(p => (string?)p!["riotId"] == (string?)all["activePlayer"]!["riotId"])! : null;
        if (mine is not null) (mine["level"], mine["isDead"]) = (game.Level, game.Dead);
        if (mine is not null && Worn is { } worn)
            mine["items"] =
                new JsonArray([.. worn.Select((id, slot) => new JsonObject { ["itemID"] = id, ["slot"] = slot, ["count"] = 1, ["consumable"] = id == 2003 /* 藥水 */ })]);
        if (path == "eventdata")
        {
            var events = node!["Events"]!.AsArray();
            if (end is { } result) events.Add(new JsonObject { ["EventID"] = events.Count, ["EventName"] = "GameEnd", ["EventTime"] = game.Time, ["Result"] = result });
            foreach (var old in events.Where(e => (int)e!["EventID"]! < from).ToList()) events.Remove(old);
        }
        if (node is null) return (404, null);
        Tweak?.Invoke(path, node);
        return (200, JsonSerializer.SerializeToUtf8Bytes(node));
    }

    // ── 事件通道 ──

    async Task TalkAsync(HttpListenerContext context)
    {
        if (context.Request.Headers["Authorization"] != BasicAuth)
        {
            context.Response.StatusCode = 401;
            context.Response.Close();
            return;
        }
        var socket = (await context.AcceptWebSocketAsync(null!)).WebSocket;
        var client = new Client(socket, new(), new(1));
        _clients[client] = true;
        try
        {
            var buffer = new byte[4096];
            while (await socket.ReceiveAsync(buffer, default) is { MessageType: WebSocketMessageType.Text } part)
            {
                var message = JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, part.Count));
                var name = message[1].GetString()!;
                if (message[0].GetInt32() == 6) { client.Events.TryRemove(name, out _); continue; }
                client.Events[name] = true;
                await SendAsync(client, ""); // 真的客戶端訂閱成功時會先回一個空訊息
            }
        }
        finally
        {
            _clients.TryRemove(client, out _);
            socket.Dispose();
        }
    }

    /// <summary>目前有人訂的事件。</summary>
    public IReadOnlyList<string> Subscriptions => [.. _clients.Keys.SelectMany(c => c.Events.Keys)];

    async Task SendEventAsync(string path, string data)
    {
        var name = "OnJsonApiEvent" + path.Replace('/', '_');
        foreach (var client in _clients.Keys.Where(c => c.Events.ContainsKey(name)))
        {
            try { await SendAsync(client, $$"""[8,"{{name}}",{"uri":"{{path}}","eventType":"Update","data":{{data}}}]"""); }
            catch (Exception e) when (e is WebSocketException or ObjectDisposedException) { /* 對方剛好斷線 */ }
        }
    }

    static async Task SendAsync(Client client, string text)
    {
        await client.Sending.WaitAsync();
        try { await client.Socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default); }
        finally { client.Sending.Release(); }
    }

    // ── 假資料 ──

    static readonly string Folder = FindFolder();

    static string FindFolder()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Path.Combine(d.FullName, "tests", "fixtures", "lcu") is var folder && Directory.Exists(folder)) return folder;
        throw new DirectoryNotFoundException("找不到 tests/fixtures/lcu，模擬伺服器要在專案資料夾裡跑");
    }

    static byte[] Bytes(string file) => File.ReadAllBytes(Path.Combine(Folder, file));
    static JsonElement Read(string file) => JsonSerializer.Deserialize<JsonElement>(Bytes(file));

    public async ValueTask DisposeAsync()
    {
        DropSockets();
        _listener.Close();
        await _loop;
    }
}
