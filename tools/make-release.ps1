# GlassDeck 发版脚本
# 用法：pwsh -File tools\make-release.ps1 -Version 1.0.2
#       -FrameworkDependent  出小包（需要用户自己装 .NET 8 桌面运行时）
#       -SkipInno             跳过安装包
# 产物：dist\app\（程序目录，含 GlassDeck.Updater.exe）
#       dist\GlassDeck-x.y.z.zip   更新载荷
#       dist\update.json           更新清单（urls + sha256 + 逐文件哈希）
#       dist\SHA256SUMS.txt
#       dist\GlassDeck-Setup-x.y.z.exe  安装包（装了 Inno Setup 才出）

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Repo = "zg-qc/GlassDeck",
    [string]$Tag = "",
    [string[]]$MirrorUrls = @(),
    [switch]$FrameworkDependent,
    [switch]$SkipInno,
    [string]$Notes = "",
    [string]$Dotnet = "D:\GlassDeck\.tools\dotnet8\dotnet.exe"
)

$ErrorActionPreference = "Stop"
$root = "D:\GlassDeck"
$appProj = Join-Path $root "src\GlassDeck.App"
$updProj = Join-Path $root "src\GlassDeck.Updater"
$dist = Join-Path $root "dist"
$appDir = Join-Path $dist "app"

if (-not (Test-Path $Dotnet)) { $Dotnet = "dotnet" }
if ([string]::IsNullOrWhiteSpace($Tag)) { $Tag = "v$Version" }
if ([string]::IsNullOrWhiteSpace($Notes)) { $Notes = "GlassDeck $Version" }

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }

Write-Host "== 1/7 清理 dist\app ==" -ForegroundColor Cyan
if (Test-Path $appDir) { Remove-Item $appDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $appDir | Out-Null

Write-Host "== 2/7 发布主程序（$Version，self-contained=$selfContained） ==" -ForegroundColor Cyan
& $Dotnet publish $appProj -c Release -r win-x64 --self-contained $selfContained `
    -p:PublishSingleFile=false -p:Version=$Version -p:AssemblyVersion="$Version.0" `
    -p:DebugType=none -o $appDir
if ($LASTEXITCODE -ne 0) { throw "主程序 publish 失败" }

Write-Host "== 3/7 发布更新器到同一目录 ==" -ForegroundColor Cyan
& $Dotnet publish $updProj -c Release -r win-x64 --self-contained $selfContained `
    -p:PublishSingleFile=false -p:Version=$Version -p:AssemblyVersion="$Version.0" `
    -p:DebugType=none -o $appDir
if ($LASTEXITCODE -ne 0) { throw "更新器 publish 失败" }

Copy-Item (Join-Path $root "assets\brand\GlassDeck-256.png") $appDir -ErrorAction SilentlyContinue

Write-Host "== 4/7 说明 / 许可 ==" -ForegroundColor Cyan
@"
GlassDeck $Version

桌面玻璃坞：悬浮 Dock + 应用启动 + 托盘常驻。

- 主程序：GlassDeck.exe
- 更新器：GlassDeck.Updater.exe（更新时由主程序自动调用，不需要手动运行）
- 升级：程序里点「检查更新」，或直接解压新包覆盖本目录
- 配置与图标缓存不在程序目录，覆盖安装不会丢

命令行参数：
  --startup    以开机自启模式启动
  --panel      启动后直接打开应用面板
  --settings   启动后直接打开设置
"@ | Set-Content (Join-Path $dist "README.txt") -Encoding UTF8

"GlassDeck 仅为个人项目，第三方应用图标版权归各自应用所有。" |
    Set-Content (Join-Path $dist "LICENSE.txt") -Encoding UTF8

Write-Host "== 5/7 打更新包 zip ==" -ForegroundColor Cyan
$zip = Join-Path $dist "GlassDeck-$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $appDir "*") -DestinationPath $zip -CompressionLevel Optimal

Write-Host "== 6/7 计算 sha256 与逐文件哈希 ==" -ForegroundColor Cyan
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item $zip).Length

$files = @()
foreach ($f in (Get-ChildItem $appDir -File)) {
    $files += [ordered]@{
        path   = $f.Name
        size   = $f.Length
        sha256 = (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

Write-Host "== 7/7 写 update.json ==" -ForegroundColor Cyan
$urls = @("https://github.com/$Repo/releases/download/$Tag/GlassDeck-$Version.zip") + $MirrorUrls
$update = [ordered]@{
    version        = $Version
    publishedAt    = (Get-Date).ToString("s")
    notes          = $Notes
    mandatory      = $false
    minimumVersion = "1.0.0"
    urls           = $urls
    size           = $size
    sha256         = $hash
    files          = $files
}
$update | ConvertTo-Json -Depth 5 |
    Set-Content (Join-Path $dist "update.json") -Encoding UTF8

$sums = foreach ($f in (Get-ChildItem $dist -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" })) {
    "{0}  {1}" -f (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $f.Name
}
$sums | Set-Content (Join-Path $dist "SHA256SUMS.txt") -Encoding UTF8

if (-not $SkipInno) {
    $iscc = @(
        (Join-Path $root ".tools\inno\ISCC.exe"),
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe",
        "C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
        "C:\Program Files\Inno Setup 7\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1

    if ($iscc) {
        Write-Host "== 附加：打安装包 ==" -ForegroundColor Cyan
        & $iscc "/DAppVersion=$Version" (Join-Path $root "src\GlassDeck.Setup\GlassDeck.iss")
        if ($LASTEXITCODE -ne 0) { Write-Host "安装包编译失败（不影响更新包）" -ForegroundColor Yellow }
    } else {
        Write-Host "未找到 Inno Setup，跳过安装包（winget install JRSoftware.InnoSetup 后可重跑）" -ForegroundColor Yellow
    }
}

Write-Host ""
Write-Host "完成。产物目录：$dist" -ForegroundColor Green
Get-ChildItem $dist | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 2) } } | Format-Table -AutoSize
