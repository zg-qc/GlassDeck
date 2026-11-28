# GlassDeck 发版脚本
# 用法：pwsh -File tools\make-release.ps1 -Version 1.0.1
# 产物：dist\GlassDeck-Setup-x.y.z.exe / GlassDeck-x.y.z.zip / Portable / SelfContained / update.json / SHA256SUMS.txt

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [switch]$SkipSelfContained,
    [string]$Dotnet = "D:\GlassDeck\.tools\dotnet8\dotnet.exe"
)

$ErrorActionPreference = "Stop"
$root = "D:\GlassDeck"
$proj = Join-Path $root "src\GlassDeck.App"
$dist = Join-Path $root "dist"
$appDir = Join-Path $dist "app"

if (-not (Test-Path $Dotnet)) { $Dotnet = "dotnet" }

Write-Host "== 1/6 清理 ==" -ForegroundColor Cyan
if (Test-Path $appDir) { Remove-Item $appDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $appDir | Out-Null

Write-Host "== 2/6 发布（框架依赖，2MB 级） ==" -ForegroundColor Cyan
& $Dotnet publish $proj -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=false -p:Version=$Version -p:AssemblyVersion="$Version.0" `
    -p:DebugType=none -o $appDir
if ($LASTEXITCODE -ne 0) { throw "publish 失败" }

Copy-Item (Join-Path $root "assets\brand\GlassDeck-256.png") $appDir -ErrorAction SilentlyContinue

Write-Host "== 3/6 生成说明与许可 ==" -ForegroundColor Cyan
@"
GlassDeck $Version
=================
桌面玻璃坞：悬浮 Dock + 应用启动 + 托盘常驻。

- 主程序：GlassDeck.exe（框架依赖，需要 .NET 8 桌面运行时）
- 便携版：解压即用，配置仍在 %LOCALAPPDATA%\GlassDeck
- 更新源：默认 D:\GlassDeck\dist\update.json（可在设置里改成 HTTPS）

快捷键与参数：
  --startup   以开机自启模式启动（延迟加载，低优先级）
"@ | Set-Content (Join-Path $dist "README.txt") -Encoding UTF8

"GlassDeck 仅为个人使用项目，第三方图标版权归各自应用所有。" |
    Set-Content (Join-Path $dist "LICENSE.txt") -Encoding UTF8

Write-Host "== 4/6 打便携/更新载荷 zip ==" -ForegroundColor Cyan
$zip = Join-Path $dist "GlassDeck-$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $appDir "*") -DestinationPath $zip -CompressionLevel Optimal

$portable = Join-Path $dist "GlassDeck-Portable-$Version.zip"
if (Test-Path $portable) { Remove-Item $portable -Force }
Compress-Archive -Path (Join-Path $appDir "*") -DestinationPath $portable -CompressionLevel Optimal

Write-Host "== 5/6 计算 SHA256 ==" -ForegroundColor Cyan
$files = @($zip, $portable)
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
$size = (Get-Item $zip).Length

Write-Host "== 6/6 写 update.json ==" -ForegroundColor Cyan
$update = [ordered]@{
    version        = $Version
    publishedAt    = (Get-Date).ToString("s") + "Z"
    packageUrl     = $zip
    packageSize    = $size
    sha256         = $hash
    minimumVersion = "1.0.0"
    mandatory      = $false
    notes          = "第 1 期：Dock + 图标 + 托盘 + 自启 + 安装包"
}
$update | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $dist "update.json") -Encoding UTF8

$sums = foreach ($f in (Get-ChildItem $dist -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" })) {
    "{0}  {1}" -f (Get-FileHash $f.FullName -Algorithm SHA256).Hash, $f.Name
}
$sums | Set-Content (Join-Path $dist "SHA256SUMS.txt") -Encoding UTF8

# 有 Inno Setup 就打安装包
$iscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if (Test-Path $iscc) {
    Write-Host "== 附加：打安装包 ==" -ForegroundColor Cyan
    & $iscc (Join-Path $root "src\GlassDeck.Setup\GlassDeck.iss")
} else {
    Write-Host "未找到 Inno Setup，跳过安装包（winget install JRSoftware.InnoSetup 后可再跑一次）" -ForegroundColor Yellow
}

Write-Host ""
Write-Host "完成。产物目录：$dist" -ForegroundColor Green
Get-ChildItem $dist | Select-Object Name, @{n='MB';e={[math]::Round($_.Length/1MB,2)}} | Format-Table -AutoSize
