#!/usr/bin/env python
# -*- coding: utf-8 -*-
r"""
savprobe.py —— 《黑神话：悟空》存档直读探针（宝箱/采集/boss 判据考证用）

只做"解密 + 摊平 + 对照"，不做任何分析结论。三个数据面全都能读：

  1) PersistentECSData      —— 场景物持久表（宝箱交互状态、采集 BeCollected、周目白名单开关）
  2) StateMachineArchiveData—— 场景物状态机（缸罐 Destruction 标签、boss BossControl/Performer 状态）
  3) LevelArchiveData       —— 关卡档案，含 DeadUnitData 死亡单位台账（本轮回哪个单位死了）

存档格式（实证）：
  外层 protobuf 的 f2 = 载荷；载荷按 8 字节小端 key 4024806562674138235 循环异或后得到内层 protobuf。
  key 出处：b1\BGW_GameArchiveMgr.cs 的 ARCHIVE_XOR_ENCRYPT_MATIC_KEY_LONG。
  内层 FUStBEDArchivesData：f1 RoleData / f2 LevelArchiveData / f3 TaskArchiveData /
                            f4 StateMachineArchiveData / f5 neverPlaySequences / f6 PersistentECSData
  字段号全部取自反编译代码里的 WriteRawTag/FieldCodec 常量，不是从文档抄的。

用法：
  python savprobe.py flags   <save.sav>
  python savprobe.py buc     <save.sav> [--guid 子串]
  python savprobe.py sm      <save.sav> [--filter 子串]
  python savprobe.py dead    <save.sav>
  python savprobe.py chest   <save.sav> --chest-tsv <chest-overview.tsv>
  python savprobe.py collect <save.sav> --rare-tsv  <rare-materials.tsv>

注意：这是**只读**工具，不会写任何存档。
"""

import argparse
import collections
import os
import re
import struct
import sys

XOR_KEY = 4024806562674138235
KB = struct.pack('<q', XOR_KEY)

# Windows 控制台默认 GBK，中文/箭头字符会炸；统一强制 UTF-8 输出（失败就算了，不影响解析）
try:
    sys.stdout.reconfigure(encoding='utf-8', errors='replace')
    sys.stderr.reconfigure(encoding='utf-8', errors='replace')
except Exception:
    pass


# ── 基础解析 ────────────────────────────────────────────────────────────────

def varint(b, p, e):
    v = 0
    s = 0
    while p < e:
        c = b[p]
        p += 1
        v |= (c & 0x7f) << s
        if not (c & 0x80):
            return v, p
        s += 7
        if s > 63:
            break
    raise ValueError('varint overflow')


def rfields(b, s, e):
    """把一段 protobuf 摊成 [(fieldnum, wiretype, value_or_start, end)]。
    wiretype 0/5/1 时第 3 项是解析出来的值，第 4 项为 None；
    wiretype 2 时第 3/4 项是载荷区间 [start, end)。"""
    out = []
    p = s
    while p < e:
        try:
            k, p = varint(b, p, e)
        except Exception:
            break
        fn = k >> 3
        wt = k & 7
        if wt == 0:
            try:
                v, p = varint(b, p, e)
            except Exception:
                break
            out.append((fn, 0, v, None))
        elif wt == 2:
            try:
                l, p = varint(b, p, e)
            except Exception:
                break
            out.append((fn, 2, p, p + l))
            p += l
        elif wt == 5:
            out.append((fn, 5, struct.unpack_from('<f', b, p)[0], None))
            p += 4
        elif wt == 1:
            out.append((fn, 1, struct.unpack_from('<d', b, p)[0], None))
            p += 8
        else:
            break
    return out


def sstr(b, s, e):
    try:
        return b[s:e].decode('utf-8')
    except Exception:
        return None


def payload(path):
    """解密出一个 .sav 的内层 protobuf 字节。"""
    b = open(path, 'rb').read()
    p = 0
    e = len(b)
    while p < e:
        k, p = varint(b, p, e)
        fn = k >> 3
        wt = k & 7
        if wt == 2:
            l, p = varint(b, p, e)
            s = p
            en = p + l
            if fn == 2:
                d = b[s:en]
                return bytes(c ^ KB[i & 7] for i, c in enumerate(d))
            p = en
        elif wt == 0:
            _, p = varint(b, p, e)
        elif wt == 5:
            p += 4
        elif wt == 1:
            p += 8
        else:
            break
    return None


# ── 面 4：RoleData 里的影神图卡片阶段 ───────────────────────────────────────

def card_stages(path):
    """逐条 (卡片id, CollectionStage, IsRead)。

    链路（字段号全部来自 Protobuf.RunTime.dll 的反编译 WriteRawTag）：
      归档 f1 RoleData → f1 RoleDataCS → f8 RoleCollection → f1 repeated MonsterCollection
      MonsterCollection: f1 Id(int) / f4 CardStoryStatus{ f1 CollectionStage(enum) / f2 IsRead(bool) }
    `CollectionStage >= 1` 就是 mod 里说的"曾经击败过"（跨轮回保留，**不能**判本轮回）。
    """
    d = payload(path)
    if d is None:
        return
    rd = _inner(d, 1)                      # 归档 f1 = RoleData
    if rd is None:
        return
    rcs = None
    for fn, wt, s, e in rfields(d, rd[0], rd[1]):
        if fn == 1 and wt == 2:            # RoleData.f1 = RoleDataCS
            rcs = (s, e)
    if rcs is None:
        return
    coll = None
    for fn, wt, s, e in rfields(d, rcs[0], rcs[1]):
        if fn == 8 and wt == 2:            # RoleDataCS.f8 = RoleCollection
            coll = (s, e)
    if coll is None:
        return
    for fn, wt, s, e in rfields(d, coll[0], coll[1]):
        if fn != 1 or wt != 2:             # RoleCollection.f1 = repeated MonsterCollection
            continue
        cid = None
        stage = None
        isread = None
        for a, b_, s2, e2 in rfields(d, s, e):
            if a == 1 and b_ == 0:
                cid = s2
            elif a == 4 and b_ == 2:
                for c, w, s3, e3 in rfields(d, s2, e2):
                    if c == 1 and w == 0:
                        stage = s3
                    elif c == 2 and w == 0:
                        isread = s3
        if cid is not None:
            yield cid, stage, isread


def _inner(d, field):
    for fn, wt, s, e in rfields(d, 0, len(d)):
        if fn == field and wt == 2:
            return (s, e)
    return None


# ── 面 1：PersistentECSData（场景物持久表）────────────────────────────────

BUC_FIELDS = ('guid', 'dontReset', 'beCollected', 'groupId', 'collType', 'collQuality',
              'interactState', 'actionGroup', 'taskDestoryRemoved', 'lastCollectGamePlayCount',
              'gpDestoryForever', 'gpCollCount')


def buc_records(path):
    """逐条 PersistentBUCData。字段号：f1 Guid / f2 ActorInit / f4 Collection / f5 Interact /
    f6 TaskCollection / f7 GamePlusSpawn（见 protobufdb-all.cs 的 WriteRawTag）。"""
    d = payload(path)
    if d is None:
        return
    ecs = _inner(d, 6)
    if ecs is None:
        return
    for fn, wt, s, e in rfields(d, ecs[0], ecs[1]):
        if fn != 3 or wt != 2:
            continue                                   # PersistentBUCDataWithLevel
        for a, b_, s2, e2 in rfields(d, s, e):
            if a != 2 or b_ != 2:
                continue                               # PersistentBUCData
            rec = dict.fromkeys(BUC_FIELDS)
            for c, w, s3, e3 in rfields(d, s2, e2):
                if c == 1 and w == 2:
                    rec['guid'] = sstr(d, s3, e3)
                elif c == 2 and w == 2:
                    for x, y, v, _ in rfields(d, s3, e3):
                        if x == 1 and y == 0:
                            rec['dontReset'] = v       # PersistentDataDontResetOnNewGamePlus
                elif c == 4 and w == 2:
                    for x, y, v, _ in rfields(d, s3, e3):
                        if x == 1 and y == 0:
                            rec['groupId'] = v
                        elif x == 2 and y == 0:
                            rec['collQuality'] = v
                        elif x == 3 and y == 0:
                            rec['collType'] = v
                        elif x == 5 and y == 0:
                            rec['beCollected'] = v
                elif c == 5 and w == 2:
                    for x, y, v, _ in rfields(d, s3, e3):
                        if x == 1 and y == 0:
                            rec['interactState'] = v
                        elif x == 2 and y == 0:
                            rec['actionGroup'] = v
                elif c == 6 and w == 2:
                    for x, y, v, _ in rfields(d, s3, e3):
                        if x == 1 and y == 0:
                            rec['taskDestoryRemoved'] = v
                elif c == 7 and w == 2:
                    for x, y, v, _ in rfields(d, s3, e3):
                        if x == 1 and y == 0:
                            rec['gpDestoryForever'] = v
                        elif x == 4 and y == 0:
                            rec['lastCollectGamePlayCount'] = v
                        elif x == 5 and y == 0:
                            rec['gpCollCount'] = v
            yield rec


# ── 面 2：StateMachineArchiveData（场景物状态机）──────────────────────────

def state_machine(path):
    """逐条 (guid, [tag...])。归档 f4 → f2 → repeated f1{f1 guid, f2 标签容器}。"""
    d = payload(path)
    if d is None:
        return
    sm = _inner(d, 4)
    if sm is None:
        return
    for fn, wt, s, e in rfields(d, sm[0], sm[1]):
        if fn != 2 or wt != 2:
            continue
        for a, b_, s2, e2 in rfields(d, s, e):
            if a != 1 or b_ != 2:
                continue
            guid = None
            tags = []
            for c, w, s3, e3 in rfields(d, s2, e2):
                if c == 1 and w == 2:
                    guid = sstr(d, s3, e3)
                elif w == 2:
                    for m in re.findall(rb'[A-Za-z_][A-Za-z0-9_\.]{2,}', d[s3:e3]):
                        tags.append(m.decode('latin1'))
            if guid:
                yield guid, tags


# ── 面 3：LevelArchiveData（死亡单位台账）────────────────────────────────

def dead_units(path):
    """逐条 (Uid, ResetType)。归档 f2 → repeated f1 LevelArchiveBaseData → repeated f3 DeadUnitData。"""
    d = payload(path)
    if d is None:
        return
    lv = _inner(d, 2)
    if lv is None:
        return
    for fn, wt, s, e in rfields(d, lv[0], lv[1]):
        if fn != 1 or wt != 2:
            continue
        for a, b_, s2, e2 in rfields(d, s, e):
            if a != 3 or b_ != 2:
                continue
            uid = None
            rt = None
            for c, w, s3, e3 in rfields(d, s2, e2):
                if c == 1 and w == 2:
                    uid = sstr(d, s3, e3)
                elif c == 2 and w == 0:
                    rt = s3
            yield uid, rt


# ── 命令行 ──────────────────────────────────────────────────────────────────

def _tsv(path, keyidx, mincols):
    rows = []
    with open(path, encoding='utf-8-sig') as f:
        for i, line in enumerate(f):
            if i == 0:
                continue
            p = line.rstrip('\n').split('\t')
            if len(p) >= mincols:
                rows.append(p)
    return rows


def main():
    ap = argparse.ArgumentParser(description='黑神话悟空存档只读探针')
    ap.add_argument('cmd', choices=['flags', 'buc', 'sm', 'dead', 'chest', 'collect', 'cards'])
    ap.add_argument('save')
    ap.add_argument('--guid')
    ap.add_argument('--filter')
    ap.add_argument('--chest-tsv', default=r'csharp\WkAccess\chest-overview.tsv')
    ap.add_argument('--rare-tsv', default=r'csharp\WkAccess\rare-materials.tsv')
    a = ap.parse_args()
    if not os.path.isfile(a.save):
        print('no such file: %s' % a.save)
        return 2

    if a.cmd == 'flags':
        tot = dr = bc = 0
        for r in buc_records(a.save):
            tot += 1
            if r['dontReset']:
                dr += 1
            if r['beCollected']:
                bc += 1
        print('%s\n  BUC 记录=%d  跨轮回白名单(dontReset=true)=%d  BeCollected=true=%d' % (a.save, tot, dr, bc))
        print('  判读：一周目开局 dontReset=0、随流程涨到 7；二周目开局就是 7 ⇒ 这 7 条是跨轮回白名单')
        return 0

    if a.cmd == 'buc':
        n = 0
        for r in buc_records(a.save):
            if a.guid and (not r['guid'] or a.guid not in r['guid']):
                continue
            n += 1
            print('\t'.join('%s=%s' % (k, r[k]) for k in BUC_FIELDS if r[k] is not None))
        print('-- %d 条' % n)
        return 0

    if a.cmd == 'sm':
        c = collections.Counter()
        n = 0
        rows = list(state_machine(a.save))
        for g, t in rows:
            for x in t:
                c[x] += 1
            if a.filter and a.filter in g:
                print('%-58s %s' % (g, ','.join(t)))
        print('-- 状态机条目 %d；tag 频次 top20:' % len(rows))
        for k, v in c.most_common(20):
            print('     %-52s %d' % (k, v))
        return 0

    if a.cmd == 'dead':
        du = list(dead_units(a.save))
        print('%s\n  死亡单位台账 %d 条' % (a.save, len(du)))
        c = collections.Counter(u.split('-')[-1][:34] for u, _ in du if u)
        for k, v in c.most_common(20):
            print('     %-36s %d' % (k, v))
        print('  其中 UGuid.*:')
        for u in sorted(set(u for u, _ in du if u and u.startswith('UGuid.'))):
            print('     ', u)
        print('  判读：这里有的单位 = **本轮回**已死。影神图有的 ≠ 本轮回打过。')
        return 0

    if a.cmd == 'cards':
        rows = list(card_stages(a.save))
        c = collections.Counter(st for _, st, _ in rows)
        print('%s\n  影神图卡片 %d 条；CollectionStage 分布: %s' % (a.save, len(rows), dict(c)))
        print('  判读：CollectionStage>=1 = **曾经**击败过（跨轮回保留）。'
              '和死亡台账对比可看出哪些是上周目的账。')
        beaten = [i for i, st, _ in rows if st and st >= 1]
        print('  其中 >=1 的卡片 %d 张' % len(beaten))
        if a.filter:
            for i, st, r in rows:
                if a.filter in str(i):
                    print('     card=%d stage=%s isRead=%s' % (i, st, r))
        return 0

    if a.cmd == 'chest':
        rows = _tsv(a.chest_tsv, 4, 8)
        st = {r['guid']: r['interactState'] for r in buc_records(a.save)}
        print('%-3s %-8s %-20s %6s %6s %6s %6s %6s %6s' %
              ('ch', 'bucket', 'nm', 'n', 'none', 'st2', 'st1假开', 'st3真开', '只认3'))
        for ch in '123456':
            for bk in ('chapter', 'arena', 'special'):
                sub = [r for r in rows if r[0] == ch and r[1] == bk]
                if not sub:
                    continue
                c = collections.Counter(st.get(r[4]) for r in sub)
                print('%-3s %-8s %-20s %6d %6d %6d %6d %6d %6d' % (
                    ch, bk, sub[0][3][:18], len(sub), c.get(None, 0), c.get(2, 0),
                    c.get(1, 0), c.get(3, 0), c.get(3, 0)))
        return 0

    if a.cmd == 'collect':
        rows = _tsv(a.rare_tsv, 8, 9)
        st = {r['guid']: r for r in buc_records(a.save)}
        n = 0
        for r in rows:
            if r[5] != 'collect' or not r[8]:
                continue
            hit = st.get(r[8])
            n += 1
            print('item=%-5s ch=%s %-24s BeCollected=%s' % (
                r[0], r[4], r[7][:22], '无记录' if hit is None else hit['beCollected']))
        print('-- 采集点 %d 个（没记录 = 本轮回没进过这块地图，**不等于没采**）' % n)
        return 0

    return 0


if __name__ == '__main__':
    sys.exit(main())
