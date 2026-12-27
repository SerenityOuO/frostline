using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Frostline.App.Overlay;
using Frostline.App.Stream;
using Frostline.Client;
using Frostline.Configuration;
using Frostline.Live;
using Frostline.Mine;
using Frostline.Rating;
using Frostline.Stats;
using Frostline.Vision;

namespace Frostline.App;

/// <summary>把所有部分接起來，並決定主視窗何時休息。除了特別註明的以外，都在畫面執行緒上跑。</summary>
sealed partial class AppHost
{
    readonly Application app;
    readonly Dispatcher ui;
    readonly SettingsStore settings;
    readonly StatsSource stats;
    readonly GameClient client;
    readonly RatingService ratings;
    readonly LiveCoordinator live;
    readonly MyGames games;
    readonly CatchUp catchUp;
    readonly Norms norms;
    readonly ApiBridge bridge;
    readonly Broadcast broadcast;
    readonly Updating updates;
    readonly Clipping clips;
    readonly Tray tray;
    readonly OverlayController overlays;
    ClipboardIds? clipboard;
    MainWindow? window;
    bool inGame, reopen, quitting, broadcasting;
    string? untold; // 對局中出的問題，打完再說
    bool warned;    // 說過遊戲是全螢幕了，開著的這段時間不再說

    /// <summary>對局中不跳任何會搶焦點的視窗。</summary>
    public bool InGame => inGame;
    public MainWindow? Window => window;

    public AppHost(Application app, string[] args)
    {
        (this.app, this.args) = (app, args);
        ui = app.Dispatcher;
        settings = new(Paths.SettingsFile);
        stats = new(settings);
        client = new(settings, ClientOptions.FromArguments(args));
        ratings = new(Paths.RatingsFile, stats);
        live = new(settings, stats, client, client.History, ratings, new AugmentReader());
        games = new(Path.Combine(Paths.Data, "my-games.json"), () => stats.GetStyleOfAsync());
        catchUp = new(client.Own, games);
        norms = new(Path.Combine(Paths.Cache, "norms.json"), path => stats.GetJsonAsync(path), () => stats.Suspended);
        broadcast = new(settings);
        updates = Updating.Create(settings, args);
        clips = new(settings, args.SkipWhile(a => a != "--clips-with").ElementAtOrDefault(1) ?? "");
        bridge = new(Path.Combine(AppContext.BaseDirectory, "web"), settings, stats, ratings,
            new(() => live.Current, () => live.Fill, () => client.Current.MyPuuid, () => ui.Invoke(() => MemoryBytes().Total), broadcast, updates, games, clips, norms));

        tray = new(settings, broadcast);
        tray.Open += () => Reveal();
        tray.Quit += chosen => _ = QuitAsync(chosen);
        tray.HintClicked += OnHintClicked;
        Palette.UseFont(settings.Current.Font);
        overlays = new(settings, stats, tray.Handle, GameWindow.Seen, () => ClientWindow.Find());
        tray.HotKey += _ => overlays.Toggle();

        // 這幾個都從背景執行緒來
        broadcast.Changed += () => ui.BeginInvoke(OnBroadcast);
        broadcast.Failed += why => ui.BeginInvoke(() => { if (!quitting) tray.Hint("直播模式已停止", why); });
        clips.Changed += () => ui.BeginInvoke(() => window?.Web?.Post("clips", new { }));
        clips.Joined += step => ui.BeginInvoke(() => { window?.Web?.Post("join", step); FollowUpdates(); });
        clips.Turned += () => ui.BeginInvoke(FollowUpdates);
        clips.Fetching += () => ui.BeginInvoke(() => { window?.Web?.Post("tool", new { clips.Tool }); FollowUpdates(); });
        clips.Songs.Arrived += file => ui.BeginInvoke(() => _ = AddSongAsync(file, chosen: false));
        clips.Failed += why => ui.BeginInvoke(() => { untold = why; TellClips(); });
        live.Changed += state => ui.BeginInvoke(() => OnLive(state));
        client.Changed += games.Follow;
        client.Changed += catchUp.Follow; // 排在後面：小本子先知道這一場打完了
        live.Changed += games.Follow;
        games.Changed += () => ui.BeginInvoke(() => window?.Web?.Post("games", new { }));
        norms.Changed += () => ui.BeginInvoke(() => window?.Web?.Post("norms", new { }));
        live.RatingsChanged += () => ui.BeginInvoke(() => window?.Web?.Post("rating", new { }));
        settings.Changed += (old, now) => { var fromPage = ApiBridge.FromPage; ui.BeginInvoke(() => OnSettings(old, now, fromPage)); };
        WireUpdates();
        app.SessionEnding += (_, _) => { if (window is not null) window.Quitting = true; }; // 登出或關機時不要再「收到系統匣」
    }

    /// <summary>開始和外面互動：連客戶端、看剪貼簿。檢查畫面用的指令不一定會呼叫。</summary>
    public void StartLive()
    {
        live.Start();
        Task.Run(clips.Start);
        clipboard = new(settings);
        if (settings.Current.StartWithWindows) Startup.Follow();
        StartUpdates();
    }

    public void Reveal(bool activate = true)
    {
        if (quitting) return; // 正在結束時又按了一次圖示：視窗已經關了，不能再打開
        if (window is null)
        {
            window = new(settings, bridge, Given("--page") ?? "");
            if (args.Contains("--shrunk")) window.Shrink();
            window.Message += OnPageMessage;
            window.HiddenToTray += () =>
            {
                reopen = false; // 對局中自己收起來的，打完就不用再跳出來
                if (window.State.TrayHintShown) return;
                window.NoteTrayHintShown();
                tray.Hint("霜線還在這裡", "視窗收到右下角了，打遊戲時會自己出現。按圖示可以再打開，按右鍵可以結束。");
            };
        }
        window.Reveal(activate);
    }

    void OnLive(LiveState state)
    {
        if (quitting) return;
        var playing = state.Phase == GamePhase.Game;
        if (playing != inGame)
        {
            clips.Playing = inGame = playing;
            if (playing) _ = EnterGameAsync(); else LeaveGame();
        }
        overlays.Update(state);
        window?.Web?.Post("live", state);
        if (!warned && state is { Covered: true, Supported: true, Phase: GamePhase.Select }) // 這時桌面還看得到，而且馬上就能進去改
        {
            warned = true;
            tray.Hint("全螢幕看不到海克斯標籤", "進遊戲後按 Esc，到「影像」把視窗模式改成「無邊框」。");
        }
        FollowUpdates();
    }

    async Task EnterGameAsync()
    {
        _ = Task.Run(clips.Check);
        if (settings.Current.SleepInGame && window is { BesideGame: false })
        {
            reopen = window.IsVisible;
            await window.RestAsync();
        }
        // 收好之後才降優先權：遊戲把 CPU 吃滿時，降了之後自己的收尾會排不到
        if (inGame) Power.SetGameMode(true);
    }

    void LeaveGame()
    {
        Power.SetGameMode(false);
        TellClips();
        if (!reopen) return;
        reopen = false;
        window!.Reveal(activate: false); // 這時使用者多半在看結算畫面，不要搶走焦點
    }

    void TellClips()
    {
        if (quitting || inGame || untold is null) return;
        if (!(Clips.Ffmpeg.Fixable(untold) && window is { IsVisible: true, WindowState: not WindowState.Minimized })) tray.Hint("自動剪片", untold); // 視窗開著的話，畫面上已經有下載的按鈕
        untold = null;
    }

    void ChooseClipFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "剪好的影片要存在哪裡", InitialDirectory = Directory.Exists(clips.Folder) ? clips.Folder : "" };
        if (dialog.ShowDialog(window) == true && !clips.Move(dialog.FolderName)) MessageBox.Show(window!, "這個資料夾不能存東西，換一個試試。", "霜線", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void ChooseSong()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "選一首歌", Filter = Songs.Filter };
        if (dialog.ShowDialog(window) == true) _ = AddSongAsync(dialog.FileName, chosen: true);
    }

    /// <param name="chosen">true＝使用者剛剛選的，直接放給他聽；下載好自動收進來的只加進清單</param>
    async Task AddSongAsync(string file, bool chosen)
    {
        object told;
        try { told = new { added = await clips.AddSongAsync(file), chosen }; }
        catch (Exception e) when (e is Frostline.Clips.StopException or IOException or UnauthorizedAccessException) { told = new { failed = "這首歌放不進來，換一首試試" }; }
        window?.Web?.Post("songs", told);
    }

    void OnBroadcast()
    {
        if (quitting) return;
        if (broadcast.Running != broadcasting)
        {
            broadcasting = broadcast.Running;
            if (broadcasting) tray.Hint("直播模式已開啟", $"Discord 分享畫面 → 應用程式 → 選「{LiveStream.WindowTitle}」，並打開聲音。");
        }
        window?.Web?.Post("broadcast", new { });
        FollowUpdates();
    }

    void OnSettings(Settings old, Settings now, bool fromPage)
    {
        if (old.StartWithWindows != now.StartWithWindows)
        {
            try { Startup.Set(now.StartWithWindows); }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { Log.Warn($"開機啟動沒有設定成功：{e.GetType().Name}"); }
        }
        if (old.Theme != now.Theme) window?.ApplyTheme();
        if (old.Font != now.Font) { Palette.UseFont(now.Font); overlays.Recast(); }
        if (old.Zoom != now.Zoom && window?.Web is { } pane) pane.Zoom = now.Zoom;
        if (old.Updates != now.Updates) { updates.Updater?.Wake(); OnUpdates(); }
        overlays.Arrange();
        tray.ShowState();
        if (!fromPage) window?.Web?.Post("settings", now);
    }

    void OnPageMessage(string type, JsonElement data)
    {
        switch (type)
        {
            case "minimize": window!.WindowState = WindowState.Minimized; break;
            case "maximize": window!.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; break;
            case "close": window!.HideToTray(); break;
            case "drag": window!.Drag(); break;
            case "twice": window!.TitleTwice(); break;
            case "menu": window!.TitleMenu(); break;
            case "size" when data.ValueKind == JsonValueKind.Object && data.TryGetProperty("small", out var small) && small.ValueKind is JsonValueKind.True or JsonValueKind.False: window!.Resize(wide: small.ValueKind == JsonValueKind.False); break;
            case "open" when data.ValueKind == JsonValueKind.Object && data.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String: WebPane.OpenOutside(url.GetString()); break;
            case "wipeRatings": _ = WipeAsync(); break;
            case "arrived": drawn.TrySetResult(); break;
            case "song": ui.BeginInvoke(ChooseSong); break;
            case "songsOnline": clips.Songs.Follow(); WebPane.OpenOutside(Songs.Official); break;
            case "report": ShowLog(); break;
            case "clipFolder": ui.BeginInvoke(ChooseClipFolder); break; // 等網頁這則訊息處理完再開，不然網頁會卡住
        }
    }

    /// <summary>打開紀錄檔在的資料夾，而且選好它，使用者直接拖去傳就好。</summary>
    static void ShowLog()
    {
        var file = Path.Combine(Paths.Logs, "frostline.log");
        Process.Start("explorer.exe", File.Exists(file) ? $"/select,\"{file}\"" : $"\"{Paths.Logs}\"")?.Dispose();   // 檔案不在還叫它選，檔案總管會跑去開「文件」
    }

    async Task WipeAsync()
    {
        try { await Task.Run(ratings.Wipe); }
        catch (Exception e) { Log.Warn($"對戰紀錄沒有清掉：{e.GetType().Name}"); }
        window?.Web?.Post("rating", new { });
    }

    /// <summary>（自己的工作集, 自己的私有工作集, 加上 WebView2 的私有工作集總和）。</summary>
    public (long WorkingSet, long Own, long Total) MemoryBytes()
    {
        var (workingSet, own) = Power.Memory();
        return (workingSet, own, own + (window?.Web?.Processes.Sum(id => Power.Memory(id).Private) ?? 0));
    }

    /// <param name="chosen">使用者自己選了「結束」，不是系統或換檔程式請我們走</param>
    public async Task QuitAsync(bool chosen = false)
    {
        if (quitting) return;
        var last = chosen ? PrepareLastAsync() : null;
        quitting = true;
        chance.Stop();
        overlays.Dispose();
        tray.Dispose();
        clipboard?.Dispose();
        var silent = Task.WhenAll(Task.Run(broadcast.Dispose), Task.Run(clips.Dispose));
        if (window is not null) { window.Quitting = true; window.Close(); }
        await Task.WhenAny(silent, Task.Delay(9000));
        try
        {
            await live.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            await catchUp.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            await games.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception e) { Log.Warn($"結束時有工作沒有收完：{e.GetType().Name}"); }
        ratings.Dispose();
        stats.Dispose();
        if (last is not null) await UpdateLastAsync(last);
        updates.Dispose();
        app.Shutdown();
    }
}
