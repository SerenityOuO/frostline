using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Frostline.App;

namespace Frostline.Tests;

// 更新演練：打包好的兩個版本，真的從頭到尾更新一次，連 WebView2 都是真的。發新版之前跑：
//   tools\package.ps1
//   tools\package.ps1 -Release 9.9.9 -Name next
//   dotnet run --project app/Frostline.Tests -- 更新演練
// 開在一個看不見的桌面上：不會出現在使用者的螢幕，也不碰使用者正在用的霜線和遊戲。還沒打包就略過。
public static partial class UpdateTests
{
    static string Packed(string name, string file) => Path.Combine(Fixtures.Root, ".build", name, file);
    static bool NotPacked()
    {
        if (File.Exists(Packed("release", "Frostline-Setup.exe")) && File.Exists(Packed("next", "Frostline-Setup.exe"))) return false;
        Console.WriteLine("    還沒打包，略過這一項");
        return true;
    }

    /// <summary>打包時用的是 Windows 內建的 .NET Framework，裡面的路徑是反斜線。</summary>
    static ZipArchiveEntry Entry(ZipArchive zip, string name) => zip.Entries.Single(e => e.FullName.Replace('\\', '/') == "Frostline/" + name);

    /// <summary>裝好的舊版，加上一個假的發行頁。</summary>
    sealed class Stage : IAsyncDisposable
    {
        static readonly Lazy<nint> Desktop = new(() => CreateDesktopW("FrostlineRehearsal", null, 0, 0, 0x1FF, 0) is var made and not 0 ? made : throw new Win32Exception());
        readonly string side = Guid.NewGuid().ToString("N")[..8];
        readonly double patience;
        public readonly string Folder = Path.Combine(NewFolder(), "霜 線", "Frostline");
        public readonly FakeReleases Web;
        public Uri Client = new("http://127.0.0.1:9"); // 沒有開的客戶端，所以是待機
        public readonly string Old, New;
        public string In(string name) => Path.Combine(Folder, name);
        public string Exe => In("Frostline.exe");
        public string Version { get { try { return FileVersionInfo.GetVersionInfo(Exe).FileVersion?[..^2] ?? "沒有"; } catch (IOException) { return "沒有"; } } } // 換檔時會有一下子不在
        public string Log { get { using var reader = new StreamReader(new FileStream(In("data/logs/frostline.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return reader.ReadToEnd(); } }
        public Process[] Running => [.. Process.GetProcessesByName("Frostline").Where(p => { try { return p.MainModule!.FileName.Equals(Exe, StringComparison.OrdinalIgnoreCase); } catch (Exception) { return false; } })];

        /// <summary>在跑的每一個是怎麼打開的，沒過時才看得出是誰。</summary>
        public string Lines => string.Join("、", Running.Select(p => { try { return $"{p.StartTime:HH:mm:ss} {CommandLine(p)}"; } catch (Exception) { return "剛結束"; } }));

        /// <param name="zip">用免安裝版解開，不用安裝檔裝</param>
        /// <param name="clips">打開自動剪片。要和 <see cref="NoGame"/> 一起用，才不會錄到使用者正在打的那一場</param>
        public Stage(bool zip, string? setup = null, double patience = 1, bool clips = false)
        {
            this.patience = patience;
            if (zip) ZipFile.ExtractToDirectory(Packed("release", "Frostline-win-x64.zip"), Path.GetDirectoryName(Folder)!);
            else
            {
                using var install = Process.Start(new ProcessStartInfo(Packed("release", "Frostline-Setup.exe"), ["/quiet", "/norun", "/noshortcut", "/dir:" + Folder]))!;
                install.WaitForExit();
                Check.Equal(0, install.ExitCode, "安裝");
            }
            Directory.CreateDirectory(In("data"));
            // 影片一定要另外放：不然會看到使用者自己的剪片資料夾，裡面有還沒剪完的就會打開剪片行程
            File.WriteAllText(In("data/settings.json"), JsonSerializer.Serialize(new { convertId = false, theme = "light", clips, clipFolders = new[] { Path.Combine(Path.GetDirectoryName(Folder)!, "影片") } }));
            File.WriteAllText(In("data/使用者的.txt"), "留著");
            Old = Version;
            using (var next = ZipFile.OpenRead(Packed("next", "Frostline-win-x64.zip")))
            {
                var copy = Path.Combine(Path.GetDirectoryName(Folder)!, "next.exe");
                Entry(next, "Frostline.exe").ExtractToFile(copy);
                New = FileVersionInfo.GetVersionInfo(copy).FileVersion![..^2];
            }
            Web = new() { Tag = "v" + New, Setup = File.ReadAllBytes(setup ?? Packed("next", "Frostline-Setup.exe")) };
        }

        public static readonly string[] NoGame = ["--clips-with", "--game http://127.0.0.1:9/ FrostlineRehearsal"];

        /// <summary>真的打開霜線，接到假的客戶端。</summary>
        public Process Open(params string[] args)
        {
            var all = string.Join(' ', args.Concat(["--mock", Client.AbsoluteUri, "--updates-from", Web.Base.AbsoluteUri]).Prepend(Exe).Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
            var environment = Environment.GetEnvironmentVariables();
            (environment["FROSTLINE_SIDE"], environment["FROSTLINE_PATIENCE"]) = (side, patience.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var block = string.Concat(environment.Keys.Cast<string>().Order(StringComparer.OrdinalIgnoreCase).Select(k => $"{k}={environment[k]}\0")) + "\0";
            var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = _ = Desktop.Value != 0 ? @"WinSta0\FrostlineRehearsal" : "" };
            if (!CreateProcessW(null, new StringBuilder(all), 0, 0, false, 0x400 /* 環境變數是 Unicode */, block, Folder, ref start, out var made)) throw new Win32Exception();
            CloseHandle(made.Thread);
            var process = Process.GetProcessById(made.Id);
            _ = process.Handle;
            CloseHandle(made.Process);
            return process;
        }

        /// <summary>這個資料夾的程式（含安裝檔）開著的視窗：標題、位置。</summary>
        public List<(nint Handle, int Process, string Title, string Kind, PixelRect Place, bool Visible)> Windows()
        {
            List<(nint, int, string, string, PixelRect, bool)> found = [];
            var mine = Process.GetProcesses().Where(p => p.ProcessName.StartsWith("Frostline")).Where(p => { try { return p.MainModule!.FileName.StartsWith(Folder, StringComparison.OrdinalIgnoreCase); } catch (Exception) { return false; } }).Select(p => p.Id).ToHashSet();
            EnumDesktopWindows(Desktop.Value, (window, _) =>
            {
                GetWindowThreadProcessId(window, out var id);
                if (!mine.Contains(id)) return true;
                StringBuilder title = new(200), kind = new(200);
                GetWindowTextW(window, title, 200);
                GetClassNameW(window, kind, 200);
                Native.GetWindowRect(window, out var place);
                found.Add((window, id, title.ToString(), kind.ToString(), place, Native.IsWindowVisible(window)));
                return true;
            }, 0);
            return found;
        }
        public (nint Handle, int Process, string Title, string Kind, PixelRect Place, bool Visible)? Main => Windows().Where(w => w is { Visible: true, Title: "霜線" }).Select(w => ((nint, int, string, string, PixelRect, bool)?)w).FirstOrDefault();
        public nint Tray => Windows().FirstOrDefault(w => w.Title == "霜線系統匣").Handle;

        /// <summary>打開右鍵選單，選最下面的「結束」。</summary>
        public async Task ChooseQuitAsync()
        {
            var tray = Tray;
            PostMessageW(tray, 0x8001 /* Tray.Callback */, 0, 0x7B /* WM_CONTEXTMENU */);
            await Until(() => Windows().Any(w => w is { Kind: "#32768", Visible: true }), "選單打開");
            // 選單剛出現時還沒開始收按鍵，太快按「上」會漏掉，變成什麼都沒選到
            foreach (var key in new[] { 0x26 /* 上 */, 0x0D /* Enter */ }) { await Task.Delay(200); PostMessageW(tray, 0x100, key, 0); }
        }

        public static string CommandLine(Process process)
        {
            var buffer = Marshal.AllocHGlobal(16384);
            try { return NtQueryInformationProcess(process.Handle, 60, buffer, 16384, out _) == 0 ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 8), Marshal.ReadInt16(buffer) / 2)! : ""; }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        /// <summary>data 和 .update 以外的每個檔案。</summary>
        public string Look() => string.Join('\n', Directory.GetFiles(Folder, "*", SearchOption.AllDirectories).Select(f => (Name: Path.GetRelativePath(Folder, f), new FileInfo(f).Length, new FileInfo(f).LastWriteTimeUtc.Ticks)).Where(f => !f.Name.StartsWith("data") && !f.Name.StartsWith(".update")).Order());

        /// <summary>換好之後都要成立的：data 沒動、只有一個在跑、過一下換檔留下的東西會清掉。</summary>
        public async Task SettledAsync()
        {
            Check.Equal("留著", File.ReadAllText(In("data/使用者的.txt")));
            Check.True(File.ReadAllText(In("data/settings.json")).Contains("\"light\""), "設定要留著");
            await ClientTests.Wait(() => !Directory.Exists(In(".update")) && Directory.GetFiles(In("data/update")).All(f => Path.GetFileName(f) == "update.json"), "換檔留下的東西清掉", 30);
        }

        public async ValueTask DisposeAsync()
        {
            Web.Dispose();
            // 換到一半不能把檔案清掉。測試失敗時換檔程式可能停在問使用者的視窗，那裡沒有人會按
            for (var i = 0; i < 300 && Handover.InProgress(Folder); i++) await Task.Delay(100);
            foreach (var p in Process.GetProcesses().Where(p => p.ProcessName.StartsWith("Frostline-Setup"))) using (p) try { if (p.MainModule!.FileName.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) p.Kill(); } catch (Exception) { }
            for (var i = 0; i < 150 && Running is { Length: > 0 } left; i++)
            {
                if (i % 25 == 0) PostMessageW(Tray, 0x10 /* WM_CLOSE */, 0, 0);
                if (i > 120) foreach (var p in left) p.Kill();
                await Task.Delay(100);
            }
        }
    }

    [Test("更新演練：收在右下角時自己換好；換到一半又按圖示，換好就打開視窗")]
    public static async Task RealHidden()
    {
        if (NotPacked()) return;
        await using var stage = new Stage(zip: false);
        var old = stage.Open("--minimized");
        await ClientTests.Wait(() => Handover.InProgress(stage.Folder), "下載好、開始換", 60);
        var clock = Stopwatch.StartNew();
        using var again = stage.Open();
        Check.True(again.WaitForExit(5000) && again.ExitCode == 0, "換到一半按圖示：不能從正在搬的資料夾跑起來");
        await ClientTests.Wait(() => stage.Version == stage.New && !Handover.InProgress(stage.Folder), "換好", 60);
        Console.WriteLine($"    從開始換到開好 {clock.Elapsed.TotalSeconds:0.0} 秒");
        Check.True(old.HasExited && stage.Running.Length == 1, "只剩新版：" + stage.Lines);
        Check.True(stage.Main is not null && !Stage.CommandLine(stage.Running[0]).Contains("--minimized"), "剛剛按過圖示，視窗要打開");
        Check.True(stage.Log.Contains($"從 {stage.Old} 更新到 {stage.New}") && stage.Log.Contains("更新：換好了") && !stage.Log.Contains(" 注意 "), stage.Log);
        await stage.SettledAsync();
    }

    [Test("更新演練：視窗開著、人不在時自己換好，回到同一頁、同一個位置（免安裝版）")]
    public static async Task RealVisible()
    {
        if (NotPacked()) return;
        await using var stage = new Stage(zip: true);
        stage.Web.Hold = new();
        var old = stage.Open("--page", "#/champions");
        await ClientTests.Wait(() => stage.Main is not null, "視窗打開", 30);
        await Task.Delay(1500);
        var before = stage.Main!.Value;
        stage.Web.Hold.SetResult(); // 視窗看過了，讓它下載完
        await ClientTests.Wait(() => Handover.InProgress(stage.Folder), "下載好、開始換", 60);
        var clock = Stopwatch.StartNew();
        await ClientTests.Wait(() => stage.Windows().Any(w => w.Visible && w.Process != old.Id && w.Title == "霜線"), "換檔的畫面蓋上去", 5);
        await ClientTests.Wait(() => stage.Version == stage.New && !Handover.InProgress(stage.Folder), "換好", 60);
        Console.WriteLine($"    從開始換到開好 {clock.Elapsed.TotalSeconds:0.0} 秒");
        Check.True(old.HasExited && stage.Running.Length == 1, "只剩新版：" + stage.Lines);
        Check.Equal(before.Place, stage.Main!.Value.Place, "同一個位置");
        var line = Stage.CommandLine(stage.Running[0]);
        Check.True(line.Contains("--page #/champions") && line.Contains("--under") && line.Contains("--updates-from"), line);
        using (var saved = JsonDocument.Parse(File.ReadAllText(stage.In("data/update/update.json")))) Check.True(saved.RootElement.GetProperty("done").ValueKind == JsonValueKind.Object, "標題列要說一次「已更新」");
        Check.True(!stage.Log.Contains(" 注意 "), stage.Log);
        await stage.SettledAsync();
    }

    [Test("更新演練：新版的畫面開不起來，自己換回舊版，內容一字不差，舊版照常打開")]
    public static async Task RealBroken()
    {
        if (NotPacked()) return;
        var zip = Path.Combine(Directory.CreateDirectory(NewFolder()).FullName, "payload.zip");
        File.Copy(Packed("next", "Frostline-win-x64.zip"), zip);
        using (var pack = ZipFile.Open(zip, ZipArchiveMode.Update))
        {
            var main = Entry(pack, "web/js/main.js");
            main.Delete();
            using var writer = new StreamWriter(pack.CreateEntry(main.FullName).Open());
            writer.Write("throw new Error('故意弄壞的新版')");
        }
        await using var stage = new Stage(zip: false, PackSetup(zip), patience: .2); // 等新版的時間從 60 秒縮成 12 秒
        var before = stage.Look();
        var old = stage.Open();
        await ClientTests.Wait(() => Handover.InProgress(stage.Folder), "下載好、開始換", 60);
        await ClientTests.Wait(() => stage.Version == stage.New, "先換成新版", 40);
        await ClientTests.Wait(() => stage.Version == stage.Old && !Handover.InProgress(stage.Folder), "發現打不開，換回舊版", 60);
        Check.Equal(before, stage.Look(), "舊版的檔案");
        await ClientTests.Wait(() => stage.Main is not null, "舊版的視窗", 20);
        Check.True(old.HasExited && stage.Running.Length == 1 && stage.Log.Contains($"沒有更新到 {stage.New}：新版打不開"), stage.Log);
        using var saved = JsonDocument.Parse(File.ReadAllText(stage.In("data/update/update.json")));
        Check.Equal("新版打不開", saved.RootElement.GetProperty("problem").GetString());
        await Task.Delay(3000);
        Check.True(!Handover.InProgress(stage.Folder) && stage.Version == stage.Old, "不會馬上又換一次");
    }

    [Test("更新演練：從右鍵選單結束霜線，剪片行程也收掉，順便換好，不再打開；下次打開就是新版")]
    public static async Task RealQuit()
    {
        if (NotPacked()) return;
        await using var stage = new Stage(zip: false, clips: true);
        var old = stage.Open(["--minimized", .. Stage.NoGame]);
        await ClientTests.Wait(() => File.Exists(stage.In("data/logs/frostline.log")) && stage.Log.Contains("下載好了"), "下載好", 60);
        await ClientTests.Wait(() => stage.Running.Length == 2, "剪片行程也開著", 10);
        var clock = Stopwatch.StartNew();
        await stage.ChooseQuitAsync();
        Check.True(clock.Elapsed.TotalSeconds < 2.5, $"按得太慢，霜線已經自己開始換了：{clock.Elapsed.TotalSeconds:0.0} 秒"); // 演練時收著 3 秒就會換
        await ClientTests.Wait(() => old.HasExited && stage.Version == stage.New && !Handover.InProgress(stage.Folder), "結束之後換好", 60);
        await Task.Delay(500);
        Check.True(stage.Running.Length == 0, "使用者是要結束，不可以又打開：" + stage.Lines);
        Check.True(!Directory.Exists(stage.In(".update")), "換檔留下的東西清掉");
        stage.Open(Stage.NoGame);
        await ClientTests.Wait(() => stage.Main is not null && stage.Log.Contains($"從 {stage.Old} 更新到 {stage.New}"), "下次打開是新版", 30);
        await stage.SettledAsync();
    }

    [Test("更新演練：選角和對局中都不連發行頁；下載好了又進選角也不換，等到沒在打才換")]
    public static async Task RealInMatch()
    {
        if (NotPacked()) return;
        await using var client = new Mock.MockServer();
        await client.SetPhaseAsync("ChampSelect");
        await using var stage = new Stage(zip: false) { Client = client.Base };
        stage.Open("--minimized");
        await ClientTests.Wait(() => client.Requests.Any(r => r.Path.Contains("champ-select")), "接上客戶端", 30);
        await Task.Delay(4000); // 演練時打開 1 秒就會去問
        await client.SetPhaseAsync("InProgress");
        client.Game = (3, false, 5);
        await Task.Delay(4000);
        Check.Equal("", string.Join(' ', stage.Web.Asked), "選角和對局中不可以連出去");
        await client.SetPhaseAsync("EndOfGame");
        await ClientTests.Wait(() => stage.Log.Contains("下載好了"), "打完就下載", 30);
        await client.SetPhaseAsync("ChampSelect");
        await Task.Delay(6000); // 演練時收著 3 秒就會換
        Check.True(stage.Version == stage.Old && !Handover.InProgress(stage.Folder), "又進選角了，不可以換");
        await client.SetPhaseAsync("None");
        await ClientTests.Wait(() => stage.Version == stage.New && !Handover.InProgress(stage.Folder), "沒在打了就換好", 40);
        Check.True(!stage.Log.Contains(" 注意 "), stage.Log);
        await stage.SettledAsync();
    }

    delegate bool EachWindow(nint window, nint extra);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo { public int Size; public string? Reserved, Desktop, Title; public int X, Y, Width, Height, Columns, Rows, Fill, Flags; public short Show, Extra; public nint More, In, Out, Error; }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public nint Process, Thread; public int Id, ThreadId; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateDesktopW(string name, string? device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll")] static extern bool EnumDesktopWindows(nint desktop, EachWindow each, nint extra);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint window, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint window, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint window, int message, nint w, nint l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string? app, StringBuilder line, nint process, nint thread, bool inherit, uint flags, string environment, string folder, ref StartupInfo start, out ProcessInfo made);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(nint process, int kind, nint buffer, int size, out int need);
}
