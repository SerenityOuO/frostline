using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Frostline.App;

/// <summary>系統匣圖示與選單。自己有一個看不見的視窗收訊息，也順便收快速鍵。</summary>
sealed class Tray : IDisposable
{
    const int Callback = Native.WM_APP + 1;
    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    const int NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401, NIN_BALLOONUSERCLICK = 0x405;

    // 要用一般的隱藏視窗，不能用「只收訊息」的視窗：檔案總管重開的廣播只會送給前者
    readonly HwndSource window = new(new HwndSourceParameters("霜線系統匣") { WindowStyle = unchecked((int)0x80000000), Width = 0, Height = 0 });
    readonly int taskbarCreated = Native.RegisterWindowMessageW("TaskbarCreated");
    readonly nint icon = AppIcon.CreateHandle(Native.GetSystemMetricsForDpi(Native.SM_CXSMICON, Native.GetDpiForSystem()));
    readonly ISettingsStore settings;
    readonly Broadcast broadcast;

    public event Action? Open;
    /// <summary>真代表使用者自己選了「結束」，假是系統或別的程式請我們走。</summary>
    public event Action<bool>? Quit;
    public event Action? HintClicked;
    /// <summary>選了「更新到…並重開」。</summary>
    public event Action? Renew;
    /// <summary>下載好、等使用者按的新版。</summary>
    public string? Fresh { get; set; }
    public nint Handle => window.Handle;
    public event Action<int>? HotKey;

    public Tray(ISettingsStore settings, Broadcast broadcast)
    {
        (this.settings, this.broadcast) = (settings, broadcast);
        window.AddHook(OnMessage);
        Add();
    }

    void Add()
    {
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        Native.Shell_NotifyIconW(NIM_ADD, ref data);
        data.Version = 4;
        Native.Shell_NotifyIconW(NIM_SETVERSION, ref data);
    }

    unsafe Native.NotifyIconData Data(uint flags)
    {
        var data = new Native.NotifyIconData { Size = (uint)sizeof(Native.NotifyIconData), Window = window.Handle, Id = 1, Flags = flags, Callback = Callback, Icon = icon };
        var now = settings.Current;
        $"霜線\n自動接受對戰：{(now.AutoAccept ? "開" : "關")}\n自動轉換 ID：{(now.ConvertId ? "開" : "關")}".CopyTo(new Span<char>(data.Tip, 127));
        return data;
    }

    /// <summary>設定變了，滑鼠移到圖示上看到的字要跟著變。</summary>
    public void ShowState()
    {
        var data = Data(NIF_TIP | NIF_SHOWTIP);
        Native.Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    public unsafe void Hint(string title, string text)
    {
        var data = Data(NIF_INFO);
        title.CopyTo(new Span<char>(data.InfoTitle, 63));
        text.CopyTo(new Span<char>(data.Info, 255));
        data.InfoFlags = 0x80; // 使用者開了勿擾就安靜
        Native.Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    nint OnMessage(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        if (message == taskbarCreated) Add();
        else if (message == Native.WM_CLOSE) { handled = true; Quit?.Invoke(false); } // 系統或更新程式請我們自己結束
        else if (message == Native.WM_HOTKEY) HotKey?.Invoke((int)w);
        else if (message == Callback)
            switch ((int)(l & 0xFFFF))
            {
                case NIN_SELECT or NIN_KEYSELECT: Open?.Invoke(); break;
                case NIN_BALLOONUSERCLICK: HintClicked?.Invoke(); break;
                case Native.WM_CONTEXTMENU: ShowMenu((short)(w & 0xFFFF), (short)(w >> 16 & 0xFFFF)); break;
            }
        return 0;
    }

    const int OpenId = 1, AcceptId = 2, ConvertId = 3, LinesId = 4, LiveId = 5, StartId = 6, QuitId = 7, RenewId = 8, SoundId = 100;

    void ShowMenu(int x, int y)
    {
        const uint ReturnCommand = 0x100, RightButton = 2;
        var sounds = Broadcast.CanCarrySound ? broadcast.Sounds() : null;
        FollowTheme(Palette.IsDark(settings.Current.Theme));
        var menu = BuildMenu(settings.Current, broadcast.Running, sounds, Fresh);
        Native.SetForegroundWindow(window.Handle); // 沒有這行，點選單外面不會關掉
        var picked = Native.TrackPopupMenuEx(menu, ReturnCommand | RightButton, x, y, window.Handle, 0);
        Native.DestroyMenu(menu); // 子選單會一起收掉
        switch (picked)
        {
            case OpenId: Open?.Invoke(); break;
            case AcceptId: settings.Update(s => s with { AutoAccept = !s.AutoAccept }); break;
            case ConvertId: settings.Update(s => s with { ConvertId = !s.ConvertId }); break;
            case LinesId: settings.Update(s => s with { IdTwoLines = !s.IdTwoLines }); break;
            case LiveId: var on = !broadcast.Running; Task.Run(() => broadcast.Switch(on)); break;
            case StartId: settings.Update(s => s with { StartWithWindows = !s.StartWithWindows }); break;
            case QuitId: Quit?.Invoke(true); break;
            case RenewId: Renew?.Invoke(); break;
            case >= SoundId: var row = sounds![picked - SoundId]; Task.Run(() => broadcast.SetSound(row.Name, row.Process, row.Only, !row.On)); break;
        }
    }

    /// <param name="sounds">null＝這台電腦沒有虛擬音效裝置，帶不了聲音</param>
    internal static nint BuildMenu(Settings now, bool live, IReadOnlyList<SoundRow>? sounds, string? fresh = null)
    {
        const uint Grayed = 1, Checked = 8, Popup = 0x10, Separator = 0x800;
        var menu = Native.CreatePopupMenu();
        Add(menu, OpenId, "打開霜線");
        if (fresh is not null) Add(menu, RenewId, $"更新到 {fresh} 並重開");
        Line(menu);
        Add(menu, AcceptId, "自動接受對戰", now.AutoAccept);
        Line(menu);
        Add(menu, ConvertId, "自動轉換 ID", now.ConvertId);
        Add(menu, LinesId, "名稱和 # 分成兩行", now.IdTwoLines);
        Line(menu);
        Add(menu, LiveId, "直播模式（DC 選 720P 也清楚）", live);
        if (sounds is null) Native.AppendMenuW(menu, Grayed, 0, "直播帶聲音：缺少虛擬音效裝置");
        else
        {
            var list = Native.CreatePopupMenu();
            if (!sounds.Any(s => s.Open)) Native.AppendMenuW(list, Grayed, 0, "（目前沒有開啟的視窗）");
            for (var i = 0; i < sounds.Count; i++)
            {
                if (!sounds[i].Open && (i == 0 || sounds[i - 1].Open)) Line(list);
                Add(list, SoundId + i, sounds[i].Label.Replace("&", "&&"), sounds[i].On);
            }
            Native.AppendMenuW(menu, Popup, list, "直播帶哪些聲音");
        }
        Line(menu);
        Add(menu, StartId, "開機自動啟動", now.StartWithWindows);
        Line(menu);
        Add(menu, QuitId, "結束");
        return menu;

        static void Add(nint menu, int id, string text, bool on = false) => Native.AppendMenuW(menu, on ? Checked : 0, id, text);
        static void Line(nint menu) => Native.AppendMenuW(menu, Separator, 0, null);
    }

    [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] static extern void FlushMenuThemes();

    /// <summary>系統選單跟著霜線的深色或淺色。這兩個函式微軟沒有公開，太舊的 Windows 沒有就維持原樣。</summary>
    internal static void FollowTheme(bool dark)
    {
        if (Environment.OSVersion.Version.Build < 18362) return; // 更早的版本，同一個編號是別的函式
        try { SetPreferredAppMode(dark ? 2 : 3); FlushMenuThemes(); }
        catch (EntryPointNotFoundException) { }
    }

    public void Dispose()
    {
        var data = Data(0);
        Native.Shell_NotifyIconW(NIM_DELETE, ref data);
        window.Dispose();
        Native.DestroyIcon(icon);
    }
}
