using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frostline.Clips;

/// <summary>片段裡的一次擊殺：第幾秒、殺了哪位英雄（英文代號，不知道是空的）。</summary>
public sealed record ClipKill(double At, string Champion);

/// <summary>
/// 一段剪好的精彩片段：橫式、直式各一支影片。影片放在使用者選的資料夾，檔名看得懂，可以直接拿去用；
/// 畫面要用的資料和小圖放在裡面的「資料」。
/// </summary>
public sealed record Clip
{
    /// <summary>英雄的英文代號，例如 MonkeyKing。</summary>
    public string Champion { get; init; } = "";
    /// <summary>遊戲裡寫的英雄名字，查不到代號時用。</summary>
    public string ChampionName { get; init; } = "";
    /// <summary>五殺、四殺……單殺、爆發。</summary>
    public string Label { get; init; } = "";
    public int Streak { get; init; }
    /// <summary>從什麼時候開始打，通常是第一殺。</summary>
    public DateTime At { get; init; }
    public double Length { get; init; }
    public IReadOnlyList<ClipKill> Kills { get; init; } = [];
    /// <summary>第幾秒開始一瞬間打掉對面一大截血，沒有就是 null。</summary>
    public double? Peak { get; init; }
    /// <summary>收藏的不會被自動刪掉。</summary>
    public bool Star { get; init; }
    /// <summary>從哪一場剪出來的。</summary>
    public string Match { get; init; } = "";
    /// <summary>接成一支的才有：裡面每一段的英雄。</summary>
    public IReadOnlyList<string> Parts { get; init; } = [];

    /// <summary>檔名，不含「_橫式.mp4」。也是這一段的編號。</summary>
    [JsonIgnore] public string Name { get; init; } = "";
    [JsonIgnore] public string Folder { get; init; } = "";
    [JsonIgnore] public string Wide => Path.Combine(Folder, Name + "_橫式.mp4");
    [JsonIgnore] public string Tall => Path.Combine(Folder, Name + "_直式.mp4");
    [JsonIgnore] public string Poster => Data("_封面.jpg");
    [JsonIgnore] public string Strip => Data("_影格.jpg");
    [JsonIgnore] internal string Record => Data(".json");
    [JsonIgnore] internal string[] Films => [Wide, Tall];

    string Data(string end) => Path.Combine(Folder, Library.DataFolder, Name + end);
}

/// <summary>片庫：有哪些影片、改收藏、刪掉、滿了清舊的。直接看資料夾裡有什麼，不另外記清單，使用者自己在檔案總管刪掉也不會亂。</summary>
public static class Library
{
    internal const string DataFolder = "資料", Unfinished = "式.未完成.mp4";
    /// <summary>剛刪掉、還可以還原的先放這裡。裡面的樣子和片庫一樣，檔案總管看不到。</summary>
    const string AsideFolder = "剛刪掉";

    /// <summary>新的在前面。影片已經不在的不列。</summary>
    public static List<Clip> All(IEnumerable<string> folders) =>
        [.. folders.SelectMany(Records).Select(Read).OfType<Clip>().Where(c => c.Films.Any(File.Exists)).OrderByDescending(c => c.At)];

    public static Clip? Find(IEnumerable<string> folders, string name) =>
        Path.GetFileName(name) != name || name == "" ? null : folders.Select(f => Path.Combine(f, DataFolder, name + ".json")).Where(File.Exists).Select(Read).FirstOrDefault(c => c is not null);

    /// <summary>這個資料夾是不是放過剪好的影片，或錄到一半的東西。</summary>
    public static bool IsOurs(string folder) => Records(folder).Any() || Runner.HasLeft([folder]);

    static IEnumerable<string> Records(string folder)
    {
        try { return Directory.GetFiles(Path.Combine(folder, DataFolder), "*.json"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } // 還沒剪過、或那顆硬碟沒接上
    }

    static Clip? Read(string record)
    {
        try { return JsonSerializer.Deserialize<Clip>(File.ReadAllBytes(record), Json.Options)! with { Name = Path.GetFileNameWithoutExtension(record), Folder = Path.GetDirectoryName(Path.GetDirectoryName(record))! }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static void Save(Clip clip) => Files.Replace(clip.Record, JsonSerializer.Serialize(clip, Json.Options));

    /// <param name="recycle">true＝影片先進資源回收筒。自動清舊的不進回收筒，不然空間空不出來</param>
    public static void Delete(Clip clip, bool recycle)
    {
        foreach (var film in clip.Films.Where(File.Exists)) Files.Insist(() => Remove(film, recycle));
        foreach (var small in (string[])[clip.Record, clip.Poster, clip.Strip]) Files.Insist(() => File.Delete(small));
    }

    // ── 使用者刪掉的：先收到旁邊，過一下才真的丟，這段時間可以還原 ──

    static string Aside(string folder) => Path.Combine(folder, AsideFolder);

    /// <summary>收到旁邊，清單上就沒有了。搬不動的話什麼都不變，丟例外。</summary>
    public static void SetAside(Clip clip)
    {
        Move(clip, clip with { Folder = Aside(clip.Folder) });
        Files.Try(() => File.SetAttributes(Aside(clip.Folder), FileAttributes.Directory | FileAttributes.Hidden));
    }

    /// <summary>放回清單。這段時間又剪好一段同名的，就換個名字，兩段都留著。</summary>
    /// <returns>false＝已經丟掉了，還原不了</returns>
    public static bool PutBack(IEnumerable<string> folders, string name)
    {
        if (Find(folders.Select(Aside), name) is not { } clip) return false;
        var home = Path.GetDirectoryName(clip.Folder)!;
        Move(clip, clip with { Folder = home, Name = NameFor(home, clip) });
        return true;
    }

    /// <summary>收在旁邊的真的丟掉：影片進資源回收筒。先搬回原本的資料夾再丟，從回收筒還原時才會回到看得到的地方。</summary>
    public static void Empty(IEnumerable<string> folders)
    {
        foreach (var folder in folders.Where(f => Directory.Exists(Aside(f))))
            Files.Try(() =>
            {
                foreach (var film in Directory.GetFiles(Aside(folder), "*.mp4"))
                {
                    var place = Path.Combine(folder, Path.GetFileName(film));
                    if (File.Exists(place)) place = film; // 又剪好一段同名的，不能蓋掉
                    else Files.Insist(() => File.Move(film, place));
                    Files.Insist(() => Recycle(place));
                }
                Files.Insist(() => Directory.Delete(Aside(folder), true));
            });
    }

    /// <summary>資料最後才搬：搬到一半斷電，剩下的就當作刪掉了，不會變成打不開的影片。</summary>
    static void Move(Clip from, Clip to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to.Record)!);
        var moved = new Stack<(string From, string To)>();
        try
        {
            foreach (var (a, b) in ((string, string)[])[(from.Wide, to.Wide), (from.Tall, to.Tall), (from.Poster, to.Poster), (from.Strip, to.Strip), (from.Record, to.Record)])
            {
                if (!File.Exists(a)) continue;
                Files.Insist(() => File.Move(a, b, true));
                moved.Push((a, b));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            while (moved.TryPop(out var one)) Files.Try(() => File.Move(one.To, one.From, true));
            throw;
        }
    }

    internal static void Remove(string file, bool recycle) { if (recycle) Recycle(file); else File.Delete(file); }
    /// <summary>丟進資源回收筒。出錯也不跳系統的視窗：刪掉之後過一會才真的丟，那時可能已經在打了。測試時換掉，不要丟進使用者的回收筒。</summary>
    internal static Action<string> Recycle = file =>
    {
        const ushort undo = 0x40, noAsking = 0x10, noProgress = 0x4, noErrors = 0x400;
        var ask = new ShellAsk { Action = 3, From = Path.GetFullPath(file) + '\0', Flags = undo | noAsking | noProgress | noErrors }; // 3＝刪除；檔名後面要多一個 0，表示只有這一個
        var error = SHFileOperationW(ref ask);
        if (error != 0 || ask.Aborted) throw new IOException($"丟不進資源回收筒（{error}）");
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellAsk
    {
        public nint Window;
        public uint Action;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public nint Names;
        public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperationW(ref ShellAsk ask);

    /// <summary>超過上限就從最舊的開始刪，收藏的不刪。影片已經被使用者自己刪掉的，把留下的資料也收走。</summary>
    /// <param name="limit">位元組；0＝不限</param>
    /// <returns>刪了幾段</returns>
    public static int Tidy(IReadOnlyList<string> folders, long limit)
    {
        foreach (var folder in folders.Where(Directory.Exists))
            foreach (var half in Directory.EnumerateFiles(folder, "*" + Unfinished).Where(f => File.GetLastWriteTime(f) < DateTime.Now.AddHours(-1)).ToList()) Files.Try(() => File.Delete(half)); // 做到一半斷電留下來的
        foreach (var gone in folders.SelectMany(Records).Select(Read).OfType<Clip>().Where(c => !c.Films.Any(File.Exists)).ToList()) Files.Try(() => Delete(gone, false));
        if (limit <= 0) return 0;
        var clips = All(folders);
        var (total, removed) = (clips.Sum(Size), 0);
        foreach (var old in clips.Where(c => !c.Star).Reverse())
        {
            if (total <= limit) break;
            var size = Size(old);
            if (Files.Try(() => Delete(old, false))) { total -= size; removed++; }
        }
        return removed;
    }

    static long Size(Clip clip) => clip.Films.Append(clip.Poster).Append(clip.Strip).Select(f => new FileInfo(f)).Where(f => f.Exists).Sum(f => f.Length);

    /// <summary>新的一段叫什麼。同一分鐘有兩段一樣的，後面加數字；同一段重剪就沿用原本的名字。</summary>
    /// <param name="taken">還在剪、檔案還沒出現的那幾段叫什麼</param>
    internal static string NameFor(string folder, Clip clip, IReadOnlySet<string>? taken = null)
    {
        var plain = $"{clip.At:yyyy-MM-dd_HHmm}_{string.Concat(clip.ChampionName.Split(Path.GetInvalidFileNameChars()))}_{clip.Label.Replace(" ", "")}";
        for (var n = 1; ; n++)
        {
            var one = clip with { Folder = folder, Name = n == 1 ? plain : $"{plain}_{n}" };
            if (taken?.Contains(one.Name) == true) continue;
            if (File.Exists(one.Record) ? Read(one.Record) is { } old && (old.Match, old.At) == (clip.Match, clip.At) : !one.Films.Any(File.Exists)) return one.Name;
        }
    }
}
