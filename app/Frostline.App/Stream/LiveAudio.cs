using System.Runtime.InteropServices;
using Frostline.Live;

namespace Frostline.App.Stream;

/// <summary>
/// Discord 分享直播視窗時，只收得到那個視窗所屬程式自己發出的聲音。所以把指定程式的聲音抓一份，
/// 由直播行程播到一個聽不到的虛擬裝置；使用者原本聽到的聲音不變，也不會聽到兩次。
/// </summary>
sealed class LiveAudio
{
    readonly LiveSound sound;
    readonly Thread thread;
    volatile bool stopping;
    volatile AudioApi.ISimpleAudioVolume[] volumes = [];

    public LiveAudio(LiveSound sound)
    {
        this.sound = sound;
        thread = new(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public void Stop()
    {
        stopping = true;
        thread.Join(3000);
    }

    /// <summary>程式還沒開、被關掉重開、或音效裝置變動時，都會自己重新接上。</summary>
    void Run()
    {
        while (!stopping)
        {
            var process = Find();
            if (process == 0 && sound.Only) return; // 這一份關了就沒了；編號之後可能換別的程式用
            if (process != 0)
            {
                try { Copy(process); }
                catch (Exception) { /* 裝置拔掉、程式剛好結束都會到這裡。等一下重接就好，不可以拖垮畫面 */ }
                volumes = [];
            }
            for (var i = 0; i < 20 && !stopping; i++) Thread.Sleep(100);
        }
    }

    int Find()
    {
        var all = Processes.Snapshot();
        var process = all.TryGetValue(sound.Process, out var p) && Processes.Same(p.Name, sound.Name) ? sound.Process : sound.Only ? 0 : Processes.FindRoot(sound.Name);
        // 霜線如果是這個程式打開的（例如檔案總管），抓它會連直播自己播的也抓進來，變成一直回音
        return Processes.Tree(process, all).Contains(Environment.ProcessId) ? 0 : process;
    }

    void Copy(int process)
    {
        var busy = 0;
        // 列出音量控制比較慢，放在背景做，不卡住聲音
        using var refresh = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) return;
            try { volumes = AudioApi.SessionVolumes(process, sound.Only ? null : sound.Name); }
            catch (Exception) { /* 裝置剛好在變動，下次再查 */ }
            finally { Volatile.Write(ref busy, 0); }
        }, null, 0, 3000);

        AudioApi.IAudioClient? source = null, sink = null;
        AudioApi.IAudioCaptureClient? capture = null;
        AudioApi.IAudioRenderClient? render = null;
        try
        {
            source = AudioApi.OpenProcess(process);
            sink = AudioApi.OpenSilentDevice();
            capture = AudioApi.Service<AudioApi.IAudioCaptureClient>(source);
            render = AudioApi.Service<AudioApi.IAudioRenderClient>(sink);
            AudioApi.Check(sink.GetBufferSize(out var size));
            AudioApi.Check(sink.Start());
            AudioApi.Check(source.Start());

            var checkedAt = Environment.TickCount64;
            while (!stopping)
            {
                AudioApi.Check(capture.GetNextPacketSize(out var frames));
                if (frames == 0)
                {
                    Thread.Sleep(8);
                    if (Environment.TickCount64 - checkedAt <= 1000) continue;
                    checkedAt = Environment.TickCount64;
                    if (!Processes.IsAlive(process)) return;
                    continue;
                }
                AudioApi.Check(capture.GetBuffer(out var data, out frames, out var flags, out _, out _));
                try { Write(sink, render, size, data, frames, (flags & 2 /* 靜音 */) != 0); }
                finally { capture.ReleaseBuffer(frames); }
            }
        }
        finally
        {
            // 全部都要放開，少一個就會繼續抓到下次記憶體回收
            source?.Stop();
            sink?.Stop();
            foreach (var o in new object?[] { capture, render, source, sink })
                if (o is not null) Marshal.FinalReleaseComObject(o);
        }
    }

    unsafe void Write(AudioApi.IAudioClient sink, AudioApi.IAudioRenderClient render, uint size, nint data, uint frames, bool silent)
    {
        const uint lead = AudioApi.Rate * 3 / 100;
        AudioApi.Check(sink.GetCurrentPadding(out var waiting));
        // 兩個裝置的時鐘有些微差異：積太多就丟一小段，空了就先墊 30 毫秒，避免爆音和越播越慢
        if (waiting > AudioApi.Rate / 10) return;
        if (waiting == 0)
        {
            AudioApi.Check(render.GetBuffer(lead, out _));
            AudioApi.Check(render.ReleaseBuffer(lead, 2));
            waiting = lead;
        }
        frames = Math.Min(frames, size - waiting);
        if (frames == 0) return;
        AudioApi.Check(render.GetBuffer(frames, out var to));
        if (!silent)
        {
            var gain = Gain();
            var from = new ReadOnlySpan<float>((void*)data, (int)frames * 2);
            var into = new Span<float>((void*)to, from.Length);
            for (var i = 0; i < from.Length; i++) into[i] = Math.Clamp(from[i] * gain, -1, 1);
        }
        AudioApi.Check(render.ReleaseBuffer(frames, silent ? 2u : 0));
    }

    /// <summary>抓到的聲音已經乘過這個程式在音量混音程式裡的音量。除回來，使用者自己聽小聲時，朋友仍聽到正常音量。</summary>
    float Gain()
    {
        var volume = 0f;
        foreach (var v in volumes)
            if (v.GetMasterVolume(out var level) == 0) volume = Math.Max(volume, level);
        return volume <= 0 ? 1 : Math.Min(1 / volume, 50);
    }
}
