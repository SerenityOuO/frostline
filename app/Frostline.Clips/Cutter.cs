using static Frostline.Clips.Ffmpeg;

namespace Frostline.Clips;

/// <summary>把錄好的小檔剪成一段一段的影片。</summary>
sealed class Cutter(Ffmpeg ffmpeg, string folder, Match match, Wishes wishes)
{
    /// <summary>每隔幾秒放一張完整的畫面。從這些地方切開不用重新壓，縮短才會一下就好、畫質也不變。</summary>
    public const double Step = .5;
    /// <summary>直式固定這麼大：畫面能裁的範圍就這麼寬，再放大也不會更清楚。</summary>
    const int TallWidth = 1080, TallHeight = 1920;
    /// <summary>時間軸最多放幾格小圖。</summary>
    const int Frames = 24;

    Task<double>? skillBar;
    /// <summary>剪到第幾段了。同時剪兩段，暫存的檔案才不會互相蓋掉。</summary>
    int count;
    /// <summary>已經有人用的檔名：影片剪好才會出現在資料夾裡，在那之前別段不能也叫這個。</summary>
    readonly HashSet<string> taken = [];

    /// <summary>最後一殺有沒有錄到。</summary>
    public bool Has(Moment moment) => match.Segments.Any(s => s.Start <= moment.End && s.End >= moment.End);

    /// <summary>只留真的有錄到的部分。中間斷過的話，留有最後一殺（last）的那一截。</summary>
    public Cut? Recorded(Cut cut, double last)
    {
        var parts = Parts(cut.From, cut.To); // 和這段重疊的小檔
        if (parts.Count == 0) return null;
        var (from, to) = (parts[0].Start, parts[0].End);
        foreach (var part in parts.Skip(1))
            if (part.Start - to < 0.1) to = part.End;
            else if (to >= last) break; // 打完才斷的
            else (from, to) = (part.Start, part.End);
        var usable = new Cut(Math.Max(cut.From, from), Math.Min(cut.To, to - Recorder.Lag));
        return usable.Length >= 2 ? usable : null;
    }

    List<Segment> Parts(double from, double to) => [.. match.Segments.Where(s => s.End > from && s.Start < to).OrderBy(s => s.Start)];

    /// <summary>技能列多大，整場都一樣，所以只找一次。找幾個擊殺當下的畫面，都沒看到就當作最大。</summary>
    async Task<double> SkillBarAsync(IEnumerable<Moment> moments, CancellationToken ct)
    {
        foreach (var moment in moments.OrderByDescending(m => m.Score).Take(4))
        {
            if (match.Segments.Find(s => s.Start <= moment.End && s.End > moment.End) is not { } part || await ffmpeg.ProbeAsync(Path.Combine(folder, part.File), ct) is not { } screen) continue;
            var area = SkillBar.Area(screen.Width, screen.Height);
            var picture = await ffmpeg.PictureAsync(Path.Combine(folder, part.File), moment.End - part.Start, $"crop={area.Width}:{area.Height}:{area.X}:{area.Y}", ct);
            if (SkillBar.Find(picture, screen.Width, screen.Height) is { } size) return size;
        }
        return 1;
    }

    /// <summary>做出一段：橫式、直式各一支，加上封面和時間軸的小圖。做到一半斷掉，不會留下看起來像做好的東西。</summary>
    /// <param name="all">這一場挑出來的全部，找技能列用</param>
    public async Task<Clip> MakeAsync(Moment moment, Cut cut, IEnumerable<Moment> all, CancellationToken ct)
    {
        var clip = new Clip
        {
            Champion = match.Alias, ChampionName = match.Champion, Label = moment.Label, Streak = moment.Streak, Match = match.Name, Folder = wishes.Output,
            At = match.Began.AddSeconds(Math.Round(moment.Start - match.Zero)), Length = Math.Round(cut.Length, 3),
            Kills = [.. moment.Kills.Where(k => k.Time >= cut.From && k.Time <= cut.To).Select(k => new ClipKill(Math.Round(k.Time - cut.From, 3), k.Victim))],
            Peak = moment.Burst is { } burst && burst.From >= cut.From && burst.From <= cut.To ? Math.Round(burst.From - cut.From, 3) : null,
        };
        Directory.CreateDirectory(Path.Combine(wishes.Output, Library.DataFolder));
        lock (taken) taken.Add((clip = clip with { Name = Library.NameFor(wishes.Output, clip, taken) }).Name);
        var number = Interlocked.Increment(ref count);
        var (list, sound) = ($"剪{number}.txt", $"混音{number}.wav");

        var parts = Parts(cut.From, cut.To + Step);
        var screen = await ffmpeg.ProbeAsync(Path.Combine(folder, parts[0].File), ct) ?? throw new StopException("錄好的畫面讀不出來。");
        var bar = await (skillBar ??= SkillBarAsync(all, ct));
        var gain = await MixAsync(cut, sound, ct);
        await File.WriteAllLinesAsync(Path.Combine(folder, list), ["ffconcat version 1.0", .. parts.SelectMany(p => (string[])[$"file '{p.File}'", $"duration {N(p.End - p.Start)}"])], ct);

        // 4K 的部分全部留在顯示卡做，縮小後才拿出來。縮小用 bicubic：清晰度和 lanczos 幾乎一樣，但 scale_cuda 的 lanczos 會讓紅色和藍色偏暗。
        // 顯示卡錄影時把顏色換算成 BT.601，但檔案沒有標對，這裡要講明，再換成一般影片用的 BT.709，不然會偏色。
        const string Out = "hwdownload,format=nv12", Color = "format=yuv420p,colormatrix=smpte170m:bt709,setparams=range=tv:colorspace=bt709:color_primaries=bt709:color_trc=bt709,setsar=1";
        // 縮到剛好蓋滿再從中間裁，任何螢幕比例都不會變形。遊戲本來就沒那麼大的話，不放大
        var height = Math.Min(wishes.Height, SkillBar.Even(screen.Height));
        var width = SkillBar.Even(height * 16 / 9.0);
        var (up, down, low) = SkillBar.Split(screen.Width, screen.Height, bar, TallWidth, TallHeight);
        string Piece(Box box, int w, int h) // 整張縮到「那一塊剛好是要的大小」，再把那一塊裁出來
        {
            var (x, y) = (w / (double)box.Width, h / (double)box.Height);
            return $"scale_cuda={SkillBar.Even(screen.Width * x)}:{SkillBar.Even(screen.Height * y)}:interp_algo=bicubic:format=nv12,{Out},crop={w}:{h}:{SkillBar.Even(box.X * x)}:{SkillBar.Even(box.Y * y)}";
        }
        // 橫式、直式分成兩條線各做各的，比排在同一條線上快一倍
        var part = $"[0:v]trim=start={N(cut.From + Recorder.Lag - parts[0].Start)}:duration={N(cut.Length)},setpts=PTS-STARTPTS";
        var made = clip.Films.Select(Unfinished).ToArray();
        await ffmpeg.WorkAsync(folder,
        [
            "-hwaccel", "cuda", "-hwaccel_output_format", "cuda", "-extra_hw_frames", "4", "-f", "concat", "-safe", "0", "-i", list, "-i", sound,
            "-filter_complex", $"{part},scale_cuda={width}:{height}:force_original_aspect_ratio=increase:force_divisible_by=2:interp_algo=bicubic:format=nv12,{Out},crop={width}:{height},{Color}[wide]",
            "-filter_complex", $"{part},split[a][b];[a]{Piece(up, TallWidth, TallHeight - low)}[up];[b]{Piece(down, TallWidth, low)}[down];[up][down]vstack,{Color}[tall]",
            "-filter_complex", $"[1:a]volume={N(gain)}dB,alimiter=limit=0.84:level=disabled,aresample=48000,asplit[one][two]",
            "-map", "[wide]", "-map", "[one]", .. Encoding(height), made[0], "-map", "[tall]", "-map", "[two]", .. Encoding(TallWidth), made[1],
        ], ct);
        foreach (var (file, w, h) in ((string, int, int)[])[(made[0], width, height), (made[1], TallWidth, TallHeight)]) await VerifyAsync(ffmpeg, file, cut.Length, (w, h), ct);
        foreach (var (from, to) in made.Zip(clip.Films)) Files.Insist(() => File.Move(from, to, true));
        await DrawAsync(ffmpeg, clip, ct);
        Library.Save(clip); // 最後才寫：有這份才算做好
        return clip;
    }

    internal static string Unfinished(string film) => film.Replace("式.mp4", Library.Unfinished);

    // 用真的遊戲畫面量過：25 和原本的畫面並排看不出差別（VMAF 95）；19 大一倍，看起來也沒有比較好。
    // p4 比 p6 快一倍（4K 剪一段 12 秒變 6 秒），檔案一樣大、畫質分數只差 0.07
    internal static string[] Encoding(int lines) => [.. FilmEncoding(lines), .. SoundEncoding];
    internal static string[] FilmEncoding(int lines)
    {
        var most = lines switch { <= 1080 => 30, <= 1440 => 50, _ => 90 }; // 每秒最多幾 Mb
        return ["-r", "60", "-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", "25", "-b:v", "0", "-maxrate", $"{most}M", "-bufsize", $"{most * 2}M", "-g", $"{Step * 60:0}",
            "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv"];
    }
    internal static readonly string[] SoundEncoding = ["-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart"];

    /// <summary>把這一段的每種聲音混成一份，存成 <paramref name="file"/>。回傳要調大多少，成品才會是各平台常用的音量。</summary>
    async Task<double> MixAsync(Cut cut, string file, CancellationToken ct)
    {
        var sounds = match.Sounds.Where(s => s.Start < cut.To && File.Exists(Path.Combine(folder, s.File))).ToList();
        // 聲音比畫面晚一點點才開始錄，剛開錄就有擊殺的話，前面要先空著
        var graph = string.Concat(sounds.Select((s, i) => $"[{i}:a]adelay=delays={N(Math.Max(0, s.Start - cut.From) * 1000)}:all=1,apad,atrim=duration={N(cut.Length)}[s{i}];"))
            + (sounds.Count == 0 ? "anullsrc=r=48000:cl=stereo," : string.Concat(sounds.Select((_, i) => $"[s{i}]")) + $"amix=inputs={sounds.Count}:normalize=0,")
            + $"atrim=duration={N(cut.Length)},{Fade(cut.Length)},ebur128=framelog=quiet[a]";
        var report = await ffmpeg.WorkAsync(folder,
        [
            .. sounds.SelectMany(s => (string[])["-f", "f32le", "-ar", $"{Capture.Rate}", "-ac", "2", "-ss", N(Math.Max(0, cut.From - s.Start)), "-t", N(cut.Length), "-i", s.File]),
            "-filter_complex", graph, "-map", "[a]", "-c:a", "pcm_f32le", file,
        ], ct);
        var loudness = Loudness(report);
        return loudness <= -69 ? 0 : Math.Clamp(-14 - loudness, -20, 50);
    }

    /// <summary>頭尾各淡一下，切開的地方才不會「啪」一聲。</summary>
    static string Fade(double length) => $"afade=t=in:d=0.08,afade=t=out:st={N(Math.Max(0, length - 0.2))}:d=0.2";

    internal static async Task<double> VerifyAsync(Ffmpeg ffmpeg, string file, double length, (int, int)? size, CancellationToken ct)
    {
        var info = await ffmpeg.ProbeAsync(file, ct);
        if (info is not { HasSound: true } || size is { } wanted && (info.Width, info.Height) != wanted || Math.Abs(info.Length - length) > 1)
            throw new StopException($"剪出來的影片不對：應該要 {length:0.0} 秒，結果是 {info?.Length ?? 0:0.0} 秒。");
        return info.Length;
    }

    /// <summary>封面，和時間軸上的一格一格。都只取畫面中間，避開技能列、小地圖和聊天。</summary>
    internal static async Task DrawAsync(Ffmpeg ffmpeg, Clip clip, CancellationToken ct)
    {
        var film = clip.Films.First(File.Exists);
        // 最後一殺後面一點點，「四殺！」的大字正好出來；沒有擊殺就是傷害數字跳出來的時候
        var best = Math.Min(clip.Kills.Count > 0 ? clip.Kills[^1].At + .6 : clip.Peak + .5 ?? clip.Length / 2, clip.Length - .2);
        // 小圖只看完整的那些畫面，不用把整支解開。discard＝其他的連讀都不讀，4K 的一支快三倍
        var keys = (int)(clip.Length / Step) + 1;
        var picks = Enumerable.Range(0, Frames).Select(i => Math.Min(keys - 1, (int)((i + .5) * clip.Length / Frames / Step))).Distinct().ToList();
        await Task.WhenAll(
            ffmpeg.WorkAsync("", ["-ss", N(Math.Max(0, best)), "-i", film, "-frames:v", "1", "-vf", "crop=iw*.66:ih*.66,scale=1152:648", "-q:v", "3", "-update", "1", clip.Poster], ct),
            ffmpeg.WorkAsync("", ["-discard", "nokey", "-skip_frame", "nokey", "-i", film, "-frames:v", "1", "-fps_mode", "vfr", "-vf", $"select='{string.Join('+', picks.Select(k => $"eq(n,{k})"))}',crop=ih*.66*112/136:ih*.66,scale=112:136,tile={picks.Count}x1", "-q:v", "4", "-update", "1", clip.Strip], ct));
    }

    /// <summary>把一段縮短，橫式直式一起。開頭對齊到最近的半秒，不重新壓畫面，所以很快、畫質不變。原本那兩支進資源回收筒。</summary>
    public static async Task<Clip> TrimAsync(Ffmpeg ffmpeg, Clip clip, double from, double to, CancellationToken ct)
    {
        from = Math.Clamp(Math.Round(from / Step) * Step, 0, clip.Length);
        to = Math.Min(to, clip.Length);
        if (to - from < 1) throw new StopException("太短了。");
        var films = clip.Films.Where(File.Exists).ToList();
        var length = 0.0;
        foreach (var film in films)
        {
            await ffmpeg.WorkAsync("", ["-ss", N(from), "-t", N(to - from), "-i", film, "-map", "0:v", "-map", "0:a", "-c:v", "copy", "-af", Fade(to - from), .. SoundEncoding, Unfinished(film)], ct);
            length = await VerifyAsync(ffmpeg, Unfinished(film), to - from, null, ct);
        }
        foreach (var film in films)
        {
            Files.Insist(() => Library.Remove(film, recycle: true));
            Files.Insist(() => File.Move(Unfinished(film), film, true));
        }
        var shorter = clip with { Length = Math.Round(length, 3), Peak = clip.Peak >= from && clip.Peak <= to ? Math.Round(clip.Peak.Value - from, 3) : null, Kills = [.. clip.Kills.Where(k => k.At >= from && k.At <= to).Select(k => k with { At = Math.Round(k.At - from, 3) })] };
        await DrawAsync(ffmpeg, shorter, ct);
        Library.Save(shorter);
        return shorter;
    }
}
