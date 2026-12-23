using System.Windows;
using System.Windows.Media;

namespace Frostline.App.Overlay;

/// <summary>
/// 選了海克斯或買了裝備之後該改出另一套時，在遊戲上方秀一下它的核心裝備，照購買順序由左到右，已經買的暗一點。左邊寫流派，右邊寫這一套的勝率。
/// 剛開打、對面大多打同一種傷害時也用它：左邊寫「對面物理」，中間是因此換上的那幾件，右邊不寫數字，免得被當成對上他們的勝率。
/// </summary>
sealed class BuildHintView : GildedView
{
    // 海克斯的評級從畫面高度的 0.11 開始，提醒整個放在它上面，連續選兩次時才不會疊在一起
    const double Top = 24, High = 76, Space = 14;
    const double Picture = 44, Gap = 28;

    IReadOnlyList<ImageSource> icons = [];
    IReadOnlyList<bool> bought = [];
    (string Name, double? Rate)? style;
    double Wing => style is null ? 112 : 160;
    // 右邊沒有字的時候少留一段，字和圖合起來才會在正中間
    double Tail => style is (var name, null) ? Math.Max(Gap, Wing - WordWide(name, 21) - 2 * Space) : Wing;

    public BuildHintView() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

    public override Size DesignSize => new(Wing + icons.Count * (Picture + Gap) - Gap + Tail, High);

    /// <param name="have">每一件買了沒，順序和圖一樣</param>
    /// <param name="way">左邊寫什麼、右邊的勝率；沒有勝率就只寫左邊，都不知道就只有圖</param>
    public void Update(IReadOnlyList<ImageSource> pictures, IReadOnlyList<bool> have, (string Name, double? Rate)? way)
    {
        if (ReferenceEquals(pictures, icons) && have.SequenceEqual(bought) && way == style) return;
        (icons, bought, style) = (pictures, have, way);
        InvalidateVisual();
    }

    /// <summary>遊戲畫面上緣的正中間（螢幕實際像素）。</summary>
    public PixelRect Place(PixelRect game)
    {
        var unit = game.Height / 1080.0;
        var width = (int)Math.Ceiling(DesignSize.Width * unit);
        return new(game.Left + (game.Width - width) / 2, game.Top + (int)(Top * unit), width, (int)Math.Ceiling(High * unit));
    }

    // 和卡片上的評級同一種長相：深色的光暈墊底，兩邊各一條淡出的金線，中間用菱形隔開
    protected override void Paint(DrawingContext dc)
    {
        var (size, gold, y) = (DesignSize, Metal.Of("A"), High / 2);
        dc.DrawEllipse(Shade, null, new Point(size.Width / 2, y), size.Width / 2, High / 2);
        double left = Wing - Gap / 2, right = Tail - Gap / 2;   // 兩邊的金線各有多長：到最外側的菱形，有字就從字的外側開始
        if (style is var (name, rate))
        {
            left -= 2 * Space + Word(dc, name, 21, gold, left - Space, y, Side.Right);
            if (rate is { } won) right -= 2 * Space + Word(dc, $"{won * 100:0.0}%", 21, gold, size.Width - right + Space, y, Side.Left, Palette.NumberStrong);
        }
        dc.DrawRectangle(gold.FadeLeft, null, new Rect(0, y - .5, Math.Max(0, left), 1));   // 沒有中文名時寫的是代號，可能比這一邊還長
        dc.DrawRectangle(gold.FadeRight, null, new Rect(size.Width - right, y - .5, right, 1));
        for (var i = 0; i <= icons.Count; i++) Diamond(dc, gold.Line, Wing - Gap / 2 + i * (Picture + Gap), y, 3.2);
        for (var i = 0; i < icons.Count; i++)
        {
            var box = new Rect(Wing + i * (Picture + Gap), y - Picture / 2, Picture, Picture);
            dc.PushOpacity(bought[i] ? .4 : 1);
            dc.DrawRoundedRectangle(gold.Face, null, Rect.Inflate(box, 2, 2), 8, 8);
            dc.PushClip(new RectangleGeometry(box, 6, 6));
            dc.DrawImage(icons[i], box);
            dc.Pop();
            dc.Pop();
        }
    }
}
