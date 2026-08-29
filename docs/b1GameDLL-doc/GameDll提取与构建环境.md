# GameDll 提取与构建环境（2026-08-09 实测定稿）

> 给后来的开发者：编译本 mod **必需**的 GameDll 不会自动出现，按本文提取一次即可；
> **游戏更新后必须重新提取**（Steam 自动更新会导致类型对不上，编译报错）。

## 1. 背景：GameDll 从哪来？

编译 WkAccess 需要引用游戏的托管程序集（`b1.Native`、`BtlSvr.Main`、`UnrealEngine`、
`UnrealEngine.Runtime`、`GSE.*` 等，位于 `csharp/B1CSharpLoader/GameDll/`）。

这些 DLL **不在游戏目录里、不随仓库分发**——它们内嵌在游戏真身 exe 中，游戏运行时才被
CLR（mscoree）加载进内存。所以"全盘搜不到 b1.Native.dll"是正常现象，**不是文件缺失**。

### 关键坑：启动器 ≠ 真身

| 文件 | 大小 | 说明 |
|---|---|---|
| `游戏目录/b1.exe` | ~370KB | 只是启动器壳，**没有**托管程序集（扫描 0 个内嵌 PE） |
| `游戏目录/b1/Binaries/Win64/b1-Win64-Shipping.exe` | ~728MB | **真身**：1177 个内嵌 PE、.NET 元数据（BSJB）、mscoree CLR 宿主 |

实测：提取脚本必须指向 `b1-Win64-Shipping.exe`，指向 `b1.exe` 会得到
`No .NET assemblies identified`。

### 另一个坑：上游 GameDll 版本落后

B1CSharpLoader 上游仓库（master/dev/extract-dlls 三个分支）自带的 GameDll 来自**旧游戏版本**，
缺 `GSMapAreaSpriteData` 等新类型，编译本仓库源码会报
`CS0234: 命名空间"b1"中不存在类型或命名空间名"GSMapAreaSpriteData"`。
**不要用上游的 GameDll，必须从当前游戏提取。**

## 2. 提取方法

```bash
# 脚本在仓库 tools/ 下（从上游 extract-dlls 分支引入，已随仓库版本化）
python tools/extract_gamedll.py --exe "<游戏目录>\b1\Binaries\Win64\b1-Win64-Shipping.exe" --out csharp\B1CSharpLoader\GameDll
```

- 脚本自动跳过系统程序集（`System.*`、`Microsoft.Bcl.*`、`mscorlib`、`netstandard`）。
- **`System.Memory.dll` 会被跳过，但 csproj 显式引用它**——提取后需从旧 GameDll 补拷一份：
  `cp csharp/B1CSharpLoader/GameDll-upstream-backup/System.Memory.dll csharp/B1CSharpLoader/GameDll/`
  （第一次提取时已做；重新提取后记得再做）。

### 提取后验证

```python
# git bash 的 grep 对二进制不可靠，用 python 验证
python -c "print(open(r'csharp\B1CSharpLoader\GameDll\BtlSvr.Main.dll','rb').read().find(b'GSMapAreaSpriteData'))"
# 输出非 -1 即 OK
```

## 3. 构建环境

| 项 | 说明 |
|---|---|
| dotnet SDK | 装在本机 `%USERPROFILE%\.dotnet`（**不在 PATH**），`build.ps1` 已做回退查找 |
| 一键构建 | 仓库根目录 `build.bat`（双击 = 编译 + 自动部署） |
| GameDir 联接 | 仓库根 `GameDir` 目录联接（junction）→ 游戏安装目录，`csproj` post-build 自动复制 DLL/NAudio/hrtf/areas.json 到游戏 `b1\Binaries\Win64\CSharpLoader\Mods\WkAccess` |
| 手动构建 | `cd csharp && dotnet build CSharpMods.sln` |

重新创建 GameDir 联接（如果失效）：

```cmd
mklink /J <仓库根>\GameDir <游戏安装目录>
```

## 4. 已知导航问题（实测日志证据，2026-08-09）

给接手导航系统（BM/Navigation/）的开发者：

- `AIFuncLibForCS.FindPathToLocation`（怪物实际使用的 UE NavMesh）对**远距离目标**
  （目标在未流送加载的 NavMesh 区外）返回"**2 个路径点、全长 0m**"的退化路径。
- 旧代码 `pts.Count >= 2` 检查放行 → 跟随循环 `remaining < ArriveCm` 立即成立 →
  **播报假"已到达"**。这就是"短距离精准、长路线不行"的直接原因。
- 日志证据（WkAccess.log）：59 次寻路全部 NavMesh 模式，13 次为 2 点 0m；
  网格 A* 回退（RouteSolver）从未触发（退化路径被当作成功）。
- 顺带：现有射线扫图网格（GridScanner）仅覆盖全图一小块且碎片化（3m 网格 1 万节点，
  全图 1.5km×1.5km 满覆盖需 ~25 万节点），长路线兜底不可靠。
- 后续方向（供参考，未实现）：
  1. 退化路径拦截（≥3 不重合点 / 末点更接近目标 / 全长 ≥ 直线 1/3）+ 接力寻路
     （沿玩家→目标直线探测当前可到达最远点，走到后重查，逐段续接）；
  2. 离线整图路网：`NavigationProbe.ProbeMapAreaData`（Ctrl+D3）已验证游戏内置行旅图
     `DA_MapArea_Detail_*` 数据"值>0 = 可走区域"（玩家可走点有值、空气墙内无值），
     可离线导出整图路网替代射线扫描。
