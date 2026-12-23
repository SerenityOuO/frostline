using System.Text.Json;

namespace Frostline.Rating;

/// <param name="Weights">每個選項「像不像高分段」的權重；一般玩家的平均是 0</param>
/// <param name="Gap">高分段與其餘玩家每選一次的平均差</param>
/// <param name="Variance">每選一次的變異數</param>
public sealed record ChoiceTable(Dictionary<int, double> Weights, double Gap, double Variance);

/// <param name="AugmentsPerGame">台服平均每人每場選幾個海克斯</param>
/// <param name="Center">一般台服玩家的選擇分數；不扣掉它，所有台服玩家的分數會一起偏（16.24 約少八十分）</param>
public sealed record TaiwanHabits(double AugmentsPerGame, double Center);

/// <summary>選角與海克斯的權重（排行檔模式），對應 tools/rating/build_weights.py。</summary>
/// <param name="Id">第幾張權重表，從 1 開始；每場對局記著自己是用哪一張算的</param>
/// <param name="Formula">算這張表的公式版本；和程式不同就整批重算</param>
/// <param name="Taiwan">台服統計算出來的習慣；還沒拿到是 null</param>
public sealed record ChoiceWeights(int Id, int Formula, string Version, ChoiceTable Champions, ChoiceTable Augments, TaiwanHabits? Taiwan)
{
    public const int CurrentFormula = 1;
    const double Pseudo = 200, WeightLimit = 1.5, ChoiceLimit = 4;
    const double TopGap = 1.6948;   // 常態分布前 25% 與後 75% 的平均差（標準差單位）
    const double Keep = .5;         // 國服高分段的選擇方向搬到台服還剩多少（猜測；自我檢驗通過後改用反推值）

    /// <summary>一個人一場的選擇分數，乘 32 存成一個位元組。零點每一版不同，所以在這裡就先扣掉，不能等到算分時才扣。</summary>
    public sbyte Score(int champion, IEnumerable<int> augments)
    {
        var x = Champions.Weights.GetValueOrDefault(champion) + augments.Sum(a => Augments.Weights.GetValueOrDefault(a)) - (Taiwan?.Center ?? 0);
        return (sbyte)Math.Clamp(Math.Round(Math.Clamp(x, -ChoiceLimit, ChoiceLimit) * GameRecord.XScale), -127, 127);
    }

    /// <summary>
    /// 這一版權重該配的參數。只有增益打對折；單場變異是權重表直接算得出來的，
    /// 扣掉水準差造成的部分後，85% 是每場的隨機、10% 是個人習慣、5% 是整場一起偏（後兩個是猜測）。
    /// </summary>
    public RatingConfig Config()
    {
        var perGame = Taiwan?.AugmentsPerGame ?? 4.09;   // 還沒有台服統計時，用 16.24 量到的值
        double gain = Keep * (Champions.Gap + perGame * Augments.Gap) / TopGap;
        double variance = Champions.Variance + perGame * Augments.Variance, noise = Math.Max(variance - gain * gain, .2 * variance);
        return RatingConfig.RankingsOnly() with { StyleGain = gain, StyleNoise = .85 * noise, StylePersonal = .10 * noise, GameNoise = .05 * noise };
    }

    /// <summary>用台服各英雄、各海克斯的場次，算這張表下「一般台服玩家」的樣子。總表是空的就回 null。</summary>
    /// <param name="summary">台服總表（格式見 docs/資料格式.md）</param>
    public TaiwanHabits? Habits(byte[] summary)
    {
        using var json = JsonDocument.Parse(summary);
        (double Games, double Mean) Average(string kind, ChoiceTable table)
        {
            var rows = json.RootElement.GetProperty(kind).EnumerateObject().Select(p => (Id: int.Parse(p.Name), Games: p.Value.GetProperty("games").GetDouble())).ToList();
            var games = rows.Sum(r => r.Games);
            return (games, games > 0 ? rows.Sum(r => r.Games * table.Weights.GetValueOrDefault(r.Id)) / games : 0);
        }
        var (champions, augments) = (Average("champions", Champions), Average("augments", Augments));
        if (champions.Games <= 0 || augments.Games <= 0) return null;
        var perGame = augments.Games / champions.Games;
        return new(perGame, champions.Mean + perGame * augments.Mean);
    }

    /// <summary>
    /// w = ln(高分段選它的比例 / 其餘 75% 選它的比例)，再減掉平均。
    /// 高分段檔案剛好是全體的 25%，所以「其餘 75%」＝全分段次數 − 高分段次數。
    /// </summary>
    public static ChoiceTable Table(IReadOnlyDictionary<int, long> all, IReadOnlyDictionary<int, long> high)
    {
        var rows = all.Select(p => (Id: p.Key, All: (double)p.Value, High: (double)high.GetValueOrDefault(p.Key))).Where(r => r.All > r.High).ToList();
        double total = rows.Sum(r => r.All), top = rows.Sum(r => r.High), rest = total - top;
        if (top <= 0 || rest <= 0) return new([], 0, 0);
        var raw = rows.ConvertAll(r =>
        {
            var share = r.All / total;   // 加上照平均比例分的虛擬樣本，冷門選項才不會出現極端權重
            var ratio = (r.High + Pseudo * share) / (top + Pseudo) / ((r.All - r.High + Pseudo * share) / (rest + Pseudo));
            return Math.Clamp(Math.Log(ratio), -WeightLimit, WeightLimit);
        });
        var mean = rows.Zip(raw).Sum(p => p.First.All / total * p.Second);
        var weights = rows.Zip(raw, (r, w) => (Row: r, Weight: w - mean)).ToList();
        return new(weights.ToDictionary(w => w.Row.Id, w => Math.Round(w.Weight, 4)),
            weights.Sum(w => (w.Row.High / top - (w.Row.All - w.Row.High) / rest) * w.Weight),
            weights.Sum(w => w.Row.All / total * w.Weight * w.Weight));
    }

    /// <summary>目前版本與它的資料夾；資料夾名稱帶雜湊，只能從這裡讀。</summary>
    public static (string Version, string Folder) Latest(byte[] versions)
    {
        using var json = JsonDocument.Parse(versions);
        var latest = json.RootElement.GetProperty("latest").GetString();
        var releases = json.RootElement.GetProperty("versions").EnumerateArray()
            .Select(v => (Version: v.GetProperty("version").GetString()!, Folder: v.GetProperty("dataPath").GetString()!)).ToList();
        return releases.Find(r => r.Version == latest) is { Version: not null } found ? found : releases[0];
    }

    /// <summary>排行檔裡每個選項的樣本數。rows 是陣列欄位的名稱：英雄排行是 rows，海克斯排行是 all。</summary>
    public static Dictionary<int, long> Samples(byte[] ranking, string rows)
    {
        using var json = JsonDocument.Parse(ranking);
        return json.RootElement.GetProperty(rows).EnumerateArray().ToDictionary(r => r.GetProperty("id").GetInt32(), r => r.GetProperty("sampleCount").GetInt64());
    }
}
