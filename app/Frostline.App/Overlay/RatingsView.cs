using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Frostline.App.Overlay;

/// <summary>隱藏分浮窗：十個人分兩隊，共用一條基準線（全場平均），每人一個點。</summary>
sealed class RatingsView : OverlayView
{
    public const double Span = 400; // 線的左右各代表幾分，和網頁的對局頁一樣
    const double Wide = 484, Pad = 16, Top = 44, TeamHead = 28, RowHeight = 37, TeamGap = 8, Foot = 34;
    const double Face = 14, Crop = 15.5; // 原圖四角是圓的，放大一點裁掉
    const double Middle = 302, Half = 104, Right = Wide - Pad;
    static readonly TimeSpan Glide = TimeSpan.FromMilliseconds(420);
    static readonly KeySpline Ease = (KeySpline)new KeySpline(.2, .8, .2, 1).GetAsFrozen(); // 和網頁的 --ease 同一條曲線

    /// <summary>一列要畫的東西。相同就不重畫。Recent 是最近的勝負，W 贏 L 輸，只有收起分數時才畫。</summary>
    readonly record struct Shown(string Name, string Score, string Note, string Recent, int Champion, int? Party, bool PartySure, bool Me, bool Dim, double Value, double Error, bool Rated);
    sealed class Row
    {
        public Shown Now;
        public (double Value, double Error, double Alpha) From, To, At;
    }

    readonly Portraits portraits;
    readonly DrawingVisual dots = new(); // 會動的只有點，獨立一層：滑動時不必重畫文字與頭像
    readonly Dictionary<string, Row> rows = [];
    IReadOnlyList<LiveTeam> teams = [];
    string axis = "", verdict = "", trust = "";
    long started;
    bool moving;

    public RatingsView(Portraits portraits)
    {
        this.portraits = portraits;
        AddVisualChild(dots);
        portraits.Loaded += InvalidateVisual;
        Unloaded += (_, _) => { portraits.Loaded -= InvalidateVisual; Settle(); };
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => dots;

    /// <summary>快速鍵被別的程式占用時，不要寫一個按了沒用的提示。</summary>
    public bool HasHotKey { get; init; } = true;

    public override Size DesignSize => new(Wide, Top + teams.Sum(t => TeamHead + t.Players.Count * RowHeight) + (teams.Count - 1) * TeamGap + (verdict == "" ? 12 : Foot));

    public void Update(LiveState state, bool animate)
    {
        var scores = state.Teams.SelectMany(t => t.Players).Where(p => p.Rating is not null).Select(p => p.Rating!.Score).ToList();
        var average = scores.Count > 0 ? scores.Average() : 0;
        var whose = state.Teams.Count > 1 ? "全場平均" : "我方平均"; // 剛開始載入時只知道自己這隊
        var title = state.Trust == "failed" ? "檢驗沒過，先把分數收起來" : scores.Count > 0 ? $"{whose} {average:0}" : whose;
        var compared = Compare(state.Teams);
        var changed = (axis, verdict, trust) != (title, compared, state.Trust) || !teams.Select(Head).SequenceEqual(state.Teams.Select(Head));
        (axis, verdict, trust, teams) = (title, compared, state.Trust, state.Teams);

        var keys = teams.SelectMany(t => t.Players).Select(p => p.Key).ToHashSet();
        foreach (var gone in rows.Keys.Where(k => !keys.Contains(k)).ToList()) { rows.Remove(gone); changed = true; }

        var glide = false;
        foreach (var p in teams.SelectMany(t => t.Players))
        {
            var shown = Describe(p, average);
            if (!rows.TryGetValue(p.Key, out var row)) rows[p.Key] = row = new();
            else if (row.Now == shown) continue;
            changed = true;
            row.Now = shown;
            var to = (shown.Value, shown.Error, shown.Rated ? 1.0 : 0);
            if (to != row.To) { row.To = to; glide = true; }
        }
        if (!changed) return;
        if (glide)
        {
            foreach (var row in rows.Values) row.From = row.At;
            started = Stopwatch.GetTimestamp();
            if (!animate) foreach (var row in rows.Values) row.At = row.To;
            else if (!moving) { moving = true; CompositionTarget.Rendering += OnFrame; }
        }
        InvalidateMeasure();
        InvalidateVisual();
    }

    static (string?, bool, int, int) Head(LiveTeam t) => (t.Side, t.Mine, t.Players.Count, (int)Math.Round(t.Rating?.Score ?? 0));

    static Shown Describe(LivePlayer p, double average)
    {
        var r = p.Rating;
        // 只有名單明說隱藏的人才寫「已隱藏」；名字還沒查到的先留空，由英雄頭像辨認
        var name = p.Hidden ? "已隱藏的玩家" : p.Name ?? "";
        var recent = p.RatingState == "off" && p.Record is { } record ? string.Concat(record.Recent.Select(w => w == 1 ? 'W' : 'L')) : "";
        return new(name, r is null ? "" : $"{r.Score:0}", r is null ? Reason(p) : $"±{r.Error:0}", recent, p.ChampionId, p.Party, p.PartySure, p.Me, p.Hidden,
            r is null ? 0 : (r.Score - average) / Span, r is null ? 0 : r.Error / Span, r is not null);
    }

    /// <summary>沒有分數的人寫什麼：有戰績就寫最近勝率，沒有才說原因。</summary>
    public static string Reason(LivePlayer p) => p.RatingState switch
    {
        "hidden" => "不查",
        "loading" => "計算中",
        _ when p.Record is { Recent.Count: > 0 } r => $"近 {r.Recent.Count} 場 {r.Recent.Average():0%}",
        "private" => "戰績不公開",
        "error" => "沒查到",
        _ => "沒有資料",
    };

    /// <summary>兩隊誰強。差距比兩邊合起來的誤差還小就不分高下；少一隊的平均就不說。和網頁對局頁是同一個算法。</summary>
    public static string Compare(IReadOnlyList<LiveTeam> teams)
    {
        if (teams.FirstOrDefault(t => t.Mine)?.Rating is not { } mine || teams.FirstOrDefault(t => !t.Mine)?.Rating is not { } their) return "";
        var gap = mine.Score - their.Score;
        return Math.Abs(gap) < Math.Sqrt(mine.Error * mine.Error + their.Error * their.Error) ? "兩隊差不多強"
            : $"{(gap > 0 ? "我方" : "對面")}平均高 {Math.Abs(gap):0} 分";
    }

    void OnFrame(object? sender, EventArgs e)
    {
        var time = Stopwatch.GetElapsedTime(started) / Glide;
        var k = time >= 1 ? 1 : Ease.GetSplineProgress(time);
        foreach (var row in rows.Values)
            row.At = (Mix(row.From.Value, row.To.Value), Mix(row.From.Error, row.To.Error), Mix(row.From.Alpha, row.To.Alpha));
        PaintDots();
        if (time >= 1) Settle();
        double Mix(double a, double b) => a + (b - a) * k;
    }
    void Settle() { if (moving) { moving = false; CompositionTarget.Rendering -= OnFrame; } }

    protected override Size MeasureOverride(Size available) => new(DesignSize.Width * Scale, DesignSize.Height * Scale);

    protected override void Paint(DrawingContext dc)
    {
        var size = DesignSize;
        Panel(dc, new Rect(size), 8);
        var title = Pad + Write(dc, trust == "failed" ? "最近戰績" : "推估隱藏分", Palette.Title, 15, Palette.Ink, Pad, 24);
        if (trust == "trial")
        {
            var words = Write(dc, "試算中", Palette.Body, 10.5, Palette.Ink2, title + 15, 24);
            dc.DrawRoundedRectangle(null, HairPen, new Rect(title + 9.5, 15.5, words + 11, 17), 3, 3);
        }
        Write(dc, axis, Palette.Body, 11.5, Palette.Ink2, Middle, 24, Side.Center);
        if (HasHotKey) Write(dc, "Alt+` 收起", Palette.Body, 10.5, Palette.Ink3, Right, 24, Side.Right);

        var y = Top;
        foreach (var team in teams)
        {
            var color = team.Side switch { "blue" => Palette.BlueSide, "red" => Palette.RedSide, _ => Palette.Ink3 };
            dc.DrawEllipse(color, null, new Point(Pad + 4, y + 13), 4, 4);
            var end = Pad + 16 + Write(dc, team.Mine ? "我方" : "對面", Palette.Strong, 13, Palette.Ink, Pad + 16, y + 13);
            Write(dc, team.Side switch { "blue" => "藍方", "red" => "紅方", _ => "" }, Palette.Body, 11, Palette.Ink3, end + 8, y + 13);
            if (team.Rating is { } rating) Write(dc, $"平均 {rating.Score:0}", Palette.Body, 11.5, Palette.Ink2, Right, y + 13, Side.Right);
            dc.DrawRectangle(Palette.Hair, null, new Rect(Pad, y + TeamHead - 2, Wide - 2 * Pad, 1));
            y += TeamHead;
            PaintParties(dc, team.Players, y);
            y += team.Players.Count * RowHeight + TeamGap;
        }

        // 一條線貫穿兩隊，是整張圖唯一的基準；分數收起來時沒有東西要比，就不畫
        if (trust != "failed") dc.DrawRectangle(Palette.Line, null, new Rect(Middle - .75, Top - 8, 1.5, y - TeamGap - Top + 10));
        if (verdict != "") Write(dc, verdict, Palette.Strong, 12.5, Palette.Ink, Middle, size.Height - Foot / 2 + 1, Side.Center);

        y = Top;
        foreach (var team in teams)
        {
            y += TeamHead;
            foreach (var p in team.Players) { PaintRow(dc, rows[p.Key], y + RowHeight / 2); y += RowHeight; }
            y += TeamGap;
        }
        PaintDots();
    }

    void PaintDots()
    {
        dots.Transform = new ScaleTransform(Scale, Scale);
        using var dc = dots.RenderOpen();
        double y = Top + RowHeight / 2;
        foreach (var team in teams)
        {
            y += TeamHead;
            foreach (var p in team.Players)
            {
                var (value, error, alpha) = rows[p.Key].At;
                if (alpha > 0)
                {
                    if (alpha < 1) dc.PushOpacity(alpha);
                    Deviation(dc, Middle, y, Half, value, error, 5.5);
                    if (alpha < 1) dc.Pop();
                }
                y += RowHeight;
            }
            y += TeamGap;
        }
    }

    void PaintRow(DrawingContext dc, Row row, double y)
    {
        var s = row.Now;
        var face = new Point(Pad + 10 + Face, y);
        if (portraits.Get(s.Champion) is { } picture)
        {
            dc.PushClip(new EllipseGeometry(face, Face, Face));
            dc.DrawImage(picture, new Rect(face.X - Crop, y - Crop, 2 * Crop, 2 * Crop));
            dc.Pop();
        }
        else
        {
            dc.DrawEllipse(Palette.Hair, null, face, Face, Face);
            Write(dc, "？", Palette.Body, 12, Palette.Ink3, face.X, y, Side.Center);
        }
        if (s.Me) dc.DrawEllipse(null, MeRing, face, Face + 2.5, Face + 2.5);

        const double name = Pad + 10 + 2 * Face + 11;
        Write(dc, s.Name, s.Me ? Palette.Strong : Palette.Body, 13, s.Dim ? Palette.Ink3 : Palette.Ink, name, y, maxWidth: Middle - Half - 8 - name);

        if (s.Rated)
        {
            Write(dc, s.Score, Palette.NumberStrong, 16, Palette.Ink, Right, y - 6.5, Side.Right);
            Write(dc, s.Note, Palette.Number, 10.5, Palette.Ink3, Right, y + 8.5, Side.Right);
        }
        else Write(dc, s.Note, Palette.Body, 11.5, Palette.Ink3, Right, y, Side.Right);

        // 最近戰績：贏在上、輸在下，和網頁的小直條一樣
        for (var i = 0; i < s.Recent.Length; i++)
            dc.DrawRectangle(s.Recent[i] == 'W' ? Palette.Gain : Palette.Loss, null, new Rect(Middle - Half + 8 * i, s.Recent[i] == 'W' ? y - 8 : y + 1, 5, 7));
    }

    /// <summary>組隊線：同組又相鄰的人連成一條。第 1 組實線、第 2 組虛線、其他點線；只是推測的畫細一點、淡一點。</summary>
    static void PaintParties(DrawingContext dc, IReadOnlyList<LivePlayer> players, double y)
    {
        for (int first = 0, next; first < players.Count; first = next)
        {
            next = first + 1;
            if (players[first].Party is not { } party) continue;
            while (next < players.Count && players[next].Party == party) next++;
            var pens = players[first].PartySure ? SurePens : GuessPens;
            dc.DrawLine(pens[Math.Clamp(party, 1, 3) - 1], new Point(Pad + 1.5, y + first * RowHeight + 5), new Point(Pad + 1.5, y + next * RowHeight - 5));
        }
    }
    static readonly Pen MeRing = Frozen(Palette.Ink, 1.5);
    static readonly Pen[] SurePens = PartyPens(Palette.Ink2, 2.5), GuessPens = PartyPens(Palette.Ink3, 1.25);
    static Pen[] PartyPens(Brush color, double width) => [Frozen(color, width), Frozen(color, width, 5 / width, 4 / width), Frozen(color, width, 2 / width, 4 / width)];
}
