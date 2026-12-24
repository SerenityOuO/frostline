using Frostline.Clips;

/// <summary>畫一張像遊戲的畫面：雜亂的地面、紅光，加上照真的尺寸和顏色畫的血條和傷害數字。測試不放真的遊戲截圖。</summary>
static class Painted
{
    public const int Width = 1920, Height = HealthBars.Lines;

    public static byte[] Screen(int seed, (int X, int Y, double Left)[] foes, params (int X, int Y)[] numbers)
    {
        var (rgb, random) = (new byte[Width * Height * 3], new Random(seed));
        void Fill(int left, int top, int wide, int high, int r, int g, int b)
        {
            for (var y = Math.Max(0, top); y < Math.Min(Height, top + high); y++) for (var x = Math.Max(0, left); x < Math.Min(Width, left + wide); x++) (rgb[(y * Width + x) * 3], rgb[(y * Width + x) * 3 + 1], rgb[(y * Width + x) * 3 + 2]) = ((byte)r, (byte)g, (byte)b);
        }
        for (var y = 0; y < Height; y += 12) for (var x = 0; x < Width; x += 12) Fill(x, y, 12, 12, random.Next(20, 120), random.Next(20, 120), random.Next(30, 160)); // 地面
        for (var i = 0; i < 60; i++) // 火、紅光、水晶：一塊一塊深淺不同的紅
        {
            var (left, top, wide, high, red) = (random.Next(Width), random.Next(Height), random.Next(10, 160), random.Next(6, 60), random.Next(40, 230));
            for (var y = 0; y < high; y += 3) for (var x = 0; x < wide; x += 4) Fill(left + x, top + y, 4, 3, red + random.Next(-20, 25), random.Next(0, 60), random.Next(0, 60));
        }
        for (var i = 0; i < 25; i++) { var (x, y) = (random.Next(Width - 60), random.Next(Height - 6)); Fill(x, y, 56, 6, 60, 30, 40); Fill(x + 1, y + 1, random.Next(5, 54), 4, 150, 78, 76); } // 小兵的細血條，沒有等級方塊
        void Health(int x, int y, double left, bool foe)
        {
            Fill(x - 24, y - 3, 24, 23, 86, 84, 80);                                                        // 等級方塊的灰框
            if (foe) Fill(x - 22, y, 19, 18, 52, 3, 3); else Fill(x - 22, y, 19, 18, 5, 30, 36);
            foreach (var at in (int[])[-17, -11]) Fill(x + at, y + 5, 2, 9, 190, 150, 145);                 // 「11」級
            Fill(x - 2, y - 2, 99, 21, 84, 82, 80);                                                         // 血條的灰框
            Fill(x, y, 95, 11, 12, 11, 12);
            var full = (int)Math.Round(95 * left);
            if (foe) { Fill(x, y + 1, full, 5, 198, 104, 95); Fill(x, y + 6, full, 4, 148, 43, 28); } else { Fill(x, y + 1, full, 5, 80, 180, 220); Fill(x, y + 6, full, 4, 50, 140, 190); }
            for (var line = 5; line < full; line += 5) Fill(x + line, y, 1, 5, 40, 5, 4);                   // 上半截的刻度線
            Fill(x, y + 11, 95, 2, 10, 34, 42);
            Fill(x, y + 13, 80, 3, 88, 160, 198);                                                           // 下面藍色的魔力
            Fill(x, y + 16, 95, 1, 30, 36, 44);
        }
        foreach (var (x, y) in ((int, int)[])[(300, 850), (1500, 880)]) Health(x, y, .8, false);            // 隊友是藍的
        foreach (var (x, y, left) in foes) Health(x, y, left, true);
        foreach (var (x, y) in numbers)
            for (var stroke = 0; stroke < 6; stroke++) { Fill(x + stroke * 11 - 3, y - 2, 9, 28, 8, 4, 4); Fill(x + stroke * 11, y, 3, 24, 232, 132, 54); }
        return rgb;
    }

    /// <summary>不經過影片，直接看一連串的畫面。</summary>
    public static Bursts.Look[] Look(int seed, double begin, IEnumerable<((int X, int Y, double Left)[] Foes, (int X, int Y)[] Numbers)> scenes) =>
        [.. scenes.Select((s, i) => { var rgb = Screen(seed, s.Foes, s.Numbers); return new Bursts.Look(begin + i / 10.0, HealthBars.Find(rgb, Width), HealthBars.Digits(rgb, Width)); })];
}
