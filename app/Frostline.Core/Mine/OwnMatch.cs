using System.Text.Json;
using Frostline.Client;

namespace Frostline.Mine;

/// <summary>一場裡的一個人：哪位英雄、打出來的數字。沒有名字也沒有帳號，讀的時候就沒有拿。</summary>
/// <param name="Taken">承受的傷害</param>
/// <param name="Healed">補回來的血，包含補自己的</param>
/// <param name="Held">讓敵人動不了幾秒</param>
/// <param name="Towers">對塔的傷害</param>
public sealed record Fighter(int Champion, bool Blue, int Level, int Kills, int Deaths, int Assists,
    int Damage, int Taken, int Healed, int Held, int Towers, int Gold)
{
    public IReadOnlyList<int> Augments { get; init; } = [];
    /// <summary>最後身上的裝備，照格子排，不含飾品。</summary>
    public IReadOnlyList<int> Items { get; init; } = [];
}

/// <summary>自己那一場的成績。</summary>
/// <param name="Pure">真實傷害</param>
public sealed record Score(int Level, int Kills, int Deaths, int Assists, int Damage, int Physical, int Magic, int Pure,
    int Taken, int Healed, int Held, int Towers, int Gold, int Quadras, int Pentas)
{
    /// <summary>自己這一隊加起來。要讀到所有人的那一份才知道，還沒讀到是 null。</summary>
    public int? TeamKills { get; init; }
    public int? TeamDamage { get; init; }
    /// <summary>所有人裡面最高的是哪幾項：damage、taken、healed、held、towers。一樣高也算。</summary>
    public IReadOnlyList<string> Best { get; init; } = [];
}

/// <summary>自己的對戰紀錄裡的一場。</summary>
/// <param name="At">什麼時候配好的，Unix 毫秒。比開打早一兩分鐘</param>
/// <param name="Me">自己是 Fighters 的第幾位</param>
public sealed record OwnMatch(long Id, int Queue, long At, int Seconds, Outcome Result, Score Score, int Me, IReadOnlyList<Fighter> Fighters)
{
    /// <summary>不到這麼多秒就結束的算重開。</summary>
    public const int Remade = 300;

    /// <summary>哪個帳號打的，見 <see cref="MyGame.CodeOf"/>。</summary>
    public string? By { get; init; }

    /// <summary>兩隊的人都在。最近幾場的清單裡，每一場只有自己。</summary>
    public bool Full => Fighters.Count > 1;

    /// <summary>兩隊的人都寫了是誰，而且沒有自己。少寫一個就不算，不要猜。</summary>
    internal static bool Without(JsonElement game, string me)
    {
        List<string?> people = [.. game.List("participantIdentities").Select(i => i.At("player").Text("puuid"))];
        return people.Count > 1 && people.All(p => p is { } puuid && !Roster.IsBlank(puuid) && puuid != me);
    }

    /// <summary>
    /// 讀客戶端的一場。帳號編號只在這裡用來認出哪一位是自己，只留下看不出是誰的代碼；別人的名字和編號完全不看。
    /// 找不到自己、沒寫輸贏的回 null，不要猜。
    /// </summary>
    internal static OwnMatch? Read(JsonElement game, string me)
    {
        var mine = game.List("participantIdentities").FirstOrDefault(i => i.At("player").Text("puuid") == me).Int("participantId");
        List<JsonElement> people = [.. game.List("participants")];
        var at = people.FindIndex(p => p.Int("participantId") == mine);
        var (id, seconds) = (game.Long("gameId"), game.Int("gameDuration"));
        if (mine == 0 || at < 0 || id == 0) return null;
        var stats = people[at].At("stats");
        if (stats.At("win").ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;

        List<Fighter> fighters = [.. people.Select(Read)];
        var self = fighters[at];
        var score = new Score(self.Level, self.Kills, self.Deaths, self.Assists, self.Damage,
            stats.Int("physicalDamageDealtToChampions"), stats.Int("magicDamageDealtToChampions"), stats.Int("trueDamageDealtToChampions"),
            self.Taken, self.Healed, self.Held, self.Towers, self.Gold, stats.Int("quadraKills"), stats.Int("pentaKills"));
        if (people.Count > 1)
        {
            var team = fighters.Where(f => f.Blue == self.Blue).ToList();
            score = score with { TeamKills = team.Sum(f => f.Kills), TeamDamage = team.Sum(f => f.Damage), Best = [.. Best()] };
        }
        var result = stats.Flag("gameEndedInEarlySurrender") || seconds < Remade ? Outcome.Remake : stats.Flag("win") ? Outcome.Win : Outcome.Loss;
        return new(id, game.Int("queueId"), game.Long("gameCreation"), seconds, result, score, at, fighters) { By = MyGame.CodeOf(me) };

        IEnumerable<string> Best()
        {
            foreach (var (name, of) in new (string, Func<Fighter, int>)[] { ("damage", f => f.Damage), ("taken", f => f.Taken), ("healed", f => f.Healed), ("held", f => f.Held), ("towers", f => f.Towers) })
                if (of(self) > 0 && of(self) == fighters.Max(of)) yield return name;
        }
    }

    static Fighter Read(JsonElement person)
    {
        var stats = person.At("stats");
        return new(person.Int("championId"), person.Int("teamId") == 100, stats.Int("champLevel"), stats.Int("kills"), stats.Int("deaths"), stats.Int("assists"),
            stats.Int("totalDamageDealtToChampions"), stats.Int("totalDamageTaken"), stats.Int("totalHeal"), stats.Int("timeCCingOthers"), stats.Int("damageDealtToTurrets"), stats.Int("goldEarned"))
        {
            Augments = Six(stats, "playerAugment", 1), Items = Six(stats, "item", 0), // 第七格是飾品
        };
    }

    static int[] Six(JsonElement stats, string name, int first) => [.. Enumerable.Range(first, 6).Select(i => stats.Int(name + i)).Where(id => id != 0)];
}
