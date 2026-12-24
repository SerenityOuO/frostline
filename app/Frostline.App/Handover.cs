using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Frostline.App;

/// <summary>
/// 和換檔程式（tools/installer/Update.cs）約好的名稱，那邊有一樣的一份。
/// 叫起換檔程式的是舊版，被它打開的是新版，所以定了就只能加，不能改意思。
/// </summary>
static class Handover
{
    static string Signal(string id, string what) => $@"Local\Frostline.Update.{id}.{what}";
    /// <summary>每個資料夾一個，正在換檔時才有。</summary>
    static string Name(string folder) => @"Local\Frostline.Updating." + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(folder.TrimEnd('\\').ToUpperInvariant())));

    public static bool InProgress(string folder) => Exists(Name(folder));
    public static bool Exists(string mutex)
    {
        if (!Mutex.TryOpenExisting(mutex, out var there)) return false;
        there.Dispose();
        return true;
    }

    /// <summary>換檔時使用者又按了一次圖示：換好之後要把視窗打開。</summary>
    public static void AskToShow(string folder) => Set(Name(folder) + ".show");

    /// <summary>換完檔打開的這一版跟換檔程式說「開好了」。沒說的話，它會換回舊版。</summary>
    public static void Opened(string id) => Set(Signal(id, "opened"));

    static void Set(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var signal)) return;
        using (signal) signal.Set();
    }

    /// <summary>叫起換檔程式，等它準備好（有畫面的話，已經蓋在霜線上面）。成功回 null，不行就回原因。</summary>
    public static string? Begin(ProcessStartInfo start, string id)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id, "ready"));
        Process? process;
        try { process = Process.Start(start); }
        catch (Win32Exception e)
        {
            Log.Warn($"換檔程式沒有打開（代碼 {e.NativeErrorCode}）");
            return "更新程式被系統或防毒擋下來了";
        }
        using (process)
        {
            Native.AllowSetForegroundWindow(process!.Id);
            // 第一次打開時防毒可能會先掃過整個安裝檔
            for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 40;)
            {
                if (ready.WaitOne(50)) return null;
                if (process.HasExited) { Log.Warn($"換檔程式沒有開始就結束了（{process.ExitCode}）"); return "更新程式沒有打開"; }
            }
            process.Kill(); // 它在等霜線關掉，什麼都還沒動
            return "更新程式沒有打開";
        }
    }
}
