# make-index.ps1 —— 把 SoundInv 的原始路径清单整理成"事件名 + 分类"的可查表。
#
# 用法（PowerShell 执行策略受限时用 powershell.exe -ExecutionPolicy Bypass -File）：
#   pwsh tools/soundinv/make-index.ps1 -PathsFile <SoundInv 产出的 pak-audio-paths.txt> -OutDir docs/audio
# 可选：
#   -GameDllDir <游戏 C# 程序集目录>   扫描 DLL 里的 EVT_ 字面量，补进表里
#   -AkEventDump  <FUStAkEventMarkerDesc.data 的 protobuf 文本转储>  产出语音事件表
#
# 分类从哪来：pak 里每个事件都有资产 `Audio/SFX/<分类>/<事件名>.uasset`，
# 目录就是用途（Enemy/GYCY/YanJianXi = 广谋·阎王膝）。只有声音包没有资产的事件，
# 分类留空——那些是原生侧/数据侧直接发的事件。
param(
    [Parameter(Mandatory = $true)][string]$PathsFile,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$GameDllDir,
    [string]$AkEventDump
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $PathsFile)) { throw "找不到路径清单: $PathsFile" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)

$audio = Get-Content $PathsFile
Write-Host ("读入路径: " + $audio.Count)

# ---- 1) 事件资产：名字 -> 分类目录 ----
$cat = @{}
foreach ($p in $audio) {
    if ($p -notlike '*/Audio/SFX/*.uasset') { continue }
    $name = [IO.Path]::GetFileNameWithoutExtension($p)
    if ([string]::IsNullOrWhiteSpace($name)) { continue }
    $rel = $p -replace '.*?/Audio/SFX/', ''
    $dir = $rel -replace '/[^/]+$', ''
    if (-not $cat.ContainsKey($name)) { $cat[$name] = $dir }
}
Write-Host ("事件资产（有分类）: " + $cat.Count)

# ---- 2) 独立声音包：名字集合 ----
$bank = @{}
foreach ($p in $audio) {
    if ($p -notlike '*/Audio/SoundBank/Event/*.bnk') { continue }
    $bank[[IO.Path]::GetFileNameWithoutExtension($p)] = $true
}
Write-Host ("独立声音包: " + $bank.Count)

# ---- 3) 可选：C# 程序集里的字面量 ----
$fromCode = @{}
if ($GameDllDir -and (Test-Path $GameDllDir)) {
    foreach ($dll in Get-ChildItem $GameDllDir -Filter *.dll) {
        # 这个库里 223 个全大写 EVT_* 是 LDAP 协议事件常量（EVT_DB_AUDIT 之类），不是游戏音效
        if ($dll.Name -eq 'Novell.Directory.Ldap.dll') { continue }
        $bytes = [IO.File]::ReadAllBytes($dll.FullName)
        foreach ($enc in @([Text.Encoding]::Unicode, [Text.Encoding]::ASCII)) {
            foreach ($m in [regex]::Matches($enc.GetString($bytes), 'EVT_[A-Za-z0-9_]{2,90}')) {
                $fromCode[$m.Value] = $true
            }
        }
    }
    Write-Host ("C# 字面量: " + $fromCode.Count)
}

# ---- 4) 总表 + 分类表 ----
$names = @($cat.Keys) + @($bank.Keys) + @($fromCode.Keys) | Sort-Object -Unique
[IO.File]::WriteAllLines((Join-Path $OutDir 'events-all.txt'), $names, $utf8)

# 带中文的 TSV 用 UTF-8 BOM 写：否则 Windows PowerShell / Excel 按 GBK 读会变乱码
$utf8bom = New-Object System.Text.UTF8Encoding($true)
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine("# 黑神话悟空 音效事件索引（TAB 分隔；# 开头为注释）")
[void]$sb.AppendLine("# 事件名`t分类（pak 内 Audio/SFX 的目录）`t独立声音包`t备注")
foreach ($n in $names) {
    $c = if ($cat.ContainsKey($n)) { $cat[$n] } else { '' }
    $own = if ($bank.ContainsKey($n)) { '是' } else { '否' }
    $note = ''
    if (-not $cat.ContainsKey($n) -and $fromCode.ContainsKey($n)) { $note = '仅C#字面量' }
    elseif (-not $cat.ContainsKey($n)) { $note = '仅声音包（原生/数据侧触发）' }
    [void]$sb.AppendLine("$n`t$c`t$own`t$note")
}
[IO.File]::WriteAllText((Join-Path $OutDir 'events-by-category.tsv'), $sb.ToString(), $utf8bom)
Write-Host ("总表: " + $names.Count + " 条")

# ---- 5) HUD / 提示音族（播报系统直接相关）----
$hud = $names | Where-Object {
    $_ -match 'hud_hint|hud_xintiao|hud_player|hud_attribute|hud_gamepad|hint_popup|hint_handbook|hint_gunshi|tutorial'
}
[IO.File]::WriteAllLines((Join-Path $OutDir 'events-hud-hints.txt'), @($hud), $utf8)
Write-Host ("HUD/提示族: " + @($hud).Count + " 条")

# ---- 6) 可选：语音事件表（FUStAkEventMarkerDesc protobuf 转储）----
if ($AkEventDump -and (Test-Path $AkEventDump)) {
    $txt = [IO.File]::ReadAllText($AkEventDump)
    $recs = [regex]::Matches($txt, '(?s)=== REC \d+ \(top f1, len \d+\) ===(.*?)(?==== REC |\z)')
    $rows = New-Object System.Collections.Generic.List[string]
    $evtNames = New-Object System.Collections.Generic.List[string]
    foreach ($r in $recs) {
        $body = $r.Groups[1].Value
        $m = [regex]::Match($body, 'f2 str="([^"]+)"')
        if (-not $m.Success) { continue }
        $evt = $m.Groups[1].Value
        # 一条记录里含中文/英文两条字幕轨，分开抽；同一条轨里 start/end 会重复，按序去重
        $iCn = $body.IndexOf('f1 str="Chinese"')
        $iEn = $body.IndexOf('f1 str="English"')
        $cn = ''
        $en = ''
        if ($iCn -ge 0 -and $iEn -gt $iCn) { $cn = $body.Substring($iCn, $iEn - $iCn) }
        elseif ($iCn -ge 0) { $cn = $body.Substring($iCn) }
        if ($iEn -ge 0) { $en = $body.Substring($iEn) }
        $cnIds = @([regex]::Matches($cn, 'f1 str="(\d+#(?:start|end))"') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
        $enIds = @([regex]::Matches($en, 'f1 str="(\d+#(?:start|end))"') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
        $evtNames.Add($evt)
        $rows.Add("$evt`t" + ($cnIds -join ',') + "`t" + ($enIds -join ','))
    }
    [IO.File]::WriteAllLines((Join-Path $OutDir 'voice-marker-events.txt'), @($evtNames | Sort-Object -Unique), $utf8)
    $hdr = @("# 语音/台词事件索引：事件名`t中文轨台词 id`t英文轨台词 id（id 去 loc-strings.json 查原文；原型式见 README）")
    [IO.File]::WriteAllLines((Join-Path $OutDir 'voice-markers.tsv'), ($hdr + $rows), $utf8bom)
    Write-Host ("语音事件: " + $evtNames.Count + " 条记录 / " + (@($evtNames | Sort-Object -Unique).Count) + " 个事件名")
}

Write-Host "完成 → $OutDir"
