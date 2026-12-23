// 海克斯選擇畫面的版面公式。所有長度都以「遊戲畫面高度 H」為單位，橫向從畫面正中央算起，
// 所以 16:9、16:10、帶魚屏都用同一套。數字量自 2026-09 台服 1080p 公開截圖，並與 2026-12 英文版座標核對。
namespace Frostline.Vision;

public readonly record struct RectD(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
    public double CenterX => Left + Width / 2;
}

public static class AugmentPanelLayout
{
    // 卡片
    public const double CardWidth = 0.296;
    public const double CardTop = 0.180;
    public const double CardBottom = 0.662;
    public const double SpacingThree = 0.340;   // 三張卡相鄰中心距離
    public const double SpacingFour = 0.3556;   // 四張卡（主打歌手「燼」）
    // 卡片內部（由上到下）
    public const double IconBottom = 0.354;
    public const double TitleTop = 0.402, TitleBottom = 0.4185;
    public const double TagTop = 0.4296, TagBottom = 0.4417;
    public const double DescriptionTop = 0.470;
    // 卡片外
    public const double RerollTop = 0.689, RerollBottom = 0.7245, RerollWidth = 0.063;
    public const double HideTop = 0.7635, HideBottom = 0.823, HideWidth = 0.193;

    // 讀標題用的橫帶：上緣避開圖示，下緣停在標籤（輔助、傷害…）上方
    public const double TitleBandTop = 0.3930, TitleBandBottom = 0.4275, TitleHalfWidth = 0.128;
    // 橫帶裡真正放標題的部分（0.4000H～0.4205H）。上面緊接著「全新！」小字與金色光線，要切掉
    public const double TitleCoreTop = (0.4000 - TitleBandTop) / (TitleBandBottom - TitleBandTop);
    public const double TitleCoreBottom = (0.4205 - TitleBandTop) / (TitleBandBottom - TitleBandTop);
    public const double GlyphWidth = 0.0185;    // 標題一個中文字的寬度
    // 判斷畫面有沒有開：在標籤與說明之間取一條線，卡片內側幾乎全黑、左右外框很亮
    public const double ProbeLine = 0.4520;
    public const double FrameOffset = 0.1390;     // 外框柱中心到卡片中心
    public const double FrameSearch = 0.0160;     // 外框位置允許的誤差
    public const double InnerHalf = 0.110;

    public static double CardCenterOffset(int index, int count) =>
        (index - (count - 1) / 2.0) * (count == 4 ? SpacingFour : SpacingThree);

    /// <summary>第 index 張卡（從左邊 0 開始）在遊戲畫面裡的範圍，單位是像素。</summary>
    public static RectD Card(int index, int count, double gameWidth, double gameHeight)
    {
        double cx = gameWidth / 2 + CardCenterOffset(index, count) * gameHeight;
        return new RectD(cx - CardWidth / 2 * gameHeight, CardTop * gameHeight, CardWidth * gameHeight, (CardBottom - CardTop) * gameHeight);
    }

    /// <summary>
    /// 浮窗標籤的位置：貼在卡片外框正上方，底邊離卡片 0.010H，寬度比卡片略窄。
    /// 完全在卡片外面，不會蓋到圖示、標題、說明、重骰與隱藏按鈕。
    /// </summary>
    public static RectD Label(double cardCenterX, double gameHeight, double labelHeightRatio = 0.105)
    {
        const double bottom = CardTop - 0.010;
        double height = Math.Min(labelHeightRatio, bottom - 0.040);   // 上緣留 0.04H 給遊戲的比分列
        double width = CardWidth - 0.008;
        return new RectD(cardCenterX - width / 2 * gameHeight, (bottom - height) * gameHeight, width * gameHeight, height * gameHeight);
    }
}
