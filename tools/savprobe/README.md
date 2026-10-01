# savprobe —— 存档只读探针

考证「宝箱开了没有 / 材料拿到没有」时用的存档直读工具。**只读，不写存档。**

配套结论见 [`docs/宝箱与稀罕材料-获取判据考证.md`](../../docs/宝箱与稀罕材料-获取判据考证.md)。

## 用法

```powershell
$py = 'C:\Users\32477\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe'
# 存档在 <游戏>\b1\Saved\SaveGames\<steamid>\ArchiveSaveFile.N.sav（备份在 ..\..\SaveGamesBackup\）

& $py tools\savprobe\savprobe.py flags   <save.sav>          # 周目白名单 / BeCollected 计数
& $py tools\savprobe\savprobe.py buc     <save.sav> [--guid 子串]   # 场景物持久表逐条
& $py tools\savprobe\savprobe.py sm      <save.sav> [--filter 子串] # 场景物状态机
& $py tools\savprobe\savprobe.py dead    <save.sav>          # 死亡单位台账（本轮回谁死了）
& $py tools\savprobe\savprobe.py cards   <save.sav>          # 影神图卡片 CollectionStage（**跨轮回**的历史账）
& $py tools\savprobe\savprobe.py chest   <save.sav> [--chest-tsv 路径]  # 按箱清单逐章对账
& $py tools\savprobe\savprobe.py collect <save.sav> [--rare-tsv 路径]   # 采集点 BeCollected
```

`chest` 的 `st1假开` 一列就是「现行 mod 口径会误报已开」的条数（`1 = 交互前不可交互`，不是开了）。

## 三个数据面

| 命令 | 读的是 | 用途 |
|---|---|---|
| `buc` / `flags` | `PersistentECSData.f6 → f3[] → f2[]` | 宝箱 `InteractUnitStatePersistent`、采集 `BeCollected`、周目白名单开关 |
| `sm` | `StateMachineArchiveData`（归档 f4） | 缸罐 `Destruction.State_*`、boss `BossControl/Performer.State_*` |
| `dead` | `LevelArchiveData`（归档 f2）→ `LevelArchiveBaseData.f3 DeadUnitData` | **本轮回哪个单位死了**（boss 的权威台账） |
| `cards` | 归档 f1 `RoleData` → f1 `RoleDataCS` → f8 `RoleCollection` → f1[] `MonsterCollection` | 影神图卡片阶段（**跨轮回保留**，只说明"曾经"）。字段号来自 `Protobuf.RunTime.dll` 反编译；校验：用户实档读出 201 张卡，与 mod 日志 `影神图快照: 201 条` 一致 |

## 格式（实证，不是抄文档）

外层 protobuf 的 `f2` 是载荷；载荷按 8 字节小端 key `4024806562674138235` 循环异或得到内层。
key 出处 `b1\BGW_GameArchiveMgr.cs` 的 `ARCHIVE_XOR_ENCRYPT_MATIC_KEY_LONG`。
内层 `FUStBEDArchivesData`：`f1 RoleData / f2 LevelArchiveData / f3 TaskArchiveData /
f4 StateMachineArchiveData / f5 neverPlaySequences / f6 PersistentECSData`。
所有字段号都取自反编译里的 `WriteRawTag` / `FieldCodec` 常量。

## 逐章语料怎么攒

`E:\mod\006【1-10周目及各关卡存档】\*.rar` 里有首轮回/二轮回/三轮回的逐章存档（各 100 份左右）。
7-Zip 解压后把 `ArchiveSaveFile.*.sav` 平铺到一个目录（一份子目录一个档，别覆盖同名），
就能按 `sav-recs.ps1 -Mode bucsweep -Root <平铺目录>` 做整章统计，
或者用本工具逐档对账。

> 平铺时**文件名要带章节/进度**，否则排序会串（脚本按文件名排序）。
