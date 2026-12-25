using System.IO.Compression;
using Frostline.Update;

namespace Frostline.Clips;

/// <summary>還缺 ffmpeg 時，畫面上要知道的事。</summary>
/// <param name="Size">要下載幾 MB</param>
/// <param name="Part">裝到哪裡了（0～1）；沒有在裝是 null</param>
/// <param name="Problem">剛剛沒裝成的原因</param>
/// <param name="Waits">按過了，但正在選角或對局，打完會自己接著下載</param>
public sealed record FfmpegView(int Size, double? Part, string? Problem, bool Waits);

/// <summary>
/// 沒有 ffmpeg 的人按一下就裝好：下載 ffmpeg 官網介紹的 Windows 完整版，檢查碼對了才解開，只留錄影和剪片要用的。
/// 放在霜線自己的資料夾，不動電腦裡別的地方。不跟著霜線一起發，因為它是另一個免費軟體（GPL），而且裝過的人用不到。
/// </summary>
sealed class FfmpegSetup : IDisposable
{
    /// <summary>要抓的那一包。</summary>
    internal sealed record Package(string Url, long Size, string Sha);

    /// <summary>和開發時用的是同一版，錄、剪、接都跑過。換版本時三個一起改。</summary>
    static readonly Package Official = new("https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/ffmpeg-9.0.2-full_build-shared.zip",
        99_899_672, "8d31e162f1616e37aab3fa2db991b97e1b8dbeb1c8465fd81a81be16ff91b328");
    const long Room = 500L << 20; // 壓縮檔 95 MB，解開 231 MB，再留一點

    /// <summary>裝在這裡。全部解開了才會有「裝好了」，斷在中間的不算。</summary>
    public static string Folder => Path.Combine(Paths.Data, "ffmpeg");
    static string Mark => Path.Combine(Folder, "裝好了");
    public static bool Done => File.Exists(Mark);

    readonly Package package;
    readonly HttpClient http = Fetch.Client();
    readonly Lock gate = new();
    CancellationTokenSource? working;
    bool wanted, paused, gone; // wanted：按過了，還沒裝好

    /// <summary>裝到哪裡、為什麼沒裝成，有變就說。從背景執行緒來。</summary>
    public event Action? Changed;
    /// <summary>裝好了。從背景執行緒來。</summary>
    public event Action? Ready;
    public double? Part { get; private set; }
    string? problem;
    public FfmpegView View => new((int)Math.Round(package.Size / 1048576.0), Part, problem, wanted && paused);

    /// <param name="package">測試時換成這台電腦上的假檔案</param>
    public FfmpegSetup(Package? package = null) => this.package = package ?? Official;

    /// <summary>選角和對局中不下載，正在下載的先停；打完自己接著來。</summary>
    public bool Paused
    {
        set
        {
            lock (gate)
            {
                if (paused == value) return;
                paused = value;
                if (paused) working?.Cancel();
            }
            if (!value && wanted) Start();
        }
    }

    /// <summary>開始裝，馬上就回來。已經在裝的不會重來。</summary>
    public void Start()
    {
        CancellationToken ct;
        lock (gate)
        {
            if (gone) return;
            wanted = true;
            if (working is not null) return;
            problem = null;
            if (!paused) (working, Part) = (new(), 0);
            ct = working?.Token ?? default;
        }
        Changed?.Invoke();
        if (ct != default) _ = Task.Run(() => RunAsync(ct));
    }

    async Task RunAsync(CancellationToken ct)
    {
        string? why = null;
        try
        {
            if (!Fetch.HasRoom(Paths.Data, Room)) throw new StopException("磁碟剩不到 500 MB，先空出一點再裝。");
            Directory.CreateDirectory(Folder);
            File.Delete(Mark);
            var zip = Path.Combine(Folder, "下載.zip");
            if (!File.Exists(zip) || await Fetch.HashAsync(zip, ct) != package.Sha) await new Fetch(http).SaveAsync(package.Url, package.Size, package.Sha, zip, part => Part = part * .95, () => Changed?.Invoke(), ct);
            Tell(.95);
            Unpack(zip, ct);
            File.WriteAllText(Mark, package.Url);
            Files.Try(() => File.Delete(zip));
        }
        catch (OperationCanceledException) { } // 開打了，或霜線要關了
        catch (StopException e) { why = e.Message; }
        catch (InvalidDataException) { why = "下載的檔案不對，再試一次。"; }
        catch (HttpRequestException) { why = "下載到一半斷了，再按一次會接著下載。"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = "存不進去，可能是防毒軟體擋住了。再試一次。"; }
        var (done, again) = (Done, false);
        lock (gate)
        {
            working?.Dispose();
            (working, Part, problem) = (null, null, done ? null : why);
            if (done || !paused && !ct.IsCancellationRequested) wanted = false;
            again = wanted && !paused; // 停下來的同時剛好又可以下載了
        }
        Log.Info(done ? "ffmpeg 裝好了" : $"ffmpeg 沒有裝成：{why ?? "先停下來"}");
        if (again) Start();
        else Changed?.Invoke();
        if (done) Ready?.Invoke();
    }

    void Tell(double part)
    {
        Part = part;
        Changed?.Invoke();
    }

    /// <summary>只拿程式本身和授權條款。放影片的 ffplay 用不到。</summary>
    static void Unpack(string zip, CancellationToken ct)
    {
        using var all = ZipFile.OpenRead(zip);
        foreach (var entry in all.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.Split('/') is [_, "bin", { Length: > 0 } and not "ffplay.exe"] or [_, "LICENSE"]) entry.ExtractToFile(Path.Combine(Folder, Path.GetFileName(entry.Name)), true);
        }
    }

    public void Dispose()
    {
        lock (gate) { gone = true; wanted = false; working?.Cancel(); }
        http.Dispose();
    }
}
