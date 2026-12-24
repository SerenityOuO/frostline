using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using System.IO;

namespace Frostline.App;

/// <summary>顏色與字型。和 web/css/tokens.css 的深色組一致；浮窗固定用深色。</summary>
static class Palette
{
    public static readonly Brush Ground = Solid("#151A21"), Ink = Solid("#E9EEF3"), Ink2 = Solid("#A3AFBC"), Ink3 = Solid("#8693A2"),
        Hair = Solid("#2A323D"), Line = Solid("#DCE6EF"), Gain = Solid("#3C9FC4"), Loss = Solid("#D9764F"),
        BlueSide = Solid("#5B8DEF"), RedSide = Solid("#E0606E"), LightGround = Solid("#EFF2F5");
    // 浮窗用的半透明色。直接把透明度寫進顏色，比另外開一層透明度省很多 CPU
    public static readonly Brush Glass = Solid("#ED151A21"), GainSoft = Solid("#423C9FC4"), LossSoft = Solid("#42D9764F");

    /// <summary>浮窗的中文字：內文、粗、標題。跟著設定換，和網頁讀同一份字體檔。</summary>
    public static Typeface Body { get; private set; } = null!;
    public static Typeface Strong { get; private set; } = null!;
    public static Typeface Title { get; private set; } = null!;
    static Typeface Heavy = null!, HeavySmall = null!;
    /// <summary>最粗的那種字。剛硬的字筆畫多、小了會糊，所以小字用俐落的。</summary>
    public static Typeface HeavyAt(double size) => size < 28 ? HeavySmall : Heavy;
    static readonly Uri Files = new(Path.Combine(AppContext.BaseDirectory, "web", "fonts") + Path.DirectorySeparatorChar);
    /// <summary>數字。Bahnschrift 沒有負號，後面要接自己帶的字，不然每台電腦會隨便挑一套來畫。</summary>
    public static readonly Typeface Number = Digits(FontWeights.Normal), NumberStrong = Digits(FontWeights.SemiBold);

    static Palette() => UseFont("sans");

    /// <summary>換字體。font 是設定的 sans、line、round；剛硬的只有一種粗細、小字不好讀，所以只用在大字。</summary>
    public static void UseFont(string font)
    {
        string plain = font == "round" ? "Round" : "Sans", big = font == "line" ? "Line" : plain;
        (Body, Strong, Title, Heavy, HeavySmall) = (Face(plain, FontWeights.Normal), Face(plain, FontWeights.SemiBold), Face(big, FontWeights.SemiBold), Face(big, FontWeights.Black), Face(plain, FontWeights.Black));
    }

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
    static Typeface Digits(FontWeight weight) => new(new FontFamily(Files, "Bahnschrift, ./#Frostline Sans, Microsoft JhengHei UI"), FontStyles.Normal, weight, FontStretches.Normal);
    /// <summary>字體在 web/fonts，跟著程式一起帶。少見的字才輪到微軟正黑體。</summary>
    static Typeface Face(string family, FontWeight weight) => new(new FontFamily(Files, $"./#Frostline {family}, ./#Frostline Sans, Microsoft JhengHei UI"), FontStyles.Normal, weight, FontStretches.Normal);
}
