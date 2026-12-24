using System.Diagnostics;
using System.IO;
using Frostline.App.Stream;
using Frostline.Clips;

namespace Frostline.App;

/// <summary>「錄誰的聲音」的一列。</summary>
public sealed record ClipSound(string Name, string Label);

/// <summary>接成一支的時候一直往外報的事，三個只會有一個。</summary>
/// <param name="Part">做到哪裡了（0～1）</param>
/// <param name="Done">做好了，是哪一支</param>
/// <param name="Failed">沒做成的原因；自己按取消的是空的</param>
public sealed record JoinStep(double? Part = null, string? Done = null, string? Failed = null);

/// <summary>自動剪片：照設定讓它在背景錄和剪，還有影片頁要用的清單、收藏、縮短、刪除、接成一支。</summary>
public sealed class Clipping : IDisposable
{
    readonly ISettingsStore settings;
    readonly ClipRecorder recorder;
    Task<Ffmpeg>? tool;

    /// <summary>影片有變，或問題有變。可能從任何執行緒來。</summary>
    public event Action? Changed;
    /// <summary>剛出了新的問題。從背景執行緒來。</summary>
    public event Action<string>? Failed;
    /// <summary>使用者該知道的問題；沒事是 null。</summary>
    public string? Problem { get; private set; }

    /// <summary>背景正在錄，或還沒剪完。</summary>
    public bool Working => recorder.Working;
    /// <summary><see cref="Working"/> 變了。從背景執行緒來。</summary>
    public event Action? Turned;

    /// <param name="more">開發用：另外轉交給剪片行程的參數，見 <see cref="ClipHost"/></param>
    public Clipping(ISettingsStore settings, string more = "")
    {
        this.settings = settings;
        Songs = new(() => Folders);
        recorder = new($"--clips {more}");
        recorder.Changed += () => Changed?.Invoke();
        recorder.Turned += () => Turned?.Invoke();
        recorder.Problem += why =>
        {
            if (why == Problem) return;
            Problem = why;
            Changed?.Invoke();
            if (why is not null) Failed?.Invoke(why);
        };
    }

    /// <summary>開始照設定做，之後改了設定會自己跟上。</summary>
    public void Start()
    {
        settings.Changed += OnSettings;
        Check();
    }

    /// <summary>該在背景等開打的，確認它真的在。開打時會再看一次。</summary>
    public void Check()
    {
        var s = settings.Current;
        recorder.Follow(new(Folders, s.ClipSounds, s.ClipMic, s.ClipHeight, s.ClipLimit, s.Clips));
    }

    void OnSettings(Settings old, Settings now)
    {
        if (now with { Clips = old.Clips, ClipFolders = old.ClipFolders, ClipSounds = old.ClipSounds, ClipMic = old.ClipMic, ClipHeight = old.ClipHeight, ClipLimit = old.ClipLimit } == now) return;
        if (!now.Clips) Problem = null;
        Check();
        Changed?.Invoke();
    }

    // ── 影片 ──

    /// <summary>第一個是現在存的地方。</summary>
    public IReadOnlyList<string> Folders => settings.Current.ClipFolders is { Count: > 0 } chosen ? chosen : [Wishes.DefaultFolder];
    public string Folder => Folders[0];

    public List<Clip> List() => Library.All(Folders);
    public Clip? Find(string name) => Library.Find(Folders, name);

    public void Star(string name, bool on)
    {
        if (Find(name) is { } clip) Library.Save(clip with { Star = on });
    }

    /// <summary>影片進資源回收筒，後悔還拿得回來。</summary>
    public void Delete(IEnumerable<string> names)
    {
        foreach (var name in names)
            if (Find(name) is { } clip) Library.Delete(clip, recycle: true);
    }

    /// <summary>縮短橫式和直式。原本的進資源回收筒。</summary>
    public async Task<Clip?> TrimAsync(string name, double from, double to)
    {
        if (Find(name) is not { } clip) return null;
        return await Cutter.TrimAsync(await ToolAsync(), clip, from, to, default);
    }

    Task<Ffmpeg> ToolAsync() => tool is null or { IsCompletedSuccessfully: false } ? tool = Ffmpeg.FindAsync(default) : tool;

    /// <summary>在檔案總管打開；有指定影片就選好它。</summary>
    public void Show(string? name, bool tall)
    {
        var clip = name is null ? null : Find(name);
        if (clip is null) Directory.CreateDirectory(Folder);
        Process.Start("explorer.exe", clip is null ? $"\"{Folder}\"" : $"/select,\"{(tall ? clip.Tall : clip.Wide)}\"")?.Dispose();
    }

    /// <summary>換一個地方存。選到裡面已經有別的東西的資料夾，就在裡面開一個「霜線剪片」，不把影片和別人的檔案混在一起。</summary>
    /// <returns>false＝那裡不能存</returns>
    public bool Move(string chosen)
    {
        var own = Path.GetFileName(Wishes.DefaultFolder);
        try
        {
            var target = Library.IsOurs(chosen) || !Directory.EnumerateFileSystemEntries(chosen).Any() ? chosen : Path.Combine(chosen, own);
            Directory.CreateDirectory(target);
            var probe = Path.Combine(target, $"能不能寫.{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            settings.Update(s => s with { ClipFolders = [target, .. Folders.Where(f => !f.Equals(target, StringComparison.OrdinalIgnoreCase) && Library.IsOurs(f))] });
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // ── 接成一支 ──

    readonly Lock gate = new();
    CancellationTokenSource? joining;
    string whyStopped = "";
    bool playing;

    public Songs Songs { get; }
    /// <summary>接到哪裡了（0～1）；沒有在接是 null。</summary>
    public double? Joining { get; private set; }
    /// <summary>從背景執行緒來。</summary>
    public event Action<JoinStep>? Joined;

    /// <summary>正在對局。這時不接，接到一半的也先停：接的時候很吃電腦，不能害遊戲變慢。</summary>
    public bool Playing
    {
        set
        {
            lock (gate) playing = value;
            if (value) StopJoining("開始對局了，先停下來。打完再匯出一次。");
        }
    }

    /// <summary>開始接，馬上就回來；做到哪裡看 <see cref="Joined"/>。</summary>
    public void Join(IReadOnlyList<string> names, IReadOnlyList<string> cuts, string? song, double songFrom)
    {
        var clips = names.Select(Find).OfType<Clip>().ToList();
        if (clips.Count != names.Count) throw new StopException("有一段影片已經不在了。");
        var tune = song is null ? null : Songs.Find(song) ?? throw new StopException("這首歌已經不在了，換一首試試。");
        CancellationTokenSource stop;
        lock (gate)
        {
            if (playing) throw new StopException("打完再匯出，才不會讓遊戲變慢。");
            if (joining is not null) throw new StopException("上一支還沒匯出完。");
            (joining, Joining, whyStopped) = (stop = new(), 0, "");
        }
        _ = Task.Run(async () =>
        {
            var end = new JoinStep(Failed: "這支沒有做成，再試一次。");
            try
            {
                var made = await Joiner.JoinAsync(await ToolAsync(), new(clips, cuts, tune, Math.Max(0, songFrom)), Folder, part => { Joining = part; Joined?.Invoke(new(part)); }, stop.Token);
                end = new(Done: made.Name);
            }
            catch (OperationCanceledException) { end = new(Failed: whyStopped); }
            catch (StopException e) { end = new(Failed: e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { end = new(Failed: "存不進去。看看硬碟是不是滿了，或影片正被別的程式用著。"); }
            finally
            {
                lock (gate) (joining, Joining) = (null, null);
                stop.Dispose();
                if (end.Done is not null) Changed?.Invoke();
                Joined?.Invoke(end);
            }
        });
    }

    public void StopJoining(string why = "")
    {
        lock (gate)
        {
            if (joining is null) return;
            whyStopped = why;
            joining.Cancel();
        }
    }

    /// <summary>收一首歌進來。</summary>
    /// <returns>收進來之後叫什麼</returns>
    public Task<string> AddSongAsync(string file) =>
        Songs.AddAsync(file, async (from, to) => await (await ToolAsync()).WorkAsync("", ["-i", from, "-map", "0:a:0", "-c:a", "aac", "-b:a", "256k", to], default));

    // ── 錄誰的聲音 ──

    const string Voice = "Discord";

    /// <summary>（平常會勾的和勾過的, 其他開著的程式）。麥克風另外算，不在裡面。</summary>
    public (IReadOnlyList<ClipSound> Usual, IReadOnlyList<ClipSound> Others) Sounds()
    {
        var windows = LiveStream.OpenWindows().DistinctBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();
        string[] usual = [.. ((string[])[Wishes.Game, Voice, .. settings.Current.ClipSounds]).Distinct(StringComparer.OrdinalIgnoreCase)];
        return ([.. usual.Select(n => new ClipSound(n, Broadcast.Friendly(n)))],
            [.. windows.Where(w => !usual.Contains(w.Name, StringComparer.OrdinalIgnoreCase) && !w.Name.StartsWith("LeagueClient", StringComparison.OrdinalIgnoreCase)).Select(w => new ClipSound(w.Name, Broadcast.Label(w)))]);
    }

    public void Dispose()
    {
        settings.Changed -= OnSettings;
        StopJoining();
        Songs.Dispose();
        recorder.Dispose();
    }
}
