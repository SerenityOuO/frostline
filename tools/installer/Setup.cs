// 霜線的安裝檔：把包在自己裡面的 payload.zip 解開、建捷徑、打開霜線。
// 用 Windows 內建的 .NET Framework 4 編譯與執行，所以別人不用先裝任何東西。語法只能用到 C# 5。
//   Frostline-Setup.exe [/dir:資料夾] [/quiet] [/norun] [/noshortcut | /shortcuts:放捷徑的資料夾]
// 霜線更新自己時用的是另一條路（/update），寫在 Update.cs。版本號由 tools/package.ps1 給。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("霜線 安裝程式")]
[assembly: AssemblyProduct("霜線")]

static class Setup
{
    static string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Frostline");
    static bool quiet, noRun;
    static string[] shortcuts = { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.Programs) };

    [STAThread]
    static int Main(string[] args)
    {
        if (Array.IndexOf(args, "/update") >= 0) return Update.Run(args);
        foreach (var a in args)
        {
            if (a.StartsWith("/dir:", StringComparison.OrdinalIgnoreCase)) target = Path.GetFullPath(a.Substring(5).Trim('"'));
            else if (a.Equals("/quiet", StringComparison.OrdinalIgnoreCase)) quiet = true;
            else if (a.Equals("/noshortcut", StringComparison.OrdinalIgnoreCase)) shortcuts = new string[0];
            else if (a.StartsWith("/shortcuts:", StringComparison.OrdinalIgnoreCase)) shortcuts = new[] { Path.GetFullPath(a.Substring(11).Trim('"')) };
            else if (a.Equals("/norun", StringComparison.OrdinalIgnoreCase)) noRun = true;
        }
        if (quiet)
        {
            try { Install(delegate { }); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var window = new Progress()) { Application.Run(window); return window.Ok ? 0 : 1; }
    }

    static string Exe { get { return Path.Combine(target, "Frostline.exe"); } }

    /// <summary>這個位置的霜線還有任何一個在跑，包括直播那種背景行程。</summary>
    internal static bool Running(string exe)
    {
        foreach (var p in Process.GetProcessesByName("Frostline"))
            using (p) if (Is(p, exe)) return true;
        return false;
    }
    internal static bool Is(Process p, string exe)
    {
        try { return string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase); }
        catch (Win32Exception) { }
        catch (InvalidOperationException) { }
        catch (NullReferenceException) { } // 正在打開或正在結束的那一瞬間，.NET 拿不到它的檔案，連 MainModule 裡面都是空的
        return false;
    }

    /// <summary>
    /// 先整份解到旁邊，成功了才換上去；換到一半失敗就把舊的放回來。data（設定與紀錄）永遠不動。
    /// 防毒會打開剛解出來的檔案來掃，那一下子改不了名、也刪不掉，所以都用 Update 那套「等一下再試」（沒有的話，大約六次會有一次裝不起來）。
    /// </summary>
    static void Install(Action<int> report)
    {
        if (Running(Exe)) throw new InvalidOperationException("霜線正在執行。請在螢幕右下角的霜線圖示按右鍵，選「結束」，再裝一次。");
        // 資料夾裡已經有別的東西就不動，免得把別人的檔案換掉
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any() && !File.Exists(Exe) && !Directory.Exists(Path.Combine(target, Update.Folder))) // 更新到一半斷電時沒有 Frostline.exe，那是我們自己的
            throw new InvalidOperationException("這個資料夾裡已經有別的檔案，沒有安裝：\n" + target);

        string fresh = target + ".new", old = target + ".old";
        if (Directory.Exists(old)) throw new InvalidOperationException("上次更新沒有完成，舊版還留在：\n" + old + "\n請先確認裡面的東西，再把它移走。");
        Update.Remove(fresh);
        Unpack(fresh, report);

        Directory.CreateDirectory(target);
        Directory.CreateDirectory(old);
        var gone = new List<string>();
        var placed = new List<string>();
        try
        {
            foreach (var path in Directory.GetFileSystemEntries(target))
            {
                var name = Path.GetFileName(path);
                if (name.Equals("data", StringComparison.OrdinalIgnoreCase)) continue;
                Update.Move(path, Path.Combine(old, name), 10);
                gone.Add(name);
            }
            foreach (var path in Directory.GetFileSystemEntries(fresh))
            {
                var name = Path.GetFileName(path);
                Update.Move(path, Path.Combine(target, name), 10);
                placed.Add(name);
            }
        }
        catch
        {
            foreach (var name in placed) Update.Move(Path.Combine(target, name), Path.Combine(fresh, name), 60);
            foreach (var name in gone) Update.Move(Path.Combine(old, name), Path.Combine(target, name), 60);
            Directory.Delete(old);
            throw;
        }
        Update.Remove(fresh);
        Update.Remove(old);

        // 程式已經裝好了，捷徑建不起來不算失敗
        foreach (var place in shortcuts)
            try { Shortcut(place); }
            catch (Exception e) { Console.Error.WriteLine("沒有建立捷徑：" + e.Message); }
        report(100);
    }

    internal static void Unpack(string folder, Action<int> report)
    {
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            long total = Math.Max(1, zip.Entries.Sum(e => e.Length)), done = 0;
            foreach (var entry in zip.Entries)
            {
                // 壓縮檔裡最外層是 Frostline/，拿掉
                var name = entry.FullName.Replace('\\', '/');
                name = name.Substring(name.IndexOf('/') + 1);
                if (name == "" || name.EndsWith("/")) continue;
                var path = Path.GetFullPath(Path.Combine(root, name));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("安裝檔內容不對，請重新下載。");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                Update.Try(6, () => entry.ExtractToFile(path, true)); // 寫完還要改日期，那時也可能被占著
                if (new FileInfo(path).Length != entry.Length) throw new InvalidDataException("安裝檔不完整，請重新下載。");
                done += entry.Length;
                report((int)(done * 95 / total));
            }
        }
    }

    static void Shortcut(string place)
    {
        // 非中文的 Windows 上，這個介面存不了中文檔名：先用英文名稱存好，再改名放過去
        var draft = Path.Combine(target, "Frostline.lnk");
        var type = Type.GetTypeFromProgID("WScript.Shell");
        var shell = Activator.CreateInstance(type);
        var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { draft });
        Action<string, string> set = (name, value) => link.GetType().InvokeMember(name, BindingFlags.SetProperty, null, link, new object[] { value });
        set("TargetPath", Exe);
        set("WorkingDirectory", target);
        set("Description", "霜線：海克斯大亂鬥的小幫手");
        link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        File.Copy(draft, Path.Combine(place, "霜線.lnk"), true);
        File.Delete(draft);
    }

    /// <summary>霜線的畫面靠微軟的 WebView2。Windows 11 內建，少數 Windows 10 沒有。</summary>
    static bool HasWebView()
    {
        const string id = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        foreach (var key in new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\" + id, @"HKEY_LOCAL_MACHINE\SOFTWARE\" + id, @"HKEY_CURRENT_USER\Software\" + id })
        {
            var version = Registry.GetValue(key, "pv", null) as string;
            if (!string.IsNullOrEmpty(version) && version != "0.0.0.0") return true;
        }
        return false;
    }

    sealed class Progress : Form
    {
        public bool Ok;
        readonly Label status = new Label();
        readonly Panel bar = new Panel(), fill = new Panel();

        public Progress()
        {
            // 下面的大小都是 100% 縮放時的，高解析度螢幕由 WinForms 照比例放大
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "安裝霜線";
            ClientSize = new Size(460, 190);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(21, 28, 36);
            ForeColor = Color.FromArgb(232, 238, 242);
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            var title = new Label { Text = "霜線", Font = new Font("Microsoft JhengHei UI", 24, FontStyle.Bold), Location = new Point(28, 24), AutoSize = true };
            status.Text = "正在準備…";
            status.Font = new Font("Microsoft JhengHei UI", 10);
            status.SetBounds(32, 90, 400, 26);
            bar.SetBounds(32, 128, 396, 8);
            bar.BackColor = Color.FromArgb(42, 53, 65);
            fill.SetBounds(0, 0, 0, 8);
            fill.BackColor = Color.FromArgb(91, 183, 222);
            bar.Controls.Add(fill);
            Controls.AddRange(new Control[] { title, status, bar });
            ResumeLayout(false);
            PerformLayout();
            Shown += delegate { Start(); };
        }

        void Start()
        {
            var work = new BackgroundWorker { WorkerReportsProgress = true };
            work.DoWork += delegate { Install(work.ReportProgress); };
            work.ProgressChanged += (s, e) => { fill.Width = bar.Width * e.ProgressPercentage / 100; status.Text = "正在安裝… " + e.ProgressPercentage + "%"; };
            work.RunWorkerCompleted += (s, e) => Done(e.Error);
            FormClosing += (s, e) => { if (work.IsBusy) e.Cancel = true; };
            work.RunWorkerAsync();
        }

        void Done(Exception error)
        {
            if (error != null)
            {
                status.Text = "沒有裝成功";
                if (MessageBox.Show(this, error.Message, "霜線", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning) == DialogResult.Retry) Start();
                else Close();
                return;
            }
            Ok = true;
            status.Text = "好了，正在打開霜線";
            if (!HasWebView() && MessageBox.Show(this, "這台電腦少了微軟的 WebView2，霜線會沒有畫面。\n要打開微軟的下載頁嗎？", "霜線", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/");
            if (!noRun) Process.Start(new ProcessStartInfo(Exe) { WorkingDirectory = target });
            Close();
        }
    }
}
