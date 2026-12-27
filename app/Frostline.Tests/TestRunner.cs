// 自己的小測試執行器：不用第三方套件。
// 寫法：在任何類別放 public static void／Task 方法，加上 [Test("說明")]。
// 執行：node tools/test.mjs [關鍵字]，連網頁測試一起，很多項同時跑。只想在一個行程裡一項一項跑，用 dotnet run --project app/Frostline.Tests -- 關鍵字 [2/4]，2/4 是分成四份只跑第二份
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Frostline.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    /// <summary>寫一樣的幾項排在同一個行程裡一項接一項：它們共用同一場的結果，拆開的話每一份都要重打一場。</summary>
    public string? Together { get; init; }
    /// <summary>量時間、量處理器的，旁邊有別的在跑就不準：等其他的都跑完才跑。</summary>
    public bool Quiet { get; init; }
}

public sealed class CheckFailed(string message) : Exception(message);

public static class Check
{
    public static void True(bool ok, string why = "條件不成立", [CallerArgumentExpression(nameof(ok))] string? code = null)
    { if (!ok) throw new CheckFailed($"{why}（{code}）"); }
    public static void Equal<T>(T want, T got, string why = "")
    { if (!EqualityComparer<T>.Default.Equals(want, got)) throw new CheckFailed($"{why} 應該是 {want}，結果是 {got}"); }
    public static void Near(double want, double got, double tolerance = 1e-6, string why = "")
    { if (!(Math.Abs(want - got) <= tolerance)) throw new CheckFailed($"{why} 應該接近 {want}（誤差 {tolerance}），結果是 {got}"); }
    public static T NotNull<T>(T? value, string why = "不應該是空的") where T : class => value ?? throw new CheckFailed(why);
}

public static class Fixtures
{
    /// <summary>專案根目錄（有 tests/fixtures 的那一層）。</summary>
    public static string Root { get; } = Find();
    static string Find()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(System.IO.Path.Combine(d.FullName, "tests", "fixtures"))) return d.FullName;
        throw new DirectoryNotFoundException("找不到 tests/fixtures");
    }
    public static string Path(string relative) => System.IO.Path.Combine(Root, "tests", "fixtures", relative);
    public static byte[] Bytes(string relative) => File.ReadAllBytes(Path(relative));
}

public static class TestRunner
{
    /// <summary>正式版用的快速鍵，換成測試自己的之前先記下來。</summary>
    public static (uint, uint) RealHotKey { get; private set; }

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var all = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static).Select(m => (Method: m, Test: m.GetCustomAttribute<TestAttribute>()!)))
            .Where(x => x.Test is not null).Select(x => (x.Method, Name: $"{x.Method.DeclaringType!.Name}：{x.Test.Name}", x.Test.Together, x.Test.Quiet)).ToList();
        if (args is ["--list"])
        {
            foreach (var x in all) Console.WriteLine(JsonSerializer.Serialize(new { name = x.Name, together = x.Together, quiet = x.Quiet }));
            return 0;
        }

        // 更新演練會真的打開霜線。這個行程不管怎麼結束（包括使用者開始排隊，被 tools/test.mjs 停掉），開出來的都跟著關，不會留在背景
        using (var me = Process.GetCurrentProcess()) Clips.Children.Tie(me);
        // 測試一律用自己的暫存資料夾，不碰使用者的資料。放淺一點：更新演練會在裡面裝一整份霜線，
        // 放在 bin 底下時最長的檔名剛好到 260 個字，Windows 不給搬，看起來像更新壞掉
        var temp = Path.Combine(Fixtures.Root, ".build", "t", Guid.NewGuid().ToString("N")[..8]);
        Paths.Data = temp;
        Features.Ratings = true;   // 正式版關著；程式還留著，所以照樣測。關著的樣子見「隱藏分關著」那幾項
        // 快速鍵整台電腦只有一份。好幾個行程一起跑時各用各的，才不會互相占用
        RealHotKey = App.Overlay.OverlayController.HotKey;
        if (int.TryParse(Environment.GetEnvironmentVariable("FROSTLINE_HAND"), out var hand)) App.Overlay.OverlayController.HotKey = (0x4001u + 2u * (uint)(hand / 12 % 8), 0x7Cu + (uint)(hand % 12));
        try { return args is ["--hand"] ? await HelpAsync(all) : await AllAsync(all, args); }
        finally { try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    static async Task<int> AllAsync(List<(MethodInfo Method, string Name, string? Together, bool Quiet)> all, string[] args)
    {
        var filter = args.FirstOrDefault();
        var tests = all.Where(x => filter is null || x.Name.Replace('：', ' ').Contains(filter.Replace('：', ' '), StringComparison.OrdinalIgnoreCase)).ToList();
        if (args.ElementAtOrDefault(1)?.Split('/').Select(int.Parse).ToArray() is [var share, var shares]) tests = [.. tests.Where((_, i) => i % shares == share - 1)];
        int failed = 0, n = 0;
        foreach (var (method, name, _, _) in tests)
        {
            var (ms, error) = await RunAsync(method);
            n++;
            if (error is not null) failed++;
            Console.WriteLine($"[{n}/{tests.Count}] {(error is null ? "通過" : "失敗")} {name}（{ms} 毫秒）{(error is null ? "" : Environment.NewLine + "    " + error)}");
        }
        Console.WriteLine($"共 {tests.Count} 項，失敗 {failed} 項");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>tools/test.mjs 的幫手：一行一個編號（照 --list 的順序），跑完回一行結果，沒有下一行就收工。</summary>
    static async Task<int> HelpAsync(List<(MethodInfo Method, string Name, string? Together, bool Quiet)> all)
    {
        while (Console.ReadLine() is { } line)
        {
            var i = int.Parse(line);
            var before = Environment.CpuUsage.TotalTime;
            var (ms, error) = await RunAsync(all[i].Method);
            Console.WriteLine("\u001e" + JsonSerializer.Serialize(new { i, ms, cpu = (long)(Environment.CpuUsage.TotalTime - before).TotalMilliseconds, error }));
        }
        return 0;
    }

    static async Task<(long Ms, string? Error)> RunAsync(MethodInfo method)
    {
        var clock = Stopwatch.StartNew();
        string? error = null;
        try { if (method.Invoke(null, null) is Task task) await task.WaitAsync(TimeSpan.FromSeconds(120)); }
        catch (Exception e)
        {
            var inner = e is TargetInvocationException { InnerException: { } x } ? x : e;
            error = inner is CheckFailed ? inner.Message : inner.ToString();
        }
        return (clock.ElapsedMilliseconds, error);
    }
}
