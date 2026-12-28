using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Regex = System.Text.RegularExpressions.Regex;
using Frostline;
using Frostline.Clips;
using Frostline.Clips.Tests;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var invariant = CultureInfo.InvariantCulture;
const string Friend = "假的Discord";

// 只開始錄影就放著，讓測試把它強制關掉
if (args is ["--record", var watched, var place])
{
    using var recorder = new Recorder(await Ffmpeg.FindAsync(default), nint.Parse(watched), place, 1);
    Console.WriteLine("開始");
    await Task.Delay(60_000);
    return 0;
}

// 只開假遊戲，一直印「第幾秒 畫了幾張 這一小段隔最久的是幾毫秒」，給比較各種錄法的腳本用：--load <負擔> [一秒最多幾張]
if (args is ["--load", var busy, .. var most])
{
    using var window = new FakeWindow(3840, 2160, null, int.Parse(busy), cap: most is [var cap] ? int.Parse(cap) : 0);
    Console.WriteLine(window.Handle);
    for (var i = 0; i < 6000; i++) { Console.WriteLine($"{Clock.Now:0.0000} {window.Frames} {window.Longest:0.00}"); window.Longest = 0; await Task.Delay(50); }
    return 0;
}

// 量錄影會拖慢遊戲多少：--speed <負擔> [鎖幾張]。負擔越大，假遊戲越吃顯示卡。不錄和錄輪流量，才不會被別的程式影響
if (args is ["--speed", var load, .. var top])
{
    using var heavy = new FakeWindow(3840, 2160, null, int.Parse(load), cap: top is [var limit] ? int.Parse(limit) : 0);
    var (tool, temporary) = (await Ffmpeg.FindAsync(default), Directory.CreateTempSubdirectory("霜線").FullName);
    async Task<(double Rate, double Longest, int? Busy)> Speed()
    {
        await Task.Delay(1500);
        var (t, f) = (Clock.Now, heavy.Frames);
        heavy.Longest = 0;
        await Task.Delay(4000);
        return ((heavy.Frames - f) / (Clock.Now - t), heavy.Longest, GraphicsCard.Busy);
    }
    for (var round = 1; round <= 3; round++)
    {
        var alone = await Speed();
        using var recorder = new Recorder(tool, heavy.Handle, temporary, round);
        var together = await Speed();
        await recorder.StopAsync();
        Console.WriteLine($"不錄 {alone.Rate:0.0} 張（最久隔 {alone.Longest:0.0} 毫秒，顯示卡 {alone.Busy}%），錄的時候 {together.Rate:0.0} 張（{together.Longest:0.0} 毫秒，{together.Busy}%）：{together.Rate / alone.Rate - 1:+0.0%;-0.0%;0.0%}，錄到 {recorder.RealFramesPerSecond:0} 張{(recorder.Yields ? "" : "，顯示卡沒有讓遊戲先用")}");
    }
    Directory.Delete(temporary, true);
    return 0;
}

// 留下來的原始片段重剪一次：--cut <那一場的資料夾> <成品放哪裡>
if (args is ["--cut", var raw, var made])
{
    var match = Match.Load(raw);
    match.Made.Clear();
    match.Save(raw);
    await new Runner(() => new([made], []), new(Console.WriteLine, _ => { }, () => { }), LiveGame.Official, () => null).CutAsync(await Ffmpeg.FindAsync(default), raw, made, default);
    return 0;
}

// 拿片庫裡的幾段真的接一支，看要多久：--join <片庫> <成品放哪裡> <轉場，逗號分開> <歌，沒有就寫 -> <從第幾秒> [哪幾段，看檔名裡的字]…
if (args is ["--join", var library, var joined, var kinds, var tune, var start, .. var wanted])
{
    var all = Library.All([library]);
    var chosen = wanted.Select(w => all.First(c => c.Name.Contains(w))).ToList();
    var cuts = kinds.Split(',');
    var spent = Stopwatch.StartNew();
    var peak = 0L;
    var clip = await Joiner.JoinAsync(await Ffmpeg.FindAsync(default), new(chosen, [.. chosen.Skip(1).Select((_, i) => cuts[i % cuts.Length])], tune == "-" ? null : tune, double.Parse(start, invariant)), joined, part =>
    {
        foreach (var p in Process.GetProcessesByName("ffmpeg")) using (p) try { peak = Math.Max(peak, p.WorkingSet64); } catch (InvalidOperationException) { }
    }, default);
    Console.WriteLine($"{clip.Name}：{clip.Length:0.0} 秒，花了 {spent.Elapsed.TotalSeconds:0.0} 秒，ffmpeg 最多用 {peak >> 20} MB");
    return 0;
}

// 看幾張畫面的技能列找不找得到：--bar <圖片>…
if (args is ["--bar", .. var pictures])
{
    var tool = await Ffmpeg.FindAsync(default);
    foreach (var picture in pictures)
    {
        var (w, h) = await tool.ProbeAsync(picture, default) is { } info ? (info.Width, info.Height) : default;
        var area = SkillBar.Area(w, h);
        var size = SkillBar.Find(await tool.PictureAsync(picture, 0, $"crop={area.Width}:{area.Height}:{area.X}:{area.Y}", default), w, h);
        Console.WriteLine($"{Path.GetFileName(picture)} {w}x{h}：{(size is null ? "沒有" : $"{size:0.0000} 倍")} {SkillBar.Split(w, h, size ?? 1, 1080, 1920)}");
    }
    return 0;
}

double[] Times(string list) => [.. list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(t => double.Parse(t, invariant))];
static Func<double, bool> During(double[] times) => time => Array.Exists(times, t => time >= t && time < t + 100);

// 假遊戲本體，由測試另外開一個行程跑：--game <結束> <寬> <高> <哪幾個時刻要閃光加嗶聲，逗號分開> <把視窗關掉重開，不用就寫 -> <技能列大小>。時刻都是 1970 年起算的毫秒
if (args is ["--game", var close, var width, var height, var marks, var reopen, var bar, .. var kind])
{
    using var sound = new FakeSound(During(Times(marks)));
    foreach (var end in reopen == "-" ? (string[])[close] : [reopen, close])
    {
        using var window = new FakeWindow(int.Parse(width), int.Parse(height), During(Times(marks)), 0, double.Parse(bar, invariant), kind: kind.FirstOrDefault());
        Console.WriteLine(window.Handle);
        var since = FakeWindow.UnixMilliseconds;
        await Task.Delay(TimeSpan.FromMilliseconds(double.Parse(end, invariant) - since));
        Console.WriteLine($"（假遊戲自己每秒畫 {window.Frames / (FakeWindow.UnixMilliseconds - since) * 1000:0} 張）");
    }
    if (sound.Problem is { } broken) Console.WriteLine("假聲音出錯：" + broken);
    return 0;
}

// 別的程式的聲音，放到被關掉為止：--talk <幾 Hz> <哪幾個時刻，空的就一直響>
if (args is ["--talk", var pitch, var said])
{
    using var sound = new FakeSound(said == "" ? _ => true : During(Times(said)), int.Parse(pitch));
    await Task.Delay(120_000);
    return 0;
}

// 打一場假的給開著的霜線錄：--play <幾秒後開打>。先印出要接在 --clips-with 後面的參數
if (args is ["--play", var late])
{
    using var game = new FakeGame();
    const string shape = "FrostlineFakePlay";
    Console.WriteLine($"--game {game.Address} {shape}");
    await Task.Delay(TimeSpan.FromSeconds(double.Parse(late, invariant)));
    await PlayAsync(game, shape);
    await Task.Delay(3000); // 讓它看得到這一場結束了
    return 0;
}

// 連續打好幾場：--rounds <幾場> <資料夾> [Frostline.exe]。每場都重開一個假遊戲，看是不是每場都錄到、剪對，記憶體會不會越用越多。
// 有寫 Frostline.exe 就用它真的剪片行程來錄，連同和霜線說話的那一段一起測
if (args is ["--rounds", var many, var lab, .. var real])
{
    var (count, output, id) = (int.Parse(many), Path.Combine(lab, $"霜線 連打 {Environment.ProcessId}"), 0);
    using var game = new FakeGame();
    using var stop = new CancellationTokenSource();
    const string shape = "FrostlineFakeRounds";
    var wishes = new Wishes([output], [Wishes.Game]);
    using var host = real is not [var exe] ? null : Process.Start(new ProcessStartInfo(exe, ["--clips", "--game", $"{game.Address}", shape]) { RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true })!;
    if (host is not null)
    {
        host.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 } line) Console.WriteLine("    剪片行程說：" + line); };
        host.BeginOutputReadLine();
        host.StandardInput.WriteLine(JsonSerializer.Serialize(wishes));
        host.StandardInput.Flush();
    }
    var run = host is not null ? Task.CompletedTask : new Runner(() => wishes, Quiet(), game.Address, () => id == 0 ? null : LiveGame.Find(shape)).RunAsync(stop.Token);
    for (var round = 1; round <= count; round++)
    {
        await PlayAsync(game, shape, now => id = now);
        id = 0;
        await Task.Delay(4500); // 真的排隊加選角至少一兩分鐘，這裡故意短很多
        for (var i = 0; i < 2; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); } // 先把用完的都收掉，剩下還在增加的才是真的沒放掉
        using var me = host is null ? Process.GetCurrentProcess() : Process.GetProcessById(host.Id);
        Console.WriteLine($"第 {round} 場打完：一共 {Library.All([output]).Count} 段，這個程式用 {me.PrivateMemorySize64 >> 20} MB、開著 {me.HandleCount} 個東西");
    }
    stop.Cancel();
    try { await run; } catch (OperationCanceledException) { }
    if (host is not null)
    {
        host.StandardInput.Close();
        True(host.WaitForExit(12_000) && host.ExitCode == 0, "霜線走了，剪片行程要自己結束");
    }
    var clips = Library.All([output]);
    Same(count, clips.Count, "段數");
    Same(0, Directory.GetFileSystemEntries(Path.Combine(output, "暫存")).Length, "沒清掉的原始片段");
    await Parallel.ForEachAsync(clips.SelectMany(c => c.Films), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (film, _) =>
    {
        var (flashes, beeps) = (await Flashes(film), await Tones(film, 1000));
        Same((2, 2), (flashes.Length, beeps.Length), $"{Path.GetFileName(film)} 的閃光和嗶聲次數");
        True(Math.Abs(flashes[1] - flashes[0] - 2) < 0.1, $"{Path.GetFileName(film)} 兩次擊殺隔了 {flashes[1] - flashes[0]:0.00} 秒");
        True(flashes.Zip(beeps, (a, b) => Math.Abs(a - b)).Max() < 0.1, $"{Path.GetFileName(film)} 畫面和聲音對不上");
    });
    Directory.Delete(output, true);
    Console.WriteLine($"連打 {count} 場：{clips.Count} 段（{clips.Count * 2} 支影片）都對，兩次擊殺都在、聲音對得上，原始片段都清掉了");
    return 0;
}

var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args.FirstOrDefault(a => !a.StartsWith('-')) ?? Path.GetTempPath())) + Path.DirectorySeparatorChar + $"霜線 剪片測試 {Environment.ProcessId}";
var (passed, failed) = (0, 0);
var gate = new Lock();
// 只跑名稱裡有這個字的：--only 錄影
var only = args.SkipWhile(a => a != "--only").Skip(1).FirstOrDefault();
async Task Try(string name, Func<Task<string?>> body)
{
    if (only is not null && !name.Contains(only)) return;
    var clock = Stopwatch.StartNew();
    string line;
    try
    {
        var note = await body();
        line = $"通過  {name}（{clock.Elapsed.TotalSeconds:0.0} 秒）{(note is null ? "" : "\n      " + note)}";
        lock (gate) passed++;
    }
    catch (Exception e) { line = $"失敗  {name}\n      {e.GetType().Name}：{e.Message}\n{string.Join('\n', (e.StackTrace ?? "").Split('\n').Take(3))}"; lock (gate) failed++; }
    lock (gate) Console.WriteLine(line);
}
static void Same<T>(T expected, T actual, string what) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"{what}：應該是「{expected}」，結果是「{actual}」"); }
static void True(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }
static Match Played(params double[] kills) => new() { Champion = "雷茲", Alias = "Ryze", Kills = [.. kills.Select((t, i) => new Kill(t, false, 0, ((string[])["Garen", "Lux", "Ashe", "Jinx", "Vi"])[i % 5]))] };
static Voice Quiet(List<string?>? problems = null) => new(_ => { }, why => { if (why is not null) problems?.Add(why); }, () => { });
static async Task<string> RunTool(string program, params string[] arguments)
{
    using var process = Process.Start(new ProcessStartInfo(program, arguments) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
    var error = process.StandardError.ReadToEndAsync();
    var output = await process.StandardOutput.ReadToEndAsync();
    await process.WaitForExitAsync();
    return process.ExitCode == 0 ? output : throw new InvalidOperationException(await error);
}
static async Task<byte[]> RunRaw(params string[] arguments)
{
    using var process = Process.Start(new ProcessStartInfo("ffmpeg", ["-v", "error", "-nostdin", .. arguments, "-"]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
    using var all = new MemoryStream();
    await process.StandardOutput.BaseStream.CopyToAsync(all);
    await process.WaitForExitAsync();
    return all.ToArray();
}
// name：換一個程式名字開，假裝是別的程式
// 打一場假的：半秒後開打，第 4.5 和 6.5 秒擊殺，7.5 秒結束，9.5 秒遊戲關掉
static async Task PlayAsync(FakeGame game, string shape, Action<int>? opened = null)
{
    var zero = FakeWindow.UnixMilliseconds + 500;
    string At(double time) => (zero + time * 1000).ToString("0", CultureInfo.InvariantCulture);
    game.Reset();
    game.Time = () => (FakeWindow.UnixMilliseconds - zero) / 1000;
    game.Kill(4.5, FakeGame.Me, "敵人甲", "隊友");
    game.Kill(6.5, FakeGame.Me, "敵人乙", "隊友");
    game.End(7.5);
    using var playing = StartSelf(null, "--game", At(9.5), "3840", "2160", $"{At(4.5)},{At(6.5)}", "-", "1", shape);
    opened?.Invoke(playing.Id);
    await playing.WaitForExitAsync();
}

static Process StartSelf(string? name, params string[] arguments)
{
    var program = Environment.ProcessPath!;
    if (name is not null) File.Copy(program, program = Path.Combine(AppContext.BaseDirectory, name + ".exe"), true);
    var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, CreateNoWindow = true })!;
    Children.Add(process);
    return process;
}

// 這幾項要畫很多張畫面，很吃處理器，先跑完，假遊戲還沒打開，不和真的在錄影的搶
await Try("找血條：對面的一條都不漏，剩多少差不到 2%；小兵、隊友、紅光都不會認錯", async () =>
{
    var random = new Random(11);
    for (var seed = 0; seed < 25; seed++)
    {
        var foes = Enumerable.Range(0, random.Next(6)).Select(i => (X: 60 + i * 350 + random.Next(180), Y: random.Next(20, 1040), Left: random.Next(4, 101) / 100.0)).ToArray();
        var found = HealthBars.Find(Painted.Screen(seed, foes), Painted.Width);
        Same(foes.Length, found.Count, $"第 {seed} 張有幾條");
        foreach (var foe in foes) True(found.Exists(f => Math.Abs(f.X - foe.X) <= 1 && Math.Abs(f.Y - foe.Y) <= 1 && Math.Abs(f.Left - foe.Left) < .02), $"第 {seed} 張 {foe}，看到的是 {string.Join('、', found)}");
    }
    True(HealthBars.Digits(Painted.Screen(1, [], (900, 500)), Painted.Width).Count(d => d.X is >= 900 and < 960 && d.Y is >= 500 and < 524) > 300, "傷害數字");
    return null;
});
await Try("爆發：一瞬間把兩個人以上打到重傷、旁邊有你的傷害數字才算；只打一個人、慢慢掉、隊友打的、走出畫面的都不算", async () =>
{
    // 十分之一秒一張，共三秒；第 10 張開始掉血
    IEnumerable<((int, int, double)[], (int, int)[])> Fight(int over, double less, bool mine = true, bool leave = false, double left = .9, int foes = 3) => Enumerable.Range(0, 30).Select(i =>
    {
        var now = left - less * Math.Clamp((i - 9) / (double)over, 0, 1);
        (int, int, double)[] bars = [(500 + i * 4, 300, now), (900 - i * 3, 420, now), (1300, 500 + i * 2, now), (300, 700, now)];
        (int, int)[] hits = [(500 + i * 4, 350), (900 - i * 3, 480), (1310, 560 + i * 2), (310, 760)];
        return (leave && i > 12 ? [] : bars[..foes], i is > 9 and < 24 && mine ? hits[..foes] : []);
    });
    Burst? See(IEnumerable<((int, int, double)[], (int, int)[])> scenes, params double[] falls) => Bursts.Judge(Painted.Look(3, 100, scenes), falls);
    var burst = See(Fight(5, .5));
    True(burst is { Taken: > 1.4 and < 1.6, From: > 100.9 and < 101.1, To: > 101.2 and < 101.6, Foes: 3 }, $"三個人各掉一半：{burst}");
    True(See(Fight(5, .6, foes: 2)) is { Taken: > 1.1 and < 1.3, Foes: 2 }, "兩個人各六成");
    True(See(Fight(5, .4, foes: 4)) is { Taken: > 1.5 and < 1.7, Foes: 4 }, "四個人各四成");
    Same(null, See(Fight(3, .85, foes: 1), 101.35), "只打死一個人");
    Same(null, See(Fight(5, .5, foes: 2)), "兩個人各一半");
    Same(null, See(Fight(5, .4)), "三個人各四成");
    foreach (var (want, taken) in ((int, double[])[])[(0, []), (0, [1]), (2, [.6, .59]), (0, [.95, .55]), (3, [.5, .5, .5]), (2, [.9, .7, .3]), (0, [.55, .55, .45]), (4, [.4, .4, .4, .4]), (4, [.9, .7, .45, .4]), (5, [.9, .5, .4, .4, .4])])
        Same(want, Bursts.Crowd(taken), $"各掉 {string.Join('、', taken)}");
    Same(null, See(Fight(5, .5, mine: false)), "沒有你的數字，是隊友打的");
    Same(null, See(Fight(5, .2)), "掉得不夠多");
    Same(null, See(Fight(60, .9)), "慢慢掉的");
    Same(null, See(Fight(5, .1, leave: true)), "走出畫面，不是被打掉的");
    True(See(Fight(3, .3, leave: true), 101.35, 101.35, 101.4) is { Taken: > 2.5, Foes: 3 }, "三個人都倒下，剩下的血也算你打掉的");
    return null;
});
await Try("爆發：從真的錄影小檔找得到，時間對得上；又開打了就先停", async () =>
{
    var folder = Directory.CreateDirectory(Path.Combine(root, "找爆發")).FullName;
    var tool = await Ffmpeg.FindAsync(default);
    // 十二秒，第 6 秒的時候三個人一起掉六成
    using (var film = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool.Encoder, ["-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{Painted.Width}x{Painted.Height}", "-r", "10", "-i", "-", "-vf", "scale=out_color_matrix=smpte170m:out_range=tv,format=nv12,setparams=colorspace=unknown", "-r", "60", "-c:v", tool.Codec, "-preset", "p4", "-rc", "vbr", "-cq", "23", "-b:v", "0", "-bf", "0", "-g", "60",
        "-f", "segment", "-segment_time", "2", "-segment_format", "matroska", "-reset_timestamps", "1", "畫面1_%05d.mkv"]) { WorkingDirectory = folder, RedirectStandardInput = true })!)
    {
        for (var i = 0; i < 120; i++) { var left = .95 - .6 * Math.Clamp((i - 60) / 4.0, 0, 1); film.StandardInput.BaseStream.Write(Painted.Screen(5, [(500, 300, left), (900, 420, left), (1300, 500, left)], i is >= 60 and < 74 ? [(520, 350), (920, 480), (1320, 560)] : [])); }
        film.StandardInput.Close();
        await film.WaitForExitAsync();
    }
    var match = new Match { Segments = [.. Enumerable.Range(0, 6).Select(i => new Segment($"畫面1_{i:00000}.mkv", 200 + i * 2, 202 + i * 2))] };
    Same(null, await Bursts.FindAsync(tool, folder, match, () => true, default), "又開打了");
    var found = await Bursts.FindAsync(tool, folder, match, () => false, default);
    True(found is [{ Taken: > 1.6 and < 2, From: > 205.8 and < 206.2, Foes: 3 }], $"找到 {string.Join('、', found ?? [])}");
    return $"打掉 {found![0].Taken} 條血";
});

// 要錄影的測試共用同一個假遊戲，開兩個視窗會互相蓋住。打到第 18 秒會把視窗關掉重開
double[] kills = [11, 14.5, 30];
var begin = FakeWindow.UnixMilliseconds + 2500;
string When(double second) => (begin + second * 1000).ToString("0", invariant);
using var fake = StartSelf(null, "--game", When(36.5), "3840", "2160", string.Join(',', kills.Select(When)), When(18), "0.8");
var handle = nint.Parse(await fake.StandardOutput.ReadLineAsync() ?? "0");
_ = Task.Run(async () => { while (await fake.StandardOutput.ReadLineAsync() is { } line) if (!nint.TryParse(line, out _)) Console.WriteLine(line); });
(nint, int)? FindFake() => LiveGame.Find("FrostlineFakeGame" + fake.Id); // 和找真的遊戲同一套做法，只差在視窗的類別名稱

// 刪掉的影片不要真的丟進使用者的資源回收筒，記下來就好
var binned = new List<string>();
Library.Recycle = file => { lock (binned) binned.Add(Path.GetFileName(file)); File.Delete(file); };

// 彼此不相干的一起跑，省時間
await Task.WhenAll(
    Try("算法：官方連殺規則，同一波團戰合成一段", async () =>
    {
        string Look(params double[] kills) => string.Join(' ', Highlights.Find(Played(kills)).Select(m => $"{m.Streak}連{m.Kills.Count}殺{m.Score}分"));
        Same("", Look(10), "普通的一殺不留");
        Same("2連2殺3分", Look(10, 20), "剛好 10 秒接上");
        Same("", Look(10, 23, 36), "都隔超過 12 秒，不是連殺也不是同一波");
        Same("", Look(10, 21), "同一波但不是連殺，分數不夠");
        Same("2連3殺4分", Look(10, 15, 26), "雙殺後 11 秒再一殺，同一波");
        Same("5連5殺15分", Look(10, 18, 26, 34, 63), "第五殺放寬到 30 秒");
        Same("4連4殺10分", Look(10, 18, 26, 34, 65), "第五殺超過 30 秒就斷，多的一殺不留");
        Same("5連6殺16分", Look(10, 12, 14, 16, 18, 20), "第六殺重新起算");
        // 2026-12-26 真的打的一場：四殺後 28 秒，又殺了剛復活的那一個，遊戲沒有算五殺
        string Who(int? told, params (double Time, string Victim)[] kills) => string.Join(' ', Highlights.Find(new() { Kills = [.. kills.Select((k, i) => new Kill(k.Time, false, 0, k.Victim, told is null ? null : i == 0 || i >= told ? null : i + 1))] }).Select(m => $"{m.Label}{m.Kills.Count}"));
        (double, string)[] four = [(10, "JarvanIV"), (16.6, "Vladimir"), (24.8, "AurelionSol"), (25.6, "Lillia")];
        Same("四殺4", Who(null, [.. four, (53.6, "JarvanIV")]), "第五個是復活過的，不算五殺");
        Same("五殺5", Who(null, [.. four, (53.6, "Garen")]), "第五個是還沒死過的");
        Same("四殺4", Who(4, [.. four, (53.6, "Garen")]), "遊戲說只到四殺，就照遊戲的");
        Same("五殺5", Who(5, [.. four, (53.6, "JarvanIV")]), "遊戲說是五殺，就照遊戲的");
        Same("雙殺3", Who(2, [(10, "Garen"), (15, "Lux"), (24, "Ashe")]), "還在 10 秒內，可是遊戲沒說是三殺；一樣是同一波");
        Same("3連3殺6分 2連2殺3分", Look(10, 12, 16, 60, 65), "兩波分開");
        return null;
    }),
    Try("算法：加分和扣分的理由，和畫面上寫的字", async () =>
    {
        Moment One(Match match) => Highlights.Find(match).Single();
        var hero = new Match { Kills = [new(30, true, 6)], Health = [new(28, 0.4), new(29.5, 0.08), new(33, 0.2)] };
        Same("單殺 擊殺、單挑、只剩 8% 血、終結對方連殺 7", $"{One(hero).Label} {One(hero).Why} {One(hero).Score}", "殘血單挑");
        var fight = new Match { Kills = [new(30, true, 0), new(32, true, 3)], Aces = [32.1], Deaths = [35] };
        Same("雙殺 雙殺、一打二、終結對方連殺、團滅、一瞬間、同歸於盡 7", $"{One(fight).Label} {One(fight).Why} {One(fight).Score}", "一打二團滅後死掉");
        Same(0, Highlights.Find(new() { Kills = [new(30, false, 0)], Health = [new(30, 0.05)], Deaths = [31] }).Count, "殘血但馬上死，不算");
        Same(0, Highlights.Find(new() { Kills = [new(30, true, 0)], Health = [new(28, 0.05)], Deaths = [29], Greys = [new(29, 44)] }).Count, "死了之後才拿到的，不算殘血反殺");
        Same("三殺 四殺 五殺", string.Join(' ', ((double[][])[[1, 2, 3], [1, 2, 3, 4], [1, 2, 3, 4, 5]]).Select(k => One(Played(k)).Label)), "叫法");
        return null;
    }),
    Try("算法：前後留幾秒，灰畫面不剪進來", async () =>
    {
        string Look(Match m) => string.Join(' ', Highlights.Find(m).Select(x => Highlights.Around(x, m)).Select(c => $"{c.From:0.#}-{c.To:0.#}"));
        Same("22-47", Look(Played(30, 38, 40)), "前 8 秒，連殺後 7 秒");
        Same("22-33", string.Join(' ', Highlights.Find(new() { Kills = [new(30, true, 6)], Health = [new(29, .08)] }).Select(x => Highlights.Around(x, new())).Select(c => $"{c.From:0.#}-{c.To:0.#}")), "單殺後 3 秒");
        // 2026-12-28 真的打的五殺：四殺的大字從 23 秒播到 26.5 秒，才輪到五殺，以前 26.3 秒就收了
        var penta = Played(8, 14.188, 19.411, 21.5, 23.306);
        Same("0-30.3", Look(penta), "五殺的大字要看得到");
        penta.Deaths.Add(24);
        Same("0-30.3", Look(penta), "五殺完馬上死，也要留到大字出來");
        Same("22-45 92-109", Look(Played(30, 38, 100, 102)), "兩波各自一段");
        var died = Played(30, 34); died.Deaths.Add(35);
        Same("22-36", Look(died), "死了就收");
        var back = Played(30, 34); back.Greys.Add(new(12, 26.4));
        Same("26.4-41", Look(back), "剛復活就接戰");
        var after = Played(30, 34); after.Greys.AddRange([new(5, 15), new(29, 45)]);
        Same("22-41", Look(after), "死後才拿到的擊殺照樣留完整");
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var match = Played([.. Enumerable.Range(0, random.Next(2, 60)).Select(_ => 20 + random.NextDouble() * 1200)]);
            match.Deaths.AddRange(Enumerable.Range(0, 12).Select(_ => 20 + random.NextDouble() * 1200));
            foreach (var moment in Highlights.Find(match))
                True(Highlights.Around(moment, match) is var cut && cut.From <= moment.Start && cut.To >= moment.End && cut.Length is > 2 and < 86, "時段不對");
        }
        return "另外隨機試了 300 場";
    }),
    Try("算法：錄影中間斷過，留有最後一殺的那一截", () =>
    {
        // 第 18 到 19 秒沒有在錄
        var match = new Match { Segments = [new("a", 0, 10), new("b", 10, 18), new("c", 19, 30), new("d", 30, 40)] };
        var cutter = new Cutter(null!, "", match, new([""], []));
        string Look(double from, double to, double last) => cutter.Recorded(new(from, to), last) is { } c ? $"{c.From:0.#}-{c.To:0.0}" : "沒有";
        Same("3-18.0", Look(3, 21.5, 14.5), "打完才斷，擊殺要留著");
        Same("19-27.0", Look(12, 27, 20), "斷了之後才打完");
        Same("22-35.0", Look(22, 35, 28), "沒有斷");
        return Task.FromResult<string?>(null);
    }),
    Try("算法：一瞬間打掉很多血，離哪一波擊殺近就算那一波的，都不近就自己一段", async () =>
    {
        string Look(Match m) => string.Join(' ', Highlights.Find(m).Select(x => (x.Label, x.Why, Highlights.Around(x, m)) is var (label, why, cut) ? $"{label}（{why}）{cut.From:0.#}-{cut.To:0.#}" : ""));
        Match With(double[] kills, params Burst[] bursts) { var match = Played(kills); match.Bursts = [.. bursts]; return match; }
        Same("爆發（一瞬間打掉 2 個人 1.4 條血）22-34", Look(With([], new Burst(30, 31, 1.4, 2))), "一殺都沒有");
        Same("爆發（擊殺、一瞬間打掉 2 個人 1.2 條血）20-33", Look(With([30], new Burst(28, 29, 1.2, 2))), "普通的一殺本來不留");
        Same("雙殺（雙殺、一瞬間打掉 4 個人 2.3 條血）14-41", Look(With([30, 34], new Burst(22, 23, 2.3, 4))), "在那一波前面，開頭往前拉");
        Same("雙殺（雙殺、一瞬間打掉 3 個人 1.5 條血）22-44", Look(With([30, 34], new Burst(40, 41, 1.5, 3))), "在那一波後面，結尾往後拉");
        Same("爆發（一瞬間打掉 2 個人 1.3 條血）2-14 雙殺（雙殺）52-71", Look(With([60, 64], new Burst(10, 11, 1.3, 2))), "離得遠，各自一段");
        Same("雙殺（雙殺、一瞬間打掉 3 個人 1.8 條血）22-41", Look(With([30, 34], new Burst(30, 31, 1.2, 2), new Burst(33, 34, 1.8, 3))), "同一波有兩次，說比較多的那一次");
        var died = With([], new Burst(30, 31, 1.4, 2)); died.Deaths.Add(31.5);
        Same("爆發（一瞬間打掉 2 個人 1.4 條血、同歸於盡）22-32.5", Look(died), "打完就死也留，死了就收");
        Same("爆發", Highlights.Find(With([], new Burst(30, 31, 1.4, 2))).Single().Label, "畫面上寫的字");
        return null;
    }),
    Try("算法：幾連殺以上才剪，照設定的來；一瞬間打了一群人的不管設多少都剪，寫的是爆發", async () =>
    {
        // 殘血單挑、雙殺、三殺、四殺、五殺，隔很遠；最後一次雙殺同時一瞬間打了兩個人
        double[] at = [30, 100, 104, 200, 204, 208, 300, 304, 308, 312, 400, 404, 408, 412, 416, 500, 504];
        var match = new Match { Kills = [.. at.Select(t => new Kill(t, t == 30, 0))], Health = [new(28, 0.4), new(29.5, 0.08), new(33, 0.2)], Bursts = [new(499, 500, 1.3, 2)] };
        string Look(int least) => string.Join(' ', Highlights.Find(match, least).Select(m => m.Label));
        Same("單殺 雙殺 三殺 四殺 五殺 雙殺", Look(1), "都要");
        Same("雙殺 三殺 四殺 五殺 雙殺", Look(2), "雙殺以上");
        Same("三殺 四殺 五殺 爆發", Look(3), "三殺以上：最後那段是因為爆發才留的");
        Same("四殺 五殺 爆發", Look(4), "四殺以上");
        Same("五殺 爆發", Look(5), "只要五殺");
        Same(2, Highlights.Find(match, 5)[^1].Kills.Count, "爆發那一段，擊殺照樣標在時間軸上");
        return null;
    }),
    Try("找技能列：各種大小都找得到，沒有就說沒有", async () =>
    {
        static byte[] Picture(int width, int height, double size, Random random)
        {
            var area = SkillBar.Area(width, height);
            var rgb = new byte[area.Width * area.Height * 3];
            random.NextBytes(rgb);
            for (var i = 0; i < rgb.Length; i += 3) (rgb[i], rgb[i + 1], rgb[i + 2]) = ((byte)(rgb[i] / 3), (byte)(60 + rgb[i + 1] / 3), (byte)(110 + rgb[i + 2] / 3)); // 雪地的藍
            void Fill(int left, int top, int right, int bottom)
            {
                int X(int x) => (int)Math.Round(width / 2.0 + (x - 1920) * size * height / 2160) - area.X;
                int Y(int y) => (int)Math.Round(height - (2160 - y) * size * height / 2160) - area.Y;
                for (var y = Math.Max(0, Y(top)); y < Math.Min(area.Height, Y(bottom)); y++) for (var x = X(left); x < Math.Max(X(right), X(left) + 1); x++) (rgb[(y * area.Width + x) * 3], rgb[(y * area.Width + x) * 3 + 1], rgb[(y * area.Width + x) * 3 + 2]) = (150, 128, 72);
            }
            if (size > 0) { Fill(1290, 1854, 1700, 1860); Fill(2300, 1854, 2640, 1860); Fill(2235, 1860, 2241, 2160); Fill(2659, 1860, 2665, 2160); } // 中間一段被升級的箭頭蓋住
            return rgb;
        }
        var random = new Random(7);
        foreach (var (width, height) in ((int, int)[])[(1920, 1080), (2560, 1440), (3440, 1440), (3840, 2160), (1920, 1200)])
        {
            foreach (var size in (double[])[.6, .75, .9, 1]) True(SkillBar.Find(Picture(width, height, size, random), width, height) is { } found && Math.Abs(found - size) < .008, $"{width}x{height}、{size} 倍沒找準");
            Same(null, SkillBar.Find(Picture(width, height, 0, random), width, height), $"{width}x{height} 沒有技能列");
        }
        // 直式的上下兩塊接起來剛好是整張，而且都在畫面裡
        var (up, down, low) = SkillBar.Split(3840, 2160, 1, 1080, 1920);
        True(up.Y == 0 && up.Height == down.Y && down.Y + down.Height == 2160 && low is > 190 and < 215, $"{up} {down} {low}");
        True(Math.Abs(up.Width / (double)up.Height - 1080.0 / (1920 - low)) < .002 && Math.Abs(down.Width / (double)down.Height - 1080.0 / low) < .03, "變形了");
        return null;
    }),
    Try("讀對局資料：認得自己、對得準時間、知道殺了誰、只讀不寫", async () =>
    {
        using var game = new FakeGame();
        using var live = new LiveGame(game.Address);
        var begun = Clock.Now;
        var paused = 0.0;
        game.Time = () => Clock.Now - begun - paused + 100;
        game.Kill(50, "敵人甲", "隊友"); game.Kill(51, "敵人甲", "隊友"); game.Kill(52, "敵人甲", FakeGame.Me); // 開程式以前就發生的
        game.Kill(101, FakeGame.Me, "敵人甲", "隊友");
        game.Kill(101.5, FakeGame.Me, "敵人乙");
        game.Multikill(101.5, FakeGame.Me, 2);
        game.Multikill(101.5, "敵人甲", 5);   // 別人的不算
        game.Ace(101.6, "ORDER");
        game.Ace(101.7, "CHAOS");
        game.Watching = true;
        True(await live.JoinAsync(default) is null, "觀戰時不該開始錄");
        Same((handle, fake.Id), FindFake() ?? default, "找到的視窗");
        game.Watching = false;
        game.Mode = "TFT";
        True(await live.JoinAsync(default) is null, "聯盟戰棋不該錄");
        game.Mode = "KIWI";
        var match = await live.JoinAsync(default) ?? throw new InvalidOperationException("沒有加入對局");
        Same(("雷茲", "Ryze"), (match.Champion, match.Alias), "英雄");
        async Task Follow(double seconds) { for (var until = Clock.Now + seconds; Clock.Now < until; await Task.Delay(100)) await live.UpdateAsync(match, default); }
        await Follow(2.5);
        Same(2, match.Kills.Count, "擊殺數");
        True(Math.Abs(match.Kills[0].Time - (begun + 1)) < 0.05, $"第一殺的時間差了 {match.Kills[0].Time - begun - 1:0.000} 秒");
        Same((false, 3, "Kayle"), (match.Kills[0].Alone, match.Kills[0].EndedStreak, match.Kills[0].Victim), "第一殺有人幫忙、終結三連殺");
        Same((true, 0, "Garen"), (match.Kills[1].Alone, match.Kills[1].EndedStreak, match.Kills[1].Victim), "第二殺");
        Same((null, 2), (match.Kills[0].Told, match.Kills[1].Told), "遊戲說的連殺");
        Same((1, 1), (match.Deaths.Count, match.Aces.Count), "死亡和團滅");
        // 暫停 1 秒，之後的時間還是要準
        var stopped = game.Time();
        game.Time = () => stopped;
        await Follow(1);
        var resumed = Clock.Now;
        game.Time = () => stopped + Clock.Now - resumed;
        game.Kill(stopped + 0.4, FakeGame.Me, "敵人甲");
        await Follow(2.5);
        True(Math.Abs(match.Kills[2].Time - (resumed + 0.4)) < 0.05, $"暫停後的時間差了 {match.Kills[2].Time - resumed - 0.4:0.000} 秒");
        True(game.Requests.All(r => r.StartsWith("GET /liveclientdata/")), "送了不該送的要求");
        True(Clock.Now - live.Answered < 2.2, "明明有在回應");
        game.Closed = true;
        await Follow(2.5);
        True(Clock.Now - live.Answered > 2.3, "遊戲關了要知道");
        return null;
    }),
    Try("讀對局資料：平常很少問；死了之後血量卡住，也知道什麼時候復活", async () =>
    {
        // 遊戲要一邊畫畫面一邊回答，問得勤會害它少畫幾張
        using var game = new FakeGame();
        using var live = new LiveGame(game.Address);
        var begun = Clock.Now;
        game.Time = () => Clock.Now - begun;
        const double Fell = 15, Rose = 20;
        game.Health = t => t < 8 || t >= Rose ? 0.9 : 0.08; // 死了之後停在 8%，不會歸零
        game.Down = t => t is >= Fell and < Rose ? Rose - t : 0;
        game.Kill(9, FakeGame.Me, "敵人甲");
        game.Kill(Fell, "敵人乙", FakeGame.Me);
        var match = await live.JoinAsync(default) ?? throw new InvalidOperationException("沒有加入對局");
        async Task<int> Until(double second) // 照錄影的節奏，一秒叫一次
        {
            lock (game.Requests) game.Requests.Clear();
            while (game.Time() < second) { await live.UpdateAsync(match, default); await Task.Delay(1000); }
            lock (game.Requests) return game.Requests.Count;
        }
        var calm = await Until(8);
        True(calm is >= 4 and <= 8, $"沒事的 8 秒問了 {calm} 次");
        var dying = await Until(Rose + 2);
        Same((1, 1), (match.Kills.Count, match.Deaths.Count), "擊殺和死亡");
        Same("單殺 擊殺、單挑、只剩 8% 血 5", string.Join(' ', Highlights.Find(match).Select(m => $"{m.Label} {m.Why} {m.Score}")), "看得出是殘血");
        True(match.Greys is [var grey] && Math.Abs(grey.From - begun - Fell) < .05 && Math.Abs(grey.To - begun - Rose) < .1, $"灰畫面 {string.Join('、', match.Greys.Select(g => $"{g.From - begun:0.00}～{g.To - begun:0.00}"))}");
        True(!match.Health.Any(h => h.Time - begun is > Fell and < Rose) && match.Health[^1].Left == 0.9, "死了之後的血量不能算");
        True(dying <= 24, $"擊殺、死掉、復活這 14 秒問了 {dying} 次");
        return null;
    }),
    Try("只連這台電腦", async () =>
    {
        try { new LiveGame(new("https://example.com")); } catch (ArgumentException) { return null; }
        throw new InvalidOperationException("不該連外面");
    }),
    Try("找爆發時同時看兩個地方：結果照原本的順序；又開打了就不再看新的；一個做壞了，其他的也停", async () =>
    {
        var (now, most, count) = (0, 0, new Lock());
        async Task<int> Look(int n, CancellationToken ct)
        {
            lock (count) most = Math.Max(most, ++now);
            try { await Task.Delay(n == 0 ? 300 : 40, ct); return n * 10; } finally { lock (count) now--; }
        }
        Same("0 10 20 30 40", string.Join(' ', await Bursts.SeveralAsync(5, () => false, Look, default) ?? []), "先看完的不會排到前面");
        Same(2, most, "同時看幾個");
        var (asked, seen) = (0, 0);
        Same(null, await Bursts.SeveralAsync(9, () => Interlocked.Increment(ref asked) > 3, (n, ct) => { Interlocked.Increment(ref seen); return Look(n, ct); }, default), "看到一半又開打了");
        Same(3, seen, "開打之後就不再看新的");
        var first = 0;
        Same(null, await Bursts.SeveralAsync(2, () => { if (Interlocked.Increment(ref first) > 1) return true; Thread.Sleep(80); return false; }, Look, default), "一個才剛問完說還沒，另一個說開打了，要算開打了");
        Same(0, (await Bursts.SeveralAsync(0, () => false, Look, default))?.Length, "沒有要看的");
        var clock = Stopwatch.StartNew();
        try { await Bursts.SeveralAsync(4, () => false, async (n, ct) => { await Task.Delay(n == 1 ? 30 : 20_000, ct); return n == 1 ? throw new StopException("做壞了") : n; }, default); return "做壞了要講"; }
        catch (StopException) { True(clock.Elapsed.TotalSeconds < 5, "其他的也要停"); }
        return null;
    }),
    Try("別的程式正在看檔案：等一下再存，不會當掉", async () =>
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "占用")).FullName;
        Played(10).Save(folder);
        var busy = new FileStream(Path.Combine(folder, "紀錄.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = Task.Delay(400).ContinueWith(_ => busy.Dispose());
        await Task.Run(() => Played(10, 12).Save(folder));
        Same(2, Match.Load(folder).Kills.Count, "存進去的擊殺數");
        return null;
    }),
    Try("沒有精彩片段：不剪，也不留垃圾", async () =>
    {
        var (output, folder) = (Path.Combine(root, "空的"), Path.Combine(root, "空的", "暫存", "一場"));
        Directory.CreateDirectory(folder);
        Played(10).Save(folder);
        var turns = "";
        using var enough = new CancellationTokenSource(4000);
        try { await new Runner(() => new([output], []), Quiet() with { Working = on => turns += on ? "*" : "." }, LiveGame.Official, () => null).RunAsync(enough.Token); } catch (OperationCanceledException) { }
        True(!Directory.Exists(folder) && Directory.GetFiles(output).Length == 0, "應該清乾淨");
        Same("*.", turns, "開始剪、剪完各說一次");
        return null;
    }),
    Try("片庫：列出、收藏、刪除、滿了刪舊的，自己在檔案總管刪掉也不會亂", async () =>
    {
        var (here, there) = (Path.Combine(root, "片庫"), Path.Combine(root, "以前的片庫"));
        string[] folders = [here, there, Path.Combine(root, "沒有這個資料夾")];
        Clip Put(string folder, int minute, string label = "雙殺", bool star = false)
        {
            Directory.CreateDirectory(Path.Combine(folder, "資料"));
            var clip = new Clip { Champion = "Ryze", ChampionName = "雷茲?", Label = label, Streak = 2, At = new(2026, 12, 24, 20, minute, 5), Length = 14.5, Star = star, Match = "這一場", Folder = folder };
            clip = clip with { Name = Library.NameFor(folder, clip) };
            foreach (var file in clip.Films) File.WriteAllBytes(file, new byte[500_000]);
            foreach (var file in (string[])[clip.Poster, clip.Strip]) File.WriteAllBytes(file, new byte[10]);
            Library.Save(clip);
            return clip;
        }
        var (old, starred, middle, last) = (Put(there, 1), Put(here, 2, star: true), Put(here, 3), Put(here, 4, "四殺"));
        Same("2026-12-24_2004_雷茲_四殺", last.Name, "檔名（不能用的字要拿掉）");
        Same(last.Name, Library.NameFor(here, last), "同一段重剪沿用原本的名字");
        Same(last.Name + "_2", Library.NameFor(here, last with { Match = "另一場" }), "同一分鐘的另一段");
        Same(last.Name + "_3", Library.NameFor(here, last with { Match = "另一場" }, new HashSet<string> { last.Name + "_2" }), "還在剪、檔案還沒出現的那段已經用掉的名字");
        Same("4 3 2 1", string.Join(' ', Library.All(folders).Select(c => c.At.Minute)), "新的在前面，兩個資料夾的都在");
        Same((last.Name, here, "雷茲?", 14.5), Library.Find(folders, last.Name) is { } f ? (f.Name, f.Folder, f.ChampionName, f.Length) : default, "照名字找");
        Same(null, Library.Find(folders, "..\\資料\\" + last.Name), "名字裡不能有路徑");
        Same(0, Library.Tidy(folders, 0), "不限");
        Same(2, Library.Tidy(folders, 2_100_000), "超過就刪最舊的，收藏的跳過");
        Same("4 2", string.Join(' ', Library.All(folders).Select(c => c.At.Minute)), "剩下的");
        Same(1, Library.Tidy(folders, 1), "收藏的不管怎樣都不刪");
        Same(starred.Name, Library.All(folders).Single().Name, "剩下收藏的那一段");
        File.Delete(starred.Wide);
        Same(1, Library.All(folders).Count, "還有直式就還在");
        File.Delete(starred.Tall);
        Same(0, Library.All(folders).Count, "兩支都自己刪掉了");
        Library.Tidy(folders, 0);
        Same(0, Directory.GetFiles(here, "*", SearchOption.AllDirectories).Length, "留下的資料也收走");
        var again = Put(here, 5);
        Library.Delete(again, recycle: true);
        True(binned.Contains(Path.GetFileName(again.Wide)) && binned.Contains(Path.GetFileName(again.Tall)) && Directory.GetFiles(here, "*", SearchOption.AllDirectories).Length == 0, "使用者刪的要先進資源回收筒");
        True(!binned.Exists(b => b.StartsWith(middle.Name)), "自動清的不進回收筒，不然空間空不出來");
        return null;
    }),
    Try("片庫：剛刪掉的先收到旁邊，還原後一模一樣；過了才進資源回收筒，同名的新影片不會被蓋掉", async () =>
    {
        var here = Directory.CreateDirectory(Path.Combine(root, "還原")).FullName;
        string[] folders = [here];
        var aside = Path.Combine(here, "剛刪掉");
        Clip Put(string match, byte mark)
        {
            Directory.CreateDirectory(Path.Combine(here, "資料"));
            var clip = new Clip { Champion = "Ryze", ChampionName = "雷茲", Label = "雙殺", Streak = 2, At = new(2026, 12, 25, 20, 4, 5), Length = 14.5, Star = mark == 1, Match = match, Folder = here };
            clip = clip with { Name = Library.NameFor(here, clip) };
            foreach (var file in (string[])[clip.Wide, clip.Tall, clip.Poster, clip.Strip]) File.WriteAllBytes(file, [mark, 2, 3]);
            Library.Save(clip);
            return clip;
        }
        string All() => string.Join(' ', Library.All(folders).Select(c => $"{c.Name[^2..]}{File.ReadAllBytes(c.Wide)[0]}{File.ReadAllBytes(c.Tall)[0]}{File.ReadAllBytes(c.Poster)[0]}{File.ReadAllBytes(c.Strip)[0]}{(c.Star ? "★" : "")}").Order());
        var one = Put("第一場", 1);
        Library.SetAside(one);
        Same("", All(), "清單上沒有了");
        Same("", string.Join(' ', Directory.GetFiles(here).Select(Path.GetFileName)), "資料夾裡看不到了");
        True(File.GetAttributes(aside).HasFlag(FileAttributes.Hidden), "收在旁邊的看不到");
        Library.Tidy(folders, 1);
        True(Library.PutBack(folders, one.Name), "清舊的影片時不會動到它");
        Same("雙殺1111★", All(), "還原後一模一樣");

        Library.SetAside(one);
        var two = Put("第二場", 2);
        Same(one.Name, two.Name, "同一分鐘又剪好一段，名字一樣");
        True(Library.PutBack(folders, one.Name), "還原");
        Same("_21111★ 雙殺2222", All(), "兩段都在");

        Library.SetAside(Library.Find(folders, two.Name)!);
        using (File.Open(Library.Find(folders, one.Name + "_2")!.Tall, FileMode.Open, FileAccess.Read, FileShare.Read)) // 別的程式正在看它的直式
        {
            var stuck = false;
            try { Library.SetAside(Library.Find(folders, one.Name + "_2")!); } catch (IOException) { stuck = true; }
            True(stuck, "搬不動要說");
        }
        Same("_21111★", All(), "搬不動的話什麼都不變，已經搬走的橫式要放回來");

        var three = Put("第三場", 3);
        Library.Empty(folders);
        lock (binned) Same(2, binned.Count(b => b.StartsWith(two.Name) && !b.Contains("_2_")), "過了就進資源回收筒，橫式直式都是");
        True(!Directory.Exists(aside) && !Library.PutBack(folders, two.Name), "旁邊清空了，不能再還原");
        Same("_21111★ 雙殺3333", All(), "同名的新影片還在");
        Library.Empty(folders);
        return null;
    }),
    Try("存的地方打不開：講清楚，不會當掉，下一場照常", async () =>
    {
        using var game = new FakeGame();
        var opened = Clock.Now;
        game.Time = () => Clock.Now - opened + 100;
        var gone = false;
        var problems = new List<string?>();
        using var enough = new CancellationTokenSource(9000);
        var run = new Runner(() => new([@"\\?\沒有這種地方\影片"], []), Quiet(problems), game.Address, () => gone ? null : FindFake()).RunAsync(enough.Token);
        while (problems.Count == 0 && !enough.IsCancellationRequested) await Task.Delay(50);
        gone = true;
        await Task.Delay(2500);
        var before = game.Requests.Count;
        gone = false; // 又開一場
        try { await run; } catch (OperationCanceledException) { }
        True(problems.Count >= 1 && problems[0]!.StartsWith("沒辦法存到"), $"說的話：{string.Join('、', problems)}");
        True(game.Requests.Count > before, "下一場沒有再試");
        return problems[0];
    }),
    Try("麥克風：錄得到（用虛擬的那支，不碰真的）", async () =>
    {
        var (speakers, microphones) = (FakeSound.Devices(0), FakeSound.Devices(1));
        foreach (var (into, outOf) in ((string, string)[])[("Steam Streaming Microphone", "Steam Streaming Microphone"), ("CABLE Input", "CABLE Output")])
        {
            if (!speakers.Exists(d => d.Name.Contains(into)) || microphones.Find(d => d.Name.Contains(outOf)).Device is not { } device) continue;
            var file = Path.Combine(Directory.CreateDirectory(root).FullName, "麥克風.f32");
            var from = FakeWindow.UnixMilliseconds + 1500;
            using (new FakeSound(During([from]), 700, into))
            using (var capture = new Capture(() => Capture.Microphone(device), file))
            {
                await Task.Delay(2500);
                Same(null, capture.Problem, "錄不到的原因");
                True(capture.Start is not null, "沒有開始錄");
            }
            Same(1, (await Tones(file, 700, "-f", "f32le", "-ar", "48000", "-ac", "2")).Length, "聽到幾聲");
            return outOf;
        }
        return "這台沒有虛擬麥克風，略過";
    }),
    Try("遊戲音量開得很小：成品調到一般影片的音量", async () =>
    {
        var (output, folder) = (Path.Combine(root, "小聲"), Directory.CreateDirectory(Path.Combine(root, "小聲", "原始")).FullName);
        await Task.WhenAll(
            RunTool("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=60:d=12", "-c:v", "hevc_nvenc", "-g", "60", "-f", "segment", "-segment_time", "2", "-reset_timestamps", "1", Path.Combine(folder, "畫面1_%05d.mkv")),
            RunTool("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "anoisesrc=color=pink:amplitude=0.01:r=48000:d=12", "-ac", "2", "-f", "f32le", Path.Combine(folder, "聲音1.f32")));
        var match = Played(6, 8);
        match.Champion = "卡'薩";
        match.Sounds.Add(new("聲音1.f32", 0));
        match.Segments.AddRange(Enumerable.Range(0, 6).Select(i => new Segment($"畫面1_{i:00000}.mkv", i * 2, i * 2 + 2)));
        match.Save(folder);
        var tool = await Ffmpeg.FindAsync(default);
        True(await new Runner(() => new([output], [], Height: 2160), Quiet(), LiveGame.Official, () => null).CutAsync(tool, folder, output, default), "應該剪完");
        var clip = Library.All([output]).Single();
        Same("1280x720 1080x1920", string.Join(' ', await Task.WhenAll(clip.Films.Select(Shape))), "遊戲只有 720p，選 4K 也不放大");
        var notes = new List<string>();
        foreach (var file in clip.Films)
        {
            var report = await tool.WorkAsync(output, ["-i", file, "-vn", "-af", "ebur128=peak=true:framelog=quiet", "-f", "null", "-"], default);
            double Read(string pattern) => double.Parse(Regex.Matches(report, pattern)[^1].Groups[1].Value, invariant);
            var (loudness, peak) = (Read(@"I:\s+(-?[\d.]+) LUFS"), Read(@"Peak:\s+(-?[\d.]+) dBFS"));
            True(Math.Abs(loudness + 14) < 1.5 && peak < -0.5, $"音量 {loudness} LUFS、最大 {peak} dBFS");
            notes.Add($"{loudness} LUFS（目標 -14）");
        }
        return string.Join("、", notes);
    }),
    Try("錄影：用不到的馬上刪，被強制關掉就不再錄", async () =>
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "錄影")).FullName;
        using (var recorder = new Recorder(await Ffmpeg.FindAsync(default), handle, folder, 7))
        {
            var match = new Match();
            await Task.Delay(6500);
            True(recorder.Yields, "顯示卡沒有讓遊戲先用");
            recorder.Collect(match, s => string.CompareOrdinal(s.File, "畫面7_00002") > 0); // 照檔名挑，不照秒數：電腦忙的時候會晚一兩秒才開始錄
            Same("", await recorder.StopAsync(), "ffmpeg 的錯誤訊息");
            recorder.Collect(match, _ => true);
            var files = Directory.GetFiles(folder, "*.mkv").Select(Path.GetFileName).Order().ToArray();
            Same(string.Join(' ', match.Segments.Select(s => s.File)), string.Join(' ', files), "留下來的檔案");
            True(files.Length >= 2 && !files.Contains("畫面7_00000.mkv") && !files.Contains("畫面7_00001.mkv") && files.Contains("畫面7_00002.mkv"), $"應該只刪掉前兩個，剩下：{string.Join(' ', files)}");
            True(match.Segments.Zip(match.Segments.Skip(1)).All(p => Math.Abs(p.First.End - p.Second.Start) < 0.02), "小檔之間不連續");
        }
        using var child = StartSelf(null, "--record", $"{handle}", folder);
        await child.StandardOutput.ReadLineAsync();
        await Task.Delay(3000);
        child.Kill();
        await Task.Delay(500);
        long Size() => Directory.GetFiles(folder).Sum(f => new FileInfo(f).Length);
        var before = Size();
        True(Directory.GetFiles(folder, "畫面1_*.mkv").Length > 0, "強制關掉以前沒有在錄");
        await Task.Delay(2500);
        Same(before, Size(), "強制關掉後，檔案大小");
        return null;
    }),
    Try("打完停在結算畫面：不會當成又開了一場", async () =>
    {
        using var game = new FakeGame();
        var opened = Clock.Now;
        game.Time = () => Clock.Now - opened + 100;
        game.Kill(50, FakeGame.Me, "敵人甲"); game.Kill(52, FakeGame.Me, "敵人乙"); // 程式還沒開的時候，沒有畫面
        game.End(101);
        var output = Path.Combine(root, "結算");
        int Joined() => game.Requests.Count(r => r.Contains("playerlist"));
        using var enough = new CancellationTokenSource(40_000);
        var (gone, before, done) = (false, 0, 0);
        var run = new Runner(() => new([output], []), Quiet() with { Working = on => done += on ? 0 : 1 }, game.Address, () => gone ? null : FindFake()).RunAsync(enough.Token);
        async Task Finished(int games) { while (done < games && !enough.IsCancellationRequested) await Task.Delay(50); } // 等它真的錄完收好，不猜要幾秒：電腦忙的時候會久一點
        await Finished(1);
        await Task.Delay(4500); // 每兩秒看一次有沒有新的一場，讓它看兩次
        before = Joined();
        gone = true;           // 關掉遊戲
        await Task.Delay(2500);
        gone = false;          // 再開一場，而且 Windows 剛好給了同一個編號
        await Finished(2);
        enough.Cancel();
        try { await run; } catch (OperationCanceledException) { }
        Same((1, 2), (before, Joined()), "停在結算畫面時、再開一場後，加入對局的次數");
        True(Directory.GetFileSystemEntries(output, "*", SearchOption.AllDirectories) is [var only] && only.EndsWith("暫存"), "沒有東西可剪，應該清乾淨");
        return null;
    }),
    Try("整場：假遊戲打 34 秒，中途換視窗、朋友講話，從錄影做到成品", async () =>
    {
        using var game = new FakeGame();
        game.Time = () => (FakeWindow.UnixMilliseconds - begin) / 1000;
        game.Health = t => t > 28 ? 0.08 : 0.9;
        game.Kill(kills[0], FakeGame.Me, "敵人甲", "隊友");
        game.Kill(kills[1], FakeGame.Me, "敵人乙", "隊友"); // 雙殺
        game.Kill(kills[2], FakeGame.Me, "敵人甲");         // 殘血單挑
        game.End(33.5);
        var output = Path.Combine(root, "整場");
        var (problems, changed) = (new List<string?>(), 0);
        var began = DateTime.Now;
        // 沒有勾的程式一直在響；勾了的開打一陣子之後才打開，每次擊殺後 1.5 秒講一句
        using var noisy = StartSelf("沒勾的程式", "--talk", "5000", "");
        var opening = Task.Delay(5000).ContinueWith(_ => StartSelf(Friend, "--talk", "3000", string.Join(',', kills.Select(k => When(k + 1.5)))));
        await new Runner(() => new([output], [Wishes.Game, Friend]), new(_ => { }, why => { if (why is not null) problems.Add(why); }, () => changed++), game.Address, FindFake) { Keep = true }.RunAsync(default, games: 1);
        foreach (var program in (Process[])[noisy, await opening]) { program.Kill(); program.Dispose(); }
        Same("", string.Join('、', problems), "問題");
        True(game.Requests.All(r => r.StartsWith("GET /liveclientdata/")), "送了不該送的要求");
        var all = Library.All([output]);
        Same("單殺 雙殺", string.Join(' ', all.Select(c => c.Label)), "剪成兩段，新的在前面");
        Same(2, changed, "通知了幾次");
        var (last, first) = (all[0], all[1]);
        Same(("Ryze", "雷茲", 2, "Kayle Garen", false), (first.Champion, first.ChampionName, first.Streak, string.Join(' ', first.Kills.Select(k => k.Champion)), first.Star), "資料");
        True(first.Length is > 18.4 and < 18.6 or > 14.8 and < 15.1 /* 第 18 秒換視窗：空不到 0.1 秒就接得起來，不然錄到那裡為止 */ && Math.Abs(first.Kills[0].At - 8) < .1 && Math.Abs(first.Kills[1].At - 11.5) < .1, $"長度 {first.Length}、擊殺在 {string.Join('、', first.Kills.Select(k => k.At))}");
        True(Math.Abs((first.At - DateTime.UnixEpoch.ToLocalTime().AddMilliseconds(begin + 11000)).TotalSeconds) < 2, $"時間寫 {first.At}");
        Same("1152x648", await Shape(first.Poster), "封面");
        True(Regex.IsMatch(await Shape(first.Strip), @"^\d{3,4}x136$"), "時間軸的小圖");
        var folder = Directory.GetDirectories(Path.Combine(output, "暫存")).Single();
        True(Directory.GetFiles(folder, "畫面*.mkv").Any(f => !Path.GetFileName(f).StartsWith("畫面1_")), "換視窗後沒有接著錄");
        Same(2, Directory.GetFiles(folder, "聲音*.f32").Length, "聲音檔");

        // 假裝上次當掉沒剪完：複製一份原始片段，第一段記成已經剪過，旁邊再放一個別人的資料夾
        var (crashed, other) = (Path.Combine(root, "當掉", "暫存", "那一場"), Path.Combine(root, "當掉", "暫存", "別人的", "重要.txt"));
        foreach (var made in (string[])[crashed, Path.GetDirectoryName(other)!]) Directory.CreateDirectory(made);
        foreach (var file in Directory.GetFiles(folder).Where(f => !f.EndsWith("已剪完"))) File.Copy(file, Path.Combine(crashed, Path.GetFileName(file)));
        File.WriteAllText(other, "不能刪");
        var rest = Match.Load(crashed);
        rest.Made.RemoveAll(t => t > rest.Kills[1].Time); // 兩段一起剪，誰先好不一定
        // 再假裝聲音很晚才開始錄（擊殺前 4 秒），剪出來聲音和畫面還是要對得上
        var game1 = rest.Sounds.MinBy(s => s.Start)!;
        var cut = (int)((rest.Kills[2].Time - 4 - game1.Start) * Capture.Rate);
        var sound = Path.Combine(crashed, game1.File);
        File.WriteAllBytes(sound, File.ReadAllBytes(sound)[(cut * Capture.FrameBytes)..]);
        rest.Sounds[rest.Sounds.IndexOf(game1)] = game1 with { Start = game1.Start + cut / (double)Capture.Rate };
        rest.Save(crashed);
        await Task.WhenAll(
            Try("整場的橫式：長度、對時、聲音、顏色", async () => await Verify(first.Wide, first.Length, [8, 11.5], [9.5, 13], begin + 3000)),
            Try("整場的直式：長度、對時、聲音，下面是整條技能列", async () => await Verify(first.Tall, first.Length, [8, 11.5], [9.5, 13], begin + 3000)),
            Try("整場的第二段：換視窗之後錄的也對", async () => await Verify(last.Wide, 11, [8], [9.5], begin + 22000)),
            Try("縮短：不重新壓、開頭對齊半秒、橫直一起、原本的進回收筒", async () =>
            {
                var place = Path.Combine(root, "縮短");
                Directory.CreateDirectory(Path.Combine(place, "資料"));
                var whole = first with { Folder = place };
                foreach (var (from, to) in first.Films.Append(first.Poster).Append(first.Strip).Zip(whole.Films.Append(whole.Poster).Append(whole.Strip))) File.Copy(from, to);
                foreach (var film in whole.Films)
                {
                    var keys = (await RunTool("ffprobe", "-v", "error", "-select_streams", "v", "-skip_frame", "nokey", "-show_entries", "frame=pts_time", "-of", "csv=p=0", film)).Split(['\n', '\r', ','], StringSplitOptions.RemoveEmptyEntries).Select(t => double.Parse(t, invariant)).ToArray();
                    True(keys.Length >= 29 && keys.Select((t, i) => Math.Abs(t - i * .5)).Max() < .001, $"每半秒要有一張完整的畫面：{string.Join(' ', keys)}");
                }
                var before = await RunRaw("-ss", "5", "-i", whole.Wide, "-frames:v", "1", "-f", "rawvideo");
                var clock = Stopwatch.StartNew();
                var shorter = await Cutter.TrimAsync(await Ffmpeg.FindAsync(default), whole, 2.2, 12.3, default);
                var spent = clock.Elapsed.TotalSeconds;
                True(Math.Abs(shorter.Length - 10.3) < .06, $"長度 {shorter.Length}");
                Same(2, shorter.Kills.Count, "擊殺");
                True(Math.Abs(shorter.Kills[0].At - first.Kills[0].At + 2) < .001, "擊殺的位置要跟著移");
                Same(shorter.Length, Library.All([place]).Single().Length, "存進去的長度");
                True(whole.Films.All(f => binned.Contains(Path.GetFileName(f))) && Directory.GetFiles(place).Length == 2, "原本的進回收筒，不留半成品");
                var now = await RunRaw("-ss", "3", "-i", whole.Wide, "-frames:v", "1", "-f", "rawvideo");
                True(before.Length > 0 && Enumerable.SequenceEqual(before, now), "畫面應該一模一樣");
                await Task.WhenAll(Verify(whole.Wide, 10.3, [6, 9.5], [7.5], begin + 5000), Verify(whole.Tall, 10.3, [6, 9.5], [7.5], begin + 5000));
                try { await Cutter.TrimAsync(await Ffmpeg.FindAsync(default), shorter, 5, 5.4, default); return "太短的應該要擋"; } catch (StopException) { }
                return $"{spent:0.0} 秒做好";
            }),
            Try("接成一支：真的錄的兩段，擊殺的畫面和聲音都還在該在的位置", async () =>
            {
                var place = Path.Combine(root, "接起來");
                var made = await Joiner.JoinAsync(await Ffmpeg.FindAsync(default), new([first, last], ["open"]), place, _ => { }, default);
                return string.Join("；", await Task.WhenAll(made.Films.Select(f => Verify(f, first.Length + 10.1, [8, 11.5, first.Length + 7.1], [9.5, 13, first.Length + 8.6], begin + 3000))));
            }),
            Try("同時剪兩段：同一分鐘、連殺一樣也不會撞名，畫面和聲音各是各的，暫存的檔案都清得掉", async () =>
            {
                var (place, copy) = (Path.Combine(root, "兩段"), Path.Combine(root, "兩段", "暫存", "那一場"));
                Directory.CreateDirectory(copy);
                foreach (var file in Directory.GetFiles(folder).Where(f => !f.EndsWith("已剪完"))) File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
                var twice = Match.Load(copy);
                twice.Made.Clear();
                twice.Kills.Insert(2, twice.Kills[2] with { Time = twice.Kills[2].Time - 1 }); // 第二段也湊成雙殺
                (twice.Began, twice.Zero) = (new(2026, 12, 24, 20, 5, 0), twice.Kills[0].Time);
                twice.Save(copy);
                True(await new Runner(() => new([place], []), Quiet(), LiveGame.Official, () => null).CutAsync(await Ffmpeg.FindAsync(default), copy, place, default), "要剪完");
                var made = Library.All([place]).OrderBy(c => c.At).ToList();
                Same("雙殺 雙殺", string.Join(' ', made.Select(c => c.Label)), "兩段都在");
                Same("2026-12-24_2005_雷茲_雙殺 2026-12-24_2005_雷茲_雙殺_2", string.Join(' ', made.Select(c => c.Name).Order()), "名字");
                Same(2, Match.Load(copy).Made.Count, "兩段都要記下來，下次才不會重剪");
                await Match.DeleteAsync(copy);
                True(!Directory.Exists(copy), $"暫存的沒清乾淨：{(Directory.Exists(copy) ? string.Join('、', Directory.GetFiles(copy).Select(Path.GetFileName)) : "")}");
                True(made[1].Length is > 12 and <= 16, $"第二段長度 {made[1].Length}");
                return string.Join("；", await Task.WhenAll(Verify(made[0].Wide, first.Length, [8, 11.5], [9.5, 13], begin + 3000), Verify(made[1].Wide, made[1].Length, [9], [10.5], begin + 21000)));
            }),
            Try("同時剪兩段：一段的原始畫面壞了，另一段照樣剪好，不留一半的檔案", async () =>
            {
                var (place, copy) = (Path.Combine(root, "壞一段"), Path.Combine(root, "壞一段", "暫存", "那一場"));
                Directory.CreateDirectory(copy);
                foreach (var file in Directory.GetFiles(folder).Where(f => !f.EndsWith("已剪完"))) File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
                foreach (var film in Directory.GetFiles(copy, "畫面*.mkv").Where(f => !Path.GetFileName(f).StartsWith("畫面1_"))) File.WriteAllBytes(film, []);
                var both = Match.Load(copy);
                both.Made.Clear();
                both.Save(copy);
                try { await new Runner(() => new([place], []), Quiet(), LiveGame.Official, () => null).CutAsync(await Ffmpeg.FindAsync(default), copy, place, default); return "壞掉的要講"; } catch (StopException) { }
                Same("雙殺", Library.All([place]).Single().Label, "好的那一段");
                Same(1, Match.Load(copy).Made.Count, "好的那一段要記下來，重來時才不會再剪一次");
                Same(2, Directory.GetFiles(place, "*.mp4").Length, "只有好的那一段的橫式和直式");
                return null;
            }),
            Try("整場的原始片段：當掉的下次打開只補還沒剪的，不動別人的檔案；選 1440p", async () =>
            {
                using var enough = new CancellationTokenSource();
                var looked = 0;
                var place = Path.Combine(root, "當掉");
                try { await new Runner(() => new([Path.Combine(root, "新的地方"), place], [], Height: 1440), Quiet(), LiveGame.Official, () => { if (++looked > 2) enough.Cancel(); return null; }).RunAsync(enough.Token); } catch (OperationCanceledException) { }
                var made = Library.All([place]).Single();
                Same(("單殺", "2560x1440 1080x1920"), (made.Label, string.Join(' ', await Task.WhenAll(made.Films.Select(Shape)))), "補剪出來的");
                True(!Directory.Exists(crashed) && File.Exists(other), "剪完要清掉原始片段，但不能刪到別人的檔案");
                return await Verify(made.Wide, 11, [8], [9.5], begin + 22000);
            }));
        return null;
    }));

if (!fake.HasExited) fake.Kill();
// 接片很吃顯示卡，和錄影同時跑會害錄影漏掉畫面；真的用的時候也是打完才接
await Try("接成一支：轉場、配樂、大小不同的、段數很多的、只剩橫式的；取消不留半成品", async () =>
{
    var (tool, here) = (await Ffmpeg.FindAsync(default), Path.Combine(root, "接成一支"));
    Directory.CreateDirectory(Path.Combine(here, "資料"));
    // 三段純色，各有各的音高（都是 200 的倍數，量的時候才不會互相滲到）。第三段只有 720p；歌只有 3 秒，要從頭再來
    ((int R, int G, int B) Color, int Pitch, double Length, int Height)[] plan = [((200, 60, 40), 400, 4, 1080), ((30, 170, 80), 1000, 3, 1080), ((40, 70, 210), 1600, 2.5, 720)];
    var parts = await Task.WhenAll(plan.Select(async (p, i) =>
    {
        var clip = new Clip { Champion = $"第{i}", ChampionName = "假的", Label = "單殺", Streak = 1, Length = p.Length, Kills = [new(1, "Garen")], Folder = here, Name = $"第{i}段" };
        var color = $"color=0x{p.Color.R:X2}{p.Color.G:X2}{p.Color.B:X2}:r=60:d={p.Length}:s=";
        await Task.WhenAll(((string File, int W, int H)[])[(clip.Wide, p.Height * 16 / 9, p.Height), (clip.Tall, 1080, 1920)] is var films ? films.Select(f => RunTool("ffmpeg",
            ["-v", "error", "-y", "-f", "lavfi", "-i", $"{color}{f.W}x{f.H}", "-f", "lavfi", "-i", $"sine={p.Pitch}:r=48000:d={p.Length}", "-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p", .. Cutter.Encoding(1080), f.File])) : []);
        await RunTool("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", $"{color}1152x648", "-frames:v", "1", "-q:v", "1", clip.Poster);
        Library.Save(clip);
        return clip;
    }));
    var song = Path.Combine(root, "歌.wav");
    await RunTool("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=2600:r=44100:d=3", song);

    var seen = new List<double>();
    var made = await Joiner.JoinAsync(tool, new(parts, ["melt", "light"], song, 1), here, part => { lock (seen) seen.Add(part); }, default);
    // 4＋3＋2.5 秒，兩次轉場各疊 0.7、0.9 秒：第二段從第 198 張開始，第三段從第 324 張
    Same(("合輯", "3 段", 7.9, true, "第0 第1 第2", "1 4.3 6.4"), (made.ChampionName, made.Label, made.Length, made.Star, string.Join(' ', made.Parts), string.Join(' ', made.Kills.Select(k => k.At.ToString(invariant)))), "資料");
    Same((made.Length, 3, 3), Library.Find([here], made.Name) is { } kept ? (kept.Length, kept.Parts.Count, kept.Kills.Count) : default, "存進去的");
    Same("1920x1080 1080x1920", string.Join(' ', await Task.WhenAll(made.Films.Select(Shape))), "大小");
    True(seen.Count > 3 && seen[^1] <= .99 && seen.Max() > .5, $"進度：{string.Join(' ', seen)}");
    (int, int, int) Mixed(int a, int b, double glow = 0) // 兩個顏色正好換到一半的樣子
    {
        int One(int x, int y, double white) => (int)Math.Round(255 * Math.Sqrt((x * x + y * y) / 2.0 / 65025 * (1 + 1.15 * glow) + white * glow));
        var (p, q) = (plan[a].Color, plan[b].Color);
        return (One(p.R, q.R, .0495), One(p.G, q.G, .0531), One(p.B, q.B, .055));
    }
    (int Frame, (int R, int G, int B) Color)[] looks = [(100, plan[0].Color), (219, Mixed(0, 1)), (260, plan[1].Color), (351, Mixed(1, 2, 1)), (420, plan[2].Color), (473, plan[2].Color)];
    foreach (var film in made.Films)
    {
        var dots = await RunRaw("-i", film, "-vf", "crop=2:2,scale=1:1:flags=area+accurate_rnd+full_chroma_int,format=rgb24", "-f", "rawvideo");
        Same(474, dots.Length / 3, "一共幾張");
        foreach (var (frame, want) in looks)
            True(((int[])[want.R, want.G, want.B]).Select((v, i) => Math.Abs(v - dots[frame * 3 + i])).Max() <= 5, $"第 {frame} 張應該是 {want}，結果是 {string.Join('、', dots.Skip(frame * 3).Take(3))}");
    }
    async Task<double> Heard(int pitch, double from, double to) { var all = await Levels(made.Wide, pitch); return all[(int)(from * 500)..(int)(to * 500)].Average(); }
    foreach (var (pitch, from, to) in ((int, double, double)[])[(400, 1, 3), (1000, 4.2, 5.2), (1600, 6.5, 7.5)])
        foreach (var other in (int[])[400, 1000, 1600])
            True(await Heard(other, from, to) is var level && (other == pitch ? level > 500 : level < 150), $"第 {from}～{to} 秒的 {other} Hz 是 {level:0}");
    var (begun, middle, end) = (await Heard(2600, .2, 1.8), await Heard(2600, 2.2, 5.8), await Heard(2600, 7.7, 7.85));
    True(middle > 3000 && Math.Abs(begun - middle) < middle * .05 && end < middle * .15, $"配樂：開頭 {begun:0}、中間 {middle:0}、最後 {end:0}");
    Same("1152x648", await Shape(made.Poster), "封面");
    var cover = await RunRaw("-i", made.Poster, "-vf", "scale=3:1:flags=area+accurate_rnd+full_chroma_int,format=rgb24", "-f", "rawvideo");
    True(plan.SelectMany(p => (int[])[p.Color.R, p.Color.G, p.Color.B]).Zip(cover, (a, b) => Math.Abs(a - b)).Max() < 12, $"封面三條的顏色：{string.Join(' ', cover)}");

    // 一塊一塊做和一次做完，每一張都一樣（用會動的畫面，差一張就看得出來）；每半秒還是有一張完整的畫面
    var moving = await Task.WhenAll(Enumerable.Range(0, 7).Select(async i =>
    {
        var clip = parts[0] with { Name = $"會動的{i}", Length = 1.7 + i * .13, Kills = [] };
        foreach (var (film, size) in ((string, string)[])[(clip.Wide, "640x360"), (clip.Tall, "360x640")])
            await RunTool("ffmpeg", ["-v", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=r=60:d=3:s={size}", "-f", "lavfi", "-i", "sine=400:r=48000:d=3", "-vf", $"hue=h={i * 50},scale=out_color_matrix=bt709:out_range=tv,format=yuv420p", .. Cutter.Encoding(1080), film]);
        return clip;
    }));
    string[] kinds = ["melt", "none", "light", "open", "dark", "focus"];
    var (blocks, once) = (await Joiner.JoinAsync(tool, new(moving, kinds), here, _ => { }, default, together: 2), await Joiner.JoinAsync(tool, new(moving, kinds), here, _ => { }, default, together: 99));
    var closest = 0.0;
    foreach (var (a, b) in blocks.Films.Zip(once.Films))
    {
        var (x, y) = (await RunRaw("-i", a, "-vf", "scale=64:64,format=gray", "-f", "rawvideo"), await RunRaw("-i", b, "-vf", "scale=64:64,format=gray", "-f", "rawvideo"));
        Same((x.Length, (int)Math.Round(blocks.Length * 60)), (y.Length, x.Length / 4096), "張數");
        double Gap(int i, int j) => Enumerable.Range(0, 4096).Average(k => Math.Abs(x[i * 4096 + k] - y[j * 4096 + k]));
        var worst = Enumerable.Range(1, x.Length / 4096 - 2).Select(i => (Here: Gap(i, i), Next: Math.Min(Gap(i, i - 1), Gap(i, i + 1)), i)).MaxBy(g => g.Here / Math.Max(.01, g.Next));
        closest = Math.Max(closest, worst.Here / worst.Next);
        True(worst.Here < worst.Next * .6, $"第 {worst.i} 張：和同一張差 {worst.Here:0.00}，和旁邊那張差 {worst.Next:0.00}");
        var keys = (await RunTool("ffprobe", "-v", "error", "-select_streams", "v", "-skip_frame", "nokey", "-show_entries", "frame=pts_time", "-of", "csv=p=0", a)).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(k => double.Parse(k.TrimEnd(','), invariant)).ToHashSet();
        for (var at = 0.0; at < blocks.Length; at += .5) True(keys.Contains(at), $"第 {at} 秒沒有完整的畫面");
    }

    // 四十段：寫在指令裡會超過 Windows 的長度上限。每一段只用前一秒，兩段一組淡化半秒
    var many = await Joiner.JoinAsync(tool, new([.. Enumerable.Range(0, 40).Select(i => moving[i % 7] with { Length = 1 })], [.. Enumerable.Range(0, 39).Select(i => i % 2 == 0 ? "melt" : "none")]), here, _ => { }, default);
    Same((30.0, 1800), (many.Length, (await RunRaw("-i", many.Wide, "-vf", "scale=2:2,format=gray", "-f", "rawvideo")).Length / 4), "四十段多長");

    // 做到一半取消
    var before = Directory.GetFiles(here, "*", SearchOption.AllDirectories).Length;
    using var stop = new CancellationTokenSource();
    try { await Joiner.JoinAsync(tool, new(parts, ["open", "focus"], song), here, _ => stop.Cancel(), stop.Token); return "應該要停下來"; } catch (OperationCanceledException) { }
    Same(before, Directory.GetFiles(here, "*", SearchOption.AllDirectories).Length, "取消後的檔案數");
    // 使用者自己刪了一支直式：只接橫式；連共同的都沒有就講清楚
    File.Delete(parts[2].Tall);
    var plain = await Joiner.JoinAsync(tool, new([parts[1], parts[2]], ["none"]), here, _ => { }, default);
    Same((5.5, true, false), (plain.Length, File.Exists(plain.Wide), File.Exists(plain.Tall)), "只剩橫式");
    File.Delete(parts[1].Wide);
    try { await Joiner.JoinAsync(tool, new([parts[1], parts[2]], ["none"]), here, _ => { }, default); throw new InvalidOperationException("接不起來的應該要擋"); } catch (StopException) { }
    return $"配樂音量 {begun:0}／{middle:0}／{end:0}；分塊做的，和同一張的差別是和旁邊那張的 {closest:P0}";
});
foreach (var copy in (string[])[Friend, "沒勾的程式"]) Files.Try(() => File.Delete(Path.Combine(AppContext.BaseDirectory, copy + ".exe")));

if (failed == 0 && !args.Contains("--keep")) { try { Directory.Delete(root, true); } catch (IOException) { } } else Console.WriteLine($"檔案留在：{root}");
Console.WriteLine($"\n{passed} 項通過，{failed} 項失敗");
return failed == 0 ? 0 : 1;

static async Task<string> Shape(string file) => (await RunTool("ffprobe", "-v", "error", "-select_streams", "v", "-show_entries", "stream=width,height", "-of", "csv=p=0:s=x", file)).Trim();

// 從成品量：長度、閃光和嗶聲出現在該在的位置、兩者差多少、朋友講話有沒有錄到、沒勾的有沒有混進來、畫面條碼解出來的時間、顏色。first＝第一格是遊戲第幾秒
async Task<string> Verify(string file, double length, double[] places, double[] words, double start)
{
    var (shape, tall) = (await Shape(file), file.Contains("直式"));
    var seconds = double.Parse(await RunTool("ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", file), invariant);
    True(Math.Abs(seconds - length) < 0.15, $"長度應該是 {length} 秒，結果是 {seconds}");
    var (flashes, beeps, talk) = (await Flashes(file), await Tones(file, 1000), await Tones(file, 3000));
    Same(places.Length, flashes.Length, "閃光次數"); Same(places.Length, beeps.Length, "嗶聲次數");
    Same(words.Length, talk.Length, "朋友講話的次數");
    True(talk.Zip(words, (a, b) => Math.Abs(a - b)).Max() < 0.12, $"朋友講話的位置不對：{string.Join('、', talk)}");
    var leaked = (await Levels(file, 5000)).Order().ToArray(); // 它從頭響到尾，混進來的話整段都聽得到。不能看最大聲的地方：嗶聲開頭的雜訊什麼音高都有
    True(leaked[leaked.Length / 2] < 20, $"沒勾的程式混進來了：{leaked[leaked.Length / 2]:0}（滿分 32767）");
    var (late, apart) = (flashes.Zip(places, (a, b) => a - b).MaxBy(Math.Abs), flashes.Zip(beeps, (a, b) => a - b).MaxBy(Math.Abs));
    True(Math.Abs(late) < 0.12, $"擊殺畫面的位置差了 {late * 1000:0} 毫秒");
    True(Math.Abs(apart) < 0.1, $"畫面和聲音差了 {apart * 1000:0} 毫秒");
    if (tall)
    {
        // 假遊戲的技能列畫成 0.8 倍：下面那排的最左邊要是紫紅色的記號、最上面要是金線，右邊外面的青色記號不能進來
        var picture = await RunRaw("-ss", "4", "-i", file, "-frames:v", "1", "-vf", "scale=flags=accurate_rnd+full_chroma_int+full_chroma_inp,format=rgb24", "-f", "rawvideo");
        (int R, int G, int B) At(int x, int y) => (picture[(y * 1080 + x) * 3], picture[(y * 1080 + x) * 3 + 1], picture[(y * 1080 + x) * 3 + 2]);
        const int low = 204;
        True(At(10, 1920 - low / 2) is { R: > 200, G: < 60, B: > 200 }, $"技能列左邊被切掉或沒貼齊：{At(10, 1920 - low / 2)}");
        True(At(540, 1920 - low + 4) is { R: > 110, G: > 90, B: < 110 }, $"技能列上緣沒貼齊：{At(540, 1920 - low + 4)}");
        True(At(540, 1920 - low - 8) is { R: < 30, G: < 30, B: < 30 }, $"上面那塊的最下面應該是遊戲畫面：{At(540, 1920 - low - 8)}");
        True(Enumerable.Range(1060, 20).All(x => At(x, 1920 - low / 2) is not { R: < 60, G: > 200, B: > 200 }), "技能列右邊外面的也進來了");
        return $"直式 {shape}，{seconds:0.0} 秒；畫面比聲音晚最多 {apart * 1000:0} 毫秒";
    }
    var bars = await RunRaw("-i", file, "-vf", "crop=iw:ih/90:0:ih/180,scale=24:1:flags=area,format=gray", "-f", "rawvideo");
    var codes = Enumerable.Range(0, bars.Length / 24).Select(f => Enumerable.Range(0, 24).Sum(b => bars[f * 24 + b] > 127 ? 1L << b : 0)).ToArray();
    var expected = (long)(start + 5000) & 0xFFFFFF;
    True(Math.Abs(codes[300] - expected) < 120, $"第 5 秒的畫面應該是 {expected}，結果是 {codes[300]}");
    var unique = codes.Take(600).Distinct().Count() / 10.0;
    // 顏色看半秒的中位數：不管用哪種壓縮設定，偶爾都會有兩三格差個 3～5（眼睛看不出來），只看一格會時好時壞
    var colors = await RunRaw("-ss", "4", "-i", file, "-frames:v", "31", "-vf", "crop=iw:2:0:ih*5/8,scale=flags=accurate_rnd+full_chroma_int+full_chroma_inp,format=rgb24", "-f", "rawvideo");
    var (wide, cell) = (int.Parse(shape.Split('x')[0]), int.Parse(shape.Split('x')[0]) / 8);
    int Middle(int at) => Enumerable.Range(0, 31).Select(f => (int)colors[f * wide * 6 + at]).Order().ElementAt(15);
    var worst = FakeWindow.Colors.SelectMany((c, i) => ((byte[])[c.R, c.G, c.B]).Select((v, k) => Math.Abs(v - Middle((i * cell + cell / 2) * 3 + k)))).Max();
    True(worst <= 4, $"顏色差了 {worst}（滿分 255）");
    return $"橫式 {shape}，{seconds:0.0} 秒；畫面比聲音晚最多 {apart * 1000:0} 毫秒，擊殺位置最多差 {late * 1000:0} 毫秒，顏色最多差 {worst}，每秒 {unique:0} 張不同的畫面";
}

// 假遊戲每次擊殺都會閃光加嗶聲，找出它們在影片的第幾秒
static async Task<double[]> Flashes(string file)
{
    var light = await RunRaw("-i", file, "-vf", "crop=iw:ih*0.3:0:ih*0.1,scale=1:1:flags=area,format=gray", "-f", "rawvideo");
    return [.. Enumerable.Range(1, light.Length - 1).Where(i => light[i] > 128 && light[i - 1] <= 128).Select(i => i / 60.0)];
}

// 只聽某個音高，回傳每一聲從第幾秒開始
static async Task<double[]> Tones(string file, int pitch, params string[] input)
{
    var levels = await Levels(file, pitch, input);
    var most = levels.DefaultIfEmpty(0).Max();
    if (most < 400) return [];
    return [.. Enumerable.Range(1, levels.Length - 1).Where(i => levels[i] > most / 2 && levels[i - 1] <= most / 2 && levels.Skip(Math.Max(0, i - 40)).Take(Math.Min(i, 40)).All(l => l <= most / 2)).Select(i => (i * 96 + 120) / 48000.0)];
}

// 某個音高每 2 毫秒有多大聲
static async Task<double[]> Levels(string file, int pitch, params string[] input)
{
    const int Window = 240, Hop = 96;
    var pcm = await RunRaw([.. input, "-i", file, "-ac", "1", "-ar", "48000", "-f", "s16le"]);
    double Loud(int from)
    {
        var (re, im) = (0.0, 0.0);
        for (var i = 0; i < Window; i++) { var (v, a) = (BitConverter.ToInt16(pcm, (from + i) * 2), 2 * Math.PI * pitch * i / 48000); re += v * Math.Cos(a); im += v * Math.Sin(a); }
        return Math.Sqrt(re * re + im * im) * 2 / Window;
    }
    return [.. Enumerable.Range(0, Math.Max(0, (pcm.Length / 2 - Window) / Hop)).Select(i => Loud(i * Hop))];
}
