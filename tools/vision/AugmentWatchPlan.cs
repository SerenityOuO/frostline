// 決定「多久看一次畫面」。純邏輯，不碰畫面與網路，可以整份搬進主程式。
namespace Frostline.Vision;

/// <param name="GameForeground">遊戲視窗在最前面，而且沒有縮小。</param>
/// <param name="GameTime">遊戲時間（秒），來自 Live Client Data API。</param>
/// <param name="Level">自己的等級。</param>
/// <param name="IsDead">自己是否陣亡中。</param>
/// <param name="SecondsSinceRespawn">離上次復活幾秒；沒死過給一個很大的數。</param>
/// <param name="PicksMade">已經看過幾次選擇畫面關閉。</param>
/// <param name="PanelOpen">目前判斷選擇畫面開著。</param>
public readonly record struct WatchState(bool GameForeground, double GameTime, int Level, bool IsDead, double SecondsSinceRespawn, int PicksMade, bool PanelOpen);

public static class AugmentWatchPlan
{
    /// <summary>一般情況在這幾個等級各拿到一次選擇機會。</summary>
    public static readonly int[] UnlockLevels = { 3, 7, 11, 15 };

    public static readonly TimeSpan WhileOpen = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan Expecting = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan CanShop = TimeSpan.FromMilliseconds(1000);
    public static readonly TimeSpan Pending = TimeSpan.FromMilliseconds(3000);
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(10000);

    /// <summary>選擇畫面開著時，指紋變了要重讀，但同一張卡至少隔這麼久，免得火花動畫讓它一直讀。</summary>
    public static readonly TimeSpan RereadGap = TimeSpan.FromMilliseconds(750);
    /// <summary>不管指紋有沒有變，固定整組重讀；一張都讀不出來時也等這麼久再試。</summary>
    public static readonly TimeSpan RereadAll = TimeSpan.FromMilliseconds(3000);

    public const double OpeningSeconds = 120, AfterRespawnSeconds = 20;
    /// <summary>連續兩次看到才算開、連續兩次沒看到才算關，避免閃一下就反應。</summary>
    public const int ConfirmCount = 2;

    public static int Unlocked(int level) => UnlockLevels.Count(x => level >= x);

    /// <summary>下一次探測要等多久；null 表示完全不用看（遊戲不在前景）。</summary>
    public static TimeSpan? NextDelay(in WatchState s)
    {
        if (!s.GameForeground) return null;
        if (s.PanelOpen) return WhileOpen;
        bool pending = Unlocked(s.Level) > s.PicksMade;
        // 只有商店能用的時候才會跳出選擇：開局、陣亡中、剛復活還在泉水
        bool canShop = s.IsDead || s.GameTime < OpeningSeconds || s.SecondsSinceRespawn < AfterRespawnSeconds;
        if (canShop) return pending ? Expecting : CanShop;     // 沒有待選也要看：少數海克斯會多送一次選擇
        return pending ? Pending : Quiet;                      // 走回泉水的少見情況靠這個補
    }
}
