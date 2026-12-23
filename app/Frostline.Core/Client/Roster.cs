using System.Text.Json;

namespace Frostline.Client;

/// <summary>把客戶端的名單轉成我們的格式。隱藏的人在這裡就把身分拿掉，後面的程式沒有機會看到。</summary>
internal static class Roster
{
    /// <summary>空的或全是 0 的識別碼，代表客戶端不想讓我們知道是誰。</summary>
    public static bool IsBlank(string? puuid) => string.IsNullOrEmpty(puuid) || puuid.All(c => c is '0' or '-');

    static bool IsHidden(JsonElement player) => player.Text("nameVisibilityType") == "HIDDEN" || IsBlank(player.Text("puuid"));

    static RosterPlayer Player(JsonElement e, bool hidden, bool me, bool mine, int slot, int premade) => new(
        hidden ? null : e.Text("puuid"), hidden ? null : NameOf(e), hidden ? null : Filled(e.Text("tagLine")),
        hidden, me, mine, e.Int("championId"), slot, premade);

    static string? NameOf(JsonElement e) => Filled(e.Text("gameName")) ?? Filled(e.Text("summonerName"));
    static string? Filled(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>自己的大廳。一個人排的時候組號是 0。</summary>
    public static IReadOnlyList<RosterPlayer> FromLobby(JsonElement lobby, string? myPuuid)
    {
        var members = lobby.List("members").ToList();
        return [.. members.Select((e, i) => Player(e, IsHidden(e), e.Text("puuid") == myPuuid, true, i, members.Count > 1 ? 1 : 0))];
    }

    /// <summary>選角只看得到自己這隊；對面的空格不列出來。</summary>
    public static IReadOnlyList<RosterPlayer> FromSelect(JsonElement session, IReadOnlyList<RosterPlayer> party)
    {
        var myCell = session.Int("localPlayerCellId");
        HashSet<int> picking = session.At("timer").Text("phase") is "FINALIZATION" or "GAME_STARTING" ? []
            : [.. session.List("actions").SelectMany(round => round.Items()).Where(a => a.Text("type") == "pick" && !a.Flag("completed")).Select(a => a.Int("actorCellId"))];
        return [.. session.List("myTeam").Select(e => Player(e, IsHidden(e), e.Int("cellId") == myCell, true, e.Int("cellId"),
            !IsHidden(e) && party.Any(p => p.PremadeId > 0 && p.Puuid == e.Text("puuid")) ? 1 : 0) with { Picking = picking.Contains(e.Int("cellId")) })];
    }

    /// <summary>載入後的雙方名單。</summary>
    /// <param name="before">選角時看到的自己這隊：名字從這裡接過來，當時隱藏的人也要繼續隱藏</param>
    /// <param name="hiddenBefore">這一局之前就記下的隱藏英雄。中途重開時選角名單已經不在了，靠它才知道誰要隱藏</param>
    public static IReadOnlyList<RosterPlayer> FromGame(JsonElement data, string? myPuuid, IReadOnlyList<RosterPlayer> before, int[]? hiddenBefore = null)
    {
        JsonElement[][] teams = [[.. data.List("teamOne")], [.. data.List("teamTwo")]];
        var usable = PremadeIdsUsable(teams);
        var players = new List<RosterPlayer>();
        for (var t = 0; t < 2; t++)
        {
            var mine = myPuuid is not null && teams[t].Any(e => e.Text("puuid") == myPuuid);
            for (var i = 0; i < teams[t].Length; i++)
            {
                var e = teams[t][i];
                // 選角時有人隱藏，載入名單卻忽然帶出一個沒見過的識別碼：官方介面沒給名字就不算公開
                var hidden = IsHidden(e) || hiddenBefore?.Contains(e.Int("championId")) == true
                    || (mine && NameOf(e) is null && before.Any(p => p.Hidden) && before.All(p => p.Puuid != e.Text("puuid")));
                var known = hidden ? null : before.FirstOrDefault(p => !p.Hidden && p.Puuid == e.Text("puuid"));
                var player = Player(e, hidden, mine && e.Text("puuid") == myPuuid, mine, t * 5 + i, usable ? e.Int("teamParticipantId") : known?.PremadeId ?? 0);
                players.Add(known is null ? player : player with { Name = player.Name ?? known.Name, Tag = player.Tag ?? known.Tag });
            }
        }
        players.AddRange(Dropped(data, teams, players, before));
        return [.. players.OrderBy(p => p.Slot)];
    }

    /// <summary>隊伍名單列出幾個人。</summary>
    public static int Listed(JsonElement data) => data.List("teamOne").Count() + data.List("teamTwo").Count();

    /// <summary>
    /// 藏名字的人，客戶端會把他從隊伍名單整個拿掉，不留空格；選英雄的清單裡還有他。只拿英雄編號把那一格補成隱藏的人，那裡的識別碼不讀。
    /// 清單沒寫他在哪一隊：只有一隊不滿 5 人就是那隊；兩隊都不滿時，靠選角看到的隊友分，分不出來就不補。
    /// </summary>
    static IEnumerable<RosterPlayer> Dropped(JsonElement data, JsonElement[][] teams, List<RosterPlayer> players, IReadOnlyList<RosterPlayer> before)
    {
        var missing = data.List("playerChampionSelections").Select(e => e.Int("championId")).ToList();
        if (missing.Count != 10 || missing.Contains(0) || teams.Any(t => t.Length > 5)) yield break;
        foreach (var p in players) missing.Remove(p.ChampionId);
        if (missing.Count == 0 || missing.Count != 10 - players.Count) yield break;

        var my = teams[0].Length > 0 && players[0].Mine ? 0 : players.Any(p => p.Mine) ? 1 : -1;
        List<int>[] add = [[], []];
        if (teams[0].Length == 5) add[1] = missing;
        else if (teams[1].Length == 5) add[0] = missing;
        else
        {
            var mates = missing.Where(id => before.Any(p => p.Mine && p.ChampionId == id)).ToList();
            if (my < 0 || mates.Count != 5 - teams[my].Length) yield break;
            add[my] = mates;
            foreach (var id in mates) missing.Remove(id);
            add[1 - my] = missing;
        }
        for (var t = 0; t < 2; t++)
            for (var i = 0; i < add[t].Count; i++) yield return new(null, null, null, true, false, t == my, add[t][i], t * 5 + teams[t].Length + i, 0);
    }

    /// <summary>組號不一定有填：全部同一個值，或同一個值超過 5 個人，都當作沒有。0 是「沒填」，不算一組。</summary>
    static bool PremadeIdsUsable(JsonElement[][] teams)
    {
        var groups = teams.SelectMany(t => t).GroupBy(e => e.Int("teamParticipantId")).ToList();
        return groups.Count > 1 && groups.All(g => g.Key == 0 || g.Count() <= 5);
    }
}
