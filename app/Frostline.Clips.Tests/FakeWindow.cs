using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Frostline.Clips.Tests;

/// <summary>
/// 假的遊戲視窗：和遊戲一樣用顯示卡直接畫，最上面有一條「時間條碼」，錄下來的每一格都解得出原本是哪一毫秒。
/// 視窗幾乎全透明，滑鼠會穿過去，也不會搶走焦點，不打擾正在用電腦的人。
/// </summary>
sealed unsafe class FakeWindow : IDisposable
{
    public const string Title = "Frostline fake game";
    public const int Bits = 24, BarHeight = 48;
    public static readonly (byte R, byte G, byte B)[] Colors = [(0, 0, 0), (255, 255, 255), (128, 128, 128), (200, 40, 40), (40, 200, 40), (40, 40, 200), (230, 190, 80), (20, 60, 70)];

    readonly Thread thread;
    readonly ManualResetEventSlim ready = new();
    volatile bool stop;
    Exception? problem;

    public nint Handle { get; set; }
    public int Frames { get; set; }
    /// <summary>歸零以來，隔最久的兩張差幾毫秒。平均張數沒變但偶爾卡一下，看這個才看得出來。</summary>
    public double Longest { get; set; }

    /// <param name="flash">這個時間（毫秒）畫面要不要閃白，用來對聲音。</param>
    /// <param name="bar">技能列是最大時的幾倍；0＝不畫。</param>
    /// <param name="load">每個像素多算幾圈，把顯示卡吃滿，量錄影會不會拖慢遊戲用。</param>
    /// <param name="cap">一秒最多畫幾張，和遊戲設了上限一樣；0＝有多快畫多快。只有 load 大於 0 才算數</param>
    /// <param name="kind">視窗類別，不寫就每個行程不一樣</param>
    public FakeWindow(int width, int height, Func<double, bool>? flash = null, int load = 0, double bar = 0, int cap = 0, string? kind = null)
    {
        thread = new(() =>
        {
            try { Run(width, height, flash ?? (_ => false), load, bar, cap, kind ?? "FrostlineFakeGame" + Environment.ProcessId); }
            catch (Exception e) { problem = e; ready.Set(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        if (problem is not null) throw new InvalidOperationException("假視窗開不起來：" + problem.Message, problem);
    }

    public static double UnixMilliseconds => (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds;

    void Run(int width, int height, Func<double, bool> flash, int load, double bar, int cap, string name)
    {
        SetThreadDpiAwarenessContext(-4);
        fixed (char* text = name)
        {
            var kind = new WindowClass { Size = (uint)sizeof(WindowClass), Run = &Procedure, Name = text };
            RegisterClassExW(&kind);
        }
        // 分層＋滑鼠穿透＋不搶焦點＋不出現在工作列＋最上層
        Handle = CreateWindowExW(0x80000 | 0x20 | 0x8000000 | 0x80 | 8, name, Title, 0x80000000, 0, 0, width, height, 0, 0, 0, 0);
        SetLayeredWindowAttributes(Handle, 0, 1, 2);
        ShowWindow(Handle, 8);

        nint made, device, context, factory, chain;
        Check(CreateDXGIFactory1(new("770aae78-f26f-4dba-a829-253c83d1b387"), out factory));
        Check(D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out device, out _, out context));
        var wanted = new SwapChain { Width = (uint)width, Height = (uint)height, Format = 87, Samples = 1, Usage = 0x20, Buffers = 3, Window = Handle, Windowed = 1, Effect = 4 };
        Check(((delegate* unmanaged<nint, nint, SwapChain*, nint*, int>)Table(factory)[10])(factory, device, &wanted, &chain));
        var texture = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        Check(((delegate* unmanaged<nint, uint, Guid*, nint*, int>)Table(chain)[9])(chain, 0, &texture, &made));
        var back = made;
        Check(((delegate* unmanaged<nint, nint, nint, nint*, int>)Table(device)[9])(device, back, 0, &made));
        var view = made;
        var better = new Guid("bb2c6faa-b5fb-4082-8e6b-388b8cfa90e1");
        Check(((delegate* unmanaged<nint, Guid*, nint*, int>)Table(context)[0])(context, &better, &made));
        var context1 = made;

        if (load > 0) Prepare();
        void Prepare()
        {
            var source = System.Text.Encoding.ASCII.GetBytes($$"""
                float4 V(uint id : SV_VertexID) : SV_Position { return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1); }
                float4 P(float4 p : SV_Position) : SV_Target { float3 c = p.xyz * .001; [loop] for (int i = 0; i < {{load}}; i++) c = sin(c.yzx * 1.7 + c) * .9 + .1; return float4(c, 1); }
                """);
            nint Shader(string entry, string kind, int slot)
            {
                nint code, shader;
                fixed (byte* text = source) Check(D3DCompile(text, source.Length, 0, 0, 0, entry, kind, 0, 0, out code, out _));
                Check(((delegate* unmanaged<nint, nint, nint, nint, nint*, int>)Table(device)[slot])(device, ((delegate* unmanaged<nint, nint>)Table(code)[3])(code), ((delegate* unmanaged<nint, nint>)Table(code)[4])(code), 0, &shader));
                return shader;
            }
            ((delegate* unmanaged<nint, nint, nint, uint, void>)Table(context)[11])(context, Shader("V", "vs_5_0", 12), 0, 0);
            ((delegate* unmanaged<nint, nint, nint, uint, void>)Table(context)[9])(context, Shader("P", "ps_5_0", 15), 0, 0);
            ((delegate* unmanaged<nint, uint, void>)Table(context)[24])(context, 4);
            var area = stackalloc float[] { 0, 0, width, height, 0, 1 };
            ((delegate* unmanaged<nint, uint, float*, void>)Table(context)[44])(context, 1, area);
        }

        void Fill(float r, float g, float b, ReadOnlySpan<Box> boxes)
        {
            var color = stackalloc float[] { r, g, b, 1 };
            fixed (Box* first = boxes) ((delegate* unmanaged<nint, nint, float*, Box*, uint, void>)Table(context1)[132])(context1, view, color, first, (uint)boxes.Length);
        }
        // 座標是真的 4K 畫面、介面大小開到最大時量的
        Box Bar(int left, int top, int right, int bottom) => new(X(left), Y(top), X(right), Y(bottom));
        int X(int x) => (int)Math.Round(width / 2.0 + (x - 1920) * bar * height / 2160);
        int Y(int y) => (int)Math.Round(height - (2160 - y) * bar * height / 2160);
        Box Cell(int index, int count, int top, int bottom) => new(index * width / count, top, (index + 1) * width / count, bottom);

        var (begun, unix) = (Stopwatch.GetTimestamp(), UnixMilliseconds);
        var due = 0d;
        List<Box> on = [];
        var previous = begun;
        while (!stop)
        {
            while (PeekMessageW(out var message, 0, 0, 0, 1)) DispatchMessageW(message);
            var time = unix + Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
            Box[] all = [new(0, 0, width, height)];
            var white = flash(time);
            Fill(white ? 1 : 0, white ? 1 : 0, white ? 1 : 0, all);
            on.Clear();
            for (var i = 0; i < Bits; i++) if ((((long)time >> i) & 1) == 1) on.Add(Cell(i, Bits, 0, BarHeight));
            Fill(0, 0, 0, [new(0, 0, width, BarHeight)]);
            Fill(1, 1, 1, CollectionsMarshal.AsSpan(on));
            for (var i = 0; i < Colors.Length; i++) Fill(Colors[i].R / 255f, Colors[i].G / 255f, Colors[i].B / 255f, [Cell(i, Colors.Length, height / 2, height * 3 / 4)]);
            if (bar > 0)
            {
                Fill(14 / 255f, 40 / 255f, 44 / 255f, [Bar(1037, 1860, 2665, 2160)]);
                Fill(1, 0, 1, [Bar(1040, 1880, 1070, 2160)]);   // 最左邊和最右邊各一條，看有沒有被切掉
                Fill(0, 1, 1, [Bar(2670, 1880, 2700, 2160)]);   // 技能列外面，不該出現在直式裡
                Fill(150 / 255f, 128 / 255f, 72 / 255f, [Bar(1290, 1854, 2640, 1860), Bar(2235, 1860, 2241, 2160), Bar(2659, 1860, 2665, 2160)]);
            }
            if (load > 0) // 最後才畫：先畫的話會被整片蓋掉，顯示卡可能乾脆不算
            {
                var target = view; // 每次送出畫面後都要重新接上
                ((delegate* unmanaged<nint, uint, nint*, nint, void>)Table(context)[33])(context, 1, &target, 0);
                ((delegate* unmanaged<nint, uint, uint, void>)Table(context)[13])(context, 3, 0);
            }
            Check(((delegate* unmanaged<nint, uint, uint, int>)Table(chain)[8])(chain, load > 0 ? 0u : 1, 0)); // 平常跟著螢幕更新；要量速度時有多快畫多快
            Frames++;
            ready.Set();
            if (cap > 0)
            {
                due = Math.Max(due + 1d / cap, Stopwatch.GetElapsedTime(begun).TotalSeconds); // 晚了就算了，不會畫快一點補回來
                while (Stopwatch.GetElapsedTime(begun).TotalSeconds < due) Thread.SpinWait(20);
            }
            var shown = Stopwatch.GetTimestamp();
            Longest = Math.Max(Longest, Stopwatch.GetElapsedTime(previous, shown).TotalMilliseconds);
            previous = shown;
        }
        foreach (var item in (nint[])[context1, view, back, chain, context, device, factory]) ((delegate* unmanaged<nint, uint>)Table(item)[2])(item);
        DestroyWindow(Handle);
    }

    public void Dispose()
    {
        stop = true;
        thread.Join(3000);
        ready.Dispose();
    }

    static void Check(int code) { if (code < 0) Marshal.ThrowExceptionForHR(code); }
    static nint* Table(nint thing) => *(nint**)thing;
    [UnmanagedCallersOnly] static nint Procedure(nint window, uint message, nint a, nint b) => DefWindowProcW(window, message, a, b);

    readonly record struct Box(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential)] struct SwapChain { public uint Width, Height, RateTop, RateBottom, Format, Scan, Scaling, Samples, Quality, Usage, Buffers; public nint Window; public int Windowed; public uint Effect, Flags; }
    [StructLayout(LayoutKind.Sequential)] struct WindowClass { public uint Size, Style; public delegate* unmanaged<nint, uint, nint, nint, nint> Run; public int A, B; public nint Instance, Icon, Cursor, Background; public char* Menu, Name; public nint Small; }
    [StructLayout(LayoutKind.Sequential)] struct Message { public nint Window; public uint Id; public nint A, B; public uint Time; public int X, Y; }

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)] static extern int D3DCompile(byte* text, nint length, nint name, nint defines, nint include, string entry, string target, uint flags, uint effect, out nint code, out nint errors);
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(in Guid kind, out nint factory);
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(nint adapter, uint driver, nint software, uint flags, nint levels, uint levelCount, uint sdk, out nint device, out uint level, out nint context);
    [DllImport("user32.dll")] static extern ushort RegisterClassExW(WindowClass* kind);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(uint ex, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] static extern nint DefWindowProcW(nint window, uint message, nint a, nint b);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int how);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out Message message, nint window, uint first, uint last, uint remove);
    [DllImport("user32.dll")] static extern nint DispatchMessageW(in Message message);
    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);
}
