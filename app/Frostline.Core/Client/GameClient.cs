using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace Frostline.Client;

/// <summary>
/// 跟著遊戲客戶端走：連線、階段、名單、海克斯時機。平時只有一條事件通道、只訂遊戲階段，不輪詢。
/// 每個階段有自己的工作，換階段時先停掉舊的再開始新的。
/// 只有「對局中」的工作不跟著連線走：客戶端在對局中被關掉時，局內介面還有回應就還算在對局。
/// </summary>
public sealed class GameClient : IGameClient
{
    const string PhasePath = "/lol-gameflow/v1/gameflow-phase", SelectPath = "/lol-champ-select/v1/session", SessionPath = "/lol-gameflow/v1/session";
    static readonly TimeSpan LastWords = TimeSpan.FromMilliseconds(300);
    /// <summary>打完時，局內介面多久以前還有回應才算一直看著；測試會改短。</summary>
    internal TimeSpan JustNow { get; init; } = TimeSpan.FromSeconds(20);
    const string CardsPath = "/lol-lobby-team-builder/champ-select/v1/subset-champion-list";
    static readonly Uri RealInGame = new("https://127.0.0.1:2999");

    readonly ISettingsStore _settings;
    readonly ClientOptions _options;
    readonly LcuHttp _lcu;
    readonly MatchHistory _history;
    readonly OwnHistory _own;
    readonly ItemSets _itemSets;
    readonly IAcceptButton? _button;
    readonly CancellationTokenSource _stop = new();
    readonly object _gate = new();
    // 通知排隊照順序送、不在鎖裡面送：對方在處理時回頭呼叫我們才不會互相卡死
    readonly Channel<Action> _notices = Channel.CreateUnbounded<Action>(new() { SingleReader = true });
    Task _loop = Task.CompletedTask;

    volatile GameSnapshot _current = new();
    // 登入的人與自己的大廳：snapshot 換階段會清掉，這裡要留著
    sealed record Account(string Puuid, long SummonerId);
    volatile Account? _me;
    volatile string? _gameVersion;
    (int Queue, IReadOnlyList<RosterPlayer> Players) _party = (0, []);
    // 這次配對自動接受做到哪。連線斷掉又接回來還是同一次，要接著算，離開「找到對局」才清掉
    sealed class Acceptance { public int Presses; public string? Problem; public bool Told; }
    Acceptance? _accept;

    // 選角
    volatile IReadOnlyList<int> _cards = [];
    volatile bool _picked;  // 自己這次選角選定了。選定後不會反悔，晚到的舊內容不可以把卡片叫回來
    int _heard;             // 收過幾次選角事件，在 _gate 裡改

    // 局內
    Task _play = Task.CompletedTask;
    CancellationTokenSource? _playStop;
    bool _inPlay;           // 對局的工作還在跑。和 _said 一起在 _gate 裡改，誰最後離開就由誰收成離線
    volatile string? _said; // 客戶端最後說的階段；沒連上是 null
    (double Time, long At) _clock; // 局內介面最後一次說的遊戲時間，和那是什麼時候
    int _event;             // 局內的事件看到第幾件了
    AugmentTracker _augments = new();
    long _augmentsGame;
    AugmentMoment? _moment; // 上次通知的內容；不在局內時是 null

    // 模擬模式不可以去碰使用者正開著的客戶端，所以沒有按鈕可按
    public GameClient(ISettingsStore settings, ClientOptions options) : this(settings, options, options.LcuBase is null ? new AcceptButton() : null) { }

    internal GameClient(ISettingsStore settings, ClientOptions options, IAcceptButton? button)
    {
        _button = button;
        (_settings, _options) = (settings, options.Checked());
        _lcu = new(() => options.LcuBase is null && settings.Current.InstallDirectory is { } directory ? ClientLocator.FromLockfile(directory) : null);
        _history = new(options, _lcu);
        _own = new(_lcu, () => Current.Phase is GamePhase.Offline or GamePhase.Loading or GamePhase.Game ? null : _me?.Puuid);
        _history.Answered += (puuid, name, tag) => _ = GuardAsync(FillNameAsync(puuid, name, tag));
        _itemSets = new(_lcu, lookAgain: options.LcuBase is null ? TimeSpan.FromSeconds(2) : TimeSpan.FromMilliseconds(30)); // 模擬時不用真的等
    }

    public IMatchHistory History => _history;
    public IOwnHistory Own => _own;
    public GameSnapshot Current => _current;
    public event Action<GameSnapshot>? Changed;
    public event Action<AugmentMoment>? AugmentMomentChanged;

    public void Start() => _loop = Task.WhenAll(Task.Run(RunAsync), Task.Run(NotifyAsync));

    async Task NotifyAsync()
    {
        await foreach (var notice in _notices.Reader.ReadAllAsync())
            try { notice(); }
            catch (Exception e) { Log.Warn($"處理遊戲狀態變化時出錯：{e.GetType().Name}"); }
    }

    public Task<string?> WriteBuildAsync(ChampionAdvice advice, CancellationToken ct = default) =>
        _me is { SummonerId: > 0 } me && _lcu.Endpoint is not null
            ? _itemSets.WriteAsync(me.SummonerId, advice, ct) : Task.FromResult<string?>("還沒連上遊戲客戶端");

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await _loop;
        _history.Dispose();
        _lcu.Dispose();
    }

    // ───────────── 狀態 ─────────────

    /// <summary>改狀態的唯一入口。沒有實質變化就不通知。</summary>
    void Update(Func<GameSnapshot, GameSnapshot> change)
    {
        lock (_gate)
        {
            var (old, next) = (_current, change(_current));
            if (Same(old, next)) return;
            // 對局中停止一切對外查詢。離線時維持原樣：客戶端可能只是在對局中重開
            if (next.Phase == GamePhase.Game) _history.Pause();
            else if (next.Phase != GamePhase.Offline) _history.Resume();
            if (next.GameId > 0 && next.Phase >= GamePhase.Loading)
                _history.Hide(next.GameId, next.Players.Where(p => p is { Hidden: true, Mine: true, ChampionId: > 0 }).Select(p => p.ChampionId)); // 對面的等名單問完才記
            _current = next;
            if (old.Phase != next.Phase) Log.Info("遊戲階段：" + PhaseNames[(int)next.Phase]);
            _notices.Writer.TryWrite(() => Changed?.Invoke(next));
        }
    }

    static readonly string[] PhaseNames = ["離線", "待機", "大廳", "排隊", "找到對局", "選角", "載入", "對局中", "結束"];

    static bool Same(GameSnapshot a, GameSnapshot b) =>
        a.Players.SequenceEqual(b.Players) && a.Cards.SequenceEqual(b.Cards) && a.Bench.SequenceEqual(b.Bench) && a.Worn.SequenceEqual(b.Worn)
        && a == b with { Players = a.Players, Cards = a.Cards, Bench = a.Bench, Worn = a.Worn };

    // ───────────── 連線 ─────────────

    async Task RunAsync()
    {
        var ct = _stop.Token;
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                _lcu.Endpoint = _options.LcuBase is { } mock ? new(mock, _options.LcuPassword ?? "") : await ClientLocator.WaitAsync(_settings, ct);
                using var socket = await _lcu.OpenSocketAsync(ct);
                Log.Info("已連上遊戲客戶端");
                failures = 0;
                await FollowAsync(socket, ct);
                Log.Info("遊戲客戶端關閉了連線");
            }
            catch (WebSocketException e) { if (failures == 0) Log.Info($"連不上遊戲客戶端或連線中斷：{e.WebSocketErrorCode}"); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { Log.Warn($"跟客戶端連線時出錯，稍後重連：{e.GetType().Name}"); }
            _lcu.Endpoint = null;
            _me = null;
            _gameVersion = null;
            lock (_gate)
            {
                _said = null;
                if (!_inPlay) Update(_ => new());
            }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(failures++, 5))), ct); }
            catch (OperationCanceledException) { break; }
        }
        await StopPlayAsync();
        _notices.Writer.Complete();
    }

    /// <summary>跟著一次連線，直到它關閉。</summary>
    async Task FollowAsync(LcuSocket socket, CancellationToken outer)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var ct = session.Token;
        CancellationTokenSource? phaseStop = null;
        Task phaseWork = Task.CompletedTask, identity = Task.CompletedTask;
        string? raw = null, held = null;

        async Task HearAsync(string next)
        {
            _said = next;
            // 客戶端在對局中重開後會先說自己閒著：局內介面還有回應就先按住，等對局真的結束才採用
            held = _inPlay && Current.Phase == GamePhase.Game && !IsPlaying(next) && PhaseOf(next) != GamePhase.Ended ? next : null;
            if (held is null) await EnterAsync(next);
        }

        async Task EnterAsync(string next)
        {
            if (next == raw) return;
            var (previous, midway) = (raw, raw is null);
            raw = next;
            phaseStop?.Cancel();
            await phaseWork;
            phaseStop?.Dispose();
            if (next != "ReadyCheck") EndAccept(next);
            if (!IsPlaying(next)) { await StopPlayAsync(); await SeeOffAsync(ct); }
            if (previous == "ChampSelect") await socket.UnsubscribeAsync(SelectPath, ct);
            if (next == "ChampSelect") await socket.SubscribeAsync(SelectPath, ct);
            // 中途才啟動時，先確認是不是已經開打，免得在對局中送出戰績請求
            var playing = midway && next == "InProgress" && await GameTimeAsync(ct) is not null;
            Enter(next, playing);
            if (IsPlaying(next)) await StartPlayAsync();
            phaseStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            phaseWork = GuardAsync(WorkAsync(next, phaseStop.Token));
        }

        try
        {
            _history.Reset();
            await socket.SubscribeAsync(PhasePath, ct);
            if (!await IdentifyAsync(ct)) identity = GuardAsync(KeepIdentifyingAsync(ct));
            var first = await _lcu.ReadAsync(PhasePath, ct);
            await HearAsync(first.ValueKind == JsonValueKind.String ? first.GetString()! : "None");
            var message = socket.NextAsync(ct);
            while (true)
            {
                if (held is { } waiting && await Task.WhenAny(message, _play) == _play)
                {
                    held = null;
                    await EnterAsync(waiting);
                    continue;
                }
                if (await message is not var (path, data)) break;
                if (path == PhasePath && data.ValueKind == JsonValueKind.String) await HearAsync(data.GetString()!);
                else if (path == SelectPath) lock (_gate) { _heard++; ApplySelect(data); }
                message = socket.NextAsync(ct);
            }
        }
        finally
        {
            session.Cancel();
            await Task.WhenAll(phaseWork, identity);
            phaseStop?.Dispose();
        }
    }

    /// <summary>某個階段的工作出錯，不可以連帶弄斷連線。</summary>
    static async Task GuardAsync(Task work)
    {
        try { await work; }
        catch (OperationCanceledException) { }
        catch (Exception e) { Log.Warn($"處理目前階段時出錯：{e.GetType().Name}"); }
    }

    async Task<bool> IdentifyAsync(CancellationToken ct)
    {
        _gameVersion ??= VersionOf(await _lcu.ReadAsync("/lol-patch/v1/game-version", ct));
        var me = await _lcu.ReadAsync("/lol-summoner/v1/current-summoner", ct);
        if (me.Text("puuid") is not { } puuid || Roster.IsBlank(puuid)) return false;
        _me = new(puuid, me.Long("summonerId"));
        Update(s => s.Phase == GamePhase.Offline ? s : s with { MyPuuid = puuid, GameVersion = _gameVersion });
        return true;
    }

    /// <summary>"16.24.8469498+branch…" 只留統計網站也用的前兩段；認不得的寫法當作不知道。</summary>
    static string? VersionOf(JsonElement answer)
    {
        static bool IsNumber(string part) => part.Length is > 0 and < 4 && part.All(char.IsAsciiDigit);
        return answer.ValueKind == JsonValueKind.String && answer.GetString()!.Split('.') is [var major, var minor, ..] && IsNumber(major) && IsNumber(minor)
            ? $"{major}.{minor}" : null;
    }

    /// <summary>客戶端剛開、還沒登入完成時問不到自己是誰。</summary>
    async Task KeepIdentifyingAsync(CancellationToken ct)
    {
        for (var wait = 1; ; wait = Math.Min(30, wait * 2))
        {
            await Task.Delay(TimeSpan.FromSeconds(wait), ct);
            if (await IdentifyAsync(ct)) return;
        }
    }

    // ───────────── 階段 ─────────────

    static GamePhase PhaseOf(string raw) => raw switch
    {
        "Lobby" => GamePhase.Lobby,
        "Matchmaking" => GamePhase.Queue,
        "ReadyCheck" => GamePhase.Ready,
        "ChampSelect" => GamePhase.Select,
        "GameStart" or "InProgress" => GamePhase.Loading,
        "Reconnect" => GamePhase.Game, // 對局還在進行，只是自己斷線
        "WaitingForStats" or "PreEndOfGame" or "EndOfGame" => GamePhase.Ended,
        _ => GamePhase.Idle,
    };

    static bool IsPlaying(string? raw) => raw is "InProgress" or "Reconnect";

    void Enter(string raw, bool playing)
    {
        if (PhaseOf(raw) == GamePhase.Idle) _party = (0, []);
        Update(s =>
        {
            var phase = playing || (raw == "InProgress" && s.Phase == GamePhase.Game) ? GamePhase.Game : PhaseOf(raw);
            var clean = new GameSnapshot { Phase = phase, MyPuuid = _me?.Puuid, GameVersion = _gameVersion, QueueId = _party.Queue, Supported = Modes.Shows(_party.Queue) };
            return phase switch
            {
                GamePhase.Lobby or GamePhase.Queue or GamePhase.Ready => clean with { Players = _party.Players },
                GamePhase.Loading or GamePhase.Game or GamePhase.Ended => s with { Phase = phase, MyPuuid = clean.MyPuuid, GameVersion = clean.GameVersion, Cards = [], Bench = [] },
                _ => clean,
            };
        });
    }

    Task WorkAsync(string raw, CancellationToken ct) => raw switch
    {
        "Lobby" or "Matchmaking" => ReadPartyAsync(ct),
        "ReadyCheck" => AcceptAsync(ct),
        "ChampSelect" => SelectAsync(ct),
        "InProgress" or "Reconnect" => ReadGameAsync(ct),
        _ when PhaseOf(raw) is GamePhase.Loading or GamePhase.Ended && Current.GameId == 0 => ReadGameAsync(ct),
        _ => Task.CompletedTask,
    };

    /// <summary>記住自己這組人。進大廳和開始排隊各讀一次，中間換人不追；中途才啟動時晚一點補讀。</summary>
    async Task ReadPartyAsync(CancellationToken ct)
    {
        var lobby = await _lcu.ReadAsync("/lol-lobby/v2/lobby", ct);
        if (lobby.ValueKind != JsonValueKind.Object) return;
        _party = (lobby.At("gameConfig").Int("queueId"), Roster.FromLobby(lobby, _me?.Puuid));
        Update(s => s.Phase == GamePhase.Select ? s : s with { QueueId = _party.Queue, Supported = Modes.Shows(_party.Queue), Players = _party.Players });
    }

    /// <summary>
    /// 代替使用者按客戶端的接受按鈕，再問客戶端有沒有生效，沒有就再按。
    /// 不能只看畫面：接受之後按鈕還在原位，看起來幾乎一樣。使用者自己回應過就不按。
    /// 看畫面要花時間，途中使用者可能剛好拒絕，所以看到按鈕後再問一次才按。
    /// </summary>
    async Task AcceptAsync(CancellationToken ct)
    {
        if (_party.Players.Count == 0) await ReadPartyAsync(ct);
        if (_button is null || !_settings.Current.AutoAccept) return;
        if (_accept is null) Log.Info("配對到了");
        var accept = _accept ??= new();
        await Task.Delay(1000, ct); // 留一點時間，想拒絕可以自己先按
        for (var seen = false; ;)
        {
            var check = await _lcu.ReadAsync("/lol-matchmaking/v1/ready-check", ct);
            if (!_settings.Current.AutoAccept) return;
            var answer = check.Text("playerResponse");
            if (answer is "Declined" or "Accepted")
            {
                var n = accept.Presses;
                if (!accept.Told) Log.Info(answer == "Declined"
                    ? n > 0 ? $"使用者已拒絕，不再按（之前按了 {n} 次）" : "使用者已拒絕，不按"
                    : n > 0 ? $"已自動接受（按了 {n} 次）" : "使用者自己按了接受");
                accept.Told = true;
                return;
            }
            var waiting = answer == "None" && check.Text("state") == "InProgress";
            if (waiting && !seen)
            {
                // 客戶端卡住時會看很久，換階段時丟下它不等，才不會拖到後面的階段。它只看不按，晚點才看完也沒關係
                accept.Problem = await Task.Run(_button.Look, ct).WaitAsync(ct);
                if (seen = accept.Problem is null) continue;
            }
            var pressed = waiting && seen && (accept.Problem = _button.Press()) is null;
            if (pressed) accept.Presses++;
            seen = false;
            await Task.Delay(pressed ? 1200 : 300, ct);
        }
    }

    /// <summary>離開「找到對局」：還沒寫過這次配對的結果就補上。</summary>
    void EndAccept(string next)
    {
        // 大家都按得快時，還沒回頭確認就進選角了，那也是有接受到
        if (_accept is { Told: false, Presses: > 0 and var n }) Log.Info(next == "ChampSelect" ? $"已自動接受（按了 {n} 次）" : $"按了 {n} 次，還沒確認配對就結束了");
        else if (_accept is { Told: false, Problem: { } problem }) Log.Info(problem);
        _accept = null;
    }

    // ───────────── 選角 ─────────────

    async Task SelectAsync(CancellationToken ct)
    {
        (_cards, _picked) = ([], false);
        if (_party.Players.Count == 0) await ReadPartyAsync(ct);
        var session = await _lcu.ReadAsync(SessionPath, ct);
        // 在大廳裡改過模式時，客戶端不會重說一次「大廳」，記下來的可能是舊的，要以這一場寫的為準
        if (session.At("gameData").At("queue").Int("id") is not 0 and var queue) Update(s => s with { QueueId = queue, Supported = Modes.Shows(queue) });
        // 這時還不確定變體字串填了沒，空的先當作不知道
        Update(s => s with { MapId = MapOf(session) is > 1 and var map ? map : null });
        // 選角事件不一定收得到，所以每 2 秒再問一次
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            // 選定前每次都重問：剛進選角時，客戶端給的可能還是上一場的。問不到就留著手上的
            if (!_picked && await ReadCardsAsync(ct) is { Count: > 0 } cards) _cards = cards;
            var heard = Volatile.Read(ref _heard);
            var latest = await _lcu.ReadAsync(SelectPath, ct);
            // 問的這段時間來過事件，手上這份就可能比較舊，蓋回去會把已經換走的英雄叫回來
            lock (_gate) if (heard == _heard) ApplySelect(latest);
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>開局發給自己的英雄卡片，照畫面由左到右；還沒發的時候是空的。有第三張（幸運卡）時，客戶端把它擺在前兩張中間。</summary>
    async Task<IReadOnlyList<int>> ReadCardsAsync(CancellationToken ct)
    {
        int[] ids = [.. (await _lcu.ReadAsync(CardsPath, ct)).Items().Select(c => c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var id) ? id : 0).Where(id => id > 0)];
        return ids is [var left, var right, var lucky] ? [left, lucky, right] : ids;
    }

    void ApplySelect(JsonElement session)
    {
        if (session.ValueKind != JsonValueKind.Object) return;
        var players = Roster.FromSelect(session, _party.Players);
        var me = players.FirstOrDefault(p => p.Me);
        var phase = session.At("timer").Text("phase");
        var final = phase is "FINALIZATION" or "GAME_STARTING";
        if (final || HasPicked(session)) _picked = true;
        Update(s => s.Phase != GamePhase.Select ? s : s with
        {
            GameId = session.Long("gameId"),
            QueueId = session.Int("queueId") is not 0 and var queue ? queue : s.QueueId,
            Supported = Modes.Shows(session.Int("queueId") is not 0 and var mode ? mode : s.QueueId),
            Players = players,
            Cards = phase == "BAN_PICK" && !_picked ? _cards : [],
            Bench = [.. session.List("benchChampions").Select(b => b.Int("championId")).Where(id => id > 0)],
            MyChampionId = me?.ChampionId ?? 0,
            MyPickLocked = me?.ChampionId > 0 && final,
        });
    }

    /// <summary>自己選定卡片了沒。隊友還在選的時候，階段仍然是 BAN_PICK，要看自己的那一筆動作。</summary>
    static bool HasPicked(JsonElement session)
    {
        var mine = session.Int("localPlayerCellId");
        return session.List("actions").SelectMany(round => round.Items())
            .Any(a => a.Int("actorCellId") == mine && a.Text("type") == "pick" && a.Flag("completed"));
    }

    // ───────────── 載入與對局 ─────────────

    async Task StartPlayAsync()
    {
        lock (_gate) if (_inPlay) return;
        await StopPlayAsync();
        (_inPlay, _clock) = (true, default);
        _playStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _play = GuardAsync(PlayAsync(_playStop.Token));
    }

    async Task StopPlayAsync()
    {
        _playStop?.Cancel();
        await _play;
        _playStop?.Dispose();
        _playStop = null;
    }

    async Task PlayAsync(CancellationToken ct)
    {
        try { await FollowGameAsync(ct); }
        finally
        {
            lock (_gate)
            {
                if (_moment is { ShouldLook: true } last) _notices.Writer.TryWrite(() => AugmentMomentChanged?.Invoke(last with { Pending = false, ShouldLook = false }));
                _moment = null;
                _inPlay = false;
                if (_said is null) Update(_ => new());
            }
        }
    }

    /// <summary>
    /// 等局內介面開始回應，之後每 4 秒看一次自己的等級、血量和身上的裝備；有待選的海克斯時，等級與血量每秒看一次；血很少或陣亡時，連名單也一起看。打完了沒，每 2 秒聽一次。
    /// 客戶端不在（或說沒在對局）而局內介面也沒回應，才算離開對局；載入中本來就還沒回應，多等一陣子。
    /// </summary>
    async Task FollowGameAsync(CancellationToken ct)
    {
        string? name = null; // 自己在局內的名字，同一場不會變
        var fallen = false;  // 名單上一次說自己陣亡了
        var possession = new Possession();
        for (var (up, silent, rest, hear) = (false, 0, 0, 0); ;) // rest：再過幾毫秒才看裝備；hear：再過幾毫秒才聽打完了沒
        {
            var wait = 2000;
            if (await GameTimeAsync(ct) is { } time)
            {
                _clock = (time, Stopwatch.GetTimestamp());
                if (!up) // 剛開打，或遊戲重開過
                {
                    (_event, fallen) = (0, false);
                    var (process, began) = (FindGameProcess(), DateTimeOffset.UtcNow.AddSeconds(-time).ToUnixTimeMilliseconds());
                    Update(s => s with { Phase = GamePhase.Game, GameProcessId = process, StartedAt = s.StartedAt == 0 ? began : s.StartedAt });
                    var side = (await MeAsync()).Text("team") switch { "ORDER" => "blue", "CHAOS" => "red", _ => null };
                    if (side is not null) Update(s => s with { MySide = side });
                }
                (up, silent) = (true, 0);
                wait = 4000;
                if (Current.Supported)
                {
                    var self = await InGameAsync("activeplayer", ct);
                    var (health, full) = (self.At("championStats").Number("currentHealth"), self.At("championStats").Number("maxHealth"));
                    // 陣亡那一刻吸到血，血量只會歸零不到 1 秒，之後整段停在一個很低的數字（實測 222／2384 停了 30 秒），
                    // 所以要看名單怎麼說。名單有 29 KB，平常 4 秒看一次就好；血很少、或已經陣亡時才每次都看
                    if (rest <= 0 || fallen || health <= full * .25)
                    {
                        var me = await MeAsync();
                        if (me.ValueKind == JsonValueKind.Object) fallen = me.Flag("isDead");
                        if (rest <= 0) { TakeWorn(me, possession, time); rest = 4000; }
                    }
                    if (Pending(self.Int("level"), fallen || health <= 0, time)) wait = 1000;
                }
            }
            else
            {
                up = false;
                silent = IsPlaying(_said) ? 0 : silent + 1;
                // 在鎖裡再確認一次並立刻放手：客戶端可能就在這一刻接回同一局
                if (silent >= (Current.Phase == GamePhase.Game ? 3 : 60))
                    lock (_gate) if (!IsPlaying(_said)) { _inPlay = false; return; }
            }
            rest -= wait;
            while (wait > 0) // 打完那一刻遊戲只會再開幾秒，不能等到 4 秒才聽
            {
                if (up && hear <= 0) { await ListenAsync(ct); hear = 2000; }
                var nap = up ? Math.Min(wait, hear) : wait;
                await Task.Delay(nap, ct);
                (wait, hear) = (wait - nap, hear - nap);
            }
        }

        // 局內名單裡的自己；讀不到是空的。這裡的兩份資料來自同一個介面，用名字對得起來
        async Task<JsonElement> MeAsync()
        {
            if (string.IsNullOrEmpty(name)) name = (await InGameAsync("activeplayer", ct)).Text("riotId");
            return string.IsNullOrEmpty(name) ? default : (await InGameAsync("playerlist", ct)).Items().FirstOrDefault(p => p.Text("riotId") == name);
        }
    }

    /// <summary>
    /// 聽打完了沒。主堡倒下時，局內介面的事件會多一件 GameEnd，寫著自己贏還是輸。
    /// 官方的說明沒有列這一件，是公開的函式庫都這樣讀；沒聽到就是不知道，不要拿別的東西猜。
    /// </summary>
    async Task ListenAsync(CancellationToken ct)
    {
        if (Current is not { Supported: true } now || now.Over?.Won is not null) return;
        // 從看過的最後一件開始要：不管對方算不算那一件，都不會漏掉下一件
        foreach (var one in (await InGameAsync($"eventdata?eventID={_event}", ct)).List("Events"))
        {
            if (one.Text("EventName") != "GameEnd") { _event = Math.Max(_event, one.Int("EventID")); continue; }
            bool? won = one.Text("Result") switch { "Win" => true, "Lose" => false, _ => null };
            var seconds = one.Number("EventTime") is > 0 and var time ? time : _clock.Time;
            Update(s => s.GameId == now.GameId ? s with { Over = new(won, (int)seconds) } : s);
            return;
        }
    }

    /// <summary>客戶端說打完了。還沒聽到結果的話，趁遊戲可能還沒關完再聽最後一次；真的沒有就只記最後看到打了多久。早就斷線的不記，沒看到後來怎麼了。</summary>
    async Task SeeOffAsync(CancellationToken ct)
    {
        if (Current is not { Phase: GamePhase.Game, Supported: true, Over: null }) return;
        await Task.WhenAny(GuardAsync(ListenAsync(ct)), Task.Delay(LastWords, ct));
        if (_clock.At != 0 && Stopwatch.GetElapsedTime(_clock.At) < JustNow) Update(s => s.Over is null ? s with { Over = new(null, (int)_clock.Time) } : s);
    }

    /// <summary>記下身上的裝備。讀不到、找不到自己、或那是附身的對象身上的，就維持上一次的。</summary>
    void TakeWorn(JsonElement me, Possession possession, double time)
    {
        const int trinket = 6; // 第七格放飾品
        if (me.At("items") is not { ValueKind: JsonValueKind.Array } items) return;
        // 照編號排，換了格子不算有變
        List<int> worn = [.. items.Items().Where(i => !i.Flag("consumable") && i.Int("slot") != trinket).Select(i => i.Int("itemID")).Where(id => id > 0).Order()];
        if (!possession.Mine(Current.MyChampionId, worn, Current.Worn, me.Flag("isDead"), time)) return;
        Update(s => s.Phase == GamePhase.Game ? s with { Worn = worn } : s); // 可能剛好打完
    }

    /// <summary>讀載入名單。對面沒給身分的，問完還是沒有才算隱藏，記下來打完照樣遮。</summary>
    async Task ReadGameAsync(CancellationToken ct)
    {
        try { await AskGameAsync(ct); }
        finally { if (Current is { GameId: > 0 } now) _history.Hide(now.GameId, now.Players.Where(p => p is { Hidden: true, ChampionId: > 0 }).Select(p => p.ChampionId)); }
    }

    /// <summary>載入中就有雙方名單。沒到 10 人、或對面全是空的（客戶端還沒填），就每秒再問，最多 15 次。有人是從英雄清單補的，多問兩次，確定不是還沒填。</summary>
    async Task AskGameAsync(CancellationToken ct)
    {
        IReadOnlyList<RosterPlayer>? before = null; // 選角時看到的。每一次都和它比，前一次還空著的人才補得上來
        for (var tries = 0; tries < 15; tries++)
        {
            if (tries > 0) await Task.Delay(1000, ct);
            var session = await _lcu.ReadAsync(SessionPath, ct);
            var data = session.At("gameData");
            if (data.Long("gameId") == 0 || _me is not { } me) continue;
            var queue = data.At("queue").Int("id");
            Update(s =>
            {
                var players = Roster.FromGame(data, me.Puuid, before ??= s.Players, _history.HiddenIn(data.Long("gameId")));
                if (players.Count < 10 && players.Count <= s.Players.Count) players = s.Players;
                var mine = players.FirstOrDefault(p => p.Me);
                return s with
                {
                    GameId = data.Long("gameId"), QueueId = queue, Supported = Modes.Shows(queue), MapId = MapOf(session) ?? s.MapId,
                    Players = players, MyChampionId = mine?.ChampionId ?? s.MyChampionId, MyPickLocked = true,
                    // 第一隊是藍方只是慣例，開打後會用局內介面核對
                    MySide = s.MySide ?? (players.Count < 10 || mine is null ? null : mine.Slot < 5 ? "blue" : "red"),
                };
            });
            if (Current.Players.Count >= 10 && Current.Players.Any(p => !p.Mine && !p.Hidden) && (tries >= 2 || Roster.Listed(data) >= 10)) return;
        }
        if (Current.Players.Count < 10) Log.Warn("等不到完整的 10 人名單");
    }

    /// <summary>兩個欄位都讀，有認得的就用；沒有這些欄位或認不得時回 null，不要猜成咆嘯深淵。</summary>
    static int? MapOf(JsonElement session)
    {
        string?[] found = [session.At("map").Text("gameMutator"), session.At("gameData").At("queue").Text("assetMutator")];
        var named = found.FirstOrDefault(m => !string.IsNullOrEmpty(m));
        return named is not null ? Modes.MapOf(named) : found.All(m => m == "") ? 1 : null;
    }

    Task<JsonElement> InGameAsync(string path, CancellationToken ct) => _lcu.ReadInGameAsync(_options.InGameBase ?? RealInGame, path, ct);

    /// <summary>對局進行了幾秒；局內介面還沒好（載入中）是 null。</summary>
    async Task<double?> GameTimeAsync(CancellationToken ct) => (await InGameAsync("gamestats", ct)).Number("gameTime");

    int FindGameProcess()
    {
        if (_options.InGameBase is not null) return Environment.ProcessId; // 模擬時用自己頂著，後面找視窗、看畫面的流程才會照走
        var found = Process.GetProcessesByName("League of Legends");
        // 先記下編號再釋放：釋放之後就讀不到了
        var id = found.Length > 0 ? found[0].Id : 0;
        foreach (var process in found) process.Dispose();
        return id;
    }

    /// <summary>記下現在的等級、是不是陣亡，回傳還有沒有待選的海克斯。</summary>
    bool Pending(int level, bool dead, double time)
    {
        // 斷線重連回到同一局時，接著原本的次數算
        if (_augmentsGame != Current.GameId) lock (_gate) (_augments, _augmentsGame) = (new(), Current.GameId);
        if (level > 0) // 0 是沒問到
        {
            lock (_gate) _augments.Observe(level, dead, time);
            PublishMoment();
        }
        return _augments.Pending > 0;
    }

    void PublishMoment()
    {
        lock (_gate)
        {
            var now = _augments.Moment;
            if (_moment is { } last && last with { Level = now.Level } == now) return;
            _moment = now;
            _notices.Writer.TryWrite(() => AugmentMomentChanged?.Invoke(now));
        }
    }

    public void MarkAugmentPicked()
    {
        lock (_gate)
        {
            if (_moment is null) return;
            _augments.MarkPicked();
            PublishMoment();
        }
    }

    public void UndoAugmentPicked()
    {
        lock (_gate)
        {
            if (_moment is null) return;
            _augments.UndoPicked();
            PublishMoment();
        }
    }

    /// <summary>名單只有識別碼沒有名字，查到戰績就用那裡的；沒有戰績的人才問客戶端。</summary>
    async Task FillNameAsync(string puuid, string? name, string? tag)
    {
        bool Unnamed(RosterPlayer p) => p.Puuid == puuid && p.Name is null;
        if (!Current.Players.Any(Unnamed) || (name is null && Current.Phase == GamePhase.Game)) return;
        if (name is null)
        {
            var who = await _lcu.ReadAsync("/lol-summoner/v2/summoners/puuid/" + Uri.EscapeDataString(puuid), _stop.Token);
            (name, tag) = (who.Text("gameName"), who.Text("tagLine"));
        }
        if (!string.IsNullOrEmpty(name)) Update(s => s with { Players = [.. s.Players.Select(p => Unnamed(p) ? p with { Name = name, Tag = tag } : p)] });
    }
}
