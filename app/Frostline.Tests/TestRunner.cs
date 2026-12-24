// 自己的小測試執行器：不用第三方套件。
// 寫法：在任何類別放 public static void／Task 方法，加上 [Test("說明")]。
// 執行：dotnet run --project app/Frostline.Tests [-- 關鍵字 [2/4]]。2/4 是分成四份只跑第二份，四份同時跑比較快
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Frostline.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute(string name) : Attribute { public string Name { get; } = name; }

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
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        // 測試一律用自己的暫存資料夾，不碰使用者的資料
        var temp = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N")[..8]);
        Paths.Data = temp;
        Features.Ratings = true;   // 正式版關著；程式還留著，所以照樣測。關著的樣子見「隱藏分關著」那幾項
        var filter = args.FirstOrDefault();
        var tests = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static).Select(m => (Type: t, Method: m, Test: m.GetCustomAttribute<TestAttribute>())))
            .Where(x => x.Test is not null && (filter is null || $"{x.Type.Name} {x.Test.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();
        if (args.ElementAtOrDefault(1)?.Split('/').Select(int.Parse).ToArray() is [var share, var shares]) tests = [.. tests.Where((_, i) => i % shares == share - 1)];
        int failed = 0, n = 0;
        foreach (var (type, method, test) in tests)
        {
            var clock = Stopwatch.StartNew();
            string? error = null;
            try { if (method.Invoke(null, null) is Task task) await task.WaitAsync(TimeSpan.FromSeconds(120)); }
            catch (Exception e)
            {
                var inner = e is TargetInvocationException { InnerException: { } x } ? x : e;
                error = inner is CheckFailed ? inner.Message : inner.ToString();
            }
            n++;
            if (error is not null) failed++;
            Console.WriteLine($"[{n}/{tests.Count}] {(error is null ? "通過" : "失敗")} {type.Name}：{test!.Name}（{clock.ElapsedMilliseconds} 毫秒）{(error is null ? "" : Environment.NewLine + "    " + error)}");
        }
        Console.WriteLine($"共 {tests.Count} 項，失敗 {failed} 項");
        try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return failed == 0 ? 0 : 1;
    }
}
