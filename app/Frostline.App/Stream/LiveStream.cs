using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Frostline.Live;

namespace Frostline.App.Stream;

/// <param name="Name">程式名，不含 .exe</param>
/// <param name="Process">優先抓的行程；0＝照名字找</param>
/// <param name="Only">true＝只抓這個行程（同一個程式開了好幾個、各自勾），它關了就沒了</param>
public sealed record LiveSound(string Name, int Process = 0, bool Only = false);

/// <summary>目前開著的視窗。Process 是這個程式最上層的行程。</summary>
public sealed record OpenWindow(int Process, string Name, string Title);

/// <summary>
/// 直播模式的主程式端，畫面和聲音都在另一個行程（<see cref="LiveHost"/>）。分開的原因：霜線在對局中會降優先權、
/// 排到省電核心，直播會掉張；Discord 會收整個程式的聲音，分開才乾淨；直播出狀況也不會拖垮霜線。
/// </summary>
sealed class LiveStream : IDisposable
{
    public const string WindowTitle = "直播畫面（DC 分享這個視窗）";

    /// <summary>一次直播。Ended 在行程結束時完成，比 Closed 早。</summary>
    sealed record Session(Process Process, TaskCompletionSource Ended) { public volatile bool Asked; }

    readonly Lock gate = new();
    Session? current;
    IReadOnlyList<LiveSound> sounds = [];

    /// <summary>測試時這支不是霜線，要另外指定。</summary>
    internal string Program { get; init; } = Environment.ProcessPath!;
    internal int ProcessId { get { lock (gate) return current?.Process.Id ?? 0; } }

    public bool Running { get { lock (gate) return current is not null; } }

    /// <summary>停了；參數是給使用者看的錯誤說明，正常關閉是 null。從背景執行緒呼叫。</summary>
    public event Action<string?>? Closed;

    public void Start()
    {
        lock (gate)
        {
            if (current is not null) return;
            var process = new Process
            {
                StartInfo = new(Program, "--live")
                {
                    RedirectStandardInput = true, RedirectStandardOutput = true,
                    StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                }
            };
            try { process.Start(); }
            catch (System.ComponentModel.Win32Exception e)
            {
                Log.Warn($"直播行程打不開（{e.NativeErrorCode}）");
                Task.Run(() => Closed?.Invoke("直播打不開，可能是防毒軟體擋住了。"));
                return;
            }
            var session = current = new(process, new(TaskCreationOptions.RunContinuationsAsynchronously));
            Send();
            new Thread(() => Watch(session)) { IsBackground = true, Name = "直播" }.Start();
        }
    }

    /// <summary>等到真的關掉才回來，通常不到一秒。</summary>
    public void Stop()
    {
        Session session;
        lock (gate)
        {
            if (current is null) return;
            session = current;
            session.Asked = true;
            CloseInput(session);
        }
        if (session.Ended.Task.Wait(3000)) return;
        try { session.Process.Kill(); }
        catch (InvalidOperationException) { /* 剛好在這一刻結束了 */ }
        session.Ended.Task.Wait(2000);
    }

    public void Dispose() => Stop();

    /// <summary>直播中換掉會馬上生效。</summary>
    public IReadOnlyList<LiveSound> Sounds
    {
        get { lock (gate) return sounds; }
        set { lock (gate) { sounds = [.. value]; Send(); } }
    }

    void Send()
    {
        if (current is not { Asked: false } session) return;
        try
        {
            session.Process.StandardInput.WriteLine(JsonSerializer.Serialize(sounds));
            session.Process.StandardInput.Flush();
        }
        catch (IOException) { /* 直播剛好停了，Watch 會通知 */ }
    }

    static void CloseInput(Session session)
    {
        try { session.Process.StandardInput.Close(); }
        catch (IOException) { }
    }

    void Watch(Session session)
    {
        var report = session.Process.StandardOutput.ReadToEnd(); // 行程結束才會讀完
        session.Process.WaitForExit();
        var code = session.Process.ExitCode;
        lock (gate)
        {
            session.Asked = session.Asked || code == 0; // 使用者自己從工作列關掉的也算正常
            CloseInput(session);
            session.Process.Dispose();
            current = null;
        }
        session.Ended.SetResult();

        string? error = null;
        if (!session.Asked)
        {
            var why = report.Length > 0 ? JsonSerializer.Deserialize<LiveReport>(report)! : new("直播突然關掉了，再開一次就好。", $"直播行程結束代碼 {code}");
            Log.Warn($"直播停止：{why.Detail}");
            error = why.Error;
        }
        Closed?.Invoke(error);
    }

    /// <summary>有沒有聽不到的虛擬音效裝置；沒有就不能帶聲音。</summary>
    public static bool CanCarrySound => AudioApi.FindSilentDevice() is not null;

    /// <summary>目前開著的視窗，最近用過的在前面。</summary>
    public static IReadOnlyList<OpenWindow> OpenWindows() => Programs.OpenWindows();
    public static bool IsRunning(string name) => Processes.IsRunning(name);
    public static bool IsAlive(int process) => Processes.IsAlive(process);
}
