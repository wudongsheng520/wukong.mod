# ImcDump —— 输入映射上下文（IMC_*.uasset）摊平器

把《黑神话：悟空》pak 里的 EnhancedInput `IMC_*.uasset` 读出来，逐条打印
**「键 → 输入动作」**，附带 `bIsPlayerMappable` / `PlayerMappableOptions.Name` / 触发器和修饰器。

## 为什么需要它

「哪个键 → 哪个动作」这一层只存在于 IMC 资产里：DLL 里只有 `b1.GSUIActionEn` 枚举和
各页面的 `OnInput*` 处理函数，**没有任何地方写着绑定关系**。行旅图要接键位、要判断
「←→ 到底是切章节还是跳记号」，只能从这里读。

## 环境

- **.NET 10 SDK**：`E:\dotnet10\dotnet.exe`（本机 `dotnet` 在 PATH 里只有 8.0，必须用全路径）
- `Wukong_Release.usmap`：复用 `../PakPeek/Wukong_Release.usmap`（本工具会向上找，也认这个同目录）
- `oo2core_9_win64.dll`：**只有 Oodle 压缩的条目才需要**。放 `tools/PakPeek/` 或本目录即可。
  游戏本体是**静态链接** Oodle 的（`b1-Win64-Shipping.exe` 里有 `OodleLZ_Decompress`、
  但全盘没有 `oo2core_9_win64.dll`），所以这个文件只能从外部拿，不能从游戏目录里找。

## 用法

```powershell
cd E:\mod\tools\ImcDump
E:\dotnet10\dotnet.exe run -c Release -- IMC_BattleMap          # 单个
E:\dotnet10\dotnet.exe run -c Release -- IMC                    # 全部 IMC
E:\dotnet10\dotnet.exe run -c Release -- IMC --json out-imc.json # 另存 JSON
```

输出示例（2026-12-02 实取）：

```
### IMC_BattleMap  (2 条映射)
  [1] -> IA_B1BattleMap
        Key.KeyName = M
        bIsPlayerMappable = True
        PlayerMappableOptions.Name = OpenMap
  [2] -> IA_B1BattleMap
        Key.KeyName = Gamepad_Special_Left
        bIsPlayerMappable = False
```

## 已知限制

- 缺 `oo2core_9_win64.dll` 时，Oodle 压缩的条目会打 `<失败> Oodle decompression failed`，
  其余条目照常输出（实测 `IMC_BattleMap` / `IMC_Ride` / `IMC_GSUI_TOP` / 大部分 `*_DS`、`*_MH` 可读，
  `IMC_GSUI` / `IMC_Move` / `IMC_Camera` 等读不了）。
- 只解析 `Mappings` 数组；`IMC` 里的其它字段（默认值、上下文优先级）未导出。
- AES key 与 pak 路径写死在 `Program.cs` 顶部，换机器要改。
