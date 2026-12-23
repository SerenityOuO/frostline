using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Frostline.App.Stream;

/// <summary>直播沒辦法繼續。Message 給使用者看，Detail 寫進紀錄。</summary>
class LiveFailure(string message, string detail) : Exception(message)
{
    public string Detail => detail;
}

sealed class NoScreen() : LiveFailure("找不到主螢幕，請確認螢幕有接好再開直播。", "沒有左上角在 (0,0) 的螢幕");

/// <summary>
/// 用 Windows 內建的桌面複製（DXGI）抓主螢幕，在顯示卡上縮圖、銳化後畫到直播視窗。
/// COM 介面直接用函式表的序號呼叫，不用附帶任何函式庫。
/// </summary>
sealed unsafe class ScreenScaler : IDisposable
{
    const int FramesPerSecond = 30; // Discord 免費版上限 30fps，鎖 30 張直接省一半顯示卡負載

    // 橫向、直向各做一次預先算好權重的 Lanczos3，再做有上下限的銳化
    // ToneMap 把 HDR 桌面（線性、1.0＝80 尼特）換算成一般畫面：SDR 白色對到 1，更亮的部分平滑壓進來，不會整片死白
    static ReadOnlySpan<byte> Hlsl => """
        cbuffer C : register(b0) { float2 srcSize; float2 outSize; int2 curPos; int2 curSize; float2 offset; float curXor; float sharp; float hdrScale; int tapCount; float2 unused; };
        Texture2D<float4> src : register(t0);
        Texture2D<float4> cur : register(t1);
        Texture2D<float> weights : register(t2);

        float4 VS(uint id : SV_VertexID) : SV_Position
        {
            float2 p = float2((id << 1) & 2, id & 2);
            return float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
        }

        float4 ToneMap(float4 pos : SV_Position) : SV_Target
        {
            float3 c = max(src.Load(int3(pos.xy, 0)).rgb, 0) * hdrScale;
            float peak = max(c.r, max(c.g, c.b));
            if (peak > 0.9)
            {
                float over = (peak - 0.9) / 0.1;
                c *= (0.9 + 0.1 * over / (1 + over * 0.9)) / peak;
            }
            c = saturate(c);
            return float4(c <= 0.0031308 ? c * 12.92 : 1.055 * pow(max(c, 1e-6), 1 / 2.4) - 0.055, 1);
        }

        float3 Desktop(int2 p)
        {
            float3 c = src.Load(int3(p, 0)).rgb;
            int2 q = p - curPos;
            if (all(q >= 0) && all(q < curSize))
            {
                float4 k = cur.Load(int3(q, 0));
                c = lerp(abs(c - k.rgb * curXor), k.rgb, k.a);
            }
            return c;
        }

        float4 Horizontal(float4 pos : SV_Position) : SV_Target
        {
            int x = (int)pos.x, y = (int)pos.y, w = (int)srcSize.x - 1;
            int first = (int)weights.Load(int3(x, 0, 0));
            int last = first + tapCount - 1;
            bool hasCur = curSize.y > 0 && y >= curPos.y && y < curPos.y + curSize.y
                && last >= curPos.x && first < curPos.x + curSize.x;
            float3 sum = 0;
            if (hasCur)
            {
                [loop] for (int t = 0; t < tapCount; t++)
                    sum += weights.Load(int3(x, t + 1, 0)) * Desktop(int2(clamp(first + t, 0, w), y));
            }
            else
            {
                [loop] for (int t = 0; t < tapCount; t++)
                    sum += weights.Load(int3(x, t + 1, 0)) * src.Load(int3(clamp(first + t, 0, w), y, 0)).rgb;
            }
            return float4(sum, 1);
        }

        float4 Vertical(float4 pos : SV_Position) : SV_Target
        {
            int x = (int)pos.x, y = (int)pos.y, h = (int)srcSize.y - 1;
            int first = (int)weights.Load(int3(y, 0, 0));
            float3 sum = 0;
            [loop] for (int t = 0; t < tapCount; t++)
                sum += weights.Load(int3(y, t + 1, 0)) * src.Load(int3(x, clamp(first + t, 0, h), 0)).rgb;
            return float4(saturate(sum), 1);
        }

        float3 At(int2 p) { return src.Load(int3(clamp(p, int2(0, 0), (int2)outSize - 1), 0)).rgb; }

        float4 Sharpen(float4 pos : SV_Position) : SV_Target
        {
            int2 p = (int2)(pos.xy - offset);
            float3 c = At(p), a = At(p + int2(0, -1)), b = At(p + int2(0, 1)), d = At(p + int2(-1, 0)), e = At(p + int2(1, 0));
            float3 lo = min(c, min(min(a, b), min(d, e))), hi = max(c, max(max(a, b), max(d, e))), m = (hi - lo) * 0.15;
            return float4(saturate(clamp(c + sharp * (c - (a + b + d + e) / 4), lo - m, hi + m)), 1);
        }
        """u8;

    const int AccessLost = unchecked((int)0x887A0026), WaitTimeout = unchecked((int)0x887A0027);
    const uint Rgba16F = 10, R32F = 41, Bgra8 = 87;
    const uint BindConstant = 4, BindShader = 8, BindTarget = 32;

    static readonly Guid Factory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid Output1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    static readonly Guid Output5 = new("80a07424-ab52-42eb-833c-0c42fd282d98");
    static readonly Guid Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

    readonly int outWidth, outHeight;
    readonly List<nint> fixedObjects = [];  // 和裝置同壽命
    readonly List<nint> sourceObjects = []; // 換解析度時要重建

    nint factory, device, context, output, swapChain, backTarget, constantBuffer;
    nint vertexShader, toneMapShader, horizontalShader, verticalShader, sharpenShader;
    nint duplication, desktop, desktopTarget, desktopView, wideTarget, wideView, smallTarget, smallView;
    nint columnWeights, rowWeights;
    int columnTaps, rowTaps, fitWidth, fitHeight;
    nint cursor, cursorView;
    int cursorWidth, cursorHeight;
    byte[] cursorRaw = [], cursorPixels = [];
    bool pointerVisible, hasImage, hdr;
    string outputName = "";
    long whiteCheckedAt, openFailedAt;
    int whiteChecking;
    volatile float latestHdrScale = 1;
    Constants constants;

    public ScreenScaler(nint window, int width, int height)
    {
        (outWidth, outHeight) = (width, height);
        timeBeginPeriod(1); // 每張之間要等的時間才會準
        try { CreateDevice(window); }
        catch { Dispose(); throw; }
    }

    // ── 裝置 ──

    static void** Table(nint o) => *(void***)o;
    static void Release(nint o) => ((delegate* unmanaged<nint, uint>)Table(o)[2])(o);
    static int As(nint o, in Guid kind, out nint result)
    {
        fixed (Guid* k = &kind) fixed (nint* r = &result) return ((delegate* unmanaged<nint, Guid*, nint*, int>)Table(o)[0])(o, k, r);
    }

    static void Check(int code, string what)
    {
        if (code < 0) throw new LiveFailure("直播畫面出了狀況，先停下來了。再開一次通常就會好。", $"{what}失敗（0x{code:X8}）");
    }

    static nint Keep(List<nint> list, nint o) { list.Add(o); return o; }

    static void ReleaseAll(List<nint> list)
    {
        for (var i = list.Count - 1; i >= 0; i--) Release(list[i]);
        list.Clear();
    }

    void CreateDevice(nint window)
    {
        Check(CreateDXGIFactory1(Factory1, out factory), "啟動顯示卡介面");
        Keep(fixedObjects, factory);
        var adapter = FindPrimary();
        Check(D3D11CreateDevice(adapter, 0, 0, 0x20 /* BGRA */, 0, 0, 7, out device, out _, out context), "建立顯示卡裝置");
        Keep(fixedObjects, device);
        Keep(fixedObjects, context);

        // 略低於遊戲的優先權（-1）：不拖累遊戲，也不至於在吃重的 3D 遊戲裡被餓死掉張
        if (As(device, DxgiDevice, out var dxgi) >= 0)
        {
            _ = ((delegate* unmanaged<nint, int, int>)Table(dxgi)[10])(dxgi, -1);
            Release(dxgi);
        }

        var wanted = new SwapChain { Width = (uint)outWidth, Height = (uint)outHeight, Format = Bgra8, SampleCount = 1, Usage = 0x20, BufferCount = 3, Window = window, Windowed = 1, SwapEffect = 4 /* FLIP_DISCARD */ };
        nint made;
        Check(((delegate* unmanaged<nint, nint, SwapChain*, nint*, int>)Table(factory)[10])(factory, device, &wanted, &made), "建立直播視窗畫面");
        swapChain = Keep(fixedObjects, made);
        _ = ((delegate* unmanaged<nint, nint, uint, int>)Table(factory)[8])(factory, window, 3); // 不要攔 Alt+Enter

        fixed (Guid* kind = &Texture2D) Check(((delegate* unmanaged<nint, uint, Guid*, nint*, int>)Table(swapChain)[9])(swapChain, 0, kind, &made), "取得視窗畫面");
        backTarget = TargetOf(Keep(fixedObjects, made), fixedObjects);

        var buffer = stackalloc uint[] { (uint)sizeof(Constants), 0, BindConstant, 0, 0, 0 };
        Check(((delegate* unmanaged<nint, uint*, nint, nint*, int>)Table(device)[3])(device, buffer, 0, &made), "建立參數");
        constantBuffer = Keep(fixedObjects, made);

        vertexShader = Shader("VS", "vs_5_0", 12);
        toneMapShader = Shader("ToneMap", "ps_5_0", 15);
        horizontalShader = Shader("Horizontal", "ps_5_0", 15);
        verticalShader = Shader("Vertical", "ps_5_0", 15);
        sharpenShader = Shader("Sharpen", "ps_5_0", 15);
    }

    /// <summary>主螢幕的左上角一定在 (0,0)；回傳它接的顯示卡，並記下螢幕。</summary>
    nint FindPrimary()
    {
        nint adapter, screen;
        var desc = stackalloc int[32]; // 名稱 64 位元組、範圍 16、有沒有接上 4、旋轉 4、代碼 8
        for (var a = 0u; ((delegate* unmanaged<nint, uint, nint*, int>)Table(factory)[12])(factory, a, &adapter) >= 0; a++)
        {
            Keep(fixedObjects, adapter);
            for (var i = 0u; ((delegate* unmanaged<nint, uint, nint*, int>)Table(adapter)[7])(adapter, i, &screen) >= 0; i++)
            {
                Keep(fixedObjects, screen);
                if (((delegate* unmanaged<nint, int*, int>)Table(screen)[7])(screen, desc) < 0 || desc[16] != 0 || desc[17] != 0 || desc[20] == 0) continue;
                outputName = new string((char*)desc);
                Check(As(screen, Output1, out output), "讀取主螢幕");
                Keep(fixedObjects, output);
                return adapter;
            }
        }
        throw new NoScreen();
    }

    nint Shader(string entry, string target, int slot)
    {
        nint code, errors, shader;
        int result;
        fixed (byte* text = Hlsl) result = D3DCompile(text, Hlsl.Length, 0, 0, 0, entry, target, 0x8000 /* 最佳化 3 級 */, 0, out code, out errors);
        var message = errors == 0 ? "" : Marshal.PtrToStringAnsi(Pointer(errors));
        if (errors != 0) Release(errors);
        Check(result, $"準備縮圖程式 {entry} {message}");
        result = ((delegate* unmanaged<nint, nint, nint, nint, nint*, int>)Table(device)[slot])(device, Pointer(code), ((delegate* unmanaged<nint, nint>)Table(code)[4])(code), 0, &shader);
        Release(code);
        Check(result, "載入縮圖程式");
        return Keep(fixedObjects, shader);

        static nint Pointer(nint blob) => ((delegate* unmanaged<nint, nint>)Table(blob)[3])(blob);
    }

    nint Texture(int width, int height, uint format, uint bind, List<nint> list)
    {
        nint made;
        var desc = stackalloc uint[] { (uint)width, (uint)height, 1, 1, format, 1, 0, 0, bind, 0, 0 };
        Check(((delegate* unmanaged<nint, uint*, nint, nint*, int>)Table(device)[5])(device, desc, 0, &made), "配置顯示卡記憶體");
        return Keep(list, made);
    }

    nint ViewOf(nint texture, List<nint> list) => View(7, texture, list);   // 給縮圖程式讀
    nint TargetOf(nint texture, List<nint> list) => View(9, texture, list); // 給顯示卡畫
    nint View(int slot, nint texture, List<nint> list)
    {
        nint made;
        Check(((delegate* unmanaged<nint, nint, nint, nint*, int>)Table(device)[slot])(device, texture, 0, &made), "建立畫面檢視");
        return Keep(list, made);
    }

    // ── 來源 ──

    /// <summary>開始抓主螢幕。換解析度、UAC 或切換全螢幕時會暫時抓不到，回傳 false 稍後再試。</summary>
    bool OpenSource()
    {
        CloseSource();
        if (!Duplicate(out var opened)) return false;
        duplication = Keep(sourceObjects, opened);
        var desc = stackalloc uint[9];
        ((delegate* unmanaged<nint, uint*, void>)Table(duplication)[7])(duplication, desc);
        if (desc[7] > 1) throw new LiveFailure("主螢幕轉了方向，直播還不支援。把螢幕轉回橫的再開一次。", $"螢幕旋轉 {desc[7]}");
        hdr = desc[4] == Rgba16F;
        Prepare((int)desc[0], (int)desc[1]);
        return true;
    }

    /// <summary>優先要 HDR 原始資料自己換算；舊式抓法在 HDR 開著時會過亮、亮部爆掉。</summary>
    bool Duplicate(out nint result)
    {
        nint made;
        result = 0;
        if (As(output, Output5, out var output5) >= 0)
        {
            var formats = stackalloc uint[] { Rgba16F, Bgra8 };
            var code = ((delegate* unmanaged<nint, nint, uint, uint, uint*, nint*, int>)Table(output5)[26])(output5, device, 0, 2, formats, &made);
            Release(output5);
            if (code >= 0) { result = made; return true; }
        }
        // 開著 HDR 時不退回舊式抓法，等一下再試，免得又變過亮
        if (HdrInfo.IsOn(outputName) || ((delegate* unmanaged<nint, nint, nint*, int>)Table(output)[22])(output, device, &made) < 0) return false;
        result = made;
        return true;
    }

    /// <summary>等比例放進輸出的大小。</summary>
    internal static (int Width, int Height) Fit(int width, int height, int outWidth, int outHeight)
    {
        var scale = Math.Min((double)outWidth / width, (double)outHeight / height);
        return (Math.Min(outWidth, (int)Math.Round(width * scale)), Math.Min(outHeight, (int)Math.Round(height * scale)));
    }

    void Prepare(int width, int height)
    {
        (fitWidth, fitHeight) = Fit(width, height, outWidth, outHeight);
        (constants.SourceWidth, constants.SourceHeight, constants.OutWidth, constants.OutHeight) = (width, height, fitWidth, fitHeight);
        (constants.OffsetX, constants.OffsetY) = ((outWidth - fitWidth) / 2, (outHeight - fitHeight) / 2);
        constants.Sharp = 0.6f;

        desktop = Texture(width, height, Bgra8, BindShader | BindTarget, sourceObjects);
        if (hdr)
        {
            desktopTarget = TargetOf(desktop, sourceObjects);
            latestHdrScale = 80f / HdrInfo.SdrWhiteNits(outputName);
            whiteCheckedAt = Environment.TickCount64;
        }
        desktopView = ViewOf(desktop, sourceObjects);
        var wide = Texture(fitWidth, height, Rgba16F, BindShader | BindTarget, sourceObjects);
        (wideView, wideTarget) = (ViewOf(wide, sourceObjects), TargetOf(wide, sourceObjects));
        var small = Texture(fitWidth, fitHeight, Rgba16F, BindShader | BindTarget, sourceObjects);
        (smallView, smallTarget) = (ViewOf(small, sourceObjects), TargetOf(small, sourceObjects));

        (columnWeights, columnTaps) = UploadWeights(width, fitWidth);
        (rowWeights, rowTaps) = UploadWeights(height, fitHeight);
    }

    (nint View, int Taps) UploadWeights(int from, int to)
    {
        var (table, taps) = Weights(from, to);
        var texture = Texture(to, taps + 1, R32F, BindShader, sourceObjects);
        fixed (float* data = table) Upload(texture, data, to * sizeof(float));
        return (ViewOf(texture, sourceObjects), taps);
    }

    /// <summary>
    /// 預先算好每個輸出座標的 Lanczos3 權重，畫的時候不用再算 sin 和除法。
    /// 每一欄是一個輸出座標：第一列放從來源的第幾點開始，後面 Taps 列放加起來等於 1 的權重。
    /// </summary>
    internal static (float[] Table, int Taps) Weights(int from, int to)
    {
        var ratio = (double)from / to;
        var spread = Math.Max(ratio, 1);
        var columns = new (int First, double[] Weights)[to];
        for (var p = 0; p < to; p++)
        {
            var center = (p + 0.5) * ratio - 0.5;
            int first = (int)Math.Ceiling(center - 3 * spread), last = (int)Math.Floor(center + 3 * spread);
            var w = Enumerable.Range(first, Math.Max(1, last - first + 1)).Select(i => Lanczos3((i - center) / spread)).ToArray();
            var total = w.Sum();
            int start = 0, end = w.Length - 1;
            while (start < end && Math.Abs(w[start]) < 1e-7) start++;
            while (end > start && Math.Abs(w[end]) < 1e-7) end--;
            columns[p] = (first + start, w[start..(end + 1)].Select(x => total == 0 ? x : x / total).ToArray());
        }
        var taps = columns.Max(c => c.Weights.Length);
        var table = new float[to * (taps + 1)];
        for (var p = 0; p < to; p++)
        {
            table[p] = columns[p].First;
            for (var t = 0; t < columns[p].Weights.Length; t++) table[(t + 1) * to + p] = (float)columns[p].Weights[t];
        }
        return (table, taps);
    }

    static double Lanczos3(double x)
    {
        x = Math.Abs(x);
        if (x < 1e-6) return 1;
        if (x >= 3) return 0;
        var a = Math.PI * x;
        return 3 * Math.Sin(a) * Math.Sin(a / 3) / (a * a);
    }

    /// <summary>「SDR 內容亮度」滑桿隨時可能被調整，直播中也要跟上；在背景查才不會卡住畫面。</summary>
    void FollowWhite()
    {
        constants.HdrScale = latestHdrScale;
        if (Environment.TickCount64 - whiteCheckedAt <= 5000) return;
        whiteCheckedAt = Environment.TickCount64;
        if (Interlocked.Exchange(ref whiteChecking, 1) != 0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { latestHdrScale = 80f / HdrInfo.SdrWhiteNits(outputName); }
            finally { Volatile.Write(ref whiteChecking, 0); }
        });
    }

    void CloseSource()
    {
        ReleaseAll(sourceObjects);
        duplication = 0;
        hasImage = false;
    }

    /// <summary>主螢幕換成別台了，或是螢幕拔掉又接回來，手上這個一直打不開：要整個重來。</summary>
    public bool IsStale()
    {
        if (PrimaryName() is { } name && name != outputName) return true;
        return openFailedAt != 0 && Environment.TickCount64 - openFailedAt > 3000 && ((delegate* unmanaged<nint, int>)Table(factory)[13])(factory) == 0;
    }

    static string? PrimaryName()
    {
        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        return GetMonitorInfoW(MonitorFromPoint(default, 1 /* 主螢幕 */), &info) ? new string(info.Name) : null;
    }

    // ── 每一張 ──

    /// <summary>一直畫到 stop 說停。</summary>
    public void Run(Func<bool> stop)
    {
        var clock = Stopwatch.StartNew();
        double interval = 1000.0 / FramesPerSecond, next = 0;
        while (!stop())
        {
            if (duplication == 0)
            {
                if (IsStale()) return;
                if (!OpenSource())
                {
                    if (openFailedAt == 0) openFailedAt = Environment.TickCount64;
                    Thread.Sleep(200);
                    continue;
                }
                openFailedAt = 0;
            }

            FrameInfo info;
            nint resource;
            var code = ((delegate* unmanaged<nint, uint, FrameInfo*, nint*, int>)Table(duplication)[8])(duplication, 100, &info, &resource);
            if (code == WaitTimeout) continue; // 畫面沒變就不用重畫
            if (code == AccessLost) { CloseSource(); continue; }
            Check(code, "抓取螢幕");
            var changed = !hasImage || info.LastPresentTime != 0 || info.LastMouseUpdateTime != 0;
            try
            {
                if (info.LastPresentTime != 0 || !hasImage)
                {
                    // 抓到的是 DXGI 介面，要先轉成 D3D11 貼圖才能複製
                    Check(As(resource, Texture2D, out var image), "讀取螢幕畫面");
                    try { TakeImage(image); }
                    finally { Release(image); }
                    hasImage = true;
                }
                UpdatePointer(info);
            }
            finally
            {
                Release(resource);
                _ = ((delegate* unmanaged<nint, int>)Table(duplication)[14])(duplication);
            }
            if (!changed) continue;

            Draw();
            var now = clock.Elapsed.TotalMilliseconds;
            next = Math.Max(next + interval, now);
            if ((int)(next - now) is > 0 and var wait) Thread.Sleep(wait);
        }
    }

    /// <summary>一般畫面直接複製；HDR 在換算時順便存成一般畫面，省掉一次 4K 高精度複製。</summary>
    void TakeImage(nint image)
    {
        if (!hdr)
        {
            ((delegate* unmanaged<nint, nint, nint, void>)Table(context)[47])(context, desktop, image);
            return;
        }
        FollowWhite();
        List<nint> view = [];
        try
        {
            ViewOf(image, view);
            Bind();
            Pass(toneMapShader, view[0], 0, desktopTarget, 0, 0, (int)constants.SourceWidth, (int)constants.SourceHeight);
        }
        finally { ReleaseAll(view); }
    }

    void UpdatePointer(in FrameInfo info)
    {
        if (info.LastMouseUpdateTime != 0)
        {
            pointerVisible = info.PointerVisible != 0;
            (constants.CursorX, constants.CursorY) = (info.PointerX, info.PointerY);
        }
        if (info.PointerShapeSize == 0) return;

        if (cursorRaw.Length < info.PointerShapeSize) cursorRaw = new byte[info.PointerShapeSize];
        ShapeInfo shape;
        uint required;
        fixed (byte* raw = cursorRaw)
            if (((delegate* unmanaged<nint, uint, byte*, uint*, ShapeInfo*, int>)Table(duplication)[11])(duplication, (uint)cursorRaw.Length, raw, &required, &shape) < 0) return;

        var mono = shape.Type == 1;
        int width = (int)shape.Width, height = (int)shape.Height / (mono ? 2 : 1), pitch = (int)shape.Pitch;
        if (cursorPixels.Length < width * height * 4) cursorPixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var to = cursorPixels.AsSpan((y * width + x) * 4, 4);
                if (mono)
                {
                    // 上半是遮罩、下半是反相；不透明時直接蓋上黑或白
                    var bit = 0x80 >> (x & 7);
                    to[..3].Fill((byte)((cursorRaw[(y + height) * pitch + x / 8] & bit) != 0 ? 255 : 0));
                    to[3] = (byte)((cursorRaw[y * pitch + x / 8] & bit) != 0 ? 0 : 255);
                }
                else
                {
                    cursorRaw.AsSpan(y * pitch + x * 4, 4).CopyTo(to);
                    if (shape.Type == 4) to[3] = (byte)(255 - to[3]);
                }
            }

        if (cursor == 0 || width != cursorWidth || height != cursorHeight)
        {
            ReleaseCursor();
            List<nint> made = [];
            cursor = Texture(width, height, Bgra8, BindShader, made);
            cursorView = ViewOf(cursor, made);
            (cursorWidth, cursorHeight) = (width, height);
        }
        fixed (byte* pixels = cursorPixels) Upload(cursor, pixels, width * 4);
        constants.CursorXor = shape.Type == 2 ? 0 : 1;
    }

    void ReleaseCursor()
    {
        if (cursorView != 0) Release(cursorView);
        if (cursor != 0) Release(cursor);
        cursorView = cursor = 0;
    }

    void Draw()
    {
        var show = pointerVisible && cursorView != 0;
        (constants.CursorWidth, constants.CursorHeight) = show ? (cursorWidth, cursorHeight) : (0, 0);
        constants.Taps = columnTaps;
        Bind();
        Pass(horizontalShader, desktopView, columnWeights, wideTarget, 0, 0, fitWidth, (int)constants.SourceHeight);
        if (rowTaps != columnTaps)
        {
            constants.Taps = rowTaps;
            UploadConstants();
        }
        Pass(verticalShader, wideView, rowWeights, smallTarget, 0, 0, fitWidth, fitHeight);
        if (fitWidth != outWidth || fitHeight != outHeight)
        {
            var black = stackalloc float[] { 0, 0, 0, 1 };
            ((delegate* unmanaged<nint, nint, float*, void>)Table(context)[50])(context, backTarget, black);
        }
        Pass(sharpenShader, smallView, 0, backTarget, (int)constants.OffsetX, (int)constants.OffsetY, fitWidth, fitHeight);
        Check(((delegate* unmanaged<nint, uint, uint, int>)Table(swapChain)[8])(swapChain, 0, 0), "更新直播視窗");
    }

    void Upload(nint resource, void* data, int rowPitch) =>
        ((delegate* unmanaged<nint, nint, uint, nint, void*, uint, uint, void>)Table(context)[48])(context, resource, 0, 0, data, (uint)rowPitch, 0);

    void UploadConstants() { fixed (Constants* data = &constants) Upload(constantBuffer, data, 0); }

    void Bind()
    {
        UploadConstants();
        ((delegate* unmanaged<nint, uint, void>)Table(context)[24])(context, 4); // 三角形
        ((delegate* unmanaged<nint, nint, nint, uint, void>)Table(context)[11])(context, vertexShader, 0, 0);
        fixed (nint* buffer = &constantBuffer) ((delegate* unmanaged<nint, uint, uint, nint*, void>)Table(context)[16])(context, 0, 1, buffer);
    }

    void Pass(nint shader, nint source, nint weights, nint target, int x, int y, int width, int height)
    {
        var setViews = (delegate* unmanaged<nint, uint, uint, nint*, void>)Table(context)[8];
        var views = stackalloc nint[] { 0, 0, 0 };
        setViews(context, 0, 3, views); // 先放開，避免同一張圖同時讀和寫
        ((delegate* unmanaged<nint, uint, nint*, nint, void>)Table(context)[33])(context, 1, &target, 0);
        (views[0], views[1], views[2]) = (source, cursorView, weights);
        setViews(context, 0, 3, views);
        var viewport = stackalloc float[] { x, y, width, height, 0, 1 };
        ((delegate* unmanaged<nint, uint, float*, void>)Table(context)[44])(context, 1, viewport);
        ((delegate* unmanaged<nint, nint, nint, uint, void>)Table(context)[9])(context, shader, 0, 0);
        ((delegate* unmanaged<nint, uint, uint, void>)Table(context)[13])(context, 3, 0);
    }

    public void Dispose()
    {
        if (context != 0) ((delegate* unmanaged<nint, void>)Table(context)[110])(context); // ClearState
        ReleaseCursor();
        CloseSource();
        if (context != 0) ((delegate* unmanaged<nint, void>)Table(context)[111])(context); // Flush
        ReleaseAll(fixedObjects);
        context = 0;
        timeEndPeriod(1);
    }

    // ── 系統 ──

    [StructLayout(LayoutKind.Sequential)]
    struct SwapChain
    {
        public uint Width, Height, RefreshNum, RefreshDen, Format, Scanline, Scaling, SampleCount, SampleQuality, Usage, BufferCount;
        public nint Window;
        public int Windowed;
        public uint SwapEffect, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FrameInfo
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedMasked, PointerX, PointerY, PointerVisible;
        public uint MetadataSize, PointerShapeSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ShapeInfo { public uint Type, Width, Height, Pitch; public int HotX, HotY; }

    [StructLayout(LayoutKind.Sequential)]
    struct Constants
    {
        public float SourceWidth, SourceHeight, OutWidth, OutHeight;
        public int CursorX, CursorY, CursorWidth, CursorHeight;
        public float OffsetX, OffsetY, CursorXor, Sharp, HdrScale;
        public int Taps;
        public float Unused1, Unused2;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public PixelRect Whole, Work; public uint Flags; public fixed char Name[32]; }

    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(in Guid kind, out nint factory);
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(nint adapter, uint driver, nint software, uint flags, nint levels, uint levelCount, uint sdk, out nint device, out uint level, out nint context);
    [DllImport("d3dcompiler_47.dll")]
    static extern int D3DCompile(byte* text, nint length, nint name, nint defines, nint include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out nint code, out nint errors);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint milliseconds);
    [DllImport("user32.dll")] static extern nint MonitorFromPoint(PixelPoint point, uint fallback);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint monitor, MonitorInfo* info);
}
