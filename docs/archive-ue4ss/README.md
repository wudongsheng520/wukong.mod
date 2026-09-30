# UE4SS 路线存档

**这里只存资料，没有任何可运行的代码。UE4SS 那条实现路线已于 2026-09-28 从仓库移除。**

## 为什么移除

项目的无障碍功能最早是用 UE4SS（Lua + C++ Tolk 桥）做的，后来整条迁到 C#
（`csharp/WkAccess`，经 B1CSharpLoader 热加载）。迁移的评估过程见
[`csharp/docs/csharp_technical_validation.md`](../csharp/docs/csharp_technical_validation.md)。

UE4SS 那份实现最后一次改动是 2026-08-29，此后没再动过；它的 C++ 插件也从未编译出
成品（仓库里没有任何 DLL），从未发布过安装包。功能已全部由 C# 版覆盖，故整体删除，
只把下面这些"重新采集很费事"的资料留下备查。

## 留了什么

| 内容 | 说明 |
|---|---|
| `BUI.WidgetTree/` | 7 份游戏界面控件树转储（设置、装备、天赋、天赋主界面、BenchMark、Loading 等）。当初是逐张界面手动扫出来的；C# 侧虽有 `BM/UI/WidgetTreeDumper.cs` 可在游戏内重新转储，但要一张张界面开着扫，留着省事。**注意：抓取时间早于 2026-09-28，游戏改版后结构与行号可能已变，只能当参考，别当现状。** |
| `HFS01-levels.txt` | 关卡 / 地图路径清单（`Startup:` / `HFS:` 段），用于把地图资源路径对到关卡。 |
| `dev.md` | 原始开发笔记（UE4SS Mod 开发环境等），原样保留。 |
| [`确认弹窗朗读-老焦点提取器.md`](确认弹窗朗读-老焦点提取器.md) | 确认弹窗朗读的**老方案**（Lua 原版 + C# 移植版逐字留档）：焦点落到按钮上才开口、把题面拼在按钮名后面。2026-09-30 由 C# 的 `BM/UI/ConfirmSpeaker.cs`（页面级直读 `DSConfirm`）取代，代码从 `B1WidgetExtractors.cs` 删除，留本档备查（含捞回步骤）。 |

## 当时没跟着留下的

- `logs/dll_loads.txt`（游戏加载的 DLL 清单，随时能再看）
- `_note.txt`（未完成的 TODO：C++ 暴露日志接口给 Lua）
- Lua 脚本（18 文件 / 63 KB）、C++ 插件源码（8 文件 / 21 KB）、
  `release/`（只有上游框架 Mod，无本项目产物）、`tools/`、`xmake.lua`、`.luarc.json`

这些仍可在 git 历史里找到：删除它们的提交是仓库中搜
`ue4ss` 相关路径的最后一次改动。

> 补充（2026-09-30）：被删的 Lua 脚本里，**确认弹窗朗读那一段**
> （`WkUIHook.lua` 的 `GetTextFuncMap["BI_ReconfirmBtn_C"]`）后来单独抄回本目录留档，
> 见上面表格最后一行——它是"老方案"的最后一块拼图。
