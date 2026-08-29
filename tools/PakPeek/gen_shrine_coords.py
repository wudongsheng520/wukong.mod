# -*- coding: utf-8 -*-
# 一次性提取：从 --pb TBShrineShowNpcConfigDesc 全量输出生成 shrine-coords.bundled.json
# 用法: python gen_shrine_coords.py <输入txt> <输出json>
import re, json, collections, sys

src, dst = sys.argv[1], sys.argv[2]
seen = collections.OrderedDict()
for ln in open(src, encoding='utf-8'):
    if not ln.startswith('  NpcId='):
        continue
    rp = re.search(r'RebirthPointId=(\d+)', ln)
    wl = re.search(r'WolrdLocationGen=(-?\d+,-?\d+,-?\d+)', ln)
    if not rp or not wl:
        continue
    rid = int(rp.group(1))
    if rid in seen:      # 多任务阶段重复 → 取第一条
        continue
    seen[rid] = wl.group(1)

rows = ['{"k":"%d","v":"%s"}' % (rid, xyz) for rid, xyz in seen.items()]
open(dst, 'w', encoding='utf-8').write('[\n' + ',\n'.join(rows) + '\n]\n')
print('生成 %s: %d 条' % (dst, len(rows)))
for rid, xyz in seen.items():
    print('  %d: %s' % (rid, xyz))
