# 把正式版打包到 dist\Frostline。已經在用的 dist\Frostline\data（設定與對戰紀錄）不會動。
# 需要這台電腦裝的 .NET 9 SDK；全程不連網。
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dist = Join-Path $root 'dist\Frostline'
$stage = Join-Path $root '.build\publish'

if (Get-Process Frostline -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dist\*" }) {
    throw '霜線正在執行。先在右下角圖示按右鍵選「結束」，再打包一次。'
}
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }

# 套件來源指到本機的套件快取，少了東西就直接失敗，不會偷偷下載。
# 沒有開 ReadyToRun（預先編譯）：它需要另外下載編譯器套件。
dotnet publish (Join-Path $root 'app\Frostline.App\Frostline.App.csproj') -c Release -r win-x64 --self-contained false -o $stage `
    --source (Join-Path $env:USERPROFILE '.nuget\packages') -p:DebugType=none -v q -nologo
if ($LASTEXITCODE -ne 0) { throw '建置沒有成功，原本的版本沒有動。' }
Copy-Item (Join-Path $root 'docs\使用說明.md'), (Join-Path $root 'docs\自動剪片.md'), (Join-Path $root 'docs\風險清單.md') $stage

New-Item -ItemType Directory -Force $dist | Out-Null
Get-ChildItem $dist | Where-Object Name -ne 'data' | Remove-Item -Recurse -Force
Copy-Item (Join-Path $stage '*') $dist -Recurse
Remove-Item $stage -Recurse -Force

$files = Get-ChildItem $dist | Where-Object Name -ne 'data' | Get-ChildItem -Recurse -File
'已打包到 {0}（{1} 個檔案，{2:N1} MB）' -f $dist, $files.Count, (($files | Measure-Object Length -Sum).Sum / 1MB)
