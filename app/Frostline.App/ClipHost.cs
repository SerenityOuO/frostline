using System.IO;
using System.Text;
using System.Text.Json;
using Frostline.Clips;

namespace Frostline.App;

/// <summary>
/// 剪片行程（Frostline.exe --clips）：等開打、錄、打完剪。標準輸入一行一份完整的設定（Wishes），關閉就把手上的收好、自己結束。
/// 標準輸出一行一件事：「+」＝影片變了；「!原因」＝使用者該知道的問題，只有「!」＝沒事了；
/// 「*」＝開始錄或開始剪，「.」＝手上的都剪完了；其他的寫進紀錄檔。
/// </summary>
static class ClipHost
{
    /// <param name="args">開發用：--keep 剪完留著原始片段；--game 位址 視窗類別 改錄假遊戲。從霜線打開時寫 --clips-with "…"</param>
    public static int Run(string[] args)
    {
        Power.KeepFullSpeed();
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var stop = new CancellationTokenSource();
        if (Read(input) is not { } wishes) return 0;
        var nudge = new AutoResetEvent(false); // 霜線又說話了。不收掉：下面那條執行緒會用到最後一刻
        new Thread(Follow) { IsBackground = true }.Start();

        var (address, window) = args.SkipWhile(a => a != "--game").Skip(1).ToArray() is [var a, var w, ..] ? (new Uri(a), w) : (LiveGame.Official, null);
        // 剛剛那一個可能還在收尾，兩個一起會剪到同一場
        using var single = new Mutex(false, window is null ? @"Local\Frostline.Clips" : $@"Local\Frostline.Clips.{window}");
        try { if (WaitHandle.WaitAny([single, stop.Token.WaitHandle], 15_000) != 0) return 0; }
        catch (AbandonedMutexException) { } // 上一個當掉了，換我

        var voice = new Voice(Say, why => Say("!" + why), () => Say("+"), on => Say(on ? "*" : "."));
        while (!stop.IsCancellationRequested && (wishes.On || Runner.HasLeft(wishes.Folders)))
        {
            try
            {
                new Runner(() => wishes, voice, address, () => window is null ? LiveGame.Find() : LiveGame.Find(window)) { Keep = args.Contains("--keep") }.RunAsync(stop.Token).GetAwaiter().GetResult();
                break; // 使用者關掉了，而且手上的都剪完
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                Say($"停下來了：{e.GetType().Name}");
                Say("."); // 例如沒有 ffmpeg，一直剪不了：不能因此永遠擋住霜線更新
                voice.Problem(e is StopException ? e.Message : "自動剪片出了狀況，等一下會自己再試。");
                WaitHandle.WaitAny([stop.Token.WaitHandle, nudge], 30_000); // 例如剛裝好 ffmpeg，霜線會說一聲，馬上再試
            }
        }
        single.ReleaseMutex();
        return 0;

        void Say(string line)
        {
            lock (output)
                try { output.WriteLine(line.ReplaceLineEndings(" ")); }
                catch (IOException) { } // 霜線已經不在了
        }

        void Follow()
        {
            while (Read(input) is { } next) { wishes = next; nudge.Set(); }
            stop.Cancel();
            Thread.Sleep(15_000);
            Environment.FailFast("剪片行程關不掉");
        }
    }

    static Wishes? Read(StreamReader input)
    {
        try { return input.ReadLine() is { Length: > 0 } line ? JsonSerializer.Deserialize<Wishes>(line) : null; }
        catch (IOException) { return null; }
    }
}
