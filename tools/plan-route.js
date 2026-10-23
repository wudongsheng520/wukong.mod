// 路线规划器 · 离线试跑（只读数据，不动 mod）
//
// 目的：回答 docs/路线网-规划器设想.md §六 那张「抓马清单」，并给 §五 的待定问题提供数字：
//   · 多少「站×站」组合能全程网内走到（含在站上换乘）；
//   · 多少要「先走一段土路接上某条线」才能走（分两种口径：只在站点上下车 / 允许在线中间下车）；
//   · 多少只能送到半路、剩下得交回游戏导航；
//   · 多少连半路都送不到；
//   · 有没有哪条规划结果违反单行道；
//   · 每条边拆掉会不会断掉组合（§八：把"堆"变成"网"的判据）。
//
// 口径（与 mod 运行时对齐）：
//   · 站点与边来自 lib-chapter-model.js（端点归站 = 平面 ≤50m / 高差 ≤5m，与 RouteFollower 同款）；
//   · 站点先按"同名 + 同坐标"归并成**物理站**：story.json 里同一座土地庙会同时出现在主线和几条支线的
//     route 里（每条线路各自列全，菜单也按线路分开列，属正常结构），不归并就会把同一个地方算成 2~4 个节点；
//   · 图是**有向**的：oneway 条目只许 from→to，其余双向；边权 = 折线平面长度（cm）；
//   · 换乘 = 在站点上换另一条边（Dijkstra 自动做）；
//   · 接驳 = 从人所在位置直线走到**线上任意一点**（不是只认线头），平面 ≤ `--cap`（默认 200m）、
//     高差 ≤ 8m；土路走不走得通离线测不出来（墙/悬崖/网格未加载），这一步只能运行时问游戏。
//
// 用法（在仓库根 E:\mod\wukong.mod 下）：
//   node tools/plan-route.js                      # 全六章，报表 + 控制台摘要
//   node tools/plan-route.js --chapter 2          # 只跑第二章
//   node tools/plan-route.js --dir <数据目录>     # 换一份数据（默认游戏目录）
//   node tools/plan-route.js --cap 150            # 接驳上限（米）
//   node tools/plan-route.js --show "挟魂崖-藏风山凹|佛头眼珠5"   # 打出这条"站→站"的规划
//   node tools/plan-route.js --no-file            # 不写报表文件
//
// 产出：E:\mod\_tools\out\规划器统计-<日期>.txt（可用 --out 改）
'use strict';

const fs = require('fs');
const path = require('path');
const lib = require('./lib-chapter-model.js');

// ───────────────────────── 参数 ─────────────────────────
const argv = process.argv.slice(2);
const opt = (k, d) => { const i = argv.indexOf(k); return i >= 0 ? argv[i + 1] : d; };
const optAll = (k) => argv.reduce((a, v, i) => (v === k && argv[i + 1] ? a.concat([argv[i + 1]]) : a), []);
const has = (k) => argv.includes(k);

const DATA_DIR = opt('--dir', lib.GAME);
const ONLY_CH = opt('--chapter', null);
const CAP_CM = Number(opt('--cap', '200')) * 100;        // 接驳平面上限（cm）
const CAP_DZ = 800;                                     // 接驳高差上限 8m（防叠层地图串楼）
const DROP_CM = 600 * 100;                              // 半路落点离目标 >600m 就算「连半路都算不上」
const SHOW = optAll('--show');
const EXCLUDE = new Set(String(opt('--exclude', '')).split(',').map((s) => Number(s.trim())).filter((n) => n > 0));
const _d = new Date();
const STAMP = `${_d.getFullYear()}${String(_d.getMonth() + 1).padStart(2, '0')}${String(_d.getDate()).padStart(2, '0')}`;
const WRITE_FILE = !has('--no-file');
const OUT_FILE = opt('--out', `E:\\mod\\_tools\\out\\规划器统计-${STAMP}.txt`);

const R = [];
const out = (s = '') => { R.push(s); };
const both = (s = '') => { R.push(s); console.log(s); };

const d2 = (a, b) => Math.hypot(a.x - b.x, a.y - b.y);
const m1 = (cm) => (cm / 100).toFixed(1);
const pct = (n, d) => (d ? ((n / d) * 100).toFixed(1) + '%' : '—');
// 站名后面那串"（……）"是给人看的备注，报表里剥掉；mod 播报仍用原名
const disp = (name) => String(name || '').replace(/[（(].*$/, '').replace(/\s+$/, '');
const dn = (M, k) => disp(M.stations[k].name);

// ───────────────────────── 物理站归并 ─────────────────────────
// story.json 里同一座土地庙会同时出现在「主线」和几条「支线」的 route 里（每条线路各自列全，
// 菜单是按线路分开列的，所以这不是错数据）。算路时必须把它们当成同一个节点，否则同一个地方
// 会变成 2~4 个节点，度数与站对数都会虚高。
function normModel(ch) {
  const raw = lib.buildChapterModel(ch, { dir: DATA_DIR });
  if (EXCLUDE.size) raw.edges = raw.edges.filter((e) => !EXCLUDE.has(e.no));
  const nodes = [], idxOf = new Map(), nodeOfStation = new Array(raw.stations.length);
  for (const s of raw.stations) {
    const p = s.cands.length ? s.cands[0].pos : null;
    const key = disp(s.name) + '|' + (p ? `${Math.round(p.x)},${Math.round(p.y)},${Math.round(p.z)}` : 'nox');
    let k = idxOf.get(key);
    if (k === undefined) {
      k = nodes.length;
      idxOf.set(key, k);
      nodes.push({ idx: k + 1, name: s.name, cands: s.cands.slice(), deg: 0, lines: [] });
    }
    nodeOfStation[s.idx - 1] = k;
  }
  const edges = [];
  for (const e of raw.edges) {
    const a = nodeOfStation[e.fromHit.st.idx - 1], b = nodeOfStation[e.toHit.st.idx - 1];
    if (a === b) continue;                                  // 归并后两端成了同一座站
    e.fromHit = { st: nodes[a] }; e.toHit = { st: nodes[b] };
    edges.push(e);
  }
  for (const e of edges) { nodes[e.fromHit.st.idx - 1].deg++; nodes[e.toHit.st.idx - 1].deg++; }
  return { ...raw, stations: nodes, edges, zero: nodes.filter((n) => n.deg === 0), entries: raw.stations.length };
}

// ───────────────────────── 图 ─────────────────────────
function buildGraph(M) {
  const N = M.stations.length;
  const adj = Array.from({ length: N }, () => []);
  const radj = Array.from({ length: N }, () => []);
  const coord = M.stations.map((s) => (s.cands.length ? s.cands[0].pos : null));
  const stationMap = new Array(N).fill(null);
  for (const e of M.edges) {
    for (const hit of [e.fromHit, e.toHit]) {
      const i = hit.st.idx - 1;
      if (!stationMap[i]) stationMap[i] = e.map;
    }
  }
  for (let i = 0; i < N; i++) if (!stationMap[i]) stationMap[i] = M.mainMap;
  for (const e of M.edges) {
    const a = e.fromHit.st.idx - 1, b = e.toHit.st.idx - 1;
    adj[a].push({ to: b, w: e.planar, no: e.no });
    radj[b].push({ to: a, w: e.planar, no: e.no });
    if (!e.oneway) {
      adj[b].push({ to: a, w: e.planar, no: e.no });
      radj[a].push({ to: b, w: e.planar, no: e.no });
    }
  }
  return { N, adj, radj, coord, stationMap };
}

function dijkstraMulti(adj, initial) {
  const N = adj.length;
  const dist = new Array(N).fill(Infinity), parent = new Array(N).fill(-1), via = new Array(N).fill(0);
  const done = new Array(N).fill(false);
  for (const [i, c] of initial) dist[i] = Math.min(dist[i], c);
  for (;;) {
    let u = -1, best = Infinity;
    for (let i = 0; i < N; i++) if (!done[i] && dist[i] < best) { best = dist[i]; u = i; }
    if (u < 0) break;
    done[u] = true;
    for (const e of adj[u]) {
      const nd = best + e.w;
      if (nd < dist[e.to] - 1e-6) { dist[e.to] = nd; parent[e.to] = u; via[e.to] = e.no; }
    }
  }
  return { dist, parent, via };
}

function reachSet(adj, S) {
  const seen = new Set([S]), q = [S];
  while (q.length) { const u = q.pop(); for (const a of adj[u]) if (!seen.has(a.to)) { seen.add(a.to); q.push(a.to); } }
  return seen;
}

// ───────────────────────── 线上最近点 ─────────────────────────
function nearestOnPolyline(pts, p) {
  const cum = [0];
  for (let i = 1; i < pts.length; i++) cum.push(cum[i - 1] + d2(pts[i - 1], pts[i]));
  let best = null;
  for (let i = 0; i < pts.length - 1; i++) {
    const a = pts[i], b = pts[i + 1];
    const dx = b.x - a.x, dy = b.y - a.y;
    const L2 = dx * dx + dy * dy;
    let t = L2 > 0 ? ((p.x - a.x) * dx + (p.y - a.y) * dy) / L2 : 0;
    t = Math.max(0, Math.min(1, t));
    const qx = a.x + t * dx, qy = a.y + t * dy, qz = a.z + t * (b.z - a.z);
    const d = Math.hypot(qx - p.x, qy - p.y);
    if (!best || d < best.d) best = { d, dz: Math.abs(qz - p.z), seg: i, t };
  }
  best.alongToStart = cum[best.seg] + best.t * (cum[best.seg + 1] - cum[best.seg]);
  best.alongToEnd = cum[pts.length - 1] - best.alongToStart;
  return best;
}

// ───────────────────────── 接驳（起点：贴上线） ─────────────────────────
function accessPoints(M, G, S) {
  const p = G.coord[S];
  const list = [];
  if (!p) return list;
  const sMap = G.stationMap[S];
  for (const e of M.edges) {
    if (sMap && e.map !== sMap) continue;
    const pts = (e.raw.points || []);
    if (pts.length < 2) continue;
    const near = nearestOnPolyline(pts, p);
    if (near.d > CAP_CM || near.dz > CAP_DZ) continue;
    const a = e.fromHit.st.idx - 1, b = e.toHit.st.idx - 1;
    list.push({ no: e.no, dir: '顺', entry: b, access: near.d, ride: near.alongToEnd });
    if (!e.oneway) list.push({ no: e.no, dir: '逆', entry: a, access: near.d, ride: near.alongToStart });
  }
  return list;
}

// 下线（终点：允许在线中间下车）—— T 的"下车表"：从线的某一头走到离 T 最近那点，再走 near.d
function exitTable(M, G, T) {
  const p = G.coord[T];
  const ex = [];
  if (!p) return ex;
  const tMap = G.stationMap[T];
  for (const e of M.edges) {
    if (tMap && e.map !== tMap) continue;
    const pts = (e.raw.points || []);
    if (pts.length < 2) continue;
    const near = nearestOnPolyline(pts, p);
    if (near.d > CAP_CM || near.dz > CAP_DZ) continue;
    ex.push({
      no: e.no, walk: near.d,
      A: e.fromHit.st.idx - 1, cA: near.alongToStart + near.d,
      B: e.toHit.st.idx - 1, cB: near.alongToEnd + near.d
    });
  }
  return ex;
}

// 每条边拆掉会怎样：丢多少「本来能到」的组合、让这些组合多走多少米
function edgeImpact(M, G, idxs) {
  const base = new Map(idxs.map((S) => [S, dijkstraMulti(G.adj, new Map([[S, 0]])).dist]));
  const out = new Map();
  for (const e of M.edges) {
    const adj = G.adj.map((list) => list.filter((a) => a.no !== e.no));
    let lost = 0, delta = 0, pairs = 0;
    for (const S of idxs) {
      const nd = dijkstraMulti(adj, new Map([[S, 0]])).dist;
      const od = base.get(S);
      for (const T of idxs) {
        if (T === S) continue;
        const a = od[T], b = nd[T];
        if (!isFinite(a)) continue;
        if (!isFinite(b)) lost++;
        else { pairs++; if (b > a) delta += b - a; }
      }
    }
    out.set(e.no, { lost, delta, pairs });
  }
  return out;
}

// ───────────────────────── 单章 ─────────────────────────
function runChapter(ch) {
  const M = normModel(ch);
  const G = buildGraph(M);
  const N = M.stations.length;
  const edges = M.edges;
  const nOneway = edges.filter((e) => e.oneway).length;
  const nZero = M.zero.length;
  const idxs = [...Array(N).keys()].filter((i) => !!G.coord[i]);

  // 站条目 → 物理站（同一座土地庙被几条线路共用的，已在 normModel 里并成一个节点）
  const nDup = M.entries - N;

  // rev[T][X] = X→T 的里程（站点到站点）
  const rev = new Map(idxs.map((T) => [T, dijkstraMulti(G.radj, new Map([[T, 0]])).dist]));

  // 每个目标站的下车表 → dtT[T][X] = 从 X 走到 T（含沿线乘车 + 最后一段土路）
  const dtT = new Map();
  for (const T of idxs) {
    const ex = exitTable(M, G, T);
    const arr = new Array(N).fill(Infinity);
    if (ex.length) {
      for (const X of idxs) {
        let best = Infinity;
        for (const x of ex) {
          if (rev.has(x.A)) { const d = rev.get(x.A)[X]; if (isFinite(d)) best = Math.min(best, d + x.cA); }
          if (rev.has(x.B)) { const d = rev.get(x.B)[X]; if (isFinite(d)) best = Math.min(best, d + x.cB); }
        }
        arr[X] = best;
      }
    }
    dtT.set(T, arr);
  }

  const single = new Set();
  for (const e of edges) {
    const a = e.fromHit.st.idx - 1, b = e.toHit.st.idx - 1;
    single.add(`${a}>${b}`);
    if (!e.oneway) single.add(`${b}>${a}`);
  }

  const cnt = { base: 0, net: 0, accessA: 0, accessB: 0, drop: 0, none: 0, noCoord: N - idxs.length };
  const accessDistsA = [], accessDistsB = [], dropDists = [];
  const dropWorst = [], noneList = [], accessExamples = [], exitExamples = [];
  const perStation = new Map();

  for (const S of idxs) {
    const ap = accessPoints(M, G, S);
    const init = new Map(), info = new Map();
    if (M.stations[S].deg > 0) { init.set(S, 0); info.set(S, { access: 0, no: 0, dir: '线上' }); }
    for (const c of ap) {
      const cost = c.access + c.ride;
      if (!init.has(c.entry) || cost < init.get(c.entry)) { init.set(c.entry, cost); info.set(c.entry, c); }
    }
    const { dist: dS, parent } = dijkstraMulti(G.adj, init);
    let reach = 0;

    for (const T of idxs) {
      if (T === S) continue;
      cnt.base++;
      if (isFinite(rev.get(T)[S])) { cnt.net++; reach++; continue; }

      // ②A：只在站点上下车（②B 一定包含它，因为站点本身就是线上的点）
      if (isFinite(dS[T])) {
        cnt.accessA++; cnt.accessB++; reach++;
        let u = T;
        while (parent[u] >= 0) u = parent[u];
        const inf = info.get(u);
        if (inf && inf.access > 0) {
          accessDistsA.push(inf.access);
          if (inf.access > 100 && accessExamples.length < 8) {
            const tag = `${dn(M, S)} → 贴 #${inf.no}（${inf.dir}）${m1(inf.access)}m`;
            if (!accessExamples.includes(tag)) accessExamples.push(tag);
          }
        }
        continue;
      }

      // ②B：只在站点上车、但允许在线中间下车
      let byExit = Infinity;
      const dt = dtT.get(T);
      for (const X of idxs) {
        const d = dS[X];
        if (!isFinite(d)) continue;
        const e2 = dt[X];
        if (isFinite(e2) && d + e2 < byExit) byExit = d + e2;
      }
      if (isFinite(byExit)) {
        cnt.accessB++; reach++;
        let exitNo = -1, exitWalk = Infinity;
        for (const x of exitTable(M, G, T)) if (x.walk < exitWalk) { exitWalk = x.walk; exitNo = x.no; }
        if (exitNo > 0) {
          accessDistsB.push(exitWalk);
          const tag = `${dn(M, T)} ← 从 #${exitNo} 中段下线走 ${m1(exitWalk)}m`;
          if (exitExamples.length < 6 && !exitExamples.includes(tag)) exitExamples.push(tag);
        }
        continue;
      }

      // ③/④：谁都到不了 → 在"能到的、同子图"的站里挑离目标最近的那个
      let bx = -1, bd = Infinity;
      for (const X of idxs) {
        if (!isFinite(dS[X])) continue;
        if (G.stationMap[X] !== G.stationMap[T]) continue;
        const d = d2(G.coord[X], G.coord[T]);
        if (d < bd) { bd = d; bx = X; }
      }
      if (bx >= 0 && bd <= DROP_CM) {
        cnt.drop++; dropDists.push(bd);
        dropWorst.push({ s: dn(M, S), t: dn(M, T), x: dn(M, bx), d: bd });
      } else {
        cnt.none++;
        if (noneList.length < 6) {
          noneList.push(`${dn(M, S)} → ${dn(M, T)}` + (bx >= 0 ? `（最近落点还差 ${m1(bd)}m）` : '（网上根本到不了）'));
        }
      }
    }
    perStation.set(S, reach);
  }

  let singleHit = 0;
  for (const S of idxs) for (const T of idxs) {
    if (S === T) continue;
    if (!isFinite(rev.get(T)[S])) continue;
    if (single.has(`${S}>${T}`)) singleHit++;
  }

  // 单向：只通一个方向、且把单向当双向就能通
  const uni = { pairs: 0, blocked: 0, examples: [] };
  const und = Array.from({ length: N }, () => []);
  for (const e of edges) {
    const a = e.fromHit.st.idx - 1, b = e.toHit.st.idx - 1;
    und[a].push(b); und[b].push(a);
  }
  const undOf = new Map();
  for (const s of idxs) {
    const seen = new Set([s]), q = [s];
    while (q.length) { const u = q.pop(); for (const v of und[u]) if (!seen.has(v)) { seen.add(v); q.push(v); } }
    undOf.set(s, seen);
  }
  for (let i = 0; i < idxs.length; i++) for (let j = i + 1; j < idxs.length; j++) {
    const A = idxs[i], B = idxs[j];
    const ab = isFinite(rev.get(B)[A]), ba = isFinite(rev.get(A)[B]);
    if (ab === ba) continue;
    uni.pairs++;
    if (undOf.get(A).has(B)) {
      uni.blocked++;
      if (uni.examples.length < 4) uni.examples.push(`${dn(M, ab ? A : B)} → ${dn(M, ab ? B : A)}`);
    }
  }

  // 零度站
  const zeroStat = [], attribGap = [];
  const seenGap = new Set();
  for (const z of M.zero) {
    const S = z.idx - 1;
    const r = perStation.get(S);
    zeroStat.push({ name: dn(M, S), reach: r === undefined ? -1 : r, of: idxs.length - 1 });
    const p = G.coord[S];
    if (!p) continue;
    for (const e of edges) {
      const pts = e.raw.points || [];
      if (pts.length < 2) continue;
      const dmin = Math.min(d2(p, pts[0]), d2(p, pts[pts.length - 1]));
      if (dmin <= 500) {
        const k = `${dn(M, S)}#${e.no}`;
        if (!seenGap.has(k)) { seenGap.add(k); attribGap.push({ name: dn(M, S), no: e.no, d: dmin }); }
        break;
      }
    }
  }

  const crit = edgeImpact(M, G, idxs);

  return {
    M, N, nOneway, nZero, nDup, idxs, cnt, singleHit, accessDistsA, accessDistsB, dropDists,
    dropWorst, noneList, accessExamples, exitExamples, zeroStat, attribGap, uni, edges, crit
  };
}

// ───────────────────────── 报表 ─────────────────────────
function statLine(arr) {
  if (!arr.length) return '';
  const a = [...arr].sort((x, y) => x - y);
  return `中位 ${m1(a[a.length >> 1])}m / 90 分位 ${m1(a[Math.floor(a.length * 0.9)])}m / 最长 ${m1(a[a.length - 1])}m`;
}

function report(res, ch, name) {
  const { M, cnt } = res;
  const helpA = cnt.net + cnt.accessA, helpB = cnt.net + cnt.accessB;
  both(`\n═══ 第 ${ch} 章「${name}」 ═══`);
  both(`站点：站条目 ${res.M.entries} 条 → 归并后 ${res.N} 座物理站（跨线路共用 ${res.nDup} 处，有坐标 ${res.idxs.length}，线上 ${res.N - res.nZero}）/ 边 ${res.edges.length} 条 / 单向 ${res.nOneway} 条 / 零度站 ${res.nZero} 个`);
  both(`站×站 有序对 ${cnt.base} 对（同站、无坐标不算）`);
  if (!cnt.base) return;
  both(`  今天能做到（单条边直达）              : ${res.singleHit} 对（${pct(res.singleHit, cnt.base)}）`);
  both(`  ① 全程网内（含站上换乘）              : ${cnt.net} 对（${pct(cnt.net, cnt.base)}），其中要换乘 ${cnt.net - res.singleHit} 对`);
  both(`  ②A 只在站点上下车（保守）             : ${cnt.accessA} 对（${pct(cnt.accessA, cnt.base)}）`);
  if (res.accessDistsA.length) both(`     起点土路：${statLine(res.accessDistsA)}`);
  both(`  ②B 允许在线中间下车（乐观）           : ${cnt.accessB} 对（${pct(cnt.accessB, cnt.base)}）`);
  if (res.accessDistsB.length) both(`     末段土路：${statLine(res.accessDistsB)}`);
  both(`  ③ 只能送到半路                        : ${cnt.drop} 对（${pct(cnt.drop, cnt.base)}）`);
  if (res.dropDists.length) both(`     落点离目标：${statLine(res.dropDists)}`);
  both(`  ④ 连半路都送不到                      : ${cnt.none} 对（${pct(cnt.none, cnt.base)}）`);
  both(`  ⇒ 规划器能帮到：保守 ${helpA} 对（${pct(helpA, cnt.base)}）／ 乐观 ${helpB} 对（${pct(helpB, cnt.base)}）  ← 今天 ${res.singleHit} 对`);
  if (res.uni.pairs) {
    const names = res.edges.filter((e) => e.oneway).map((e) => `#${e.no} ${disp(e.fromHit.st.name)}→${disp(e.toHit.st.name)}`);
    both(`  单向：${names.join('、')} 共 ${names.length} 条；只通一个方向 ${res.uni.pairs} 组（其中 ${res.uni.blocked} 组"若允许逆行就能通"，规划器按规矩不走）`);
    if (res.uni.examples.length) both(`     例：${res.uni.examples.join('；')}`);
  }
  if (res.attribGap.length) {
    both(`  归站缺口（站坐标压在线的端点上却没归到边，多是同名重复站）: ${res.attribGap.map((g) => `${g.name}↔#${g.no}`).join('、')}`);
  }
  if (cnt.noCoord) both(`  （另有 ${cnt.noCoord} 个站连坐标都没有，整段算不了）`);

  if (res.nZero) {
    const saved = res.zeroStat.filter((z) => z.reach > 0 && z.reach >= z.of * 0.5).length;
    const dead = res.zeroStat.filter((z) => z.reach <= 0).length;
    both(`  零度站 ${res.nZero} 个：规划器能救回（能到达过半站点）${saved} 个；仍完全走不动 ${dead} 个`);
    const bad = res.zeroStat.filter((z) => z.reach <= 0).map((z) => z.name);
    if (bad.length) both(`     走不动：${bad.slice(0, 14).join('、')}${bad.length > 14 ? ` …等 ${bad.length} 个` : ''}`);
    const half = res.zeroStat.filter((z) => z.reach > 0 && z.reach < z.of * 0.5).map((z) => `${z.name}(到 ${z.reach}/${z.of})`);
    if (half.length) both(`     半吊子：${half.slice(0, 10).join('、')}${half.length > 10 ? '…' : ''}`);
  }

  if (res.dropWorst.length) {
    both('  ③ 最差的 3 对：' + [...res.dropWorst].sort((a, b) => b.d - a.d).slice(0, 3)
      .map((x) => `${x.s}→${x.t}（到「${x.x}」，差 ${m1(x.d)}m）`).join('；'));
  }
  if (res.noneList.length) both('  ④ 举例：' + res.noneList.slice(0, 4).join('；'));
  if (res.accessExamples.length) both('  ②A 举例：' + res.accessExamples.slice(0, 3).join('；'));
  if (res.exitExamples.length) both('  ②B 举例：' + res.exitExamples.slice(0, 3).join('；'));

  if (res.edges.length) {
    const imp = (e) => res.crit.get(e.no) || { lost: 0, delta: 0 };
    const useless = res.edges.filter((e) => imp(e).lost === 0 && imp(e).delta < 1);
    const shortcut = res.edges.filter((e) => imp(e).lost === 0 && imp(e).delta >= 1).sort((a, b) => imp(b).delta - imp(a).delta);
    const only = res.edges.filter((e) => imp(e).lost > 0).sort((a, b) => imp(b).lost - imp(a).lost);
    both(`  边的作用（拆掉它：丢多少站对／让这些站对多走多少路）`);
    both(`     完全没用（不丢站对、也不多走路）: ${useless.length} 条` +
      (useless.length ? `（${useless.slice(0, 6).map((e) => `#${e.no} ${disp(e.fromHit.st.name)}→${disp(e.toHit.st.name)}`).join('；')}）` : ''));
    both(`     只是抄近路（不丢站对，但拆了多走）: ${shortcut.length} 条` +
      (shortcut.length ? `，最值钱的 3 条：${shortcut.slice(0, 3).map((e) => `#${e.no}(摊到每对多走 ${Math.round((imp(e).delta || 0) / Math.max(1, imp(e).pairs || 1) / 100)}m)`).join('、')}` : ''));
    both(`     唯一通道（拆了就丢站对）: ${only.length} 条` +
      (only.length ? `，最要紧的 3 条：${only.slice(0, 3).map((e) => `#${e.no}(丢 ${imp(e).lost} 对)`).join('、')}` : ''));
  }
}

// ───────────────────────── 单条规划结果 ─────────────────────────
function explain(ch, aName, bName) {
  const M = normModel(ch);
  const G = buildGraph(M);
  const find = (n) => {
    let k = M.stations.findIndex((s) => disp(s.name) === n);
    if (k < 0) k = M.stations.findIndex((s) => disp(s.name).includes(n));
    return k;
  };
  const S = find(aName), T = find(bName);
  if (S < 0 || T < 0) return;
  const ap = accessPoints(M, G, S);
  const init = new Map(), info = new Map();
  if (M.stations[S].deg > 0) { init.set(S, 0); info.set(S, { access: 0, no: 0, dir: '线上' }); }
  for (const c of ap) {
    const cost = c.access + c.ride;
    if (!init.has(c.entry) || cost < init.get(c.entry)) { init.set(c.entry, cost); info.set(c.entry, c); }
  }
  const { dist, parent, via } = dijkstraMulti(G.adj, init);
  const head = `\n── ${dn(M, S)} → ${dn(M, T)}（第 ${ch} 章）──`;
  if (!isFinite(dist[T])) { console.log(head + '\n   站点上下车口径：到不了（末段可下线口径另算）'); return; }
  const chain = [T];
  while (parent[chain[0]] >= 0) chain.unshift(parent[chain[0]]);
  const inf = info.get(chain[0]);
  console.log(head);
  if (inf && inf.no) {
    console.log(`  上 #${inf.no}（${inf.dir}）：土路 ${m1(inf.access)}m ＋ 沿线骑 ${m1(inf.ride || 0)}m → ${dn(M, chain[0])}`);
  }
  for (let i = 1; i < chain.length; i++) {
    const u = chain[i - 1], v = chain[i];
    console.log(`  #${via[v]} ${dn(M, u)} → ${dn(M, v)}  ${m1(dist[v] - dist[u])}m`);
  }
  console.log(`  合计 ${m1(dist[T])}m（${chain.length - 1} 段）`);
}

// ───────────────────────── 主流程 ─────────────────────────
function main() {
  both('# 路线规划器 · 离线试跑（只读）');
  both(`数据：${DATA_DIR}`);
  both('口径：端点归站 平面≤50m / 高差≤5m（同 RouteFollower）；图有向（oneway 只许 from→to）；边权=折线平面长度');
  both(`接驳假设：同子图、平面 ≤${m1(CAP_CM)}m、高差 ≤${m1(CAP_DZ)}m；土路是否真能走，离线测不出来（只能运行时问游戏）`);
  both('读法：① 顺着内置折线走（含站上换乘）；② 先走土路贴上线再走网（A=只在站点上下车，B=允许在线中间下车）；③ 只能送到某个站；④ 网上到不了任何"算近"的落点。');

  const chapters = lib.listChapters(lib.loadRaw({ dir: DATA_DIR }));
  const rows = [];
  for (const c of chapters) {
    if (ONLY_CH && String(c.id) !== String(ONLY_CH)) continue;
    const res = runChapter(c.id);
    report(res, c.id, c.name);
    rows.push({
      ch: c.id, name: c.name, N: res.N, edges: res.edges.length, oneway: res.nOneway, zero: res.nZero,
      ...res.cnt, single: res.singleHit, helpA: res.cnt.net + res.cnt.accessA, helpB: res.cnt.net + res.cnt.accessB
    });
  }

  both('\n═══ 汇总（站对 = 有坐标的站两两组合，去掉同站） ═══');
  both('章  名称    站点   边  单向  零度 |   站对   今天 |   ①网内  ②A保守  ②B乐观   ③半路   ④没有 | 能帮到(保守/乐观)');
  for (const r of rows) {
    both(`${String(r.ch).padEnd(2)} ${r.name.padEnd(5)} ${String(r.N).padStart(4)} ${String(r.edges).padStart(4)} ${String(r.oneway).padStart(4)} ${String(r.zero).padStart(4)} | ${String(r.base).padStart(6)} ${String(r.single).padStart(6)} | ${String(r.net).padStart(7)} ${String(r.accessA).padStart(7)} ${String(r.accessB).padStart(7)} ${String(r.drop).padStart(7)} ${String(r.none).padStart(7)} | ${pct(r.helpA, r.base)} / ${pct(r.helpB, r.base)}`);
  }

  for (const spec of SHOW) {
    const [a, b] = spec.split('|').map((s) => (s || '').trim());
    if (!a || !b) continue;
    for (const c of chapters) {
      if (ONLY_CH && String(c.id) !== String(ONLY_CH)) continue;
      try { explain(c.id, a, b); } catch (e) { /* 本章没这两站 */ }
    }
  }

  if (WRITE_FILE) {
    fs.mkdirSync(path.dirname(OUT_FILE), { recursive: true });
    fs.writeFileSync(OUT_FILE, R.join('\n') + '\n', 'utf8');
    console.log(`\n报表已写入：${OUT_FILE}`);
  }
}

main();
