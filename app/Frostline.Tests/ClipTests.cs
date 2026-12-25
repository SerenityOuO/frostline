// 自動剪片在霜線這一端：設定、給影片頁的介面、換資料夾、和背景行程說話。真的錄和剪在 Frostline.Clips.Tests。
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Frostline.App;
using Frostline.Clips;
using Frostline.Configuration;

namespace Frostline.Tests;

public static class ClipTests
{
    static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;
    static string NewFolder() => Directory.CreateDirectory(Path.Combine(Paths.Data, "clips-" + Guid.NewGuid().ToString("N")[..8])).FullName;
    static SettingsStore NewSettings(params string[] folders)
    {
        var store = new SettingsStore(Path.Combine(NewFolder(), "settings.json"));
        store.Update(s => s with { ClipFolders = folders });
        return store;
    }

    static Clip Put(string folder, int minute, string label = "雙殺", int film = 10)
    {
        Directory.CreateDirectory(Path.Combine(folder, "資料"));
        var clip = new Clip { Champion = "Ryze", ChampionName = "雷茲", Label = label, Streak = 2, At = new(2026, 12, 24, 20, minute, 0), Length = 14.5, Kills = [new(8, "Garen")], Match = "這一場", Folder = folder, Name = $"2026-12-24_20{minute:00}_雷茲_{label}" };
        foreach (var file in (string[])[clip.Wide, clip.Tall]) File.WriteAllBytes(file, [.. Enumerable.Range(0, film).Select(i => (byte)i)]);
        foreach (var file in (string[])[clip.Poster, clip.Strip]) File.WriteAllBytes(file, [1, 2, 3]);
        Library.Save(clip);
        return clip;
    }

    [Test("剪片設定：預設關著；不對的值不理它，內容一樣不算有變，重開後還在")]
    public static void Settings()
    {
        var file = Path.Combine(NewFolder(), "settings.json");
        var store = new SettingsStore(file);
        Check.True(store.Current is { Clips: false, ClipMic: false, ClipHeight: 1080, ClipLimit: 20, ClipStreak: 2, ClipFolders: [], ClipSounds: ["League of Legends"] });
        var changed = 0;
        store.Changed += (_, _) => changed++;
        foreach (var bad in new[] { """{"clips":"on"}""", """{"clipHeight":720}""", """{"clipStreak":0}""", """{"clipStreak":6}""", """{"clipStreak":"3"}""", """{"clipStreak":2}""", """{"clipHeight":"1440"}""", """{"clipHeight":1440.5}""", """{"clipLimit":-1}""", """{"clipLimit":30}""", """{"clipFolders":["影片"]}""", """{"clipFolders":"D:\\影片"}""", """{"clipSounds":[""]}""", """{"clipSounds":["League of Legends"]}""", """{"clipFolders":[]}""" })
            store.Patch(Parse(bad));
        Check.Equal(0, changed, "不對的內容和一樣的內容都不應該通知");
        store.Patch(Parse("""{"clips":true,"clipMic":true,"clipHeight":2160,"clipLimit":0,"clipStreak":3,"clipFolders":["D:\\影片","E:\\舊的"],"clipSounds":["Discord"]}"""));
        Check.Equal(1, changed);
        Check.True(new SettingsStore(file).Current is { Clips: true, ClipMic: true, ClipHeight: 2160, ClipLimit: 0, ClipStreak: 3, ClipFolders: [@"D:\影片", @"E:\舊的"], ClipSounds: ["Discord"] });
    }

    [Test("影片介面：清單、收藏、刪除和還原、影片一段一段給；不對的要求都擋掉；關掉霜線才真的丟")]
    public static void Route()
    {
        var (folder, binned) = (NewFolder(), new List<string>());
        var (recycle, store) = (Library.Recycle, NewSettings(folder));
        Library.Recycle = file => { binned.Add(Path.GetFileName(file)); File.Delete(file); };
        try
        {
            var clips = new Clipping(store);
            var bridge = new ApiBridge(Fixtures.Root, store, null!, null!, new(null!, null!, null!, null!, Clips: clips));
            ApiReply Ask(string path, string method = "GET", string body = "", string? range = null) =>
                bridge.HandleAsync(method, new Uri("https://frostline.local/api/" + path), Encoding.UTF8.GetBytes(body), range).GetAwaiter().GetResult();
            JsonElement List() => Parse(Encoding.UTF8.GetString(Ask("clips").Body));

            Check.Equal(0, List().GetProperty("clips").GetArrayLength(), "還沒有影片");
            var (old, last) = (Put(folder, 1), Put(folder, 2, "四殺", film: (4 << 20) + 100));
            var now = List();
            Check.Equal(folder, now.GetProperty("folder").GetString()!);
            Check.Equal(JsonValueKind.Null, now.GetProperty("problem").ValueKind);
            var first = now.GetProperty("clips")[0];
            Check.Equal($"{last.Name} Ryze 雷茲 四殺 2 14.5 False True True 8 Garen", string.Join(' ', ((string[])["id", "champion", "name", "label", "streak", "length", "star", "wide", "tall"]).Select(n => first.GetProperty(n).ToString()).Append(first.GetProperty("kills")[0].GetProperty("at").ToString()).Append(first.GetProperty("kills")[0].GetProperty("champion").ToString())));
            Check.Equal(old.Name, now.GetProperty("clips")[1].GetProperty("id").GetString()!, "新的在前面");

            string Url(Clip clip, string what) => $"clips/{Uri.EscapeDataString(clip.Name)}/{what}?v=1";
            string Part(Clip clip, string? range) { var r = Ask(Url(clip, "wide"), range: range); return $"{r.Status} {r.Body.Length} {r.Part} {(r.Body.Length > 0 ? r.Body[0] : null)}"; }
            Check.Equal("200 10  0", Part(old, null));
            Check.Equal("206 10 bytes 0-9/10 0", Part(old, "bytes=0-"));
            Check.Equal("206 3 bytes 4-6/10 4", Part(old, "bytes=4-6"));
            Check.Equal("206 6 bytes 4-9/10 4", Part(old, "bytes=4-999"));
            Check.Equal("206 3 bytes 7-9/10 7", Part(old, "bytes=-3"));
            Check.Equal("416 0 bytes */10 ", Part(old, "bytes=10-"));
            Check.Equal("206 4194304 bytes 0-4194303/4194404 0", Part(last, "bytes=0-"), "一次最多 4 MB");
            Check.Equal("206 100 bytes 4194304-4194403/4194404 0", Part(last, "bytes=4194304-"));
            var film = Ask(Url(old, "tall"), range: "bytes=0-");
            Check.True(film.Headers.Contains("Content-Type: video/mp4") && film.Headers.Contains("Accept-Ranges: bytes") && film.Headers.Contains("Cache-Control: no-store") && film.Reason == "Partial Content", film.Headers);
            Check.Equal("200 3 image/jpeg", Ask(Url(old, "poster")) is var p ? $"{p.Status} {p.Body.Length} {p.ContentType}" : "");
            foreach (var bad in new[] { Url(old, "exe"), "clips/沒有這支/wide", "clips/..%2F..%2Fsettings/wide", $"clips/{Uri.EscapeDataString("..\\資料\\" + old.Name)}/wide", "clips/nothing" }) Check.Equal(404, Ask(bad).Status, bad);

            Check.Equal(405, Ask("clips/star").Status);
            foreach (var bad in new[] { "", "[]", "{}", """{"name":3}""" }) Check.Equal(400, Ask("clips/star", "POST", bad).Status, bad);
            Check.Equal(200, Ask("clips/star", "POST", JsonSerializer.Serialize(new { name = old.Name, on = true })).Status);
            Check.True(Library.Find([folder], old.Name)!.Star && List().GetProperty("clips")[1].GetProperty("star").GetBoolean(), "收藏要記住");
            Check.Equal(404, Ask("clips/trim", "POST", """{"name":"沒有這支","from":0,"to":5}""").Status);
            int Post(string what, params string[] names) => Ask("clips/" + what, "POST", JsonSerializer.Serialize(new { names })).Status;
            int Left() => List().GetProperty("clips").GetArrayLength();
            Check.Equal(200, Post("delete", old.Name, "沒有這支", "..\\x"));
            Check.Equal((1, 0), (Left(), binned.Count), "清單上沒有了，但還沒進資源回收筒");
            var told = 0;
            clips.Changed += () => told++;
            Check.Equal((200, 2, 1), (Post("restore", old.Name), Left(), told), "還原，並且說一聲，換到別頁按的也看得到");
            Check.True(Library.Find([folder], old.Name)!.Star, "收藏也還在");
            Check.Equal(200, Post("restore", old.Name), "已經在的再還原一次也沒事");
            foreach (var bad in new[] { "沒有這支", "..\\x" }) Check.Equal(404, Post("restore", bad), bad);
            foreach (var bad in new[] { "", "{}", """{"names":"一"}""" }) Check.Equal(400, Ask("clips/restore", "POST", bad).Status, bad);
            foreach (var only in new[] { "clips/restore", "clips/tool" }) Check.Equal(405, Ask(only).Status, only);
            Check.Equal(405, Ask("clips", "DELETE").Status);

            using (File.Open(last.Tall, FileMode.Open, FileAccess.Read, FileShare.Read)) Check.Equal((500, 1), (Post("delete", last.Name, old.Name), Left()), "一支正被別的程式用著：它留下來，另一支照刪");
            Check.Equal(last.Name, List().GetProperty("clips")[0].GetProperty("id").GetString()!);
            clips.Dispose();
            Check.Equal($"{Path.GetFileName(old.Tall)} {Path.GetFileName(old.Wide)}", string.Join(' ', binned.Order()), "關掉霜線時才進資源回收筒");

            Library.SetAside(last); // 當作刪掉之後還沒丟，電腦就關機了
            using var next = new Clipping(store);
            Check.Equal(2, binned.Count);
            next.Start();
            Check.Equal(4, binned.Count, "下次打開時丟掉");
        }
        finally { Library.Recycle = recycle; }
    }

    [Test("接成一支的介面：不對的擋掉並講原因，對局中不接，清單帶著場次和合輯的英雄")]
    public static void Join()
    {
        var folder = NewFolder();
        var store = NewSettings(folder);
        using var clips = new Clipping(store);
        var bridge = new ApiBridge(Fixtures.Root, store, null!, null!, new(null!, null!, null!, null!, Clips: clips));
        (int Status, string Text) Ask(string path, string method = "GET", string body = "")
        {
            var r = bridge.HandleAsync(method, new Uri("https://frostline.local/api/" + path), Encoding.UTF8.GetBytes(body)).GetAwaiter().GetResult();
            return (r.Status, Encoding.UTF8.GetString(r.Body));
        }
        var (a, b) = (Put(folder, 1), Put(folder, 2));
        Library.Save(b with { Parts = ["Ryze", "Fizz"], Match = "" });
        var list = Parse(Ask("clips").Text);
        Check.Equal(JsonValueKind.Null, list.GetProperty("joining").ValueKind);
        Check.Equal("Ryze Fizz／；／這一場", string.Join('；', list.GetProperty("clips").EnumerateArray().Select(c => $"{string.Join(' ', c.GetProperty("parts").EnumerateArray().Select(p => p.GetString()))}／{c.GetProperty("match").GetString()}")));

        string Body(string? song, params string[] names) => JsonSerializer.Serialize(new { names, cuts = new[] { "melt" }, song });
        Check.Equal(405, Ask("clips/join").Status);
        foreach (var bad in new[] { "", "{}", """{"names":["一"]}""" }) Check.Equal(400, Ask("clips/join", "POST", bad).Status, bad);
        void Refused(string body, string why) { var (status, text) = Ask("clips/join", "POST", body); Check.Equal(500, status); Check.True(Parse(text).GetProperty("error").GetString()!.Contains(why), text); }
        Refused(Body(null, a.Name, "沒有這支"), "已經不在了");
        Refused(Body(@"..\別的.mp3", a.Name, b.Name), "這首歌");
        clips.Playing = true;
        Refused(Body(null, a.Name, b.Name), "打完再匯出");
        Check.True(clips.Joining is null);
        Check.Equal(200, Ask("clips/unjoin", "POST", "{}").Status, "沒有在接也可以按取消");
    }

    [Test("音樂：收進來、同一首不收兩次、同名的加數字、下載好的自動收，放歌一段一段給")]
    public static void Tunes()
    {
        var (first, second, elsewhere, downloads) = (NewFolder(), NewFolder(), NewFolder(), NewFolder());
        var store = NewSettings(first, second);
        using var clips = new Clipping(store);
        var bridge = new ApiBridge(Fixtures.Root, store, null!, null!, new(null!, null!, null!, null!, Clips: clips));
        ApiReply Ask(string path, string? range = null) => bridge.HandleAsync("GET", new Uri("https://frostline.local/api/" + path), [], range).GetAwaiter().GetResult();
        string Names() => string.Join('|', Parse(Encoding.UTF8.GetString(Ask("songs").Body)).EnumerateArray().Select(s => s.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        string Write(string folder, string name, int size) { var path = Path.Combine(folder, name); File.WriteAllBytes(path, new byte[size]); return path; }

        Check.Equal("", Names());
        var tune = Write(elsewhere, "Aa.mp3", 50);
        Check.Equal("Aa.mp3", clips.AddSongAsync(tune).GetAwaiter().GetResult());
        Check.Equal("Aa.mp3", clips.AddSongAsync(tune).GetAwaiter().GetResult(), "同一首選兩次");
        Write(elsewhere, "Aa.mp3", 80);
        Check.Equal("Aa 2.mp3", clips.AddSongAsync(tune).GetAwaiter().GetResult(), "同名不同首");
        Check.True(File.Exists(tune), "原本的檔案不動");
        var before = Directory.CreateDirectory(Path.Combine(second, "音樂")).FullName;
        Write(before, "以前的.flac", 9);
        Write(before, "封面.jpg", 9);
        Check.Equal("Aa|Aa 2|以前的", Names(), "以前那個資料夾的也找得到，不是歌的不列");
        Check.True(Ask($"songs/{Uri.EscapeDataString("以前的.flac")}", "bytes=2-") is { Status: 206, ContentType: "audio/flac", Body.Length: 7, Cache: "no-store" });
        foreach (var bad in new[] { "songs/nothing.mp3", $"songs/{Uri.EscapeDataString(@"..\settings.json")}" }) Check.Equal(404, Ask(bad).Status, bad);

        var arrived = new List<string>();
        clips.Songs.Arrived += file => { lock (arrived) arrived.Add(Path.GetFileName(file)); };
        clips.Songs.Follow(downloads);
        Write(downloads, "報告.pdf", 5);
        File.Move(Write(downloads, "官方歌.mp3.crdownload", 5), Path.Combine(downloads, "官方歌.mp3")); // 瀏覽器下載完才改成真正的名字
        using (var slow = File.Create(Path.Combine(downloads, "慢慢寫的.wav")))
        {
            slow.WriteByte(1);
            slow.Flush();
            Thread.Sleep(300);
            lock (arrived) Check.True(!arrived.Contains("慢慢寫的.wav"), "還在寫就收了");
        }
        Until(() => { lock (arrived) return arrived.Distinct().Count() >= 2; }, "下載好的歌沒有收到");
        lock (arrived) Check.Equal("官方歌.mp3 慢慢寫的.wav", string.Join(' ', arrived.Distinct().Order(StringComparer.Ordinal)));
    }

    [Test("換資料夾：空的直接用，裡面有別人東西的就在裡面開一個；以前的影片還找得到，不能存的地方不換")]
    public static void Move()
    {
        var (first, empty, messy) = (NewFolder(), NewFolder(), NewFolder());
        File.WriteAllText(Path.Combine(messy, "報告.docx"), "別人的");
        Put(first, 1);
        var store = NewSettings(first);
        using var clips = new Clipping(store);
        string Now() => string.Join('|', store.Current.ClipFolders.Select(f => f.Replace(first, "一").Replace(empty, "空").Replace(messy, "亂")));
        Check.True(clips.Move(empty));
        Check.Equal("空|一", Now());
        Check.Equal(0, Directory.GetFileSystemEntries(empty).Length, "試寫的檔案要收掉");
        Check.True(clips.Move(messy));
        Check.Equal(@"亂\霜線剪片|一", Now(), "沒放過影片的就不用記了");
        Put(clips.Folder, 2);
        Check.True(clips.Move(first));
        Check.Equal(@"一|亂\霜線剪片", Now(), "選回以前的，不用再開一層");
        Check.Equal(2, clips.List().Count);
        Check.True(!clips.Move(Path.Combine(first, "沒有這個資料夾")));
        Check.Equal(@"一|亂\霜線剪片", Now());

        using var untouched = new Clipping(NewSettings());
        Check.Equal(Wishes.DefaultFolder, untouched.Folder, "沒選過就用預設的");
    }

    [Test("錄誰的聲音：遊戲和 Discord 固定在前面，勾過的跟著，開著的其他程式另外列")]
    public static void Sounds()
    {
        var store = NewSettings();
        store.Patch(Parse("""{"clipSounds":["Spotify","discord"]}"""));
        using var clips = new Clipping(store);
        var (usual, others) = clips.Sounds();
        Check.Equal("LOL 遊戲、Discord、Spotify", string.Join('、', usual.Select(s => s.Label)));
        Check.True(others.All(o => usual.All(u => !u.Name.Equals(o.Name, StringComparison.OrdinalIgnoreCase))) && others.DistinctBy(o => o.Name).Count() == others.Count, "同一個程式只列一次");
    }

    static void Until(Func<bool> ok, string why, int milliseconds = 8000)
    {
        for (var clock = Stopwatch.StartNew(); !ok(); Thread.Sleep(20)) Check.True(clock.ElapsedMilliseconds < milliseconds, why);
    }

    [Test("和剪片行程說話：打開時和每次改設定都送一份，聽得懂它說的每一種話，關掉時它要跟著結束")]
    public static void Talk()
    {
        var heard = Path.Combine(NewFolder(), "聽到的.txt");
        // 假的剪片行程：先說兩句，再把聽到的都寫下來
        using var recorder = new ClipRecorder($"/d /c echo +& echo *& echo !broken& echo hello& findstr \"^\" > \"{heard}\"") { Program = Path.Combine(Environment.SystemDirectory, "cmd.exe") };
        var (changed, problems, turns) = (0, new List<string?>(), 0);
        recorder.Turned += () => turns++;
        recorder.Changed += () => changed++;
        recorder.Problem += why => { lock (problems) problems.Add(why); };
        var wishes = new Wishes([NewFolder()], ["League of Legends"], On: false);
        recorder.Follow(wishes);
        Check.Equal(0, recorder.ProcessId, "關著、也沒有沒剪完的，就不用打開");
        recorder.Follow(wishes with { On = true });
        Until(() => problems.Count > 0, "沒有聽到問題");
        Check.True(recorder.Working && turns == 1, "它說開始剪了");
        recorder.Follow(wishes with { On = true, Height = 1440 });
        var child = Process.GetProcessById(recorder.ProcessId);
        recorder.Dispose();
        Check.True(child.WaitForExit(3000), "霜線結束了，它也要結束");
        Check.Equal((1, "broken"), (changed, string.Join('、', problems)));
        var sent = File.ReadAllLines(heard).Select(l => JsonSerializer.Deserialize<Wishes>(l)!).ToList();
        Check.Equal("1080 1440", string.Join(' ', sent.Select(w => w.Height)));
        Check.True(sent.All(w => w.On && w.Folders.SequenceEqual(wishes.Folders)), "內容要一樣");
        recorder.Follow(wishes with { On = true });
        Check.Equal(0, recorder.ProcessId, "結束之後不再打開");
    }

    [Test("剪片行程說剪完了、或自己停了，都不再擋住更新")]
    public static void Rests()
    {
        foreach (var (says, why) in ((string, string)[])[("echo *& echo .& findstr x", "剪完了"), ("echo *& exit 1", "當掉了")])
        {
            using var recorder = new ClipRecorder($"/d /c {says}") { Program = Path.Combine(Environment.SystemDirectory, "cmd.exe") };
            var turns = new List<bool>();
            recorder.Turned += () => { lock (turns) turns.Add(recorder.Working); };
            recorder.Follow(new Wishes([NewFolder()], [], On: true));
            Until(() => { lock (turns) return turns.Count >= 2; }, why);
            Check.True(turns is [true, false] && !recorder.Working, why);
        }
    }

    [Test("真的剪片行程：關著而且沒有要剪的，馬上結束；開著就一直等，霜線一走它也走")]
    public static void Host()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "Frostline.exe");
        Process Start(bool on)
        {
            var process = Process.Start(new ProcessStartInfo(exe, "--clips --game http://127.0.0.1:1 FrostlineNoSuchWindow") { RedirectStandardInput = true, RedirectStandardOutput = true, StandardInputEncoding = new UTF8Encoding(false), CreateNoWindow = true })!;
            process.StandardInput.WriteLine(JsonSerializer.Serialize(new Wishes([NewFolder()], [], On: on)));
            process.StandardInput.Flush();
            return process;
        }
        using var off = Start(false);
        Check.True(off.WaitForExit(8000) && off.ExitCode == 0, "關著就該結束");
        using var on = Start(true);
        Check.True(!on.WaitForExit(2500), "開著就要一直等開打");
        Check.Equal(ProcessPriorityClass.Normal, on.PriorityClass, "霜線降優先權時，它不能跟著降");
        on.StandardInput.Close();
        Check.True(on.WaitForExit(5000) && on.ExitCode == 0, "霜線走了它也要走");
    }
}
