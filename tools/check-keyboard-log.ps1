# 键盘键位日志核对（2026-10-03 键盘适配专用）
#
# 用途：用户报「按了 X 没反应」时，跑这一个脚本就能从 WkAccess.log 里看出三件事：
#   ①哪些键盘动作真的到了 mod（有 [键位] 行）；
#   ②哪些被守卫挡了、挡的理由是什么（[键位] … 忽略: …）；
#   ③哪些键从头到尾一次都没按过（对照键位表清单，一眼看出还有哪些没试）。
#
# 为什么用 FileStream 而不是 Get-Content：游戏进程正拿着这个文件（独占），
# 普通读取会报「正由另一进程使用」，必须显式带 FileShare.ReadWrite。
#
# 用法（在仓库根目录）：
#   pwsh -File tools\check-keyboard-log.ps1              # 看当前这份 WkAccess.log
#   pwsh -File tools\check-keyboard-log.ps1 -Which 1     # 看 WkAccess.log.1（上一次会话）
#   pwsh -File tools\check-keyboard-log.ps1 -Full        # 连每一条 [键位] 明细一起打

param(
    [string]$Path = "",
    [int]$Which = 0,
    [switch]$Full
)

$ErrorActionPreference = 'Continue'

if (-not $Path) {
    $Path = Join-Path $PSScriptRoot '..\GameDir\b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\WkAccess.log'
    if ($Which -gt 0) { $Path = "$Path.$Which" }
}
if (-not (Test-Path $Path)) { Write-Output "找不到日志: $Path"; exit 1 }

# 游戏可能正拿着文件（独占）→ 显式带 ReadWrite 共享
$fs = $null
try {
    $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    $sr = New-Object System.IO.StreamReader($fs)
    $text = $sr.ReadToEnd()
    $sr.Close()
} catch {
    Write-Output "读取失败: $($_.Exception.Message)"
    if ($fs) { $fs.Close() }
    exit 1
} finally {
    if ($fs) { $fs.Close() }
}

$lines = $text -split "`r?`n" | Where-Object { $_ -ne '' }
Write-Output "日志: $Path"
Write-Output "行数: $($lines.Count)"
$banner = $lines | Where-Object { $_ -match 'Session start' } | Select-Object -First 1
if ($banner) { Write-Output "会话: $banner" }

# ── ① 注册表那一行（键位有没有注册上）──
$reg = $lines | Where-Object { $_ -match '\[键位\] 已注册' } | Select-Object -Last 1
if ($reg) { Write-Output ""; Write-Output "注册表:"; Write-Output ("  " + ($reg -replace '^.*\[键位\] ', '')) }
else { Write-Output ""; Write-Output "注册表: 日志里没有「[键位] 已注册」这一行 —— 这一版 mod 还没装上新键盘键位" }

# ── ② [键位] 明细 ──
$keyLines = $lines | Where-Object { $_ -match '\[键位\] ' } | Where-Object { $_ -notmatch '\[键位\] 已注册' }
$fired = @{}
$blocked = @{}
foreach ($l in $keyLines) {
    $body = ($l -replace '^.*\[键位\] ', '')
    if ($body -match '忽略:\s*(.+)$') {
        $reason = ($body -replace '^.*忽略:\s*', '').Trim()
        if (-not $blocked.ContainsKey($reason)) { $blocked[$reason] = 0 }
        $blocked[$reason]++
    } else {
        $key = $body
        if (-not $fired.ContainsKey($key)) { $fired[$key] = 0 }
        $fired[$key]++
    }
}

Write-Output ""
Write-Output "── 键盘动作（到过 mod 的）──"
if ($fired.Count -eq 0) { Write-Output "  （一次都没有）" }
else { $fired.GetEnumerator() | Sort-Object Name | ForEach-Object { Write-Output ("  {0}  ×{1}" -f $_.Key, $_.Value) } }

Write-Output ""
Write-Output "── 被守卫挡下的 ──"
if ($blocked.Count -eq 0) { Write-Output "  （没有）" }
else { $blocked.GetEnumerator() | Sort-Object Name | ForEach-Object { Write-Output ("  {0}  ×{1}" -f $_.Key, $_.Value) } }

# ── ③ 扫描来源（手柄/键盘）──
Write-Output ""
Write-Output "── 扫描触发（手柄/键盘）──"
$scan = $lines | Where-Object { $_ -match '\[EnvScan\] .*扫描触发' }
if ($scan.Count -eq 0) { Write-Output "  （一次都没有）" }
else {
    $scan | Group-Object { ($_ -replace '^.*\[EnvScan\] ', '') } | Sort-Object Name | ForEach-Object {
        Write-Output ("  {0}  ×{1}" -f $_.Name, $_.Count)
    }
}

# ── ④ 本轮新功能的动作日志 ──
Write-Output ""
Write-Output "── 本轮新功能动作 ──"
$checks = [ordered]@{
    'J/K 鼠标注入'   = '\[鼠标键\] .*注入鼠标消息'
    'Alt+Enter 解锁' = '\[NavMenu\] Alt\+Enter 解锁全部'
    '报坐标执行'     = '\[键位\] 播报坐标:'
    '回车锁目标'     = '\[键位\] 回车 锁定刚扫到的目标'
    '回车锁建筑/交互'= '\[NavMenu\] 回车(锁定|解锁)(建筑|交互物)'
    'Shift+回车传送' = '\[NavMenu\] Shift\+回车 传送'
    # 锁怪这两句键盘/手柄共用：键盘那条前面还会有"[键位] 回车 锁定刚扫到的目标"，
    # 手柄长按那条**没有** [键位] 行（手柄触发行是 Debug，进不了日志文件）——
    # 所以"只有 [锁定] 行、没有 [键位] 行"= 手柄锁的。
    '锁怪-原生成功'  = '\[锁定\] 原生锁定成功'
    '锁怪-强行成功'  = '\[锁定\] 强行锁定成功'
    '锁怪-手柄补槽'  = '\[锁定\] 手柄路：'
    'Tab 重询执行'   = '\[键位\] Tab 主动重询路线: 执行'
    '焦点框打开'     = '\[焦点框\] .*键盘焦点外观已打开'
    # 三个来源都算：手柄双击后的"传送确认"、确认执行的"传送执行"、键盘 Shift+回车 的"键盘直传，免询问"
    '锁定点传送'     = '\[NavMenu\] 锁定点传送'
    # 棍式切换闸门（2026-10-04）：手柄左/上/右 非战斗要连按三下才切（当天先从"两下"改成"三下"：
    # 两下正好和 mod 非战斗双击的"传送询问"撞车）。
    # 「拦下」那一行=闸门在干活；「放行切棍式」=真的连按三下切成功了；「战斗中，放行」=打架里恢复短按即切。
    '棍式-拦下'      = '\[棍式闸门\] .*拦下'
    '棍式-放行切'    = '\[棍式闸门\] .*放行切棍式'
    '棍式-战斗放行'  = '\[棍式闸门\] .*战斗中，放行'
}
foreach ($k in $checks.Keys) {
    $n = ($lines | Where-Object { $_ -match $checks[$k] }).Count
    Write-Output ("  {0}: {1}" -f $k, $n)
}

# ── ⑤ 还没试过的键（对照键位表）──
$expected = [ordered]@{
    'O 交互物扫描'      = 'O 交互物扫描'
    'Shift+O 反向'      = 'Shift\+O'
    'U 建筑扫描'        = 'U 建筑扫描'
    'Shift+U 反向'      = 'Shift\+U'
    'I 怪物扫描'        = 'I 怪物扫描'
    'Shift+I 反向'      = 'Shift\+I'
    '\ 朝向'            = '锁定目标朝向'
    'G 血量'            = 'G 锁定目标血量'
    'H 自身状态'        = 'H 自身状态'
    '回车 锁定目标'     = '回车 锁定刚扫到的目标'
    'Shift+回车 传送'   = 'Shift\+回车 传送'
    'Alt+Enter 解锁全部'= 'Alt\+Enter 解锁全部'
    'Shift+\ 坐标'      = 'Shift\+\\ 播报坐标'
    'Alt+\ 信标'        = 'Alt\+\\ 声呐信标'
    'N 物品描述'        = 'N 朗读物品描述'
    'Tab 重询路线'      = 'Tab 主动重询路线'
    'L 属性菜单'        = 'L 披挂页属性菜单'
    'F2 剧情菜单'       = '\[键位\] F2 '
    '↑ 剧情菜单'        = '↑ 剧情菜单上一站'
    '↓ 剧情菜单'        = '↓ 剧情菜单下一站'
    '→ 剧情菜单传送'    = '→ 剧情菜单'
    '↑↓ 属性菜单'       = '属性菜单上(一|下)项'
    '←→ 传送确认选择'   = '传送确认选'
}
$never = @()
foreach ($k in $expected.Keys) {
    if (-not ($keyLines | Where-Object { $_ -match $expected[$k] })) { $never += $k }
}
Write-Output ""
Write-Output "── 还没按过的键 ──"
if ($never.Count -eq 0) { Write-Output "  （表里的键都按过了）" }
else { $never | ForEach-Object { Write-Output ("  " + $_) } }

if ($Full) {
    Write-Output ""
    Write-Output "── 明细（最近的 60 条 [键位]/[EnvScan]/[鼠标键]）──"
    $lines | Where-Object { $_ -match '\[键位\] |\[EnvScan\] |\[鼠标键\] ' } | Select-Object -Last 60 | ForEach-Object { Write-Output $_ }
}
