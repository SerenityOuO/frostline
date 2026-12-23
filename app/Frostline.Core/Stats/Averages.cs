namespace Frostline.Stats;

/// <summary>某一站某一格的數字：幾場、勝率（或提升）多少。零場代表這一站沒有。分級只有 ARAMKit 會給。</summary>
readonly record struct Cell(long Games, double Rate, string? Tier = null);

/// <summary>把三站的數字合成一個，再照 ARAMKit 自己的分級訂出新的分界。</summary>
static class Averages
{
    // 台服和國服同一位英雄、同一個海克斯的提升，扣掉抽樣誤差後約差 0.47 個百分點，等於 11300 場的誤差。
    // 台服滿這個數就和國服各占一半，不到就少算一點
    const double RegionGap = 11300, MostTaiwan = .5;
    const string Grades = "SABCD";

    /// <summary>國服兩站按場數合成一份，再和台服平均。</summary>
    /// <returns>Evidence 是這個平均值相當於幾場的份量，用來修正樣本多寡</returns>
    public static (double Rate, double Evidence) Mix(Cell aramkit, Cell aramhex, Cell taiwan)
    {
        var china = aramkit.Games + aramhex.Games;
        if (china == 0) return (taiwan.Rate, taiwan.Games);
        var rate = aramkit.Rate + (aramhex.Rate - aramkit.Rate) * aramhex.Games / china;
        // 兩站收的大多是同一批對局（樣本少的格子，兩邊的差距遠小於各抽各的），份量用多的那一站，不可以相加
        double most = Math.Max(aramkit.Games, aramhex.Games);
        if (taiwan.Games == 0) return (rate, most);
        var weight = Math.Min(MostTaiwan, taiwan.Games / (taiwan.Games + RegionGap));
        return (rate + weight * (taiwan.Rate - rate), 1 / (weight * weight / taiwan.Games + (1 - weight) * (1 - weight) / most));
    }

    /// <summary>
    /// 找出 S～D 之間的四條分界。每一條都放在「和原分級對不上的最少」的地方，剛好在上下兩個數字的正中間；
    /// 原分級完全照數字排的話，就是上一級最低與下一級最高的中點。
    /// </summary>
    /// <param name="spare">某一級一個都沒有、訂不出分界時改用的</param>
    public static double[]? Cuts(IEnumerable<Cell> graded, double[]? spare = null)
    {
        var steps = graded.Select(c => (c.Rate, Grade: c.Tier is [var letter] ? Grades.IndexOf(letter) : -1)).Where(c => c.Grade >= 0)
            .GroupBy(c => c.Rate, c => c.Grade).OrderByDescending(g => g.Key).ToList();
        if (steps.Count == 0) return spare;
        return [.. Enumerable.Range(0, Grades.Length - 1).Select(Cut)];

        double Cut(int grade)
        {
            // 分界從最高的上面開始往下移，每移過一個數字，那個數字就從「分界以下」變成「分界以上」
            var wrong = steps.Sum(s => s.Count(g => g <= grade));
            var (fewest, at) = (wrong, 0);
            for (var i = 0; i < steps.Count; i++)
            {
                wrong += steps[i].Sum(g => g <= grade ? -1 : 1);
                if (wrong < fewest) (fewest, at) = (wrong, i + 1);
            }
            return at > 0 && at < steps.Count ? (steps[at - 1].Key + steps[at].Key) / 2
                : spare?[grade] ?? (at == 0 ? double.PositiveInfinity : double.NegativeInfinity);
        }
    }

    /// <summary>S～D；訂不出分界時是 null。</summary>
    public static string? Grade(double rate, double[]? cuts) => cuts is null ? null : $"{Grades[cuts.Count(cut => rate < cut)]}";
}
