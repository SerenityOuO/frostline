using System.IO;
using System.Reflection;
using Frostline.Update;

namespace Frostline.App;

/// <summary>換檔畫面那條線在網頁裡的位置（CSS 像素）。</summary>
/// <param name="Asked">使用者自己按的，不是自動換的</param>
public sealed record UpdateLine(double X, double Y, double Width, bool Asked);

/// <summary>網頁拿到的更新狀況，比 UpdateView 多了只有主程式知道的。</summary>
/// <param name="Show">把「改了什麼」打開，只說一次</param>
/// <param name="Arriving">剛換完檔打開的：先畫和換檔程式一樣的畫面。true 是換好了，false 是換回舊版</param>
public sealed record UpdateReply(UpdateView Now, bool Show, UpdateArrival? Arriving);
public sealed record UpdateArrival(string From, string To, bool Ok);

/// <summary>霜線自己的更新，網頁和右鍵選單看到的那一面。查和下載在 Updater，什麼時候換、怎麼交出去在 AppHost.Updates.cs。</summary>
public sealed class Updating : IDisposable
{
    /// <summary>只有 tools/package.ps1 打包給別人下載的才會更新自己。從原始碼建的可能比網路上的還新，蓋掉就糟了。</summary>
    public static bool Released { get; } = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().Any(a => a is { Key: "Channel", Value: "release" });

    readonly Version current;
    int show;

    /// <summary>開發版沒有。</summary>
    public Updater? Updater { get; }
    /// <summary>現在不能換的原因：game 選角或對局中、live 直播中、clips 正在錄或剪、join 正在匯出影片。</summary>
    public string? Busy { get; set; }
    public UpdateArrival? Arriving { get; set; }
    /// <summary>把自己交給換檔程式，由 AppHost 給。</summary>
    public Func<UpdateLine, Task<bool>>? HandOver { get; set; }

    public Updating(Version current, Updater? updater)
    {
        (this.current, Updater) = (current, updater);
    }

    /// <summary>照這份程式的樣子決定要不要更新自己。</summary>
    /// <param name="args">--updates-from 是測試用的發行頁，只能在這台電腦上</param>
    public static Updating Create(ISettingsStore settings, string[] args)
    {
        var current = Version.Parse(ApiBridge.Version);
        if (!Released) return new(current, null);
        var from = args.SkipWhile(a => a != "--updates-from").ElementAtOrDefault(1) is { } url ? new Uri(url) : null;
        var updater = new Updater(current, Path.Combine(Paths.Data, "update"), from: from, unproven: args.Contains("--updated")) { Enabled = () => settings.Current.Updates != "off", Metered = Native.Metered, First = TimeSpan.FromSeconds(from is null ? 15 : 1) };
        return new(current, updater) { Arriving = updater.Arrived is { } a && args.Contains("--updated") ? new($"{a.From}", $"{a.To}", a.Ok) : null };
    }

    public UpdateReply Look() => new(Updater is null ? new("dev", current.ToString(3)) : Updater.View with { Busy = Busy }, Interlocked.Exchange(ref show, 0) == 1, Arriving);

    /// <summary>下次網頁來問的時候，請它把「改了什麼」打開。</summary>
    public void ShowNext() => show = 1;

    public void Dispose() => Updater?.Dispose();
}
