#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""boss-key-windows.py —— 给 boss 行认"死亡记录键"的取证工具（只读）。

方法（见 docs\\宝箱与稀罕材料-获取判据考证.md §八 ★★★）：
  语料目录按 <章>\\<序号+进度点名>\\ArchiveSaveFile.*.sav 排好，逐档读三张脸
  （死亡台账 / 场景物状态机 / 影神图卡），然后**以卡片翻转为锚点**列窗口：
  某张卡在本档从 0/None 升到 >=1 的那个边界，就是这个 boss 死掉的窗口；
  窗口里新出现的 boss 形状的键就是它的键。**目录名不能用当锚点**（那是"走到哪了"）。

用法：
  python boss-key-windows.py <语料根目录> [--carddesc <CardDesc.data>] [--only <卡id,卡id>]

输出每行：边界（前档 -> 后档） / 翻了的卡（id=名字） / 窗口新增的键（dead= 台账，sm= 状态机）。
"""
import argparse
import collections
import io
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import savprobe as sp                      # noqa: E402

COMPLETED = 'Performer.State_Completed'
PSTATES = re.compile(r'第[一二三四五六]章')    # 章目录的形状（"01第一章"）


def completed(rec):
    return set(g for g, t in rec['sm'].items() if any(x.endswith(COMPLETED) for x in t))


def read_save(path):
    return {
        'dead': set(u for u, _ in sp.dead_units(path)),
        'sm': dict(sp.state_machine(path)),
        'cards': dict((c, s) for c, s, _ in sp.card_stages(path)),
    }


def card_names(path):
    """ResB1.CardDesc → {id: UnitName}（表是从 pak 里导出的 .data，见 §九）。"""
    data = open(path, 'rb').read()

    def varint(b, p):
        v = 0
        s = 0
        while True:
            c = b[p]
            p += 1
            v |= (c & 0x7F) << s
            if not (c & 0x80):
                return v, p
            s += 7

    def fields(b, s, e):
        p = s
        while p < e:
            key, p = varint(b, p)
            fn, wt = key >> 3, key & 7
            if wt == 0:
                v, p = varint(b, p)
                yield fn, wt, v, None
            elif wt == 2:
                n, p = varint(b, p)
                yield fn, wt, p, p + n
                p += n
            elif wt == 5:
                p += 4
            elif wt == 1:
                p += 8
            else:
                raise ValueError('wiretype %d' % wt)

    out = {}
    for fn, wt, s, e in fields(data, 0, len(data)):
        if wt != 2:
            continue
        cid = None
        name = None
        for a, b_, v, e2 in fields(data, s, e):
            if a == 1 and b_ == 0:
                cid = v
            elif a == 2 and b_ == 2:
                name = data[v:e2].decode('utf-8', 'replace')
        if cid is not None:
            out[cid] = name
    return out


def corpus_sequence(root):
    """[(label, sav_path)] —— 章目录名排序 + 章内进度目录名排序。"""
    out = []
    for chapter in sorted(os.listdir(root)):
        cdir = os.path.join(root, chapter)
        if not os.path.isdir(cdir) or not PSTATES.search(chapter):
            continue
        for boss in sorted(os.listdir(cdir)):
            bdir = os.path.join(cdir, boss)
            if not os.path.isdir(bdir):
                continue
            savs = sorted(f for f in os.listdir(bdir) if f.endswith('.sav'))
            if savs:
                out.append(('%s/%s' % (chapter, boss), os.path.join(bdir, savs[0])))
    return out


def bossish(key):
    return key.startswith('UGuid.') or 'TAMER' in key or 'Tamer' in key


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('root')
    ap.add_argument('--carddesc', default='')
    ap.add_argument('--only', default='')
    args = ap.parse_args()
    try:
        sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf-8', errors='replace')
    except Exception:
        pass

    names = card_names(args.carddesc) if args.carddesc and os.path.isfile(args.carddesc) else {}
    only = set(x.strip() for x in args.only.split(',') if x.strip())

    seq = corpus_sequence(args.root)
    print('# %d saves under %s' % (len(seq), args.root))
    prev_label = None
    prev = None
    windows = collections.OrderedDict()
    for label, path in seq:
        try:
            cur = read_save(path)
        except Exception as ex:                      # 坏档就跳过，别把整趟扫描带崩
            print('# SKIP %s (%s)' % (label, ex))
            continue
        if prev is not None:
            cards = [(cid, prev['cards'].get(cid), st) for cid, st in cur['cards'].items()
                     if prev['cards'].get(cid) in (None, 0) and st not in (None, 0)]
            if only:
                cards = [c for c in cards if str(c[0]) in only]
            if cards:
                dead = sorted(k for k in cur['dead'] - prev['dead'])
                sm = sorted(completed(cur) - completed(prev))
                shown = [(k, 'dead') for k in dead if bossish(k)] + \
                        [(k, 'sm') for k in sm if bossish(k)]
                print('=' * 100)
                print('WINDOW %s -> %s' % (prev_label, label))
                for cid, old, new in sorted(cards):
                    print('   card %s = %s  (%s)' % (cid, names.get(int(cid), '?'), new))
                for k, kind in shown:
                    print('   +%s  %s' % (kind, k))
                windows['%s -> %s' % (prev_label, label)] = {
                    'cards': ['%s|%s' % (c, names.get(int(c), '?')) for c, _, _ in cards],
                    'added': ['%s|%s' % (kind, k) for k, kind in shown],
                }
        prev_label, prev = label, cur


if __name__ == '__main__':
    main()
