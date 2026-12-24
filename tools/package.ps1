# 做給別人下載的版本，放在 .build\release：
#   Frostline-Setup.exe      按兩下就裝好並打開
#   Frostline-win-x64.zip    免安裝版，解開就能用
#   SHA256SUMS.txt           檢查碼
# 兩個都把 .NET 9 包在裡面（從這台電腦裝的那一份複製），別人不用另外裝。全程不連網，也不動 dist\Frostline。
# 只有這裡做出來的會自己更新（Channel=release）；版本號寫在 app\Directory.Build.props。
# 要試更新時，用 -Release 9.9.9 做一份假的新版，用 -Name 放到別的資料夾（.build\名稱）。
param([string]$Release, [string]$Name = 'release')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root ".build\$Name"
$stage = Join-Path $root ".build\$Name-stage"
if (-not $Release) { $Release = ([xml](Get-Content (Join-Path $root 'app\Directory.Build.props') -Raw)).SelectSingleNode('//Version').InnerText }
$app = Join-Path $stage 'Frostline'
# 只清自己以前做出來的。名字撞到別的資料夾就停，不要把別人的東西刪掉
$ours = 'Frostline-Setup.exe', 'Frostline-win-x64.zip', 'SHA256SUMS.txt', 'Frostline', 'Version.cs'
foreach ($d in $out, $stage) {
    if (Test-Path $d) {
        $other = Get-ChildItem $d -Force | Where-Object { $_.Name -notin $ours } | Select-Object -First 1
        if ($other) { throw "$d 裡有不是打包做出來的東西（$($other.Name)），沒有動它。換一個 -Name 再試。" }
        foreach ($try in 1..5) { try { Remove-Item $d -Recurse -Force -ErrorAction Stop; break } catch { if ($try -eq 5) { throw }; Start-Sleep 2 } } # 防毒可能正在看
    }
    New-Item -ItemType Directory $d | Out-Null
}

'[1/4] 建置'
# AppRelative：只用程式旁邊 dotnet\ 裡的那一份執行環境
dotnet publish (Join-Path $root 'app\Frostline.App\Frostline.App.csproj') -c Release -r win-x64 --self-contained false -o $app `
    --source (Join-Path $env:USERPROFILE '.nuget\packages') -p:DebugType=none -p:AppHostDotNetSearch=AppRelative -p:AppHostRelativeDotNet=dotnet -p:Channel=release -p:Version=$Release -v q -nologo
if ($LASTEXITCODE -ne 0) { throw '建置沒有成功。' }
Copy-Item (Join-Path $root 'docs\使用說明.md'), (Join-Path $root 'docs\自動剪片.md'), (Join-Path $root 'docs\風險清單.md'), (Join-Path $root 'LICENSE') $app

'[2/4] 放進 .NET 9'
$sdk = Split-Path (Get-Command dotnet).Source
$version = Get-ChildItem (Join-Path $sdk 'shared\Microsoft.WindowsDesktop.App') -Directory | Where-Object Name -match '^9\.0\.\d+$' | Sort-Object { [version]$_.Name } | Select-Object -Last 1 -ExpandProperty Name
if (-not $version) { throw '這台電腦沒有 .NET 9 桌面執行階段。' }
foreach ($part in "host\fxr\$version", "shared\Microsoft.NETCore.App\$version", "shared\Microsoft.WindowsDesktop.App\$version") {
    $to = Join-Path $app "dotnet\$part"
    New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
    Copy-Item (Join-Path $sdk $part) $to -Recurse
}
Copy-Item (Join-Path $sdk 'LICENSE.txt'), (Join-Path $sdk 'ThirdPartyNotices.txt') (Join-Path $app 'dotnet')
# 更新時也是這樣確認新版跑得起來，跑不起來就會換回舊版
if ((Start-Process (Join-Path $app 'Frostline.exe') '--check' -Wait -PassThru).ExitCode -ne 0) { throw '打包好的霜線跑不起來。' }
if (Get-ChildItem $app -Directory | Where-Object Name -like 'data*') { throw '成品裡不該有使用者的資料。' }

'[3/4] 壓縮'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $out 'Frostline-win-x64.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, 'Optimal', $false, [Text.Encoding]::UTF8)

'[4/4] 安裝檔'
$setup = Join-Path $out 'Frostline-Setup.exe'
$number = Join-Path $stage 'Version.cs'
[IO.File]::WriteAllText($number, "[assembly: System.Reflection.AssemblyVersion(""$Release.0"")]")
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$net\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$setup" `
    "/resource:$zip,payload.zip" "/win32icon:$(Join-Path $root 'app\Frostline.App\frostline.ico')" "/win32manifest:$(Join-Path $PSScriptRoot 'installer\setup.manifest')" `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    "/lib:$net\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll `
    (Join-Path $PSScriptRoot 'installer\Setup.cs') (Join-Path $PSScriptRoot 'installer\Update.cs') $number
if ($LASTEXITCODE -ne 0) { throw '安裝檔沒有編譯成功。' }
# 防毒可能還在看剛寫好的檔案，等一下再清；清不掉也不影響成品，下次打包會先清
foreach ($try in 1..5) {
    try { Remove-Item $stage -Recurse -Force -ErrorAction Stop; break } catch { if ($try -eq 5) { "暫存還沒清掉：$stage" } else { Start-Sleep 2 } }
}

# 換行只用 LF，sha256sum -c 才讀得懂
$sums = Get-ChildItem $out -File | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }
[IO.File]::WriteAllText((Join-Path $out 'SHA256SUMS.txt'), ($sums -join "`n") + "`n")
Get-ChildItem $out -File | ForEach-Object { '{0}  {1:N1} MB' -f $_.Name, ($_.Length / 1MB) }
"霜線 $Release，內含 .NET $version"
