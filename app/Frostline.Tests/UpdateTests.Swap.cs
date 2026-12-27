using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Frostline.App;

namespace Frostline.Tests;

// 換檔：真的編出安裝檔（tools/installer），對著一個假的霜線資料夾跑。假的 Frostline.exe 只會記下自己被怎麼打開，照 how.txt 決定要正常、當掉還是不出聲。
public static partial class UpdateTests
{
    const string Stub = """
        using System; using System.IO; using System.Linq; using System.Threading;
        static class Stub
        {
            static int Main(string[] args)
            {
                string home = AppDomain.CurrentDomain.BaseDirectory, how = File.ReadAllText(Path.Combine(home, "how.txt"));
                for (var i = 0; ; i++)
                    try { File.AppendAllText(Path.Combine(home, "data", "ran.txt"), how + "：" + string.Join("|", args) + "\n"); break; }
                    catch (IOException) { if (i > 100) throw; Thread.Sleep(20); } // 兩個同時打開，會搶同一個檔
                if (args.Contains("--check")) return how.Contains("當掉") ? 3 : 0;
                if (how.Contains("當掉")) return 5;
                var at = Array.IndexOf(args, "--updated");
                EventWaitHandle opened;
                if (at >= 0 && !how.Contains("不出聲") && EventWaitHandle.TryOpenExisting(@"Local\Frostline.Update." + args[at + 1] + ".opened", out opened)) opened.Set();
                var stop = Path.Combine(home, "data", args.Contains("--live") ? "stop-live" : "stop");
                for (var i = 0; i < 400 && !File.Exists(stop); i++) Thread.Sleep(50);
                return 0;
            }
        }
        """;
    static readonly string Compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319");
    static readonly Lazy<string> StubExe = new(() =>
    {
        var folder = Directory.CreateDirectory(NewFolder()).FullName;
        File.WriteAllText(Path.Combine(folder, "stub.cs"), Stub, Encoding.UTF8);
        Compile(Path.Combine(folder, "Frostline.exe"), [], ("", Path.Combine(folder, "stub.cs"), ""));
        return Path.Combine(folder, "Frostline.exe");
    });

    /// <summary>
    /// 一樣的內容只編一次，留在 .build/test-made，每個行程和下一次都用同一份：不然一輪要編二十幾次，每一個沒看過的執行檔防毒都要從頭掃。
    /// 認的是參數和檔案的內容，改了原始碼就會重編。
    /// </summary>
    static void Compile(string result, string[] options, params (string Kind, string File, string End)[] inputs)
    {
        string[] all = ["/nologo", "/target:winexe", "/platform:x64", "/codepage:65001", "/lib:" + Path.Combine(Compiler, "WPF"), .. options];
        var small = inputs.Sum(i => new FileInfo(i.File).Length) < 30_000_000;
        var what = string.Join('\n', all.Append(Path.GetFileName(result)).Concat(inputs.Select(i => i.Kind + (small ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(i.File))) : "") + i.End)));
        var made = Path.Combine(Fixtures.Root, ".build", "test-made", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(what)))[..20] + ".exe");
        if (small && File.Exists(made)) { File.Copy(made, result, true); return; }

        var start = new ProcessStartInfo(Path.Combine(Compiler, "csc.exe")) { CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in all.Append("/out:" + result).Concat(inputs.Select(i => i.Kind + i.File + i.End))) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Check.True(process.ExitCode == 0, said);
        if (!small) return;
        foreach (var old in Directory.CreateDirectory(Path.GetDirectoryName(made)!).GetFiles().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-14))) try { old.Delete(); } catch (IOException) { }
        var draft = made + Guid.NewGuid().ToString("N")[..6];
        File.Copy(result, draft);
        try { File.Move(draft, made); } catch (IOException) { File.Delete(draft); }   // 別的行程剛好也編好了
    }

    /// <summary>一個安裝檔，裡面包著 how 那樣的「新版」。編譯的參考和 tools/package.ps1 一樣。</summary>
    /// <param name="change">改一下換檔程式的原始碼再編，用來模擬它自己出意外</param>
    static string BuildSetup(string how, bool broken = false, (string From, string To)? change = null)
    {
        var folder = Directory.CreateDirectory(NewFolder()).FullName;
        var zip = Path.Combine(folder, "payload.zip");
        using (var pack = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            void Put(string name, byte[] what)
            {
                var entry = pack.CreateEntry("Frostline/" + name);
                entry.LastWriteTime = new DateTime(2026, 1, 1);   // 內容一樣，做出來的就一字不差，不用重編
                using var stream = entry.Open();
                stream.Write(what);
            }
            Put("Frostline.exe", File.ReadAllBytes(StubExe.Value));
            foreach (var (name, text) in ((string, string)[])[("how.txt", how), ("web/index.html", "新的網頁"), ("web/new.js", "新"), ("dotnet/a/b.dll", new string('x', 5000)), ("說明.md", "新"), ("新的說明.md", "新")])
                Put(name, Encoding.UTF8.GetBytes(text));
        }
        if (broken) { var bytes = File.ReadAllBytes(zip); for (var i = 60; i < 400; i++) bytes[i] ^= 0x5A; File.WriteAllBytes(zip, bytes); }
        return PackSetup(zip, change);
    }
    static string PackSetup(string zip, (string From, string To)? change = null)
    {
        var installer = Path.Combine(Fixtures.Root, "tools", "installer");
        var update = Path.Combine(installer, "Update.cs");
        if (change is var (from, to))
        {
            var code = File.ReadAllText(update);
            Check.Equal(2, code.Split(from).Length, "要改的那一行只有一處");
            File.WriteAllText(update = Path.Combine(Path.GetDirectoryName(zip)!, "Update.cs"), code.Replace(from, to), Encoding.UTF8);
        }
        var setup = Path.Combine(Path.GetDirectoryName(zip)!, "Frostline-Setup.exe");
        Compile(setup, [.. ((string[])["System.IO.Compression", "System.IO.Compression.FileSystem", "System.Windows.Forms", "System.Drawing", "PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml"]).Select(r => $"/r:{r}.dll")],
            ("/resource:", zip, ",payload.zip"), ("/win32icon:", Path.Combine(Fixtures.Root, @"app\Frostline.App\frostline.ico"), ""), ("/win32manifest:", Path.Combine(installer, "setup.manifest"), ""),
            ("", Path.Combine(installer, "Setup.cs"), ""), ("", update, ""));
        return setup;
    }
    static readonly Lazy<string> GoodSetup = new(() => BuildSetup("0.2.0"));

    /// <summary>已經裝好的 0.1.1，路徑故意有空格和中文。</summary>
    sealed class Home : IAsyncDisposable
    {
        public readonly string Folder = Path.Combine(NewFolder(), "霜 線", "Frostline");
        readonly List<Process> open = [];
        public string In(params string[] parts) => Path.Combine([Folder, .. parts]);

        public Home()
        {
            foreach (var d in new[] { "web", "data/logs", "data/update" }) Directory.CreateDirectory(In(d));
            File.Copy(StubExe.Value, In("Frostline.exe"));
            foreach (var (name, text) in ((string, string)[])[("how.txt", "0.1.1"), ("web/index.html", "舊的網頁"), ("web/old.js", "舊"), ("說明.md", "舊"), ("使用者自己放的.txt", "留著"), ("data/settings.json", "{\"theme\":\"dark\"}"), ("data/matches.db", "紀錄")]) File.WriteAllText(In(name), text);
        }

        public Process Open(params string[] args)
        {
            var process = Process.Start(new ProcessStartInfo(In("Frostline.exe"), args))!;
            open.Add(process);
            return process;
        }

        /// <summary>像霜線那樣叫起安裝檔，等它做完。回傳有沒有換成。</summary>
        public async Task<bool> UpdateAsync(string setup, string[]? more = null, Func<Task>? meanwhile = null)
        {
            var mine = In("data", "update", "Frostline-Setup-0.2.0.exe");
            File.Copy(setup, mine, true);
            var id = Guid.NewGuid().ToString("N");
            var start = new ProcessStartInfo(mine, (string[])["/update", "/dir:" + Folder, "/from:0.1.1", "/to:0.2.0", "/id:" + id, .. more ?? ["/run:--page", "/run:#/heroes/157", "/run:有 空格\\"]]);
            start.Environment["FROSTLINE_PATIENCE"] = "0.1";
            Check.True(Handover.Begin(start, id) is null, "換檔程式要說準備好了");
            if (meanwhile is not null) await meanwhile();
            await ClientTests.Wait(() => !Handover.InProgress(Folder), "換檔程式做完", 60);
            return File.Exists(In("data/update/result.json")) && JsonDocument.Parse(Result()).RootElement.GetProperty("ok").GetBoolean();
        }

        /// <summary>data 以外的每個檔案，加上 data 裡使用者的東西。</summary>
        public string Look() => string.Join('\n', Directory.GetFiles(Folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Folder, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith(".update") && !f.StartsWith("data/update") && !f.StartsWith("data/logs") && f is not ("data/ran.txt" or "data/stop" or "data/stop-live")).Order(StringComparer.Ordinal)
            .Select(f => $"{f} {Convert.ToHexString(MD5.HashData(File.ReadAllBytes(In(f))))}"));
        /// <summary>假的霜線被打開過幾次、各帶什麼參數。代號每次不同，換成 ID。</summary>
        public string[] Ran()
        {
            if (!File.Exists(In("data/ran.txt"))) return [];
            using var reader = new StreamReader(new FileStream(In("data/ran.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); // 它可能正在寫
            return [.. System.Text.RegularExpressions.Regex.Replace(reader.ReadToEnd(), "[0-9a-f]{32}", "ID").Split('\n', StringSplitOptions.RemoveEmptyEntries)];
        }
        public string Result() => File.ReadAllText(In("data/update/result.json"));
        public string Log() => File.Exists(In("data/logs/frostline.log")) ? File.ReadAllText(In("data/logs/frostline.log")) : "";
        public bool IsOpen() => Process.GetProcessesByName("Frostline").Any(p => { try { return p.MainModule!.FileName.Equals(In("Frostline.exe"), StringComparison.OrdinalIgnoreCase); } catch (Exception) { return false; } });

        public async ValueTask DisposeAsync()
        {
            File.WriteAllText(In("data/stop"), "");
            File.WriteAllText(In("data/stop-live"), "");
            for (var i = 0; i < 100 && IsOpen(); i++) await Task.Delay(50);
        }
    }

    const string Restart = "--page|#/heroes/157|有 空格\\|--updated|ID";

    [Test("換檔：等霜線和直播行程都關好才換；data 和使用者自己的檔案一字不差，回到同一頁")]
    public static async Task Swaps()
    {
        await using var home = new Home();
        string settings = File.ReadAllText(home.In("data/settings.json")), records = File.ReadAllText(home.In("data/matches.db"));
        home.Open();
        home.Open("--live");
        await Until(() => home.Ran().Length == 2, "舊的開著");
        var ok = await home.UpdateAsync(GoodSetup.Value, meanwhile: async () =>
        {
            Check.True(Handover.InProgress(home.Folder) && Handover.InProgress(home.Folder + "\\") && Handover.InProgress(home.Folder.ToUpperInvariant()) && !Handover.InProgress(home.Folder + "x"), "正在換檔時，這個資料夾的霜線不能打開");
            await Task.Delay(300);
            Check.True(File.ReadAllText(home.In("how.txt")) == "0.1.1", "還開著就不能換");
            File.WriteAllText(home.In("data/stop"), "");
            await Task.Delay(500);
            Check.True(File.ReadAllText(home.In("how.txt")) == "0.1.1", "直播行程還在，也不能換");
            File.Delete(home.In("data/stop"));
            File.WriteAllText(home.In("data/stop-live"), "");
        });
        Check.True(ok, home.Log());
        Check.True(File.ReadAllText(home.In("how.txt")) == "0.2.0" && File.ReadAllText(home.In("web/index.html")) == "新的網頁" && File.Exists(home.In("新的說明.md")) && File.Exists(home.In("dotnet/a/b.dll")), "換成新的");
        Check.True(!File.Exists(home.In("web/old.js")), "舊版的網頁檔不留");
        Check.Equal((settings, records, "留著"), (File.ReadAllText(home.In("data/settings.json")), File.ReadAllText(home.In("data/matches.db")), File.ReadAllText(home.In("使用者自己放的.txt"))));
        Check.Equal("0.2.0：" + Restart, home.Ran()[^1], "打開新版，參數照樣帶著");
        Check.Equal("""{"ok":true,"from":"0.1.1","to":"0.2.0","asked":false,"problem":null,"again":false}""", home.Result());
        Check.True(home.IsOpen() && !Handover.InProgress(home.Folder), "新版開著，換檔程式走了");
        Check.True(home.Log().Contains("更新：從 0.1.1 換成 0.2.0") && home.Log().Contains("更新：換好了"), home.Log());
    }

    [Test("換檔：有檔案被占用、新版一開就當掉、新版不出聲，都換回舊版再打開，內容和原本一字不差")]
    public static async Task Restores()
    {
        string crash = BuildSetup("0.2.0 當掉"), silent = BuildSetup("0.2.0 不出聲");
        async Task One(string setup, string problem, bool again, string[] ran, string? held)
        {
            await using var home = new Home();
            var before = home.Look();
            using (var hold = held is null ? null : new FileStream(home.In(held), FileMode.Open, FileAccess.Read, FileShare.None))
                Check.True(!await home.UpdateAsync(setup, ["/asked"]), problem);
            Check.Equal(before, home.Look(), problem);
            Check.Equal($$"""{"ok":false,"from":"0.1.1","to":"0.2.0","asked":true,"problem":"{{problem}}","again":{{(again ? "true" : "false")}}}""", home.Result());
            Check.Equal(string.Join('\n', ran), string.Join('\n', home.Ran()), problem);
            Check.True(home.IsOpen(), "舊版要打得開");
        }
        const string Old = "0.1.1：--updated|ID";
        await Task.WhenAll(
            One(GoodSetup.Value, "有檔案正被別的程式用著", true, [Old], "web/index.html"),
            One(GoodSetup.Value, "有檔案正被別的程式用著", true, [Old], "說明.md"),
            One(crash, "新版打不開", false, ["0.2.0 當掉：--updated|ID", Old], null),
            One(silent, "新版打不開", false, ["0.2.0 不出聲：--updated|ID", Old], null));
    }

    [Test("換檔：安裝檔壞掉什麼都不動；霜線關不掉就不換，重新打開原本的")]
    public static async Task Untouched()
    {
        var bad = BuildSetup("0.2.0", broken: true);
        async Task Broken()
        {
            await using var home = new Home();
            var before = home.Look();
            Check.True(!await home.UpdateAsync(bad, []));
            Check.Equal(before, home.Look());
            Check.True(home.Result().Contains("下載的檔案不完整") && home.IsOpen(), home.Result() + home.Log());
        }
        async Task Stuck(bool quitting)
        {
            await using var home = new Home();
            var before = home.Look();
            var old = home.Open("--stuck");
            await Until(() => home.Ran().Length == 1, "舊的開著");
            Check.True(!await home.UpdateAsync(GoodSetup.Value, quitting ? ["/norun"] : []));
            Check.True(old.HasExited && home.IsOpen() != quitting, quitting ? "使用者是要結束，不可以又打開" : "卡住的那個關掉，重新打開");
            Check.Equal(before, home.Look());
            Check.Equal("0.1.1：--stuck" + (quitting ? "" : "\n0.1.1：--updated|ID"), string.Join('\n', home.Ran()));
            Check.True(home.Result().Contains("霜線沒有關好") && home.Result().Contains("\"again\":true"), home.Result());
        }
        await Task.WhenAll(Broken(), Stuck(false), Stuck(true));
    }

    [Test("換檔：結束霜線時順便換，不打開視窗，只確認新版跑得起來；跑不起來就換回去")]
    public static async Task OnExit()
    {
        var crash = BuildSetup("0.2.0 當掉");
        async Task One(string setup, bool ok, bool clicked)
        {
            await using var home = new Home();
            var before = home.Look();
            var old = home.Open();
            await Until(() => home.Ran().Length == 1, "舊的開著");
            Check.Equal(ok, await home.UpdateAsync(setup, ["/norun"], meanwhile: () =>
            {
                if (clicked) Handover.AskToShow(home.Folder); // 換到一半，使用者又按了一次圖示
                File.WriteAllText(home.In("data/stop"), "");
                old.WaitForExit();
                File.Delete(home.In("data/stop"));
                return Task.CompletedTask;
            }), $"換成了沒有（新版{(ok ? "正常" : "會當掉")}）：{home.Result()}\n{home.Log()}");
            Check.Equal(ok ? "0.2.0" : "0.1.1", File.ReadAllText(home.In("how.txt")));
            if (!ok) Check.Equal(before, home.Look());
            Check.True(home.Result().Contains(ok ? "\"ok\":true" : "新版打不開"), home.Result());
            Check.True(!ok || !Directory.Exists(home.In(".update")), "沒有人會再打開它，自己清乾淨");
            if (clicked) await Until(() => home.Ran().Length == 3, "又按了一次圖示，換好就打開");
            else await Task.Delay(300);
            Check.Equal(ok ? clicked ? "0.1.1：\n0.2.0：--check\n0.2.0：" : "0.1.1：\n0.2.0：--check" : "0.1.1：\n0.2.0 當掉：--check", string.Join('\n', home.Ran()));
            Check.Equal(clicked, home.IsOpen(), $"有沒有打開（新版{(ok ? "正常" : "會當掉")}、{(clicked ? "又按了圖示" : "沒再按")}）");
        }
        await Task.WhenAll(One(GoodSetup.Value, true, false), One(GoodSetup.Value, true, true), One(crash, false, false));
    }

    [Test("換檔：收著換的時候又按了一次圖示，換好就把視窗打開；同一個資料夾不會有兩個一起換")]
    public static async Task Clicked()
    {
        await using var home = new Home();
        var old = home.Open("--minimized");
        await Until(() => home.Ran().Length == 1, "舊的開著");
        Check.True(await home.UpdateAsync(GoodSetup.Value, ["/run:--minimized", "/run:--mock"], meanwhile: async () =>
        {
            Handover.AskToShow(home.Folder);
            using var second = Process.Start(new ProcessStartInfo(GoodSetup.Value, ["/update", "/dir:" + home.Folder, "/id:x"]))!;
            await second.WaitForExitAsync();
            Check.Equal(3, second.ExitCode, "第二個要自己讓開");
            File.WriteAllText(home.In("data/stop"), "");
            old.WaitForExit();
            File.Delete(home.In("data/stop"));
        }));
        Check.Equal("0.2.0：--mock|--updated|ID", home.Ran()[^1], "不帶 --minimized");
    }

    [Test("換檔：換檔程式自己出意外，霜線也不會不見。還沒動檔案就打開舊版；出事的只是畫面就照樣換完")]
    public static async Task Rescued()
    {
        const string Begin = "go(.07, 3);", Oops = "throw new InvalidOperationException();";
        string early = BuildSetup("0.2.0", change: (Begin, "if (target != null) " + Oops)), beside = BuildSetup("0.2.0", change: (Begin, "new Thread(delegate() { " + Oops + " }).Start(); Thread.Sleep(300);"));
        async Task One(string setup, bool ok)
        {
            await using var home = new Home();
            var before = home.Look();
            Check.Equal(ok, await home.UpdateAsync(setup), home.Log());
            await Until(() => home.Ran().Length == 1, "再打開");
            Check.Equal((ok ? "0.2.0：" : "0.1.1：") + Restart, home.Ran()[0], "參數照樣帶著");
            Check.True(home.IsOpen() && home.Log().Contains("更新程式意外停止：InvalidOperationException"), home.Log());
            Check.Equal(!ok, before == home.Look());
        }
        await Task.WhenAll(One(early, false), One(beside, true));
    }

    [Test("換檔：旁邊一直有別的霜線在打開和結束，也不會中途倒掉")] // 那一瞬間 Windows 問不出行程的檔案位置，換檔程式曾經因此當掉
    public static async Task Crowded()
    {
        await using var other = new Home();
        var done = false;
        var noise = Enumerable.Range(0, 3).Select(_ => Task.Run(() => { while (!Volatile.Read(ref done)) using (var p = Process.Start(new ProcessStartInfo(other.In("Frostline.exe"), ["--check"]))!) p.WaitForExit(); })).ToArray();
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 4).Select(async i =>
            {
                await using var home = new Home();
                var old = home.Open("--stuck");
                await Until(() => home.Ran().Length == 1, "舊的開著");
                var ok = await home.UpdateAsync(GoodSetup.Value, [], meanwhile: async () =>
                {
                    await Task.Delay(i * 100);
                    if (i == 0) return; // 這一個不肯結束，換檔程式要自己把它關掉
                    File.WriteAllText(home.In("data/stop"), "");
                    old.WaitForExit();
                    File.Delete(home.In("data/stop"));
                });
                Check.True(ok == i > 0 && home.IsOpen() && home.Ran().Length == 2, $"{i}：{home.Result()}\n{home.Log()}");
            }));
        }
        finally { Volatile.Write(ref done, true); await Task.WhenAll(noise); }
    }

    [Test("安裝檔：全新安裝、重裝都留著 data；換檔到一半斷電少了 Frostline.exe，重裝一次就好；別人的資料夾不動")]
    public static async Task Installs()
    {
        static async Task<int> Install(string folder)
        {
            using var process = Process.Start(new ProcessStartInfo(GoodSetup.Value, ["/quiet", "/norun", "/noshortcut", "/dir:" + folder]) { CreateNoWindow = true })!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        var fresh = Path.Combine(NewFolder(), "新 裝");
        Check.Equal(0, await Install(fresh));
        Check.True(File.ReadAllText(Path.Combine(fresh, "how.txt")) == "0.2.0" && File.Exists(Path.Combine(fresh, "Frostline.exe")));

        await using var home = new Home();
        Directory.CreateDirectory(home.In(".update/old"));
        File.Move(home.In("Frostline.exe"), home.In(".update/old/Frostline.exe")); // 斷電時就是這個樣子
        Check.Equal(0, await Install(home.Folder));
        Check.True(File.ReadAllText(home.In("how.txt")) == "0.2.0" && File.Exists(home.In("Frostline.exe")) && !Directory.Exists(home.In(".update")) && File.ReadAllText(home.In("data/matches.db")) == "紀錄");

        // 防毒剛好占著一個檔案：等它放開再換，不能因為這樣就裝不起來
        Task<int> waits;
        using (new FileStream(home.In("web/index.html"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            waits = Install(home.Folder);
            await Task.Delay(1500);
            Check.True(!waits.IsCompleted, "占著的時候要等");
        }
        Check.Equal(0, await waits, "放開之後要裝好");
        Check.True(File.Exists(home.In("Frostline.exe")) && !Directory.Exists(home.Folder + ".new") && !Directory.Exists(home.Folder + ".old"), "不留下暫存");

        var others = NewFolder();
        Directory.CreateDirectory(others);
        File.WriteAllText(Path.Combine(others, "作業.docx"), "重要");
        Check.Equal(1, await Install(others));
        Check.True(File.Exists(Path.Combine(others, "作業.docx")) && Directory.GetFileSystemEntries(others).Length == 1);
    }
}
