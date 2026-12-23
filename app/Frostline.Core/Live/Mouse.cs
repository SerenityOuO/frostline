using System.Runtime.InteropServices;

namespace Frostline.Live;

/// <summary>滑鼠現在的樣子。只讀，不攔截、不模擬。</summary>
static partial class Mouse
{
    struct Point { public int X, Y; }

    /// <summary>Down 是左鍵按著，或從上次問到現在按過一下：隔一陣子才問一次，點得很快也不會漏。位置是螢幕實際像素。</summary>
    public static (bool Down, int X, int Y) Read()
    {
        GetCursorPos(out var at);
        return (GetAsyncKeyState(GetSystemMetrics(23 /* 左右鍵有沒有對調 */) != 0 ? 2 : 1) != 0, at.X, at.Y); // 這裡問的是實體按鍵
    }

    [LibraryImport("user32")] private static partial int GetCursorPos(out Point at);
    [LibraryImport("user32")] private static partial short GetAsyncKeyState(int key);
    [LibraryImport("user32")] private static partial int GetSystemMetrics(int index);
}
