#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
gen_shrine_seed.py —— 最终版：官方「庙名→世界坐标」种子生成器
============================================================

链路（全部来自游戏官方加密 pak 解包，无第三方数据）：
  FUStRebirthPointDesc   庙ID → 庙名 / GroupAreaID / CanTeleport / IsZhaoHunFan / SortID
  FUStRebirthAreaDesc    区域ID → 区域名
  RebirthPointPosDesc    庙ID → 2D地图坐标 PosX/PosY + MapSpriteId（117 条）
  MapSpriteConfigDesc    MapSpriteId → Scale / XOffset / YOffset

2D↔世界变换（已用 WolrdLocationGen 验证精确到 5 位小数）：
  世界X = PosX / Scale + XOffset
  世界Y = PosY / Scale + YOffset

Z 高度：2D 地图无 Z，从 actor 落点（RebirthPoint_*_Default / ZhaoHunFan 等）补；
  匹配距离 > 500cm 的留 0（导航用 NavMesh 投影到地面，Z 只是参考）。

输出（与现有 shrine-coords.bundled.json 同构，可直接替换）：
  [{"k":"<庙ID>","v":"x,y,z"}, ...]

用法：
  python gen_shrine_seed.py <configs目录> <actors目录> <输出bundled.json>
"""
import sys, os, re, json, math, glob

TELE_TYPES = ('BP_TeleportPoint_C', 'LYS_FTT_teleport_C',
              'BP_RebirthPointZhaoHunFanBase_C', 'BP_GYCY_Xiang_RebirthPoint_C',
              'RebirthPoint_HFS_C', 'RebirthPoint_HFM_Default_C',
              'RebirthPoint_LYS_Default_C', 'RebirthPoint_LYS_Default_nosnow_C',
              'RebirthPoint_LYS_Invisible_C', 'RebirthPoint_HYS_Default_C',
              'RebirthPoint_PSD_Default_C', 'RebirthPoint_MGD_Invisible_C',
              'RebirthPoint_MS_Invisible_C', 'RebirthPoint_MS_Default_C',
              'RebirthPoint_BYS_C', 'BP_BGWTeleportNamePoint_C')

# 只有这些「庙本体」actor 的 Z 可信（BP_TeleportPoint 是传送落点，多楼层地图 XY 重合但 Z 可能差几百米，
# 直接取最近点 Z 会把浮屠界下层带偏到 -400m；庙本体 actor 的 Z 才是上香处的真实高度）
SHRINE_Z_TYPES = ('BP_RebirthPointZhaoHunFanBase_C', 'BP_GYCY_Xiang_RebirthPoint_C',
                  'RebirthPoint_HFS_C', 'RebirthPoint_HFM_Default_C',
                  'RebirthPoint_LYS_Default_C', 'RebirthPoint_LYS_Default_nosnow_C',
                  'RebirthPoint_LYS_Invisible_C', 'RebirthPoint_HYS_Default_C',
                  'RebirthPoint_PSD_Default_C', 'RebirthPoint_MGD_Invisible_C',
                  'RebirthPoint_MS_Invisible_C', 'RebirthPoint_MS_Default_C',
                  'RebirthPoint_BYS_C')

def parse_kv(path):
    rows = []
    with open(path, encoding='utf-8') as f:
        for ln in f:
            ln = ln.strip()
            if not ln.startswith(('ID=', 'Id=')): continue
            d = {}
            for m in re.finditer(r'(\w+)=("(?:[^"]*)"|[^ ]+)', ln):
                k, v = m.group(1), m.group(2)
                if v.startswith('"'): v = v[1:-1]
                d[k] = v
            rows.append(d)
    return rows

def load_actors(actors_dir):
    pts = []
    for f in glob.glob(os.path.join(actors_dir, '**', '*.jsonl'), recursive=True):
        with open(f, encoding='utf-8') as fh:
            for ln in fh:
                ln = ln.strip()
                if not ln: continue
                try: d = json.loads(ln)
                except: continue
                if d.get('type') in TELE_TYPES:
                    pts.append((d.get('type'), d.get('x'), d.get('y'), d.get('z')))
    return pts

def main():
    cfgdir = sys.argv[1] if len(sys.argv) > 1 else r'C:\Users\32477\Downloads\map\configs'
    actors_dir = sys.argv[2] if len(sys.argv) > 2 else r'C:\Users\32477\Downloads\map\actors'
    out = sys.argv[3] if len(sys.argv) > 3 else r'E:\mod\wukong.mod\csharp\WkAccess\shrine-coords.bundled.json'

    rp   = parse_kv(os.path.join(cfgdir, 'FUStRebirthPointDesc.txt'))
    area = parse_kv(os.path.join(cfgdir, 'FUStRebirthAreaDesc.txt'))
    pos  = parse_kv(os.path.join(cfgdir, 'RebirthPointPosDesc.txt'))
    spr  = parse_kv(os.path.join(cfgdir, 'MapSpriteConfigDesc.txt'))
    actors = load_actors(actors_dir)

    area_name = {a['ID']: a['Name'] for a in area if 'ID' in a and 'Name' in a}
    sprite = {s['Id']: (float(s['Scale']), float(s['XOffset']), float(s['YOffset']))
              for s in spr if s.get('Scale') is not None}
    pos_by_id = {p['Id']: p for p in pos if 'Id' in p}

    def nearest_z(x, y, maxd=500.0):
        bestz = 0.0; bestd = 1e18
        for t, ax, ay, az in actors:
            if t not in SHRINE_Z_TYPES:
                continue   # BP_TeleportPoint 是传送落点，多楼层地图 Z 不可信，跳过
            d = math.hypot(x - ax, y - ay)
            if d < bestd:
                bestd = d; bestz = az
        return (bestz, bestd) if bestd <= maxd else (0.0, bestd)

    entries = []
    skipped = []
    for r in rp:
        rid = r.get('ID')
        name = r.get('Name', '?')
        if rid is None: continue
        p = pos_by_id.get(rid)
        if p is None:
            skipped.append((rid, name, '无 RebirthPointPosDesc')); continue
        msid = p.get('MapSpriteId', '-1')
        if msid not in sprite:
            skipped.append((rid, name, f'MapSpriteId={msid} 无变换')); continue
        px, py = float(p['PosX']), float(p['PosY'])
        if px == 0 and py == 0:
            skipped.append((rid, name, 'Pos=0')); continue
        sc, xo, yo = sprite[msid]
        wx = px / sc + xo
        wy = py / sc + yo
        wz, wd = nearest_z(wx, wy)
        entries.append({'k': str(int(rid)), 'v': f'{wx:.2f},{wy:.2f},{wz:.2f}'})

    # 按 ID 排序（可复现）
    entries.sort(key=lambda e: int(e['k']))

    with open(out, 'w', encoding='utf-8') as f:
        f.write('[\n')
        for i, e in enumerate(entries):
            comma = ',' if i < len(entries) - 1 else ''
            f.write(f'{{"k":"{e["k"]}","v":"{e["v"]}"}}{comma}\n')
        f.write(']\n')

    print(f'输出 {len(entries)} 条 → {out}')
    print(f'跳过 {len(skipped)} 条:')
    for rid, name, why in skipped:
        print(f'  ID={rid} {name}: {why}')

if __name__ == '__main__':
    main()
