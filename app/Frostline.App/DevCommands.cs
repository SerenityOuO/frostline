using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Frostline.App.Overlay;
using Frostline.Client;
using Frostline.Configuration;
using Frostline.Live;
using Frostline.Mine;
using Frostline.Rating;
using Frostline.Stats;
using Frostline.Vision;
using Microsoft.Web.WebView2.Core;

namespace Frostline.App;

/// <summary>
/// 開發時檢查用的參數，做完就結束，不和正在執行的霜線互相影響：
///   --smoke 秒數 [量幾秒] [--minimized]                 開主畫面、量記憶體與 CPU、放掉 WebView2 再量一次；
///                                                       加上 --mock 而且對局開始了，就量對局中的，並等到打完看主畫面有沒有回來
///   --shots 資料夾 #/路徑 [#/路徑 ...]                    把每一頁存成圖片與文字；有 --mock 時 #/live 會跟著拍到打完，每個階段另存一份資料。
///                                                       路徑之間可以夾步驟：click:選擇器（真的滑鼠點下去）、js:程式（印出結果）、shot:檔名。
///                                                       平常不搶焦點；加上 --front 會像真的在用一樣拿到焦點，檢查全螢幕才需要
///   --serve 埠號 [--web 資料夾]                           不開視窗，把網頁和 /api 放在 http://127.0.0.1:埠號/ 給瀏覽器看；有 --mock 才有對局
///   --render-overlay live.json 輸出.png [ratings|augments|tiers|letters|select|build|foes] [畫面高度] [背景圖] [--font sans|line|round]  把浮窗畫成圖檔；select:2 是滑鼠停在由上往下第三位隊友那一列
/// </summary>
static class DevCommands
{
    public static int? TryRun(string[] args)
    {
        if (args is not ["--smoke" or "--shots" or "--serve" or "--render-overlay", _, ..]) return null;
        Native.AttachConsole(-1); // 視窗程式預設沒有主控台，借用呼叫者的
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(output);
        // 和平常使用的資料分開；要搶同一個資料庫或 WebView2 資料夾會量不準
        Paths.Data = Path.Combine(AppContext.BaseDirectory, "data-dev");
        Clips.Wishes.DefaultFolder = Path.Combine(Paths.Data, "霜線剪片");
        try
        {
            switch (args[0])
            {
                case "--smoke": return Run(app => SmokeAsync(app, int.Parse(args[1]), args));
                case "--shots": return Run(app => ShotsAsync(app, args[1], args));
                case "--serve": ServeAsync(int.Parse(args[1]), args).GetAwaiter().GetResult(); return 0;

                default:
                    if (args.SkipWhile(a => a != "--font").ElementAtOrDefault(1) is { } font) Palette.UseFont(font);
                    RenderOverlay(args[1], args[2], args.ElementAtOrDefault(3) ?? "ratings", int.Parse(args.ElementAtOrDefault(4) ?? "2160"), args.ElementAtOrDefault(5) is { } back && back != "--font" ? back : null);
                    return 0;
            }
        }
        catch (Exception e) { Console.WriteLine("失敗：" + e); return 1; }
    }

    static int Run(Func<Application, Task<int>> work)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var code = 1;
        app.Startup += async (_, _) =>
        {
            try { code = await work(app); }
            catch (Exception e) { Console.WriteLine("失敗：" + e); app.Shutdown(); }
        };
        app.Run();
        return code;
    }

    // ── --smoke ──

    static async Task<int> SmokeAsync(Application app, int seconds, string[] args)
    {
        var clock = Stopwatch.StartNew();
        var host = new AppHost(app, args);
        // 沒有指定模擬客戶端就不連線，檢查畫面時不碰使用者真的客戶端
        if (args.Contains("--mock")) host.StartLive();
        var (ok, played) = (true, false);
        if (!args.Contains("--minimized"))
        {
            host.Reveal(activate: false);
            while (host.Window!.Web is not { Loaded: true } && clock.Elapsed.TotalSeconds < seconds) await Task.Delay(20);
            Console.WriteLine($"頁面檔案載入：{clock.ElapsedMilliseconds} 毫秒");
            while (await Heading(host) == "" && clock.Elapsed.TotalSeconds < seconds) await Task.Delay(20);
            Console.WriteLine($"首頁內容出現：{clock.ElapsedMilliseconds} 毫秒");
            await Until(clock, seconds);
            var title = await Heading(host);
            ok = title != "" && title != "資料沒有載入" && host.Window.Web!.Failures == 0;
            Console.WriteLine($"頁面載入：{(ok ? "成功" : "失敗")}（標題「{title}」，處理失敗的要求 {host.Window.Web!.Failures} 個，網址後段「{host.Window.Web.Hash}」）");
            Memory(host, "開著主畫面");
            uint[] children = [.. host.Window.Web.Processes];
            for (var wait = Stopwatch.StartNew(); args.Contains("--mock") && !host.InGame && wait.Elapsed.TotalSeconds < 60;) await Task.Delay(100);
            if (played = host.InGame) Console.WriteLine("對局開始了，主畫面應該自己收起來");
            else _ = host.Window.RestAsync();
            var gone = Stopwatch.StartNew();
            int left;
            while ((left = children.Count(id => Power.Memory(id).WorkingSet > 0)) > 0 && gone.Elapsed.TotalSeconds < 10) await Task.Delay(50);
            Console.WriteLine($"放掉 WebView2：原本 {children.Length} 個行程，{gone.ElapsedMilliseconds} 毫秒後還剩 {left} 個");
            await Task.Delay(1000);
        }
        else { await Until(clock, seconds); Power.Trim(); await Task.Delay(1000); }
        Memory(host, "沒有主畫面");

        using var me = Process.GetCurrentProcess();
        var (before, idle) = (me.TotalProcessorTime, Stopwatch.StartNew());
        await Task.Delay(TimeSpan.FromSeconds(int.TryParse(args.ElementAtOrDefault(2), out var measure) ? measure : Math.Max(3, seconds)));
        me.Refresh();
        Console.WriteLine($"閒置 CPU：{idle.Elapsed.TotalSeconds:0.0} 秒用了 {(me.TotalProcessorTime - before).TotalMilliseconds:0} 毫秒，占整台 {(me.TotalProcessorTime - before) / idle.Elapsed / Environment.ProcessorCount:P3}");
        Memory(host, "閒置之後");
        Console.WriteLine($"優先權：{me.PriorityClass}");
        if (played)
        {
            while (host.InGame) await Task.Delay(200);
            while (await Heading(host) == "") await Task.Delay(100);
            Console.WriteLine($"打完了：主畫面回到「{await Heading(host)}」（{host.Window!.Web!.Hash}），優先權 {Process.GetCurrentProcess().PriorityClass}");
        }
        Console.WriteLine($"累計 CPU 時間：{me.TotalProcessorTime.TotalMilliseconds:0} 毫秒");
        await host.QuitAsync();
        return ok ? 0 : 1;
    }

    static async Task Until(Stopwatch clock, int seconds)
    {
        var left = TimeSpan.FromSeconds(seconds) - clock.Elapsed;
        if (left > TimeSpan.Zero) await Task.Delay(left);
    }

    static async Task<string> Heading(AppHost host) => host.Window?.Web is { Loaded: true } web
        ? JsonSerializer.Deserialize<string>(await web.View.ExecuteScriptAsync("document.querySelector('#outlet h1')?.textContent ?? ''"))! : "";

    static void Memory(AppHost host, string when)
    {
        var (workingSet, own, total) = host.MemoryBytes();
        Console.WriteLine($"{when}：工作集 {workingSet / 1048576.0:0.0} MB，私有工作集 {own / 1048576.0:0.0} MB，連同 WebView2 共 {total / 1048576.0:0.0} MB");
    }

    // ── --shots ──

    static async Task<int> ShotsAsync(Application app, string folder, string[] args)
    {
        Directory.CreateDirectory(folder);
        new SettingsStore(Paths.SettingsFile).Update(s => s with { SleepInGame = false }); // 不然一開打視窗就收起來，拍不到
        var host = new AppHost(app, args);
        if (args.Contains("--mock")) host.StartLive(); // 和 --smoke 一樣，沒指定就不連線
        var front = args.Contains("--front");
        host.Reveal(activate: front);
        while (await Heading(host) == "") await Task.Delay(50);
        var core = host.Window!.Web!.View.CoreWebView2;
        host.Window.Web.View.IsEnabled = front; // 視窗就在使用者面前，滑鼠經過或點到都會改變畫面

        async Task<JsonElement> AskAsync(string script)
        {
            var reply = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression = script, awaitPromise = true, returnByValue = true, userGesture = true }));
            return JsonDocument.Parse(reply).RootElement.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
        }
        async Task ShootAsync(string name)
        {
            await Task.Delay(500);
            while (!(await AskAsync("[...document.images].every(i => i.complete || i.getBoundingClientRect().top > innerHeight) && !document.getAnimations().some(a => a.playState === 'running')")).GetBoolean()) await Task.Delay(100);
            await using (var file = File.Create(Path.Combine(folder, name + ".png"))) await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
            File.WriteAllText(Path.Combine(folder, name + ".txt"), (await AskAsync("document.querySelector('#outlet').innerText")).GetString());
            Console.WriteLine($"已存 {name}（{host.Window.Web.Hash}）");
        }

        async Task ClickAsync(string selector)
        {
            var at = await AskAsync($"(() => {{ const r = document.querySelector({JsonSerializer.Serialize(selector)}).getBoundingClientRect(); return [r.x + r.width / 2, r.y + r.height / 2] }})()");
            foreach (var kind in (string[])["mouseMoved", "mousePressed", "mouseReleased"])
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = kind, x = at[0].GetDouble(), y = at[1].GetDouble(), button = kind == "mouseMoved" ? "none" : "left", clickCount = 1 }));
        }

        foreach (var hash in args.Skip(2))
        {
            if (hash.StartsWith("click:")) { await ClickAsync(hash[6..]); continue; }
            if (hash.StartsWith("js:")) { Console.WriteLine(await AskAsync(hash[3..])); continue; }
            if (hash.StartsWith("shot:")) { await ShootAsync(hash[5..]); continue; }
            if (!hash.StartsWith("#/")) continue;
            // 換頁要等資料，等內容真的換掉才算到了
            await AskAsync($$"""(async () => { const old = document.querySelector('#outlet').firstChild; if (location.hash === '{{hash}}') return; location.hash = '{{hash}}'; while (document.querySelector('#outlet').firstChild === old) await new Promise(r => setTimeout(r, 50)) })()""");
            if (hash != "#/live" || !args.Contains("--mock")) { await ShootAsync(hash == "#/" ? "home" : hash[2..].Replace('/', '-')); continue; }
            for (var (last, since) = ("", Stopwatch.StartNew()); last != "ended"; await Task.Delay(200))
            {
                var live = await AskAsync("fetch('/api/live').then(r => r.json())");
                var phase = live.GetProperty("phase").GetString()!;
                if (phase == last) { since.Restart(); continue; }
                // 名單和分數是一點一點來的，等全部有結果再拍；等不到也要拍，才看得出卡在哪
                var waiting = phase is "select" or "loading" or "game" && live.GetProperty("teams").GetArrayLength() == 0 || live.GetRawText().Contains("\"ratingState\":\"loading\"");
                if (waiting && since.Elapsed.TotalSeconds < 9) continue;
                File.WriteAllText(Path.Combine(folder, $"live-{phase}.json"), live.GetRawText());
                await ShootAsync($"live-{phase}");
                last = phase;
            }
        }
        await host.QuitAsync();
        return 0;
    }

    // ── --serve ──

    /// <summary>和正式版同一份網頁、同一套 /api，只是用瀏覽器看。只聽這台電腦自己，不開視窗也不放系統匣圖示。</summary>
    static async Task ServeAsync(int port, string[] args)
    {
        var settings = new SettingsStore(Paths.SettingsFile);
        using var stats = new StatsSource(settings);
        await using var client = new GameClient(settings, ClientOptions.FromArguments(args));
        using var ratings = new RatingService(Paths.RatingsFile, stats);
        await using var games = new MyGames(Path.Combine(Paths.Data, "my-games.json"), () => stats.GetStyleOfAsync());
        await using var catchUp = new CatchUp(client.Own, games);
        await using var live = new LiveCoordinator(settings, stats, client, client.History, ratings, new AugmentReader());
        client.Changed += games.Follow;
        client.Changed += catchUp.Follow;
        live.Changed += games.Follow;
        if (args.Contains("--mock")) live.Start(); // 和 --smoke 一樣，沒指定就不連線
        var web = args.SkipWhile(a => a != "--web").ElementAtOrDefault(1) ?? Path.Combine(AppContext.BaseDirectory, "web");
        using var broadcast = new Broadcast(settings);
        using var clips = new Clipping(settings);
        var bridge = new ApiBridge(web, settings, stats, ratings, new(() => live.Current, () => live.Fill, () => client.Current.MyPuuid, () => Environment.WorkingSet, broadcast, Games: games, Clips: clips, Norms: new(Path.Combine(Paths.Cache, "norms.json"), path => stats.GetJsonAsync(path), () => stats.Suspended)));
        using var listener = new HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        listener.Start();
        Console.WriteLine($"http://127.0.0.1:{port}/　網頁：{web}");
        while (true) _ = AnswerAsync(await listener.GetContextAsync());

        async Task AnswerAsync(HttpListenerContext context)
        {
            try
            {
                using var body = new MemoryStream();
                await context.Request.InputStream.CopyToAsync(body);
                var reply = await bridge.HandleAsync(context.Request.HttpMethod, context.Request.Url!, body.ToArray(), context.Request.Headers["Range"]);
                context.Response.StatusCode = reply.Status;
                foreach (var line in reply.Headers.Split("\r\n")) context.Response.Headers.Add(line);
                await context.Response.OutputStream.WriteAsync(reply.Body);
                context.Response.Close();
            }
            catch (HttpListenerException) { } // 瀏覽器自己先關了
        }
    }

    // ── --render-overlay ──

    /// <summary>把浮窗畫在假的遊戲或客戶端畫面上。</summary>
    static void RenderOverlay(string json, string png, string kind, int gameHeight, string? backdrop)
    {
        var state = JsonSerializer.Deserialize<LiveState>(File.ReadAllBytes(json), Json.Options)!;
        var game = new PixelRect(0, 0, gameHeight * 16 / 9, gameHeight);
        var unit = gameHeight / 1080.0;
        using var stats = new StatsSource(new SettingsStore(Paths.SettingsFile));

        OverlayView view;
        PixelRect place;
        IReadOnlyList<LiveOffer> offers = [];
        if (kind.StartsWith("select"))
        {
            var (select, faces) = (new SelectView(), new Portraits(stats));
            Wait(faces.LoadAsync(state.Teams.SelectMany(t => t.Players).Select(p => p.Swap?.Id ?? 0)));
            select.Update(SelectView.Read(state, faces.Get, kind.Length > 6 ? int.Parse(kind[7..]) : -1));
            select.Fit(game);
            (view, place) = (select, select.Bounds);
        }
        else if (kind is "build" or "foes")
        {
            var (build, foes) = (state.Build!, kind == "foes" ? state.Foes : null);
            var icons = new Portraits(stats).IconsAsync(foes?.Icons ?? build.Icons);
            Wait(icons);
            var hint = new BuildHintView();
            hint.Update(icons.Result, [.. (foes?.Guards ?? build.Core).Select(build.Bought.Contains)], foes is null ? OverlayController.Way(state) : (OverlayController.Foe(foes), null));
            (view, place) = (hint, hint.Place(game));
        }
        else if (kind is "augments" or "tiers" or "letters")
        {
            var given = state.Augments?.Offers ?? [];
            // 範例資料沒有卡片位置，照遊戲的版面補上：卡片寬 0.296、間隔 0.34、上緣 0.18，單位都是畫面高度
            offers = [.. given.Select((o, i) => o.Width > 0 ? o : o with
            {
                Left = (int)(game.Width / 2 + ((i - (given.Count - 1) / 2.0) * .34 - .148) * game.Height),
                Top = (int)(.18 * game.Height), Width = (int)(.296 * game.Height), Height = (int)(.482 * game.Height),
            })];
            var augments = new AugmentsView();
            augments.Update(offers, kind != "tiers", kind != "letters", nowStyle: state.Build?.Key, kindsInAll: OverlayController.Kinds(state));
            (view, place, unit) = (augments, augments.Bounds, augments.Unit);
        }
        else
        {
            var portraits = new Portraits(stats);
            Wait(portraits.LoadAsync(state.Teams.SelectMany(t => t.Players).Select(p => p.ChampionId)));
            var ratings = new RatingsView(portraits);
            ratings.Update(state, animate: false);
            (view, place) = (ratings, OverlayController.RatingsPlace(game, ratings.DesignSize, null));
        }
        view.Scale = unit;
        view.Measure(new Size(place.Width, place.Height));
        view.Arrange(new Rect(0, 0, place.Width, place.Height));

        const int margin = 48;
        // 選角的畫整張客戶端畫面，其他的只留浮窗那一塊
        var frame = kind.StartsWith("select") ? game : new PixelRect(place.Left - margin, place.Top - margin, place.Width + 2 * margin, place.Height + 2 * margin);
        var picture = new DrawingVisual();
        using (var dc = picture.RenderOpen())
        {
            // 半透明的底要墊在有明暗的背景上，才看得出字夠不夠清楚
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x6E, 0x86, 0x7A), Color.FromRgb(0x22, 0x33, 0x3A), 35), null, new Rect(0, 0, frame.Width, frame.Height));
            // 給了真的遊戲畫面就墊在下面，圖的高度要和 gameHeight 一樣
            if (backdrop is not null) dc.DrawImage(new BitmapImage(new Uri(Path.GetFullPath(backdrop))), new Rect(-frame.Left, -frame.Top, game.Width, game.Height));
            else foreach (var o in offers) dc.DrawRectangle(Brushes.Black, new Pen(Brushes.Goldenrod, 6), new Rect(o.Left - frame.Left, o.Top - frame.Top, o.Width, o.Height));
        }
        var bitmap = new RenderTargetBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(picture);
        var layer = new RenderTargetBitmap(place.Width, place.Height, 96, 96, PixelFormats.Pbgra32);
        layer.Render(view);
        var top = new DrawingVisual();
        using (var dc = top.RenderOpen()) dc.DrawImage(layer, new Rect(place.Left - frame.Left, place.Top - frame.Top, place.Width, place.Height));
        bitmap.Render(top);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png))!);
        File.WriteAllBytes(png, AppIcon.Png(bitmap));
        Console.WriteLine($"已輸出 {png}（{bitmap.PixelWidth}×{bitmap.PixelHeight}）");
    }

    /// <summary>這裡沒有跑 Application，但頭像要在畫面執行緒上等，所以自己轉訊息迴圈。</summary>
    static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }
}
