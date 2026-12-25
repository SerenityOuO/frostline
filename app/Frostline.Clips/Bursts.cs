using static Frostline.Clips.Ffmpeg;

namespace Frostline.Clips;

/// <summary>你一瞬間打掉對面好幾個人的血。Taken＝總共打掉幾條，1 條是一位滿血的英雄；Foes＝重傷了幾個人，舊版記的沒有，是 0。</summary>
sealed record Burst(double From, double To, double Taken, int Foes = 0);

/// <summary>
/// 看畫面上對面英雄的血條，和你打出來的傷害數字。遊戲的資料介面不會說對面剩多少血，只有畫面看得到；
/// 而傷害數字遊戲只畫你自己打的，所以旁邊有數字的那幾條血才算你的。
/// 位置和顏色都是在 1080 高的畫面上量的，畫面要先縮到這麼高。
/// </summary>
static class HealthBars
{
    public const int Lines = 1080;
    /// <summary>血條裡面多寬、左邊等級方塊裡面多大。</summary>
    const int Wide = 95, Box = 17;

    /// <summary>一條血：左上角在哪裡，剩多少（1＝全滿）。</summary>
    public readonly record struct Bar(int X, int Y, double Left);

    /// <summary>左邊一格暗紅的等級方塊，右邊緊接一條固定寬的紅條：小兵、塔、地上的紅光都不是這個樣子。</summary>
    /// <param name="rgb">每個像素紅綠藍各一個位元組</param>
    public static List<Bar> Find(ReadOnlySpan<byte> rgb, int width)
    {
        var height = rgb.Length / 3 / width;
        var (found, boxes) = (new List<Bar>(), new List<(int Much, int X, int Y)>());
        // 每個 17×17 的格子裡有幾點暗紅：直的先加起來，再往右滑，每一點只算一次
        var (down, dark) = (new byte[width], new bool[width * Box]);
        for (var y = 0; y < height; y++)
        {
            var row = rgb.Slice(y * width * 3, width * 3);
            var ring = dark.AsSpan(y % Box * width, width);
            var across = 0;
            for (var x = 0; x < width; x++)
            {
                int r = row[x * 3], g = row[x * 3 + 1], b = row[x * 3 + 2];
                var now = r is > 26 and < 82 && g < 26 && b < 28 && r - g > 20 && r - b > 18;
                if (now != ring[x]) { if (now) down[x]++; else down[x]--; ring[x] = now; }
                across += down[x];
                if (x >= Box) across -= down[x - Box];
                if (across > Box * Box * .7 && x >= Box - 1 && y >= Box - 1) boxes.Add((across, x - Box + 1, y - Box + 1));
            }
        }
        boxes.Sort((a, b) => b.Much.CompareTo(a.Much));
        var seen = new List<(int X, int Y)>();
        foreach (var (_, x, y) in boxes)
        {
            if (seen.Exists(s => Math.Abs(s.X - x) <= 14 && Math.Abs(s.Y - y) <= 12)) continue;
            seen.Add((x, y));
            var (best, bar) = ((0.0, 0), default(Bar));
            for (var top = Math.Max(3, y - 3); top <= Math.Min(height - 10, y + 4); top++)
                for (var left = x + 17; left <= Math.Min(width - Wide - 4, x + 25); left++)
                    if (Read(rgb, width, left, top) is var (sure, full) && (Math.Round(sure, 2), -Math.Abs(left - x - 21) - Math.Abs(top - y)) is var score && score.CompareTo(best) > 0) (best, bar) = (score, new(left, top, full));
            if (best.Item1 > 0 && !found.Exists(f => Math.Abs(f.X - bar.X) < 20 && Math.Abs(f.Y - bar.Y) < 6)) found.Add(bar);
        }
        return found;
    }

    /// <summary>這裡是不是血條裡面的左上角，是的話剩多少。只看下半截：上半截有刻度線。</summary>
    static (double Sure, double Left)? Read(ReadOnlySpan<byte> rgb, int width, int left, int top)
    {
        Span<bool> red = stackalloc bool[Wide], black = stackalloc bool[Wide];
        var end = 0;
        for (var x = 0; x < Wide; x++)
        {
            int r = 0, g = 0, b = 0;
            for (var y = top + 6; y < top + 9; y++) { var at = (y * width + left + x) * 3; r += rgb[at]; g += rgb[at + 1]; b += rgb[at + 2]; }
            red[x] = r is > 96 * 3 and < 205 * 3 && r - g > 60 * 3 && r - b > 60 * 3 && Math.Abs(g - b) < 34 * 3;
            black[x] = r < 40 * 3 && g < 40 * 3 && b < 44 * 3;
            if (red[x]) end = x + 1;
        }
        static double Share(ReadOnlySpan<bool> part) { var yes = 0; foreach (var one in part) if (one) yes++; return part.Length == 0 ? 1 : yes / (double)part.Length; }
        var (filled, empty) = (Share(red[..end]), end < Wide - 1 ? Share(black[(end + 1)..]) : 1);
        if (filled < .86) return null;                      // 紅的從最左邊一路連著，只有大刻度線會斷一兩格
        if (empty < (end > 0 ? .8 : .97)) return null;      // 後面是黑的；有護盾會白一截

        static int Gray(ReadOnlySpan<byte> rgb, int at) => (rgb[at] + rgb[at + 1] + rgb[at + 2]) / 3;
        Span<int> frame = stackalloc int[Wide - 6], line = stackalloc int[Wide - 6];
        var brightest = -1L;
        for (var y = top - 3; y < top; y++)                 // 上面那條灰框
        {
            var sum = 0L;
            for (var x = 0; x < line.Length; x++) sum += line[x] = Gray(rgb, (y * width + left + 3 + x) * 3);
            if (sum > brightest) { brightest = sum; line.CopyTo(frame); }
        }
        frame.Sort();
        var middle = frame[frame.Length / 2];
        var uneven = 0.0;
        foreach (var one in frame) uneven += Math.Abs(one - middle);
        if (middle is <= 40 or >= 130 || uneven / frame.Length > 16) return null;

        var edge = 0;
        for (var y = top + 2; y < top + 9; y++)             // 右邊的灰框
        {
            var most = 0;
            for (var x = left + Wide - 1; x < left + Wide + 4; x++) most = Math.Max(most, Gray(rgb, (y * width + x) * 3));
            edge += most;
        }
        return edge < 36 * 7 ? null : (filled + empty, end / (double)Wide);
    }

    /// <summary>你打出來的傷害數字在哪些點上：物理是橘的、魔法是青的、真實是白的，筆畫很細、左右都有黑邊。</summary>
    public static List<(int X, int Y)> Digits(ReadOnlySpan<byte> rgb, int width)
    {
        var (points, height, dark) = (new List<(int, int)>(), rgb.Length / 3 / width, new bool[width]);
        for (var y = 0; y < height; y++)
        {
            var row = rgb.Slice(y * width * 3, width * 3);
            for (var x = 0; x < width; x++) dark[x] = row[x * 3] < 72 && row[x * 3 + 1] < 72 && row[x * 3 + 2] < 72;
            for (var x = 6; x < width - 6; x++)
            {
                int r = row[x * 3], g = row[x * 3 + 1], b = row[x * 3 + 2];
                if ((Math.Abs(r - 232) < 30 && Math.Abs(g - 132) < 26 && Math.Abs(b - 54) < 34 || r < 62 && Math.Abs(g - 155) < 30 && Math.Abs(b - 194) < 32 || Math.Abs(r - 222) < 22 && Math.Abs(g - 196) < 22 && Math.Abs(b - 222) < 24)
                    && dark.AsSpan(x - 6, 5).Contains(true) && dark.AsSpan(x + 2, 5).Contains(true)) points.Add((x, y));
            }
        }
        return points;
    }

    /// <summary>這條血旁邊有沒有你的傷害數字。數字從身上跳出來，所以看血條附近和下面。</summary>
    public static int Near(Bar bar, List<(int X, int Y)> digits) => digits.Count(d => d.X >= bar.X - 90 && d.X < bar.X + Wide + 90 && d.Y >= bar.Y - 10 && d.Y < bar.Y + 250);
}

/// <summary>打完之後把整場看一遍，找「一瞬間把對面好幾個人打到重傷」的地方。對局中完全不看，不跟遊戲搶顯示卡。</summary>
static class Bursts
{
    /// <summary>多短算一瞬間。</summary>
    const double Moment = 1.5;
    /// <summary>要打到幾個人、每個人至少掉多少。人越多，每個人可以少一點；只打一個人的不算（使用者 2026-12-25 定的）。</summary>
    static readonly (int Foes, double Each)[] Rules = [(2, .6), (3, .5), (4, .4)];
    /// <summary>血條一格是百分之一，看的時候會差一兩格。</summary>
    const double Blur = .02;
    /// <summary>先每秒看一張，總共掉了這麼多才細看；最多細看幾個地方。粗看常漏掉一半，所以比真的要的少很多。</summary>
    const double Worth = .6;
    const int Closer = 16, Rate = 10;
    /// <summary>旁邊至少要有這麼多點，才算有傷害數字。</summary>
    const int Written = 60;
    /// <summary>同時看幾個地方。一個一個看，顯示卡的解碼晶片有四成時間在等；三個只再快一點點，記憶體卻多一半。</summary>
    const int Together = 2;

    /// <summary>某一刻的畫面：看到哪幾條血，傷害數字在哪裡。</summary>
    internal sealed record Look(double Time, List<HealthBars.Bar> Bars, List<(int X, int Y)> Digits);

    /// <summary>某一條血在某一刻掉了多少。Who＝第幾條線，一條線就是一個人。</summary>
    internal sealed record Drop(double Time, double Much, HealthBars.Bar Bar, int Who);

    sealed class Line { public HealthBars.Bar Bar; public double Time; public int Seen, Who; }

    /// <param name="stop">又開打了沒。是的話先停下來，回 null，下次重看</param>
    public static async Task<List<Burst>?> FindAsync(Ffmpeg ffmpeg, string folder, Match match, Func<bool> stop, CancellationToken ct)
    {
        var parts = match.Segments.OrderBy(s => s.Start).ToList();
        if (parts.Sum(p => p.End - p.Start) < 10 || await ffmpeg.ProbeAsync(Path.Combine(folder, parts[0].File), ct) is not { } screen) return [];
        var width = SkillBar.Even(screen.Width * (double)HealthBars.Lines / screen.Height);

        var batches = parts.Chunk(45).ToList(); // 分批看，又開打了才停得下來
        if (await SeveralAsync(batches.Count, stop, (n, ct) => LookAsync(ffmpeg, folder, batches[n], width, null, n, ct), ct) is not { } seen) return null;
        var rough = seen.SelectMany(s => s).ToList();
        var drops = Follow(rough, match.Falls, 1);
        var places = new List<double>();
        foreach (var (at, _) in drops.Select(d => (d.Time, Much: drops.Where(o => o.Time >= d.Time && o.Time <= d.Time + 2.1).Sum(o => o.Much))).Where(p => p.Much >= Worth).OrderByDescending(p => p.Much))
            if (places.Count < Closer && places.All(p => Math.Abs(p - at) > 2.5)) places.Add(at);

        places.Sort();
        if (await SeveralAsync(places.Count, stop, async (n, ct) =>
        {
            var (from, to) = (places[n] - 1.8, places[n] + 3.4);
            return Judge(await LookAsync(ffmpeg, folder, [.. parts.Where(p => p.End > from && p.Start < to)], width, (from, to), n, ct), match.Falls);
        }, ct) is not { } judged) return null;
        var found = new List<Burst>();
        foreach (var burst in judged.OfType<Burst>())
        {
            if (found.Count > 0 && burst.From - found[^1].To < 3) { if (burst.Taken > found[^1].Taken) found[^1] = burst; } // 同一次看了兩遍
            else found.Add(burst);
        }
        return found;
    }

    /// <summary>好幾個地方同時看，結果照原本的順序排。還沒看完又開打了就不再看新的，回 null。</summary>
    internal static async Task<T[]?> SeveralAsync<T>(int count, Func<bool> stop, Func<int, CancellationToken, Task<T>> look, CancellationToken ct)
    {
        var (seen, stopped) = (new T[count], false);
        await Parallel.ForAsync(0, count, new ParallelOptions { MaxDegreeOfParallelism = Together, CancellationToken = ct }, async (n, ct) =>
        {
            if (stop()) stopped = true; // 只會從 false 變 true：寫成 |= 的話，另一個剛說的「開打了」會被蓋掉
            if (stopped) return;
            seen[n] = await look(n, ct);
        });
        return stopped ? null : seen;
    }

    /// <summary>重傷了幾個人；不夠格是 0。</summary>
    /// <param name="taken">每個人各掉多少，多的在前面</param>
    internal static int Crowd(IReadOnlyList<double> taken) =>
        Rules.Where(r => taken.Count >= r.Foes && taken[r.Foes - 1] >= r.Each - Blur).Select(r => taken.Count(t => t >= r.Each - Blur)).DefaultIfEmpty().Max();

    /// <summary>細看過的這幾秒裡，你一瞬間打得最痛的那一次。不夠格就是 null。</summary>
    internal static Burst? Judge(IReadOnlyList<Look> looks, IEnumerable<double> falls)
    {
        // 數字比血條晚一點點跳出來，之後往上飄，所以前後幾張一起看
        var mine = Follow(looks, falls, 1.0 / Rate).Where(d => looks.Any(l => l.Time > d.Time - .15 && l.Time < d.Time + .45 && HealthBars.Near(d.Bar, l.Digits) >= Written)).OrderBy(d => d.Time).ToList();
        Burst? best = null;
        foreach (var first in mine)
        {
            var together = mine.Where(d => d.Time >= first.Time && d.Time <= first.Time + Moment).ToList();
            var taken = together.GroupBy(d => d.Who).Select(g => g.Sum(d => d.Much)).OrderDescending().ToList();
            if (Crowd(taken) is > 0 and var foes && taken.Sum() is var much && much > (best?.Taken ?? 0)) best = new(Math.Round(first.Time, 2), Math.Round(together[^1].Time, 2), Math.Round(much, 2), foes);
        }
        return best;
    }

    /// <summary>把每一張的血條接成一條一條的線，看每一刻誰掉了多少。</summary>
    /// <param name="falls">對面有人倒下的時間：血條會直接不見，最後剩的那些也要算</param>
    /// <param name="step">隔幾秒一張</param>
    internal static List<Drop> Follow(IReadOnlyList<Look> looks, IEnumerable<double> falls, double step)
    {
        var (live, gone, drops, people) = (new List<Line>(), new List<Line>(), new List<Drop>(), 0);
        var patience = step < .5 ? .8 : 2.5; // 每秒只看一張時，人會走遠、血條也常剛好被特效蓋住，所以寬鬆一點；看錯的，細看時會挑掉
        foreach (var look in looks)
        {
            var pairs = live.SelectMany(line => look.Bars.Select(bar => (Line: line, Bar: bar, Far: Math.Abs(bar.X - line.Bar.X) + Math.Abs(bar.Y - line.Bar.Y) + Math.Max(0, bar.Left - line.Bar.Left) * 400))).OrderBy(p => p.Far).ToList();
            var (lines, bars) = (new HashSet<Line>(), new HashSet<HealthBars.Bar>());
            foreach (var (line, bar, far) in pairs)
            {
                if (far > 90 + (step < .5 ? 260 : 600) * (look.Time - line.Time) || lines.Contains(line) || bars.Contains(bar)) continue;
                lines.Add(line);
                bars.Add(bar);
                if (line.Bar.Left - bar.Left >= .02) drops.Add(new(look.Time, line.Bar.Left - bar.Left, bar, line.Who));
                (line.Bar, line.Time, line.Seen) = (bar, look.Time, line.Seen + 1);
            }
            live.AddRange(look.Bars.Where(b => !bars.Contains(b)).Select(b => new Line { Bar = b, Time = look.Time, Seen = 1, Who = ++people }));
            gone.AddRange(live.Where(l => look.Time - l.Time > patience));
            live.RemoveAll(l => look.Time - l.Time > patience);
        }
        gone.AddRange(live.Where(l => looks.Count > 0 && l.Time < looks[^1].Time));
        foreach (var fall in falls)
            if (gone.Where(l => l.Time > fall - step - .5 && l.Time < fall + .35).OrderBy(l => Math.Round(Math.Abs(l.Time - fall) / .15)).ThenBy(l => l.Bar.Left).FirstOrDefault() is { } fallen)
            {
                gone.Remove(fallen);
                if (fallen.Bar.Left > 0) drops.Add(new(fallen.Time, fallen.Bar.Left, fallen.Bar, fallen.Who));
            }
        return [.. drops.OrderBy(d => d.Time)];
    }

    /// <summary>看這幾個小檔。沒說從哪裡到哪裡，就每秒看一張完整的畫面（不用把中間的解開，一場幾秒鐘就看完）。</summary>
    /// <param name="number">第幾個。同時看好幾個地方時，清單才不會互相蓋掉</param>
    internal static async Task<List<Look>> LookAsync(Ffmpeg ffmpeg, string folder, IReadOnlyList<Segment> parts, int width, (double From, double To)? close, int number, CancellationToken ct)
    {
        var list = $"剪{number}.txt";
        await File.WriteAllLinesAsync(Path.Combine(folder, list), ["ffconcat version 1.0", .. parts.SelectMany(p => (string[])[$"file '{p.File}'", $"duration {N(p.End - p.Start)}"])], ct);
        // 縮小在顯示卡做，縮完才拿出來。錄的時候用的是 BT.601，檔案沒有標，要講明，顏色才對
        var filter = (close is null ? "" : $"fps={Rate},") + $"scale_cuda={width}:{HealthBars.Lines}:interp_algo=bicubic:format=nv12,hwdownload,format=nv12,showinfo=checksum=0,scale=in_color_matrix=smpte170m:in_range=tv:out_range=pc,format=rgb24";
        var looks = new List<(List<HealthBars.Bar>, List<(int, int)>)>();
        var times = await ffmpeg.WatchAsync(folder, [.. close is null ? (string[])["-skip_frame", "nokey"] : [], "-hwaccel", "cuda", "-hwaccel_output_format", "cuda", "-f", "concat", "-safe", "0", "-i", list, "-fps_mode", "passthrough", "-vf", filter],
            width * HealthBars.Lines * 3, picture => looks.Add((HealthBars.Find(picture, width), close is null ? [] : HealthBars.Digits(picture, width))), ct);
        // 影片裡的時間是一個一個接起來的，換回整場共用的時鐘
        double Real(double time) { foreach (var part in parts) { if (time < part.End - part.Start || part == parts[^1]) return part.Start + time; time -= part.End - part.Start; } return time; }
        return [.. looks.Zip(times, (l, t) => new Look(Real(t + .001) - Recorder.Lag, l.Item1, l.Item2)).Where(l => close is not var (from, to) || l.Time >= from && l.Time <= to)];
    }
}
