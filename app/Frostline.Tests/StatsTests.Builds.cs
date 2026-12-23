using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Frostline.Stats;

namespace Frostline.Tests;

// 好幾套出裝，和換出裝用的那份大檔怎麼抓、怎麼存。出裝的期望值是用網頁的 styles()、profiles()、route() 對同一批樣本算出來的
public static partial class StatsTests
{
    const string YasuoSingle = Data + "/stats/all/champion-details/157-single-augments.json";

    [Test("每一種出裝：和網頁挑的一樣，有中文名和核心裝備的圖；拿不到流派的名稱就先用代號，其他照舊")]
    public static async Task EveryBuild()
    {
        static string Words(ChampionAdvice? advice) => string.Join('\n', Check.NotNull(advice).Builds.Select(b =>
            $"{advice!.Title(b)}｜{b.Key}｜{string.Join(',', b.Starters)}｜{string.Join(',', b.Core)}｜{b.Boots}｜{string.Join(',', b.Later)}｜{b.SkillOrder}｜{b.WinRate}｜{b.Samples}"));
        using var box = new Box();
        var source = box.Open();
        var yasuo = Check.NotNull(await source.GetAdviceAsync(157));
        Check.Equal("""
            霜線｜犽宿 暴擊 66.1%｜crit｜1018,1052,1052｜123430,3032,6333｜3008｜3065,2517,3031,3072,3036,3091｜E>Q>W｜0.6611｜684760
            霜線｜犽宿 戰士 64.9%｜bruiser｜1018,1052,1052｜123430,6333,3065｜3006｜3046,6665,3091,3031,2517,3153｜E>Q>W｜0.6494｜19744
            """.ReplaceLineEndings("\n"), Words(yasuo), "特效、AD 的人不到 5%");
        Check.Equal("assets/item/123430-bdb415ba7940.webp assets/item/6333-2647b492690e.webp assets/item/3065-de4552fbe0bf.webp", string.Join(' ', yasuo.Builds[1].Icons));
        Check.Equal("AD AP 功能 坦克 戰士 暴擊 混傷 特效 穿甲", string.Join(' ', yasuo.Styles.Values.Order(StringComparer.Ordinal)), "這位英雄沒列出來的流派也有名字");
        Check.Equal("""
            霜線｜墨菲特 坦克 51.2%｜tank｜1011,1028｜3084,2502,3083｜3111｜3068,6665,4633,2501,6664,3075｜W>E>Q｜0.512｜267320
            霜線｜墨菲特 AP 46.3%｜ap｜2031,3802｜3118,3089,4645｜｜3100,4646,6655,3135,3157,3137｜W>E>Q｜0.4626｜545268
            """.ReplaceLineEndings("\n"), Words(await source.GetAdviceAsync(54)), "來源排第一的不一定最多人出");
        Check.Equal("霜線｜拉克絲 AP 48.3%｜ap｜3802｜6655,3089,4645｜｜4646,4628,3102,3118,3135,3003｜E>Q>W｜0.4833｜436241", Words(await source.GetAdviceAsync(99)), "只有一套也寫流派和勝率");

        using var nameless = new Box();
        nameless.Web.Special = path => path == Resources + "/archetypes.json" ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;
        Check.Equal(Words(yasuo).Replace("暴擊", "crit").Replace("戰士", "bruiser"), Words(await nameless.Open().GetAdviceAsync(157)));
    }

    [Test("每一種出裝：挑哪幾派、每一派用哪一套，和網頁讀同一份範例，結果要一樣")]
    public static void PickStyles()
    {
        foreach (var one in JsonDocument.Parse(Fixtures.Bytes("ui/styles.json")).RootElement.EnumerateArray())
            Check.Equal(string.Join('｜', one.GetProperty("want").EnumerateArray()), string.Join('｜', Builds(one).Select(b => $"{b.Key} {b.WinRate}")), one.GetProperty("why").GetString()!);
    }

    [Test("各種搭配的成績：抓過就存起來，對局中只讀本機、不連線；大檔沒有或壞掉就只看兩張一起拿的，連詳情都沒有才是空的，都不丟例外")]
    public static async Task FitStored()
    {
        // 彈跳蜜蜂配無盡之刃要看大檔，配轟鳴低音只看詳情就有
        static string Words(Fit? fit) => fit is null ? "沒有" : $"{fit.Extra(3048, [], [3031]):0.0000} {fit.Extra(3048, [3078], []):0.0000}";
        const string whole = "-0.0038 -0.0153", few = "0.0000 -0.0153";
        using var box = new Box();
        var playing = box.Open();
        playing.Suspended = true;
        Check.Equal(("沒有", 0), (Words(await playing.GetFitAsync(157)), box.Web.Calls.Count), "對局中才問，本機又沒有");
        playing.Suspended = false;
        Check.Equal(whole, Words(await playing.GetFitAsync(157)), "剛才沒拿到的不可以一直記著");
        var asked = box.Web.Calls.Count;
        var again = box.Open();
        again.Suspended = true;
        Check.Equal((whole, asked), (Words(await again.GetFitAsync(157)), box.Web.Calls.Count), "重開程式、對局中，都讀得到存過的");
        Check.Equal(1, box.Web.Count(YasuoSingle));
        Check.True(!box.Web.Calls.Any(c => c.Path.Contains("single-augments") && c.Path != YasuoSingle), "只抓這一位英雄");

        Check.True(await playing.GetFitAsync(54) is { } tank && tank.Choose([], [])!.Core.SequenceEqual([3084, 2502, 3083]), "沒有大檔，平常的出裝還是有");
        Check.Equal("沒有", Words(await playing.GetFitAsync(1)), "連詳情都沒有");
        foreach (var body in (string[])["{}", """{"items":[],"builds":[{"augmentId":1}]}""", "<html>"])
        {
            using var broken = new Box();
            broken.Web.Bodies[YasuoSingle] = (body, "\"x\"");
            Check.Equal(few, Words(await broken.Open().GetFitAsync(157)), body);
        }
    }
}
