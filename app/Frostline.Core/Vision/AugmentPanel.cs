namespace Frostline.Vision;

/// <summary>
/// 開過的選擇畫面：每張卡讀到什麼、現在看不看得到。收起來也留著，再打開時不必重讀。
/// 卡片不透明，停好之後標題正中間那條線一個像素都不會變。拿它和讀字的時候比：筆劃的起落還在，就還是同一張；
/// 每一張都變淡，就是整個面板在收。不必做文字辨識。門檻都來自實錄，見 docs/海克斯辨識.md。
/// </summary>
internal sealed class AugmentPanel(double[] centers, TimeProvider time)
{
    /// <summary>筆劃的起落這麼像才是同一張。滑鼠移上去的金光、剛開始淡的時候都在 0.95 以上；不同的名稱最高 0.81，刷新的特效是 0。</summary>
    const double Alike = 0.9;
    /// <summary>差這麼少就是沒變，停好時是 0。每一張都超過，就是整個面板開始淡了。</summary>
    const double Same = 0.02;
    /// <summary>和上一次看差這麼少才算停住，可以讀字。</summary>
    const double Still = 0.005;
    /// <summary>收起來之後，差縮回 Near 以內、比最遠的時候近了 Return，才算又打開了。淡出途中才不會誤判。</summary>
    const double Near = 0.3, Return = 0.05;
    /// <summary>
    /// 三張一起變暗，也可能只是畫面的亮度在變（HDR、特效），不是在收。暗了又自己亮回來，就把 Same 放寬到比那次再多 Room，之後同樣的起伏不再跟著閃；
    /// 停在比較暗的樣子不動這麼久，就當作它現在就長這樣。真的收起來會一路淡過 Shallow，也不會停在半路。
    /// </summary>
    const double Room = 0.05, Shallow = 0.5;
    static readonly TimeSpan Settled = TimeSpan.FromSeconds(0.4);
    /// <summary>外框剩這麼多以下是被蓋住了；打開時每一張都到 Opened 才算，標籤才會一起出現、不會浮在空的地方。</summary>
    const double Covered = 0.5, Opened = 0.65;
    /// <summary>外框旁邊的卡片內側有多暗。實錄最多 22，別的視窗從 43 起。</summary>
    const double Dark = 35;
    /// <summary>探測線認得出面板時，外框有這麼亮就算在。金框 192、銀框約 102，只和上一組比，暗的那種會被當成蓋住了。</summary>
    const double Bare = 60;
    /// <summary>上一次看是這麼久以內，才能拿來判斷有沒有停住。</summary>
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(0.25);
    /// <summary>樣子沒變也再試一次：認不出來的隔 3 秒；沒有字的可能只是標題不在預期的高度，要快一點整塊重找。</summary>
    static readonly TimeSpan RereadEvery = TimeSpan.FromSeconds(3), FindEvery = TimeSpan.FromSeconds(0.5);

    public sealed class Card
    {
        /// <summary>最近一次認出來的。</summary>
        public AugmentMatch? Match;
        internal CardReading Reading = new(AugmentNameMatcher.Combine([]), [], null);   // 認出 Match 的那一次讀到的
        // 標題那條線：認出 Match 的時候、讀了卻認不出來的時候、這一次、上一次
        internal byte[]? Mark, Odd, Line, Before;
        internal double[] Edges = [0, 0], Bright = [0, 0];   // 左右外框多亮：這一次、認出 Match 的時候。每張的顏色可能不同，要跟自己比
        /// <summary>外框是原本的幾成亮，兩邊取暗的。</summary>
        internal double Lit => Math.Min(Edges[0] / Math.Max(Bright[0], 1), Edges[1] / Math.Max(Bright[1], 1));
        internal bool Framed => Lit >= Covered;
        internal bool Kept;                     // 還是認出來的那一張
        internal string Text = "";             // 最近一次讀到的字，認不認得出來都記
        internal bool Inked;                    // 最近一次讀的時候那裡有沒有字
        internal long ReadAt;
        internal bool Moving => Difference(Line, Before) > Still;
        /// <summary>現在這個樣子讀過了，有字但認不出來。</summary>
        internal bool Refused => Inked && Difference(Line, Odd) <= Same;
    }

    readonly Card[] cards = [.. centers.Select(_ => new Card())];
    bool away = true;               // 整個面板都淡掉了，或正在淡掉
    bool open;                      // 探測線這一次認得出面板
    double least, most = 1;         // 看得到時最像的一次、看不到時最不像的一次
    double slack = Same;            // 比最像的時候差多少才算在收
    long? steady;                   // 從什麼時候開始，變暗了但一直停著不動
    double shift;                   // 標題比預期的位置低多少（單位 H），那條線要跟著挪
    long? lookedAt;

    public IReadOnlyList<Card> Cards => cards;
    public double[] Centers => centers;
    /// <summary>還有外框好好的：面板還在，只是被蓋住或正在重抽。遊戲畫面偶爾也有一塊像外框的，所以要兩根。</summary>
    public bool Standing { get; private set; }
    /// <summary>上一次看就在剛才，比得出卡片有沒有在動。</summary>
    public bool Watched { get; private set; }
    /// <summary>外框一組都沒有，標題就不可能在，不必看。</summary>
    public bool MayHaveTitles => cards.Any(Rimmed);
    /// <summary>有卡片換了，還沒停好或還沒出現字：等一下就能讀。</summary>
    public bool Waiting => cards.Any(c => Rimmed(c) && !c.Kept && !c.Refused);
    /// <summary>認得任何一張。</summary>
    public bool Known => cards.Any(c => c.Mark is not null);
    /// <summary>發現亮度自己在起伏，放寬了幾次。</summary>
    public int Eased { get; private set; }
    /// <summary>上一次報出去的時候，有卡片看得到。</summary>
    public bool Told { get; set; }

    /// <summary>這裡有一張卡：外框和認得的那張一樣亮；或面板確定開著，只是換成比較暗的稀有度。</summary>
    bool Rimmed(Card c) => c.Framed || open && Math.Min(c.Edges[0], c.Edges[1]) >= Bare;
    public bool IsHere(Card c) => !away && c.Framed && c.Kept;
    public bool AnyHere => cards.Any(IsHere);
    /// <summary>面板好好地開著，卻有卡片沒有標籤：是哪幾張、為什麼。都有就是 null。只寫進紀錄檔，查「標籤不見了」用。</summary>
    public string? Missing()
    {
        if (!open || cards.All(IsHere)) return null;
        string Why(Card c) => !c.Kept ? c.Refused ? $"認不出來（讀到「{c.Text}」）" : "還沒讀到字" : !c.Framed ? $"外框只剩 {c.Lit:0.00}" : "當成正在收";
        return string.Join('、', cards.Select((c, i) => (c, i)).Where(x => !IsHere(x.c)).Select(x => $"第 {x.i + 1} 張{Why(x.c)}"));
    }
    /// <summary>這張要不要報出去。重抽中的先留著舊的，確定換成別的才拿掉，另外兩張的推薦才不會跳來跳去。</summary>
    public bool Knows(Card c) => c.Mark is not null && (away || c.Kept || !c.Refused);

    /// <summary>卡片的位置是固定的，只有張數不同、或大部分的卡都不在原位，才是另一個面板；單獨一張偏了多半是特效。</summary>
    public bool Fits(double[] other, double tolerance) =>
        other.Length == centers.Length && other.Zip(centers, (a, b) => Math.Abs(a - b)).Order().ElementAt(centers.Length / 2) <= tolerance;

    /// <summary>標題那條線在遊戲畫面的第幾列。</summary>
    public int TitleRow(double h) => (int)Math.Round((AugmentPanelLayout.TitleLine + shift) * h);

    /// <summary>看探測線：哪幾張的外框還在。</summary>
    /// <param name="left">這條線從遊戲畫面的哪個橫向位置開始</param>
    /// <param name="open">這條線認不認得出面板</param>
    public void LookAtFrames(Band line, int left, double h, bool open)
    {
        this.open = open;
        var good = 0;
        foreach (var (card, center) in cards.Zip(centers))
            for (var side = 0; side < 2; side++)
            {
                double Luma(double near, double far)
                {
                    var (b, g, r) = side == 0 ? line.Mean(center - far * h - left, center - near * h - left) : line.Mean(center + near * h - left, center + far * h - left);
                    return b * 0.114 + g * 0.587 + r * 0.299;
                }
                card.Edges[side] = Luma(AugmentPanelLayout.FrameFrom, AugmentPanelLayout.FrameTo);
                // 光是亮不算，旁邊還要像卡片那麼暗
                if (card.Bright[side] > 0 && card.Edges[side] >= card.Bright[side] * Opened && Luma(AugmentPanelLayout.BesideFrom, AugmentPanelLayout.BesideTo) <= Dark) good++;
            }
        Standing = good >= 2;
    }

    /// <summary>看標題那條線：哪幾張還是讀過的那一張。</summary>
    /// <param name="line">外框都不見、沒有去看的時候是 null</param>
    public void LookAtTitles(Band? line, int left, double h)
    {
        var now = time.GetTimestamp();
        Watched = lookedAt is { } at && time.GetElapsedTime(at, now) <= Fresh;
        lookedAt = now;
        foreach (var (card, center) in cards.Zip(centers)) (card.Before, card.Line) = (Watched ? card.Line : null, line is { } band ? Title(band, left, center, h) : null);
        Judge();
    }

    /// <summary>該讀哪幾張：不是認得的樣子，而且停住了。同一個樣子讀過卻認不出來的，隔久一點再試。</summary>
    public int[] Due() => [.. Enumerable.Range(0, cards.Length).Where(i => cards[i] is { Kept: false, Moving: false } c && Rimmed(c)
        && (Difference(c.Line, c.Odd) > Same || time.GetElapsedTime(c.ReadAt) >= (c.Inked ? RereadEvery : FindEvery)))];

    /// <summary>要讀字時卡片已經停好，位置以現在探測到的為準。認得任何一張之後就不再動，那條線才比得起來。</summary>
    public void Settle(double[] now) { if (!Known) centers = now; }

    /// <summary>記下剛讀到的。回報有沒有認得任何一張。</summary>
    /// <param name="tall">讀的時候截的那一塊，從遊戲畫面的 (left, top) 開始</param>
    public bool Learn(int[] which, CardReading[] read, Title[] titles, AugmentNameMatcher matcher, double shift, Band tall, int left, int top, double h)
    {
        this.shift = shift;
        var line = tall.Rows(TitleRow(h) - top, AugmentPanelProbe.Rows);
        CardReading[] readings = [.. cards.Select(c => c.Reading)];
        foreach (var (i, reading, title) in which.Zip(read, titles))
        {
            readings[i] = reading;
            (cards[i].Line, cards[i].Inked, cards[i].ReadAt, cards[i].Text) = (Title(line, left, centers[i], h), title.Right > 0, time.GetTimestamp(), reading.Match.Text);
        }
        // 兩張讀成同一個時要一起看，所以整組重新比過
        var matches = matcher.ResolveDuplicates(readings);
        for (var i = 0; i < cards.Length; i++)
        {
            var (card, fresh) = (cards[i], which.Contains(i));
            if (matches[i].Verdict == MatchVerdict.Accepted)
            {
                (card.Match, card.Reading) = (matches[i], readings[i]);
                if (fresh) (card.Mark, card.Odd, card.Bright) = (card.Line, null, [.. card.Edges]);
            }
            else if (fresh) card.Odd = card.Line;   // 多半是被別的視窗蓋住。原本的樣子留著，露出來就能馬上認回
            else (card.Mark, card.Odd) = (null, card.Mark ?? card.Odd);   // 和剛讀到的撞名，又沒有更像的
        }
        Judge();
        return Known;
    }

    /// <summary>
    /// 每一張的標題都變淡了，才是整個面板在收，這樣剛開始淡就看得出來。
    /// 單獨一張變了是它自己的事，要連筆劃都不像了才算，另外兩張不受影響。
    /// </summary>
    void Judge()
    {
        foreach (var c in cards) c.Kept = Likeness(c.Line, c.Mark) >= Alike;
        var closest = cards.Min(c => Difference(c.Line, c.Mark));
        // 外框亮得比標題慢，要等它；被別的視窗蓋住外框的那幾張不等
        var lit = cards.Any(c => c.Lit >= Opened) && cards.All(c => !c.Framed || c.Lit >= Opened);
        var back = closest <= Same || closest <= Near && closest <= most - Return && lit;
        // 面板好好地開著、每一張都還是原來的字，只是暗了一點而且不動了
        var still = away && open && cards.All(c => c.Kept && c.Lit >= Opened && !c.Moving);
        steady = still ? steady ?? time.GetTimestamp() : null;
        if (away && (back || steady is { } since && time.GetElapsedTime(since) >= Settled))
        {
            if (Math.Max(most, closest) <= Shallow && Math.Max(most, closest) + Room > slack) (slack, Eased) = (Math.Max(most, closest) + Room, Eased + 1);
            (away, least, steady) = (false, closest, null);
        }
        else if (!away && closest > least + slack) (away, most) = (true, closest);
        (least, most) = (Math.Min(least, closest), Math.Max(most, closest));
    }

    static byte[] Title(Band line, int left, double center, double h)
    {
        var half = AugmentPanelLayout.TitleLineHalf * h;
        return line.Columns((int)Math.Round(center - half) - left, (int)(half * 2));
    }

    /// <summary>筆劃的起落有多像，1 是一樣。整片變亮變暗都不影響，換了字就接近 0。</summary>
    static double Likeness(byte[]? now, byte[]? then)
    {
        if (now is null || then is null) return 0;
        double both = 0, ours = 0, theirs = 0;
        for (var i = 1; i < then.Length; i++)
        {
            double x = now[i] - now[i - 1], y = then[i] - then[i - 1];
            (both, ours, theirs) = (both + x * y, ours + x * x, theirs + y * y);
        }
        return both / Math.Sqrt(ours * theirs + 1);
    }

    /// <summary>每個點平均差多少。0 是一模一樣；有字和沒字大約差 0.7，換成遊戲畫面會到 1 以上。</summary>
    static double Difference(byte[]? now, byte[]? then)
    {
        if (now is null || then is null) return 1;
        long off = 0, sum = 0;
        for (var i = 0; i < then.Length; i++) (off, sum) = (off + Math.Abs(now[i] - then[i]), sum + then[i]);
        return (double)off / Math.Max(sum, 20L * then.Length);   // 還沒有字的時候整條都是暗的，不要把一點雜訊放大
    }
}
