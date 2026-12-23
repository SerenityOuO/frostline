using System.Buffers;
using System.Diagnostics;
using System.Windows;

namespace Frostline.App.Overlay;

/// <summary>選角畫面的一幕：挑卡片（有幾張），或選定之後（沒有卡片；候補席有幾位）。</summary>
readonly record struct SelectScene(int Cards, int Seats);

/// <summary>客戶端畫面的一塊。像素是 BGRA；Left、Top 是它在畫面上的位置，單位是畫面高 1080 時的像素，Unit 是這個單位等於幾個像素。</summary>
readonly ref struct ScreenPart(ReadOnlySpan<byte> pixels, int width, double left, double top, double unit)
{
    readonly ReadOnlySpan<byte> pixels = pixels;

    /// <summary>這個範圍裡，字的顏色（#f0e6d2 和它的邊緣）占多少、橫向平均落在哪裡。</summary>
    public (double Share, double At) Text(Rect area)
    {
        var (from, to) = (Across(area.Left), Across(area.Right));
        long count = 0, sum = 0;
        var rows = 0;
        for (var y = Down(area.Top); y < Down(area.Bottom); y++, rows++)
            for (var x = from; x < to; x++)
            {
                var k = (y * width + x) * 4;
                int b = pixels[k], g = pixels[k + 1], r = pixels[k + 2];
                if (r >= 150 && r >= g && g >= b && r - b is >= 8 and <= 70) { count++; sum += x; }
            }
        return count == 0 ? default : ((double)count / rows / (to - from), left + (sum / (double)count + .5) / unit);
    }

    /// <summary>這個範圍有多花：切成 15×15 格，相鄰兩格平均差多少亮度（0～255）。</summary>
    public double Detail(Rect area)
    {
        const int n = 15;
        Span<double> cells = stackalloc double[n * n];
        double size = area.Width / n, sum = 0;
        for (var i = 0; i < n * n; i++)
        {
            double x = area.X + i % n * size, y = area.Y + i / n * size;
            cells[i] = Light(x, y, x + size, y + size);
            if (i % n > 0) sum += Math.Abs(cells[i] - cells[i - 1]);
            if (i >= n) sum += Math.Abs(cells[i] - cells[i - n]);
        }
        return sum / (2 * n * (n - 1));
    }

    double Light(double x1, double y1, double x2, double y2)
    {
        var (from, to) = (Across(x1), Math.Max(Across(x1) + 1, Across(x2)));
        long sum = 0, count = 0;
        for (var y = Down(y1); y < Math.Max(Down(y1) + 1, Down(y2)); y++)
            for (var x = from; x < to; x++, count += 3)
            {
                var k = (y * width + x) * 4;
                sum += pixels[k] + pixels[k + 1] + pixels[k + 2];
            }
        return (double)sum / count;
    }

    int Across(double x) => (int)Math.Round((x - left) * unit);
    int Down(double y) => (int)Math.Round((y - top) * unit);
}

/// <summary>
/// 看客戶端的畫面，回答「浮窗要貼的東西都擺好了沒」。卡片翻到正面、自己的英雄換上去，都是看英雄名字那行字：
/// 卡背、翻到一半、空畫面上都沒有那行字；卡片還在移動時字不在正中間。
/// 臨界值是從 .build/field-cards 四場每 0.1 秒一張的實拍圖量的。
/// </summary>
static class SelectSight
{
    const double HalfName = 110;

    /// <summary>要看的範圍。挑卡片時只要名字那一條。</summary>
    static Rect Need(SelectScene scene) => scene.Cards > 0
        ? new(new Point(SelectView.CardAt(0, scene.Cards).Left, 630), new Point(SelectView.CardAt(scene.Cards - 1, scene.Cards).Right, 684))
        : new(new Point(SelectView.SeatAt(0).Left, SelectView.SeatAt(0).Top), new Point(SelectView.SeatAt(SelectView.Seats - 1).Right, 735));

    public static bool Look(nint client, SelectScene scene)
    {
        if (ClientWindow.Area(client) is not { } window) return false;
        var (unit, need) = (window.Height / 1080.0, Need(scene));
        var part = new PixelRect((int)(need.X * unit), (int)(need.Y * unit), (int)(need.Width * unit) + 2, (int)(need.Height * unit) + 2);
        var pixels = ArrayPool<byte>.Shared.Rent(part.Width * part.Height * 4);
        try { return Native.CopyWindow(client, part, pixels) && Ready(new(pixels, part.Width, part.Left / unit, part.Top / unit, unit), scene); }
        finally { ArrayPool<byte>.Shared.Return(pixels); }
    }

    public static bool Ready(ScreenPart screen, SelectScene scene)
    {
        for (var i = 0; i < scene.Cards; i++)
        {
            var card = SelectView.CardAt(i, scene.Cards);
            if (!Named(screen, card.X + card.Width / 2, 630, 673)) return false; // 滑鼠停在卡片上會放大，字往下移 14
        }
        if (scene.Cards > 0) return true;
        for (var i = 0; i < scene.Seats; i++)
            if (screen.Detail(Rect.Inflate(SelectView.SeatAt(i), -8, -8)) < 1.5) return false; // 空格多半不到 1.2；頭像在隊友還沒選完時會暗到三成，仍有 1.7
        return Named(screen, SelectView.Middle, 694, 724);
    }

    /// <summary>有一行字在正中間，而且緊接著的下面沒有同樣顏色的東西（那就是插圖，不是字）。</summary>
    static bool Named(ScreenPart screen, double middle, double top, double bottom)
    {
        var (share, at) = screen.Text(new(middle - HalfName, top, HalfName * 2, bottom - top));
        return share is > .012 and < .45 && Math.Abs(at - middle) < 12 && screen.Text(new(middle - HalfName, bottom + 2, HalfName * 2, 8)).Share < .03;
    }
}

/// <summary>
/// 選角每換一幕，就等客戶端把東西擺好才放行。看畫面在背景執行緒，看到就停；其他都在畫面執行緒上。
/// 一直看不出來也會放行：客戶端改版或畫面讀不到時，寧可早一點出現，不可以整場都沒有。
/// </summary>
sealed class SelectCue(Func<SelectScene, bool> look, Action opened)
{
    static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(130);
    /// <summary>實拍時三張卡 3.7 秒翻完；選定後的過場還沒有連續的實拍，照客戶端的動畫長度抓寬一點。</summary>
    static TimeSpan Longest(SelectScene scene) => TimeSpan.FromSeconds(scene.Cards > 0 ? 7 : 4);

    SelectScene? now;
    int turn;

    public bool Open { get; private set; }

    /// <summary>現在是哪一幕；null 是沒有東西要顯示。卡片張數一樣就是同一幕，重複呼叫沒有副作用。</summary>
    public void Enter(SelectScene? scene)
    {
        var same = scene?.Cards == now?.Cards;
        now = scene;
        if (same) return;
        Open = false;
        turn++;
        if (scene is { } next) _ = WaitAsync(Longest(next), turn);
    }

    async Task WaitAsync(TimeSpan longest, int mine)
    {
        var clock = Stopwatch.StartNew();
        // 要連續兩次都看到才算停好。第一次就看到，代表卡片早就翻開了（中途才打開霜線），不必再等
        for (bool before = true, seen; clock.Elapsed < longest; before = seen)
        {
            var scene = now!.Value;
            try { seen = await Task.Run(() => look(scene)).WaitAsync(longest - clock.Elapsed); } // 客戶端沒有回應時也不會一直等
            catch (Exception e)
            {
                Log.Warn($"看不到客戶端的選角畫面，浮窗晚幾秒直接出現：{e.GetType().Name}");
                await Task.Delay(longest - clock.Elapsed is { Ticks: > 0 } rest ? rest : TimeSpan.Zero);
                seen = false;
            }
            if (mine != turn) return;
            if (seen && before) break;
            await Task.Delay(Pause);
            if (mine != turn) return;
        }
        Open = true;
        opened();
    }
}
