using System.Text.Json;

namespace Frostline.Stats;

/// <summary>一個網站手上關於一位英雄的資料。沒有的那一層是空的。</summary>
/// <param name="Champion">這位英雄平常的勝率</param>
/// <param name="Everyone">全部英雄的海克斯</param>
/// <param name="All">這位英雄的海克斯，不分第幾次選</param>
/// <param name="Stages">第 1～4 次選</param>
sealed record SiteData(Cell Champion, Dictionary<int, Cell> Everyone, Dictionary<int, Cell> All, Dictionary<int, Cell>[] Stages)
{
    // ARAMKit 不到 100 場的不列、AramMeta 不到 100 場的次數不顯示，照同一個標準。AramHex 會列，那些多半是正常拿不到的海克斯，只有一兩場
    const int Enough = 100;

    /// <param name="details">champion-details 原檔；拿不到是 null</param>
    /// <param name="everyone">augment-rankings 原檔；拿不到是 null</param>
    /// <param name="usual">英雄排行裡的這位英雄，沒有詳情時用它</param>
    public static SiteData FromAramkit(JsonElement? details, JsonElement? everyone, Cell usual)
    {
        var augments = details?.GetProperty("augments");
        return new(details is { } one ? Graded(one.GetProperty("champion").GetProperty("stats")) : usual,
            Graded(everyone?.GetProperty("all")), Graded(augments?.GetProperty("all")),
            [.. Enumerable.Range(1, 4).Select(n => Graded(augments?.GetProperty("stages").GetProperty($"{n}")))]);
    }

    /// <summary>另外兩站縮小過的檔，格式一樣；AramHex 沒有第幾次選的資料。</summary>
    /// <param name="augments">這位英雄的海克斯；讀不了是 null</param>
    public static SiteData FromOther(Cell champion, Dictionary<int, Cell> everyone, JsonElement? augments)
    {
        if (augments is not { } rows) return new(champion, everyone, [], [[], [], [], []]);
        return new(champion, everyone, Cells(rows), [.. Enumerable.Range(0, 4).Select(Stage)]);

        // show 不是 1 代表來源自己覺得樣本太少
        Dictionary<int, Cell> Stage(int n) => Slots(rows, n, slot => slot.ValueKind == JsonValueKind.Object && slot.GetProperty("show").GetInt32() == 1 ? Read(slot, "g", "wr") : null);
    }

    /// <summary>總表裡全部英雄合在一起的海克斯：第 0 份不分第幾次選，後面四份是第 1～4 次。</summary>
    /// <param name="rows">{編號:{games, winRate, slots}}，slots 每格是 [場次, 勝率, 提升, 可不可以顯示]；沒有是 null</param>
    public static Dictionary<int, Cell>[] ByStage(JsonElement? rows)
    {
        if (rows is not { } all) return [[], [], [], [], []];
        return [Cells(all), .. Enumerable.Range(0, 4).Select(n => Slots(all, n, slot =>
            slot.ValueKind == JsonValueKind.Array && slot.GetArrayLength() >= 4 && slot[3].GetInt32() == 1 ? new Cell(slot[0].GetInt64(), slot[1].GetDouble()) : null))];
    }

    /// <summary>每個海克斯第 n 格的數字。某一次選沒有資料時，來源會放 null 或少一格。</summary>
    static Dictionary<int, Cell> Slots(JsonElement rows, int n, Func<JsonElement, Cell?> read)
    {
        var cells = new Dictionary<int, Cell>();
        foreach (var row in rows.EnumerateObject())
            if (row.Value.TryGetProperty("slots", out var slots) && slots.ValueKind == JsonValueKind.Array && slots.GetArrayLength() > n && read(slots[n]) is { } cell)
                cells[int.Parse(row.Name)] = cell;
        return cells;
    }

    /// <summary>{編號:{games, winRate}}</summary>
    public static Dictionary<int, Cell> Cells(JsonElement rows) => rows.EnumerateObject()
        .Select(row => (Id: int.Parse(row.Name), Cell: Read(row.Value, "games", "winRate"))).Where(row => row.Cell.Games >= Enough).ToDictionary(row => row.Id, row => row.Cell);

    /// <summary>ARAMKit 的列表：每列有 id、場數、勝率與分級。</summary>
    public static Dictionary<int, Cell> Graded(JsonElement? list)
    {
        var cells = new Dictionary<int, Cell>();
        if (list is { ValueKind: JsonValueKind.Array } rows)
            foreach (var row in rows.EnumerateArray()) cells[row.GetProperty("id").GetInt32()] = Graded(row);
        return cells;
    }

    static Cell Graded(JsonElement row) => Read(row, "sampleCount", "winRate") with { Tier = row.TryGetProperty("tier", out var tier) ? tier.GetString() : null };
    static Cell Read(JsonElement row, string games, string rate) => new(row.GetProperty(games).GetInt64(), row.GetProperty(rate).GetDouble());
}
