// 各部分之間的約定。改這個檔會影響所有人，實作的人不要自行更改；需要調整時在回報裡提出。
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Frostline;

// ───────────────────────── 設定 ─────────────────────────

/// <summary>使用者設定。JSON 用小駝峰，網頁介面直接讀寫同一組名稱。</summary>
public sealed record Settings
{
    public string Theme { get; init; } = "system";        // system | dark | light
    public string Motion { get; init; } = "on";           // on | off
    public string Font { get; init; } = "sans";           // sans 俐落 | line 剛硬 | round 圓潤。網頁和遊戲裡的標籤一起換
    public int Zoom { get; init; } = 100;                 // 介面放大幾 %：90 | 100 | 110 | 125 | 150
    public string Bracket { get; init; } = "all";         // all | high
    public string Version { get; init; } = "latest";
    public bool AutoAccept { get; init; } = false;        // 使用者 2026-12-24 決定預設改成關（0.1.0 是開的）：人不在也會按，進場沒人打會被當成掛機
    public bool WriteBuilds { get; init; } = true;
    public bool OverlayAugments { get; init; } = true;
    public string AugmentStyle { get; init; } = "number"; // tier | number
    public string TierNames { get; init; } = "words";     // words（夯、頂級、人上人、NPC、拉完了）| letters（S、A、B、C、D）
    public bool OverlayRatings { get; init; } = true;
    public bool OverlaySelect { get; init; } = true;      // 選角顯示英雄評級
    public bool FitMine { get; init; } = true;            // 選角時標出自己該換成誰，最配現在的隊友
    public bool FitMates { get; init; } = true;           // 滑鼠停在隊友那一列，才顯示他該換成誰。平常看不到，所以預設開
    public bool FoeDamage { get; init; } = true;          // 對面偏物理或偏魔法時，換擋得住的裝備
    public bool IdleFill { get; init; } = false;          // 閒時補資料：使用者決定，預設一定要關
    public bool StartWithWindows { get; init; } = false;
    public bool SleepInGame { get; init; } = true;
    public string Updates { get; init; } = "auto";        // auto 自己換好 | ask 下載好再提醒 | off。使用者 2026-12-24 決定預設全自動、不用按
    public bool ConvertId { get; init; } = true;          // 複製到英雄聯盟的 ID 時自動轉換
    public bool IdTwoLines { get; init; } = true;         // 名稱和 # 分成兩行
    static readonly string[] DefaultSounds = ["chrome", "League of Legends"];
    public IReadOnlyList<string> LiveSounds { get; init; } = DefaultSounds; // 直播帶哪些程式的聲音。內容一樣就要沿用同一份，不然比較時會當成有變
    public bool Clips { get; init; } = false;             // 自動剪片：打的時候在背景錄，打完把精彩的地方剪出來
    public IReadOnlyList<string> ClipFolders { get; init; } = []; // 第一個是影片現在存的地方，後面是以前存過的（那裡的影片還是要列出來）；空的＝「影片」裡的「霜線剪片」
    static readonly string[] DefaultClipSounds = ["League of Legends"];
    public IReadOnlyList<string> ClipSounds { get; init; } = DefaultClipSounds; // 剪片要錄哪些程式的聲音
    public bool ClipMic { get; init; } = false;           // 自己的麥克風要不要錄進去
    public int ClipHeight { get; init; } = 1080;          // 橫式多高：1080 | 1440 | 2160
    public int ClipStreak { get; init; } = 2;             // 幾連殺以上才剪：1（雙殺以上，加上特別精彩的單殺）| 2 | 3 | 4 | 5
    public int ClipLimit { get; init; } = 20;             // 影片最多留幾 GB，超過就從最舊的刪，收藏的不刪；0＝不限
    public string? InstallDirectory { get; init; }        // 英雄聯盟安裝目錄，第一次找到後記住
    public double[]? OverlayPosition { get; init; }       // 隱藏分浮窗左上角，占遊戲視窗的比例
}

public interface ISettingsStore
{
    Settings Current { get; }
    /// <summary>參數是（舊，新）。在呼叫 Patch 的執行緒上觸發。</summary>
    event Action<Settings, Settings>? Changed;
    /// <summary>只更新有給的欄位；不認識或型別不對的欄位忽略。</summary>
    Settings Patch(JsonElement patch);
    Settings Update(Func<Settings, Settings> change);
}

// ───────────────────────── 統計資料 ─────────────────────────

public sealed record AssetFile(byte[] Bytes, string ContentType);

/// <summary>一位英雄的建議。給浮窗與寫入出裝用，數字都是 0～1 的比例。</summary>
/// <param name="Builds">要放進商店的那幾套出裝，最多三套，第一套是平常該出的；沒有資料是空的</param>
public sealed record ChampionAdvice(
    int ChampionId, string Name, string IconPath, double WinRate,
    IReadOnlyDictionary<int, AugmentAdvice> Augments,                  // 不分第幾次
    IReadOnlyDictionary<int, IReadOnlyDictionary<int, AugmentAdvice>> AugmentsByStage, // 鍵 1～4；每一次都有全部的海克斯，缺的用比較粗的資料補
    IReadOnlyList<BuildAdvice> Builds)
{
    /// <summary>流派代號對中文名，來源有的都在。</summary>
    public IReadOnlyDictionary<string, string> Styles { get; init; } = new Dictionary<string, string>();

    /// <summary>這一套在商店裡叫什麼，例如 霜線｜加里歐 坦克 57.9%。</summary>
    public string Title(BuildAdvice build) => $"霜線｜{Name} {build.Style} {build.WinRate * 100:0.0}%";
}

/// <param name="Gain">拿了之後的勝率 − 這位英雄平常的勝率</param>
/// <param name="TaiwanGain">AramMeta 的台服提升；沒有或樣本不足是 null</param>
/// <param name="Value">修正過樣本多寡的提升。推薦哪一張、浮窗寫的數字都用這個，冷門海克斯才不會靠運氣排到前面</param>
/// <param name="General">true＝這位英雄沒有這個海克斯的資料，用的是全部英雄的</param>
public sealed record AugmentAdvice(int Id, string Name, string Rarity, string IconPath, string Tier, double WinRate, double Gain, long Samples, double? TaiwanGain, double Value = 0, bool General = false)
{
    /// <summary>各站平均後相當於幾場的份量，算誤差用這個；Samples 是合計，國服兩站會重複算到同一批對局。這一次選沒有自己的資料時兩個都是 0。</summary>
    public double Evidence { get; init; }
}

/// <param name="Key">來源的流派代號，例如 crit</param>
/// <param name="Style">流派的中文名，例如 暴擊</param>
/// <param name="Icons">核心裝備的圖示路徑，順序和 Core 一樣</param>
public sealed record BuildAdvice(string Key, string Style, IReadOnlyList<int> Starters, IReadOnlyList<int> Core, int? Boots, IReadOnlyList<int> Later,
    string SkillOrder, double WinRate, long Samples, IReadOnlyList<string> Icons);

public sealed record AugmentInfo(int Id, string Name, string Rarity, string IconPath);

/// <summary>一位英雄平均每分鐘打在敵方英雄身上的傷害，不含真實傷害。</summary>
public readonly record struct ChampionDamage(double Physical, double Magic);

/// <summary>一位英雄在英雄排行裡的成績，和網頁的英雄排行榜是同一份。</summary>
/// <param name="Tier">T0～T4；來源給了沒看過的分級是 null</param>
public sealed record ChampionRank(int Rank, string? Tier, double WinRate, long Samples);

/// <summary>三個統計網站各自的東西。沒有參加平均、或沒有這一筆的是 null。只給主視窗用，浮窗不可以顯示單一網站的數字。</summary>
public sealed record BySite<T>(T? Aramkit, T? Aramhex, T? Arammeta) where T : class;
public sealed record SiteRate(double WinRate, long Games);
/// <param name="Gain">在這一站，拿了之後的勝率 − 這位英雄平常的勝率</param>
public sealed record SiteGain(double Gain, long Games);

/// <summary>一位英雄平均後的成績，和各站自己的。海克斯排行也用它，只是 Tier 是 S～D。</summary>
/// <param name="Evidence">相當於幾場的份量，和 AugmentAdvice 的一樣</param>
public sealed record ChampionAverage(ChampionRank Average, BySite<SiteRate> Sites, double Evidence);

/// <summary>一位英雄平均後的建議，和各站自己的數字。</summary>
/// <param name="Augments">第一個鍵是第幾次選（0 代表不分），第二個鍵是海克斯；每一站都沒有的不會出現</param>
public sealed record AdviceDetail(ChampionAdvice Advice, BySite<SiteRate> Sites, IReadOnlyDictionary<int, IReadOnlyDictionary<int, BySite<SiteGain>>> Augments);

/// <summary>一個統計網站目前的狀況。</summary>
/// <param name="Id">aramkit | aramhex | arammeta，和 BySite 的欄位同名</param>
/// <param name="Server">國服 | 台服</param>
/// <param name="Version">例如 16.24；還沒有資料是 null</param>
/// <param name="Date">資料日期 yyyy-MM-dd；來源沒寫是 null</param>
/// <param name="Matches">幾場對局</param>
/// <param name="Used">這次有沒有參加平均</param>
/// <param name="Reason">沒參加的原因：version 版本不同 | missing 抓不到 | old 正在看舊版本，只用 ARAMKit | bracket 正在看高分段，但它不分高低。有參加是 null</param>
public sealed record SourceInfo(string Id, string Name, string Server, string? Version, string? Date, long? Matches, bool Used, string? Reason);

public interface IStatsSource
{
    /// <summary>/api/ak/{path}：ARAMKit 的 JSON 原檔。path 例如 data/versions.json。找不到回 null，連線失敗丟例外。</summary>
    Task<byte[]?> GetJsonAsync(string path, CancellationToken ct = default);
    /// <summary>/api/img/{path}：只接受 assets/ 開頭。</summary>
    Task<AssetFile?> GetAssetAsync(string path, CancellationToken ct = default);
    /// <summary>/api/splash/{id}：英雄橫幅。</summary>
    Task<AssetFile?> GetSplashAsync(int championId, CancellationToken ct = default);
    /// <summary>精簡過的台服 JSON，path 是 summary 或 champion/{id}，格式見 docs/資料格式.md。拿不到回 null。只給程式內部算，不可以整份給網頁或匯出。</summary>
    Task<byte[]?> GetTaiwanAsync(string path, CancellationToken ct = default);

    Task<ChampionAdvice?> GetAdviceAsync(int championId, CancellationToken ct = default);
    /// <summary>手上的海克斯和身上的裝備，會讓這位英雄的建議怎麼變。來源一位英雄就有 5～11 MB，所以確定要玩這位才要；沒有這位的資料是 null。</summary>
    Task<Stats.Fit?> GetFitAsync(int championId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<int, AugmentInfo>> GetAugmentsAsync(CancellationToken ct = default);
    Task<IReadOnlyDictionary<int, (string Name, string IconPath)>> GetChampionNamesAsync(CancellationToken ct = default);
    /// <summary>全部英雄的名次、分級、勝率與場次，照設定的分段與版本，已經是各站的平均。拿不到回空的。</summary>
    Task<IReadOnlyDictionary<int, ChampionRank>> GetChampionRanksAsync(CancellationToken ct = default);
    /// <summary>和 GetChampionRanksAsync 同一次計算，多了各站自己的數字。</summary>
    Task<IReadOnlyDictionary<int, ChampionAverage>> GetChampionAveragesAsync(CancellationToken ct = default);
    /// <summary>全部英雄合在一起的海克斯排行，各站的平均：第 0 份不分第幾次選，後面四份是第 1～4 次。AramHex 沒有這份資料。拿不到時每一份都是空的。</summary>
    Task<IReadOnlyList<IReadOnlyDictionary<int, ChampionAverage>>> GetAugmentAveragesAsync(CancellationToken ct = default);
    /// <summary>和 GetAdviceAsync 同一次計算，多了各站自己的數字。</summary>
    Task<AdviceDetail?> GetAdviceDetailAsync(int championId, CancellationToken ct = default);
    /// <summary>每位英雄平常打出多少物理、魔法傷害，只用來估對面偏哪一種。來自台服，不分版本和分段；只讀存好的檔案，不連線。沒有是空的。</summary>
    Task<IReadOnlyDictionary<int, ChampionDamage>> GetDamageAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<int, ChampionDamage>>(new Dictionary<int, ChampionDamage>());
    /// <summary>五個人搭不搭的規則，選角時挑人用。來自台服，不分版本和分段；只讀存好的檔案，不連線。每次都是新的一份，沒有是 null。</summary>
    Task<Stats.Lineup?> GetLineupAsync(CancellationToken ct = default) => Task.FromResult<Stats.Lineup?>(null);
    /// <summary>照買到的先後看自己走哪一派的方法；拿不到裝備資料是 null。</summary>
    Task<Stats.StyleOf?> GetStyleOfAsync(CancellationToken ct = default) => Task.FromResult<Stats.StyleOf?>(null);
    /// <summary>每一站的版本、日期、場數，和這次有沒有參加平均。順序固定，一定有三筆。</summary>
    Task<IReadOnlyList<SourceInfo>> GetSourcesAsync(CancellationToken ct = default);
    /// <summary>沒有人開畫面也把總表更新好。每一站照自己的間隔問，時間還沒到就只讀存好的檔案，不連線。</summary>
    Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
    /// <summary>使用者按了「更新數據」：不管間隔，每一站現在就去看有沒有新的，做完才回來。十分鐘內問過的不再問。</summary>
    /// <returns>每一站都問到了。有一站連不上，或正在選角、對局是假</returns>
    Task<bool> RenewAsync(CancellationToken ct = default) => Task.FromResult(true);
    /// <summary>還有一站沒抓完，現在給的數字可能少一站或是上一份的。</summary>
    bool Updating => false;
    long CacheBytes { get; }
    /// <summary>對局中設為真：只用存過的檔案，不對外連線。</summary>
    bool Suspended { get; set; }
}

// ───────────────────────── 遊戲客戶端 ─────────────────────────

[JsonConverter(typeof(JsonStringEnumConverter<GamePhase>))]
public enum GamePhase
{
    [JsonStringEnumMemberName("offline")] Offline,
    [JsonStringEnumMemberName("idle")] Idle,
    [JsonStringEnumMemberName("lobby")] Lobby,
    [JsonStringEnumMemberName("queue")] Queue,
    [JsonStringEnumMemberName("ready")] Ready,
    [JsonStringEnumMemberName("select")] Select,
    [JsonStringEnumMemberName("loading")] Loading,
    [JsonStringEnumMemberName("game")] Game,
    [JsonStringEnumMemberName("ended")] Ended,
}

/// <summary>名單裡的一個人。Hidden 為真時 Puuid、Name 一定是 null，任何地方都不可以回推。</summary>
/// <param name="Picking">選角時還沒選定；ChampionId 可能只是他正在看的那一張</param>
public sealed record RosterPlayer(
    string? Puuid, string? Name, string? Tag, bool Hidden, bool Me, bool Mine, int ChampionId, int Slot, int PremadeId, bool Picking = false);

/// <summary>客戶端目前的狀況。每次有變化就給一份新的，不可變。</summary>
public sealed record GameSnapshot
{
    public GamePhase Phase { get; init; } = GamePhase.Offline;
    public int QueueId { get; init; }
    /// <summary>是不是有統計的大混戰（2400、2401、2403、2405）。</summary>
    public bool Supported { get; init; }
    public long GameId { get; init; }
    public int? MapId { get; init; }                 // 1 咆嘯深淵、2 高辛渡口、3 屠戮大橋；認不出是 null
    public string? MySide { get; init; }             // blue | red | null（還不知道）
    public string? MyPuuid { get; init; }
    public int MyChampionId { get; init; }
    public bool MyPickLocked { get; init; }
    public IReadOnlyList<RosterPlayer> Players { get; init; } = [];
    /// <summary>開局發給自己的英雄卡片，照畫面由左到右。只有還在選卡片時才有，選定後就是空的。</summary>
    public IReadOnlyList<int> Cards { get; init; } = [];
    public IReadOnlyList<int> Bench { get; init; } = [];
    /// <summary>身上的裝備，照編號排，連半成品也有；不含消耗品和飾品。只有對局中會讀。</summary>
    public IReadOnlyList<int> Worn { get; init; } = [];
    public int GameProcessId { get; init; }          // 局內介面開始回應後才有值
    /// <summary>這一場什麼時候開打的（Unix 毫秒），從遊戲裡的時間推回去；還沒開打是 0。</summary>
    public long StartedAt { get; init; }
    /// <summary>這一場打完了。還沒打完、或打完時不在場（斷線沒回來、客戶端也關了）是 null。</summary>
    public GameOver? Over { get; init; }
    public string? GameVersion { get; init; }        // 客戶端的版本前兩段，例如 16.24；還不知道是 null
}

/// <summary>一場打完的樣子。</summary>
/// <param name="Won">局內介面說自己贏還是輸；沒聽到是 null，不要猜</param>
/// <param name="Seconds">打了幾秒</param>
public sealed record GameOver(bool? Won, int Seconds);

/// <summary>局內：現在有沒有待選的海克斯、該不該開始看畫面。</summary>
/// <param name="Stage">第幾次選，1～4</param>
/// <param name="Pending">等級換算下來還有沒選的次數</param>
/// <param name="ShouldLook">選擇畫面可能跳出來的時候：開場 120 秒內、陣亡中、復活 20 秒內。有些海克斯會多送一次，所以沒有待選也要看，只是看得比較慢</param>
public sealed record AugmentMoment(int Stage, int Level, bool Pending, bool ShouldLook);

public interface IGameClient : IAsyncDisposable
{
    GameSnapshot Current { get; }
    /// <summary>在背景執行緒觸發；處理的人不可以卡住它。</summary>
    event Action<GameSnapshot>? Changed;
    event Action<AugmentMoment>? AugmentMomentChanged;
    void Start();
    /// <summary>選海克斯面板消失後呼叫，代表這次選完了。</summary>
    void MarkAugmentPicked();
    /// <summary>收回上一次 MarkAugmentPicked：同一組牌又出現，其實還沒選。</summary>
    void UndoAugmentPicked();
    /// <summary>把出裝放進商店。只動自己建立的那幾份；做不到時回傳原因，成功回 null。</summary>
    Task<string?> WriteBuildAsync(ChampionAdvice advice, CancellationToken ct = default);
}

// ───────────────────────── 對戰紀錄 ─────────────────────────

public sealed record MatchPlayer(
    string Puuid, string? Name, string? Tag, int ChampionId, bool Blue, bool Win,
    int Kills, int Deaths, int Assists, int Damage, int DamageTaken, int Gold,
    IReadOnlyList<int> Augments, IReadOnlyList<int> Items, IReadOnlyList<int> Spells);

/// <param name="Counts">可以拿來算分：10 人、滿 5 分鐘、沒有提早重開、佇列是大混戰</param>
public sealed record MatchRecord(long GameId, int QueueId, long StartMs, int DurationSec, int? MapId, bool Counts, IReadOnlyList<MatchPlayer> Players);

[JsonConverter(typeof(JsonStringEnumConverter<HistoryStatus>))]
public enum HistoryStatus { Ok, Empty, Private, Failed }

public sealed record HistoryResult(HistoryStatus Status, IReadOnlyList<MatchRecord> Matches);

public interface IMatchHistory
{
    /// <summary>查一個人最近的大混戰。內部自己排隊、限速、換權杖；進入對局後一律取消。</summary>
    Task<HistoryResult> GetRecentAsync(string puuid, int startIndex = 0, int count = 20, CancellationToken ct = default);
    Task<MatchRecord?> GetMatchAsync(long gameId, CancellationToken ct = default);
}

// ───────────────────────── 推估隱藏分 ─────────────────────────

/// <summary>一個人的推估分。Score 刻度 1500 ± 250，Error 是 80% 區間的一半。Coverage：low | mid | high。</summary>
public sealed record PlayerRating(double Score, double Error, double Percentile, string Coverage);

/// <summary>一個人的戰績。就算分數估不準或被收起來，這份還是可以顯示。</summary>
/// <param name="Games">本機存了他幾場</param>
/// <param name="Recent">最近最多 20 場，1 贏 0 輸，舊到新</param>
public sealed record PlayerRecord(int Games, IReadOnlyList<int> Recent, double WinRate, int ChampionGames, double? ChampionWinRate);

public sealed record LobbyMember(string Puuid, int ChampionId, bool Mine);

/// <param name="Ratings">鍵是 puuid；資料不足的人不會出現在裡面。Trust 是 failed 時一定是空的</param>
/// <param name="Records">鍵是 puuid；本機有存過至少一場的人都有</param>
/// <param name="Parties">鍵是 puuid，值相同代表近期常同隊（可能一起排）；沒有就不列</param>
/// <param name="Trust">trial 還沒通過自我檢驗（標「試算中」）| passed 通過 | failed 不通過（收起分數，只顯示戰績）</param>
public sealed record LobbyRating(IReadOnlyDictionary<string, PlayerRating> Ratings, IReadOnlyDictionary<string, PlayerRecord> Records, IReadOnlyDictionary<string, int> Parties, string Trust);

public interface IRatingService : IDisposable
{
    /// <summary>準備權重表：每個版本只向統計來源要 4 個排行檔與台服總表。連不上就先用上次的（都沒有時先存對局，之後補算），並丟例外讓呼叫的人晚點再試。</summary>
    Task PrepareAsync(CancellationToken ct = default);
    /// <summary>新增約 500 場才需要重新自我檢驗。約一秒的純計算，協調者只在閒置時於背景呼叫。回傳結論有沒有改變。</summary>
    bool RunCheckIfDue(CancellationToken ct = default);
    /// <summary>存進本機資料庫，重複的 gameId 自動略過。回傳真正新增幾場。</summary>
    int AddMatches(IEnumerable<MatchRecord> matches);
    LobbyRating RateLobby(IReadOnlyList<LobbyMember> lobby);
    /// <summary>/api/rating/overview、/api/rating/player/{puuid}、/api/rating/find?q= 的內容，格式見 docs/架構.md。</summary>
    object GetOverview(string? myPuuid);
    object? GetPlayer(string puuid);
    object Find(string text);
    /// <summary>閒時補資料要查誰：最近同場過、但紀錄還很少的人。給過的人三天內不再給，所以要用幾個就要幾個。</summary>
    IReadOnlyList<string> NextToFill(int count, string? myPuuid = null);
    void Wipe();
}

// ───────────────────────── 畫面辨識 ─────────────────────────

/// <summary>辨識到的一張卡。位置是整張卡片外框，螢幕實際像素。</summary>
/// <param name="Here">這一刻看不看得到。面板收起來、被別的視窗蓋住、正在重抽時是 false</param>
public sealed record SeenAugment(int Id, double Confidence, int Left, int Top, int Width, int Height, bool Here = true);

public interface IAugmentReader
{
    /// <summary>載入畫面時先載入辨識引擎並空跑一次，免得第一次要等。</summary>
    Task PrepareAsync(CancellationToken ct = default);
    /// <summary>對局結束後釋放引擎與這一場記住的位置。</summary>
    void Release();
    /// <summary>
    /// 看一次遊戲視窗。面板只是收起來、還沒選的時候，照樣給剛才那幾張，只是都不 Here；
    /// 真的沒有面板才回空清單。任何失敗都回空清單，不丟例外。
    /// </summary>
    Task<IReadOnlyList<SeenAugment>> ReadAsync(nint gameWindow, IReadOnlyDictionary<int, AugmentInfo> known, CancellationToken ct = default);
    /// <summary>螢幕上的這一點是不是收起面板的藍色按鈕，而且按鈕真的在。任何失敗都回 false，不丟例外。</summary>
    Task<bool> IsFoldButtonAsync(nint gameWindow, int x, int y, CancellationToken ct = default);
}

// ───────────────────────── 給畫面看的對局狀態（/api/live 與 'live' 訊息） ─────────────────────────

public sealed record LiveState
{
    public GamePhase Phase { get; init; }
    public bool? Supported { get; init; }
    public int? MapId { get; init; }
    public IReadOnlyList<LiveTeam> Teams { get; init; } = [];
    /// <summary>開局的英雄卡片，照畫面由左到右。選定後、不在選角、不是有統計的模式時是空的。</summary>
    public IReadOnlyList<LiveChampion> Cards { get; init; } = [];
    /// <summary>候補席，照畫面由左到右，和客戶端給的順序一樣。不在選角、不是有統計的模式時是空的。</summary>
    public IReadOnlyList<LiveChampion> Bench { get; init; } = [];
    /// <summary>四位隊友合起來缺什麼，該由自己補：physical、magic 是傷害種類，其他是 frontline、wave_clear、engage、cc、damage、poke、sustain。不缺、還說不準、或設定關著是空的。</summary>
    public IReadOnlyList<string> Lacks { get; init; } = [];
    public LiveBuild? Build { get; init; }
    /// <summary>每個流派現在最好的那一套，勝率高的在前；現在推的那一套（Key 和 Build 一樣）一定在裡面。還不知道各種搭配的成績時是 null。</summary>
    public IReadOnlyList<LiveWay>? Ways { get; init; }
    public LiveAugments? Augments { get; init; }
    /// <summary>這一場選了哪幾張海克斯，照選的順序。不確定選了哪張的那幾次不列。</summary>
    public IReadOnlyList<int> Picked { get; init; } = [];
    /// <summary>還沒拿的海克斯，照手上和身上的東西重算過，由好到壞；都還空著時和英雄建議的一樣。還不知道各種搭配的成績時是 null，看英雄建議就好。</summary>
    public IReadOnlyList<LiveGain>? Suited { get; init; }
    /// <summary>對面的傷害偏哪一種。還不知道對面是誰、沒有資料、或設定關掉時是 null。</summary>
    public LiveFoes? Foes { get; init; }
    /// <summary>trial | passed | failed，見 LobbyRating</summary>
    public string Trust { get; init; } = "trial";
    /// <summary>客戶端的版本前兩段，例如 16.24，拿來和統計資料的版本核對；還不知道是 null</summary>
    public string? GameVersion { get; init; }
    /// <summary>遊戲開成全螢幕，選海克斯的標籤會被蓋住。使用者把標籤關掉時一定是 false</summary>
    public bool Covered { get; init; }
}
/// <summary>選角時的一位英雄。統計還沒拿到或沒有這位時，除了 Id 和 Best 都是 null。</summary>
/// <param name="Tier">T0～T4</param>
/// <param name="WinRate">0～1</param>
/// <param name="Rank">英雄排行榜的名次，從 1 開始</param>
/// <param name="Best">現在拿得到的英雄裡最推薦的那位：還在選卡片時比卡片，選定後比候補席加自己手上的。隊友都選定了就看誰最配他們，不然比勝率</param>
/// <param name="Fits">推薦他是因為最配隊友，不是單看勝率。隊友手上那位是 true，代表他不必換</param>
public sealed record LiveChampion(int Id, string? Name, string? Tier, double? WinRate, int? Rank, bool Best, bool Fits = false);
public sealed record LiveTeam(string? Side, bool Mine, TeamRating? Rating, IReadOnlyList<LivePlayer> Players);
public sealed record TeamRating(double Score, double Error);
/// <param name="Party">同隊裡的組號 1、2…；null 代表單排或不知道</param>
/// <param name="PartySure">true＝客戶端明確給的；false＝從近期同隊次數推測</param>
/// <param name="RatingState">ready | loading | few 場次太少 | private 戰績不公開 | hidden 名字已隱藏 | error 沒查到 | off 檢驗沒過，分數收起來</param>
/// <param name="Champion">手上這位英雄的 T 級與勝率。只有選角時才有；還沒選英雄是 null</param>
/// <param name="Swap">選角時，這位隊友換成候補席的哪一位，整隊會比較搭。不必換、不知道、設定關著是 null（不必換的，Champion 的 Fits 是 true）；自己的寫在 LiveChampion.Best</param>
public sealed record LivePlayer(string Key, string? Name, bool Hidden, bool Me, int ChampionId, int? Party, bool PartySure, string RatingState, PlayerRating? Rating, PlayerRecord? Record, LiveChampion? Champion = null, LiveChampion? Swap = null);
/// <summary>現在該出的那一套，會跟著手上的海克斯和身上的裝備換。</summary>
/// <param name="Written">平常的出裝有沒有放進商店，沒放成時 Problem 是原因</param>
/// <param name="Key">流派代號，和統計資料同一個；沒有出裝是 null</param>
/// <param name="Core">該先買的三件，不含鞋子，照購買順序</param>
/// <param name="Icons">這三件的圖示路徑，順序和 Core 一樣</param>
/// <param name="Items">六格，照買的順序。身上已經滿了的話，沒買的核心不會在裡面</param>
/// <param name="Bought">Items 裡已經買了的</param>
/// <param name="Next">下一件該買的；買齊了、手上和身上都還是空的、或他買了別的而這一套跟不上，是 null</param>
public sealed record LiveBuild(bool Written, string? Problem, string? Key, IReadOnlyList<int> Core, IReadOnlyList<string> Icons, IReadOnlyList<int> Items, IReadOnlyList<int> Bought, int? Next)
{
    /// <summary>這一場買過推薦裡沒有的成裝，代表他有自己的出法：遊戲畫面上不再提醒換出裝。</summary>
    public bool OwnWay { get; init; }
}
/// <summary>一個流派現在最好的那一套。Core、Items、Bought、Next 和 LiveBuild 的一樣。</summary>
/// <param name="Name">流派的中文名，例如 坦克</param>
/// <param name="Rate">手上有這些海克斯時，出這一套大約贏多少，0～1</param>
public sealed record LiveWay(string Key, string Name, double? Rate, IReadOnlyList<int> Core, IReadOnlyList<int> Items, IReadOnlyList<int> Bought, int? Next)
{
    /// <summary>Items 裡因為對面偏一種傷害才換上、而且擋得住的，還沒買的才列。</summary>
    public IReadOnlyList<int> Guards { get; init; } = [];
}
/// <summary>對面的傷害偏哪一種。照每位英雄平常打的量加起來估的，不是哪一站統計出來的，所以只影響推薦哪一件，不影響任何勝率。</summary>
/// <param name="Physical">物理占幾成，0～1，不算真實傷害</param>
/// <param name="Guards">現在推的那一套裡，因為這樣才換上的裝備，還沒買的才列；沒換是空的</param>
/// <param name="Icons">Guards 的圖示路徑，順序一樣</param>
public sealed record LiveFoes(double Physical, IReadOnlyList<int> Guards, IReadOnlyList<string> Icons);
/// <summary>再拿這張海克斯之後，走一個流派大約贏多少。</summary>
/// <param name="Rate">手上已經有的也算進去，0～1</param>
/// <param name="Fits">這張是這一派的牌：拿了它多贏最多的那一派；差不到 1 個百分點的也算；差不到 2.5 個百分點、拿了之後贏得不比那一派少的也算</param>
public sealed record LiveStyle(string Key, string Name, double Rate, bool Fits);
/// <param name="Gain">拿了之後的勝率 − 這位英雄平常的勝率</param>
public sealed record LiveGain(int Id, string Tier, double Gain)
{
    /// <summary>再拿這張之後走哪幾派、各贏多少，都是 LiveState.Ways 裡的，先後也一樣。拿了這張的人很少走的那幾派不列；整張都沒什麼資料是空的。</summary>
    public IReadOnlyList<LiveStyle> Styles { get; init; } = [];
}
public sealed record LiveAugments(int Stage, IReadOnlyList<LiveOffer> Offers);
/// <param name="Best">推薦的那張，一次只有一張</param>
/// <param name="Here">卡片現在看不看得到，看不到就不要標。只有浮窗要用，不送給網頁</param>
public sealed record LiveOffer(int Id, string Name, string? Tier, double? Gain, double? TaiwanGain, bool Best, int Left, int Top, int Width, int Height, [property: JsonIgnore] bool Here = true)
{
    /// <summary>和 LiveGain 的一樣。</summary>
    public IReadOnlyList<LiveStyle> Styles { get; init; } = [];
}

// ───────────────────────── 共用 ─────────────────────────

public static class Json
{
    /// <summary>所有對外 JSON 都用這一份：小駝峰、中文不跳脫、null 照寫。</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>整個關掉的功能。程式留著，設定頁不放開關。</summary>
public static class Features
{
    /// <summary>
    /// 隱藏分，以及它要用的同場玩家戰績。使用者 2026-12-23 決定關掉，不要用他的帳號查任何人的戰績。
    /// 關著時不查戰績、不拿登入權杖、不抓權重、不註冊 Alt+`，畫面上也沒有。網頁那邊的開關在 web/js/core/features.js，要一起改。
    /// </summary>
    public static bool Ratings { get; set; }
}

/// <summary>檔案位置。全部放在程式旁邊的 data 資料夾；不可以改放 AppData。</summary>
public static class Paths
{
    public static string Data { get; set; } = Path.Combine(AppContext.BaseDirectory, "data");
    public static string Cache => Ensure("cache");
    public static string Backups => Ensure("backups");
    public static string Logs => Ensure("logs");
    public static string SettingsFile => Path.Combine(Ensure(""), "settings.json");
    public static string RatingsFile => Path.Combine(Ensure(""), "matches.db");
    static string Ensure(string sub) { var p = Path.Combine(Data, sub); Directory.CreateDirectory(p); return p; }
}

/// <summary>紀錄檔。任何地方都不可以把權杖、密碼、puuid 或玩家名字寫進來。例外的文字可能夾著網址裡的玩家編號，所以只記種類與發生的位置。</summary>
public static class Log
{
    static readonly object Gate = new();
    public static Action<string>? Echo { get; set; }
    public static void Info(string text) => Write("資訊", text);
    public static void Warn(string text, Exception? e = null) => Write("注意", e is null ? text : $"{text}：{e.GetType().Name}{e.StackTrace?.Split('\n')[0].TrimEnd()}");
    static void Write(string level, string text)
    {
        var line = $"{DateTime.Now:MM-dd HH:mm:ss} {level} {text}";
        Echo?.Invoke(line);
        try
        {
            lock (Gate)
            {
                var file = Path.Combine(Paths.Logs, "frostline.log");
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 1_000_000) File.Move(file, Path.Combine(Paths.Logs, "frostline.old.log"), true);
                File.AppendAllText(file, line + Environment.NewLine);
            }
        }
        catch (IOException) { /* 紀錄寫不進去不影響使用 */ }
        catch (UnauthorizedAccessException) { }
    }
}
