# LESSONS：新内容单位的名字念不出来（神之猎场兔子念成「怪物」）

> 2026-09-20 排查 + 修复。用户反馈原话：「你现在全量看一下我现在游戏在用的Mod的下键扫怪的代码，
> 怎么老是出这样那样的问题？居然连第一章的怪物都识别不到了？怪物，100%，左方，15米」

## 一、现象与证据链

日志（`Mods\WkAccess\WkAccess.log`）：

```
20:27:31 [AttackAlert] 🔇撞车延迟 怪物 技能=418355（350ms闸，120ms后重试）
20:27:36 [Scan] 怪物扫描: 敌人列表=4 半径60米内=2: 怪物@5m(100%) | 怪物@15m(100%)
20:30:36 [Scan] 怪物扫描: 敌人列表=4 半径60米内=1: 怪物@15m(100%)
```

1. 全日志里 `怪物@` 这种通用名**第一次出现**就是 2026-09-20 20:27（此前 19:5x 同一带还能念出
   狼校卫/狼剑客/小呱呱/狼力士/狼斥候/牯护院）→ 不是回归，而是**新单位**。
2. 攻击技能号是 `resId*100+序号`（已验证：狼斥候 1002→100205、牯护院 1101→110104、犬天兵 1888→188801），
   所以 `技能=418355` → **resId=4183**（这个单位只有这一次攻击记录，全日志独一份）。
3. resId 4183 不在影神图卡表：`CardDesc.data` 203 张卡全量解析（用游戏自己的 protobuf 类
   `ResB1.TBCardDesc` + 反射）→ 164 条 `CardIndexId/100` 映射，**没有 4183**（4xxx 段只有
   4002/4003/4007…4163/4201）；官方 GM 表（`gm-points-extended.json` 2529 条）也没有 res 4183。
4. 身份从官方表反查：`FUStUnitDeadDesc.data` 里 `418301,4183` 的死亡配置资产路径是
   `00MainHZ/Characters/Enemy/Online/SZLC/SZLC_rabbit/UDDC_szlc_rabbit` → **4183 = 兔子**。
   同批六条（4180~4185）依次是鸡/犀牛/鹤/兔/鹿/龟，都是 2.0 新内容
   `Online/SZLC`（LevelDesc 里 `99 = 神之猎场`，关卡文件 `SZLC01_persistentlevel`）的猎物。
   **为什么地图读出来还是 HFS01**：SceneMonitor 后备读的是世界存档名（`world.GetOutermost().GetName()`），
   猎场挂在黑风山这套坐标/BGM 上（LevelDesc 的 BGM 配置就是 `DA_HFS_BGMConfig`），
   所以 areas.json 的「牯护院」点还在 50 米内 —— 用户以为还在第一章。

## 二、根因

`EnemyTracker.ResolveEnemyName` 当时只有三条链：影神图卡表 → B2D 图鉴 → 手工 resId 表。
新内容单位**没有影神图卡**（游戏就没给它们出卡），B2D 也没收录，手工表更没有 → 一律念「怪物」。
顺带一个**念错**的坑：`EnvironmentScanner.ResolveUnitName` 第③级「坐标兜底」会把 100 米内 boss/toumu
登记点的名字**借**给认不出的单位 —— 这只兔子 19:58 就被借成了「牯护院」（日志
`坐标兜底: 牯护院(toumu) 平面46米 … resId=4183`）。名字源补齐后这一借就用不上了。

## 三、修复（2026-09-20，`EnemyTracker.cs`）

新增第 4 级名字源（**游戏自己的表，以后再加新内容自动跟上**）：

```csharp
int battleInfoId = BGU_DataUtil.GetFinalBattleInfoExtendID(unit);          // 单位 → 战斗信息扩展ID
var extend = BGW_GameDB.GetUnitBattleInfoExtendDesc(battleInfoId);         // 官方 FUStUnitBattleInfoExtendDesc
if (extend != null && !string.IsNullOrEmpty(extend.UnitName)) return extend.UnitName;
```

* 类型/签名（Cecil 实查 `BtlSvr.Main.dll`）：`b1.BGU_DataUtil::GetFinalBattleInfoExtendID(AActor)->Int32`、
  `b1.BGW_GameDB::GetUnitBattleInfoExtendDesc(Int32)->FUStUnitBattleInfoExtendDesc`；
  字段 `BtlShare.FUStUnitBattleInfoExtendDesc.UnitName`（`GSE.ProtobufDB.dll`）。
* 该表的 **SZ 补充表** `PBTable/NoneRuntime/FUStUnitBattleInfoExtendDesc-SZ.data` 里就是新内容名字：
  `412101 大石敢当`、`413501 试炼甲虫总兵`、`413601 试炼僧面`、`413701 游魂`、`417201 两界山蜘蛛` …
* 兜底再补手工表（`_resIdFallback`，游戏数据全空时才用）：
  * 六只猎物（SZ 表里 `UnitName` 字段本身就是空的，只能按资产名念）：4180 鸡 / 4181 犀牛 / 4182 鹤 /
    4183 兔子 / 4184 鹿 / 4185 乌龟；
  * SZ 补充表里有名字、影神图卡表里没有的 22 条：1125 青牛精、4020 皓斧力士、4119 守山大妖、
    4121 大石敢当、4123 青冉冉、4125 大树精、4129 孢子石精、4130 锁链甲、4131 锁链乙、
    4135 试炼甲虫总兵、4136 试炼僧面、4137 游魂、4138 沙大郎、4139 黑风大王、4140 虎先锋、
    4141 白衣秀士、4146 青牛精、4156 广智、4164 破败百眼魔君、4169 魔化百眼魔君、4172 两界山蜘蛛、
    4711 凤翅将军（用户 03:16 打 4121「大石敢当」63 次起手、03:53 打 4020 时都被念成「怪物」）。
* **实机确认（2026-09-20 用户复听）**：第 4 级那条链确实拿到了值，但拿到的是**本地化 key**——用户听到的
  原话就是 `UnitBattleInfoExtendDesc.418301.UnitName，100%，左方，15米`。也就是说：
  * 游戏运行时把 `UnitName` 填成了自动生成的 key（`表名.<ID>.<字段>`），需要过一遍本地化（`ToFText`）；
  * 而 zh locres 里 **没有** `UnitBattleInfoExtendDesc.418301.UnitName` 这个词条（4xxx 段只有
    `411001 / 412101 / 412601 / 413301 / 416301` 这几个有，正好是同时有影神图卡的那几只）——
    **六只猎物在游戏自己的本地化表里也没有名字**，key 是空的，游戏 UI 也念不出它们。
  * 所以代码里必须 `B1WidgetResolvers.ResolveLocKey(raw)` 解析，并且**解析不出来时绝不能把 key 念出去**，
    落到手工表按 resId 念（4183→兔子）。
  * 反面确认了手工表的必要性；同时表里**直接写中文**的条目（如 413501 试炼甲虫总兵）不需要解析，原样返回。
* **附**：游戏表里 ID = resId*100+序号（`418301`→resId `4183`），与攻击技能号同一套编号。
* **日志可诊断**（`EnvironmentScanner.DescribeEnemy`）：名字落到通用词（怪物/Boss/头目）时，扫描日志补
  `(res=xxxx 类名)`，例如 `怪物@15m(100%)(res=4183 TAMER_SZLC_rabbit_C)`。以后不用再靠技能号反推。

## 四、复查手段（下次再来一批新内容）

1. 掏表：`PakNav.exe --dump "PBTable/NoneRuntime/FUStUnitBattleInfoExtendDesc" <输出目录>`，
   再从 `FUStUnitDeadDesc.data` 拿资产路径确认身份。
2. 解析 `.data`（没有生成类的表）：`Protobuf.RunTime.dll` / `GSE.ProtobufDB.dll` 里有游戏自己的
   protobuf 生成类，`Assembly.LoadFrom` 后取类型静态属性 `Parser`，反射调 `ParseFrom(byte[])`，
   再反射遍历属性即可（反射版几十行；直接 `ToString()` 只给类名，没用）。
3. 找 API：`CecilProbe.exe <关键字> <dll> --dump <GameDll目录>`（注意本机 GameDll 路径要显式传末位参数）。

## 五、「坐标兜底借名字」——已根治（2026-09-21）

* **根治做法**：`EnvironmentScanner.ResolveUnitName` 第③级「坐标兜底」现在只对 **Boss/精英级**单位
  （`BossBar`/`EliteBar`）生效；小怪与环境生物认不出名字就照实念「怪物」，不再借 100 米内
  boss/toumu 登记点的名字。名字表补齐才是正解——借名字 = 编造。
* 压垮它的最后一根稻草（用户实测 2026-09-21 14:48~14:52，第一章苍狼林）：2.0 环境生物**青蛙**
  （`resId=4718`、类名 `UNIT_szlc_Bullfrog_02_C`、游戏自己的名字表里没有它）一口气 5 只被借成
  「广智」（平面 82 米）/「赤髯龙」（平面 74~99 米）——用户听到「广智，100%，左方，19米」，
  可广智早打死了、坐标也对不上；同一轮另一只青蛙念「怪物」。日志一一对应：扫描行里 5 个借名
  = 同一毫秒的 5 行 `坐标兜底 … resId=4718`。更早还有 `4441/4442` 在 1000 米高度差外
  （「任意层(老逻辑)」那一轮）被借成「火焰山土地/阴阳鱼」。
* 青蛙已补进 `_resIdFallback`（依据：pak 清单同族资产 `00Main/Animation/Online/SZLC/SZLC_Frog/
  AmericanBullfrog`）。**命名口径（用户 2026-09-21 定）**：先按资产名念「牛蛙」并实机确认链路正确，
  用户随后要求改用游戏自己的词——zh locres 全文计数「青蛙」28 次、「牛蛙」0 次，故定为「青蛙」。
  同批 `wa / hema / xishuai / tanglang / WildBoar / Hedgehog / Scorpion / mouse` 等按同一把尺子办：
  **先确认游戏文本里真的有这个词**才收（螳螂3 / 蛤蟆2 / 蜘蛛20 / 鼠精4 / 石精44 / 巡山鬼4 / 干尸1 /
  雪猴1 / 王灵官13 / 灵虚子15 / 幽魂1 / 百眼魔君10 / 道士113 / 狼165 / 熊46 / 僧137 / 天将22 /
  士兵2 / 僧面1 / 灵芝精3 / 蝎子精3 / 虫卵5 / 小张太子6），定不下来或游戏文本里没有的
  （鼠奴守 0、蝙蝠 0、妖僧 0、如意龙 0、山魈 0、鹰嘴鹭 0、牛蛙 0）→ **不收**，宁可念「怪物」。
* 全量清单工具（2026-09-21，`BM\Diag\UnitTableDump.cs`，仅开发构建）：进游戏按一次下键即导出
  `unit-names-dump.txt`，含 A 扩展表原始行 / B 死亡表资产路径 / C 图鉴表 / **D 逐 resId 判决**
  （五级名字源各是什么 + 最终会念什么）。首次导出结果：581 行 / 422 个 resId，其中 **167 个仍会念
  「怪物」**（可扫怪 142 个；其中只有 41 个能从资产名认出物种 → 已按上面的口径补齐，另外 101 个
  连死亡资产路径都没有，属内部/未启用单位，认不出物种就继续念「怪物」）。以后再遇到，看 D 段这一列补。
* `4441 / 4442`（HP 30 万的连战变体，2026-09-20 11:59 打了 12/39 次起手）在任何官方表里都没有名字字段
  （`FUStUnitBattleInfoExtendDesc` 基础表 + SZ 表都是空名，`FUStUnitDeadDesc` 也没有），资产路径只指向
  `HYS_TuDi_01`，认不出是谁，暂时念「Boss/怪物」，没敢乱起名。

## 六、环境生物不该算战斗（2026-09-20 用户实测，同日修）

兔子这批猎物有血条数据组件（`BUC_UnitBarInfoData`），于是：
* 进得了 `WorldEntityScanner` 的敌人列表 → 下键扫得到（**这个保留**：用户要听"周围有什么"）；
* 但 `CombatGate` 的"小怪战"判据（近身 + `IsInBattle`）也被它们满足 → 一靠近就进战斗闸门：
  左/上/右 静默、剧情菜单被退、`RouteFollower` 整轮静默（**导航暂停**）。用户跑图时被这个卡住。

游戏里它们**打不了也打不着**，只是丰富环境 → 不该算战斗。

**修法**：复用 2026-09-19 为凤翅将军/蟋蟀做的那套「豁免」机制（`CombatGate.IsExemptFromCombat`），
加两条判据（任一命中即豁免）：

1. `EnemyTracker.IsAmbientPrey(resId)`：4180~4185（鸡/犀牛/鹤/兔/鹿/龟）—— 精确，零误伤；
2. 游戏口径敌我：`BGUFunctionLibraryCS.BGUIsEnemyTeam(玩家, 单位) == false` —— 通用，
   以后游戏再往地图上撒环境生物也能自动认出来。

命中时按 10 秒节流写一行 `[CombatGate] 🐇 场上环境生物（判据）：不计战斗，十字键/导航照常`。
真怪两条都不命中 → 行为一字不变；玩家 pawn 读不到/异常 → 照旧算战斗（宁慢不错）。
扫描与名字完全不受影响（兔子照样扫得到、念「兔子」）。

## 七、补充（2026-09-23）：老鼠也是环境生物，可 resId 掏不出来 → 加「资产名词表」判据

用户实测反馈原话：「实际上老鼠就是环境怪」。日志证据：Ctrl+Q 关着照念
`[Scan] 怪物扫描: 马面@2m(100%) | 老鼠@10m(100%) | …`，且同一轮**没有**「已滤环境生物 N 个」。

* **为什么漏在表外**：`UNIT_szlc_mouse_01_C` 在官方死亡表 `FUStUnitDeadDesc` 里**没有资产路径**
  （`unit-names-dump.txt` B 段全量核对：4180~4185、4718、4713 螳螂、4709 野猪等都有 UDDConfig，
  mouse 一条都没有）→ 掏不出 resId → 进不了 `IsAmbientPrey` 的 ID 表；
  而游戏照样给这批猎物挂了"敌对"旗 → 通用判据②（`BGUIsEnemyTeam`）也认不出它。
  **ID 表和通用判据都够不着，这就是漏网的机制。**
* **修法**（`EnemyTracker.IsAmbientPreyByName`）：新增**环境生物资产词表** `_ambientAssetWords`，
  按类名整词匹配（`UNIT_szlc_mouse_01_C` → `mouse`），命中即算环境生物。首批只收 `mouse`。
  三个调用点同步接入：`EnvironmentScanner.IsAmbientForScan`（Ctrl+Q 扫不扫）、
  `CombatGate.IsAmbientCreature`（算不算战斗/导航静音）、`AttackAlertMonitor`（排不排预警铃）。
* **自证式日志**：命中时落一行
  `[EnemyTracker] 环境生物（按资产名认）: UNIT_szlc_mouse_01_C resId=xxxx → 归环境生物`
  —— 拿到真实 resId 后应当把它挪进 ID 表（那时这条词表兜底可以删）。
* **纪律不变**：词表只收用户实机确认过"不会打人"的（详见下面的待补清单）。

### 7.1 待补清单（**用户 2026-09-23 定：遇到哪个再叫加哪个**）

同一批 2.0「神之猎场」野生动物还没收的，**先不猜、等实机确认**：

| 资产词（要加进 `_ambientAssetWords` 的字符串） | 资产名 / resId（已知的） | 现状 |
|---|---|---|
| `mouse` | `UNIT_szlc_mouse_01_C` | ✅ **已加**（2026-09-23，用户确认） |
| `Hedgehog` | `UNIT_szlc_Hedgehog_01` | ⏳ 未加（有攻击动作） |
| `Scorpion` | `UNIT_szlc_Scorpion_01` | ⏳ 未加（有攻击动作） |
| `WildBoar` | `SZLC_WildBoar_M`（resId 4709，官方名「野猪」） | ⏳ 未加（有攻击动作） |
| `XiShuai` | `Unit_SZLC_XiShuai_01_C` | ⏳ 未加（**注意**：第六章那种带交互数据的蟋蟀是骑乘/剧情单位，按现行判据不算环境生物） |
| `tanglang01` | `UNIT_szlc_tanglang01`（resId 4713） | ⏳ 未加（有攻击动作） |
| `hema` | `UNIT_szlc_hema_01/02`（resId 4714，官方名「蛤蟆」） | ⏳ 未加（有攻击动作） |
| （无中文词） | `SZLC_yingzuilu_01`（resId 4705 鹰嘴鹭） | ⏳ 未加（**游戏文本里没这个词**，要加得先定名字口径） |

**补的时候怎么做（四步）**：

1. `EnemyTracker._ambientAssetWords` 里加一行词（整词匹配类名，别写半个词）；
2. 重新构建部署：`cd csharp; dotnet build WkAccess\WkAccess.csproj`（基线 0 错误 / 38 警告）；
3. 验：`Ctrl+Q` 关着 → 下十字扫它**扫不到**（日志出现「已滤环境生物 N 个」）；走近它
   **不进战斗闸门**（导航不暂停、十字键不静音）；日志有
   `[EnemyTracker] 环境生物（按资产名认）: 类名 resId=xxxx`；
4. **反向也验一遍**：它是真怪的话，别加——线索看 `[CombatGate]` 与 `[AttackAlert]` 有没有它、
   以及 scans 里它是否**主动打玩家**。

**给用户的自测判据（一句话）**：站它旁边十几秒——**它会不会打你？你的攻击能不能打到它？**
不会打 + 打不着 = 环境怪（加）；会打或能打死 = 真怪（不加）。

> **顺带一个 TODO（2026-09-23 更新：resId 拿到了，但先不动判据）**：实机日志已给出
> `[EnemyTracker] 环境生物（按资产名认）: UNIT_szlc_mouse_01_C resId=4715`（04:14:59，同一 actor
> 的类名与 resId 一一对应）。旁证：`unit-names-dump.txt` 的 A/D 段里 `4715` 是
> **Minion / BarType=None / UnitName 为空 / 死亡表无资产路径**（4716、4717 同款，是一串没名字的
> 小单位）；而 4714 = 水木兽（EliteBar）、4718 = 青蛙，序列自洽。
> **但先不把 4715 写进 `IsAmbientPrey` 的 ID 表**，理由：① 词表路径（整词 `mouse`）已在实机验证、
> 零误伤；② 4716/4717 这一串同族小单位**是不是全是环境生物没验证过**——鼠精有 `summon` 招式
> （`AM_szlc_shujing_02_atk_06_summon`），万一这类无名小单位里有敌对召唤物，写进 ID 表会
> **静默滤掉真怪**（比多扫一只老鼠危险得多：不算战斗 → 导航静音 → 用户不知道有怪在打他）。
> 等哪天再遇到一只印证的（日志里同一 resId 换一只单位、或 dump 里 4715 挂上资产路径），
> 再挪进 ID 表并删掉词表条目。

## 八、2026-10-08：兜底词从「怪物/Boss」改成等级词「妖王/头目/小妖」+ 补 8 个 resId / 4 个资产词

用户原话：「**把名字补全，我不希望扫到怪物和boss**」。

### 8.1 先查清楚"复战/连战里到底有没有没名字的 boss"

掏游戏自己的名单表（`PakPeek.exe --pb <表名> --pbMax 300`，抽出的 .data 落在 `csharp/WkAccess/_extract/`）：

| 表 | 内容 | 条数 |
|---|---|---|
| `BossReChallengeDesc` | 复战可选对手（`ConfigId` = `FUStBossRushConfigDesc.ID` = 单位 resId） | 87 |
| `BossIterationsDesc` | 连战 9 组（`BossSuccessiveInfo` = 各场的"战斗信息扩展 ID"） | 9 组 / 40 场 |
| `FUStBossRushConfigDesc` | 每场的关卡名 / TamerPath / ExtendID | — |

**结论：名单里的对手本体 88 个 resId 全都能念出名字**（影神图卡 91 条命中、单位战斗信息扩展表 36 条命中，两条互补）。
复核实锤（用户 2026-10-08 早晨那趟连战·梅山故人的实机日志）：白衣秀士 → 黄袍员外 → 翠笠武师（+火轮）→
黑手道人 → 牛大哥 → 二郎显圣真君（+哮天犬）——六场全有名字。

**真正扫不出名字的是"陪打的"**：阶段体 / 分身 / 陪打小怪 / 占位单位。最典型三个（都在复战·连战里能撞上）：
`8002`（梅山·二郎神那场的**鹰与虎共用一个 resId**，实机日志 07:23:57 `Unit_mgd_hawk_01_C` →「怪物」）、
`7402`（连战·心猿里石猿的蛋）、`4441/4442`（火焰山土地那场的一对 30 万血分身）。

### 8.2 补进去的名字（每条都写清依据；**认不出的一律不写**）

`EnemyTracker._resIdFallback` 新增 8 条（依据 = 死亡表现表 `FUStUnitDeadDesc` 的 `DeathDispConfigPath`、
受击配置表 `FUStUnitBeAttackedInfoDesc` 的 `UnitBeAttackedConfigPath`、官方 GM 摆位表的 `CategoryName`；
中文名一律取 zh locres 里**真有的词**）：

* `7402 石卵`（死亡配置 `Enemy/MGD/MGD_ftxd/UDDC_mgd_yuan_egg`；locres「石卵」7 次）
* `4441 / 4442 阴阳鱼`（两份配置都指向 `Enemy/HYS/HYS_TuDi_01`；locres「阴阳鱼」3 次，含独立条目）
* `7002 大圣残躯`（受击配置 `Enemy/MGD/MGD_JSDS`，与 7001 同族）
* `1000 / 4191 空单位`（GM 表 CategoryName = `Gycy/Tamer Emptyunit` 占位单位）
* `3500 弥勒`、`3999 土地公`（GM 表 `Lys Mile` / `Lys Tudi`；locres 各 12 / 15 次）

`EnemyTracker._assetWords` 新增 4 条（按**类名整词**命中，同族变体一起有名字）：
`hawk→鹰`、`tiger→虎`（8002 那一对靠这个分开念）、`wolf→狼`、`fox→狐狸`。

### 8.3 兜底词换成等级词（**这条是"再也不念怪物/Boss"的关键**）

* `EnemyTracker.UnnamedWord(unit)`：Boss 血条 =「**妖王**」、精英血条 =「**头目**」、其余 =「**小妖**」。
  三个词都是游戏自己的（zh locres：「妖王」46、「头目」7、「小妖」88 次；也是击败条
  `FUStBossRushConfigDesc.UnitDefeatType` = "妖王 ·"/"头目 ·" 的口径）。
* `EnemyTracker.IsUnnamedFallback(name)`：判"这个名字是不是兜底词"，坐标兜底（`ResolveUnitName` ③）
  与扫描日志 `DescribeEnemy` 都改用它——**兜底词照样会把 resId + 类名写进日志**，以后照着补名字的工作流不变。
* `EnvironmentScanner`：删掉 `if (isBoss && name == "怪物") name = "Boss";`（连同 `isBoss` 提升逻辑）；
  返回点不再有「怪物」。`DefeatSpeaker` 只保留 `NPC → 头目` 那条，等级词原样念。
* 词源查法（**别用普通 `Contains`**）：locres 是 UTF-16LE 且**不保证双字节对齐**——
  要么按字节模式搜，要么把整个文件按偶/奇两种对齐各解一遍再数字符串。
  用偶数对齐单解一遍会漏词（实测「妖僧」偶数对齐 0 次、双对齐 2 次）。

### 8.4 仍然"没名字"的（走等级词，绝不编）

官方表里连身份都查不到的 76 个 resId（内部/未启用单位为主；另有一批 `Player`/`PlayerSummon` 根本不会进扫描列表）
——它们没有死亡配置、没有受击配置、GM 表也没有摆位。**这些念「妖王/头目/小妖」，不再念「怪物/Boss」。**
判断方法：跑 `unit-names-dump.txt` 的 D 段（进游戏按一次下键导出），看"最终会念"那一列。


## 九、2026-10-11：石敢当那只"没名字的同族" → 资产词 `shigandang → 石敢当`

用户口径：「**我下键怎么扫到一个妖王？怎么解析不出名字？**」（放完六颗佛头眼珠、石敢当被召唤出来之后下键扫怪）

实机日志（`WkAccess.log`，2026-10-11）：

```
12:23:28.195 [EnemyTracker] 资产名认不出（走等级兜底词）: Unit_HFM_shigandang_tttb_C
12:24:32.313 [Scan] 怪物扫描: 敌人列表=2 半径60米内=2: 妖王@10m(100%)(res=202202 Unit_HFM_shigandang_tttb_C) | 佛头山@15m(100%)
```

* **念「妖王」是因为血条类型 = `None`、品质档 = `NormalBoss`**（`UnnamedWord` 先看血条，
  血条没点亮才退回品质档），不是扫描或打印坏了：名字落到兜底词时 `DescribeEnemy` 才会补
  `(res=xxxx 类名)` 那截后缀——**后缀本身就是"没解析出名字"的信号**。
* **前六级名字源对这一个一个都没命中**（`unit-names-dump.txt` 2026-10-02 导出，第 851/852 行）：
  * 第 851 行 `A 20220201 202202 UnitBattleInfoExtendDesc.20220201.UnitName key NormalBoss None`
    —— 官方扩展表**有 `UnitName` 字段，但那是个指向空词条的 key**（最后一列 key 解析结果为空），
    zh 文本里没有这条；这条链的纪律是"解析不出来绝不把 key 念出去"（见第三节那次念出
    `UnitBattleInfoExtendDesc.418301.UnitName` 的事故）。
  * 第 852 行 `D 202202 NormalBoss None （无→怪物）` —— 卡名 / B2D / 扩展表 / 手工表 / 资产名
    **五列全空**（导出当天写的判决是「怪物」，2026-10-08 起同样情形念「妖王」）。
* **同族另一只（正式那只）是有名字的**：`2205`，影神图卡名就是「石敢当」（清单第 743/744 行；
  死亡配置资产落在 `Enemy/HFM/HFM_ShiGanDang_01/`）。用户扫到的是 **202202** 这个变体
  （类名里的 `_tttb_`）。**别把两者当成一个 resId 去补。**
* **修法**：`EnemyTracker._assetWords` 加一条 **`shigandang → 石敢当`**（按类名整词命中，同族变体一起有名字；
  词表是 `OrdinalIgnoreCase`，小写键照样命中 `Unit_HFM_shigandang_tttb_C`）。中文名取游戏自己的词，
  两处实锤：影神图那张卡的卡名「石敢当」、UI 词表 `f1=1505 f3="石敢当"`
  （`docs/audio/uiword-table-dump.txt`）。
* 顺带解释同一时刻的另一串日志：战斗追踪每 3 秒喊的
  「这一场没扫到 Boss/头目级单位（小怪混战？血条数据没被点亮？）」也是同一根因
  ——官方表里这只单位血条类型就是 `None`，不是战斗追踪坏了。
* 台账口径不变：**认不出物种的一律不写**；这条之所以能写，是因为"石敢当"是游戏自己用过的词
  （影神图卡名 + UI 词表），且类名整词 `shigandang` 就是它。


## 十、2026-10-15：「空单位」——不是怪，是游戏自己的占位单位（归入环境单位）

用户反馈（原话大意）：**第六章花果山，猪八戒肚子里打螳螂那关、还有水帘洞里，下键会扫到一个叫
「空单位」的怪物**；分不清它是会主动攻击的怪还是环境怪，要求先排查。排查完用户拍板：
**「直接把这些空单位也纳入环境列表里吧」**。

### 10.1 结论

它是**游戏自己的占位单位**（不是新内容、更不是设计出来给玩家打的怪），运行时摆位表里全游戏只有
7 个投放点（黑风山 / 小西天 / 盘丝岭各 1 个 + 花果山 4 个），其中花果山那 4 个正好落在用户说的两处。它**不会主动打人**：没有任何网格/动画/音效/AI 资产，
也没有死亡表现配置。它之所以被下键扫到，是因为它**带着一条"精英血条"的战斗信息扩展表记录**，
撞上了我们"按血条口径收敌人"的判据。**「空单位」这三个字是 Mod 自己起的**，游戏里没有这个词。

### 10.2 它是什么（证据）

* **内部身份**：tamer 资源是 `/Game/00Main/Design/Units/GYCY/Tamer_gycy_emptyunit`，
  它 spawn 的单位蓝图是 `/Game/00Main/Design/Units/GYCY/Unit_emptyunit`（类名 `Unit_emptyunit_C`），
  GUID 字符串写死为 **`UGuid.PSD.EmptyUnit`**。
* **全 pak 只有两个空单位资产**（`pakdata/saved-官方数据/filelist.txt` 502,366 行全表只有 5 行命中：
  `Tamer_gycy_emptyunit.uasset` / `.uexp`（204127-204128）、`Unit_emptyunit.uasset` / `.uexp`
  （204250-204252，其中 `.uexp` **同一路径重复列了两次**）→ 去重后只有 **2 个资产**）
  —— 没有骨骼网格、没有动画、没有 AI 行为树、没有音效。
* **蓝图是空壳**：`PakNav --export "b1/Content/00Main/Design/Units/GYCY/Unit_emptyunit" ".*"` 导出的
  每个组件 `props=0`，SCS 里只有一个 `DefaultSceneRoot`（没有 `CharacterMesh0` 的网格赋值、
  没有 `AIControllerClass`、没有行为树）。tamer 上的 `Mesh` 属性 = `0`。
* **游戏自己的表里没有它**：
  * 动画清单 `csharp/WkAccess/_extract/montages-all.txt`：螳螂（`SZLC_tanglang`）有 74 条攻击/受击/死亡
    动画，`emptyunit` **0 条**；
  * 死亡表现表 `FUStUnitDeadDesc`（354 条，ID 就是 ExtendId）里有 `471301`（螳螂）等，
    **没有任何以 4191 / 1402 / 1000 / 4190 / 1400 开头的条目**；
  * 我们的出招数据 `attack-skeletons.bundled.json` / `attack-warnings.bundled.json` 里
    `4191` / `1402` / `140200` / `140201` / `419101` 全部 **0 命中**；
  * zh 本地化文本里搜「空单位」**0 命中** —— 所以这个名字只可能来自 `EnemyTracker._resIdFallback`。
* **它本来是干嘛的**：游戏拿 `UGuid.PSD.EmptyUnit` 当"这一格没有单位"的占位 key。
  同样的字符串出现在 `FUStAiConversationContentDesc`（AI 对话表）里，猪八戒那些语音事件的"说话人"
  就是它 —— 台词没有实体说话人时用它占位。

### 10.3 它摆在哪（两份官方摆位表全表反查）

`GMMapStaticData.json`（运行时口径）里 `CategoryName = "Tamer Gycy Emptyunit"` 的条目一共 7 条；
`GMMapStaticDataLocal.json`（本地化口径）里同一批单位只有 4 条，且花果山那个换了编号：

| 表 | 地图 | ResId | ExtendId | 条数 |
|---|---|---|---|---|
| `GMMapStaticData.json` | 10 黑风山 / 30 小西天 / 40 盘丝岭 | `1000` | `100001` | 3 |
| `GMMapStaticData.json` | 98 花果山 | `4191` | `419101` | 4 |
| `GMMapStaticDataLocal.json` | 10 / 30 / 40 | `1000` | `100001` | 3 |
| `GMMapStaticDataLocal.json` | 98 花果山 | `1402` | `140201` | 1 |

**关键核对：`ResId` 全局唯一性**——两份表里 `1000` / `4191` / `1402` 三个号**只挂在这一个 tamer 上**，
没有任何真怪在用（`ResId=1000` 全表 3 条、`4191` 全表 4 条，`CategoryName` 全是这一个）。
所以把这三个号当"环境单位"收掉是零误伤的。

**花果山那 4 个的坐标（每一关各 1 个，1:1 对得上）**：

| 关卡文件 | 坐标 | 现场 |
|---|---|---|
| `BYS_Monster_Tanglang` | `(-31007.8, 141278.6, 112480.9)` | 主线打螳螂那关（用户说的"猪八戒肚子里"）；离螳螂本体 `TAMER_szlc_tanglang01` 平面 **12.3 米**、高 34.5 米 |
| `BYS_Monster_Houshan` | `(-79672.0, 221701.3, 20927.7)` | 水帘洞后山；离「水帘洞-峰回路」土地庙平面 **220 米**、高 98 米（离水帘洞入口 958 米） |
| `BYS_BR_tanglang`（复战·螳螂） | `(-31002.8, 141278.6, 112480.9)` | 复战关卡：和主线那处只差 **5 厘米**（同一处战场的关卡变体） |
| `BYS_BR_lz_tanglang`（连战·螳螂） | `(-31016.8, 141278.6, 112480.9)` | 连战关卡：同上，差 **9 厘米** |

**注意别把这三个螳螂关的投放点当成"同一关里摆了三个"**：`bys-grep-broad.jsonl` /
`bys-grep-anchors.jsonl` 的逐关 dump 显示**每个关卡文件里只有 1 个** `Tamer_gycy_emptyunit_C`，
三个坐标分属主线关 / 复战关 / 连战关（GUID 也能看出来：主线那个是 `1720732235264-Win7Base-Pc-…`，
复战/连战那两个是同一批导入的 `1733177148880-…` / `1733177166631-…`）。

章节号依据 `AreasData.cs:35-40`（98 = 花果山）；关卡归属是用 pak 解出来的 umap 二进制里
搜 `Tamer_gycy_emptyunit`、再与官方摆位表的 4 个 GUID/坐标逐个对上得到的
（`paknav/out/umap-all/*.umap` + `paknav/out/bys-grep-broad.jsonl`）。

### 10.4 为什么下键会扫到它（根因）

1. 游戏的战斗信息扩展表里有它的条目 `419101`：**品质 `CoreElite`、血条 `EliteBar`、名字字段为空**
   （`unit-names-dump.txt:257-258`；`1402/140201` 同款在 `:903-904`）。
2. `WorldEntityScanner.GetEnemyActors()` 收敌人的判据是"有 `BUC_UnitBarInfoData` 组件 +
   `BloodBarPercent > 0` + `BarType ∈ {BossBar, EnemyBar, EliteBar}`" —— 它全中，于是混进敌人列表。
3. 名字链四级（影神图卡 → B2D → 扩展表 → 手工表）全空 → 落到 `EnemyTracker._resIdFallback`，
   而我们 2026-10-08 给它写的名字就是「**空单位**」（`EnemyTracker.cs:200-202`）。
   于是下键播报、`AttackAlertMonitor`、`CombatGate` 全把它当真怪处理。
   （第 2 步"它的血条真被点亮"只有用户反馈这一个来源，没有玩家日志，见 10.6。）

### 10.5 处置（2026-10-15）

* `EnemyTracker.IsAmbientPrey`：`1000 or 4191 or 1402` → `true`（第三个 ID 是同一单位的别名，
  一并收，免得哪天游戏报 1402 时又漏）。落点同 4499 大铁球那套：
  **① 下键扫怪默认不列（Ctrl+Q 可含）；② 不进战斗闸门；③ 不排起手预警铃。**
* 新增 `EnemyTracker.IsPlaceholderUnit(resId)`：只用于把日志里的豁免原因说准
  （`CombatGate` 的豁免日志现在会写"占位空单位"，而不是笼统的"猎场猎物"）。
* `EnemyTracker._resIdFallback` 补 `{ 1402, "空单位" }`：万一走 Ctrl+Q 或别的路径念到它，
  不至于念成"头目"。
* `EnemyTracker._ambientAssetWords` 加 `emptyunit`：**第二道按类名的兜底**（`Unit_emptyunit_C`）。
  理由：同一个 tamer 在两个版本的数据里编号不一致（4191 / 1402），万一运行时读到别的号或读不到号，
  ID 表就漏；`emptyunit` 是游戏自己的资产名整词，全游戏只有那两个蓝图，不会误伤。
* **`CombatTracker.Best()` 也剔掉环境单位**（2026-10-15 复查时发现的第 4 个消费点）：
  战斗追踪是"战斗中每 3 秒念一次存活目标"，它走的是 `WorldEntityScanner.GetEnemyActors()`
  **直接取列表**，此前不看 `IsAmbientPrey`。而占位空单位跟螳螂「碧臂螂」(resId 4713) **同为
  `EliteBar`**（`unit-names-dump.txt` 两条都在同一档），`Best()` 同档比平面距离 —— 它离玩家近
  就会把话筒抢走，**打螳螂时照样反复念「空单位」**。下键都已经不列它了，这里不滤掉就自相矛盾，
  所以一并按同一张表跳过（环境单位永远不会是"这一场要打的那只"）。

**处置后仍会念到「空单位」的场合**（刻意保留）：按 Ctrl+Q 打开环境生物扫描时，下键/锁定/传送
目标名照旧念「空单位」（名字表 `_resIdFallback` 里 1000/4191/1402 都在）。

### 10.6 没验证的部分（诚实清单）

* **实机没有验证过它到底会不会被游戏标成敌对**。本次全是离线数据判定（pak 清单 + 官方表 +
  蓝图导出），没有玩家侧日志。判据里"它不会主动打人"的支撑是"没有任何攻击/动画/死亡配置"，
  以及它压根就是"空"的占位设计。
* **没有拿到反馈者的 `WkAccess.log`**：那行 `[Scan] 怪物扫描: …` 会带 `(res=4191 Unit_emptyunit_C)`
  后缀，本来能一次坐实编号。以后再有类似反馈，先要这行日志。
* 关卡里摆这种空 tamer 的**设计意图**（是不是给后续事件换成真怪/真 NPC 的坑位）只能推断：
  螳螂关那处紧贴战场（平面 12.3 米）、后山那个与 `TAMER_NPC_ZhuBaJie_01B_Guibei` 同一个子关。

### 10.7 复现命令

```powershell
# 1) 两份官方摆位表全表反查（按 CategoryName 含 emptyunit 过滤）
python -c "..."   # 见本节的表；核心是遍历 JSON 取 ResId/CategoryName/MapId
# 2) 全 pak 资产清单里找 emptyunit（5 行 / 去重后 2 个资产）
Select-String -Path pakdata\saved-官方数据\filelist.txt -Pattern 'emptyunit'
# 3) 关卡引用（哪个 umap 里摆了它）
#    paknav\out\umap-all\*.umap 二进制里搜 ASCII 'Tamer_gycy_emptyunit'
# 4) 蓝图导出（看它是不是空壳）
dotnet E:\mod\paknav\PakNav.dll --export "b1/Content/00Main/Design/Units/GYCY/Unit_emptyunit" ".*"
```



