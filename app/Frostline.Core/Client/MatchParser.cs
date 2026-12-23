using System.Buffers;
using System.Text.Json;

namespace Frostline.Client;

/// <summary>
/// 邊收邊讀 SGP 的戰績。一次回應約 2.4 MB、每人 153 個欄位，只抽需要的，其他連字串都不產生。
/// 清單（games[]）和單局（metadata、json 直接在最外層）共用。
/// </summary>
internal sealed class MatchParser
{
    enum Box { Root, Games, Game, Meta, Info, Mutators, People, Person }

    static readonly byte[][] GameFields = ["games"u8.ToArray(), "metadata"u8.ToArray(), "json"u8.ToArray()];
    static readonly byte[][] MetaFields = ["private"u8.ToArray()];
    static readonly byte[][] InfoFields = Names("gameId queueId gameStartTimestamp gameCreation gameDuration gameModeMutators participants");
    // 前三個是文字，後面都是數字（真假當 1 和 0）
    static readonly byte[][] PersonFields = Names("puuid riotIdGameName riotIdTagline win gameEndedInEarlySurrender championId teamId kills deaths assists "
        + "totalDamageDealtToChampions totalDamageTaken goldEarned item0 item1 item2 item3 item4 item5 "
        + "playerAugment1 playerAugment2 playerAugment3 playerAugment4 playerAugment5 playerAugment6 spell1Id spell2Id");
    const int Win = 3, Early = 4, Champion = 5, Team = 6, Kills = 7, Deaths = 8, Assists = 9, Damage = 10, Taken = 11, Gold = 12, Item = 13, Augment = 19, Spell = 25;

    static byte[][] Names(string names) => [.. names.Split(' ').Select(System.Text.Encoding.UTF8.GetBytes)];

    readonly Box[] _path = new Box[8];
    readonly long[] _info = new long[InfoFields.Length], _person = new long[PersonFields.Length];
    readonly string?[] _text = new string?[3];
    readonly List<MatchPlayer> _players = new(10);
    readonly List<MatchRecord> _games = [];
    JsonReaderState _state;
    int _field = -1, _skip = -1;
    string? _mutator;
    bool _private, _early;

    public IReadOnlyList<MatchRecord> Games => _games;
    /// <summary>有對局標成不公開。那些局不會出現在 Games。</summary>
    public bool AnyPrivate { get; private set; }

    public static async Task<MatchParser> ReadAsync(Stream stream, CancellationToken ct)
    {
        var parser = new MatchParser();
        var buffer = ArrayPool<byte>.Shared.Rent(32 * 1024);
        try
        {
            for (var used = 0; ;)
            {
                if (used == buffer.Length)
                {
                    var bigger = ArrayPool<byte>.Shared.Rent(used * 2);
                    buffer.CopyTo(bigger, 0);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = bigger;
                }
                var got = await stream.ReadAsync(buffer.AsMemory(used), ct);
                used += got;
                var done = parser.Feed(buffer.AsSpan(0, used), got == 0);
                if (got == 0) return parser;
                buffer.AsSpan(done, used - done).CopyTo(buffer);
                used -= done;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    int Feed(ReadOnlySpan<byte> data, bool last)
    {
        var reader = new Utf8JsonReader(data, last, _state);
        while (reader.Read()) Accept(ref reader);
        _state = reader.CurrentState;
        return (int)reader.BytesConsumed;
    }

    void Accept(ref Utf8JsonReader r)
    {
        var depth = r.CurrentDepth;
        if (_skip >= 0)
        {
            if (depth == _skip && r.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray) _skip = -1;
            return;
        }
        switch (r.TokenType)
        {
            case JsonTokenType.PropertyName:
                _field = Find(ref r, _path[depth - 1] switch { Box.Root or Box.Game => GameFields, Box.Meta => MetaFields, Box.Info => InfoFields, _ => PersonFields });
                break;
            case JsonTokenType.StartObject or JsonTokenType.StartArray:
                if (Inside(depth) is not { } box) { _skip = depth; break; }
                _path[depth] = box;
                if (box is Box.Root or Box.Game) StartGame();
                if (box == Box.Person) { Array.Clear(_person); Array.Clear(_text); }
                break;
            case JsonTokenType.EndObject or JsonTokenType.EndArray:
                if (_path[depth] == Box.Person) AddPlayer();
                if (_path[depth] is Box.Root or Box.Game) AddGame();
                break;
            default:
                if (depth > 0) Value(ref r, _path[depth - 1]);
                break;
        }
    }

    static int Find(ref Utf8JsonReader r, byte[][] names)
    {
        for (var i = 0; i < names.Length; i++)
            if (r.ValueTextEquals(names[i])) return i;
        return -1;
    }

    /// <summary>這個物件或陣列是什麼；不需要的回 null，整塊跳過。</summary>
    Box? Inside(int depth) => depth == 0 ? Box.Root : (_path[depth - 1], _field) switch
    {
        (Box.Root, 0) => Box.Games,
        (Box.Games, _) => Box.Game,
        (Box.Root or Box.Game, 1) => Box.Meta,
        (Box.Root or Box.Game, 2) => Box.Info,
        (Box.Info, 5) => Box.Mutators,
        (Box.Info, 6) => Box.People,
        (Box.People, _) => Box.Person,
        _ => null,
    };

    void Value(ref Utf8JsonReader r, Box box)
    {
        if (box == Box.Mutators && r.TokenType == JsonTokenType.String) _mutator ??= r.GetString();
        if (_field < 0) return;
        var number = r.TokenType switch
        {
            JsonTokenType.True => 1,
            JsonTokenType.Number => r.TryGetInt64(out var whole) ? whole : (long)r.GetDouble(),
            _ => 0,
        };
        if (box == Box.Meta) _private |= number == 1;
        else if (box == Box.Info) _info[_field] = number;
        else if (box == Box.Person && _field >= _text.Length) _person[_field] = number;
        else if (box == Box.Person && r.TokenType == JsonTokenType.String) _text[_field] = r.GetString();
    }

    void StartGame()
    {
        Array.Clear(_info);
        _players.Clear();
        (_mutator, _private, _early) = (null, false, false);
    }

    void AddPlayer()
    {
        _early |= _person[Early] == 1;
        _players.Add(new(_text[0] ?? "", _text[1], _text[2], (int)_person[Champion], _person[Team] == 100, _person[Win] == 1,
            (int)_person[Kills], (int)_person[Deaths], (int)_person[Assists], (int)_person[Damage], (int)_person[Taken], (int)_person[Gold],
            Filled(Augment, 6), Filled(Item, 6), Filled(Spell, 2)));
    }

    /// <summary>連續幾格的編號，空格（0）不留。</summary>
    int[] Filled(int start, int count)
    {
        Span<int> found = stackalloc int[count];
        var n = 0;
        foreach (var id in _person.AsSpan(start, count)) if (id != 0) found[n++] = (int)id;
        return found[..n].ToArray();
    }

    void AddGame()
    {
        AnyPrivate |= _private;
        if (_info[0] == 0 || _private) return;
        int queue = (int)_info[1], seconds = (int)_info[4];
        _games.Add(new(_info[0], queue, _info[2] > 0 ? _info[2] : _info[3], seconds, Modes.MapOf(_mutator ?? ""),
            CanCount(queue, seconds, _players.Count, _early), [.. _players]));
        _info[0] = 0; // 清單的最外層結束時也會走到這裡，不要把最後一局再加一次
    }

    public static bool CanCount(int queue, int seconds, int people, bool early) => Modes.IsMayhem(queue) && seconds >= 300 && people == 10 && !early;
}

/// <summary>客戶端自己的戰績格式（備用）與結算畫面。內容小，直接整份解析。</summary>
internal static class ClientMatches
{
    /// <summary>清單裡每局只有被查的那 1 人，單局才有 10 人。</summary>
    public static MatchRecord FromGame(JsonElement game)
    {
        var players = game.List("participants").Select(e =>
        {
            var stats = e.At("stats");
            var who = game.List("participantIdentities").FirstOrDefault(i => i.Int("participantId") == e.Int("participantId")).At("player");
            return new MatchPlayer(who.Text("puuid") ?? "", who.Text("gameName"), who.Text("tagLine"), e.Int("championId"), e.Int("teamId") == 100, stats.Flag("win"),
                stats.Int("kills"), stats.Int("deaths"), stats.Int("assists"),
                stats.Int("totalDamageDealtToChampions"), stats.Int("totalDamageTaken"), stats.Int("goldEarned"),
                Numbered(stats, "playerAugment", 1), Numbered(stats, "item", 0), [e.Int("spell1Id"), e.Int("spell2Id")]);
        }).ToList();
        int queue = game.Int("queueId"), seconds = game.Int("gameDuration");
        var early = game.List("participants").Any(e => e.At("stats").Flag("gameEndedInEarlySurrender"));
        return new(game.Long("gameId"), queue, game.Long("gameCreation"), seconds, MapOf(game, "gameModeMutators"),
            MatchParser.CanCount(queue, seconds, players.Count, early), players);
    }

    static int? MapOf(JsonElement e, string name) =>
        Modes.MapOf(e.List(name).Select(m => m.ValueKind == JsonValueKind.String ? m.GetString() : null).FirstOrDefault() ?? "");

    static int[] Numbered(JsonElement stats, string name, int first) =>
        [.. Enumerable.Range(first, 6).Select(i => stats.Int(name + i)).Where(id => id != 0)];
}
