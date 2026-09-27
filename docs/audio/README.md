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

mod 现在已经在用的：

| 事件名 | 含义 | mod 里的处理 |
|---|---|---|
| `EVT_ui_hud_hint_xp_gain` | 经验到账 | 念"获得经验"（并订经验数值绑定） |
| `EVT_ui_hud_hint_travelnote_drop` | **游记（影神图）新增条目** | 念"游记新增：<最近击杀的怪>" |
| `EVT_ui_hud_hint_lingyun_drop` | 灵蕴到账 | 取账本上的灵蕴便签念 |
| `EVT_ui_hud_hint_item*_drop` | 物品到手（小/中/任务…） | 取账本上的物品便签念 |
| `EVT_ui_hud_hint_tutorial_tips_show` | 教学提示条 | 交给 `GuideTipSpeaker`，本族只列进"已知" |

**还没用上的（表里查出来的）**：

| 事件名 | 含义 |
|---|---|
| `EVT_ui_hud_hint_itemmedium_drop_level03` | 中物品到手（第三档） |
| `EVT_ui_hud_hint_itemmedium_drop_quest` | **任务物品**到手（也是那声锣） |
| `EVT_ui_hud_hint_talentpoint_gain` | 天赋点增加 |
| `EVT_ui_hud_hint_fashu_nocd` / `_unfull` / `_item_unfull` | 法术还在冷却 / 修为不够 / 材料不够 |
| `EVT_ui_hud_hint_itembig_show` / `_show_p2` / `_disappear` | 大件展示（获得重要物品的居中大图标） |
| `EVT_ui_hud_xintiao` / `_stop` | 心跳（血量低时的警示音） |
| `EVT_ui_hud_hint_baxu_*` | 巴骨/接触提示（4 条） |
| `EVT_ui_hud_hint_mapname_appear` / `_disappear` | 地图名浮现/消失 |
| `EVT_ui_hud_hint_bianshen_firstget` | 首次获得变身 |

---

## 四、已知的"门"（音效是从哪儿发出来的）

游戏放声音要经过若干"入口"。**常开的播报系统只接了 2 个**，其余要手动开 Ctrl+W 捕获才看得见。

`B1UI.Script.GSUI.Util.GSUIAudioUtil` 的 6 个入口：

| 入口 | 大白话 | 播报系统接了吗 | 捕获接了吗 |
|---|---|---|---|
| `PlayUISound` | 界面音正门（挂着"假人"，与距离无关） | ✅ | ✅ |
| `PlayUISoundNotPersistent` | 同上，"响完就忘"的写法 | ✅ | ✅ |
| `PlaySoundOnActor` | 贴在某个怪物/物体身上（跟位置走） | ❌ | ✅ |
| `PlayUISoundWithAkEvent` | 美术直接拖进来的音（无名字，只有资产引用） | ❌ | ✅ |
| `PostEventAtLocation` | 按坐标放（远处一声雷） | ❌ | ✅ |
| `PlayUISoundWithCallBack` | 界面音，但放完要回执（音乐播放器在用） | ❌ | ✅ |

另外还有：

- 通用版 `GSE.Mgr.AudioMgr.PlayUISound` / `PlayUISoundWithCD`（带冷却）——**两边都没接**，用途待查。
- 捕获工具还往下挂了 3 个底层函数（`UAkGameplayStatics.PostEvent` / `PostEventOnDummyObj` /
  `PostEventAtLocation`），所以**开捕获时 C# 侧的声音基本都能记下来**。

结论：门没接全**不等于**播报会漏——门 3/4/5 里跑的主要是怪物音、环境音（念出来是噪音），
真值得接的是"查漏"：万一有该念的提示从别的门溜走，日志里能看见。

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
- **没做中文用途手册**：18,229 条里绝大多数（Enemy 13,032）是怪物音，不需要念；
  真要出手册，只需给 HUD/UI 这 358 条配中文说明（第四节那种表）。
