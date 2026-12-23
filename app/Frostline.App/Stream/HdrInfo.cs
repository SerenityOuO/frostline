using System.Runtime.InteropServices;

namespace Frostline.App.Stream;

/// <summary>查螢幕的 HDR 狀態，以及 Windows「SDR 內容亮度」滑桿換算出的白色亮度。</summary>
static class HdrInfo
{
    /// <summary>一般（SDR）白色在這個螢幕上是幾尼特；查不到時回傳 80（等於不用換算）。</summary>
    public static float SdrWhiteNits(string display) =>
        Query(display, 11, 24) is { } info && BitConverter.ToUInt32(info, 20) is > 0 and var level ? level / 1000f * 80f : 80f;

    public static bool IsOn(string display) => Query(display, 9, 32) is { } info && (BitConverter.ToUInt32(info, 20) & 2) != 0;

    static byte[]? Query(string display, uint type, int size)
    {
        const uint onlyActive = 2;
        const int pathSize = 72, modeSize = 64;
        if (GetDisplayConfigBufferSizes(onlyActive, out var paths, out var modes) != 0) return null;
        byte[] path = new byte[paths * pathSize], mode = new byte[modes * modeSize];
        if (QueryDisplayConfig(onlyActive, ref paths, path, ref modes, mode, 0) != 0) return null;
        for (var p = 0; p < paths * pathSize; p += pathSize)
        {
            // 路徑前 12 位元組是來源（顯示卡編號 8＋來源編號 4），目標從第 20 位元組開始
            var source = Packet(1, 84, path, p);
            if (DisplayConfigGetDeviceInfo(source) != 0 || MemoryMarshal.Cast<byte, char>(source.AsSpan(20, 64)).ToString().Split('\0')[0] != display) continue;
            var target = Packet(type, size, path, p + 20);
            return DisplayConfigGetDeviceInfo(target) == 0 ? target : null;
        }
        return null;
    }

    static byte[] Packet(uint type, int size, byte[] path, int at)
    {
        var packet = new byte[size];
        BitConverter.TryWriteBytes(packet, type);
        BitConverter.TryWriteBytes(packet.AsSpan(4), size);
        path.AsSpan(at, 12).CopyTo(packet.AsSpan(8));
        return packet;
    }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] byte[] path, ref uint modes, [Out] byte[] mode, nint topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo([In, Out] byte[] packet);
}
