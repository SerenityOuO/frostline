using Frostline.Stats;

namespace Frostline.Live;

/// <summary>把手上的資料排成畫面要的樣子。純計算，不碰外面。</summary>
static class LiveView
{
    const int EnoughScores = 3;      // 一隊不到這麼多人有分數，平均就沒意義
    const int LargestParty = 5;
    const int BuildSlots = 6;
    // 只擋一種傷害的海克斯就這兩張：全面強化（物理）、祕術衛士（魔法）。加 20 點，再把額外的提高 25%，約當 50 點
    static readonly Dictionary<int, int> Guards = new() { [3265] = 50, [3264] = -50 };

    public static LiveState Compose(GameSnapshot now, Round? round)
    {
        var selecting = now.Phase == GamePhase.Select && round is { Supported: true } ? round : null;
        var best = selecting is null ? 0 : BestChampion(now, selecting);
        return new()
        {
            Phase = now.Phase,
            Supported = now.Phase is GamePhase.Offline or GamePhase.Idle ? null
                : now.Supported || round is { Supported: true } ? true
                : now.QueueId == 0 ? null : false,
            MapId = now.MapId ?? round?.Roster.MapId,
            Teams = round is { Supported: true } ? Teams(round, Shown) : [],
            Cards = [.. now.Cards.Select(Shown).OfType<LiveChampion>()],
            Bench = [.. now.Bench.Select(Shown).OfType<LiveChampion>()],
            Lacks = round?.Lacks ?? [],
            Build = round is null ? null : Build(round, now.Worn),
            Ways = round is null ? null : Ways(round, now.Worn),
            Augments = round is { Seen.Count: > 0 } ? Augments(round, now.Worn) : null,
            Picked = [.. round?.Picked ?? []],
            Suited = round is null ? null : Suited(round, now.Worn),
            Foes = round is { Physical: { } physical } ? new(physical, round.Outfit?.Guards ?? [], round.Outfit?.GuardIcons ?? []) : null,
            Trust = round?.Rated.Trust ?? "trial",
            GameVersion = now.GameVersion,
        };

        // 只有選角時才給英雄的成績
        LiveChampion? Shown(int id)
        {
            if (selecting is null || id == 0) return null;
            var rank = selecting.Ranks.GetValueOrDefault(id);
            return new(id, selecting.ChampionNames.GetValueOrDefault(id).Name, rank?.Tier, rank?.WinRate, rank?.Rank, id == best, id == selecting.Match);
        }
    }

    /// <summary>現在拿得到的英雄裡最推薦的：還在選卡片時比卡片，選定後比候補席加自己手上的。說得準就挑最配隊友的，不然挑勝率最高的。都沒有資料是 0。</summary>
    static int BestChampion(GameSnapshot now, Round round)
    {
        if (round.Match != 0) return round.Match;
        var within = now.Cards.Count > 0 ? now.Cards : [.. now.Bench, now.MyChampionId];
        return within.Where(round.Ranks.ContainsKey).OrderByDescending(id => round.Ranks[id].WinRate).FirstOrDefault();
    }

    static List<LiveTeam> Teams(Round round, Func<int, LiveChampion?> shown)
    {
        var teams = new List<LiveTeam>(2);
        foreach (var mine in (bool[])[true, false])
        {
            var roster = round.Roster.Players.Where(p => p.Mine == mine).ToList();
            if (roster.Count == 0) continue;
            var parties = Parties(roster, round);
            var players = roster.Select((p, i) =>
            {
                var held = p.Picking ? null : shown(p.ChampionId);
                if (!mine || p.Me || round.Swaps.Count == 0) return Player(p, i, parties[i], round, held);
                return Player(p, i, parties[i], round, held is null ? null : held with { Fits = round.Swaps[i] == 0 }) with { Swap = shown(round.Swaps[i]) };
            }).ToList();
            var side = round.Roster.MySide;
            teams.Add(new LiveTeam(mine ? side : side switch { "blue" => "red", "red" => "blue", _ => null }, mine, TeamRating(players), players));
        }
        return teams;
    }

    static LivePlayer Player(RosterPlayer p, int index, (int Number, bool Sure)? party, Round round, LiveChampion? champion)
    {
        var (number, sure) = party is { } found ? (found.Number, found.Sure) : ((int?)null, false);
        if (Round.PuuidOf(p) is not { } puuid)
            return new($"hidden-{(p.Mine ? "mine" : "their")}-{index}", null, true, p.Me, p.ChampionId, number, sure, "hidden", null, null, champion);

        var rating = round.Rated.Ratings.GetValueOrDefault(puuid);
        var record = round.Rated.Records.GetValueOrDefault(puuid);
        // 還沒查到就開打（或開打後才開程式）的人不算沒查到：不能再查，就用本機有的
        var state = round.Looked.GetValueOrDefault(puuid) switch
        {
            _ when !Features.Ratings => "off",
            null when round.Looking => "loading",
            HistoryStatus.Private when record is null => "private",
            HistoryStatus.Failed when record is null => "error",
            _ when round.Rated.Trust == "failed" => "off",
            HistoryStatus.Failed => "error",
            _ => rating is null ? "few" : "ready",
        };
        return new(puuid, string.IsNullOrEmpty(p.Name) ? round.Names.GetValueOrDefault(puuid) : p.Name, false, p.Me, p.ChampionId,
            number, sure, state, state == "loading" ? null : rating, record, champion);
    }

    /// <summary>每個人屬於第幾組。客戶端有給編號就以它為準，再來是自己的大廳，都沒有才用近期同隊次數推測。</summary>
    static (int Number, bool Sure)?[] Parties(List<RosterPlayer> team, Round round)
    {
        (bool Sure, int Id)? Group(RosterPlayer p)
        {
            // 超過五個人同一個編號，代表客戶端沒有真的填
            if (p.PremadeId > 0 && round.Roster.Players.Count(o => o.PremadeId == p.PremadeId) <= LargestParty) return (true, p.PremadeId);
            if (Round.PuuidOf(p) is not { } puuid) return null;
            if (p.Mine && round.Party.Contains(puuid)) return (true, 0);
            return round.Rated.Parties.TryGetValue(puuid, out var id) ? (false, id) : null;
        }
        var groups = team.Select(Group).ToList();
        var numbers = groups.OfType<(bool Sure, int Id)>().GroupBy(g => g).Where(g => g.Count() > 1)
            .Select((g, i) => (g.Key, Number: i + 1)).ToDictionary(g => g.Key, g => g.Number);
        return [.. groups.Select(g => g is { } key && numbers.TryGetValue(key, out var n) ? (n, key.Sure) : ((int, bool)?)null)];
    }

    static TeamRating? TeamRating(List<LivePlayer> players)
    {
        var known = players.Select(p => p.Rating).OfType<PlayerRating>().ToList();
        return known.Count < EnoughScores ? null
            : new(known.Average(r => r.Score), Math.Sqrt(known.Sum(r => r.Error * r.Error)) / known.Count);
    }

    // ───────────── 海克斯 ─────────────

    static LiveAugments Augments(Round round, IReadOnlyList<int> worn)
    {
        var stage = round.Advice?.AugmentsByStage.GetValueOrDefault(round.Stage) ?? round.Advice?.Augments ?? new Dictionary<int, AugmentAdvice>();
        var adjust = Adjuster(round, worn, stage.Values);
        var found = round.Seen.Select(s => (Seen: s, Advice: stage.GetValueOrDefault(s.Id) is { } alone ? adjust(alone) : null)).ToList();
        // 對面偏一種傷害時，擋得住的那張先推、擋錯的往後排。只影響推薦哪一張，寫的數字不變。
        // 有一張沒認出來就都不推薦：說不定那張才是最好的
        var best = !round.Seen.All(s => s.Whole) ? null : found.Select(f => f.Advice).OfType<AugmentAdvice>().MaxBy(a => a.Value + Fit.Blocks(round.Physical, Guards.GetValueOrDefault(a.Id)));
        return new(round.Stage, [.. found.Select(f => new LiveOffer(
            f.Seen.Id, f.Advice?.Name ?? round.Augments.GetValueOrDefault(f.Seen.Id)?.Name ?? "", f.Advice?.Tier, f.Advice?.Value, f.Advice?.TaiwanGain,
            best is not null && f.Advice == best, f.Seen.Left, f.Seen.Top, f.Seen.Width, f.Seen.Height, f.Seen.Here && round.Folding is null) { Styles = round.Styles(f.Seen.Id) })]);
    }

    /// <summary>照手上的海克斯和身上的裝備，重算一張的提升與評級。分界還是平常的，才看得出現在變好還是變差。</summary>
    /// <param name="all">分界從哪些海克斯來</param>
    static Func<AugmentAdvice, AugmentAdvice> Adjuster(Round round, IReadOnlyList<int> worn, IEnumerable<AugmentAdvice> all)
    {
        var cuts = Averages.Cuts(all.Select(a => new Cell(a.Samples, a.Value, a.Tier)));
        return alone =>
        {
            var extra = round.Fit?.Extra(alone.Id, round.Picked, worn, round.Outfit) ?? 0;
            return extra == 0 ? alone : alone with { Value = alone.Value + extra, Tier = Averages.Grade(alone.Value + extra, cuts) ?? alone.Tier };
        };
    }

    /// <summary>還沒拿的每一張，由好到壞。這位英雄沒有資料的不列，和英雄頁一樣。</summary>
    static List<LiveGain>? Suited(Round round, IReadOnlyList<int> worn)
    {
        if (round is not { Advice: { } advice, Fit: not null }) return null;
        return [.. advice.Augments.Values.Where(a => !a.General && !round.Picked.Contains(a.Id)).Select(Adjuster(round, worn, advice.Augments.Values))
            .OrderByDescending(a => a.Value).Select(a => new LiveGain(a.Id, a.Tier, a.Value) { Styles = round.Styles(a.Id) })];
    }

    // ───────────── 出裝 ─────────────

    /// <summary>現在該出的那一套。還不知道各種搭配的成績時，照商店裡的第一套：核心、鞋子，再用後續成裝補滿六格。</summary>
    static LiveBuild? Build(Round round, IReadOnlyList<int> worn)
    {
        if (round.Shop is not { } shop) return null;
        if (round.Advice is not { Builds: [var usual, ..] }) return new(shop.Written, shop.Problem, null, [], [], [], [], null);
        IEnumerable<int> boots = usual.Boots is { } id ? [id] : [];
        var now = round.Outfit ?? new(usual.Key, usual.Core, usual.Icons, [.. usual.Core.Concat(boots).Concat(usual.Later).Distinct().Take(BuildSlots)], [], null);
        return new(shop.Written, shop.Problem, now.Key, now.Core, now.Icons, now.Items, now.Bought, Next(round, worn, now)) { OwnWay = round.OwnWay };
    }

    static List<LiveWay>? Ways(Round round, IReadOnlyList<int> worn) => round.Ways is not { Count: > 0 } ways ? null
        : [.. ways.Select(w => new LiveWay(w.Key, round.Style(w.Key), w.Rate, w.Core, w.Items, w.Bought, Next(round, worn, w)) { Guards = w.Guards })];

    /// <summary>該框出來的下一件。手上和身上都還空著不框；他買了推薦裡沒有的、這一套又跟不上時也不框，不然會一直停在同一件。</summary>
    static int? Next(Round round, IReadOnlyList<int> worn, Outfit outfit) => round.Picked.Count + worn.Count == 0 || round.Lags(outfit) ? null : outfit.Next;
}
