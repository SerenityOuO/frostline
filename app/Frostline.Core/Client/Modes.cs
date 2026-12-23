namespace Frostline.Client;

/// <summary>哪些佇列算大混戰、是哪張地圖。</summary>
public static class Modes
{
    // 經典風（2450）的 gameMode 也是 KIWI，所以只能看佇列編號
    /// <summary>排隊配到的大混戰。戰績和隱藏分只算這些。</summary>
    public static bool IsMayhem(int queueId) => queueId is 2400 or 2401 or 2403 or 2405;

    /// <summary>要不要顯示評級和建議。自己開的大混戰自訂房（3270）玩法一樣，所以也要，只是打完不計入戰績。</summary>
    public static bool Shows(int queueId) => IsMayhem(queueId) || queueId == 3270;

    /// <summary>三張地圖的 mapId 都是 12，只能靠變體字串分。空字串是咆嘯深淵，認不得就是 null。</summary>
    public static int? MapOf(string? mutator) => mutator switch
    {
        "" => 1,
        "mapskin_map12_bloom" => 2,
        "mapskin_ha_bilgewater" => 3,
        _ => null,
    };
}
