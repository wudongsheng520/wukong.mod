#!/usr/bin/env node
// 章节路线模型导出器 —— 把「某一章」从 mod 数据里切出来，导一份 Mod 外面的独立副本。
//
// 用法：
//   node tools/export-chapter-model.js <章号>            导出到 章节模型/第N章-XXX/
//   node tools/export-chapter-model.js <章号> --dry      只报数，不写文件
//   node tools/export-chapter-model.js <章号> --out <目录>
//
// 读的是**游戏目录里正在跑的 mod 数据**（L.GAME），不是仓库里的副本：
//   story.json（站点）、bundled-paths.json（内置路线边）、areas.json / game-coords.json（坐标候选）。
//
// 产出（与 2026-10-26 那版第三章副本同格式）：
//   story-第N章.json          story.json 里这一章的对象，字段原样
//   bundled-paths-第N章.json  两端都归到本章站点的内置路线条目，字段原样
//   路线网.md                 人读版：总览／站点表／边表／一跳关系／连通性／怎么回灌
//   manifest.json             机器可读清单 + 源文件 sha256
//   源文件快照/               生成当时全量的 story.json / bundled-paths.json
//   README.md                 这份副本是什么、怎么用
//
// ⚠ 第一章／第三章的副本是 2026-10-15 / 2026-10-26 用原脚本（当时放在 `_tools/`，**没入库**）
//   生成的；本文件是 2026-11-09 按那两份成品的格式复写的，只对**新章节**产出过东西。
//   老两份请勿拿它覆盖——格式细节（§四 备注截断长度等）不一定逐字一致。

const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const L = require('./lib-chapter-model.js');

// ── 章号 → 坐标点的 map 编号 ────────────────────────────────────────────────
// lib 的默认规则是「章号×10 … 章号×10+9」，第一~五章都吃得住（10/20/30/40/50）。
// 第六章是例外：areas.json / game-coords.json 里花果山整片都挂在 **map=98**（不是 60~69），
// 石中境（石卵背面）在 **map=61**。实测依据（2026-11-09）：
//   map=98 的 40 个点全是花果山地面点位（山脚-青嶂道／望犀坡／见鹿林／捕螂汀／水帘洞-峰回路／天真顶…）；
//   map=61 唯一点位 = 石中境；map=92（浮屠塔）／62（梅见峰）属第三章副本，本章不取。
const CHAPTER_MAPS = { 6: [98, 61] };
const CN = ['', '一', '二', '三', '四', '五', '六', '七', '八', '九'];

const argv = process.argv.slice(2);
const chapterId = parseInt(argv[0], 10);
const optVal = (k) => { const i = argv.indexOf(k); return i >= 0 ? argv[i + 1] : null; };
const dry = argv.includes('--dry');
if (!chapterId) {
  console.error('用法: node tools/export-chapter-model.js <章号> [--out <目录>] [--dry]');
  process.exit(1);
}

const pad = (n) => String(n).padStart(2, '0');
const now = new Date();
const stamp = `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())} ${pad(now.getHours())}:${pad(now.getMinutes())}`;
const m1 = (v) => (v / 100).toFixed(1);
const coordText = (p) => `${p.x},${p.y},${p.z}`;

// ── 建模 ────────────────────────────────────────────────────────────────────
const m = L.buildChapterModel(chapterId, { mapIds: CHAPTER_MAPS[chapterId] });
const dirName = `第${CN[chapterId] || chapterId}章-${m.name}`;
const outDir = optVal('--out') || path.join(__dirname, '..', '章节模型', dirName);

// 站点 → 边实际命中的那套坐标（§二 要显示"运行时真正用上的值"）
const hitByStation = new Map();
for (const e of m.edges) {
  for (const h of [e.fromHit, e.toHit]) {
    if (!hitByStation.has(h.st)) hitByStation.set(h.st, h);
  }
}
const stationsWithEdges = m.stations.filter((s) => s.deg > 0).length;
const noCand = m.stations.filter((s) => !s.cands.length);

// ── 未归站的本章路线（bug 探测器：地图属本章、但两端没落进任何站点闸门）────────
const chapterMapSet = new Set(m.maps.map((x) => x.map));
const edgeNos = new Set(m.edges.map((e) => e.no));
const unattributed = [];
{
  const plain = [];
  for (const st of m.stations) for (const c of st.cands) plain.push({ st, pos: c.pos });
  const nearest = (p) => {
    let best = null;
    for (const c of plain) {
      const planar = L.d2(c.pos, p), dz = Math.abs(c.pos.z - p.z);
      if (!best || planar < best.planar) best = { st: c.st, planar, dz };
    }
    return best;
  };
  const allBundled = JSON.parse(fs.readFileSync(path.join(L.GAME, 'bundled-paths.json'), 'utf8').replace(/^\uFEFF/, ''));
  allBundled.forEach((e, i) => {
    if (!chapterMapSet.has(e.map) || edgeNos.has(i + 1)) return;
    unattributed.push({ no: i + 1, from: nearest(e.from), to: nearest(e.to), pts: (e.points || []).length });
  });
}

// ── 源文件指纹 ──────────────────────────────────────────────────────────────
const sources = ['story.json', 'bundled-paths.json'].map((f) => {
  const buf = fs.readFileSync(path.join(L.GAME, f));
  return {
    file: f, bytes: buf.length,
    sha256: crypto.createHash('sha256').update(buf).digest('hex').toUpperCase(),
    buf
  };
});

// ── 路线网.md ───────────────────────────────────────────────────────────────
const shortMap = (mp) => String(mp).split('/').pop();

function coordCell(st) {
  const hit = hitByStation.get(st);
  if (!st.cands.length) return '查不到坐标';
  const c = hit ? hit : st.cands[0];
  const extra = st.cands.length > 1 ? ` ／ 共 ${st.cands.length} 套` : '';
  const mark = hit ? ' · 边命中' : '';
  return `\`${coordText(c.pos)}\`（${c.src}${mark}${extra}）`;
}

function kindCell(st) {
  const k = st.kind || 'interact';
  return st.raw && st.raw.hidden ? `${k} · 隐藏` : k;
}

function section1() {
  const edgesByMap = m.maps.map((x) => `${shortMap(x.map)}：${x.count} 条`).join('；');
  const sinks = m.sinks.length
    ? m.sinks.map((s) => `${s.name}（${s.inDeg} 入 / ${s.outDeg} 出）`).join('、')
    : '无';
  return [
    '## 一、总览',
    '',
    '| 项 | 值 |',
    '|---|---:|',
    `| 站点（story.json 第 ${m.id} 章） | **${m.stations.length}** |`,
    `| 内置路线（属于本章的条目） | **${m.edges.length}**（${edgesByMap || '无'}） |`,
    `| 有边的站 | **${stationsWithEdges} / ${m.stations.length}** |`,
    `| 弱连通分量 | **${m.comps.length}** |`,
    `| 叶子站（只有 1 条边） | ${m.leaves.length} 个 |`,
    `| 有向汇点（有边但出边 0） | ${sinks} |`,
    `| 查不到坐标的站 | ${noCand.length ? `${noCand.length} 个：${noCand.map((s) => s.name).join('、')}` : '无'} |`,
    ''
  ].join('\n');
}

function section2() {
  const rows = m.stations.map((st, i) =>
    `| ${i + 1} | ${st.name} | ${kindCell(st)} | ${coordCell(st)} | ${st.deg} |`);
  return [
    '## 二、站点（按 story.json 里的顺序）',
    '',
    '| # | 站名 | 类型 | 坐标（来源） | 边数 |',
    '|---:|---|---|---|---:|',
    ...rows,
    '',
    '> 坐标可能有多套来源（`story.json` 自带 x/y/z ／ `areas.json` 第三方地图点 ／ `game-coords.json` 复活站坐标），',
    '> 上表优先显示**边实际命中的那一套**（也就是 mod 运行时真正用上的值），标了「边命中」；',
    '> 没有边命中的站才退回候选优先级（story → game-coords → areas）。投不到坐标的站会写「查不到」。',
    ''
  ].join('\n');
}

function section3() {
  if (!m.edges.length) return ['## 三、内置路线（本章 0 条）', '', '（本章还没有任何两端都归到站点的内置路线。）', ''].join('\n');
  const rows = m.edges.map((e) =>
    `| ${e.no} | ${e.oneway ? '**单向** ' : ''}${e.fromHit.st.name} → ${e.toHit.st.name} | ${e.pts} | ${m1(e.planar)} | ${m1(e.len3d)} | ${e.hidden ? '隐藏子图' : '主图'} |`);
  return [
    `## 三、内置路线（本章 ${m.edges.length} 条）`,
    '',
    '| 条目 | 方向 | 点 | 平面 m | 三维 m | 图 |',
    '|---:|---|---:|---:|---:|---|',
    ...rows,
    ''
  ].join('\n');
}

function section4() {
  if (!m.edges.length) return ['## 四、一跳关系（一条一行，括号里是条目号与长度）', '', '（无）', ''].join('\n');
  const rows = m.edges.map((e) => {
    const note = String(e.raw.note || '（无备注）').replace(/\s+/g, ' ');
    const cut = note.length > 90 ? `${note.slice(0, 90)}…` : note;
    return `- ${e.fromHit.st.name} → ${e.toHit.st.name}　（条目 \`#${e.no}\`，${m1(e.planar)}m／${e.pts} 点${e.oneway ? '，**单向**' : ''}）　—　${cut}`;
  });
  return ['## 四、一跳关系（一条一行，括号里是条目号与长度）', '', ...rows, ''].join('\n');
}

function section5() {
  const rows = m.comps.map((c, i) => {
    const n = c.members.length;
    const who = n > 2 ? `${c.members[0].name} … ${c.members[n - 1].name}` : c.members.map((s) => s.name).join('、');
    return `| ${i + 1} | ${n} | ${who} |`;
  });
  const sinks = m.sinks.length
    ? m.sinks.map((s) => `${s.name}（${s.inDeg} 入 / ${s.outDeg} 出）`).join('、')
    : '无';
  return [
    '## 五、连通性',
    '',
    '| 分量 | 站数 | 成员 |',
    '|---:|---:|---|',
    ...rows,
    '',
    `- **没有边的站**：${m.zero.length ? m.zero.map((s) => s.name).join('、') : '无'}`,
    `- **有向汇点**（只能进不能出，通常是 \`oneway\` 的既定代价）：${sinks}`,
    '- 判断口径：非 `oneway` 的边按**双向可复用**算；端点归站用 `RouteFollower` 的端点闸门（平面 ≤50m／高差 ≤5m）；',
    '  连通性按无向图算（两个朝向都算连上）。口径实现在 `tools/lib-chapter-model.js`。',
    ''
  ].join('\n');
}

function section6() {
  const N = CN[m.id] || m.id;
  return [
    '## 六、怎么用这份副本',
    '',
    `- **回灌进 mod**：把 \`story-第${N}章.json\` 里的这一章对象换回 \`story.json\`（同 chapter 号），`,
    `  把 \`bundled-paths-第${N}章.json\` 里的条目追加回 \`bundled-paths.json\` 末尾（该文件是"每行一条、行首逗号"的数组写法，`,
    '  追加时保持"原有内容逐字节保留 + 末尾 `]` 前插 `\\n,{...}`"）。',
    `- **再生成**：\`node tools/export-chapter-model.js ${m.id}\`（会覆盖本目录）。`,
    `- **换位置**：\`node tools/export-chapter-model.js ${m.id} --out <目录>\`。`,
    '- 本副本**不是** mod 运行时读的文件：mod 只读游戏目录里的 `story.json` / `bundled-paths.json`，',
    '  这里改了不会影响游戏，改的是"留档"。',
    ''
  ].join('\n');
}

function section7() {
  if (!unattributed.length) return null;
  const rows = unattributed.map((u) =>
    `| ${u.no} | ${u.pts} | ${u.from.st.name}（${m1(u.from.planar)}m／${m1(u.from.dz)}m） | ${u.to.st.name}（${m1(u.to.planar)}m／${m1(u.to.dz)}m） |`);
  return [
    '## 七、地图属本章、但两端没归到站的条目',
    '',
    '> 这些条目 `map` 就是本章的关卡，**运行时照常能用**（`RouteFollower` 拿玩家位置比端点，不看站点），',
    '> 但两端至少有一头离最近站点超出端点闸门（平面 50m／高差 5m），所以进不了本站点表、也算不进连通性。',
    '> 要么补一个站点把端点接住，要么就这样放着——不影响玩家实际导航。',
    '',
    '| 条目 | 点 | from 最近站 | to 最近站 |',
    '|---:|---:|---|---|',
    ...rows,
    ''
  ].join('\n');
}

const netMd = [
  `# 第${m.id}章 ${m.name} · 主线路线模型`,
  '',
  `> **这是 Mod 外面的一份独立副本**（由 \`tools/export-chapter-model.js ${m.id}\` 生成于 ${stamp}）。`,
  `> 站点表来自游戏目录 \`story.json\` 的第 ${m.id} 章，路线边来自游戏目录 \`bundled-paths.json\` 里**两端都归到本章站点**的条目。`,
  '> 数据快照指纹（sha256）见 `manifest.json`；同目录的 `源文件快照/` 是生成当时的全量源文件，回灌/对账都用得上。',
  '',
  section1(), section2(), section3(), section4(), section5(), section6(), section7()
].filter((x) => x !== null && x !== undefined && x !== false).join('\n');

// ── manifest.json ───────────────────────────────────────────────────────────
const manifest = {
  chapter: m.id,
  chapterName: m.name,
  dir: dirName,
  generatedAt: stamp,
  generator: 'tools/export-chapter-model.js',
  sourceDir: L.GAME,
  source: Object.fromEntries(sources.map((s) => [s.file, { bytes: s.bytes, sha256: s.sha256 }])),
  counts: {
    stations: m.stations.length,
    edges: m.edges.length,
    edgeNumbers: m.edges.map((e) => e.no),
    unattributedChapterMapEdges: unattributed.map((u) => u.no),
    stationsWithEdges,
    components: m.comps.length,
    zeroStations: m.zero.map((s) => s.name),
    leafStations: m.leaves.map((s) => s.name),
    directedSinks: m.sinks.map((s) => `${s.name}（${s.inDeg} 入 / ${s.outDeg} 出）`),
    onewayEdges: m.edges.filter((e) => e.oneway).map((e) => e.no),
    stationsWithoutCoords: noCand.map((s) => s.name)
  },
  maps: m.maps,
  components: m.comps.map((c) => c.members.map((s) => s.name))
};

// ── README.md ───────────────────────────────────────────────────────────────
const readme = [
  `# ${dirName} —— 第${m.id}章「${m.name}」路线模型（Mod 外面的独立副本）`,
  '',
  `生成时间：${stamp}　生成器：\`tools/export-chapter-model.js ${m.id}\``,
  '',
  '| 文件 | 说明 |',
  '|---|---|',
  `| \`story-第${CN[m.id] || m.id}章.json\` | \`story.json\` 里第 ${m.id} 章的对象（${m.stations.length} 站，字段原样） |`,
  `| \`bundled-paths-第${CN[m.id] || m.id}章.json\` | 属于本章的内置路线条目（${m.edges.length} 条，字段原样） |`,
  '| `路线网.md` | 人读版：站点表、边表、一跳关系、连通性结论 |',
  '| `入网记录.md` | 手写：每一条边为什么进网、还差什么（生成器不碰这个文件） |',
  '| `manifest.json` | 机器可读清单 + 源文件 sha256（用于以后核对有没有被改过） |',
  '| `源文件快照/` | 生成当时的全量 `story.json` / `bundled-paths.json` |',
  '',
  '## 为什么要单独放一份',
  '',
  '游戏目录里的 mod 文件夹（`…\\CSharpLoader\\Mods\\WkAccess`）**重装/更新会被整份覆盖**，',
  '而这些模型是逐章手录 + 逐条过闸门攒出来的，所以每完成一章就往外导一份留档。',
  '',
  '## 怎么用',
  '',
  '- 看模型：直接读 `路线网.md`；想知道某条边怎么来的、判过没过闸门，读 `入网记录.md`。',
  `- 重新导出：\`node tools/export-chapter-model.js ${m.id}\`（覆盖本目录除 \`入网记录.md\` 外的一切；加 \`--dry\` 只报不写）。`,
  '- 回灌要点见 `路线网.md` §六。',
  ''
].join('\n');

// ── 落盘 ────────────────────────────────────────────────────────────────────
const summary = [
  `第 ${m.id} 章 ${m.name}: 站点 ${m.stations.length}｜属于本章的边 ${m.edges.length}｜有边的站 ${stationsWithEdges}｜分量 ${m.comps.length}｜叶子 ${m.leaves.length}｜汇点 ${m.sinks.length}｜无坐标站 ${noCand.length}｜未归站条目 ${unattributed.length}`,
  ...m.edges.map((e) => `  #${e.no} ${e.fromHit.st.name} → ${e.toHit.st.name}（${m1(e.planar)}m／${e.pts} 点）${e.oneway ? ' [单向]' : ''}`),
  ...unattributed.map((u) => `  ≠ #${u.no} 未归站（from 最近「${u.from.st.name}」${m1(u.from.planar)}m／to 最近「${u.to.st.name}」${m1(u.to.planar)}m）`)
];
console.log(summary.join('\n'));

if (dry) {
  console.log(`\n[dry] 没写文件；本应写到 ${outDir}`);
  process.exit(0);
}

fs.mkdirSync(path.join(outDir, '源文件快照'), { recursive: true });
const w = (name, text) => fs.writeFileSync(path.join(outDir, name), text, 'utf8');
w(`story-第${CN[m.id] || m.id}章.json`, `${JSON.stringify(m.chapter, null, 2)}\n`);
w(`bundled-paths-第${CN[m.id] || m.id}章.json`, `${JSON.stringify(m.edges.map((e) => e.raw), null, 2)}\n`);
w('路线网.md', netMd);
w('manifest.json', `${JSON.stringify(manifest, null, 2)}\n`);
w('README.md', readme);
for (const s of sources) fs.writeFileSync(path.join(outDir, '源文件快照', s.file), s.buf);
console.log(`\n已写出 ${outDir}`);
