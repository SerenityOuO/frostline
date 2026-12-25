// 幫沒有 ffmpeg 的人裝好：下載、接續、核對、只留用得到的。假的網站給假的壓縮檔，不會真的去抓。
using System.IO.Compression;
using System.Security.Cryptography;
using Frostline.App;
using Frostline.Clips;

namespace Frostline.Tests;

public static partial class UpdateTests
{
    /// <summary>和官方那一包一樣的排法。裡面那個大檔是亂數，壓不小，才測得到下載到一半。</summary>
    static byte[] Packed(byte[]? program = null)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            foreach (var (name, content) in ((string, byte[])[])[("bin/", []), ("bin/avcodec-62.dll", [1]), ("bin/ffmpeg.exe", program ?? RandomNumberGenerator.GetBytes(3_000_000)), ("bin/ffplay.exe", [2]), ("bin/ffprobe.exe", [3]), ("doc/ffmpeg.html", [4]), ("include/LICENSE", [5]), ("LICENSE", [6]), ("README.txt", [7])])
            {
                var entry = zip.CreateEntry("ffmpeg-9.0.2-full_build-shared/" + name);
                if (!name.EndsWith('/')) using (var to = entry.Open()) to.Write(content);
            }
        return memory.ToArray();
    }

    static FfmpegSetup NewSetup(FakeReleases site, string? sha = null) => new(new($"{site.Base}9.0.2/ffmpeg.zip", site.Setup.Length, sha ?? site.Sha));
    static void ForgetTool() { if (Directory.Exists(FfmpegSetup.Folder)) Directory.Delete(FfmpegSetup.Folder, true); }

    [Test("沒有 ffmpeg 的人按一下就裝好：只留用得到的，按兩下也只抓一次；壓縮檔用完就刪")]
    public static async Task ToolReady()
    {
        ForgetTool();
        using var site = new FakeReleases { Setup = Packed() };
        using var setup = NewSetup(site);
        try
        {
            var (parts, ready) = (new List<double>(), 0);
            setup.Changed += () => { if (setup.Part is { } part) lock (parts) parts.Add(part); };
            setup.Ready += () => ready++;
            Check.Equal(new FfmpegView(3, null, null, false), setup.View, "還沒按");
            setup.Start();
            setup.Start();
            await Until(() => ready > 0, "裝好");
            Check.Equal("LICENSE avcodec-62.dll ffmpeg.exe ffprobe.exe 裝好了", string.Join(' ', Directory.GetFiles(FfmpegSetup.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
            Check.True(FfmpegSetup.Done && setup.Part is null && new FileInfo(Path.Combine(FfmpegSetup.Folder, "ffmpeg.exe")).Length == 3_000_000);
            Check.Equal("ffmpeg.zip", string.Join('、', site.Asked), "只抓一次");
            lock (parts) Check.True(parts[0] == 0 && parts.SequenceEqual(parts.Order()) && parts[^1] == .95, $"進度只會往前：{string.Join(' ', parts)}");
            await Task.Delay(100);
            Check.Equal(1, ready);
        }
        finally { ForgetTool(); }
    }

    [Test("ffmpeg 下載到一半：斷線會說，再按從斷的地方接著；開打了先停，打完自己接著來；重開霜線也接得上")]
    public static async Task ToolResumes()
    {
        ForgetTool();
        using var site = new FakeReleases { Setup = Packed(), CutAfter = 1_000_000 };
        try
        {
            using (var setup = NewSetup(site))
            {
                setup.Start();
                await Until(() => setup.View is { Part: null, Problem: not null }, "斷線要說");
                Check.True(setup.View.Problem!.Contains("接著下載") && !FfmpegSetup.Done, setup.View.Problem!);
                site.CutAfter = -1;
                site.Hold = new();
                var first = 0.0;
                setup.Changed += () => { if (first == 0 && site.Asked.Count == 1 && setup.Part is { } part) first = part; };
                setup.Start();
                Check.True(setup.View is { Part: not null, Problem: null }, "再按一次，剛剛的原因就收掉");
                await Until(() => setup.Part > .35, "下載一半");
                Check.True(first is > .2 and < .35, $"還沒連上網站，進度就要從上次停的地方開始，不能先掉回零：{first:0.00}");
                setup.Paused = true;
                await Until(() => setup.Part is null, "開打了就停");
                Check.Equal(new FfmpegView(3, null, null, true), setup.View, "等打完");
                setup.Start();
                await Task.Delay(100);
                Check.True(setup.View is { Part: null, Waits: true }, "對局中再按也不下載");
            }
            Check.True(!FfmpegSetup.Done && File.Exists(Path.Combine(FfmpegSetup.Folder, "下載.zip.part")), "抓到的那一半還在");
            site.Hold.SetResult();
            using var again = NewSetup(site);
            again.Paused = true;
            again.Start();
            Check.True(again.View.Waits, "對局中按的");
            again.Paused = false;
            await Until(() => FfmpegSetup.Done, "打完自己裝好");
            var asked = site.Asked.ToArray();
            long From(string ask) => long.Parse(ask.Split("bytes=")[1].TrimEnd('-'));
            Check.True(asked.Length == 3 && asked[1].Contains("bytes=") && asked[2].Contains("bytes=") && 0 < From(asked[1]) && From(asked[1]) < From(asked[2]), $"每次都從上次停的地方接著：{string.Join('、', asked)}");
        }
        finally { site.Hold?.TrySetResult(); ForgetTool(); }
    }

    [Test("ffmpeg 的檔案不對就不裝；解到一半被關掉的不算裝好，下次直接解，不用重新下載")]
    public static async Task ToolBroken()
    {
        ForgetTool();
        using var site = new FakeReleases { Setup = Packed() };
        try
        {
            using (var wrong = NewSetup(site, new string('0', 64)))
            {
                wrong.Start();
                await Until(() => wrong.View is { Part: null, Problem: not null }, "檢查碼不對");
                Check.True(wrong.View.Problem!.Contains("不對") && !FfmpegSetup.Done && Files(FfmpegSetup.Folder).Length == 0, "什麼都不留");
            }
            var asked = site.Asked.Count;
            File.WriteAllBytes(Path.Combine(FfmpegSetup.Folder, "下載.zip"), site.Setup);
            File.WriteAllText(Path.Combine(FfmpegSetup.Folder, "ffmpeg.exe"), "解到一半");
            Check.True(!FfmpegSetup.Done, "沒有記下「裝好了」就不算");
            using var setup = NewSetup(site);
            setup.Start();
            await Until(() => FfmpegSetup.Done, "接著解完");
            Check.Equal((asked, 3_000_000L), (site.Asked.Count, new FileInfo(Path.Combine(FfmpegSetup.Folder, "ffmpeg.exe")).Length), "沒有再下載");
        }
        finally { ForgetTool(); }
    }

    [Test("畫面上要不要出現下載：電腦裡有 ffmpeg 就不出現；沒有的才出現，裝好就收起來；裝好了卻打不開要說")]
    public static async Task ToolOffer()
    {
        if (!Ffmpeg.HasCard) return; // 沒有 NVIDIA 顯示卡的電腦，裝了也不能用，不會出現
        ForgetTool();
        var places = Ffmpeg.Places;
        var (here, empty) = (NewFolder(), NewFolder());
        Directory.CreateDirectory(here);
        foreach (var name in (string[])["ffmpeg.exe", "ffprobe.exe"]) File.WriteAllText(Path.Combine(here, name), "");
        using var site = new FakeReleases { Setup = Packed() };
        try
        {
            using var clips = new Clipping(new Configuration.SettingsStore(Path.Combine(here, "settings.json")), "", NewSetup(site));
            Ffmpeg.Places = () => [empty, here];
            Check.True(clips.Tool is null, "電腦裡本來就有");
            Ffmpeg.Places = () => [empty];
            Check.Equal(new FfmpegView(3, null, null, false), clips.Tool, "沒有就出現");
            var changed = 0;
            clips.Changed += () => changed++;
            clips.Online = false;
            clips.Install();
            Check.True(clips.Tool is { Waits: true } && !clips.Installing, "對局中先不下載");
            clips.Online = true;
            await Until(() => changed > 0, "裝好會說一聲");
            Check.True(clips.Tool is null && clips.Trouble!.Contains("打不開"), $"這個是假的程式，跑不起來：{clips.Trouble}");
        }
        finally { Ffmpeg.Places = places; ForgetTool(); }
    }
}
