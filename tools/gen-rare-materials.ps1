# gen-rare-materials.ps1 -- build csharp\WkAccess\rare-materials.tsv from the offline audit tables.
#
# Output columns (17 -- the C# reader indexes by position; column 17 was APPENDED on 2026-09-28, old
# readers just see an empty/absent 17th field):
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
# 2026-10-11: 2010 (gao-er-niang, a WINE, quality 3 = shang-pin) was added at the user's request --
# a deliberate exception to the "quality >= 5 only" rule, so it is NOT in the quality filter
# above; it sits in this explicit roster instead (same shape as 1998/1999).
$roster = @(3918,3925,3927,3954,3962, 3926,3928,3924,3906,3917,3907,3905,3923,3961,3953,4025,3310, 1999,1998, 2010)
# 2026-11-05: 3966 (行蕴) / 3967 (识蕴) 从这份名单里**删掉**了 —— 用户要求「把稀罕材料概览里面的
# 五蕴删掉，有主线站点提醒玩家收集五蕴了」。五蕴的五条（色/受/想/行/识）都已在 `story.json`
# 的剧情站点里（含坐标与走法），概览再列一遍纯属重复，而且行蕴那个供奉点身上没有
# `BUC_CollectionData`（见下方 2026-09-28 的考据注释），判据天生别扭。**别再往名单里加回 3966/3967。**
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
$rows.Add("itemid`titemname`talias`ttier`tch`tkind`tlevel`tplace`tguid`tx`ty`tz`tshopgroup`tgoodsid`tlimit`tinfo`tcardid`ttaskstage")

$stat = @{}
function Add-Row([int]$item, [int]$ch, [string]$kind, [string]$level, [string]$place,
                 [string]$guid, [object]$x, [object]$y, [object]$z,
                 [string]$shopgroup, [string]$goodsid, [int]$limit, [string]$info,
                 [string]$card = '', [string]$task = '') {
    $nm = $itemName[$item]
    if (-not $nm) { throw "no ItemDesc name for item $item" }
    $al = ''
    if ($item -eq 1999) { $al = NS 'alias.1999' }
    $tr = 0
    if ($tier.ContainsKey($item)) { $tr = $tier[$item] } else { $tr = $itemTier[$item] }
    $rows.Add(("{0}`t{1}`t{2}`t{3}`t{4}`t{5}`t{6}`t{7}`t{8}`t{9}`t{10}`t{11}`t{12}`t{13}`t{14}`t{15}`t{16}`t{17}" -f `
        $item, $nm, $al, $tr, $ch, $kind, $level, $place, $guid, (Fmt $x), (Fmt $y), (Fmt $z), $shopgroup, $goodsid, $limit, $info, $card, $task))
    if (-not $stat.ContainsKey($kind)) { $stat[$kind] = 0 }
    $stat[$kind] = $stat[$kind] + 1
}

# ---- 1) collect points: luojia xianteng 1999 -----------------------------------------------
# Source of truth: the game's own quota table. FUStCollectionSpawnGroupDesc gives xianteng =
# 1 (HFS01) + 2 (HFM02) + 3 (LYS) + 3 (PSD01) + 1 (ZYS01) + 2 (HYS01) = 12, which is exactly
# BWIKI's 12/12 pickup list. FUStCollectionSpawnInfoDesc-*.data lists 12 instance guids to match.
# The actor dump carries 13 BP_xianteng_C actors: one sits in DebugRoom_collection (a debug
# leftover that appears in no spawn table's map), so 12 usable rows.
#
# **fixed 2026-09-28**: an earlier version dropped every actor whose |xyz| < 1000 as a
# "placeholder parked at the origin". That test also threw away the two REAL points whose
# sublevel is placed at runtime, so xianteng silently came out as 10 instead of 12 -- the exact
# "guides say 12, pak has 10" discrepancy recorded in 2.1 of the implementation doc. Both are
# real: their guids are in the game's own spawn table, and areas.json (the community table,
# measured in game) has exactly two unmatched luojia points left over, in LYS-9 and PSD-3.
# So: skip only the debug room, and take those two world coordinates from areas.json.
$collectCoordOverride = @{
    '1717023202074-6b25c5f04b1967cd5863e485d95e3cd9-BP_xianteng_C_1' = @(-95439, -252357, -29252)   # LYS-9
    '1718383089746-6050e2c241f7a9484e3847bad0104ccd-BP_xianteng_C_2' = @(128652, -18176, -2301)     # PSD-3
}
$collectPlaceOverride = @{
    '1718383089746-6050e2c241f7a9484e3847bad0104ccd-BP_xianteng_C_2' = 'xian.PSD_Erceng2'
}
$seenXianteng = @{}
foreach ($r in (Read-Tsv (Join-Path $work 'fust-all.tsv'))) {
    if ($r.acls -notmatch 'xianteng') { continue }
    $g = $r.guid
    if ($seenXianteng.ContainsKey($g)) { continue }
    $a = $actorByGuid[$g]
    if (-not $a) { continue }
    if ($a.level -eq 'DebugRoom_collection') { continue }   # debug-room leftover, not a real point
    $seenXianteng[$g] = $true
    $ch = $mapChapter[[int]$r.mapid]
    if (-not $ch) { $ch = 0 }
    $pkey = "xian." + $a.level
    if ($collectPlaceOverride.ContainsKey($g)) { $pkey = $collectPlaceOverride[$g] }
    $x = $a.cx; $y = $a.cy; $z = $a.cz
    if ($collectCoordOverride.ContainsKey($g)) {
        $o = $collectCoordOverride[$g]; $x = $o[0]; $y = $o[1]; $z = $o[2]
    }
    Add-Row 1999 $ch 'collect' $a.level (NS $pkey) $g $x $y $z '' '' 0 ''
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
# Level -> place-name key. The chapter prefix alone is ambiguous: LYS holds both Futujie-Luncang
# and Jilegu-Changshengdadao, PSD holds both Pansiling and Huanghuaguan. Names come from BWIKI's
# 9-jar list, which matches this scan one for one (HFS01 1 / HFM02 1 / LYS 2 / PSD 3 / HYS 2).
$jarPlaceKey = @{
    'HFS01_Cave_WCTile_Medium_1_3_0_256m'      = 'place.HFS01'
    'HFM02_Cave_Item_Treasure'                 = 'place.HFM02'
    'LYS_Item_Treasure_StupasDungeon'          = 'place.LYS_Stupas'
    'LYS_Item_Treasure_OutsideTemple'          = 'place.LYS_OutsideTemple'
    'PSD_Item_Treasure_StartVillage'           = 'place.PSD'
    'PSD_Item_Treasure_HuangHuaGuan'           = 'place.PSD_HuangHuaGuan'
    'ZYS01_Item_Treasure_village'              = 'place.ZYS01'
    'HYS_Item_Treasure_LuoChaPalace'           = 'place.HYS'
    'BSD02_Item_Treasure'                      = 'place.BSD02'
}
foreach ($j in $jarRows) {
    $pk = $jarPlaceKey[$j.lv]
    if ($pk) { $place = NS $pk } else { $place = NS ("place." + ($j.lv -split '_')[0]) }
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
# A chest's reward rule is often only a shell: rule 92062 (the BSD02_Item_Treasure chest in the
# hidden Bishuidong map) carries nothing but f3{ f1=992062 } / f3{ f1=41065 }, and 992062 is what
# really grants 3927 da-li-tie-jiao + 3309 + (3310 or 3954 hongni-yuntao). Before this was
# resolved, that chest was credited with nothing at all -- which is why 3927 da-li-tie-jiao
# (needed by the Dali armour set) had no source anywhere in the list. Resolve the chain, depth 4.
$ruleSubs = @{}
$curRule = 0
foreach ($l in (Get-Content -LiteralPath (Join-Path $work 'shoptables\CommDropRuleDesc.txt') -Encoding UTF8)) {
    $m = [regex]::Match($l, '^REC \d+ \| f1=(\d+)')
    if ($m.Success) {
        $curRule = [int]$m.Groups[1].Value
        foreach ($s in [regex]::Matches($l, 'f3\{ f1=(\d+)')) {
            if (-not $ruleSubs.ContainsKey($curRule)) { $ruleSubs[$curRule] = @() }
            $ruleSubs[$curRule] += [int]$s.Groups[1].Value
        }
    }
}
function Get-RuleItems([int]$rule, [int]$depth) {
    $acc = @()
    if ($ruleItems.ContainsKey($rule)) { $acc += $ruleItems[$rule] }
    if ($depth -le 0) { return $acc }
    if ($ruleSubs.ContainsKey($rule)) {
        foreach ($sr in $ruleSubs[$rule]) { $acc += Get-RuleItems $sr ($depth - 1) }
    }
    return $acc
}
foreach ($c in $chestFinal) {
    if ($c.chapter -eq 'ZZ_debug') { continue }
    $rid = 0
    if (-not [int]::TryParse($c.rewardDropId, [ref]$rid)) { continue }
    if (-not $ruleItems.ContainsKey($rid) -and -not $ruleSubs.ContainsKey($rid)) { continue }
    $hit = @((Get-RuleItems $rid 4) | Where-Object { $roster -contains $_ } | Select-Object -Unique)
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
# ShopItemDesc shapes:
#   a) a "goods" row whose f4{} entries are the shelf contents: { f1 = itemId, f2 = qty }.
#   b) a plain row whose f2 IS the item id.
# Groups come from ShopItemGroupDesc (f1 = shop id, f2 = goods id), so one goods id can be
# shelved by several shops.
#
# **Only shelves whose chapter the guides confirm are emitted** (fixed 2026-09-28):
#
#   9100..9650 = the shrine shop ("huozhi"). BWIKI's xi-jin-xian ledger names exactly five
#   shrines that sell it (Pansiling / Yin-Ziyunshan / Huoyanshan / Yin-Bishuidong / Huaguoshan,
#   3000 each) and the game table has exactly five groups shelving goods 993953 (xi-jin-xian,
#   3000) -- the same five, in the same order. 9game's hongni-yuntao ledger names exactly two
#   (Bishuidong / Huaguoshan) and 993954 (hongni-yuntao) sits in exactly those two. jin-chen-xin
#   (993961) sits in the same five. Hence:
#     9400 = ch4 Pansiling      9450 = ch4 Yin-Ziyunshan
#     9500 = ch5 Huoyanshan     9550 = ch5 Yin-Bishuidong     9600 = ch6 Huaguoshan
#   The remaining 91xx..96xx groups stock no roster material at all.
#
#   250102/250103/250104 = the Liu Liu Cun Shenhou shop's three material tiers. BWIKI lists what
#   unlocks each: sandongchong and luojiaxiangteng 3 each, unlocked by Huangfeng Daisheng /
#   Huangmei / Baiyan Mojun -> chapters 2 / 3 / 4. That is also why the project plan's own
#   example reads "ch4 luojiaxiangteng = 5 spots" (4 pickups + 1 Shenhou slot).
#
# **NOT emitted** (recorded in the implementation doc instead of guessed):
#   1001..5002 -- shelves of material BUNDLES (400101 = 4x hantieye + 2x xijinxian, 6600). Real
#                 shop rows, but no guide counts them: BWIKI's xi-jin-xian ledger has ch4 = 16
#                 and lists only 2+2 purchasable units, with no room for eight 6600-8000
#                 bundles. "Leading digit = chapter" was this script's own inference, and it
#                 also put xi-jin-xian into ch3, which BWIKI explicitly denies.
#   2101..2105  -- same bundle shape, and their group ids carry no chapter marker at all (2104
#                 shelves hongni-yuntao + dali-tiejiao, an endgame set). Unplaceable -> skipped,
#                 the same rule the plan uses for sources with no chapter.
#   3102xx      -- Liu Liu Cun material shelves (goods 993970..993979); it is not one chapter.
$grpOf = @{}
foreach ($l in (Get-Content -LiteralPath (Join-Path $work 'ShopItemGroupDesc-flat.txt') -Encoding UTF8)) {
    $m = [regex]::Match($l, '^REC \d+ \| f1=(\d+) f2=(\d+)')
    if (-not $m.Success) { continue }
    $g = $m.Groups[1].Value; $gd = $m.Groups[2].Value
    if (-not $grpOf.ContainsKey($gd)) { $grpOf[$gd] = @() }
    $grpOf[$gd] += $g
}
$groupChapter = @{
    '9400' = 4; '9450' = 4; '9500' = 5; '9550' = 5; '9600' = 6
    '250102' = 2; '250103' = 3; '250104' = 4
}
# Shenhou shop tier -> the boss whose defeat unlocks that tier (BWIKI sandongchong /
# luojiaxiangteng, "buy" section).
$shenhouUnlock = @{
    '250102' = 'boss.huangfengdaisheng'
    '250103' = 'boss.huangmei'
    '250104' = 'boss.baiyanmojun'
}
foreach ($l in (Get-Content -LiteralPath (Join-Path $work 'ShopItemDesc-flat.txt') -Encoding UTF8)) {
    $h = [regex]::Match($l, '^REC (\d+) \| f1=(\d+) f2=(\d+)')
    if (-not $h.Success) { continue }
    $goods = $h.Groups[2].Value
    $item2 = $h.Groups[3].Value
    $groups = @()
    if ($grpOf.ContainsKey($goods)) { $groups = $grpOf[$goods] }
    # keep only the shelves with a guide-confirmed chapter -- and emit one row PER such shelf:
    # goods 993953 is shelved by five different shrines (9400/9450/9500/9550/9600), so picking
    # only the first group would collapse five shrine sources into one.
    $okGroups = @()
    foreach ($g in $groups) { if ($groupChapter.ContainsKey($g)) { $okGroups += $g } }
    if ($okGroups.Count -eq 0) { continue }
    $price = [regex]::Match($l, 'f8=(-?\d+)').Groups[1].Value
    $limit = 1

    $hits = @()
    foreach ($x in [regex]::Matches($l, 'f4\{[^}]*f1=(\d+)[^}]*f2=(\d+)')) {
        $it = [int]$x.Groups[1].Value
        if ($roster -contains $it) { $hits += ,@($it, $x.Groups[2].Value) }
    }
    if ($hits.Count -eq 0 -and ($roster -contains [int]$item2)) { $hits += ,@([int]$item2, 1) }
    foreach ($grp in $okGroups) {
        $ch = $groupChapter[$grp]
        # info is the only thing that tells the shelves apart in the spoken list (several shelves
        # of one shrine would otherwise read identically): a shelf shows its price, the Shenhou
        # slots add the unlock boss, and a bundle shelf adds how many copies it contains.
        $rowInfo = (NS 'shop.info.price') -f $price
        if ($shenhouUnlock.ContainsKey($grp)) { $rowInfo = (NS 'shop.info.unlock') -f $price, (NS $shenhouUnlock[$grp]) }
        $place = NS ("shop." + $grp)
        foreach ($hh in $hits) {
            $item = $hh[0]
            $qty  = [int]$hh[1]
            $text = $rowInfo
            if ($qty -gt 1) { $text = (NS 'shop.info.bundle') -f $price, $qty }
            Add-Row $item $ch 'shop' '' $place '' 0 0 0 $grp $goods $limit $text
        }
    }
}

# ---- 5) boss / enemy drops: named sources from the guides -----------------------------------
# Every row below is a NAMED source taken from the community guides (BWIKI item pages, spot
# checked against 17173 and kamigame). This section replaced the old "drop rule id -> guess a
# boss -> look the guess up in areas.json" pass, which was provably wrong:
#   3925 tongtianjiao  was filed under KangJinLong, but BWIKI: FuBan (ch2 hidden Shahali) +
#                      DuDiDawang (ch4 hidden Ziyunshan) + BaiYanMoJun (ch4), 3 per cycle.
#   3905 yehuojing     was filed twice under HongHaiEr, but BWIKI: SuiXianFeng / SuiTongLing /
#                      HuoLingYuanMu.
#   3928 yaoshengjiao  was filed under KangJinXingJun, but BWIKI: HuiYueMoJun.
#   3923 wanxiangyuanguang was filed under HuiYueMoJun, but BWIKI: HuangMei.
#   3967 shiyun        was filed under HuangMei, but BWIKI: DaShiGanDang in Huaguoshan (ch6).
#   3966 xingyun       was filed under HuangMei, but BWIKI: a pool pickup beside ZhuogouQuan in
#                      PanSiDong (ch4) -- so it is a collect row, not a boss row.
# The readable drop-rule table never linked an arena to a rule (only the item), so a rule id can
# never name a boss; rule ids therefore survive here as provenance comments only.
#
# The four mass materials (xi-jin-xian 3953 / hong-ni-yun-tao 3954 / jin-chen-xin 3961 /
# xian-tian-kun-gang 3962) used to be one aggregated "enemy drop (enemy unconfirmed)" row per
# chapter, because the 1xxxx/2xxxx/3xxxx rules encode the area in a digit but never the unit.
# The guides name every enemy, so these are named rows now and the per-kill quantity moved into
# the info column.
#
# Chapters come from the arena map id (decade rule via level-cn-names.tsv). A boss with no
# boss/toumu point in areas.json and no entry below falls back to a guide place text: still a
# real row in its real chapter, just without coordinates.
$bossArena = @{
    'boss.huangmei' = @{ name = 'boss.arena.huangmei'; map = 30; ch = 3; x = -230000; y = -106730; z = -14337 }
}
$bossPlaceOnly = @{
    'boss.jiuyelingzhijing' = @{ place = 'place.jiuyelingzhijing'; ch = 5 }
    'boss.zhubajie'         = @{ place = 'place.zhubajie';         ch = 4 }
    'boss.erlang'           = @{ place = 'place.erlang';           ch = 6 }
    'boss.dashengcanqu'     = @{ place = 'place.dashengcanqu';     ch = 6 }
}
# Game-native boss actor: level (the *_Monster / *_Seq_* sublevel the actor lives in) + world
# coordinates, straight out of the actor dump (all-guids-dedup.jsonl). Two reasons this exists:
#   1. the community table areas.json (previous source) has NO point for 4+ bosses at all --
#      wrong conclusion drawn earlier: "the game data has no boss coordinates". It has; they sit
#      in each map's *_Monster sublevel, e.g. PSD_Monster_ZhuBaJie / TAMER_PSD_ZhuBaJie_01B_C.
#   2. boss rows previously carried an EMPTY level column, so nothing could ever decide "am I on
#      that map right now" -- which is the one precondition for teleporting to a boss.
# Every entry below was matched by the actor/level name naming that boss AND by agreeing with the
# community point (0-60 m apart) where one exists. Bosses whose actor name could not be tied to
# the boss with confidence are deliberately absent (they keep the areas.json coordinate).
$bossActor = @{
    'boss.dudidawang'        = @{ lv = 'ZYS01_Monster_XieZi';     x = -18513.7; y = -5568.8;   z = 2272.1 }
    'boss.baiyanmojun'       = @{ lv = 'PSD_Monster_BaiYanMoJun'; x = 74690.7;  y = 142629.6;  z = 51989.5 }
    'boss.huiyuemojun'       = @{ lv = 'ZYS01_Seq_MRXG02';        x = 11609.4;  y = 38255;     z = 8256.6 }
    'boss.huangmei'          = @{ lv = 'LYS_Monster_HMPhaseOne';  x = -232012;  y = -105366.6; z = -14532.7 }
    'boss.dashigandang'      = @{ lv = 'BYS_Monster_SGD';         x = -280334;  y = -89581.9;  z = -7170.4 }
    # 2026-09-28 correction: this row used to carry the PSD_Monster_WuLong actor, but that actor is
    # HeiShouDaoRen, not XiaoHuangLong. The game's own unit table separates them cleanly:
    # UnitBattleInfoExtend resId 3016 = XiaoHuangLong, whose death-disp asset is
    # .../Enemy/LYS/LYS_Dage/UDDConfig_LYS_Dage_dep01; resId 5001 = HeiShouDaoRen, whose death-disp
    # asset is .../Enemy/PSD/PSD_WuLong/UDDConfig_PSD_WuLong_dep01. The native boss library
    # (game-coords.json) lists both as well: XiaoHuangLong 151383/-18715/47, HeiShouDaoRen
    # 148463/-43888/9601. Actor dump: TAMER_lys_dage_C_1 sits in level PSD_Monster_Dage at
    # 151382.9/-18714.8/77.6, i.e. 0.2 m / 30 m from the library point -> that is the level below.
    'boss.xiaohuanglong'     = @{ lv = 'PSD_Monster_Dage';        x = 151383;   y = -18715;    z = 47 }
    'boss.bishuijinjingshou' = @{ lv = 'BSD02_seq_JJS';           x = 97967.5;  y = -75928.6;  z = 20724.5 }
    'boss.zhizhuer'          = @{ lv = 'PSD_Monster_ZiZhuEr';     x = 122953.1; y = 11329.7;   z = -4458.1 }
    'boss.suixianfeng'       = @{ lv = 'HYS_Monster_HeavenRoad';  x = -2302.6;  y = 17796.6;   z = 34235.4 }
    'boss.suitongling'       = @{ lv = 'HYS_Monster_LavaPavement';x = 38903;    y = 11977;     z = 7189 }
    'boss.chongzongbing'     = @{ lv = 'PSD_Monster_HuangHuaGuan';x = 139011.8; y = 101356;    z = 45745.6 }
    'boss.yunliwu'           = @{ lv = 'HYS_Cpt060_Seq';          x = 22620;    y = 10578.1;   z = 12210 }
    'boss.jiuyelingzhijing'  = @{ lv = 'HYS_Monster_RoundAbout';  x = 35416.8;  y = 64431.5;   z = 36258.6 }
    'boss.qingbeilong'       = @{ lv = 'LYS_Seq_JianLong';        x = 18017.3;  y = -176030.6; z = -16611.8 }
    'boss.youshouchong'      = @{ lv = 'PSD_Monster_FoShouChong'; x = 150333.7; y = -52451.9;  z = -420.6 }
    'boss.zhubajie'          = @{ lv = 'PSD_Monster_ZhuBaJie';    x = 101639.7; y = -32078.9;  z = -11434.6 }
    'boss.chijinzhanche'     = @{ lv = 'HYS_Monster_JDS';         x = 51696.6;  y = -2989.1;   z = 26508.8 }
    'boss.yechawang'         = @{ lv = 'HYS_Monster_HHE';         x = -27929.2; y = 95112.4;   z = 39614.1 }
    'boss.wanglingguan'      = @{ lv = 'BYS_Seq_Cpt020_Seq020';   x = 106582.4; y = 94231;     z = 15130.2 }
    'boss.jinjiaxi'          = @{ lv = 'BYS_Monster_Xiniu';       x = 82584.2;  y = -31238.6;  z = 14806 }
    'boss.buyunlu'           = @{ lv = 'BYS_Seq_Cpt040_Seq020';   x = -50423.1; y = -90118.4;  z = 5537.4 }
    'boss.biyuanlang'        = @{ lv = 'BYS_Monster_Tanglang';    x = -30070.7; y = 142073.8;  z = 109033.8 }
    'boss.erjie'             = @{ lv = 'PSD_Monster_ErJie';       x = 125342.6; y = -86921.6;  z = 30359 }
    # 2026-09-28 correction: BYS_Monster_heimoshou is a ch6 sublevel (the same one the ShiZi row
    # uses); the ch4 HeiShouDaoRen is the PSD_WuLong unit -- see the note at boss.xiaohuanglong.
    'boss.heishoudaoren'     = @{ lv = 'PSD_Monster_WuLong';      x = 148463;   y = -43888;    z = 9601 }
    'boss.jiruhuokuairufeng' = @{ lv = 'HYS_Monster_JRHKRF';      x = 94042.6;  y = -69813.3;  z = 22629.4 }
    'boss.xinghongxian'      = @{ lv = 'BSD02_monster_XGX';       x = 200783.1; y = -44811.6;  z = 31971 }
    'boss.erlang'            = @{ lv = 'MS_b01_Cpt040_seq010';    x = 809063;   y = 797676;    z = 115552 }
    'boss.langbobo'          = @{ lv = 'BYS_Monster_Shiwa';       x = 67208.5;  y = -68621.7;  z = -2473.2 }
    # ---- filled 2026-09-28 from the mod's OWN native boss table -------------------------------
    # Source: the deployed WkAccess\game-coords.json (272 rows; the boss rows carry name + x/y/z,
    # id=0 map=0) -- the "native boss coordinate library" the main-story station notes refer to.
    # Every value was cross-checked against the actor dump: the matching actor instance sits
    # 0.0-10 m away and its class/level name names that boss ("PSD_Monster_ZhuBaJie" etc.), which
    # is how the level name below was derived. This is what finally filled the rows areas.json
    # (the third-party table) had no point for.
    'boss.fuban'             = @{ lv = 'HFM_DuJiaoXIan_Seq_Enter';x = 324;     y = -6204;    z = -2083 }  # LSP_dujiaoxian_C, 10.0 m
    'boss.huolingyuanmu'     = @{ lv = 'HYS_Monster_HeavenRoad';  x = -6074;   y = -3978;    z = 28752 }  # TAMER_hys_huolingsha_01_C, 0.2 m
    'boss.baizuchong'        = @{ lv = 'PSD_Monster_YouYan';      x = 146138;  y = -67201;   z = 5646 }   # TAMER_psd_youyan_02_C, 0.0 m
    'boss.shifu'             = @{ lv = 'HYS_Monster_HMS';         x = 91689;   y = -91818;   z = 29652 }  # TAMER_hys_hms_C, 0.3 m
    'boss.dutongling'        = @{ lv = 'BYS_Monster_Shitongling'; x = 1759;    y = 1422;     z = -492 }   # TAMER_sl_shitongling_01_C, 0.8 m
    'boss.shizi'             = @{ lv = 'BYS_Monster_heimoshou';   x = -24546;  y = 70049;    z = 2444 }   # TAMER_szlc_hms_C, 1.3 m
    'boss.tiaolangjiao'      = @{ lv = 'BYS_Monster_Yihuoshe';    x = 68924;   y = 68495;    z = 313 }    # TAMER_gycy_baiyi_04_C, 1.0 m
    'boss.dashengcanqu'      = @{ lv = 'ENDA02_Monster';          x = -9807;   y = -2285;    z = 6555 }   # TAMER_mgd_jsds_C, 0.2 m
    'boss.honghaier'         = @{ lv = 'HYS_Monster_HHE';         x = -27929;  y = 95112;    z = 39619 }  # TAMER_hys_honghaier_01a_C (same spot as YeChaWang)
    'boss.monv'              = @{ lv = 'PSD_Monster_HuangHuaGuan';x = 99803;   y = 95097;    z = 54355 }  # trigger TAMER_psd_zhusun_03_C, 0.08 m (story.json note)
}
$bossDrop = @(
    # --- one-off boss materials ---------------------------------------------------------------
    @{ item = 3925; boss = 'boss.fuban';             qty = 1 },   # tongtianjiao
    @{ item = 3925; boss = 'boss.dudidawang';        qty = 1 },
    @{ item = 3925; boss = 'boss.baiyanmojun';       qty = 1 },
    @{ item = 3928; boss = 'boss.huiyuemojun';       qty = 1 },   # yaoshengjiao
    @{ item = 3923; boss = 'boss.huangmei';          qty = 1 },   # wanxiangyuanguang
    # 3967 shiyun (识蕴) 2026-11-05 删除（用户口径：五蕴归剧情站点，不再进稀罕材料概览）。
    # 删掉的原文留档：@{ item = 3967; boss = 'boss.dashigandang'; qty = 1 },
    @{ item = 3918; boss = 'boss.xiaohuanglong';     qty = 1 },   # jiahaijin
    @{ item = 3926; boss = 'boss.dudidawang';        qty = 1 },   # dudigou
    @{ item = 3924; boss = 'boss.bishuijinjingshou'; qty = 1 },   # jinjingshoujiao
    @{ item = 3927; boss = 'boss.bishuijinjingshou'; qty = 3 },   # dalitiejiao (plus 1 chest)
    @{ item = 3905; boss = 'boss.suixianfeng';       qty = 1 },   # yehuojing
    @{ item = 3905; boss = 'boss.suitongling';       qty = 1 },
    @{ item = 3905; boss = 'boss.huolingyuanmu';     qty = 1 },
    @{ item = 3906; boss = 'boss.zhizhuer';          qty = 1 },   # lianlizhi
    @{ item = 3907; boss = 'boss.baiyanmojun';       qty = 1 },   # jinguangyanmou
    @{ item = 4025; boss = '';                       qty = 1 },   # hunping: still no source
    # --- xu-kong-jie 3310: the 10 chests come from section 3, these are the 9 named headmen ---
    @{ item = 3310; boss = 'boss.baizuchong';        qty = 1 },
    @{ item = 3310; boss = 'boss.chongzongbing';     qty = 1 },
    @{ item = 3310; boss = 'boss.monv';              qty = 1 },
    @{ item = 3310; boss = 'boss.shifu';             qty = 1 },
    @{ item = 3310; boss = 'boss.suitongling';       qty = 1 },
    @{ item = 3310; boss = 'boss.yunliwu';           qty = 1 },
    @{ item = 3310; boss = 'boss.jiuyelingzhijing';  qty = 1 },
    @{ item = 3310; boss = 'boss.suixianfeng';       qty = 1 },
    @{ item = 3310; boss = 'boss.huolingyuanmu';     qty = 1 },
    # --- xi-jin-xian 3953 enemy drops ---------------------------------------------------------
    @{ item = 3953; boss = 'boss.qingbeilong';       qty = 2 },
    @{ item = 3953; boss = 'boss.huangmei';          qty = 2 },
    @{ item = 3953; boss = 'boss.youshouchong';      qty = 1 },
    @{ item = 3953; boss = 'boss.zhubajie';          qty = 2 },
    @{ item = 3953; boss = 'boss.zhizhuer';          qty = 2 },
    @{ item = 3953; boss = 'boss.dudidawang';        qty = 2 },
    @{ item = 3953; boss = 'boss.baiyanmojun';       qty = 2 },
    @{ item = 3953; boss = 'boss.yunliwu';           qty = 1 },
    @{ item = 3953; boss = 'boss.huoyanshantudi';    qty = 2 },
    @{ item = 3953; boss = 'boss.chijinzhanche';     qty = 1 },
    @{ item = 3953; boss = 'boss.bishuijinjingshou'; qty = 1 },
    @{ item = 3953; boss = 'boss.yechawang';         qty = 1 },
    @{ item = 3953; boss = 'boss.wanglingguan';      qty = 2 },
    @{ item = 3953; boss = 'boss.shizi';             qty = 1 },
    @{ item = 3953; boss = 'boss.dutongling';        qty = 4 },
    @{ item = 3953; boss = 'boss.tiaolangjiao';      qty = 1 },
    @{ item = 3953; boss = 'boss.langbobo';          qty = 1 },
    @{ item = 3953; boss = 'boss.jinjiaxi';          qty = 1 },
    @{ item = 3953; boss = 'boss.buyunlu';           qty = 1 },
    # --- hong-ni-yun-tao 3954 enemy drops -----------------------------------------------------
    @{ item = 3954; boss = 'boss.baiyanmojun';       qty = 1 },
    @{ item = 3954; boss = 'boss.huoyanshantudi';    qty = 1 },
    @{ item = 3954; boss = 'boss.bishuijinjingshou'; qty = 1 },
    @{ item = 3954; boss = 'boss.honghaier';         qty = 1 },
    @{ item = 3954; boss = 'boss.wanglingguan';      qty = 1 },
    @{ item = 3954; boss = 'boss.erlang';            qty = 2 },
    # --- jin-chen-xin 3961 enemy drops --------------------------------------------------------
    @{ item = 3961; boss = 'boss.huangmei';          qty = 1 },
    @{ item = 3961; boss = 'boss.erjie';             qty = 1 },
    @{ item = 3961; boss = 'boss.baizuchong';        qty = 1 },
    @{ item = 3961; boss = 'boss.zhizhuer';          qty = 1 },
    @{ item = 3961; boss = 'boss.heishoudaoren';     qty = 1 },
    @{ item = 3961; boss = 'boss.dudidawang';        qty = 1 },
    @{ item = 3961; boss = 'boss.huiyuemojun';       qty = 2 },
    @{ item = 3961; boss = 'boss.baiyanmojun';       qty = 2 },
    @{ item = 3961; boss = 'boss.jiruhuokuairufeng'; qty = 1 },
    @{ item = 3961; boss = 'boss.xinghongxian';      qty = 1 },
    @{ item = 3961; boss = 'boss.yechawang';         qty = 2 },
    @{ item = 3961; boss = 'boss.wanglingguan';      qty = 2 },
    @{ item = 3961; boss = 'boss.biyuanlang';        qty = 1 },
    # --- xian-tian-kun-gang 3962 enemy drops --------------------------------------------------
    @{ item = 3962; boss = 'boss.xiaohuanglong';     qty = 1 },
    @{ item = 3962; boss = 'boss.huiyuemojun';       qty = 1 },
    @{ item = 3962; boss = 'boss.baiyanmojun';       qty = 1 },
    @{ item = 3962; boss = 'boss.yechawang';         qty = 1 },
    @{ item = 3962; boss = 'boss.erlang';            qty = 1 },
    @{ item = 3962; boss = 'boss.dashengcanqu';      qty = 1 }
)
# Persistent scene-object id of the boss itself -> what the whole-save state machine keys on.
# Discovered 2026-09-28 from the 006 save corpus (see docs 13.5/13.7): a boss's defeat is recorded
# as the gameplay tag  B1.SceneObj.Performer.State_Completed  (never fought = State_Waiting,
# plus State_Bowing/State_Showing for scripted story phases). The key is NOT the actor placement
# guid from the dump -- it is the hand-authored persistent id, e.g. "UGuid.PSD.LaoZhiZhu".
# ONLY rows verified by the corpus are listed here: the chapter-progress saves (before/after that
# boss's checkpoint) must show Waiting-or-nothing -> Completed and stay Completed afterwards.
# Rows without an entry keep an empty guid column and the menu keeps saying "state unknown".
# (2026-09-28: a row WITH a key but NO record in the save is now read as "not defeated" -- the state
#  table is global and permanent, a waiting boss also gets a record, so a missing record can only
#  mean the boss was never triggered. See RareMaterialOverview.ResolveBoss.)
$bossStateKey = @{
    'boss.erjie'          = 'UGuid.PSD.Erjie.Village'      # - - C C ... from the 01 ErJie checkpoint on
    'boss.baizuchong'     = 'UGuid.PSD.YouYan'             # level PSD_Monster_YouYan; C from 04 BaiZuChong
    'boss.youshouchong'   = 'UGuid.PSD.FSC01.foshouchong'  # FoShouChong = the right-hand worm; C from 05
    'boss.zhubajie'       = 'UGuid.PSD.BaJie.Mo'           # State_Waiting AT the 08 ZhuBaJie save -> C at 09
    'boss.zhizhuer'       = 'UGuid.PSD.LaoZhiZhu'          # LaoZhiZhu = the old spider; no record at 09 -> C from 10
    'boss.dudidawang'     = 'UGuid.ZYS.XieZi.Fight'        # State_Waiting AT the 13 DuDiDawang save -> C at 14
    'boss.huiyuemojun'    = 'UGuid.ZYS.MRXG'               # C from the 16 checkpoint on (medium confidence)
    # 2026-09-28: both of these came out of the same unit-table reading as the actor fix above.
    # XiaoHuangLong = the Dage unit (resId 3016). Corpus: State_Waiting AT the 06 XiaoHuangLong save
    # -> C from 07, and its Dage.NPC twin is already C at 06 (he is met as an NPC before the fight).
    # Live save: Completed while the bag holds jiahaijin 3918, which only this boss drops.
    'boss.xiaohuanglong'  = 'UGuid.PSD.Dage'
    # HeiShouDaoRen = the WuLong unit (resId 5001). Corpus: no record before, C from 03 on, i.e. the
    # 02 HeiShouDaoRen save is his checkpoint. WuLong.4H is his second (HuangHuaGuan) fight.
    'boss.heishoudaoren'  = 'UGuid.PSD.WuLong'
    # 2026-09-28: taken straight from the game's own boss-room table (FUStBossRoomConfigDesc, room
    # 4001 = map 40 / chapter 4), whose key list for that room is
    #   UGuid.PSD.BaiYanMoJun, UGuid.PSD.Dajie, UGuid.PSD.ErJie, UGuid.PSD.Sanjie, UGuid.PSD.Wumei
    # i.e. the Hundred-Eye Demon Lord plus the four spider sisters, exactly the room's boss set.
    # The tsv rows for him used to carry an EMPTY guid, which is why the menu said "state unknown".
    'boss.baiyanmojun'    = 'UGuid.PSD.BaiYanMoJun'
    # 2026-09-29: JiuYeLingZhiJing is a plain unit (the lingzhi plant that turns hostile when you
    # harvest it), so the game keys its record by the ACTOR PLACEMENT guid instead of a UGuid.*
    # name. Verified against the chapter-5 progress corpus:
    #   00 KaiPian / 08 HuoYanShanTuDi / 09 HongYinZhanChe -> no record at all
    #   10 JiuYeLingZhiJing -> B1.SceneObj.Performer.State_Completed, and it stays Completed
    #   in 11 SuiXianFeng / 12 HuoLingYuanMu / 13 ChiJinZhanChe / 17 HongHaiEr / 第六章00.
    # The same guid is the native placement row (resId 3058, TAMER Pds Lingzhijing 03a, ext
    # 305801) in GMMapStaticData.json, so the two sources agree.
    'boss.jiuyelingzhijing' = '1717274196393-6b25c5f04b1967cd5863e485d95e3cd9-TAMER_pds_lingzhijing_03a_C_1'
    # 2026-09-29: ChiJinZhanChe is the 4th chariot -- 01a/01b/01c are the brown/copper/silver ones
    # (all Completed long before). Corpus chapter-5 progress saves: 00 KaiPian has no ZhanChe key at
    # all; 09/12/13 carry only 01a/01b/01c; 第五章14 XianHongXing introduces
    # UGuid.HYS.ZhanChe.01d as State_Completed (+ BossControl.State_Idled) and 15/17/第六章00 keep it
    # Completed -- so 13 (ChiJinZhanChe) is its checkpoint and 01d is its key.
    'boss.chijinzhanche'    = 'UGuid.HYS.ZhanChe.01d'
    # 2026-09-29: TiaoLangJiao (6th chapter, level BYS_Monster_Yihuoshe). Key read out of the
    # player's own saves around the kill (RealtimeBackup 11-27-53 / 11-40-03 / 11-51-14 /
    # 12-02-31, same run):
    #   11-27-53 (WangLingGuan checkpoint)  -> NO Baishe record at all
    #   11-40-03 (written at the kill; the defeat line is 11:40:07 and the mod delays defeat
    #             announcements by 3.5 s, so the kill is ~11:40:03.5)
    #                                       -> present: Performer.State_Completed + BossControl.State_Fought
    #   11-51-14 / 12-02-31                 -> Performer.State_Completed + BossControl.State_Idled (stays)
    #   WangLingGuan (UGuid.BYS.WLG.01) in those same saves goes Waiting -> Completed and never
    #   carries Fought in this window, so the two bosses are cleanly separated.
    # (BossControl.State_Fought is a transient "fight running" marker; it drops back to Idled.)
    # Corpus (chapter-6 progress saves): 00 KaiPian and 01 WangLingGuan carry no BYS.Baishe record;
    # 02 TiaoLangJiao onward (03 / 04 / ... / 14, plus the post-ErLang save) all carry
    # Performer.State_Completed -- i.e. exactly the same shape as the other keys above.
    # NOTE: the code name says "Baishe" (white snake) while the boss is TiaoLangJiao and the level
    # is ...Yihuoshe -- unexplained; the before/after evidence above is what pins it.
    'boss.tiaolangjiao'     = 'UGuid.BYS.Baishe'
    # 2026-10-02: FuBan (chapter 2, the DuJiaoXian arena boss; the live unit name the game shows is
    # the other one, so the journal card and this level are the "FuBan" side of that pair). Key read
    # out of the player's own run, from the tightest before/after pair we have ever had for one of
    # these keys -- the game's realtime backups land ~20 s either side of the kill:
    #   RealtimeBackup 2026-10-02 12-31-50 : ABSENT  (384 ledger rows; the live log still shows
    #            [CombatGate] treating this boss as the live target at 12:31:56 = fight running)
    #   ArchiveSaveFile.1.sav 12:35:01     : PRESENT (390 rows). The mod's own defeat line is
    #            12:33:17 (DefeatSpeaker, via Evt_BGW_BeKilled), so the key appeared inside that
    #            20 s window and it is the ONLY UGuid.* key the whole 12:09:13 -> 12:35:01 diff
    #            adds around that kill.
    #   Same save, state machine: UGuid.LSH.DuJiaoXian = Performer.State_Completed +
    #            BossControl.State_Idled -- exactly the shape every other killed boss shows here.
    #   Independent older confirmation: the rare-material evidence doc already used this very key
    #            on 2026-10-01 as the NEGATIVE control (absent in a 2nd-cycle save where this boss
    #            was not killed that cycle, while journal card 213001 read stage=1 = history only).
    # NOTE: the namespace does NOT match the level asset (HFM_DuJiaoXIan_Seq_Enter vs UGuid.LSH.*),
    # which is why the before/after pair above -- not the name -- is what pins it.
    'boss.fuban' = 'UGuid.LSH.DuJiaoXian'
    # 2026-10-14: the three YeHuoJing (3905) sources -- SuiXianFeng / SuiTongLing / HuoLingYuanMu.
    # These three are plain TAMER_* unit actors, so the game keys their death record by the ACTOR
    # PLACEMENT guid (same shape as boss.jiuyelingzhijing above), never by a UGuid.* name. That is
    # why the official room table (FUStBossRoomConfigDesc) has no key for them and why every earlier
    # "UGuid.*" hunt came up empty for this chapter's bosses. Keys pinned 2026-10-14 by the 006
    # chapter-5 progress corpus (journal-card flip = ground truth for "killed between these two
    # saves") plus the repo's own actor dump (_saves-probe\audit\all-guids-dedup.jsonl, the same dump
    # the coordinate column came from) and the realtime-backup diff of the player's own kill:
    #   boss.suixianfeng  : card 502008 absent at 11 SuiXianFeng -> stage 1 at 12 HuoLingYuanMu, and
    #     the death ledger gains EXACTLY ONE row in that window: this guid. The actor sits 0.0 m from
    #     the row coordinates (-2302.6, 17796.6, 34235.4), i.e. the coordinates ARE this actor.
    #   boss.huolingyuanmu: card 502014 absent at 12 -> stage 1 at 13, ledger gains EXACTLY ONE row:
    #     this guid; the actor sits 0.2 m (x/y) from the row coordinates. Independent third leg: the
    #     player's own live run (RealtimeBackup 19-10-33 -> ArchiveSaveFile.6.sav 19-22-18, kill
    #     logged by the mod at 19:22:16.999 as the ONLY boss kill of that window) adds exactly this
    #     guid and nothing else in the UGuid/placement namespace.
    #   boss.suitongling  : card 502009 absent at 05 -> stage 1 at 06. That ledger window is a batch
    #     (27 rows), so it is NOT a unique pin -- the second leg is the state machine: the key has no
    #     record at 05 and reads Performer.State_Completed from 06 on, and the actor name
    #     (ShiTongLing) + level (HYS_Monster_LavaPavement) + the coordinate row (38903/11977/7189,
    #     already matched to TAMER_HFM_ShiTongLing_02a_C in docs 12.5) all agree. Present in the
    #     player's live save, where this boss is killed -- so the in-game check below covers it.
    # All three guids are byte-identical in the corpus save, the player's live save and the actor
    # dump (authored placement ids, not per-machine generated ones).
    # ACCEPTANCE (2026-10-14, not yet run in game): open the chapter-5 overview; the mod must log
    #   "[RareMaterialOverview] boss <death-ledger verdict>" lines reading "defeated this cycle" for
    # HuoLingYuanMu and SuiTongLing (both killed this cycle). A wrong key cannot say "not defeated"
    # for a boss the player has actually killed, so a mismatch shows up immediately.
    'boss.suixianfeng'      = '1714507806378-719bd9374ae623ee09ed3983024db13e-TAMER_hys_shixianfeng_02_C_8'
    'boss.suitongling'      = '1706805878970-DESKTOP-GSDCSVP-A1795E7D4C778FBA4D98F5BFFC21491F-TAMER_HFM_ShiTongLing_02a_C_3'
    'boss.huolingyuanmu'    = '1711138879479-9e32b8e14da7f3bc483c9f9afabc8e60-TAMER_hys_huolingsha_01_C_1'
    # 2026-10-14: the rest of the boss rows that used to read "state unknown". Same two-leg
    # method as the YeHuoJing trio above, but anchored on the JOURNAL CARD: for every boss the
    # 1st-cycle per-boss checkpoint corpus (_saves-probe\<1st-cycle boss-checkpoint corpus>) contains a window where
    # that boss's card goes 0/None -> stage 1, and whatever boss-shaped key the save gains in that
    # very window is that boss's record. Every name below was then cross-checked against the level
    # or the actor coordinate the tsv row already carries.
    #   boss.huangmei      card 303004 flips at ch3-folder-20 -> ch4-folder-00; the window adds
    #     LYS.HuangMei.Small and LYS.HuangMei.Big (the fight's two phases; rooms 3001/3002 of the
    #     game's own boss-room table). Small is the phase-1 key, and the two never appear apart.
    #   boss.dashigandang  card 603001 flips at ch6-folder-11 -> 12; the only UGuid.* that window adds is
    #     SL.sgd (sgd = ShiGanDang); the other 43 rows are player/trash units.
    #   boss.bishuijinjingshou  card 703001 flips at ch5-folder-15 -> 16; the window adds exactly one row:
    #     BSD.JJS (room 7001 of the boss-room table lists the same key).
    #   boss.chongzongbing card 402009 flips at ch4-folder-10 -> 11; that window adds PSD.JCZB, and the
    #     actor dump puts TAMER_psd_jiachongzongbing_02_C_1 0.0 m from this row's own coordinates
    #     -- the unit spawned there is the "jia" (fake) insect general, and "jczb" is that unit's
    #     asset prefix (00Main/VFX/Characters/PSD/PSD_jiachongzongbing/...).
    #   boss.monv          the same window adds no UGuid.* naming a mushroom, but the actor dump puts
    #     TAMER_psd_zhusun_03_C_1 8.4 m from this row's coordinates (zhusun = a fungus), and that
    #     ACTOR PLACEMENT guid is what the ledger gains -- the same shape as boss.jiuyelingzhijing.
    #     PSD.WLG (also new in that window) was rejected: "wlg" is WangLingGuan's asset prefix
    #     (00Main/VFX/Cutscenes/PSD/NG_psd_wlg_*), i.e. a chapter-4 cutscene flag, not a mushroom kill.
    #   boss.shifu         card 502003 flips at ch5-folder-04 -> 05; window adds HYS.HMS.Outside (HMS is
    #     this row's own level, HYS_Monster_HMS). HYS.HMS.Inside belongs to an earlier story beat.
    #   boss.yunliwu       card 502004 flips TWICE, in two independent playthroughs inside the corpus
    #     (ch5-folder-05 -> 06 and ch5-folder-07 -> 08); both windows add exactly HYS.YunLiWu + HYS.WuLiYun.
    #     The pair is one fight, so either key flips with the kill; two windows agreeing is why this
    #     one is trusted even though the first of them is a 27-row batch.
    #   boss.qingbeilong   card 302004 flips at ch3-folder-07 -> 08; window adds LYS.JianLong.Fight, which
    #     the chest overview has already used since 2026-10-01 (ChestOverview.ArenaBossKey) -- an
    #     independent third leg.
    #   boss.huoyanshantudi card 503002 flips at ch5-folder-08 -> 09 and that window adds exactly one row:
    #     HYS.TuDi.YS. Room 5004 also lists HYS.TuDiGong, but a 100%-cleared save keeps TuDiGong
    #     Waiting forever (the warning at the top of _saves-probe\rare-gen\fill-boss-keys.ps1) while
    #     TuDi.YS is the one that flips.
    #   boss.yechawang / boss.honghaier  cards 503004/503003 both flip at ch5-folder-17 -> ch6-folder-00 and
    #     that window adds exactly HYS.YeChaWang + HYS.HongHaiEr: a two-key/two-boss window, matched
    #     by name (the two are the same fight).
    #   boss.wanglingguan  card 602001 flips at ch6-folder-01 -> 02; exactly one new row: BYS.WLG.01
    #     (room 9801 lists the same key).
    #   boss.dutongling    card 602006 flips at ch6-folder-03 -> 04; that window adds BYS.Shitongling.01
    #     through .04 together (four instances of the same headman). The row carries .01; all four
    #     flip in the same window in every corpus playthrough, so .01 is a faithful proxy.
    #   boss.langbobo      card 602008 flips at ch6-folder-07 -> 08; one new row: SZLC.Wa.01 (room 9804).
    #   boss.jinjiaxi      card 602002 flips at ch6-folder-06 -> 07; one new row: BYS.Xiniu (room 9802).
    #   boss.buyunlu       card 602004 flips at ch6-folder-08 -> 09; one new row: BYS.Xuelu (room 9803).
    #   boss.jiruhuokuairufeng  card 502001 flips at ch5-folder-05 -> 06 (a 27-row batch); that window
    #     adds HYS.JiRuHuo01 + HYS.KuaiRuFeng01, exactly the pair room 5002 lists, and this row is it.
    #   boss.xinghongxian  card 502005 flips at ch5-folder-14 -> 15; window adds HYS.XianGongXing +
    #     HYS.XingGongXian (room 7002 lists both spellings; one fight, one pair).
    #   boss.erlang        card 603003 flips at ch6-folder-12 -> 13; window adds EndB.YangJian (plus its
    #     FTXD/CGTW/DWTW/GMTW/ZZTW sub-objects). YangJian is the boss's other name.
    #   boss.shizi / boss.biyuanlang  cards 602007 / 602003 flip at ch6-folder-10 -> 11 and ch6-folder-09 -> 10,
    #     and those two windows add NOTHING to the death ledger: both bosses are scene-object
    #     performers, so the game records them in the state machine only.
    #       boss.shizi      -> UGuid.BYS.HMS.02 (HMS = the level this row already carries,
    #                          BYS_Monster_heimoshou / TAMER_szlc_hms_C; .01 is the earlier meeting)
    #       boss.biyuanlang -> UGuid.BYS.TangLang (the row's level is BYS_Monster_Tanglang)
    #     Both are absent in every save of the playthrough up to their own checkpoint and Completed
    #     from it onwards (corpus ids 94/95), so they are genuine kill transitions, not the
    #     "a non-waiting performer is born Completed" trap. That trap is real for ACTOR PLACEMENT
    #     guids: in the player's own save the SuiXianFeng placement guid reads Completed although
    #     that boss has never been killed this cycle (card 502008 absent). That is exactly why
    #     ResolveBoss consults the state machine only for the keys listed in
    #     RareMaterialOverview.SmOnlyBossKeys, and those two names are the whole list.
    #   NOT filled on purpose: boss.dashengcanqu (the final boss). Its arena keys MGD.JSDS / .P2 are
    #     already Completed in the ch6-folder-12 save of the corpus -- they open the arena, they do not
    #     record the kill -- and the corpus holds no save written after that fight, so there is no
    #     transition to pin. Leave it unknown until a before/after pair exists (same rule as above).
    'boss.huangmei'            = 'UGuid.LYS.HuangMei.Small'
    'boss.dashigandang'        = 'UGuid.SL.sgd'
    'boss.bishuijinjingshou'   = 'UGuid.BSD.JJS'
    'boss.chongzongbing'       = 'UGuid.PSD.JCZB'
    'boss.monv'                = '1716412099559-b70e6a6d4943ee22a64b37bbb5f220d6-TAMER_psd_zhusun_03_C_1'
    'boss.shifu'               = 'UGuid.HYS.HMS.Outside'
    'boss.yunliwu'             = 'UGuid.HYS.YunLiWu'
    'boss.qingbeilong'         = 'UGuid.LYS.JianLong.Fight'
    'boss.huoyanshantudi'      = 'UGuid.HYS.TuDi.YS'
    'boss.yechawang'           = 'UGuid.HYS.YeChaWang'
    'boss.honghaier'           = 'UGuid.HYS.HongHaiEr'
    'boss.wanglingguan'        = 'UGuid.BYS.WLG.01'
    'boss.dutongling'          = 'UGuid.BYS.Shitongling.01'
    'boss.langbobo'            = 'UGuid.SZLC.Wa.01'
    'boss.jinjiaxi'            = 'UGuid.BYS.Xiniu'
    'boss.buyunlu'             = 'UGuid.BYS.Xuelu'
    'boss.jiruhuokuairufeng'   = 'UGuid.HYS.JiRuHuo01'
    'boss.xinghongxian'        = 'UGuid.HYS.XianGongXing'
    'boss.erlang'              = 'UGuid.EndB.YangJian'
    # state-machine-only keys (see RareMaterialOverview.SmOnlyBossKeys)
    'boss.shizi'               = 'UGuid.BYS.HMS.02'
    'boss.biyuanlang'          = 'UGuid.BYS.TangLang'
}
# Journal card id (ResB1.CardDesc.Id) per boss -> the game's own "have I beaten this thing" ledger.
# 2026-09-28 night: RoleDataCS.f8 RoleCollection.f1 MonsterCollectionList is the monster journal
# (ying shen tu); the game pushes CollectionStage=Story1(1) in CSRpc.HandleActorKillUnitReq and
# only FirstSight(0) in HandleActorUnitEncounterReq, so entry-present + stage>=1 == "killed at
# least once".
# Mapping was done by exact Chinese-name match against CardDesc (203 rows) and then CHECKED against
# the chapter the tsv already assigns to that boss; the card id's leading digits encode the chapter
# (10=1st, 20/21=2nd, 30=3rd, 40=4th, 50=5th, 60=6th, 70=Bishuidong(5th), 80=Ziyunshan(4th)).
# DROPPED on purpose:
#   boss.tiaolangjiao  -> the only card named TiaoLangJiao is 103003 (1st chapter) while the tsv row
#                         is a 6th-chapter boss; no 6th-chapter card with that name exists.
#   boss.chijinzhanche / boss.jiuyelingzhijing / boss.monv -> no card with that exact name.
$bossCard = @{
    'boss.baiyanmojun'       = 403007
    'boss.baizuchong'        = 402001
    'boss.bishuijinjingshou' = 703001
    'boss.biyuanlang'        = 602003
    'boss.buyunlu'           = 602004
    'boss.chongzongbing'     = 402009
    'boss.dashengcanqu'      = 603002
    'boss.dashigandang'      = 603001
    'boss.dudidawang'        = 803001
    'boss.dutongling'        = 602006
    'boss.erjie'             = 403001
    'boss.erlang'            = 603003
    'boss.fuban'             = 213001
    'boss.heishoudaoren'     = 402011
    'boss.honghaier'         = 503003
    'boss.huangmei'          = 303004
    'boss.huiyuemojun'       = 803002
    'boss.huolingyuanmu'     = 502014
    'boss.huoyanshantudi'    = 503002
    'boss.jinjiaxi'          = 602002
    'boss.jiruhuokuairufeng' = 502001
    'boss.langbobo'          = 602008
    'boss.qingbeilong'       = 302004
    'boss.shifu'             = 502003
    'boss.shizi'             = 602007
    'boss.suitongling'       = 502009
    'boss.suixianfeng'       = 502008
    'boss.wanglingguan'      = 602001
    'boss.xiaohuanglong'     = 402012
    'boss.xinghongxian'      = 502005
    'boss.yechawang'         = 503004
    'boss.youshouchong'      = 402010
    'boss.yunliwu'           = 502004
    'boss.zhizhuer'          = 403003
    'boss.zhubajie'          = 403002
}
foreach ($b in $bossDrop) {
    $key = $b.boss
    $info = NS 'boss.info'
    if ($b.qty -gt 1) { $info = (NS 'boss.dropQty') -f $b.qty }
    $ga = $null
    if ($key -and $bossActor.ContainsKey($key)) { $ga = $bossActor[$key] }
    $sk = ''
    if ($key -and $bossStateKey.ContainsKey($key)) { $sk = $bossStateKey[$key] }
    $cd = ''
    if ($key -and $bossCard.ContainsKey($key)) { $cd = $bossCard[$key] }
    $bp = $null
    if ($key -and $bossArena.ContainsKey($key)) {
        $bp = $bossArena[$key]
    } elseif ($key -and $N.ContainsKey($key) -and $bossByName.ContainsKey((NS $key))) {
        $bp = $bossByName[(NS $key)]
    }
    if ($bp) {
        $ch = 0
        if ($bp.ch) { $ch = $bp.ch } else { $ch = $mapChapter[[int]$bp.map] }
        if (-not $ch) { Write-Host "  WARN boss $key chapter unknown (map $($bp.map))"; $ch = 0 }
        $arena = $bp.name
        if ($N.ContainsKey($arena)) { $arena = NS $arena }
        $bname = NS $key
        # "HuoYanShan - HuoYanShanTuDi" reads like a stutter: when the boss name already starts
        # with the arena name, keep the name alone.
        if ($bname.StartsWith($arena)) { $place = $bname }
        else { $place = "$arena" + (NS 'boss.arena') + $bname }
        # game-native actor (level + coordinates) wins over the community point when we have it
        $lvl = ''; $x = $bp.x; $y = $bp.y; $z = $bp.z
        if ($ga) { $lvl = $ga.lv; $x = $ga.x; $y = $ga.y; $z = $ga.z }
        Add-Row $b.item $ch 'boss' $lvl $place $sk $x $y $z '' '' 0 $info $cd
    } elseif ($key -and $bossPlaceOnly.ContainsKey($key)) {
        $po = $bossPlaceOnly[$key]
        $lvl = ''; $x = 0; $y = 0; $z = 0
        if ($ga) { $lvl = $ga.lv; $x = $ga.x; $y = $ga.y; $z = $ga.z }
        Add-Row $b.item $po.ch 'boss' $lvl (NS $po.place) $sk $x $y $z '' '' 0 $info $cd
    } else {
        Add-Row $b.item 0 'boss' '' (NS 'boss.unknown') '' 0 0 0 '' '' 0 (NS 'boss.infoUnknown')
    }
}
# xingyun 3966 (wu-yun pill ingredient). 2026-09-28: the source is now identified -- it is a
# world interactive scene object, asset  InteractiveObjUnits/HFS/HFS_Tudipo_Yun.uasset
# (Tudipo = the shrine granny, Yun = the yun pill), and that asset has exactly THREE instances
# in the whole game (ch1 colour-yun, ch3 thought-yun, ch4 action-yun 3966):
#   HFS01_Item_Start        1713372420548-aec0ca464e4370cea0146f9d1af89370-HFS_Tudipo_Yun_C_1
#   LYS_Item_theGreatBuddah 1713439059250-aec0ca464e4370cea0146f9d1af89370-HFS_Tudipo_Yun_C_1
#   PSD_Item_XiShuaiDaTing  1713446270874-aec0ca464e4370cea0146f9d1af89370-HFS_Tudipo_Yun_C_1  <- this row
# Cross-checks: story.json already records colour-yun's live interact anchor as -47792,-1311,-2473,
# which is the ch1 instance to one decimal; CommDropRuleDesc has 1040/1042/1043 -> 3963/3965/3966
# (colour/thought/action yun), i.e. exactly the three rules whose drops are NOT from a boss.
# NOTE: this actor carries no BUC_CollectionData, so the collect judge cannot read its state.
# 2026-09-28 night: the bag fallback was WRONG and is gone (materials get consumed/crafted/handed in,
# so "how many are in the bag right now" can go back to 0 after you already took it -- the menu
# would flip 已获取 -> 未获取).  The durable record is the QUEST STAGE: FUStTaskStageDesc 1400004
# is "土地婆-收集「行蕴」", and RoleCs.Task.QuestList holds {1400004 -> QuestStage.Finished} once
# the item is picked up (live save proof: 1400001/1400003/1400004 all Finished, 1400005 absent,
# matching "four yun taken, 识蕴 not").  Task stages are one-way, so the verdict never flips back.
# 2026-11-05 用户要求把这行**从概览里删掉**（原话：「直接把稀罕材料概览里面的五蕴删掉吧，
# 有主线站点提醒玩家收集五蕴了」）。story.json 的剧情站点已有 色/受/想/行/识 五条（带坐标和
# 走法），概览不再重复。下面这行 Add-Row 保留原文作考据留档，**不要再执行**。
# Add-Row 3966 4 'collect' 'PSD_Item_XiShuaiDaTing' (NS 'place.xingyun') '1713446270874-aec0ca464e4370cea0146f9d1af89370-HFS_Tudipo_Yun_C_1' 107512.7 -12876.9 -10663.6 '' '' 0 (NS 'collect.infoGuide') '' '1400004'

# ---- 6) wines & wine food: the "jiu yu jiushi" batch, 39 rows (2026-10-11) -------------------
# User request 2026-10-11: catalog every wine (2001-2012 / 2019-2024) and every wine-soak item
# (2301-2329) into the mod, grouped by chapter, with the 17 rows that HAVE a world spot carrying
# the spot's coordinates (so Enter = navigate/teleport) and the other 22 rows carrying one line of
# prose instead (Enter = read that line).  The reviewed Chinese plan document lives in
# E:\mod\_research_wine_tmp\ (wine-and-wine-food landing plan).
#
# **These ids are deliberately NOT added to $roster.** $itemName/$itemTier above are built from
# every ItemDesc row, so Add-Row can name them and read their tier from ItemDesc.f6 anyway, while
# adding them to $roster would make sections 3 and 4 spit out a SECOND, differently-worded row for
# the same item (the chest loop words its place from chest-overview.tsv, and the shop loop would
# pick up the 250102/250103 shelves -- which sit in $groupChapter with the wrong chapter and the
# price/unlock wording the user explicitly does not want here).  Keeping $roster untouched is also
# what keeps the pre-existing 136 rows byte-identical after the rebuild.
#
# Row tuple = (item, ch, kind, level, place, guid, x, y, z, shopgroup, goodsid, limit, info):
#   kind = wine   6 vats (world pickup) + 2 that have no world spot at all (2001 coconut wine is
#                 in the bag from the start; 2024 bitter wine is a gauntlet reward)
#   kind = chest  11 treasure boxes
#   kind = shop   7 shelves (6 at Shenhou in Liu-Liu-Cun, 1 at Shizhongren)
#   kind = bag    13 wine-soak items judged by "is it in the bag's item list" (see
#                 RareMaterialOverview.ResolveBag; the 2026-10-11 save proof is plan section 3.1)
# Every place string and every one-liner lives in tools\rare-names.tsv (this file stays ASCII):
#   place.wine.<id> / place.winefood.<id> / info.<id>   (shop rows carry info.<id>, not a price)
#
# Identity evidence (all offline):
#   * WineDesc has rows for all ten wines above; 2001..2021 carry series id f2 (2000 = the coconut
#     line), 2009/2011/2012/2019/2020/2022/2023/2024 carry NO f2 -> series 0 -> judged by exact id.
#     Wines are permanent unlocks (PlayerBag.AddWine de-dupes by series), so the judge is the bag's
#     WINE LIST, never the scene-object state machine: all six vats sit at
#     B1.SceneObj.Trigger.State_UnTriggered in every save we have, picked or not.
#   * The soak items (2301-2329) read "after drinking, for a while..." and carry f7; wines
#     (2001-2024) do not.  That is the same test that identified 2010 in the old section 6.
#   * Vat identity: the community point table (areas.json) names the exact vat spot with the item's
#     own name, 1.9-5.1 m away -- JiuSpawner_05/13/10/07/16/09 vs 2010/2009/2019/2011/2023/2012.
#   * Chest rows reuse the persistent-ECS guids the chest scan already uses, so
#     ChestOverview.InteractDone (live interact state, persistent table fallback) judges them with
#     no new code.  NOTE 2306 sits in LYS_Item_Jianlong, one of the four arena levels
#     (ChestOverview.ArenaBossKey) -- its verdict therefore comes from the boss ledger, exactly as
#     the chest overview already reports it.
#   * Shop rows: goods id -> shop id from ShopItemGroupDesc (f1 = shop, f2 = goods): 250303 -> 2503;
#     250101 -> 2501; 250111 -> 250102; 250106 -> 250103; 250109/250112 -> 250105; 250108 -> 250106.
#     tsv limit is 1 for every one of them (the user's wording is per-shelf "can I still buy it",
#     which is what ResolveShop reads off StoreNum); 2307/2312 are append-type shelves worth 3 buys
#     per cycle, and the shelf verdict simply turns back to "can buy" when the game restocks.

$wineSpot = @(
    @{ item = 2010; ch = 2; lv = 'HFM02_Start_Item_Treasure';
       guid = '1721234900417-6b25c5f04b1967cd5863e485d95e3cd9-BP_JiuSpawner_05_C_1'
       x = -55813.9;   y = -64722.7;   z = 4057 },
    @{ item = 2009; ch = 3; lv = 'LYS_Item_Treasure_FrontMountain';
       guid = '1721237063740-6b25c5f04b1967cd5863e485d95e3cd9-BP_JiuSpawner_13_C_1'
       x = -34154.4;   y = -265135.2;  z = -28070.8 },
    @{ item = 2019; ch = 3; lv = 'LYS_Item_Treasure_OutsideTemple';
       guid = '1721238832773-6b25c5f04b1967cd5863e485d95e3cd9-BP_JiuSpawner_10_C_1'
       x = -144785.5;  y = -255473.8;  z = -33181.2 },
    @{ item = 2011; ch = 4; lv = 'PSD_Item_Treasure_Erceng';
       guid = '1721241083118-6b25c5f04b1967cd5863e485d95e3cd9-BP_JiuSpawner_07_C_1'
       x = 110808.2;   y = -62010.2;   z = 1334.3 },
    @{ item = 2023; ch = 4; lv = 'PSD_Item_Treasure_HuangHuaGuan';
       guid = '1721241362636-6b25c5f04b1967cd5863e485d95e3cd9-BP_JiuSpawner_16_C_1'
       x = 99051.6;    y = 90905.8;    z = 54462.4 },
    @{ item = 2012; ch = 5; lv = 'HYS_Item_Treasure_LuoChaPalace';
       guid = '1721241711467-6b25c5f04b1967cd5863e485d95e3cd9-BP_JiuSpawner_09_C_1'
       x = -11567.3;   y = 38726.4;    z = 19434.7 }
)
foreach ($w in $wineSpot) {
    Add-Row $w.item $w.ch 'wine' $w.lv (NS ("place.wine." + $w.item)) $w.guid $w.x $w.y $w.z '' '' 0 ''
}
# No world spot: 2001 (in the bag from the start, upgrades at Shenhou) and 2024 (gauntlet reward).
$wineNoSpot = @( @{ item = 2001; ch = 1 }, @{ item = 2024; ch = 6 } )
foreach ($w in $wineNoSpot) {
    Add-Row $w.item $w.ch 'wine' '' '' '' 0 0 0 '' '' 0 (NS ("info." + $w.item))
}

$wineFoodChest = @(
    @{ item = 2309; ch = 2; lv = 'HFM02_Temple_Item_Treasure';
       guid = '1720975686906-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_07a_C_3'
       x = -71737.961; y = 34229;        z = -4906.891 },
    @{ item = 2310; ch = 2; lv = 'HFM02_Village_Item_Treasure';
       guid = '1720977042653-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_1'
       x = -40212.598; y = -20077.221;   z = 1676.970 },
    @{ item = 2318; ch = 2; lv = 'HFM02_MountainVillage_Item_Treasure';
       guid = '1720985632455-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_2'
       x = -66729.438; y = 53787.543;    z = -616.314 },
    @{ item = 2304; ch = 3; lv = 'LYS_Item_Treasure_QuietLake';
       guid = '1721158720379-719bd9374ae623ee09ed3983024db13e-BPO_TreasureBox_05a_C_1'
       x = 364292.188; y = -332885.875;  z = -17616.895 },
    @{ item = 2306; ch = 3; lv = 'LYS_Item_Jianlong';
       guid = '1709821780451-08410ba74bd7970c2709dc88f879b6cc-BPO_TreasureBox_01_C_1'
       x = 17366.264;  y = -177740.203;  z = -17067.008 },
    @{ item = 2311; ch = 3; lv = 'LYS_Item_Treasure_LeiYinTemple';
       guid = '1717098241972-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_5'
       x = -228644.797; y = -169853.141; z = -21188.984 },
    @{ item = 2314; ch = 4; lv = 'PSD_Item_Treasure_Erceng';
       guid = '1717168455381-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_JiaSi_07a_C_5'
       x = 112316;     y = -32699.521;   z = 281.631 },
    @{ item = 2319; ch = 4; lv = 'PSD_Item_Treasure_Yiceng';
       guid = '1717165871733-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_1'
       x = 143519.391; y = -59160.012;   z = 12000.161 },
    @{ item = 2315; ch = 4; lv = 'PSD_Item_Treasure_HuangHuaGuan';
       guid = '1717181233984-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_1'
       x = 129339.992; y = 55508.258;    z = 33778.910 },
    @{ item = 2317; ch = 5; lv = 'HYS_Item_Treasure_LuoChaPalace';
       guid = '1717276370206-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_1'
       x = -3538.316;  y = 40920.320;    z = 18627.736 },
    @{ item = 2305; ch = 5; lv = 'HYS_Item_Treasure_Ashforest';
       guid = '1717262919565-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_1'
       x = 88402.977;  y = -106912.312;  z = 28237.408 }
)
foreach ($c in $wineFoodChest) {
    Add-Row $c.item $c.ch 'chest' $c.lv (NS ("place.winefood." + $c.item)) $c.guid $c.x $c.y $c.z '' '' 0 ''
}

$wineFoodShop = @(
    @{ item = 2316; ch = 2; shop = 2503;   goods = 250303 },   # Shizhongren
    @{ item = 2307; ch = 3; shop = 2501;   goods = 250101 },   # Shenhou
    @{ item = 2312; ch = 3; shop = 250102; goods = 250111 },
    @{ item = 2022; ch = 4; shop = 250103; goods = 250106 },
    @{ item = 2020; ch = 6; shop = 250105; goods = 250109 },
    @{ item = 2302; ch = 6; shop = 250105; goods = 250112 },
    @{ item = 2301; ch = 6; shop = 250106; goods = 250108 }
)
foreach ($s in $wineFoodShop) {
    Add-Row $s.item $s.ch 'shop' '' (NS ("place.winefood." + $s.item)) '' 0 0 0 $s.shop $s.goods 1 (NS ("info." + $s.item))
}

# kind=bag: judged by the bag item list; the one place string here (2324, six-six village) is a
# region hint only -- it is NOT a coordinate and gets no navigate/teleport action.
$wineFoodBag = @(
    @{ item = 2323; ch = 1 },   # danzhongzhu
    @{ item = 2325; ch = 1 },   # nenyuou
    @{ item = 2326; ch = 1 },   # tieguyinshen
    @{ item = 2327; ch = 1 },   # qingshangu
    @{ item = 2303; ch = 3 },   # guilei
    @{ item = 2324; ch = 3; place = 'place.winefood.2324' },
    @{ item = 2313; ch = 4 },   # daomadugou
    @{ item = 2322; ch = 4 },   # shuangguanxue
    @{ item = 2308; ch = 4 },   # bulaoteng
    @{ item = 2320; ch = 4 },   # qingxudaoguo
    @{ item = 2321; ch = 5 },   # huoyandantou
    @{ item = 2328; ch = 6 },   # jiuqiuju
    @{ item = 2329; ch = 6 }    # roujiao
)
foreach ($b in $wineFoodBag) {
    $place = ''
    if ($b.ContainsKey('place')) { $place = NS $b.place }
    Add-Row $b.item $b.ch 'bag' '' $place '' 0 0 0 '' '' 0 (NS ("info." + $b.item))
}

# ---- write (UTF-8 NO BOM: a BOM would corrupt the first column name) ------------------------
$enc = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllLines($outTs, $rows, $enc)

Write-Host "wrote $outTs  rows=$($rows.Count - 1)"
foreach ($k in ($stat.Keys | Sort-Object)) { Write-Host ("  {0,-8} = {1}" -f $k, $stat[$k]) }
