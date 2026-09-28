# docs/audio —— 游戏音效事件总表与分类

一份"游戏里到底有多少声音、各叫什么名字、属于哪一类"的清单。

**规模：18,229 个事件名**（其中 17,395 个有独立声音包，16,211 个有事件资产并带分类）。

它解决的问题：以前要靠"在游戏里撞上 → 抓包 → 才知道这一声叫什么"（`xp_gain` / `travelnote_drop` /
`itemsmall_drop` 就是这么一个个撞出来的）；现在直接查表，连我们**没见过**的几个都能提前发现
（`itemmedium_drop_level03`、`itemmedium_drop_quest`、`talentpoint_gain`、`fashu_nocd`、`hud_xintiao`）。

---

## 一、文件清单

| 文件 | 行数 | 内容 |
|---|---|---|
| **`events-by-category.tsv`** | 18,229 | **主表**：`事件名` TAB `分类` TAB `有无独立声音包` TAB `备注`（UTF-8 BOM，Excel 可直接开） |
| `events-all.txt` | 18,229 | 只要名字，方便 grep / diff |
| `events-soundbanks.txt` | 17,395 | 有独立声音包的（pak 里一个事件一个 `.bnk`，文件名即事件名） |
| `events-hud-hints.txt` | 50 | **HUD 提示音族**——播报系统直接相关（详见第三节） |
| `voice-marker-events.txt` | 1,765 | 语音/台词类事件名 |
| `voice-markers.tsv` | 1,768 | 事件名 → 中文轨/英文轨的台词 id（含 `#start`/`#end`，可对 `loc-strings.json` 查原文） |
| `pak-audio-paths.txt` | 101,890 | 原始路径清单（8 MB）：pak 里**所有**与 Audio 有关的文件 |
| `uiword-table-dump.txt` | 5,066 | **官方界面词表 `FUStUIWordDesc` 的原始转储**（`f1`=ID、`f2`=枚举名、`f3`=中文），2026-09-27 从游戏 `PBTable` 里倒出来的底稿——第 3.1 节末行"那几条提示音屏幕上根本没字"就是在这张表里逐词搜出来的（当时它在工作区 `_tools\` 下，2026-09-27 归档进仓库） |

主表里的"分类"就是 pak 内的目录：

```
b1/Content/00Main/Audio/SFX/Enemy/GYCY/YanJianXi/ENM_GYCY_YanJianXi_ATK_Impact_Head.uasset
                            └──── 分类 ────┘
```

"备注"为 `仅声音包（原生/数据侧触发）` 的 2,018 条，是**没有事件资产、只有声音包**的——
说明它们由原生 C++ 或数据配置直接发事件，C# 层里查不到调用点，只能靠运行时挂钩看见。

---

## 二、统计

### 按用途大类（按事件名去重）

| 分类 | 事件数 | 说明 |
|---|---|---|
| Enemy | 13,032 | 怪物：吼叫、动作、受击、语音 |
| Player | 1,298 | 主角：法术、棍法、变身、语音 |
| Hit | 817 | 打击命中反馈 |
| Environment | 563 | 环境：风、水、火、虫鸣 |
| **UI** | **358** | 界面音（播报相关的都在这） |
| Test | 55 | 开发测试用 |
| SFX_Library | 37 | 公用音效库 |
| CPT | 33 | 章节/演出 |
| System | 15 | 系统：加载、装备开关、BGM 总线 |
| NPC / Footstep | 2 / 1 | 零星 |

### 界面音（UI 358 个）细分

| 子类 | 个数 | 子类 | 个数 |
|---|---|---|---|
| Interaction | 228 | Global | 7 |
| **HUD** | **50** | Login | 7 |
| Equipment | 18 | RBP | 6 |
| FTT | 9 | Shop | 6 |
| Hint | 8 | GamePlay / Skill | 5 / 5 |

### 命名规则（看名字就能猜用途）

`EVT_<域>_<对象>_<动作>`，域有：`enm`(怪物) / `player` / `hit` / `music` / `env` / `sfx` / `ui` / `dia`(对白) /
`voice`(语音) / `seq`(演出) / `system`。

例：`ENM_GYCY_YanJianXi_ATK_Impact_Head` = 广谋·阎王膝 攻击 命中 头部；
`EVT_ui_hud_hint_lingyun_drop` = 界面·HUD·提示·灵蕴·到手。

---

## 三、HUD 提示音族（播报系统直接相关）

这一族共 **50 个**，全部落在 `UI/HUD` 或 `Hint` 分类，**全都没有独立声音包**（挤在共用包里：
`Init.bnk` / `BNK_System.bnk` / `BNK_msc_ui_714.bnk`）——这正是当初"从声音包名字里翻不到、
只能抓包"的原因。

（补记：按官方资产目录数，`SFX/UI/HUD/` 正好也是 50 个，但两份 50 不是同一批——目录那份里
还有 `EVT_ui_hud_shortcutitem_switch` / `EVT_ui_hud_style_switch` / `EVT_player_bianshen_jiashi_full` /
`EVT_ui_bossrush_fail_paint` / `EVT_ui_kill_jisha_*` 这些不属于"提示音"的。播报那条腿认的是**前缀**
（`ui_hud_hint_` / `hud_player_` / `ui_hint_` / `hud_hint_` / `ui_hud_` / `ui_bossrush_`），
不认这张表，所以表差一两个不影响。）

mod 现在已经在用的：

| 事件名 | 含义 | mod 里的处理 |
|---|---|---|
| `EVT_ui_hud_hint_xp_gain` | 经验到账 | 念"获得经验X"（并订经验数值绑定；**只念本次增量，不念累计值**——2026-09-28 用户："不用播报共 xxxx 经验，太冗长"） |
| `EVT_ui_hud_hint_travelnote_drop` | **游记（影神图）新增条目** | 念"游记新增：<最近击杀的怪>" |
| `EVT_ui_hud_hint_lingyun_drop` | 灵蕴到账 | 取账本上的灵蕴便签念 |
| `EVT_ui_hud_hint_item*_drop` | 物品到手（小 / 中三档 / 任务） | 取账本上的物品便签念 |
| `EVT_ui_hud_hint_itembig_show` / `_show_p2` | 大件展示（精魄 / 习得 / 贵重物） | 同上（**门 4 的 AkEvent 版**，2026-09-27 补挂） |
| `EVT_ui_hud_hint_tutorial_tips_show` | 教学提示条 | 交给 `GuideTipSpeaker`，本族只列进"已知" |
| `EVT_hud_player_gunshi_level1..4` / `EVT_ui_hint_gunshi_max` | 棍势蓄到第 N 段 / 蓄满 | 念"棍势N段" / "棍势已满"（**唯一还保留的自编词**） |

**还没用上的（表里查出来的）**：

| 事件名 | 含义 | 状态 |
|---|---|---|
| `EVT_ui_hud_hint_itemmedium_drop_level03` | 中物品到手（第三档） | ✅ 已由 `item*_drop` 通配覆盖 |
| `EVT_ui_hud_hint_itemmedium_drop_quest` | **任务物品**到手（也是那声锣） | ✅ 同上 |
| `EVT_ui_hud_hint_talentpoint_gain` | 灵光点增加 | 已知不念（`PopupSpeaker` 已按数值念"灵光点 +N"） |
| `EVT_ui_hud_hint_itembig_disappear` | 大件展示收起 | 已知不念（纯动效收尾） |
| `EVT_ui_hud_hint_fashu_unfull` | 法力 / 气力不足，无法施展 | 只念**界面文案**（游戏原文），音效不念 |
| `EVT_ui_hud_hint_fashu_item_unfull` | **通用警告音**（任何 WarnTips 都响它，本身无含义） | 同上（音效不念） |
| `EVT_ui_hud_hint_fashu_nocd` | 法术还在冷却（无界面文案） | **不念**（词是我们猜的，2026-09-27 用户拍板撤掉） |
| `EVT_hud_player_fashu_full` / `bianshen_full` / `bianshen_shuangtoushu_full` | 法术 / 变身蓄满 | **不念**（同上） |
| `EVT_ui_hud_xintiao` / `_stop` | 心跳（血量低） | **不念**（同上） |
| `EVT_hud_player_gunshi_qiehuan` | 棍法（架势）切换 | **不念**（2026-09-27 用户："棍式切换也不要了"） |
| `EVT_hud_player_gunshi_level1..4` | 蓄力棍势到第 N 段 | ✅ 念"棍势N段" |
| `EVT_ui_hint_gunshi_max` | 棍势已满 | ✅ 念"棍势已满" |
| `EVT_ui_hud_hint_baxu_*` | 巴骨 / 接触提示（4 条） | 未收录 → 首次听到时日志记一行 |
| `EVT_ui_hud_hint_mapname_appear` / `_disappear` | 地图名浮现 / 消失 | 未收录 → 同上（`VIName` 在 C# 里播的） |

### 3.1 播报适配表（mod 侧，2026-09-27）

代码在 `csharp/WkAccess/BM/UI/SoundHintSpeaker.cs` + `CommTipsSpeaker.cs`。两条铁律：
**① 有界面原文的一律念原文；② 没有原文的，只有棍势的"段数/满"给词，其余一律不念。**

| 情形 | 触发 | mod 怎么念 | 依据 |
|---|---|---|---|
| 东西到手 | 门 1/2/4 的 `*_drop` / `itembig_show*` / `bianshen_firstget` | 取 `DropLedger` 便签念"获得X×N"（与那声锣同步；**一声锣只领一张便签**；1.5 秒没人取就由兜底整批念） | 实测：进包数据比提示音早 78ms |
| 经验 / 游记 | `xp_gain` / `travelnote_drop` | 订 `XpBind` 拿精确增量，念"获得经验X"（**只念增量**，累计值不念，2026-09-28 用户去冗长）；游记认最近击杀的怪名（屏幕横幅原文是「影神图更新」ID=1432） | 反编译 `UIMDropMain.OnExpProgMgr` |
| 界面提示（法力/气力/消耗/酒/地图/商店/炼丹…） | **`GSB1UIUtil.ShowCommTips`**（54 处调用点，全走这一个口子） | **直接念参数里的 FText 原话** | 反编译实锤；词表 ID931 = `{0}不足，无法施展`、915=生命 / 916=法力 / 917=气力 |
| 与提示同时响的那声锣 | `fashu_unfull` / `fashu_item_unfull` | 不念（音效只是伴奏，文字由上一行走原文） | 同一件事两路信号，只留准的那路 |
| 棍势 | `hud_player_gunshi_level1..4` / `ui_hint_gunshi_max` | 念"棍势N段" / "棍势已满" | 名字直读 + 敌方同类事件 `EVT_enm_mgd_jsds_atk_gunshi_level0N_done` 佐证 |
| **光有声、没字的其他提示** | `fashu_nocd`（冷却）、`fashu_full`（蓄满）、`bianshen_full`（变身满）、`xintiao`（心跳）、`gunshi_qiehuan`（棍式切换） | **一律不念**（2026-09-27 用户拍板：这些词是我们编的，宁可不念也不说错。想恢复见 `SoundHintSpeaker` 头注第四节） | 官方 UI 词表（`uiword-table-dump.txt`）搜「冷却/就绪/蓄满/心跳/危急/已满」全部 0 条 |

**已知的"猜"**（实机听到不对就改这两行）：`gunshi_level1..4` = "棍势N段"。

### 3.2 一声锣念一件（2026-09-28，用户拍板"方案二"）

**用户报的现象**（原话）："我打败了毒敌大王，打完后他一股脑把获取到的东西都播报了，但播报完后，又响了几声锣，
直到最后的影神图有更新……获得掉落物的播报和音效不同步，这个是又走了那个兜底播报吗？"

**日志实况**（`WkAccess.log` 2026-09-28 12:08:39 起，毒敌大王）：

| 时刻 | 行 | 内容 |
|---|---|---|
| 39.382–39.390 | `[DropLedger] 记账` ×4 | 通天角×1 / 彩玉葫芦×1 / 玲珑内丹×1 / 毒敌钩×1（4 件 8 毫秒内全到） |
| 39.821 | `[SoundHint] 播报` | 获得经验3410。获得通天角×1。获得彩玉葫芦×1。获得玲珑内丹×1。获得毒敌钩×1 |
| 42.182–42.183 | `[DropLedger] 记账` ×2 | 灵蕴×2572 / 细金线×2 |
| 43.682 | `[DropLedger] 兜底朗读` | 灵蕴×2572。细金线×2（**这条才是兜底**，真没锣来认领） |
| 47.368 | `[SceneMonitor]` | 游戏自己才弹出掉落面板 `MDropMain` |
| 47.738 | `[SoundHint] 播报` | 获得灵蕴（锣来了，可灵蕴已被兜底领走，只剩一句干念） |
| 52.0 / 56.8 / 01.5 / 06.2 | `[SoundHint] 到手提示音，但账本上没有便签` ×4 | `itemmedium_drop_level02` 空响 —— 用户听到的"又响了几声锣" |
| 12:09:14.208 | `[SoundHint] 播报` | 游记有新条目（影神图更新） |

**结论**：那"一股脑"的一句**不是兜底**（兜底要等 1.5 秒，它 0.44 秒就出声了），是**一声锣把账上整批一次领走**造成的
（`DropLedger.Claim` 旧写法取走当时账上全部同种便签）。游戏自己把"东西进包"（数据，几毫秒全到）和
"锣"（HUD 提示音，Boss 奖励能拖十几二十秒）拆成了两种不同步的信号，旧写法把它们压成一句，后面的锣就只剩空账本。

**改法**：`ClaimItems` / `ClaimMoney` 一次只取**最早的一张**便签（`Claim(..., one: true)`），兜底那条腿
（`ClaimExpired`）仍**整批**取走一起念一句。顺带把"每批只排一个闹钟"改成**一签一钟**（原来只有一批里第一张
才排钟，后面几张可能错过自己那班车）。

**预期**：锣响一件、念一件；几声锣挨得近（< 250 毫秒）时仍由攒稿窗口合成一句，小怪掉落听感不变。

**仍未解决 / 待实机**：Boss 奖励的锣与数据的间隔本来就大（本例 12–27 秒），那一段迟早要落进 1.5 秒兜底，
所以**最后那几声追着来的锣可能还是空的**——这不是本改动能修的，除非"让玩家等十几秒才听到掉了什么"。
若实机发现"游戏其实一件只响一声锣、且来得及时"，本改动的听感就等于完全同步；若发现"几件只响一声锣"，
表现为"第一件当场念、剩下的 1.5 秒后由兜底补一句"，需要再调。

**不认识的**：五个前缀（`EVT_ui_hud_hint_` / `EVT_hud_player_` / `EVT_ui_hint_` /
`EVT_hud_hint_` / `EVT_ui_hud_` / `EVT_ui_bossrush_`）里任何没收录的名字，第一次听到就在
`WkAccess.log` 记一行 `[SoundHint] 发现未收录的提示音: <名字>`——不用按 Ctrl+W，
打一遍游戏日志自己就把名字交出来了。

---

## 四、已知的"门"（音效是从哪儿发出来的）

游戏放声音要经过若干"入口"。**2026-09-27 起播报系统 6 个全接了**（在此之前只接 2 个，
`itembig_show` 就是从这个缺口漏掉的：它只走门 4，事件名在 `UAkAudioEvent` 资产里、不在参数字符串里）。

`B1UI.Script.GSUI.Util.GSUIAudioUtil` 的 6 个入口：

| 入口 | 大白话 | 播报系统接了吗 | 捕获接了吗 |
|---|---|---|---|
| `PlayUISound` | 界面音正门（挂着"假人"，与距离无关） | ✅ | ✅ |
| `PlayUISoundNotPersistent` | 同上，"响完就忘"的写法 | ✅ | ✅ |
| `PlaySoundOnActor` | 贴在某个怪物/物体身上（跟位置走） | ✅（2026-09-27 补） | ✅ |
| `PlayUISoundWithAkEvent` | 美术直接拖进来的音（事件名在资产名上） | ✅（2026-09-27 补，命中的是它） | ✅ |
| `PostEventAtLocation` | 按坐标放（远处一声雷） | ✅（2026-09-27 补） | ✅ |
| `PlayUISoundWithCallBack` | 界面音，但放完要回执（音乐播放器在用） | ✅（2026-09-27 补） | ✅ |

另外还有：

- 通用版 `GSE.Mgr.AudioMgr.PlayUISound` / `PlayUISoundWithCD`（带冷却）——**两边都没接**，用途待查。
- 捕获工具还往下挂了 3 个底层函数（`UAkGameplayStatics.PostEvent` / `PostEventOnDummyObj` /
  `PostEventAtLocation`），所以**开捕获时 C# 侧的声音基本都能记下来**；
  常开的播报系统不需要它们——UI 音效全从上面 6 个口子走，底层那三个挂上去只会把怪物音、
  环境音也引进来（念出来是噪音）。

结论：门接全了也不会把噪音带进来——播报只认**名单里那一族的名字**（五个前缀），
剩下的名字只记一行日志。

---

## 五、怎么重新生成

游戏更新后想刷新这份表，跑三件事（工具在 [`tools/soundinv/`](../../tools/soundinv/)）：

```powershell
# 1) 扫 pak，列出全部音频路径 + 声音包事件名（约 1~2 分钟）
cd tools/soundinv
dotnet run -c Release -- '<游戏>\b1\Content\Paks' '..\..\docs\audio'

# 2) 整理主表 / 总表 / HUD 提示音族（同时扫游戏 C# 程序集补字面量）
powershell -NoProfile -ExecutionPolicy Bypass -File make-index.ps1 `
  -PathsFile  '..\..\docs\audio\pak-audio-paths.txt' `
  -OutDir     '..\..\docs\audio' `
  -GameDllDir '..\..\csharp\B1CSharpLoader\GameDll'

# 3) 语音事件表（可选）：先把游戏数据表转成文本
powershell -NoProfile -ExecutionPolicy Bypass -File parse-pb.ps1 `
  -Path '<工作区>\raw\FUStAkEventMarkerDesc.data' -Out '<工作区>\akevent-marker-dump.txt'
powershell -NoProfile -ExecutionPolicy Bypass -File make-index.ps1 `
  -PathsFile '..\..\docs\audio\pak-audio-paths.txt' -OutDir '..\..\docs\audio' `
  -AkEventDump '<工作区>\akevent-marker-dump.txt'
```

依赖：.NET 8、`CUE4Parse` 1.2.2（NuGet 自动还原）、游戏 pak 的 AES 密钥（已写在 `Program.cs` 里，
与 `tools/PakPeek` 同一把）。

> `FUStAkEventMarkerDesc.data` 与 `loc-strings.json` 属于**游戏数据**，不在仓库里，要用时从 pak 现场提取。

---

## 六、这份表**没有**做的事

- **没有导出声音本体**：pak 里另有 **43,206 个 `.wem`**（真正能响的音频文件，数字命名）。
  想做到"听音辨名"，得再解一遍声音包内部的 HIRC 表（事件 → 具体音频文件），工程量中等。
- **台词 id 还没对成原文**：`voice-markers.tsv` 只给 id，要配 `loc-strings.json` 才能看到"哪句话"。
- **没做全量中文用途手册**：18,229 条里绝大多数（Enemy 13,032）是怪物音，不需要念；
  目前只给"播报真的会用到"的那几十条配了中文说明（第 3.1 节那张表）。
  真想出手册，给 HUD/Hint 这五十几条配就够，其余不用动。
