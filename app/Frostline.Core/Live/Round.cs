using Frostline.Stats;

namespace Frostline.Live;

/// <summary>
/// 一局的資料。換一局就換一個新物件：上一局還沒收尾的工作只會寫進舊物件，畫面不可能看到舊資料。
/// </summary>
sealed class Round(IReadOnlySet<string> party, CancellationToken life)
{
    /// <summary>第一輪每人查幾場；第二輪從這一場接著往前查。</summary>
    public const int FirstLook = 20;
    const int EnoughFoes = 4;   // 對面至少要知道這麼多位，才說得出偏哪一種傷害

    /// <summary>這一局的戰績查詢；散場、離開或進入對局就取消。</summary>
    public CancellationTokenSource Queries { get; } = CancellationTokenSource.CreateLinkedTokenSource(life);
    /// <summary>排隊前在同一個大廳的人。</summary>
    public IReadOnlySet<string> Party { get; } = party;

    public GamePhase Phase { get; set; }
    public long GameId { get; set; }
    public bool Supported { get; set; }
    public bool Played { get; set; }
    public bool Finished { get; set; }
    /// <summary>最後一份有名單的狀況。</summary>
    public GameSnapshot Roster { get; set; } = new();

    /// <summary>第一輪的結果。鍵是 puuid；值是 null 代表還在查。</summary>
    public Dictionary<string, HistoryStatus?> Looked { get; } = [];
    /// <summary>已經補查過更早場次的人，成不成功都算。</summary>
    public HashSet<string> LookedFurther { get; } = [];
    public Dictionary<string, string> Names { get; } = [];
    public int Busy { get; set; }
    public IReadOnlyList<LobbyMember> Members { get; set; } = [];
    public LobbyRating Rated { get; set; } = new(new Dictionary<string, PlayerRating>(), new Dictionary<string, PlayerRecord>(), new Dictionary<string, int>(), "trial");
    public bool NeedsRating { get; set; }

    /// <summary>選角時顯示用的英雄名字與排行；還沒拿到是空的。</summary>
    public IReadOnlyDictionary<int, (string Name, string IconPath)> ChampionNames { get; set; } = new Dictionary<int, (string, string)>();
    public IReadOnlyDictionary<int, ChampionRank> Ranks { get; set; } = new Dictionary<int, ChampionRank>();
    /// <summary>五個人搭不搭的規則；還沒拿到、或沒有是 null。</summary>
    public Lineup? Lineup { get; set; }
    /// <summary>選角時自己最該拿哪一位，才最配隊友；手上這位就最配時是手上這位。說不準、或不用看是 0。</summary>
    public int Match { get; private set; }
    /// <summary>我方每個人該換成候補席的誰，照名單順序；不必換是 0。說不準、或不用看是空的。</summary>
    public IReadOnlyList<int> Swaps { get; private set; } = [];
    /// <summary>四位隊友合起來缺什麼。</summary>
    public IReadOnlyList<string> Lacks { get; private set; } = [];

    public int Champion { get; set; }
    public int WrittenChampion { get; set; }
    public ChampionAdvice? Advice { get; set; }
    /// <summary>出裝有沒有放進商店，沒放成時是原因。還沒處理是 null。</summary>
    public (bool Written, string? Problem)? Shop { get; set; }
    /// <summary>這位英雄選定 2 秒沒再換，可以去拿那份大的了。</summary>
    public bool Settled { get; set; }
    /// <summary>手上和身上的東西會讓建議怎麼變。還沒拿到、或沒有這位的資料是 null，都照平常的。</summary>
    public Fit? Fit { get => _fit; set => (_fit, _worn) = (value, null); }
    /// <summary>Fit 和它要用的圖都拿過了，成不成功都算。</summary>
    public bool FitTried { get; set; }
    /// <summary>畫面上現在的那一套。還沒有 Fit 是 null。</summary>
    public Outfit? Outfit { get; private set; }
    /// <summary>每個流派現在最好的那一套，勝率高的在前。還沒有 Fit 是 null。</summary>
    public IReadOnlyList<Outfit>? Ways { get; private set; }
    /// <summary>每位英雄平常打出多少物理、魔法傷害；還沒拿到是空的。</summary>
    public IReadOnlyDictionary<int, ChampionDamage> Damage { get; set; } = new Dictionary<int, ChampionDamage>();
    /// <summary>對面的傷害有幾成是物理。對面五位一進載入畫面就不會再變，所以整場都是同一個數字；不知道、或不用看是 null。</summary>
    public double? Physical { get; private set; }
    /// <summary>已經記進紀錄檔的、統計裡沒有的裝備。</summary>
    public HashSet<int> Unknown { get; } = [];
    /// <summary>這一場買過推薦裡沒有的成裝，代表他有自己的出法。</summary>
    public bool OwnWay => _astray.Count > 0;
    Fit? _fit;
    (Outfit? Outfit, IReadOnlyList<Outfit>? Ways) _before;   // 選最近那一張之前的那幾套
    IReadOnlyList<int>? _worn;   // 現在這一套是照身上有這些算的；手上的變了就要重算，是 null
    IReadOnlyList<int> _had = [];   // 上一次算的時候身上有什麼
    readonly HashSet<int> _astray = [];   // 買的當下推薦裡沒有的成裝
    readonly Dictionary<int, IReadOnlyList<LiveStyle>> _styles = [];

    public IReadOnlyDictionary<int, AugmentInfo> Augments { get; set; } = new Dictionary<int, AugmentInfo>();
    /// <summary>還在等著選的這幾張。面板收起來也留著，只是都不 Here。</summary>
    public IReadOnlyList<SeenAugment> Seen { get; set; } = [];
    /// <summary>最後一次還看得到任何一張的時間。</summary>
    public long SeenAt { get; set; }
    /// <summary>什麼時候按了收起面板的按鈕。卡片還在，但標籤要先收；真的收了、或等不到它收就清掉。</summary>
    public long? Folding { get; set; }
    public int Stage { get; set; }
    /// <summary>這一場選了哪幾張，照順序。不確定的不記。</summary>
    public IReadOnlyList<int> Picked => _picked;
    readonly List<int> _picked = [];
    /// <summary>面板開著時，左鍵在什麼時候、按在哪裡（螢幕實際像素）。</summary>
    public List<(long At, int X, int Y)> Clicks { get; } = [];
    /// <summary>剛當成「選完」的那一組、那次有沒有記進 Picked、什麼時候。同樣的牌再出現，代表那次其實還沒選。</summary>
    public (IReadOnlyList<SeenAugment> Cards, int Stage, bool Known, long At)? Last { get; set; }

    /// <summary>對局中：對外的查詢都要停。斷線重連會短暫回到載入，一樣算對局中。</summary>
    public bool Playing => Played && Phase is GamePhase.Loading or GamePhase.Game;
    public bool Looking => Supported && !Played && Phase is GamePhase.Select or GamePhase.Loading;

    /// <summary>換英雄了，上一位的都不算數。</summary>
    public void Change(int champion)
    {
        Champion = champion;
        (Advice, Shop, Fit, Outfit, Ways, _before) = (null, null, null, null, null, default);
        Settled = FitTried = false;
    }

    public void Pick(int augment)
    {
        _before = (Outfit, Ways);
        _picked.Add(augment);
        _worn = null;
    }

    /// <summary>剛才那一張其實還沒選：每一派的出裝也回到選之前的那一套，不要停在差不多好的別套。</summary>
    public void Unpick()
    {
        (Outfit, Ways) = _before;
        _picked.RemoveAt(_picked.Count - 1);
        _worn = null;
    }

    /// <summary>選角時看誰該換成誰。四位隊友都選定了才說得準；還在選卡片時只挑卡片，選定後從候補席挑。</summary>
    /// <param name="mine">要不要看自己</param>
    /// <param name="mates">要不要看隊友</param>
    public void Pair(GameSnapshot now, bool mine, bool mates)
    {
        (Match, Swaps, Lacks) = (0, [], []);
        if (Lineup is null || !Supported || now.Phase != GamePhase.Select || !mine && !mates) return;
        List<RosterPlayer> team = [.. Roster.Players.Where(p => p.Mine)];
        var me = team.FindIndex(p => p.Me);
        if (me < 0 || team.Any(p => !p.Me && (p.Picking || p.ChampionId == 0))) return;

        // 還在選卡片時，客戶端可能把點到的那張先當成手上的
        var choosing = now.Cards.Count > 0;
        var held = choosing ? 0 : team[me].ChampionId;
        if (Lineup.Better([.. team.Select(p => p.Me ? held : p.ChampionId)], me, choosing ? now.Cards : now.Bench, id => Ranks.GetValueOrDefault(id)?.WinRate, mine, mates && !choosing) is not { } better) return;
        if (mates && !choosing) Swaps = better;
        if (!mine) return;
        Match = better[me] != 0 ? better[me] : held;
        Lacks = Lineup.Lacks([.. team.Where(p => !p.Me).Select(p => p.ChampionId)]);
    }

    /// <summary>照手上的海克斯、身上的裝備和對面的傷害，看現在該出哪一套、各流派贏多少。可以一直呼叫，東西沒變就不重算。</summary>
    /// <param name="foes">要不要看對面的傷害</param>
    public void Suit(IReadOnlyList<int> worn, bool foes = true)
    {
        var physical = foes ? Facing() : null;
        if (_worn?.SequenceEqual(worn) == true && physical == Physical) return;
        // 和買的當下推的那一套比：買了之後，推的就會跟著他換
        if (Fit is { } fit && Outfit is { } shown && !_had.SequenceEqual(worn)) _astray.UnionWith(fit.Odd(_picked, worn, shown).Except(fit.Odd(_picked, _had, shown)));
        (_had, _worn, Physical) = (worn, worn, physical);
        _styles.Clear();
        (Outfit, Ways) = (Fit?.Choose(_picked, worn, Outfit, physical), Fit?.Ways(_picked, worn, Outfit, Ways, physical));
    }

    /// <summary>這一套跟不上他自己買的：還在身上，這一套卻用不到。</summary>
    public bool Lags(Outfit outfit) => OwnWay && Fit?.Odd(_picked, _had, outfit).Any(_astray.Contains) == true;

    double? Facing()
    {
        var known = Roster.Players.Where(p => !p.Mine).Select(p => Damage.GetValueOrDefault(p.ChampionId)).Where(d => d.Physical + d.Magic > 0).ToList();
        return known.Count < EnoughFoes ? null : known.Sum(d => d.Physical) / known.Sum(d => d.Physical + d.Magic);
    }

    /// <summary>流派的中文名。</summary>
    public string Style(string key) => Advice?.Styles.GetValueOrDefault(key) ?? key;

    /// <summary>再拿這張海克斯之後，各流派的勝率。沒有重算之前都給同一份，浮窗才比得出卡片沒變、不用重畫。</summary>
    public IReadOnlyList<LiveStyle> Styles(int augment)
    {
        if (Fit is null || Ways is null) return [];
        if (!_styles.TryGetValue(augment, out var known))
            _styles[augment] = known = [.. Fit.Styles(augment, _picked, Ways).Select(s => new LiveStyle(s.Key, Style(s.Key), s.Rate, s.Fits))];
        return known;
    }

    /// <summary>可以拿來查的識別碼；名字隱藏的人一律是 null。</summary>
    public static string? PuuidOf(RosterPlayer p) => p.Hidden || string.IsNullOrEmpty(p.Puuid) ? null : p.Puuid;

    /// <summary>
    /// 下一個要查誰、從第幾場開始，次序是自己、我方、對手。每個人的第一輪都有結果之後，才輪到補前面的場次。
    /// </summary>
    public (string Puuid, int Start)? NextToAsk()
    {
        List<string> people = [.. Roster.Players.OrderBy(p => p.Me ? 0 : p.Mine ? 1 : 2).Select(PuuidOf).OfType<string>()];
        if (people.Find(p => !Looked.ContainsKey(p)) is { } fresh) return (fresh, 0);
        if (Looked.ContainsValue(null)) return null;
        return people.Find(p => Looked[p] == HistoryStatus.Ok && !LookedFurther.Contains(p)) is { } more ? (more, FirstLook) : null;
    }
}
