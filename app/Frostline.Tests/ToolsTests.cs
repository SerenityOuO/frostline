using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Frostline.App;
using Frostline.App.Stream;
using Frostline.Client;
using Frostline.Configuration;

namespace Frostline.Tests;

/// <summary>從「LOL ID 轉換」搬進來的功能：轉換 ID、剪貼簿、右鍵選單、直播帶哪些聲音。</summary>
public static class ToolsTests
{
    static SettingsStore NewSettings() => new(Path.Combine(Paths.Data, "tools-" + Guid.NewGuid().ToString("N")[..8], "settings.json"));
    static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    // ───────────── 轉換 ID ─────────────

    // 客戶端複製出來的樣子：名稱和標籤前後夾著看不見的方向字元
    const string Copied = "\u2066測試 玩家\u2069\u2066#TW2\u2069";

    [Test("轉換 ID：去掉看不見的字元，一行和兩行都對，換行只用 LF")]
    public static void ConvertsCopied()
    {
        Check.Equal("測試 玩家\n#TW2", RiotId.Convert(Copied, true));
        Check.Equal("測試 玩家#TW2", RiotId.Convert(Copied, false));
        Check.Equal("測試 玩家\n#TW2", RiotId.Convert("測試 玩家\u200E #TW2", true), "名稱前面沒有隱形字元");
        Check.Equal("Hide on bush\n#KR1", RiotId.Convert("Hide on bush#KR1", true), "沒有隱形字元");
        Check.Equal("甲甲\n#TW2\n乙乙\n#0001", RiotId.Convert("甲甲#TW2\r\n乙乙#0001\r\n", true), "好幾行");
        Check.Equal("甲甲#TW2\n乙乙#0001", RiotId.Convert(Copied.Replace("測試 玩家", "甲甲") + "\r\n" + Copied.Replace("測試 玩家", "乙乙").Replace("TW2", "0001"), false), "好幾行，夾著隱形字元");
    }

    [Test("轉換 ID：網址、句子、主題標籤、程式碼和太長的都不動，已經轉好的不重複改")]
    public static void LeavesOthers()
    {
        foreach (var text in new[]
        {
            "", "https://example.com/page#top", "example.com/a#section", "今天打得不錯，#TW2 那位很強", "#海克斯大亂鬥", "#aram #lol", "名稱 #TW2", "一二三四五六七八九十一二三四五六七#TW2",
            "color: #fff;", "List<int>#Count", "甲甲#TW2\n這行不是", "甲甲#TOOLONG", "甲甲#T", "一般文字", "測試 玩家\n#TW2", "甲甲\n#TW2\n乙乙\n#0001",
        }) Check.True(RiotId.Convert(text, true) is null && RiotId.Convert(text, false) is null, $"不應該改「{text}」");
        Check.True(RiotId.Convert("測試 玩家#TW2", false) is null, "已經是一行");

        var many = string.Concat(Enumerable.Repeat("甲甲#TW2\n", 285)); // 1995 個字
        Check.True(RiotId.Convert(many, true) is not null);
        Check.True(RiotId.Convert(many + "甲甲#TW2", true) is null, "超過 2000 字");
    }

    // ───────────── 剪貼簿 ─────────────

    const string Child = "FROSTLINE_CLIPBOARD_CHILD";

    /// <summary>剪貼簿每個「視窗站」各有一份。在子行程裡換到自己的視窗站再測，碰不到使用者的剪貼簿。</summary>
    [Test("剪貼簿：在隔離的視窗站實際複製，會轉、會等別人放開、不該動的不動")]
    public static async Task RealClipboard()
    {
        if (Environment.GetEnvironmentVariable(Child) is not null) { InOwnStation(ClipboardRounds); return; }
        var start = new ProcessStartInfo(Environment.ProcessPath!, "在隔離的視窗站實際複製") { RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true };
        start.Environment[Child] = "1";
        using var child = Process.Start(start)!;
        var said = await child.StandardOutput.ReadToEndAsync();
        await child.WaitForExitAsync();
        Check.True(child.ExitCode == 0, said);
    }

    static void InOwnStation(Action work)
    {
        var station = CreateWindowStationW(null, 0, 0x37F /* WINSTA_ALL_ACCESS */, 0);
        Check.True(station != 0 && SetProcessWindowStation(station), "開不了自己的視窗站");
        var name = new StringBuilder(256);
        Check.True(GetUserObjectInformationW(GetProcessWindowStation(), 2 /* UOI_NAME */, name, 512, out _) && !name.ToString().Equals("WinSta0", StringComparison.OrdinalIgnoreCase), "還在使用者的視窗站，不能測");
        // 新的執行緒會自己接到叫 Default 的桌面；STA 執行緒一開始就有 COM 的視窗，來不及再換
        Check.True(CreateDesktopW("Default", null, 0, 0, 0x1FF, 0) != 0, "開不了自己的桌面");
        Exception? broken = null;
        var thread = new Thread(() => { try { work(); } catch (Exception e) { broken = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (broken is not null) throw new CheckFailed(broken.ToString());
    }

    static void ClipboardRounds()
    {
        const uint Text = 13;
        var html = RegisterClipboardFormatW("HTML Format");
        var settings = NewSettings();
        using var ids = new ClipboardIds(settings);

        string? Copy(string text, bool withHtml = false)
        {
            Put(text, withHtml ? html : 0);
            Pump(200);
            return Get();
        }
        Check.Equal("測試 玩家\n#TW2", Copy(Copied, withHtml: true));
        Check.True(!IsClipboardFormatAvailable(html), "只留純文字");
        var count = GetClipboardSequenceNumber();
        Pump(200);
        Check.Equal(count, GetClipboardSequenceNumber(), "轉好之後不應該再寫");

        Check.Equal("一般文字", Copy("一般文字", withHtml: true));
        Check.True(IsClipboardFormatAvailable(html), "不是 ID 的，其他格式也要留著");
        var long_ = Copied + new string(' ', 100_000);
        Check.Equal(long_, Copy(long_), "很長的文字");

        settings.Patch(Parse("""{"idTwoLines":false}"""));
        Check.Equal("測試 玩家#TW2", Copy(Copied));
        settings.Patch(Parse("""{"convertId":false}"""));
        Check.Equal(Copied, Copy(Copied), "關掉就不動");
        settings.Patch(Parse("""{"convertId":true}"""));

        // 別的程式占著：放開之前不動，放開之後補上
        Put(Copied, 0);
        using (var held = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var other = new Thread(() => { while (!OpenClipboard(0)) Thread.Sleep(1); held.Set(); release.Wait(); CloseClipboard(); });
            other.Start();
            held.Wait();
            Pump(120);
            release.Set();
            other.Join();
        }
        Pump(200);
        Check.Equal("測試 玩家#TW2", Get(), "占用的程式放開之後");

        // 來源程式只先登記、還沒給內容就當掉（有視窗卻不處理訊息）：不可以陪它卡住，下一次複製照樣會轉
        using (var copied = new ManualResetEventSlim())
        using (var wake = new ManualResetEventSlim())
        {
            var source = new Thread(() =>
            {
                var owner = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, -3, 0, 0, 0);
                while (!OpenClipboard(owner)) Thread.Sleep(1);
                EmptyClipboard();
                SetClipboardData(Text, 0);
                CloseClipboard();
                copied.Set();
                wake.Wait();
            });
            source.Start();
            copied.Wait();
            var clock = Stopwatch.StartNew();
            Pump(300);
            Check.True(clock.ElapsedMilliseconds < 3000, $"卡了 {clock.ElapsedMilliseconds} 毫秒");
            wake.Set();
            source.Join();
        }
        Check.Equal("測試 玩家#TW2", Copy(Copied), "當掉的程式結束之後");

        static void Pump(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(milliseconds), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
        static void Put(string text, uint extra)
        {
            // 用自己的視窗當主人；沒有主人的話，清空之後會放不進去
            var owner = CreateWindowExW(0, "STATIC", "", 0, 0, 0, 0, 0, -3, 0, 0, 0);
            Check.True(OpenClipboard(owner) && EmptyClipboard(), "開不了剪貼簿");
            SetClipboardData(Text, Marshal.StringToHGlobalUni(text));
            if (extra != 0) SetClipboardData(extra, Marshal.StringToHGlobalAnsi("<b>x</b>"));
            CloseClipboard();
        }
        static string? Get()
        {
            Check.True(OpenClipboard(0), "開不了剪貼簿");
            try { return Marshal.PtrToStringUni(GlobalLock(GetClipboardData(Text))); }
            finally { CloseClipboard(); }
        }
    }

    // ───────────── 設定 ─────────────

    [Test("直播帶哪些聲音：檢查型別和長度、去掉重複；內容一樣不算有變，重開後還在")]
    public static void SoundSetting()
    {
        var file = Path.Combine(Paths.Data, "tools-" + Guid.NewGuid().ToString("N")[..8], "settings.json");
        var store = new SettingsStore(file);
        Check.True(store.Current is { ConvertId: true, IdTwoLines: true, LiveSounds: ["chrome", "League of Legends"] });
        var changed = 0;
        store.Changed += (_, _) => changed++;
        foreach (var bad in new[] { "null", "\"chrome\"", "[1]", "[\"chrome\",null]", "[\" \"]", $"[\"{new string('a', 261)}\"]", $"[{string.Join(',', Enumerable.Range(0, 101).Select(n => $"\"p{n}\""))}]", """["chrome","League of Legends"]""", """["chrome","League of Legends","CHROME"]""" })
            store.Patch(Parse($$"""{"liveSounds":{{bad}}}"""));
        Check.Equal(0, changed, "不對的內容和一樣的內容都不應該通知");
        store.Patch(Parse("""{"liveSounds":["Spotify"," spotify ","chrome"]}"""));
        Check.True(store.Current.LiveSounds is ["Spotify", "chrome"]);
        store.Patch(Parse("""{"liveSounds":["Spotify","chrome"]}"""));
        Check.Equal(1, changed);
        Check.True(new SettingsStore(file).Current.LiveSounds is ["Spotify", "chrome"]);
        store.Patch(Parse("""{"liveSounds":[]}"""));
        Check.True(new SettingsStore(file).Current.LiveSounds is [], "全部不勾要記得住");
    }

    // ───────────── 聲音清單 ─────────────

    static string Show(IEnumerable<SoundRow> rows) => string.Join("、", rows.Select(r => $"{(r.On ? "✓" : "")}{r.Label}{(r.Only ? $"@{r.Process}" : "")}{(r.Open ? "" : "↓")}"));
    static string Show(OpenWindow[] windows, LiveSound[] active, string[]? running = null, int[]? dead = null) =>
        Show(Broadcast.List(windows, active, n => running?.Contains(n) == true, id => id != 0 && dead?.Contains(id) != true));

    [Test("聲音清單：開著的程式在上面，勾了但沒開的在下面，英雄聯盟一定列出來")]
    public static void SoundRows()
    {
        LiveSound chrome = new("chrome"), game = new("League of Legends");
        OpenWindow page = new(10, "chrome", "影片 - Google Chrome"), notes = new(20, "notepad", "筆記");
        Check.Equal("✓影片 - Google Chrome、筆記 (notepad)、✓LOL 遊戲（未開啟）↓", Show([page, notes], [chrome, game]));
        Check.Equal("筆記 (notepad)、✓Chrome 瀏覽器（背景執行中）↓、LOL 遊戲（未開啟）↓", Show([notes], [chrome], running: ["chrome"]));
        Check.Equal("LOL 遊戲（背景執行中）↓", Show([], [], running: ["League of Legends"]));
        Check.Equal("League of Legends (TM) Client", Show([new(30, "League of Legends", "League of Legends (TM) Client")], []));
        Check.Equal($"{new string('字', 37)}… (app)、LOL 遊戲（未開啟）↓", Show([new(40, "app", new string('字', 39))], []));
        Check.Equal($"{new string('字', 38)} (app)、LOL 遊戲（未開啟）↓", Show([new(40, "app", new string('字', 38))], []));
        Check.Equal($"{new string('字', 36)}… (app)、LOL 遊戲（未開啟）↓", Show([new(40, "app", new string('字', 36) + "😀字字")], []), "表情符號不切半");
    }

    [Test("聲音清單：同名的程式開著好幾個時各自勾，關掉一個不影響另一個")]
    public static void SameName()
    {
        OpenWindow a = new(1, "app", "app 甲"), b = new(2, "app", "app 乙");
        const string Game = "、LOL 遊戲（未開啟）↓";
        Check.Equal("app 甲@1、app 乙@2" + Game, Show([a, b], []));
        Check.Equal("✓app 甲、app 乙@2" + Game, Show([a, b], [new("app")]), "還沒認定是哪一個就給最上面的");
        Check.Equal("app 甲@1、✓app 乙" + Game, Show([a, b], [new("app", 2)]));
        Check.Equal("✓app 甲、app 乙@2" + Game, Show([a, b], [new("app", 9)], dead: [9]), "認定的那個關掉了");
        Check.Equal("✓app 甲、✓app 乙@2" + Game, Show([a, b], [new("app", 1), new("app", 2, true)]));
        Check.Equal("✓app 乙@2" + Game, Show([b], [new("app", 2, true)]), "只剩單獨勾的那個，仍然是勾著的");
    }

    [Test("勾聲音：一般的記進設定，同名單獨勾的不記；已經勾的再勾一次不算有變")]
    public static void ChooseSounds()
    {
        var store = NewSettings();
        using var broadcast = new Broadcast(store);
        var changed = 0;
        broadcast.Changed += () => changed++;
        broadcast.SetSound("Spotify", 5, false, true);
        broadcast.SetSound("spotify", 5, false, true);
        broadcast.SetSound("Chrome", 0, false, false);
        Check.True(store.Current.LiveSounds is ["League of Legends", "Spotify"], string.Join("、", store.Current.LiveSounds));
        Check.Equal(2, changed);
        broadcast.SetSound("frostline-test", Environment.ProcessId, true, true);
        Check.Equal(2, store.Current.LiveSounds.Count, "單獨勾的不記");
        Check.True(broadcast.Sounds().Any(r => r is { Name: "frostline-test", Only: true, On: true }));
        broadcast.SetSound("frostline-test", Environment.ProcessId, true, false);
        Check.True(broadcast.Sounds().All(r => r.Name != "frostline-test"));
        store.Patch(Parse("""{"theme":"dark"}"""));
        Check.Equal(4, changed, "改別的設定不用重畫清單");
    }

    // ───────────── 給網頁的介面 ─────────────

    [Test("直播介面：回開關和清單、勾選會存、內容不對就拒絕")]
    public static void BroadcastRoute()
    {
        var store = NewSettings();
        using var broadcast = new Broadcast(store);
        var bridge = new ApiBridge(Fixtures.Root, store, null!, null!, new(null!, null!, null!, null!, broadcast));
        (int Status, string Text) Ask(string path, string method, string body = "")
        {
            var reply = bridge.HandleAsync(method, new Uri("https://frostline.local/api/" + path), Encoding.UTF8.GetBytes(body)).GetAwaiter().GetResult();
            return (reply.Status, Encoding.UTF8.GetString(reply.Body));
        }
        var now = Parse(Ask("broadcast", "GET").Text);
        Check.True(!now.GetProperty("running").GetBoolean(), "每次打開都是關的");
        Check.Equal(Broadcast.CanCarrySound ? JsonValueKind.Array : JsonValueKind.Null, now.GetProperty("sounds").ValueKind);
        Check.Equal(200, Ask("broadcast/sound", "POST", """{"name":"Spotify","process":7,"only":false,"label":"x","open":true,"on":true}""").Status);
        Check.True(store.Current.LiveSounds.Contains("Spotify"));
        Check.Equal(200, Ask("broadcast/live", "POST", """{"on":false}""").Status);
        Check.Equal(405, Ask("broadcast/live", "GET").Status);
        foreach (var bad in new[] { "", "null", "[]", """{"on":"是"}""", """{"on":true}""", """{"on":true,"name":""}""" }) Check.Equal(400, Ask("broadcast/sound", "POST", bad).Status, bad);
    }

    // ───────────── 右鍵選單 ─────────────

    /// <summary>✓＝打勾、×＝不能按、—＝分隔線、▸＝子選單。</summary>
    static string Read(nint menu)
    {
        var lines = new List<string>();
        for (var i = 0; i < GetMenuItemCount(menu); i++)
        {
            var (state, child, text) = (GetMenuState(menu, i, 0x400), GetSubMenu(menu, i), new StringBuilder(200));
            GetMenuStringW(menu, i, text, 200, 0x400);
            lines.Add(child != 0 ? $"{text}▸[{Read(child)}]" : (state & 0x800) != 0 ? "—" : $"{((state & 8) != 0 ? "✓" : "")}{((state & 1) != 0 ? "×" : "")}{text}");
        }
        return string.Join("|", lines);
    }
    static string Menu(Settings now, bool live, IReadOnlyList<SoundRow>? sounds, string? fresh = null)
    {
        var menu = Tray.BuildMenu(now, live, sounds, fresh);
        try { return Read(menu); }
        finally { DestroyMenu(menu); }
    }

    [Test("右鍵選單：項目、順序、分隔線、打勾都對；沒有虛擬音效裝置時那一項不能按")]
    public static void TrayMenu()
    {
        Check.Equal("打開霜線|—|自動接受對戰|—|✓自動轉換 ID|✓名稱和 # 分成兩行|—|直播模式（DC 選 720P 也清楚）|直播帶哪些聲音▸[✓甲 && 乙|丙|—|✓LOL 遊戲（未開啟）]|—|開機自動啟動|—|結束",
            Menu(new(), false, [new("a", 1, false, "甲 & 乙", true, true), new("b", 2, false, "丙", false, true), new("League of Legends", 0, false, "LOL 遊戲（未開啟）", true, false)]));
        Check.Equal("打開霜線|—|✓自動接受對戰|—|自動轉換 ID|名稱和 # 分成兩行|—|✓直播模式（DC 選 720P 也清楚）|×直播帶聲音：缺少虛擬音效裝置|—|✓開機自動啟動|—|結束",
            Menu(new() { AutoAccept = true, ConvertId = false, IdTwoLines = false, StartWithWindows = true }, true, null));
        Check.True(Menu(new(), false, null, "0.2.0").StartsWith("打開霜線|更新到 0.2.0 並重開|—|"));
        Check.True(Menu(new(), false, [new("League of Legends", 0, false, "LOL 遊戲（未開啟）", false, false)]).Contains("▸[×（目前沒有開啟的視窗）|—|LOL 遊戲（未開啟）]"));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint CreateWindowStationW(string? name, uint flags, uint access, nint security);
    [DllImport("user32.dll")] static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32.dll")] static extern nint GetProcessWindowStation();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformationW(nint handle, int index, StringBuilder text, uint bytes, out uint needed);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint CreateDesktopW(string name, string? device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(uint extra, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint memory);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] static extern uint GetMenuState(nint menu, int item, uint flags);
    [DllImport("user32.dll")] static extern nint GetSubMenu(nint menu, int item);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMenuStringW(nint menu, int item, StringBuilder text, int max, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint menu);
}
