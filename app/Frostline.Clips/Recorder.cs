using System.Diagnostics;
using System.Globalization;

namespace Frostline.Clips;

/// <summary>
/// 在背景錄遊戲視窗，切成每 2 秒一個小檔，用不到的馬上刪，所以硬碟只會占一點點。
/// 畫面用 Windows 內建的視窗擷取（Windows.Graphics.Capture）拿：不注入遊戲、不讀遊戲記憶體。
/// 編碼交給顯示卡上專門的晶片，畫面不經過處理器，對遊戲的影響最小。
/// </summary>
sealed class Recorder : IDisposable
{
    public const double SegmentLength = 2;
    /// <summary>從畫面出現到蓋上時間，固定會慢這麼多秒（在 RTX 5070 Ti 上量的）。</summary>
    public const double Lag = 0.025;

    /// <summary>這次錄影的第 0 秒。每次開始錄都重新對時，程式放著等多久都不影響。</summary>
    readonly double begin = Clock.Now;
    readonly Process process;
    readonly string folder, list;
    readonly Task<string> errors;
    readonly Task<bool> yields;
    long read;
    string repeated = "0", total = "0";

    public bool Running => !process.HasExited;
    /// <summary>顯示卡有沒有真的讓遊戲先用。</summary>
    public bool Yields => yields is { IsCompletedSuccessfully: true, Result: true };
    /// <summary>每秒真的抓到幾張不同的畫面（最多 60）。</summary>
    public double RealFramesPerSecond => double.TryParse(total, CultureInfo.InvariantCulture, out var all) && double.TryParse(repeated, CultureInfo.InvariantCulture, out var copies) && all > 60 ? (all - copies) / all * 60 : 60;

    /// <param name="number">這場第幾次開始錄。中途斷掉重錄時，檔名才不會蓋掉前面的。</param>
    public Recorder(Ffmpeg ffmpeg, nint window, string folder, int number)
    {
        (this.folder, list) = (folder, Path.Combine(folder, $"清單{number}.csv"));
        // 不能拖慢遊戲：每多抓一張、多一道處理，遊戲就少一點。所以抓得剛好夠用，也不開會用到顯示卡運算的加強功能（aq、lookahead、multipass）。
        // 剛好夠用是 80 不是 60：Windows 照螢幕的節奏交畫面，寫 60 常要多等一拍，實際只拿到 56 張，成品每秒頓四下；寫 80 拿到 62 張，一下都不頓，顯示卡每秒只多花 1 毫秒
        var filter = $"gfxcapture=hwnd={window}:capture_cursor=1:display_border=0:width=-2:height=-2:resize_mode=scale_aspect:max_framerate=80,settb=1/1000000,"
            + $"setpts='PTS-STARTPTS+if(eq(N,0),st(0,RTCTIME-({Clock.UnixMicroseconds(begin)})),ld(0))'[v]"; // 把影片時間換成整個程式共用的時鐘
        // p2：編碼晶片只用兩成（p4 要四成五），檔案一樣大，縮成成品的大小後畫質分數只差 0.1（VMAF 98.9 對 98.9、直式 97.2 對 97.3）
        process = new()
        {
            StartInfo = new(ffmpeg.Encoder,
            [
                "-hide_banner", "-y", "-v", "error", "-nostats", "-progress", "pipe:1", "-stats_period", "5", "-filter_complex", filter, "-map", "[v]", "-r", "60", "-fps_mode", "cfr",
                "-c:v", ffmpeg.Codec, "-preset", "p2", "-tune", "hq", "-rc", "vbr", "-cq", "23", "-b:v", "0", "-maxrate", "80M", "-bufsize", "160M", "-bf", "0", "-g", "60",
                "-f", "segment", "-segment_time", $"{SegmentLength}", "-segment_format", "matroska", "-reset_timestamps", "1", "-segment_list", Path.GetFileName(list), "-segment_list_type", "csv", $"畫面{number}_%05d.mkv",
            ])
            { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true },
        };
        process.Start();
        yields = Children.Add(process);
        errors = process.StandardError.ReadToEndAsync();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data?.StartsWith("dup_frames=", StringComparison.Ordinal) == true) repeated = e.Data[11..];
            else if (e.Data?.StartsWith("frame=", StringComparison.Ordinal) == true) total = e.Data[6..];
        };
        process.BeginOutputReadLine();
    }

    /// <summary>把新錄好的小檔加進紀錄，用不到的刪掉。</summary>
    public void Collect(Match match, Func<Segment, bool> needed)
    {
        var lines = "";
        Files.Try(() =>
        {
            using var file = new FileStream(list, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length <= read) return;
            file.Position = read; // 只讀新的：打越久清單越長，不用每次從頭看
            lines = new StreamReader(file).ReadToEnd();
        });
        lines = lines[..(lines.LastIndexOf('\n') + 1)]; // 最後一行可能還沒寫完
        read += System.Text.Encoding.UTF8.GetByteCount(lines);
        foreach (var line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Trim().Split(',') is [var name, var start, var end]) match.Segments.Add(new(name, begin + double.Parse(start, CultureInfo.InvariantCulture), begin + double.Parse(end, CultureInfo.InvariantCulture)));
        }
        match.Segments.RemoveAll(s => !needed(s) && Files.Try(() => File.Delete(Path.Combine(folder, s.File))));
    }

    /// <summary>收尾並存好最後一小段。回傳 ffmpeg 的錯誤訊息，正常是空的。</summary>
    public async Task<string> StopAsync()
    {
        try { await process.StandardInput.WriteAsync('q'); await process.StandardInput.FlushAsync(); }
        catch (IOException) { } // 視窗關掉時它會自己先結束
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await process.WaitForExitAsync(patience.Token); }
        catch (OperationCanceledException) { process.Kill(); }
        return (await errors).Trim();
    }

    public void Dispose()
    {
        if (!process.HasExited) process.Kill();
        process.Dispose();
    }
}
