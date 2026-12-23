// 把 OCR 讀到的卡片標題對回海克斯（增幅裝置）清單。
// 這個檔案不依賴 OCR、畫面或 UI，可以整份搬進主程式。
using System.Globalization;
using System.Text;

namespace Frostline.Vision;

public enum AugmentRarity { Unknown = 0, Silver = 1, Gold = 2, Prismatic = 3 }

/// <summary>一筆海克斯：編號、遊戲內繁中名稱、資料來源標的稀有度。</summary>
public sealed record AugmentEntry(int Id, string Name, AugmentRarity Rarity);

public enum MatchVerdict
{
    /// <summary>不像任何海克斯（可能是別的文字，或名單沒收錄的新海克斯）。</summary>
    None = 0,
    /// <summary>有最像的候選，但把握不夠：請重讀一次，不要直接顯示。</summary>
    Uncertain = 1,
    /// <summary>可以直接採用。</summary>
    Accepted = 2,
}

public readonly record struct MatchCandidate(AugmentEntry Augment, double Score);

public sealed record AugmentMatch(
    string RawText,
    string Normalized,
    MatchVerdict Verdict,
    AugmentEntry? Augment,
    double Score,
    double Margin,
    IReadOnlyList<MatchCandidate> Top)
{
    /// <summary>
    /// 真：和候選名稱的差別只是「漏讀了幾個字、形近字、夾到花紋」。
    /// 假：至少有一個字被讀成完全不相干的字，可能是名單沒收錄的新海克斯（例如「大絕覺醒」與「大地覺醒」）。
    /// </summary>
    public bool OnlyMissing { get; init; }

    public bool IsExact => Augment is not null && Score >= AugmentNameMatcher.ExactScore;
}

/// <summary>
/// 一張卡讀到的內容。Texts 是同一個標題的幾份獨立讀法（標題圖重複貼了幾次），任何一份讀對就好。
/// RarityHint 是從外框顏色猜的稀有度，只用來加減一點分數。
/// </summary>
public readonly record struct CardReading(IReadOnlyList<string> Texts, AugmentRarity RarityHint = AugmentRarity.Unknown)
{
    public CardReading(string text, AugmentRarity rarityHint = AugmentRarity.Unknown) : this(new[] { text }, rarityHint) { }
}

public sealed class AugmentNameMatcher
{
    // ---- 門檻（依 docs/海克斯辨識.md 的測試結果訂的，改動前請重跑 tools/vision）----

    /// <summary>正規化後視為完全相同（只差標點、破折號、已知異體字）。</summary>
    public const double ExactScore = 0.97;
    /// <summary>四個字以上的名稱，至少要這麼像才採用（四個字錯一個是 0.75）。</summary>
    public const double AcceptScore = 0.70;
    /// <summary>三個字的名稱，錯一個字是 0.667，要另外看領先差距。</summary>
    public const double AcceptScoreThreeChars = 0.66;
    /// <summary>兩個字的名稱：錯一個字只有 0.5，只接受完全相同或已知形近字。</summary>
    public const double AcceptScoreTwoChars = 0.80;
    /// <summary>第一名至少要領先第二名這麼多。</summary>
    public const double AcceptMargin = 0.12;
    public const double AcceptMarginThreeChars = 0.20;
    /// <summary>低於這個分數就當作不是海克斯，不必重讀。</summary>
    public const double UncertainScore = 0.45;

    // 稀有度與「本局已出現過」都只是輕推一下。真實截圖裡同一個海克斯會以不同稀有度出現，
    // 同一畫面也真的出現過兩張一樣的，所以不能拿來直接排除。
    private const double RarityBonus = 0.03;
    private const double SeenPenalty = 0.04;

    private const char Dash = '―';
    private const int MemoCapacity = 512;

    private readonly AugmentEntry[] _entries;
    private readonly string[] _keys;
    private readonly Dictionary<string, List<int>> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, AugmentRarity), AugmentMatch> _memo = new();

    public AugmentNameMatcher(IEnumerable<AugmentEntry> entries)
    {
        _entries = entries.ToArray();
        _keys = new string[_entries.Length];
        for (int i = 0; i < _entries.Length; i++)
        {
            string key = Normalize(_entries[i].Name);
            _keys[i] = key;
            if (!_byKey.TryGetValue(key, out var list)) _byKey[key] = list = new List<int>(1);
            list.Add(i);
        }
    }

    public int Count => _entries.Length;

    /// <summary>正規化後會撞名的組（目前的繁中名單沒有；有的話要靠圖示區分）。</summary>
    public IEnumerable<IReadOnlyList<AugmentEntry>> CollidingNames() =>
        _byKey.Values.Where(v => v.Count > 1).Select(v => (IReadOnlyList<AugmentEntry>)v.Select(i => _entries[i]).ToArray());

    // ---- 正規化 ----------------------------------------------------------------

    /// <summary>統一全半形與異體字，去掉空白和標點；各種橫線留成同一個符號（可能是「一」被認錯）。</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string nfkc = text.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(nfkc.Length);
        foreach (char ch in nfkc)
        {
            if (char.IsWhiteSpace(ch)) continue;
            if (IsDash(ch)) { sb.Append(Dash); continue; }
            var cat = char.GetUnicodeCategory(ch);
            if (cat is UnicodeCategory.OtherPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
                or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.ConnectorPunctuation
                or UnicodeCategory.MathSymbol or UnicodeCategory.OtherSymbol or UnicodeCategory.ModifierSymbol
                or UnicodeCategory.CurrencySymbol or UnicodeCategory.Control or UnicodeCategory.Format)
                continue;
            char c = char.ToLowerInvariant(ch);
            if (OcrConfusables.Fold.TryGetValue(c, out char folded)) c = folded;
            // 「忄瞿」→「懼」：左右拆開的字合回來
            if (sb.Length > 0 && OcrConfusables.TryCompose(sb[^1], c, out char whole)) sb[^1] = whole;
            else sb.Append(c);
        }
        string s = sb.ToString();
        // 新的海克斯標題左上方有「全新！」小字，偶爾會和標題讀在一起
        if (s.Length > 3 && s.StartsWith("全新", StringComparison.Ordinal)) s = s[2..];
        return s.Trim(Dash);
    }

    private static bool IsDash(char c) =>
        c is '-' or '‐' or '‑' or '‒' or '–' or '—' or '―' or '−' or 'ー' or '─' or '━' or '﹣' or '-' or 'ㄧ' or '〡' or '_' or '~' or '~';

    // ---- 相似度 ----------------------------------------------------------------

    /// <summary>加權編輯距離換成 0~1 的相似度。形近字的替換、橫線與雜訊的增減都比較便宜。</summary>
    public static double Similarity(string read, string name)
    {
        if (read.Length == 0 || name.Length == 0) return 0;
        if (read == name) return 1;
        int n = read.Length, m = name.Length;
        if (n > 24) return 0;
        Span<double> prev = stackalloc double[m + 1];
        Span<double> cur = stackalloc double[m + 1];
        prev[0] = 0;
        for (int j = 1; j <= m; j++) prev[j] = prev[j - 1] + GapCost(name[j - 1]);
        for (int i = 1; i <= n; i++)
        {
            cur[0] = prev[0] + GapCost(read[i - 1]);
            for (int j = 1; j <= m; j++)
            {
                double sub = prev[j - 1] + SubstituteCost(read[i - 1], name[j - 1]);
                double del = prev[j] + GapCost(read[i - 1]);
                double ins = cur[j - 1] + GapCost(name[j - 1]);
                cur[j] = Math.Min(sub, Math.Min(del, ins));
            }
            Span<double> t = prev; prev = cur; cur = t;
        }
        return Math.Max(0, 1 - prev[m] / Math.Max(n, m));
    }

    private static double GapCost(char c)
    {
        if (c == Dash) return 0.10;
        if (c < 128) return 0.50;                 // 名單裡沒有英數字，多半是花紋被讀成字
        if (OcrConfusables.IsStrokeNoise(c)) return 0.50;
        return 1;
    }

    private static double SubstituteCost(char a, char b)
    {
        if (a == b) return 0;
        if ((a == Dash && b == '一') || (a == '一' && b == Dash)) return 0.05;
        if (OcrConfusables.AreSimilar(a, b)) return 0.35;
        return 1;
    }

    // ---- 配對 ------------------------------------------------------------------

    /// <param name="seenBefore">這局已經出現過的海克斯（遊戲規則是之後不再出現），只稍微扣分。</param>
    /// <param name="excluded">完全不考慮的海克斯。</param>
    public AugmentMatch Match(string? text, AugmentRarity rarityHint = AugmentRarity.Unknown, IReadOnlySet<int>? seenBefore = null, IReadOnlySet<int>? excluded = null)
    {
        string raw = text ?? "";
        string key = Normalize(raw);
        bool cacheable = (seenBefore is null || seenBefore.Count == 0) && excluded is null;
        if (cacheable && _memo.TryGetValue((key, rarityHint), out var hit)) return hit with { RawText = raw };
        AugmentMatch result = MatchCore(raw, key, rarityHint, seenBefore, excluded);
        if (cacheable)
        {
            if (_memo.Count >= MemoCapacity) _memo.Clear();
            _memo[(key, rarityHint)] = result;
        }
        return result;
    }

    /// <summary>
    /// 同一個標題的幾份讀法合起來判斷：先看各份自己的結果，取把握最高的；
    /// 兩份都有把握卻指向不同海克斯時，除非其中一份完全吻合，否則要求重讀。
    /// </summary>
    public AugmentMatch MatchCopies(CardReading card, IReadOnlySet<int>? seenBefore = null, IReadOnlySet<int>? excluded = null)
    {
        AugmentMatch? best = null;
        bool conflict = false;
        foreach (string text in card.Texts)
        {
            AugmentMatch m = Match(text, card.RarityHint, seenBefore, excluded);
            if (best is null) { best = m; continue; }
            if (best.Verdict == MatchVerdict.Accepted && m.Verdict == MatchVerdict.Accepted && best.Augment!.Id != m.Augment!.Id)
                conflict = best.IsExact == m.IsExact;
            if (m.Verdict > best.Verdict || (m.Verdict == best.Verdict && m.Score > best.Score)) best = m;
        }
        if (best is null) return Match("");
        return conflict ? best with { Verdict = MatchVerdict.Uncertain } : best;
    }

    private AugmentMatch MatchCore(string raw, string key, AugmentRarity hint, IReadOnlySet<int>? seen, IReadOnlySet<int>? excluded)
    {
        if (key.Length == 0) return new AugmentMatch(raw, key, MatchVerdict.None, null, 0, 0, Array.Empty<MatchCandidate>());

        // 前三名：排序用「微調後的分數」，對外回報與門檻用原始分數
        Span<int> bestIdx = stackalloc int[3];
        Span<double> bestAdj = stackalloc double[3];
        Span<double> bestRaw = stackalloc double[3];
        bestIdx.Fill(-1);
        bestAdj.Fill(-1);
        for (int i = 0; i < _entries.Length; i++)
        {
            AugmentEntry e = _entries[i];
            if (excluded is not null && excluded.Contains(e.Id)) continue;
            string name = _keys[i];
            // 長度差太多就不用算
            if (Math.Abs(name.Length - key.Length) > Math.Max(name.Length, key.Length) * 0.6 + 0.5) continue;
            double s = Similarity(key, name);
            if (s <= 0) continue;
            double adj = s;
            if (hint != AugmentRarity.Unknown && e.Rarity == hint) adj += RarityBonus;
            if (seen is not null && seen.Contains(e.Id)) adj -= SeenPenalty;
            for (int k = 0; k < 3; k++)
            {
                if (adj <= bestAdj[k]) continue;
                for (int q = 2; q > k; q--) { bestAdj[q] = bestAdj[q - 1]; bestIdx[q] = bestIdx[q - 1]; bestRaw[q] = bestRaw[q - 1]; }
                bestAdj[k] = adj; bestIdx[k] = i; bestRaw[k] = s;
                break;
            }
        }
        if (bestIdx[0] < 0) return new AugmentMatch(raw, key, MatchVerdict.None, null, 0, 0, Array.Empty<MatchCandidate>());

        var top = new List<MatchCandidate>(3);
        for (int k = 0; k < 3; k++) if (bestIdx[k] >= 0) top.Add(new MatchCandidate(_entries[bestIdx[k]], Math.Round(bestRaw[k], 3)));
        double score = bestRaw[0];
        double margin = bestIdx[1] >= 0 ? bestAdj[0] - bestAdj[1] : bestAdj[0];
        int len = _keys[bestIdx[0]].Length;
        bool onlyMissing = IsOnlyMissing(key, _keys[bestIdx[0]]);
        MatchVerdict verdict = Judge(score, margin, len);
        // 有字被讀成不相干的字：一次不算數，要換字高重讀（見 Combine）
        if (verdict == MatchVerdict.Accepted && !onlyMissing) verdict = MatchVerdict.Uncertain;
        return new AugmentMatch(raw, key, verdict, verdict == MatchVerdict.None ? null : _entries[bestIdx[0]],
            Math.Round(score, 3), Math.Round(margin, 3), top) { OnlyMissing = onlyMissing };
    }

    /// <summary>讀到的字是不是都能依序在名稱裡找到（相同或形近），多出來的只有花紋雜訊。</summary>
    private static bool IsOnlyMissing(string read, string name)
    {
        int j = 0;
        foreach (char c in read)
        {
            int k = j;
            while (k < name.Length && SubstituteCost(c, name[k]) >= 1) k++;
            if (k < name.Length) { j = k + 1; continue; }
            if (GapCost(c) >= 1) return false;
        }
        return true;
    }

    /// <summary>不同字高各讀一次時，允許的最低分數與領先差距。</summary>
    public const double AgreeScore = 0.50, AgreeMargin = 0.20;

    /// <summary>
    /// 同一張卡用不同字高讀了幾次，合起來判斷。
    /// 原則：「讀錯」會隨字高改變，「名單沒有這個名稱」則每次都讀成一樣。
    /// 所以幾次讀到的字不一樣、卻都指向同一個海克斯，才採用；每次都讀成同一串不在名單裡的字，就維持沒把握。
    /// </summary>
    public static AugmentMatch Combine(IReadOnlyList<AugmentMatch> passes)
    {
        AugmentMatch best = passes[0];
        foreach (var v in passes) if (v.Verdict > best.Verdict || (v.Verdict == best.Verdict && v.Score > best.Score)) best = v;
        if (best.Verdict != MatchVerdict.Uncertain) return best;
        var agree = passes.Where(v => v.Augment?.Id == best.Augment!.Id && v.Score >= AgreeScore && v.Margin >= AgreeMargin).ToArray();
        return agree.Select(v => v.Normalized).Distinct().Count() >= 2 ? best with { Verdict = MatchVerdict.Accepted } : best;
    }

    private static MatchVerdict Judge(double score, double margin, int nameLength)
    {
        if (score >= ExactScore) return margin >= 0.02 ? MatchVerdict.Accepted : MatchVerdict.Uncertain;
        double need = nameLength <= 2 ? AcceptScoreTwoChars : nameLength == 3 ? AcceptScoreThreeChars : AcceptScore;
        double gap = nameLength <= 3 ? AcceptMarginThreeChars : AcceptMargin;
        if (score >= need && margin >= gap) return MatchVerdict.Accepted;
        return score >= UncertainScore ? MatchVerdict.Uncertain : MatchVerdict.None;
    }

    /// <summary>一次配對整個選擇畫面（三或四張，由左到右）。</summary>
    public AugmentMatch[] MatchPanel(IReadOnlyList<CardReading> cards, IReadOnlySet<int>? seenBefore = null)
    {
        var result = new AugmentMatch[cards.Count];
        for (int i = 0; i < cards.Count; i++) result[i] = MatchCopies(cards[i], seenBefore);
        ResolveDuplicates(result, cards, seenBefore);
        return result;
    }

    /// <summary>
    /// 同一畫面出現兩張一樣的海克斯時：兩張都讀得很清楚就保留（台服公開截圖真的有）；
    /// 其中一張只是「有點像」，就排除那個海克斯再配一次，找不到更好的就標成要重讀。
    /// </summary>
    public void ResolveDuplicates(AugmentMatch[] result, IReadOnlyList<CardReading> cards, IReadOnlySet<int>? seenBefore = null)
    {
        for (int i = 0; i < result.Length; i++)
        {
            if (result[i].Augment is null || result[i].IsExact) continue;
            var taken = new HashSet<int>();
            for (int j = 0; j < result.Length; j++)
                if (j != i && result[j].Augment is { } other && (result[j].IsExact || result[j].Score > result[i].Score || (result[j].Score == result[i].Score && j < i)))
                    taken.Add(other.Id);
            if (!taken.Contains(result[i].Augment!.Id)) continue;
            AugmentMatch second = MatchCopies(cards[i], seenBefore, taken);
            result[i] = second.Verdict == MatchVerdict.Accepted ? second : result[i] with { Verdict = MatchVerdict.Uncertain };
        }
    }
}
