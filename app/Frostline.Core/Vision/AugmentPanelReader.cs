namespace Frostline.Vision;

/// <summary>一張卡讀到的內容。</summary>
/// <param name="Texts">每一次、每一份讀到的字</param>
/// <param name="Rarity">從外框顏色猜的稀有度</param>
internal sealed record CardReading(AugmentMatch Match, IReadOnlyList<string> Texts, string? Rarity);

/// <summary>讀標題：先用字高 32 讀全部，沒把握的再換字高重讀。文字辨識換個大小常常就讀得到了。</summary>
internal static class AugmentPanelReader
{
    static readonly double[] GlyphHeights = [32, 48, 24, 64];

    public static async Task<CardReading[]> ReadAsync(Recognize ocr, AugmentNameMatcher matcher, IReadOnlyList<Title> titles, IReadOnlyList<string?> rarity, double h, CancellationToken ct)
    {
        var texts = titles.Select(_ => new List<string>()).ToArray();
        var passes = titles.Select(_ => new List<AugmentMatch>()).ToArray();
        int[] pending = [.. Enumerable.Range(0, titles.Count).Where(i => titles[i].Right > 0)];
        foreach (var height in GlyphHeights)
        {
            if (pending.Length == 0) break;
            ct.ThrowIfCancellationRequested();
            var stack = TitleStacker.Stack([.. pending.Select(i => titles[i])], h, height);
            var read = stack.Split(await ocr(stack.Gray, stack.Width, stack.Height));
            for (var k = 0; k < pending.Length; k++)
            {
                var i = pending[k];
                texts[i].AddRange(read[k]);
                passes[i].Add(matcher.Match(read[k], rarity[i]));
            }
            pending = [.. pending.Where(i => AugmentNameMatcher.Combine(passes[i]).Verdict != MatchVerdict.Accepted)];
        }
        return [.. titles.Select((_, i) => new CardReading(AugmentNameMatcher.Combine(passes[i]), texts[i], rarity[i]))];
    }
}
