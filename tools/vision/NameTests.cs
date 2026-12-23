using System.Text.Json;

namespace Frostline.Vision;

public static class NameTests
{
    public static void Names(Context ctx)
    {
        var m = new AugmentNameMatcher(ctx.Augments);
        Console.WriteLine($"海克斯 {m.Count} 個，正規化後撞名 {m.CollidingNames().Count()} 組");
        foreach (var g in m.CollidingNames()) Console.WriteLine("  撞名：" + string.Join("／", g.Select(e => $"{e.Name}({e.Id})")));
        // 正規化不可以把名單裡的兩個字誤合成一個字
        foreach (var a in ctx.Augments)
            if (AugmentNameMatcher.Normalize(a.Name).Length < a.Name.Count(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.OtherLetter))
                Console.WriteLine($"  注意：{a.Name} 正規化後變短：{AugmentNameMatcher.Normalize(a.Name)}");
        var list = ctx.Augments;
        var pairs = new List<(double, AugmentEntry, AugmentEntry)>();
        for (int i = 0; i < list.Count; i++)
            for (int j = i + 1; j < list.Count; j++)
            {
                double s = AugmentNameMatcher.Similarity(AugmentNameMatcher.Normalize(list[i].Name), AugmentNameMatcher.Normalize(list[j].Name));
                if (s >= 0.6) pairs.Add((s, list[i], list[j]));
            }
        Console.WriteLine($"相似度 0.6 以上的名稱組：{pairs.Count}");
        foreach (var (s, a, b) in pairs.OrderByDescending(p => p.Item1)) Console.WriteLine($"  {s:F2}  {a.Name}[{a.Rarity}]  {b.Name}[{b.Rarity}]");
    }

    /// <summary>不是海克斯的文字，有多少會被當成海克斯。</summary>
    public static void Noise(Context ctx)
    {
        var m = new AugmentNameMatcher(ctx.Augments);
        var real = ctx.Augments.Select(a => AugmentNameMatcher.Normalize(a.Name)).ToHashSet();
        var groups = new Dictionary<string, IEnumerable<string>>
        {
            ["英雄"] = AugmentData.AllNames(Path.Combine(ctx.Data, "res-champions.json")),
            ["道具"] = AugmentData.AllNames(Path.Combine(ctx.Data, "res-items.json")),
            ["技能"] = AugmentData.AllNames(Path.Combine(ctx.Data, "res-champion-skills.json")),
            ["介面"] = new[] { "輔助", "傷害", "韌性", "速度", "一般", "隊友", "任務線", "全新！", "升級！+3", "在離開基地後無法購買", "回到基地並不會回復生命", "勝利", "失敗", "商店", "推薦", "擊殺", "助攻", "金幣", "重新整理", "符文術士" },
        };
        foreach (var (name, texts) in groups)
        {
            var t = texts.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var same = t.Where(x => real.Contains(AugmentNameMatcher.Normalize(x))).ToList();
            var rest = t.Except(same).ToList();
            var res = rest.Select(x => m.Match(x)).ToList();
            var wrong = res.Where(r => r.Verdict == MatchVerdict.Accepted).ToList();
            var maybe = res.Where(r => r.Verdict == MatchVerdict.Uncertain).ToList();
            Console.WriteLine($"{name}：{rest.Count} 個，誤認 {wrong.Count}（{100.0 * wrong.Count / Math.Max(1, rest.Count):F2}%），要求重讀 {maybe.Count}；本來就同名的 {same.Count} 個：{string.Join("、", same.Take(12))}");
            foreach (var w in wrong) Console.WriteLine($"    {w.RawText} → {w.Augment!.Name}（{w.Score:F2}，領先 {w.Margin:F2}）");
        }
        // 名單少一個海克斯時（新版本剛上、資料還沒更新），會不會硬塞成別的
        int bad = 0; var badList = new List<string>();
        foreach (var a in ctx.Augments)
        {
            var mm = new AugmentNameMatcher(ctx.Augments.Where(x => x.Id != a.Id));
            var r = mm.Match(a.Name);
            if (r.Verdict == MatchVerdict.Accepted) { bad++; badList.Add($"{a.Name}→{r.Augment!.Name}"); }
        }
        Console.WriteLine($"把每個海克斯輪流從名單拿掉：{bad}/{ctx.Augments.Count} 會被誤認成別的：{string.Join("、", badList)}");
    }

    public static int Cases(Context ctx, string path)
    {
        var m = new AugmentNameMatcher(ctx.Augments);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        int fail = 0, n = 0;
        foreach (var c in doc.RootElement.GetProperty("single").EnumerateArray())
        {
            string text = c.GetProperty("text").GetString()!;
            string expect = c.GetProperty("expect").GetString()!;   // 名稱；「?」＝要重讀；空字串＝不是海克斯
            var hint = c.TryGetProperty("rarity", out var h) ? Enum.Parse<AugmentRarity>(h.GetString()!) : AugmentRarity.Unknown;
            var r = m.Match(text, hint);
            string got = r.Verdict switch { MatchVerdict.Accepted => r.Augment!.Name, MatchVerdict.Uncertain => "?", _ => "" };
            n++;
            if (got != expect) { fail++; Console.WriteLine($"不符：「{text}」預期「{expect}」得到「{got}」（{r.Augment?.Name} {r.Score:F2} 領先 {r.Margin:F2}）"); }
        }
        foreach (var c in doc.RootElement.GetProperty("panel").EnumerateArray())
        {
            var cards = c.GetProperty("texts").EnumerateArray().Select(x => new CardReading(x.GetString()!)).ToArray();
            var expect = c.GetProperty("expect").EnumerateArray().Select(x => x.GetString()!).ToArray();
            var got = m.MatchPanel(cards).Select(r => r.Verdict switch { MatchVerdict.Accepted => r.Augment!.Name, MatchVerdict.Uncertain => "?", _ => "" }).ToArray();
            n++;
            if (!got.SequenceEqual(expect)) { fail++; Console.WriteLine($"不符：[{string.Join("、", cards.Select(x => x.Texts[0]))}] 預期 [{string.Join("、", expect)}] 得到 [{string.Join("、", got)}]"); }
        }
        Console.WriteLine($"固定測試 {n - fail}/{n} 通過");
        return fail == 0 ? 0 : 1;
    }
}
