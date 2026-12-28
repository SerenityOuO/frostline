namespace Frostline.Clips;

/// <summary>整個流程：等你開打 → 背景錄 → 打完剪 → 等下一場。</summary>
/// <param name="wishes">每一場開始前問一次現在的設定，改了下一場就生效</param>
/// <param name="game">對局資料的位址</param>
/// <param name="find">怎麼找遊戲視窗，測試時換成假的</param>
sealed class Runner(Func<Wishes> wishes, Voice voice, Uri game, Func<(nint Window, int Process)?> find)
{
    /// <summary>最近這麼多秒的畫面一律先留著，因為還不知道這一波會不會變成連殺。</summary>
    const double Recent = 45;
    /// <summary>片段前後多留一點，之後想改秒數重剪也夠用。</summary>
    const double Spare = 14;
    const long EnoughSpace = 10L << 30, LeastSpace = 2L << 30;
    /// <summary>空間夠的話整場都先留著，打完才看得出哪裡一瞬間打掉很多血。4K 一場大約 5～10 GB，剪完就刪。</summary>
    const long PlentyOfSpace = 30L << 30;
    const string Raw = "暫存", Done = "已剪完";

    /// <summary>剪完留著原始片段，開發時檢查用。</summary>
    public bool Keep { get; init; }

    /// <summary>剛錄完的那一場。打完停在結算畫面時，不能當成又開了一場。</summary>
    int finished;

    /// <param name="games">錄完幾場就結束；平常一直等下去</param>
    public async Task RunAsync(CancellationToken ct, int games = int.MaxValue)
    {
        var ffmpeg = await Ffmpeg.FindAsync(ct);
        voice.Problem(null);
        for (var recorded = 0; ; recorded++)
        {
            if (!wishes().On)
            {
                while (find() is not null && !wishes().On) await Task.Delay(1000, ct); // 打到一半關掉的，等遊戲結束再剪，不搶顯示卡
                if (!wishes().On) { await CutAllAsync(ffmpeg, ct); voice.Working?.Invoke(false); return; }
                finished = 0; // 又打開了，還在打的這一場接著錄
            }
            if (find() is not { } playing || playing.Process == finished) // 正在打的話先錄，打完再剪，不搶顯示卡
            {
                await CutAllAsync(ffmpeg, ct);
                voice.Working?.Invoke(false);
            }
            if (recorded >= games) return;
            var now = wishes();
            try { voice.Problem(await RecordAsync(ffmpeg, now, ct)); }
            catch (Exception e) when (e is StopException or IOException or UnauthorizedAccessException)
            {
                voice.Problem(e is StopException ? e.Message : $"沒辦法存到「{now.Output}」，換一個資料夾試試。");
                finished = find()?.Process ?? 0;
                while (finished != 0 && find()?.Process == finished) await Task.Delay(2000, ct); // 這一場錄不了，等它打完：還在打就剪會搶顯示卡
            }
        }
    }

    /// <summary>等到真的開打再錄，錄到打完。回傳使用者該知道的問題。</summary>
    async Task<string?> RecordAsync(Ffmpeg ffmpeg, Wishes now, CancellationToken ct)
    {
        using var live = new LiveGame(game);
        (nint Window, int Process) target;
        Match? match;
        while (true)
        {
            if (!wishes().On) return null;
            var open = find();
            if (open is null) finished = 0; // 遊戲關掉了，接下來一定是新的一場
            if (open is { } found && found.Process != finished && await live.JoinAsync(ct) is { } joined) { (target, match) = (found, joined); break; }
            await Task.Delay(2000, ct);
        }
        now = wishes(); // 等的時候可能改過設定
        Directory.CreateDirectory(now.Output);
        if (Space(now) < EnoughSpace) throw new StopException($"放影片的硬碟剩不到 {EnoughSpace >> 30} GB，這場沒有錄。清出空間就會繼續。");
        while (Directory.Exists(Path.Combine(now.Output, Raw, match.Name))) match.Began = match.Began.AddMinutes(1); // 同一分鐘內又開一場或斷線重連，不蓋掉前一場
        var folder = Path.Combine(now.Output, Raw, match.Name);
        Directory.CreateDirectory(folder);
        match.Save(folder);
        voice.Working?.Invoke(true); // 到剪完才說 false：中間沒有空檔，霜線不會剛好挑在打完、還沒開始剪的時候更新
        voice.Note("開始錄");

        var (moments, whole) = (new List<Moment>(), Space(now) > PlentyOfSpace);
        var busy = new List<int>();
        var error = "";
        var (asked, saved, listened, collected) = (0.0, 0.0, 0.0, 0.0);
        var (number, failures, begun, retry) = (1, 0, Clock.Now, 0.0);
        var recorder = new Recorder(ffmpeg, target.Window, folder, number);
        using var sounds = new Sounds(now, target.Process, folder, match);
        try
        {
            while (match.Result is null)
            {
                var time = Clock.Now;
                if (time - listened > (match.Sounds.Count == 0 ? .5 : 5)) { sounds.Check(); listened = time; }
                await Task.Delay(500, ct);
                time = Clock.Now;
                if (time - asked > .9)
                {
                    asked = time;
                    if (GraphicsCard.Busy is { } percent) busy.Add(percent);
                    await live.UpdateAsync(match, ct);
                    if (time - live.Answered > 10 && find()?.Process != target.Process) break; // 打完關掉了、沒打完就離開，或斷線重連
                    moments = Highlights.Find(match); // 這裡不管要幾連殺：先都留著，剪的時候才照設定挑
                }
                if (time - collected > Recorder.SegmentLength) { recorder.Collect(match, Needed); collected = time; } // 兩秒才多一個小檔
                if (time - saved > 5)
                {
                    match.Save(folder);
                    saved = time;
                    if (!wishes().On) break;
                    if (Space(now) < EnoughSpace) whole = false;
                    if (Space(now) < LeastSpace) throw new StopException("放影片的硬碟快滿了，先停止錄影。已經錄到的打完會剪好。");
                }

                // 換解析度或顯示卡重設時，視窗會換一個，錄影就斷了，要接著錄。一直失敗就隔久一點再試
                if (recorder.Running || time < retry || find() is not { } again) continue;
                if (again.Process != target.Process) break; // 斷線重連，遊戲整個重開了，當成另外一段來錄
                error = await recorder.StopAsync();
                recorder.Collect(match, Needed);
                recorder.Dispose();
                failures = time - begun < 10 ? failures + 1 : 0;
                (begun, retry) = (time, time + Math.Min(30, failures * 2));
                recorder = new(ffmpeg, again.Window, folder, ++number);
            }
            finished = target.Process;
            if (match.Result is not null) await Task.Delay(1500, ct); // 最後一殺常常就在結束前，多錄一下
        }
        finally
        {
            // 打完、中途離開、關掉霜線，都把最後一小段收好
            if (await recorder.StopAsync() is { Length: > 0 } last) error = last;
            recorder.Collect(match, Needed);
            recorder.Dispose();
            sounds.Dispose();
            match.Save(folder);
        }
        voice.Note($"錄完了：擊殺 {match.Kills.Count}、精彩的 {Highlights.Find(match, wishes().Streak).Count} 段，每秒抓到 {recorder.RealFramesPerSecond:0} 張{(busy.Count == 0 ? "" : $"，顯示卡平均 {busy.Average():0}%、最忙 {busy.Max()}%")}{(recorder.Yields ? "" : "，顯示卡沒有讓遊戲先用")}{(error == "" ? "" : $"，錄影工具說：{error}")}");
        if (!wishes().On) return null;
        if (match.Segments.Count == 0) return "這場沒有錄到畫面。遊戲要用「無邊框」或「視窗」模式。";
        return sounds.Problem is { } silent ? $"這場錄不到{silent}。" : null;

        bool Needed(Segment s) => whole || s.End > Clock.Now - Recent || moments.Any(m => s.End > m.Start - Spare && s.Start < m.End + Spare);
    }

    static long Space(Wishes now)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(now.Output))!).AvailableFreeSpace; }
        catch (ArgumentException) { return long.MaxValue; } // 網路上的資料夾問不到
    }

    /// <summary>有沒有錄好還沒剪的，例如剪到一半關掉霜線。</summary>
    public static bool HasLeft(IEnumerable<string> folders) => folders.SelectMany(Raws).Any(f => Match.Has(f) && !File.Exists(Path.Combine(f, Done)));
    static string[] Raws(string output) => Directory.Exists(Path.Combine(output, Raw)) ? Directory.GetDirectories(Path.Combine(output, Raw)) : [];

    /// <summary>把錄好還沒剪的都剪掉，包括上次當掉、停電或關掉霜線留下來的。剪不成的留著原始片段，不影響下一場。</summary>
    async Task CutAllAsync(Ffmpeg ffmpeg, CancellationToken ct)
    {
        const string useless = "可以刪";
        foreach (var output in wishes().Folders)
            foreach (var folder in Raws(output))
            {
                var done = Path.Combine(folder, Done);
                if (File.Exists(done) && File.ReadAllText(done) == useless) await Match.DeleteAsync(folder); // 上次沒刪乾淨
                if (!Match.Has(folder) || File.Exists(done)) continue;
                voice.Working?.Invoke(true);
                for (var tries = 1; ; tries++)
                    try
                    {
                        if (!await CutAsync(ffmpeg, folder, output, ct, tries == 1 ? 2 : 1)) return; // 下一場開打了，先錄
                        File.WriteAllText(done, Keep ? "留著" : useless);
                        if (!Keep) await Match.DeleteAsync(folder);
                        break;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        voice.Note($"剪片出錯：{e.GetType().Name}：{(e is StopException ? e.Message.Replace(output, "…") : "")}");
                        if (tries == 1) continue;
                        voice.Problem("有一場剪不出來，原始片段還留在「暫存」裡。");
                        File.WriteAllText(done, e.ToString());
                        break;
                    }
            }
    }

    /// <summary>剪一場。中途又開打就先停下來，回 false；已經剪好的不會重做。</summary>
    /// <param name="together">同時剪幾段。一段用不滿顯示卡，兩段一起平均快三成；做壞了重來時一段一段剪，可能是記憶體不夠</param>
    public async Task<bool> CutAsync(Ffmpeg ffmpeg, string folder, string output, CancellationToken ct, int together = 2)
    {
        var (match, now) = (Match.Load(folder), wishes());
        var cutter = new Cutter(ffmpeg, folder, match, now with { Folders = [output] });
        bool Playing() => find() is { } open && open.Process != finished;
        if (match.Bursts is null || match.Bursts.Any(b => b.Foes == 0)) // 舊版看的不知道打到幾個人，重看
        {
            var began = Clock.Now;
            try { match.Bursts = await Bursts.FindAsync(ffmpeg, folder, match, Playing, ct); }
            catch (StopException e) { match.Bursts = []; voice.Note($"找爆發出錯：{e.Message}"); } // 其他的照樣剪
            if (match.Bursts is null) return false;
            match.Save(folder);
            voice.Note($"整場看過一遍：一瞬間打了一群人 {match.Bursts.Count} 次，花了 {Clock.Now - began:0} 秒");
        }
        var all = Highlights.Find(match, now.Streak);
        var moments = all.Where(cutter.Has).ToList(); // 程式中途才開的話，前面的擊殺沒有畫面
        var todo = moments.Where(m => !match.Made.Contains(m.Start)).ToList();
        var stopped = false;
        await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = together, CancellationToken = ct }, async (moment, _) =>
        {
            if (cutter.Recorded(Highlights.Around(moment, match), moment.End) is not { } cut) return;
            if (Playing()) stopped = true; // 只會從 false 變 true，兩段同時問也不會互相蓋掉
            if (stopped) return;
            await cutter.MakeAsync(moment, cut, moments, ct); // 一段做壞了，另一段照樣做完：停在一半會留下沒有資料的影片
            lock (todo)
            {
                match.Made.Add(moment.Start);
                match.Save(folder);
                voice.Changed();
                if (Library.Tidy(now.Folders, (long)now.Limit << 30) is > 0 and var removed) voice.Note($"超過上限，刪掉最舊的 {removed} 段");
            }
        });
        if (stopped) return false;
        voice.Note($"剪好 {match.Made.Count} 段{(all.Count > moments.Count ? $"，另外 {all.Count - moments.Count} 段那時候沒有在錄" : "")}");
        return true;
    }
}
