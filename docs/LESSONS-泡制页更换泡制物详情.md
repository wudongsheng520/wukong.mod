# 开发经验教训：泡制页"更换泡制物"子视图详情读不到（控件树 vs 视图实例）

> 记录于 2026-08-14。本文档记录申猴 NPC 泡制页（`UISoakingMain`）"更换泡制物"子视图
> 按 Y 键读详情时，详情文本三种控件树路径都够不到的排查全过程与根因，供后续同类
> "二级视图详情"开发参考（避免重蹈覆辙）。

## 一、问题背景

泡制页主页上方格子=选酒、下方格子=选泡制物；点进格子进入**更换子视图**（同一页面类
`UISoakingMain`，靠 `DataStore.ShowType`（`ESoakingShowType`）切换：MainPage=0 /
MatConfig=1 更换泡制物 / WineConfig=2 更换酒类）。

需求：子视图格子聚焦读名字 + Y 键读当前选中项完整详情。

- 主页、更换酒类（WineConfig）子视图均正常（酒详情 `BI_WineDetail` 面板在页面根树内）。
- **更换泡制物（MatConfig）子视图按 Y，读出来的是页面杂项文本**：

```
实际输出：泡酒物。选择泡酒物。更换仙酿。放入泡酒物
期望输出：胆中珠。良品。饮酒后一定时间内，少许增加毒伤耐性
```

## 二、失败的读取路径（三种都够不到）

| 路径 | 结果 | 原因 |
|---|---|---|
| 页面根树 DFS 找 `BI_WineMatDetail`/`BI_WineMatSlotDetail` 面板读 `TxtName/TxtTier/TxtEffectDesc` | 只读到"胆中珠"（TxtName），TxtTier/TxtEffectDesc 全空 | 命中的是主页槽详情 `BI_WineMatSlotDetail`（显示已装备材料名+槽位标签"泡酒物"），配置视图的真详情面板不在根树可达范围 |
| 读页面实例字段 `BIWineMatDetail`（UUserWidget）→ `GetWidgetTreeRoot()` 收集文本 | 空 | `GetWidgetTreeRoot` 拿不到根（该面板是 Blueprint 控件实例，WidgetTree 根不可达） |
| 读 `PanelDic[MatConfig]` 可见面板整树文本 | 读出一堆页面标签/提示，反而没有"胆中珠" | `PanelDic[1]` = `ConfigCon`（配置**容器**），整树收集只拿到页面 chrome；TileView 动态条目不在树里 |

## 三、根因（反编译 `B1UI_GSE.Script.dll` 实锤）

**详情不在页面根树 / PanelDic 面板树里，而是页面实例字段 `UISoakingMain.MatDetail`，
它是一个 `VIMatDetail` 视图对象（`GSUIView`，不是 `UUserWidget`）。**

关键 IL 证据（`UISoakingMain.OnUIPageConstructImpl`）：

```text
this.MatDetail      = new VIMatDetail(this.BIWineMatDetail,  this.DataStore.MatDetail)      // 直接 new，非蓝图子类
this.MatSlotDetail  = new VIMatDetail(this.BIWineMatSlotDetail, this.DataStore.MatSlotDetail)
this.WineDetail     = new VIWineDetail(this.BIWineDetail, this.DataStore.WineDetail)
PanelDic[0] = "MainCon"   PanelDic[1] = PanelDic[2] = "ConfigCon"
```

`VIMatDetail` 的绑定控件字段是 `private` 的 `TxtName(URichTextBlock) / TxtTier(UTextBlock) /
TxtEffectDesc(URichTextBlock)`，由 `VIMatDetail.OnChangeItemId` 在 `ItemId` 变化时直接 SetText：

```text
itemDesc = GameDBRuntime.GetItemDesc(NewValue)
TxtName.SetText(GSLocalization.ToFText(itemDesc.Name))
TxtTier.SetText(GSB1UIUtil.GetUIWordDescFText(505 + itemDesc.Quality))   // ← "良品" 的数据来源
TxtEffectDesc.SetText(GSLocalization.ToFTextFillPre(itemDesc.EffectDesc, ["ItemDetail_Desc"]))
```

而 `UISoakingMain.OnChangActiveItem` 在 MatConfig（ShowType==1）时执行
`MatDetail.SetItemId(选中项.Item.ItemId)` —— **所以 `DataStore.MatDetail.ItemId`
就是当前选中材料的 ID**（`ReadMatItemId` 读它本来是对的，只是旧代码在 `parts.Count==0`
时才走数据兜底，而 `ReadPanelDicTexts` 已经返回 4 条页面杂项文本，兜底永远不触发）。

## 四、成功方案（两级读取）

1. **主路 —— 直接读视图绑定字段**：反射取 `top.MatDetail`（VIMatDetail）→ 读
   `TxtName/TxtTier/TxtEffectDesc`（`BindingFlags.Public|NonPublic|Instance`）。
2. **兜底 —— 数据层完全绕开控件**：`DataStore.MatDetail.ItemId` → `GetItemDesc(itemId)`
   → `Name`（名）+ `Quality`（品质，枚举→中文）+ `EffectDesc`（描述）。

实现见 `csharp/WkAccess/BM/UI/NpcInteractAnnouncer.cs`：
`ReadMatDetailViewTexts` / `ReadViewFieldText` / `ReadMatDetailFromData` / `ResolveItemTier`。

## 五、关键结构备忘（反编译 v1.0.21.23831）

```text
UISoakingMain (B1UI.GSUI : GSUIPage)：
  SoakingDStore: DSSoaking
  DataStore: DSSoakingMain
  TxtDesc: UTextBlock                       ← 申猴台词"身内有丹药，外边采取枉徒劳。"
  BIWineDescItem / BIMaterialListItem / BIWineDetail / BIWineMatDetail /
  BIWineMatSlotDetail / BIItemStory / BIEffectDesc / BIWineItem: UUserWidget   ← 蓝图控件实例
  PanelDic: Dictionary<ESoakingShowType, UWidget>   ← 0=MainCon, 1/2=ConfigCon
  BITileView: GSTileView
  WineDesc: VIMaterialDesc<DSRoleWine>
  MaterialDescList: List<VIMaterialDesc<DSUniqueItem<DSRoleItem>>>
  ItemPanel: VIItemPanel<DSBagItem, DSUniqueItem<DSRoleItem>>
  WineDetail: VIWineDetail
  MatDetail: VIMatDetail                     ← 配置视图材料详情（要读它！）
  MatSlotDetail: VIMatDetail                 ← 主页槽详情（只显示名字+槽位标签）
  SecTabList / ActiveDetailId

DSSoakingMain : GSDStore：
  ShowType: GSUIBiProp<ESoakingShowType>
  WineDetail: DSWineDetail / MatDetail: DSMatDetail / MatSlotDetail: DSMatDetail
  ItemPanelDS: DSItemPanel<DSBagItem, DSUniqueItem<DSRoleItem>>
  SoakingDStore: DSSoaking

DSMatDetail : DSDetailBase：
  自身仅 SoakingDStore: DSSoaking（protected）
  OnChangeRealItem(DSUniqueItem<DSRoleItem>)   ← 详情随列表选中项联动

DSDetailBase : BindDStore：
  ItemId: GSUIBiProp<Int32>   ← 当前详情项的物品 ID（权威数据源）
  Uid: GSUIBiProp<UInt64>

VIMatDetail : GSUIView（注意：不是 UUserWidget）：
  DataStore: DSMatDetail
  TxtName: URichTextBlock / TxtTier: UTextBlock / TxtEffectDesc: URichTextBlock  （全 private）
  ImgMarker / MarkerCon

DSUniqueItem<T>：Uid: UInt64 / Item: T（列表条目包装，真实数据在 Item 里）
DSItemPanel<DT,ET>：ActiveItem: GSUIBiProp<DT> / InnerActiveItem / ItemEntryList: List<ET>

ResB1.ItemDesc（Protobuf.RunTime.dll，GetItemDesc 返回类型）：
  Name / Quality(ItemQuality) / EffectDesc / BriefDesc / Desc / carryMax_ ...
ResB1.ItemQuality 枚举：Init=0 / Grey=1 凡品 / Green=2 良品 / Blue=3 上品 /
  Purple=4 特品 / Orange=5 仙品 / Red=6 神珍
```

## 六、通用教训（重要）

1. **UI 三层要分清，别混用**：
   - `UUserWidget`（蓝图控件实例）→ 有 WidgetTree，读树用 `GetWidgetTreeRoot`/`FindChildBy*`
   - `GSUIView`（VI* 视图逻辑对象）→ **没有 WidgetTree**，详情文本挂在它的
     `private` 绑定字段（TxtName/TxtTier/TxtEffectDesc 等），反射直接读字段
   - `GSDStore`（DS* 数据存储）→ 数据源头（ItemId/Uid/ShowType 等 `GSUIBiProp`）
   三者通过"DataStore 绑定"联动：数据变化 → 视图 `OnChangeXxx` → SetText。
2. **详情文本优先读"视图绑定字段"，其次"数据层"，最后才控件树**。本次酒页（WineConfig）
   走树能通纯属巧合（`BI_WineDetail` 恰好挂在根树内）；材料详情（`VIMatDetail`）不在树里，
   走树必挂。
3. **`PanelDic` 是"页面子容器"映射，不是"详情面板"映射**。它只能告诉你哪个容器可见，
   不能直接拿详情文本（整树收集只会得到页面 chrome）。
4. **品质/描述有数据层来源，可完全绕开控件层**：
   - 品质：`ItemDesc.Quality`（`ResB1.ItemQuality` 枚举），游戏显示用
     `GSB1UIUtil.GetUIWordDescFText(505 + Quality)`
   - 描述：`ItemDesc.EffectDesc`（`BagItemTracker.ResolveItemDescription` 已支持 EffectDesc/BriefDesc/Desc）
5. **反编译优先用 Mono.Cecil 读元数据，不要用 `Assembly.GetTypes()`**。在 PowerShell /
   无游戏运行时环境下 `GetTypes()` 会因 `UnrealEngine.Runtime` 加载失败 + 静态构造器
   "String cannot have zero length" 导致大量类型（本次 4065 个里 1517 个）读不到；
   Mono.Cecil 只读元数据不执行代码，全类型可读。仓库现成工具 `tools/cecilprobe`
   （`dotnet run -- <关键字> [--il] [<GameDll目录>]`），找类型/字段/方法 + 方法体 IL
   （字符串 + 调用）一步到位。

## 七、相关文件

- `csharp/WkAccess/BM/UI/NpcInteractAnnouncer.cs` — `ReadSoakingDetail`（ShowType 分派）/
  `ReadMatDetailViewTexts` / `ReadMatDetailFromData` / `ResolveItemTier`
- `csharp/WkAccess/BM/UI/BagItemTracker.cs` — `ResolveItemName` / `ResolveItemDescription` /
  `TryGetIdFromDataStore`（DSUniqueItem`1 递归解包）
- `tools/cecilprobe/` — Mono.Cecil 反编译探针（类型/字段/方法 IL dump）

## 附：本次反编译关键证据摘录

### VIMatDetail.OnChangeItemId（材料详情文本的数据链路）

```text
itemDesc = GameDBRuntime.GetItemDesc(NewValue)          // NewValue = ItemId
if (itemDesc != null):
    TxtName.SetText(ToFText(itemDesc.Name))
    TxtTier.SetText(GetUIWordDescFText(505 + itemDesc.Quality))
    TxtEffectDesc.SetText(ToFTextFillPre(itemDesc.EffectDesc, ["ItemDetail_Desc"]))
else:
    TxtName.SetText(GetUIWordDescFText(2210))           // 2210 = DETAIL_ITEM_EMPTY
    TxtEffectDesc.SetText(GetUIWordDescFText(2211))     // 2211 = DETAIL_ITEM_EFFECT_EMPTY
```

### UISoakingMain.OnChangActiveItem（选中项变化 → 详情联动）

```text
itemId = NewValue.Item.ItemId          // DSUniqueItem<DSRoleItem>.Item → DSRoleItem.ItemId
if (ShowType == 1):                    // MatConfig 更换泡制物
    DataStore.MatDetail.SetItemId(Reason, itemId, false)   // → VIMatDetail.OnChangeItemId
    DataStore.MatDetail.SetCanVisable(true)
    DataStore.WineDetail.SetItemId(Reason, -1, false)      // 隐藏酒详情
elif (ShowType == 2):                  // WineConfig 更换酒类（对称逻辑）
    DataStore.WineDetail.SetItemId(Reason, itemId, false)
    DataStore.MatDetail.SetItemId(Reason, -1, false)
```
