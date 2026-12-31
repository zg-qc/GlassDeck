# 用 GitHub API 发版：提交源码 → 建 Release → 上传资产 → 清理旧版本
# 用法：pwsh -File tools\release-api.ps1 -Version 1.1.8 -Token <pat> -Root D:\GlassDeck117
#      可选 -SkipSource（不提交源码）、-SkipRelease（只提交源码）、-SkipCleanup（保留旧 Release）
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Token,
    [string]$Root = "D:\GlassDeck117",
    [string]$Repo = "zg-qc/GlassDeck",
    [string]$Tag = "",
    [string]$BodyFile = "",
    [switch]$SkipSource,
    [switch]$SkipRelease,
    [switch]$SkipCleanup
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($Tag)) { $Tag = "v$Version" }
$dist = Join-Path $Root "dist"
if ([string]::IsNullOrWhiteSpace($BodyFile)) { $BodyFile = Join-Path $Root "cache\notes-$Version.md" }

$Hdr = @("-H", "Authorization: Bearer $Token", "-H", "User-Agent: GlassDeck-release", "-H", "Accept: application/vnd.github+json")

# ---- 连通性：本机 DNS 会把 github 域名指到 127.0.0.1，探不通就改走真实 IP ----
$ApiArgs = @()
$UpArgs = @()
$probe = & curl.exe -s -o NUL -w '%{http_code}' --max-time 8 $Hdr "https://api.github.com/rate_limit" 2>$null
if ("$probe" -notmatch '^[12345]\d\d$') { $ApiArgs = @('--resolve', 'api.github.com:443:20.205.243.168') }
$probe2 = & curl.exe -s -o NUL -w '%{http_code}' --max-time 8 "https://uploads.github.com/" 2>$null
# uploads 走哪个边缘节点差别很大：实测只有 20.205.243.161 能真正上传成功，其余返回 404/301，
# 所以上传时按候选顺序逐个试，拿到 201 为止
$UpIps = @("20.205.243.161", "140.82.112.6", "140.82.113.6", "140.82.114.6", "20.205.243.166")
if ("$probe2" -notmatch '^[1-5]\d\d$') { $UpArgs = @('--resolve', "uploads.github.com:443:$($UpIps[0])") }
if ($ApiArgs.Count -gt 0) { Write-Host "api.github.com 走真实 IP 直连" }
if ($UpArgs.Count -gt 0) { Write-Host "uploads.github.com 走真实 IP 直连" }

function Api([string]$Method, [string]$Path, [string]$JsonFile = "", [string]$OutFile = "") {
    $url = "https://api.github.com$Path"
    if ([string]::IsNullOrWhiteSpace($OutFile)) { $OutFile = Join-Path $env:TEMP ("gdapi-" + [guid]::NewGuid().ToString("N") + ".json") }
    $a = @("curl.exe", "-s", "-o", $OutFile, "-w", "%{http_code}", "-X", $Method) + $ApiArgs + $Hdr
    if (-not [string]::IsNullOrWhiteSpace($JsonFile)) {
        $a += @("-H", "Content-Type: application/json; charset=utf-8", "--data-binary", "@$JsonFile")
    }
    $a += $url
    $exe = $a[0]
    $argv = @($a[1..($a.Count - 1)])
    $code = & $exe @argv
    $text = ""
    if (Test-Path $OutFile) { $text = [IO.File]::ReadAllText($OutFile, [Text.Encoding]::UTF8) }
    return [pscustomobject]@{ Code = "$code"; Text = $text; File = $OutFile }
}

function WriteJson([string]$Path, $Obj) {
    [IO.File]::WriteAllText($Path, ($Obj | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding $false))
}

# ---- 0. 令牌自检 ----
$me = Api "GET" "/user"
if ($me.Code -ne "200") { throw "令牌无效或网络不通：HTTP $($me.Code) $($me.Text)" }
Write-Host ("登录身份：" + ($me.Text | ConvertFrom-Json).login)

# ---- 1. 源码：一次提交全部改动 ----
if (-not $SkipSource) {
    $files = @(
        "src/GlassDeck.App/GlassDeck.App.csproj",
        "src/GlassDeck.App/Interop/Native.cs",
        "src/GlassDeck.App/Core/ShellWorkArea.cs",
        "src/GlassDeck.App/Core/TaskbarGuard.cs",
        "src/GlassDeck.App/Core/FullscreenKeeper.cs",
        "src/GlassDeck.App/Core/UiMetrics.cs",
        "src/GlassDeck.App/Host/ScreenCenter.cs",
        "src/GlassDeck.App/Host/LauncherWindow.xaml.cs",
        "src/GlassDeck.App/Host/SettingsWindow.xaml.cs",
        "tools/make-release.ps1",
        "tools/release-api.ps1"
    )

    $ref = Api "GET" "/repos/$Repo/git/ref/heads/main"
    if ($ref.Code -ne "200") { throw "读 main 分支失败：HTTP $($ref.Code) $($ref.Text)" }
    $baseCommit = ($ref.Text | ConvertFrom-Json).object.sha
    $cm = Api "GET" "/repos/$Repo/git/commits/$baseCommit"
    $baseTree = ($cm.Text | ConvertFrom-Json).tree.sha
    Write-Host "main 当前 commit=$($baseCommit.Substring(0,7)) tree=$($baseTree.Substring(0,7))"

    $entries = @()
    foreach ($rel in $files) {
        $p = Join-Path $Root ($rel -replace '/', '\')
        if (-not (Test-Path $p)) { throw "源码文件缺失：$p" }
        $b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($p))
        $jf = Join-Path $env:TEMP ("gdblob-" + [guid]::NewGuid().ToString("N") + ".json")
        WriteJson $jf ([ordered]@{ content = $b64; encoding = "base64" })
        $r = Api "POST" "/repos/$Repo/git/blobs" $jf
        if ($r.Code -ne "201") { throw "建 blob 失败（$rel）：HTTP $($r.Code) $($r.Text)" }
        $sha = ($r.Text | ConvertFrom-Json).sha
        $entries += [ordered]@{ path = $rel; mode = "100644"; type = "blob"; sha = $sha }
        Write-Host "  blob $rel -> $($sha.Substring(0,7))"
    }

    $treeFile = Join-Path $env:TEMP ("gdtree-" + [guid]::NewGuid().ToString("N") + ".json")
    WriteJson $treeFile ([ordered]@{ base_tree = $baseTree; tree = $entries })
    $tr = Api "POST" "/repos/$Repo/git/trees" $treeFile
    if ($tr.Code -ne "201") { throw "建 tree 失败：HTTP $($tr.Code) $($tr.Text)" }
    $newTree = ($tr.Text | ConvertFrom-Json).sha

    $commitFile = Join-Path $env:TEMP ("gdcommit-" + [guid]::NewGuid().ToString("N") + ".json")
    WriteJson $commitFile ([ordered]@{
        message = "锁屏解锁后把没铺满整屏的最大化窗口撑回整屏（$Version）"
        tree    = $newTree
        parents = @($baseCommit)
    })
    $cr = Api "POST" "/repos/$Repo/git/commits" $commitFile
    if ($cr.Code -ne "201") { throw "建 commit 失败：HTTP $($cr.Code) $($cr.Text)" }
    $newCommit = ($cr.Text | ConvertFrom-Json).sha

    $patchFile = Join-Path $env:TEMP ("gdref-" + [guid]::NewGuid().ToString("N") + ".json")
    WriteJson $patchFile ([ordered]@{ sha = $newCommit; force = $false })
    $ur = Api "PATCH" "/repos/$Repo/git/refs/heads/main" $patchFile
    if ($ur.Code -ne "200") { throw "更新 main 失败：HTTP $($ur.Code) $($ur.Text)" }
    Write-Host "源码已提交：main -> $($newCommit.Substring(0,7))"
}

# ---- 2. 建 Release ----
if (-not $SkipRelease) {
    $body = ""
    if (Test-Path -LiteralPath $BodyFile) { $body = [IO.File]::ReadAllText($BodyFile, [Text.Encoding]::UTF8) }
    $relFile = Join-Path $env:TEMP ("gdrel-" + $Version + ".json")
    WriteJson $relFile ([ordered]@{
        tag_name         = $Tag
        target_commitish = "main"
        name             = "GlassDeck $Version"
        body             = $body
        draft            = $false
        prerelease       = $false
    })

    $exist = Api "GET" "/repos/$Repo/releases/tags/$Tag"
    if ($exist.Code -eq "200") {
        Write-Host "Release $Tag 已存在，改为复用并覆盖资产"
        $relText = $exist.Text
    } else {
        $made = Api "POST" "/repos/$Repo/releases" $relFile
        if ($made.Code -ne "201") { throw "建 Release 失败：HTTP $($made.Code) $($made.Text)" }
        $relText = $made.Text
    }
    $rel = $relText | ConvertFrom-Json
    Write-Host ("Release: " + $rel.html_url)
    $uploadUrl = ($rel.upload_url -replace "\{.*\}", "")

    # 同名资产先删掉，支持同版本重发
    $assetsNow = Api "GET" "/repos/$Repo/releases/$($rel.id)/assets?per_page=100"
    $old = @()
    if ($assetsNow.Code -eq "200") { $old = @(($assetsNow.Text | ConvertFrom-Json)) }
    foreach ($oa in $old) { $null = Api "DELETE" "/repos/$Repo/releases/assets/$($oa.id)"; Write-Host "  清掉旧资产 $($oa.name)" }

    $assets = @(
        (Join-Path $dist "GlassDeck-$Version.zip"),
        (Join-Path $dist "GlassDeck-Setup-$Version.exe"),
        (Join-Path $dist "update.json"),
        (Join-Path $dist "SHA256SUMS.txt"),
        (Join-Path $dist "README.txt"),
        (Join-Path $dist "LICENSE.txt")
    ) | Where-Object { Test-Path -LiteralPath $_ }
    foreach ($a in $assets) {
        if (-not (Test-Path -LiteralPath $a)) { throw "资产不存在：$a" }
        $name = Split-Path -Leaf $a
        $u = $uploadUrl + "?name=" + [uri]::EscapeDataString($name)
        $code = ""
        foreach ($ip in $UpIps) {
            $args2 = @("curl.exe", "-s", "-o", "NUL", "-w", "%{http_code}", "--resolve", "uploads.github.com:443:$ip") + $Hdr + @("-H", "Content-Type: application/octet-stream", "--data-binary", "@$a", $u)
            $exe2 = $args2[0]
            $argv2 = @($args2[1..($args2.Count - 1)])
            $code = & $exe2 @argv2
            if ("$code" -eq "201") { break }
        }
        Write-Host ("上传 $name ：HTTP $code（" + [math]::Round((Get-Item $a).Length / 1MB, 2) + " MB）")
        if ("$code" -ne "201") { throw "上传失败：$name HTTP $code" }
    }

    # ---- 3. 只留最新一个 Release ----
    if (-not $SkipCleanup) {
        $all = Api "GET" "/repos/$Repo/releases?per_page=100"
        if ($all.Code -eq "200") {
            foreach ($r in @(($all.Text | ConvertFrom-Json))) {
                if ($r.tag_name -eq $Tag) { continue }
                $d = Api "DELETE" "/repos/$Repo/releases/$($r.id)"
                Write-Host ("删除旧 Release " + $r.tag_name + " ：HTTP " + $d.Code)
                $d2 = Api "DELETE" "/repos/$Repo/git/refs/tags/$($r.tag_name)"
                Write-Host ("删除旧标签 " + $r.tag_name + " ：HTTP " + $d2.Code)
            }
        }
    }
}

Write-Host "完成。"
