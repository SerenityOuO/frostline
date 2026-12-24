using System.Text.Json;

namespace Frostline.Stats;

/// <summary>看這場走的是哪一派，回流派代號。還沒有三件成品、分不出來是 null。</summary>
/// <param name="bought">每次看到的新裝備是一批，照時間排；同一批不分先後</param>
public delegate string? StyleOf(IReadOnlyList<IReadOnlyList<int>> bought);

/// <summary>一件裝備像哪幾派的。後面兩個只說有沒有物攻、魔攻。</summary>
[Flags]
enum Lean { None = 0, Crit = 1, Lethality = 2, OnHit = 4, Magic = 8, Tank = 16, Bruiser = 32, Utility = 64, Ad = 128, Ap = 256 }

/// <summary>
/// 看最早完成的三件是哪一派。來源替核心三件標的流派只看裝備、不看英雄，這裡是照它標好的 382 組推回來的規則：380 組一樣，照場數算 99.98%。
/// 只看有哪幾種數值，不寫死編號，出了新裝備也認得。
/// </summary>
static class CoreStyle
{
    const int Core = 3;
    static readonly (Lean Kind, string Key)[] Pairs = [(Lean.Crit, "crit"), (Lean.Lethality, "lethality"), (Lean.OnHit, "on_hit"), (Lean.Magic, "ap"), (Lean.Tank, "tank")];

    /// <param name="stats">說明裡列出來的數值：小圖示、文字</param>
    public static Lean Of(IReadOnlyList<(string Icon, string Text)> stats, bool onHit)
    {
        bool Has(string kind) => stats.Any(s => s.Icon.Contains($"/scale{kind}-"));
        bool Any(params ReadOnlySpan<string> kinds) { foreach (var kind in kinds) if (Has(kind)) return true; return false; }

        var (ad, ap, crit) = (Has("ad"), Has("ap"), Has("crit"));
        var lean = (ad ? Lean.Ad : 0) | (ap ? Lean.Ap : 0) | (crit ? Lean.Crit : 0);
        if (stats.Any(s => s.Icon.Contains("/scaleapen-") && (!crit || !s.Text.Contains('%')))) lean |= Lean.Lethality;   // 多明尼克的問候那種穿透百分比的算暴擊裝
        if (onHit && Has("as") && (ap || !Has("health"))) lean |= Lean.OnHit;
        if (!ad && Any("manaregen", "healshield")) lean |= Lean.Utility;
        if (ap && !ad && !crit) lean |= Lean.Magic;
        if (!ad && !ap && !crit && !Has("as") && !lean.HasFlag(Lean.Utility)) lean |= Lean.Tank;
        if (ad && !lean.HasFlag(Lean.OnHit) && (Any("health", "armor", "mr", "sv") || Has("ah") && !Any("apen", "crit", "mana"))) lean |= Lean.Bruiser;
        return lean;
    }

    /// <summary>三件合起來是哪一派：兩件同類就是那一派，不然有一件戰士裝就是戰士，再不然看物攻多還是魔攻多。</summary>
    public static string? Of(IReadOnlyList<Lean> three)
    {
        int Count(Lean kind) => three.Count(i => i.HasFlag(kind));
        if (Count(Lean.Utility) >= 2) return "utility";
        if (Count(Lean.Magic) == Core) return "ap";
        if (Pairs.FirstOrDefault(p => Count(p.Kind) >= 2).Key is { } pair) return pair;
        if (Count(Lean.Bruiser) > 0) return "bruiser";
        var (ad, ap) = (Count(Lean.Ad), three.Count(i => i.HasFlag(Lean.Ap) && !i.HasFlag(Lean.Utility)));
        return ad > ap ? "ad" : ap > ad ? "ap" : ad > 0 ? "hybrid" : null;
    }

    /// <summary>
    /// 照買到的先後找最早完成的三件。還沒有三件是 null；同一批看到的分不出誰先誰後，怎麼挑都同一派才算數，不然也是 null。
    /// 湊滿之前出現表上沒有的裝備時，不知道它算不算一件，也是 null。
    /// </summary>
    /// <param name="bought">每次看到的新裝備是一批，照時間排</param>
    public static string? Of(IEnumerable<IEnumerable<int>> bought, IReadOnlyDictionary<int, ItemInfo> shop)
    {
        List<Lean> core = [];
        var seen = new HashSet<int>();
        foreach (var batch in bought)
        {
            List<Lean> done = [];
            foreach (var id in batch)
            {
                if (!shop.TryGetValue(id, out var item) && !shop.TryGetValue(id % 10000, out item)) return null;
                if (item is { Final: true, Boots: false } && (item.Sold || item.Before != 0) && seen.Add(item.Before != 0 ? item.Before : id % 10000)) done.Add(item.Lean);   // 進化前後算同一件
            }
            if (core.Count + done.Count > Core) return Pick(done, Core - core.Count).Select(some => Of([.. core, .. some])).Distinct().ToList() is [var only] ? only : null;
            core.AddRange(done);
            if (core.Count == Core) return Of(core);
        }
        return null;
    }

    static IEnumerable<Lean[]> Pick(List<Lean> from, int count, int start = 0)
    {
        if (count == 0) { yield return []; yield break; }
        for (var i = start; i <= from.Count - count; i++)
            foreach (var rest in Pick(from, count - 1, i + 1)) yield return [from[i], .. rest];
    }
}
