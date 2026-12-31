# GlassDeck 发版脚本
# 用法：pwsh -File tools\make-release.ps1 -Version 1.0.2
#       默认框架依赖（小包，约 6MB；需要 .NET 8 桌面运行时，安装器会检测并引导）
#       -SelfContained        出自包含包（约 62MB，免运行时，老用户/离线分发用）
#       -SkipInno             跳过安装包
#       -OldZip <path>        上一个版本的 zip；结构大变（如自包含→框架依赖）时用它生成 remove.txt，
#                             让老版本更新时把多余的运行时文件删掉，安装目录不会越更越大
# 产物：dist\app\（程序目录，含 GlassDeck.Updater.exe —— 更新器跑在 .NET Framework 4.8 上）
#       dist\GlassDeck-x.y.z.zip   更新载荷
#       dist\update.json           更新清单（urls + sha256 + 逐文件哈希）
#       dist\SHA256SUMS.txt
#       dist\GlassDeck-Setup-x.y.z.exe  安装包（装了 Inno Setup 才出）

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Repo = "zg-qc/GlassDeck",
    [string]$Tag = "",
    [string[]]$MirrorUrls = @(),
    [switch]$SelfContained,
    [switch]$SkipInno,
    [string]$OldZip = "",
    [string]$Notes = "",
    [string]$NotesFile = "",
    [string]$Root = "D:\GlassDeck",
    [string]$Dotnet = ""
)

$ErrorActionPreference = "Stop"
$root = $Root
$appProj = Join-Path $root "src\GlassDeck.App"
$updProj = Join-Path $root "src\GlassDeck.Updater"
$dist = Join-Path $root "dist"
$appDir = Join-Path $dist "app"

if ([string]::IsNullOrWhiteSpace($Dotnet)) { $Dotnet = Join-Path $root ".tools\dotnet8\dotnet.exe" }
if (-not (Test-Path $Dotnet)) { $Dotnet = "dotnet" }
if ([string]::IsNullOrWhiteSpace($Tag)) { $Tag = "v$Version" }
if ([string]::IsNullOrWhiteSpace($Notes)) { $Notes = "GlassDeck $Version" }
# 中文说明走命令行容易丢编码，允许从 UTF-8 文件读（优先）
if (-not [string]::IsNullOrWhiteSpace($NotesFile)) {
    if (-not (Test-Path -LiteralPath $NotesFile)) { throw "说明文件不存在：$NotesFile" }
    $Notes = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $NotesFile).Path, [Text.Encoding]::UTF8).TrimEnd()
}

$scMode = if ($SelfContained) { "true" } else { "false" }

Write-Host "== 1/7 清理 dist\app ==" -ForegroundColor Cyan
if (Test-Path $appDir) { Remove-Item $appDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $appDir | Out-Null

Write-Host "== 2/7 发布主程序（$Version，self-contained=$scMode） ==" -ForegroundColor Cyan
& $Dotnet publish $appProj -c Release -r win-x64 --self-contained $scMode `
    -p:PublishSingleFile=false -p:Version=$Version -p:AssemblyVersion="$Version.0" `
    -p:DebugType=none -o $appDir
if ($LASTEXITCODE -ne 0) { throw "主程序 publish 失败" }

Write-Host "== 3/7 发布更新器到同一目录（.NET Framework 4.8，与主程序运行时解耦） ==" -ForegroundColor Cyan
& $Dotnet publish $updProj -c Release `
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

系统要求：
  Windows 10 1903 / Windows 11（x64）+ .NET 8 桌面运行时
  运行时下载（装完即可运行）：https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe

命令行参数：
  --startup    以开机自启模式启动
  --panel      启动后直接打开应用面板
  --settings   启动后直接打开设置
"@ | Set-Content (Join-Path $dist "README.txt") -Encoding UTF8

"GlassDeck 仅为个人项目，第三方应用图标版权归各自应用所有。" |
    Set-Content (Join-Path $dist "LICENSE.txt") -Encoding UTF8

Write-Host "== 5/7 打更新包 zip ==" -ForegroundColor Cyan
$packDir = Join-Path $root "cache\pack"
if (Test-Path $packDir) { Remove-Item $packDir -Recurse -Force }
New-Item -ItemType Directory -Force $packDir | Out-Null
Copy-Item (Join-Path $appDir "*") $packDir -Recurse -Force

# 结构变化（自包含 → 框架依赖）时，把旧包里有、新包里没有的文件写进 remove.txt，
# 更新器会先备份再删除它们，回滚时还能原样还原。
if (-not [string]::IsNullOrWhiteSpace($OldZip)) {
    if (Test-Path $OldZip) {
        $oldDir = Join-Path $root "cache\oldzip"
        if (Test-Path $oldDir) { Remove-Item $oldDir -Recurse -Force }
        Expand-Archive -Path $OldZip -DestinationPath $oldDir -Force
        $oldRel = Get-ChildItem $oldDir -File -Recurse | ForEach-Object { $_.FullName.Substring($oldDir.Length + 1) }
        $newRel = Get-ChildItem $appDir -File -Recurse | ForEach-Object { $_.FullName.Substring($appDir.Length + 1) }
        $dead = @($oldRel | Where-Object { $newRel -notcontains $_ })
        if ($dead.Count -gt 0) {
            # remove.txt 给更新器用：从自包含旧包升上来时，先备份再删掉多余的运行时文件。
            $dead | Set-Content (Join-Path $packDir "remove.txt") -Encoding UTF8
            Write-Host ("结构变化：旧包里 {0} 个文件在新包里不存在，已写入 remove.txt" -f $dead.Count) -ForegroundColor Yellow
        }
        Remove-Item $oldDir -Recurse -Force
    } else {
        Write-Host "旧包不存在，跳过 remove.txt：$OldZip" -ForegroundColor Yellow
    }
}

$zip = Join-Path $dist "GlassDeck-$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $packDir "*") -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $packDir -Recurse -Force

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
Write-Host "== 8/8 校验清单（只列本版发布的文件） ==" -ForegroundColor Cyan
# 只写本版真正上传的资产：以前是把 dist 里所有文件都算一遍，
# 结果带上一堆历史版本的包，而且安装包在 Inno 之后才生成、永远进不了清单。
$sumTargets = @(
    (Join-Path $dist "GlassDeck-$Version.zip"),
    (Join-Path $dist "GlassDeck-Setup-$Version.exe"),
    (Join-Path $dist "update.json"),
    (Join-Path $dist "README.txt"),
    (Join-Path $dist "LICENSE.txt")
) | Where-Object { Test-Path -LiteralPath $_ }

$sums = foreach ($p in $sumTargets) {
    "{0}  {1}" -f (Get-FileHash $p -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path -Leaf $p)
}
$sums | Set-Content (Join-Path $dist "SHA256SUMS.txt") -Encoding UTF8

Write-Host ""
Write-Host "完成。产物目录：$dist" -ForegroundColor Green
Get-ChildItem $dist | Select-Object Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 2) } } | Format-Table -AutoSize
