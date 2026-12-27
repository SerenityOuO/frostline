using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace Frostline.Stats;

enum Answer { Saved, NotModified, Missing, Paused }

/// <summary>對外下載的唯一出口：限速、重試、暫停都在這裡。內容直接寫進檔案，不經過記憶體。</summary>
sealed class Downloader : IDisposable
{
    const int Retries = 2;
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);
    // 來源的條款是至少 250 毫秒；多留 10 毫秒給計時誤差
    static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(260);

    readonly bool _polite;
    readonly HttpClient _http;
    readonly SemaphoreSlim _imageSlots = new(6), _pace = new(1);
    readonly ConcurrentDictionary<string, SemaphoreSlim> _jsonSlots = new(); // 每個來源各有兩個名額，某一站很慢才不會占住別站的
    long _lastJson;
    volatile CancellationTokenSource _online = new();

    /// <param name="polite">兩次下載之間隔一下、重試之前等一下。只有測試的假網路不用</param>
    public Downloader(HttpMessageHandler? handler, bool polite = true)
    {
        _polite = polite;
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            UseCookies = false,
        }) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Frostline/0.1");
    }

    /// <summary>一暫停就取消。先拿著它，之後才知道中間有沒有停過。</summary>
    public CancellationToken Online => _online.Token;

    /// <summary>設為真會立刻中斷下載中的東西，之後一律不連線。</summary>
    public bool Suspended
    {
        get => _online.IsCancellationRequested;
        set
        {
            if (value) _online.Cancel();
            else if (Suspended) _online = new CancellationTokenSource();
        }
    }

    /// <summary>連不上、逾時或來源回錯誤就丟 HttpRequestException；有收到回應時 StatusCode 不是 null。</summary>
    public async Task<(Answer Answer, string ETag)> SaveAsync(string url, string file, bool image = false, string etag = "")
    {
        var online = _online.Token;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try { return await TryAsync(url, file, image, etag, online); }
                catch (HttpRequestException e) when (attempt < Retries && e.StatusCode is null or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError) { }
                await Task.Delay(_polite ? 400 << attempt : 0, online);
            }
        }
        catch (OperationCanceledException) when (online.IsCancellationRequested) { return (Answer.Paused, ""); }
    }

    async Task<(Answer, string)> TryAsync(string url, string file, bool image, string etag, CancellationToken online)
    {
        var slots = image ? _imageSlots : _jsonSlots.GetOrAdd(new Uri(url).Host, _ => new(2));
        await slots.WaitAsync(online);
        try
        {
            if (!image) await PaceAsync(online);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(online);
            limit.CancelAfter(Limit);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (etag != "") request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.StatusCode == HttpStatusCode.NotModified) return (Answer.NotModified, etag);
            if (response.StatusCode == HttpStatusCode.NotFound) return (Answer.Missing, "");
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"來源回應 {(int)response.StatusCode}", null, response.StatusCode);

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            await using (var stream = File.Create(temp)) await response.Content.CopyToAsync(stream, limit.Token);
            Swap.File(temp, file);
            return (Answer.Saved, response.Headers.ETag?.ToString() ?? "");
        }
        catch (OperationCanceledException) when (!online.IsCancellationRequested) { throw new HttpRequestException("等太久沒有回應"); }
        finally { slots.Release(); }
    }

    async Task PaceAsync(CancellationToken online)
    {
        await _pace.WaitAsync(online);
        try
        {
            if (_polite && _lastJson != 0 && Gap - Stopwatch.GetElapsedTime(_lastJson) is { Ticks: > 0 } wait) await Task.Delay(wait, online);
            _lastJson = Stopwatch.GetTimestamp();
        }
        finally { _pace.Release(); }
    }

    public void Dispose()
    {
        Suspended = true;
        _http.Dispose();
    }
}
