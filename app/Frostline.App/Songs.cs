using System.IO;
using System.Runtime.InteropServices;

namespace Frostline.App;

/// <summary>
/// 配樂：放在影片資料夾裡的「音樂」。直接看裡面有什麼，不另外記清單，使用者自己把歌丟進去也可以。以前存過影片的資料夾也找得到。
/// 歌有版權，程式不附；LoL 官方開放給大家用的，帶使用者去官方那一頁下載，下載好自動收進來。
/// </summary>
public sealed class Songs(Func<IReadOnlyList<string>> films) : IDisposable
{
    /// <summary>Riot 開放給影片和實況用的歌單。要登入 SoundCloud 才能下載，所以不能由程式代抓。</summary>
    public const string Official = "https://soundcloud.com/leagueoflegends/sets/riot-games-creator-safe";
    /// <summary>網頁直接放得出來的。其他的收進來時轉成 m4a。</summary>
    static readonly string[] Playable = [".mp3", ".m4a", ".aac", ".wav", ".flac", ".ogg", ".opus"], Others = [".aif", ".aiff", ".wma", ".mp4", ".mkv", ".webm", ".mov"];
    /// <summary>選檔案的視窗要列出哪些。</summary>
    public static string Filter => $"音樂|{string.Join(';', Playable.Concat(Others).Select(k => "*" + k))}|所有檔案|*.*";

    readonly Lock gate = new();
    readonly HashSet<string> taking = new(StringComparer.OrdinalIgnoreCase);
    FileSystemWatcher? watcher;
    Timer? tired;

    /// <summary>從下載資料夾收到一首。從背景執行緒來。</summary>
    public event Action<string>? Arrived;

    IEnumerable<string> Folders => films().Select(f => Path.Combine(f, "音樂"));

    /// <summary>剛放進來的在前面。</summary>
    public List<FileInfo> All() =>
        [.. Folders.SelectMany(Files).Where(f => Playable.Contains(f.Extension.ToLowerInvariant())).DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).OrderByDescending(f => f.CreationTimeUtc)];

    static FileInfo[] Files(string folder)
    {
        try { return new DirectoryInfo(folder).GetFiles(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } // 還沒放過歌
    }

    public string? Find(string name) => Path.GetFileName(name) != name || name == "" ? null : Folders.Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists);

    /// <summary>收一首進來，原本的檔案不動。</summary>
    /// <param name="convert">網頁放不出來的要轉檔：（來源, 目標）</param>
    /// <returns>收進來之後叫什麼</returns>
    public async Task<string> AddAsync(string file, Func<string, string, Task> convert)
    {
        var folder = Folders.First();
        Directory.CreateDirectory(folder);
        var (name, kind) = (Path.GetFileNameWithoutExtension(file), Path.GetExtension(file).ToLowerInvariant());
        var plays = Playable.Contains(kind);
        for (var n = 1; ; n++)
        {
            var target = Path.Combine(folder, $"{name}{(n == 1 ? "" : $" {n}")}{(plays ? kind : ".m4a")}");
            if (Path.GetFullPath(file).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return Path.GetFileName(target); // 就是從這裡選的
            if (File.Exists(target))
            {
                if (plays && new FileInfo(target).Length == new FileInfo(file).Length) return Path.GetFileName(target); // 同一首選了兩次
                continue;
            }
            if (plays) await Task.Run(() => File.Copy(file, target)); else await convert(file, target);
            return Path.GetFileName(target);
        }
    }

    /// <summary>接下來半小時，下載好的歌自動收進來。</summary>
    public void Follow(string? downloads = null)
    {
        downloads ??= Downloads();
        lock (gate)
        {
            Stop();
            if (!Directory.Exists(downloads)) return;
            // 瀏覽器都是先用別的名字存，好了才改成真正的名字；也有直接用真名開始寫的，所以兩種都看
            watcher = new(downloads) { NotifyFilter = NotifyFilters.FileName };
            watcher.Created += (_, e) => _ = TakeAsync(e.FullPath);
            watcher.Renamed += (_, e) => _ = TakeAsync(e.FullPath);
            watcher.EnableRaisingEvents = true;
            tired = new(_ => { lock (gate) Stop(); }, null, TimeSpan.FromMinutes(30), Timeout.InfiniteTimeSpan);
        }
    }

    async Task TakeAsync(string file)
    {
        var kind = Path.GetExtension(file).ToLowerInvariant();
        if (!Playable.Contains(kind) && kind is not (".aif" or ".aiff" or ".wma")) return;
        lock (gate) if (!taking.Add(file)) return; // 有的瀏覽器會先放一個空的檔案再換成真的，同一首會通知兩次
        try { if (await WholeAsync(file)) Arrived?.Invoke(file); }
        finally { lock (gate) taking.Remove(file); }
    }

    /// <summary>還在寫就等它，最多十分鐘。</summary>
    static async Task<bool> WholeAsync(string file)
    {
        for (var i = 0; i < 600; i++)
        {
            try
            {
                using var whole = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
                if (whole.Length > 0) return true;
            }
            catch (FileNotFoundException) { return false; } // 取消下載了
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            await Task.Delay(1000);
        }
        return false;
    }

    void Stop()
    {
        watcher?.Dispose();
        tired?.Dispose();
        (watcher, tired) = (null, null);
    }

    public void Dispose() { lock (gate) Stop(); }

    static string Downloads()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        return SHGetKnownFolderPath(in id, 0, 0, out var path) == 0 ? path : "";
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, [MarshalAs(UnmanagedType.LPWStr)] out string path);
}
