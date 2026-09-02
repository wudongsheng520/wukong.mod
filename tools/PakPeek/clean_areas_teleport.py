#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
clean_areas_teleport.py —— 把 areas.json 的 teleport（土地庙）点坐标替换成游戏原生数据
================================================================================
areas.json 是紧凑格式：每个点单行
  {"name": "XXX","category": "teleport","x": -15707,"y": 23245,"z": 1743
  下一行是 "},"

用正则匹配 teleport 点行，只改 x/y 数值（四舍五入整数，保持原风格），Z 保留。
匹配策略：① 精确名 ② 最后一段名 ③ 坐标 50m 兜底；同名多庙选坐标最近。
输出：areas.json（覆盖，备份 .bak）+ teleport_clean_report.txt
"""
import json, math, shutil, os, re

def norm(s):
    out = []
    in_paren = False
    for ch in s:
        if ch in '()（）':
            in_paren = (ch in '(（')
            continue
        if in_paren: continue
        if ch.isspace(): continue
        out.append('·' if ch in '-－' else ch)
    return ''.join(out)

def removesep(s):
    return s.replace('·','').replace('-','').replace('－','')

def last_seg(s):
    i = s.rfind('·')
    return s[i+1:] if i >= 0 else s

def main():
    areas_path = r'E:\mod\wukong.mod\csharp\WkAccess\areas.json'
    official_path = r'E:\mod\wukong.mod\csharp\WkAccess\shrine-world-coords.jsonl'
    report_path = r'E:\mod\wukong.mod\csharp\WkAccess\teleport_clean_report.txt'

    text = open(areas_path, encoding='utf-8').read()

    official = []
    for ln in open(official_path, encoding='utf-8'):
        ln = ln.strip()
        if not ln: continue
        d = json.loads(ln)
        x, y, z = (float(v) for v in d['v'].split(','))
        official.append((d['k'], int(d['id']), x, y, z))

    idx_full, idx_nosep, idx_last = {}, {}, {}
    for k, id_, x, y, z in official:
        n = norm(k)
        idx_full.setdefault(n, []).append((k, id_, x, y, z))
        idx_nosep.setdefault(removesep(n), []).append((k, id_, x, y, z))
        idx_last.setdefault(last_seg(n), []).append((k, id_, x, y, z))

    def lookup_by_name(name, ox, oy):
        n = norm(name)
        cands = idx_full.get(n) or idx_nosep.get(removesep(n)) or idx_last.get(last_seg(n))
        if not cands: return None
        if len(cands) == 1: return cands[0]
        return min(cands, key=lambda c: math.hypot(ox - c[2], oy - c[3]))

    def lookup_by_coord(x, y, maxd=5000.0):
        best, bestd = None, 1e18
        for k, id_, ox, oy, oz in official:
            d = math.hypot(x-ox, y-oy)
            if d < bestd:
                bestd, best = d, (k, id_, ox, oy, oz)
        return (best, bestd) if bestd <= maxd else (None, bestd)

    report = []
    changed = unchanged = 0

    def repl(m):
        nonlocal changed, unchanged
        name = m.group('name')
        ox = float(m.group('x')); oy = float(m.group('y'))
        hit = lookup_by_name(name, ox, oy)
        method = '名'
        if not hit:
            h2, d = lookup_by_coord(ox, oy, 5000.0)
            if h2:
                hit = h2; method = f'坐标{d/100:.0f}m'
        if hit:
            k, id_, nx, ny, nz = hit
            dist = math.hypot(ox-nx, oy-ny)/100.0
            changed += 1
            report.append(f'[{method}] {name:<20} ({ox:.0f},{oy:.0f}) → 官方「{k}」({nx:.0f},{ny:.0f}) 移{dist:.0f}m')
            return f'{{"name": {json.dumps(name, ensure_ascii=False)},"category": "teleport","x": {round(nx)},"y": {round(ny)},"z": {m.group("z")}'
        unchanged += 1
        report.append(f'[未动] {name:<20} ({ox:.0f},{oy:.0f}) 官方表无对应')
        return m.group(0)

    pat = re.compile(r'\{"name": "(?P<name>[^"]*)","category": "teleport","x": (?P<x>-?\d+(?:\.\d+)?),"y": (?P<y>-?\d+(?:\.\d+)?),"z": (?P<z>-?\d+(?:\.\d+)?)')
    new_text = pat.sub(repl, text)

    bak = areas_path + '.bak'
    if os.path.exists(bak): os.remove(bak)
    shutil.copy2(areas_path, bak)
    with open(areas_path, 'w', encoding='utf-8') as f:
        f.write(new_text)

    header = f'teleport 点替换报告：改 {changed} | 未动 {unchanged} | 备份 {bak}\n\n'
    with open(report_path, 'w', encoding='utf-8') as f:
        f.write(header + '\n'.join(report) + '\n')
    print(header)
    print(f'报告 → {report_path}')

if __name__ == '__main__':
    main()
