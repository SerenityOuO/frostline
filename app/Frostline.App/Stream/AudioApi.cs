using System.Runtime.InteropServices;
using Frostline.Live;

namespace Frostline.App.Stream;

/// <summary>Windows 內建音效介面（WASAPI），固定用 48kHz 雙聲道浮點。</summary>
static unsafe class AudioApi
{
    public const uint Rate = 48000;

    // 這些虛擬喇叭播了也不會有人聽到；不用 Voicemeeter，它可能會轉送到真的喇叭
    static readonly string[] silentDevices = ["Steam Streaming Speakers", "CABLE Input"];

    public static void Check(int code) { if (code < 0) Marshal.ThrowExceptionForHR(code); }

    public static T Service<T>(IAudioClient client) where T : class
    {
        Check(client.GetService(typeof(T).GUID, out var service));
        return (T)service;
    }

    static IAudioClient Initialize(object activated, uint flags)
    {
        var client = (IAudioClient)activated;
        var format = new WaveFormat { Kind = 3 /* 浮點 */, Channels = 2, Rate = Rate, BytesPerSecond = Rate * 8, FrameBytes = 8, Bits = 32 };
        Check(client.Initialize(0, flags, 2_000_000 /* 0.2 秒 */, 0, &format, 0));
        return client;
    }

    /// <summary>只抓指定程式（含子程序）的聲音，不管它播到哪個裝置。需要 Windows 10 2004 以上。</summary>
    public static IAudioClient OpenProcess(int process)
    {
        var target = stackalloc int[] { 1 /* 抓程式的聲音 */, process, 0 /* 包含子程序 */ };
        var parameters = new PropVariant { Type = 65 /* VT_BLOB */, Value = 12, Extra = (nint)target };
        var done = new Completion();
        Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", typeof(IAudioClient).GUID, &parameters, done, out var operation));
        if (!done.Event.WaitOne(5000)) throw new TimeoutException();
        var got = operation.GetActivateResult(out var result, out var client);
        Marshal.FinalReleaseComObject(operation); // 它也握著一份，不放開聲音就關不掉
        Check(got);
        Check(result);
        return Initialize(client, 0x20000 /* LOOPBACK */);
    }

    public static IAudioClient OpenSilentDevice()
    {
        var device = FindSilentDevice() ?? throw new InvalidOperationException();
        Check(device.Activate(typeof(IAudioClient).GUID, 23, 0, out var client));
        return Initialize(client, 0x88000000); // 裝置格式不同時由 Windows 轉換
    }

    /// <summary>聽不到的輸出裝置；使用者正在用的預設裝置一律跳過，不然會聽到兩次。</summary>
    public static IMMDevice? FindSilentDevice()
    {
        var all = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        HashSet<string> used = [];
        for (var role = 0; role < 3; role++)
            if (all.GetDefaultAudioEndpoint(0, role, out var d) == 0 && d.GetId(out var id) == 0) used.Add(id);
        var free = Outputs(all).Where(d => d.GetId(out var id) == 0 && !used.Contains(id)).Select(d => (Device: d, Name: Name(d))).ToList();
        return silentDevices.SelectMany(name => free.Where(d => d.Name.Contains(name))).FirstOrDefault().Device;
    }

    static List<IMMDevice> Outputs(IMMDeviceEnumerator all)
    {
        List<IMMDevice> found = [];
        if (all.EnumAudioEndpoints(0, 1 /* 正在使用中 */, out var list) != 0 || list.GetCount(out var count) != 0) return found;
        for (var i = 0; i < count; i++)
            if (list.Item(i, out var d) == 0) found.Add(d);
        return found;
    }

    static string Name(IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) != 0) return "";
        var key = new PropertyKey { Format = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
        if (store.GetValue(key, out var value) != 0) return "";
        var name = value.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Value) : null;
        PropVariantClear(ref value);
        return name ?? "";
    }

    /// <summary>指定程式（含所有子程序）目前發聲工作階段的音量控制；有正在播放的就只取播放中的。</summary>
    /// <param name="name">同名的其他份也算進來；null＝只看這一份</param>
    public static ISimpleAudioVolume[] SessionVolumes(int root, string? name)
    {
        var programs = Processes.Snapshot();
        var ids = Processes.Tree(root, programs);
        if (name is not null) ids.UnionWith(programs.Where(p => Processes.Same(p.Value.Name, name)).Select(p => p.Key));

        List<ISimpleAudioVolume> playing = [], idle = [];
        foreach (var device in Outputs((IMMDeviceEnumerator)new MMDeviceEnumerator()))
        {
            if (device.Activate(typeof(IAudioSessionManager2).GUID, 23, 0, out var manager) != 0
                || ((IAudioSessionManager2)manager).GetSessionEnumerator(out var sessions) != 0 || sessions.GetCount(out var count) != 0) continue;
            for (var i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var session) != 0 || session is not IAudioSessionControl2 control || session is not ISimpleAudioVolume volume) continue;
                if (control.GetProcessId(out var id) < 0 || !ids.Contains((int)id) || control.GetState(out var state) != 0 || state == 2 /* 已結束 */) continue;
                (state == 1 ? playing : idle).Add(volume);
            }
        }
        return [.. playing.Count > 0 ? playing : idle];
    }

    sealed class Completion : IActivateCompletion, IAgileObject
    {
        public readonly ManualResetEvent Event = new(false);
        public void ActivateCompleted(IActivateOperation operation) => Event.Set();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WaveFormat { public ushort Kind, Channels; public uint Rate, BytesPerSecond; public ushort FrameBytes, Bits, ExtraBytes; }
    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey { public Guid Format; public int Id; }
    [StructLayout(LayoutKind.Sequential)]
    public struct PropVariant { public short Type, R1, R2, R3; public nint Value, Extra; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        [PreserveSig] int Activate(in Guid kind, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object made);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioClient
    {
        [PreserveSig] int Initialize(int share, uint flags, long duration, long period, WaveFormat* format, nint session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int share, WaveFormat* format, out nint closest);
        [PreserveSig] int GetMixFormat(out nint format);
        [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(nint handle);
        [PreserveSig] int GetService(in Guid kind, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out nint data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int Unused1();
        [PreserveSig] int Unused2();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int Unused1();
        [PreserveSig] int Unused2();
        [PreserveSig] int Unused3();
        [PreserveSig] int Unused4();
        [PreserveSig] int Unused5();
        [PreserveSig] int Unused6();
        [PreserveSig] int Unused7();
        [PreserveSig] int Unused8();
        [PreserveSig] int Unused9();
        [PreserveSig] int Unused10();
        [PreserveSig] int GetProcessId(out uint process);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float volume, nint context);
        [PreserveSig] int GetMasterVolume(out float volume);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateCompletion { void ActivateCompleted(IActivateOperation operation); }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateOperation
    {
        [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object made);
    }

    /// <summary>沒有內容，只是告訴 Windows 這個物件可以從任何執行緒呼叫。</summary>
    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgileObject;

    [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode)]
    static extern int ActivateAudioInterfaceAsync(string device, in Guid kind, PropVariant* parameters, IActivateCompletion completion, out IActivateOperation operation);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant value);
}
