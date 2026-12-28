namespace Frostline.Clips;

/// <summary>一段精彩的：從第一殺到最後一殺，最高幾連殺，幾分，為什麼精彩。Burst＝一瞬間打掉對面好幾個人的血；有它的話，可以一殺都沒有。</summary>
sealed record Moment(IReadOnlyList<Kill> Kills, int Streak, int Score, string Why, Burst? Burst = null)
{
    public double Start => Math.Min(Kills.Count > 0 ? Kills[0].Time : double.MaxValue, Burst?.From ?? double.MaxValue);
    public double End => Math.Max(Kills.Count > 0 ? Kills[^1].Time : 0, Burst?.To ?? 0);
    /// <summary>畫面和檔名上寫的。單殺是「沒有隊友幫忙」的意思。</summary>
    public string Label => Streak >= 2 ? Highlights.Label(Streak) : Burst is not null ? "爆發" : Kills[0].Alone ? "單殺" : "擊殺";
}

/// <summary>從哪一秒到哪一秒。</summary>
readonly record struct Cut(double From, double To)
{
    public double Length => To - From;
}

/// <summary>
/// 挑精彩片段的算法。每次擊殺都是遊戲給的準確時間，所以不用猜畫面，只要決定「哪些算同一波」「值幾分」「前後留多長」。
/// 分數和秒數參考了幾個同類開源工具的共同做法，出處寫在 docs/自動剪片.md。
/// </summary>
static class Highlights
{
    /// <summary>官方的連殺規則：下一殺 10 秒內要接上，第五殺放寬到 30 秒，但對面有人復活就提早結束。</summary>
    const double StreakGap = 10, PentaGap = 30;
    /// <summary>兩次擊殺隔 12 秒以內算同一波團戰，剪成一段；但一段最多 40 秒，不然整場都黏在一起。</summary>
    const double SameFight = 12, LongestFight = 40;
    /// <summary>不是連殺的話，要有這個分數才留。</summary>
    const int Enough = 3;
    /// <summary>開打前留 8 秒看鋪陳，打完留 3 秒。</summary>
    const double Before = 8, After = 3;
    /// <summary>連殺要留到「五連殺！」那行大字出來。遊戲一則一則播，一則最久 3.8 秒，前一則播完才輪到這一則（2026-12-28 從真的影片量的）。</summary>
    const double Shout = 7;

    /// <param name="least">幾連殺以上才留；1＝雙殺以上，加上特別精彩的單殺。一瞬間打了一群人的不看這個，一律留</param>
    public static List<Moment> Find(Match match, int least = 1)
    {
        var fights = new List<List<Kill>>();
        foreach (var kill in match.Kills.OrderBy(k => k.Time))
            if (fights.LastOrDefault() is { } fight && Joins(fight, kill)) fight.Add(kill);
            else fights.Add([kill]);
        // 一瞬間打掉很多血：離哪一波擊殺近就算那一波的，都不近就自己一段
        var bursts = (match.Bursts ?? []).ToLookup(b => fights.Find(f => b.From >= f[0].Time - SameFight && b.From <= f[^1].Time + SameFight && Math.Max(b.To, f[^1].Time) - Math.Min(b.From, f[0].Time) <= LongestFight));
        return [.. fights.Select(f => Judge(f, match, bursts[f].MaxBy(b => b.Taken))).Concat(bursts[null].Select(b => Judge([], match, b)))
            .Where(m => m.Burst is not null || m.Streak >= Math.Max(2, least) || least < 2 && m.Score >= Enough)
            .Select(m => m.Streak < least ? m with { Streak = Math.Min(m.Streak, 1) } : m) // 不到使用者要的連殺數，是因為一瞬間打了一群人才留的，畫面上就寫「爆發」
            .OrderBy(m => m.Start)];
    }

    static bool Joins(List<Kill> fight, Kill kill)
    {
        var gap = kill.Time - fight[^1].Time;
        return CurrentStreak([.. fight, kill]) > 1 // 連殺還沒斷，不能從中間切開
            || (gap <= SameFight && kill.Time - fight[0].Time <= LongestFight);
    }

    /// <summary>到最後一殺為止連了幾個。遊戲有說就照它的，沒說才自己數。第六殺重新起算。</summary>
    static int CurrentStreak(IEnumerable<Kill> kills) => Streaks(kills).LastOrDefault();

    static IEnumerable<int> Streaks(IEnumerable<Kill> kills)
    {
        var run = new List<Kill>();
        foreach (var kill in kills)
        {
            if (!Follows(run, kill)) run.Clear();
            run.Add(kill);
            yield return kill.Told ?? run.Count;
        }

        static bool Follows(List<Kill> run, Kill kill) => run.Count is >= 1 and < 5 && (kill.Told is { } told ? told == run.Count + 1
            : run[^1].Told is null // 前一殺遊戲有說、這一殺沒說，就是斷了
                && kill.Time - run[^1].Time <= (run.Count == 4 ? PentaGap : StreakGap)
                && (run.Count < 4 || kill.Victim == "" || run.All(k => k.Victim != kill.Victim))); // 第五個是剛剛殺過的：他復活過了，不算五殺
    }

    static Moment Judge(List<Kill> kills, Match match, Burst? burst)
    {
        var (start, end, streak) = kills.Count > 0 ? (kills[0].Time, kills[^1].Time, Streaks(kills).Max()) : (burst!.From, burst.To, 0);
        var why = new List<string>();
        if (streak > 0) why.Add(Label(streak));
        var score = streak switch { 0 => 0, 1 => 1, 2 => 3, 3 => 6, 4 => 10, _ => 15 } + kills.Count - streak;
        void Add(bool yes, int points, string reason) { if (yes) { score += points; why.Add(reason); } }

        if (burst is not null) Add(true, burst.Taken >= 2 ? 5 : 3, $"一瞬間打掉 {burst.Foes} 個人 {burst.Taken:0.0} 條血");
        var alone = kills.Count(k => k.Alone);
        Add(kills.Count == 1 && alone == 1, 1, "單挑");
        Add(alone >= 2, 2, "一打" + alone switch { <= 2 => "二", 3 => "三", 4 => "四", _ => "五" });
        var died = match.Deaths.Any(t => t >= end - 0.5 && t <= end + 5);
        var lying = match.Greys.Any(g => g.From <= end && g.To >= end); // 死了之後才拿到的
        var lowest = match.Health.Where(h => h.Left > 0 && h.Time >= start - 6 && h.Time <= end + 3).Select(h => h.Left).DefaultIfEmpty(1).Min();
        Add(!died && !lying && lowest <= 0.25, lowest <= 0.10 ? 3 : 2, $"只剩 {Math.Max(1, lowest * 100):0}% 血");
        var ended = kills.Select(k => k.EndedStreak).DefaultIfEmpty().Max();
        Add(ended >= 3, ended >= 5 ? 2 : 1, "終結對方連殺");
        Add(match.Aces.Any(t => t >= start - 0.5 && t <= end + 3), 1, "團滅");
        Add(streak >= 2 && end - start <= 3, 1, "一瞬間");
        Add(died, -1, "同歸於盡");
        return new(kills, streak, score, string.Join("、", why), burst);
    }

    public static string Label(int streak) => streak switch { 1 => "擊殺", 2 => "雙殺", 3 => "三殺", 4 => "四殺", _ => "五殺" };

    /// <summary>
    /// 這一段要從哪裡剪到哪裡。剛復活就接戰的話，不把灰畫面剪進來；殺完馬上死的話，死了就收，三殺以上才留到大字出來。
    /// 橫式和直式剪一樣長，縮短一次兩支才會一起改。
    /// </summary>
    public static Cut Around(Moment moment, Match match)
    {
        var from = moment.Start - Before;
        if (match.Greys.LastOrDefault(g => g.To <= moment.Start) is { } grey) from = Math.Max(from, Math.Min(grey.To, moment.Start - .5));
        var to = Math.Max(moment.End + After, moment.Streak >= 2 ? moment.Kills[^1].Time + Shout : 0);
        return new(from, moment.Streak >= 3 ? to : Math.Min(to, match.Deaths.Where(t => t >= moment.End).Select(t => t + 1).DefaultIfEmpty(double.MaxValue).Min()));
    }
}
