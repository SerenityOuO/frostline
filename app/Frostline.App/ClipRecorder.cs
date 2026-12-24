using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Frostline.Clips;

namespace Frostline.App;

/// <summary>
/// 自動剪片的主程式端，錄和剪都在另一個行程（<see cref="ClipHost"/>）。分開的原因：霜線在對局中會降優先權、排到省電核心，
/// 一起做會掉張；剪片出狀況也不會拖垮霜線。
/// </summary>
sealed class ClipRecorder(string arguments = "--clips") : IDisposable
{
    readonly Lock gate = new();
    Process? current;
    Wishes? wanted;
    bool closing;

    /// <summary>測試時這支不是霜線，要另外指定。</summary>
    internal string Program { get; init; } = Environment.ProcessPath!;
    internal int ProcessId { get { lock (gate) return current?.Id ?? 0; } }

    /// <summary>影片多了或少了。這兩個都從背景執行緒來。</summary>
    public event Action? Changed;
    /// <summary>使用者該知道的問題；null＝沒事了。</summary>
    public event Action<string?>? Problem;

    /// <summary>正在錄，或還有沒剪完的。行程停了就不算。</summary>
    public bool Working { get; private set; }
    /// <summary><see cref="Working"/> 變了。從背景執行緒來。</summary>
    public event Action? Turned;

    /// <summary>照這份設定做。該跑卻沒在跑就打開，所以隨時可以再叫一次；已經在跑的，下一場就會照新的。</summary>
    public void Follow(Wishes wishes)
    {
        lock (gate)
        {
            if (closing) return;
            wanted = wishes;
            // 關著的也可能要打開：上次錄到一半就關掉霜線，留下來的要剪完
            if (current is null && (wishes.On || Runner.HasLeft(wishes.Folders))) Start();
            Send();
        }
    }

    void Start()
    {
        var process = new Process
        {
            StartInfo = new(Program, arguments)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            }
        };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception e)
        {
            Log.Warn($"剪片行程打不開（{e.NativeErrorCode}）");
            Task.Run(() => Problem?.Invoke("自動剪片打不開，可能是防毒軟體擋住了。"));
            return;
        }
        current = process;
        new Thread(() => Watch(process)) { IsBackground = true, Name = "剪片" }.Start();
    }

    void Send()
    {
        if (current is null) return;
        try
        {
            current.StandardInput.WriteLine(JsonSerializer.Serialize(wanted));
            current.StandardInput.Flush();
        }
        catch (IOException) { /* 剛好停了，Watch 會處理 */ }
    }

    void Watch(Process process)
    {
        while (process.StandardOutput.ReadLine() is { } line) // 行程結束才會讀完
            if (line == "+") Changed?.Invoke();
            else if (line is "*" or ".") Turn(line == "*");
            else if (line.StartsWith('!')) Problem?.Invoke(line.Length > 1 ? line[1..] : null);
            else Log.Info("自動剪片：" + line);
        process.WaitForExit();
        var code = process.ExitCode;
        lock (gate)
        {
            current = null;
            process.Dispose();
            if (closing) return;
        }
        Turn(false);
        if (code != 0) Log.Warn($"剪片行程停了（{code}）");
        // 正要結束時又打開，或是當掉了：再開一次。隔一下是怕它一打開就當掉，一直重來
        if (wanted is { On: true } again) Task.Delay(code == 0 ? 1000 : 20_000).ContinueWith(_ => { if (ReferenceEquals(wanted, again)) Follow(again); });
    }

    void Turn(bool on)
    {
        if (Working == on) return;
        Working = on;
        Turned?.Invoke();
    }

    /// <summary>霜線要結束了。正在錄的會收好、正在剪的先停，下次打開再接著做。</summary>
    public void Dispose()
    {
        Process process;
        lock (gate)
        {
            if (closing) return;
            closing = true;
            if (current is null) return;
            process = current;
            try { process.StandardInput.Close(); }
            catch (IOException) { }
        }
        try { if (!process.WaitForExit(8000)) process.Kill(); }
        catch (InvalidOperationException) { } // Watch 已經收掉了
    }
}
