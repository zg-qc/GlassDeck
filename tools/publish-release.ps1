# 用 GitHub API 发布 Release 并上传资产（令牌取自 GitHub Desktop 凭据，仅本机使用，不落盘）
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Repo = "zg-qc/GlassDeck",
    [string]$Tag = "",
    [string]$Name = "",
    [string]$BodyFile = "",
    [string[]]$Assets = @(),
    [string]$AssetList = "",
    [switch]$Existing,
    [switch]$SkipCleanup,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($Tag)) { $Tag = "v$Version" }
if ([string]::IsNullOrWhiteSpace($Name)) { $Name = "GlassDeck $Version" }

# ---- 取令牌 ----
$sig = @'
using System;
using System.Runtime.InteropServices;
public class GdCred {
  [StructLayout(LayoutKind.Sequential)] public struct CREDENTIAL { public int Flags; public int Type; public IntPtr TargetName; public IntPtr Comment; public long LastWritten; public int CredentialBlobSize; public IntPtr CredentialBlob; public int Persist; public int AttributeCount; public IntPtr Attributes; public IntPtr TargetAlias; public IntPtr UserName; }
  [DllImport("advapi32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern bool CredRead(string target, int type, int flags, out IntPtr cred);
  [DllImport("advapi32.dll")] public static extern void CredFree(IntPtr cred);
}
'@
Add-Type -TypeDefinition $sig
$ptr = [IntPtr]::Zero
if (-not [GdCred]::CredRead("GitHub - https://api.github.com/zg-qc", 1, 0, [ref]$ptr)) { throw "读不到 GitHub Desktop 保存的凭据" }
$cred = [Runtime.InteropServices.Marshal]::PtrToStructure($ptr, [type][GdCred+CREDENTIAL])
$bytes = New-Object byte[] $cred.CredentialBlobSize
[Runtime.InteropServices.Marshal]::Copy($cred.CredentialBlob, $bytes, 0, $cred.CredentialBlobSize)
[GdCred]::CredFree($ptr)
$txt = [Text.Encoding]::UTF8.GetString($bytes)
if ($txt.TrimStart().StartsWith("{")) { $tok = ($txt | ConvertFrom-Json).accessToken } else { $tok = $txt.Trim() }

# ---- 组装 release 请求 ----
$body = ""
if ($BodyFile -and (Test-Path $BodyFile)) { $body = [IO.File]::ReadAllText($BodyFile, [Text.Encoding]::UTF8) }
$req = [ordered]@{
    tag_name         = $Tag
    target_commitish = "main"
    name             = $Name
    body             = $body
    draft            = $false
    prerelease       = $false
}
$jsonPath = Join-Path $env:TEMP ("gd-rel-" + $Version + ".json")
[IO.File]::WriteAllText($jsonPath, ($req | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding $false))

$hdr = @("-H", "Authorization: Bearer $tok", "-H", "User-Agent: GlassDeck-release", "-H", "Accept: application/vnd.github+json")
$url = "https://api.github.com/repos/$Repo/releases"

# DNS 被加速器改写时改走真实 IP 直连（和 replace-release-assets.ps1 同一套兜底）
$ApiArgs = @()
$UpArgs = @()
$probe = & curl.exe -s -o NUL -w '%{http_code}' --max-time 8 -H "Authorization: Bearer $tok" "https://api.github.com/rate_limit"
if ("$probe" -notmatch '^[12345]\d\d$') { $ApiArgs = @('--resolve', 'api.github.com:443:20.205.243.168') }
$probe2 = & curl.exe -s -o NUL -w '%{http_code}' --max-time 8 "https://uploads.github.com/"
if ("$probe2" -notmatch '^[1-5]\d\d$') { $UpArgs = @('--resolve', 'uploads.github.com:443:20.205.243.161') }
if ($ApiArgs.Count -gt 0) { Write-Host "api.github.com 直连 IP 兜底已启用" }

if ($DryRun) { Write-Host "DRY: POST $url  tag=$Tag name=$Name assets=$($Assets.Count)"; exit 0 }

$respPath = Join-Path $env:TEMP ("gd-rel-resp-" + $Version + ".json")
if ($Existing) {
    $code = & curl.exe -s @ApiArgs -o $respPath -w "%{http_code}" @hdr "https://api.github.com/repos/$Repo/releases/tags/$Tag"
    Write-Host "读取已有 Release：HTTP $code"
    if ($code -ne "200") { Write-Host ([IO.File]::ReadAllText($respPath, [Text.Encoding]::UTF8)); throw "找不到 Release $Tag" }
} else {
    $code = & curl.exe -s @ApiArgs -o $respPath -w "%{http_code}" @hdr -H "Content-Type: application/json; charset=utf-8" --data-binary "@$jsonPath" $url
    Write-Host "创建 Release：HTTP $code"
    if ($code -ne "201") { Write-Host ([IO.File]::ReadAllText($respPath, [Text.Encoding]::UTF8)); throw "创建 Release 失败" }
}

# ps1 默认按系统代码页读文件，GitHub 返回的是 UTF-8：不显式指定就会把中文说明读成乱码并中断解析
$rel = [IO.File]::ReadAllText($respPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
$uploadUrl = ($rel.upload_url -replace "\{.*\}", "")
Write-Host ("Release: " + $rel.html_url)

if ($AssetList -and (Test-Path -LiteralPath $AssetList)) {
    $Assets = @([IO.File]::ReadAllLines($AssetList, [Text.Encoding]::UTF8) | Where-Object { $_.Trim() } | ForEach-Object { $_.Trim() })
}

foreach ($a in $Assets) {
    if (-not (Test-Path -LiteralPath $a)) { throw "资产不存在：$a" }    $name = Split-Path -Leaf $a
    $u = $uploadUrl + "?name=" + [uri]::EscapeDataString($name)
    $code = & curl.exe -s @UpArgs -o NUL -w "%{http_code}" @hdr -H "Content-Type: application/octet-stream" --data-binary "@$a" $u
    Write-Host ("上传 $name ：HTTP $code（" + [math]::Round((Get-Item $a).Length / 1MB, 2) + " MB）")
    if ($code -ne "201") { throw "上传失败：$name" }
}

Write-Host "完成。下载地址：https://github.com/$Repo/releases/tag/$Tag"

# ---- 收尾：清掉旧版本 Release（只留刚发布的这一版） ----
# 更新器永远只读 latest，旧版本留着只会让仓库列表变乱，所以每次发版自动清理。
if (-not $SkipCleanup) {
    Write-Host "== 清理旧版本 Release =="
    $cleaner = Join-Path $PSScriptRoot "clean-releases.ps1"
    if (Test-Path $cleaner) {
        & $cleaner -Repo $Repo -Keep $Version
    } else {
        Write-Host "没找到 clean-releases.ps1，跳过清理" -ForegroundColor Yellow
    }
}
