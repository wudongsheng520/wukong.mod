# 传送机制防回归闸门（2026-10-01 建立）
#
# 背景：2026-09-30 那套「按住落点 + 清下落速度」（e512c87 / dd83baf / 48cc527 /
# b3db5fd / bceaa6e，其中 6d0a250 已被 b401e34 revert）经用户实机对比后**整体回退**，
# 传送落地回到 2026-09-29 的「补踢 3 次」版（提交 2bc8186，TeleportHelper.cs = 9d07fea）。
# 用户要求：别让以后任何一次构建（脚本自动编译 / 合并 / 误操作）把这套代码又带进 Mod。
#
# 做法：构建前扫 csharp\WkAccess 下所有 .cs（跳过 bin/obj），命中任一条「09-30 那套独有的
# 标识」就打印位置并以 exit 1 中止构建。
#
# 只认下面这些独有标识：不认 "FallCm"（09-29 老机制也有）、不认 "Press" 这类太泛的词，避免误伤。
# 真要把「按住落点」恢复回来时，加 -AllowHold 显式跳过——那时请顺手把本闸门一起删掉。

param(
    [switch]$AllowHold
)

$ErrorActionPreference = 'Stop'

# 仓库根：本脚本位于 tools\ 下
$repo = Split-Path -Parent $PSScriptRoot
$src  = Join-Path $repo 'csharp\WkAccess'

$forbidden = @(
    'HoldUntilLanded'
    'HoldGapMs'
    'HoldMaxMs'
    'HoldMaxPresses'
    'LandedUpMinCm'
    'LandedUpMaxCm'
    'SettledNeedChecks'
    'PressSettleReadMs'
    'PressAndRead'
    'ReadLocAfter'
    'StopFall'
    '按住落点'
)

if ($AllowHold) {
    Write-Host "[GUARD] 已用 -AllowHold 跳过传送机制防回归检查（只有明知要恢复「按住落点」时才该这么用）" -ForegroundColor Yellow
    exit 0
}

if (-not (Test-Path $src)) { throw "找不到源码目录: $src" }

$files = Get-ChildItem -Path $src -Recurse -Filter *.cs -File -ErrorAction SilentlyContinue |
         Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }

$hits = New-Object System.Collections.Generic.List[string]
foreach ($pat in $forbidden) {
    foreach ($f in $files) {
        $m = Select-String -Path $f.FullName -SimpleMatch -Pattern $pat -ErrorAction SilentlyContinue
        foreach ($x in $m) { $hits.Add(("{0}({1}) → {2}" -f $f.FullName, $x.LineNumber, $pat)) }
    }
}

if ($hits.Count -gt 0) {
    Write-Host "[GUARD] 检出 2026-09-30 那套「按住落点 / 清下落速度」传送代码，构建已中止：" -ForegroundColor Red
    $hits | Sort-Object -Unique | ForEach-Object { Write-Host "        $_" -ForegroundColor Red }
    Write-Host "        真要恢复该机制请加 -AllowHold；否则请把 TeleportHelper.cs 退回 9d07fea 版本。" -ForegroundColor Red
    exit 1
}

Write-Host "[GUARD] 传送机制防回归检查通过（源码无 09-30「按住落点」残留）" -ForegroundColor Green
exit 0
