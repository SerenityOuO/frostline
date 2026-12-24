using System.Text.Json;
using Frostline.Configuration;

namespace Frostline.Tests;

public static class SettingsTests
{
    static string NewFile() => Path.Combine(Paths.Data, "settings-" + Guid.NewGuid().ToString("N")[..8], "settings.json");
    static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Test("沒有設定檔時全部用預設值，自動接受和閒時補資料都是關的")]
    public static void Defaults()
    {
        var settings = new SettingsStore(NewFile()).Current;
        Check.Equal(new Settings(), settings);
        Check.True(!settings.AutoAccept && !settings.IdleFill);
    }

    [Test("自動接受照設定檔寫的：開的維持開、關的維持關，改別的設定也不會變")]
    public static void KeepsAutoAccept()
    {
        foreach (var on in new[] { true, false })
        {
            var file = NewFile();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $$"""{"theme":"dark","autoAccept":{{(on ? "true" : "false")}}}""");
            var store = new SettingsStore(file);
            Check.Equal(on, store.Current.AutoAccept);
            store.Patch(Parse("""{"theme":"light"}"""));
            Check.Equal((on, "light"), (new SettingsStore(file).Current.AutoAccept, new SettingsStore(file).Current.Theme));
        }
    }

    [Test("跟著對面換防禦裝、標自己該換誰、看隊友該換誰預設都開；改了重開還在，型別不對不理")]
    public static void HelpersSaved()
    {
        var file = NewFile();
        var store = new SettingsStore(file);
        Check.True(store.Current is { FoeDamage: true, FitMine: true, FitMates: true });
        store.Patch(Parse("""{"foeDamage":false,"fitMine":false,"fitMates":false}"""));
        store.Patch(Parse("""{"foeDamage":1,"fitMine":"true","fitMates":null}"""));
        Check.True(new SettingsStore(file).Current is { FoeDamage: false, FitMine: false, FitMates: false });
    }

    [Test("只改有給的欄位，重開後還在，不留暫存檔")]
    public static void PatchAndReload()
    {
        var file = NewFile();
        var store = new SettingsStore(file);
        var result = store.Patch(Parse("""{"bracket":"high","autoAccept":true,"version":"16.23","installDirectory":"C:\\遊戲\\英雄聯盟","overlayPosition":[0.25,1]}"""));
        Check.Equal(result, store.Current);
        var again = new SettingsStore(file).Current;
        Check.Equal("high", again.Bracket);
        Check.Equal("16.23", again.Version);
        Check.Equal(@"C:\遊戲\英雄聯盟", again.InstallDirectory);
        Check.True(again.AutoAccept && again.WriteBuilds && again.Theme == "system");
        Check.True(again.OverlayPosition is [0.25, 1.0]);
        Check.Equal(1, Directory.GetFiles(Path.GetDirectoryName(file)!).Length, "資料夾裡的檔案數");
        store.Patch(Parse("""{"installDirectory":null,"overlayPosition":null}"""));
        again = new SettingsStore(file).Current;
        Check.True(again.InstallDirectory is null && again.OverlayPosition is null);
    }

    [Test("字體和大小：預設俐落、100%；三種字體、五種大小都存得住")]
    public static void Looks()
    {
        var file = NewFile();
        var store = new SettingsStore(file);
        Check.Equal(("sans", 100), (store.Current.Font, store.Current.Zoom));
        foreach (var font in (string[])["line", "round", "sans"]) Check.Equal(font, store.Patch(Parse($$"""{"font":"{{font}}"}""")).Font);
        foreach (var zoom in (int[])[90, 110, 125, 150])
        {
            Check.Equal(zoom, store.Patch(Parse($$"""{"zoom":{{zoom}}}""")).Zoom);
            Check.Equal(zoom, new SettingsStore(file).Current.Zoom, "重開後");
        }
    }

    [Test("不認識、型別不對、不在允許值內的欄位都忽略")]
    public static void BadFields()
    {
        var store = new SettingsStore(NewFile());
        var changed = 0;
        store.Changed += (_, _) => changed++;
        foreach (var patch in new[]
        {
            """{"theme":"pink","motion":true,"bracket":"HIGH","augmentStyle":null,"version":"../../x"}""",
            """{"font":"PMingLiU","zoom":105}""", """{"font":1,"zoom":"110"}""", """{"zoom":110.5}""", """{"zoom":null,"font":null}""",
            """{"autoAccept":"true","idleFill":1,"writeBuilds":null,"sleepInGame":[],"startWithWindows":{}}""",
            """{"overlayPosition":[0.1],"installDirectory":5}""",
            """{"overlayPosition":[0.1,"0.2"],"installDirectory":"相對路徑"}""",
            """{"overlayPosition":[0.1,1.5]}""", """{"overlayPosition":[-0.1,0.5]}""",
            """{"hacker":1,"AutoAccept":true}""", "[]", "3", "null",
        }) Check.Equal(new Settings(), store.Patch(Parse(patch)), patch);
        Check.Equal(0, changed, "沒有真的改到東西時不應該通知");

        // 同一包裡有好有壞時，好的照收
        Check.Equal(new Settings { Theme = "dark" }, store.Patch(Parse("""{"theme":"dark","motion":"fast"}""")));
        Check.Equal(1, changed);
    }

    [Test("壞掉的檔案改名留著並用預設值，之後還能存")]
    public static void BrokenFile()
    {
        foreach (var content in new[] { "{\"theme\":\"dark\"", "", "\0\0\0\0", "[1,2]" })
        {
            var file = NewFile();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
            var store = new SettingsStore(file);
            Check.Equal(new Settings(), store.Current, content);
            var kept = Directory.GetFiles(Path.GetDirectoryName(file)!).Single();
            Check.True(kept.Contains("壞掉"), kept);
            Check.Equal(content, File.ReadAllText(kept), "留下來的內容");
            store.Patch(Parse("""{"theme":"light"}"""));
            Check.Equal("light", new SettingsStore(file).Current.Theme);
        }
    }

    [Test("檔案裡只有一欄寫錯時，其他欄位照用")]
    public static void PartlyBrokenFile()
    {
        var file = NewFile();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{"theme":"dark","autoAccept":"是","idleFill":true,"以前的欄位":1}""");
        Check.Equal(new Settings { Theme = "dark", IdleFill = true }, new SettingsStore(file).Current);
        Check.True(File.Exists(file), "沒有壞掉就不應該改名");
    }

    [Test("用別的編輯器存過、開頭多了記號的設定檔照樣讀得懂")]
    public static void FileWithMark()
    {
        var file = NewFile();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{"theme":"dark","idleFill":true}""", System.Text.Encoding.UTF8);
        Check.Equal((byte)0xEF, File.ReadAllBytes(file)[0], "測試檔要真的有記號");
        Check.Equal(new Settings { Theme = "dark", IdleFill = true }, new SettingsStore(file).Current);
        Check.True(File.Exists(file), "沒有壞掉就不應該改名");
    }

    [Test("通知帶著舊的和新的，在呼叫的那條執行緒上觸發")]
    public static void Notify()
    {
        var store = new SettingsStore(NewFile());
        (Settings Old, Settings New, int Thread)? seen = null;
        store.Changed += (a, b) => seen = (a, b, Environment.CurrentManagedThreadId);
        store.Update(s => s with { Motion = "off" });
        Check.True(seen is { Old.Motion: "on", New.Motion: "off" });
        Check.Equal(Environment.CurrentManagedThreadId, seen!.Value.Thread);
    }

    [Test("防毒軟體剛好在掃檔案時，等一下仍然存得進去")]
    public static async Task FileInUse()
    {
        var file = NewFile();
        var store = new SettingsStore(file);
        store.Patch(Parse("""{"theme":"dark"}"""));
        var scanner = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var saving = Task.Run(() => store.Patch(Parse("""{"theme":"light"}""")));
        await Task.Delay(200);
        Check.True(!saving.IsCompleted, "檔案被佔住時應該在等");
        scanner.Dispose();
        await saving;
        Check.Equal("light", new SettingsStore(file).Current.Theme);
    }

    [Test("很多執行緒同時改不同欄位，一個都不會掉")]
    public static void Threads()
    {
        var file = NewFile();
        var store = new SettingsStore(file);
        string[] fields = ["autoAccept", "idleFill", "startWithWindows"];
        Parallel.For(0, 60, i => store.Patch(Parse($$"""{"{{fields[i % 3]}}":true}""")));
        Parallel.Invoke(() => store.Patch(Parse("""{"theme":"dark"}""")), () => store.Patch(Parse("""{"motion":"off"}""")), () => store.Update(s => s with { InstallDirectory = @"D:\遊戲" }));
        var want = new Settings { AutoAccept = true, IdleFill = true, StartWithWindows = true, Theme = "dark", Motion = "off", InstallDirectory = @"D:\遊戲" };
        Check.Equal(want, store.Current);
        Check.Equal(want, new SettingsStore(file).Current);
    }
}
