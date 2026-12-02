# CLAUDE.md

本文档为 Claude Code (claude.ai/code) 在此仓库中工作时提供指导。

## 项目概述

《黑神话：悟空》无障碍 Mod，分为两部分：

- **C# 部分：** `csharp/` — 通过 B1CSharpLoader 框架热加载的 C# Mod（**当前唯一在维护、也是唯一在发布的实现**）
- **项目公共部分：** `docs/`（公共文档 + 设计思路）

> 历史：早期还有 **UE4SS 部分**（`ue4ss/`，Lua + C++ Tolk 桥）与 **Pak 部分**（`pak/`），
> 两者均已废弃并于 2026-09-28 从仓库移除。UE4SS 那条最后改动停在 2026-08-29、C++ 插件
> 从未编译出成品、从未发布过安装包，功能已全部由 C# 版覆盖。迁移评估见
> [csharp/docs/csharp_technical_validation.md](csharp/docs/csharp_technical_validation.md)；
> 保留下来的界面控件树等资料见 [docs/archive-ue4ss/](docs/archive-ue4ss/)。

各模块 README：[C#](csharp/README.md)

> **注意：** 仓库中的 `GameDir` 软链接指向本地游戏安装目录，用于 Mod 部署和调试。

C# Mod 开发指引见 [csharp/docs/csharp_dev.md](csharp/docs/csharp_dev.md)。架构规范见 [csharp/docs/architecture.md](csharp/docs/architecture.md)。

## 项目结构

```
Root/
│
├── 📦 C# 部分 (csharp/)
│   ├── B1CSharpLoader/          # C# 加载器框架（来自上游）
│   ├── docs/                    # C# 开发文档 + 架构规范
│   ├── WkAccess/                # 无障碍 Mod 源码（详见架构规范）
│   │   ├── A11y/                # 跨游戏基础（日志、TTS、文本提取）
│   │   ├── A11yMod/             # 无障碍策略 + Harmony Patch
│   │   ├── BM/                  # 游戏数据层（场景/交互/UI 解析）
│   │   ├── ModMain.cs           # Mod 入口 + 生命周期
│   │   └── BuildInfo.cs / GlobalUsings.cs
│
├── 📦 公共部分
│   ├── docs/                    # 功能清单、设计思路、DLL 参考
│   │   └── archive-ue4ss/       # 已废弃 UE4SS 路线仅留的资料（无代码，见其 README）
│   └── tools/                   # 打包 / 发版 / 数据生成脚本
│
└── CLAUDE.md                    # 本文件
```

## 软链接索引

| 软链接 | 指向 | 用途 |
|---|---|---|
| `GameDir` | 游戏安装根目录 | 根入口（部署与调试都经它） |

## 提交规范

使用 Conventional Commits，格式：`<type>(<scope>): <简短中文描述>`

允许的 type：

| type | 使用场景 |
|---|---|
| `cs` | C# 代码变更 |
| `lua` | Lua 脚本变更 |
| `cpp` | C++ 代码变更 |
| `docs` | 文档变更 |
| `chore` | 构建、配置、杂项 |
| `ref` | 参考资料变更 |
| `TODO` | TODO 计划项 |

scope 为模块名，按功能域划分，不具体到类/文件，例如：

| type | scope 示例 |
|---|---|
| `cs` | `A11y`, `BM`, `A11yMod`, `BM.UI` |
| `lua` | `WkUIHook`, `WkConfig` |
| `docs` | `DLL`, `CLAUDE`, `csharp_dev` |
| `ref` | `GameDll` |

原则：**原子提交** — 每个提交只解决一个问题，不混入不相关的修改。

示例：

```
cs(A11y): 设置菜单完整朗读（类型 - 名称 - 值）
cs(A11yMod): 日志格式统一为 {cn}#{gsid}
docs(DLL): 添加 GameDLL 类导航文档
lua(WkUIHook): 更新读屏焦点跟随逻辑
chore: 忽略 mod 文件夹软连接
```

## 录路线 / 轨迹 → 入网

用户说「我录了路线/轨迹，你看看怎么进网」时，**按 [docs/路线入网-看轨迹到入网四步.md](docs/路线入网-看轨迹到入网四步.md) 跑**：
一次读完 → 一次拼+算+对账 → 一次入网，4 次工具调用干完。

不要每读一条日志/一条路线就开一个临时脚本回读一遍，也不要在几十厘米的 z 插值上来回抠
（2026-12-02 用户明确批评过一次这样把上下文烧掉 14%）。

## 附件区（`release/`，不进 git）

`release/` 已在 `.gitignore` 里（只留打包脚本与发布产物在本地）。

> **`release/操作键位说明.txt` 由用户手工维护：未经用户明确允许，不要修改这个文件**
> ——措辞、格式、错别字、条目增删都别动（2026-10-13 用户明确要求）。
> 它随包发布，并作为 `WkAccess-keybindings.txt` 单独挂在 GitHub Releases（项目的"云端附件区"）上，
> 上传命令见 `tools\release-upload.ps1` 头部的 `-ExtraFile 'release\操作键位说明.txt=WkAccess-keybindings.txt'`
> （远端名必须纯 ASCII，否则会被 GitHub 改名成 `default.txt`）。
> 用户改完这份文件并要求"同步到云"时：把本地这份**原样**（字节一致）传到对应 release 上
> ——GitHub 没有"替换附件内容"的接口，只能先删旧附件、再传同名新附件。

