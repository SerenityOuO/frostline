using System.Text;
using Frostline.Mock;

// dotnet run --project app/Frostline.Mock -- --port 5190 --script full --interval 5 [--hold 對局中多停幾秒]
Console.OutputEncoding = Encoding.UTF8;
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
void Say(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");

await using var mock = new MockServer(int.Parse(Option("--port") ?? "5190"));
Say($"模擬客戶端已啟動，主程式請加上 --mock {mock.Base.ToString().TrimEnd('/')}，按 Ctrl+C 結束");
try
{
    if (Option("--phase") is { } phase)
    {
        await mock.SetPhaseAsync(phase);
        Say($"停在 {phase}");
    }
    else if (Option("--script") == "full")
    {
        await Script.FullAsync(mock, TimeSpan.FromSeconds(double.Parse(Option("--interval") ?? "5")), Say, TimeSpan.FromSeconds(double.Parse(Option("--hold") ?? "0")), stop.Token);
        Say("走完一輪，停在大廳");
    }
    await Task.Delay(Timeout.Infinite, stop.Token);
}
catch (OperationCanceledException) { Say("結束"); }
