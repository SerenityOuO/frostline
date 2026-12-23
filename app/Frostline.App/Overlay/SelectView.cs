using System.Windows;
using System.Windows.Media;

namespace Frostline.App.Overlay;

/// <summary>
/// 選角浮窗：直接接在客戶端的畫面上，不另外開框。開局卡片上面寫 T 級、卡片底部寫勝率；候補席寫在頭像左下角和頭像下面；
/// 自己手上的英雄寫在名字上面；左邊隊友列的英雄寫在名字那一行的尾端。沒有資料的英雄什麼都不寫。
/// 該換哪一位：自己的在那一格掛上小標；隊友的平常不畫，滑鼠停在他那一列才在尾端畫出要換成誰。
/// 哪一位貼在哪裡靠陣列的順序：卡片和候補席照畫面由左到右（用真的選角核對過，見 docs/客戶端介面.md），隊友列由上到下。
/// </summary>
sealed class SelectView : GildedView
{
    // 從實拍圖量的，單位是畫面高 1080 時的像素。客戶端一定是 16:9，整張畫面就是 1920×1080
    public const double Middle = 959;
    const double CardWidth = 280, CardHeight = 452, CardTop = 268, CardStep = 324;
    const double SeatLeft = 526.5, SeatTop = 14.5, Seat = 75.5, SeatStep = 88;
    public const int Seats = 10;

    public static Rect CardAt(int index, int count) => new(Middle + (index - (count - 1) / 2.0) * CardStep - CardWidth / 2, CardTop, CardWidth, CardHeight);
    public static Rect SeatAt(int index) => new(SeatLeft + index * SeatStep, SeatTop, Seat, Seat);

    /// <summary>隊友列一人一列，整組上下置中。這是英雄名字那一行的右端；實拍圖上，中間大圓的金線從 478 開始。</summary>
    public static Point MateAt(int index, int count) => new(462, 428 + (index - (count - 1) / 2.0) * Row);
    const double Row = 120, Below = 13, Dial = 478;   // 一列多高、那一列的正中間比名字低多少、中央大圓的金線

    /// <summary>滑鼠指著由上往下第幾位隊友，都沒有是 -1。左邊整列都算，到中央大圓為止。</summary>
    public static int MateUnder(PixelRect client, PixelPoint at, int count)
    {
        double unit = client.Height / 1080.0, x = (at.X - client.Left) / unit, y = (at.Y - client.Top) / unit;
        var row = (int)Math.Floor((y - MateAt(0, count).Y - Below) / Row + .5);
        return x is >= 0 and < Dial && row >= 0 && row < count ? row : -1;
    }

    /// <summary>隊友該換成誰的頭像，圓心在那一列上下正中間、中央大圓的金線上，不會蓋到隊友的名字。</summary>
    public static Point SwapAt(int index, int count) => MateAt(index, count) + new Vector(62, Below);
    const double Face = 30;

    /// <summary>會畫到的範圍。整個選角都一樣大，候補席多一位少一位時不必改視窗大小。</summary>
    static readonly Rect Region = new(new Point(MateAt(0, 1).X - 125, 0), new Point(CardAt(2, 3).Right + 20, CardTop + CardHeight + 20));

    public enum Part { CardGlow, CardTier, CardRibbon, CardRate, SeatGlow, SeatTier, SeatRibbon, SeatRate, Mine, Mate, Swap, Stay }

    /// <summary>畫面上的一樣東西。內容相同就是同一樣，不重畫。</summary>
    /// <param name="Of">卡片總共幾張、隊友總共幾位，位置要靠它算</param>
    /// <param name="Fits">推薦他是因為最配隊友，不是單看勝率</param>
    /// <param name="Picture">隊友該換成的那一位的頭像</param>
    /// <param name="Name">隊友該換成的那一位的名字，喊給隊友聽用的</param>
    public readonly record struct Piece(Part Part, int Index = 0, int Of = 0, string? Tier = null, string? Rate = null, bool Fits = false, ImageSource? Picture = null, string? Name = null);

    /// <summary>每一樣東西自己一層，換一位英雄只重畫那幾層。</summary>
    sealed class Layer(Piece piece) : DrawingVisual
    {
        public readonly Piece Piece = piece;
        public bool Fresh = true;
        public Matrix Place;
    }

    readonly VisualCollection layers;
    IReadOnlyList<Piece> pieces = [];
    Point origin;

    public SelectView() => layers = new(this);
    protected override int VisualChildrenCount => layers.Count;
    protected override Visual GetVisualChild(int index) => layers[index];

    /// <summary>1080p 的 1 像素等於幾個實際像素。</summary>
    public double Unit { get; private set; } = 1;
    /// <summary>浮窗要開多大（螢幕實際像素）。</summary>
    public PixelRect Bounds { get; private set; }
    public override Size DesignSize => Region.Size;

    /// <summary>這個狀態要畫哪些東西。不在選角或都沒有資料就是空的。</summary>
    /// <param name="picture">英雄的頭像；還沒讀到是 null，讀到了再畫</param>
    /// <param name="pointed">滑鼠停在第幾位隊友那一列，只說他一位該換成誰；都沒有是 -1</param>
    public static IReadOnlyList<Piece> Read(LiveState state, Func<int, ImageSource?>? picture = null, int pointed = -1)
    {
        var pieces = new List<Piece>();
        if (state.Phase != GamePhase.Select) return pieces;
        var mine = state.Teams.SelectMany(t => t.Players).FirstOrDefault(p => p.Me)?.Champion;

        for (var i = 0; i < state.Cards.Count; i++)
        {
            var c = state.Cards[i];
            if (c.Best) pieces.Add(new(Part.CardGlow, i, state.Cards.Count));
            if (c.Tier is not null) pieces.Add(new(Part.CardTier, i, state.Cards.Count, c.Tier));
            if (c.Best) pieces.Add(new(Part.CardRibbon, i, state.Cards.Count, Fits: c.Fits));
            if (c.WinRate is { } rate) pieces.Add(new(Part.CardRate, i, state.Cards.Count, Rate: Percent(rate)));
        }
        for (var i = 0; i < Math.Min(state.Bench.Count, Seats); i++)
        {
            var c = state.Bench[i];
            // 只看勝率時，要真的比手上的好才標；手上的沒有資料就比不出來
            if (c.Best && (c.Fits || c.WinRate > mine?.WinRate)) pieces.Add(new(Part.SeatGlow, i));
            if (c.Tier is not null) pieces.Add(new(Part.SeatTier, i, Tier: c.Tier));
            if (c.Best && c.Fits) pieces.Add(new(Part.SeatRibbon, i));
            if (c.WinRate is { } rate) pieces.Add(new(Part.SeatRate, i, Rate: Percent(rate)));
        }
        // 還在挑卡片時不寫：客戶端可能先把點到的那張當成手上的，字會和卡片疊在一起
        if (state.Cards.Count == 0 && mine is { Tier: not null } or { WinRate: not null }) pieces.Add(new(Part.Mine, Tier: mine.Tier, Rate: mine.WinRate is { } own ? Percent(own) : null, Fits: mine.Fits));
        var mates = state.Teams.FirstOrDefault(t => t.Mine)?.Players ?? [];
        for (var i = 0; i < mates.Count; i++)
        {
            if (mates[i].Champion is ({ Tier: not null } or { WinRate: not null }) and { } c) pieces.Add(new(Part.Mate, i, mates.Count, c.Tier, c.WinRate is { } rate ? Percent(rate) : null));
            if (i != pointed || !Asks(mates[i])) continue;
            if (mates[i].Swap is not { } swap) pieces.Add(new(Part.Stay, i, mates.Count));
            else if (picture?.Invoke(swap.Id) is { } face) pieces.Add(new(Part.Swap, i, mates.Count, swap.Tier, swap.WinRate is { } won ? Percent(won) : null, Picture: face, Name: swap.Name));
        }
        return pieces;
    }

    /// <summary>左邊那一列有幾位、有沒有哪一位滑過去有話要說。沒有就不必看滑鼠。</summary>
    public static int Mates(LiveState state) => state.Phase == GamePhase.Select && state.Teams.FirstOrDefault(t => t.Mine)?.Players is { } mates && mates.Any(Asks) ? mates.Count : 0;
    static bool Asks(LivePlayer p) => !p.Me && (p.Swap is not null || p.Champion is { Fits: true });

    /// <summary>和網頁排行榜的 pct() 同一種進位，兩邊才不會差 0.1。</summary>
    static string Percent(double rate) => $"{Math.Floor(rate * 1000 + .500001) / 10:0.0}";

    public void Update(IReadOnlyList<Piece> next, bool animate = false)
    {
        if (pieces.SequenceEqual(next)) return;
        pieces = next;
        for (var i = layers.Count - 1; i >= 0; i--)
            if (!next.Contains(((Layer)layers[i]).Piece)) layers.RemoveAt(i);
        if (layers.Count == next.Count) return; // 只是少了東西

        foreach (Layer layer in layers) layer.Fresh = false;
        // 留下來的前後順序不會變，所以照著新的清單走一遍，缺的補進去就好
        for (var i = 0; i < next.Count; i++)
        {
            if (i < layers.Count && ((Layer)layers[i]).Piece == next[i]) continue;
            var layer = new Layer(next[i]);
            using (var dc = layer.RenderOpen()) Draw(dc, next[i]);
            layers.Insert(i, layer);
        }
        Reveal(animate);
        InvalidateVisual();
    }

    /// <summary>照客戶端現在的位置與大小，算出浮窗要放在哪裡。</summary>
    public void Fit(PixelRect client)
    {
        Unit = client.Height / 1080.0;
        int left = (int)Math.Floor(Region.Left * Unit), top = (int)Math.Floor(Region.Top * Unit);
        Bounds = new(client.Left + left, client.Top + top, (int)Math.Ceiling(Region.Right * Unit) - left, (int)Math.Ceiling(Region.Bottom * Unit) - top);
        origin = new(left / Unit, top / Unit);
    }

    /// <summary>內容都在各自的層裡，這裡只擺位置和濃淡；沒變的層不碰，系統就不會重畫它。</summary>
    protected override void Paint(DrawingContext dc)
    {
        foreach (Layer layer in layers)
        {
            var (card, late, rise) = Turn(layer.Piece);
            var t = layer.Fresh ? Shown(card, late) : 1;
            var place = new Matrix(Scale, 0, 0, Scale, -origin.X * Scale, ((1 - t) * rise - origin.Y) * Scale);
            layer.Opacity = t;
            if (layer.Place != place) layer.Transform = new MatrixTransform(layer.Place = place);
        }
    }

    /// <summary>出現的先後，和海克斯浮窗同一個節奏。候補席格子多，間隔排密一點。</summary>
    static (double Card, double Late, double Rise) Turn(Piece p) => p.Part switch
    {
        Part.CardGlow or Part.CardRibbon => (p.Index, 2.2, 0),
        Part.CardRate => (p.Index, 1, Rise),
        Part.CardTier => (p.Index, 0, Rise),
        Part.SeatGlow or Part.SeatRibbon => (p.Index * .25, 2.2, 0),
        Part.SeatRate => (p.Index * .25, 1, 0),
        Part.SeatTier => (p.Index * .25, 0, 0),
        Part.Mate => (p.Index * .4, 0, 0),
        Part.Swap or Part.Stay => (0, 0, 0),   // 滑過去就要看到
        _ => (0, 0, Rise),
    };

    static void Draw(DrawingContext dc, Piece p)
    {
        switch (p.Part)
        {
            case Part.CardGlow: Glow(dc, CardAt(p.Index, p.Of)); break;
            case Part.CardRibbon:
            {
                var card = CardAt(p.Index, p.Of);
                Ribbon(dc, card.X + card.Width / 2, card.Y + 2, p.Fits ? Match : "推薦", p.Fits ? 64 : 50);
                break;
            }
            case Part.CardTier:
            {
                var card = CardAt(p.Index, p.Of);
                Crest(dc, p.Tier!, 44, Metal.Of(p.Tier), card.X + card.Width / 2, card.Y - 36, card.Width * .46);
                break;
            }
            case Part.CardRate:
            {
                var card = CardAt(p.Index, p.Of);
                Figure(dc, p.Rate!, Palette.Ink, card.X + card.Width / 2, card.Bottom - 38);
                break;
            }
            case Part.SeatGlow:
            {
                var seat = SeatAt(p.Index);
                foreach (var (pen, grow) in SeatHalo) dc.DrawRoundedRectangle(null, pen, Rect.Inflate(seat, grow, grow), 2 + grow, 2 + grow);
                break;
            }
            case Part.SeatRibbon:
            {
                // 剛好和一格一樣寬，不會蓋到旁邊那兩位
                var seat = SeatAt(p.Index);
                Ribbon(dc, seat.X + seat.Width / 2, seat.Y - 1, Match, SeatStep / 2 - 1, 15.5);
                break;
            }
            case Part.SeatTier:
            {
                var seat = SeatAt(p.Index);
                dc.PushClip(new RectangleGeometry(Rect.Inflate(seat, -1.5, -1.5)));
                dc.DrawEllipse(Shade, null, new Point(seat.X + 14, seat.Bottom - 8), 48, 36);
                dc.Pop();
                Word(dc, p.Tier!, 24, Metal.Of(p.Tier), seat.X + 21, seat.Bottom - 15);
                break;
            }
            case Part.SeatRate:
            {
                var seat = SeatAt(p.Index);
                // 中間兩格底下就是倒數的數字，靠外側寫才不會疊到
                var (x, side) = p.Index switch { 4 => (seat.X - 5, Side.Left), 5 => (seat.Right + 5, Side.Right), _ => (seat.X + seat.Width / 2, Side.Center) };
                Write(dc, p.Rate + "%", Palette.NumberStrong, 17, Palette.Ink, x, seat.Bottom + 14, side);
                break;
            }
            case Part.Mine: PaintMine(dc, p); break;
            case Part.Mate:
            {
                var end = MateAt(p.Index, p.Of);
                dc.DrawEllipse(Shade, null, new Point(end.X - 46, end.Y), 62, 22);
                if (p.Tier is not null) Word(dc, p.Tier, 22, Metal.Of(p.Tier), end.X - 68, end.Y);
                if (p.Rate is not null) Write(dc, p.Rate + "%", Palette.NumberStrong, 19, Palette.Ink, end.X, end.Y, Side.Right);
                break;
            }
            case Part.Swap:
            {
                var at = SwapAt(p.Index, p.Of);
                dc.DrawEllipse(Shade, null, at + new Vector(35, 0), 115, 54);
                var x = at.X + Face + 14;
                Word(dc, p.Name ?? "", 24, Metal.Of("A"), x, at.Y - 14, Side.Left);
                if (p.Tier is not null) x += Word(dc, p.Tier, 21, Metal.Of(p.Tier), x, at.Y + 15, Side.Left) + 8;
                if (p.Rate is not null) Write(dc, p.Rate + "%", Palette.NumberStrong, 19, Palette.Ink, x, at.Y + 15);
                Chevron(dc, at.X - Face - 13, at.Y);
                dc.PushClip(new EllipseGeometry(at, Face, Face));
                dc.DrawImage(p.Picture, new Rect(at.X - Face * 1.1, at.Y - Face * 1.1, Face * 2.2, Face * 2.2)); // 原圖外圍有一圈黑邊
                dc.Pop();
                foreach (var (pen, grow) in SeatHalo) dc.DrawEllipse(null, pen, at, Face + grow, Face + grow);
                break;
            }
            case Part.Stay:
            {
                var end = MateAt(p.Index, p.Of);
                Ribbon(dc, end.X + 62, end.Y, Match, 46, 15.5);
                break;
            }
        }
    }

    /// <summary>自己手上的英雄：寫在「加成」按鈕和英雄名字中間的空白。</summary>
    static void PaintMine(DrawingContext dc, Piece p)
    {
        const double y = 672, gap = 14, tag = 46;
        double tier = p.Tier is null ? 0 : 34, rate = p.Rate is null ? 0 : Wide(p.Rate, Palette.NumberStrong, 26) + 3 + Wide("%", Palette.Number, 15);
        var left = Middle - (tier + rate + (tier > 0 && rate > 0 ? gap : 0) + (p.Fits ? gap + 2 * tag : 0)) / 2;
        dc.DrawEllipse(Shade, null, new Point(Middle, y), p.Fits ? 170 : 110, 21);
        if (p.Fits) Ribbon(dc, 2 * Middle - left - tag, y, Match, tag, 15.5);
        if (p.Tier is not null) Word(dc, p.Tier, 30, Metal.Of(p.Tier), left + tier / 2, y);
        if (p.Rate is null) return;
        var at = tier > 0 ? left + tier + gap : left;
        at += Write(dc, p.Rate, Palette.NumberStrong, 26, Palette.Ink, at, y);
        Write(dc, "%", Palette.Number, 15, Palette.Ink, at + 3, y + 4);
    }

    /// <summary>指向右邊的金色箭頭，x 是尖端。</summary>
    static void Chevron(DrawingContext dc, double x, double y)
    {
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(x - 8, y - 9), false, false);
            g.PolyLineTo([new(x, y), new(x - 8, y + 9)], true, true);
        }
        shape.Freeze();
        dc.DrawGeometry(null, ChevronEdge, shape);
        dc.DrawGeometry(null, ChevronLine, shape);
    }

    const string Match = "最配隊友";
    static readonly Pen ChevronEdge = Frozen(Palette.Solid("#C0080B10"), 7), ChevronLine = Frozen(Palette.Solid("#FFE0A0"), 3);
    static readonly (Pen, double)[] SeatHalo = [.. new (string Color, double Width, double Grow)[] { ("#20FFD98A", 9, 3), ("#46FFE0A0", 5, 1.5), ("#FFFFEBC0", 2, 0) }
        .Select(h => (Frozen(Palette.Solid(h.Color), h.Width), h.Grow))];
}
