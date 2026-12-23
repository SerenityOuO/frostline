using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Frostline.App;

/// <summary>顏色與字型。和 web/css/tokens.css 的深色組一致；浮窗固定用深色。</summary>
static class Palette
{
    public static readonly Brush Ground = Solid("#151A21"), Ink = Solid("#E9EEF3"), Ink2 = Solid("#A3AFBC"), Ink3 = Solid("#8693A2"),
        Hair = Solid("#2A323D"), Line = Solid("#DCE6EF"), Gain = Solid("#3C9FC4"), Loss = Solid("#D9764F"),
        BlueSide = Solid("#5B8DEF"), RedSide = Solid("#E0606E"), LightGround = Solid("#EFF2F5");
    // 浮窗用的半透明色。直接把透明度寫進顏色，比另外開一層透明度省很多 CPU
    public static readonly Brush Glass = Solid("#ED151A21"), GainSoft = Solid("#423C9FC4"), LossSoft = Solid("#42D9764F");

    // 每個家族後面都接微軟正黑體，少裝字型時不會變成方塊
    public static readonly Typeface Body = Face("Noto Sans TC", FontWeights.Normal), Strong = Face("Noto Sans TC", FontWeights.Medium),
        Title = Face("Noto Serif TC", FontWeights.SemiBold), Heavy = Face("Noto Serif TC", FontWeights.Black), Number = Face("Bahnschrift", FontWeights.Normal), NumberStrong = Face("Bahnschrift", FontWeights.SemiBold);

    public static bool IsDark(string theme) => theme switch
    {
        "dark" => true,
        "light" => false,
        _ => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0,
    };

    /// <summary>平均分配的漸層。angle 0 由左到右，90 由上到下。</summary>
    public static Brush Fade(double angle, params string[] colors)
    {
        var b = new LinearGradientBrush([.. colors.Select((c, i) => new GradientStop((Color)ColorConverter.ConvertFromString(c), (double)i / (colors.Length - 1)))], angle);
        b.Freeze();
        return b;
    }

    public static Brush Solid(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    static Typeface Face(string family, FontWeight weight) => new(new FontFamily($"{family}, Noto Sans TC, Microsoft JhengHei UI"), FontStyles.Normal, weight, FontStretches.Normal);
}
