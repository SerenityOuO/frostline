using System.Text;
using static Frostline.Clips.Ffmpeg;

namespace Frostline.Clips;

/// <summary>要接成什麼樣子。</summary>
/// <param name="Clips">照順序</param>
/// <param name="Cuts">每個交接用哪一種轉場，見 <see cref="Joiner.Cuts"/>。比片段少一個</param>
/// <param name="Song">配樂的檔案；null＝只有原本的聲音</param>
/// <param name="SongFrom">從歌的第幾秒開始</param>
public sealed record Mix(IReadOnlyList<Clip> Clips, IReadOnlyList<string> Cuts, string? Song = null, double SongFrom = 0);

/// <summary>
/// 把幾段接成一支，橫式、直式一起做。什麼時候交接、聲音多大都照預覽（web/js/pages/mix.js）算，成品才會和預覽一樣。
/// 時間一律用「第幾張畫面」來算，接幾十段也不會越差越多。
/// </summary>
static class Joiner
{
    const int Rate = 60, Sound = 48000;
    /// <summary>有配樂的時候，遊戲的聲音留多少；歌調到多大聲（LUFS）；最後幾秒慢慢收掉。</summary>
    const double Game = .4, Loud = -15, Last = 1.8;
    /// <summary>封面最多切成幾條。</summary>
    const int Strips = 6;
    /// <summary>幾段做一塊，見 <see cref="Blocks"/>。</summary>
    const int Together = 4;

    /// <summary>每種轉場多久（秒）。和 web/js/ui/mixer.js 一樣。</summary>
    public static readonly IReadOnlyDictionary<string, double> Cuts = new Dictionary<string, double> { ["melt"] = .7, ["focus"] = .8, ["light"] = .9, ["dark"] = .7, ["open"] = .9, ["none"] = 0 };

    /// <param name="output">存在哪個資料夾</param>
    /// <param name="progress">做到哪裡了（0～1）</param>
    public static async Task<Clip> JoinAsync(Ffmpeg ffmpeg, Mix mix, string output, Action<double> progress, CancellationToken ct, int together = Together)
    {
        var clips = mix.Clips;
        if (clips.Count < 2 || mix.Cuts.Count != clips.Count - 1 || !mix.Cuts.All(Cuts.ContainsKey)) throw new StopException("至少要兩段才能接。");
        var kinds = new Func<Clip, string>[] { c => c.Wide, c => c.Tall }.Where(film => clips.All(c => File.Exists(film(c)))).ToList();
        if (kinds.Count == 0) throw new StopException("這幾段有的只剩橫式、有的只剩直式，接不起來。");

        // 每一段幾張，和下一段疊著幾張
        int[] frames = [.. clips.Select(c => (int)(c.Length * Rate + .01))];
        int[] over = [.. mix.Cuts.Select((cut, i) => (int)Math.Round(Math.Min(Cuts[cut], Math.Min(clips[i].Length, clips[i + 1].Length) / 2) * Rate))];
        int[] begins = [.. frames.Select((_, i) => frames.Take(i).Sum() - over.Take(i).Sum())];
        var length = (begins[^1] + frames[^1]) / (double)Rate;

        var clip = new Clip
        {
            ChampionName = "合輯", Label = $"{clips.Count} 段", Folder = output, Length = Math.Round(length, 3), At = DateTime.Today.AddSeconds((int)DateTime.Now.TimeOfDay.TotalSeconds),
            Star = true, // 自己挑、自己接的，不要被自動清掉
            Parts = [.. clips.SelectMany(c => c.Parts.Count > 0 ? c.Parts : [c.Champion])],
            Kills = [.. clips.SelectMany((c, i) => c.Kills.Select(k => k with { At = Math.Round(begins[i] / (double)Rate + k.At, 3) }))],
        };
        Directory.CreateDirectory(Path.Combine(output, Library.DataFolder));
        clip = clip with { Name = Library.NameFor(output, clip) };

        var work = Directory.CreateTempSubdirectory("frostline-");
        try
        {
            await using (var from = typeof(Joiner).Assembly.GetManifestResourceStream("Cuts.cl")!)
            await using (var to = File.Create(Path.Combine(work.FullName, "Cuts.cl"))) await from.CopyToAsync(to, ct);
            using var all = CancellationTokenSource.CreateLinkedTokenSource(ct);
            async Task<T> Side<T>(Task<T> task) { try { return await task; } catch { all.Cancel(); throw; } } // 一邊做壞了，其他的也不用做了
            var parts = new double[kinds.Count];
            var sound = Side(MixAsync(ffmpeg, mix, kinds[0], frames, over, length, work.FullName, all.Token));
            var films = kinds.Select((film, n) => Side(FilmAsync(ffmpeg, mix, film, frames, over, begins, together, work.FullName, $"{n}", part => { parts[n] = part; progress(Math.Min(.99, parts.Average())); }, all.Token))).ToList();
            await Task.WhenAll([sound, .. films]);

            var made = await Task.WhenAll(kinds.Select(async (film, n) =>
            {
                var target = Cutter.Unfinished(film(clip));
                await ffmpeg.WorkAsync(work.FullName, ["-f", "concat", "-safe", "0", "-i", $"{n}.txt", "-i", await sound, "-map", "0:v", "-map", "1:a", "-c:v", "copy", .. Cutter.SoundEncoding, target], ct);
                await Cutter.VerifyAsync(ffmpeg, target, length, await films[n], ct);
                return (From: target, To: film(clip));
            }));
            foreach (var (from, to) in made) Files.Insist(() => File.Move(from, to, true));
            await Cutter.DrawAsync(ffmpeg, clip, ct);
            await CoverAsync(ffmpeg, clips, clip, ct);
            Library.Save(clip); // 最後才寫：有這份才算做好
            return clip;
        }
        catch (StopException e) when (e.Message.Contains("opencl", StringComparison.OrdinalIgnoreCase)) { throw new StopException("這台的 ffmpeg 不能做轉場。在終端機執行 winget install Gyan.FFmpeg，裝 8.1 以上的完整版。"); }
        finally
        {
            foreach (var half in clip.Films.Select(Cutter.Unfinished)) Files.Try(() => Files.Insist(() => File.Delete(half)));
            Files.Try(() => Files.Insist(() => work.Delete(true)));
        }
    }

    /// <summary>從第 <paramref name="First"/> 段的第 <paramref name="From"/> 張，做到第 <paramref name="Last"/> 段的第 <paramref name="To"/> 張。</summary>
    readonly record struct Block(int First, int Last, int From, int To);

    /// <summary>
    /// 每幾段做成一塊，最後再原封不動接起來。ffmpeg 會把用過的每一段都留在記憶體裡，三十段一次做完要 6 GB 以上。
    /// 切在一段的中間，而且正好在半秒上：成品每半秒一張完整的畫面，縮短和時間軸的小圖都靠它。
    /// </summary>
    static List<Block> Blocks(int[] frames, int[] over, int[] begins, int together)
    {
        const int Half = (int)(Cutter.Step * Rate);
        var blocks = new List<Block>();
        var (first, from) = (0, 0);
        for (var i = 1; i < frames.Length - 1; i++)
        {
            if (i - first < together - 1) continue;
            var (head, tail) = (over[i - 1], frames[i] - over[i]);
            var cut = (begins[i] + (head + tail) / 2) / Half * Half - begins[i];
            if (cut <= head || cut >= tail) continue; // 這一段太短，中間沒有半秒的地方，切下一段
            blocks.Add(new(first, i, from, cut));
            (first, from) = (i, cut);
        }
        blocks.Add(new(first, frames.Length - 1, from, frames[^1]));
        return blocks;
    }

    /// <summary>橫式或直式的畫面，一塊一塊做。順序寫在「<paramref name="name"/>.txt」。</summary>
    /// <returns>多大</returns>
    static async Task<(int Width, int Height)?> FilmAsync(Ffmpeg ffmpeg, Mix mix, Func<Clip, string> film, int[] frames, int[] over, int[] begins, int together, string work, string name, Action<double> progress, CancellationToken ct)
    {
        var sizes = await Task.WhenAll(mix.Clips.Select(async c => await ffmpeg.ProbeAsync(film(c), ct) ?? throw new StopException("有一段影片打不開。")));
        var (width, height) = sizes.MaxBy(s => s.Height) is { } most ? (most.Width, most.Height) : default; // 換過解析度的話，以最大的為準
        var order = new StringBuilder("ffconcat version 1.0\n");
        var (done, whole) = (0, begins[^1] + frames[^1]);
        foreach (var (block, n) in Blocks(frames, over, begins, together).Select((b, n) => (b, n)))
        {
            var (made, how, before) = ($"{name}_{n}.mp4", $"{name}_{n}.txt", done);
            await File.WriteAllTextAsync(Path.Combine(work, how), Picture(block, frames, over, mix.Cuts, width, height), ct);
            await ffmpeg.WorkAsync(work,
            [
                "-init_hw_device", "opencl=gpu,device_vendor=NVIDIA", "-filter_hw_device", "gpu", .. Enumerable.Range(block.First, block.Last - block.First + 1).SelectMany(i => (string[])["-threads", "2", "-i", film(mix.Clips[i])]), // 解碼兩條就夠快，條數越多越吃記憶體
                "-/filter_complex", how, "-map", "[v]", .. Cutter.FilmEncoding(Math.Min(width, height)), made,
            ], ct, time => progress((before + time * Rate) / whole));
            var count = begins[block.Last] + block.To - begins[block.First] - block.From;
            order.Append($"file '{made}'\nduration {N(count / (double)Rate)}\n");
            done += count;
        }
        await File.WriteAllTextAsync(Path.Combine(work, $"{name}.txt"), order.ToString(), ct);
        return (width, height);
    }

    /// <summary>每一段拆成三塊：和前一段疊著的開頭、中間、和下一段疊著的結尾。只有疊著的要算轉場，中間原封不動。</summary>
    static string Picture(Block block, int[] frames, int[] over, IReadOnlyList<string> cuts, int width, int height)
    {
        const string Smooth = "flags=bicubic+accurate_rnd+full_chroma_int+full_chroma_inp", Yuv = "in_color_matrix=bt709:out_color_matrix=bt709";
        var graph = new StringBuilder();
        var row = new List<string>();
        for (var i = block.First; i <= block.Last; i++)
        {
            var (head, tail) = (i > block.First ? over[i - 1] : 0, i < block.Last ? over[i] : 0);
            var (from, to) = (i > block.First ? head : block.From, i < block.Last ? frames[i] - tail : block.To);
            var pieces = ((string Name, int From, int To)[])[("head", 0, head), ("body", from, to), ("tail", frames[i] - tail, frames[i])];
            pieces = [.. pieces.Where(p => p.To > p.From)];
            graph.Append($"[{i - block.First}:v]setpts=PTS-STARTPTS,fps={Rate},scale={width}:{height}:{Smooth},setsar=1,format=yuv420p,tpad=stop={Rate}:stop_mode=clone,split={pieces.Length}{string.Concat(pieces.Select(p => $"[{p.Name}{i}_]"))};");
            foreach (var p in pieces) graph.Append($"[{p.Name}{i}_]trim=start_frame={p.From}:end_frame={p.To},setpts=PTS-STARTPTS[{p.Name}{i}];");
            if (head > 0)
            {
                foreach (var side in (string[])[$"tail{i - 1}", $"head{i}"]) graph.Append($"[{side}]scale={Yuv}:in_range=tv:out_range=pc:{Smooth},format=rgba,hwupload[{side}g];");
                graph.Append($"[tail{i - 1}g][head{i}g]xfade_opencl=transition=custom:source=Cuts.cl:kernel={cuts[i - 1]}:duration={N(head / (double)Rate)}:offset=0,hwdownload,format=rgba,scale={Yuv}:in_range=pc:out_range=tv:{Smooth},format=yuv420p,setsar=1,setpts=N/({Rate}*TB)[join{i}];"); // 它會把最後一張往後多推一格，所以重新編號
                row.Add($"[join{i}]");
            }
            if (to > from) row.Add($"[body{i}]");
        }
        return $"{graph}{string.Concat(row)}concat=n={row.Count}:v=1:a=0,setparams=range=tv:colorspace=bt709:color_primaries=bt709:color_trc=bt709[v]";
    }

    /// <summary>聲音：交接的地方一邊小聲一邊大聲，配樂調到固定的音量再疊上去。</summary>
    /// <returns>存成哪個檔案</returns>
    static async Task<string> MixAsync(Ffmpeg ffmpeg, Mix mix, Func<Clip, string> film, int[] frames, int[] over, double length, string work, CancellationToken ct)
    {
        const string Same = $"aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo";
        const int PerFrame = Sound / Rate;
        var graph = new StringBuilder();
        for (var i = 0; i < frames.Length; i++) graph.Append($"[{i}:a]{Same},asetpts=PTS-STARTPTS,apad,atrim=end_sample={frames[i] * PerFrame}[s{i}];");
        var last = "s0";
        for (var i = 1; i < frames.Length; i++)
        {
            graph.Append($"[{last}][s{i}]").Append(over[i - 1] > 0 ? $"acrossfade=ns={over[i - 1] * PerFrame}:c1=qsin:c2=qsin" : "concat=n=2:v=0:a=1").Append($"[m{i}];");
            last = $"m{i}";
        }
        string[] song = [];
        if (mix.Song is not null)
        {
            var whole = (await ffmpeg.ProbeLengthAsync(mix.Song, ct)) is > 0 and var known ? known : throw new StopException("這首歌打不開，換一首試試。");
            song = ["-stream_loop", $"{(int)((mix.SongFrom + length) / whole)}", "-i", mix.Song]; // 歌比影片短就從頭再來
            var used = $"{Same},asetpts=N/SR/TB,atrim=start={N(mix.SongFrom)}:duration={N(length)},asetpts=PTS-STARTPTS";
            var loudness = Loudness(await ffmpeg.WorkAsync(work, [.. song, "-map", "0:a:0", "-af", $"{used},ebur128=framelog=quiet", "-f", "null", "-"], ct));
            var gain = loudness <= -69 ? 0 : Math.Clamp(Loud - loudness, -25, 20);
            graph.Append($"[{frames.Length}:a:0]{used},volume={N(gain)}dB,afade=t=in:d=0.05,afade=t=out:st={N(Math.Max(0, length - Last))}:d={N(Last)}[song];[{last}]volume={N(Game)}[game];[game][song]amix=inputs=2:duration=first:normalize=0,");
        }
        else graph.Append($"[{last}]");
        await File.WriteAllTextAsync(Path.Combine(work, "聲音.txt"), $"{graph}alimiter=limit=0.84:level=disabled,aresample={Sound}[a]", ct); // 段數多的時候，寫在指令裡會超過 Windows 的長度上限
        await ffmpeg.WorkAsync(work, [.. mix.Clips.SelectMany(c => (string[])["-i", film(c)]), .. song, "-/filter_complex", "聲音.txt", "-map", "[a]", "-c:a", "pcm_f32le", "混音.wav"], ct);
        return "混音.wav";
    }

    /// <summary>封面：每一段的封面各切中間一條，照順序排成一張。</summary>
    static async Task CoverAsync(Ffmpeg ffmpeg, IReadOnlyList<Clip> clips, Clip made, CancellationToken ct)
    {
        string[] covers = [.. clips.Take(Strips).Select(c => c.Poster)];
        if (!covers.All(File.Exists)) return; // 那就用影片裡的一張
        var cut = string.Concat(covers.Select((_, i) => $"[{i}:v]scale=1152:648,crop={1152 / covers.Length}:648[c{i}];"));
        await ffmpeg.WorkAsync("", [.. covers.SelectMany(c => (string[])["-i", c]), "-filter_complex", $"{cut}{string.Concat(covers.Select((_, i) => $"[c{i}]"))}hstack=inputs={covers.Length},scale=1152:648", "-frames:v", "1", "-q:v", "3", "-update", "1", made.Poster], ct);
    }
}
