using System.Diagnostics;
using System.Runtime;

namespace Frostline.App;

/// <summary>讓出資源給遊戲：降優先權、排到省電核心、把用不到的記憶體還給系統。</summary>
static class Power
{
    public static void SetGameMode(bool on)
    {
        using var me = Process.GetCurrentProcess();
        me.PriorityClass = on ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
        // ControlMask 給 0 是「還給系統自己決定」，不是「強制全速」
        var throttling = new Native.PowerThrottling { Version = 1, ControlMask = on ? 1u : 0, StateMask = on ? 1u : 0 };
        if (!Native.SetProcessInformation(Native.GetCurrentProcess(), 4 /* ProcessPowerThrottling */, ref throttling, 12)) Log.Warn("省電模式設定失敗");
    }

    /// <summary>給直播和剪片的行程用。霜線在對局中會降優先權，這時才打開它們會一起被降下來；它們又看不到視窗，系統會當成可以省電的程式。兩個都要講明不要。</summary>
    public static unsafe void KeepFullSpeed()
    {
        using var me = Process.GetCurrentProcess();
        me.PriorityClass = ProcessPriorityClass.Normal;
        const uint speed = 1, timer = 4; // 不省電、不理會畫面被蓋住就放慢計時器的規則
        var throttling = new Native.PowerThrottling { Version = 1, ControlMask = speed | timer };
        Native.SetProcessInformation(me.Handle, 4 /* ProcessPowerThrottling */, ref throttling, sizeof(Native.PowerThrottling));
    }

    public static void Trim()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect();
        GC.WaitForPendingFinalizers(); // WebView2 的 COM 物件要等終結器跑完才真的放掉
        GC.Collect();
        Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), -1, -1);
    }

    /// <summary>（工作集, 私有工作集），位元組。私有工作集就是工作管理員顯示的那個數字。</summary>
    public static (long WorkingSet, long Private) Memory(uint? processId = null)
    {
        var handle = processId is { } id ? Native.OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, id) : Native.GetCurrentProcess();
        if (handle == 0) return default; // 剛好結束了
        var c = new Native.MemoryCounters();
        unsafe { c.Size = (uint)sizeof(Native.MemoryCounters); }
        Native.K32GetProcessMemoryInfo(handle, ref c, c.Size);
        if (processId is not null) Native.CloseHandle(handle);
        return ((long)c.WorkingSet, (long)c.PrivateWorkingSet);
    }
}
