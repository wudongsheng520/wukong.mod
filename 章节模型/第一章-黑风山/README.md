# 第一章-黑风山 —— 第1章「黑风山」路线模型（Mod 外面的独立副本）

生成时间：2026-10-15 22:33　生成器：`_tools/export-chapter-model.js 1`

| 文件 | 说明 |
|---|---|
| `story-第一章.json` | `story.json` 里第 1 章的对象（31 站，字段原样） |
| `bundled-paths-第一章.json` | 属于本章的内置路线条目（30 条，字段原样） |
| `路线网.md` | 人读版：站点表、边表、一跳关系、连通性结论 |
| `manifest.json` | 机器可读清单 + 源文件 sha256（用于以后核对有没有被改过） |
| `源文件快照/` | 生成当时的全量 `story.json` / `bundled-paths.json` |

## 为什么要单独放一份

游戏目录里的 mod 文件夹（`…\CSharpLoader\Mods\WkAccess`）**重装/更新会被整份覆盖**，
而这些模型是逐章手录 + 逐条过闸门攒出来的，所以每完成一章就往外导一份留档。

## 怎么用

- 看模型：直接读 `路线网.md`。
- 核一遍：`node _tools/check-chapter1-network.js 1`（逐站覆盖、连通分量、断点）。
- 重新导出：`node _tools/export-chapter-model.js 1`（覆盖本目录；加 `--dry` 只报不写）。
- 回灌要点见 `路线网.md` §六。
