using System.Text.Json;
using Frostline.Mine;

namespace Frostline.Client;

/// <summary>
/// 自己的對戰紀錄，和客戶端「對戰紀錄」那一頁看的是同一份。清單由客戶端照登入的人給，所以問不到別人的。
/// 對局中、還沒登入時不問，回 null。
/// </summary>
public interface IOwnHistory
{
    /// <summary>最近約 20 場，所有模式都有；每一場只有自己的成績。沒問到是 null。</summary>
    Task<IReadOnlyList<OwnMatch>?> RecentAsync(CancellationToken ct = default);
    /// <summary>自己打過的一場，兩隊的人都在。</summary>
    Task<OwnAnswer> GetAsync(long id, CancellationToken ct = default);
}

/// <param name="Match">還查不到、不是自己打的都是 null</param>
/// <param name="Others">查到了，可是裡面沒有自己</param>
public readonly record struct OwnAnswer(OwnMatch? Match, bool Others = false);

/// <param name="me">現在可以問的話，自己的帳號編號；不可以問是 null</param>
internal sealed class OwnHistory(LcuHttp lcu, Func<string?> me) : IOwnHistory
{
    const string Root = "/lol-match-history/v1/";

    public async Task<IReadOnlyList<OwnMatch>?> RecentAsync(CancellationToken ct = default)
    {
        if (me() is not { } mine) return null;
        var games = (await lcu.ReadAsync(Root + "products/lol/current-summoner/matches?begIndex=0&endIndex=19", ct)).At("games").At("games");
        return games.ValueKind == JsonValueKind.Array ? [.. games.Items().Select(g => OwnMatch.Read(g, mine)).OfType<OwnMatch>()] : null;
    }

    public async Task<OwnAnswer> GetAsync(long id, CancellationToken ct = default)
    {
        if (me() is not { } mine) return default;
        var game = await lcu.ReadAsync($"{Root}games/{id}", ct);
        if (game.Long("gameId") != id) return default;
        return OwnMatch.Read(game, mine) is { Full: true } match ? new(match) : new(null, OwnMatch.Without(game, mine));
    }
}
