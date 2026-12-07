# 清理 GitHub 上的旧 Release（默认只保留最新一版，连标签一起删）
# 用法：
#   pwsh -File tools\clean-releases.ps1                      # 只保留最新一版
#   pwsh -File tools\clean-releases.ps1 -Keep 1.0.9          # 指定保留 1.0.9
#   pwsh -File tools\clean-releases.ps1 -KeepCount 2         # 保留最新两版
#   pwsh -File tools\clean-releases.ps1 -DryRun              # 只看会删哪些，不动手
# 说明：删 Release 不会删 tag，所以这里顺手把对应的 git tag 也删掉，仓库里不留孤儿标签。
param(
    [string]$Repo = "zg-qc/GlassDeck",
    [string]$Keep = "",
    [int]$KeepCount = 1,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
if ($KeepCount -lt 1) { $KeepCount = 1 }

# ---------------- 取令牌（GitHub Desktop 凭据，不落盘） ----------------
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

function Read-Cred([string]$target, [bool]$asJson) {
    $ptr = [IntPtr]::Zero
    if (-not [GdCred2]::CredRead($target, 1, 0, [ref]$ptr)) { return $null }
    $cred = [Runtime.InteropServices.Marshal]::PtrToStructure($ptr, [type][GdCred2+CREDENTIAL])
    $bytes = New-Object byte[] $cred.CredentialBlobSize
    [Runtime.InteropServices.Marshal]::Copy($cred.CredentialBlob, $bytes, 0, $cred.CredentialBlobSize)
    [GdCred2]::CredFree($ptr)
    if ($asJson) {
        $txt = [Text.Encoding]::UTF8.GetString($bytes)
        if ($txt.TrimStart().StartsWith("{")) { return ($txt | ConvertFrom-Json).accessToken }
        return $txt.Trim()
    }
    return ([Text.Encoding]::Unicode.GetString($bytes)).Trim()
}

$tok = Read-Cred 'git:https://github.com' $false
if ([string]::IsNullOrWhiteSpace($tok)) { $tok = Read-Cred "GitHub - https://api.github.com/zg-qc" $true }
if ([string]::IsNullOrWhiteSpace($tok)) { throw "读不到 GitHub 凭据（请在 GitHub Desktop 登录一次）" }

# ---------------- 连接参数：DNS 被改写时改走真实 IP ----------------
$ApiArgs = @()
$probe = & curl.exe -s -o NUL -w '%{http_code}' --max-time 8 -H "Authorization: Bearer $tok" "https://api.github.com/rate_limit"
if ("$probe" -notmatch '^[12345]\d\d$') {
    $ApiArgs = @('--resolve', 'api.github.com:443:20.205.243.168')
    Write-Host "DNS 走不通，改用真实 IP 直连 api.github.com"
}

function Api([string]$method, [string]$path, [string]$outFile) {
    $hdr = @("-H", "Authorization: Bearer $tok", "-H", "User-Agent: GlassDeck-cleanup", "-H", "Accept: application/vnd.github+json")
    $code = & curl.exe -s -o $outFile -w '%{http_code}' @ApiArgs @hdr -X $method "https://api.github.com$path"
    return "$code"
}

# ---------------- 列出所有 Release ----------------
$tmp = Join-Path $env:TEMP "gd-releases.json"
$code = Api 'GET' "/repos/$Repo/releases?per_page=100" $tmp
if ($code -notmatch '^2\d\d$') { throw "列 Release 失败：HTTP $code $(Get-Content $tmp -Raw)" }
$list = Get-Content $tmp -Raw -Encoding UTF8 | ConvertFrom-Json

function VerKey($tag) {
    $t = "$tag" -replace '^v', ''
    $parts = $t.Split('.')
    $nums = @()
    foreach ($p in $parts) { $n = 0; if ([int]::TryParse(($p -replace '\D', ''), [ref]$n)) { $nums += $n } else { $nums += 0 } }
    while ($nums.Count -lt 3) { $nums += 0 }
    return ($nums[0] * 1000000 + $nums[1] * 1000 + $nums[2])
}

$sorted = $list | Sort-Object { VerKey $_.tag_name } -Descending
$keepSet = @()
if (-not [string]::IsNullOrWhiteSpace($Keep)) {
    $wanted = ($Keep -replace '^v', '')
    $keepSet = @($sorted | Where-Object { ("$($_.tag_name)" -replace '^v', '') -eq $wanted })
    if ($keepSet.Count -eq 0) { throw "线上找不到 Release v$wanted，先确认已经发布成功" }
} else {
    $keepSet = @($sorted | Select-Object -First $KeepCount)
}

$keepTags = @($keepSet | ForEach-Object { $_.tag_name })
Write-Host ("保留：" + ($keepTags -join '、'))

$toDelete = @($sorted | Where-Object { $keepTags -notcontains $_.tag_name })
if ($toDelete.Count -eq 0) { Write-Host "没有需要清理的旧版本。"; exit 0 }

foreach ($rel in $toDelete) {
    $tag = $rel.tag_name
    if ($DryRun) { Write-Host "[DRY] 会删除 Release $tag（id $($rel.id)）及其标签"; continue }

    $code = Api 'DELETE' "/repos/$Repo/releases/$($rel.id)" (Join-Path $env:TEMP "gd-del.json")
    Write-Host ("删除 Release {0}（id {1}）：HTTP {2}" -f $tag, $rel.id, $code)

    $refPath = "/repos/$Repo/git/refs/tags/$tag"
    $code2 = Api 'DELETE' $refPath (Join-Path $env:TEMP "gd-deltag.json")
    Write-Host ("删除标签 {0}：HTTP {1}" -f $tag, $code2)
}

Write-Host "清理完成。"