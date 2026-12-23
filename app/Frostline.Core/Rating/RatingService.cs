using System.Text.Json;

namespace Frostline.Rating;

/// <summary>
/// 推估隱藏分：對戰紀錄存在本機資料庫，要用時才查出來算。
/// 所有資料庫動作排同一條隊；抓權重表與自我檢驗的計算在隊伍外面做，不會擋住即時算分。
/// 這裡寫的紀錄只有數量與結論，沒有任何玩家的識別碼或名字。
/// </summary>
public sealed class RatingService : IRatingService
{
    const int RecentGames = 20, HistoryPoints = 60, MatchesShown = 40, PeopleShown = 40, FoundShown = 20;
    const int CheckEvery = 500, CheckGames = 10_000;    // 檢驗只看最近一萬場：模擬裡 6,600 場就幾乎都分得出來，再多只是更花時間與記憶體
    const int EnoughGames = 10, FillGames = 200;        // 補資料：存滿 10 場就不用再查；只看自己最近 200 場遇到的人
    const int LocalCenterGames = 1000;
    static readonly TimeSpan AskAgain = TimeSpan.FromDays(3);

    readonly string file;
    readonly IStatsSource stats;
    readonly TimeProvider time;
    readonly Lock gate = new();
    MatchStore? store;
    ChoiceWeights? weights;
    CheckReport check = NotChecked;
    int checkedAt;      // 上次檢驗時有幾場可以用
    int wiped;          // 清空過幾次；檢驗算到一半被清空時，結論不可以寫回去
    string? me;
    RatingConfig config = RatingConfig.RankingsOnly();

    static readonly CheckReport NotChecked = new("few", 0, 0, 0, null, null, 0, null, 0, null);

    public RatingService(string databaseFile, IStatsSource stats, TimeProvider? time = null)
    {
        (file, this.stats, this.time) = (databaseFile, stats, time ?? TimeProvider.System);
        try { Open(); }
        catch (Exception e) when (e is DatabaseException { Broken: true } or JsonException or FormatException) { StartOver(); }   // 後兩種是資料庫打得開、但裡面的字已經亂掉
    }

    public void Dispose() { lock (gate) { store?.Dispose(); store = null; } }

    // ───────────── 資料庫 ─────────────

    void Open()
    {
        store = new(file);
        try
        {
            if (store["weights"] is { } saved && JsonSerializer.Deserialize<ChoiceWeights>(saved) is { Formula: ChoiceWeights.CurrentFormula } table) weights = table;
            if (store["check"] is { } report) check = JsonSerializer.Deserialize<CheckReport>(report)!;
            checkedAt = int.Parse(store["checkedAt"] ?? "0");
            me = store["me"];
            Configure();
        }
        catch { store.Dispose(); throw; }
    }

    /// <summary>檔案壞了：改名留著，重新開一個空的。手上還有權重表就存回去，不用再抓。</summary>
    void StartOver()
    {
        Log.Warn("對戰資料庫壞了，已經改名留著，重新建立一個空的");
        store?.Dispose();
        File.Move(file, $"{file}.壞掉-{time.GetLocalNow():yyyyMMdd-HHmmss}", true);
        foreach (var part in (string[])["-wal", "-shm"]) File.Delete(file + part);
        Forget();
        Open();
        if (weights is not null) store!["weights"] = JsonSerializer.Serialize(weights);
    }

    /// <summary>排隊使用資料庫；整件事一起成功或一起取消。用到一半發現檔案壞了，就換一個新的重做一次。</summary>
    T Use<T>(Func<MatchStore, T> work)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(store is null, this);
            try { return store.Atomically(() => work(store)); }
            catch (DatabaseException e) when (e.Broken) { StartOver(); return store!.Atomically(() => work(store)); }
        }
    }

    public int AddMatches(IEnumerable<MatchRecord> matches)
    {
        var batch = matches.ToList();
        return Use(store => batch.Count(m => store.Add(m, weights)));
    }

    public void Wipe()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(store is null, this);
            store.Wipe();
            Forget();
        }
        Log.Info("對戰紀錄已清空");
    }

    void Forget()
    {
        (check, checkedAt, me) = (NotChecked, 0, null);
        wiped++;
        Configure();
    }

    // ───────────── 權重表 ─────────────

    public Task PrepareAsync(CancellationToken ct = default) => Task.Run(async () =>
    {
        try
        {
            if (await FetchWeightsAsync(ct) is { } fresh) Adopt(fresh);
            // 沒有台服統計也能算，只是所有人會一起偏；下次準備時再試，拿到就重算
            if (weights is { Taiwan: null } table && await stats.GetTaiwanAsync("summary", ct) is { } summary) Adopt(table, table.Habits(summary));
        }
        finally
        {
            // 抓不到新的也要把還沒算的補算完。分批做，中間讓即時算分插隊
            while (!ct.IsCancellationRequested && Use(store => weights is { } w ? store.ScoreMissing(w, 200) : 0) > 0) { }
        }
    }, ct);

    /// <summary>目前版本已經有了就回 null，不再抓。</summary>
    async Task<ChoiceWeights?> FetchWeightsAsync(CancellationToken ct)
    {
        if (await stats.GetJsonAsync("data/versions.json", ct) is not { } versions) return null;
        var (version, folder) = ChoiceWeights.Latest(versions);
        if (weights?.Version == version) return null;

        async Task<Dictionary<int, long>?> Samples(string bracket, string name, string rows) =>
            await stats.GetJsonAsync($"{folder}/stats/{bracket}/{name}.json", ct) is { } json ? ChoiceWeights.Samples(json, rows) : null;
        if (await Samples("all", "champion-rankings", "rows") is not { } champions || await Samples("high", "champion-rankings", "rows") is not { } topChampions ||
            await Samples("all", "augment-rankings", "all") is not { } augments || await Samples("high", "augment-rankings", "all") is not { } topAugments)
        {
            Log.Info("排行檔還沒拿齊，選擇分數的權重表先用上次的");
            return null;
        }
        var (byChampion, byAugment) = (ChoiceWeights.Table(champions, topChampions), ChoiceWeights.Table(augments, topAugments));
        return byChampion.Variance > 0 ? new(0, ChoiceWeights.CurrentFormula, version, byChampion, byAugment, null) : null;   // 新版本剛出、還沒有樣本
    }

    void Adopt(ChoiceWeights fresh) => Use(store =>
    {
        if (weights?.Version == fresh.Version) return 0;   // 同時準備兩次時，後到的不用再換
        // 只看編號與公式，舊公式的內容不一定讀得懂
        var last = store["weights"] is { } saved ? JsonSerializer.Deserialize<JsonElement>(saved) : default(JsonElement?);
        var table = fresh with { Id = (last?.GetProperty("Id").GetInt32() ?? 0) + 1 };
        if (last?.GetProperty("Formula").GetInt32() is { } formula && formula != table.Formula) store.ForgetScores();
        store["weights"] = JsonSerializer.Serialize(table);
        weights = table;
        Configure();
        Log.Info($"選擇分數改用 {table.Version} 版的權重表");
        return 0;
    });

    void Adopt(ChoiceWeights table, TaiwanHabits? habits) => Use(store =>
    {
        if (habits is null || !ReferenceEquals(weights, table)) return 0;   // 總表是空的，或等的時候已經換了另一張表
        store["weights"] = JsonSerializer.Serialize(weights = table with { Taiwan = habits });
        store.ForgetScores(table.Id);
        Configure();
        return 0;
    });

    // ───────────── 自我檢驗 ─────────────

    /// <summary>平常照權重表算參數；通過檢驗後改用反推的四個；本機平均離 0 太遠時，改用本機平均當零點。</summary>
    void Configure()
    {
        config = weights?.Config() ?? RatingConfig.RankingsOnly();
        if (check is { Status: "passed", Fitted: { } f }) config = config with { StyleGain = f.Gain, StyleNoise = f.Noise, StylePersonal = f.Personal, GameNoise = f.Shared };
        if (check.Games >= LocalCenterGames && Math.Abs(check.MeanX) > config.StyleGain) config = config with { XCenter = check.MeanX };
    }

    string Trust => check.Status is "passed" or "failed" ? check.Status : "trial";

    public bool RunCheckIfDue(CancellationToken ct = default)
    {
        var (games, scored, turn) = Use(store => store.Scored is var n && n - checkedAt < CheckEvery ? default : (store.Latest(CheckGames), n, wiped));
        if (games is null) return false;
        var report = SelfCheck.Run(games, ct);
        return Use(store =>
        {
            if (turn != wiped) return false;
            (store["check"], store["checkedAt"]) = (JsonSerializer.Serialize(report), scored.ToString());
            var changed = report.Status != check.Status;
            (check, checkedAt) = (report, scored);
            Configure();
            var verdict = report.Status switch { "passed" => "通過", "failed" => "不通過，分數先收起來", "unsure" => "還不能確定", _ => "資料不夠" };
            Log.Info($"隱藏分自我檢驗：{verdict}（{report.Games} 場、{report.Pairs} 對、{report.Days} 天）");
            return changed;
        });
    }

    // ───────────── 算分 ─────────────

    /// <summary>同一次查詢裡會重複用到的對局與累計，只讀一次。</summary>
    sealed class Reader(MatchStore store)
    {
        readonly Dictionary<long, GameRecord> games = [];
        readonly Dictionary<int, PlayerTotals> totals = [];

        public GameRecord Game(long id) => games.TryGetValue(id, out var found) ? found : games[id] = store.Game(id);
        public PlayerTotals Totals(int id) => id < 0 ? default : totals.TryGetValue(id, out var found) ? found : totals[id] = store.Totals(id);
        /// <summary>這些人各自最近幾場的聯集，舊到新。</summary>
        public GameRecord[] Recent(IEnumerable<int> players, int count)
        {
            var all = players.SelectMany(p => store.Seats(p, count).Select(s => s.Game)).Distinct().ToList().ConvertAll(Game).ToArray();
            Array.Sort(all, GameRecord.ByTime);
            return all;
        }
    }

    /// <summary>某人累計到每一場為止的樣子，用來重現「當時」的分數。</summary>
    sealed class Timeline(IEnumerable<SeatRow> seats)
    {
        readonly List<(long Start, long Game, PlayerTotals After)> steps = [.. Steps(seats)];
        static IEnumerable<(long, long, PlayerTotals)> Steps(IEnumerable<SeatRow> seats)
        {
            var sum = new PlayerTotals();
            foreach (var s in seats)
            {
                sum = new(sum.Games + 1, sum.Scored + (s.X is null ? 0 : 1), sum.Sum + (s.X ?? 0));
                yield return (s.Start, s.Game, sum);
            }
        }
        public PlayerTotals At(in GameRecord game)
        {
            int lo = 0, hi = steps.Count;
            while (lo < hi) { var mid = (lo + hi) / 2; if ((steps[mid].Start, steps[mid].Game).CompareTo((game.Start, game.Id)) <= 0) lo = mid + 1; else hi = mid; }
            return lo == 0 ? default : steps[lo - 1].After;
        }
    }

    /// <summary>單獨算一個人：其他九格當成不知道是誰，引擎就只看他自己的對局。</summary>
    SeatEstimate Estimate(int player, ReadOnlySpan<GameRecord> games, Func<int, PlayerTotals> totals) =>
        RatingEngine.Rate([player, -1, -2, -3, -4, -5, -6, -7, -8, -9], games, totals, config).Players[0];

    /// <summary>最近幾場，每場附上「只用那場以前（含那場）的紀錄」算出來的分數，舊到新。</summary>
    List<(SeatRow Seat, SeatEstimate Then)> History(MatchStore store, Reader reader, int player, int count)
    {
        var seats = store.Seats(player, count + config.MaxHist - 1).Reverse().ToList();
        var games = seats.ConvertAll(s => reader.Game(s.Game)).ToArray();
        var people = new Dictionary<int, Timeline>();
        Timeline Of(int id) => people.TryGetValue(id, out var found) ? found : people[id] = new(store.Seats(id).Reverse());
        var result = new List<(SeatRow, SeatEstimate)>();
        for (int i = Math.Max(0, seats.Count - count); i < seats.Count; i++)
        {
            var now = games[i];
            result.Add((seats[i], Estimate(player, games.AsSpan(Math.Max(0, i + 1 - config.MaxHist)..(i + 1)), id => id < 0 ? default : Of(id).At(now))));
        }
        return result;
    }

    static PlayerRating? Rating(SeatEstimate p) => p.Score is not { } score ? null
        : new(score, p.Margin80!.Value, Percentile(p.Z), p.Level switch { Sufficiency.High => "high", Sufficiency.Mid => "mid", _ => "low" });

    /// <summary>以全分段估算贏過多少人：標準常態分布的累積機率（Abramowitz-Stegun 26.2.17，誤差小於千萬分之一）。</summary>
    static double Percentile(double z)
    {
        double t = 1 / (1 + .2316419 * Math.Abs(z));
        double tail = Math.Exp(-z * z / 2) / Math.Sqrt(2 * Math.PI) * t * (.319381530 + t * (-.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
        return Math.Round(z > 0 ? 1 - tail : tail, 4);
    }

    /// <summary>勝率和旁邊的最近 20 場是同一批；沒有指定英雄時，英雄那兩欄是 0 與 null。</summary>
    static PlayerRecord? Record(MatchStore store, int player, int champion = 0)
    {
        var seats = store.Seats(player).Select(s => (s.Champion, s.Win)).ToList();
        if (seats.Count == 0) return null;
        var recent = seats.Take(RecentGames).Reverse().Select(s => s.Win ? 1 : 0).ToList();
        var same = seats.Where(s => s.Champion == champion).ToList();
        return new(seats.Count, recent, Math.Round(recent.Average(), 4), same.Count, same.Count == 0 ? null : Math.Round(same.Average(s => s.Win ? 1 : 0), 4));
    }

    public LobbyRating RateLobby(IReadOnlyList<LobbyMember> lobby) => Use(store =>
    {
        // 前 5 格是自己這隊、後 5 格是對面。沒存過、隱藏、還不知道是誰的格子留著負數，引擎會當成沒有資料
        int[] seats = [.. Enumerable.Range(1, 10).Select(k => -k)];
        var people = new Dictionary<int, LobbyMember>();
        foreach (var team in lobby.GroupBy(m => m.Mine))
        {
            var at = team.Key ? 0 : 5;
            foreach (var m in team.Take(5)) if (store.IdOf(m.Puuid) is > 0 and var id && people.TryAdd(id, m)) seats[at++] = id;
        }
        var reader = new Reader(store);
        var estimate = RatingEngine.Rate(seats, reader.Recent(people.Keys, config.MaxHist), reader.Totals, config);

        var ratings = new Dictionary<string, PlayerRating>();
        if (Trust != "failed") foreach (var p in estimate.Players) if (Rating(p) is { } rating) ratings[people[p.Player].Puuid] = rating;
        var records = people.ToDictionary(p => p.Value.Puuid, p => Record(store, p.Key, p.Value.ChampionId)!);
        var parties = estimate.Players.Where(p => p.Party > 0).ToDictionary(p => people[p.Player].Puuid, p => p.Party);
        return new LobbyRating(ratings, records, parties, Trust);
    });

    // ───────────── 給網頁的內容（格式見 docs/架構.md 第 3 節） ─────────────

    sealed record RatedPlayer(string Key, string? Name, string? Tag, bool Me, PlayerRating? Rating, PlayerRecord? Record, string RatingState, int Seen, long LastSeen);
    sealed record MatchBrief(long GameId, long At, int Duration, int ChampionId, bool Win, int Kills, int Deaths, int Assists, int[] Augments, int? Score);
    sealed record HistoryPoint(long At, int Score, int Error, bool Win, int ChampionId);

    /// <summary>跟我同場過的人（隱藏的人不算），最近遇到的在前面。</summary>
    readonly record struct Met(int Player, int Seen, long Last);
    static List<Met> Everyone(MatchStore store, Reader reader, int player) => player == 0 ? []
        : [.. store.Seats(player).SelectMany(s => People(reader.Game(s.Game)).Select(p => (Player: p, s.Start)))
            .Where(p => p.Player != player).GroupBy(p => p.Player).Select(g => new Met(g.Key, g.Count(), g.First().Start))];
    static IEnumerable<int> People(GameRecord game) => ((ReadOnlySpan<int>)game.Players).ToArray().Where(p => p > 0);

    /// <summary>客戶端沒開時不知道我是誰，所以記下來，之後沿用上次的。</summary>
    void Remember(MatchStore store, string? myPuuid)
    {
        if (!string.IsNullOrEmpty(myPuuid) && myPuuid != me) store["me"] = me = myPuuid;
    }

    /// <summary>還沒存過自己的紀錄時是 0。</summary>
    int MyId(MatchStore store) => me is null ? 0 : store.IdOf(me);

    RatedPlayer Describe(MatchStore store, Reader reader, int id, int myId, Met met)
    {
        var (key, name, tag) = store.Player(id);
        var rating = Trust == "failed" ? null : Rating(Estimate(id, reader.Recent([id], config.MaxHist), reader.Totals));
        return new(key, name, tag, id == myId, rating, Record(store, id), Trust == "failed" ? "off" : rating is null ? "few" : "ready", met.Seen, met.Last);
    }

    public object GetOverview(string? myPuuid) => Use(store =>
    {
        Remember(store, myPuuid);
        var reader = new Reader(store);
        var myId = MyId(store);
        return new
        {
            me = myId == 0 ? null : new
            {
                player = Describe(store, reader, myId, myId, default),
                history = Trust == "failed" ? [] : History(store, reader, myId, HistoryPoints).Where(h => h.Then.Score is not null)
                    .Select(h => new HistoryPoint(h.Seat.Start, h.Then.Score!.Value, h.Then.Margin80!.Value, h.Seat.Win, h.Seat.Champion)).ToList(),
            },
            recent = Everyone(store, reader, myId).Take(PeopleShown).Select(m => Describe(store, reader, m.Player, myId, m)).ToList(),
            check = new { status = check.Status, pairs = check.Pairs, days = check.Days, correlation = check.Correlation, strongerWins = check.StrongerWins },
            stored = new { players = store.Players, matches = store.Games },
        };
    });

    public object? GetPlayer(string puuid) => Use<object?>(store =>
    {
        var id = store.IdOf(puuid);
        if (id == 0) return null;
        var reader = new Reader(store);
        var myId = MyId(store);
        return new
        {
            player = Describe(store, reader, id, myId, Everyone(store, reader, myId).Find(m => m.Player == id)),
            matches = History(store, reader, id, MatchesShown).AsEnumerable().Reverse().Select(h =>
            {
                var game = reader.Game(h.Seat.Game);
                var p = store.PicksOf(game.Id)[((ReadOnlySpan<int>)game.Players).IndexOf(id)];
                return new MatchBrief(game.Id, game.Start, store.Seconds(game.Id), p.Champion, h.Seat.Win, p.Kills, p.Deaths, p.Assists, p.Augments,
                    Trust == "failed" ? null : h.Then.Score);
            }).ToList(),
        };
    });

    public object Find(string text) => Use(store =>
    {
        var reader = new Reader(store);
        var myId = MyId(store);
        var met = Everyone(store, reader, myId).ToDictionary(m => m.Player);
        return new
        {
            players = store.Find(text).Select(id => (Id: id, Met: met.GetValueOrDefault(id)))
                .OrderByDescending(p => p.Met.Seen).ThenByDescending(p => p.Met.Last).Take(FoundShown)
                .Select(p => Describe(store, reader, p.Id, myId, p.Met)).ToList(),
        };
    });

    public IReadOnlyList<string> NextToFill(int count, string? myPuuid = null) => Use(store =>
    {
        Remember(store, myPuuid);
        var now = time.GetUtcNow();
        var reader = new Reader(store);
        var myId = MyId(store) is > 0 and var known ? known : store.Busiest;
        var chosen = store.Seats(myId, FillGames).SelectMany(s => People(reader.Game(s.Game))).Distinct()
            .Where(p => p != myId && store.NeedsMore(p, EnoughGames, (now - AskAgain).ToUnixTimeMilliseconds())).Take(count).ToList();
        chosen.ForEach(p => store.MarkAsked(p, now.ToUnixTimeMilliseconds()));
        return chosen.ConvertAll(p => store.Player(p).Puuid);
    });
}
