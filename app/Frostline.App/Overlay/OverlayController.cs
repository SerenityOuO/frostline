using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Frostline.App.Overlay;

/// <summary>
/// 決定四個浮窗要不要出現、放在哪裡。全部在畫面執行緒上跑。
/// 只有「有東西要顯示」時才監看遊戲或客戶端的視窗；其他時間沒有視窗、沒有計時器、也不占快速鍵。
/// </summary>
sealed class OverlayController : IDisposable
{
    const int HotKeyId = 1;
    /// <summary>Alt+`，按住不重複。整台電腦只有一份，所以測試一起跑時每個行程會換成自己的。</summary>
    internal static (uint Modifiers, uint Key) HotKey = (0x4001, 0xC0);
    readonly ISettingsStore settings;
    readonly nint hotKeyWindow;
    readonly Func<PixelRect?> gameArea;
    readonly Func<nint> clientWindow;
    readonly Func<nint, PixelPoint?> pointer;
    readonly Portraits portraits;
    readonly RatingsGate gate = new();
    readonly DispatcherTimer countdown = new() { Interval = RatingsGate.StayAfterStart };
    readonly DispatcherTimer follow = new() { Interval = TimeSpan.FromSeconds(1) }; // 補抓遊戲視窗搬動或改解析度
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly DispatcherTimer remind = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(60) };  // 選定英雄之後，看滑鼠停在哪一位隊友那一列。浮窗滑鼠會穿過去，只能自己去問
    readonly Native.WinEventHandler onForeground, onOrder, onClient;
    nint foregroundHook, orderHook, clientHook;
    uint clientProcess;
    bool hotKey, hotKeyRefused, reordered;
    LiveState state = new();

    (OverlayWindow Window, RatingsView View)? ratings;
    (OverlayWindow Window, AugmentsView View)? augments;
    (OverlayWindow Window, SelectView View)? select;
    (OverlayWindow Window, BuildHintView View)? hint;
    (IReadOnlyList<int> Items, IReadOnlyList<ImageSource> Icons, string? Foe) change = ([], [], null); // 正在提醒要改出的裝備，圖還在讀時 Icons 是空的；Foe 是因為對面哪一種傷害
    bool faced;   // 這一場已經提醒過對面的傷害
    IReadOnlyList<SelectView.Piece> pieces = [];
    int pointed = -1, passing = -1;   // 現在說的是第幾位隊友、上一次看滑鼠在第幾位；都沒有是 -1
    readonly SelectCue cue;

    /// <param name="gameArea">看得到遊戲時的畫面範圍；被蓋住、縮小回 null。平常就是 GameWindow.Seen</param>
    /// <param name="clientWindow">客戶端主視窗，沒開是 0。平常就是 ClientWindow.Find</param>
    /// <param name="look">看一次客戶端畫面，東西擺好了沒。平常就是 SelectSight.Look</param>
    /// <param name="pointer">滑鼠指著客戶端的哪裡。平常就是 ClientWindow.Pointer</param>
    public OverlayController(ISettingsStore settings, IStatsSource stats, nint hotKeyWindow, Func<PixelRect?> gameArea, Func<nint> clientWindow, Func<nint, SelectScene, bool>? look = null, Func<nint, PixelPoint?>? pointer = null)
    {
        (this.settings, this.hotKeyWindow, this.gameArea, this.clientWindow, this.pointer) = (settings, hotKeyWindow, gameArea, clientWindow, pointer ?? ClientWindow.Pointer);
        portraits = new(stats);
        portraits.Loaded += () => { if (state.Phase == GamePhase.Select) Arrange(); }; // 隊友該換成誰，讀到頭像才畫得出來
        cue = new(scene => (look ?? SelectSight.Look)(clientWindow(), scene), ArrangeSelect);
        onForeground = (_, _, _, _, _, _, _) => Arrange();
        onOrder = (_, _, window, _, _, _, _) => { if (window == Native.GetDesktopWindow()) Restack(); };
        onClient = (_, _, _, part, _, _, _) => { if (part == 0 /* 視窗本身，不是滑鼠游標之類的 */) ArrangeSelect(); };
        countdown.Tick += (_, _) => { countdown.Stop(); gate.TimeUp(); Arrange(); };
        follow.Tick += (_, _) => Arrange();
        settle.Tick += (_, _) => { settle.Stop(); if (reordered) Restack(); };
        remind.Tick += (_, _) => { remind.Stop(); change = ([], [], null); Face(); Arrange(); };
        hover.Tick += (_, _) => Point();
    }

    bool Animate => settings.Current.Motion != "off" && SystemParameters.ClientAreaAnimation;

    public void Update(LiveState next)
    {
        var before = state;
        state = next;
        if (!Same(Core(next), Core(before)))
        {
            change = ([], [], null);
            // 選了海克斯才提醒，買了什麼是他自己決定的，對局頁會跟著換。第一次給的那套不必提醒；三件都已經買齊了，也沒有要他改什麼
            if (next is { Phase: GamePhase.Game, Build: { } build } && Core(before).Count > 0 && next.Picked.Count > before.Picked.Count
                && build.Core.Except(build.Bought).Any()) _ = RemindAsync(build.Core, build.Icons, null);
        }
        if (Own(next)) change = ([], [], null);   // 他有自己的出法，這一場都不再說
        if (next.Phase is not (GamePhase.Loading or GamePhase.Game)) faced = false;
        Face();
        countdown.IsEnabled = gate.Enter(next.Phase) || countdown.IsEnabled && next.Phase == GamePhase.Game;
        var players = next.Teams.SelectMany(t => t.Players);
        List<int> faces = [.. Features.Ratings && (gate.Usable || next.Phase == GamePhase.Select) && settings.Current.OverlayRatings ? players.Select(p => p.ChampionId) : [],
            .. settings.Current.OverlaySelect ? players.Select(p => p.Swap?.Id ?? 0).Where(id => id > 0) : []];
        if (faces.Count > 0) _ = portraits.LoadAsync(faces); else portraits.Clear();
        Arrange();
    }

    static IReadOnlyList<int> Core(LiveState live) => live.Build?.Core ?? [];
    static bool Own(LiveState live) => live.Build is { OwnWay: true };
    public static string Foe(LiveFoes foes) => foes.Physical > .5 ? "對面物理" : "對面魔法";
    /// <summary>現在推的那一套是哪個流派、勝率多少；不知道是 null。</summary>
    public static (string Name, double? Rate)? Way(LiveState live) => live.Ways?.FirstOrDefault(w => w.Key == live.Build?.Key) is { Rate: { } rate } way ? (way.Name, rate) : null;
    /// <summary>這位英雄的海克斯一共分成幾派；不知道是 0。</summary>
    public static int Kinds(LiveState live) => live.Suited?.SelectMany(g => g.Styles).Where(s => s.Fits).DistinctBy(s => s.Key).Count() ?? 0;
    /// <summary>還是同樣那幾件。只換了先後不算換，不必再叫他看一次。</summary>
    static bool Same(IReadOnlyList<int> a, IReadOnlyList<int> b) => a.Order().SequenceEqual(b.Order());

    public void Toggle() { gate.Toggle(); Arrange(); }

    /// <summary>對面大多打同一種傷害、也因此換了裝備，一場說一次就好。正在提醒換核心裝備時，等它說完再說。</summary>
    void Face()
    {
        if (faced || change.Items.Count > 0 || Own(state) || state is not { Phase: GamePhase.Game, Foes: { Guards.Count: > 0 } foes }) return;
        faced = true;
        _ = RemindAsync(foes.Guards, foes.Icons, Foe(foes));
    }

    /// <param name="foe">因為對面哪一種傷害；平常換了一套是 null</param>
    async Task RemindAsync(IReadOnlyList<int> items, IReadOnlyList<string> paths, string? foe)
    {
        remind.Stop();
        change = (items, [], foe);
        var icons = await portraits.IconsAsync(paths);
        if (!ReferenceEquals(change.Items, items)) return; // 讀圖的時候又變了
        change = (items, icons, foe);
        remind.Start();
        Arrange();
    }

    /// <summary>照目前的狀態、設定、前景視窗把四個浮窗擺好。重複呼叫沒有副作用。</summary>
    public void Arrange()
    {
        var s = settings.Current;
        var canRate = Features.Ratings && s.OverlayRatings && gate.Usable && state.Supported != false && state.Teams.Count > 0;
        HoldHotKey(canRate);
        var showRatings = canRate && gate.Open;
        var offers = s.OverlayAugments && state.Phase == GamePhase.Game ? state.Augments?.Offers ?? [] : null;
        var showAugments = offers is not null && offers.Any(o => o.Here);
        pieces = Pieces();
        var showChange = change.Icons.Count > 0 && s.OverlayAugments && state.Phase == GamePhase.Game;
        Watch(showRatings || showAugments || showChange);
        cue.Enter(pieces.Count == 0 ? null : new(state.Cards.Count, Math.Min(state.Bench.Count, SelectView.Seats)));
        ArrangeSelect();

        var game = showRatings || showAugments || showChange ? gameArea() : null;
        if (!showRatings) { ratings?.Window.Leave(Animate); ratings = null; }
        else if (game is not { } area) ratings?.Window.Hide();
        else
        {
            if (ratings is null) { var view = new RatingsView(portraits) { HasHotKey = hotKey }; ratings = (new(view), view); }
            var (window, content) = ratings.Value;
            content.Update(state, Animate && window.IsVisible);
            var unit = area.Height / 1080.0;
            window.Place(RatingsPlace(area, content.DesignSize, s.OverlayPosition), unit);
            window.Appear(Animate);
        }

        // 同一局會收起、打開、再選好幾次，所以標籤淡掉之後視窗只是藏起來，離開對局才關
        if (offers is null) { augments?.Window.Leave(Animate); augments = null; }
        else if (showAugments && game is null) augments?.Window.Hide();
        else if (showAugments || augments is not null)
        {
            if (augments is null)
            {
                var view = new AugmentsView();
                var shell = new OverlayWindow(view);
                view.Vanished += shell.Hide;
                augments = (shell, view);
            }
            var (window, content) = augments.Value;
            content.Update(offers, s.AugmentStyle != "tier", s.TierNames != "letters", Animate, state.Build?.Key, Kinds(state));
            window.Place(content.Bounds, content.Unit);
            if (showAugments) window.Appear(false);   // 濃淡由每張標籤自己管
        }

        if (!showChange) { hint?.Window.Leave(Animate); hint = null; }
        else if (game is not { } screen) hint?.Window.Hide();
        else
        {
            if (hint is null) { var view = new BuildHintView(); hint = (new(view), view); }
            var (window, content) = hint.Value;
            content.Update(change.Icons, [.. change.Items.Select(state.Build!.Bought.Contains)], change.Foe is { } foe ? (foe, null) : Way(state));
            window.Place(content.Place(screen), screen.Height / 1080.0);
            window.Appear(Animate);
        }
    }

    /// <summary>選角浮窗跟著客戶端走，不管客戶端是不是在前景。客戶端的卡片或英雄還沒擺好時不出現；換下一幕時直接收掉，不淡出，免得留在空畫面上。</summary>
    void ArrangeSelect()
    {
        var client = pieces.Count > 0 ? clientWindow() : 0;
        WatchClient(client);
        var shown = cue.Open ? ClientWindow.Area(client) : null;
        hover.IsEnabled = shown is not null && SelectView.Mates(state) > 0;
        if (!hover.IsEnabled) { passing = -1; Tell(-1); }   // 下一次出現時從沒有指著誰開始
        if (!cue.Open) { select?.Window.Leave(animate: false); select = null; }
        else if (shown is not { } area) select?.Window.Hide();
        else
        {
            if (select is null) { var view = new SelectView(); select = (new(view), view); }
            var (window, content) = select.Value;
            content.Update(pieces, Animate);
            content.Fit(area);
            window.Place(content.Bounds, content.Unit, client);
            window.Appear(Animate);
        }
    }

    /// <summary>換了字體：畫好的收掉，要顯示的馬上用新的字重畫。</summary>
    public void Recast()
    {
        foreach (var window in new[] { ratings?.Window, augments?.Window, select?.Window, hint?.Window }) window?.Leave(animate: false);
        (ratings, augments, select, hint) = (null, null, null, null);
        Arrange();
    }

    IReadOnlyList<SelectView.Piece> Pieces() => settings.Current.OverlaySelect ? SelectView.Read(state, portraits.Get, pointed) : [];

    void Tell(int row)
    {
        if (row == pointed) return;
        pointed = row;
        pieces = Pieces();
    }

    /// <summary>滑鼠停在哪一位隊友那一列，就說他該換成誰。連續兩次都看到在同一列才算，只是經過不會閃。</summary>
    void Point()
    {
        var client = clientWindow();
        var row = ClientWindow.Area(client) is { } area && pointer(client) is { } at ? SelectView.MateUnder(area, at, SelectView.Mates(state)) : -1;
        var stay = row == passing;
        passing = row;
        if (!stay || row == pointed) return;
        Tell(row);
        ArrangeSelect();
    }

    /// <summary>
    /// 有視窗換了上下層就貼回客戶端上面，但 50 毫秒內最多一次。
    /// 別的程式如果也堅持貼在同一個位置，兩邊會一直互相插隊，不限制就會把 CPU 吃滿。
    /// </summary>
    void Restack()
    {
        reordered = settle.IsEnabled;
        if (reordered) return;
        settle.Start();
        ArrangeSelect();
    }

    /// <summary>預設靠左、上下置中；使用者有指定就用指定的，但一定留在遊戲畫面裡。</summary>
    public static PixelRect RatingsPlace(PixelRect game, Size design, double[]? at)
    {
        var unit = game.Height / 1080.0;
        int width = (int)Math.Ceiling(design.Width * unit), height = (int)Math.Ceiling(design.Height * unit);
        var (x, y) = at is [var fx, var fy] ? (fx * game.Width, fy * game.Height) : (24 * unit, (game.Height - height) / 2.0);
        return new(game.Left + (int)Math.Clamp(x, 0, Math.Max(0, game.Width - width)), game.Top + (int)Math.Clamp(y, 0, Math.Max(0, game.Height - height)), width, height);
    }

    void Watch(bool on)
    {
        follow.IsEnabled = on;
        Listen(ref foregroundHook, on, 3 /* 前景視窗換人 */, 3, onForeground);
    }

    /// <summary>選角時盯著客戶端，全部靠系統來通知，不必定時去看。</summary>
    void WatchClient(nint client)
    {
        // 任何視窗換了上下層，系統都用桌面的名義通知。只聽「前景視窗換人」不夠：前景沒變時，客戶端也可能被推到後面或拉到前面
        Listen(ref orderHook, pieces.Count > 0, 0x8004, 0x8004, onOrder);

        uint process = 0;
        if (client != 0) Native.GetWindowThreadProcessId(client, out process);
        if (process == clientProcess) return;
        clientProcess = process;
        Listen(ref clientHook, false);
        // 客戶端自己的視窗搬動、縮放、縮小、藏起來、換虛擬桌面
        Listen(ref clientHook, process != 0, 0x8002, 0x8018, onClient, process);
    }

    static void Listen(ref nint hook, bool on, uint first = 0, uint last = 0, Native.WinEventHandler? handler = null, uint process = 0)
    {
        if (on && hook == 0) hook = Native.SetWinEventHook(first, last, 0, handler!, process, 0, 0);
        else if (!on && hook != 0) { Native.UnhookWinEvent(hook); hook = 0; }
    }

    void HoldHotKey(bool on)
    {
        if (on == hotKey || on && hotKeyRefused) return;
        if (!on) { Native.UnregisterHotKey(hotKeyWindow, HotKeyId); hotKey = false; return; }
        hotKey = Native.RegisterHotKey(hotKeyWindow, HotKeyId, HotKey.Modifiers, HotKey.Key);
        if (hotKey) return;
        hotKeyRefused = true; // 記一次就好，不要每次更新都重試、重寫紀錄
        Log.Warn($"Alt+` 被別的程式占用，這次不能用快速鍵叫出浮窗（錯誤 {Marshal.GetLastWin32Error()}）");
    }

    public void Dispose()
    {
        countdown.Stop();
        settle.Stop();
        remind.Stop();
        hover.Stop();
        Watch(false);
        cue.Enter(null);
        pieces = [];
        WatchClient(0);
        HoldHotKey(false);
        ratings?.Window.Close();
        augments?.Window.Close();
        select?.Window.Close();
        hint?.Window.Close();
    }
}

static class GameWindow
{
    const string Kind = "RiotWindowClass";

    /// <summary>遊戲視窗，不管在不在前景；沒開是 0。</summary>
    public static nint Find() => Native.FindWindowExW(0, 0, Kind, null);
    /// <summary>看得到遊戲時，它的畫面範圍（實際像素，不含視窗外框）；被別的視窗蓋住、縮小就回 null。人在另一個螢幕用別的程式時，遊戲還是看得到。</summary>
    public static PixelRect? Seen() => Find() is not 0 and var game && Frostline.Live.WindowFinder.IsSeen(game) ? Area(game) : null;

    public static PixelRect? Area(nint window)
    {
        if (window == 0 || Native.ClassName(window) != Kind || !Native.GetClientRect(window, out var client) || client.Height < 300) return null;
        var corner = new PixelPoint();
        Native.ClientToScreen(window, ref corner);
        return new(corner.X, corner.Y, client.Width, client.Height);
    }
}
