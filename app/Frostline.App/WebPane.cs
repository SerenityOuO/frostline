using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Frostline.App;

/// <summary>主視窗裡的 WebView2。整個物件可以丟掉再重建，所以頁面狀態只靠網址的 # 部分。</summary>
sealed class WebPane : IDisposable
{
    public const string Origin = "https://frostline.local";

    readonly ApiBridge bridge;
    bool closed;

    public WebView2 View { get; } = new();
    /// <summary>網頁送來的訊息（type, data）。</summary>
    public event Action<string, JsonElement>? Message;
    /// <summary>WebView2 自己掛掉，要整個重建。</summary>
    public event Action? Crashed;
    public bool Loaded { get; private set; }
    public int Failures { get; private set; }

    public WebPane(ApiBridge bridge, bool dark)
    {
        this.bridge = bridge;
        SetGround(dark);
        View.SizeChanged += (_, _) => Fit();
    }

    /// <summary>介面放大幾 %。</summary>
    public int Zoom { get => zoom; set { zoom = value; Fit(); } }
    int zoom = 100;
    void Fit() => View.ZoomFactor = Fitting(View.ActualWidth, zoom);

    /// <summary>網頁看寬度換版面（900 以上是大視窗的），放大等於變窄、縮小等於變寬，所以不能越過那條線；小視窗也不能窄到放不下。</summary>
    internal static double Fitting(double width, int percent)
    {
        const double wide = 900, least = 360;
        var asked = percent / 100.0;
        return width <= 0 ? asked : width >= wide ? Math.Min(asked, Math.Max(1, width / (wide + 1))) : Math.Clamp(asked, Math.Min(1, width / (wide - 2)), Math.Max(1, width / least));
    }

    void SetGround(bool dark) => View.DefaultBackgroundColor = dark ? System.Drawing.Color.FromArgb(0x15, 0x1A, 0x21) : System.Drawing.Color.FromArgb(0xEF, 0xF2, 0xF5);

    /// <summary>View 要先放進視窗才能呼叫。</summary>
    public async Task OpenAsync(string hash, string theme)
    {
        // 使用者資料一定要指定位置：預設會放在程式旁邊的 Frostline.exe.WebView2，不在 data 裡
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Paths.Data, "webview"), new CoreWebView2EnvironmentOptions { Language = "zh-TW" });
        if (closed) return;
        try { await View.EnsureCoreWebView2Async(environment); }
        catch (Exception e) when (closed) { Log.Info($"頁面還沒開好就收起來了（{e.GetType().Name}）"); return; }
        if (closed) return;

        var core = View.CoreWebView2;
        var s = core.Settings;
        s.IsNonClientRegionSupportEnabled = false; // 不可以打開：每換一次頁，這條執行緒會被 WebView2 占住約 2 秒，網頁問的都要排隊。拖標題列由網頁說一聲，見 MainWindow.Drag
        s.AreDefaultContextMenusEnabled = s.AreDevToolsEnabled = s.IsStatusBarEnabled = s.IsBuiltInErrorPageEnabled = false;
        s.IsZoomControlEnabled = s.IsPinchZoomEnabled = s.IsSwipeNavigationEnabled = s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsPasswordAutosaveEnabled = s.IsGeneralAutofillEnabled = s.AreHostObjectsAllowed = false;
        s.IsReputationCheckingRequired = false; // 只開自己的頁面，不必把網址送去檢查
        SetTheme(theme);

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnRequest;
        core.WebMessageReceived += OnMessage;
        core.NavigationStarting += (_, e) => e.Cancel = !IsOurs(e.Uri);
        core.FrameNavigationStarting += (_, e) => e.Cancel = !IsOurs(e.Uri);
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenOutside(e.Uri); };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.NavigationCompleted += (_, e) => { Loaded = e.IsSuccess; if (!e.IsSuccess) Log.Warn($"主畫面沒有載入：{e.WebErrorStatus}"); };
        core.ProcessFailed += (_, e) =>
        {
            Log.Warn($"WebView2 的 {e.ProcessFailedKind} 停止了");
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited) Crashed?.Invoke();
        };
        core.Navigate($"{Origin}/index.html{hash}");
    }

    static bool IsOurs(string uri) => uri.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase);

    public IEnumerable<uint> Processes => View.CoreWebView2 is { } core ? core.Environment.GetProcessInfos().Select(p => (uint)p.ProcessId) : [];

    public string Hash => View.CoreWebView2 is { } core && Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) ? uri.Fragment : "";

    public void SetTheme(string theme)
    {
        SetGround(Palette.IsDark(theme));
        // 網頁要等設定讀回來才知道使用者選哪個顏色，先讓系統偏好等於使用者的選擇，第一眼就不會閃
        if (View.CoreWebView2 is { } core)
            core.Profile.PreferredColorScheme = theme switch { "dark" => CoreWebView2PreferredColorScheme.Dark, "light" => CoreWebView2PreferredColorScheme.Light, _ => CoreWebView2PreferredColorScheme.Auto };
    }

    public void Post(string type, object data)
    {
        if (Loaded && !closed) View.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, data }, Json.Options));
    }

    async void OnRequest(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri = e.Request.Uri;
        if (uri.StartsWith("data:") || uri.StartsWith("blob:")) return;
        var environment = View.CoreWebView2.Environment;
        if (!IsOurs(uri)) { e.Response = environment.CreateWebResourceResponse(null, 403, "Blocked", ""); return; }

        var method = e.Request.Method;
        var range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
        using var body = new MemoryStream();
        e.Request.Content?.CopyTo(body);
        var deferral = e.GetDeferral();
        var reply = await Task.Run(() => bridge.HandleAsync(method, new Uri(uri), body.ToArray(), range));
        if (reply.Status >= 500) Failures++;
        try
        {
            if (!closed) e.Response = environment.CreateWebResourceResponse(new MemoryStream(reply.Body), reply.Status, reply.Reason, reply.Headers);
            deferral.Complete(); // 頁面收掉了也要說一聲，不然 WebView2 會等它好幾秒才肯結束
        }
        catch (Exception x) when (x is COMException or InvalidOperationException) { Log.Info($"WebView2 停止時還有一個要求沒回（{x.GetType().Name}）"); }
    }

    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var message = JsonDocument.Parse(e.WebMessageAsJson);
        if (message.RootElement is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
        Message?.Invoke(type.GetString()!, root.TryGetProperty("data", out var data) ? data.Clone() : default);
    }

    /// <summary>外部連結只開 https，用使用者自己的瀏覽器。</summary>
    public static void OpenOutside(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }

    public void Dispose()
    {
        closed = true;
        View.Dispose();
    }
}
