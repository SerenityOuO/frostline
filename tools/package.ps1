# 做給別人下載的版本，放在 .build\release：
#   Frostline-Setup.exe      按兩下就裝好並打開
#   Frostline-win-x64.zip    免安裝版，解開就能用
#   SHA256SUMS.txt           檢查碼
# 兩個都把 .NET 9 包在裡面（從這台電腦裝的那一份複製），別人不用另外裝。全程不連網，也不動 dist\Frostline。
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root '.build\release'
$stage = Join-Path $root '.build\release-stage'
$app = Join-Path $stage 'Frostline'
foreach ($d in $out, $stage) { if (Test-Path $d) { Remove-Item $d -Recurse -Force }; New-Item -ItemType Directory $d | Out-Null }

'[1/4] 建置'
# AppRelative：只用程式旁邊 dotnet\ 裡的那一份執行環境
dotnet publish (Join-Path $root 'app\Frostline.App\Frostline.App.csproj') -c Release -r win-x64 --self-contained false -o $app `
    --source (Join-Path $env:USERPROFILE '.nuget\packages') -p:DebugType=none -p:AppHostDotNetSearch=AppRelative -p:AppHostRelativeDotNet=dotnet -v q -nologo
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
if (Get-ChildItem $app -Directory | Where-Object Name -like 'data*') { throw '成品裡不該有使用者的資料。' }

'[3/4] 壓縮'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $out 'Frostline-win-x64.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, 'Optimal', $false, [Text.Encoding]::UTF8)

'[4/4] 安裝檔'
$setup = Join-Path $out 'Frostline-Setup.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$setup" `
    "/resource:$zip,payload.zip" "/win32icon:$(Join-Path $root 'app\Frostline.App\frostline.ico')" "/win32manifest:$(Join-Path $PSScriptRoot 'installer\setup.manifest')" `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $PSScriptRoot 'installer\Setup.cs')
if ($LASTEXITCODE -ne 0) { throw '安裝檔沒有編譯成功。' }
# 防毒可能還在看剛寫好的檔案，等一下再清；清不掉也不影響成品，下次打包會先清
foreach ($try in 1..5) {
    try { Remove-Item $stage -Recurse -Force -ErrorAction Stop; break } catch { if ($try -eq 5) { "暫存還沒清掉：$stage" } else { Start-Sleep 2 } }
}

# 換行只用 LF，sha256sum -c 才讀得懂
$sums = Get-ChildItem $out -File | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }
[IO.File]::WriteAllText((Join-Path $out 'SHA256SUMS.txt'), ($sums -join "`n") + "`n")
Get-ChildItem $out -File | ForEach-Object { '{0}  {1:N1} MB' -f $_.Name, ($_.Length / 1MB) }
"內含 .NET $version"
