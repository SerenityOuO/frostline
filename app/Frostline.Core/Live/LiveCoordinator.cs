using System.Text.Json;
using Frostline.Client;

namespace Frostline.Live;

/// <summary>
/// 把客戶端、統計、戰績、隱藏分、辨識接起來，產生給畫面看的 <see cref="LiveState"/>。
/// 所有狀態只在 <see cref="turn"/> 這條「一次只跑一件」的排程上讀寫，所以不需要鎖；沒事的時候不佔執行緒。
/// 因此這個類別裡的 await 都不可以加 ConfigureAwait(false)，而且每次等完要先確認沒被取消才能動狀態。
/// </summary>
public sealed class LiveCoordinator : IAsyncDisposable
{
    static readonly TimeSpan PublishEvery = TimeSpan.FromMilliseconds(100);
    static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(500), LookSlowly = TimeSpan.FromSeconds(1);
    static readonly TimeSpan LookClosely = TimeSpan.FromMilliseconds(50);     // 面板開著，或隨時會打開
    static readonly TimeSpan AwayEvery = TimeSpan.FromMilliseconds(100);      // 遊戲被蓋住或縮小時，多久問一次回來了沒有。只問，不截圖
    static readonly TimeSpan StayClose = TimeSpan.FromSeconds(60);            // 面板不見之後，再盯這麼久
    static readonly TimeSpan GoneFor = TimeSpan.FromSeconds(1.25);            // 面板一點影子都沒有這麼久，才算選完
    static readonly TimeSpan SwapFor = TimeSpan.FromMilliseconds(300);        // 面板不見這麼久又出現全新的牌，才是下一次
    static readonly TimeSpan MouseEvery = TimeSpan.FromMilliseconds(50), ClickSettles = TimeSpan.FromSeconds(1.5);   // 點了卡片到面板不見，最多這麼久
    static readonly TimeSpan ClickLag = TimeSpan.FromMilliseconds(250);       // 選的那一下可能和卡片消失同時發生，晚這麼久讀到的還算
    const int ManyFolds = 8;                                                  // 收這麼多次就記一行
    static readonly TimeSpan FoldsIn = TimeSpan.FromSeconds(1.2);             // 按了收起，這麼久卡片還好好的就是沒按成
    static readonly TimeSpan PrepareEvery = TimeSpan.FromHours(6), PrepareAgain = TimeSpan.FromMinutes(10), RenewEvery = TimeSpan.FromHours(1);
    static readonly TimeSpan FillEvery = TimeSpan.FromSeconds(5);
    static readonly TimeSpan FillRest = TimeSpan.FromMinutes(10);
    static readonly TimeSpan PickSettles = TimeSpan.FromSeconds(2);   // 每次寫入遊戲都會多留一個檔，等英雄 2 秒沒再換才寫
    static readonly int[] SaveAt = [10, 20, 40, 60];                  // 對局結束後第幾秒去抓完整紀錄
    const int FillPerDay = 300;
    const int LastStage = 4;
    const int QueriesAtOnce = 2;

    readonly ISettingsStore settings;
    readonly IStatsSource stats;
    readonly IGameClient client;
    readonly IMatchHistory history;
    readonly IRatingService rating;
    readonly IAugmentReader reader;
    readonly TimeProvider time;
    readonly Func<int, nint> findWindow;
    readonly Func<nint, bool> inFront, seen;
    readonly Func<(bool Down, int X, int Y)> mouse;

    readonly TaskScheduler turn = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
    readonly CancellationTokenSource life = new();
    readonly HashSet<Task> running = [];

    readonly Job me, build, finish, watch, fill, weights, check, warm, ranks, fit, clicks, renew;
    GameSnapshot now = new();
    Round? round;
    AugmentMoment? moment;
    HashSet<string> party = [];
    string? freshPuuid;           // 這次連線已經查過這個帳號的最近戰績
    bool weightsDue = true, weightsReady;   // 權重表該準備了；至少準備好過一次
    bool checkDue = true;         // 有新的對局之後還沒問過要不要重新檢驗
    bool statsDue = true;         // 該看看統計有沒有新的了
    bool readerWarm;
    WindowMode? windowMode;           // 遊戲上次是用哪一種視窗開的

    bool publishing, ratingsChanged;
    long publishedAt;
    byte[] published;

    sealed record FillCount(string Day, int Count);
    readonly string fillFile = Path.Combine(Paths.Data, "fill.json");
    readonly HashSet<string> notToFill = [];   // 這次開程式已經補過、或不該補的人
    FillCount filled;

    public LiveState Current { get; private set; } = new();
    /// <summary>在背景執行緒觸發，內容有變才會有，最多每 100 毫秒一次；海克斯的卡片出現或不見時不等，馬上通知。</summary>
    public event Action<LiveState>? Changed;
    /// <summary>本機的對戰紀錄有新增。</summary>
    public event Action? RatingsChanged;
    public (bool Running, int Today) Fill => (fill.Running, filled is { } f && f.Day == Today ? f.Count : 0);

    /// <param name="findWindow">用行程編號找遊戲視窗，找不到回 0</param>
    /// <param name="inFront">遊戲是不是正在用的視窗。看滑鼠點了哪一張時才要問</param>
    /// <param name="seen">看不看得到遊戲放卡片的地方；沒給就和 inFront 一樣</param>
    /// <param name="mouse">左鍵有沒有按、游標在螢幕的哪裡（實際像素）</param>
    public LiveCoordinator(ISettingsStore settings, IStatsSource stats, IGameClient client, IMatchHistory history, IRatingService rating, IAugmentReader reader,
        TimeProvider? time = null, Func<int, nint>? findWindow = null, Func<nint, bool>? inFront = null, Func<(bool Down, int X, int Y)>? mouse = null, Func<nint, bool>? seen = null)
    {
        (this.settings, this.stats, this.client, this.history, this.rating, this.reader) = (settings, stats, client, history, rating, reader);
        (this.time, this.findWindow, this.inFront, this.mouse) = (time ?? TimeProvider.System, findWindow ?? WindowFinder.Find, inFront ?? WindowFinder.IsFront, mouse ?? Mouse.Read);
        this.seen = seen ?? inFront ?? WindowFinder.IsSeen;
        (me, build, finish, watch, fill) = (new(this), new(this), new(this), new(this), new(this));
        (weights, check, warm, ranks, fit, clicks, renew) = (new(this), new(this), new(this), new(this), new(this), new(this), new(this));
        published = Bytes(Current);
        filled = LoadFillCount();
    }

    /// <summary>開始跟著客戶端走。客戶端也由這裡啟動（先訂閱再啟動，才不會漏掉第一筆），別處不要再啟動一次。</summary>
    public void Start()
    {
        client.Changed += OnSnapshot;
        client.AugmentMomentChanged += OnMoment;
        settings.Changed += OnSettings;
        Post(() => { LookAtWindowMode(); Arrange(); });
        client.Start();
    }

    public async ValueTask DisposeAsync()
    {
        client.Changed -= OnSnapshot;
        client.AugmentMomentChanged -= OnMoment;
        settings.Changed -= OnSettings;
        await life.CancelAsync().ConfigureAwait(false);   // 先取消再列清單：之後不會再有新工作加進來
        Task[] rest;
        lock (running) rest = [.. running];
        await Task.WhenAll(rest).ConfigureAwait(false);
        if (readerWarm) reader.Release();
        readerWarm = false;
    }

    void OnSnapshot(GameSnapshot next) => Post(() => Enter(next));
    void OnMoment(AugmentMoment next) => Post(() =>
    {
        if (round is not { } current) return;   // 上一場結束後才到的，不可以留給下一場
        // 問到等級之前出現的牌先當成第 1 次選。對局中才開程式的話不一定是
        if (moment is null && current.Seen.Count > 0) current.Stage = Math.Min(next.Stage, LastStage);
        moment = next;
        Arrange();
    });
    void OnSettings(Settings old, Settings next) => Post(() =>
    {
        // 選角中才打開「寫入出裝」：當成還沒處理過，重走一次就會寫入
        if (next.WriteBuilds && !old.WriteBuilds && round is { Played: false }) round.Champion = 0;
        // 換了分段或版本就重讀，勝率、海克斯和出裝才會和網頁一樣。開打後不能再連線，維持原本的
        if ((next.Bracket, next.Version) != (old.Bracket, old.Version) && round is { Played: false })
        {
            ranks.Stop();
            round.Ranks = new Dictionary<int, ChampionRank>();
            round.Champion = round.WrittenChampion = 0;
        }
        Arrange();
    });

    // ───────────────────────── 階段 ─────────────────────────

    /// <summary>全螢幕的遊戲會蓋住標籤，要提醒使用者改。遊戲關掉時才會存檔，所以每換一個階段就重看一次。</summary>
    void LookAtWindowMode()
    {
        var mode = GameConfig.ModeOf(settings.Current.InstallDirectory);
        if (mode is null || mode == windowMode) return;   // 剛好讀不到就沿用上次的
        windowMode = mode;
        Log.Info("遊戲的視窗模式：" + mode switch { WindowMode.FullScreen => "全螢幕，選海克斯的標籤會被蓋住", WindowMode.Window => "視窗", _ => "無邊框" });
    }

    void Enter(GameSnapshot next)
    {
        if (next.Phase != now.Phase) LookAtWindowMode();
        now = next;
        if (next.Phase == GamePhase.Offline) freshPuuid = null;   // 重連後可能換了帳號，也可能漏了幾場
        if (next.Phase is GamePhase.Offline or GamePhase.Idle) party = [];
        else if (next.Phase is GamePhase.Lobby || next.Phase is GamePhase.Queue or GamePhase.Ready && next.Players.Count > 0)
            party = [.. next.Players.Select(Round.PuuidOf).OfType<string>()];

        var inRound = next.Phase is GamePhase.Select or GamePhase.Loading or GamePhase.Game or GamePhase.Ended;
        if (round is { } last && (!inRound || IsAnother(last, next))) Leave(last);
        if (inRound) Follow(round ??= new Round(party, life.Token), next);
        Arrange();
    }

    static bool IsAnother(Round last, GameSnapshot next) =>
        last.GameId != 0 && next.GameId != 0 && last.GameId != next.GameId
        || next.Phase < last.Phase && (last.Phase, next.Phase) is not (GamePhase.Game, GamePhase.Loading);   // 斷線重連會從對局退回載入

    void Leave(Round last)
    {
        if (last.Played && now.Phase != GamePhase.Offline) Finish(last);
        last.Queries.Cancel();
        build.Stop();
        watch.Stop();
        ranks.Stop();
        fit.Stop();
        clicks.Stop();
        moment = null;
        round = null;
    }

    void Follow(Round round, GameSnapshot next)
    {
        round.Phase = next.Phase;
        if (next.GameId != 0) round.GameId = next.GameId;
        // 進選角那一刻只知道大廳原本的模式，之後讀到這一場的就以它為準
        round.Supported = next.Supported || next.QueueId == 0 && round.Supported;
        round.Played |= next.Phase == GamePhase.Game;
        // 結算畫面會公布所有人；沿用開打時的名單，隱藏的人才不會被回填
        if (next.Players.Count > 0 && (next.Phase != GamePhase.Ended || round.Roster.Players.Count == 0)) round.Roster = next;
        if (next.Phase == GamePhase.Ended) Finish(round);

        List<LobbyMember> members = [.. round.Roster.Players.Where(p => Round.PuuidOf(p) is not null).Select(p => new LobbyMember(p.Puuid!, p.ChampionId, p.Mine))];
        if (members.SequenceEqual(round.Members)) return;
        round.Members = members;
        round.NeedsRating = true;
    }

    /// <summary>照目前的狀況決定哪些工作該跑、哪些該停。重複呼叫沒有副作用。</summary>
    void Arrange()
    {
        var playing = round is { Playing: true };
        if (stats.Suspended != playing) stats.Suspended = playing;

        // 一開程式就要準備，之後的例行更新等閒下來再做，免得和選角時的查詢搶連線
        weights.Keep(Features.Ratings && weightsDue && !playing && (round is null || !weightsReady), PrepareWeightsAsync);
        check.Keep(Features.Ratings && checkDue && !weightsDue && now.Phase == GamePhase.Idle, CheckAsync);
        renew.Keep(statsDue && round is null or { Phase: GamePhase.Ended }, RenewStatsAsync);
        if (playing || now.Phase == GamePhase.Offline) finish.Stop();
        if (Features.Ratings && round is { Looking: true }) LookUp(round);
        else if (round is { Played: true } or { Phase: GamePhase.Ended }) round.Queries.Cancel();

        var free = round is null or { Phase: GamePhase.Ended } && now.Phase != GamePhase.Offline;
        me.Keep(Features.Ratings && free && now.MyPuuid is not null && now.MyPuuid != freshPuuid, RefreshMeAsync);
        fill.Keep(Features.Ratings && settings.Current.IdleFill && now.Phase is GamePhase.Idle or GamePhase.Lobby, FillAsync);

        // 名字也不能少：浮窗貼錯位置時，要靠名字才看得出來
        ranks.Keep(round is { Supported: true, Phase: GamePhase.Select } and ({ Ranks.Count: 0 } or { ChampionNames.Count: 0 }), ct => LoadRanksAsync(round!, ct));
        if (round is { Supported: true } && LockedChampion() is var champion and not 0 && champion != round.Champion) Prepare(round, champion);

        var hints = round is { Supported: true, Phase: GamePhase.Loading or GamePhase.Game } && settings.Current.OverlayAugments;
        // 候補席會一直換英雄，那份資料又很大：選定 2 秒沒再換才拿，進了載入畫面就馬上拿。對局頁也要用，所以浮窗關掉一樣要拿
        fit.Keep(round is { Supported: true, Advice: not null, FitTried: false }
            and ({ Phase: GamePhase.Loading or GamePhase.Game } or { Phase: GamePhase.Select, Settled: true }), ct => LoadFitAsync(round!, ct));
        // 面板還開著時人可能已經復活，要看到它消失才知道選完了。剛開打時等級要過幾秒才問得到，牌可能更早出現
        var look = hints && round is { Phase: GamePhase.Game } && (moment is null or { ShouldLook: true } || round.Seen.Count > 0 || Expecting(round));
        if (!look && round is not null) round.Seen = [];
        watch.Keep(look, ct => WatchAsync(round!, ct));
        clicks.Keep(look && round is { Seen.Count: > 0 }, ct => FollowClicksAsync(round!, ct));
        WarmReader(hints);
        Publish();
    }

    // ───────────────────────── 戰績 ─────────────────────────

    /// <summary>同時最多兩個；同一局同一個人，最近 20 場和更早的 20 場各只查一次。</summary>
    void LookUp(Round round)
    {
        while (round.Busy < QueriesAtOnce && round.NextToAsk() is var (puuid, start))
        {
            round.Busy++;
            if (start == 0) round.Looked[puuid] = null;
            else round.LookedFurther.Add(puuid);
            Post(async () =>
            {
                var result = await QueryAsync(puuid, start, round.Queries.Token);
                round.Busy--;
                if (start == 0)   // 補查的成敗不影響已經有的分數
                {
                    round.Looked[puuid] = result.Status;
                    // 載入畫面的名單可能沒有名字，從他自己的戰績裡拿
                    if (result.Matches.SelectMany(m => m.Players).FirstOrDefault(p => p.Puuid == puuid)?.Name is { Length: > 0 } name) round.Names[puuid] = name;
                    if (puuid == now.MyPuuid && result.Status != HistoryStatus.Failed) freshPuuid = puuid;
                }
                round.NeedsRating |= start == 0 || result.Matches.Count > 0;
                LookUp(round);
                Publish();
            });
        }
    }

    async Task RefreshMeAsync(CancellationToken ct)
    {
        var puuid = now.MyPuuid!;
        if ((await QueryAsync(puuid, 0, ct)).Status != HistoryStatus.Failed) freshPuuid = puuid;   // 失敗就等下次狀況有變化再試
    }

    /// <summary>
    /// 查一個人並存進資料庫。失敗也是一種結果；只有被取消才會丟例外。
    /// 進入對局時戰績那邊會比我們早一步取消，那也不是失敗。
    /// </summary>
    async Task<HistoryResult> QueryAsync(string puuid, int start, CancellationToken ct)
    {
        try
        {
            var result = await Run(() => history.GetRecentAsync(puuid, start, Round.FirstLook, ct), ct);
            ct.ThrowIfCancellationRequested();
            Store(result.Matches);
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            Log.Warn("查戰績失敗", e);
            return new(HistoryStatus.Failed, []);
        }
    }

    void Store(IReadOnlyList<MatchRecord> matches)
    {
        if (matches.Count == 0 || rating.AddMatches(matches) == 0) return;
        ratingsChanged = checkDue = true;
        Arrange();
    }

    void Finish(Round round)
    {
        if (!Features.Ratings || round is not { Supported: true, Finished: false } || round.GameId == 0) return;
        round.Finished = true;
        finish.Start(ct => SaveMatchAsync(round, ct));
    }

    async Task SaveMatchAsync(Round round, CancellationToken ct)
    {
        var waited = 0;
        foreach (var second in SaveAt)
        {
            await Task.Delay(TimeSpan.FromSeconds(second - waited), time, ct);
            waited = second;
            MatchRecord? match = null;
            try { match = await Run(() => history.GetMatchAsync(round.GameId, ct), ct); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Warn("抓這場的紀錄失敗", e); }
            ct.ThrowIfCancellationRequested();
            if (match is null) continue;

            // 拿自己的紀錄核對，才知道「選了哪一張」看得準不準。只記次數，不記是誰
            if (round.Picked.Count > 0 && match.Players.FirstOrDefault(p => p.Puuid == now.MyPuuid) is { } mine)
                Log.Info($"海克斯判斷：{round.Picked.Count} 次對 {round.Picked.Count(mine.Augments.Contains)} 次");

            // 名字隱藏的人打完後會出現在紀錄裡，也不可以拿去閒時補資料
            if (round.Roster.Players.Any(p => Round.PuuidOf(p) is null))
                notToFill.UnionWith(match.Players.Select(p => p.Puuid).Except(round.Members.Select(m => m.Puuid)));
            if (this.round is { } shown) shown.NeedsRating = true;
            Store([match]);
            return;
        }
        Log.Info("這場的紀錄一分鐘內沒抓到，改成再查一次自己的戰績");
        freshPuuid = null;
        Arrange();
    }

    // ───────────────────────── 統計 ─────────────────────────

    /// <summary>多久問一次由 StatsSource 照各站的規定決定，這裡只是一直有人去看時間到了沒。不然沒開畫面、也沒進選角時，資料會一直是舊的。</summary>
    async Task RenewStatsAsync(CancellationToken ct)
    {
        try { await Run(async () => { await stats.RefreshAsync(ct); return true; }, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { Log.Warn("自動更新統計失敗", e); }
        ct.ThrowIfCancellationRequested();
        statsDue = false;
        Post(async () =>
        {
            await Task.Delay(RenewEvery, time, life.Token);
            statsDue = true;
            Arrange();
        });
    }

    // ───────────────────────── 隱藏分的準備與檢驗 ─────────────────────────

    async Task PrepareWeightsAsync(CancellationToken ct)
    {
        var next = PrepareEvery;
        try
        {
            await Run(async () => { await rating.PrepareAsync(ct); return true; }, ct);
            weightsReady = true;
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log.Warn("準備隱藏分的權重失敗", e); next = PrepareAgain; }
        ct.ThrowIfCancellationRequested();
        weightsDue = false;
        if (round is { } shown) shown.NeedsRating = true;
        Post(async () =>
        {
            await Task.Delay(next, time, life.Token);
            weightsDue = true;
            Arrange();
        });
        Arrange();
    }

    async Task CheckAsync(CancellationToken ct)
    {
        // 檢驗到一半又存了新的對局，就再問一次
        while (checkDue)
        {
            checkDue = false;
            try
            {
                // 要真的等它停下來：收掉程式時，資料庫緊接著就會關
                if (await Task.Run(() => rating.RunCheckIfDue(ct), ct)) { ratingsChanged = true; Publish(); }
                ct.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                checkDue = true;
                Post(Arrange);   // 它停下來要一點時間，這之間可能又閒下來了
                throw;
            }
            catch (Exception e) { Log.Warn("隱藏分的檢驗失敗", e); }
        }
    }

    // ───────────────────────── 閒時補資料 ─────────────────────────

    string Today => time.GetLocalNow().ToString("yyyy-MM-dd");

    async Task FillAsync(CancellationToken ct)
    {
        var wait = FillEvery;
        while (true)
        {
            await Task.Delay(wait, time, ct);
            ct.ThrowIfCancellationRequested();
            var today = Fill.Today;
            string? next = null;
            if (today < FillPerDay)
                do next = rating.NextToFill(1, now.MyPuuid).FirstOrDefault(); while (next is not null && notToFill.Contains(next));
            wait = next is null ? FillRest : FillEvery;
            if (next is null) continue;

            notToFill.Add(next);
            filled = new(Today, today + 1);   // 先記再查：寧可多算，不可超過上限
            SaveFillCount();
            await QueryAsync(next, 0, ct);
        }
    }

    FillCount LoadFillCount()
    {
        try { return File.Exists(fillFile) && JsonSerializer.Deserialize<FillCount>(File.ReadAllBytes(fillFile), Json.Options) is { } saved ? saved : new("", 0); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Log.Warn("補資料的次數讀不到，從零算起", e); return new("", 0); }
    }

    void SaveFillCount()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fillFile)!);
            File.WriteAllBytes(fillFile, JsonSerializer.SerializeToUtf8Bytes(filled, Json.Options));
        }
        // 防毒軟體偶爾會卡住剛寫完的檔案；記憶體裡的次數還在，下一次再存就好
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("補資料的次數這次沒存到", e); }
    }

    // ───────────────────────── 選角 ─────────────────────────

    /// <summary>每位英雄的勝率與分級。拿不到就先不顯示，等下次狀況有變化再試。</summary>
    async Task LoadRanksAsync(Round round, CancellationToken ct)
    {
        try
        {
            var names = await Run(() => stats.GetChampionNamesAsync(ct), ct);
            var found = await Run(() => stats.GetChampionRanksAsync(ct), ct);
            var lineup = await Run(() => stats.GetLineupAsync(ct), ct);
            ct.ThrowIfCancellationRequested();
            (round.ChampionNames, round.Ranks, round.Lineup) = (names, found, lineup);
            Publish();
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log.Warn("讀英雄勝率失敗", e); }
    }

    // ───────────────────────── 英雄建議與出裝 ─────────────────────────

    int LockedChampion() => now.Phase is GamePhase.Loading or GamePhase.Game || now is { Phase: GamePhase.Select, MyPickLocked: true } ? now.MyChampionId : 0;

    void Prepare(Round round, int champion)
    {
        round.Change(champion);
        fit.Stop();
        build.Start(ct => PrepareAsync(round, champion, ct));
    }

    async Task PrepareAsync(Round round, int champion, CancellationToken ct)
    {
        var settling = Task.Delay(round.Phase == GamePhase.Select ? PickSettles : TimeSpan.Zero, time, ct);
        var missing = "這位英雄還沒有統計資料，沒有建議出裝";
        ChampionAdvice? advice = null;
        try { advice = await Run(() => stats.GetAdviceAsync(champion, ct), ct); }
        catch (Exception e)
        {
            ct.ThrowIfCancellationRequested();
            Log.Warn("讀英雄建議失敗", e);
            missing = "統計資料連不上，這場沒有建議出裝";
        }
        ct.ThrowIfCancellationRequested();
        round.Advice = advice;
        Arrange();

        if (advice is { Builds.Count: > 0 })
        {
            if (settings.Current.WriteBuilds) await settling;
            ct.ThrowIfCancellationRequested();
            var write = settings.Current.WriteBuilds;
            var problem = write ? await WriteAsync(round, advice, ct) : null;
            round.Shop = (write && problem is null, problem);
        }
        else round.Shop = (false, missing);
        Publish();
        await settling;
        ct.ThrowIfCancellationRequested();
        round.Settled = true;
        Arrange();
        await LoadAugmentsAsync(round, ct);
    }

    /// <summary>成功回 null，失敗回白話原因。</summary>
    async Task<string?> WriteAsync(Round round, ChampionAdvice advice, CancellationToken ct)
    {
        if (round.Played) return "對局已經開始，這場不寫入出裝";
        if (round.WrittenChampion == advice.ChampionId) return null;
        round.WrittenChampion = 0;   // 寫到一半被取消就不確定商店裡是哪一份
        string? problem;
        try { problem = await Run(() => client.WriteBuildAsync(advice, ct), ct); }
        catch (Exception e)
        {
            ct.ThrowIfCancellationRequested();
            Log.Warn("寫入出裝失敗", e);
            problem = "寫入出裝時出錯，這場沒有放進商店";
        }
        ct.ThrowIfCancellationRequested();
        if (problem is null) round.WrittenChampion = advice.ChampionId;
        return problem;
    }

    /// <summary>手上和身上的東西會讓建議怎麼變。開打後統計那邊只讀存過的檔案，所以對局中才開程式也可以問；沒有就照平常的。</summary>
    async Task LoadFitAsync(Round round, CancellationToken ct)
    {
        try
        {
            var found = await Run(() => stats.GetFitAsync(round.Champion, ct), ct);
            var damage = await Run(() => stats.GetDamageAsync(ct), ct);
            ct.ThrowIfCancellationRequested();
            (round.Fit, round.Damage) = (found, damage);
            Publish();
            // 開打後不能連線，之後可能換上去的圖趁現在先存好
            var icons = found is null ? [] : found.Icons.Concat(round.Advice!.Augments.Values.Where(a => !a.General).Select(a => a.IconPath));
            await Task.WhenAll(icons.Select(icon => Run(() => stats.GetAssetAsync(icon, ct), ct)));
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log.Warn("讀各種搭配的成績失敗", e); }
        ct.ThrowIfCancellationRequested();
        round.FitTried = true;
    }

    // ───────────────────────── 海克斯 ─────────────────────────

    /// <summary>從載入畫面到對局結束，讓辨識引擎待命；其他時候放掉，不佔記憶體。</summary>
    void WarmReader(bool wanted)
    {
        if (wanted == readerWarm) return;
        readerWarm = wanted;
        warm.Stop();
        if (!wanted) { Post(reader.Release); return; }
        warm.Start(async ct =>
        {
            try { await Run(async () => { await reader.PrepareAsync(ct); return true; }, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Warn("準備海克斯辨識失敗", e); }
        });
    }

    async Task LoadAugmentsAsync(Round round, CancellationToken ct)
    {
        if (round.Augments.Count > 0) return;
        var all = await Run(() => stats.GetAugmentsAsync(ct), ct);
        ct.ThrowIfCancellationRequested();
        round.Augments = all;
    }

    /// <summary>面板剛不見：沒點卡片的多半只是收起來看地圖，還有得選的馬上會出現下一組。這段時間要盯著，標籤才跟得上。</summary>
    bool Expecting(Round round) => round.Last is { } last && time.GetElapsedTime(last.At) < StayClose && (!last.Known || moment is { Pending: true });

    /// <summary>
    /// 盯著選擇畫面，兩件事分開判斷。標籤要不要顯示：這一次看得到哪幾張就是哪幾張。
    /// 是不是選完了：面板一點影子都沒有好一陣子才算，收起來看地圖、被別的視窗蓋住都不算。
    /// </summary>
    async Task WatchAsync(Round round, CancellationToken ct)
    {
        await LoadAugmentsAsync(round, ct);
        IReadOnlyList<SeenAugment> before = [];
        long whole = 0, open = 0;   // 最後一次每張卡都看得到、最後一次確定面板還沒關掉的時間
        long? back = null;          // 面板不見之後，第一張新牌出現的時間
        var closely = false;
        var (shining, folds, losses) = (false, 0, 0);   // 標籤收了幾次、其中幾次是遊戲被蓋住。反覆收放看起來就是在閃，留一行紀錄才查得到
        while (true)
        {
            var window = now.GameProcessId == 0 ? 0 : findWindow(now.GameProcessId);
            if (window != 0 && !this.seen(window))
            {
                // 被別的視窗蓋住時看不到牌，不代表選完了：不看、不算，回來再繼續
                if (shining) (shining, losses) = (false, losses + 1);
                (before, back) = ([], null);
                open = round.SeenAt = time.GetTimestamp();
                await Task.Delay(AwayEvery, time, ct);
                continue;
            }
            IReadOnlyList<SeenAugment> seen = window == 0 ? [] : await Run(() => reader.ReadAsync(window, round.Augments, ct), ct);
            ct.ThrowIfCancellationRequested();

            var (at, shown, folding) = (time.GetTimestamp(), round.Seen, round.Folding);
            var twice = seen.Any(s => s.Here) && SameCards(seen, before);   // 連兩次同一組才算數，免得把翻到一半的當真
            back = seen.Any(s => s.Here) ? back ?? at : null;
            if (round.Seen.Count == 0)
            {
                // 同樣的牌又出現：剛才只是把面板收起來看地圖，那一次還沒選。這時不等第二次，標籤才跟得上
                if (round.Last is { } undo && SameCards(seen, undo.Cards) && seen.Any(s => s.Here))
                {
                    Take(undo.Stage);
                    if (undo.Known) round.Unpick();
                    client.UndoAugmentPicked();
                }
                else if (twice) Take(moment?.Stage ?? 1);
                // 牌還沒出現，但外框或按鈕又看得到了：剛才是連按鈕都被蓋住，要繼續盯著等它打開
                else if (round.Last is { } last && SameCards(seen, last.Cards)) round.Last = last with { At = at };
            }
            else if (!SameCards(seen, round.Seen))
            {
                // 還有別張沒變，就一定是同一次、只重骰了一張，不必再等第二次
                if (seen.Any(s => s.Here && round.Seen.Any(o => o.Id == s.Id))) Take(round.Stage);
                else if (twice)
                {
                    // 連續選兩次時，第二組可能緊接著出現。重骰也能三張全換，但那時沒有點卡片，面板也一直都在。
                    // 三張接連重骰會先後翻好，所以不見多久只算到第一張新牌出現，不算到三張都停好
                    var clicked = Clicked(round, whole);
                    var next = clicked is not null || time.GetElapsedTime(open, back ?? at) >= SwapFor || time.GetElapsedTime(round.SeenAt, at) >= GoneFor;
                    if (next) Chosen(clicked);
                    Take(next ? round.Stage + 1 : round.Stage);
                }
            }
            else if (Moved(seen, round.Seen)) round.Seen = seen;

            round.Seen = Visible(round.Seen, seen);
            if (round.Seen.Any(s => s.Here)) (round.SeenAt, open, shining) = (at, at, true);
            else if (shining)
            {
                shining = false;
                if (++folds + losses == ManyFolds) Log.Info($"標籤反覆收放：卡片看不到 {folds} 次、遊戲被蓋住 {losses} 次");
            }
            if (round.Folding is { } pressed && (round.SeenAt != at || time.GetElapsedTime(pressed, at) >= FoldsIn)) round.Folding = null;
            if (round.Seen.Count > 0 && round.Seen.All(s => s.Here)) whole = at;
            else if (round.Seen.Count > 0 && open != at && !seen.Any(s => s.Here))
            {
                var clicked = Clicked(round, whole);
                // 藍色按鈕或外框還在，就是收起來或被蓋住。但剛點過卡片的話，那些可能只是還沒消失完
                if (seen.Count > 0 && clicked is null) open = at;
                // 問到等級之前，客戶端那邊還不收，等問到再報
                else if (moment is not null && time.GetElapsedTime(open, at) >= GoneFor)
                {
                    round.Last = (round.Seen, round.Stage, clicked is not null, at);
                    Chosen(clicked);
                    round.Seen = [];
                }
            }
            before = seen;

            if (!ReferenceEquals(shown, round.Seen) || folding != round.Folding)
            {
                Arrange();      // 面板一出現就開始看滑鼠；復活後才選完的，看到這裡就可以停了
                PublishNow();
            }
            var close = seen.Count > 0 || round.Seen.Count > 0 || Expecting(round);
            if (closely && !close) Arrange();   // 盯夠久了，沒有別的理由就不用再看
            closely = close;
            await Task.Delay(close ? LookClosely : moment is null or { Pending: true } ? LookEvery : LookSlowly, time, ct);

            void Take(int stage) => (round.Seen, round.Stage, round.Last, whole, open) = (seen, Math.Min(stage, LastStage), null, at, at);
        }

        void Chosen(int? clicked)
        {
            if (clicked is { } one) round.Pick(one);
            else Log.Info($"選了海克斯，但看不出是哪一張：{(round.Clicks.Count == 0 ? "沒看到有點" : string.Join('、', round.Clicks.TakeLast(3).Select(c => $"{time.GetElapsedTime(c.At, whole).TotalSeconds:0.0} 秒前點了{(round.Seen.ToList().FindIndex(s => On(s, c.X, c.Y)) is >= 0 and var n ? $"第 {n + 1} 張" : "旁邊")}")))}");
            round.Clicks.Clear();
            client.MarkAugmentPicked();
        }
    }

    /// <summary>面板開著時記下左鍵按在哪裡，才知道選了哪一張。只讀滑鼠的狀態；遊戲不在最前面、面板收起來時連讀都不讀。</summary>
    async Task FollowClicksAsync(Round round, CancellationToken ct)
    {
        round.Clicks.Clear();
        var window = findWindow(now.GameProcessId);
        var held = true;   // 開始看之前就按著、或剛按過的不算；切回遊戲的那一下也是
        while (true)
        {
            if (!inFront(window) || time.GetElapsedTime(round.SeenAt) > ClickLag) held = true;
            else
            {
                var (down, x, y) = mouse();
                var (pressed, at) = (down && !held, time.GetTimestamp());
                held = down;
                if (pressed && await Run(() => reader.IsFoldButtonAsync(window, x, y, ct), ct))
                {
                    // 面板還要一下子才開始收，標籤先淡掉才跟得上手。之前點過的也都不是在選，不然面板早就不見了
                    round.Clicks.Clear();
                    if (round.Seen.Any(s => s.Here)) round.Folding = at;
                    PublishNow();
                }
                else if (pressed) round.Clicks.Add((at, x, y));
            }
            await Task.Delay(MouseEvery, time, ct);
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>面板剛不見，看剛才點的是哪一張。前後這 1.5 秒內點過別的地方（例如重骰），就當作不知道。</summary>
    /// <param name="last">最後一次每張卡都還看得到的時間</param>
    int? Clicked(Round round, long last) =>
        round.Clicks.Where(c => time.GetElapsedTime(c.At, last) <= ClickSettles)
            .Select(c => round.Seen.FirstOrDefault(s => On(s, c.X, c.Y))?.Id)
            .Distinct().ToList() is [{ } only] ? only : null;

    static bool On(SeenAugment card, int x, int y) => x >= card.Left && x < card.Left + card.Width && y >= card.Top && y < card.Top + card.Height;

    static bool SameCards(IReadOnlyList<SeenAugment> a, IReadOnlyList<SeenAugment> b) => a.Select(s => s.Id).SequenceEqual(b.Select(s => s.Id));

    /// <summary>手上這幾張，照這一次看到的標上看不看得到。沒有變就給回原本那一份。</summary>
    static IReadOnlyList<SeenAugment> Visible(IReadOnlyList<SeenAugment> cards, IReadOnlyList<SeenAugment> seen)
    {
        bool Here(SeenAugment c) => seen.Any(s => s.Here && s.Id == c.Id && Math.Abs(s.Left - c.Left) < c.Width / 2);   // 同一組可能有兩張一樣的
        return cards.All(c => c.Here == Here(c)) ? cards : [.. cards.Select(c => c with { Here = Here(c) })];
    }

    /// <summary>辨識位置每次會差幾個像素，差得夠多（卡片還在滑進來、視窗被移動）才算有動。</summary>
    static bool Moved(IReadOnlyList<SeenAugment> a, IReadOnlyList<SeenAugment> b) =>
        a.Zip(b).Any(x => Math.Abs(x.First.Left - x.Second.Left) > 8 || Math.Abs(x.First.Top - x.Second.Top) > 8);

    // ───────────────────────── 對外通知 ─────────────────────────

    /// <summary>安排一次更新。同一批變化只算一次，離上次通知不到 100 毫秒就等到滿。</summary>
    void Publish()
    {
        if (publishing) return;
        publishing = true;
        Post(async () =>
        {
            var wait = publishedAt == 0 ? TimeSpan.Zero : PublishEvery - time.GetElapsedTime(publishedAt);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, time, life.Token);
            publishing = false;
            PublishNow();
        });
    }

    void PublishNow()
    {
        if (Features.Ratings && round is { NeedsRating: true, Supported: true, Members.Count: > 0 }) Rate(round);
        round?.Suit(now.Worn, settings.Current.FoeDamage);
        round?.Pair(now, settings.Current.FitMine, settings.Current.FitMates);
        foreach (var item in round?.Fit?.Unknown(now.Worn).Where(round.Unknown.Add) ?? []) Log.Info($"身上有統計裡沒有的裝備：{item}");
        var next = LiveView.Compose(now, round) with { Covered = windowMode == WindowMode.FullScreen && settings.Current.OverlayAugments };
        var bytes = Bytes(next);
        // 卡片看不看得到不在給網頁的內容裡，要另外比
        var sameCards = (next.Augments?.Offers ?? []).Select(o => o.Here).SequenceEqual((Current.Augments?.Offers ?? []).Select(o => o.Here));
        var (stateChanged, dataChanged) = (!sameCards || !bytes.AsSpan().SequenceEqual(published), ratingsChanged);
        if (!stateChanged && !dataChanged) return;
        publishedAt = time.GetTimestamp();
        ratingsChanged = false;
        (published, Current) = (bytes, next);
        if (stateChanged) Changed?.Invoke(next);
        if (dataChanged) RatingsChanged?.Invoke();
    }

    void Rate(Round round)
    {
        round.NeedsRating = false;
        try { round.Rated = rating.RateLobby(round.Members); }
        catch (Exception e) { Log.Warn("算隱藏分失敗", e); }   // 分數算不出來，其他畫面照樣要更新
    }

    static byte[] Bytes(LiveState state) => JsonSerializer.SerializeToUtf8Bytes(state, Json.Options);

    // ───────────────────────── 背景工作 ─────────────────────────

    void Post(Action work) => Post(() => { work(); return Task.CompletedTask; });

    void Post(Func<Task> work)
    {
        lock (running)
        {
            if (life.IsCancellationRequested) return;
            var task = Task.Factory.StartNew(Guarded, CancellationToken.None, TaskCreationOptions.DenyChildAttach, turn).Unwrap();
            running.Add(task);
            task.ContinueWith(t => { lock (running) running.Remove(t); }, TaskScheduler.Default);
        }

        async Task Guarded()
        {
            if (life.IsCancellationRequested) return;
            try { await work(); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Log.Warn("對局處理出錯", e); }
        }
    }

    /// <summary>
    /// 呼叫別的部分。照順序開始，但它們自己後續的步驟不佔用 <see cref="turn"/>；取消時立刻放手，不等對方收尾。
    /// </summary>
    Task<T> Run<T>(Func<Task<T>> call, CancellationToken ct) =>
        Task.Factory.StartNew(call, ct, TaskCreationOptions.HideScheduler | TaskCreationOptions.DenyChildAttach, turn).Unwrap().WaitAsync(ct);

    /// <summary>同一類工作一次只有一份。只能在 <see cref="turn"/> 上使用。</summary>
    sealed class Job(LiveCoordinator owner)
    {
        CancellationTokenSource? source;
        public bool Running => source is not null;

        public void Start(Func<CancellationToken, Task> work)
        {
            Stop();
            var mine = source = CancellationTokenSource.CreateLinkedTokenSource(owner.life.Token);
            owner.Post(async () =>
            {
                try { await work(mine.Token); }
                finally { if (source == mine) source = null; mine.Dispose(); }
            });
        }

        public void Stop() { var old = source; source = null; old?.Cancel(); }

        public void Keep(bool wanted, Func<CancellationToken, Task> work)
        {
            if (!wanted) Stop();
            else if (!Running) Start(work);
        }
    }
}
