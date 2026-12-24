using System.Diagnostics;
using System.Runtime.InteropServices;
using static Frostline.Clips.Capture;

namespace Frostline.Clips.Tests;

/// <summary>在指定的時刻嗶一聲（1000Hz、0.1 秒）。播到聽不到的虛擬裝置；沒有的話就用很小的音量播到一般喇叭。</summary>
sealed unsafe class FakeSound : IDisposable
{
    static readonly string[] silent = ["Steam Streaming Speakers", "CABLE Input"];
    readonly Thread thread;
    volatile bool stop;

    public Exception? Problem { get; set; }

    /// <param name="beep">這個時間（1970 年起算的毫秒）要不要出聲。</param>
    /// <param name="pitch">幾 Hz。</param>
    /// <param name="only">一定要播到名字裡有這個字的裝置。</param>
    public FakeSound(Func<double, bool> beep, int pitch = 1000, string? only = null)
    {
        thread = new(() => { try { Play(beep, pitch, only); } catch (Exception e) { Problem = e; } }) { IsBackground = true, Priority = ThreadPriority.Highest };
        thread.Start();
    }

    void Play(Func<double, bool> beep, int pitch, string? only)
    {
        var (device, quiet) = only is null ? Find() : (Devices(0).First(d => d.Name.Contains(only)).Device, true);
        Check(device.Activate(typeof(IAudioClient).GUID, 23, 0, out var made));
        var client = (IAudioClient)made;
        var format = Format;
        Check(client.Initialize(0, 0x88000000, 1_000_000, 0, &format, 0));
        Check(client.GetBufferSize(out var size));
        Check(client.GetService(typeof(IAudioRenderClient).GUID, out var one));
        Check(client.GetService(typeof(IAudioClock).GUID, out var two));
        var (render, clock) = ((IAudioRenderClient)one, (IAudioClock)two);
        Check(clock.GetFrequency(out var frequency));
        var (unix, ticks) = (FakeWindow.UnixMilliseconds, Stopwatch.GetTimestamp() * 1e7 / Stopwatch.Frequency);
        var loud = quiet ? 0.2f : 0.001f;
        long written = 0;
        Check(client.Start());
        while (!stop)
        {
            Check(client.GetCurrentPadding(out var waiting));
            var frames = Math.Min(size, Rate / 25) is var target && waiting < target ? (uint)target - waiting : 0;
            if (frames == 0) { Thread.Sleep(3); continue; }
            Check(clock.GetPosition(out var played, out var at));
            // 這一批第一個取樣會在什麼時候被聽到
            var first = unix + (at - ticks) / 1e4 + (written - played / (double)frequency * Rate) / Rate * 1000;
            Check(render.GetBuffer(frames, out var data));
            for (var i = 0; i < frames; i++)
            {
                var time = first + i * 1000.0 / Rate;
                ((float*)data)[i * 2] = ((float*)data)[i * 2 + 1] = beep(time) ? loud * (float)Math.Sin((written + i) * 2 * Math.PI * pitch / Rate) : 0;
            }
            Check(render.ReleaseBuffer(frames, 0));
            written += frames;
        }
        client.Stop();
    }

    static (IMMDevice Device, bool Quiet) Find()
    {
        if (Devices(0).FirstOrDefault(d => silent.Any(d.Name.Contains)) is { Device: { } device }) return (device, true);
        Check(((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(0, 0, out var normal));
        return (normal, false);
    }

    /// <summary>0＝喇叭，1＝麥克風。</summary>
    public static List<(string Name, IMMDevice Device)> Devices(int flow)
    {
        Check(((IMMDeviceEnumerator)new MMDeviceEnumerator()).EnumAudioEndpoints(flow, 1, out var list));
        Check(list.GetCount(out var count));
        var found = new List<(string, IMMDevice)>();
        for (var i = 0; i < count; i++)
        {
            if (list.Item(i, out var device) != 0 || device.OpenPropertyStore(0, out var opened) != 0) continue;
            var (store, key) = ((IPropertyStore)Marshal.GetObjectForIUnknown(opened), new Key { Format = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 });
            if (store.GetValue(key, out var value) == 0 && value.Type == 31 && Marshal.PtrToStringUni(value.Value) is { } name) found.Add((name, device));
        }
        return found;
    }

    public void Dispose() { stop = true; thread.Join(2000); }

    [StructLayout(LayoutKind.Sequential)] struct Key { public Guid Format; public int Id; }
    [StructLayout(LayoutKind.Sequential)] struct Variant { public short Type, R1, R2, R3; public nint Value, Extra; }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore { [PreserveSig] int GetCount(out int count); [PreserveSig] int GetAt(int index, out Key key); [PreserveSig] int GetValue(in Key key, out Variant value); }
    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient { [PreserveSig] int GetBuffer(uint frames, out nint data); [PreserveSig] int ReleaseBuffer(uint frames, uint flags); }
    [ComImport, Guid("CD63314F-3FBA-4a1b-812C-EF96358728E7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClock { [PreserveSig] int GetFrequency(out ulong frequency); [PreserveSig] int GetPosition(out ulong position, out ulong time); }
}
