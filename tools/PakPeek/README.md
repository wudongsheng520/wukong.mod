# PakPeek —— 攻击骨架 / 官方预警时刻表提取器

从《黑神话：悟空》加密 pak 中提取**所有怪物**的攻击判定框(`BANS_GSSweepCheck`)与官方红圈预警(`BANS_GSAttackWarnning`)触发时刻,生成 mod 内置 JSONL 表(`csharp/WkAccess/attack-*.bundled.json`)。弹波(`BANS_GSSpawnBullets`)只在覆盖统计里计数,不再产表(2026-09-21:mod 侧波提醒 08-27 已下线,`attack-waves.bundled.json` 已删除)。

## 环境

- **.NET 10 SDK**: `E:\dotnet10\dotnet.exe`(系统 PATH 只有 8.0,必须用全路径调 10.0)
- **`oo2core_9_win64.dll`**: Oodle 解压库,复制到本目录(gitignore,不入库)
- **`Wukong_Release.usmap`**: 属性映射表,已随仓库提交

## 运行

```powershell
# 只枚举动画清单与原型分布(秒级,先看覆盖哪些怪)
E:\dotnet10\dotnet.exe run -c Release -- --list

# 全量提取(默认 4 并行)
E:\dotnet10\dotnet.exe run -c Release --

# 串行(排查解析异常时用)
E:\dotnet10\dotnet.exe run -c Release -- --seq
```

## 输出(写入 `../../csharp/WkAccess`)

| 文件 | 内容 |
|---|---|
| `attack-skeletons.bundled.json` | 判定框时刻表 JSONL `{"k":"AM_动画名","v":"t1:t2"}`(250ms 合并) |
| `attack-warnings.bundled.json` | 官方红圈预警时刻表(250ms 合并;兜底无判定框通知的 Boss 如黑风大王) |
| `_extract/attack-coverage.txt` | 各原型(怪物)覆盖统计 |
| `_extract/extract-failures.txt` | 解析失败明细 |

规则:

- 受击/死亡动画(`_bh_`/`_die_`)不出表(mod 加载时也会再过滤一遍)。
- 全表为空时不覆写旧表(失败防护)。

## 原理

AnimMontage 的 `BranchingPointMarkers` 记录每个通知的触发时刻(`TriggerTime` + `NotifyIndex`):

- `BANS_GSSweepCheck` → 判定框(打到人才算命中)→ 骨架表
- `BANS_GSSpawnBullets` → 弹波/气波生成(只进覆盖统计,不产表——波提醒已下线)
- `BANS_GSAttackWarnning` → 官方红圈预警 → 预警表(全游戏攻击通知仅此三种,普查见 `_extract/notify-names.txt`)

pak 目录、AES key 等机器相关配置在 `Program.cs` 顶部,换机器时改那里。
