using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Frostline.Clips;

/// <summary>你的一次擊殺。Alone＝沒有隊友幫忙；EndedStreak＝對方死前已經連續殺了幾個人；Victim＝殺了哪位英雄（英文代號）。
/// Told＝遊戲自己說這是第幾連殺，單殺時不會說。</summary>
sealed record Kill(double Time, bool Alone, int EndedStreak, string Victim = "", int? Told = null);

/// <summary>你活著時某一刻的血量，1＝全滿。</summary>
sealed record Health(double Time, double Left);

/// <summary>你死了、等復活的那段時間，畫面是灰的。</summary>
sealed record Grey(double From, double To);

/// <summary>一小段錄好的畫面。</summary>
sealed record Segment(string File, double Start, double End);

/// <summary>一份錄好的聲音，Start 是檔案開頭的時間。</summary>
sealed record SoundFile(string File, double Start);

/// <summary>一場的紀錄。邊打邊存成檔案，中途當掉或關掉霜線，下次打開還能接著剪。</summary>
sealed partial class Match
{
    const string FileName = "紀錄.json";

    /// <summary>這個程式自己會做出來的檔案。</summary>
    [GeneratedRegex(@"^(畫面\d+_\d+\.mkv|清單\d+\.csv|聲音\d+\.f32|紀錄\.json(\.寫入中)?|剪\d*\.txt|混音\d*\.wav|已剪完)$")]
    private static partial Regex Ours();

    static readonly JsonSerializerOptions format = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Champion { get; set; } = "";
    /// <summary>英雄的英文代號，例如 MonkeyKing。</summary>
    public string Alias { get; set; } = "";
    public DateTime Began { get; set; } = DateTime.Now;
    /// <summary>Began 那一刻，剪片時鐘走到幾秒。</summary>
    public double Zero { get; set; }
    /// <summary>Win 或 Lose；null 代表沒打完就離開。</summary>
    public string? Result { get; set; }
    public List<Kill> Kills { get; set; } = [];
    public List<double> Deaths { get; set; } = [];
    /// <summary>我方團滅對面的時間。</summary>
    public List<double> Aces { get; set; } = [];
    /// <summary>對面有人倒下的時間，不管是誰殺的。</summary>
    public List<double> Falls { get; set; } = [];
    /// <summary>一瞬間打掉對面一大截血的地方。打完才看得出來，null＝還沒看過。</summary>
    public List<Burst>? Bursts { get; set; }
    public List<Health> Health { get; set; } = [];
    public List<Grey> Greys { get; set; } = [];
    public List<Segment> Segments { get; set; } = [];
    public List<SoundFile> Sounds { get; set; } = [];
    /// <summary>已經剪好的精彩片段（第一殺的時間）。剪到一半停掉，下次不用重來。</summary>
    public List<double> Made { get; set; } = [];

    public string Name => $"{Began:yyyy-MM-dd_HHmm}_{string.Concat(Champion.Split(Path.GetInvalidFileNameChars()))}";

    public static bool Has(string folder) => File.Exists(Path.Combine(folder, FileName));
    public void Save(string folder) => Files.Replace(Path.Combine(folder, FileName), JsonSerializer.Serialize(this, format));
    public static Match Load(string folder) => JsonSerializer.Deserialize<Match>(File.ReadAllText(Path.Combine(folder, FileName)), format)!;

    /// <summary>只刪這個程式自己做的檔案。裡面有別的東西就留著，不會誤刪。</summary>
    public static async Task DeleteAsync(string folder)
    {
        void Delete()
        {
            foreach (var file in Directory.GetFiles(folder).Where(f => Ours().IsMatch(Path.GetFileName(f))).OrderBy(f => f.EndsWith("已剪完", StringComparison.Ordinal))) File.Delete(file); // 記號最後才刪，刪到一半斷掉，下次還會接著刪
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        for (var tries = 0; tries < 5 && !Files.Try(Delete); tries++) await Task.Delay(1000);
    }
}
