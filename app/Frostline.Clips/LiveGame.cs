using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Frostline.Clips;

/// <summary>
/// 對局中，遊戲自己在本機開的資料介面（Live Client Data，官方提供給外部工具用的）。
/// 只會讀，不會送任何東西進遊戲，也不碰客戶端、帳號和遊戲檔案。
/// </summary>
sealed class LiveGame : IDisposable
{
    public static readonly Uri Official = new("https://127.0.0.1:2999");

    readonly HttpClient http;
    readonly HashSet<string> me = new(StringComparer.Ordinal), foes = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> heroes = new(StringComparer.Ordinal); // 玩家名字 → 用哪位英雄（英文代號）。只留在記憶體裡
    readonly Dictionary<string, int> streaks = new(StringComparer.Ordinal);
    readonly Queue<double> offsets = new();
    string team = "";
    double heard, felt, rises, again;
    double? fell;
    int next, looks;

    /// <summary>遊戲上次有回應是什麼時候。</summary>
    public double Answered { get; private set; }

    public LiveGame(Uri address)
    {
        if (!address.IsLoopback) throw new ArgumentException("只連這台電腦。", nameof(address));
        // 遊戲用自己簽的憑證，只有連本機才放行
        http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true } }) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(3) };
    }

    /// <summary>還沒開打、在觀戰、看重播，或是聯盟戰棋（沒有擊殺可以剪）時，回 null。</summary>
    public async Task<Match?> JoinAsync(CancellationToken ct)
    {
        if ((await ReadAsync("activeplayer", ct) as JsonObject)?["riotId"]?.ToString() is not { Length: > 0 } name) return null;
        if ((await ReadAsync("gamestats", ct) as JsonObject)?["gameMode"]?.ToString() is null or "TFT") return null;
        if (await ReadAsync("playerlist", ct) is not JsonArray players || players.FirstOrDefault(p => Names(p).Contains(name)) is not { } mine) return null;
        me.UnionWith(Names(mine));
        foreach (var player in players) foreach (var one in Names(player)) heroes[one] = Alias(player);
        team = mine["team"]?.ToString() ?? "";
        foreach (var player in players) if (player?["team"]?.ToString() != team) foes.UnionWith(Names(player));
        return new() { Champion = mine["championName"]?.ToString() ?? "", Alias = Alias(mine), Zero = Clock.Now };
    }

    /// <summary>遊戲寫的是 game_character_displayname_MonkeyKing，只要最後那一段。</summary>
    /// <summary>「game_character_displayname_Ryze」的 Ryze。有的英雄後面還多一段「_Name」，不去掉的話頭像會是空的，不同的英雄也會被當成同一個。</summary>
    static string Alias(JsonNode? player) => player?["rawChampionName"]?.ToString().Split('_') switch { [.., { Length: > 0 } who, "Name"] => who, [.., var last] => last, _ => "" };

    /// <summary>同一個人在不同地方會用不同的名字出現，全部都認。</summary>
    static HashSet<string> Names(JsonNode? player)
    {
        var names = new HashSet<string>(((string[])["riotId", "riotIdGameName", "summonerName"]).Select(f => player?[f]?.ToString() ?? ""), StringComparer.Ordinal);
        if (player?["riotId"]?.ToString().Split('#') is [{ Length: > 0 } game, _]) names.Add(game);
        names.Remove("");
        names.Remove("#");
        return names;
    }

    /// <summary>
    /// 讀現在的狀況。一秒叫一次，但該問的才真的問：遊戲要一邊畫畫面一邊回答，問得勤就可能少畫幾張。
    /// 擊殺兩秒問一次，是幾秒發生的遊戲自己會記著，晚一點問一樣準；血量四秒問一次，剛拿到擊殺才連問三次，看是不是殘血。
    /// </summary>
    public async Task UpdateAsync(Match match, CancellationToken ct)
    {
        if (Clock.Now - heard > 1.9)
        {
            heard = Clock.Now;
            var news = ((await ReadAsync($"eventdata?eventID={next}", ct) as JsonObject)?["Events"] as JsonArray ?? []).OfType<JsonObject>().Where(e => Number(e["EventID"]) >= next).ToList();
            if (news.Count > 0 && await OffsetAsync(ct) is { } offset) foreach (var happened in news) Add(match, happened, offset); // 對不了時的話，下次再問到同樣這幾件
        }
        if (fell is { } from) { await RiseAsync(match, from, ct); return; }
        if (looks <= 0 && Clock.Now - felt < 3.9) return;
        (felt, looks) = (Clock.Now, looks - 1);
        if ((await ReadAsync("activeplayer", ct) as JsonObject)?["championStats"] is JsonObject body && Number(body["maxHealth"]) is > 0 and var full)
            match.Health.Add(new(Math.Round(Clock.Now, 2), Math.Round(Math.Clamp(Number(body["currentHealth"]) / full, 0, 1), 3)));
    }

    /// <summary>
    /// 死了，看什麼時候復活。不能看血量：死的那一刻剛好吸到血，血量會停在那個數字，不是 0（2026-12-24 真的打時看到，一場 8 次有 7 次）。
    /// 遊戲會說還有幾秒；怕提早復活，最多隔五秒再確認一次。
    /// </summary>
    async Task RiseAsync(Match match, double from, CancellationToken ct)
    {
        if (Clock.Now < again || (await ReadAsync("playerlist", ct) as JsonArray)?.FirstOrDefault(p => Names(p).Overlaps(me)) is not { } mine) return;
        var (now, down) = (Clock.Now, mine["isDead"]?.ToString() == "true");
        if (!down && rises == double.MaxValue) // 有些英雄死了還能動幾秒，等一下才算真的死
        {
            again = now + 1;
            if (now - from > 10) fell = null;
            return;
        }
        rises = down ? now + Number(mine["respawnTimer"]) : Math.Min(rises, now);
        match.Greys.RemoveAll(g => g.From == from);
        match.Greys.Add(new(from, Math.Round(rises, 2)));
        again = now + Math.Clamp(rises - now, .5, 5);
        if (!down) fell = null;
    }

    /// <summary>遊戲的第 0 秒，是這邊時鐘的第幾秒。</summary>
    async Task<double?> OffsetAsync(CancellationToken ct)
    {
        var asked = Clock.Now;
        if (await ReadAsync("gamestats", ct) is not JsonObject stats || stats["gameTime"] is not { } game) return null;
        var (took, offset) = (Clock.Now - asked, (asked + Clock.Now) / 2 - Number(game));
        if (offsets.Count > 0 && took < .2 && offset - offsets.Min() > .5) offsets.Clear(); // 遊戲暫停過，要重新對時
        offsets.Enqueue(offset);
        if (offsets.Count > 8) offsets.Dequeue();
        return offsets.Min(); // 回應只會慢不會快，所以最小的最準
    }

    void Add(Match match, JsonObject happened, double offset)
    {
        var id = (int)Number(happened["EventID"]);
        if (id < next) return;
        next = id + 1;
        var time = Math.Round(Number(happened["EventTime"]) + offset, 3);
        switch (happened["EventName"]?.ToString())
        {
            case "ChampionKill":
                var (killer, victim) = (happened["KillerName"]?.ToString() ?? "", happened["VictimName"]?.ToString() ?? "");
                var ended = streaks.GetValueOrDefault(victim);
                streaks[victim] = 0;
                streaks[killer] = streaks.GetValueOrDefault(killer) + 1;
                if (me.Contains(killer)) { match.Kills.Add(new(time, happened["Assisters"] is not JsonArray { Count: > 0 }, ended, heroes.GetValueOrDefault(victim, ""))); looks = 3; }
                if (foes.Contains(victim)) match.Falls.Add(time);
                if (!me.Contains(victim)) break;
                match.Deaths.Add(time);
                match.Health.RemoveAll(h => h.Time >= time);
                (fell, rises, again) = (time, double.MaxValue, 0);
                break;
            case "Multikill" when me.Contains(happened["KillerName"]?.ToString() ?? "") && match.Kills is [.., var latest] && Math.Abs(latest.Time - time) < .5:
                match.Kills[^1] = latest with { Told = (int)Number(happened["KillStreak"]) };
                break;
            case "Ace" when happened["AcingTeam"]?.ToString() == team: match.Aces.Add(time); break;
            case "GameEnd": match.Result = happened["Result"]?.ToString() ?? ""; break;
        }
    }

    async Task<JsonNode?> ReadAsync(string what, CancellationToken ct)
    {
        try
        {
            using var reply = await http.GetAsync("/liveclientdata/" + what, ct);
            if (!reply.IsSuccessStatusCode) return null;
            Answered = Clock.Now;
            return JsonNode.Parse(await reply.Content.ReadAsByteArrayAsync(ct));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { return null; }
    }

    static double Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<double>(out var number) ? number : 0;

    public void Dispose() => http.Dispose();

    /// <summary>遊戲視窗。只問 Windows「有沒有這種視窗、是哪個程式開的」，不打開遊戲行程。</summary>
    public static (nint Window, int Process)? Find() => Find("RiotWindowClass");

    internal static (nint Window, int Process)? Find(string kind)
    {
        var window = FindWindowExW(0, 0, kind, null);
        return window != 0 && GetWindowThreadProcessId(window, out var process) != 0 ? (window, process) : null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string kind, string? title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
}
