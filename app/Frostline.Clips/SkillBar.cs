namespace Frostline.Clips;

/// <summary>畫面上的一塊。</summary>
readonly record struct Box(int X, int Y, int Width, int Height);

/// <summary>
/// 技能列在畫面上多大。直式影片的下面要放完整的技能列，但每個人的「介面大小」設定不一樣。
/// 遊戲把它固定在畫面下方正中間，框是同一套美術：上緣一條金線、中間和右緣各一條直的金線，三條同時對上才算找到。
/// </summary>
static class SkillBar
{
    // 都是畫面高度的幾分之幾，從正中間、最下面算起；在介面大小開到最大時量的，其他大小等比例縮
    const double LineTop = .1412, LineLeft = -.285, LineRight = .330, MiddleLine = .1472, RightLine = .3432;
    const double Left = -.4085, Right = .3452, Top = .1428;

    /// <summary>找的時候只要看畫面的這一塊。</summary>
    public static Box Area(int width, int height) => new(Even(width / 2 - height * .3), Even(height * .85), Even(height * .66), height - Even(height * .85));

    /// <summary>技能列是最大時的幾倍。沒看到（畫面變暗、還沒出現）就是 null。</summary>
    /// <param name="rgb">Area 那一塊，每個像素紅綠藍各一個位元組</param>
    public static double? Find(ReadOnlySpan<byte> rgb, int width, int height)
    {
        var area = Area(width, height);
        if (rgb.Length != area.Width * area.Height * 3) return null;
        var gold = new bool[area.Width * area.Height];
        for (var i = 0; i < gold.Length; i++)
        {
            int r = rgb[i * 3], g = rgb[i * 3 + 1], b = rgb[i * 3 + 2];
            gold[i] = r > 62 && r - b > 22 && r - g is >= 3 and < 62 && g > b;
        }
        bool Gold(int x, int y) => x >= 0 && y >= 0 && x < area.Width && y < area.Height && gold[y * area.Width + x];
        int X(double part, double size) => (int)Math.Round(width / 2.0 + part * size * height) - area.X;

        var (best, first, last, thick) = (0.0, 0.0, 0.0, Math.Max(2, height / 450));
        for (var top = area.Y; top < height * (1 - LineTop * .5); top++)
        {
            var size = (height - top) / (double)height / LineTop;
            var (from, to, seen) = (X(LineLeft, size), X(LineRight, size), 0);
            for (var x = from; x < to; x++) if (Gold(x, top - area.Y - 1) || Gold(x, top - area.Y) || Gold(x, top - area.Y + 1)) seen++;
            if (seen < (to - from) * .2) continue;
            double Line(double part)
            {
                var (at, begin, end, hit) = (X(part, size), top - area.Y + (int)(.02 * size * height), area.Height - 2, 0);
                for (var y = begin; y < end; y++) for (var x = at - thick; x <= at + thick; x++) if (Gold(x, y)) { hit++; break; }
                return hit / (double)(end - begin);
            }
            // 升級的箭頭會蓋住上緣一大段，看到一半就算完整
            var sure = Math.Min(1, Math.Min(seen / (double)(to - from) / .5, Math.Min(Line(MiddleLine), Line(RightLine))));
            if (sure > best + 1e-9) (best, first, last) = (sure, size, size);
            else if (sure > best - 1e-9 && size > last * .97) last = size; // 線有好幾個像素粗，取正中間才準
        }
        return best >= .85 ? (first + last) / 2 : null;
    }

    /// <summary>直式的上下兩塊各從原本畫面的哪裡裁：上面是正中間，下面是整條技能列。</summary>
    /// <param name="size">技能列是最大時的幾倍。找不到時用 1：最大的那個範圍一定裝得下整條</param>
    /// <returns>兩塊的位置，和下面那塊在成品裡要多高</returns>
    public static (Box Up, Box Down, int Low) Split(int width, int height, double size, int outWidth, int outHeight)
    {
        var (left, right, top) = ((int)(width / 2.0 + Left * size * height), (int)Math.Ceiling(width / 2.0 + Right * size * height), (int)(height * (1 - Top * size)));
        var low = Even((height - top) * (double)outWidth / (right - left));
        var wide = (int)Math.Round(top * (double)outWidth / (outHeight - low));
        return (new((width - wide) / 2, 0, wide, top), new(left, top, right - left, height - top), low);
    }

    public static int Even(double value) => (int)Math.Round(value / 2) * 2;
}
