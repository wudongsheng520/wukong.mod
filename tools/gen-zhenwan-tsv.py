# -*- coding: utf-8 -*-
"""生成 zhenwan-overview.tsv（40 行，12 列）。

数据来源（全部离线、只读）：
  · 珍玩清单 40 件 = `EquipDesc.f2==7`（2026-11-06 已核）
  · 宝箱类 11 件坐标 = `_saves-probe\\audit\\chest-final.tsv` 里 rewardDropId(92xxx→160xx) 对出来的那一行
    （92xxx→160xx 的对应来自 `CommDropRuleDesc`：f1=92xxx f8{160xx}=必得；规则表见 docs 附录）
  · boss 类坐标 = `areas.json` 的 boss/toumu 点（与精魄概览同一套第三方点位）
  · 商店类 = `ShopItemGroupDesc` 反查：250114 → 组 9101（第一回土地庙商店）、250301 → 组 2503（石中人）
  · anchor = 同图最近的土地庙（`areas.json` teleport 点，水平距离取整米）；
    宝箱类沿用 `chest-overview.tsv` 同一 guid 的 nm（与宝箱概览逐字一致，玩家能对上号）

用法：python gen-zhenwan-tsv.py [--write]
不带 --write 只打印，不写文件。
"""
import json
import os
import sys

# 2026-11-06 归档进仓库：仓库根＝本文件上一级，不再写死 E:\ 盘绝对路径
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "csharp", "WkAccess", "zhenwan-overview.tsv")

MAP_CH = {10: 1, 20: 2, 25: 2, 30: 3, 31: 3, 40: 4, 50: 5, 70: 5, 80: 4, 98: 6}
KIND_ORDER = {"boss": 0, "chest": 1, "shop": 2, "farm": 3, "cond": 4, "rush": 5, "dlc": 6}

with open(os.path.join(ROOT, "csharp", "WkAccess", "areas.json"), encoding="utf-8") as f:
    AREAS = json.load(f)

CHEST = {}
with open(os.path.join(ROOT, "csharp", "WkAccess", "chest-overview.tsv"), encoding="utf-8-sig") as f:
    head = f.readline().rstrip("\r\n").split("\t")
    for line in f:
        parts = line.rstrip("\r\n").split("\t")
        if len(parts) < len(head):
            continue
        row = dict(zip(head, parts))
        CHEST[row["guid"]] = row


def nearest_shrine(mapid, x, y):
    """同图最近的土地庙（只用 teleport 点，水平距离）。返回 (名字, 米)。"""
    best, bestd = None, float("inf")
    for area in AREAS:
        if area["map"] != mapid:
            continue
        for pt in area["points"]:
            if pt["category"] != "teleport":
                continue
            d = ((pt["x"] - x) ** 2 + (pt["y"] - y) ** 2) ** 0.5
            if d < bestd:
                best, bestd = pt, d
    if best is None:
        raise SystemExit("找不到地图 %s 的土地庙" % mapid)
    return best["name"], int(round(bestd / 100.0))


rows = []


def add(itemid, chapter, name, kind, mapid, x, y, z, anchor, dist, teleport, hint):
    rows.append(dict(itemid=itemid, chapter=chapter, name=name, kind=kind, mapid=mapid,
                     x=x, y=y, z=z, anchor=anchor, anchordist=dist, teleport=teleport, hint=hint))


# ── 宝箱 11 件（坐标 = chest-final 那一行；anchor = chest-overview 同 guid 的 nm）──
BOX = [
    (16003, "玛瑙罐",     10, "1716487404232-6050e2c241f7a9484e3847bad0104ccd-BPO_TreasureBox_02_C_1",      -73078.906, 61720.293, -1588.798),
    (16007, "琉璃舍利瓶", 20, "1720977129846-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_1",     -105679.492, -1792.971, 5054.328),
    (16001, "细磁茶盂",   30, "1721147755504-719bd9374ae623ee09ed3983024db13e-BPO_TreasureBox_05a_C_1",     103101.695, 57615.527, -40436.441),
    (16009, "雷榍",       30, "1720988092941-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_3",     -202781.734, -145789.844, -20769.574),
    (16012, "未来珠",     30, "1720984407781-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_1",     -51839.859, -320150.469, -2440.275),
    (16018, "错金银带钩", 40, "1717165959164-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_JiaSi_07a_C_1", 138007.906, -64600.773, 7715.316),
    (16015, "三清令",     40, "1721081374787-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_07a_C_1",     138906.062, 100173.328, 45701.961),
    (16016, "定颜珠",     40, "1720967361836-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_1",     69313.852, 122971.164, 50984.383),
    (16017, "日金乌",     80, "1717197530734-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_Coffin_02_C_1", 7876.675, -12799.437, 3534.717),
    (16024, "仙箓",       80, "1721084033570-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_3",     -954.39, -4875.753, 1803.756),
    (16023, "琥珀念珠",   50, "1721172629905-6b25c5f04b1967cd5863e485d95e3cd9-BPO_TreasureBox_05a_C_2",     104867.68, -81112.719, 24959.812),
]
for itemid, name, mapid, guid, x, y, z in BOX:
    cr = CHEST.get(guid)
    if cr is None:
        raise SystemExit("chest-overview 里没有这个 guid: %s" % guid)
    _, dist = nearest_shrine(mapid, x, y)
    add(itemid, MAP_CH[mapid], name, "chest", mapid, x, y, z, cr["nm"], dist, 1, "")

# ── boss 13 件 ──
BOSS = [
    (16002, "猫睛宝串", 10, 18360, -12925, 4602),
    (16028, "博山炉",   10, 23455, -33681, 5269),
    (16004, "虎头牌",   20, -59525, 28680, -119),
    (16005, "砗磲佩",   20, -124996, -35646, 9441),
    (16010, "耐雪枝",   30, 81107, 61759, -36974),
    (16031, "金棕衣",   30, -112522, -221330, -27148),
    (16014, "月玉兔",   40, 101639.7, -32078.9, -11434.6),   # 八戒二战·黑泥地（rare-materials 同一锚点 UGuid.PSD.BaJie.Mo）
    (16013, "金色鲤",   40, 151050, -21155, 61),
    (16020, "阳燧珠",   50, 52785, -5708, 26265),
    (16019, "金钮",     50, 8312.4, 33511.9, 17720.5),       # 海罗刹（摆位表 ExtendId=581102 那只）
    (16021, "水火篮",   70, 99936, -77123, 20431),
    (16026, "仙胞石片", 98, -146377, -46984, 0),
    (16022, "辟水珠",   98, 66179, 71297, 182),
]
for itemid, name, mapid, x, y, z in BOSS:
    anchor, dist = nearest_shrine(mapid, x, y)
    add(itemid, MAP_CH[mapid], name, "boss", mapid, x, y, z, anchor, dist, 1, "")

# ── 商店 2 件 ──
add(16029, 1, "不求人", "shop", 10, -35112, 18221, -809, "黑风山·土地庙", "", 1, "")
add(16006, 2, "金花玉萼", "shop", 20, -101947, -27424, 2611, "挟魂崖·藏风山凹", "", 1, "")

# ── 只提示 14 件（坐标留空，teleport=0）──
# 无地图的 4 件挂第 6 回（末章）：连战/豪华版都是终局内容，这样 4+4+10+10+6+6=40 才闭合
HINT = [
    (16032, "兽与佛",   "farm", 3, "极乐谷·罪业塔林",     "兽与佛。打双刀僧概率掉，在极乐谷·罪业塔林。"),
    (16033, "铜佛坠",   "farm", 3, "极乐谷·长生大道",     "铜佛坠。打黄衣鼠怪概率掉，在极乐谷·长生大道。"),
    (16027, "摩尼珠",   "farm", 3, "极乐谷·长生大道",     "摩尼珠。打石化活尸概率掉，在极乐谷·长生大道。"),
    (16035, "君子牌",   "farm", 4, "黄花观·观门",         "君子牌。打虫羽士概率掉，在黄花观·观门。"),
    (16036, "卵中骨",   "farm", 4, "盘丝洞·中层",         "卵中骨。打虫卵球概率掉，在盘丝洞·中层（跳下去一片）。"),
    (16025, "虎筋绦子", "farm", 4, "黄花观·金光苑",       "虎筋绦子。打老虎精概率掉，在黄花观·金光苑门外池塘。"),
    (16034, "雷火印",   "farm", 5, "丹灶谷·翠云殿",       "雷火印。打雷法师或火法师概率掉，在丹灶谷·翠云殿。"),
    (16037, "白贝腰链", "farm", 5, "隐·璧水洞·洞天深处",  "白贝腰链。打犀牛精概率掉，在隐·璧水洞·洞天深处。"),
    (16030, "吉祥灯",   "cond", 3, "浮屠界",             "吉祥灯。打9个掌灯御史，只在魔音那几分钟能看见，得赶在打魔将·魔音之前。"),
    (16011, "白狐毫",   "cond", 3, "小西天",             "白狐毫。做完小西天的狐妖支线给。"),
    (16038, "石虎节",   "rush", 6, "",                   "石虎节。任意一场连战通关给，在土地庙开挑战。"),
    (16039, "满堂红",   "rush", 6, "",                   "满堂红。任意一场连战通关给，在土地庙开挑战。"),
    (16040, "神铁碎片", "rush", 6, "",                   "神铁碎片。任意一场连战通关给，在土地庙开挑战。"),
    (16008, "风铎",     "dlc",  6, "",                   "风铎。豪华版自带，游戏里拿不到。"),
]
for itemid, name, kind, ch, place, hint in HINT:
    add(itemid, ch, name, kind, 0, "", "", "", place, "", 0, hint)

rows.sort(key=lambda r: (int(r["chapter"]), KIND_ORDER[r["kind"]], int(r["itemid"])))

HEADER = ["itemid", "chapter", "name", "kind", "mapid", "x", "y", "z", "anchor", "anchordist", "teleport", "hint"]
lines = ["\t".join(HEADER)]
for r in rows:
    lines.append("\t".join(str(r[k]) for k in HEADER))
text = "\r\n".join(lines)

print("行数 = %d" % len(rows))
for ch in range(1, 7):
    grp = [r for r in rows if r["chapter"] == ch]
    nav = sum(1 for r in grp if r["kind"] in ("boss", "chest", "shop"))
    print("第%d回: 共%d（可导航%d / 只提示%d）" % (ch, len(grp), nav, len(grp) - nav))
for r in rows:
    print("%s\t第%s回\t%s\t%s\t图%s\t%s\t%s" % (r["itemid"], r["chapter"], r["name"], r["kind"],
                                             r["mapid"], r["anchor"], r["anchordist"]))

if "--write" in sys.argv:
    with open(OUT, "w", encoding="utf-8", newline="") as f:
        f.write(text)
    print("已写出: %s" % OUT)
else:
    print("（未写文件，加 --write 才写）")
