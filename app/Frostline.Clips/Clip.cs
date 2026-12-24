using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.VisualBasic.FileIO;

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

    internal static void Remove(string file, bool recycle) { if (recycle) Recycle(file); else File.Delete(file); }
    /// <summary>測試時換掉，不要真的丟進使用者的資源回收筒。</summary>
    internal static Action<string> Recycle = file => FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);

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
    internal static string NameFor(string folder, Clip clip)
    {
        var plain = $"{clip.At:yyyy-MM-dd_HHmm}_{string.Concat(clip.ChampionName.Split(Path.GetInvalidFileNameChars()))}_{clip.Label.Replace(" ", "")}";
        for (var n = 1; ; n++)
        {
            var one = clip with { Folder = folder, Name = n == 1 ? plain : $"{plain}_{n}" };
            if (File.Exists(one.Record) ? Read(one.Record) is { } old && (old.Match, old.At) == (clip.Match, clip.At) : !one.Films.Any(File.Exists)) return one.Name;
        }
    }
}
