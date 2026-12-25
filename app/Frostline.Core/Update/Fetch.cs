using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Frostline.Update;

/// <summary>
/// 下載一個已經知道多大、檢查碼是什麼的檔案：斷了從斷的地方接，連線太慢就換一條，核對過才改成正式的檔名。
/// 新版的安裝檔和 ffmpeg 都走這裡。
/// </summary>
public sealed class Fetch(HttpClient http)
{
    const int Switches = 3;       // 一次下載最多換幾條連線
    const long Enough = 1 << 20;  // 每秒不到這麼多就算太慢
    public static readonly TimeSpan Stall = TimeSpan.FromSeconds(30);

    /// <summary>每隔這麼久看一次下載快不快。</summary>
    public TimeSpan Watch { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>連 GitHub 用的。</summary>
    public static HttpClient Client(HttpMessageHandler? handler = null)
    {
        var http = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10), UseCookies = false, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30) }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1 << 20 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Frostline"); // GitHub 規定要有名稱
        return http;
    }

    /// <summary>放那個檔案的硬碟還有沒有這麼多空間。</summary>
    public static bool HasRoom(string folder, long room)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace > room; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return true; } // 看不出來就試試看
    }

    /// <summary>先下載到 .part，核對過才改成正式的檔名。</summary>
    /// <param name="step">下載到哪裡了（0～1），每收到一點就記</param>
    /// <param name="tell">該更新畫面了，一秒最多五次</param>
    /// <exception cref="InvalidDataException">內容不對。馬上再試多半還是一樣</exception>
    /// <exception cref="HttpRequestException">連不上，或下載到一半斷了。抓到的那一半還在，再叫一次會接著抓</exception>
    public async Task SaveAsync(string url, long size, string sha, string file, Action<double> step, Action tell, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var part = file + ".part";
        for (var attempt = 0; ; attempt++)
        {
            // GitHub 偶爾會有一條連線中途變得很慢，另開一條就正常。換了幾次都一樣，就是網路本來就慢，不再換
            for (var left = Switches; !await PullAsync(url, size, part, left > 0, step, tell, ct); left--) Log.Info("下載的連線太慢，換一條接著下載");
            if (await HashAsync(part, ct) == sha) break;
            await FreeAsync(() => { File.Delete(part); return true; }, ct); // 接續的那一半可能是壞的，從頭再抓一次
            if (attempt > 0) throw Unusable("檢查碼對不上");
        }
        Swap.File(part, file);
    }

    /// <summary>用一條連線下載，從已經有的地方接著。太慢、該換一條時回假。</summary>
    async Task<bool> PullAsync(string url, long size, string part, bool picky, Action<double> step, Action tell, CancellationToken ct)
    {
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have == size) return true;
        if (have > size) have = 0;
        if (have > 0) { step((double)have / size); tell(); } // 接著抓的，還沒連上就是上次停的地方，不要先掉回零
        var begun = false; // 開始有資料了
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            stall.CancelAfter(Stall);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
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
            for (int read; (read = await ReadAsync(from, buffer, stall.Token)) > 0;)
            {
                if ((have += read) > size) throw Unusable("檔案比說好的大");
                await to.WriteAsync(buffer.AsMemory(0, read), ct);
                stall.CancelAfter(patience);
                step((double)have / size);
                var now = Environment.TickCount64;
                if (picky && now - since >= Watch.TotalMilliseconds)
                {
                    var got = have - mark;
                    if (got * 1000 < Enough * (now - since) && size - have > got) return false; // 再一下就好了的話不換
                    (since, mark) = (now, have);
                }
                if (now - told < 200) continue;
                told = now;
                tell();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (picky && begun) return false;
            throw new HttpRequestException("等太久沒有資料");
        }
        if (have < size) throw new HttpRequestException("下載到一半斷了");
        return true;
    }

    /// <summary>檔案不能用，原因寫進紀錄檔。</summary>
    internal static InvalidDataException Unusable(string why)
    {
        Log.Warn($"下載的檔案不能用：{why}");
        return new(why);
    }

    /// <summary>斷線和存不進去丟的是同一種例外，要說的話卻不一樣，所以在這裡分開。</summary>
    static async Task<int> ReadAsync(Stream from, byte[] buffer, CancellationToken ct)
    {
        try { return await from.ReadAsync(buffer, ct); }
        catch (IOException e) { throw new HttpRequestException("下載到一半斷了", e); }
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

    public static async Task<string> HashAsync(string file, CancellationToken ct = default)
    {
        await using var stream = await FreeAsync(() => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan), ct);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }
}
