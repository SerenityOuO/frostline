namespace Frostline.Vision;

/// <summary>
/// 從畫面上認出現在可以選的是哪幾個海克斯，和它們這一刻看不看得到。平常只看一條線，選擇畫面開了才讀標題；
/// 之後每次只看兩條線，標題沒變就沿用上次的結果。做法與測試數字見 docs/海克斯辨識.md。
/// </summary>
public sealed class AugmentReader : IAugmentReader
{
    /// <summary>探測到的卡片中心每次會差一點；差超過這麼多（單位 H）才是卡片真的不在那裡。</summary>
    const double Settled = 0.006;
    /// <summary>面板剛出現、卡片還在動，隔多久再看一次；最多等多久。位置對不上也是等這麼久才相信。</summary>
    static readonly TimeSpan Again = TimeSpan.FromMilliseconds(50), Patience = TimeSpan.FromSeconds(1);
    /// <summary>卡片的張數和記得的不同，要連續這麼久才相信：遊戲畫面偶爾有一瞬間也像好幾張卡。</summary>
    static readonly TimeSpan Swapped = TimeSpan.FromSeconds(0.2);
    /// <summary>收起來的時候，藍色按鈕隔這麼久看一次就夠。每次都看，桌面為了截圖要多花快一倍的力氣。</summary>
    static readonly TimeSpan ButtonEvery = TimeSpan.FromSeconds(0.25);
    /// <summary>面板開著、標籤卻少了這麼久，就不是重抽或翻牌，記一行才查得到原因；一場最多記幾行。</summary>
    static readonly TimeSpan TooLong = TimeSpan.FromSeconds(2);
    const int MostGaps = 5;

    readonly IGameScreen screen;
    readonly Func<Recognize?> load;
    readonly TimeProvider time;
    readonly SemaphoreSlim turn = new(1, 1);

    Recognize? ocr;
    bool noOcr;              // 系統沒有繁體中文辨識，不用再試
    bool reported;           // 同一場只記一次失敗，免得每半秒寫一行
    AugmentNameMatcher? matcher;
    (int Width, int Height) size;
    double? shift;           // 標題比預期位置低多少。整場沿用，讀不到任何一張才重找
    AugmentPanel? panel;     // 最近開過的選擇畫面，收起來也留著
    long? elsewhere;         // 從什麼時候開始，探測到的卡片都不在記得的位置
    long? failing;           // 從什麼時候開始，每一次都失敗
    long? buttonAt;          // 收起來時，上一次看到藍色按鈕的時間
    long? missing;           // 從什麼時候開始，面板開著卻有卡片沒有標籤
    int gaps;                // 這一場記了幾次
    byte[] line = [], tall = [];

    public AugmentReader() : this(new GameScreen(), WindowsOcr.Load, TimeProvider.System) { }
    internal AugmentReader(IGameScreen screen, Func<Recognize?> load, TimeProvider time) => (this.screen, this.load, this.time) = (screen, load, time);

    public Task PrepareAsync(CancellationToken ct = default) => InTurn(async () =>
    {
        if (Engine() is { } ocr) await AugmentPanelReader.ReadAsync(ocr, new([]), [Practice()], [null], PracticeHeight, ct);
        return true;
    }, false, ct);

    public Task<IReadOnlyList<SeenAugment>> ReadAsync(nint gameWindow, IReadOnlyDictionary<int, AugmentInfo> known, CancellationToken ct = default) =>
        InTurn(() => LookAsync(gameWindow, known, ct), [], ct);

    public Task<bool> IsFoldButtonAsync(nint gameWindow, int x, int y, CancellationToken ct = default) => InTurn(() => Task.FromResult(
        screen.Find(gameWindow) is { } area && Usable(area) && AugmentPanelProbe.OnButton(x - area.Left, y - area.Top, area.Width, area.Height) && HasButton(area)), false, ct);

    /// <summary>不等：正在讀的那一次讀完就會放掉。</summary>
    public void Release() => _ = InTurn(() =>
    {
        (ocr, matcher, panel, shift, line, tall, reported, missing, gaps) = (null, null, null, null, [], [], false, null, 0);
        GC.Collect();   // 引擎的記憶體是系統的，要等回收才會真的還；程式閒著的時候可能很久都不回收
        return Task.FromResult(true);
    }, false, default);

    /// <summary>一次只做一件，在背景執行緒上做（截圖要等螢幕更新，不能卡住呼叫的人）。失敗就記下來、給 otherwise。</summary>
    async Task<T> InTurn<T>(Func<Task<T>> work, T otherwise, CancellationToken ct)
    {
        await turn.WaitAsync(ct);
        try
        {
            var done = await Task.Run(work, ct);
            failing = null;
            return done;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // 截圖偶爾會剛好失敗一次，認得的牌要留著，不然會被當成選完了。一直失敗才整個重來
            if (time.GetElapsedTime(failing ??= time.GetTimestamp()) >= Patience) panel = null;
            if (!reported) Log.Warn("看不到選海克斯的畫面，這次先不顯示", e);
            reported = true;
            return otherwise;
        }
        finally { turn.Release(); }
    }

    Recognize? Engine()
    {
        if (ocr is not null || noOcr) return ocr;
        ocr = load();
        if (ocr is null)
        {
            noOcr = true;
            Log.Warn("這台 Windows 沒有繁體中文的文字辨識，選海克斯時不會出現標籤。到 Windows 設定的「語言與地區」加裝中文（繁體，台灣）語言套件，重開霜線就會有");
        }
        return ocr;
    }

    const int PracticeHeight = 1080;

    /// <summary>空跑用的假標題：四個「田」。要真的有字可認，系統才會把辨識用的資料載進來。</summary>
    static Title Practice()
    {
        const int size = 16, step = 20, width = step * 4, height = 22, edge = 3;
        var gray = new byte[width * height];
        for (var y = 0; y < size; y++)
            for (var x = 0; x < width; x++)
                if (x % step < size && (y % 7 < 2 || x % step % 7 < 2)) gray[(y + edge) * width + x] = 255;
        return new(gray, width, height, 0, width);
    }

    async Task<IReadOnlyList<SeenAugment>> LookAsync(nint window, IReadOnlyDictionary<int, AugmentInfo> known, CancellationToken ct)
    {
        var opening = false;
        for (var from = time.GetTimestamp(); ; await Task.Delay(Again, time, ct))
        {
            if (noOcr || known.Count == 0 || screen.Find(window) is not { } area || !Usable(area)) return [];
            if (size != (area.Width, area.Height)) (size, shift, panel) = ((area.Width, area.Height), null, null);

            double h = area.Height;
            var (left, top, width) = AugmentPanelProbe.Line(area.Width, area.Height);
            var frames = Grab(ref line, area, left, top, width, AugmentPanelProbe.Rows);
            var probe = AugmentPanelProbe.Analyze(line, width, left, area.Width, area.Height);
            if (probe is not null)
            {
                opening = true;   // 翻牌的途中外框會動，可能又認不出來，還是要等它翻完
                if (Engine() is null) return [];
                if (matcher?.IsFor(known) != true) (matcher, panel) = (new(known.Values), null);
                if (panel?.Fits(probe.Centers, Settled * h) == true) elsewhere = null;
                // 淡出、淡入的途中，旁邊的東西可能比外框還亮，位置會看錯；遊戲畫面也可能有一瞬間像別種張數。這時把認得的牌丟掉，會被當成選完了
                else if (panel is not { Known: true } || time.GetElapsedTime(elsewhere ??= time.GetTimestamp()) >= (panel.Centers.Length == probe.Centers.Length ? Patience : Swapped))
                    (panel, elsewhere) = (new(probe.Centers, time), null);
            }
            else elsewhere = null;
            if (panel is null) return [];

            panel.LookAtFrames(frames, left, h, probe is not null);
            var eased = panel.Eased;
            LookAtTitles(panel, area);
            if (eased == 0 && panel.Eased > 0) Log.Info("選海克斯時畫面的亮度在變，標籤不跟著收放");
            if (probe is not null && probe.Centers.Length == panel.Centers.Length) await ReadTitlesAsync(ocr!, matcher!, panel, probe, area, ct);

            // 還沒有標籤時就在這裡等卡片都停好，才會一起出現，也不必等到下一次才發現。已經有標籤的，哪幾張要收得馬上說
            var wait = opening && panel.Waiting && !(panel.Told && panel.Watched);
            if (!wait || time.GetElapsedTime(from) >= Patience) { Note(panel); return Report(panel, area); }
        }
    }

    /// <summary>標籤少了好一陣子就記下原因，同一次只記一行。</summary>
    void Note(AugmentPanel panel)
    {
        if (panel.Missing() is not { } why) { missing = null; return; }
        if (missing is null) missing = time.GetTimestamp();
        else if (missing != long.MaxValue && gaps < MostGaps && time.GetElapsedTime(missing.Value) >= TooLong)
        {
            (missing, gaps) = (long.MaxValue, gaps + 1);
            Log.Info($"選海克斯的畫面開著，但少了標籤：{why}");
        }
    }

    /// <summary>遊戲最小是 1024×768。比這小很多，或比 8K 還大，就不是正常的遊戲畫面。</summary>
    static bool Usable(GameArea area) => area.Height is >= 600 and <= 4320 && area.Width >= area.Height;

    /// <summary>截遊戲畫面的一塊；pixels 重複使用，下一次截就會蓋掉。</summary>
    Band Grab(ref byte[] pixels, GameArea area, int left, int top, int width, int height)
    {
        if (pixels.Length < width * height * 4) pixels = new byte[width * height * 4];
        screen.Copy(area.Left + left, area.Top + top, width, height, pixels);
        return new(pixels, 0, width, height);
    }

    void LookAtTitles(AugmentPanel panel, GameArea area)
    {
        double h = area.Height, reach = AugmentPanelLayout.TitleLineHalf * h;
        int left = Math.Max(0, (int)(panel.Centers[0] - reach)), right = Math.Min(area.Width, (int)(panel.Centers[^1] + reach) + 1);
        panel.LookAtTitles(panel.MayHaveTitles ? Grab(ref line, area, left, panel.TitleRow(h), right - left, AugmentPanelProbe.Rows) : null, left, h);
    }

    /// <summary>只讀換過的、還沒認出來的那幾張。</summary>
    async Task ReadTitlesAsync(Recognize ocr, AugmentNameMatcher matcher, AugmentPanel panel, PanelProbe probe, GameArea area, CancellationToken ct)
    {
        var due = panel.Due();
        if (due.Length == 0) return;
        panel.Settle(probe.Centers);
        double h = area.Height, reach = AugmentPanelLayout.TitleHalfWidth * h;
        int left = Math.Max(0, (int)(panel.Centers[0] - reach)), right = Math.Min(area.Width, (int)(panel.Centers[^1] + reach) + 1);
        int top = (int)Math.Round(TitleAligner.TallTop * h), bottom = (int)Math.Round(TitleAligner.TallBottom * h);
        var band = Grab(ref tall, area, left, top, right - left, bottom - top);

        double[] centers = [.. panel.Centers.Select(c => c - left)];
        var found = shift ?? TitleAligner.Align(band, centers, h);
        var titleBand = TitleAligner.Crop(band, found ?? 0, h);
        Title[] titles = [.. due.Select(i => TitleStacker.Cut(titleBand, centers[i], h))];
        var read = await AugmentPanelReader.ReadAsync(ocr, matcher, titles, [.. due.Select(i => probe.Rarity[i])], h, ct);
        // 有讀到字才代表位置找對了；第一次可能剛好碰到卡片在翻，記錯會整場都讀不到
        shift = panel.Learn(due, read, titles, matcher, found ?? 0, band, left, top, h) ? found : null;
    }

    IReadOnlyList<SeenAugment> Report(AugmentPanel panel, GameArea area)
    {
        panel.Told = panel.AnyHere;
        // 卡片都看不到了：外框或藍色按鈕還在，就只是收起來、被蓋住，不是選完
        if (!panel.Told && !panel.Standing && !ButtonStays(area)) return [];
        const double half = AugmentPanelLayout.CardWidth / 2, high = AugmentPanelLayout.CardBottom - AugmentPanelLayout.CardTop;
        int Pixels(double ratio) => (int)Math.Round(ratio * area.Height);
        var whole = panel.Cards.All(panel.Knows);
        return [.. panel.Cards.Zip(panel.Centers).Where(x => panel.Knows(x.First)).Select(x => new SeenAugment(x.First.Match!.Augment!.Id, x.First.Match.Score,
            area.Left + (int)Math.Round(x.Second - half * area.Height), area.Top + Pixels(AugmentPanelLayout.CardTop), Pixels(half * 2), Pixels(high), panel.IsHere(x.First), whole))];
    }

    /// <summary>藍色按鈕還在不在。剛看過在的，先當作還在。</summary>
    bool ButtonStays(GameArea area)
    {
        if (buttonAt is { } at && time.GetElapsedTime(at) < ButtonEvery) return true;
        buttonAt = HasButton(area) ? time.GetTimestamp() : null;
        return buttonAt is not null;
    }

    bool HasButton(GameArea area)
    {
        var (left, top, width) = AugmentPanelProbe.Button(area.Width, area.Height);
        return AugmentPanelProbe.HasButton(Grab(ref line, area, left, top, width, AugmentPanelProbe.Rows), area.Height);
    }
}
