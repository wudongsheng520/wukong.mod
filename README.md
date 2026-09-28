# Black Myth: WuKong - A11y Mod

> An accessibility mod for "Black Myth: Wukong"
>
> 适用于游戏 <黑神话：悟空> 的无障碍补丁


## Mod 组成

本 Mod 现为 **C# 单一实现**，经加载器框架热加载进游戏：

| 部分 | 目录 | 机制 | 文档 |
|------|------|------|------|
| **C# Mod** | `csharp/` | C# 程序集，基于 [B1CSharpLoader](https://github.com/czastack/B1CSharpLoader) 热加载 | [说明](csharp/README.md) |

> **历史（已废弃）**：早期还有 **UE4SS Mod**（`ue4ss/`，Lua + C++ 插件，基于
> [UE4SS](https://docs.ue4ss.com/) 框架注入）与 **Pak Mod**（`pak/`，UE `.pak` 打包格式）。
> 两者均已停止维护，并于 2026-09-28 从仓库移除：UE4SS 那条最后改动停在 2026-08-29，
> 其 C++ 插件从未编译出成品、从未发布过安装包，功能已全部由 C# 版覆盖。
> 重新采集较费事的界面控件树等资料保留在 [docs/archive-ue4ss/](docs/archive-ue4ss/)。


## Mod 安装

> 注意：MOD 开发中！使用时需要注意保存当前的存档。

安装参考:

- 见 [Releases](https://github.com/wuyu890chat/wukong.mod/releases) 中最新稳定版压缩包内的《安装说明.txt》


## Mod 开发

See: [CLAUDE.md](CLAUDE.md)


## LICENSE

本项目基于 [MIT License](LICENSE)
