using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Frostline.Clips;

/// <summary>可以直接講給使用者聽的停止原因。</summary>
public sealed class StopException(string message) : Exception(message);

/// <summary>使用者想要怎麼錄、怎麼存。</summary>
/// <param name="Folders">第一個是現在存的地方；後面是以前用過、裡面可能還有影片的</param>
/// <param name="Sounds">要錄哪些程式的聲音，不含 .exe</param>
/// <param name="Height">橫式要多高：1080、1440 或 2160。直式固定 1080×1920</param>
/// <param name="Limit">最多留幾 GB；0＝不限</param>
/// <param name="On">false＝不要再錄了。已經錄到的等打完剪好，就結束</param>
/// <param name="Streak">幾連殺以上才剪；1＝雙殺以上，加上特別精彩的單殺</param>
public sealed record Wishes(IReadOnlyList<string> Folders, IReadOnlyList<string> Sounds, bool Mic = false, int Height = 1080, int Limit = 0, bool On = true, int Streak = 1)
{
    /// <summary>英雄聯盟遊戲本體的程式名。</summary>
    public const string Game = "League of Legends";
    /// <summary>沒有指定時存在「影片」裡。開發時會換掉，不碰使用者真的影片。</summary>
    public static string DefaultFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "霜線剪片");

    public string Output => Folders[0];
}

/// <summary>剪片要跟外面說的事。</summary>
/// <param name="Note">寫進紀錄檔，不可以有玩家名字和資料夾位置</param>
/// <param name="Problem">使用者該知道的問題；null＝現在沒事</param>
/// <param name="Changed">影片多了或少了</param>
/// <param name="Working">true＝開始錄或開始剪；false＝手上的都剪完了，現在被關掉也不會白做</param>
public sealed record Voice(Action<string> Note, Action<string?> Problem, Action Changed, Action<bool>? Working = null);

/// <summary>剪片行程共用的時鐘（秒）。畫面、聲音、擊殺都換算成同一個時間，剪的時候才對得起來。</summary>
static class Clock
{
    static readonly long begun = Stopwatch.GetTimestamp();

    public static double Now => Stopwatch.GetElapsedTime(begun).TotalSeconds;

    /// <summary>Windows 聲音介面給的時間（100 奈秒為單位）換算過來。</summary>
    public static double FromWindows(ulong time) => time / 1e7 - begun / (double)Stopwatch.Frequency;

    /// <summary>某個時間是 1970 年起算的第幾微秒。給 ffmpeg 對時用。</summary>
    public static long UnixMicroseconds(double time) => (long)((DateTime.UtcNow - DateTime.UnixEpoch).TotalMicroseconds + (time - Now) * 1e6);
}

/// <summary>防毒軟體或搜尋索引剛好在看檔案時，動檔案會失敗。這種小事不該讓整場錄影停掉。</summary>
static class Files
{
    /// <summary>檔案正被別人用著就回 false，下次再做。</summary>
    public static bool Try(Action action)
    {
        try { action(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>隔一下再試，試十次。最後一次還是不行就把錯誤丟出來。</summary>
    public static void Insist(Action action)
    {
        for (var tries = 0; tries < 10; tries++)
            if (Try(action)) return;
            else Thread.Sleep(100);
        action();
    }

    /// <summary>先寫到旁邊再換過去：寫到一半斷電，也還有上一份。</summary>
    public static void Replace(string path, string text) => Insist(() => { File.WriteAllText(path + ".寫入中", text); File.Move(path + ".寫入中", path, true); });
}

static class GraphicsCard
{
    static readonly nint card = Open();

    /// <summary>剛剛這一下用了百分之幾，問不到是 null。只記進紀錄檔：使用者覺得打起來變慢時，才看得出是不是顯示卡滿了。</summary>
    public static int? Busy => card != 0 && nvmlDeviceGetUtilizationRates(card, out var now) == 0 ? (int)now.Card : null;

    /// <summary>
    /// 讓遊戲先用顯示卡。剛啟動時還沒接上顯示卡，設不進去，所以試到成功或它結束為止。平常 0.03 秒就好，
    /// 但電腦很忙時光是啟動就要二十幾秒，那正是最需要讓的時候，不能試幾秒就算了。
    /// 只能低一級：設成最低（0）的話，顯示卡被遊戲吃滿時一張都錄不到。
    /// </summary>
    public static async Task<bool> YieldAsync(Process process)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                if (process.HasExited) return false;
                if (D3DKMTSetProcessSchedulingPriorityClass(process.Handle, 1 /* 比一般低一級 */) == 0) return true;
            }
            catch (InvalidOperationException) { return false; } // 這邊已經收掉了
            await Task.Delay(tries < 150 ? 20 : 500);
        }
    }

    static nint Open()
    {
        try { return nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out var found) == 0 ? found : 0; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return 0; }
    }

    struct Rates { public uint Card, Memory; }
    [DllImport("gdi32.dll")] static extern int D3DKMTSetProcessSchedulingPriorityClass(nint process, int level);
    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint card);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(nint card, out Rates now);
}

/// <summary>
/// 底下的 ffmpeg。不管這邊怎麼結束（按了關閉、當掉）都會跟著關，不會自己一直錄下去；
/// 而且處理器和顯示卡都讓遊戲先用：忙不過來的時候是錄影少幾張，不是遊戲變慢。
/// </summary>
static unsafe class Children
{
    static readonly nint job = Create();

    /// <returns>顯示卡有沒有真的讓遊戲先用</returns>
    public static Task<bool> Add(Process process)
    {
        Tie(process);
        SetPriorityClass(process.Handle, 0x4000 /* 比一般低一級 */);
        return GraphicsCard.YieldAsync(process);
    }

    /// <summary>這邊一結束，它和它再開的程式全部跟著關。</summary>
    public static void Tie(Process process) => AssignProcessToJobObject(job, process.Handle);

    static nint Create()
    {
        var made = CreateJobObjectW(0, 0);
        var limits = new Limits { Flags = 0x2000 /* 這邊一結束就全部關掉 */ };
        SetInformationJobObject(made, 9, &limits, sizeof(Limits));
        return made;
    }

    [StructLayout(LayoutKind.Sequential, Size = 144)] struct Limits { public long ProcessTime, JobTime; public uint Flags; }
    [DllImport("kernel32.dll")] static extern nint CreateJobObjectW(nint security, nint name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(nint job, int kind, void* data, int size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll")] static extern bool SetPriorityClass(nint process, uint level);
}
