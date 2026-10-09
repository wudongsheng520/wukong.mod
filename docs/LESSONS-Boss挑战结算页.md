# LESSONS：Boss 挑战结算页（复战/连战）——第二页要适配（第一页保持跟手念的原样）

> 2026-10-08。用户反馈原话：「连战结算页面是两个页面，第一个是奖励结算页面，第二个是数据页面，
> 第二个需要适配，第一个需要简化」，并附上了第二页的 OCR。
> **当天晚些时候用户改口**：「把那个连战的奖励页面恢复到原来的改动，仅限于奖励页面」——
> 所以现在的落地状态是：**第二页（数据页）适配保留，第一页（奖励页）恢复成原来的"跟手念"**
> （去重、摘要闸、数量念读都不在第一页里，见 §二）。
> 落地代码：`csharp/WkAccess/BM/UI/BossRushSettlementAnnouncer.cs`（2026-10-08 新建，同批次加了 Y 键详情）。

## 一、这两页到底是什么（反编译 + 用户 OCR 对照）

两页是**同一个**页面 `UIBossRushSettlement`（`EnPageID.BossRushSettlement` = 92），
靠 `DataStore.CurrentDisplayPageState` 切换（`UIBossRushSettlement.OnCurrentDisplayPageStateChange` / `OnInputConfirm`）：

```
Start ──(有奖励)──> Award ──按「确定」SwitchPageState("AnimWinInfo")──> BattleInfo ──按「确定」──> FuncSelect
      └─(无奖励)──────────────────────────────────────────────────────^
```

| 页 | 状态 | 屏幕内容 | 控件（反编译实锤） |
|---|---|---|---|
| 第一页 奖励结算 | `Award` | 「大获全胜」＋奖励格子＋详情面板＋确定 | `AwardRoot/TxtRewardsTitle`、`TxtItemName`/`TxtItemQuality`/`TxtItemDetail`、格子 `BI_ChapterAwardItem(_Equip)`（`VIBossRushAward`） |
| 第二页 数据 | `BattleInfo` | 目标名＋难度名＋耗时＋15 项数据＋使出法术/法宝/化身技 | `RichTxtName_Info`/`TxtGroup_Info`、`TxtWinTime_Info`、`BI_DifficultyCore_Info`、`BI_BossRushBattleInfo_List` 下 `BI_BRInfo_A/B/C_0..4`、`BI_BRSkill_1..4`/`BI_BRTreasure`/`BI_BRRZD` |

第二页的 15 项数据 = `VIBossRushBattleInfoList.UpdateAllDisplayInfo()` 逐格填的，
数据源是 `BossRushSettlementInfoHelper`（页面私有字段 `SettlementInfoHelper`，
`UIBossRushSettlement.cs:158` 构造），每个 `GetXxx(out FText DisplayTitle)` 的标题就是格子上的文案。
用户 OCR 与游戏文案表 `FUStUIWordDesc` **逐条对得上**：

| 格子 | helper 方法 | UIWord（EnumName） | Content |
|---|---|---|---|
| A_0 | `GetLevel` | `BOSS_SETTLEMENT_TITLE_LEVEL` | 等级 |
| A_1 | `GetATK` | `BOSS_SETTLEMENT_TITLE_ATK` | 攻击 |
| A_2 | `GetMaxHp` | `BOSS_SETTLEMENT_TITLE_MAXHP` | 生命 |
| A_3 | `GetMaxStamina` | `BOSS_SETTLEMENT_TITLE_MAXSTAMINA` | 气力 |
| A_4 | `GetMaxMp` | `BOSS_SETTLEMENT_TITLE_MAXMP` | 法力 |
| B_0 | `GetTotalDamage` | `BOSS_SETTLEMENT_TITLE_TOTALDAMAGE` | 累计造成伤害 |
| B_1 | `GetHightestDamage` | `BOSS_SETTLEMENT_TITLE_HIGHESTAMAGE` | 单次最高伤害 |
| B_2 | `GetCriticalDmg` | `BOSS_SETTLEMENT_TITLE_CRITICALDMG` | 暴击伤害（另带回占比） |
| B_3 | `GetElemDotDmg` | `BOSS_SETTLEMENT_TITLE_DOTDMG` | 造成持续伤害（另带回占比） |
| B_4 | `GetTotalBeDamaged` | `BOSS_SETTLEMENT_TITLE_TOTALBEDMG` | 累计承受伤害 |
| C_0 | `GetItemCount` | `BOSS_SETTLEMENT_TITLE_ITEMCOUNT` | 取用丹药 |
| C_1 | `GetWineCount` | `BOSS_SETTLEMENT_TITLE_WINECOUNT` | 饮酒 |
| C_2 | `GetRollCount` | `BOSS_SETTLEMENT_TITLE_ROLLCOUNT` | 闪身 |
| C_3 | `GetDefuseCount` | `BOSS_SETTLEMENT_TITLE_DEFUSECOUNT` | 化解攻击 |
| C_4 | `GetFourPeCount` | `BOSS_SETTLEMENT_TITLE_FOURPECOUNT` | 使出四段棍 |

法术/法宝/化身技三格只有图标＋次数（`VIBossRushBattleSkillInfo` 只往 `ImgIcon`/`TxtNum` 里填），
名字只能查物品表补；组名也是游戏自己的词：`使出法术`(2292) / `使出法宝`(2293) / `使出化身技`(2294)。

## 二、第一页：为什么同一件奖励会被念十遍（以及为什么最后没改成去重）

三趟实机日志（`Mods\WkAccess\WkAccess.log`）一模一样：

```
07:46:32 结算摘要: Boss战结算。连战，挑战成功。目标 梅山故人。…
07:46:32 奖励条目: 奖励 虹霓云绦，神珍
08:06:34 阶段 -> Award
08:06:36 奖励条目: 奖励 九转还魂丹，神珍
08:06:36 奖励条目: 奖励 石虎节，仙品
08:06:37 奖励条目: 奖励 九转还魂丹，神珍
…（11 秒里 2 件奖励被念了 10 遍）
```

根因：`VIBossRushAward.PlayAwardAnim()` 揭奖时逐格播动画，末尾再 `ResetFocus()` + `PlayWidgetAnimation`，
焦点在几件奖励之间反复回跳；口径是「详情面板文本变了就念」→ 回跳一次念一次。

**处置（2026-10-08 定稿）：这一段保持原样不动。** 中途做过一版「按名字去重，同一件只念一次」
（`_spokenAwards` ＋ 摘要闸 ＋ 数量），用户当天要求恢复，于是改回原来的跟手念——
`PollAward` 只留一个 `_lastAwardKey`（名字＋品质），与上一件比变了就念「奖励 名字，品质」。

去重的价值与代价留在这里备查，免得以后又绕一圈：
* 价值：揭奖动画那十几秒里不会把同一件念十遍；
* 代价：摘要（约 15 秒）念完之前不开口的话，动画期间大部分格子会被"已经念过"吞掉，
  数量也只在 Y 键里才拿得到 —— 当时实测口径见本文件 §三③ 的窗口估算。
* 现在的口径：跟手念优先，摘要不再保护；要听当前奖励的完整详情（名字/品质/数量/描述）按 Y。

## 三、第二页适配踩到的三个坑（都值得复用）

### ① 嵌套 `UUserWidget` 里的控件，普通深搜穿不进去

* `WidgetTreeDumper.FindChildByName` 是靠 `UUserWidget.GetRootWidget()` **反射**下钻的，
  有些蓝图控件的 `GetRootWidget`/`WidgetTree` 属性在 C# 绑定里取不到 → 这棵子树整个丢掉。
* `GSUIUtil.FindChildWidget(uw, name)` = `UGSE_UMGFuncLib.GetWidgetFromName`，
  **只在该控件自己的 WidgetTree 里找，不穿透嵌套的 UUserWidget**
  （这条早有注释：`BM/UI/B1WidgetExtractors.cs:215`）。
* 结论：**两步走**——先常规深搜定位到那个 UUserWidget 节点，再把它当根调 `GSUIUtil.FindChildWidget`；
  还不够就递归每个孩子继续（`BossRushSettlementAnnouncer.FindChildDeep`）。
* 实锤：摘要里的「难度 说难也难」一直是哑的，就是因为
  `BI_DifficultyCore_Info/TxtDifficultyTitle` 在嵌套控件自己那棵树里；
  15 个数据格子也都在 `BI_BossRushBattleInfo_List` 自己那棵树里。

### ② protobuf 生成的 `Awards` 是**属性**，不是字段

`DataStoreComm.DisplayAwardList` 是 `b1.GSUIBiProp<CommB1.AwardList>`，
`AwardList.Awards` 是 `RepeatedField<ResB1.ItemOne>` **属性**。
`ReflectCache.FieldValue(...)` 读不到属性 → 日志里「奖励件数=0」恒成立（数据其实有）。
改法：`(ReflectCache.BiPropValue(displayAwardList) as AwardList)?.Awards?.Count`。

### ③ 摘要刚开口就被抢断（只给第二页设了闸）

第二页的数据在摘要念到一半时冒出来，和 2026-09-18 通关结算页
（`docs/LESSONS-确认弹窗题面抢断.md` / `ChapterAwardAnnouncer` 注释）是同一个坑。
改法：抄 `ChapterAwardAnnouncer.SummaryStillSpeaking()` 的口径——
被动播报通道（`PassiveSpeech.IsSpeaking`）问真话，NVDA 直连那条腿开着就以它为准，
其余读屏退回「按字数估的窗口 + `A11yTolk.IsSpeaking()` 延长」。
**只挡数据页那一句**：第一页的跟手念要恢复原样（原来就是奖励条目直接插在摘要上面念），
所以 `PollAward` 里没有这道闸。

> **2026-10-08 四改追记**：上面那套"每 200ms 看一拍"当天已按用户要求**整条换成游戏自己的回调**
> （原话「连战那个结算奖励页面也是，是不是又用的轮询？」）。挂点在
> `csharp/WkAccess/A11yMod/Patches/UIBossRushSettlement.cs`，反编译实锤：
> 页面构造/销毁用 `OnUIPageConstructImpl/OnUIPageDestructImpl`；摘要用
> `OnSettlementInitInfoChange`（游戏刚把摘要控件填好那一下）；数据页/功能菜单用
> `DSBossRushSettlement.EndSwitchPageState`（阶段动画收尾那一下）；奖励格子用
> `VIBossRushAward.SetFocusItem`（揭奖每换一件都会来的那一下）。
> 「等摘要念完」也不再靠轮询：`PassiveSpeech.OnIdle`（通道念空的事件）＋一次性估时兜底。
> 轮询那套代码**原样留着当保底**：五条钩子只要有一条没挂上，
> `BossRushSettlementPatch` 就调 `BossRushSettlementAnnouncer.SetEventHooks(false)` 退回它。
> 另注：`ChapterAwardAnnouncer` 里的 `SummaryStillSpeaking()` 同日三改已**整个删掉**
> （结算页事件驱动后不再需要那道门），这里引用的是本页自己那份同名实现。

## 四、用词一律取游戏文案（本次顺手纠了两处"自造词"）

`FUStUIWordDesc` 表实锤（复现见文末）：

```
ID=2284  BOSS_SETTLEMENT_TITLE_TARGET       目标
ID=2285  BOSS_SETTLEMENT_TITLE_DIFFICULTY   难度
ID=2286  BOSS_SETTLEMENT_TITLE_TOTALTIME    耗时
ID=2302  BOSS_SETTLEMENT_TITLE_CRITICALRATE 暴击伤害占比
ID=2432  BOSS_ITERATIONS_DIFFICULTY_0       说难也难      ← 连战难度/评分名
ID=2247  BOSS_RECHALLENGE_DIFFICULTY_1      行者          ← 复战难度名
```

* 早先连战念的「**评分** 说难也难」：整张文案表里没有「评分」这个词，
  那张数值面板的正式标题是 **难度**（复战连战共用同一条 `BOSS_SETTLEMENT_TITLE_DIFFICULTY`）；
* 早先念的「新**纪录**」：`locres`（`locres__Localization_Game_zh_Game.locres`，UTF-16LE）
  全表搜「纪录/记录」**一次都没有** → 改成「耗时新纪录／难度新纪录」（这是我们自己的描述，不是游戏名词）。

> locres 搜词注意：文件是 UTF-16LE 且**不是 2 字节对齐**，只按偶数位解码会漏（例：「妖僧」偶数位 0 次、
> 奇偶各解一遍才 2 次）。稳妥做法是 even/odd 两次 decode 后一起数。

## 五、实机验证清单（2026-10-08 待用户确认）

| 场景 | 期望 |
|---|---|
| 复战一场（无奖励那趟最省事） | 摘要后自动念整页数据：「目标 X。难度 X。耗时 X分X秒X。等级 X。…。使出法术：X X次」 |
| 连战（有奖励） | 第一页：焦点换到哪一件就念哪一件（「奖励 名字，品质」；来回跳会重复念 = 原样）；Y = 当前奖励详情；「确定」进第二页再念数据 |
| 日志 | `[BossRushSettle] 数据页: …`（不再是「战绩读不到内容」）、`奖励件数=N`（不再是 0）、第一页 `奖励条目: 奖励 X，品质`、摘要里出现「难度 说难也难」 |
| 挂载（2026-10-08 四改） | 五条 `[BossRushSettle] ✅ 已挂：…` ＋ 一条 `事件钩子全挂上…（不再轮询）`；**没有** `⚠ 有钩子没挂上`、也**没有** `兜底：事件钩子没挂全，退回 200ms 轮询` |

## 六、复现命令

```powershell
# 掏游戏自己的 UI 文案表（ResB1 表解析；抽出的 .data 落在 PakPeek 的临时目录，用完删）
$env:DOTNET_ROOT='C:\Users\32477\.dotnet'
& 'E:\mod\wukong.mod\tools\PakPeek\bin\Debug\net8.0\PakPeek.exe' --pb FUStUIWordDesc --pbMax 5000 `
  | Select-String 'BOSS_SETTLEMENT_TITLE|BOSS_ITERATIONS_DIFFICULTY|BOSS_RECHALLENGE_DIFFICULTY'

# 构建（0 错误 / 37 警告为基线）+ 传送防回归闸门
& 'C:\Users\32477\.dotnet\dotnet.exe' build 'E:\mod\wukong.mod\csharp\WkAccess\WkAccess.csproj' -c Debug -v minimal
powershell -NoProfile -ExecutionPolicy Bypass -File 'E:\mod\wukong.mod\tools\guard-teleport.ps1'
```

反编译对照（只读）：`E:\mod\_decomp-b1ui\B1UI.GSUI\{UIBossRushSettlement,BossRushSettlementInfoHelper,
VIBossRushBattleInfoList,VIBossRushBattleInfo,VIBossRushBattleSkillInfo,VIBossRushAward,DSBossRushSettlementComm}.cs`。
