// 章节路线模型公共库：从 mod 数据文件里切出「某一章」的站点 + 内置路线边，并算连通性/度数。
// 被这两个 CLI 复用，避免两边口径漂移：
//   · check-chapter1-network.js（离线体检：逐站覆盖、连通分量、断点）
//   · export-chapter-model.js （把某一章的模型导出一份到 Mod 外面）
//
// 口径（与 mod 运行时对齐，详见 docs/第一章主线地图网-候选汇总.md §5.3）：
//   · 端点归站 = RouteFollower 的端点闸门（平面 ≤50m、高差 ≤5m）；
//   · 站点坐标按**候选集**处理（story.json 自带 x/y/z ／ game-coords.json ／ areas.json 三套都算）；
//   · 站名匹配只认"规范化后完全相同"或"正好是别名的某个分段"；
//   · 端点同时落在多站闸门内时，按整条边分配（取 from→A、to→B 且 A≠B 里距离和最小的一对）；
//   · 非 oneway 的边双向可复用；连通性按无向图算，另有向度用于看 oneway。
const fs = require('fs');
const path = require('path');

const GAME = 'E:\\Steam\\steamapps\\common\\BlackMythWukong\\b1\\Binaries\\Win64\\CSharpLoader\\Mods\\WkAccess';
const readJson = (p) => JSON.parse(fs.readFileSync(p, 'utf8').replace(/^\uFEFF/, ''));
const d2 = (a, b) => Math.hypot(a.x - b.x, a.y - b.y);
const d3 = (a, b) => Math.hypot(a.x - b.x, a.y - b.y, a.z - b.z);
const cm = (v) => (v / 100).toFixed(2);
const norm = (s) => (s || '').replace(/[（(].*?[)）]/g, '').replace(/[·・]/g, '-').trim();
const segs = (s) => norm(s).split('-').filter(Boolean);
// 站名 ↔ 数据点名的匹配：完全相同 3 分，正好是一个分段 2 分，其余 0 分。
// （"包含"匹配会让 `洞外` 挂到 `通往黑风洞外` 身上，见规划 §4.12.2。）
function nameScore(stationName, pointName) {
  const a = norm(stationName), b = norm(pointName);
  if (!b || b.length < 2) return 0;
  if (a === b) return 3;
  if (segs(a).includes(b) || segs(b).includes(a)) return 2;
  return 0;
}
const CAT = { teleport: 0, zhixian: 1, boss: 2, toumu: 2, renwu: 2, dazuo: 2 };
const pickBest = (stationName, pts) => pts
  .map((p) => ({ p, s: nameScore(stationName, p.name) }))
  .filter((x) => x.s > 0 && x.p.category !== 'start')
  .sort((x, y) => (y.s - x.s) || (norm(y.p.name).length - norm(x.p.name).length)
    || ((CAT[x.p.category] ?? 3) - (CAT[y.p.category] ?? 3)))[0];

function loadRaw(opts = {}) {
  const dir = opts.dir || GAME;
  const read = (f) => JSON.parse(fs.readFileSync(path.join(dir, f), 'utf8').replace(/^\uFEFF/, ''));
  return { dir, story: read('story.json'), bundled: read('bundled-paths.json'), areas: read('areas.json'), gc: read('game-coords.json') };
}

function listChapters(raw) {
  const r = raw || loadRaw();
  return r.story.map((c) => ({
    id: c.chapter, name: c.name,
    stations: c.lines && c.lines.length ? c.lines.flatMap((l) => l.route) : (c.route || []),
    lines: c.lines ? c.lines.map((l) => l.name) : null
  }));
}

function buildChapterModel(chapterId, opts = {}) {
  const r = loadRaw(opts);
  const chapter = r.story.find((c) => c.chapter === chapterId);
  if (!chapter) throw new Error(`story.json 里没有第 ${chapterId} 章`);
  const routes = chapter.lines && chapter.lines.length ? chapter.lines.flatMap((l) => l.route) : (chapter.route || []);
  const stations = routes.map((s, i) => ({ idx: i + 1, name: s.name, kind: s.kind, raw: s, cands: [] }));

  // areas.json / game-coords.json 的 `map` 是**子地图编号**，不是章节号：第一章 10、第二章 20…，
  // 但同一章会有多个（序章 13、斯哈里国 25、村口 31 = 第三章）。所以按"章节号 ×10 的那十位数"取范围，
  // 另外 map=0 的条目（如 game-coords 里 map=0 的「广智」）当"未分配"一并算进来。
  // `opts.mapIds` 可显式覆盖这条规则 —— 第六章就是例外：花果山挂在 **map=98**、石中境在 map=61，
  // "60~69"这条规律在那儿一条点都投不到（见 tools/export-chapter-model.js 顶部 CHAPTER_MAPS 的实测依据）。
  const inChapterMap = (mp) => mp === 0 || (Array.isArray(opts.mapIds)
    ? opts.mapIds.includes(mp)
    : (mp >= chapterId * 10 && mp <= chapterId * 10 + 9));
  const areasPts = [];
  for (const mp of r.areas) if (inChapterMap(mp.map)) for (const p of (mp.points || [])) areasPts.push(p);
  const gcPts = r.gc.filter((p) => inChapterMap(p.map));
  // 站点的别名（alsoAt）与站名同等对待——mod 里 BossNameHit / StationNames 都吃 alsoAt
  // （见 story.json「朱子真打斗（枕石坪附近）」：站名归一化后哪个数据点都对不上，
  //   靠 alsoAt 的「朱子真」「朱子真boss」两条路接回去），离线模型必须同款，否则这类站会算成"没坐标"。
  const nameSet = (st) => [st.name, ...((st.raw && st.raw.alsoAt) || [])];
  for (const st of stations) {
    // 写了 x/y/z 的站＝坐标一票优先（mod: StoryData.cs 那条），不再掺别的来源；
    // 否则按 名字 + alsoAt 别名 取候选（mod: StationNames 吃 alsoAt）。
    if (st.raw.x !== undefined) {
      st.cands.push({ src: 'story.x/y/z', pos: { x: st.raw.x, y: st.raw.y, z: st.raw.z } });
      continue;
    }
    const seen = new Set();
    for (const n of nameSet(st)) {
      const gp = pickBest(n, gcPts);
      if (gp) {
        const k = `${gp.p.x},${gp.p.y},${gp.p.z}`;
        if (!seen.has(k)) { seen.add(k); st.cands.push({ src: `game-coords#${gp.p.id}(${gp.p.name})`, pos: { x: gp.p.x, y: gp.p.y, z: gp.p.z } }); }
      }
    }
    for (const n of nameSet(st)) {
      const ap = pickBest(n, areasPts);
      if (ap) {
        const k = `${ap.p.x},${ap.p.y},${ap.p.z}`;
        if (!seen.has(k)) { seen.add(k); st.cands.push({ src: `areas#${ap.p.category}(${ap.p.name})`, pos: { x: ap.p.x, y: ap.p.y, z: ap.p.z } }); }
      }
    }
  }

  // 一个端点 → 该章所有候选里最近的那个（过闸门才算）
  const candsFor = (p) => {
    const out = [];
    for (const st of stations) {
      let best = null;
      for (const c of st.cands) {
        const planar = d2(c.pos, p), dz = Math.abs(c.pos.z - p.z);
        if (planar <= 5000 && dz <= 500 && (!best || planar < best.planar)) best = { src: c.src, planar, dz, pos: c.pos };
      }
      if (best) out.push({ st, ...best });
    }
    return out.sort((a, b) => a.planar - b.planar);
  };

  // 边：两端都归到本章站点的条目才算本章的边
  const edges = [];
  r.bundled.forEach((e, i) => {
    const fc = candsFor(e.from), tc = candsFor(e.to);
    let best = null;
    for (const a of fc) for (const b of tc) {
      if (a.st === b.st) continue;
      const sum = a.planar + b.planar;
      if (!best || sum < best.sum) best = { sum, a, b };
    }
    if (!best) return;                       // 不是本章的边（或端点在闸门外）
    let planar = 0, len3d = 0;
    for (let k = 1; k < (e.points || []).length; k++) { planar += d2(e.points[k - 1], e.points[k]); len3d += d3(e.points[k - 1], e.points[k]); }
    edges.push({
      no: i + 1, map: e.map, oneway: !!e.oneway, from: e.from, to: e.to, raw: e,
      pts: (e.points || []).length, planar, len3d,
      fromHit: best.a, toHit: best.b, selfLoop: false
    });
  });
  // 主图 / 子图：按 map 名分组，条目最多的那组是主图
  const byMap = new Map();
  for (const e of edges) byMap.set(e.map, (byMap.get(e.map) || 0) + 1);
  const mapsSorted = [...byMap.entries()].sort((a, b) => b[1] - a[1]);
  const mainMap = mapsSorted.length ? mapsSorted[0][0] : null;
  for (const e of edges) e.hidden = e.map !== mainMap;

  // 并查集 + 度数
  const parent = stations.map((_, i) => i);
  const find = (i) => (parent[i] === i ? i : (parent[i] = find(parent[i])));
  const union = (a, b) => { const ra = find(a), rb = find(b); if (ra !== rb) parent[ra] = rb; };
  const deg = new Array(stations.length).fill(0), outDeg = new Array(stations.length).fill(0), inDeg = new Array(stations.length).fill(0);
  for (const e of edges) {
    const a = e.fromHit.st.idx - 1, b = e.toHit.st.idx - 1;
    union(a, b);
    deg[a]++; deg[b]++; outDeg[a]++; inDeg[b]++;
    if (!e.oneway) { outDeg[b]++; inDeg[a]++; }
  }
  const comps = [];
  stations.forEach((s, i) => {
    const root = find(i);
    let c = comps.find((x) => x.root === root);
    if (!c) { c = { root, members: [] }; comps.push(c); }
    c.members.push(s);
  });
  comps.sort((a, b) => b.members.length - a.members.length);
  stations.forEach((s, i) => { s.deg = deg[i]; s.outDeg = outDeg[i]; s.inDeg = inDeg[i]; });
  return {
    id: chapterId, name: chapter.name, chapter, routes, stations, edges, comps, mainMap,
    maps: mapsSorted.map(([m, n]) => ({ map: m, count: n })),
    zero: stations.filter((s, i) => deg[i] === 0),
    leaves: stations.filter((s, i) => deg[i] === 1),
    orphans: [], selfLoops: edges.filter((e) => e.selfLoop),
    sinks: stations.filter((s, i) => deg[i] > 0 && outDeg[i] === 0),
    sources: stations.filter((s, i) => deg[i] > 0 && inDeg[i] === 0)
  };
}

module.exports = { GAME, loadRaw, listChapters, buildChapterModel, norm, segs, nameScore, d2, d3, cm };
