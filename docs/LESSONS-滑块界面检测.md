# 开发经验教训：滑块界面（场景亮度调整）检测

> 记录于 2026-08-02。本文档记录"亮度调整界面"无障碍检测的开发全过程与教训，
> 供后续战斗辅助、导航等功能开发参考（避免重蹈覆辙）。

## 一、问题背景

首次启动设置流程中，"语言/语音/字幕列表"（主菜单）与"场景亮度调整"（滑块界面）
**是同一个页面（BUI_InitSetting_C）的两个子容器**，游戏通过容器可见性切换显示。
盲人玩家需要：进入亮度界面时自动播报"场景亮度调整"，返回主菜单不误报。

## 二、失败的检测信号（全部不可靠）

| 尝试的信号 | 结果 | 原因 |
|---|---|---|
| 控件树中滑块（BI_SettingSliderL_C）是否存在 | ❌ 恒真 | 滑块控件常驻页面树，主菜单/亮度界面都有 |
| 滑块控件 IsVisible() | ❌ 恒 True | 该控件绑定的可见性不可靠（USharp 绑定问题） |
| 焦点事件（聚焦/抑制重复） | ❌ 无法区分 | 主菜单按方向键到头、亮度界面按键，都表现为"旧控件重复聚焦" |
| UIInitSetting.SimFSMMgr 状态机 | ❌ null | 该实例上状态机未挂载（GetValue 返回 null） |
| UIInitSetting 实例字段值对比 | ❌ 无差异 | 两个界面下所有字段值几乎相同（仅 CurInputType 键盘/手柄差异，无关） |
| 页面属性（IsShowing/CanInput 等 BiProp） | ❌ 无差异 | 均为页面级状态，不反映子界面 |

## 三、成功的信号

**UIInitSetting 实例的 `BrightnessCanvas` 字段（UWidget 容器引用）的 IsVisible()。**

- 游戏自身用这个容器的可见性切换子界面，是"权威信号"
- 主菜单：`BrightnessCanvas.IsVisible() = False`
- 亮度界面：`BrightnessCanvas.IsVisible() = True`
- 100% 可靠区分，且零误报

获取路径：`GSG.UIMgr.GetStackTopUIPage()`（运行时类型即 UIInitSetting）→
反射读 `BrightnessCanvas` 字段 → `UWidget.IsVisible()`。

## 四、最终方案

事件驱动 + 轮询双保险：

1. **轮询**（SceneMonitor.OnTick，2s）：可见性 True → 自动播报一次（_inSlider 防重）；
   False → 复位
2. **兜底**（焦点抑制事件 UIFocusBuffer → SliderPageDetector.NotifyFocusSuppressed）：
   进入亮度后立即按键时，若尚未播报则立即播报
3. 焦点正常输出 → 复位

## 五、教训总结（重要）

1. **找信号要找"游戏自己用的那个"**：不要旁敲侧击（焦点/存在性/树结构都是间接信号），
   直接读游戏内部持有的状态（类字段/容器引用）。
2. **逆向探索的标准路径**（本次花了大量时间才总结出来，以后照做）：
   a. 枚举程序集类型：`typeof(GSG).Assembly.GetTypes()` 按关键字过滤（如 "Setting"/"Slider"）
   b. 反射 dump 候选类型的字段/属性定义（Public|NonPublic|Instance）
   c. 从 UI 管理器拿到运行时实例，反射读字段值，**在两个目标界面各抓一次对比**
   d. 差异字段就是权威信号
3. **先验证信号再写逻辑**：本次多次先写逻辑后验证，导致反复返工。
   正确顺序：找到差异信号 → 验证 → 再实现。
4. **IsVisible() 并非总是可靠**：不同控件/绑定的可见性反映不同，务必实测，
   且优先测"容器"而非"叶子控件"。
5. **与用户保持同步**：播报时间点的预期（进入自动播报 vs 按键触发）要及时对齐，
   避免实现方向偏差。

## 六、相关文件

- `csharp/WkAccess/BM/UI/SliderPageDetector.cs` — 最终实现
- `csharp/WkAccess/A11yMod/UIFocusBuffer.cs` — 焦点抑制/过滤/信号发送
- `csharp/WkAccess/BM/SceneMonitor.Polling.cs` — 轮询入口

---

## 附：加载器致命坑（2026-08-02 补充，重要！）

### 现象
给 PageHintDetector 添加 `public const EnPageID TargetPage = EnPageID.AgreementPolicy;`
后，mod 加载失败（热重载失败 + 游戏重启后也失败），控制台报错：

```
Load WkAccess.dll failed:
Failed to resolve assembly: 'B1UI_GSE.Script, Version=1.0.0.0'
  at Mono.Cecil.MetadataBuilder.GetConstantType ... AddConstant ... AddField
```

### 原因
CSharpManager 用 Mono.Cecil 读取 mod 元数据时，**const 常量字段必须解析其引用的
外部程序集**（要拿枚举常量的定义）。B1UI_GSE.Script.dll 打包在游戏 pak 里，磁盘上
没有物理文件，Cecil 解析不到 → 整个 mod 加载失败。

### 规则
- **禁止 `const` 声明任何引用游戏程序集（B1UI_GSE.Script / CommB1 等）类型的常量**
- 改用 `static readonly`（普通字段，Cecil 不触发常量解析）
- 内置类型（string/int/long）的 const 安全
- 排查方法：`grep "^(\s*)(public )?const"` 项目内所有 const，逐个确认类型来源

---

## 附2：固定流程页（用户协议）的处理思路（2026-08-02 补充）

### 背景
用户协议界面是**纯滚动文本**（无按钮、无文本控件可读），读屏天然读不了内容。
开发者（Lua 版）也没适配，只提供操作指引文档："右摇杆向下到底，按 A 确定"。

### 结论
**不需要逐字朗读内容**（纯文本需要 OCR，成本高且实时性差）。正确做法：
进入界面时播报**操作指引**，让盲人玩家按指引自己操作。

### 实现要点（PageHintDetector）
1. 识别信号：`Evt_UIActived`（UI打开事件）——协议是注册页面（ID=62, AgreementPolicy）
2. **双通道防漏**：
   - 事件通道：页面打开瞬间 → 立即播报
   - 轮询通道：热重载/启动时若已在目标页面（事件已错过）→ 2 秒内兜底补播
3. 离开页面（栈顶变化）→ 复位，可再次触发

### 通用模式
对"无法朗读的固定流程页"（协议、公告、过场等）：
**识别页面（UI 事件/轮询）→ 播报操作指引 → 不逐字读内容**。
同类页面以后直接复用 PageHintDetector（改 TargetPage + 播报文案即可）。

---

## 附3：背包物品名解析（2026-08-02 补充，重要！）

### 背景
背包（行囊）是 TileView 虚拟化列表：**控件树序号 ≠ 数据索引**，所以"按光标位置
映射数据"的旧方案（GetQuickItemPosition）永远返回 -1，开发者文档标记为阻塞。

### 正解（绕开索引，直接拿绑定数据）
UE 列表条目的标准机制：**每个格子控件持有"当前列表条目对象"**。

```
背包格子控件 (BI_InventoryItem_C / BUI_ButtonNone)
  └─ 字段 CurEntryItemObj (UserObjectListEntryParams)
       └─ 字段 DataStore (CommB1.DSRoleItem)
            └─ 属性 ItemId
                 └─ GameDBRuntime.GetItemDesc(ItemId).Name → 物品名
```

### 实现要点
- 运行时类型是 BUI_ButtonNone（蓝图类），字段需反射读取（Public|NonPublic|Instance）
- `as DSRoleItem` 强转可行（CommB1 在 GameDll 引用中）
- 空格子：CurEntryItemObj 或 DataStore 为 null / ItemId <= 0 → "用品 (空)"

### 教训
**列表/网格 UI 不要试图"序号映射数据"，找条目控件绑定的数据对象
（UserObjectListEntry 机制）直接拿数据**。同类问题（商店、装备列表等）照此办理。

### 待办
物品描述：物品详情界面（UIBagMain 有 BIItemDetail / ItemDetail / DSItemDetail 字段线索）

---

## 附4：界面识别要先用代码内现成的名字（2026-08-03 补充）

### 教训
识别新界面/分类时，**先穷尽代码内已有的名字来源，再问用户**：
1. `EnPageID` 枚举 + `EnumLocale.Page()` —— 游戏页面枚举有完整中文翻译表
2. 提取器注册表（B1WidgetExtractors.RegisterAll）—— 已覆盖的控件类名清单
3. UI 打开事件（Evt_UIActived）—— 页面 ID 直接可得

正确流程：切到目标界面 → 读栈顶 EnPageID → EnumLocale 翻译 → 与用户看到的实际名称对比，
**只让用户确认差异**（如 EnumLocale 写"天赋"、游戏实际显示"修行"），而非逐个询问。

### 背包 5 分类最终映射（2026-08-03 确认）
| 分类 | 页面 | 聚焦控件类名前缀 |
|---|---|---|
| 修行 | UITalentMain | BI_AbilityIcon / BI_SkillIcon / BI_TalentItem |
| 披挂 | UIEquipMain | BI_EquipItem / BI_GearItem / BI_QuickItem |
| 行囊 | UIBagMain | BI_InventoryItem |
| 游记 | UITravelNotesMain | BI_TravelNotesMain |
| 设置 | UISetting | BI_SettingTab |

（背包默认打开选中披挂。切换识别用聚焦控件类名，零延迟。）

---

## 附5：开发者文档库是第一优先级（2026-08-03 补充，挨批后记录）

### 教训
识别任何界面/控件前，**先查 `ue4ss/docs/BUI.WidgetTree/` 目录**——开发者 dump 了
主要页面的控件树（BUI_TalentMain_C.txt 等），**连中文标注都有**：
`AbilityIcon1_KB # <---- 本事：根基`。以及 `release/12/14 界面补充说明.txt`、
`docs/feature_list.md`、`docs/idea/` 分析文档。

本次教训：修"修行页神通/奇术"时在游戏里反复探针瞎猜半小时，
其实 BUI_TalentMain_C.txt 早就标注了结构（本事=根基/棍法，右侧技能区=神通/奇术）。

### 正确流程（重要）
1. 先查 `ue4ss/docs/BUI.WidgetTree/`（控件树文档，有中文注释）
2. 再查 `release/*补充说明.txt`、`docs/idea/*.md`、`docs/feature_list.md`
3. 最后才考虑游戏内探针（探针只用于文档没覆盖的部分）

### 修行界面最终实现（2026-08-03）
- 左侧根基/棍法：BI_AbilityIcon_GP_Basic/Advance → 硬编码"根基/棍法"
- 右侧神通区（SkillIcon 聚焦时）：读树中 TxtSkillTitle（神通）+ TxtSkillTypeTitle（奇术）→ 播报"神通 奇术"
- 奇术按钮本身不触发聚焦事件（游戏限制），用右侧技能区标题替代识别

---

## 附6：UI 数据排查先反编译 DLL 看开发者实现（2026-08-03，重要！）

### 背景
修行页"技能描述"（Y 键朗读）排查耗时 3 小时，所有常规路径全部失败：
- UI 控件树：`BUI_LearnTalent_C.txt` 无描述控件——描述渲染在
  `ListMask_Spell → GSRetainerBox → BI_ScrollBoxNew_C → ContentScroll_Spell` 的
  **原生滚动框层**（GSScrollBox 内容在原生 Slots，C# 桥接完全不可见）
- GameDBRuntime 全家桶：`GetTalentSDesc`（只有 Name）、`GetTalentLevelUpCfg`（纯数值）、
  `GetFUStSkillSDesc/GetFUStPassiveSkillDesc/GetSpellDesc`（null 或无文本字段）
- 本地化 key 试错：`TalentSDesc.{id}.Desc`、`FUStTalentDisplayDesc.{id}.InputDesc` 均解析为空

### 破案：Mono.Cecil 反编译游戏 DLL
游戏 DLL 是 .NET 程序集，**可直接反编译看开发者代码**（C# 文档只是类导航，
没有方法实现）。B1CSharpLoader 自带 Mono.Cecil，写个临时 console 项目即可：
`dotnet new console` + `dotnet add package Mono.Cecil` + 遍历
`csharp/B1CSharpLoader/GameDll/*.dll` 的方法体 IL（找方法调用 + 字符串）。

在 `B1UI_GSE.Script.dll` 的 `VILegacyTalentDesc.OnChangeLegacyTalentID` 看到
**开发者自己的描述显示链路**：

```
BGW_GameDB.GetTalentDisplayDesc(talentId)      → FUStTalentDisplayDesc
BGW_GameDB.GetTalentDisplayCfg(desc, level)    → TalentDisplayCfg（含 EffectDesc）
TalentDisplayCfg.EffectDesc                    → 本地化 key（FUStTalentDisplayDesc.{id}.DisplayCfg__{lv}.EffectDesc）
GSLocalization.ToFText(key)                    → 中文描述
```

### 关键认知（为什么之前全失败）
1. **描述在数据层不在 UI 树**——别在控件树里找文本，先找数据层
2. **查错类了**：`GameDBRuntime` 与 `BGW_GameDB`（都在 b1 命名空间）是**两个类**，
   描述接口在后者（静态类可直接调）
3. **FUStTalentDisplayDesc 只是输入提示**（InputDesc），描述在第二步
   `GetTalentDisplayCfg` 生成的 `TalentDisplayCfg.EffectDesc`
4. 等级参数影响描述模板（DisplayCfg__{lv}），已学等级用
   `GSG.GamePlayer.Actor.FindTalent(talentId).Level`

### 最终实现
`ResolveTalentDescription`：`b1.BGW_GameDB.GetTalentDisplayDesc(id)` →
反射调 `GetTalentDisplayCfg(td, level)` → 反射取含 Desc/Effect 的属性值 →
`B1WidgetResolvers.ResolveFText(key)`（= ToFText）→ 播报。

### 通用流程（重要）
**排查"数据从哪来"的标准路径**：
1. 查 `ue4ss/docs/BUI.WidgetTree/`（控件树，第一优先）
2. 反编译对应 DLL（Mono.Cecil）看相关 UI 类的**方法体 IL**：
   - 找 SetText 调用 → 看数据来源方法链
   - 找 `GetXxxDesc` 静态方法 → 就是数据入口
3. 在 mod 里调该方法 → dump 返回值字段 → 找到文本字段（key）
4. 文本字段是本地化 key 就用 `ToFText()` 解析（mod 内 `B1WidgetResolvers.ResolveFText`）

### 其他反编译发现（备忘）
- `DSLearnTalent`（学习页数据存储）：SpellListDic/TalentListDic/TalentTreeNodeDic 等
- `DSSpellDetail`（详情面板数据存储）：CurSelectedTalent/CurSelectedSpell
- `VISpellDetail` 字段：TxtSpellDesc/TxtSpellNextDesc（富文本）/TxtTreasureDesc 等
- 界面标题文本统一走 `GSB1UIUtil.GetUIWordDescFText`
- 反编译脚本留存：`E:\kaifa\BlackMyth-A11y\tools\cecilprobe\`（dotnet 项目，`dotnet run` 即用，可改 DLL 路径/过滤条件复用）

### 额外教训
- **编辑中文源码务必用 edit 工具**；PowerShell `Set-Content` 会按 GBK 重写破坏
  UTF-8 中文（本次损坏 SceneMonitor.Polling.cs，靠 `git checkout` 恢复后重做）

---

## 附7：全局按键注册必须带页面守卫（2026-08-04，Y 键泄漏 bug）

### 背景
背包物品描述功能把 Y 键全局注册（`Utils.RegisterGamePadBind(GamePadButton.Y, ...)`），
没有页面守卫。玩家退出背包回到战斗后按 Y（棍花），mod 照常触发回调，
BagItemTracker 状态已清空 → 误播"当前没有物品描述"。

### 规则
**凡"借用的按键"（功能键之外的游戏键）必须带页面守卫**：
- 判定：仅目标页面打开（`GameState.IsPageOpen((int)EnPageID.Xxx)`）才响应，否则静默 return
- 加载器手柄绑定不拦截按键（监听式，Y 键棍花照常使出）——所以 mod 侧必须自己判断"这个键此刻是否属于我"

---

## 附8：属性语义不能靠名字猜，探针 diff 实测才是王道（2026-08-04，棍势锁定）

### 背景
`EBGUAttrFloat.B1Stun(156)` 名字像"棍势"（Stun=眩晕），实读实播发现玩家怎么打都不变
——那是眩晕值。真正的棍势是 `Pevalue(191)`（0-100 百分比），探针实测才锁定。

### 方法论（重要）
**快速涨落的属性（蓄力/资源条）不能用一次性快照对比**（可能错过涨落过程），
要用**连续采样 diff**：
1. 后台线程每 100ms `FThreading.RunOnGameThread(采样)` 玩家 `BUC_AttrContainer.FloatAttrs`
2. 与上次快照 diff，变化打印 `[索引] 旧值->新值`（索引 = EBGUAttrFloat 数值）
3. 用户做目标动作（如蓄力重击"快速涨满再清空"）全程记录
4. 涨落的索引即目标属性

本次实测：蓄力时 `[191] 56→100`（涨满一段=100%），释放 `[191] 100→0`（清空），完美锁定。
**该探针已固化为 Ctrl+D3（DebugCommands.ToggleAttrProbe），可复用。**

### 相关教训
- UI HUD 绑定的数据（如玩家血条第三根条 StBar 绑什么属性）在**蓝图资产**里，
  C# 反编译（VIMPlayerBar/BI_PlayerBarCS/DSPlayerBar/DSAttrProgBar 链）看不到绑定值
  → 别死磕反编译，游戏内探针最快
- 黑神话 HUD 三根条 = HpProgBar/MpProgBar/StProgBar（DSPlayerBar 字段），
  属性对在蓝图里设置；St=棍势，对应 Pevalue/PevalueMax

---

## 附9：事件"签名正确"不代表"会触发"——必须游戏内实测（2026-08-04，伤害播报信号选型）

### 背景
双方伤害播报第一版选了 `Evt_BBC_OnMonsterBeHurted(Dmg,isCrit,isDOT)` /
`Evt_BBC_OnPlayerBeHurted(int)`——反编译签名完美（带伤害值+暴击标志）。
实测打架：**两个事件在客户端完全没触发**（日志无记录）。
`Evt_BGW_BeHurt(被击者,攻击者,float伤害)` 一个事件反而双向全包。

### 规则
- **事件存在 ≠ 客户端触发**：BBC（Battle Behavior Card）类事件可能是服务器/逻辑层专用
- 订阅后**必须实测确认触发**，再决定主路/降级
- 本次降级方案（同订正）：主路 = `Evt_BGW_BeHurt`，过滤规则：
  被击者=玩家 → 受击；攻击者=玩家 → 打怪；dmg≤0（格挡/无伤）跳过
- 实测数据：棍花 4+4+4 → 合并播"命中12"，重击 165、受击 55/39 均正常

### 高频伤害播报必须合并窗口
- 棍花/多段攻击 3-5 段/秒，逐段 interrupt 会让 NVDA 连续打断卡顿
- 方案：**直接伤害 250ms 累计窗口**（interrupt 一次播总数）+ **DOT 1s 累计**（interrupt:false 排队）
- 250ms 内人耳分辨不出逐段，损失可忽略

---

## 附10：页面残留导致按键静默——守卫拒绝时必须打原因日志（2026-08-04，X 键失灵）

### 背景
X 键查询一度"失灵"：日志发现传送后 `MapTips(32)`（地图提示页）残留打开，
它在输入型页面黑名单里 → `inputBlocked` 恒真 → X 键静默（无任何输出）。
设计上"输入型页面打开时不响应"是对的，但**静默失败让用户无法定位**。

### 规则
- **按键守卫拒绝时必须打原因日志**（导航菜单/输入型页面/交互守卫分别打），
  否则"没反应"分不清是 bug 还是守卫
- MapTips 这类短时提示页残留会自动被 PollUiPages（PageGraphRawIsUiPageShowIng）清理，
  传送后 X 键自动恢复；若再遇残留可考虑将 MapTips 移出黑名单

### 附：Y 键守卫白名单漏页面（同批修复）
修行页（TalentMain）选中天赋后进入**学习页**（LearnTalent, ID=30）——
Y 键守卫白名单只写了 BagMain/EquipMain/TalentMain，漏了子页面 → 学习页按 Y 全透传。
**守卫白名单必须覆盖所有子页面/关联页面**（PageCache 的 PageIds 表是页面清单参考）。
- 恢复被破坏的文件：`git checkout -- <file>` 先看 `git status` 确认是本次会话改动

---

## 附11：列表条目不读——先分清"事件没触发"还是"提取失败"（2026-08-07，披挂二级替换页）

### 背景
披挂主页面（`BI_EquipItem_Slot_C` 槽位）上下左右朗读正常；
选中一个装备点进去的**二级替换页**（列出所有拥有的同类装备，如所有衣服）格子不读物品。

### 排查第一步：诊断日志确认事件链路
UIFocusBuffer 早有诊断日志（`[UI.Focus] 诊断: {className}#{gsid} text='{text}'`）：
```
[UI.Focus] 诊断: BI_EquipItem_C#5106 text='装备 (空)' bagEat=False
```
→ **焦点事件正常触发**，类名是 `BI_EquipItem_C`（VIBagItem 系）——问题是**提取器返回错误文本**，
不是"格子不聚焦"。方向立刻从"怎么触发事件"转到"怎么提取名字"。

### 旧兜底链路为什么全是死路（逐一反编译验证）
| 兜底方案 | 结果 | 原因 |
|---|---|---|
| `GetItemId()` 反射 | ❌ 永远 0 | 该方法在 managed 类 `VIItemEntry` 上，UE 控件包装类没有 |
| `GetDataHelper()` | ❌ 永远 0 | 反编译证实返回 `UIDataHelper`（按钮状态配置表），无 ItemId |
| `BindOnListItemObjectSetEvent` 订阅 | ❌ 不可靠 | static 标志**只订阅第一个格子**；全局缓存陈旧，滚动后张冠李戴 |

### 正解：复用行囊已验证链路 CurEntryItemObj → DataStore
行囊页（`BI_InventoryItem_C`）早有成功先例（附3）：条目控件 → `CurEntryItemObj`
（UserObjectListEntryParams）→ `DataStore` → ID → 表名。二级替换页是同一机制。

反编译确认数据源结构（`UIEquipMain.ItemPanel = VIItemPanel<DSBagItem, DSEquipSlot>`，
`VIItemPanel` 用 `GSObjPool<UserObjectListEntryParams>` 包装条目数据）：
- `DSEquipSlot.EquipSlot(DSRoleEquip).EquipId` → 装备表 `GetEquipDesc`
- 兼容分派：`DSRoleItem.ItemId` / `DSShortcutItem.ItemId` / `DSAccessoryProp.Id` /
  `DSRoleEquip.EquipId` / `DSRoleSoulSkill.SoulSkillId`

### 最终实现
- `BagItemTracker.TryGetEntryDataStore(w)` — 读 CurEntryItemObj.DataStore（反射，任意条目类通用）
- `BagItemTracker.TryGetIdFromDataStore(ds)` — 按运行时类型名分派解析 ID
- `B1WidgetExtractors.Extract_EquipItem` — 二级条目走该链路，删除失效的 Bind 订阅机制
- `UIScreenTextProvider.Extract` — 通用兜底同步升级（谢礼/商店等同类列表自动覆盖）

### 规则
1. **先确认"事件是否触发"，再谈提取逻辑**。诊断日志 + 正确文本兜底（"装备 (空)"会掩盖
   "提取失败"和"真空格"的区别，务必打日志确认）
2. **复用已验证的数据链路，别发明新机制**：行囊的成功先例（CurEntryItemObj）应直接推广，
   而不是另起 GetDataHelper / 事件订阅等新路径
3. **static 单次订阅 + 全局缓存是毒药**：列表条目是复用的，绑定/缓存必须与条目一一对应，
   否则滚动后必然陈旧
4. 反编译看的是 managed 类结构；**"方法在 managed 类上"不等于"UE 控件包装类也有"**，
   USharp 包装类只暴露原生字段/函数——反射前先确认目标类

### 相关文件
- `csharp/WkAccess/BM/UI/BagItemTracker.cs` — TryGetEntryDataStore / TryGetIdFromDataStore
- `csharp/WkAccess/BM/UI/B1WidgetExtractors.cs` — Extract_EquipItem 二级条目解析
- `csharp/WkAccess/A11y/UI/UIScreenTextProvider.cs` — 通用列表条目兜底

---

## 附12：新菜单页漏进输入守卫黑名单——光标键变成"扫怪键"（2026-09-20，土地庙复战/连战）

### 背景
打完一轮后土地庙出现挑战菜单：**复战**（`UIBossReChallengeMain`，ID=90）与**连战**
（`UIBossIterationsMain`，ID=91）。挑对手时光标键（方向键）会触发 mod 的扫怪/扫建筑播报
——因为这两个页面从未进 `EnvironmentScanSpeaker.BlockingPages`。

日志一眼定位（`WkAccess.log`）：
```
11:38:34.760 未知页面激活: BossReChallengeMain (ID=90) ← 新弹窗候选
11:38:43.649 未知页面激活: BossIterationsMain  (ID=91) ← 新弹窗候选
```
"未知页面激活"= 不在 `_knownPages` → 也必然不在任何守卫名单里。中文名早在
`EnumLocale.cs` 就有（`BossReChallengeMain => "Boss复战"` / `BossIterationsMain => "Boss连战"`），
缺的只是"登记"这一步。

### 规则
1. **看到 `未知页面激活` 且新页面吃方向键，第一件事就是查 `BlockingPages`**——否则光标键
   会穿透到游戏玩法层触发扫怪（同款已踩：申猴菜单/铸造/种植/炼精/根器）。
2. **一页一查，别整族照抄**：BossRush 族 6 个页面里必须区别对待——
   黑名单加 90/91 + 92 结算（`FuncSelectMenuHelper` 菜单）+ 94 连战奖励（`VIBossRushAward`）；
   **93 `BossRushTime` 绝不能加**（只有 `BossRushData`/`TimeData`/`AnimTimeOutWarning`，
   是战斗中全程可见的计时 HUD，加了打架时下键扫怪就废了）；95 `BossRushStartFight`
   （只有 `IsNeedResumePause` 一个布尔，疑为开战/恢复暂停过渡页）先不加，实测有干扰再说。
3. **登记页面的两个地方一起改**：`EnvironmentScanSpeaker.BlockingPages`（真正挡按键/扫描）
   + `SceneMonitor._knownPages`（只是日志，不再打"未知页面"）——只改前者，日志会一直报未知页。

### 相关文件
- `csharp/WkAccess/A11yMod/EnvironmentScanSpeaker.cs` — BlockingPages / IsInputPageBlocked
- `csharp/WkAccess/BM/SceneMonitor.cs` — _knownPages

---

## 附13：挑战菜单"点进去没动静"——轮询能出声，但跟手度差，一律改回焦点驱动（2026-09-20 同日，复战难度/连战禁制）

### 背景与弯路
附12 把按键守卫修好后，用户实测：对手名能读（焦点链路），**按 A 进难度/禁制一声不响**。
当时的判断是"页面级文本控件不在焦点条目上，焦点链路提取不到"，于是新写了
`ChallengeMenuAnnouncer`：200ms 定时器轮询页面字段（`RichTxtNameDifficulty` / `TxtDifficultyDesc` /
`TxtDebuffDescTitle`…）做差分朗读。禁制确实读出来了，但用户当场否决这条路：
**"轮询的焦点不是游戏自己的，跟手度总会差很多，而且很容易出 bug"**（商店页已有先例）。
日志也印证：差分朗读与光标错位（同一句连报两遍、条目名被轮询重复念「广智。广智」）。

### 真正的数据在哪（ILSpy 实锤）
| 页面 | 焦点条目（实例名/类名） | 文本真正所在 |
|---|---|---|
| 复战 难度 | `BI_Difficulty_{id}` / `BI_BossRush_LevelBtn_{1,2,3}_C` | 难度名/说明**全在文案表**：`for (i=1; i&lt;4; i++) DifficultyDataList.Add(new DSLongPressBtnV2(i, UIWord(2247+i-1)))`，说明 = 条目 `TxtDifficultyDesc` = `UIWord(2317+id-1)`；`MarkerDefeated` 可见 = 该难度已通关；id 来自条目名后缀或数据层 `MainData.ReChallengeLevel` |
| 连战 禁制 | `BI_BossRush_DebuffBtn_{id}` / `BI_BossRush_DebuffBtn_C` | 条目内只有点数 `TxtDebuffLevel`；名字/说明要走 `GameDBRuntime.GetBossRushDebuffDesc(id)`（`DebuffName`/`DebuffScore`/`DebuffDesc`，id 就是条目名后缀）；已挂/未挂 = 按钮状态（`UpdateSelected`：选中 `Normal`，未选 `Lock`） |

关键点：这两个页面的"点进去之后的文字"是**游戏在聚焦回调里同步写出来的**
（`vIBossReChallengeDifficultyItem.GetBUIButton().OnGSButtonFocused += DifficultyData.UpdateDifficulty(id)`；
`VIBossIterationsDebuffItem.OnGSButtonFocused += SetFocusDebuffId`），而
`BUI_Button.OnAddedToFocusPath_Implementation` 内部先 `SetFocusOn()`（触发 `OnGSButtonFocused`）
才返回 —— 所以 **Harmony postfix 里读到的就是终值**，根本不需要等、不需要轮询。

### 落地
- `B1WidgetExtractors` 新增焦点提取器：`BI_BossRush_LevelBtn`（难度名 + 说明 + 已通关 + 「长按开启挑战」）、
  `BI_BossRush_DebuffBtn`（禁制：名字，点数。说明。已挂/未挂）。
- 条目定位用 `FindNamedItem`：从焦点控件**沿父链找名字形如 `前缀{id}` 的条目**（`BI_Difficulty_{id}` /
  `BI_BossRush_DebuffBtn_{id}`），再读该条目的子控件——不猜层级（条目根=焦点控件或它的祖先都能命中），
  也不会误读同级其它条目。
- `ChallengeMenuAnnouncer` 整个删除，`SceneMonitor` 的 Start/Stop/NotifyPageActivated/Poll 四处接线一并撤掉。

### 规则
1. **UI 文本优先焦点驱动**：焦点事件是游戏自己发的，时序、去重、跟手都对；轮询只是"没辙时的兜底"
   （`PopupSpeaker` 那种瞬态弹窗才值得轮询）。要写轮询前先反编译看清楚数据是谁、什么时候写的。
2. **先看 `GetBUIButton().OnGSButtonFocused` 都干了什么**：它写出来的字段/控件，焦点回调里已经是新值。
3. **文案表可以直接用**：`GSB1UIUtil.GetUIWordDescFText((EUIWordID)(基准 + 序号 - 1))` —— 游戏自己的
   UI 文案表，`EUIWordID` 的枚举值可用 `tools/cecilprobe` 从 `BtlSvr.Main.dll` 里 dump
   （例：`BOSS_RECHALLENGE_DIFFICULTY_1=2247`、`BOSS_RECHALLENGE_DIFFICULTY_DESC_1=2317`）。
4. **数据层字段有两种，别只认 BI 属性**：`GSUIBiProp<T>` 要 `BiPropValue` 解包，但同一份数据里
   混着**普通字段**（`EReChallengeLevel ReChallengeLevel` / `ECooperativeStatus AssociationState`）。
   用 `BiPropValue(FieldValue(...))` 读普通字段**恒 null**——本次难度名读不出来就是这么栽的
   （`ReflectCache.BiPropValue(raw) ?? raw` 才通吃）。读不到值先怀疑这里，别急着加探针。
5. **文案表通常比控件稳**：屏幕上那两个字（难度名）可能是美术字/富文本/绑定文本，控件名猜不准；
   但游戏自己就是拿 `UIWord(xxx)` 填进去的，直接读同一张表 = 与屏幕同源，还免了控件名依赖。

### 相关文件
- `csharp/WkAccess/BM/UI/B1WidgetExtractors.cs` — Extract_BossRushLevelBtn / Extract_BossRushDebuffBtn / FindNamedItem
- `csharp/WkAccess/BM/SceneMonitor.cs`、`BM/SceneMonitor.Polling.cs` — 撤掉挑战菜单轮询接线

## 附14：连战禁制（2026-09-20）——文本在页面上、勾选态要挂游戏的数据回调

### 现象与数据（全部反编译实锤）
- 焦点条目类是 `BI_BossRush_DebuffBtn_C`，条目里唯一的文本是 `TxtDebuffLevel`（点数）——
  **它不在 `FindAnyText` 的控件名清单里**，所以通用兜底读出空字符串 → 光标移上去一声不响。
- 禁制名/说明不在条目上，游戏写在**页面**控件：`UIBossIterationsMain.OnChangeFocusDebuffId`
  → `TxtDebuffDescTitle = DebuffName`、`TxtDifficultyDesc = DebuffDesc`
  （`GameDBRuntime.GetBossRushDebuffDesc(NewValue)`）；触发链
  `OnGSButtonFocused → GenABossIterationsMain.SetFocusDebuffId(Desc.Id)`，
  第三参 `Reason` 默认值是 **UiClick 不是 UiInit**，所以焦点回调里这两个字段已经是当前项的值。
  （旧轮询日志里读到的「打斗中，携带的丹药均无法取用。只当温汤」正是这两个字段拼出来的。）
- 勾选态：`VIBossIterationsDebuffItem.UpdateSelected(bool)` → `SwitchButtonStat(选中?Normal:Lock)`；
  权威来源是页面 `CrossData.BossIterationsDebuffList`（`GSUIBiList<int>`，`ValueList`/`Contains`）。
- 勾选/取消是**原地按键**，没有焦点事件：`OnGSButtonActived`/`OnGSButtonLockActived`
  → `CrossData.UpdateBossIterationsDebuffList(ChangeReason.UiClick, Desc.Id)`
  → `GSUIBiList.OnAdd/OnRemove` → 页面私有方法 `OnAddDebuffList`/`OnRemoveDebuffList`。

### 落地
- 聚焦播报（`Extract_BossRushDebuffBtn`）：先拿**精确 id**，再**查数据表**出名字/说明/点数，
  页面文本只当兜底：
  1. id：页面 `DebuffItemDic`（`Dictionary<int,VIBossIterationsDebuffItem>`，key 就是游戏用的
     `Desc.Id`）里反查"按钮就是这个焦点控件"的那一条（比控件 GSID）；拿不到才退回控件实例名后缀
     → 数据层 `MainData.FocusDebuffId`。
  2. 名字/说明：`GameDBRuntime.GetBossRushDebuffDesc(id)` 的 `DebuffName`/`DebuffDesc` ——
     **这两个字段是本地化 key**（`BossRushDebuffDesc.3.DebuffName`），必须走 `ResolveLocKey`
     （= `ToFText()`，只在"看着像 key"时解析）才是中文；解析不出来才退回页面控件文本。
  3. 点数：表的 `DebuffScore`；取不到才读条目自带的 `TxtDebuffLevel`（深查找
     `WidgetTreeDumper.FindChildByName`，浅查找挖不到）。
  4. 选中态：`CrossData.BossIterationsDebuffList.ValueList.Contains(id)`，兜底按钮
     `GSButtonStat`（`Normal`=选中、`Lock`=未选中）。末尾念「已选中/未选中」。
- 勾选播报用 Harmony postfix 挂 `OnAddDebuffList`/`OnRemoveDebuffList`，只放行
  `Reason == ChangeReason.UiClick`（页面初始化回填走 UiInit，放行会进页面刷一串）。

### 规则
6. **"晚一拍"是这个页面的坑（2026-09-20 实测踩过）**：`FocusDebuffId`（数据层）和
   `TxtDebuffDescTitle`/`TxtDifficultyDesc`（页面控件）都是游戏**通过 `GFlux` 派发**写的，
   比"焦点事件到我手上"可能晚一拍。当时以页面文本为首选，结果 a→b→a 每次念的都是**上一个**禁制，
   按 A（走表、id 精确）又念对了 → 用户听到"按下的和播报的不是同一个"。**结论：焦点播报优先用
   与控件直接绑定的数据**（条目字典反查 id + 数据表），不要优先读"会被异步派发刷新"的字段/控件。
7. **表字段常常是本地化 key，不是文本**：`DebuffName`/`DebuffDesc` 直读会念出
   `BossRushDebuffDesc.3.DebuffName`。统一走 `B1WidgetResolvers.ResolveLocKey`（像 key 才 `ToFText`，
   已是中文原样返回——对中文再解析有风险，不在表里的 key 会解析成空）。
8. **原地按键类操作，挂游戏自己的数据回调**：`GSUIBiList.OnAdd/OnRemove`、`GenA*.Set*` 这些
   数据层事件就是"用户干了什么"的权威信号，比焦点事件全、比轮询准；记得过滤 `UiInit`（初始化回填）。
9. **别只认 `GetStackTopUIPage`**：页面对象用 `GetAllShowingPage()` 按类型名找，栈顶兜底——
   子面板/弹窗压在上面时栈顶未必是目标页。`GetFName()`（实例名）和 `GetClass().GetName()`（类名）
   在日志里都要打出来，前者是 `BI_BossRush_DebuffBtn_{id}`、后者是 `BI_BossRush_DebuffBtn_C`。
10. **排查这类"串台"最省事的办法**：在提取器里临时打一条把**所有候选来源**都列出来的探针
   （控件实例名 / 各自算出的 id / 页面文本 / 表里那一行的值 / 最终念的文本），一条日志就能看出
   是哪一路错了（本次就是靠"按 A 的日志 id=6 → 表名剖腹还平"和"页面文本永远差一个"定位的）。
   定位完立刻删掉（用户明确要求不留探针）。

### 相关文件（附14）
- `csharp/WkAccess/BM/UI/BossIterationsDebuffAnnouncer.cs` — 勾选/取消播报
- `csharp/WkAccess/A11yMod/Patches/BossIterationsDebuffSelect.cs` — 挂 OnAdd/OnRemoveDebuffList

## 附15：影神图 Y 键读故事（2026-09-20）——反编译定链路 + 掏表全量核对

### 现象
- 影神图里光标移条目能念出名字（条目控件自带的 `TxtName` 被通用兜底捞到），
  但**详情面板的描述念不出来**（面板正文是 `URichTextBlock`，不在提取器覆盖范围）。
- 页面本身没适配过：日志里一直是 `🔔 未知页面激活: CollectionMain (ID=52) ← 新弹窗候选`。

### 数据链路（全部反编译实锤）
- 页面：`EnPageID.CollectionMain`（**52**，枚举顺序数出来的）/ C# 类 `UICollectionMain` /
  UE 类 `BUI_CollectionMain_C`。**它不是「游记」(TravelNotesMain=55) 的子页，是并列的角色子页**
  （`UICollectionMain : UIRolePage`），只是入口在游记里。大类页签（小妖/头目/妖王/人物）来自
  `DSCollectionMain.InitAccordionData()` 依次 `AddFirItemList(Minion/Elite/Boss/Npc)`，
  标题文案 = `GSB1UIUtil.GetUIWordDescFText((EUIWordID)(1155 + MonsterType))`
  （`ResB1.MonsterType`: Boss=0/Minion=1/Elite=2/Npc=3）。
- 当前卡片 ID：`GSG.DStoreSvc.GetDSCollectionComm().FocusUnitId`
  —— 由 `UICollectionMain.OnSecContentInit` 里 `BUI_Button.OnGSButtonFocused` 回调
  `GenACollectionComm.SetFocusUnitId(item.UnitId)` 写入（`UICollectionMain.cs:796-809`），
  **与焦点播报同源同帧**（不是 GFlux 异步派发，不存在附14 那种"晚一拍"）；
  切大类页签 `OnFirClassBtnActived` 会先置 **-1**。
- 卡片数据：`b1.GameDBRuntime.GetCardDesc(int)` → `ResB1.CardDesc.UnitName/UnitPoetry/StoryBrief/CardStory[]`
  （还有现成便利方法 `GetCardStory(cardId, ECollectionStage)`）。
- 解锁进度：`GSG.GamePlayer.PlayerUtil.FindMonsterCollectionDS(id).StoryStatus.CollectionStage`
  （`CommB1.DSMonsterCollection` → `CommB1.DSCardStoryStatus`，`ECollectionStage` 在 `GSE.ProtobufDB.dll`，
  项目已引用）。游戏自己的判据：`CheckHasStory` 为真但 `FinalStage == FirstSight(0)` 时，
  名字/诗**全部显示成「？？？」**、故事块 `IsLock=true`；`>= Story1(1)` 才显示真名与正文
  （`UICollectionMain.UpdateDetail` / `UpdateStoryStat`）。
- 表数据（`PakNav --dump "PBTable/Runtime/CardDesc" <dir> data` 掏出 `.data` 后手工解 protobuf，
  **203 张卡全量核对**）：每张卡**只有一段 `CardStory`（stage=Story1）**，`UnitStory` 是完整故事正文；
  `StoryBrief` 是正文开头 + 「……」的预览（游戏详情面板显示的就是它，别念两遍）。
  字段值是**字面中文**（不是本地化 key）——附14 的"表字段都是 key"在这里不成立，
  所以统一走 `ResolveLocKey`（像 key 才 `ToFText`，中文原样返回）才两边都安全。

### 落地
- 新 `BM/UI/CollectionAnnouncer.cs`：`GetCurrentDescription()` = 「名字。诗：…。故事：…」，
  故事按 `CollectionStage ∈ [1, 已解锁阶段]` 挑（表里只有 Story1 一段，但判据跟游戏一致）；
  `UnlockedStage < 1` 时只念「该条目尚未誊录，暂时没有故事」——**不念表里的真名，防剧透**。
- `KeyBindings.SpeakCurrentItemDescription`：`GameState.IsPageOpen(CollectionMain)` 分支放在**最前**，
  免得被申猴/背包等分支抢走 Y 键；读不到时报「当前没有可读的影神图条目」。
- 页面登记：`SceneMonitor._knownPages` 加 52（不再打"未知页面"）；
  `EnvironmentScanSpeaker.BlockingPages` 加 52（这页方向键移条目，不挡会触发扫怪/扫建筑）。
  **页面判断不走"打开状态"**：Y 键用 `CollectionAnnouncer.IsCurrentPage()`——事件状态或按下那一刻
  按类型实时查 `UIMgr`，两路都是读状态，不依赖 `SceneMonitor.Polling` 那个 2 秒后备定时器
  （热重载后 Evt_UIActived 不会补发，靠定时器补状态等于把 Y 键拴在轮询上）。

### 规则
11. **页面 ID 是可以数出来的**：`EnPageID` 是无显式赋值的顺序枚举，反编译后按行数即得
   （`CollectionMain=52`、`ChapterAward=53`、`TravelNotesMain=55`）；UE 类名有现成换算约定
   `UIXxx → BUI_Xxx_C`（`SceneMonitor.Polling.cs:288` 就是这么推的，与 DLL 里的字符串对得上）。
12. **"当前项"优先找游戏自己写的那个数据**：这类列表页普遍是
   条目 `OnGSButtonFocused` 回调里 `GenA*.SetFocusUnitId(...)`——用它能拿到**权威 id**，
    再去查表；不要去读会被动画/异步刷新的面板控件文本。**记得处理切页签置 -1 的中间态**
    （Y 键兜底读页面 `DataStore.UnitId`）。
13. **写播报前先把整张表掏出来核对**（`.data` 就在 paks 里，PakNav `--dump` 一把出）：
    本次靠全量解析才发现"每张卡只有一段故事""StoryBrief 只是预览""字段是字面中文"，
    否则会写出"念两遍故事"或"对着 key 念英文"的代码。**"表字段是本地化 key"不是普适规律**。
14. **未解锁内容不要剧透**：判据要用游戏自己的（`CollectionStage`），锁着就只报"未誊录"，
    连表里的真名都不能念——游戏在这时才把名字显示成「？？？」。
15. **页面判断别挂在"打开状态"上**：`GameState.IsPageOpen` 依赖 `Evt_UIActived`，热重载后不会补发；
    而仓库里补状态的是 `SceneMonitor.Polling` 的 2 秒后备定时器——**按需按键的功能绝不能靠它**
    （用户明确反对轮询）。做法：事件状态 + 按下那一刻 `GSG.UIMgr` 按类型实时查（`IsActiveShowing()`
    确认页面自己说在显示），两路都是读状态，零定时器。参考 `ChapterAwardAnnouncer.IsCurrentPage`。

### 相关文件（附15）
- `csharp/WkAccess/BM/UI/CollectionAnnouncer.cs` — 影神图 Y 键详情（名字/诗/故事）
- `csharp/WkAccess/A11yMod/KeyBindings.cs` — Y 键分支（放最前）
- `csharp/WkAccess/BM/UI/B1WidgetExtractors.cs` — `CollectionPageUnitId()` 兜底取卡片 ID
- `csharp/WkAccess/BM/UI/B1PageCache.cs` / `BM/SceneMonitor.cs` / `A11yMod/EnvironmentScanSpeaker.cs` — 页面登记
