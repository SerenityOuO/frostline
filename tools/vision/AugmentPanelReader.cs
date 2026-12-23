// 把「標題橫帶的像素」變成「三、四張卡各是哪個海克斯」。
// 第一次用字高 32 讀全部；沒把握的卡再各用別的字高重讀，Windows OCR 換個大小常常就讀得到了。
namespace Frostline.Vision;

public sealed record PanelReading(AugmentMatch[] Cards, int OcrCalls, ulong[] Fingerprints)
{
    public bool AllAccepted => Cards.All(c => c.Verdict == MatchVerdict.Accepted);
}

public sealed class AugmentPanelReader(WindowsOcr ocr, AugmentNameMatcher matcher)
{
    public static readonly double[] GlyphPasses = { 32, 48, 24, 64 };

    /// <param name="bgra">標題橫帶（AugmentPanelLayout.TitleBandTop～TitleBandBottom）。</param>
    /// <param name="centers">每張卡中心在橫帶裡的橫向位置。</param>
    public async Task<PanelReading> ReadAsync(byte[] bgra, int width, int height, double[] centers, double gameHeight,
        AugmentRarity[]? rarity = null, IReadOnlySet<int>? seenBefore = null, IReadOnlySet<int>?[]? excluded = null, int maxPasses = 4)
    {
        int n = centers.Length;
        var texts = Enumerable.Range(0, n).Select(_ => new List<string>()).ToArray();
        var votes = Enumerable.Range(0, n).Select(_ => new List<AugmentMatch>()).ToArray();
        var result = new AugmentMatch[n];
        var prints = new ulong[n];
        var pending = Enumerable.Range(0, n).ToArray();
        int calls = 0;
        AugmentRarity Hint(int i) => rarity is null ? AugmentRarity.Unknown : rarity[i];
        for (int pass = 0; pass < Math.Min(maxPasses, GlyphPasses.Length) && pending.Length > 0; pass++)
        {
            StackedTitles stack = TitleStacker.Build(bgra, width * 4, width, height, pending.Select(i => centers[i]).ToArray(),
                AugmentPanelLayout.TitleHalfWidth * gameHeight, AugmentPanelLayout.GlyphWidth * gameHeight, GlyphPasses[pass]);
            if (pass == 0) for (int k = 0; k < n; k++) prints[k] = stack.Slices[k].Fingerprint;
            string[][] read = await ocr.ReadTitlesAsync(stack);
            calls++;
            for (int k = 0; k < pending.Length; k++)
            {
                int i = pending[k];
                texts[i].AddRange(read[k]);
                votes[i].Add(matcher.MatchCopies(new CardReading(read[k], Hint(i)), seenBefore, excluded?[i]));
                result[i] = AugmentNameMatcher.Combine(votes[i]);
            }
            pending = pending.Where(i => result[i].Verdict != MatchVerdict.Accepted).ToArray();
        }
        if (excluded is null)
            matcher.ResolveDuplicates(result, texts.Select((t, i) => new CardReading(t, Hint(i))).ToArray(), seenBefore);
        return new PanelReading(result, calls, prints);
    }
}
