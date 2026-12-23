using System.Text.Json;
using Frostline.Client;

namespace Frostline.Stats;

/// <summary>
/// 五個人搭不搭，用來挑「換成誰整隊會更好」。
/// 規則是 AramMeta 從真的對局算出來的：傷害偏哪一種、清線、控場、開戰、輸出、消耗、續航、前排各有多少，各種角色有幾位。再加上每位英雄自己的勝率。
/// 全部是推估，只拿來挑人：分數不是勝率，不給畫面看。只在同一條排程上用，不能同時從兩邊呼叫。
/// </summary>
public sealed class Lineup
{
    /// <summary>規則是照五個人算的，少一位就不準。</summary>
    public const int Full = 5;

    const double Worth = .04;                    // 差這麼多才叫人換。分數是勝負比的對數，在五成附近大約是 1 個百分點
    const double Sturdy = 2;                     // 前排分數到這裡才算一位前排，和 AramMeta 一樣
    const double Lopsided = .65;                 // 四位隊友的傷害這麼多都是同一種，就是缺另一種
    const int Drawn = 4000;                      // 抽這麼多隊來算平常的樣子，誤差不到 0.1 個百分點

    // 每位英雄一列：七項分數、六種角色各占幾成、每分鐘的物理、魔法、真實傷害
    internal static readonly string[] Scores = ["wave_clear", "cc", "engage", "damage", "poke", "sustain", "frontline"];
    internal static readonly string[] Roles = ["assassin", "fighter", "mage", "marksman", "support", "tank"];
    const int Wave = 0, Engage = 2, Poke = 4, Front = 6, Role = 7, Physical = 13, Magic = 14, True = 15, Width = 16;
    const int Main = 4;                          // 前四項是主要的，缺了另外扣分

    static readonly string[] Bands = ["<35% AD", "35-45% AD", "45-55% AD", "55-65% AD", ">=65% AD"], Fronts = ["0 front", "1 front", "2+ front"];
    static readonly double[] Edges = [.35, .45, .55, .65];
    /// <summary>缺什麼照這個順序說，前面還會先說傷害種類。</summary>
    static readonly string[] Spoken = ["frontline", "wave_clear", "engage", "cc", "damage", "poke", "sustain"];

    readonly Dictionary<int, int> _at = [];      // 英雄編號 → 第幾列
    readonly int[] _ids;
    readonly double[] _rows, _games, _usual;
    readonly double[] _each = new double[Role], _least = new double[Role], _short = new double[Role], _role = new double[6];
    readonly double[,] _roleBand = new double[6, 5], _frontBand = new double[3, 5], _pokeFront = new double[3, 2], _waveEngage = new double[2, 2];
    readonly double _physical, _balance, _true, _fronts;
    int[]? _crowd;

    Lineup(JsonElement rules, JsonElement champions)
    {
        var terms = rules.GetProperty("terms");
        double Term(string name) => terms.GetProperty(name).GetDouble();
        string Lack(bool lacking) => lacking ? "lack" : "ok";

        (_physical, _balance, _true, _fronts) = (Term("ad_share"), Term("ad_ap_balance"), Term("true_share"), Term("front_count"));
        double main = Term("core_lacks_count"), any = Term("all_lacks_count");
        for (var i = 0; i < Role; i++)
        {
            _least[i] = rules.GetProperty("least").GetProperty(Scores[i]).GetDouble();
            _each[i] = Term($"sum_{Scores[i]}_score") + (i == Front ? Term("front_sum") : 0);
            _short[i] = Term($"lack_{Scores[i]}_score") + any + (i < Main ? main : 0);
        }
        for (var r = 0; r < Roles.Length; r++)
        {
            _role[r] = Term("role_" + Roles[r]);
            for (var b = 0; b < Bands.Length; b++) _roleBand[r, b] = Term($"role_ad:{Bands[b]}:{Roles[r]}");
        }
        for (var f = 0; f < Fronts.Length; f++)
        {
            for (var b = 0; b < Bands.Length; b++) _frontBand[f, b] = Term($"ad_front:{Fronts[f]}:{Bands[b]}");
            for (var p = 0; p < 2; p++) _pokeFront[f, p] = Term($"poke_front:{Fronts[f]}:poke {Lack(p == 1)}");
        }
        for (var w = 0; w < 2; w++)
            for (var e = 0; e < 2; e++) _waveEngage[w, e] = Term($"wave_engage:wave {Lack(w == 1)}:engage {Lack(e == 1)}");

        List<double> rows = [], games = [];
        foreach (var hero in rules.GetProperty("champions").EnumerateObject())
        {
            if (!int.TryParse(hero.Name, out var id) || champions.At(hero.Name).Number("games") is not { } played || played <= 0 || hero.Value.GetArrayLength() != Width) continue;
            _at[id] = games.Count;
            rows.AddRange(hero.Value.EnumerateArray().Select(v => v.GetDouble()));
            games.Add(played);
        }
        if (games.Count < 2 * Full) throw new JsonException("陣容規則裡的英雄太少");
        (_ids, _rows, _games, _usual) = ([.. _at.Keys], [.. rows], [.. games], new double[games.Count]);
        Array.Fill(_usual, double.NaN);
    }

    /// <param name="summary">台服總表，格式見 docs/資料格式.md</param>
    /// <returns>沒有這份規則、或少了哪一項是 null</returns>
    public static Lineup? Read(JsonElement summary)
    {
        if (summary.At("lineup") is not { ValueKind: JsonValueKind.Object } rules) return null;
        try { return new(rules, summary.At("champions")); }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or JsonException) { Log.Warn($"台服的陣容規則讀不了，選角先只看勝率：{e.GetType().Name}"); return null; }
    }

    /// <summary>四位隊友合起來缺什麼，代號和網頁的 LACKS 一樣。有不認得的英雄就說不準，回空的。</summary>
    public IReadOnlyList<string> Lacks(IReadOnlyList<int> mates)
    {
        if (mates.Count != Full - 1 || !mates.All(_at.ContainsKey)) return [];
        var sum = new double[Width];
        foreach (var id in mates)
            for (var i = 0; i < Width; i++) sum[i] += _rows[_at[id] * Width + i];
        var physical = sum[Physical] / Math.Max(sum[Physical] + sum[Magic], 1e-9);
        return [.. physical >= Lopsided ? ["magic"] : physical <= 1 - Lopsided ? ["physical"] : (string[])[], .. Spoken.Where(s => Array.IndexOf(Scores, s) is var i && sum[i] < _least[i])];
    }

    /// <summary>每個人該換成誰。先看自己，再一次挑一位換了幫助最大的隊友，直到再換也差不多；一個人最多換一次，兩個人不會搶同一位。隊友只換成勝率不比手上低的，免得叫人換成數字更難看的。</summary>
    /// <param name="team">五個人手上的英雄，照名單的順序。自己還沒選定是 0</param>
    /// <param name="me">自己是第幾個</param>
    /// <param name="spare">可以拿的其他英雄：候補席，或還沒選定時手上的卡片</param>
    /// <param name="rate">英雄自己的勝率；沒有資料是 null，就不拿他來推薦</param>
    /// <param name="mine">要不要看自己</param>
    /// <param name="mates">要不要看隊友</param>
    /// <returns>順序和 team 一樣，不必換的是 0。有隊友還沒選定、或沒有誰的資料就比不出來，是 null</returns>
    public int[]? Better(IReadOnlyList<int> team, int me, IReadOnlyList<int> spare, Func<int, double?> rate, bool mine = true, bool mates = true)
    {
        if (team.Count != Full) return null;
        var swaps = new int[Full];
        var now = new int[Full];
        for (var i = 0; i < Full; i++)
        {
            if (i == me && team[i] == 0) { now[i] = -1; continue; }
            if (!_at.TryGetValue(team[i], out now[i]) || rate(team[i]) is null) return null;
        }
        var free = spare.Where(id => _at.ContainsKey(id) && !team.Contains(id) && rate(id) is not null).Distinct().ToList();

        if (mine)
        {
            var (gain, who) = Best(me);
            if (who != 0 && (now[me] < 0 || gain >= Worth)) Take(me, who);
        }
        while (mates && now[me] >= 0)
        {
            var (gain, seat, who) = (0.0, -1, 0);
            for (var i = 0; i < Full; i++)
                if (i != me && swaps[i] == 0 && Best(i, rate(team[i])!.Value) is var found && found.Gain > gain) (gain, seat, who) = (found.Gain, i, found.Who);
            if (gain < Worth) break;
            Take(seat, who);
        }
        return swaps;

        // 這個位子換成誰最好，比現在多幾分。還沒選定就沒有「現在」，只比誰最高。least 是他自己的勝率至少要多少
        (double Gain, int Who) Best(int seat, double least = 0)
        {
            var held = now[seat];
            var before = held < 0 ? 0 : Value(held);
            var (top, best) = (double.NegativeInfinity, 0);
            foreach (var id in free)
                if (rate(id) >= least && Value(_at[id]) is var value && value > top) (top, best) = (value, id);
            now[seat] = held;
            return (top - before, best);

            double Value(int row) { now[seat] = row; return Match(now) + Strength(row); }
        }
        void Take(int seat, int who)
        {
            (now[seat], swaps[seat]) = (_at[who], who);
            free.Remove(who);
        }
        double Strength(int row)
        {
            var own = Math.Clamp(rate(_ids[row])!.Value, .01, .99);
            return Math.Log(own / (1 - own)) - Usual(row);
        }
    }

    /// <summary>這五位搭不搭，不含英雄自己的強弱。</summary>
    double Match(ReadOnlySpan<int> team)
    {
        Span<double> sum = stackalloc double[Width];
        sum.Clear();
        var sturdy = 0;
        foreach (var who in team)
        {
            var row = _rows.AsSpan(who * Width, Width);
            for (var i = 0; i < Width; i++) sum[i] += row[i];
            if (row[Front] >= Sturdy) sturdy++;
        }
        double dealt = sum[Physical] + sum[Magic], physical = sum[Physical] / Math.Max(dealt, 1e-9);
        int band = 0, front = Math.Min(sturdy, 2);
        while (band < Edges.Length && physical >= Edges[band]) band++;

        var score = _physical * physical + _balance * (1 - Math.Abs(2 * physical - 1)) + _true * sum[True] / Math.Max(dealt + sum[True], 1e-9) + _fronts * sturdy
            + _frontBand[front, band] + _pokeFront[front, sum[Poke] < _least[Poke] ? 1 : 0] + _waveEngage[sum[Wave] < _least[Wave] ? 1 : 0, sum[Engage] < _least[Engage] ? 1 : 0];
        for (var i = 0; i < Role; i++) score += _each[i] * sum[i] + (sum[i] < _least[i] ? _short[i] : 0);
        for (var r = 0; r < _role.Length; r++) score += (_role[r] + _roleBand[r, band]) * sum[Role + r];
        return score;
    }

    /// <summary>
    /// 他和隨便四個人一隊時，平均搭不搭。有些英雄在這套規則裡天生分數就高，那已經算在他自己的勝率裡，要扣掉才不會算兩次。
    /// 隊友照出場次數抽，每次抽到的都一樣，結果才不會跳來跳去。
    /// </summary>
    double Usual(int who)
    {
        if (!double.IsNaN(_usual[who])) return _usual[who];
        var crowd = _crowd ??= Crowd();
        var team = new int[Full];
        var total = 0.0;
        for (var n = 0; n < Drawn; n++)
        {
            team[0] = who;
            // 抽到他自己就用備用的第五位
            for (int i = n * Full, seat = 1; seat < Full; i++)
                if (crowd[i] != who) team[seat++] = crowd[i];
            total += Match(team);
        }
        return _usual[who] = total / Drawn;
    }

    /// <summary>照出場次數抽出很多隊，一隊五位不重複。</summary>
    int[] Crowd()
    {
        var (random, reach, teams) = (new Random(1), new double[_games.Length], new int[Drawn * Full]);
        var all = 0.0;
        for (var i = 0; i < reach.Length; i++) reach[i] = all += _games[i];
        for (var n = 0; n < teams.Length; n++)
        {
            var team = teams.AsSpan(n / Full * Full, n % Full);
            do
            {
                var at = Array.BinarySearch(reach, random.NextDouble() * all);
                teams[n] = Math.Min(at < 0 ? ~at : at + 1, reach.Length - 1);
            } while (team.Contains(teams[n]));
        }
        return teams;
    }
}
