using System.Text;
using System.Text.RegularExpressions;

namespace Frostline.Client;

/// <summary>把複製到的英雄聯盟 ID 整理成乾淨的格式。規則來自使用者自己寫的「LOL ID 轉換」。</summary>
public static partial class RiotId
{
    // 英雄聯盟客戶端複製 ID 時夾帶的隱形方向控制字元
    const string Mark = @"\u200E\u200F\u202A-\u202E\u2066-\u2069";

    // 從客戶端複製的格式：（隱形字元）名稱＋隱形字元 # 標籤；名稱前面有時沒有隱形字元
    [GeneratedRegex(@"^\s*(?:[" + Mark + @"]*(?<name>[^#\r\n" + Mark + @"]{1,32})[" + Mark + @"]+\s*#\s*[" + Mark + @"]*" +
        @"(?<tag>[\p{L}\p{M}\p{N}]{2,10})[" + Mark + @"]*\s*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex Copied { get; }

    // 沒有隱形字元的 名稱#標籤：依 Riot ID 規則（名稱最多 16 字、標籤 3～5 個英數字），
    // 整段每一行都符合、# 前面沒有空白才算，避免誤改網址、句子和主題標籤
    [GeneratedRegex(@"^\s*(?:(?<name>[\p{L}\p{N}](?:[\p{L}\p{M}\p{N} _.]{0,14}[\p{L}\p{M}\p{N}_.]))#(?<tag>[\p{L}\p{N}]{3,5})[ \t]*(?:[\r\n]+|$))+$", RegexOptions.CultureInvariant)]
    private static partial Regex Plain { get; }

    /// <summary>不是英雄聯盟的 ID、或已經是要的格式時回傳 null。</summary>
    public static string? Convert(string text, bool twoLines)
    {
        if (text.Length is 0 or > 2000) return null;
        var match = Copied.Match(text);
        if (!match.Success) match = Plain.Match(text);
        if (!match.Success) return null;

        var (names, tags) = (match.Groups["name"].Captures, match.Groups["tag"].Captures);
        var result = new StringBuilder();
        for (var i = 0; i < names.Count; i++)
        {
            if (i > 0) result.Append('\n');
            result.Append(names[i].Value.Trim());
            if (twoLines) result.Append('\n'); // 只用 LF：CR+LF 貼到某些欄位會失敗
            result.Append('#').Append(tags[i].Value);
        }
        // 一行的結果仍然符合規則，內容沒變就不寫回，否則會一直重複觸發
        return result.ToString() is var done && done == text ? null : done;
    }
}
