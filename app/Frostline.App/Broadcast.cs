using Frostline.App.Stream;

namespace Frostline.App;

/// <summary>「直播帶哪些聲音」的一列。</summary>
/// <param name="Only">同名的程式開著好幾個時各自勾；這種只認這個行程，不記進設定</param>
/// <param name="Open">有開著的視窗。沒有的排在最後面</param>
public sealed record SoundRow(string Name, int Process, bool Only, string Label, bool On, bool Open);

/// <summary>直播的開關和要帶的聲音。右鍵選單、設定頁和 --serve 都用這一份，規則來自使用者的「LOL ID 轉換」。</summary>
public sealed class Broadcast : IDisposable
{
    const string Game = "League of Legends";

    readonly ISettingsStore settings;
    readonly LiveStream stream = new();
    readonly Lock gate = new(), switching = new();
    readonly Dictionary<string, int> chosen = new(StringComparer.OrdinalIgnoreCase); // 勾選的程式這次認定是哪一個行程
    readonly List<LiveSound> only = [];

    /// <summary>開關或聲音變了。可能從任何執行緒來。</summary>
    public event Action? Changed;
    /// <summary>出錯停下來了，參數是原因。從背景執行緒來。</summary>
    public event Action<string>? Failed;

    public bool Running => stream.Running;
    public static bool CanCarrySound => LiveStream.CanCarrySound;

    public Broadcast(ISettingsStore settings)
    {
        this.settings = settings;
        settings.Changed += OnSettings;
        stream.Closed += why => { Changed?.Invoke(); if (why is not null) Failed?.Invoke(why); };
        Apply();
    }

    /// <summary>關的時候會等畫面收好，不要在畫面執行緒上呼叫。</summary>
    public void Switch(bool on)
    {
        lock (switching)
        {
            if (on == stream.Running) return;
            if (on) { Choose(); stream.Start(); } else stream.Stop();
        }
        Changed?.Invoke();
    }

    /// <summary>勾選的排在前面。</summary>
    public IReadOnlyList<SoundRow> Sounds()
    {
        IReadOnlyList<LiveSound> active;
        lock (gate)
        {
            if (only.RemoveAll(s => !LiveStream.IsAlive(s.Process)) > 0) Apply();
            active = Active();
        }
        return [.. List(LiveStream.OpenWindows(), active, LiveStream.IsRunning, LiveStream.IsAlive).OrderByDescending(r => r.On)];
    }

    public void SetSound(string name, int process, bool onlyThis, bool on)
    {
        lock (gate)
        {
            if (onlyThis)
            {
                only.RemoveAll(s => s.Process == process);
                if (on) only.Add(new(name, process, true));
                Apply();
            }
            else if (on) chosen[name] = process;
            else chosen.Remove(name);
        }
        if (onlyThis) Changed?.Invoke();
        else settings.Update(s => s.LiveSounds.Contains(name, StringComparer.OrdinalIgnoreCase) == on ? s
            : s with { LiveSounds = on ? [.. s.LiveSounds, name] : [.. s.LiveSounds.Where(n => !Same(n, name))] });
    }

    void OnSettings(Settings old, Settings now)
    {
        if (ReferenceEquals(old.LiveSounds, now.LiveSounds)) return;
        lock (gate) Apply();
        Changed?.Invoke();
    }

    IReadOnlyList<LiveSound> Active() => [.. settings.Current.LiveSounds.Select(n => new LiveSound(n, chosen.GetValueOrDefault(n))), .. only];
    void Apply() => stream.Sounds = Active();

    /// <summary>開始直播時，同名的程式開著好幾個就認定最上面那個，這樣打勾的和真的帶進去的才會是同一個。</summary>
    void Choose()
    {
        var windows = LiveStream.OpenWindows();
        lock (gate)
        {
            foreach (var name in settings.Current.LiveSounds)
                if (!LiveStream.IsAlive(chosen.GetValueOrDefault(name)) && windows.FirstOrDefault(w => Same(w.Name, name)) is { } window) chosen[name] = window.Process;
            Apply();
        }
    }

    internal static List<SoundRow> List(IReadOnlyList<OpenWindow> windows, IReadOnlyList<LiveSound> active, Func<string, bool> running, Func<int, bool> alive)
    {
        var rows = new List<SoundRow>();
        var left = active.ToList(); // 還沒對到視窗的
        foreach (var w in windows)
        {
            var named = left.Find(s => !s.Only && Same(s.Name, w.Name));
            var mine = left.Find(s => s.Only && s.Process == w.Process);
            // 只開一個就用程式名稱記住；開好幾個時，名稱那一份只給它認定的那個，其他的各自勾
            var byName = mine is null && (windows.Count(x => Same(x.Name, w.Name)) == 1 || named is not null && (named.Process == w.Process || !alive(named.Process)));
            if (byName) mine = named;
            rows.Add(new(w.Name, w.Process, !byName, Label(w), mine is not null, true));
            if (mine is not null) left.Remove(mine);
        }
        rows.AddRange(left.Select(s => Closed(s, true)));
        // 英雄聯盟進遊戲前沒有視窗，沒勾也要列出來，才能先勾好
        if (!rows.Exists(r => Same(r.Name, Game))) rows.Add(Closed(new(Game), false));
        return rows;

        SoundRow Closed(LiveSound s, bool on) => new(s.Name, s.Process, s.Only, Friendly(s.Name) + ((s.Only ? alive(s.Process) : running(s.Name)) ? "（背景執行中）" : "（未開啟）"), on, false);
    }

    internal static string Label(OpenWindow w)
    {
        const int Max = 38;
        var title = w.Title;
        if (title.Length > Max) title = title[..(char.IsHighSurrogate(title[Max - 2]) ? Max - 2 : Max - 1)] + "…"; // 不要把表情符號切成一半
        return title.Contains(w.Name, StringComparison.OrdinalIgnoreCase) ? title : $"{title} ({w.Name})";
    }

    internal static string Friendly(string name) => Same(name, "chrome") ? "Chrome 瀏覽器" : Same(name, Game) ? "LOL 遊戲" : name;
    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        settings.Changed -= OnSettings;
        stream.Dispose();
    }
}
