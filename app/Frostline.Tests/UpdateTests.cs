using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Frostline.App;
using Frostline.Configuration;
using Frostline.Update;

namespace Frostline.Tests;

/// <summary>霜線自己的更新：找新版、下載、核對、什麼時候可以換。發行頁是這台電腦上假的，不連外網。</summary>
public static partial class UpdateTests
{
    static readonly Version Mine = new(0, 1, 1);

    /// <summary>假的發行頁。照 GitHub 的樣子回答，也可以故意斷線、給錯檢查碼。</summary>
    sealed class FakeReleases : IDisposable
    {
        readonly HttpListener listener = new();
        public Uri Base { get; }
        public string? Tag = "v0.2.0";
        public byte[] Setup = RandomNumberGenerator.GetBytes(3_000_000);
        public string? Sums, Digest, Body = "## 改了什麼\n\n- **自動剪片**：打完自動剪好。\n- **小本子**\n";
        public int CutAfter = -1, Status = 200;
        public int Slow; // 前幾條下載的連線，送出 100 KB 之後變得很慢
        public TimeSpan Pace = TimeSpan.FromMilliseconds(10);
        public bool Resumable = true;
        public TaskCompletionSource? Hold; // 送出一半之後停在這裡等
        public readonly ConcurrentQueue<string> Asked = new();

        public FakeReleases()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Base = new($"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/");
            probe.Stop();
            listener.Prefixes.Add(Base.AbsoluteUri);
            listener.Start();
            _ = Task.Run(async () => { try { while (true) _ = AnswerAsync(await listener.GetContextAsync()); } catch (Exception) { } });
        }

        public string Sha => Convert.ToHexStringLower(SHA256.HashData(Setup));
        string Json => JsonSerializer.Serialize(new
        {
            tag_name = Tag, draft = false, prerelease = false, body = Body,
            assets = new object[]
            {
                new { name = "Frostline-Setup.exe", size = Setup.Length, digest = Digest, browser_download_url = $"{Base}{Tag}/Frostline-Setup.exe" },
                new { name = "SHA256SUMS.txt", size = 100, digest = (string?)null, browser_download_url = $"{Base}{Tag}/SHA256SUMS.txt" },
            },
        });

        async Task AnswerAsync(HttpListenerContext context)
        {
            var (ask, reply) = (context.Request, context.Response);
            var name = ask.Url!.Segments[^1];
            if (name != "latest" && !ask.Url.AbsolutePath.StartsWith("/files/")) { reply.Redirect($"{Base}files{ask.Url.AbsolutePath}"); reply.Close(); return; } // GitHub 的檔案都會轉到另一個位址
            Asked.Enqueue(name + (ask.Headers["Range"] is { } range ? $" {range}" : "") + (ask.Headers["If-None-Match"] is not null ? " 有變才給" : ""));
            try
            {
                reply.StatusCode = Status;
                if (Status != 200) { reply.Close(); return; }
                if (name == "latest")
                {
                    var tag = $"\"{Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(Json)))}\"";
                    reply.Headers["ETag"] = tag;
                    if (ask.Headers["If-None-Match"] == tag) { reply.StatusCode = 304; reply.Close(); return; }
                    reply.Close(Encoding.UTF8.GetBytes(Json), true);
                    return;
                }
                if (name == "SHA256SUMS.txt") { reply.Close(Encoding.UTF8.GetBytes(Sums ?? $"{new string('0', 64)}  Frostline-win-x64.zip\n{Sha}  Frostline-Setup.exe\n"), true); return; }
                var from = ask.Headers["Range"] is { } part ? int.Parse(part["bytes=".Length..^1]) : 0;
                if (from > 0) { reply.StatusCode = 206; reply.Headers["Content-Range"] = $"bytes {from}-{Setup.Length - 1}/{Setup.Length}"; }
                if (Resumable) reply.Headers["Accept-Ranges"] = "bytes";
                reply.ContentLength64 = Setup.Length - from;
                var slow = Interlocked.Decrement(ref Slow) >= 0;
                var stop = CutAfter >= 0 ? CutAfter : Setup.Length;
                for (int at = from, size; at < Setup.Length; at += size)
                {
                    size = slow && at > from ? 1_000 : 100_000;
                    if (size == 1_000) await Task.Delay(Pace);
                    if (at >= stop) { reply.Abort(); return; }
                    if (at >= Setup.Length / 2 && Hold is { } hold) await hold.Task;
                    await reply.OutputStream.WriteAsync(Setup.AsMemory(at, Math.Min(size, Setup.Length - at)));
                }
                reply.Close();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { } // 對方先斷了
        }

        public void Dispose() => listener.Close();
    }

    static string NewFolder() => Path.Combine(Paths.Data, "update-" + Guid.NewGuid().ToString("N")[..8]);
    static string Installer(string folder, string version = "0.2.0") => Path.Combine(folder, $"Frostline-Setup-{version}.exe");
    static string[] Files(string folder) => Directory.Exists(folder) ? [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order()] : [];
    static async Task<bool> RunAsync(Updater updater, bool asked = false) => await updater.AskAsync(asked) && await updater.FetchAsync(asked);
    static Task Until(Func<bool> ok, string what) => ClientTests.Wait(ok, what, 10);

    // ───────────── 讀發行頁 ─────────────

    [Test("更新：看懂 GitHub 真的回答：版本、大小、檢查碼、改了什麼")]
    public static void ReadsGitHub()
    {
        const string Files = "https://github.com/SerenityOuO/frostline/releases/download/";
        var text = Encoding.UTF8.GetString(Fixtures.Bytes("update/latest.json"));
        Release? Read(string from, string to) => Release.Read(JsonDocument.Parse(text.Replace(from, to)).RootElement, Files);
        var real = Check.NotNull(Read("霜線", "霜線"));
        Check.Equal((new Version(0, 1, 1), 80760832L, "f973732d967f111f363c95bfd3af429cb2d448aae841550c7ac2e9a5f516d556", Files + "v0.1.1/Frostline-Setup.exe", Files + "v0.1.1/SHA256SUMS.txt"), (real.Version, real.Size, real.Digest, real.Setup, real.Sums));
        Check.Equal("自動接受對戰|從 0.1.0 更新的人", string.Join('|', real.Changes.Select(c => c.Name)));
        Check.True(real.Changes[0].About!.StartsWith("預設從「開」改成「關」") && !real.Changes[0].About!.Contains('*'));
        foreach (var (from, to, why) in ((string, string, string)[])[
            ("\"draft\": false", "\"draft\": true", "草稿"), ("\"prerelease\": false", "\"prerelease\": true", "測試版"), ("\"tag_name\": \"v0.1.1\"", "\"tag_name\": \"nightly\"", "看不懂的版本"),
            ("\"name\": \"Frostline-Setup.exe\"", "\"name\": \"別的.exe\"", "安裝檔還沒傳上去"), ("\"name\": \"SHA256SUMS.txt\"", "\"name\": \"x\"", "沒有檢查碼"), ("https://github.com/SerenityOuO/frostline/releases/download/v0.1.1/Frostline-Setup.exe", "https://example.com/x.exe", "網址不在發行頁底下")])
            Check.True(Read(from, to) is null, why);
    }

    [Test("更新：改了什麼：粗體是名稱、後面是說明；去掉連結和符號，沒有那一段就是空的")]
    public static void ReadsNotes()
    {
        static string Show(string body) => string.Join('|', Release.Notes(body).Select(c => $"{c.Name}={c.About}"));
        Check.Equal("甲=說明 連結 code|乙=|只有一句=", Show("前言\n- 不算\n\n## 改了什麼\r\n\r\n- **甲**：說明 [連結](https://x.y/z) `code`\n* **乙**\n- 只有一句\n\n## 下載哪一個？\n- 不算"));
        Check.Equal("", Show("- **沒有標題**：不算"));
        Check.Equal(8, Release.Notes("## 改了什麼\n" + string.Concat(Enumerable.Repeat("- 一條\n", 20))).Count);
        Check.Equal(new string('a', 64), Release.Sum($"{new string('b', 64)}  x.zip\r\n{new string('A', 64)} *Frostline-Setup.exe\r\n", "Frostline-Setup.exe"));
        Check.True(Release.Sum("abc  Frostline-Setup.exe", "Frostline-Setup.exe") is null);
    }

    // ───────────── 下載 ─────────────

    [Test("更新：有新版就下載、核對，說準備好了；再問一次不會重抓。一樣新或比較舊就不動")]
    public static async Task Downloads()
    {
        using var web = new FakeReleases();
        var folder = NewFolder();
        using var updater = new Updater(Mine, folder, from: web.Base);
        var seen = new ConcurrentQueue<UpdateView>();
        updater.Changed += () => seen.Enqueue(updater.View);
        Check.True(await RunAsync(updater) && updater.Ready && updater.MayApply);
        Check.True(updater.View is { State: "ready", Version: "0.1.1", From: "0.1.1", To: "0.2.0", Changes: [{ Name: "自動剪片", About: "打完自動剪好。" }, { Name: "小本子", About: null }], Problem: null }, $"{updater.View}");
        Check.Equal("Frostline-Setup-0.2.0.exe update.json", string.Join(' ', Files(folder)));
        Check.True(File.ReadAllBytes(Installer(folder)).AsSpan().SequenceEqual(web.Setup));
        Check.True(seen.Any(v => v is { State: "downloading", To: "0.2.0" }) && seen.All(v => v.State != "checking"), "背景自己查的，不用說「檢查中」");
        Check.True(await RunAsync(updater));
        Check.Equal("latest SHA256SUMS.txt Frostline-Setup.exe latest 有變才給", string.Join(' ', web.Asked));
        Check.Equal(Installer(folder), await updater.TakeAsync());

        foreach (var tag in new[] { "v0.1.1", "v0.1.0", "v0.0.9" })
        {
            web.Tag = tag;
            using var same = new Updater(Mine, NewFolder(), from: web.Base);
            Check.True(await RunAsync(same) && !same.Ready && same.View is { State: "none", To: null }, tag);
        }
    }

    [Test("更新：檢查碼不對、兩份檢查碼不一樣、沒有附檢查碼，都不用，也不留檔案")]
    public static async Task WrongSum()
    {
        foreach (var (sums, digest) in ((string?, string?)[])[($"{new string('1', 64)}  Frostline-Setup.exe\n", null), (null, "sha256:" + new string('2', 64)), ("沒有這一行\n", null)])
        {
            using var web = new FakeReleases { Sums = sums, Digest = digest };
            var folder = NewFolder();
            using var updater = new Updater(Mine, folder, from: web.Base);
            await RunAsync(updater, asked: true);
            Check.True(!updater.Ready && await updater.TakeAsync() is null, "不可以拿去裝");
            Check.Equal("下載的檔案不對，這次先不更新", updater.View.Problem);
            Check.True(!Files(folder).Any(f => f.Contains("Setup")), string.Join(' ', Files(folder)));
        }
    }

    [Test("更新：下載到一半斷掉，下次從斷的地方接著；接到壞的就整個重抓")]
    public static async Task Resumes()
    {
        using var web = new FakeReleases { CutAfter = 1_000_000 };
        var folder = NewFolder();
        using var updater = new Updater(Mine, folder, from: web.Base);
        Check.True(!await RunAsync(updater) && !updater.Ready, "斷線不算好");
        var have = new FileInfo(Installer(folder) + ".part").Length;
        Check.True(have is > 0 and < 3_000_000, $"{have}");
        web.CutAfter = -1;
        Check.True(await RunAsync(updater) && updater.Ready);
        Check.Equal($"Frostline-Setup.exe bytes={have}-", web.Asked.Last());

        // 留下來的那一半是壞的：接完核對不過，自己從頭再抓一次
        var other = NewFolder();
        Directory.CreateDirectory(other);
        File.WriteAllBytes(Installer(other) + ".part", new byte[500_000]);
        using var again = new Updater(Mine, other, from: web.Base);
        Check.True(await RunAsync(again) && again.Ready);
        Check.Equal("Frostline-Setup.exe bytes=500000- Frostline-Setup.exe", string.Join(' ', web.Asked.TakeLast(2)));
        Check.True(File.ReadAllBytes(Installer(other)).AsSpan().SequenceEqual(web.Setup));
    }

    [Test("更新：防毒剛好占著下載到一半的檔案，等它放開再接著下載")]
    public static async Task WaitsForScanner()
    {
        using var web = new FakeReleases();
        var folder = NewFolder();
        Directory.CreateDirectory(folder);
        using var updater = new Updater(Mine, folder, from: web.Base);
        Task<bool> run;
        using (var scanner = new FileStream(Installer(folder) + ".part", FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            scanner.Write(web.Setup, 0, 500_000);
            scanner.Flush(true);
            run = RunAsync(updater);
            await Until(() => updater.View.State == "downloading", "開始接著下載");
            await Task.Delay(400);
            Check.True(!run.IsCompleted, "占著的時候要等，不能當成下載失敗");
        }
        Check.True(await run && updater.Ready, "放開之後接著下載完");
        Check.Equal("Frostline-Setup.exe bytes=500000-", web.Asked.Last());
        Check.True(File.ReadAllBytes(Installer(folder)).AsSpan().SequenceEqual(web.Setup));
    }

    [Test("更新：下載太慢或沒動靜就換一條連線接著下載；換了幾次都慢就不再換")]
    public static async Task Switches()
    {
        static async Task<string[]> Run(FakeReleases web)
        {
            var folder = NewFolder();
            using var updater = new Updater(Mine, folder, from: web.Base) { Watch = TimeSpan.FromMilliseconds(300) };
            double before = 0;
            var back = false;
            updater.Changed += () => { if (updater.View is { State: "downloading", Progress: var p }) { back |= p < before; before = p; } };
            Check.True(await RunAsync(updater) && updater.Ready);
            Check.True(File.ReadAllBytes(Installer(folder)).AsSpan().SequenceEqual(web.Setup), "接起來和原本一樣");
            Check.True(!back, "進度不會倒退");
            return [.. web.Asked.Where(a => a.StartsWith("Frostline-Setup.exe"))];
        }
        static int From(string ask) => ask.Contains('=') ? int.Parse(ask.Split('=')[1].TrimEnd('-')) : 0;

        using (var web = new FakeReleases { Slow = 2 })
        {
            var asked = await Run(web);
            Check.Equal(3, asked.Length, "慢了兩條，第三條下載完");
            Check.True(From(asked[0]) == 0 && From(asked[1]) >= 100_000 && From(asked[2]) >= From(asked[1]) + 100_000, string.Join(' ', asked));
        }
        using (var web = new FakeReleases { Slow = 1, Pace = TimeSpan.FromMinutes(5) }) Check.Equal(2, (await Run(web)).Length, "完全沒動靜也換");
        using (var web = new FakeReleases { Slow = 99, Setup = RandomNumberGenerator.GetBytes(600_000) }) Check.Equal(4, (await Run(web)).Length, "本來就慢：換三次就好好下載完");
        using (var web = new FakeReleases { Slow = 1, Resumable = false, Setup = RandomNumberGenerator.GetBytes(250_000) }) Check.Equal(1, (await Run(web)).Length, "不能接續就不換");
    }

    [Test("更新：進了選角馬上停止下載，之後都不連網；打完自己接著下載")]
    public static async Task StopsForGame()
    {
        using var web = new FakeReleases { Hold = new() };
        var folder = NewFolder();
        using var updater = new Updater(Mine, folder, from: web.Base) { First = TimeSpan.Zero };
        updater.Start();
        await Until(() => updater.View is { State: "downloading", Progress: > .4 }, "下載到一半");
        updater.Paused = true;
        await Until(() => updater.View is { State: "downloading", Progress: 0 }, "停下來，但記得還沒下載完");
        var asked = web.Asked.Count;
        web.Hold.SetResult();
        Check.True(!await RunAsync(updater, asked: true), "選角中按了也不連網");
        updater.Wake();
        await Task.Delay(300);
        Check.Equal(asked, web.Asked.Count, "選角和對局中送出的要求");
        Check.True(!updater.Ready);
        updater.Paused = false;
        await Until(() => updater.Ready, "打完接著下載");
        Check.True(web.Asked.Last().StartsWith("Frostline-Setup.exe bytes="), $"從停下來的地方接著：{web.Asked.Last()}");
    }

    [Test("更新：設定關掉就完全不連網，打開才去問")]
    public static async Task Off()
    {
        using var web = new FakeReleases();
        var on = false;
        using var updater = new Updater(Mine, NewFolder(), from: web.Base) { First = TimeSpan.Zero, Enabled = () => on };
        updater.Start();
        await Task.Delay(300);
        Check.Equal(0, web.Asked.Count);
        on = true;
        updater.Wake();
        await Until(() => updater.Ready, "打開之後");
    }

    [Test("更新：計量付費的網路不自己下載，使用者按了才下載")]
    public static async Task Metered()
    {
        using var web = new FakeReleases();
        using var updater = new Updater(Mine, NewFolder(), from: web.Base) { Metered = () => true };
        Check.True(await RunAsync(updater) && !updater.Ready && updater.View.State == "none");
        Check.Equal("latest", string.Join(' ', web.Asked));
        Check.True(await RunAsync(updater, asked: true) && updater.Ready);
    }

    [Test("更新：連不上時，自己按的會說；背景查的不吵")]
    public static async Task Offline()
    {
        using var web = new FakeReleases { Status = 503 };
        using var updater = new Updater(Mine, NewFolder(), from: web.Base);
        Check.True(!await RunAsync(updater) && updater.View is { State: "none", Problem: null });
        Check.True(!await RunAsync(updater, asked: true));
        Check.Equal("現在連不上 GitHub，晚點再試", updater.View.Problem);
        web.Status = 200;
        Check.True(await RunAsync(updater) && updater.Ready && updater.View.Problem is null);
    }

    [Test("更新：重開後要先問過還是最新的才能裝；那一版收回了、換了更新的，手上的就不用")]
    public static async Task Withdrawn()
    {
        using var web = new FakeReleases();
        var folder = NewFolder();
        using (var first = new Updater(Mine, folder, from: web.Base)) Check.True(await RunAsync(first) && first.Ready);
        using (var later = new Updater(Mine, folder, from: web.Base))
        {
            Check.True(!later.Ready && later.View.State == "none", "剛打開，還沒問過");
            Check.True(await RunAsync(later) && later.Ready, "問過了，檔案還在，不用重抓");
            Check.Equal(1, web.Asked.Count(a => a.StartsWith("Frostline-Setup")));
            (web.Tag, web.Setup) = ("v0.3.0", RandomNumberGenerator.GetBytes(200_000));
            Check.True(await RunAsync(later) && later.Ready && later.View.To == "0.3.0");
            Check.Equal("Frostline-Setup-0.3.0.exe update.json", string.Join(' ', Files(folder)), "舊的安裝檔清掉");
            web.Tag = "v0.1.1";
            Check.True(await RunAsync(later) && !later.Ready && later.View is { State: "none", To: null }, "收回了");
            Check.Equal("update.json", string.Join(' ', Files(folder)));
        }
    }

    [Test("更新：下載好的檔案被改過就不裝，重新下載")]
    public static async Task Tampered()
    {
        using var web = new FakeReleases();
        var folder = NewFolder();
        using var updater = new Updater(Mine, folder, from: web.Base);
        await RunAsync(updater);
        var bytes = File.ReadAllBytes(Installer(folder));
        bytes[^1] ^= 1;
        File.WriteAllBytes(Installer(folder), bytes);
        Check.True(await updater.TakeAsync() is null && !updater.Ready);
        Check.True(await updater.TakeAsync() is { } file && File.ReadAllBytes(file).AsSpan().SequenceEqual(web.Setup), "再按一次就抓新的");
    }

    // ───────────── 換完之後 ─────────────

    static void Result(string folder, string from, string to, bool ok, bool asked = false, string? problem = null, bool again = false) =>
        File.WriteAllText(Path.Combine(folder, "result.json"), JsonSerializer.Serialize(new { ok, from, to, asked, problem, again }));

    [Test("更新：自動換好的說一次「已更新」，看過就不再提；自己按的不用再說")]
    public static async Task Arrives()
    {
        using var web = new FakeReleases();
        foreach (var asked in new[] { false, true })
        {
            var folder = NewFolder();
            using (var old = new Updater(Mine, folder, from: web.Base)) { await RunAsync(old); old.Trying(); }
            Result(folder, "0.1.1", "0.2.0", ok: true, asked);
            using (var fresh = new Updater(new(0, 2, 0), folder, from: web.Base))
            {
                Check.Equal((Mine, new Version(0, 2, 0), true), fresh.Arrived);
                Check.True(fresh.View is { Version: "0.2.0", To: var to } && fresh.View.State == (asked ? "none" : "done") && to == (asked ? null : "0.2.0"), $"{fresh.View}");
                if (!asked) Check.True(fresh.View is { From: "0.1.1", Changes: [{ Name: "自動剪片" }, _] }, "要看得到改了什麼");
                Check.True(fresh.Clean() && !File.Exists(Installer(folder)) && !File.Exists(Path.Combine(folder, "result.json")), "安裝檔和結果都清掉");
            }
            using (var next = new Updater(new(0, 2, 0), folder, from: web.Base))
            {
                Check.True(next.Arrived is null && next.View.State == (asked ? "none" : "done"), "還沒看過，重開也還在");
                next.Look();
                Check.Equal("none", next.View.State);
            }
            using var last = new Updater(new(0, 2, 0), folder, from: web.Base);
            Check.Equal("none", last.View.State, "看過就不再提");
        }
    }

    [Test("更新：自動換失敗先不吵、隔半天再試，三次都不行才說；自己按的、新版打不開的馬上說")]
    public static async Task Fails()
    {
        using var web = new FakeReleases();
        async Task<Updater> After(string folder, int tries, bool asked, bool again)
        {
            for (var i = 0; i < tries; i++)
            {
                using (var updater = new Updater(Mine, folder, from: web.Base)) { await RunAsync(updater); updater.Trying(); }
                Result(folder, "0.1.1", "0.2.0", ok: false, asked, "有檔案正被別的程式用著", again);
                if (i < tries - 1) using (new Updater(Mine, folder, from: web.Base)) { }
            }
            var now = new Updater(Mine, folder, from: web.Base);
            return now;
        }
        using (var quiet = await After(NewFolder(), 1, asked: false, again: true))
        {
            Check.True(quiet.View.State == "none" && await RunAsync(quiet) && quiet.View.State == "ready" && quiet.Ready && !quiet.MayApply, "不吵，也不會馬上又試");
        }
        foreach (var (tries, asked, again) in ((int, bool, bool)[])[(3, false, true), (1, true, true), (1, false, false)])
        {
            var folder = NewFolder();
            using var told = await After(folder, tries, asked, again);
            Check.True(told.View is { State: "failed", From: "0.1.1", To: "0.2.0", Seen: false }, $"{tries} {asked} {again}：{told.View}");
            Check.Equal("有檔案正被別的程式用著。現在還是 0.1.1，設定和紀錄都在。", told.View.Problem);
            await RunAsync(told);
            Check.True(!told.MayApply && told.View.State == "failed", "不會自己一直試");
            told.Look();
            Check.True(told.View is { State: "failed", Seen: true }, "看過就不掛在標題列，設定頁還是能再試");
            Check.True(await told.TakeAsync() is not null, "再試一次");
            told.Trying();
            Check.True(told.View.State == "ready");
            (web.Tag, var before) = ("v0.2.1", web.Tag);
            Check.True(await RunAsync(told) && told.MayApply && told.View.To == "0.2.1", "出了更新的版本就重新來過");
            web.Tag = before;
        }
    }

    [Test("更新：新版還沒確定開得起來之前不動紀錄；換回舊版後知道試過了，不會一直重複換")]
    public static async Task Unproven()
    {
        using var web = new FakeReleases();
        var folder = NewFolder();
        using (var old = new Updater(Mine, folder, from: web.Base)) { await RunAsync(old); old.Trying(); }
        Result(folder, "0.1.1", "0.2.0", ok: true);
        string Look() => string.Join('|', Files(folder)) + File.ReadAllText(Path.Combine(folder, "update.json")) + File.ReadAllText(Path.Combine(folder, "result.json"));
        var before = Look();
        using (var broken = new Updater(new(0, 2, 0), folder, from: web.Base, unproven: true))
        {
            Check.True(broken.Arrived is { Ok: true } && broken.View.State == "done" && await RunAsync(broken));
            broken.Clean();
            Check.Equal(before, Look(), "還沒確定，不可以動");
        }
        Result(folder, "0.1.1", "0.2.0", ok: false, problem: "新版打不開"); // 換檔程式把舊版換回來了
        using (var back = new Updater(Mine, folder, from: web.Base, unproven: true))
        {
            back.Settle();
            Check.True(back.View is { State: "failed", To: "0.2.0" } && await RunAsync(back) && !back.MayApply && !File.Exists(Path.Combine(folder, "result.json")), $"{back.View}");
        }
        File.Delete(Path.Combine(folder, "update.json"));
        Result(folder, "0.1.1", "0.2.0", ok: false, problem: "新版打不開");
        using var lost = new Updater(Mine, folder, from: web.Base);
        Check.True(await RunAsync(lost) && !lost.Ready && lost.View.State == "none", "連紀錄都不見了，也不可以一直重複換");
    }

    [Test("更新：換好之後版本對不上，不會一直重複換；安裝檔中途被關掉也不會馬上又試")]
    public static async Task NoLoop()
    {
        using var web = new FakeReleases();
        var folder = NewFolder();
        using (var old = new Updater(Mine, folder, from: web.Base)) { await RunAsync(old); old.Trying(); }
        using (var gone = new Updater(Mine, folder, from: web.Base)) Check.True(await RunAsync(gone) && gone.Ready && !gone.MayApply, "沒留下結果：先等一等");
        Result(folder, "0.1.1", "0.2.0", ok: true);
        using var wrong = new Updater(Mine, folder, from: web.Base); // 標籤寫 0.2.0，裡面其實還是 0.1.1
        Check.True(await RunAsync(wrong) && !wrong.Ready && wrong.View is { State: "none", To: null });
        web.Tag = "v0.2.1";
        Check.True(await RunAsync(wrong) && wrong.MayApply, "真的有更新的版本就照常");
    }

    [Test("更新：每個新版只通知一次；記錄檔壞掉就當作沒記過")]
    public static async Task TellsOnce()
    {
        using var web = new FakeReleases();
        var folder = NewFolder();
        using (var updater = new Updater(Mine, folder, from: web.Base))
        {
            Check.True(!updater.Tell(), "還沒下載好");
            await RunAsync(updater);
            Check.True(updater.Tell() && !updater.Tell());
        }
        using (var later = new Updater(Mine, folder, from: web.Base)) { await RunAsync(later); Check.True(later.Ready && !later.Tell(), "重開也不再說"); }
        foreach (var bad in new[] { "", "{", "[]", "{\"release\":3}", "null" })
        {
            File.WriteAllText(Path.Combine(folder, "update.json"), bad);
            File.WriteAllText(Path.Combine(folder, "result.json"), bad);
            using var updater = new Updater(Mine, folder, from: web.Base);
            Check.True(updater.View.State == "none" && await RunAsync(updater) && updater.Ready, bad);
        }
    }

    // ───────────── 什麼時候換、給網頁的介面 ─────────────

    [Test("更新：只在沒在打、沒直播、沒人在用的時候自己換")]
    public static void Moments()
    {
        static bool Good(GamePhase phase = GamePhase.Offline, string? busy = null, bool visible = false, int hidden = 0, int away = 0, bool full = false) =>
            AppHost.GoodMoment(phase, busy, visible, TimeSpan.FromSeconds(hidden), TimeSpan.FromSeconds(away), full, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5));
        Check.True(Good(hidden: 60) && Good(GamePhase.Idle, hidden: 60) && !Good(hidden: 59), "視窗收著");
        Check.True(Good(visible: true, away: 300) && !Good(visible: true, hidden: 999, away: 299), "視窗開著");
        Check.True(AppHost.InSight(true, System.Windows.WindowState.Normal) && AppHost.InSight(true, System.Windows.WindowState.Maximized)
            && !AppHost.InSight(true, System.Windows.WindowState.Minimized) && !AppHost.InSight(false, System.Windows.WindowState.Normal), "縮在工作列上和收起來一樣");
        foreach (var phase in Enum.GetValues<GamePhase>().Except([GamePhase.Offline, GamePhase.Idle])) Check.True(!Good(phase, hidden: 999, away: 999), $"{phase}");
        Check.True(!Good(hidden: 999, full: true), "別的程式佔滿螢幕");
        foreach (var busy in new[] { "live", "clips", "join" }) Check.True(!Good(busy: busy, hidden: 999) && !Good(GamePhase.Idle, busy, visible: true, away: 999), busy);
    }

    [Test("更新的介面：開發版不更新；查詢、看過、不能換時的回答都對")]
    public static async Task Route()
    {
        var store = new SettingsStore(Path.Combine(NewFolder(), "settings.json"));
        Check.Equal("auto", store.Current.Updates, "使用者決定預設全自動");
        store.Patch(JsonDocument.Parse("""{"updates":"ask"}""").RootElement);
        store.Patch(JsonDocument.Parse("""{"updates":"亂寫"}""").RootElement);
        Check.Equal("ask", store.Current.Updates);

        async Task<(int Status, JsonElement Json)> Ask(Updating updates, string path, string method = "GET", string body = "{}")
        {
            var bridge = new ApiBridge(Fixtures.Root, store, null!, null!, new(null!, null!, null!, null!, Updates: updates));
            var reply = await bridge.HandleAsync(method, new Uri("https://frostline.local/api/" + path), Encoding.UTF8.GetBytes(body));
            return (reply.Status, JsonDocument.Parse(reply.Body).RootElement);
        }
        Check.True(!Updating.Released, "測試和從原始碼建的都不是發行版");
        using var dev = Updating.Create(store, []);
        Check.True(dev.Updater is null && (await Ask(dev, "update")).Json.GetProperty("state").GetString() == "dev");
        Check.Equal("dev", (await Ask(dev, "update/check", "POST")).Json.GetProperty("state").GetString());

        using var web = new FakeReleases();
        using var updates = new Updating(Mine, new Updater(Mine, NewFolder(), from: web.Base));
        Check.Equal(405, (await Ask(updates, "update/check")).Status);
        Check.Equal(404, (await Ask(updates, "update/x")).Status);
        await Ask(updates, "update/check", "POST");
        await Until(() => updates.Updater!.Ready, "按了檢查更新，有新版就自己下載");
        updates.Busy = "game";
        updates.ShowNext();
        updates.Arriving = new("0.1.0", "0.1.1", true);
        var now = (await Ask(updates, "update")).Json;
        Check.Equal("""{"state":"ready","version":"0.1.1","from":"0.1.1","to":"0.2.0","progress":0,"changes":[{"name":"自動剪片","about":"打完自動剪好。"},{"name":"小本子","about":null}],"problem":null,"seen":false,"busy":"game","show":true,"arriving":{"from":"0.1.0","to":"0.1.1","ok":true}}""", now.GetRawText());
        Check.True(!(await Ask(updates, "update")).Json.GetProperty("show").GetBoolean(), "只叫它打開一次");
        Check.Equal(409, (await Ask(updates, "update/apply", "POST", """{"x":1,"y":2,"width":3,"asked":true}""")).Status, "沒有人接手");
        UpdateLine? line = null;
        updates.HandOver = l => { line = l; return Task.FromResult(true); };
        Check.Equal(400, (await Ask(updates, "update/apply", "POST", "null")).Status);
        Check.Equal(200, (await Ask(updates, "update/apply", "POST", """{"x":48.5,"y":240,"width":364,"asked":true}""")).Status);
        Check.Equal(new UpdateLine(48.5, 240, 364, true), line);
    }

    [Test("更新：測試用的發行頁只能在這台電腦上；計量網路、離開多久這些問得到")]
    public static void Guards()
    {
        foreach (var bad in new[] { "http://example.com/", "https://127.0.0.1/", "http://127.0.0.1.evil.com/" })
        {
            var refused = false;
            try { new Updater(Mine, NewFolder(), from: new(bad)).Dispose(); } catch (ArgumentException) { refused = true; }
            Check.True(refused, bad);
        }
        _ = Native.Metered();
        _ = Native.FullScreen();
        Check.True(Native.Away() >= TimeSpan.Zero && Native.Away() < TimeSpan.FromDays(60));
    }
}
