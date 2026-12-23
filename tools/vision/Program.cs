// 海克斯畫面辨識的測試工具。用法：dotnet run -c Release -- <指令> [--data 路徑] [--out 資料夾]
//   names     名單檢查：撞名、最像的幾組
//   synth     合成 4K／1440p／1080p 選擇畫面，跑 Windows OCR 與名稱配對
//   modes     比較幾種送進 OCR 的方式（整條橫帶、逐張、疊圖）與字的大小
//   noise     拿英雄、道具、技能名稱當干擾，看會不會誤認成海克斯
//   cases     跑 matcher-cases.json 的固定測試
//   probe     測「選擇畫面有沒有開」的便宜判斷
//   stress    同一批標題加上模糊、變暗、淡入、火花、游標、換字到一半，看會不會認錯；--loo 1 改測名單外的名稱
//   others    把道具、技能、英雄名稱真的畫出來走完整辨識，看會不會被當成海克斯
//   strips    讀一張「真實標題長條圖」（見 docs），測真實字體
//   capture   比較 GDI、Windows.Graphics.Capture、DXGI 的成本（只在記憶體，不存圖）
//   overlay   確認截圖會不會拍到自己的浮窗、顏色有沒有跑掉（螢幕左上角會閃一個小視窗）
//   cost      模擬整場遊戲的偵測節奏，估平均 CPU
//   共用選項：--styles 細白,刁難  --cards 4  --seed 23  --loo 1（測名單外名稱）  --dy 0.002（版面故意偏移，單位是畫面高度）  --align 0（不自動找標題高度）
//   preview   輸出幾張合成圖與浮窗位置示意圖
using System.Text;
using Frostline.Vision;

Console.OutputEncoding = Encoding.UTF8;
string Arg(string name, string fallback)
{
    int i = Array.IndexOf(args, "--" + name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}
string root = FindRoot();
var ctx = new Context(
    Arg("data", Path.Combine(root, "tests", "fixtures", "aramkit")),
    Arg("out", Path.Combine(Path.GetTempPath(), "frostline-vision")), Arg);
OcrTests.BandShift = double.Parse(Arg("dy", "0"));
OcrTests.AutoAlign = Arg("align", "1") == "1";
string command = args.Length > 0 ? args[0] : "help";
switch (command)
{
    case "names": NameTests.Names(ctx); break;
    case "noise": NameTests.Noise(ctx); break;
    case "cases": return NameTests.Cases(ctx, Path.Combine(root, "tools", "vision", "matcher-cases.json"));
    case "synth": await OcrTests.Synth(ctx); break;
    case "modes": await OcrTests.Modes(ctx); break;
    case "stress": await StressTests.Ocr(ctx); break;
    case "others": await StressTests.Others(ctx); break;
    case "strips": await OcrTests.Strips(ctx); break;
    case "preview": OcrTests.Preview(ctx); break;
    case "probe": ProbeTests.Run(ctx); break;
    case "capture": await CaptureTests.Run(ctx); break;
    case "overlay": CaptureTests.Overlay(ctx); break;
    case "cost": await CostModel.Run(ctx); break;
    default: Console.WriteLine("指令：names synth modes noise cases probe stress others strips capture overlay cost preview"); break;
}
return 0;

static string FindRoot()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "tests", "fixtures", "aramkit"))) d = d.Parent;
    return d?.FullName ?? Directory.GetCurrentDirectory();
}

public sealed record Context(string Data, string Out, Func<string, string, string> Arg)
{
    public List<AugmentEntry> Augments { get; } = AugmentData.Load(Path.Combine(Data, "res-augments.json"));
    public string OutDir { get { Directory.CreateDirectory(Out); return Out; } }
}
