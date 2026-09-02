#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
gen_shrine_world_coords.py —— 打通「庙名 → 世界坐标」官方链路
============================================================

链路（全部来自游戏官方加密 pak 解包的 protobuf 配置表，无第三方数据）：

  FUStRebirthPointDesc   庙ID → 庙名 / GroupAreaID / CanTeleport / IsZhaoHunFan / SortID
  FUStRebirthAreaDesc    区域ID → 区域名（苍狼林/黑风洞/…）
  RebirthPointPosDesc    庙ID → 2D地图坐标 PosX/PosY + MapSpriteId（117 条）
  MapSpriteConfigDesc    MapSpriteId → Scale / XOffset / YOffset

2D 地图坐标 ←→ 世界坐标 变换（已用 ShrineShowNpcConfigDesc 的 WolrdLocationGen 验证精确到 5 位小数）：

  地图X = (世界X - XOffset) * Scale
  地图Y = (世界Y - YOffset) * Scale
  ⇒ 世界X = 地图X / Scale + XOffset
    世界Y = 地图Y / Scale + YOffset

输出：
  shrine-world-coords.jsonl    每行 {"k":"<区域名>-<庙名>","v":"x,y,z","id":庙ID,"area":区域ID}
                               （z 暂填 0，世界 Z 需从 actor 落点或 WolrdLocationGen 补）
  shrine-world-coords.txt       可读版，附 SortID / CanTeleport / IsZhaoHunFan

用法：
  python gen_shrine_world_coords.py <configs目录> [输出jsonl路径]
"""
import sys, os, re, json

def parse(path):
    rows = []
    with open(path, encoding='utf-8') as f:
        for ln in f:
            ln = ln.strip()
            if not ln.startswith(('ID=', 'Id=', 'NpcId=')):
                continue
            d = {}
            for m in re.finditer(r'(\w+)=("(?:[^"]*)"|[^ ]+)', ln):
                k, v = m.group(1), m.group(2)
                if v.startswith('"'):
                    v = v[1:-1]
                d[k] = v
            rows.append(d)
    return rows

def main():
    cfgdir = sys.argv[1] if len(sys.argv) > 1 else r'C:\Users\32477\Downloads\map\configs'
    outjson = sys.argv[2] if len(sys.argv) > 2 else r'E:\mod\wukong.mod\csharp\WkAccess\shrine-world-coords.jsonl'
    outtxt = os.path.splitext(outjson)[0] + '.txt'

    rp   = parse(os.path.join(cfgdir, 'FUStRebirthPointDesc.txt'))
    area = parse(os.path.join(cfgdir, 'FUStRebirthAreaDesc.txt'))
    pos  = parse(os.path.join(cfgdir, 'RebirthPointPosDesc.txt'))
    spr  = parse(os.path.join(cfgdir, 'MapSpriteConfigDesc.txt'))

    # 区域 ID → 名
    area_name = {a['ID']: a['Name'] for a in area if 'ID' in a and 'Name' in a}
    # MapSpriteId → (Scale, XOffset, YOffset)
    sprite = {}
    for s in spr:
        sid = s.get('Id')
        if sid is None or s.get('Scale') is None:
            continue
        sprite[sid] = (float(s['Scale']), float(s['XOffset']), float(s['YOffset']))
    # 庙ID → Pos 行
    pos_by_id = {}
    for p in pos:
        pid = p.get('Id')
        if pid is None:
            continue
        pos_by_id[pid] = p

    def is_yes(v): return str(v).strip().lower() in ('yes', 'true', '1')

    results = []       # (id, name, area, area_id, x, y, sortid, cantele, zhaohun)
    skipped = []       # (id, name, reason)

    for r in rp:
        rid  = r.get('ID')
        name = r.get('Name', '?')
        if rid is None:
            continue
        p = pos_by_id.get(rid)
        if p is None:
            skipped.append((rid, name, '无 RebirthPointPosDesc 行'))
            continue
        msid = p.get('MapSpriteId', '-1')
        if msid in ('-1', '0', None) or msid not in sprite:
            skipped.append((rid, name, f'MapSpriteId={msid} 无变换'))
            continue
        px = float(p['PosX']); py = float(p['PosY'])
        if px == 0 and py == 0:
            skipped.append((rid, name, 'PosX=PosY=0'))
            continue
        scale, xoff, yoff = sprite[msid]
        wx = px / scale + xoff
        wy = py / scale + yoff
        aid = r.get('GroupAreaID', '')
        aname = area_name.get(aid, aid)
        results.append((rid, name, aname, aid, wx, wy,
                        r.get('SortID', ''), is_yes(r.get('CanTeleport', '')),
                        is_yes(r.get('IsZhaoHunFan', ''))))

    results.sort(key=lambda t: (t[2], t[3], int(t[5] if str(t[5]).lstrip('-').isdigit() else 0) if False else t[1]))

    # 输出 jsonl
    with open(outjson, 'w', encoding='utf-8') as f:
        for rid, name, aname, aid, wx, wy, sortid, cantele, zhaohun in results:
            full = f'{aname}-{name}'
            f.write(json.dumps({'k': full, 'v': f'{wx:.2f},{wy:.2f},0',
                                'id': int(rid), 'area': aid}, ensure_ascii=False) + '\n')

    # 输出可读 txt
    with open(outtxt, 'w', encoding='utf-8') as f:
        f.write(f'# 庙名 → 世界坐标（官方链路：RebirthPointPosDesc 2D坐标 逆变换 MapSpriteConfigDesc）\n')
        f.write(f'# 共 {len(results)} 条 | 跳过 {len(skipped)} 条 | 生成自 {cfgdir}\n\n')
        for rid, name, aname, aid, wx, wy, sortid, cantele, zhaohun in results:
            flag = ''
            if zhaohun: flag += ' [招魂幡]'
            if not cantele: flag += ' [不可传送]'
            f.write(f'ID={rid:>4}  {aname}-{name:<16} x={wx:>12.2f} y={wy:>12.2f}  SortID={sortid}{flag}\n')
        if skipped:
            f.write('\n# 跳过明细\n')
            for rid, name, why in skipped:
                f.write(f'ID={rid:>4}  {name:<12} {why}\n')

    print(f'庙名→世界坐标: {len(results)} 条 → {outjson}')
    print(f'可读版        → {outtxt}')
    print(f'跳过 {len(skipped)} 条（无 Pos 行 / 无变换 / 坐标为0）')
    for rid, name, why in skipped:
        print(f'  跳过 ID={rid} {name}: {why}')

if __name__ == '__main__':
    main()
