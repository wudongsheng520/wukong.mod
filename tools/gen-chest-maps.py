#!/usr/bin/env python3
# -*- coding: utf-8 -*-
r"""给 chest-overview.tsv 补第 9 列 map（这只箱子物理上在哪张关卡图）。

为什么需要这一列（2026-10-09 实机）：
  「章节宝箱概览」原来只认活体 actor——枚举不到就说「不在这片区域」、导航/传送也拒。
  实机报障：人在黑风洞-见谛峰土地庙，第 14 个箱子「黑风山·见谛峰」被判「不在这片区域」，
  而那只箱子就在 143 米外（坐标没问题，是它所在的子关卡 HFS01_Item_Treasure_Top
  当时没加载）。打坐点概览早就解决了同一件事：活体枚举不到时用静态坐标兜底带路，
  只认一条铁律「**这只箱子记的图号 == 我当前所在图号**」——因为不同关卡的空间坐标会重叠
  （黑风山 10 与黄风岭 20 的 XY 范围大面积重叠；火焰山 50 与碧水洞 70 最近处只差百余米），
  拿别张图的坐标算「在你 300 米外」就是把人往空地指。

数据来源（都是游戏自己的表，不是第三方）：
  ..\..\pakdata\saved-官方数据\raw\GMMapStaticData.json       → MapData[<图号>][<guid>]
  ..\..\pakdata\saved-官方数据\raw\GMMapStaticDataLocal.json  → 同上（本地化表，guid 有重叠）
  两条表里同一个 guid 的 ActorLoctionX/Y/Z 与 tsv 的 x/y/z **逐位相同**（已核对：176 行里
  175 行能在这两张表里找到精确命中，误差 0.00 厘米），所以这一列不是猜的，是抄的。
  唯一没有记录的是第 4 章「佛手虫战场」（PSD_Monster_FoShouChong）——那是战场箱，走
  boss 死亡台账判定、不需要坐标兜底，这一格留空（**留空 = 不放行**，宁缺勿错）。

用法：
  python tools/gen-chest-maps.py            # 直接改 csharp/WkAccess/chest-overview.tsv
  python tools/gen-chest-maps.py --check    # 只报告，不写文件（CI/复核用）

注意：输出必须是 UTF-8 **无 BOM**、**CRLF**、结尾带换行——`ChestOverview.Load()` 按
`File.ReadAllLines` 读、按 tab 切列，行尾对它无所谓，但保持原样才让 diff 干净（只多一列）。
"""

import io
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)                       # wukong.mod
TSV = os.path.join(REPO, "csharp", "WkAccess", "chest-overview.tsv")
RAW = os.path.join(os.path.dirname(REPO), "pakdata", "saved-官方数据", "raw")
STATIC = os.path.join(RAW, "GMMapStaticData.json")
LOCAL = os.path.join(RAW, "GMMapStaticDataLocal.json")

HEADER = ["ch", "bucket", "lv", "nm", "guid", "x", "y", "z", "map"]


def load_records():
    """guid → [(表名, 图号, 记录)]。两张表都收：同一 guid 在两表各有一条，互为对照。"""
    recs = {}
    for src, path in (("static", STATIC), ("local", LOCAL)):
        if not os.path.exists(path):
            sys.exit("找不到官方 actor 摆位表: %s" % path)
        doc = json.load(io.open(path, encoding="utf-8"))
        maps = doc.get("MapData") if isinstance(doc, dict) else None
        if not isinstance(maps, dict):
            sys.exit("%s 结构不对（没有 MapData）" % path)
        for map_id, rows in maps.items():
            if not isinstance(rows, dict):
                continue
            for guid, rec in rows.items():
                recs.setdefault(guid, []).append((src, map_id, rec))
    return recs


def exact_maps(recs, guid, x, y, z):
    """与 tsv 坐标逐位相同的那条记录属于哪张图（容差 1 厘米，避开浮点噪声）。

    同一 guid 在 static / local 两张表里都有，值也一样，所以这里通常返回两个相同图号；
    去重后仍不唯一 = 同一 guid 真的被摆在两张图里过（实机只可能出现其中一张），
    这种情况按空处理并报错，绝不瞎选一张。
    """
    out = []
    for _src, map_id, rec in recs.get(guid, ()):
        try:
            dx = abs(float(rec["ActorLoctionX"]) - x)
            dy = abs(float(rec["ActorLoctionY"]) - y)
            dz = abs(float(rec["ActorLoctionZ"]) - z)
        except (KeyError, TypeError, ValueError):
            continue
        if dx <= 1.0 and dy <= 1.0 and dz <= 1.0 and map_id not in out:
            out.append(map_id)
    return out


def main():
    check_only = "--check" in sys.argv[1:]

    raw = open(TSV, "rb").read()
    text = raw.decode("utf-8")
    if text[:1] == "\ufeff":
        sys.exit("chest-overview.tsv 带 BOM，先去掉再跑本脚本")
    lines = text.split("\r\n")
    if lines and lines[-1] == "":
        lines.pop()                                  # 结尾换行：写回时统一补
    if not lines or lines[0].split("\t")[:8] != HEADER[:8]:
        sys.exit("chest-overview.tsv 表头不认识: %r" % (lines[0] if lines else None))

    recs = load_records()
    out = ["\t".join(HEADER)]
    nohit, dup, changed = [], [], 0
    for i, line in enumerate(lines[1:], start=2):
        f = line.split("\t")
        if len(f) < 8:
            sys.exit("第 %d 行列数不足 8: %r" % (i, line))
        f = f[:8]                                    # 丢掉可能存在的旧第 9 列，重算
        x, y, z = float(f[5]), float(f[6]), float(f[7])
        maps = exact_maps(recs, f[4], x, y, z)
        if len(maps) == 1:
            f.append(maps[0])
        else:
            f.append("")
            (dup if len(maps) > 1 else nohit).append((i, f[0], f[3], f[2], maps))
        if f[8] != (line.split("\t")[8] if len(line.split("\t")) > 8 else None):
            changed += 1
        out.append("\t".join(f))

    filled = sum(1 for l in out[1:] if l.split("\t")[8])
    print("chest-overview.tsv: %d 行, 补上图号 %d 行, 留空 %d 行"
          % (len(out) - 1, filled, len(out) - 1 - filled))
    for tag, lst in (("无精确记录", nohit), ("同一 guid 命中多张图", dup)):
        for it in lst:
            print("  [%s] 第%d行 第%s章 %s (子关卡 %s) maps=%s" % (tag, it[0], it[1], it[2], it[3], it[4]))

    if check_only:
        print("--check：没有写文件")
        return 0

    open(TSV, "wb").write(b"\r\n".join(l.encode("utf-8") for l in out) + b"\r\n")
    print("已写回 %s（改动 %d 行）" % (TSV, changed))
    return 0


if __name__ == "__main__":
    sys.exit(main())
