namespace Frostline.Clips;

/// <summary>一段精彩的：從第一殺到最後一殺，最高幾連殺，幾分，為什麼精彩。</summary>
sealed record Moment(IReadOnlyList<Kill> Kills, int Streak, int Score, string Why)
{
    public double Start => Kills[0].Time;
    public double End => Kills[^1].Time;
    /// <summary>畫面和檔名上寫的。單殺是「沒有隊友幫忙」的意思。</summary>
    public string Label => Streak == 1 ? Kills[0].Alone ? "單殺" : "擊殺" : Highlights.Label(Streak);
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
    /// <summary>官方的連殺規則：下一殺 10 秒內要接上，第五殺放寬到 30 秒。</summary>
    const double StreakGap = 10, PentaGap = 30;
    /// <summary>兩次擊殺隔 12 秒以內算同一波團戰，剪成一段；但一段最多 40 秒，不然整場都黏在一起。</summary>
    const double SameFight = 12, LongestFight = 40;
    /// <summary>不是連殺的話，要有這個分數才留。</summary>
    const int Enough = 3;
    /// <summary>開打前留 8 秒看鋪陳，打完留 3 秒。</summary>
    const double Before = 8, After = 3;

    public static List<Moment> Find(Match match)
    {
        var fights = new List<List<Kill>>();
        foreach (var kill in match.Kills.OrderBy(k => k.Time))
            if (fights.LastOrDefault() is { } fight && Joins(fight, kill)) fight.Add(kill);
            else fights.Add([kill]);
        return [.. fights.Select(f => Judge(f, match)).Where(m => m.Streak >= 2 || m.Score >= Enough)];
    }

    static bool Joins(List<Kill> fight, Kill kill)
    {
        var gap = kill.Time - fight[^1].Time;
        return CurrentStreak(fight) is var now && now is >= 1 and < 5 && gap <= (now == 4 ? PentaGap : StreakGap) // 連殺還沒斷，不能從中間切開
            || (gap <= SameFight && kill.Time - fight[0].Time <= LongestFight);
    }

    /// <summary>到最後一殺為止連了幾個。第六殺重新起算。</summary>
    static int CurrentStreak(IEnumerable<Kill> kills) => Streaks(kills).LastOrDefault();

    static IEnumerable<int> Streaks(IEnumerable<Kill> kills)
    {
        var (run, last) = (0, 0.0);
        foreach (var kill in kills)
        {
            run = run is >= 1 and < 5 && kill.Time - last <= (run == 4 ? PentaGap : StreakGap) ? run + 1 : 1;
            last = kill.Time;
            yield return run;
        }
    }

    static Moment Judge(List<Kill> kills, Match match)
    {
        var (start, end, streak) = (kills[0].Time, kills[^1].Time, Streaks(kills).Max());
        var why = new List<string> { Label(streak) };
        var score = streak switch { 1 => 1, 2 => 3, 3 => 6, 4 => 10, _ => 15 } + kills.Count - streak;
        void Add(bool yes, int points, string reason) { if (yes) { score += points; why.Add(reason); } }

        var alone = kills.Count(k => k.Alone);
        Add(kills.Count == 1 && alone == 1, 1, "單挑");
        Add(alone >= 2, 2, "一打" + alone switch { <= 2 => "二", 3 => "三", 4 => "四", _ => "五" });
        var died = match.Deaths.Any(t => t >= end - 0.5 && t <= end + 5);
        var lowest = match.Health.Where(h => h.Left > 0 && h.Time >= start - 6 && h.Time <= end + 3).Select(h => h.Left).DefaultIfEmpty(1).Min();
        Add(!died && lowest <= 0.25, lowest <= 0.10 ? 3 : 2, $"只剩 {Math.Max(1, lowest * 100):0}% 血");
        var ended = kills.Max(k => k.EndedStreak);
        Add(ended >= 3, ended >= 5 ? 2 : 1, "終結對方連殺");
        Add(match.Aces.Any(t => t >= start - 0.5 && t <= end + 3), 1, "團滅");
        Add(streak >= 2 && end - start <= 3, 1, "一瞬間");
        Add(died, -1, "同歸於盡");
        return new(kills, streak, score, string.Join("、", why));
    }

    public static string Label(int streak) => streak switch { 1 => "擊殺", 2 => "雙殺", 3 => "三殺", 4 => "四殺", _ => "五殺" };

    /// <summary>
    /// 這一段要從哪裡剪到哪裡。剛復活就接戰的話，不把灰畫面剪進來；殺完馬上死的話，死了就收。
    /// 橫式和直式剪一樣長，縮短一次兩支才會一起改。
    /// </summary>
    public static Cut Around(Moment moment, Match match)
    {
        var from = moment.Start - Before;
        if (match.Health.LastOrDefault(h => h.Time < moment.Start && h.Left <= 0) is { } grey && match.Health.Any(h => h.Time > grey.Time && h.Time <= moment.Start)) from = Math.Max(from, Math.Min(grey.Time + 1, moment.Start - .5)); // 一秒看一次血量，所以最多再灰一秒
        return new(from, Math.Min(moment.End + After, match.Deaths.Where(t => t >= moment.End).Select(t => t + 1).DefaultIfEmpty(double.MaxValue).Min()));
    }
}
