# Upload the packaged stable zip to GitHub Releases (the project's cloud attachment area).
# Previous behaviour kept: token comes from env GITHUB_TOKEN/GH_TOKEN, else git credential manager.
# Usage (from repo root):
#   .\tools\release-upload.ps1 -Version 20260917 [-Name "WkAccess v20260917 稳定版"] [-Body "notes"] [-Proxy http://127.0.0.1:7890]
#   中文标题/正文请走文件（推荐）：-NameFile <utf8.txt> -BodyFile <utf8.txt>
#   同一个版本号要重发（2026-10-04 加，例如包内文档改了、zip 重打过）：加 -Replace，
#   脚本先删掉该 tag 上的旧 release（连同它的附件），再按同一流程重建——tag 本身不动，
#   所以下载链接不变。不写 -Replace 就直接新建，撞上已有 release 会被 GitHub 拒（422）。
#   除 zip 外还想单独挂别的文件（2026-10-04 加，玩家不用下整包就能看）：
#   -ExtraFile 'release\操作键位说明.txt=WkAccess-keybindings.txt'
#   ★ 远端名只能纯 ASCII（GitHub 会把中文名悄悄改成 default.txt），所以写法是 '本地路径=远端名'；
#     不给 '=远端名' 就用本地文件名，本地名是中文会直接报错。
# Prereq: tag v<Version> pushed (release is created on that tag), zip built by tools\package-stable.ps1.
param(
    [Parameter(Mandatory=$true)][string]$Version,
    [string]$Name = '',
    [string]$Body = '',
    [string]$NameFile = '',
    [string]$BodyFile = '',
    [string]$Proxy = '',
    [string[]]$ExtraFile = @(),
    [switch]$Replace
)
$ErrorActionPreference = 'Stop'

# 2026-09-23：中文标题/正文建议走文件（-NameFile / -BodyFile），本脚本按 UTF-8 读。
# 预防性措施：PowerShell 5.1 的 Get-Content 默认按系统 ANSI(GBK) 解码 UTF-8 文件，
# 万一把这种被误解码的字符串再传上去，GitHub 上就会显示成"绋冲畾鐗?"这类乱码。
# （复核结论：附件区现有 4 条 release 的正文都是好的，脚本本身没这个 bug，这条只是防患。）
if ($NameFile) { $Name = [System.IO.File]::ReadAllText((Resolve-Path $NameFile).Path, [System.Text.Encoding]::UTF8) }
if ($BodyFile) { $Body = [System.IO.File]::ReadAllText((Resolve-Path $BodyFile).Path, [System.Text.Encoding]::UTF8) }

$tag = 'v' + $Version
$zipPath = Join-Path $PSScriptRoot ('..\release\WkAccess-deploy-' + $Version + '-stable.zip')
$zipPath = (Resolve-Path $zipPath).Path
$file = Get-Item $zipPath
if (-not $Name) { $Name = 'WkAccess ' + $tag }
if (-not $Body) { $Body = 'WkAccess ' + $tag + ' stable. See the txt files inside the zip.' }

# 1) token: env GITHUB_TOKEN/GH_TOKEN -> git credential manager
$token = if ($env:GITHUB_TOKEN) { $env:GITHUB_TOKEN } elseif ($env:GH_TOKEN) { $env:GH_TOKEN } else { '' }
if (-not $token) {
    $inFile = Join-Path $env:TEMP 'ghcred_in.txt'
    'protocol=https','host=github.com','' | Set-Content -Path $inFile -Encoding ASCII
    $env:GIT_TERMINAL_PROMPT = '0'
    $env:GCM_INTERACTIVE = 'Never'
    $credText = cmd /c "git credential fill < `"$inFile`"" 2>&1 | Out-String
    foreach ($line in ($credText -split "`r?`n")) {
        if ($line -like 'password=*') { $token = $line.Substring(9).Trim() }
    }
}
if (-not $token) { Write-Output 'NO_TOKEN'; exit 2 }
Write-Output ('TOKEN_LEN=' + $token.Length)

$extra = @{}
if ($Proxy) { $extra['Proxy'] = $Proxy }
$h = @{ Authorization = 'token ' + $token; Accept = 'application/vnd.github+json' }

# 1.5) -Replace：同一版本号重发。先撤掉旧 release（含附件）再重建 —— 删 release 不会删 tag，
#      所以 https://github.com/.../releases/tag/v<Version> 这个链接和 zip 下载地址都不变。
#      2026-10-04 用途：v26.10.4 发出去几分钟后玩家发现包内「操作键位说明.txt」少补了几个字，
#      包重打后要覆盖同一个版本，而不是发一个 26.10.4.1 让玩家猜该下哪个。
$api = 'https://api.github.com/repos/wuyu890chat/wukong.mod'
if ($Replace) {
    $old = $null
    try { $old = Invoke-RestMethod -Uri ($api + '/releases/tags/' + $tag) -Method Get -Headers $h -TimeoutSec 60 @extra }
    catch { $old = $null }
    if ($old) {
        Write-Output ('REPLACING release id=' + $old.id + '（附件 ' + $old.assets.Count + ' 个，下载数 ' +
                      (($old.assets | ForEach-Object { $_.download_count }) -join ',') + '）')
        foreach ($a in $old.assets) {
            Invoke-RestMethod -Uri ($api + '/releases/assets/' + $a.id) -Method Delete -Headers $h -TimeoutSec 60 @extra | Out-Null
            Write-Output ('  DELETED asset ' + $a.name)
        }
        Invoke-RestMethod -Uri ($api + '/releases/' + $old.id) -Method Delete -Headers $h -TimeoutSec 60 @extra | Out-Null
        Write-Output '  DELETED old release（tag 保留）'
    } else {
        Write-Output 'REPLACE: 该 tag 上没有旧 release，按新建处理'
    }
}

# 2) create the release on the existing tag
# NOTE: PowerShell 5.1 encodes a string Body as ASCII -> Chinese turns into "?".
# Always send the JSON as UTF-8 bytes with an explicit charset (2026-09-17 fix).
$payload = @{ tag_name = $tag; name = $Name; body = $Body; draft = $false; prerelease = $false } | ConvertTo-Json
$payloadBytes = [System.Text.Encoding]::UTF8.GetBytes($payload)
$r = Invoke-RestMethod -Uri 'https://api.github.com/repos/wuyu890chat/wukong.mod/releases' -Method Post -Headers $h `
     -ContentType 'application/json; charset=utf-8' -Body $payloadBytes @extra -TimeoutSec 60
Write-Output ('RELEASE_ID=' + $r.id)
Write-Output ('HTML=' + $r.html_url)

# 3) upload the zip attachment
$url = 'https://uploads.github.com/repos/wuyu890chat/wukong.mod/releases/' + $r.id + '/assets?name=' + $file.Name
$bytes = [System.IO.File]::ReadAllBytes($file.FullName)
$uh = @{ Authorization = 'token ' + $token; Accept = 'application/vnd.github+json'; 'Content-Type' = 'application/zip' }
$asset = Invoke-RestMethod -Uri $url -Method Post -Headers $uh -Body $bytes @extra -TimeoutSec 300
Write-Output ('ASSET=' + $asset.name + ' size=' + $asset.size + ' url=' + $asset.browser_download_url)

# 4) 额外附件（2026-10-04 加）：zip 之外的零散文件单独挂一份，玩家不下载整包也能看。
#    用途：包内「操作键位说明.txt」在附件区也挂一份，键位随时查。
#    ★ 实测坑（2026-10-04）：GitHub 的资产名**不收非 ASCII**。中文名传上去不会报错，
#      但会被它悄悄改成 default.txt（?name= 和事后 PATCH 两条路都这样），玩家看到的附件名
#      就废了。所以这里要求远端名必须是纯 ASCII，非 ASCII 直接 throw —— 宁可上传失败，
#      也不要挂一个叫 default.txt 的东西让人猜。写法：'本地路径=远端ASCII名'。
foreach ($x in $ExtraFile) {
    $parts  = $x -split '=', 2
    $xf     = Get-Item ((Resolve-Path $parts[0]).Path)
    $remote = if ($parts.Count -gt 1 -and $parts[1]) { $parts[1].Trim() } else { $xf.Name }
    if ($remote -notmatch '^[\x20-\x7E]+$') {
        throw ("附件远端名必须是纯 ASCII，'$remote' 不行。GitHub 会把非 ASCII 名改成 default.txt；" +
               "请写成：-ExtraFile '<本地路径>=WkAccess-keybindings.txt'")
    }
    $ct   = if ($xf.Extension -ieq '.txt') { 'text/plain; charset=utf-8' } else { 'application/octet-stream' }
    $xurl = 'https://uploads.github.com/repos/wuyu890chat/wukong.mod/releases/' + $r.id + '/assets?name=' + $remote
    $xb   = [System.IO.File]::ReadAllBytes($xf.FullName)
    $xh   = @{ Authorization = 'token ' + $token; Accept = 'application/vnd.github+json'; 'Content-Type' = $ct }
    $xa   = Invoke-RestMethod -Uri $xurl -Method Post -Headers $xh -Body $xb @extra -TimeoutSec 300
    if ($xa.name -ne $remote) {
        Write-Output ('  [!] 附件名被 GitHub 改成了 ' + $xa.name + '（请求的是 ' + $remote + '）')
    }
    Write-Output ('EXTRA=' + $xa.name + ' size=' + $xa.size + ' url=' + $xa.browser_download_url)
}
