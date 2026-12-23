using Microsoft.Win32;

namespace Frostline.App;

/// <summary>開機啟動。使用者切換設定時才加入或拿掉；他自己從開機清單刪掉的，不補回去。</summary>
public static class Startup
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <param name="keyPath">測試時換成別的位置，不動真的開機清單</param>
    public static void Set(bool on, string keyPath = RunKey)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyPath);
        if (on) key.SetValue("Frostline", Command);
        else key.DeleteValue("Frostline", throwOnMissingValue: false);
    }

    /// <summary>程式搬過位置的話，把清單裡的舊路徑改成現在這一份。</summary>
    public static void Follow(string keyPath = RunKey)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        if (key?.GetValue("Frostline") is string old && old != Command) key.SetValue("Frostline", Command);
    }

    static string Command => $"\"{Environment.ProcessPath}\" --minimized";
}
