using System.Buffers;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Frostline.Client;

/// <summary>對本機（客戶端與 2999 埠）的請求。狀態 0 代表連不上或逾時，只有取消才會丟例外。</summary>
internal sealed class LcuHttp : IDisposable
{
    readonly HttpClient _http;
    readonly Func<ClientEndpoint?> _reread;
    volatile ClientEndpoint? _endpoint;

    public LcuHttp(Func<ClientEndpoint?> reread)
    {
        _reread = reread;
        _http = new(new HttpClientHandler
        {
            // 客戶端的憑證是自簽的，只對本機放行；對外的連線用另一個 HttpClient，照常檢查
            ServerCertificateCustomValidationCallback = (request, _, _, problems) =>
                problems == SslPolicyErrors.None || request.RequestUri?.Host == "127.0.0.1",
            UseProxy = false,
            AllowAutoRedirect = false,
        }) { Timeout = TimeSpan.FromSeconds(5) };
    }

    public ClientEndpoint? Endpoint { get => _endpoint; set => _endpoint = value; }

    static AuthenticationHeaderValue Basic(ClientEndpoint to) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + to.Password)));

    public Task<(int Status, byte[] Body)> GetAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, null, ct);

    /// <summary>GET 並解析；不是 200 就回 default（ValueKind 是 Undefined）。</summary>
    public async Task<JsonElement> ReadAsync(string path, CancellationToken ct) => Parse(await GetAsync(path, ct));

    public async Task<(int Status, byte[] Body)> SendAsync(HttpMethod method, string path, byte[]? body, CancellationToken ct)
    {
        if (_endpoint is not { } endpoint) return (0, []);
        var answer = await RequestAsync(method, new(endpoint.Base, path), Basic(endpoint), body, ct);
        // 密碼不對代表客戶端重開過
        if (answer.Status != 401 || _reread() is not { } fresh || fresh == endpoint) return answer;
        _endpoint = fresh;
        return await RequestAsync(method, new(fresh.Base, path), Basic(fresh), body, ct);
    }

    /// <summary>局內介面，不需要認證。</summary>
    public async Task<JsonElement> ReadInGameAsync(Uri server, string path, CancellationToken ct) =>
        Parse(await RequestAsync(HttpMethod.Get, new(server, "/liveclientdata/" + path), null, null, ct));

    static JsonElement Parse((int Status, byte[] Body) answer)
    {
        if (answer.Status != 200) return default;
        try { return JsonSerializer.Deserialize<JsonElement>(answer.Body); }
        catch (JsonException) { return default; }
    }

    async Task<(int Status, byte[] Body)> RequestAsync(HttpMethod method, Uri uri, AuthenticationHeaderValue? auth, byte[]? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = auth;
        if (body is not null) request.Content = new ByteArrayContent(body) { Headers = { ContentType = new("application/json") } };
        try
        {
            using var response = await _http.SendAsync(request, ct);
            return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(ct));
        }
        catch (HttpRequestException) { return (0, []); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (0, []); }
    }

    public async Task<LcuSocket> OpenSocketAsync(CancellationToken ct)
    {
        var endpoint = _endpoint!;
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", Basic(endpoint).ToString());
        socket.Options.Proxy = null;
        socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => endpoint.Base.Host == "127.0.0.1";
        var address = new UriBuilder(endpoint.Base) { Scheme = endpoint.Base.Scheme == "https" ? "wss" : "ws" }.Uri;
        try { await socket.ConnectAsync(address, ct); }
        catch { socket.Dispose(); throw; }
        return new(socket);
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>客戶端的事件通道。只訂用得到的事件。</summary>
internal sealed class LcuSocket(ClientWebSocket socket) : IDisposable
{
    readonly ArrayBufferWriter<byte> _message = new(4096);

    public Task SubscribeAsync(string path, CancellationToken ct) => SendAsync(5, path, ct);
    public Task UnsubscribeAsync(string path, CancellationToken ct) => SendAsync(6, path, ct);

    Task SendAsync(int kind, string path, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes($"[{kind},\"OnJsonApiEvent{path.Replace('/', '_')}\"]"), WebSocketMessageType.Text, true, ct);

    /// <summary>等下一個事件。通道關閉時回 null。</summary>
    public async Task<(string Path, JsonElement Data)?> NextAsync(CancellationToken ct)
    {
        while (true)
        {
            _message.ResetWrittenCount();
            ValueWebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(_message.GetMemory(4096), ct);
                if (part.MessageType == WebSocketMessageType.Close) return null;
                _message.Advance(part.Count);
            } while (!part.EndOfMessage);

            if (_message.WrittenCount == 0) continue; // 訂閱成功時會先收到一個空訊息
            var message = JsonSerializer.Deserialize<JsonElement>(_message.WrittenSpan);
            if (message.ValueKind == JsonValueKind.Array && message.GetArrayLength() == 3 && message[2].Text("uri") is { } path)
                return (path, message[2].At("data"));
        }
    }

    public void Dispose() => socket.Dispose();
}
