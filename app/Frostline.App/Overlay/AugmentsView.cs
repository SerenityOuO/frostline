using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Frostline.App.Overlay;

/// <summary>
/// 海克斯浮窗：不另外開框，直接接在遊戲的卡片上。卡片上緣外面寫評級和是哪個流派的牌，下緣的空白處寫勝率變化和走各流派的勝率，推薦的那張外框發亮。
/// 卡片中間的圖示、名稱、說明都不碰。每張卡的標籤各自一塊，卡片收起來、被蓋住、正在重抽時，只有那一塊跟著淡掉。
/// </summary>
sealed class AugmentsView : OverlayView
{
    // 占遊戲畫面高度的比例，見 docs/海克斯辨識.md 第 8 節。畫面高度由卡片寬度反推，視窗大小不必另外問
    const double Card = .296, Above = .070, Around = .016;
    /// <summary>標籤淡出、淡入要多久，和遊戲收起、打開面板差不多快。</summary>
    public static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(120);
    /// <summary>第一次出現時三張依序浮現，總共多久。選牌的時候在等它，不能像選角那邊慢慢來。</summary>
    const double Arrive = 350;

    readonly VisualCollection labels;
    IReadOnlyList<LiveOffer> offers = [];
    bool numbers, words;
    int kinds;
    string? style;

    public AugmentsView() => labels = new(this);
    IEnumerable<Label> Labels => labels.Cast<Label>();

    /// <summary>標籤都淡掉了，視窗可以藏起來。</summary>
    public event Action? Vanished;

    /// <summary>1080p 的 1 像素等於幾個實際像素。</summary>
    public double Unit { get; private set; } = 1;
    /// <summary>浮窗要開多大（螢幕實際像素）。</summary>
    public PixelRect Bounds { get; private set; }
    public override Size DesignSize => new(Bounds.Width / Unit, Bounds.Height / Unit);

    /// <param name="next">沒有牌了就給空的：標籤都淡掉，但樣子留著，同一組再出現時才能馬上淡回來</param>
    /// <param name="nowStyle">現在推的是哪個流派</param>
    /// <param name="kindsInAll">這位英雄的牌一共分成幾派，才知道哪些是每一派都合的；0 是不知道</param>
    public void Update(IReadOnlyList<LiveOffer> next, bool showNumbers, bool showWords, bool animate = false, string? nowStyle = null, int kindsInAll = 0)
    {
        if (offers.SequenceEqual(next) && (numbers, words, style, kinds) == (showNumbers, showWords, nowStyle, kindsInAll)) return;
        (offers, numbers, words, style, kinds) = (next, showNumbers, showWords, nowStyle, kindsInAll);
        if (next.Count > 0) Place(next, animate);
        else foreach (var label in Labels) label.Show(false, animate);
        HideIfGone();
    }

    void Place(IReadOnlyList<LiveOffer> next, bool animate)
    {
        Unit = next[0].Width / Card / 1080;
        var areas = next.Select(Area).ToList();
        int left = (int)areas.Min(r => r.Left), top = (int)areas.Min(r => r.Top);
        Bounds = new(left, top, (int)Math.Ceiling(areas.Max(r => r.Right)) - left, (int)Math.Ceiling(areas.Max(r => r.Bottom)) - top);

        foreach (var gone in Labels.Where(l => !next.Any(l.IsFor)).ToList()) labels.Remove(gone);
        var turn = 0;
        foreach (var o in next)
        {
            var label = Labels.FirstOrDefault(l => l.IsFor(o));
            if (label is null) labels.Add(label = new(o, turn++, HideIfGone));
            label.Update(o, new((o.Left - left) / Unit, (o.Top - top) / Unit, o.Width / Unit, o.Height / Unit), numbers, words, style, kinds);
            label.Show(o.Here, animate);
        }
        InvalidateMeasure();
    }

    void HideIfGone() { if (Labels.All(l => l.Gone)) Vanished?.Invoke(); }

    /// <summary>一張卡片會畫到的範圍（螢幕實際像素）：卡片本身，加上面的評級和四周的光。</summary>
    public static Rect Area(LiveOffer o)
    {
        var screen = o.Width / Card;
        return new(o.Left - Around * screen, o.Top - Above * screen, o.Width + 2 * Around * screen, o.Height + (Above + Around) * screen);
    }

    protected override int VisualChildrenCount => labels.Count;
    protected override Visual GetVisualChild(int index) => labels[index];
    protected override Size MeasureOverride(Size room)
    {
        foreach (var label in Labels) label.Measure(room);
        return base.MeasureOverride(room);
    }
    protected override Size ArrangeOverride(Size room)
    {
        foreach (var label in Labels) { label.Scale = Scale; label.Arrange(new(room)); }
        return room;
    }
    /// <summary>內容都在各自的標籤裡。</summary>
    protected override void Paint(DrawingContext dc) { }

    /// <summary>一張卡的標籤。第一次出現時依序浮現，之後跟著卡片很快地淡出、淡入。</summary>
    sealed class Label : GildedView
    {
        readonly int turn;          // 一起出現的由左到右第幾張，決定浮現的先後
        readonly Action faded;
        LiveOffer offer;
        Rect card;
        bool numbers, words, here, met;
        int kinds;
        string? style;

        public Label(LiveOffer first, int turn, Action faded) => (offer, this.turn, this.faded, Opacity) = (first, turn, faded, 0);
        public override Size DesignSize => card.Size;

        public bool Gone => !here && Opacity <= 0;

        /// <summary>是不是同一張卡：同一個海克斯、在同一個位置。一組裡可能有兩張一樣的。</summary>
        public bool IsFor(LiveOffer o) => o.Id == offer.Id && Math.Abs(o.Left - offer.Left) < o.Width / 2;

        public void Update(LiveOffer next, Rect card, bool numbers, bool words, string? style, int kinds)
        {
            next = next with { Here = true };   // 看不看得到只影響濃淡，不必重畫
            if ((offer, this.card, this.numbers, this.words, this.style, this.kinds) == (next, card, numbers, words, style, kinds)) return;
            (offer, this.card, this.numbers, this.words, this.style, this.kinds) = (next, card, numbers, words, style, kinds);
            InvalidateVisual();
        }

        public void Show(bool now, bool animate)
        {
            if (now == here) return;
            here = now;
            var first = now && !met;
            met |= now;
            if (first || !animate)
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = now ? 1 : 0;
                Reveal(first && animate, Arrive, 60);
                return;
            }
            var fade = new DoubleAnimation(now ? 1 : 0, Fade);   // 不給起點，就從現在的濃淡開始：淡到一半又打開會直接折返
            Timeline.SetDesiredFrameRate(fade, 60);
            if (!now) fade.Completed += (_, _) => faded();
            BeginAnimation(OpacityProperty, fade);
        }

        protected override void Paint(DrawingContext dc)
        {
            if (offer.Best) Step(dc, 2.2, 0, () => Glow(dc, card));
            Step(dc, 0, Rise, () => Header(dc));
            if (offer.Best) Step(dc, 2.2, 0, () => Ribbon(dc, card.X + card.Width / 2, card.Y + 2));
            if (numbers) Step(dc, 1, Rise, () => Footer(dc));
        }

        /// <summary>依序浮現。停下來之後就直接畫，不留透明圖層。</summary>
        void Step(DrawingContext dc, double late, double rise, Action paint)
        {
            var t = Shown(turn, late);
            if (t >= 1) { paint(); return; }
            if (t <= 0) return;
            dc.PushTransform(new TranslateTransform(0, (1 - t) * rise));
            dc.PushOpacity(t);
            paint();
            dc.Pop();
            dc.Pop();
        }

        void Header(DrawingContext dc)
        {
            double x = card.X + card.Width / 2, y = card.Y - 41;
            dc.DrawEllipse(Shade, null, new Point(x, y), card.Width * .5, Above * 1080 - 41);   // 剛好到浮窗的上緣，再高會被切平
            var name = Tiers.Name(offer.Tier, words);
            // 每一派都合的是通用；三派裡只合兩派的，兩派都寫。只有一種出法的英雄每張都一樣，寫了等於沒寫
            var fits = offer.Styles.Where(s => s.Fits).Select(s => s.Name).ToList();
            var kind = kinds == 1 ? "" : kinds > 1 && fits.Count >= kinds ? "通用" : string.Join('·', fits);
            Crest(dc, name, name.Length switch { 1 => 50, 2 => 40, _ => 36 }, Metal.Of(offer.Tier), x, y, card.Width * .46, kind);
        }

        /// <summary>
        /// 勝率變化和走各流派的勝率，只寫一行、貼著卡片下緣。說明長的海克斯會一路寫到很下面（實機看過四行的），
        /// 所以上面不放分隔線，也不分兩行。
        /// </summary>
        void Footer(DrawingContext dc)
        {
            double x = card.X + card.Width / 2, y = card.Bottom - 62;
            // 台服（AramMeta）的數字不畫在這裡：他們要求旁邊要有可以點的來源連結，而浮窗滑鼠會穿過去，點不到
            if (offer.Gain is not { } gain) { Write(dc, offer.Id > 0 ? "沒有資料" : "沒認出來", Palette.Body, 16, Palette.Ink2, x, y, Side.Center); return; }
            var points = Math.Round(gain * 100, 1);
            var (change, ink) = ($"{(points > 0 ? "+" : points < 0 ? "−" : "±")}{Math.Abs(points):0.0}", points >= 0 ? Up : Down);
            // 這張是哪一派的牌就排第一，好幾派都是就先放現在推的。第二個留給現在推的，已經放了才輪到別派
            var ranked = offer.Styles.OrderByDescending(s => s.Fits).ThenByDescending(s => s.Key == style).ThenByDescending(s => s.Rate).ToList();
            var styles = ranked.Take(1).Concat(ranked.Skip(1).OrderByDescending(s => s.Key == style)).Take(2)
                .Select(s => (s.Name, s.Fits, Rate: $"{s.Rate * 100:0.0}", Long: Wide(s.Name, Palette.Strong, 16) + 5 + Wide($"{s.Rate * 100:0.0}", Palette.NumberStrong, 18))).ToList();

            // 遊戲的卡片裡面還有一圈往內縮 32 的框，下緣兩角是斜的，再留一點空才不會貼到
            const double size = 26, beside = 10, apart = 10, edge = 38;
            double number = Wide(change, Palette.NumberStrong, size), first = number + 2 + Wide("%", Palette.Number, 14);
            double Whole() => first + (styles.Count == 0 ? 0 : 2 * beside + 1 + styles.Sum(s => s.Long) + (styles.Count - 1) * apart);
            if (styles.Count > 1 && Whole() > card.Width - 2 * edge) styles.RemoveAt(1);
            x -= Whole() / 2;
            Write(dc, change, Palette.NumberStrong, size, ink, x, y);
            Write(dc, "%", Palette.Number, 14, ink, x + number + 2, y + 4);
            if (styles.Count == 0) return;
            x += first + beside;
            dc.DrawRectangle(Rule, null, new Rect(Math.Round(x), y - 10, 1, 20));
            x += 1 + beside;
            foreach (var (name, fits, rate, wide) in styles)
            {
                Write(dc, name, Palette.Strong, 16, fits ? Metal.Of("A").Line : Palette.Ink2, x, y);
                Write(dc, rate, Palette.NumberStrong, 18, fits ? Palette.Ink : Palette.Ink2, x + wide, y, Side.Right);
                x += wide + apart;
            }
        }

        static readonly Brush Up = Palette.Solid("#8FD8F0"), Down = Palette.Solid("#EE9A78"), Rule = Palette.Solid("#38E9EEF3");
    }
}
