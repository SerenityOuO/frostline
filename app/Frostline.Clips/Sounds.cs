using System.Runtime.InteropServices;
using Frostline.Live;

namespace Frostline.Clips;

/// <summary>
/// 這一場要錄的所有聲音：遊戲、Discord、麥克風……一種存一個檔，剪的時候才混在一起。
/// 選的程式後來才打開、或關掉重開，都會接著錄。
/// </summary>
sealed class Sounds(Wishes wishes, int game, string folder, Match match) : IDisposable
{
    const string Mic = "麥克風";

    readonly Dictionary<string, (Capture Capture, int Process, string File)> open = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> problems = [];
    int number;

    /// <summary>錄不到的和原因；都正常是 null。</summary>
    public string? Problem => problems.Count == 0 ? null : string.Join("、", problems.Select(p => $"{(p.Key == Wishes.Game ? "遊戲聲音" : p.Key)}（{p.Value}）"));

    /// <summary>隔幾秒叫一次：停掉的收起來、該錄還沒錄的去找。不等它打開，下一次再看有沒有成功。</summary>
    public void Check()
    {
        Note();
        var all = Processes.Snapshot();
        foreach (var (name, sound) in open.ToList())
        {
            if (sound.Capture.Problem is null && (sound.Process == 0 || all.ContainsKey(sound.Process))) continue;
            sound.Capture.Dispose();
            open.Remove(name);
        }
        foreach (var name in wishes.Mic ? wishes.Sounds.Append(Mic) : wishes.Sounds)
        {
            if (open.ContainsKey(name)) continue;
            var process = name switch { Mic => 0, Wishes.Game => game, _ => Processes.FindRoot(name) };
            // 遊戲是這個程式打開的話（例如檔案總管），抓它會連遊戲一起抓進來，變成兩份
            if (name != Mic && (process == 0 || process != game && Processes.Tree(process, all).Contains(game))) continue;
            var file = $"聲音{++number}.f32";
            open[name] = (name == Mic ? new(Capture.Microphone, Path.Combine(folder, file)) : new(() => Capture.Program(process), Path.Combine(folder, file)), process, file);
        }
    }

    /// <summary>真的開始錄了才算數，寫進這一場的紀錄。</summary>
    void Note()
    {
        foreach (var (name, (capture, _, file)) in open)
        {
            if (capture.Start is { } start && !match.Sounds.Exists(s => s.File == file)) { match.Sounds.Add(new(file, start)); problems.Remove(name); }
            if (capture.Problem is { } why) problems[name] = why;
        }
    }

    public void Dispose()
    {
        Note();
        foreach (var (capture, _, _) in open.Values) capture.Dispose();
        open.Clear();
    }
}

/// <summary>
/// 把一種聲音錄成一個連續的暫存檔。來源是某個程式自己發出的聲音（Windows 10 2004 以上內建，別的程式不會混進來），或是麥克風。
/// 介面的寫法和直播功能相同。
/// </summary>
sealed unsafe class Capture : IDisposable
{
    public const int Rate = 48000, FrameBytes = 8; // 雙聲道、32 位元浮點

    readonly Thread thread;
    volatile bool stop;
    double start = double.NaN;

    /// <summary>檔案第一個取樣的時間；null＝還沒開始錄。</summary>
    public double? Start => Volatile.Read(ref start) is var s && double.IsNaN(s) ? null : s;
    /// <summary>錄不到的原因；null 代表正常。</summary>
    public string? Problem { get; private set; }

    public Capture(Func<IAudioClient> open, string path)
    {
        thread = new(() =>
        {
            try { Record(open, path); }
            catch (Exception e) { Problem = e.Message; }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    void Record(Func<IAudioClient> open, string path)
    {
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        try
        {
            client = open();
            Check(client.GetService(typeof(IAudioCaptureClient).GUID, out var service));
            capture = (IAudioCaptureClient)service;
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 1 << 17);
            Check(client.Start());
            var began = Clock.Now;
            Volatile.Write(ref start, began);
            long written = 0;
            var silence = new byte[Rate / 10 * FrameBytes];
            void Fill(long frames)
            {
                for (var left = frames * FrameBytes; left > 0; left -= silence.Length) file.Write(silence, 0, (int)Math.Min(left, silence.Length));
                written += frames;
            }
            while (!stop)
            {
                Check(capture.GetNextPacketSize(out var frames));
                if (frames == 0) { Thread.Sleep(5); continue; }
                Check(capture.GetBuffer(out var data, out frames, out var flags, out _, out var time));
                // 每一包都帶著真正的時間。中間斷過就補空白，太早的就丟掉，聲音才不會越來越對不上畫面
                var place = (flags & 4) != 0 ? written : (long)(((time > 0 ? Clock.FromWindows(time) : Clock.Now - frames / (double)Rate) - began) * Rate);
                if (place > written + Rate / 50) Fill(place - written);
                var early = place < written - Rate / 50 ? Math.Min(frames, written - place) : 0;
                if ((flags & 2) != 0) Fill(frames - early); // 靜音
                else { file.Write(new ReadOnlySpan<byte>((byte*)data + early * FrameBytes, (int)(frames - early) * FrameBytes)); written += frames - early; }
                Check(capture.ReleaseBuffer(frames));
            }
        }
        finally
        {
            client?.Stop();
            foreach (var item in new object?[] { capture, client }) if (item is not null) Marshal.FinalReleaseComObject(item);
        }
    }

    public void Dispose()
    {
        stop = true;
        thread.Join(3000);
    }

    static IAudioClient Begin(object made, uint flags)
    {
        var client = (IAudioClient)made;
        var format = Format;
        Check(client.Initialize(0, flags, 5_000_000 /* 緩衝 0.5 秒 */, 0, &format, 0));
        return client;
    }

    /// <summary>只抓指定程式（含它開的子程式）的聲音，不管它播到哪個裝置。</summary>
    public static IAudioClient Program(int process)
    {
        var target = stackalloc int[] { 1 /* 抓程式的聲音 */, process, 0 /* 包含子程式 */ };
        var parameters = new Variant { Type = 65 /* VT_BLOB */, Size = 12, Data = (nint)target };
        var done = new Completion();
        Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", typeof(IAudioClient).GUID, &parameters, done, out var operation));
        if (!done.Event.WaitOne(5000)) throw new TimeoutException("Windows 沒有回應聲音的要求");
        var got = operation.GetActivateResult(out var result, out var made);
        Marshal.FinalReleaseComObject(operation);
        Check(got);
        Check(result);
        return Begin(made, 0x20000 /* 錄播放出來的聲音 */);
    }

    /// <summary>Windows 裡設成「通訊用」的那支麥克風。</summary>
    public static IAudioClient Microphone()
    {
        Check(((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(1 /* 錄音 */, 2 /* 通訊 */, out var device));
        return Microphone(device);
    }

    internal static IAudioClient Microphone(IMMDevice device)
    {
        Check(device.Activate(typeof(IAudioClient).GUID, 23, 0, out var made));
        return Begin(made, 0x88000000); // 裝置的格式不同時由 Windows 轉換
    }

    internal static WaveFormat Format => new() { Kind = 3 /* 浮點 */, Channels = 2, Rate = Rate, BytesPerSecond = Rate * FrameBytes, FrameBytes = FrameBytes, Bits = 32 };
    internal static void Check(int code) { if (code < 0) Marshal.ThrowExceptionForHR(code); }

    sealed class Completion : IActivateCompletion, IAgileObject
    {
        public readonly ManualResetEvent Event = new(false);
        public void ActivateCompleted(IActivateOperation operation) => Event.Set();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)] internal struct WaveFormat { public ushort Kind, Channels; public uint Rate, BytesPerSecond; public ushort FrameBytes, Bits, ExtraBytes; }
    [StructLayout(LayoutKind.Sequential)] struct Variant { public short Type, R1, R2, R3; public nint Size, Data; }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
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
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateCompletion { void ActivateCompleted(IActivateOperation operation); }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateOperation { [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object made); }

    /// <summary>沒有內容，只是告訴 Windows 這個物件可以從任何執行緒呼叫。</summary>
    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgileObject;

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] internal class MMDeviceEnumerator;
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IMMDeviceCollection devices); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection { [PreserveSig] int GetCount(out int count); [PreserveSig] int Item(int index, out IMMDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice { [PreserveSig] int Activate(in Guid kind, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object made); [PreserveSig] int OpenPropertyStore(int access, out nint store); }

    [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode)]
    static extern int ActivateAudioInterfaceAsync(string device, in Guid kind, Variant* parameters, IActivateCompletion completion, out IActivateOperation operation);
}
