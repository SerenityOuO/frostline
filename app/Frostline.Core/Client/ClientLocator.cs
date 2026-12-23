using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Frostline.Client;

/// <summary>找客戶端：平常只監看安裝目錄的 lockfile；不知道安裝目錄時才看行程的命令列。</summary>
public static partial class ClientLocator
{
    /// <summary>格式：名稱:行程編號:埠:密碼:協定。讀不懂回 null。</summary>
    internal static (int ProcessId, ClientEndpoint Endpoint)? ParseLockfile(string text)
    {
        var m = Regex.Match(text.Trim(), "^[^:]*:([0-9]+):([0-9]+):(.+):(https?)$"); // 密碼裡可能有冒號
        return int.TryParse(m.Groups[1].Value, out var pid) && ushort.TryParse(m.Groups[2].Value, out var port)
            ? (pid, new(new($"{m.Groups[4].Value}://127.0.0.1:{port}"), m.Groups[3].Value)) : null;
    }

    internal static (string Directory, ClientEndpoint Endpoint)? ParseCommandLine(string text)
    {
        // 有的參數整個包在引號裡、有的沒有，安裝目錄常有空格：一路讀到引號或下一個參數為止
        string? Value(string name) =>
            Regex.Match(text, $"--{name}=\"?([^\"]+?)\\s*(?:\"|\\s--|$)") is { Success: true } m ? m.Groups[1].Value : null;
        return ushort.TryParse(Value("app-port"), out var port) && Value("remoting-auth-token") is { } password && Value("install-directory") is { } directory
            ? (Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), new(new($"https://127.0.0.1:{port}"), password)) : null;
    }

    /// <summary>安裝目錄裡的 lockfile。檔案不在、是空的、或開它的行程已經不在（當掉留下的舊檔）都回 null。</summary>
    internal static ClientEndpoint? FromLockfile(string directory)
    {
        try
        {
            using var file = new FileStream(Path.Combine(directory, "lockfile"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            if (ParseLockfile(reader.ReadToEnd()) is not { } found) return null;
            using var owner = Process.GetProcessById(found.ProcessId);
            return found.Endpoint;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static (string Directory, ClientEndpoint Endpoint)? FromProcess()
    {
        foreach (var process in Process.GetProcessesByName("LeagueClientUx"))
            using (process)
                if (CommandLineOf(process.Id) is { } text && ParseCommandLine(text) is { } found) return found;
        return null;
    }

    /// <summary>讀別的行程的命令列。只要「有限查詢」權限；用 WMI 會慢很多。讀不到回 null。</summary>
    public static unsafe string? CommandLineOf(int processId)
    {
        const uint limitedQuery = 0x1000;
        const int commandLine = 60, tooSmall = unchecked((int)0xC0000004);
        var handle = OpenProcess(limitedQuery, false, processId);
        if (handle == 0) return null;
        try
        {
            for (var size = 8192; ;)
            {
                var buffer = new byte[size];
                fixed (byte* start = buffer)
                {
                    var status = NtQueryInformationProcess(handle, commandLine, start, size, out var needed);
                    if (status == tooSmall && needed > size) { size = needed; continue; }
                    // 開頭是 UNICODE_STRING：長度（位元組）2 個位元組，文字位址在第 8 個位元組
                    return status != 0 ? null : new string(*(char**)(start + 8), 0, *(ushort*)start / 2);
                }
            }
        }
        finally { CloseHandle(handle); }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);
    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint handle);
    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryInformationProcess(nint process, int kind, byte* buffer, int length, out int needed);

    /// <summary>等到有客戶端可連。沒開遊戲時只靠檔案通知，另外每 60 秒看一次，因為通知偶爾會漏。</summary>
    internal static async Task<ClientEndpoint> WaitAsync(ISettingsStore settings, CancellationToken ct)
    {
        while (true)
        {
            var directory = settings.Current.InstallDirectory;
            if (directory is null || !Directory.Exists(directory))
            {
                if (FromProcess() is { } found)
                {
                    settings.Update(s => s with { InstallDirectory = found.Directory });
                    return found.Endpoint;
                }
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                continue;
            }

            using var changed = new SemaphoreSlim(0);
            using var watcher = new FileSystemWatcher(directory, "lockfile") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            FileSystemEventHandler wake = (_, _) => { try { changed.Release(); } catch (ObjectDisposedException) { } };
            watcher.Created += wake;
            watcher.Changed += wake;
            watcher.Renamed += (s, e) => wake(s, e);
            watcher.EnableRaisingEvents = true;
            var quiet = false;
            while (settings.Current.InstallDirectory == directory && Directory.Exists(directory))
            {
                if (FromLockfile(directory) is { } endpoint) return endpoint;
                // 有些版本的 lockfile 是空的；等很久都沒動靜則可能是遊戲搬了位置。這兩種情況才改看命令列
                if ((quiet || new FileInfo(Path.Combine(directory, "lockfile")) is { Exists: true, Length: 0 }) && FromProcess() is { } running)
                {
                    settings.Update(s => s with { InstallDirectory = running.Directory });
                    return running.Endpoint;
                }
                quiet = !await changed.WaitAsync(TimeSpan.FromSeconds(60), ct);
            }
        }
    }
}
