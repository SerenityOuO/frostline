namespace Frostline.Rating;

/// <summary>通過檢驗後，由本機資料反推、可以取代預設值的四個參數。</summary>
public sealed record FittedStyle(double Gain, double Noise, double Personal, double Shared);

/// <param name="Status">few 資料不夠 | unsure 還不能確定 | passed | failed</param>
/// <param name="Games">拿來檢驗的對局數</param>
/// <param name="Correlation">同場陌生人「看各自的對手圈」的相關；算不出來是 null</param>
/// <param name="OwnCorrelation">同上，只看各自的選擇</param>
/// <param name="StrongerWins">分數高的一隊獲勝比例</param>
/// <param name="MeanX">本機選擇分數的平均，離 0 太遠代表台服風格和全球統計有整體落差</param>
public sealed record CheckReport(string Status, int Games, int Pairs, int Days, double? Correlation, double? OwnCorrelation,
    int WinGames, double? StrongerWins, double MeanX, FittedStyle? Fitted);

/// <summary>
/// 不需要標準答案的自我檢驗，對應 tools/rating/selfcheck.py，做法見 docs/隱藏分演算法.md 第 8 節。
/// 想法：分數如果真的抓到配對系統在用的東西，同場的陌生人各自用「別場」算出來的分數應該會像。
/// 這分不出「分數對」和「剛好顛倒」，所以另外用「分數高的一隊有沒有比較常贏」確認方向。
/// </summary>
public static class SelfCheck
{
    const int MinGames = 4, Resamples = 300, MinPairs = 200, MinDays = 8, FailMinPairs = 3000;
    // 配對很鬆時，有效的分數在同場陌生人之間也幾乎沒有相關，所以判「不通過」要同時看相關與勝負
    const double FailBelow = .03;
    // 分數高的一隊勝率：要滿 300 場才拿來下結論。整段 95% 區間（1.96 個標準誤）都低於 0.5 就是高低可能顛倒；
    // 光靠勝率判「通過」則要高出 2.58 個標準誤；上限連 0.53 都不到，才算看不出和勝負有關
    const int WinMinGames = 300;
    const double WinBelow = .53;
    const long Day = 86_400_000, ThreeHours = 10_800_000;   // 毫秒

    /// <summary>算相關用的累計。兩個人沒有先後之分，所以每一對正反各加一次。</summary>
    struct Moments
    {
        double n, sx, sxx, sxy;
        public void Add(double x, double y) { n += 2; sx += x + y; sxx += x * x + y * y; sxy += 2 * x * y; }
        public void Add(in Moments m) { n += m.n; sx += m.sx; sxx += m.sxx; sxy += m.sxy; }
        public readonly double Correlation => n >= 3 && sxx - sx * sx / n is > 0 and var spread ? (sxy - sx * sx / n) / spread : double.NaN;
    }

    /// <summary>同一天的配對放一起，重抽時以天為單位。</summary>
    sealed class DayPairs { public Moments Own, Around, OwnControl, AroundControl; }

    /// <summary>有足夠場數、可以拿來比的人。</summary>
    sealed class Person
    {
        public readonly List<(int Game, int Seat)> Seats = [];
        public readonly HashSet<int> Mates = [];   // 同場過兩次以上，可能一起排
        public double[] Own = [], Around = [];     // 每場自己的分數、陌生人的平均（不到 4 位陌生人是 NaN）
        public double OwnSum, AroundSum;
        public int AroundCount;

        int At(int game)
        {
            int lo = 0, hi = Seats.Count - 1;
            while (lo <= hi) { var mid = (lo + hi) / 2; if (Seats[mid].Game == game) return mid; if (Seats[mid].Game < game) lo = mid + 1; else hi = mid - 1; }
            throw new InvalidOperationException("這個人不在這場裡");
        }
        /// <summary>排除這場之後的平均；其他對局不到 4 場就沒有。</summary>
        public (double Own, double Around)? Without(int game)
        {
            int at = At(game), rest = Seats.Count - 1;
            var around = Around[at];
            var restAround = double.IsNaN(around) ? AroundCount : AroundCount - 1;
            if (rest < MinGames || restAround < MinGames) return null;
            return ((OwnSum - Own[at]) / rest, (AroundSum - (double.IsNaN(around) ? 0 : around)) / restAround);
        }
        public double? OwnWithout(int game) => Seats.Count - 1 < MinGames ? null : (OwnSum - Own[At(game)]) / (Seats.Count - 1);
    }

    /// <param name="games">有選擇分數的對局</param>
    public static CheckReport Run(IEnumerable<GameRecord> games, CancellationToken ct = default)
    {
        var all = games.ToArray();
        Array.Sort(all, GameRecord.ByTime);
        if (all.Length == 0) return new("few", 0, 0, 0, null, null, 0, null, 0, null);

        // 每個版本的平均風格不同，先扣掉各自的平均才能一起比
        var means = all.GroupBy(g => g.Table).ToDictionary(t => t.Key, t => t.Average(Mean));
        var mean = all.Average(Mean);
        var x = new double[all.Length * 10];
        for (int i = 0; i < x.Length; i++) x[i] = all[i / 10].X[i % 10] / GameRecord.XScale - means[all[i / 10].Table];

        // 先數場次、再替場次夠多的人建資料，免得只出現一兩次的人也占記憶體
        var count = new Dictionary<int, int>();
        foreach (var g in all) for (int k = 0; k < 10; k++) count[g.Players[k]] = count.GetValueOrDefault(g.Players[k]) + 1;
        var core = count.Where(p => p.Value > MinGames).ToDictionary(p => p.Key, _ => new Person());
        for (int i = 0; i < all.Length; i++) for (int k = 0; k < 10; k++) if (core.TryGetValue(all[i].Players[k], out var person)) person.Seats.Add((i, k));

        // 同一人不同場的共變異：自己和自己、陌生人和陌生人、自己和陌生人。用來反推訊號強度
        double self = 0, around = 0, cross = 0, weight = 0;
        var met = new Dictionary<int, int>();
        foreach (var (id, person) in core)
        {
            ct.ThrowIfCancellationRequested();
            met.Clear();
            foreach (var (i, _) in person.Seats) for (int k = 0; k < 10; k++) met[all[i].Players[k]] = met.GetValueOrDefault(all[i].Players[k]) + 1;
            foreach (var (other, times) in met) if (times > 1 && other != id) person.Mates.Add(other);

            person.Own = [.. person.Seats.Select(s => x[s.Game * 10 + s.Seat])];
            person.Around = [.. person.Seats.Select(s =>
            {
                double sum = 0; var strangers = 0;
                for (int k = 0; k < 10; k++) if (all[s.Game].Players[k] is var q && q != id && !person.Mates.Contains(q)) { sum += x[s.Game * 10 + k]; strangers++; }
                return strangers >= 4 ? sum / strangers : double.NaN;
            })];
            double own = 0, ownSquares = 0, aroundSquares = 0, product = 0;
            for (int i = 0; i < person.Own.Length; i++)
            {
                double mine = person.Own[i], theirs = person.Around[i];
                person.OwnSum += mine;
                if (double.IsNaN(theirs)) continue;
                person.AroundSum += theirs; person.AroundCount++;
                own += mine; ownSquares += mine * mine; aroundSquares += theirs * theirs; product += mine * theirs;
            }
            double n = person.AroundCount;
            if (n < MinGames) continue;
            double w = Math.Min(n, 30) - 1, orders = n * (n - 1);
            self += w * (own * own - ownSquares) / orders;
            around += w * (person.AroundSum * person.AroundSum - aroundSquares) / orders;
            cross += w * (own * person.AroundSum - product) / orders;
            weight += w;
        }
        if (weight == 0) return new("few", all.Length, 0, 0, null, null, 0, null, mean, null);
        self /= weight; around /= weight; cross /= weight;

        // 主檢驗：同場、只同場過這一次的兩個人。對照組：同一時段、不同場、從沒同場過的人
        var random = new Random(1);   // 固定種子，同一批資料每次結論都一樣
        var seats = new List<(int Game, int Player)>();
        var firstSeat = new int[all.Length];
        for (int i = 0; i < all.Length; i++)
        {
            firstSeat[i] = seats.Count;
            for (int k = 0; k < 10; k++) if (core.ContainsKey(all[i].Players[k])) seats.Add((i, all[i].Players[k]));
        }
        bool Met(Person person, int other)
        {
            foreach (var (i, _) in person.Seats) if (((ReadOnlySpan<int>)all[i].Players).Contains(other)) return true;
            return false;
        }
        var days = new SortedDictionary<long, DayPairs>();
        int pairs = 0; double pairProduct = 0;
        for (int i = 0; i < all.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var end = i + 1 < all.Length ? firstSeat[i + 1] : seats.Count;
            for (int a = firstSeat[i]; a < end; a++)
                for (int b = a + 1; b < end; b++)
                {
                    int p = seats[a].Player, q = seats[b].Player;
                    var person = core[p];
                    if (person.Mates.Contains(q) || person.Without(i) is not { } one || core[q].Without(i) is not { } two) continue;
                    if (!days.TryGetValue(all[i].Start / Day, out var day)) days[all[i].Start / Day] = day = new();
                    pairs++; pairProduct += one.Own * two.Own;
                    day.Own.Add(one.Own, two.Own); day.Around.Add(one.Around, two.Around);
                    for (int tries = 0; tries < 12; tries++)
                    {
                        var at = firstSeat[i] + random.Next(-60, 61);
                        if (at < 0 || at >= seats.Count) continue;
                        var (game, other) = seats[at];
                        if (game == i || other == p || Math.Abs(all[game].Start - all[i].Start) > ThreeHours || Met(person, other) || core[other].Without(game) is not { } far) continue;
                        day.OwnControl.Add(one.Own, far.Own); day.AroundControl.Add(one.Around, far.Around);
                        break;
                    }
                }
        }

        // 方向：用排除本場的分數猜哪一隊贏
        int decided = 0, right = 0;
        for (int i = 0; i < all.Length; i++)
        {
            double? Team(int from)
            {
                double sum = 0; var known = 0;
                for (int k = from; k < from + 5; k++) if (core.TryGetValue(all[i].Players[k], out var person) && person.OwnWithout(i) is { } own) { sum += own; known++; }
                return known >= 2 ? sum / known : null;
            }
            if (Team(0) is not { } first || Team(5) is not { } second || first == second) continue;
            decided++;
            if (first > second == all[i].FirstWon) right++;
        }

        var blocks = days.Values.ToArray();
        var whole = Total(blocks);
        List<double> ownBoot = [], aroundBoot = [], gapBoot = [];
        for (int n = 0; n < Resamples && blocks.Length >= 3; n++)
        {
            ct.ThrowIfCancellationRequested();
            var pick = Total(random.GetItems(blocks, blocks.Length));
            ownBoot.Add(pick.Own.Correlation); aroundBoot.Add(pick.Around.Correlation); gapBoot.Add(pick.Around.Correlation - pick.AroundControl.Correlation);
        }
        double? stronger = decided > 0 ? (double)right / decided : null;
        var status = Judge(pairs, blocks.Length, Range(ownBoot), Range(aroundBoot), Range(gapBoot), decided, stronger ?? .5);

        FittedStyle? fitted = null;
        if (around > 0 && cross > 0)
        {
            double signal = cross * cross / around;   // 訊號變異＝增益² × 實力變異
            var leaf = pairs > 0 ? Math.Clamp(pairProduct / pairs / signal, .2, .95) : Math.Clamp(around / cross, .2, .98);
            var sameGame = x.Chunk(10).Average(g => g[..5].Average() * g[5..].Average());   // 整場一起偏的程度
            fitted = new(Math.Sqrt(signal / .7), Math.Max(1e-6, x.Average(v => v * v) - Math.Max(self, 0)), Math.Max(0, self - signal), Math.Max(0, sameGame - signal * leaf));
        }
        return new(status, all.Length, pairs, blocks.Length, Number(whole.Around.Correlation), Number(whole.Own.Correlation), decided, stronger, mean, fitted);
    }

    /// <summary>依統計量下結論。三個區間都是 95%：自己的選擇、對手圈、對手圈減對照組。</summary>
    public static string Judge(int pairs, int days, (double Low, double High) own, (double Low, double High) around, (double Low, double High) gap, int games, double wins)
    {
        if (pairs < MinPairs || days < MinDays) return "few";
        var error = games > 0 ? .5 / Math.Sqrt(games) : 9;
        if (games >= WinMinGames && wins + 1.96 * error < .5) return "failed";
        if (around.Low > 0 && gap.Low > 0 && own.Low > 0 && wins + error >= .5) return "passed";
        if (games >= WinMinGames && wins - 2.58 * error > .5) return "passed";
        return gap.High < FailBelow && pairs >= FailMinPairs && wins + 1.96 * error < WinBelow ? "failed" : "unsure";
    }

    static double Mean(GameRecord g) { double sum = 0; for (int k = 0; k < 10; k++) sum += g.X[k]; return sum / 10 / GameRecord.XScale; }
    static double? Number(double v) => double.IsNaN(v) ? null : v;

    static DayPairs Total(DayPairs[] days)
    {
        var total = new DayPairs();
        foreach (var d in days) { total.Own.Add(d.Own); total.Around.Add(d.Around); total.OwnControl.Add(d.OwnControl); total.AroundControl.Add(d.AroundControl); }
        return total;
    }

    /// <summary>95% 區間。算不出相關的那幾次不計；完全沒有時兩端都是 NaN，任何比較都不成立。</summary>
    static (double Low, double High) Range(List<double> values)
    {
        var sorted = values.Where(v => !double.IsNaN(v)).Order().ToArray();
        if (sorted.Length == 0) return (double.NaN, double.NaN);
        return (sorted[(int)Math.Round(.025 * (sorted.Length - 1))], sorted[(int)Math.Round(.975 * (sorted.Length - 1))]);
    }
}
