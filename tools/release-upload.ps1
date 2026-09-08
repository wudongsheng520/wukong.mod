$ErrorActionPreference = 'Stop'
$proxy = 'http://127.0.0.1:7890'
# 1) token 来源：环境变量 GITHUB_TOKEN/GH_TOKEN → git 凭据管理器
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
# 2) 建 release（tag v20260908 已推送）
$bodyLines = @(
    '黑神话悟空 无障碍补丁 WkAccess v20260908 稳定版。',
    '安装说明与更新日志见压缩包内 txt。',
    '对比 v20260901：导航走偏判定重做（沿路投影）、内置实测路线优先、',
    '小西天站点按实测重排、第4-6章剧情站点上线、跨图站自动改导备用入口、',
    '界面与战斗播报一批修复；打包补全导航叮声。'
)
$body = @{ tag_name = 'v20260908'; name = 'WkAccess v20260908 稳定版'; body = ($bodyLines -join "`n") } | ConvertTo-Json
$h = @{ Authorization = 'token ' + $token; Accept = 'application/vnd.github+json' }
$r = Invoke-RestMethod -Uri 'https://api.github.com/repos/wuyu890chat/wukong.mod/releases' -Method Post -Headers $h -Body $body -Proxy $proxy -TimeoutSec 60
Write-Output ('RELEASE_ID=' + $r.id)
# 3) 上传 zip 附件
$zip = 'E:\mod\wukong.mod\release\WkAccess-deploy-20260908-stable.zip'
$file = Get-Item $zip
$url = 'https://uploads.github.com/repos/wuyu890chat/wukong.mod/releases/' + $r.id + '/assets?name=' + $file.Name
$bytes = [System.IO.File]::ReadAllBytes($file.FullName)
$uh = @{ Authorization = 'token ' + $token; Accept = 'application/vnd.github+json'; 'Content-Type' = 'application/zip' }
$asset = Invoke-RestMethod -Uri $url -Method Post -Headers $uh -Body $bytes -Proxy $proxy -TimeoutSec 300
Write-Output ('ASSET=' + $asset.name + ' size=' + $asset.size)
