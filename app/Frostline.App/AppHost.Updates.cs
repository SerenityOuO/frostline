using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Frostline.App.Overlay;

namespace Frostline.App;

/// <summary>
/// 換成新版的那一段：挑沒人在用的時候，把自己交給新版的安裝檔（tools/installer/Update.cs），重開之後再接回來。都在畫面執行緒上。
/// 選角和對局中不連網、不下載、不換；直播中、背景正在錄或剪、正在匯出影片時不換。
/// </summary>
sealed partial class AppHost
{
    readonly string[] args; // 重開時照樣帶上
    readonly DispatcherTimer chance = new() { Interval = TimeSpan.FromSeconds(20) };
    readonly TaskCompletionSource drawn = new(); // 剛換好時，網頁把換檔的畫面接著畫出來了
    TimeSpan hiddenFor = TimeSpan.FromMinutes(1), awayFor = TimeSpan.FromMinutes(5);
    long lastSeen;
    bool leaving, cardWanted, rehearsing;

    string? Busy => broadcast.Running ? "live" : InMatch(live.Current.Phase) ? "game" : clips.Joining is not null ? "join" : clips.Working || clips.Installing ? "clips" : null;
    static bool InMatch(GamePhase phase) => phase is GamePhase.Ready or GamePhase.Select or GamePhase.Loading or GamePhase.Game;

    void WireUpdates()
    {
        updates.HandOver = line => ui.InvokeAsync(() => HandOverAsync(line)).Task.Unwrap();
        if (updates.Updater is not { } updater) return;
        if (rehearsing = args.Contains("--updates-from")) (hiddenFor, awayFor, chance.Interval) = (TimeSpan.FromSeconds(3), TimeSpan.Zero, TimeSpan.FromSeconds(1)); // 演練不用等那麼久
        updater.Changed += () => ui.BeginInvoke(OnUpdates);
        chance.Tick += (_, _) => TakeChance();
        tray.Renew += () => { if (window is { IsVisible: true, Web.Loaded: true }) window.Web.Post("update", new { turn = true, asked = true }); else _ = HandOverAsync(null); };
    }

    void StartUpdates()
    {
        if (updates.Updater is not { } updater) return;
        updater.Start();
        _ = TidyAsync(Given("--updated") is { } id ? ArriveAsync(id, nint.TryParse(Given("--under"), out var under) ? under : 0) : Task.CompletedTask);
    }
    string? Given(string option) => args.SkipWhile(a => a != option).ElementAtOrDefault(1);

    /// <summary>對局階段、直播、設定變了。</summary>
    void FollowUpdates()
    {
        clips.Online = !InMatch(live.Current.Phase);
        if (updates.Updater is not { } updater) return;
        updater.Paused = InMatch(live.Current.Phase);
        if (updates.Busy == Busy) return;
        updates.Busy = Busy;
        OnUpdates();
    }

    void OnUpdates()
    {
        if (quitting || updates.Updater is not { } updater) return;
        window?.Web?.Post("update", new { });
        var ask = settings.Current.Updates == "ask";
        tray.Fresh = ask && Busy is null && updater.Ready ? updater.View.To : null;
        if (ask && Busy is null && window is not { IsVisible: true } && updater.Tell())
        {
            cardWanted = true;
            tray.Hint($"霜線 {updater.View.To} 下載好了", "點這裡看改了什麼。");
        }
        var may = settings.Current.Updates == "auto" && updater.MayApply;
        if (may && !chance.IsEnabled) lastSeen = Environment.TickCount64;
        chance.IsEnabled = may;
    }

    /// <summary>按了通知：打開視窗，並直接翻到改了什麼。</summary>
    void OnHintClicked()
    {
        if (cardWanted) updates.ShowNext();
        cardWanted = false;
        Reveal();
        window?.Web?.Post("update", new { });
    }

    // ── 挑時間 ──

    /// <summary>視窗收著就等一分鐘；視窗開著要等人離開電腦一陣子。別的程式佔滿整個螢幕時（遊戲、影片）都不換，免得卡一下。</summary>
    internal static bool GoodMoment(GamePhase phase, string? busy, bool visible, TimeSpan hidden, TimeSpan away, bool full, TimeSpan hiddenFor, TimeSpan awayFor) =>
        busy is null && phase is GamePhase.Offline or GamePhase.Idle && !full && (visible ? away >= awayFor : hidden >= hiddenFor);

    /// <summary>使用者看不看得到視窗。縮在工作列上也看不到，和收在右下角一樣。</summary>
    internal static bool InSight(bool open, WindowState state) => open && state != WindowState.Minimized;

    void TakeChance()
    {
        var visible = window is { } w && InSight(w.IsVisible, w.WindowState);
        if (visible) lastSeen = Environment.TickCount64;
        var full = GameWindow.Find() != 0 || !rehearsing && Native.FullScreen(); // 演練開在看不見的桌面上，那裡系統一律說忙碌
        if (quitting || leaving || !GoodMoment(live.Current.Phase, Busy, visible, TimeSpan.FromMilliseconds(Environment.TickCount64 - lastSeen), Native.Away(), full, hiddenFor, awayFor)) return;
        if (window is { IsVisible: true, WindowState: not WindowState.Minimized, Web.Loaded: true }) window.Web.Post("update", new { turn = true }); // 網頁先畫換檔的畫面，再叫我們換
        else _ = HandOverAsync(null, asked: false);
    }

    // ── 交出去 ──

    Task<bool> HandOverAsync(UpdateLine? line) => HandOverAsync(line, line?.Asked ?? true);

    /// <summary>叫起新版的安裝檔，它準備好了就結束自己讓它換。回傳真代表交出去了。</summary>
    async Task<bool> HandOverAsync(UpdateLine? line, bool asked)
    {
        if (quitting || leaving || Busy is not null || updates.Updater is not { } updater) return false;
        leaving = true;
        try
        {
            if (await updater.TakeAsync() is not { } setup || quitting || Busy is not null) return false; // 等的時候可能進了選角
            var id = Guid.NewGuid().ToString("N");
            var start = Order(setup, id, asked, [.. Again().Select(a => "/run:" + a), .. line is not null && window?.Stage(line) is { } stage ? stage : []]);
            updater.Trying();
            if (await Task.Run(() => Handover.Begin(start, id)) is { } why) { updater.Blocked(why, asked); return false; }
        }
        finally { leaving = false; }
        if (quitting) return true;
        window?.Still();
        _ = ui.BeginInvoke(DispatcherPriority.Background, () => { _ = QuitAsync(); }); // 先讓網頁那個要求回完，WebView2 才收得快
        return true;
    }

    ProcessStartInfo Order(string setup, string id, bool asked, IEnumerable<string> more)
    {
        var view = updates.Updater!.View;
        var start = new ProcessStartInfo(setup) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(setup) };
        foreach (var a in (string[])["/update", "/dir:" + AppContext.BaseDirectory.TrimEnd('\\'), "/from:" + view.Version, "/to:" + view.To, "/id:" + id, .. asked ? ["/asked"] : Array.Empty<string>(), .. more]) start.ArgumentList.Add(a);
        return start;
    }

    /// <summary>重開時的參數：回到同一頁，同樣是開著、縮著或收著，也不搶走別人的焦點。</summary>
    IEnumerable<string> Again()
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--updated" or "--under" or "--page") i++;
            else if (args[i] is not ("--minimized" or "--shrunk" or "--quietly")) yield return args[i];
        }
        if (window is not { IsVisible: true }) { yield return "--minimized"; yield break; }
        if (window.WindowState == WindowState.Minimized) yield return "--shrunk";
        if (!window.InFront) yield return "--quietly";
        if (window.Web?.Hash is { Length: > 0 } page) { yield return "--page"; yield return page; }
    }

    /// <summary>使用者選了「結束」，剛好有新版：關掉之後在背景換好，下次打開就是新的。</summary>
    async Task<ProcessStartInfo?> PrepareLastAsync()
    {
        if (settings.Current.Updates != "auto" || updates.Updater is not { MayApply: true } updater || leaving || Busy is not (null or "clips")) return null; // 正在剪的反正要停，下次打開會接著剪
        if (await updater.TakeAsync() is not { } setup) return null;
        updater.Trying();
        return Order(setup, "last", asked: false, ["/norun"]);
    }
    static async Task UpdateLastAsync(Task<ProcessStartInfo?> order)
    {
        try { if (await order is { } start) Process.Start(start)?.Dispose(); }
        catch (Exception e) { Log.Warn($"結束時沒有順便更新：{e.GetType().Name}"); } // 不可以因為這個就關不掉
    }

    // ── 重開之後 ──

    /// <summary>剛換完檔打開的。看得到視窗的，要等網頁真的畫出來才算開好；等換檔程式讓開，再換成平常的畫面。</summary>
    async Task ArriveAsync(string id, nint under)
    {
        if (window is { IsVisible: true })
        {
            if (under != 0) window.GoUnder(under);
            await drawn.Task;
        }
        else await Task.Delay(1500);
        Handover.Opened(id);
        Program.Settled();
        updates.Updater!.Settle();
        for (var i = 0; i < 600 && under != 0 && Native.IsWindowVisible(under); i++) await Task.Delay(16);
        updates.Arriving = null;
        window?.Web?.Post("update", new { arrived = true });
    }

    /// <summary>清掉換檔留下的東西。換檔程式要等它自己結束才刪得掉，所以多試幾次。</summary>
    async Task TidyAsync(Task arrived)
    {
        await arrived; // 還沒確定這一版開得起來之前，舊版可能還要用
        var left = Path.Combine(AppContext.BaseDirectory, ".update"); // 名稱和 Update.cs 的一樣
        for (var i = 0; i < 40 && !quitting; i++)
        {
            await Task.Delay(3000);
            if (Handover.InProgress(AppContext.BaseDirectory)) continue;
            try
            {
                await Task.Run(() => { if (Directory.Exists(left)) Directory.Delete(left, true); });
                if (updates.Updater!.Clean()) return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
