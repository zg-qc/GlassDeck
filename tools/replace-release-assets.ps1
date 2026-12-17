# 把某个 Release 里同名资产先删掉再上传（覆盖发布用）
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Repo = "zg-qc/GlassDeck",
    [string]$Tag = "",
    [Parameter(Mandatory = $true)][string]$AssetList
)
$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($Tag)) { $Tag = "v$Version" }

$sig = @'
using System;
using System.Runtime.InteropServices;
public class GdCred2 {
  [StructLayout(LayoutKind.Sequential)] public struct CREDENTIAL { public int Flags; public int Type; public IntPtr TargetName; public IntPtr Comment; public long LastWritten; public int CredentialBlobSize; public IntPtr CredentialBlob; public int Persist; public int AttributeCount; public IntPtr Attributes; public IntPtr TargetAlias; public IntPtr UserName; }
  [DllImport("advapi32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern bool CredRead(string target, int type, int flags, out IntPtr cred);
  [DllImport("advapi32.dll")] public static extern void CredFree(IntPtr cred);
}
'@
Add-Type -TypeDefinition $sig
$ptr = [IntPtr]::Zero
if (-not [GdCred2]::CredRead("GitHub - https://api.github.com/zg-qc", 1, 0, [ref]$ptr)) { throw "读不到凭据" }
$cred = [Runtime.InteropServices.Marshal]::PtrToStructure($ptr, [type][GdCred2+CREDENTIAL])
$bytes = New-Object byte[] $cred.CredentialBlobSize
[Runtime.InteropServices.Marshal]::Copy($cred.CredentialBlob, $bytes, 0, $cred.CredentialBlobSize)
[GdCred2]::CredFree($ptr)
$txt = [Text.Encoding]::UTF8.GetString($bytes)
if ($txt.TrimStart().StartsWith("{")) { $tok = ($txt | ConvertFrom-Json).accessToken } else { $tok = $txt.Trim() }

$hdr = @("-H", "Authorization: Bearer $tok", "-H", "User-Agent: GlassDeck-release", "-H", "Accept: application/vnd.github+json")

# DNS 被加速器改写时改走真实 IP 直连（和程序里的 GitHubNet 一个思路）
$ApiArgs = @()
$UpArgs = @()
$probe = & curl.exe -s -o NUL -w '%{http_code}' --max-time 8 -H "Authorization: Bearer $tok" "https://api.github.com/rate_limit"
if ("$probe" -notmatch '^[12345]\d\d$') { $ApiArgs = @('--resolve', 'api.github.com:443:20.205.243.168') }
$probe2 = & curl.exe -s -o NUL -w '%{http_code}' --max-time 8 "https://uploads.github.com/"
if ("$probe2" -notmatch '^[1-5]\d\d$') { $UpArgs = @('--resolve', 'uploads.github.com:443:20.205.243.161') }

# 响应落盘后按 UTF-8 读：curl 走管道会被 ps1 按系统代码页解码，中文说明会乱码
$respPath = Join-Path $env:TEMP ("gd-rel-assets-" + $Version + ".json")
& curl.exe -s @ApiArgs -o $respPath @hdr "https://api.github.com/repos/$Repo/releases/tags/$Tag"
$rel = [IO.File]::ReadAllText($respPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
if (-not $rel.id) { throw "找不到 Release $Tag" }
$uploadUrl = ($rel.upload_url -replace "\{.*\}", "")
Write-Host ("Release #" + $rel.id + " " + $rel.html_url)

$names = @([IO.File]::ReadAllLines($AssetList, [Text.Encoding]::UTF8) | Where-Object { $_.Trim() } | ForEach-Object { $_.Trim() })
foreach ($n in $names) {
    $old = $rel.assets | Where-Object { $_.name -eq (Split-Path -Leaf $n) }
    foreach ($o in @($old)) {
        if (-not $o) { continue }
        $c = & curl.exe -s -o NUL -w "%{http_code}" @ApiArgs @hdr -X DELETE "https://api.github.com/repos/$Repo/releases/assets/$($o.id)"
        Write-Host ("删除旧资产 " + $o.name + "：HTTP " + $c)
    }
}
foreach ($a in $names) {
    if (-not (Test-Path -LiteralPath $a)) { throw "资产不存在：$a" }
    $name = Split-Path -Leaf $a
    $u = $uploadUrl + "?name=" + [uri]::EscapeDataString($name)
    $c = & curl.exe -s -o NUL -w "%{http_code}" @UpArgs @hdr -H "Content-Type: application/octet-stream" --data-binary "@$a" $u
    Write-Host ("上传 " + $name + "：HTTP " + $c)
    if ($c -ne "201") { throw "上传失败：$name" }
}
Write-Host "完成"
