// 會用到視窗的測試都放在螢幕外或先遮起來，不打擾使用者。
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frostline.App;
using Frostline.App.Overlay;
using Frostline.Configuration;
using Microsoft.Win32;

namespace Frostline.Tests;

public static partial class AppTests
{
    // ── 假的服務 ──

    sealed class FakeSettings : ISettingsStore
    {
        public Settings Current { get; private set; } = new();
        public event Action<Settings, Settings>? Changed;
        public Settings Patch(JsonElement patch) => Update(s => patch.TryGetProperty("theme", out var t) ? s with { Theme = t.GetString()! } : s);
        public Settings Update(Func<Settings, Settings> change) { var old = Current; Current = change(old); Changed?.Invoke(old, Current); return Current; }
    }
    sealed class FakeStats : IStatsSource
    {
        public int Images;
        public byte[] Picture = [1, 2, 3];
        public Dictionary<int, (string Name, string IconPath)> Names = [];
        public Task<byte[]?> GetJsonAsync(string path, CancellationToken ct = default) => path switch
        {
            "data/versions.json" => Task.FromResult<byte[]?>("{\"ok\":1}"u8.ToArray()),
            "data/down.json" => throw new HttpRequestException("連不上"),
            _ => Task.FromResult<byte[]?>(null),
        };
        public Task<AssetFile?> GetAssetAsync(string path, CancellationToken ct = default) { Images++; return Task.FromResult<AssetFile?>(path.EndsWith("none.webp") ? null : new(Picture, "image/webp")); }
        public Task<AssetFile?> GetSplashAsync(int id, CancellationToken ct = default) => Task.FromResult<AssetFile?>(new([9], "image/jpeg"));
        public Task<byte[]?> GetTaiwanAsync(string path, CancellationToken ct = default) => Task.FromResult<byte[]?>(path == "champion/22" ? "{}"u8.ToArray() : null);
        public Task<ChampionAdvice?> GetAdviceAsync(int championId, CancellationToken ct = default) => Task.FromResult<ChampionAdvice?>(null);
        public Task<Frostline.Stats.Fit?> GetFitAsync(int championId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, AugmentInfo>> GetAugmentsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<int, AugmentInfo>>(new Dictionary<int, AugmentInfo>());
        public Task<IReadOnlyDictionary<int, (string Name, string IconPath)>> GetChampionNamesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<int, (string, string)>>(Names);
        public Task<IReadOnlyDictionary<int, ChampionRank>> GetChampionRanksAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, ChampionAverage>> GetChampionAveragesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IReadOnlyDictionary<int, ChampionAverage>>> GetAugmentAveragesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AdviceDetail?> GetAdviceDetailAsync(int championId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SourceInfo>> GetSourcesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public long CacheBytes => 38 * 1048576;
        public bool Suspended { get; set; }
    }
    sealed class FakeRatings : IRatingService
    {
        public string? Asked;
        public bool Wiped;
        public Task PrepareAsync(CancellationToken ct = default) => Task.CompletedTask;
        public bool RunCheckIfDue(CancellationToken ct = default) => false;
        public int AddMatches(IEnumerable<MatchRecord> matches) => 0;
        public LobbyRating RateLobby(IReadOnlyList<LobbyMember> lobby) => throw new NotSupportedException();
        public object GetOverview(string? myPuuid) => new { me = myPuuid, recent = Array.Empty<object>() };
        public object? GetPlayer(string puuid) => puuid == "secret-id" ? throw new InvalidOperationException("secret-id 壞了") : puuid == "p1" ? new { player = 1 } : null;
        public object Find(string text) { Asked = text; return new { players = Array.Empty<object>() }; }
        public IReadOnlyList<string> NextToFill(int count, string? myPuuid = null) => [];
        public void Wipe() => Wiped = true;
        public void Dispose() { }
    }
    static readonly FakeSettings Settings = new();
    static readonly FakeRatings Ratings = new();
    static readonly ApiBridge Bridge = new(Path.Combine(Fixtures.Root, "web"), Settings, new FakeStats(), Ratings,
        new(() => new LiveState { Phase = GamePhase.Loading }, () => (true, 7), () => "me-id", () => 96 * 1048576));
    static (int Status, string Text, ApiReply Reply) Ask(string path, string method = "GET", string body = "")
    {
        var r = Bridge.HandleAsync(method, new Uri("https://frostline.local" + path), Encoding.UTF8.GetBytes(body)).GetAwaiter().GetResult();
        return (r.Status, Encoding.UTF8.GetString(r.Body), r);
    }

    // ── /api 轉接 ──

    [Test("統計路徑：正常、找不到、路徑不對、連不上")]
    public static void Stats()
    {
        Check.Equal((200, "{\"ok\":1}"), (Ask("/api/ak/data/versions.json").Status, Ask("/api/ak/data/versions.json").Text));
        Check.Equal(404, Ask("/api/ak/data/none.json").Status);
        Check.Equal(400, Ask("/api/ak/data/versions.txt").Status, "不是 .json");
        Check.Equal(400, Ask("/api/ak/data%2F..%2F..%2Fx.json").Status, "想往上一層跑");
        Check.Equal(400, Ask("/api/ak/https%3A%2F%2Fevil.example%2Fx.json").Status, "想指定別的網站");
        var down = Ask("/api/ak/data/down.json");
        Check.Equal(502, down.Status);
        Check.True(JsonDocument.Parse(down.Text).RootElement.GetProperty("error").GetString()!.Contains("連不上"));
        Check.Equal(404, Ask("/api/tw/champion/22").Status, "台服整理過的資料不整份給網頁");
    }

    [Test("圖片：可以永久快取，只接受 assets/ 開頭")]
    public static void Images()
    {
        var r = Ask("/api/img/assets/champion/1.webp").Reply;
        Check.Equal("image/webp", r.ContentType);
        Check.True(r.Headers.Contains("max-age=31536000, immutable"));
        Check.Equal(400, Ask("/api/img/secret/1.webp").Status);
        Check.Equal(404, Ask("/api/img/assets/none.webp").Status);
        Check.Equal("image/jpeg", Ask("/api/splash/22").Reply.ContentType);
        Check.Equal(400, Ask("/api/splash/abc").Status);
    }

    [Test("設定：讀、改、壞掉的內容；網頁自己改的不用再通知網頁")]
    public static void SettingsRoute()
    {
        var fromPage = new List<bool>();
        Settings.Changed += (_, _) => fromPage.Add(ApiBridge.FromPage);
        var r = Ask("/api/settings", "PUT", "{\"theme\":\"dark\"}");
        Check.Equal("dark", JsonDocument.Parse(r.Text).RootElement.GetProperty("theme").GetString());
        Check.Equal("dark", JsonDocument.Parse(Ask("/api/settings").Text).RootElement.GetProperty("theme").GetString());
        Settings.Update(s => s with { AutoAccept = !s.AutoAccept });
        Check.True(fromPage.SequenceEqual([true, false]));
        Check.Equal(400, Ask("/api/settings", "PUT", "不是 JSON").Status);
        Check.Equal(400, Ask("/api/settings", "PUT", "[1]").Status);
        Check.Equal(405, Ask("/api/settings", "DELETE").Status);
    }

    [Test("對局、關於、隱藏分")]
    public static void Others()
    {
        Check.Equal("loading", JsonDocument.Parse(Ask("/api/live").Text).RootElement.GetProperty("phase").GetString());
        var about = JsonDocument.Parse(Ask("/api/about").Text).RootElement;
        Check.Equal((38, 96), (about.GetProperty("cacheMB").GetInt32(), about.GetProperty("memoryMB").GetInt32()));
        var overview = JsonDocument.Parse(Ask("/api/rating/overview").Text).RootElement;
        Check.Equal("me-id", overview.GetProperty("me").GetString());
        Check.Equal(7, overview.GetProperty("fill").GetProperty("today").GetInt32(), "補資料進度要併進去");
        Check.Equal(200, Ask("/api/rating/find?q=" + Uri.EscapeDataString("霜降 時分&x")).Status);
        Check.Equal("霜降 時分&x", Ratings.Asked);
        Check.Equal(200, Ask("/api/rating/player/p1").Status);
        Check.Equal(404, Ask("/api/rating/player/nobody").Status);
        Check.Equal(405, Ask("/api/rating/wipe").Status, "清除不可以用 GET");
        Check.Equal(200, Ask("/api/rating/wipe", "POST").Status);
        Check.True(Ratings.Wiped);
        Check.Equal(404, Ask("/api/nothing").Status);
    }

    [Test("出錯時的紀錄不會寫到玩家代號")]
    public static void LogKeepsSecrets()
    {
        var lines = new List<string>();
        Log.Echo = lines.Add;
        try { Check.Equal(500, Ask("/api/rating/player/secret-id").Status); }
        finally { Log.Echo = null; }
        Check.Equal(1, lines.Count);
        Check.True(!lines[0].Contains("secret"), lines[0]);
    }

    [Test("網頁檔案：首頁、類型、不能跑出資料夾")]
    public static void WebFiles()
    {
        var home = Ask("/").Reply;
        Check.Equal("text/html; charset=utf-8", home.ContentType);
        Check.True(home.Headers.Contains("Content-Security-Policy: default-src 'self'"));
        Check.Equal("text/javascript; charset=utf-8", Ask("/js/main.js").Reply.ContentType);
        Check.Equal(404, Ask("/..%2Fdocs%2F架構.md").Status);
        Check.Equal(404, Ask("/%5C..%5C..%5Cdocs%5C架構.md").Status);
        Check.Equal(404, Ask("/C:%5CWindows%5Cwin.ini").Status);
    }

    // ── 小東西 ──

    [Test("視窗位置：太大會縮、跑出去會推回來、壞檔用預設")]
    public static void Place()
    {
        var work = new PixelRect(0, 0, 3840, 2088);
        Check.Equal(new PixelRect(1600, 588, 2240, 1500), UiState.Fit(new(3000, 1500, 2240, 1500), work));
        Check.Equal(new PixelRect(0, 0, 3840, 2088), UiState.Fit(new(-50, -20, 5000, 3000), work));
        new UiState(1, 2, 3, 4, true, true, true, new(5, 6, 7, 8)).Save();
        Check.Equal(new UiState(1, 2, 3, 4, true, true, true, new(5, 6, 7, 8)), UiState.Load());
        Check.Equal(new PixelRect(2540, 700, 1300, 1390), UiState.First(new(1600, 700, 2240, 1500), work, 1300, 1390), "靠齊另一種大小的右上角");
        Check.Equal(new PixelRect(2444, 349, 1300, 1390), UiState.First(null, work, 1300, 1390), "都沒開過就靠右");
        File.WriteAllText(Path.Combine(Paths.Data, "window.json"), "{壞掉");
        Check.Equal(new UiState(), UiState.Load());
    }

    [Test("開機啟動：打開才寫、關掉就刪，搬了位置會跟著改，使用者自己刪掉的不補（寫在測試專用的位置）")]
    public static void StartWithWindows()
    {
        const string key = @"Software\FrostlineTest";
        try
        {
            Startup.Set(true, key);
            using (var k = Registry.CurrentUser.OpenSubKey(key, true))
            {
                var here = (string)k!.GetValue("Frostline")!;
                Check.True(here.EndsWith("\" --minimized"));
                k.SetValue("Frostline", "\"D:\\舊位置\\Frostline.exe\" --minimized");
                Startup.Follow(key);
                Check.Equal(here, k.GetValue("Frostline"));
                k.DeleteValue("Frostline");
                Startup.Follow(key);
                Check.True(k.GetValue("Frostline") is null, "自己刪掉的不補");
            }
            Startup.Set(false, key);
            Startup.Set(false, key); // 重複關不會出錯
            using (var k = Registry.CurrentUser.OpenSubKey(key)) Check.True(k!.GetValue("Frostline") is null);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
    }

    [Test("對局中：優先權降一級並進省電模式，打完還原")]
    public static void GameMode()
    {
        (ProcessPriorityClass, uint) Now()
        {
            using var me = Process.GetCurrentProcess();
            var state = new Native.PowerThrottling { Version = 1 };
            Check.True(GetProcessInformation(Native.GetCurrentProcess(), 4, ref state, 12), "讀不到省電狀態");
            return (me.PriorityClass, state.StateMask);
        }
        try
        {
            Power.SetGameMode(true);
            Check.Equal((ProcessPriorityClass.BelowNormal, 1u), Now(), "對局中");
        }
        finally { Power.SetGameMode(false); }
        Check.Equal((ProcessPriorityClass.Normal, 0u), Now(), "打完");
    }
    [DllImport("kernel32.dll")] static extern bool GetProcessInformation(nint process, int kind, ref Native.PowerThrottling value, int size);

    [Test("程式圖示：每個尺寸都有，系統匣要的大小都做得出來")]
    public static void IconFile() => OnUi(() =>
    {
        var frames = ((BitmapFrame)AppIcon.ForWindow()).Decoder.Frames;
        Check.Equal("16,20,24,32,40,48,64,256", string.Join(',', frames.Select(f => f.PixelWidth).Order()));
        foreach (var size in (int[])[16, 20, 24, 28, 32, 40, 300])
        {
            var icon = AppIcon.CreateHandle(size);
            Check.True(icon != 0, $"{size}");
            Native.DestroyIcon(icon);
        }
    });

    // ── 浮窗 ──

    [Test("隱藏分浮窗：載入出現、進場倒數後收、快速鍵切換後不再自動收")]
    public static void Gate()
    {
        var g = new RatingsGate();
        g.Toggle();
        Check.True(!g.Open && !g.Usable, "不在對局時按了沒反應");
        Check.True(!g.Enter(GamePhase.Loading) && g.Open);
        Check.True(g.Enter(GamePhase.Game) && g.Open, "進場先留著並開始倒數");
        Check.True(!g.Enter(GamePhase.Game), "同一個階段不重複倒數");
        g.TimeUp();
        Check.True(!g.Open);
        g.Toggle(); Check.True(g.Open); g.TimeUp(); Check.True(g.Open, "自己叫出來的不會自動收");
        g.Enter(GamePhase.Ended); Check.True(!g.Open && !g.Usable);

        var late = new RatingsGate();
        Check.True(!late.Enter(GamePhase.Game) && !late.Open, "打到一半才開霜線，不自己跳出來");
        late.Toggle(); Check.True(late.Open);

        var early = new RatingsGate();
        early.Enter(GamePhase.Loading); early.Toggle();
        Check.True(!early.Enter(GamePhase.Game) && !early.Open, "載入時就收掉的，進場不會又出現");
    }

    [Test("浮窗位置：跟著遊戲視窗大小，而且不會跑出遊戲畫面")]
    public static void RatingsPlace()
    {
        var size = new Size(484, 490);
        Check.Equal(new PixelRect(48, 590, 968, 980), OverlayController.RatingsPlace(new(0, 0, 3840, 2160), size, null));
        Check.Equal(new PixelRect(124, 345, 484, 490), OverlayController.RatingsPlace(new(100, 50, 1920, 1080), size, null));
        Check.Equal(new PixelRect(1920 - 484, 1080 - 490, 484, 490), OverlayController.RatingsPlace(new(0, 0, 1920, 1080), size, [.99, .99]));
    }

    [Test("看不看得到遊戲：不是正在用的視窗也算；被別的視窗蓋到卡片、縮小、藏起來才不算；旁邊的視窗、點不到的浮窗不算蓋住")]
    public static void SeesGame() => OnUi(() =>
    {
        const uint only = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
        // 都放在螢幕外。遊戲在 (-9000, -8000)，1280×720
        nint game = FakeClient(), layer = FakeClient(), other = CreateWindowExW(Native.WS_EX_TOOLWINDOW, "Static", "別的程式", unchecked((int)0x80000000), -7700, -8000, 1280, 720, 0, 0, 0, 0);
        void Put(int x, int y) => Native.SetWindowPos(other, 0, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        try
        {
            Check.True(!Frostline.Live.WindowFinder.IsSeen(0) && !Frostline.Live.WindowFinder.IsSeen(game), "沒開、還藏著");
            ShowWindow(game, Visible); ShowWindow(other, Visible);
            Put(-7700, -8000);
            Check.True(Native.GetForegroundWindow() != game && Frostline.Live.WindowFinder.IsSeen(game), "在旁邊用別的程式");
            Put(-9000, -7480);
            Check.True(Frostline.Live.WindowFinder.IsSeen(game), "只蓋到卡片下面");
            Put(-8500, -7900);
            Check.True(!Frostline.Live.WindowFinder.IsSeen(game), "蓋到卡片");
            Native.SetWindowPos(game, 0, 0, 0, 0, 0, only);
            Check.True(Frostline.Live.WindowFinder.IsSeen(game), "那個視窗到遊戲後面去了");
            ShowWindow(layer, Visible); Native.SetWindowPos(layer, 0, 0, 0, 0, 0, only);
            Check.True(Frostline.Live.WindowFinder.IsSeen(game), "Discord、顯示卡的浮窗鋪滿整個螢幕，不算蓋住");
            ShowWindow(game, Minimized);
            Check.True(!Frostline.Live.WindowFinder.IsSeen(game), "縮小");
        }
        finally { DestroyWindow(game); DestroyWindow(layer); DestroyWindow(other); }
    });

    [Test("認得出遊戲視窗，量的是不含外框的畫面範圍")]
    public static unsafe void FindGame() => OnUi(() =>
    {
        // 自己開一個同類別名稱、放在螢幕外、不顯示的視窗，不碰真的遊戲
        fixed (char* name = "RiotWindowClass")
        {
            var kind = new WindowClass { Procedure = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"), Name = name };
            Check.True(RegisterClassW(ref kind) != 0);
            var window = CreateWindowExW(0, "RiotWindowClass", "假遊戲", 0x00CF0000, -9000, -8000, 1000, 700, 0, 0, 0, 0);
            Check.True(window != 0);
            Native.GetWindowRect(window, out var outer);
            var area = GameWindow.Area(window)!.Value;
            Check.True(area.Left > outer.Left && area.Top > outer.Top && area.Right < outer.Right && area.Bottom < outer.Bottom, "要扣掉外框");
            DestroyWindow(window);
        }
        using var other = new HwndSource(new HwndSourceParameters("別的程式") { Width = 900, Height = 700, WindowStyle = unchecked((int)0x80000000) });
        Check.True(GameWindow.Area(other.Handle) is null, "別的程式不算");
        Check.True(GameWindow.Area(0) is null);
    });
    [StructLayout(LayoutKind.Sequential)]
    unsafe struct WindowClass { public uint Style; public nint Procedure; public int ClassExtra, WindowExtra; public nint Instance, Icon, Cursor, Background; public char* Menu, Name; }
    [DllImport("user32.dll")] static extern ushort RegisterClassW(ref WindowClass kind);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(int ex, string kind, string title, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint extra);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int how);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern nint GetProcAddress(nint module, string name);

    [Test("海克斯浮窗：位置由卡片外框換算，包住每張卡片、不互相重疊，也不超出畫面")]
    public static void AugmentLabels()
    {
        foreach (var (width, height) in ((int, int)[])[(3840, 2160), (1920, 1080), (2560, 1600), (3440, 1440), (1366, 768)])
            foreach (var cards in (int[])[3, 4])
            {
                double spacing = cards == 3 ? .340 : .3556;
                var offers = Enumerable.Range(0, cards).Select(i => new LiveOffer(i, "", "A", .01, null, i == 0,
                    (int)Math.Round(width / 2.0 + (i - (cards - 1) / 2.0) * spacing * height - .148 * height), (int)Math.Round(.180 * height), (int)Math.Round(.296 * height), (int)Math.Round(.482 * height))).ToList();
                var areas = offers.Select(AugmentsView.Area).ToList();
                var where = $"{width}×{height}、{cards} 張";
                foreach (var (o, area) in offers.Zip(areas))
                {
                    Check.Near(o.Left + o.Width / 2.0, area.Left + area.Width / 2, .01, where + "對齊卡片中間");
                    Check.True(area.Left < o.Left && area.Right > o.Left + o.Width && area.Top < o.Top && area.Bottom > o.Top + o.Height, where + "包住整張卡片，光才不會被切掉");
                    Check.True(area.Left >= 0 && area.Right <= width && area.Top >= 0 && area.Bottom <= height, where + "不出畫面");
                }
                foreach (var (a, b) in areas.Zip(areas.Skip(1))) Check.True(a.Right < b.Left, where + "不重疊");
                var view = OnUi(() => { var v = new AugmentsView(); v.Update(offers, true, true); return (v.Bounds, v.Unit); });
                Check.Near(height / 1080.0, view.Unit, .003, where + "縮放");
                Check.True(view.Bounds.Left <= areas[0].Left && view.Bounds.Right >= areas[^1].Right - 1 && view.Bounds.Top <= areas[0].Top, where + "整個浮窗包住每一張");
            }
    }

    [Test("評級叫法：夯～拉完了 與 S～D 可以切換，沒有評級寫 —")]
    public static void TierNames()
    {
        Check.Equal("夯 頂級 人上人 NPC 拉完了", string.Join(" ", "SABCD".Select(t => Tiers.Name($"{t}", true))));
        Check.Equal("S A B C D", string.Join(" ", "SABCD".Select(t => Tiers.Name($"{t}", false))));
        Check.Equal("— —", $"{Tiers.Name(null, true)} {Tiers.Name("", false)}");
    }

    [Test("兩隊誰強：差距小於 √(誤差₁²＋誤差₂²) 就說差不多強，少一隊就不說")]
    public static void CompareTeams()
    {
        static string Say(TeamRating? mine, TeamRating? their) => RatingsView.Compare([new("red", false, their, []), new("blue", true, mine, [])]);
        Check.Equal("兩隊差不多強", Say(new(1549, 30), new(1500, 40)), "差 49，合起來的誤差是 50");
        Check.Equal("我方平均高 50 分", Say(new(1550, 30), new(1500, 40)));
        Check.Equal("對面平均高 61 分", Say(new(1500, 30), new(1561, 40)));
        Check.Equal("兩隊差不多強", Say(new(1500, 100), new(1600, 100)), "差 100 分也可能只是誤差");
        Check.Equal("", Say(new(1500, 30), null));
        Check.Equal("", RatingsView.Compare([]));
    }

    [Test("浮窗：沒有分數的人寫最近勝率，沒有戰績才說原因")]
    public static void WordsWithoutRating()
    {
        static string Say(string state, params int[] recent) => RatingsView.Reason(new("p", null, state == "hidden", false, 1, null, false, state, null, recent.Length == 0 ? null : new(300, recent, .5, 0, null)));
        int[] twenty = [.. Enumerable.Repeat(1, 11), .. Enumerable.Repeat(0, 9)];
        Check.Equal("近 20 場 55%", Say("few", twenty));
        Check.Equal("近 20 場 55%", Say("off", twenty));
        Check.Equal("近 3 場 67%", Say("private", 1, 1, 0));
        Check.Equal("近 1 場 0%", Say("error", 0));
        Check.Equal("計算中", Say("loading", twenty), "馬上就有分數，不要閃一下別的");
        Check.Equal("沒有資料 沒有資料 戰績不公開 沒查到 不查 計算中", string.Join(' ', new[] { "few", "off", "private", "error", "hidden", "loading" }.Select(s => Say(s))));
    }

    [Test("浮窗：試算中、通過、不通過，三種狀態畫出來都不一樣，內容沒變就不重畫")]
    public static void TrustOnOverlay() => OnUi(() =>
    {
        byte[] Shot(string trust)
        {
            var full = Sample(GamePhase.Loading) with { Trust = trust };
            if (trust == "failed") full = full with { Teams = [.. full.Teams.Select(t => t with { Rating = null, Players = [.. t.Players.Select(p => p.Hidden ? p : p with { Rating = null, RatingState = "off" })] })] };
            var v = new RatingsView(new(new FakeStats()));
            v.Update(full, animate: false);
            v.Measure(v.DesignSize); v.Arrange(new Rect(v.DesignSize));
            v.Update(full, animate: false);
            Check.True(v.IsArrangeValid, "一樣就不重畫");
            var b = new System.Windows.Media.Imaging.RenderTargetBitmap(500, 520, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            b.Render(v);
            return AppIcon.Png(b);
        }
        var (trial, passed, failed) = (Shot("trial"), Shot("passed"), Shot("failed"));
        Check.True(!trial.SequenceEqual(passed) && !passed.SequenceEqual(failed));
    });

    static LiveState Sample(GamePhase phase, int rated = 10, bool augments = false)
    {
        var full = JsonSerializer.Deserialize<LiveState>(Fixtures.Bytes("ui/live.json"), Json.Options)!;
        var n = 0;
        var offers = full.Augments!.Offers.Select((o, i) => o with { Left = -9000 + i * 400, Top = -8800, Width = 355, Height = 578 }).ToList();
        return full with
        {
            Phase = phase, Augments = augments ? new(2, offers) : null,
            Teams = [.. full.Teams.Select(t => t with { Players = [.. t.Players.Select(p => n++ < rated ? p : p with { Rating = null, RatingState = "loading" })] })],
        };
    }

    [Test("浮窗流程：遊戲不在前景就藏、沒有內容就關掉、穿透不搶焦點、內容沒變不重畫")]
    public static void OverlayFlow() => OnUi(() =>
    {
        // 「遊戲畫面」放在螢幕外，測試時使用者看不到
        PixelRect? game = null;
        var settings = new FakeSettings();
        settings.Update(s => s with { Motion = "off" });
        using var keys = new HwndSource(new HwndSourceParameters("測試快速鍵") { WindowStyle = unchecked((int)0x80000000) });
        using var c = new OverlayController(settings, new FakeStats(), keys.Handle, () => game, () => 0);

        c.Update(Sample(GamePhase.Idle));
        Check.Equal(0, Overlays().Count, "閒置時沒有浮窗");
        c.Update(Sample(GamePhase.Loading, 2));
        Check.Equal(0, Overlays().Count, "遊戲還沒到前景，不建立視窗");

        game = new(-9600, -9000, 1920, 1080);
        var front = Native.GetForegroundWindow();
        c.Arrange();
        var window = Overlays().Single();
        Check.True(window.IsVisible);
        Native.GetWindowRect(window.Handle, out var at);
        Check.Equal(OverlayController.RatingsPlace(game.Value, ((RatingsView)window.Content).DesignSize, null), at, "實際像素位置");
        var style = (int)Native.GetWindowLongPtrW(window.Handle, Native.GWL_EXSTYLE);
        const int must = Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | 8 /* 最上層 */;
        Check.Equal(must, style & must, "穿透、透明、不搶焦點、不進 Alt+Tab、最上層");
        Check.True(Native.GetForegroundWindow() != window.Handle, "沒有搶走焦點");
        Check.Equal(front, Native.GetForegroundWindow(), "前景視窗沒有換人");

        var view = (RatingsView)window.Content;
        window.UpdateLayout();
        c.Update(Sample(GamePhase.Loading, 2));
        Check.True(view.IsArrangeValid, "內容一樣就不重畫");
        c.Update(Sample(GamePhase.Loading, 10));
        Check.True(!view.IsArrangeValid, "有新分數才重畫");

        game = null; c.Arrange();
        Check.True(!window.IsVisible, "切到別的程式就藏起來");
        game = new(-9600, -9000, 1920, 1080); c.Arrange();
        Check.True(window.IsVisible);

        c.Update(Sample(GamePhase.Game, augments: true));
        Check.Equal(2, Overlays().Count, "海克斯是另一個浮窗");
        game = null; c.Arrange();
        Check.Equal(0, Overlays().Count(w => w.IsVisible), "切到別的程式，海克斯的標籤也要藏起來");
        game = new(-9600, -9000, 1920, 1080); c.Arrange();
        Check.Equal(2, Overlays().Count(w => w.IsVisible), "切回來兩個都還在");
        c.Update(Sample(GamePhase.Game));
        Check.True(Overlays().Single(w => w != window) is { IsVisible: false }, "選完海克斯先藏起來，同一局還會用到");
        Pump(TimeSpan.FromSeconds(6.3));
        Check.True(Overlays().Single() != window, "進場 6 秒後收起，而且是真的關掉");
        c.Toggle(); Check.Equal(1, Overlays().Count(w => w.IsVisible), "Alt+` 叫出來");
        settings.Update(s => s with { OverlayRatings = false, OverlayAugments = false }); c.Arrange();
        Check.Equal(0, Overlays().Count, "設定關掉就不出現");
    });

    [Test("換出裝的提醒：選了海克斯、核心三件換了才出現，買裝備造成的不算；他買過推薦裡沒有的，這一場就不再出現，正在提醒的也馬上收；第一次給的、多買一件、三件都買齊了不出現；放在遊戲上方正中間，約 8 秒自己收；收回選擇、設定關掉、打完都收掉；沒有圖就不出現")]
    public static void BuildHint() => OnUi(() =>
    {
        PixelRect? game = new(-9600, -9000, 1920, 1080);
        var white = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, Enumerable.Repeat((byte)255, 8 * 8 * 3).ToArray(), 8 * 3);
        var (settings, stats) = (new FakeSettings(), new FakeStats { Picture = AppIcon.Png(white) });
        settings.Update(s => s with { Motion = "off", OverlayRatings = false });
        using var keys = new HwndSource(new HwndSourceParameters("測試快速鍵") { WindowStyle = unchecked((int)0x80000000) });
        using var c = new OverlayController(settings, stats, keys.Handle, () => game, () => 0);
        int[] crit = [3032, 3085, 3031], ap = [3118, 4005, 4628], hit = [3153, 3085, 3031];
        var more = 0.0;   // 手上的海克斯讓各流派多贏多少
        var own = false;  // 買過推薦裡沒有的
        int After(int[] core, int picks, params int[] bought)
        {
            var sample = Sample(GamePhase.Game);
            c.Update(sample with { Picked = [.. Enumerable.Range(1, picks)], Build = sample.Build! with { Core = core, Items = core, Bought = bought, OwnWay = own }, Ways = [.. sample.Ways!.Select(w => w with { Rate = w.Rate + more })] });
            Let(150); // 圖是在背景讀的
            return Overlays().Count;
        }
        c.Update(Sample(GamePhase.Loading) with { Build = null });
        Check.Equal(0, After(crit, 0), "第一次給的那套");
        Check.Equal(0, After(crit, 1), "選了，但不用換");
        Check.Equal(0, After(crit, 1, 3032), "照著買了一件");
        Check.Equal(0, After([3085, 3032, 3031], 1, 3032), "同樣三件，只換了先後");
        Shown(After(ap, 2));
        var window = Overlays().Single();
        Native.GetWindowRect(window.Handle, out var at);
        Check.True(window.Content is BuildHintView && at.Width == 2 * 160 + 3 * 72 - 28 && Math.Abs(at.Left + at.Width / 2 - (-9600 + 960)) <= 1 && at.Top > -9000 && at.Bottom < -9000 + .11 * 1080, $"在正中間、不壓到海克斯的評級，兩邊留了流派和勝率的位置：{at}");
        const int must = Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE;
        Check.Equal(must, (int)Native.GetWindowLongPtrW(window.Handle, Native.GWL_EXSTYLE) & must, "穿透、不搶焦點");
        game = null; c.Arrange();
        Check.True(!window.IsVisible, "切到別的程式就藏起來");
        game = new(-9600, -9000, 1920, 1080); c.Arrange();
        Check.True(window.IsVisible);

        Check.Equal(0, After(crit, 1), "剛才那張其實還沒選，不必再叫人換回來");
        Shown(After(ap, 2));
        Shown(After(ap, 2, 3118), "提醒的時候買了一件，繼續秀");
        Shown(After([4005, 4628, 3118], 2, 3118), "只換了先後，繼續秀");
        Check.True(Shine((BuildHintView)Overlays().Single().Content) is [< .6, > .99, > .99], "變暗的還是買了的那一件");
        Pump(TimeSpan.FromSeconds(8.2));
        Check.True(Soon(() => Overlays().Count == 0, 1000), "看過就收");
        Check.Equal(0, After(ap, 3), "已經在出那一套了");
        more = .03;
        Check.Equal(0, After(ap, 3), "只有勝率變了");
        Shown(After(crit, 4), "換回第一套也要說");
        settings.Update(s => s with { OverlayAugments = false }); c.Arrange();
        Check.Equal(0, Overlays().Count, "設定關掉");
        settings.Update(s => s with { OverlayAugments = true });
        Check.Equal(0, After(hit, 4, 3153), "海克斯沒變，是買了裝備才換的：他自己決定的，不用說");
        Check.Equal(0, After(crit, 5, crit), "三件都買齊了，沒有要他改什麼");
        Shown(After(ap, 6));
        own = true;
        Check.Equal(0, After(ap, 6), "提醒到一半買了別的，馬上收");
        Check.Equal(0, After(hit, 7) + After(crit, 8), "他有自己的出法，再選海克斯也不說");
        own = false;
        Shown(After(ap, 9), "下一場照樣說");
        c.Update(Sample(GamePhase.Ended));
        Check.Equal(0, Overlays().Count, "打完就收");
        After(crit, 0);
        stats.Picture = [1, 2, 3];
        Check.Equal(0, After(ap, 1), "圖壞掉");
    });

    [Test("換出裝的提醒：左邊寫流派、右邊寫這一套的勝率，貼著最外側的菱形，金線從字的外側才開始；勝率變了會重寫，不知道勝率就只有圖")]
    public static void BuildHintWords() => OnUi(() =>
    {
        var white = new DrawingImage(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        ImageSource[] three = [white, white, white];
        var view = new BuildHintView();
        (List<Rect> Words, List<Rect> Lines, List<Rect> Diamonds) With((string, double?)? way)
        {
            view.Update(three, [false, false, false], way);
            view.Measure(view.DesignSize); view.Arrange(new Rect(view.DesignSize));
            List<Rect> Of(Func<GeometryDrawing, Rect, bool> which) => [.. Drawn(view).Where(d => d.What is GeometryDrawing g && which(g, d.At)).Select(d => d.At).OrderBy(r => r.Left)];
            // 字有描邊和填色兩層，只看填色的
            return (Of((g, _) => g is { Pen: null, Geometry: not (RectangleGeometry or EllipseGeometry) }), Of((_, at) => at.Height < 1.01), Of((_, at) => Math.Abs(at.Width - at.Height) < .01 && at.Width < 12));
        }
        var (words, lines, diamonds) = With(("坦克", .5518));
        var width = view.DesignSize.Width;
        Check.Equal((2, 2, 4), (words.Count, lines.Count, diamonds.Count));
        Check.True(diamonds[0].Left - words[0].Right is > 4 and < 14 && words[1].Left - diamonds[3].Right is > 4 and < 14, "字貼著最外側的菱形");
        Check.True(words[0].Left - lines[0].Right is > 8 and < 20 && lines[1].Left - words[1].Right is > 8 and < 20, "金線在字的外側");
        Check.True(lines[0].Left == 0 && Math.Abs(lines[1].Right - width) < .01 && lines.All(l => l.Width > 40), "淡到兩端，而且看得出是線");
        Check.Near(width / 2, (diamonds[0].Left + diamonds[3].Right) / 2, .01, "圖還是在正中間");
        Check.True(With(("坦克", .0518)).Words[1].Width < words[1].Width - 5 && With(("AP", .5518)).Words[0].Width < words[0].Width - 5, "換了要重寫");
        Check.Equal(2, With(("attack_damage_carry", .5518)).Words.Count, "沒有中文名的流派寫代號，再長也畫得出來");

        (words, lines, diamonds) = With(null);
        Check.Equal((0, 2, 2 * 112 + 3 * 72 - 28.0), (words.Count, lines.Count, view.DesignSize.Width), "不知道勝率");
        Check.True(diamonds[0].Left - lines[0].Right is > -6 and < 0, "金線直接接到菱形");

        var sample = Sample(GamePhase.Game);
        Check.Equal(("暴擊", .4825), OverlayController.Way(sample)!.Value);
        Check.True(OverlayController.Way(sample with { Ways = null }) is null && OverlayController.Way(sample with { Build = null }) is null);

        // 對面的傷害：只有左邊一組字，右邊不寫數字
        (words, lines, diamonds) = With(("對面物理", null));
        Check.Equal((1, 2, 4), (words.Count, lines.Count, diamonds.Count));
        Check.True(diamonds[0].Left - words[0].Right is > 4 and < 14 && words[0].Left - lines[0].Right is > 8 and < 20, "字的位置和平常一樣");
        Check.True(lines[1].Left - diamonds[3].Right is > -6 and < 0 && Math.Abs(lines[1].Right - view.DesignSize.Width) < .01, "右邊的金線直接接到菱形");
        Check.Near(lines[0].Width, lines[1].Width, .5, "兩邊的金線一樣長，字和圖合起來才在正中間");
        Check.True(view.DesignSize.Width < width - 40, "右邊沒有字就不留空");
        Check.Equal(("對面物理", "對面魔法"), (OverlayController.Foe(new(.7, [], [])), OverlayController.Foe(new(.3, [], []))));
    });

    [Test("對面的傷害：開打後提醒一次換上了哪幾件，約 8 秒自己收；載入時、沒有換、設定關掉都不出現；一場只說一次，下一場再說；提醒到一半又換了一套，就改成那一套；兩個一起來，先說換了哪一套，說完再說對面")]
    public static void FoeHint() => OnUi(() =>
    {
        PixelRect? game = new(-9600, -9000, 1920, 1080);
        var white = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, Enumerable.Repeat((byte)255, 8 * 8 * 3).ToArray(), 8 * 3);
        var settings = new FakeSettings();
        settings.Update(s => s with { Motion = "off", OverlayRatings = false });
        using var keys = new HwndSource(new HwndSourceParameters("測試快速鍵") { WindowStyle = unchecked((int)0x80000000) });
        using var c = new OverlayController(settings, new FakeStats { Picture = AppIcon.Png(white) }, keys.Handle, () => game, () => 0);
        var own = false;   // 買過推薦裡沒有的
        int After(GamePhase phase, int[] guards, int[]? core = null, params int[] bought)
        {
            var sample = Sample(phase);
            c.Update(sample with
            {
                Foes = new(.8, guards, [.. guards.Select(i => $"{i}.webp")]), Picked = core is null ? [] : [1],
                Build = sample.Build! with { Core = core ?? sample.Build.Core, Items = [.. core ?? sample.Build.Core, .. guards], Bought = bought, OwnWay = own },
            });
            Let(150); // 圖是在背景讀的
            return Overlays().Count;
        }
        int Wide() { Native.GetWindowRect(Overlays().Single().Handle, out var at); return at.Width; }

        Check.Equal(0, After(GamePhase.Loading, [3047, 3143]), "載入畫面先不說");
        Check.Equal(0, After(GamePhase.Game, []), "沒有換");
        Shown(After(GamePhase.Game, [3047, 3143]));
        Native.GetWindowRect(Overlays().Single().Handle, out var place);
        var foe = Wide();
        Check.True(Math.Abs(place.Left + place.Width / 2 - (-9600 + 960)) <= 1 && place.Bottom < -9000 + .11 * 1080, "在正中間、不壓到海克斯的評級");
        Shown(After(GamePhase.Game, [3143], null, 3047), "買了一件，繼續秀");
        Check.Equal(foe, Wide(), "還是那兩件");
        Pump(TimeSpan.FromSeconds(8.2));
        Check.True(Soon(() => Overlays().Count == 0, 1000), "看過就收");
        Check.Equal(0, After(GamePhase.Game, [3047, 3143]), "一場只說一次");

        After(GamePhase.Ended, []);
        Check.Equal(0, After(GamePhase.Loading, [3047, 3143]));
        Shown(After(GamePhase.Game, [3047, 3143]), "下一場再說");
        Shown(After(GamePhase.Game, [3047, 3143], [3118, 4005, 4628]), "換了一套");
        Check.True(Soon(() => Wide() > foe), "改成三件和那一套的勝率");

        After(GamePhase.Ended, []);
        Check.Equal(0, After(GamePhase.Game, []), "再下一場，一開始不用換");
        Shown(After(GamePhase.Game, [3047, 3143], [3118, 4005, 4628]), "拿了海克斯，核心換了，也變成要擋對面");
        var core = Wide();
        Check.True(core > foe, "先說換了哪一套");
        Shown(After(GamePhase.Game, [3047, 3143], [3118, 4005, 4628]));
        Check.Equal(core, Wide(), "還沒說完，不搶");
        Pump(TimeSpan.FromSeconds(8.2));
        Check.True(Soon(() => Overlays().Count == 1 && Wide() == foe, 1000), "接著說對面");
        Pump(TimeSpan.FromSeconds(8.2));
        Check.True(Soon(() => Overlays().Count == 0, 1000), "都說完了");

        After(GamePhase.Ended, []);
        own = true;
        Check.Equal(0, After(GamePhase.Game, [3047]), "他買過推薦裡沒有的，就不說了");
        own = false;

        c.Update(Sample(GamePhase.Ended));
        settings.Update(s => s with { OverlayAugments = false });
        Check.Equal(0, After(GamePhase.Loading, [3047]) + After(GamePhase.Game, [3047]), "設定關掉");
    });

    [Test("換出裝的提醒：已經買了的那幾件畫得比較暗，其他的一樣亮；買了新的會重畫")]
    public static void BuildHintBought() => OnUi(() =>
    {
        var white = new DrawingImage(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
        ImageSource[] three = [white, white, white];
        var view = new BuildHintView();
        double[] With(params bool[] bought)
        {
            view.Update(three, bought, null);
            view.Measure(view.DesignSize); view.Arrange(new Rect(view.DesignSize));
            return Shine(view);
        }
        Check.True(With(false, false, false).All(x => x > .99));
        Check.True(With(true, false, false) is [> .3 and < .6, > .99, > .99], string.Join(' ', With(true, false, false)));
    });

    /// <summary>提醒裡三張圖的正中間各有多亮。圖要用全白的。</summary>
    static double[] Shine(BuildHintView view)
    {
        var (width, height) = (view.DesignSize.Width * view.Scale, view.DesignSize.Height * view.Scale);
        var picture = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(view);
        // 中間那張在正中央，左右各差一張圖加一個間隔
        return [.. new[] { -72, 0, 72 }.Select(x =>
        {
            var one = new byte[4];
            picture.CopyPixels(new Int32Rect((int)(width / 2 + x * view.Scale), (int)(height / 2), 1, 1), one, 4, 0);
            return (one[0] + one[1] + one[2]) / 765.0;
        })];
    }

    [Test("分數到了，點會滑過去，最後停的位置和直接畫的一樣")]
    public static void Glide() => OnUi(() =>
    {
        byte[] Shot(RatingsView v)
        {
            v.Measure(v.DesignSize); v.Arrange(new Rect(v.DesignSize));
            var b = new System.Windows.Media.Imaging.RenderTargetBitmap(500, 520, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            b.Render(v);
            return AppIcon.Png(b);
        }
        var moving = new RatingsView(new(new FakeStats()));
        var still = new RatingsView(new(new FakeStats()));
        still.Update(Sample(GamePhase.Loading), animate: false);
        var target = Shot(still);
        moving.Update(Sample(GamePhase.Loading, 2), animate: false);
        moving.Update(Sample(GamePhase.Loading), animate: true);
        Check.True(!Shot(moving).SequenceEqual(target), "一開始還沒到");
        Pump(TimeSpan.FromMilliseconds(700));
        Check.True(Shot(moving).SequenceEqual(target), "420 毫秒後到位");
    });

    [Test("隱藏分關著：載入和對局都沒有浮窗、不占用 Alt+`，網頁問也沒有")]
    public static void RatingsOff() => OnUi(() =>
    {
        Features.Ratings = false;
        try
        {
            using var mine = new HwndSource(new HwndSourceParameters("甲") { WindowStyle = unchecked((int)0x80000000) });
            using var c = new OverlayController(new FakeSettings(), new FakeStats(), mine.Handle, () => new PixelRect(-9000, -8000, 1920, 1080), () => 0);
            foreach (var phase in (GamePhase[])[GamePhase.Select, GamePhase.Loading, GamePhase.Game])
            {
                c.Update(Sample(phase)); c.Toggle();
                var free = Native.RegisterHotKey(mine.Handle, 9, OverlayController.HotKey.Modifiers, OverlayController.HotKey.Key);
                if (free) Native.UnregisterHotKey(mine.Handle, 9);
                Check.True(free, $"{phase}：快速鍵沒有被占用");
                Check.True(Overlays().All(w => w.Content is not RatingsView), $"{phase}：沒有浮窗");
            }
            foreach (var path in (string[])["overview", "player/p1", "find?q=a"]) Check.Equal(404, Ask("/api/rating/" + path).Status, path);
        }
        finally { Features.Ratings = true; }
    });

    [Test("Alt+` 只在載入和對局時占用；被占用就略過")]
    public static void HotKey() => OnUi(() =>
    {
        using var mine = new HwndSource(new HwndSourceParameters("甲") { WindowStyle = unchecked((int)0x80000000) });
        using var other = new HwndSource(new HwndSourceParameters("乙") { WindowStyle = unchecked((int)0x80000000) });
        bool Free() { var ok = Native.RegisterHotKey(other.Handle, 9, OverlayController.HotKey.Modifiers, OverlayController.HotKey.Key); if (ok) Native.UnregisterHotKey(other.Handle, 9); return ok; }
        Check.Equal((0x4001u, 0xC0u), TestRunner.RealHotKey, "平常用的是 Alt+`");
        Check.True(Free(), "測試前這組快速鍵要是空的");
        using (var c = new OverlayController(new FakeSettings(), new FakeStats(), mine.Handle, () => null, () => 0))
        {
            c.Update(Sample(GamePhase.Select)); Check.True(Free(), "選角時還不占用");
            c.Update(Sample(GamePhase.Loading)); Check.True(!Free(), "載入時占用");
            c.Update(Sample(GamePhase.Ended)); Check.True(Free(), "打完就還回去");

            Native.RegisterHotKey(other.Handle, 9, OverlayController.HotKey.Modifiers, OverlayController.HotKey.Key);
            var lines = new List<string>();
            Log.Echo = lines.Add;
            c.Update(Sample(GamePhase.Loading)); c.Arrange(); c.Arrange();
            Log.Echo = null;
            Native.UnregisterHotKey(other.Handle, 9);
            Check.Equal(1, lines.Count(l => l.Contains("占用")), "被占用只記一次");
        }
        Check.True(Free(), "關掉後還回去");
    });

    // ── 選角浮窗 ──

    static LiveChampion Hero(int id, string? tier, double? rate, bool best = false, bool fits = false) => new(id, $"英雄{id}", tier, rate, 1, best || fits, fits);
    static LiveState Picking(LiveChampion[]? cards = null, LiveChampion[]? bench = null, LiveChampion? mine = null) => new()
    {
        Phase = GamePhase.Select, Supported = true, Cards = cards ?? [], Bench = bench ?? [], Teams = [Team(null, mine)],
    };
    /// <summary>自己這隊，最後一位是自己。</summary>
    static LiveTeam Team(params LiveChampion?[] heroes) => new("blue", true, null,
        [.. heroes.Select((c, i) => new LivePlayer($"p{i}", null, false, i == heroes.Length - 1, c?.Id ?? 0, null, false, "few", null, null, c))]);
    static string Words(LiveState state, bool mates = false) =>
        string.Join(' ', SelectView.Read(state).Where(p => p.Part == SelectView.Part.Mate == mates).Select(p => $"{p.Part}{p.Index}{p.Tier}{p.Rate}"));

    [Test("選角浮窗：卡片、候補席、自己的英雄各寫什麼；沒有資料的英雄不寫；別的階段什麼都沒有")]
    public static void SelectWords()
    {
        var cards = Picking([Hero(1, "T2", .4909), Hero(2, "T1", .524, true), Hero(3, null, null)]);
        Check.Equal("CardTier0T2 CardRate049.1 CardGlow1 CardTier1T1 CardRibbon1 CardRate152.4", Words(cards), "第三張沒有資料");
        Check.Equal("SeatTier1T0 SeatRate154.0 Mine0T350.0", Words(Picking(bench: [Hero(1, null, null), Hero(2, "T0", .54)], mine: Hero(3, "T3", .5))), "候補席和手上的");
        Check.Equal("CardRate050.0", Words(Picking([Hero(1, null, .49995)])), "分級認不得時勝率照寫；進位和網頁一樣");
        Check.Equal("SeatRate050.0", Words(Picking(bench: [Hero(1, null, .5)])));
        Check.Equal("CardRate050.0", Words(Picking([Hero(1, null, .5)], mine: Hero(1, "T1", .5))), "還在挑卡片時不寫手上那位，會疊在一起");
        Check.Equal("", Words(Picking([Hero(1, null, null)], [Hero(2, null, null)], Hero(3, null, null))));
        Check.Equal("", Words(Picking()));
        foreach (var phase in Enum.GetValues<GamePhase>().Where(p => p != GamePhase.Select)) Check.Equal("", Words(cards with { Phase = phase }), $"{phase}");

        // 候補席的金框：要比手上的好
        static bool Framed(double bench, double? mine) => Words(Picking(bench: [Hero(1, "T1", bench, true)], mine: Hero(2, "T1", mine))).Contains("SeatGlow");
        Check.True(Framed(.52, .51) && !Framed(.52, .52) && !Framed(.52, null), "一樣好、手上的沒有資料，都不標");
        Check.True(!Words(Picking(bench: [Hero(1, "T1", .52)], mine: Hero(2, "T0", .55, true))).Contains("Glow"), "手上的就是最好的");
        Check.Equal(20, SelectView.Read(Picking(bench: [.. Enumerable.Range(1, 12).Select(i => Hero(i, "T1", .5))])).Count, "候補席只有十格");
    }

    [Test("選角浮窗：左邊的隊友一人一列照順序寫，包括自己；還在挑的、沒有資料的留白，別人的位置不會因此跑掉")]
    public static void SelectMates()
    {
        var state = Picking() with { Teams = [new("red", false, null, [.. Team(Hero(8, "T0", .6)).Players]), Team(Hero(1, "T0", .561), null, Hero(3, null, null), Hero(4, null, .4999), Hero(5, "T3", .48))] };
        Check.Equal("Mate0T056.1 Mate350.0 Mate4T348.0", Words(state, mates: true));
        Check.True(SelectView.Read(state).Where(p => p.Part == SelectView.Part.Mate).All(p => p.Of == 5), "整組五個人一起置中");
        Check.Equal("", Words(Picking() with { Teams = [] }, mates: true));
        foreach (var phase in Enum.GetValues<GamePhase>().Where(p => p != GamePhase.Select)) Check.Equal("", Words(state with { Phase = phase }, mates: true), $"{phase}");
    }

    [Test("選角浮窗：最配隊友的那一位，勝率比手上的低也標，還會掛上小標；手上這位最配就標在自己的勝率旁邊；只看勝率的不掛小標")]
    public static void SelectFits()
    {
        Check.Equal("SeatTier0T1 SeatRate052.0 SeatGlow1 SeatTier1T3 SeatRibbon1 SeatRate148.0 Mine0T250.0",
            Words(Picking(bench: [Hero(1, "T1", .52), Hero(2, "T3", .48, fits: true)], mine: Hero(3, "T2", .5))), "勝率最低的最配");
        Check.True(!Words(Picking(bench: [Hero(1, "T1", .52, true)], mine: Hero(3, "T2", .5))).Contains("Ribbon"), "只看勝率");

        var held = Picking(bench: [Hero(1, "T1", .52)], mine: Hero(3, "T2", .5, fits: true));
        Check.Equal("SeatTier0T1 SeatRate052.0 Mine0T250.0", Words(held));
        static bool Mine(LiveState state) => SelectView.Read(state).Single(p => p.Part == SelectView.Part.Mine).Fits;
        Check.True(Mine(held) && !Mine(Picking(mine: Hero(3, "T2", .5, true))), "手上這位最配");
        Check.True(SelectView.Read(Picking([Hero(1, "T1", .52), Hero(2, "T3", .48, fits: true)])).Single(p => p.Part == SelectView.Part.CardRibbon) is { Index: 1, Fits: true }, "還在選卡片");
        Check.True(SelectView.Read(Picking([Hero(1, "T1", .52, true)])).Single(p => p.Part == SelectView.Part.CardRibbon) is { Fits: false });
    }

    [Test("選角浮窗：滑鼠停在隊友那一列，才在尾端畫出他該換成誰，不必換的掛「最配隊友」；沒指著誰、指著自己、算不出來、頭像還沒讀到都不畫；不碰到上下列、自己的英雄和按鈕，六個字的名字也一樣")]
    public static void SelectSwaps() => OnUi(() =>
    {
        ImageSource white = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, Enumerable.Repeat((byte)255, 8 * 8 * 3).ToArray(), 8 * 3);
        LiveChampion?[] five = [Hero(1, "T1", .5), Hero(2, "T2", .5), null, Hero(4, "T2", .5), Hero(5, "T3", .5)];
        LiveState With(params int[] rows)
        {
            var team = Team(five);
            return Picking() with { Teams = [team with { Players = [.. team.Players.Select((p, i) => rows.Contains(i) ? p with { Swap = Hero(9, "T0", .55) with { Name = "努努和威朗普" } } : p)] }] };
        }
        static bool Told(SelectView.Piece p) => p.Part is SelectView.Part.Swap or SelectView.Part.Stay;
        List<SelectView.Piece> Swaps(int pointed, Func<int, ImageSource?>? picture) => [.. SelectView.Read(With(0, 2), picture, pointed).Where(Told)];
        Check.Equal(0, Swaps(0, null).Count + Swaps(0, _ => null).Count, "頭像還沒讀到");
        Check.True(Swaps(0, id => id == 9 ? white : null) is [{ Part: SelectView.Part.Swap, Index: 0, Of: 5, Name: "努努和威朗普", Tier: "T0", Rate: "55.0" }]);
        Check.True(Swaps(2, _ => white) is [{ Index: 2, Of: 5 }], "還在挑的那位也照畫，位置照名單");
        Check.Equal((0, 0, 0), (Swaps(-1, _ => white).Count, Swaps(1, _ => white).Count, Swaps(7, _ => white).Count), "沒指著誰、那位算不出來、沒有那一列");
        Check.Equal(0, SelectView.Read(With(0, 2) with { Phase = GamePhase.Loading }, _ => white, 0).Count);
        var stays = Picking() with { Teams = [Team(Hero(1, "T1", .5, fits: true), Hero(2, "T2", .5), Hero(3, "T1", .5, fits: true))] };
        Check.True(SelectView.Read(stays, null, 0).Where(Told).ToList() is [{ Part: SelectView.Part.Stay, Index: 0, Of: 3 }], "不必換");
        Check.Equal((0, 0), (SelectView.Read(stays, null, 1).Count(Told), SelectView.Read(stays, null, 2).Count(Told)), "算不出來、指著自己");
        Check.Equal((3, 0, 0, 0), (SelectView.Mates(stays), SelectView.Mates(stays with { Phase = GamePhase.Loading }), SelectView.Mates(Picking() with { Teams = [Team(five)] }), SelectView.Mates(Picking())), "沒有話要說就不必看滑鼠");

        foreach (var height in (int[])[576, 720, 1080])
            for (var row = 0; row < 10; row++)
            {
                var v = new SelectView();
                var told = row < 5 ? SelectView.Read(With(row % 5), _ => white, row % 5).Where(Told).ToList() : [new(SelectView.Part.Stay, row % 5, 5)];
                Check.Equal(row == 4 ? 0 : 1, told.Count, "最後一位是自己");
                if (told.Count == 0) continue;
                v.Update(told);
                v.Fit(new(0, 0, height * 16 / 9, height));
                v.Scale = v.Unit;
                v.Measure(new(v.Bounds.Width, v.Bounds.Height)); v.Arrange(new(0, 0, v.Bounds.Width, v.Bounds.Height));
                var pixels = Pixels(v);
                var (left, top, right, bottom) = (double.MaxValue, double.MaxValue, 0.0, 0.0);
                for (var y = 0; y < v.Bounds.Height; y++)
                    for (var x = 0; x < v.Bounds.Width; x++)
                        if (pixels[(y * v.Bounds.Width + x) * 4 + 3] != 0)
                            (left, top, right, bottom) = (Math.Min(left, (x + v.Bounds.Left) / v.Unit), Math.Min(top, (y + v.Bounds.Top) / v.Unit), Math.Max(right, (x + v.Bounds.Left) / v.Unit), Math.Max(bottom, (y + v.Bounds.Top) / v.Unit));
                var middle = 441 + (row % 5 - 2) * 120;
                Check.True(top > middle - 58 && bottom < middle + 58, $"{height} 第 {row + 1} 列：上下 {top:0}～{bottom:0}，那一列的中心是 {middle}");
                Check.True(left > 440 && right < 880, $"{height} 第 {row + 1} 列：左右 {left:0}～{right:0}，左邊是隊友的字、右邊是「加成」按鈕");
            }
    });

    [Test("選角浮窗：隊友該換成誰的頭像先讀好；滑鼠停在他那一列才出現，只是經過不出現，移開、被蓋住就收；沒有話要說、設定關掉就不看滑鼠")]
    public static void SelectSwapLoads() => OnUi(() =>
    {
        var white = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, Enumerable.Repeat((byte)255, 8 * 8 * 3).ToArray(), 8 * 3);
        var (settings, stats) = (new FakeSettings(), new FakeStats { Picture = AppIcon.Png(white), Names = new() { [9] = ("英雄9", "nine.webp") } });
        settings.Update(s => s with { Motion = "off", OverlayRatings = false, OverlaySelect = false });
        var client = FakeClient();
        ShowWindow(client, Visible);
        // 假的滑鼠：指著第幾列，-1 是在客戶端外面或被蓋住
        var (row, asked) = (-1, 0);
        PixelPoint? Pointer(nint window)
        {
            asked++;
            Native.GetWindowRect(window, out var at);
            return row < 0 ? null : new() { X = at.Left + 100, Y = at.Top + (int)((SelectView.MateAt(row, 2).Y + 13) * at.Height / 1080) };
        }
        using var c = new OverlayController(settings, stats, 0, () => null, () => client, (_, _) => true, Pointer);
        try
        {
            var team = Team(Hero(1, "T1", .5), Hero(2, "T2", .5));
            var state = Picking() with { Teams = [team with { Players = [team.Players[0] with { Swap = Hero(9, "T0", .55) }, team.Players[1]] }] };
            c.Update(state); Let(150);
            Check.Equal((0, 0, 0), (Overlays().Count, stats.Images, asked), "設定關掉");
            settings.Update(s => s with { OverlaySelect = true });
            c.Update(state); Let(300);
            var view = (SelectView)Overlays().Single().Content;
            int Drawn() => VisualTreeHelper.GetChildrenCount(view);
            Check.Equal((3, 1), (Drawn(), stats.Images), "自己的英雄、兩個人的成績；頭像先讀好，還沒指著他就不畫");
            Wait(() => asked > 0, "開始看滑鼠");
            row = 0; Wait(() => Drawn() == 4, "滑鼠停在他那一列就出現");
            row = -1; Wait(() => Drawn() == 3, "移開就收");
            row = 1; Let(300); Check.Equal(3, Drawn(), "指著自己");
            row = 0; Wait(() => Drawn() == 4, "再移回來");
            c.Update(state); Check.Equal(4, Drawn(), "資料更新時還指著他，不會閃掉");
            c.Update(state with { Teams = [team] }); Check.Equal(3, Drawn(), "變成不知道該換誰");
            var before = asked; Let(300); Check.Equal(before, asked, "沒有話要說就不看滑鼠");
            c.Update(state); Check.Equal(3, Drawn(), "又有得換時，從沒有指著誰開始");
            Wait(() => Drawn() == 4, "滑鼠還在那裡就再出現");
            c.Update(Sample(GamePhase.Loading)); before = asked; Let(300);
            Check.Equal((0, before), (Overlays().Count, asked), "離開選角就不看了");
        }
        finally { DestroyWindow(client); }
    });

    [Test("選角浮窗：滑鼠指著哪一位隊友：整列都算，到中央大圓為止；人數不同、客戶端大小和位置不同都對")]
    public static void SelectPointed()
    {
        foreach (var (left, top, height) in ((int, int, int)[])[(0, 0, 1080), (-1307, 211, 576), (520, 250, 1575)])
            foreach (var count in (int[])[1, 2, 4, 5])
            {
                var client = new PixelRect(left, top, height * 16 / 9, height);
                int At(double x, double y) => SelectView.MateUnder(client, new() { X = left + (int)Math.Round(x * height / 1080), Y = top + (int)Math.Round(y * height / 1080) }, count);
                for (var i = 0; i < count; i++)
                {
                    // 實拍單人時那一列的上下兩條線在 382 和 502，中心 441
                    var middle = 441 + (i - (count - 1) / 2.0) * 120;
                    foreach (var x in (int[])[3, 130, 300, 470]) foreach (var y in (int[])[-55, 0, 55]) Check.Equal(i, At(x, middle + y), $"{count} 人第 {i + 1} 位");
                    Check.Equal((-1, -1), (At(490, middle), At(-5, middle)), "中央大圓裡面、客戶端左邊外面");
                }
                Check.Equal((-1, -1), (At(130, 441 - count * 60 - 6), At(130, 441 + count * 60 + 6)), "第一位上面、最後一位下面");
            }
        Check.Equal(-1, SelectView.MateUnder(new(0, 0, 1920, 1080), new() { X = 100, Y = 441 }, 0), "沒有人");
    }

    [Test("讀滑鼠位置：只在客戶端真的露在外面、滑鼠指著它的時候才有；沒有客戶端是空的")]
    public static void SelectPointer() => OnUi(() =>
    {
        Check.True(ClientWindow.Pointer(0) is null);
        var client = FakeClient();
        ShowWindow(client, Visible);
        try { Check.True(ClientWindow.Pointer(client) is null, "視窗在螢幕外，滑鼠不可能指著它"); }
        finally { DestroyWindow(client); }
        // 滑鼠現在指著的那個最外層視窗，問它就該有；不移動使用者的滑鼠
        Native.GetCursorPos(out var at);
        if (Native.GetAncestor(Native.WindowFromPoint(at), 2) is not 0 and var under && ClientWindow.Pointer(under) is { } seen) Check.True(Math.Abs(seen.X - at.X) < 400 && Math.Abs(seen.Y - at.Y) < 400);
    });

    [Test("讀滑鼠位置：選角浮窗蓋在客戶端上面時，滑鼠指到的還是客戶端；客戶端被別的視窗蓋住就不是")]
    public static void SelectThrough() => OnUi(() =>
    {
        // 用 Edit 當假客戶端：Static 自己就會讓滑鼠穿過去，測不出來
        nint client = FakeClient("Edit", alone: true), cover = FakeClient("Edit", alone: true);
        var settings = new FakeSettings();
        settings.Update(s => s with { Motion = "off" });
        using var c = new OverlayController(settings, new FakeStats(), 0, () => null, () => client, (_, _) => true);
        try
        {
            ShowWindow(client, Visible);
            c.Update(Picking([Hero(1, "T2", .49), Hero(2, "T1", .52, true)]));
            Let(200);
            var overlay = Overlays().Single();
            Check.Equal(overlay.Handle, Native.Above(client), "浮窗緊貼在客戶端上面");
            Native.GetWindowRect(overlay.Handle, out var at);
            nint Under(double x, double y) => Native.GetAncestor(Native.WindowFromPoint(new() { X = at.Left + (int)(at.Width * x), Y = at.Top + (int)(at.Height * y) }), 2);
            foreach (var x in (double[])[.02, .2, .5, .8, .98]) foreach (var y in (double[])[.02, .2, .5, .8, .98]) Check.Equal(client, Under(x, y), $"浮窗裡 {x:0%}、{y:0%} 的地方");
            // 字和金框上面也要穿得過去：找畫得最實的那一點
            var pixels = Pixels((SelectView)overlay.Content);
            var solid = Enumerable.Range(0, pixels.Length / 4).MaxBy(i => pixels[i * 4 + 3]);
            Check.True(pixels[solid * 4 + 3] > 200, "有畫東西");
            Check.Equal(client, Under((solid % at.Width + .5) / at.Width, (solid / at.Width + .5) / at.Height), "浮窗的字上面");
            ShowWindow(cover, Visible); Native.SetWindowPos(cover, 0, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); Let(150);
            Check.Equal(cover, Under(.5, .5), "被別的視窗蓋住");
        }
        finally { DestroyWindow(client); DestroyWindow(cover); }
    });

    [Test("選角浮窗：位置和實拍的卡片、候補席對得上，每種客戶端大小都在畫面裡")]
    public static void SelectPlaces()
    {
        // 實拍圖是 1456×819，下面是從圖上量到的外框
        static void Same(Rect want, Rect design, string what)
        {
            const double k = 819 / 1080.0;
            foreach (var (a, b) in new[] { (want.Left, design.Left), (want.Top, design.Top), (want.Right, design.Right), (want.Bottom, design.Bottom) }) Check.Near(a, b * k, 1.5, what);
        }
        Same(new(497.5, 203, 212.5, 343), SelectView.CardAt(0, 2), "左邊的卡");
        Same(new(743, 203, 212.5, 343), SelectView.CardAt(1, 2), "右邊的卡");
        Same(new(399.5, 11, 57, 57.5), SelectView.SeatAt(0), "候補席第一格");
        Same(new(999.5, 11, 57, 57.5), SelectView.SeatAt(9), "候補席第十格");
        // 隊友列：實拍只有自己一個人時，那一列的中心在 441，名字比中心高一點；人數變多時上下置中
        Check.True(SelectView.MateAt(0, 1) is { X: < 478, Y: > 415 and < 441 }, "名字那一行、在中間大圓的左邊");
        Check.Equal((SelectView.MateAt(0, 1).Y, 240.0), (SelectView.MateAt(2, 5).Y, SelectView.MateAt(3, 4).Y - SelectView.MateAt(1, 4).Y), "五個人時第三位在正中間，一列高 120");
        Check.Near(SelectView.CardAt(0, 2).Left + SelectView.CardAt(1, 2).Right, SelectView.CardAt(1, 3).Left + SelectView.CardAt(1, 3).Right, 1e-6, "三張卡和兩張卡同一個中心");

        foreach (var (width, height) in ((int, int)[])[(1024, 576), (1280, 720), (1600, 900), (1920, 1080), (2000, 1125), (2560, 1440)])
            foreach (var (x, y) in ((int, int)[])[(0, 0), (-1307, 211)])
            {
                var (at, unit) = OnUi(() => { var v = new SelectView(); v.Fit(new(x, y, width, height)); return (v.Bounds, v.Unit); });
                var where = $"{width}×{height}";
                Check.True(at.Left >= x && at.Top >= y && at.Right <= x + width && at.Bottom <= y + height, where + "不超出客戶端");
                foreach (var spot in new[] { SelectView.CardAt(0, 3), SelectView.CardAt(2, 3), SelectView.SeatAt(0), SelectView.SeatAt(9) })
                    Check.True(x + spot.Left * unit >= at.Left && x + spot.Right * unit <= at.Right && y + spot.Bottom * unit <= at.Bottom, where + "包住每一張卡和每一格");
                foreach (var spot in new[] { SelectView.MateAt(0, 5), SelectView.MateAt(4, 5) })
                    Check.True(x + (spot.X - 120) * unit >= at.Left && y + (spot.Y + 24) * unit <= at.Bottom, where + "包住第一位和第五位隊友");
            }
    }

    static SelectView Laid(LiveState state, PixelRect client)
    {
        var v = new SelectView();
        v.Update(SelectView.Read(state));
        v.Fit(client);
        v.Scale = v.Unit;
        v.Measure(new(v.Bounds.Width, v.Bounds.Height)); v.Arrange(new(0, 0, v.Bounds.Width, v.Bounds.Height));
        return v;
    }
    static byte[] Pixels(SelectView v)
    {
        var b = new RenderTargetBitmap(v.Bounds.Width, v.Bounds.Height, 96, 96, PixelFormats.Pbgra32);
        b.Render(v);
        var bytes = new byte[b.PixelWidth * b.PixelHeight * 4];
        b.CopyPixels(bytes, b.PixelWidth * 4, 0);
        return bytes;
    }

    [Test("選角浮窗：不蓋住客戶端原本的字和按鈕，該有字的地方有字")]
    public static void SelectKeepsClear() => OnUi(() =>
    {
        LiveChampion[] ten = [.. Enumerable.Range(1, 10).Select(i => Hero(i, $"T{i % 5}", .488 + i / 1000.0, i == 10))];
        LiveChampion[] three = [Hero(1, "T4", .488), Hero(2, "T0", .588, true), Hero(3, "T2", .508)];

        foreach (var height in (int[])[576, 720, 1125])
        {
            // 位置是實拍圖（1456×819）上的
            int Painted(SelectView v, byte[] pixels, double left, double top, double right, double bottom)
            {
                double k = height / 819.0;
                var n = 0;
                for (var y = (int)Math.Ceiling(top * k) - v.Bounds.Top; y < Math.Min(v.Bounds.Height, (int)(bottom * k) - v.Bounds.Top); y++)
                    for (var x = Math.Max(0, (int)Math.Ceiling(left * k) - v.Bounds.Left); x < Math.Min(v.Bounds.Width, (int)(right * k) - v.Bounds.Left); x++)
                        if (pixels[(y * v.Bounds.Width + x) * 4 + 3] != 0) n++;
                return n;
            }
            var client = new PixelRect(0, 0, height * 16 / 9, height);
            foreach (var cards in (LiveChampion[][])[three[..2], three])
            {
                var v = Laid(Picking(cards, ten), client);
                var p = Pixels(v);
                Check.Equal(0, Painted(v, p, 656, 124, 798, 157), $"{height}：選擇英雄");
                Check.Equal(0, Painted(v, p, 704, 80, 752, 111), $"{height}：倒數的數字");
                Check.Equal(0, Painted(v, p, 403, 93, 1058, 100), $"{height}：倒數的橫條");
                for (var i = 0; i < cards.Length; i++)
                {
                    var middle = 727 + (i - (cards.Length - 1) / 2.0) * 245.5;
                    Check.Equal(0, Painted(v, p, middle - 80, 425, middle + 80, 497), $"{height}：第 {i + 1} 張卡的圖示與名字");
                    if (!cards[i].Best) Check.Equal(0, Painted(v, p, middle - 106, 500, middle - 97, 540) + Painted(v, p, middle + 97, 500, middle + 106, 540), $"{height}：第 {i + 1} 張卡底部的字沒有碰到卡片外框");
                    Check.True(Painted(v, p, middle - 25, 164, middle + 25, 194) > 50 && Painted(v, p, middle - 45, 505, middle + 45, 530) > 50, $"{height}：第 {i + 1} 張卡上面和底部有字");
                }
            }
            var picked = Laid(Picking(bench: ten, mine: Hero(11, "T3", .4888)), client);
            var pixels = Pixels(picked);
            for (var i = 0; i < 8; i++) Check.Equal(0, Painted(picked, pixels, 400 + i * 66.7 + 58, 12, 400 + i * 66.7 + 65, 68), $"{height}：第 {i + 1} 格的字沒有跑到下一格"); // 最後一格有金框，光會散出來
            Check.Equal(0, Painted(picked, pixels, 700, 80, 753, 111), $"{height}：倒數的數字");
            Check.Equal(0, Painted(picked, pixels, 674, 455, 782, 493), $"{height}：加成按鈕");
            Check.Equal(0, Painted(picked, pixels, 560, 527, 896, 570), $"{height}：英雄名字與下面的圓點");
            Check.True(Painted(picked, pixels, 690, 500, 765, 520) > 50, $"{height}：自己的英雄有字");
            var five = Laid(Picking() with { Teams = [Team([.. ten[..4], Hero(11, "T3", .4888)])] }, client);
            var drawn = Pixels(five);
            for (var i = 0; i < 5; i++)
            {
                var name = (428 + (i - 2) * 120) * 819 / 1080.0;
                Check.True(Painted(five, drawn, 265, name - 9, 351, name + 9) > 50, $"{height}：第 {i + 1} 位隊友有字");
                Check.Equal(0, Painted(five, drawn, 265, name + 22, 351, name + 69), $"{height}：第 {i + 1} 位隊友的字沒有碰到下一列");
            }
            Check.Equal(0, Painted(five, drawn, 363, 100, 640, 800), $"{height}：隊友的字沒有畫到中間的大圓"); // 再往右是自己的英雄
        }
    });

    [Test("選角浮窗：換一位候補只重畫那一格，內容沒變就不重畫；換上來的慢慢浮現，其他的不動")]
    public static void SelectRepaint() => OnUi(() =>
    {
        static List<DrawingVisual> Layers(SelectView v) => [.. Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(v)).Select(i => (DrawingVisual)VisualTreeHelper.GetChild(v, i))];
        var client = new PixelRect(0, 0, 1280, 720);
        var mine = Hero(5, "T3", .48);
        var v = Laid(Picking(bench: [Hero(1, "T1", .52), Hero(2, "T2", .50), Hero(3, "T0", .55, true)], mine: mine), client);
        var before = Layers(v);
        Check.Equal(9, before.Count);
        v.Update(SelectView.Read(Picking(bench: [Hero(1, "T1", .52), Hero(2, "T2", .50), Hero(3, "T0", .55, true)], mine: mine)));
        Check.True(v.IsArrangeValid && Layers(v).SequenceEqual(before), "一樣就不重畫");

        var window = new OverlayWindow(v);
        window.Place(new(-9600, -9000, v.Bounds.Width, v.Bounds.Height), v.Unit);
        window.Appear(animate: false);
        var next = Picking(bench: [Hero(1, "T1", .52), Hero(4, "T4", .45), Hero(3, "T0", .55, true)], mine: mine);
        v.Update(SelectView.Read(next), animate: true);
        v.UpdateLayout();
        var after = Layers(v);
        var added = after.Except(before).ToList();
        Check.Equal((9, 2), (after.Count, added.Count), "只有第二格的兩樣換掉");
        Check.True(Soon(() => added.All(l => l.Opacity < 1)) && after.Except(added).All(l => l.Opacity == 1), "其他的不跟著閃");
        v.Update(SelectView.Read(next), animate: true);
        Pump(TimeSpan.FromMilliseconds(900));
        Check.True(after.SequenceEqual(Layers(v)) && after.All(l => l.Opacity == 1 && l.Transform.Value == after[0].Transform.Value), "浮現完停在和其他人一樣的位置");
        window.Leave(animate: false);
    });

    /// <summary>假的客戶端視窗：放在螢幕外、不搶焦點、不進工作列。</summary>
    /// <param name="alone">放遠一點，別的測試不會用的地方。要看「滑鼠底下是誰」的才需要：好幾個行程一起測時，別人的假視窗會蓋在一樣的位置</param>
    static nint FakeClient(string kind = "Static", int width = 1280, int height = 720, string title = "League of Legends", bool alone = false)
    {
        var (x, y) = alone ? (-20000, -20000) : (-9000, -8000);
        var window = CreateWindowExW(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE, kind, title, unchecked((int)0x80000000), x, y, width, height, 0, 0, 0, 0);
        Check.True(window != 0);
        return window;
    }
    const int Hidden = 0, Restored = 4 /* 不搶焦點 */, Minimized = 7 /* 不搶焦點 */, Visible = 8 /* 不搶焦點 */;

    [Test("找客戶端：同類別有好幾個時，挑看得見又夠大的；藏起來、縮小、在別的虛擬桌面都不算看得見")]
    public static unsafe void FindClient() => OnUi(() =>
    {
        // 用自己的類別名稱，不會找到使用者真的開著的客戶端
        const string kind = "FrostlineTestSelect";
        fixed (char* name = kind)
        {
            var type = new WindowClass { Procedure = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"), Name = name };
            Check.True(RegisterClassW(ref type) != 0);
        }
        Check.Equal(0, ClientWindow.Find(kind), "沒開");
        nint small = FakeClient(kind, 232, 64), main = FakeClient(kind), other = FakeClient(kind, title: "別的");
        try
        {
            Check.True(ClientWindow.Find(kind) != 0 && ClientWindow.Area(ClientWindow.Find(kind)) is null, "藏著時也要知道是哪個程式");
            foreach (var window in (nint[])[small, main, other]) ShowWindow(window, Visible);
            Check.Equal(main, ClientWindow.Find(kind));
            Check.Equal(new PixelRect(-9000, -8000, 1280, 720), ClientWindow.Area(main)!.Value);
            Check.True(ClientWindow.Area(small) is null && ClientWindow.Area(0) is null);
            ShowWindow(main, Minimized); Check.True(ClientWindow.Area(main) is null, "縮小");
            ShowWindow(main, Restored); Check.True(ClientWindow.Area(main) is not null);
            Native.SetDwm(main, Native.DwmOption.Cloak, 1); Check.True(ClientWindow.Area(main) is null, "系統沒有畫出來");
        }
        finally { foreach (var window in (nint[])[small, main, other]) DestroyWindow(window); }
    });

    [Test("選角浮窗流程：緊貼客戶端、不是最上層、不搶焦點；跟著搬動縮放；縮小、藏起來、離開選角、設定關掉就收")]
    public static void SelectFlow() => OnUi(() =>
    {
        const uint stay = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
        var settings = new FakeSettings();
        settings.Update(s => s with { Motion = "off" });
        nint client = 0, window = FakeClient(), cover = FakeClient();
        ShowWindow(cover, Visible);
        using var c = new OverlayController(settings, new FakeStats(), 0, () => null, () => client, (_, _) => true);
        try
        {
            var state = Picking([Hero(1, "T2", .49), Hero(2, "T1", .52, true)]);
            c.Update(Picking([Hero(1, null, null)]));
            Check.Equal(0, Overlays().Count, "還沒有資料");
            c.Update(state);
            Check.Equal(0, Overlays().Count, "客戶端沒開");
            client = window; c.Arrange();
            Check.Equal(0, Overlays().Count, "客戶端藏著");

            // 從這裡開始不呼叫 Arrange，全靠系統的視窗通知
            ShowWindow(client, Visible); Let(150);
            var overlay = Overlays().Single();
            Check.True(overlay.IsVisible, "客戶端出現就跟著出現");
            void Follows(string why)
            {
                var want = new SelectView(); want.Fit(ClientWindow.Area(client)!.Value);
                Native.GetWindowRect(overlay.Handle, out var at);
                Check.Equal(want.Bounds, at, why);
                Check.Near(want.Unit / VisualTreeHelper.GetDpi(overlay).DpiScaleY, ((SelectView)overlay.Content).Scale, 1e-9, why);
            }
            Follows("實際像素位置");
            var style = (int)Native.GetWindowLongPtrW(overlay.Handle, Native.GWL_EXSTYLE);
            const int must = Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
            Check.Equal(must, style & (must | 8 /* 最上層 */), "穿透、透明、不搶焦點、不進 Alt+Tab，而且不是最上層");
            // 只問前景是不是我們的，不比對前後是不是同一個：使用者可能剛好自己切換視窗
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out var owner);
            Check.True(owner != Environment.ProcessId, "沒有搶走焦點");

            Check.Equal(overlay.Handle, Native.Above(client), "緊貼在客戶端上面");
            Native.SetWindowPos(cover, 0, 0, 0, 0, 0, stay); Let(150);
            Check.True(IsAbove(cover, overlay.Handle) && Native.Above(client) == overlay.Handle, "別的視窗蓋住客戶端時，浮窗也在它下面");
            Native.SetWindowPos(client, 0, 0, 0, 0, 0, stay);
            Check.True(Native.Above(client) != overlay.Handle, "客戶端被點到前面，暫時蓋過浮窗");
            Let(150);
            Check.True(IsAbove(overlay.Handle, cover) && Native.Above(client) == overlay.Handle, "馬上貼回客戶端上面");
            Native.SetWindowPos(client, 0, 0, 0, 0, 0, stay); Pump(TimeSpan.FromMilliseconds(15));
            Native.SetWindowPos(client, 0, 0, 0, 0, 0, stay); Let(150);
            Check.Equal(overlay.Handle, Native.Above(client), "剛貼回去又馬上被蓋過，也會再貼一次");
            Native.SetWindowPos(client, cover, 0, 0, 0, 0, stay); Let(150);
            Check.True(IsAbove(cover, overlay.Handle) && Native.Above(client) == overlay.Handle, "客戶端退到別的視窗後面，浮窗也跟著退");

            Native.SetWindowPos(client, 0, -9500, -8800, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE); Let(150);
            Follows("跟著搬");
            Native.SetWindowPos(client, 0, -9500, -8800, 1600, 900, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE); Let(150);
            Follows("跟著縮放");

            ShowWindow(client, Minimized); Let(150); Check.True(!overlay.IsVisible, "縮小");
            ShowWindow(client, Restored); Let(150); Check.True(overlay.IsVisible, "還原");
            Check.Equal(overlay.Handle, Native.Above(client), "再出現時仍然緊貼");
            ShowWindow(client, Hidden); Let(150); Check.True(!overlay.IsVisible, "藏起來");
            ShowWindow(client, Visible); Let(150); Check.True(overlay.IsVisible, "又出現");

            settings.Update(s => s with { OverlaySelect = false }); c.Arrange();
            Check.Equal(0, Overlays().Count, "設定關掉就不出現");
            settings.Update(s => s with { OverlaySelect = true }); c.Arrange(); Let(100);
            Check.Equal(1, Overlays().Count);
            c.Update(Sample(GamePhase.Loading));
            Check.Equal(0, Overlays().Count, "進載入畫面就整個關掉");
            ShowWindow(client, Hidden); ShowWindow(client, Visible); Let(150);
            Check.Equal(0, Overlays().Count, "之後客戶端再出現也不理");
        }
        finally { DestroyWindow(window); DestroyWindow(cover); }

        static bool IsAbove(nint upper, nint lower)
        {
            for (var w = Native.Above(lower); w != 0; w = Native.Above(w)) if (w == upper) return true;
            return false;
        }
    });

    [Test("看選角畫面：實拍圖裡，卡片全部翻到正面、停在定位才算好；選定後要等頭像和英雄名字都換上去")]
    public static void SelectPictures()
    {
        static bool Ready(string name, int cards, int seats = 0, double shift = 0)
        {
            // 圖是 1920×1080 座標的 x 300～1620、y 0～780，縮成一半
            var image = new FormatConvertedBitmap(BitmapFrame.Create(new Uri(Fixtures.Path($"select/{name}.jpg"))), PixelFormats.Bgra32, null, 0);
            var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
            image.CopyPixels(pixels, image.PixelWidth * 4, 0);
            return SelectSight.Ready(new(pixels, image.PixelWidth, 300 + shift, 0, image.PixelHeight / 780.0), new(cards, seats));
        }
        foreach (var (name, why) in new[] { ("three-00.80", "還沒發"), ("three-02.40", "卡背"), ("three-02.70", "翻到一半、正在往外移"), ("three-02.80", "還在移"), ("three-03.21", "中間那張還是卡背"), ("three-03.41", "中間那張正在翻"), ("two-05.01", "只有兩張") })
            Check.True(!Ready(name, 3), $"三張卡，{why}");
        foreach (var (name, why) in new[] { ("three-03.81", "剛翻完，中間那張還在發光"), ("three-05.01", "停好"), ("three-hover", "滑鼠停在右邊那張，卡片放大") })
            Check.True(Ready(name, 3), $"三張卡，{why}");
        foreach (var name in (string[])["three-00.80", "three-02.40", "two-02.61", "three-05.01", "picked-22"]) Check.True(!Ready(name, 2), $"兩張卡，{name}");
        foreach (var name in (string[])["two-02.81", "two-05.01", "toast-03.21"]) Check.True(Ready(name, 2), $"兩張卡，{name}");
        Check.True(!Ready("two-05.01", 2, shift: 20) && !Ready("two-05.01", 2, shift: -20), "名字都出來了，但卡片還差 20 沒到定位");

        foreach (var (name, seats) in new[] { ("picked-12", 1), ("picked-22", 2), ("picked-31", 1), ("picked-32", 1), ("picked-33", 1), ("picked-41", 2) })
        {
            Check.True(Ready(name, 0, seats), $"選定後，{name}");
            Check.True(!Ready(name, 0, seats + 1), $"選定後，還差一位的頭像，{name}");
        }
        foreach (var name in (string[])["three-00.80", "three-02.40", "three-05.01", "two-05.01"]) Check.True(!Ready(name, 0), $"選定後名字還沒出現，{name}");
    }

    [Test("看選角畫面：只複製視窗裡指定的那一塊，位置不會偏")]
    public static void CopyPart() => OnUi(() =>
    {
        SetThreadDpiAwarenessContext(-4); // 和正式程式一樣；不設的話系統會把畫面縮放過才給
        // 灰底視窗，(300,200) 放一塊 10×6 的白色
        const int look = unchecked((int)0x90000000) | 5 /* 灰底 */;
        var window = CreateWindowExW(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE, "Static", "假客戶端", look, -9000, -8000, 900, 600, 0, 0, 0, 0);
        CreateWindowExW(0, "Static", "", 0x50000006 /* 白底 */, 300, 200, 10, 6, window, 0, 0, 0);
        try
        {
            var part = new PixelRect(290, 190, 40, 30);
            var pixels = new byte[part.Width * part.Height * 4];
            Wait(() =>
            {
                Check.True(Native.CopyWindow(window, part, pixels));
                int[] white = [.. Enumerable.Range(0, part.Width * part.Height).Where(i => pixels[i * 4] == 255)];
                return white.Length == 60 && white[0] == 10 * part.Width + 10 && white[^1] == 15 * part.Width + 19;
            }, "10×6 的白色剛好在 (10,10)～(19,15)");
        }
        finally { DestroyWindow(window); }
    });

    [Test("選角浮窗：等卡片翻完才出現，看到就不再看；選定的那一刻馬上收掉，等英雄換上去才再出現；中途才開就馬上出現")]
    public static void SelectWaits() => OnUi(() =>
    {
        var settings = new FakeSettings(); // 動畫開著：收掉時如果淡出，視窗會還在
        nint window = FakeClient();
        ShowWindow(window, Visible);
        var looks = new List<SelectScene>();
        Func<int, bool> answer = _ => false;
        bool Look(nint client, SelectScene scene) { lock (looks) { looks.Add(scene); return client == window && answer(looks.Count); } }
        static void Pass(int ms) => Pump(TimeSpan.FromMilliseconds(ms));
        try
        {
            var cards = Picking([Hero(1, "T2", .49), Hero(2, "T1", .52, true), Hero(3, "T3", .48)]);
            using (var c = new OverlayController(settings, new FakeStats(), 0, () => null, () => window, Look))
            {
                c.Update(cards);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Pass(1000); c.Update(cards);
                Check.True(Soon(() => looks.Count >= 3), "一直在看");
                Check.Equal(0, Overlays().Count, "還沒翻完");
                Check.True(looks.Count <= 8 * Math.Max(1, clock.Elapsed.TotalSeconds) && looks.All(s => s == new SelectScene(3, 0)), $"每秒最多看 8 次，{clock.Elapsed.TotalSeconds:0.0} 秒看了 {looks.Count} 次");
                answer = n => n % 2 == 0; Pass(700);
                Check.Equal(0, Overlays().Count, "閃過一次不算");
                answer = _ => true;
                Check.True(Soon(() => Overlays() is [{ IsVisible: true }]), "翻完就出現");
                var before = looks.Count; Pass(400);
                Check.Equal(before, looks.Count, "看到之後就不再看");

                answer = _ => false;
                c.Update(Picking(bench: [Hero(1, "T2", .49), Hero(3, "T3", .48)], mine: Hero(2, "T1", .52)));
                Check.Equal(0, Overlays().Count, "選定的那一刻就收掉，不淡出");
                Pass(400);
                Check.Equal(0, Overlays().Count, "英雄還沒換上去");
                Check.True(Soon(() => looks[^1] == new SelectScene(0, 2)), "改看候補席和手上那一位");
                answer = _ => true;
                Check.True(Soon(() => Overlays().Count == 1), "換上去就出現");
                var overlay = Overlays().Single();
                c.Update(Picking(bench: [Hero(1, "T2", .49), Hero(3, "T3", .48), Hero(4, "T0", .55, true)], mine: Hero(2, "T1", .52)));
                Check.True(overlay.IsVisible && Overlays().Single() == overlay, "之後候補席多一位，不會消失再出現");

                answer = _ => false; c.Update(cards); c.Update(Sample(GamePhase.Loading)); answer = _ => true; Pass(400);
                Check.Equal(0, Overlays().Count, "等到一半就離開選角，不會之後才冒出來");
            }
            looks.Clear();
            using (var late = new OverlayController(settings, new FakeStats(), 0, () => null, () => window, Look))
            {
                late.Update(cards);
                Check.True(Soon(() => Overlays().Count == 1), "卡片早就翻開了，看一次就出現");
                Check.Equal(1, looks.Count);
            }
        }
        finally { DestroyWindow(window); }
    });

    [Test("選角浮窗：一直看不出來、出錯、客戶端沒有回應，最晚幾秒後都照樣出現")]
    public static void SelectAnyway() => OnUi(() =>
    {
        using var never = new ManualResetEvent(false);
        var opened = 0;
        SelectCue Start(int cards, Func<SelectScene, bool> look) { var cue = new SelectCue(look, () => opened++); cue.Enter(new(cards, 0)); return cue; }
        SelectCue[] picked = [Start(0, _ => false), Start(0, _ => throw new InvalidOperationException("測試")), Start(0, _ => never.WaitOne())];
        var cards = Start(2, _ => false);
        Pump(TimeSpan.FromSeconds(3.5));
        Check.True(picked.All(c => !c.Open) && opened == 0, "還沒到時間");
        Pump(TimeSpan.FromSeconds(1));
        Check.True(picked.All(c => c.Open) && opened == 3 && !cards.Open, "選定後最晚 4 秒");
        Pump(TimeSpan.FromSeconds(3));
        Check.True(cards.Open && opened == 4, "挑卡片時最晚 7 秒");
        never.Set();
        Let(100);
    });

    [Test("選角浮窗：別的程式也堅持貼在客戶端正上面時，不會無止境互相插隊")]
    public static void SelectRival() => OnUi(() =>
    {
        var settings = new FakeSettings();
        settings.Update(s => s with { Motion = "off" });
        var state = Picking([Hero(1, "T2", .49), Hero(2, "T1", .52, true)]);
        nint window = FakeClient();
        ShowWindow(window, Visible);
        var asked = 0;
        nint Client() => ++asked > 2000 ? 0 : window; // 萬一停不下來，就裝作客戶端關了，測試才不會卡死
        using var ours = new OverlayController(settings, new FakeStats(), 0, () => null, Client, (_, _) => true);
        try
        {
            ours.Update(state); Let(100);
            var overlay = Overlays().Single();
            using (var rival = new OverlayController(settings, new FakeStats(), 0, () => null, Client, (_, _) => true))
            {
                rival.Update(state);
                Pump(TimeSpan.FromSeconds(1));
                Check.True(asked is > 10 and < 100, $"兩邊各自最多每 50 毫秒貼一次，1 秒共 {asked} 次");
            }
            Let(150);
            Check.Equal(overlay.Handle, Native.Above(window), "對方走了就貼回來");
        }
        finally { DestroyWindow(window); }
    });

    [Test("浮窗：出現在縮放不同的螢幕，大小和位置都不變、內容照新的縮放重算；系統改大小時不會順便把焦點搶走")]
    public static unsafe void OverlayOnOtherScreen() => OnUi(() =>
    {
        SetThreadDpiAwarenessContext(-4); // 和正式程式一樣，每個螢幕各算各的縮放
        var screens = new List<(PixelRect Area, uint Dpi)>();
        EnumDisplayMonitors(0, 0, (nint screen, nint dc, ref PixelRect area, nint data) => { GetDpiForMonitor(screen, 0, out var dpi, out _); screens.Add((area, dpi)); return true; }, 0);
        static PixelRect Area(OverlayWindow w) { Native.GetWindowRect(w.Handle, out var r); return r; }

        // 每個螢幕都真的出現一次，再輪流搬到別的螢幕。內容是空的，看不到東西
        foreach (var first in screens)
        {
            var view = new SelectView();
            var window = new OverlayWindow(view);
            foreach (var (screen, dpi) in screens.Prepend(first).Append(first))
            {
                var at = new PixelRect(screen.Left + 40, screen.Top + 30, 1000, 700);
                window.Place(at, 1.5);
                window.Appear(animate: false);
                Check.Equal(at, Area(window), $"縮放 {dpi * 100 / 96}% 的螢幕");
                Check.Near(1.5 * 96 / dpi, view.Scale, 1e-9, $"縮放 {dpi * 100 / 96}% 的螢幕");
            }
            window.Leave(animate: false);
        }
        Console.WriteLine($"    這台的螢幕縮放：{string.Join("、", screens.Select(s => $"{s.Dpi * 100 / 96}%"))}");

        // 出現之後系統才說縮放變了：它會附上照比例改過的大小，WPF 會照著改
        var (inside, late) = (new SelectView(), new PixelRect(-9600, -9000, 400, 300));
        var shown = new OverlayWindow(inside);
        shown.Place(late, 1.5);
        shown.Appear(animate: false);
        foreach (var dpi in (int[])[120, 168, 96])
        {
            var advised = new PixelRect(late.Left, late.Top, late.Width * dpi / 144, late.Height * dpi / 144);
            SendMessageW(shown.Handle, 0x2E0 /* WM_DPICHANGED */, dpi << 16 | dpi, (nint)(&advised));
            Check.Near(1.5 * 96 / dpi, inside.Scale, 1e-9, $"縮放 {dpi * 100 / 96}%");
            Check.Equal(late, Area(shown), $"縮放 {dpi * 100 / 96}%");
        }
        var ask = new Native.WindowPos { Window = shown.Handle, X = 5, Y = 6, Width = 7, Height = 8, Flags = Native.SWP_NOZORDER };
        SendMessageW(shown.Handle, Native.WM_WINDOWPOSCHANGING, 0, (nint)(&ask));
        Check.True((ask.Flags & Native.SWP_NOACTIVATE) != 0, "不管誰來改，都不搶焦點");
        shown.Leave(animate: false);
    });
    delegate bool ScreenHandler(nint screen, nint dc, ref PixelRect area, nint data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc, nint clip, ScreenHandler each, nint data);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(nint screen, int kind, out uint x, out uint y);
    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);

    [Test("設定「選角顯示英雄評級」：預設開，關掉後重開程式還是關的")]
    public static void SelectSetting()
    {
        var file = Path.Combine(Paths.Data, "select-settings", "settings.json");
        var store = new SettingsStore(file);
        Check.True(store.Current.OverlaySelect);
        store.Patch(JsonDocument.Parse("{\"overlaySelect\":false}").RootElement);
        Check.True(!new SettingsStore(file).Current.OverlaySelect);
    }

    // ── 主視窗 ──

    [Test("主視窗：兩種大小各記各的位置、最大化剛好填滿工作區、關閉是收起")]
    public static void MainWindowFrame() => OnUi(() =>
    {
        ForgetPlace();
        var settings = new FakeSettings();
        var w = new MainWindow(settings, Bridge) { ShowActivated = false };
        var hwnd = new WindowInteropHelper(w).Handle;
        Hide(w); w.Show(); Hide(w);
        var scale = Native.GetDpiForWindow(hwnd) / 96.0;
        Native.GetWindowRect(hwnd, out var outer);
        var area = Native.WorkArea(outer)!.Value;
        Check.Near(460 * scale, outer.Width, 1, "第一次打開是小視窗"); Check.Near(Math.Min(860 * scale, area.Height), outer.Height, 1);
        var tucked = new UiPlace(area.Right - 60 - (int)(500 * scale), area.Top + 40, (int)(500 * scale), (int)(700 * scale));
        Native.SetWindowPos(hwnd, 0, tucked.Left, tucked.Top, tucked.Width, tucked.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

        SendMessageW(hwnd, Native.WM_SYSCOMMAND, Native.SC_MAXIMIZE, 0); Hide(w);
        Check.True(w.State.Wide && w.WindowState == WindowState.Normal, "在小視窗的標題列按兩下是展開，不是最大化");
        Native.GetWindowRect(hwnd, out outer);
        Check.Near(Math.Min(1280 * scale, area.Width), outer.Width, 1); Check.Near(Math.Min(860 * scale, area.Height), outer.Height, 1);
        Check.Equal(area.Right - 60, outer.Right, "第一次展開和小視窗的右邊對齊");

        // 上面沒有系統標題列；左右下保留系統外框，才有原生的陰影與調整大小
        var corner = new PixelPoint();
        Native.ClientToScreen(hwnd, ref corner);
        Native.GetClientRect(hwnd, out var client);
        Check.Equal(outer.Top, corner.Y);
        Check.True(corner.X > outer.Left && client.Width < outer.Width);

        nint Hit(int x, int y) => SendMessageW(hwnd, Native.WM_NCHITTEST, 0, (y & 0xFFFF) << 16 | (x & 0xFFFF));
        w.TitleTwice(); Hide(w); Let(100); Hide(w);
        Check.Equal(WindowState.Maximized, w.WindowState, "標題列按兩下放到最大");
        w.TitleTwice(); Let(100); Hide(w);
        Check.Equal(WindowState.Normal, w.WindowState, "再按兩下還原");
        Native.GetWindowRect(hwnd, out var same); Check.Equal(outer, same);
        w.Drag(); Let(100);
        Native.GetWindowRect(hwnd, out same); Check.Equal(outer, same, "滑鼠沒按著就不拖，不然視窗會黏在滑鼠上");
        Check.Equal(12, Hit(outer.Left + outer.Width / 2, outer.Top + 2), "上緣可以拉");
        Check.Equal(13, Hit(outer.Left + 12, outer.Top + 2), "左上角可以拉");
        Check.Equal(10, Hit(outer.Left + 2, outer.Top + outer.Height / 2), "左緣可以拉");
        Check.Equal(17, Hit(outer.Right - 3, outer.Bottom - 3), "右下角可以拉");

        w.WindowState = WindowState.Maximized; Hide(w); w.UpdateLayout();
        corner = new();
        Native.ClientToScreen(hwnd, ref corner);
        Native.GetClientRect(hwnd, out client);
        Check.Equal(Native.WorkArea(outer)!.Value, new PixelRect(corner.X, corner.Y, client.Width, client.Height), "最大化等於工作區，不蓋住工作列");
        w.WindowState = WindowState.Normal;

        Native.SetWindowPos(hwnd, 0, 100, 80, 1700, 1130, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        w.Close();
        Check.True(!w.IsVisible && PresentationSource.FromVisual(w) is not null, "關閉鈕只是收起來");
        Check.Equal(new UiState(100, 80, 1700, 1130, Wide: true, Small: tucked), UiState.Load());

        // 每變一次大小，整頁就要重排一次；中間多停一站，看起來就是卡一下
        var sizes = new List<int>();
        nint Count(nint window, int message, nint wide, nint size, ref bool handled) { if (message == 5 /* WM_SIZE */) sizes.Add((int)(size & 0xFFFF)); return 0; }
        HwndSource.FromHwnd(hwnd)!.AddHook(Count);
        w.Resize(wide: false);
        Check.Equal(1, sizes.Count, "收成小視窗只變一次大小：" + string.Join('、', sizes)); sizes.Clear();
        w.Resize(wide: true); Hide(w);
        Check.Equal(1, sizes.Count, "展開只變一次大小：" + string.Join('、', sizes)); sizes.Clear();

        w.WindowState = WindowState.Maximized; Hide(w);
        sizes.Clear();
        w.Resize(wide: false);
        Check.Equal(1, sizes.Count, "從最大化收起來也只變一次：" + string.Join('、', sizes));
        HwndSource.FromHwnd(hwnd)!.RemoveHook(Count);
        Native.GetWindowRect(hwnd, out outer);
        Check.Equal((WindowState.Normal, new PixelRect(tucked.Left, tucked.Top, tucked.Width, tucked.Height)), (w.WindowState, outer), "收成小視窗，回到上次的位置");
        w.Resize(wide: true); Hide(w);
        Check.Equal(WindowState.Maximized, w.WindowState, "原本是最大化，展開也是最大化");
        w.WindowState = WindowState.Normal;
        Native.SetWindowPos(hwnd, 0, 100, 80, 1700, 1130, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        w.SavePlace();
        w.Quitting = true; w.Close();

        var again = new MainWindow(settings, Bridge);
        Native.GetWindowRect(new WindowInteropHelper(again).Handle, out var restored);
        Check.Equal(new PixelRect(100, 80, 1700, 1130), restored);
        again.Quitting = true; again.Close();
    });

    [Test("網頁：休息後回到原本那一頁、訊息雙向都通、別的網站進不來")]
    public static void WebRoundTrip() => OnUi(() =>
    {
        ForgetPlace();
        var w = new MainWindow(new FakeSettings(), Bridge);
        Native.SetWindowPos(new WindowInteropHelper(w).Handle, 0, -9000, -9000, 1200, 800, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        var heard = new List<(string Type, string Data)>();
        w.Message += (type, data) => heard.Add((type, data.ValueKind == JsonValueKind.Undefined ? "" : data.GetRawText()));
        w.Reveal(activate: false);
        Wait(() => w.Web is { Loaded: true }, "首頁載入");
        string Run(string script) { var t = w.Web!.View.ExecuteScriptAsync(script); Wait(() => t.IsCompleted, script); return t.Result; }

        Run("window.got = []; chrome.webview.addEventListener('message', e => got.push(e.data.type + ':' + e.data.data.phase)); location.hash = '#/champions/157'; chrome.webview.postMessage({ type: 'open', data: { url: 'https://example.com/' } }); chrome.webview.postMessage('亂寫的'); chrome.webview.postMessage({ type: 'maximize' })");
        Wait(() => heard.Count == 2, "收到網頁的訊息");
        Check.Equal(("open", "{\"url\":\"https://example.com/\"}"), heard[0]);
        Check.Equal(("maximize", ""), heard[1]);
        w.Web!.Post("live", new LiveState { Phase = GamePhase.Game });
        Wait(() => Run("got.join()") == "\"live:game\"", "網頁收到主程式的訊息");
        Check.True(!w.Web.View.CoreWebView2.Settings.IsNonClientRegionSupportEnabled, "打開的話每換一次頁，畫面這條執行緒會被占住約 2 秒，按什麼都沒反應");

        Run("window.out = '等'; fetch('https://example.com/').then(() => out = '通了', () => out = '擋住')");
        Wait(() => Run("out") != "\"等\"", "外站要求有結果");
        Check.Equal("\"擋住\"", Run("out"));
        Run("location.href = 'https://example.com/'"); Let(300);
        Check.True(w.Web!.View.CoreWebView2.Source.StartsWith(WebPane.Origin), "不能離開自己的頁面");

        var resting = w.RestAsync();
        Check.True(w.Web is null && !w.IsVisible);
        Wait(() => resting.IsCompleted, "收好");
        w.Reveal(activate: false);
        Wait(() => w.Web is { Loaded: true }, "再打開");
        Check.Equal("\"#/champions/157\"", Run("location.hash"));
        w.Quitting = true; w.Close();
    });
    static void Wait(Func<bool> ready, string what)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !ready(); Pump(TimeSpan.FromMilliseconds(20)))
            if (clock.Elapsed.TotalSeconds > 20) throw new CheckFailed($"等不到：{what}");
    }

    static void ForgetPlace() { Directory.CreateDirectory(Paths.Data); File.Delete(Path.Combine(Paths.Data, "window.json")); }
    static void Hide(Window w) => Native.SetDwm(new WindowInteropHelper(w).Handle, Native.DwmOption.Cloak, 1);
    [DllImport("user32.dll")] static extern nint SendMessageW(nint window, int message, nint w, nint l);
    static List<OverlayWindow> Overlays() => [.. PresentationSource.CurrentSources.Cast<PresentationSource>().Select(s => s.RootVisual).OfType<OverlayWindow>()];

    static void Pump(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(time, DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }
    /// <summary>
    /// 給馬上會到的事一點時間做完（系統的視窗通知、背景讀圖、淡出淡入），之後看的是最後的樣子。
    /// 電腦忙的時候它們會晚到，所以只算順的時間：一小段等超過 35 毫秒才回來，就是電腦正忙，那一段不算。最多等 10 倍。
    /// </summary>
    static void Let(int ms)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (double calm = 0; calm < ms && clock.ElapsedMilliseconds < ms * 10;)
        {
            var from = clock.Elapsed.TotalMilliseconds;
            Pump(TimeSpan.FromMilliseconds(10));
            if (clock.Elapsed.TotalMilliseconds - from is < 35 and var took) calm += took;
        }
    }
    /// <summary>等到成立，最多這麼久。</summary>
    static bool Soon(Func<bool> ok, int ms = 3000)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !ok() && clock.ElapsedMilliseconds < ms;) Pump(TimeSpan.FromMilliseconds(10));
        return ok();
    }
    /// <summary>提醒要出現。圖在背景讀，電腦忙的時候會晚一點。</summary>
    static void Shown(int _, string why = "要出現") => Check.True(Soon(() => Overlays().Count == 1), why);
    static T OnUi<T>(Func<T> make) { T made = default!; OnUi(() => { made = make(); }); return made; }
    /// <summary>視窗相關的測試要在有訊息迴圈的 STA 執行緒上跑。</summary>
    static void OnUi(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try { test(); } catch (Exception e) { error = e; }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
