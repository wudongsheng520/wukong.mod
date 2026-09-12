# 逆向 exe 落点报告：从内存直接读完整导航网格

> 承接 `导航数据可行路线-密钥与导航网格实测.md`。
> 该文档判死了"从 pak 静态解出导航多边形"这条路；本文给出**逆向 exe + 进程内反射**这条路的完整落点。

---

## 一、先纠正一个前提：密钥不必从 exe 取

实测：`A8960684…3688B49B19C2537FCD2743D8585BA1EB128` 这个 ASCII 串在
`b1-Win64-Shipping.exe`（694.7 MB）里 **0 命中**，`FAesKey` / `AES_KEY` / `PakEncryptionKey` 也全 0 命中。

也就是说：**exe 里根本没有明文密钥**。而仓库里那份密钥能用（502,366 个 pak 条目全通）。
所以"逆 exe 取密钥"这个方向本身没有产出。

**但逆转 exe 有真正的产出——内存布局与反射 API。** 下面全是真的。

---

## 二、exe 实测画像

| 项 | 值 |
|---|---|
| 文件 | `b1\Binaries\Win64\b1-Win64-Shipping.exe` |
| 大小 | 728,458,376 B（694.7 MB） |
| PE | PE32+ (0x20B)，x64，14 段 |
| ImageBase | `0x140000000` |
| EntryPoint RVA | `0x2918EB40` |
| TimeDateStamp | `0x6953A2E4` → 2025/12/30 10:01:08 UTC |
| 版本资源 | **全空**（FileVersion/ProductName 均无） |
| 导出表 | 790 个符号，RVA `0x1CEE1510` |
| 导入表 | RVA `0x2B683940` |
| 可打印字符串 | 1,602,872 条 |

**导出表里没有 UE 符号**——790 条全是第三方：`png_*`(213)、`NVSDK_*`(58)、
`agsDriverExtensions*`(26)、Wwise `SoundEngine@AK` 的 C++ mangled 名。

**引擎版本**：UE5（字符串含 `5.0.20.51904`、`LevelSequence`、`WorldPartition`、
`/Script/NavigationSystem.*`、`UnrealEngine.Plugins.PCG` 等 UE5 特征）。

---

## 三、关键事实一：游戏逻辑是**托管代码**，能直接反编译

`docs/b1GameDLL-doc/GameDll提取与构建环境.md` 已记载：真身 exe 内嵌 **1177 个 PE / .NET 程序集**，
游戏运行时由 CLR 加载。`tools/extract_gamedll.py` 已把它们提取到
`csharp/B1CSharpLoader/GameDll/`（29 个 DLL，最大 `BtlSvr.Main.dll` 35.89 MB）。

**这意味着游戏自己的逻辑可以用 ILSpy 直接读源码，不需要啃汇编。**

导航相关类型定位（本次实测）：

| 类型 | 所在程序集 |
|---|---|
| `b1.AIFuncLibForCS`（mod 现在调的寻路入口） | `BtlSvr.Main.dll` |
| `b1.UGSE_NavigationFuncLib`、`b1.AGSNavigationChunkContainerActor` | `b1.Native.dll` |
| `UnrealEngine.NavigationSystem.ARecastNavMesh` | `UnrealEngine.dll` |
| `UnrealEngine.NavigationSystem.UNavigationSystemV1` | `UnrealEngine.dll` |

---

## 四、关键事实二：进程内有**完整的运行时反射 API**（这是核心）

反编译 `UnrealEngine.Runtime.NativeReflection`（`UnrealEngine.Runtime.dll`），
确认在进程内可以调用：

```csharp
IntPtr GetClass(string path)                              // 按 "/Script/NavigationSystem.RecastNavMesh" 取 UClass
IntPtr GetStruct(string path)                             // 取 UStruct
List<string> GetPropertyNames(IntPtr unrealStruct)        // ★ 枚举一个类的全部属性（含 C++ 私有属性）
IntPtr GetProperty(IntPtr unrealStruct, string name)      // 按名取 FProperty
int GetPropertyOffset(IntPtr unrealStruct, string name)   // ★ 取属性在对象内的偏移
IntPtr GetFunction(IntPtr unrealClass, string name)       // 按名取 UFunction
int GetFunctionParamsSize(IntPtr function)
void InvokeFunctionOptimized(IntPtr obj, IntPtr fn, IntPtr args, int size)   // ★ 直接调用原生函数
IntPtr GetFunctionAddress(Delegate del, out IntPtr addr, out UObject target)
string GetUFieldPathName(IntPtr obj)
```

并且 `UnrealEngine.Runtime.UObject` 暴露：

```csharp
public IntPtr Address { get; internal set; }   // ★ 任意 UE 对象的原生指针
public IntPtr GetAddress()
```

**把这三条合起来看：**

1. 拿到任意 UE 对象 → `.Address` 得到原生指针；
2. `GetPropertyNames(Class)` 枚举出该类**所有**属性（包括托管绑定里没公开的 C++ 私有属性）；
3. `GetPropertyOffset` 得到偏移 → 直接读原生内存。

`ARecastNavMesh` 在托管绑定里只公开了一个方法（`K2_ReplaceAreaInTileBounds`），
**但这不代表拿不到导航网格**——私有字段用 `GetPropertyNames` + `GetPropertyOffset` 照样读。

---

## 五、exe 里还有函数级调试符号（辅助定位）

断言字符串里带着 UE 原生函数名，定位直接可用：

| RVA | 字符串 |
|---|---|
| `0x11E4ABB8` | `FPImplRecastNavMesh::Serialize` |
| `0x11E4B3A8` | `ARecastNavMesh::FillNavigationDataChunkActor` |
| `0x11E4F000` | `GetNavigationSystem` |
| `0x11A73EF8` | `FNavigationSystem::FindRunModeFromWorldType` |
| `0x11A73FD0` | `FNavigationSystem::AddNavigationSystemToWorld` |
| `0x11E45208` | `UNavigationSystemV1::RegisterCustomLink` |
| `0x11E45A50` | `UNavigationSystemV1::OnLevelAddedToWorld` |
| `0x11C086E0` | `UWorld::InitializeActorsForPlay` |

`FPImplRecastNavMesh::Serialize` 是关键锚点——它证明 UE 把 Recast 数据包在
`FPImplRecastNavMesh` 里，而 `ARecastNavMesh` 持有它的指针。
**这正是要从内存里读的那个结构。**

游戏自研导航 API（`BGU*`，可被 mod 直接调用）：

```
BGUProjectPointToNavigation     BGUNavigationRaycast
BGUNavigationCalPathCost        BGUGetUWorld
BGUGetAllActorsWithTagInRangeSorted
```

`BGUProjectPointToNavigation` 就是 mod 里 `WkNavProbe` 已经在用的那条。

---

## 六、这条路正好打中真正的缺口

子代理对仓库的只读普查结论：**缺的不是坐标点，是"点与点之间能不能走"的持久化连通性数据。**

现有 941 + 110 + 105 个锚点够用，但：

- 全仓**没有任何**导航采样/拓扑/网格产物；
- 内置路线只有 **4 条**手录折线 + 2 个跳跃点；
- 寻路 100% 依赖运行时调 `AIFuncLibForCS.FindPathToLocation`；
- **NavMesh 的失败模式恰恰是流式加载造成的**：
  - 跨区域截断：实测 180m→23m、290m→13m
  - 瓦片按玩家位置流式加载，超 ~200m 被截断（苍狼林林外实测）
  - 退化路径：59 次寻路中 13 次返回"2 点 / 全长 0m"

**而流式加载只影响"通过引擎 API 查询"**。内存里的 Recast 结构是实打实的数据：
拿到它，就把"运行时现问、问到哪算哪"变成**一次读全、离线落盘**。

这同时解决另外三个已记录的空白：

| 空白 | 为什么内存直读能解 |
|---|---|
| 分层地图无法判层（盘丝洞上/中/下、浮屠界） | Recast 多边形带**真实 Z**，不是 areas.json 那种 `±999999` 占位 |
| 隐藏子图"进去之前全世界没坐标" | 只要该关卡被加载过，瓦片就在内存里，可读 |
| 假连通（网格连通但被挡墙/断崖卡死） | Recast 的 poly 邻接关系 + 区域类型（area id）是权威连通性 |

---

## 七、执行落点（具体到能直接开工）

**要点：全程在游戏进程内、只读、不 Hook 不改代码。**

### 第 1 步：枚举 `ARecastNavMesh` 的真实属性表（不改游戏，纯读）

```csharp
var cls = NativeReflection.GetClass("/Script/NavigationSystem.RecastNavMesh");
var names = NativeReflection.GetPropertyNames(cls);   // 打印全部
// 找 FPImplRecastNavMesh* 那个私有字段（预期名字形如 NavMesh / NavMeshImpl / NavMeshData）
foreach (var n in names)
    A11yLog.Info($"{n}  offset=0x{NativeReflection.GetPropertyOffset(cls, n):X}");
```

这一步**不需要猜**——属性名由引擎自己给。跑一次就知道那个指针叫什么、偏移多少。

### 第 2 步：拿实例，读指针

```csharp
var world = BGUGetUWorld();                                  // 已确认存在
var navSys = ...;      // UNavigationSystemV1，或走 World->NavigationSystem
var navMesh = ...;     // ARecastNavMesh 实例（GetNavigationSystem 返回的 MainNavData）
var pImpl = *(IntPtr*)(navMesh.Address + implOffset);        // FPImplRecastNavMesh*
```

### 第 3 步：解析 `dtNavMesh`

标准 Recast 结构（`FPImplRecastNavMesh` 内）：

```
dtNavMesh
 ├ params: orig[3], tileWidth, tileHeight, maxTiles, maxPolys
 ├ m_tiles[] → dtMeshTile
 │    ├ verts[]      (float3)     ← 多边形顶点，带真实 X/Y/Z
 │    ├ polys[]      (dtPoly)     ← 顶点索引 + 邻接链接
 │    └ links[]      (dtLink)     ← 瓦片间/多边形间连接（跨区、跨层的边都在这）
 └ m_navMeshData
```

产出 = **顶点 + 多边形 + 邻接表**，直接就是"可走拓扑图"。
判定可走用 poly 的 area/type，垂直分层用顶点真实 Z。

### 第 4 步：落盘成 mod 内置数据

按关卡分段导出 JSON（顶点/面/邻接），交给 `RouteFollower` 离线查图，
运行时只做局部修正，不再依赖被截断的实时查询。

---

## 八、设备与工具现状（本次实测）

| 工具 | 状态 |
|---|---|
| Ghidra / IDA / x64dbg | **本机没有** |
| ilspycmd 8.2.0 | 有，`E:\mod\tools-ilspy\bin\ilspycmd.exe` |
| ilspycmd 运行前提 | 需 `DOTNET_ROLL_FORWARD=LatestMajor`（本机只有 .NET 10） |
| .NET SDK | 10.0.400（`E:\dotnet10`） |
| GameDll（游戏托管程序集） | 已提取，29 个 DLL，`csharp/B1CSharpLoader/GameDll/` |

因为游戏逻辑是托管的，**没有 Ghidra/IDA 也不影响**——ILSpy 读托管源码 +
进程内 `NativeReflection` 读原生内存，这两个合起来比啃 695MB 汇编高效得多。

---

## 九、本轮新增产出

| 路径 | 内容 |
|---|---|
| `E:\mod\exescan\` | PE 解析/字符串挖掘工具（自建，可复用） |
| `E:\mod\exescan\out\exescan-report.txt` | 加密常量/密钥扫描结果 |
| `E:\mod\exescan\out\exescan2-report.txt` | 关键词命中 + 上下文 |
| `E:\mod\exescan\out\exescan3-report.txt` | 导出表/导入表/段表 |
| `E:\mod\exescan\out\exe-all-strings.txt` | 全部 1,602,872 条字符串（RVA 索引） |
| `E:\mod\exescan\out\exe-nav-strings.txt` | 862 条导航相关字符串 |
| `E:\mod\exescan\out\exe-map-strings.txt` | 2,098 条地图/区域相关字符串 |
| `E:\mod\exescan\out\exe-exports.txt` | 790 条导出符号 |
| `E:\mod\exescan\decomp\` | 反编译产物（`NativeReflection`、`ARecastNavMesh`、`UObject` 等） |
