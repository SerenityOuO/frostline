namespace Frostline.App;

/// <summary>評級的兩種叫法，由設定切換。資料裡一律存 S～D。</summary>
static class Tiers
{
    public static string Name(string? tier, bool words) => (tier, words) switch
    {
        ("S", true) => "夯", ("A", true) => "頂級", ("B", true) => "人上人", ("C", true) => "NPC", ("D", true) => "拉完了",
        (null or "", _) => "—",
        _ => tier,
    };
}
