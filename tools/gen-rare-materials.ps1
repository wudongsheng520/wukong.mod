# gen-rare-materials.ps1 -- build csharp\WkAccess\rare-materials.tsv from the offline audit tables.
#
# Output columns (16, frozen -- the C# reader indexes by position):
#   itemid itemname alias tier ch kind level place guid x y z shopgroup goodsid limit info
#
# ASCII-ONLY on purpose: Windows PowerShell 5.1 mis-reads a UTF-8 .ps1 without a BOM and the
# whole file fails to parse. Every Chinese string therefore comes from a sibling data file
# (rare-names.tsv, read with -Encoding UTF8) or from the offline tables below, never from a
# literal in this script.
#
# Data sources (all outside the repo -- offline working tables, never read at runtime):
#   _saves-probe\audit\all-guids-dedup.jsonl      all actors (level/actor/acls/guid/xyz)
#   _saves-probe\audit\chest-final.tsv            chest scan (185 rows)
#   _saves-probe\audit\level-cn-names.tsv         mapid -> level -> Chinese area name
#   wukong.mod\csharp\WkAccess\chest-overview.tsv packed chest names (reused verbatim)
#   wukong.mod\csharp\WkAccess\areas.json         community point table (boss coords)
#   _saves-probe\rare-gen\fust-all.tsv            collection spawn table (guid per plant)
#   _saves-probe\rare-gen\CommDropRule-items.tsv  drop rule -> (item, qty)
#   _saves-probe\rare-gen\ItemDesc-flat.txt       item names + quality
#   _saves-probe\rare-gen\ShopItemDesc-flat.txt   shop goods
#   _saves-probe\rare-gen\ShopItemGroupDesc-flat.txt  goods -> shop group
#
# Rebuild the -flat intermediate dumps with the helper in the same folder:
#   powershell -ExecutionPolicy Bypass -File pb-flat.ps1 -Path <table>.data -Out <out>
$ErrorActionPreference = 'Stop'

$repo    = 'E:\mod\wukong.mod'
$audit   = 'E:\mod\_saves-probe\audit'
$work    = 'E:\mod\_saves-probe\rare-gen'
$outTs   = Join-Path $repo 'csharp\WkAccess\rare-materials.tsv'
$namesTs = Join-Path $repo 'tools\rare-names.tsv'

# ---- helpers ------------------------------------------------------------------------------
function Read-Tsv([string]$path) {
    $rows = @()
    $lines = Get-Content -LiteralPath $path -Encoding UTF8
    if ($lines.Count -eq 0) { return $rows }
    $hdr = ($lines[0] -replace "^\uFEFF", '') -split "`t"
    for ($i = 1; $i -lt $lines.Count; $i++) {
        if (-not $lines[$i]) { continue }
        $p = $lines[$i] -split "`t"
        $o = [ordered]@{}
        for ($c = 0; $c -lt $hdr.Count; $c++) { $o[$hdr[$c]] = if ($c -lt $p.Count) { $p[$c] } else { '' } }
        $rows += [pscustomobject]$o
    }
    return $rows
}

function Fmt([object]$v) { return ([double]$v).ToString('0.###', [System.Globalization.CultureInfo]::InvariantCulture) }

# localized strings (kept out of this file so it can stay pure ASCII)
$N = @{}
foreach ($r in (Read-Tsv $namesTs)) { $N[$r.key] = $r.value }
function NS([string]$key) { if ($N.ContainsKey($key)) { return $N[$key] } else { return $key } }

# ---- item table: id -> name + quality (ItemDesc) ------------------------------------------
$itemName = @{}
$itemTier = @{}
foreach ($l in (Get-Content -LiteralPath (Join-Path $work 'ItemDesc-flat.txt') -Encoding UTF8)) {
    $m = [regex]::Match($l, '^REC \d+ \| f1=(\d+) f2="([^"]*)"')
    if (-not $m.Success) { continue }
    $itemName[[int]$m.Groups[1].Value] = $m.Groups[2].Value
    $q = [regex]::Match($l, ' f6=(\d+)')
    if ($q.Success) { $itemTier[[int]$m.Groups[1].Value] = [int]$q.Groups[1].Value }
}

# The 24-item roster (quality >= 5). Names/tiers are read from ItemDesc above, not hardcoded.
# The two gather items are not in the "material" category and must be listed explicitly.
$roster = @(3967,3918,3925,3927,3954,3962, 3966,3926,3928,3924,3906,3917,3907,3905,3923,3961,3953,4025,3310, 1999,1998)
$tier = @{ 1999 = 5; 1998 = 5 }

# ---- map id -> chapter (decade rule, same as gen-chest-overview.ps1) -----------------------
$mapChapter = @{}
$levelArea  = @{}
foreach ($l in (Get-Content -LiteralPath (Join-Path $audit 'level-cn-names.tsv') -Encoding UTF8)) {
    $p = $l -split "`t"
    if ($p.Count -lt 5) { continue }
    if ($p[0] -notmatch '^\d+$') { continue }
    $mid = [int]$p[0]
    $levelArea[$mid] = $p[2]
    $ch = 0
    if ($mid -ge 10 -and $mid -lt 20) { $ch = 1 }
    elseif ($mid -ge 20 -and $mid -lt 30) { $ch = 2 }
    elseif (($mid -ge 30 -and $mid -lt 40) -or $mid -eq 92) { $ch = 3 }
    elseif (($mid -ge 40 -and $mid -lt 50) -or $mid -eq 80) { $ch = 4 }
    elseif (($mid -ge 50 -and $mid -lt 60) -or $mid -eq 70) { $ch = 5 }
    elseif ($mid -ge 60 -or $mid -eq 98) { $ch = 6 }
    if ($ch -gt 0) { $mapChapter[$mid] = $ch }
}

# ---- actor table: guid -> (level, x, y, z) ------------------------------------------------
$actorByGuid = @{}
foreach ($l in (Get-Content -LiteralPath (Join-Path $audit 'all-guids-dedup.jsonl') -Encoding UTF8)) {
    if (-not $l) { continue }
    $o = $l | ConvertFrom-Json
    $actorByGuid[$o.guid] = $o
}

# ---- chest table (for names + coordinates) ------------------------------------------------
$chestByName = @{}
foreach ($r in (Read-Tsv (Join-Path $repo 'csharp\WkAccess\chest-overview.tsv'))) { $chestByName[$r.guid] = $r }
$chestFinal = Read-Tsv (Join-Path $audit 'chest-final.tsv')

# ---- area / boss points (community table) -------------------------------------------------
$areaJson = Get-Content -LiteralPath (Join-Path $repo 'csharp\WkAccess\areas.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$bossByName = @{}
foreach ($m in $areaJson) {
    foreach ($p in $m.points) {
        if ($p.category -eq 'boss' -or $p.category -eq 'toumu') {
            if (-not $bossByName.ContainsKey($p.name)) {
                $bossByName[$p.name] = [pscustomobject]@{ map = $m.map; name = $m.name; x = $p.x; y = $p.y; z = $p.z }
            }
        }
    }
}

$rows = New-Object System.Collections.Generic.List[string]
$rows.Add("itemid`titemname`talias`ttier`tch`tkind`tlevel`tplace`tguid`tx`ty`tz`tshopgroup`tgoodsid`tlimit`tinfo")

$stat = @{}
function Add-Row([int]$item, [int]$ch, [string]$kind, [string]$level, [string]$place,
                 [string]$guid, [object]$x, [object]$y, [object]$z,
                 [string]$shopgroup, [string]$goodsid, [int]$limit, [string]$info) {
    $nm = $itemName[$item]
    if (-not $nm) { throw "no ItemDesc name for item $item" }
    $al = ''
    if ($item -eq 1999) { $al = NS 'alias.1999' }
    $tr = 0
    if ($tier.ContainsKey($item)) { $tr = $tier[$item] } else { $tr = $itemTier[$item] }
    $rows.Add(("{0}`t{1}`t{2}`t{3}`t{4}`t{5}`t{6}`t{7}`t{8}`t{9}`t{10}`t{11}`t{12}`t{13}`t{14}`t{15}" -f `
        $item, $nm, $al, $tr, $ch, $kind, $level, $place, $guid, (Fmt $x), (Fmt $y), (Fmt $z), $shopgroup, $goodsid, $limit, $info))
    if (-not $stat.ContainsKey($kind)) { $stat[$kind] = 0 }
    $stat[$kind] = $stat[$kind] + 1
}

# ---- 1) collect points: luojia xianteng 1999 -----------------------------------------------
# Source of truth: FUStCollectionSpawnInfoDesc-*.data (the game's own collection spawn table)
# joined with the actor dump for coordinates. Three rows sit near the origin (abs < 1000 on all
# axes): those are placeholders parked at the origin, not reachable spots.
$seenXianteng = @{}
foreach ($r in (Read-Tsv (Join-Path $work 'fust-all.tsv'))) {
    if ($r.acls -notmatch 'xianteng') { continue }
    $g = $r.guid
    if ($seenXianteng.ContainsKey($g)) { continue }
    $a = $actorByGuid[$g]
    if (-not $a) { continue }
    if ([Math]::Abs([double]$a.cx) -lt 1000 -and [Math]::Abs([double]$a.cy) -lt 1000 -and [Math]::Abs([double]$a.cz) -lt 1000) { continue }
    $seenXianteng[$g] = $true
    $ch = $mapChapter[[int]$r.mapid]
    if (-not $ch) { $ch = 0 }
    $place = NS ("xian." + $a.level)
    Add-Row 1999 $ch 'collect' $a.level $place $g $a.cx $a.cy $a.cz '' '' 0 ''
    # areas.json lists 2 extra luojia points in LYS-9 and 1 in PSD-3 that no BP_xianteng_C actor
    # exists at (verified with PakNav --findclass over all 5340 levels). Listed in the report;
    # not emitted here because a row without a guid cannot be read at runtime.
}

# ---- 2) jars: sandongchong 1998 ------------------------------------------------------------
# 9 DestructionDropDesc rows (1001/1021/1031/1032/1041/1042/1051/1061/1062) all point at rule
# 91000 = sandongchong x1. The jar actor class is BP_Destructible_ShuiGang_jiuchong_C and
# PakNav --findclass finds exactly 9 levels carrying it.
# guid/coords below come from that scan (E:\mod\paknav\out\destruct-b1content.jsonl).
$jarRows = @(
    @{ lv = 'HFS01_Cave_WCTile_Medium_1_3_0_256m'; ch = 1; x = -69966.2;    y = 67827.7;    z = -1662.1;
       guid = '1716513480062-6050e2c241f7a9484e3847bad0104ccd-SM_GYCY_Build_FBX_ShuiGang_0' },
    @{ lv = 'HFM02_Cave_Item_Treasure';            ch = 2; x = -54212.332;  y = 2212.717;   z = -435.59;
       guid = '1716829683740-6b25c5f04b1967cd5863e485d95e3cd9-BP_Destructible_ShuiGang_jiuchong_C_1' },
    @{ lv = 'LYS_Item_Treasure_StupasDungeon';    ch = 3; x = 84767.234;   y = 60523.113;  z = -30417.619;
       guid = '1717001046764-6b25c5f04b1967cd5863e485d95e3cd9-BP_Destructible_ShuiGang_jiuchong_C_1' },
    @{ lv = 'LYS_Item_Treasure_OutsideTemple';    ch = 3; x = -111878.297; y = -233536.297; z = -29160.33;
       guid = '1717021169553-6b25c5f04b1967cd5863e485d95e3cd9-BP_Destructible_ShuiGang_jiuchong_C_1' },
    @{ lv = 'PSD_Item_Treasure_StartVillage';     ch = 4; x = 120954.484;  y = -88237.938; z = 30383.617;
       guid = '1717110418675-6b25c5f04b1967cd5863e485d95e3cd9-BP_Destructible_ShuiGang_jiuchong_C_1' },
    @{ lv = 'PSD_Item_Treasure_HuangHuaGuan';     ch = 4; x = 98960.664;   y = 113615.555; z = 50945.016;
       guid = '1717184158285-6b25c5f04b1967cd5863e485d95e3cd9-BP_Destructible_ShuiGang_jiuchong_C_3' },
    @{ lv = 'HYS_Item_Treasure_LuoChaPalace';     ch = 5; x = 13037.66;    y = 53868.125;  z = 16569.934;
       guid = '1717281414151-6b25c5f04b1967cd5863e485d95e3cd9-BP_Destructible_ShuiGang_jiuchong_C_1' },
    @{ lv = 'ZYS01_Item_Treasure_village';        ch = 4; x = 10314.985;   y = 15736.241;  z = 4730.898;
       guid = '1717195502760-6b25c5f04b1967cd5863e485d95e3cd9-BP_Destructible_ShuiGang_jiuchong_C_1' },
    @{ lv = 'BSD02_Item_Treasure';                ch = 5; x = 98016.7;     y = -87628.2;    z = 21351.5;
       guid = '1719534362379-93f43a114532d6244f3b5d8af717ffaf-BP_Destructible_ShuiGang_jiuchong_C_1' }
)
foreach ($j in $jarRows) {
    $prefix = ($j.lv -split '_')[0]
    $place = NS ("place." + $prefix)
    # per-level overrides where the chapter prefix alone is ambiguous (PSD spans 盘丝洞 + 黄花观)
    if ($j.lv -eq 'PSD_Item_Treasure_HuangHuaGuan') { $place = NS 'place.PSD_HuangHuaGuan' }
    Add-Row 1998 $j.ch 'jar' $j.lv $place $j.guid $j.x $j.y $j.z '' '' 0 (NS 'jar.info')
}

# ---- 3) chests -----------------------------------------------------------------------------
# Rule -> items map, then keep only chest rows whose rule yields one of the roster ids.
$ruleItems = @{}
foreach ($r in (Read-Tsv (Join-Path $work 'CommDropRule-items.tsv'))) {
    $rid = [int]$r.rule
    if (-not $ruleItems.ContainsKey($rid)) { $ruleItems[$rid] = @() }
    $ruleItems[$rid] += [int]$r.itemid
}
foreach ($c in $chestFinal) {
    if ($c.chapter -eq 'ZZ_debug') { continue }
    $rid = 0
    if (-not [int]::TryParse($c.rewardDropId, [ref]$rid)) { continue }
    if (-not $ruleItems.ContainsKey($rid)) { continue }
    $hit = @($ruleItems[$rid] | Where-Object { $roster -contains $_ } | Select-Object -Unique)
    if ($hit.Count -eq 0) { continue }
    $co = $chestByName[$c.guid]
    $place = $c.level
    if ($co) { $place = $co.nm }
    $digits = [regex]::Match($c.chapter, '^\d+').Value
    $ch = 0
    if ($digits) { $ch = [int]$digits }
    foreach ($item in $hit) {
        Add-Row $item $ch 'chest' $c.level $place $c.guid $c.cx $c.cy $c.cz '' '' 0 ''
    }
}

# ---- 4) shops ------------------------------------------------------------------------------
# TWO shapes appear in ShopItemDesc:
#   a) a "goods" row bundling several materials (the shrine shelves): f4 repeats
#      { f1 = itemId, f2 = qty }; every material in the bundle occupies one slot.
#   b) a plain row whose f2 IS the item id (the NPC shelves, e.g. sandongchong for 1500).
# f11 present = replenishing shelf (2 slots); every other shelf is one-purchase-per-good.
$grpOf = @{}
foreach ($l in (Get-Content -LiteralPath (Join-Path $work 'ShopItemGroupDesc-flat.txt') -Encoding UTF8)) {
    $m = [regex]::Match($l, '^REC \d+ \| f1=(\d+) f2=(\d+)')
    if (-not $m.Success) { continue }
    $g = $m.Groups[1].Value; $gd = $m.Groups[2].Value
    if (-not $grpOf.ContainsKey($gd)) { $grpOf[$gd] = @() }
    $grpOf[$gd] += $g
}
# Shop group -> chapter. The leading digit is the chapter for the shrine shelves (1001..5002);
# the 2101..2105 shelves belong to chapter 3 (their goods range plus 3926/3928, which are
# chapter-3 boss spoils), and 9100..9650 are chapter 6.
$groupChapter = @{
    '1001' = 1; '1002' = 1
    '2001' = 2; '2002' = 2
    '3001' = 3; '3002' = 3
    '4001' = 4; '4002' = 4
    '5001' = 5; '5002' = 5
    '2101' = 3; '2102' = 3; '2103' = 3; '2104' = 3; '2105' = 3
    '9101' = 1; '9201' = 1; '9301' = 1; '9401' = 1; '9501' = 1; '9601' = 1
    '9100' = 6; '9150' = 6; '9200' = 6; '9250' = 6; '9300' = 6; '9400' = 6
    '9450' = 6; '9500' = 6; '9550' = 6; '9600' = 6; '9650' = 6
}
foreach ($l in (Get-Content -LiteralPath (Join-Path $work 'ShopItemDesc-flat.txt') -Encoding UTF8)) {
    $h = [regex]::Match($l, '^REC (\d+) \| f1=(\d+) f2=(\d+)')
    if (-not $h.Success) { continue }
    $goods = $h.Groups[2].Value
    $item2 = $h.Groups[3].Value
    $groups = @()
    if ($grpOf.ContainsKey($goods)) { $groups = $grpOf[$goods] }
    $price = [regex]::Match($l, 'f8=(-?\d+)').Groups[1].Value
    $replenish = ([regex]::Match($l, ' f11=(\d+)').Success)
    $limit = 1
    if ($replenish) { $limit = 2 }

    $hits = @()
    foreach ($x in [regex]::Matches($l, 'f4\{[^}]*f1=(\d+)[^}]*f2=(\d+)')) {
        $it = [int]$x.Groups[1].Value
        if ($roster -contains $it) { $hits += ,@($it, $x.Groups[2].Value) }
    }
    if ($hits.Count -eq 0 -and ($roster -contains [int]$item2)) { $hits += ,@([int]$item2, 1) }
    # The 99xxxx goods ids are the chapter-6 shelves; their shop group carries no reliable
    # chapter marker (best guess 6, unverified in game), so they are deliberately NOT emitted.
    # Recorded in docs\rare-materials-implementation.md; needs an in-game shop log to settle.
    if ("$goods".StartsWith('99')) { $hits = @() }
    foreach ($hh in $hits) {
        $item = $hh[0]
        $qty  = [int]$hh[1]
        for ($slot = 1; $slot -le $limit; $slot++) {
            $ch = 0
            foreach ($g in $groups) { if ($groupChapter.ContainsKey($g)) { $ch = $groupChapter[$g]; break } }
            # no chapter marker -> cannot place this shelf in a chapter; skip rather than guess
            if ($ch -eq 0) { continue }
            $place = ''
            foreach ($g in $groups) { if ($N.ContainsKey("shop." + $g)) { $place = NS ("shop." + $g); break } }
            if (-not $place) { $place = (NS 'shop.fallback') -f $ch }
            $grpStr = ($groups -join '/')
            # A shelf slot sells a BUNDLE, not one item: 400101 = 6600 for 3952x4 + 3953x2.
            # So several slots "contain" xi jin xian and the rows are indistinguishable unless the
            # price and the bundle quantity are spoken -- the in-game complaint of 2026-09-28
            # ("全都是这个"). qty == 1 is a plain single-item slot, price alone is enough there.
            if ($qty -gt 1) { $info = (NS 'shop.info.bundle') -f $price, $qty }
            else { $info = (NS 'shop.info.price') -f $price }
            if ($replenish) { $info = $info + ' ' + (NS 'shop.info.replenish') }
            Add-Row $item $ch 'shop' '' $place '' 0 0 0 $grpStr $goods $limit $info
        }
    }
}

# ---- 5) bosses -----------------------------------------------------------------------------
# Boss rule -> item -> arena. Boss names live in rare-names.tsv (boss.<key>) so this file
# stays pure ASCII. "place" keys give the arena for bosses areas.json does not name as an
# arena point (e.g. huangmei), otherwise the nearest named point from areas.json is used.
$bossRule = @(
    @{ rule = 91007; item = 3918; bossKey = '' },                  # jiahaijin (four divine dragons)
    @{ rule = 91053; item = 3925; bossKey = 'boss.kangjinlong' },
    @{ rule = 91009; item = 3926; bossKey = 'boss.dudidawang' },
    @{ rule = 91014; item = 3928; bossKey = 'boss.kangjinxingjun' },
    @{ rule = 91016; item = 3924; bossKey = 'boss.xiaohuanglong' },
    @{ rule = 91017; item = 3905; bossKey = 'boss.honghaier' },
    @{ rule = 9903;  item = 3923; bossKey = 'boss.huiyuemojun' },
    @{ rule = 9904;  item = 3907; bossKey = 'boss.baiyanmojun' },
    @{ rule = 1043;  item = 3966; bossKey = 'boss.huangmei' },
    @{ rule = 1044;  item = 3967; bossKey = 'boss.huangmei' },
    @{ rule = 10402; item = 3906; bossKey = '' },                  # lianlizhi (no boss rule found)
    @{ rule = 10102; item = 3905; bossKey = 'boss.honghaier' },
    @{ rule = 81000; item = 4025; bossKey = '' }                   # hunping
)
# Chapter-locked craft materials: rules 23xxx..38xxx yield them but belong to levels the audit
# tables do not cover, so the chapter is read off the rule's numeric prefix (first two digits =
# chapter inside the 10k..50k block; 2 = ch2, 3 = ch3, 4 = ch4, 5 = ch5). Still UNVERIFIED in
# game -- docs\rare-materials-implementation.md lists them as the main open item.
$craftRule = @(
    @{ rule = 25007; item = 3954; ch = 5 },   # hongni yuntao
    @{ rule = 25008; item = 3954; ch = 5 },
    @{ rule = 24006; item = 3961; ch = 4 },   # jinchenxin
    @{ rule = 24007; item = 3961; ch = 4 },
    @{ rule = 24008; item = 3961; ch = 4 },
    @{ rule = 24008; item = 3962; ch = 4 },   # xiantian kungang
    @{ rule = 25008; item = 3962; ch = 5 }
)
foreach ($c in $craftRule) {
    $place = (NS 'craft.unknown') -f $c.ch
    Add-Row $c.item $c.ch 'boss' '' $place '' 0 0 0 '' '' 0 (NS 'boss.infoUnknown')
}
# explicit arenas for the keys areas.json cannot supply (mapid, x, y, z, chapter)
$bossArena = @{
    'boss.huangmei' = @{ name = 'boss.arena.huangmei'; map = 30; ch = 3; x = -230000; y = -106730; z = -14337 }
}
foreach ($b in $bossRule) {
    $bp = $null
    if ($b.bossKey -and $bossArena.ContainsKey($b.bossKey)) {
        $bp = $bossArena[$b.bossKey]
    } elseif ($b.bossKey -and $N.ContainsKey($b.bossKey)) {
        $bn = NS $b.bossKey
        if ($bossByName.ContainsKey($bn)) { $bp = $bossByName[$bn] }
    }
    if ($bp) {
        $ch = 0
        if ($bp.ch) { $ch = $bp.ch } else { $ch = $mapChapter[[int]$bp.map] }
        if (-not $ch) { $ch = 0 }
        $arena = $bp.name
        if ($N.ContainsKey($arena)) { $arena = NS $arena }
        $place = "$arena" + (NS 'boss.arena') + (NS $b.bossKey)
        Add-Row $b.item $ch 'boss' '' $place '' $bp.x $bp.y $bp.z '' '' 0 (NS 'boss.info')
    } else {
        Add-Row $b.item 0 'boss' '' (NS 'boss.unknown') '' 0 0 0 '' '' 0 (NS 'boss.infoUnknown')
    }
}

# ---- write (UTF-8 NO BOM: a BOM would corrupt the first column name) ------------------------
$enc = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllLines($outTs, $rows, $enc)

Write-Host "wrote $outTs  rows=$($rows.Count - 1)"
foreach ($k in ($stat.Keys | Sort-Object)) { Write-Host ("  {0,-8} = {1}" -f $k, $stat[$k]) }
