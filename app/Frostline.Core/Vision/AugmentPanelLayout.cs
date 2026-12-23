namespace Frostline.Vision;

/// <summary>
/// 海克斯選擇畫面的版面。長度都以「遊戲畫面高度 H」為單位，橫向從畫面正中央算起，所以各種解析度與長寬比都用同一套。
/// 數字量自 2026-09 台服公開截圖，見 docs/海克斯辨識.md 第 2 節。
/// </summary>
internal static class AugmentPanelLayout
{
    public const double CardWidth = 0.296, CardTop = 0.180, CardBottom = 0.662;
    public const double SpacingThree = 0.340, SpacingFour = 0.3556;   // 相鄰兩張卡的中心距離

    public const double TitleTop = 0.402, TitleBottom = 0.4185, TitleHalfWidth = 0.128;
    public const double GlyphWidth = 0.0185;   // 標題一個中文字的寬度

    // 讀標題用的橫帶：上緣避開圖示，下緣停在標籤（輔助、傷害…）上方
    public const double TitleBandTop = 0.3930, TitleBandBottom = 0.4275;
    // 橫帶裡真正放標題的部分。上面緊接著「全新！」小字與金色光線，要切掉
    public const double TitleCoreTop = (0.4000 - TitleBandTop) / (TitleBandBottom - TitleBandTop);
    public const double TitleCoreBottom = (0.4205 - TitleBandTop) / (TitleBandBottom - TitleBandTop);

    // 判斷畫面有沒有開：在標籤與說明之間取一條線，卡片內側幾乎全黑、左右外框很亮
    public const double ProbeLine = 0.4520;
    public const double FrameOffset = 0.1390;   // 外框柱中心到卡片中心
    public const double FrameSearch = 0.0160;   // 外框位置允許的誤差
    public const double InnerHalf = 0.110;

    // 卡片還在不在、有沒有被蓋住：看標題正中間的一條線，和外框最平整的一段。外框再往外就會碰到我們自己畫的金框
    public const double TitleLine = 0.41025, TitleLineHalf = 0.105;
    public const double FrameFrom = 0.1320, FrameTo = 0.1415;     // 離卡片中心多遠
    public const double BesideFrom = 0.080, BesideTo = 0.105;     // 外框旁邊的卡片內側

    // 收起面板的藍色按鈕：左右各一塊純色，正中間一個亮的圖示。橫向從畫面中央算起
    public const double ButtonLine = 0.7930, ButtonFrom = 0.030, ButtonTo = 0.080, ButtonIconHalf = 0.012;
    public const double ButtonTop = 0.762, ButtonBottom = 0.825, ButtonHalf = 0.097;   // 整顆按鈕，連外框

    /// <summary>第 index 張卡（最左邊是 0）的中心離畫面中央多遠。</summary>
    public static double CardOffset(int index, int count) => (index - (count - 1) / 2.0) * (count == 4 ? SpacingFour : SpacingThree);
}
