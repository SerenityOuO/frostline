using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Frostline.Clips;

sealed record MediaInfo(double Length, int Width, int Height, bool HasSound);

/// <summary>ffmpeg 不跟著程式附：裝過的用原本那個，沒有的按一下由霜線下載（<see cref="FfmpegSetup"/>）。</summary>
sealed record Ffmpeg(string Encoder, string Prober, string Codec)
{
    const string Missing = "還缺 ffmpeg（免費的影片工具）。到「設定」的「自動剪片」按下載就好。";
    const string Old = "這台的 ffmpeg 太舊或功能不全，不能錄遊戲視窗。到「設定」的「自動剪片」按下載，換一個能用的。";
    const string NoCard = "這台電腦不能用 NVIDIA 顯示卡錄影。目前只支援 NVIDIA；如果你用的就是 NVIDIA，請更新顯示卡驅動程式。";

    /// <summary>按下載就能解決的問題。</summary>
    public static bool Fixable(string? problem) => problem is Missing or Old;
    /// <summary>有沒有 NVIDIA 錄影晶片的驅動程式。沒有的話，裝了 ffmpeg 也不能用。</summary>
    public static bool HasCard => File.Exists(Path.Combine(Environment.SystemDirectory, "nvEncodeAPI64.dll"));
    public static bool Exists => Locate("ffmpeg.exe") is not null && Locate("ffprobe.exe") is not null;

    /// <summary>電腦裡可能裝過的地方。程式開著的時候才裝好的話，自己手上的 PATH 還是舊的，所以連登錄裡最新的一起找。測試時會換掉。</summary>
    internal static Func<IEnumerable<string>> Places = () => string.Join(Path.PathSeparator, Enum.GetValues<EnvironmentVariableTarget>().Select(t => Environment.GetEnvironmentVariable("PATH", t)))
        .Split(Path.PathSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Prepend(AppContext.BaseDirectory);

    /// <summary>霜線自己下載的先用：會去下載，就是因為原本的沒有或不能用。</summary>
    static string? Locate(string name) => (FfmpegSetup.Done ? [FfmpegSetup.Folder] : (string[])[]).Concat(Places()).Distinct()
        .Select(f => Path.Combine(Environment.ExpandEnvironmentVariables(f.Trim('"')), name)).FirstOrDefault(File.Exists);

    /// <summary>找到 ffmpeg，並真的試編一小段，確認這台的顯示卡能用。</summary>
    public static async Task<Ffmpeg> FindAsync(CancellationToken ct)
    {
        if (!HasCard) throw new StopException(NoCard);
        if (Locate("ffmpeg.exe") is not { } encoder || Locate("ffprobe.exe") is not { } prober) throw new StopException(Missing);
        var (_, filters, _) = await RunAsync(encoder, ["-hide_banner", "-filters"], ct);
        var known = Encoding.UTF8.GetString(filters);
        if (!known.Contains(" gfxcapture ") || !known.Contains(" scale_cuda ")) throw new StopException(Old); // 要 8.1 以上的完整版
        foreach (var codec in (string[])["hevc_nvenc", "h264_nvenc"])
            if ((await RunAsync(encoder, ["-v", "error", "-f", "lavfi", "-i", "color=black:s=1280x720:r=60:d=0.1", "-c:v", codec, "-f", "null", "-"], ct)).Code == 0) return new(encoder, prober, codec);
        throw new StopException(NoCard);
    }

    public async Task<MediaInfo?> ProbeAsync(string file, CancellationToken ct)
    {
        var (code, output, _) = await RunAsync(Prober, ["-v", "error", "-show_entries", "format=duration:stream=codec_type,width,height", "-of", "json", file], ct);
        if (code != 0) return null;
        using var json = JsonDocument.Parse(output);
        var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToList();
        var video = streams.FirstOrDefault(s => s.GetProperty("codec_type").GetString() == "video");
        if (video.ValueKind == JsonValueKind.Undefined) return null;
        var length = json.RootElement.GetProperty("format").TryGetProperty("duration", out var text) ? double.Parse(text.GetString()!, CultureInfo.InvariantCulture) : 0; // 圖片，或寫到一半斷掉的檔案，沒有長度
        return new(length, video.GetProperty("width").GetInt32(), video.GetProperty("height").GetInt32(), streams.Any(s => s.GetProperty("codec_type").GetString() == "audio"));
    }

    /// <summary>多長（秒）；打不開是 0。只有聲音的檔案也可以問。</summary>
    public async Task<double> ProbeLengthAsync(string file, CancellationToken ct)
    {
        var (_, output, _) = await RunAsync(Prober, ["-v", "error", "-select_streams", "a:0", "-show_entries", "format=duration", "-of", "csv=p=0", file], ct);
        return double.TryParse(Encoding.UTF8.GetString(output), NumberStyles.Float, CultureInfo.InvariantCulture, out var length) ? length : 0;
    }

    /// <summary>做一件事，回傳 ffmpeg 講的話（量音量的結果在裡面）。</summary>
    /// <param name="done">做到成品的第幾秒了，一秒大約講十次</param>
    public async Task<string> WorkAsync(string folder, IEnumerable<string> args, CancellationToken ct, Action<double>? done = null)
    {
        var (code, _, error) = await RunAsync(Encoder, ["-hide_banner", "-nostdin", "-nostats", "-y", "-v", "info", .. done is null ? (string[])[] : ["-progress", "pipe:1", "-stats_period", "0.1"], .. args], ct, folder, done is null ? null : line =>
        {
            if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out var time)) done(time / 1e6);
        });
        if (code == 0) return error;
        var lines = error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var useful = lines.Where(l => l.Contains("rror") || l.Contains("nvalid") || l.Contains("ailed")).DefaultIfEmpty(lines.LastOrDefault() ?? "").TakeLast(3);
        throw new StopException($"剪接失敗（{code}）：{string.Join('\n', useful)}");
    }

    /// <summary>一張一張看，每個像素紅綠藍各一個位元組。看完一張才拿下一張，記憶體裡只有一張。filter 裡要有 showinfo，回傳每一張是第幾秒。</summary>
    /// <param name="size">一張幾個位元組</param>
    public async Task<List<double>> WatchAsync(string folder, IEnumerable<string> args, int size, Action<byte[]> look, CancellationToken ct)
    {
        var picture = new byte[size];
        var (code, _, error) = await RunAsync(Encoder, ["-hide_banner", "-nostdin", "-nostats", "-v", "info", .. args, "-f", "rawvideo", "-"], ct, folder, watch: async stream =>
        {
            while (await stream.ReadAtLeastAsync(picture, size, false, ct) == size) look(picture);
        });
        if (code != 0) throw new StopException($"畫面看不了（{code}）");
        return [.. Regex.Matches(error, @"pts_time:(-?[\d.]+)").Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
    }

    /// <summary>取一張畫面，每個像素紅綠藍各一個位元組。取不到就是空的。</summary>
    public async Task<byte[]> PictureAsync(string file, double time, string filter, CancellationToken ct) =>
        (await RunAsync(Encoder, ["-v", "error", "-nostdin", "-hwaccel", "cuda", "-ss", N(time), "-i", file, "-frames:v", "1", "-vf", filter + ",format=rgb24", "-f", "rawvideo", "-"], ct)).Output;

    /// <summary>ebur128 量出來的整體音量（LUFS）；沒有聲音是 -70。</summary>
    public static double Loudness(string report) => Regex.Matches(report, @"I:\s+(-?[\d.]+) LUFS") is { Count: > 0 } found ? double.Parse(found[^1].Groups[1].Value, CultureInfo.InvariantCulture) : -70;

    /// <summary>ffmpeg 看得懂的數字。</summary>
    public static string N(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    static async Task<(int Code, byte[] Output, string Error)> RunAsync(string program, IEnumerable<string> args, CancellationToken ct, string? folder = null, Action<string>? hear = null, Func<Stream, Task>? watch = null)
    {
        using var process = new Process { StartInfo = new(program, args) { WorkingDirectory = folder ?? "", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8 } };
        process.Start();
        _ = Children.Add(process);
        try
        {
            using var output = new MemoryStream();
            var error = process.StandardError.ReadToEndAsync(ct);
            if (watch is not null) await watch(process.StandardOutput.BaseStream);
            else if (hear is null) await process.StandardOutput.BaseStream.CopyToAsync(output, ct);
            else while (await process.StandardOutput.ReadLineAsync(ct) is { } line) hear(line);
            await process.WaitForExitAsync(ct);
            return (process.ExitCode, output.ToArray(), await error);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); await process.WaitForExitAsync(CancellationToken.None); } catch (InvalidOperationException) { } // 等它真的走了，寫到一半的檔案才刪得掉
            throw;
        }
    }
}
