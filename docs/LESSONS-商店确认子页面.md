# 开发经验教训：商店"点进商品格子"确认子页面（数量 + 总货币）

> 记录于 2026-08-14。本文档记录土地庙/申猴商店（`UIShop`）买入/卖出确认子页面
> （点进商品格子后）的无障碍适配排查过程，供后续同类"二次确认 + 数量选择"页面参考。

## 一、问题背景

商店（`UIShop`，`EnPageID.Shop`，土地庙与申猴共用同一页面，仅 `ShopId` 不同）主页已适配
（格子名 + 价格，`ShopAnnouncer` 轮询）。缺的是：**点进商品格子后的确认子页面**——
盲人需要知道选择的数量、以及买入要花/卖出要收的总货币。

## 二、关键反编译发现（B1UI_GSE.Script.dll）

### 1. 买入/卖出不是 `SecTabList.ActiveIdx`，而是 `DataStore.ShopType`

`EShopType` 枚举：

```text
None=0 / Buy=1 / Sell=2 / BuyConfirm=3 / SellConfirm=4
```

- `ShopType` 才是"当前在买入列表/卖出列表/买入确认/卖出确认"的权威信号。
- `SecTabList.ActiveIdx` 只是**商品分类**（All/EquipHead/EquipUpwear/…/Item/Material/WinePartner/Alchemy…），
  与买卖无关。旧代码（2026-08-11）把它误当买卖页签，故不播"买入/卖出"——其实信号一直在 `ShopType` 上。

### 2. 确认子页面 = 同一 `UIShop` 页面内 `ShopType` 切换，不是新页面

`UIShop.OnGSButtonClicked(DSGoodsItem)`：点商品格子 → 卖出型且库存>0 时 `SetShopType(SellConfirm)`；
买入型校验通过时 `SetShopType(BuyConfirm)`。没有切换 `EnPageID`，只是 `DSShop.ShopType` 变了，
`VIShopSecConfirm`（确认视图）随之显示。

### 3. 确认数据都在 `DataStore.SecConfirm`（DSShopSecConfirm）

```text
DSShop.SecConfirm (DSShopSecConfirm : DSSecConfirm):
  Goods: GSUIBiProp<DSGoodsItem>          ← 当前确认的商品（ItemId / IsSellType）
  QuantitySelector: DSQuantitySelector     ← 数量选择器
    └─ Num: GSUIBiProp<Int32>（继承 DSQuanController）  ← 当前数量
  MoneyCostItem: DSCostItem                ← 货币成本
    ├─ CostNum（私有，单元/总价）
    ├─ RateNum（恒 1）
    ├─ RealCostNum = RateNum × CostNum      ← 显示的总货币（TxtCost 绑它）
    └─ OwnNum                              ← 玩家灵蕴余额
  CostItems: GSUIBiList<DSCostItem>        ← 额外材料成本（买入部分商品才有）
```

### 4. 数量→总价是同步的，无需价格稳定窗口

`DSShopSecConfirm.OnChangeQuantitySelectorNum` → `UpdateCost()`：

```text
卖出: SetMoneyNum(GetItemDesc(ItemId).SellPrice × Num)     // 单价 × 数量
买入: SetMoneyNum(PlayerShop.CalcItemSellPrice(ShopItemDesc, Num))
```

`SetMoneyNum(n)` → `MoneyCostItem.CostNum = n`；`DSCostItem.OnNumChange` →
`RealCostNum = RateNum × CostNum`（`RateNum` 构造时 `InitForEnumBugFix(1)`，恒 1）。

对比列表页：列表页价格随选中商品**滞后**更新（要 150ms 稳定窗口），确认页是**同步**的，
轮询直接读即可。

## 三、实现方案

沿用 `ShopAnnouncer` 现有 100ms 轮询，在 `PollOnce` 顶部按 `ShopType` 分流：

- `ShopType ∈ {BuyConfirm, SellConfirm}` → `PollConfirmOnce`：读 `Goods`(名) +
  `QuantitySelector.Num`(数量) + `MoneyCostItem.RealCostNum`(总货币) + `OwnNum`(余额)，
  在"进入确认页 / 数量变化 / 商品变化"时播报。
- 否则回到列表页逻辑，并复位确认页状态。

播报格式：

- 买入：`购买X，数量N，需要M灵蕴，持有K灵蕴`（`M > K` 追加"灵蕴不足"）
- 卖出：`卖出X，数量N，获得M灵蕴`

## 四、通用教训

1. **"买/卖"这类页面模式信号，先找页面 DataStore 上的模式枚举**（如 `ShopType`），
   别拿"标签页/分类"枚举（`SecTabList.ActiveIdx`）凑合——分类和模式是两个正交维度。
2. **"点进格子后的子页面"未必是新 EnPageID**：很多是同一页面内一个"模式/ShowType"字段
   切换（泡制页 `ShowType`、商店 `ShopType` 同理），轮询按字段值分流即可，不必注册新页面。
3. **成本类数据分"单价/费率/实付/持有/是否够"多层**：显示值通常是 `RealCostNum`（=RateNum×CostNum），
   别只读 `CostNum`；反编译看 `OnChangeXxx` 的 SetText 绑定到哪个字段，就是显示值。
4. **同步 vs 滞后**：列表价格滞后要稳定窗口；确认页数量→总价同步更新，直接读。先反编译确认
   更新链路是同步还是异步，再决定要不要 debounce。

## 五、相关文件

- `csharp/WkAccess/BM/UI/ShopAnnouncer.cs` — `PollOnce` 分流 / `PollConfirmOnce` /
  `ReadShopType` / `ReadConfirmNum` / `ReadConfirmTotalMoney` / `ReadConfirmOwnMoney` / `ResolveGoodsName`
- `tools/cecilprobe/` — Mono.Cecil 反编译探针（本次定位 UIShop/DSShopSecConfirm/DSCostItem 用）
