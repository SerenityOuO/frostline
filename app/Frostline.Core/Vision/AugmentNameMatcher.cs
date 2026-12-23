using System.Globalization;
using System.Text;

namespace Frostline.Vision;

internal enum MatchVerdict
{
    /// <summary>不像任何海克斯（別的文字，或名單沒收錄的新海克斯）。</summary>
    None,
    /// <summary>有最像的，但把握不夠：要重讀，不可以顯示。</summary>
    Uncertain,
    Accepted,
}

/// <param name="Text">正規化之後的讀法</param>
/// <param name="Margin">領先第二名多少</param>
internal sealed record AugmentMatch(string Text, MatchVerdict Verdict, AugmentInfo? Augment, double Score, double Margin)
{
    public bool IsExact => Augment is not null && Score >= AugmentNameMatcher.ExactScore;
}

/// <summary>把讀到的標題對回海克斯名單。門檻的由來與測試結果見 docs/海克斯辨識.md 第 7 節，改動前要重跑 tools/vision。</summary>
internal sealed class AugmentNameMatcher
{
    /// <summary>正規化後視為完全相同（只差標點、破折號、已知異體字）。</summary>
    public const double ExactScore = 0.97;
    /// <summary>低於這個分數就當作不是海克斯。</summary>
    const double UncertainScore = 0.45;
    /// <summary>不同字高讀到不同的字、卻指向同一個海克斯時，允許的最低分數與領先差距。</summary>
    const double AgreeScore = 0.50, AgreeMargin = 0.20;
    /// <summary>真實截圖裡同一個海克斯會出現在不同顏色的外框，所以稀有度只輕推一下，不能拿來排除。</summary>
    const double RarityBonus = 0.03;
    const char Dash = '―';

    readonly AugmentInfo[] entries;
    readonly string[] names;

    public AugmentNameMatcher(IEnumerable<AugmentInfo> known)
    {
        entries = [.. known];
        names = [.. entries.Select(e => Normalize(e.Name))];
    }

    public bool IsFor(IReadOnlyDictionary<int, AugmentInfo> known) => known.Values.SequenceEqual(entries);

    // ───────────────────────── 正規化 ─────────────────────────

    /// <summary>統一全半形與異體字，去掉空白和標點；各種橫線留成同一個符號，因為可能是「一」被認錯。</summary>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormKC))
        {
            if (IsDash(ch)) { sb.Append(Dash); continue; }
            if (char.IsWhiteSpace(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch) || char.IsControl(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.Format) continue;
            var c = char.ToLowerInvariant(ch);
            if (OcrConfusables.Fold.TryGetValue(c, out var folded)) c = folded;
            // 「忄瞿」→「懼」：左右拆開的字合回來
            if (sb.Length > 0 && OcrConfusables.TryCompose(sb[^1], c, out var whole)) sb[^1] = whole;
            else sb.Append(c);
        }
        var s = sb.ToString();
        // 新的海克斯左上方有「全新！」小字，偶爾會和標題讀在一起
        if (s.Length > 3 && s.StartsWith("全新", StringComparison.Ordinal)) s = s[2..];
        return s.Trim(Dash);
    }

    // 「ㄧ」是注音、「〡」是蘇州碼子，都是文字辨識會拿來代替橫線或「一」的字
    static bool IsDash(char c) => c is '-' or '‐' or '‒' or '–' or '—' or '―' or '−' or 'ー' or '─' or '━' or 'ㄧ' or '〡' or '_' or '~';

    // ───────────────────────── 相似度 ─────────────────────────

    /// <summary>加權編輯距離換成 0～1。形近字的替換、橫線與雜訊的增減都比較便宜。</summary>
    static double Similarity(string read, string name)
    {
        if (read == name) return 1;
        int n = read.Length, m = name.Length;
        if (m == 0 || n > 24) return 0;
        Span<double> before = stackalloc double[m + 1], now = stackalloc double[m + 1];
        for (var j = 1; j <= m; j++) before[j] = before[j - 1] + GapCost(name[j - 1]);
        for (var i = 1; i <= n; i++)
        {
            var extra = GapCost(read[i - 1]);
            now[0] = before[0] + extra;
            for (var j = 1; j <= m; j++)
                now[j] = Math.Min(before[j - 1] + SwapCost(read[i - 1], name[j - 1]), Math.Min(before[j] + extra, now[j - 1] + GapCost(name[j - 1])));
            var t = before; before = now; now = t;
        }
        return Math.Max(0, 1 - before[m] / Math.Max(n, m));
    }

    static double GapCost(char c) =>
        c == Dash ? 0.10
        : c < 128 || OcrConfusables.IsStrokeNoise(c) ? 0.50   // 名單裡沒有英數字，多半是花紋被讀成字
        : 1;

    static double SwapCost(char a, char b) =>
        a == b ? 0
        : (a, b) is (Dash, '一') or ('一', Dash) ? 0.05
        : OcrConfusables.AreSimilar(a, b) ? 0.35
        : 1;

    /// <summary>
    /// 真：差別只是漏讀了幾個字、形近字、夾到花紋。
    /// 假：至少有一個字變成完全不相干的字，可能是名單沒收錄的新海克斯（例如「大絕覺醒」與「大地覺醒」）。
    /// </summary>
    static bool OnlyMissing(string read, string name)
    {
        var from = 0;
        foreach (var c in read)
        {
            var at = from;
            while (at < name.Length && SwapCost(c, name[at]) >= 1) at++;
            if (at < name.Length) from = at + 1;
            else if (GapCost(c) >= 1) return false;
        }
        return true;
    }

    // ───────────────────────── 配對 ─────────────────────────

    /// <summary>
    /// 同一個標題的幾份讀法合起來判斷：取把握最高的；
    /// 兩份都有把握卻指向不同海克斯時，除非只有其中一份完全吻合，否則要求重讀。
    /// </summary>
    public AugmentMatch Match(IEnumerable<string> copies, string? rarity = null, IReadOnlySet<int>? excluded = null)
    {
        var best = Nothing;
        var conflict = false;
        foreach (var text in copies.Distinct())
        {
            var next = MatchOne(Normalize(text), rarity, excluded);
            if (best.Verdict == MatchVerdict.Accepted && next.Verdict == MatchVerdict.Accepted && best.Augment!.Id != next.Augment!.Id)
                conflict = best.IsExact == next.IsExact;
            if (Better(next, best)) best = next;
        }
        return conflict ? best with { Verdict = MatchVerdict.Uncertain } : best;
    }

    static readonly AugmentMatch Nothing = new("", MatchVerdict.None, null, 0, 0);
    static bool Better(AugmentMatch a, AugmentMatch b) => a.Verdict > b.Verdict || a.Verdict == b.Verdict && a.Score > b.Score;

    AugmentMatch MatchOne(string text, string? rarity, IReadOnlySet<int>? excluded)
    {
        if (text.Length == 0) return Nothing;
        var first = -1;
        double score = 0, lead = 0, second = 0;   // 比名次用加過分的，門檻用原始分數
        for (var i = 0; i < entries.Length; i++)
        {
            var name = names[i];
            if (excluded?.Contains(entries[i].Id) == true) continue;
            if (Math.Abs(name.Length - text.Length) > Math.Max(name.Length, text.Length) * 0.6 + 0.5) continue;
            var raw = Similarity(text, name);
            if (raw <= 0) continue;
            var ranked = raw + (entries[i].Rarity == rarity ? RarityBonus : 0);
            if (ranked > lead) (first, score, lead, second) = (i, raw, ranked, lead);
            else if (ranked > second) second = ranked;
        }
        if (first < 0) return Nothing with { Text = text };

        var margin = lead - second;
        var verdict = Judge(score, margin, names[first].Length);
        // 有字被讀成不相干的字：一次不算數，要換字高重讀（見 Combine）
        if (verdict == MatchVerdict.Accepted && !OnlyMissing(text, names[first])) verdict = MatchVerdict.Uncertain;
        return new(text, verdict, verdict == MatchVerdict.None ? null : entries[first], Math.Round(score, 3), Math.Round(margin, 3));
    }

    /// <summary>名稱越短，錯一個字的影響越大，所以要求越嚴。</summary>
    static MatchVerdict Judge(double score, double margin, int length)
    {
        var (enough, ahead) = score >= ExactScore ? (ExactScore, 0.02) : length switch { <= 2 => (0.80, 0.20), 3 => (0.66, 0.20), _ => (0.70, 0.12) };
        if (score >= enough && margin >= ahead) return MatchVerdict.Accepted;
        return score >= UncertainScore ? MatchVerdict.Uncertain : MatchVerdict.None;
    }

    /// <summary>
    /// 同一張卡用不同字高讀了幾次，合起來判斷。「讀錯」會隨字高改變，「名單沒有這個名稱」則每次都讀成一樣。
    /// 所以幾次讀到的字不一樣、卻都指向同一個海克斯，才採用；每次都讀成同一串不在名單裡的字，就維持沒把握。
    /// </summary>
    public static AugmentMatch Combine(IReadOnlyList<AugmentMatch> passes)
    {
        var best = Nothing;
        foreach (var next in passes) if (Better(next, best)) best = next;
        if (best.Verdict != MatchVerdict.Uncertain) return best;
        var ways = passes.Where(p => p.Augment?.Id == best.Augment!.Id && p.Score >= AgreeScore && p.Margin >= AgreeMargin).Select(p => p.Text).Distinct().Count();
        return ways >= 2 ? best with { Verdict = MatchVerdict.Accepted } : best;
    }

    /// <summary>
    /// 同一畫面出現兩張一樣的海克斯時：讀得完全一致的就保留（台服真的會出現）；
    /// 只是「有點像」的那張，排除那個海克斯再配一次，找不到更好的就當作沒把握。
    /// </summary>
    public AugmentMatch[] ResolveDuplicates(IReadOnlyList<CardReading> cards)
    {
        AugmentMatch[] result = [.. cards.Select(c => c.Match)];
        for (var i = 0; i < result.Length; i++)
        {
            if (result[i] is not { Augment: { } mine, IsExact: false }) continue;
            HashSet<int> taken = [];
            for (var j = 0; j < result.Length; j++)
                if (j != i && result[j].Augment is { } other && (result[j].IsExact || result[j].Score > result[i].Score || result[j].Score == result[i].Score && j < i))
                    taken.Add(other.Id);
            if (!taken.Contains(mine.Id)) continue;
            var second = Match(cards[i].Texts, cards[i].Rarity, taken);
            result[i] = second.Verdict == MatchVerdict.Accepted ? second : result[i] with { Verdict = MatchVerdict.Uncertain };
        }
        return result;
    }
}
