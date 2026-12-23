namespace Frostline.App.Overlay;

/// <summary>英雄聯盟客戶端的主視窗。沒有外框，整個視窗就是畫面。只看系統的視窗清單，不碰客戶端本身。</summary>
static class ClientWindow
{
    const int Smallest = 500; // 客戶端最小是 1024×576；同類別還有一個看不見的小視窗

    /// <summary>找主視窗，客戶端沒開是 0。主視窗正藏著時，回同一個程式的任何一個，讓人可以等它回來。</summary>
    public static nint Find(string kind = "RCLIENT")
    {
        nint window = 0, other = 0;
        while ((window = Native.FindWindowExW(0, window, kind, "League of Legends")) != 0)
        {
            if (Area(window) is not null) return window;
            other = window;
        }
        return other;
    }

    /// <summary>看得到時的範圍（實際像素）；縮小、藏起來、在別的虛擬桌面時是 null。</summary>
    public static PixelRect? Area(nint window) =>
        window != 0 && Native.IsWindowVisible(window) && !Native.IsIconic(window) && !Native.IsCloaked(window)
        && Native.GetWindowRect(window, out var area) && area.Height >= Smallest ? area : null;

    /// <summary>滑鼠現在指著這個視窗的哪裡（螢幕實際像素）；不在上面、或被別的視窗蓋住是 null。只讀位置，不攔截也不移動滑鼠。浮窗滑鼠會穿過去，不算蓋住。</summary>
    public static PixelPoint? Pointer(nint window) =>
        window != 0 && Native.GetCursorPos(out var at) && Native.GetAncestor(Native.WindowFromPoint(at), 2 /* 最外層的視窗 */) == window ? at : null;
}
