// Windows 內建文字辨識（zh-Hant-TW）常見的誤認方式。內容來自 tools/vision 的實測，見 docs/海克斯辨識.md。
namespace Frostline.Vision;

internal static class OcrConfusables
{
    /// <summary>
    /// 直接當成同一個字：異體字、簡體字，以及名單裡不會用到、但常被 OCR 拿來代替的罕用字。
    /// 名單與讀到的文字都會先換成右邊那個。
    /// </summary>
    public static readonly IReadOnlyDictionary<char, char> Fold = BuildFold(
        // 異體、簡體
        "臺台 内內 秘祕 裏裡 强強 剣劍 劎劍 剑劍 爲為 滙匯 峯峰 着著 晋晉 户戶 靑青 黄黃 卽即 旣既 冲衝 朮術 术術 囬回 囘回 吕呂 "
        + "弹彈 质質 变變 级級 稜棱 菱棱 陵棱 凌棱 温溫 争爭 缚縛 絶絕 绝絕 撃擊 撀擊 獣獸 颱台 "
        // 偏旁的不同碼位
        + "冫氵 訁言 糹糸 釒金 钅金 ⻊足 "
        // OCR 代替用的罕用字
        + "錬鍊 鋉鍊 褔福 愊福 鴫鳴 悜怪 溾魂 囨困 轚擊 搫擊 犎擊 綀練 圑團 匸亡 熚爆 舡虹 旹會 忈忍 亳毫 毣毫 偱循 鞕鞭 楌精 畾轟 礱襲 硢餘 洠沒 蝆蝶 揧擊 叵回 刲封 苹華 稄稜");

    /// <summary>形狀相近、常被互相認錯的字。每組裡任兩個互換只扣 0.35，不會直接當成相同。</summary>
    private static readonly string[] SimilarGroups =
    {
        "大人入太犬天夭", "困因囚回同", "日曰白目自音", "鳴嗚鳥烏瞗隖", "士土卜工", "武式", "交父", "束東朿", "直值", "鍊練煉",
        "靈電壨霊", "末未", "刀力刁刃", "針釗", "盒昷盆", "揚場湯楊", "忍恐怨", "餘余", "炮包砲", "割劃", "活舌", "漏屚", "鎖銷", "鏡鎊境",
        "掌拳", "藍籃", "輕經", "俠狹", "縮宿", "獄嶽", "殘殞", "尖尘", "己已巳",
    };

    /// <summary>左右結構的字常被拆成兩個字，例如「懼」讀成「忄瞿」、「溫」讀成「冫昷」。這裡把它們合回來。</summary>
    private static readonly IReadOnlyDictionary<(char, char), char> Compose = BuildCompose(
        "氵夬決 氵冗沉 氵殳沒 氵少沙 氵由油 氵台治 氵去法 氵羊洋 氵舌活 氵㐬流 氵每海 氵夜液 氵昆混 氵益溢 氵笽溢 氵昷溫 氵弱溺 氵番潘 氵貴潰 氵十汁 氵㡿泝 "
        + "忄夬快 忄圣怪 忄亘恆 忄艮恨 忄瞿懼 "
        + "扌丁打 扌支技 扌巴把 扌包抱 扌立拉 扌召招 扌奐換 扌屋握 扌蚤搔 扌島搗 扌斯撕 扌童撞 扌昜揚 扌臿插 "
        + "亻山仙 亻尹伊 亻申伸 亻乍作 亻尔你 亻吏使 亻言信 亻直值 亻象像 亻義儀 亻夾俠 "
        + "飠欠飲 飠耳餌 飠余餘 車巠輕 車俞輸 車專轉 車兪輸 "
        + "金十針 金古鈷 金同銅 金夆鋒 金岡鋼 金柬鍊 金咼鍋 金竟鏡 金票鏢 金壽鑄 "
        + "日月明 日寺時 日音暗 日央映 "
        + "糸勺約 糸屯純 糸少紗 糸及級 糸冬終 糸合給 糸隹維 糸定綻 糸泉線 糸柬練 糸逢縫 糸宿縮 糸尃縛 "
        + "言十計 言川訓 言亥該 言秀誘 言吾語 言襄讓 言蒦護 "
        + "火勺灼 火包炮 火乍炸 火扇煽 火暴爆 石包砲 石皮破 "
        + "王朱珠 王見現 王求球 王里理 王皮玻 王离璃 王睘環 犭王狂 犭瓜狐 犭且狙 月退腿 月卻腳 "
        + "虫工虹 虫它蛇 虫夆蜂 虫枼蝶 足包跑 足各路 足兆跳 足度踱 足喿躁 阝可阿 阝艮限 阝完院 阝祭際 阝章障 "
        + "弓單彈 弓丨引 豕者豬 革便鞭 酉星醒 黍占黏 口鳥鳴 口烏嗚 口伊咿 口曷喝 口乞吃 口及吸 口巴吧 "
        + "丁頁頂 屯頁頓 豆頁頭 是頁題 風台台 禾呈程 禾多移 禾斗科 木奉棒 米卒粹 米青精 禾刂利 畫刂劃 另刂別 僉刂劍 "
        + "孑瓜孤 土旦坦 土也地 土隹堆 土昜場 目乏眨 力口加 工力功 且力助 重力動 咅阝部 者阝都 牙阝邪 身寸射 彳盾循 丿山流 "
        + "歹戈殘 矢委矮 角蜀觸 立竟競");

    private static readonly HashSet<(char, char)> Similar = BuildSimilar();

    public static bool AreSimilar(char a, char b) => Similar.Contains((a, b));

    public static bool TryCompose(char left, char right, out char whole) => Compose.TryGetValue((left, right), out whole);

    /// <summary>花紋、火花、框線容易被讀成這些筆畫很少的字。</summary>
    public static bool IsStrokeNoise(char c) => c is '丨' or '丶' or '丿' or '乙' or '亅' or '〇' or '口' or '囗' or 'ˊ' or 'ˋ';

    private static char F(char c) => Fold.TryGetValue(c, out char f) ? f : c;

    private static Dictionary<char, char> BuildFold(string spec)
    {
        var map = new Dictionary<char, char>();
        foreach (string pair in spec.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (pair.Length == 2 && pair[0] != pair[1]) map[pair[0]] = pair[1];
        return map;
    }

    private static Dictionary<(char, char), char> BuildCompose(string spec)
    {
        var map = new Dictionary<(char, char), char>();
        foreach (string t in spec.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (t.Length == 3) map[(F(t[0]), F(t[1]))] = F(t[2]);
        return map;
    }

    private static HashSet<(char, char)> BuildSimilar()
    {
        var set = new HashSet<(char, char)>();
        foreach (string group in SimilarGroups)
            foreach (char p in group)
                foreach (char q in group)
                    if (F(p) != F(q)) set.Add((F(p), F(q)));
        return set;
    }
}
