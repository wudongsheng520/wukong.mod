using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 土地庙商店页（UIShop / EnPageID.Shop）朗读。
///
/// 结构（2026-08-11 探针实锤）：
/// - 分类：DataStore.SecTabList(DSTabList).ActiveIdx（实为买入页下的分类切换，
///   非买入/卖出页签——2026-08-11 用户反馈实锤，名称不可靠故不播报）
/// - 当前商品：ItemPanel.DataStore.ActiveItem.Value = DSGoodsItem
///   （ItemId/StoreNum 为 GSUIBiProp 包装；OriginData.mData.itemId_/storeNum_ 为裸 Int32）
/// - 价格：聚焦格子的商品配置表（买入=ShopItemDesc.SellMoneyConfigValue，卖出=ItemDesc.SellPrice，
///   静态配置、聚焦事件同步可读；不再读 SecConfirm.MoneyCostItem.CostNum——运行时异步更新会串价）
/// - 商品格子 = BI_InventoryItem_Shop_C（TileView 动态条目）：无 WidgetTree 根
///   （GetRootWidget null）→ 早期只能走数据轮询；2026-08-27 起商品格改聚焦事件驱动、
///   2026-10-10 起确认子页/页签/打开播报改订 prop（见 §四.8），本文件已无周期表。
/// </summary>
public static class ShopAnnouncer
{
    /// <summary>商店播报触发（A11yMod 层订阅朗读）</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static int _lastTabIdx = -1;   // 当前页签索引（-1=未初始化）
    static int _lastItemId = -1;   // 上次播报格子的物品 ID（判重第一项，见 RememberCell）
    // 判重基准（2026-09-16 改造）：旧写法只比物品 ID，商店两条商品条目卖同一物品时
    // （三冬虫 1500/2500 相邻两格，用户实测实锤）第二格被当成"同一格子重复聚焦"吞掉。
    static int _lastGoodsId = -1;  // 上次播报格子的商品条目 ID（DSGoodsItem.Id）
    static int _lastCellRow = -1;  // 上次播报格子的行（-1=位置未知）
    static int _lastCellCol = -1;  // 上次播报格子的格（-1=位置未知）
    static int _lastShopType = -1; // 顶页签基线（EShopType：Buy=1/Sell=2；-1=未初始化）
    static int _focusedItemId = -1;   // 最近聚焦的格子商品 ID（NotifyCellFocus 写，Y键详情读）
    static object? _focusedGoods;      // 最近聚焦的格子商品数据对象（DSGoodsItem，ReadBuyHint 用）
    static bool _tabConfirmed;     // 打开/重开后的页签是否已确认（防重开瞬间 ActiveIdx 仍为买入）
    static int _tabConfirmAt;      // 页签确认窗口起点
    const int TabSettleMs = 200;     // 页签稳定窗口：切页签=商店页关闭重开，重开瞬间 ActiveIdx
                                     // 先初始化为买入再切目标页签，等窗口结束再播（防"卖出"被吞，2026-08-11）
    static System.Threading.Timer? _openTimer;   // 一次性：进店 200ms 后播"商店，灵蕴N"（不是周期表）
    static bool _confirmIsBuy;       // 确认子页是买入(3)还是卖出(4)：由 ShopType 回调写

    // ── prop 订阅句柄（2026-10-10 性能改造：替掉 200ms 读值表，改订游戏的通知）──
    static object? _ds;                                  // 当前商店 DataStore（页面级，关页即销毁）
    static GSUIBiProp<EShopType>? _shopTypeProp;
    static GSUIBiProp<int>? _secTabIdxProp;
    static GSUIBiProp<DSGoodsItem>? _confirmGoodsProp;
    static GSUIBiProp<int>? _confirmNumProp;
    static GSUIBiProp<EShopType>.ValueChangedHandler? _hShopType;
    static GSUIBiProp<int>.ValueChangedHandler? _hSecTabIdx;
    static GSUIBiProp<DSGoodsItem>.ValueChangedHandler? _hConfirmGoods;
    static GSUIBiProp<int>.ValueChangedHandler? _hConfirmNum;

    // 确认子页面（点进商品格子后）状态（2026-08-14 适配买入/卖出数量+总货币）
    static bool _inConfirm;         // 当前是否在确认子页面（ShopType=BuyConfirm/SellConfirm）
    static int _confirmItemId = -1; // 确认页当前商品 ID
    static int _confirmNum = -1;    // 确认页当前数量
    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.Shop || pageId == EnPageID.EquipShop) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>页面关闭通知（SceneMonitor.OnEvtUIActived 的 active=false 分支调用）。
    /// 2026-10-10 事件化改造后必须靠它退订：原来靠 200ms 表发现"顶页不是商店"再收摊，那支表已删。</summary>
    public static void NotifyPageClosed(EnPageID pageId)
    {
        if (pageId == EnPageID.Shop || pageId == EnPageID.EquipShop) StopListening();
    }

    /// <summary>停止监听、退订并释放定时器（mod 重载/卸载时调用）。</summary>
    public static void Stop()
    {
        _active = false;
        try { _openTimer?.Dispose(); } catch { }
        _openTimer = null;
        UnsubscribeProps();
    }

    /// <summary>页面关闭 → 停监听 + 退订 + 销毁定时器（2026-08-11：原实现只置 _active=false，
    /// 定时器每 100ms 继续向游戏线程投空任务整局空转；关闭即销毁，下次打开重建）。</summary>
    static void StopListening()
    {
        _active = false;
        _focusedItemId = -1;
        _focusedGoods = null;
        try { _openTimer?.Dispose(); } catch { }
        _openTimer = null;
        UnsubscribeProps();
    }

    // ─────────────── 游戏通知订阅（2026-10-10 性能改造 §四.8：200ms 读值表整支删除） ───────────────
    // 反编译实锤（_decomp-b1ui\B1UI.GSUI\UIShop.cs:102-112）：游戏自己订的就是这一批 prop。
    // 一律 prop.OnValueChanged += handler——BindValueToCustom 是 protected，Mod 从外部调不到；
    // 值相等不发（GSUIBiProp.SetValue），所以订完必须按当前值对账一次当基线。

    /// <summary>订这一页自己的 prop（页面激活时调一次；DS 与页面同生共死，关页即退订）。</summary>
    static void SubscribeProps(GSUIPage topPage)
    {
        try
        {
            var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
            if (ds == null) { A11yLog.Warning("[ShopAnnouncer] 订 prop 失败: 拿不到 DataStore"); return; }
            UnsubscribeProps();
            _ds = ds;

            _shopTypeProp = ds.GetType().GetField("ShopType", _flags)?.GetValue(ds) as GSUIBiProp<EShopType>;
            if (_shopTypeProp != null)
            {
                _hShopType ??= OnShopTypeChanged;
                _shopTypeProp.OnValueChanged += _hShopType;
            }

            var secTabList = ds.GetType().GetField("SecTabList", _flags)?.GetValue(ds);
            _secTabIdxProp = secTabList?.GetType().GetField("ActiveIdx", _flags)?.GetValue(secTabList) as GSUIBiProp<int>;
            if (_secTabIdxProp != null)
            {
                _hSecTabIdx ??= OnSecTabIdxChanged;
                _secTabIdxProp.OnValueChanged += _hSecTabIdx;
            }

            var sec = ds.GetType().GetField("SecConfirm", _flags)?.GetValue(ds);
            _confirmGoodsProp = sec?.GetType().GetField("Goods", _flags)?.GetValue(sec) as GSUIBiProp<DSGoodsItem>;
            if (_confirmGoodsProp != null)
            {
                _hConfirmGoods ??= OnConfirmGoodsChanged;
                _confirmGoodsProp.OnValueChanged += _hConfirmGoods;
            }
            var qs = sec?.GetType().GetField("QuantitySelector", _flags)?.GetValue(sec);
            _confirmNumProp = qs?.GetType().GetField("Num", _flags)?.GetValue(qs) as GSUIBiProp<int>;
            if (_confirmNumProp != null)
            {
                _hConfirmNum ??= OnConfirmNumChanged;
                _confirmNumProp.OnValueChanged += _hConfirmNum;
            }

            // 订阅时按当前值对账（基线；错开这一步会漏判"进店后的第一次变化"）
            _lastTabIdx = ReadSecTabIdx(ds);
            _lastShopType = -1;
            int shopType = ReadShopType(ds);
            if (shopType == 1 || shopType == 2) _lastShopType = shopType;  // 进店已播"商店，灵蕴N"，不重播
            RememberCell(-1, -1, -1, -1);
            A11yLog.Info($"[ShopAnnouncer] 已订 prop: ShopType={_shopTypeProp != null} " +
                $"SecTabIdx={_secTabIdxProp != null} 确认商品={_confirmGoodsProp != null} 确认数量={_confirmNumProp != null}");
        }
        catch (Exception ex) { A11yLog.Warning($"[ShopAnnouncer] 订 prop 异常: {ex.GetType().Name}: {ex.Message}"); }
    }

    static void UnsubscribeProps()
    {
        try { if (_shopTypeProp != null && _hShopType != null) _shopTypeProp.OnValueChanged -= _hShopType; } catch { }
        try { if (_secTabIdxProp != null && _hSecTabIdx != null) _secTabIdxProp.OnValueChanged -= _hSecTabIdx; } catch { }
        try { if (_confirmGoodsProp != null && _hConfirmGoods != null) _confirmGoodsProp.OnValueChanged -= _hConfirmGoods; } catch { }
        try { if (_confirmNumProp != null && _hConfirmNum != null) _confirmNumProp.OnValueChanged -= _hConfirmNum; } catch { }
        _shopTypeProp = null;
        _secTabIdxProp = null;
        _confirmGoodsProp = null;
        _confirmNumProp = null;
        _ds = null;
    }

    /// <summary>ShopType 变化：进/出确认子页 + 顶页签（买入/卖出）切换。判据逐字照抄原 200ms 轮询体。</summary>
    static void OnShopTypeChanged(ChangeReason reason, EShopType oldValue, EShopType newValue)
    {
        try
        {
            if (!_active) return;
            int shopType = Convert.ToInt32(newValue);

            // 2026-08-14 反编译实锤：买入/卖出由 DataStore.ShopType(EShopType) 区分
            // （None=0/Buy=1/Sell=2/BuyConfirm=3/SellConfirm=4），非 SecTabList.ActiveIdx（那是分类）。
            if (shopType == 3 || shopType == 4)
            {
                _confirmIsBuy = shopType == 3;
                _inConfirm = true;
                _confirmItemId = -1;   // 进确认页必念一次（原轮询每拍回到列表页时把这两项重置为 -1）
                _confirmNum = -1;
                AnnounceConfirm();
                return;
            }

            // 回到列表页：复位确认页状态
            _inConfirm = false;
            _confirmItemId = -1;
            _confirmNum = -1;

            // ── 顶页签（买入/卖出）切换播报 ──
            // ShopType 只在切页签动画结束后由 ChangeWorkingTabTrue 同步 SetValue（Buy↔Sell），
            // 无中间值闪烁，无需稳定窗口；进店基线 _lastShopType<0 静默（进店已播"商店，灵蕴N"）。
            // 只在 shopType 为 1/2 时参与，None(0)/读取失败一律忽略——进出确认页（1↔3、2↔4）
            // 期间不更新基线，退回列表页值与基线相等，不误报。
            if (shopType == 1 || shopType == 2)
            {
                if (_lastShopType < 0)
                    _lastShopType = shopType;
                else if (shopType != _lastShopType)
                {
                    _lastShopType = shopType;
                    var topTabName = ResolveTopTabName(shopType);
                    A11yLog.Info($"[ShopAnnouncer] 顶页签切换: {topTabName} (type={shopType})");
                    OnAnnounce?.Invoke(topTabName);
                }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[ShopAnnouncer] ShopType 回调异常: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>分类页签（SecTabList.ActiveIdx）变化：静默更新基线 + 清格子判重基准
    /// （名称不可靠不播，2026-08-11；进店已由订阅时对账建好基线）。</summary>
    static void OnSecTabIdxChanged(ChangeReason reason, int oldValue, int newValue)
    {
        try
        {
            if (!_active || _inConfirm) return;
            _lastTabIdx = newValue;
            ForgetCell();
            A11yLog.Info($"[ShopAnnouncer] 分类切换(订阅): idx={newValue}（静默）");
        }
        catch { }
    }

    /// <summary>确认页商品变化（SecConfirm.Goods）：换了商品重念一次。</summary>
    static void OnConfirmGoodsChanged(ChangeReason reason, DSGoodsItem oldValue, DSGoodsItem newValue)
    {
        try { if (_active && _inConfirm) AnnounceConfirm(); } catch { }
    }

    /// <summary>确认页数量变化（SecConfirm.QuantitySelector.Num）：数量变了重念一次。</summary>
    static void OnConfirmNumChanged(ChangeReason reason, int oldValue, int newValue)
    {
        try { if (_active && _inConfirm) AnnounceConfirm(); } catch { }
    }

    /// <summary>进店播报（<b>一次性</b> 200ms 延时，替掉原 200ms 表里的"打开商店"分支）：
    /// 等过页签稳定窗口（切页签=商店页关闭重开，重开瞬间 ActiveIdx 还是买入）再播
    /// "商店，灵蕴N"，并把当前格设成静默基线。聚焦事件那两条同款分支保留（先到先播）。</summary>
    static void ScheduleOpenAnnounce()
    {
        try { _openTimer?.Dispose(); } catch { }
        _openTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    if (!_active || _tabConfirmed) return;
                    var topPage = GSG.UIMgr?.GetStackTopUIPage();
                    if (topPage == null) return;
                    var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
                    if (ds == null) return;
                    _tabConfirmed = true;
                    _lastTabIdx = ReadSecTabIdx(ds);
                    var activeGoods = ReadActiveGoods(topPage);
                    // 当前格商品做基线（位置未知：位置项不参与判重）
                    RememberCell(ReadGoodsItemId(activeGoods) ?? 0, ReadGoodsId(activeGoods), -1, -1);
                    var own = ReadOwnNum(ds);
                    var openText = own > 0 ? $"商店，灵蕴{own}" : "商店";
                    A11yLog.Info($"[ShopAnnouncer] 商店打开(延时): 商品={_lastItemId} 灵蕴={own}");
                    OnAnnounce?.Invoke(openText);
                });
            }
            catch { }
        }, null, TabSettleMs, System.Threading.Timeout.Infinite);
    }
    /// <summary>
    /// 商店商品格子聚焦入口（BUI_Button.OnAddedToFocusPath patch 调用，2026-08-27 改造：
    /// 商品朗读从 30ms 轮询改为聚焦事件驱动——反编译实锤：商店格子是 VIItemPanel 管理的
    /// BUI_Button，聚焦时 InnerActiveItem 同步更新价格，GetIndexForItem(CurEntryItemObj) 是
    /// 权威索引，与行囊 BagGridLocator 同款）。播报："避凶药，一行一格，共四格，80灵蕴"；
    /// 空格子"空，X行Y格，共四格"。
    /// </summary>
    public static void NotifyCellFocus(UUserWidget cell)
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;
            bool isEquipShop = topPage.GetType().Name == "UIEquipShop";
            if (topPage.GetType().Name != "UIShop" && !isEquipShop) return;
            if (!_active) TryStart();

            var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
            if (ds == null) return;
            int shopType = ReadShopType(ds);
            if (shopType == 3 || shopType == 4) return;   // 确认页不播格子

            // 条目对象 → 商品数据（与行囊同款链路：CurEntryItemObj(UserObjectListEntryParams).DataStore）
            object? entry = null;
            try { entry = cell.GetType().GetField("CurEntryItemObj", _flags | System.Reflection.BindingFlags.FlattenHierarchy)?.GetValue(cell); } catch { }
            object? goods = null;
            try { goods = entry?.GetType().GetField("DataStore", _flags)?.GetValue(entry); } catch { }
            int itemId = ReadGoodsItemId(goods) ?? 0;
            int goodsId = ReadGoodsId(goods);   // 商品条目 ID（价格同源；判重第二项）

            // 缓存聚焦格子商品（Y键详情从这读；面板/ActiveItem 在部分商店会滞后，2026-08-31 石中人沽取实锤）
            _focusedItemId = itemId;
            _focusedGoods = goods;

            // 分类页签（SecTabList.ActiveIdx，买入页下分类切换；顶页签买入/卖出看 ShopType）
            int tabIdx = ReadSecTabIdx(ds);

            // 行列：GetIndexForItem(CurEntryItemObj) 权威索引（-1 回退 GetItemAt 遍历）
            // （2026-09-16 起提前到「打开/切页签」分支之前算：判重基准与基线都要带位置）
            string? posText = null;
            int cellRow = -1, cellCol = -1;
            var pos = GetCellGridPos(topPage, entry);
            if (pos != null)
            {
                cellRow = pos.Value.Row;
                cellCol = pos.Value.Col;
                posText = $"{cellRow}行{cellCol}格，共{pos.Value.Cols}格";
            }

            // ── 打开商店：等页签稳定窗口后一次性播报"商店，灵蕴余额" ──
            // 正常由 TryStart 那支一次性延时播（2026-08-29，进店不按键也报）；这里保留
            // 作手快兜底：延时未到而用户已按键时先到先播，_tabConfirmed 保证只播一次。
            if (_lastTabIdx < 0)
            {
                _lastTabIdx = tabIdx;
                _tabConfirmed = false;
                _tabConfirmAt = Environment.TickCount;
                A11yLog.Debug($"[ShopAnnouncer] 商店打开（待页签确认）: {tabIdx} 商品={itemId}");
                return;
            }
            if (!_tabConfirmed)
            {
                // 页签确认窗口未到期：不播任何内容（防打开商店先报商品再报"商店"，2026-08-11）
                if (Environment.TickCount - _tabConfirmAt < TabSettleMs) return;
                _tabConfirmed = true;
                _lastTabIdx = tabIdx;
                RememberCell(itemId, goodsId, cellRow, cellCol);   // 基线=当前格：播完"商店，灵蕴"后下一次聚焦即播格子
                // （2026-08-29 修复：原来聚焦事件驱动下会多吞一格——打开商店的首格聚焦已由
                // _lastTabIdx<0 分支静默，若再开静默基线则"第二下按键"无播报）
                var own = ReadOwnNum(ds);
                var openText = own > 0 ? $"商店，灵蕴{own}" : "商店";
                A11yLog.Info($"[ShopAnnouncer] 商店打开: 商品={itemId} 灵蕴={own}");
                OnAnnounce?.Invoke(openText);
                return;
            }

            // ── 分类切换：静默（名称不可靠，误报"买入/卖出"误导，2026-08-11），仅重置商品状态 ──
            // 主路径是 ActiveIdx 订阅（2026-10-10）；这里保留兜住订阅回调未跑到的时刻——
            // 切分类后用户已按键时，首格静默在这里消费
            if (tabIdx != _lastTabIdx)
            {
                _lastTabIdx = tabIdx;
                ForgetCell();
                A11yLog.Info($"[ShopAnnouncer] 分类切换: idx={tabIdx}（静默）");
                return;
            }

            // 装备商店（披挂铸造）：格子名+不可用状态，不报价格（材料另算，单报灵蕴价误导），
            // 不设静默基线（与原聚焦链路一致）
            if (isEquipShop)
            {
                RememberCell(itemId, goodsId, cellRow, cellCol);
                if (itemId > 0) BagItemTracker.UpdateFromShopGoods(itemId);
                var forgeName = ResolveGoodsName(itemId);
                if (string.IsNullOrEmpty(forgeName))
                {
                    if (itemId <= 0 && posText != null)
                    {
                        A11yLog.Info($"[ShopAnnouncer] 装备商店空格: {posText}");
                        OnAnnounce?.Invoke($"空，{posText}");
                    }
                    return;
                }
                var forgeHint = ReadBuyHint(goods);
                var forgeText = forgeName!;
                if (posText != null) forgeText += $"，{posText}";
                if (forgeHint != null) forgeText += "，" + forgeHint;
                A11yLog.Info($"[ShopAnnouncer] 装备商店格子: {forgeText}");
                OnAnnounce?.Invoke(forgeText);
                return;
            }

            // 空格子 → "空，X行Y格，共四格"
            if (itemId <= 0)
            {
                RememberCell(0, 0, cellRow, cellCol);
                if (posText != null)
                {
                    A11yLog.Info($"[ShopAnnouncer] 空格: {posText}");
                    OnAnnounce?.Invoke($"空，{posText}");
                }
                return;
            }
            if (SameCellAsLast(itemId, goodsId, cellRow, cellCol)) return;   // 同一格子重复聚焦不重播

            RememberCell(itemId, goodsId, cellRow, cellCol);

            var name = ResolveItemName(itemId);
            if (string.IsNullOrEmpty(name)) return;

            // 价格：从商品配置表读（静态可靠），不再读滞后的 SecConfirm.MoneyCostItem.CostNum
            // （2026-09-04 修复：聚焦事件先于游戏异步价格更新，读 CostNum 会串到上一个商品的价格）
            int price = ReadGoodsPrice(goods);

            var hint = ReadBuyHint(goods);
            var text = price > 0 ? $"{name}，{price}灵蕴" : name;
            if (posText != null) text += $"，{posText}";
            if (hint != null) text += "，" + hint;
            A11yLog.Info($"[ShopAnnouncer] 商品(聚焦): {text} [item={itemId} goods={goodsId}]");
            OnAnnounce?.Invoke(text!);   // name 已过非空检查，text 必非空
        }
        catch { }
    }

    /// <summary>记住本次处理格子的身份（判重基准）：物品 ID + 商品条目 ID + 行列。
    /// 行/格传 -1 表示位置未知，此时位置项不参与判重。</summary>
    static void RememberCell(int itemId, int goodsId, int row, int col)
    {
        _lastItemId = itemId;
        _lastGoodsId = goodsId;
        _lastCellRow = row;
        _lastCellCol = col;
    }

    /// <summary>清空判重基准（切分类/重开商店 → 下一次聚焦必播）。</summary>
    static void ForgetCell() => RememberCell(-1, -1, -1, -1);

    /// <summary>是否与上次处理的格子是同一格。2026-09-16 改造：不再只比物品 ID——
    /// 商店可有两条商品条目卖同一物品（三冬虫 1500/2500 相邻两格），只比物品 ID 会把
    /// 第二格当成"同一格子重复聚焦"吞掉；加入商品条目 ID 与行列即可分辨。
    /// 位置任一侧未知（打开商店的基线）时，退化为只比「物品 ID + 商品条目 ID」。</summary>
    static bool SameCellAsLast(int itemId, int goodsId, int row, int col)
    {
        if (itemId != _lastItemId || goodsId != _lastGoodsId) return false;
        if (row < 0 || col < 0 || _lastCellRow < 0 || _lastCellCol < 0) return true;
        return row == _lastCellRow && col == _lastCellCol;
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _lastTabIdx = -1;
        ForgetCell();
        _tabConfirmed = false;
        _tabConfirmAt = Environment.TickCount;   // 稳定窗口锚在"页面激活"这一刻（原由首个轮询拍设）
        _inConfirm = false;         // 确认页状态复位（商店重开必为列表页）
        _confirmItemId = -1;
        _confirmNum = -1;
        _lastShopType = -1;         // 顶页签基线复位（重开必为列表页，下次变化即播）
        _focusedItemId = -1;
        _focusedGoods = null;
        A11yLog.Info("[ShopAnnouncer] 商店页监听启动");
        var topPage = GSG.UIMgr?.GetStackTopUIPage();
        if (topPage == null)
        {
            A11yLog.Warning("[ShopAnnouncer] 启动时拿不到商店页实例，本次订不上 prop");
            return;
        }
        SubscribeProps(topPage);     // 订 prop + 按当前值对账（替掉原来的 200ms 读值表）
        ScheduleOpenAnnounce();      // 一次性 200ms 后播"商店，灵蕴N"
    }

    /// <summary>当前聚焦格子行列：TileView.GetIndexForItem(条目对象) 权威索引（2026-08-27
    /// 反编译实锤，游戏自身导航同款；行囊 BagGridLocator 同方案）；返回 -1 时回退
    /// GetItemAt 遍历引用比对。列数取 GetColumnNum。定位不到返回 null（调用方不加行列）。</summary>
    static (int Row, int Col, int Cols)? GetCellGridPos(GSUIPage topPage, object? entry)
    {
        try
        {
            if (entry == null) return null;
            object? tv = null;
            foreach (var f in topPage.GetType().GetFields(_flags))
            {
                object? v = null;
                try { v = f.GetValue(topPage); } catch { continue; }
                if (v == null) continue;
                if (v.GetType().Name.IndexOf("TileView", StringComparison.OrdinalIgnoreCase) < 0) continue;
                tv = v;
                break;
            }
            if (tv == null) return null;
            int? cols = null;
            var cm = tv.GetType().GetMethod("GetColumnNum", Type.EmptyTypes);
            if (cm != null) { try { cols = Convert.ToInt32(cm.Invoke(tv, null)); } catch { } }
            if (!cols.HasValue || cols.Value <= 0) return null;
            int idx = -1;
            var bf = _flags | System.Reflection.BindingFlags.FlattenHierarchy;
            foreach (var m in tv.GetType().GetMethods(bf))
            {
                if (m.Name != "GetIndexForItem" || m.GetParameters().Length != 1) continue;
                try
                {
                    var r = m.Invoke(tv, new[] { entry });
                    if (r is int i && i >= 0) idx = i;
                }
                catch { }
                break;
            }
            if (idx < 0)
            {
                // 回退：GetItemAt 遍历引用比对（聚焦条目对象在网格里的位置）
                var giam = tv.GetType().GetMethod("GetItemAt", new[] { typeof(int) });
                if (giam != null)
                {
                    for (int i = 0; i < 16; i++)
                    {
                        object? o = null;
                        try { o = giam.Invoke(tv, new object[] { i }); } catch { break; }
                        if (ReferenceEquals(o, entry)) { idx = i; break; }
                    }
                }
            }
            if (idx < 0) return null;
            return (idx / cols.Value + 1, idx % cols.Value + 1, cols.Value);
        }
        catch { }
        return null;
    }
    /// <summary>读取当前选中商品数据对象（ItemPanel.DataStore.ActiveItem.Value = DSGoodsItem）。</summary>
    static object? ReadActiveGoods(GSUIPage topPage)
    {
        var ip = topPage.GetType().GetField("ItemPanel", _flags)?.GetValue(topPage);
        var ipDs = ip?.GetType().GetField("DataStore", _flags)?.GetValue(ip);
        var activeProp = ipDs?.GetType().GetField("ActiveItem", _flags)?.GetValue(ipDs);
        return activeProp?.GetType().GetProperty("Value")?.GetValue(activeProp);
    }

    /// <summary>商品条目 ID（DSGoodsItem.Id，GSUIBiProp 包装；裸 int 兜底）：
    /// 价格表（ShopItemDesc）与格子判重同源。同一物品可有多条商品条目——三冬虫
    /// 1500/2500 相邻两格（2026-09-16 用户实测实锤），条目 ID 是唯一能区分它们的字段。</summary>
    static int ReadGoodsId(object? goods)
    {
        if (goods == null) return 0;
        try
        {
            var raw = goods.GetType().GetField("Id", _flags)?.GetValue(goods);
            if (raw is int i) return i;
            return ReadBiPropInt(raw) ?? 0;
        }
        catch { return 0; }
    }

    /// <summary>从 DSGoodsItem 解析物品 ID（ItemId 包装 → OriginData.mData 裸字段/包装兜底）。
    /// 买入页 mData=ShopItem.itemId_（裸 Int32）；卖出页 mData=RoleItem._ItemId（GSUIBiProp 包装，
    /// 探针实锤 2026-08-11），两种都要支持。</summary>
    static int? ReadGoodsItemId(object? goods)
    {
        if (goods == null) return null;
        var v = ReadBiPropInt(goods.GetType().GetField("ItemId", _flags)?.GetValue(goods));
        if (v.HasValue && v.Value > 0) return v;

        // 兜底：OriginData.mData.itemId_（裸）/_ItemId（包装）
        var origin = goods.GetType().GetField("OriginData", _flags)?.GetValue(goods);
        var mData = origin?.GetType().GetField("mData", _flags)?.GetValue(origin);
        if (mData == null) return null;
        var f = mData.GetType().GetField("itemId_", _flags)
             ?? mData.GetType().GetField("_ItemId", _flags);
        var raw = f?.GetValue(mData);
        if (raw is int id && id > 0) return id;
        if (raw != null) return ReadBiPropInt(raw);   // _ItemId 是 GSUIBiProp 包装
        return null;
    }

    /// <summary>
    /// 当前商品的可购买状态提示（2026-08-16）。
    /// 调游戏权威判定 DSShop.CalBuyStat(商店ID, 商品ID) → ECheckBuyStat，返回"灰"的原因。
    /// 反编译 IL 实锤：这正是明眼人看到"商品灰色"的同源判定（游戏购买按钮灰显也调它）。
    /// 返回 null = 可购买/数据缺失（不提示）；否则返回中文原因。
    /// 注：枚举名与直觉略错位——GoodsNotEnough=库存0（已售罄）、HasLimit/MatNotEnough
    /// =买不起/携带满，措辞待实机校正。
    /// </summary>
    static string? ReadBuyHint(object? goods)
    {
        if (goods == null) return null;
        try
        {
            int shopId = goods.GetType().GetField("ShopId", _flags)?.GetValue(goods) is int si ? si : 0;
            int goodsId = ReadGoodsId(goods);
            if (shopId <= 0 || goodsId <= 0) return null;
            var stat = DSShop.CalBuyStat(shopId, goodsId);
            return stat switch
            {
                DSShop.ECheckBuyStat.GoodsNotEnough => "已售罄",
                DSShop.ECheckBuyStat.HasLimit => "已达购买上限",
                DSShop.ECheckBuyStat.MatNotEnough => "材料不足",
                _ => null,
            };
        }
        catch { return null; }
    }

    /// <summary>从商品配置读权威价格：买入=SellMoneyConfigValue，卖出=ItemDesc.SellPrice。
    /// （2026-09-04：聚焦事件先于游戏异步价格更新，读运行时 CostNum 会串价，故改读静态配置）</summary>
    static int ReadGoodsPrice(object? goods)
    {
        if (goods == null) return 0;
        bool isSell = (bool?)goods.GetType().GetProperty("IsSellType")?.GetValue(goods) ?? false;
        int itemId = ReadGoodsItemId(goods) ?? 0;
        if (isSell)
        {
            var itemDesc = GameDBRuntime.GetItemDesc(itemId);
            return (int)(itemDesc?.SellPrice ?? 0u);
        }
        var shopDesc = GameDBRuntime.GetShopItemDesc(ReadGoodsId(goods));
        return shopDesc?.SellMoneyConfigValue ?? 0;
    }

    /// <summary>从 SecConfirm.MoneyCostItem.OwnNum 读取玩家货币余额（灵蕴）。</summary>
    static int? ReadOwnNum(object? ds)
    {
        var sec = ds?.GetType().GetField("SecConfirm", _flags)?.GetValue(ds);
        var money = sec?.GetType().GetField("MoneyCostItem", _flags)?.GetValue(sec);
        return ReadBiPropInt(money?.GetType().GetField("OwnNum", _flags)?.GetValue(money));
    }

    /// <summary>商店当前模式：DataStore.ShopType（EShopType：None=0/Buy=1/Sell=2/BuyConfirm=3/
    /// SellConfirm=4，2026-08-14 反编译实锤）。读不到返回 -1。</summary>
    static int ReadShopType(object ds)
    {
        try
        {
            var st = ds?.GetType().GetField("ShopType", _flags)?.GetValue(ds);
            var v = st?.GetType().GetProperty("Value")?.GetValue(st);
            return v == null ? -1 : Convert.ToInt32(v);
        }
        catch { return -1; }
    }

    /// <summary>顶页签名（买入/卖出）：本地化词条优先（1296=买入/1297=卖出，与背包
    /// 735/736/737/739 同一族），读不到写死兜底（2026-08-29 顶页签播报）。</summary>
    static string ResolveTopTabName(int shopType)
    {
        try
        {
            var s = GSB1UIUtil.GetUIWordDescFText((EUIWordID)(shopType == 1 ? 1296 : 1297)).ToString();
            if (!string.IsNullOrEmpty(s)) return s;
        }
        catch { }
        return shopType == 1 ? "买入" : "卖出";
    }

    /// <summary>买入页下的分类索引（SecTabList.ActiveIdx；名称不可靠不播，仅做切换检测）。</summary>
    static int ReadSecTabIdx(object ds)
    {
        try
        {
            var secTabDs = ds.GetType().GetField("SecTabList", _flags)?.GetValue(ds);
            return ReadBiPropInt(secTabDs?.GetType().GetField("ActiveIdx", _flags)?.GetValue(secTabDs)) ?? -1;
        }
        catch { return -1; }
    }

    /// <summary>
    /// 确认子页面（点进商品格子后，ShopType=BuyConfirm/SellConfirm）朗读：数量 + 总货币。
    /// 2026-08-14 反编译实锤：SecConfirm(DSShopSecConfirm).Goods = 当前商品，QuantitySelector.Num
    /// = 当前数量，MoneyCostItem.RealCostNum = 总货币（=RateNum×CostNum，RateNum 恒 1）——
    /// 数量/成本由 OnChangeQuantitySelectorNum→UpdateCost 同步更新，无需价格稳定窗口。
    /// 触发：进入确认页（ShopType 回调）/ 数量变化（QuantitySelector.Num 订阅）/
    /// 商品变化（Goods 订阅）——2026-10-10 起由 prop 通知驱动，不再是每 200ms 读一次。
    /// </summary>
    static void AnnounceConfirm()
    {
        try
        {
            var sec = _ds?.GetType().GetField("SecConfirm", _flags)?.GetValue(_ds);
            if (sec == null) return;

            // 商品（SecConfirm.Goods 是 GSUIBiProp<DSGoodsItem> 包装）
            var goodsProp = sec.GetType().GetField("Goods", _flags)?.GetValue(sec);
            var goods = goodsProp?.GetType().GetProperty("Value")?.GetValue(goodsProp);
            int itemId = ReadGoodsItemId(goods) ?? 0;

            int num = ReadConfirmNum(sec);
            int total = ReadConfirmTotalMoney(sec);
            int own = ReadConfirmOwnMoney(sec);
            bool isBuy = _confirmIsBuy;

            bool changed = !_inConfirm || _confirmItemId != itemId || _confirmNum != num;
            _inConfirm = true;
            _confirmItemId = itemId;
            _confirmNum = num;
            if (!changed || itemId <= 0) return;

            var name = ResolveGoodsName(itemId);
            if (string.IsNullOrEmpty(name)) return;

            string text;
            if (isBuy)
            {
                text = $"购买{name}，数量{num}，需要{total}灵蕴";
                if (own > 0) text += $"，持有{own}灵蕴";
                if (total > own) text += "，灵蕴不足";
            }
            else
            {
                text = $"卖出{name}，数量{num}，获得{total}灵蕴";
            }
            A11yLog.Info($"[ShopAnnouncer] 确认页: {text}");
            OnAnnounce?.Invoke(text);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[ShopAnnouncer] 确认页读取异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>确认页当前数量：SecConfirm.QuantitySelector.Num（DSQuanController 上的 GSUIBiProp&lt;Int32&gt;）。</summary>
    static int ReadConfirmNum(object sec)
    {
        var qs = sec?.GetType().GetField("QuantitySelector", _flags)?.GetValue(sec);
        var num = qs?.GetType().GetField("Num", _flags)?.GetValue(qs);
        return ReadBiPropInt(num) ?? 0;
    }

    /// <summary>确认页总货币：SecConfirm.MoneyCostItem.RealCostNum（显示值；RateNum 恒 1，等同 CostNum）。</summary>
    static int ReadConfirmTotalMoney(object sec)
    {
        var money = sec?.GetType().GetField("MoneyCostItem", _flags)?.GetValue(sec);
        if (money == null) return 0;
        var real = ReadBiPropInt(money.GetType().GetField("RealCostNum", _flags)?.GetValue(money));
        if (real.HasValue && real.Value > 0) return real.Value;
        return ReadBiPropInt(money.GetType().GetField("CostNum", _flags)?.GetValue(money)) ?? 0;
    }

    /// <summary>确认页玩家货币余额：SecConfirm.MoneyCostItem.OwnNum。</summary>
    static int ReadConfirmOwnMoney(object sec)
    {
        var money = sec?.GetType().GetField("MoneyCostItem", _flags)?.GetValue(sec);
        return ReadBiPropInt(money?.GetType().GetField("OwnNum", _flags)?.GetValue(money)) ?? 0;
    }

    /// <summary>商品名：装备走 GetEquipDesc、物品走 GetItemDesc（商店同时卖装备和物品，2026-08-14）。</summary>
    static string? ResolveGoodsName(int itemId)
    {
        try
        {
            if (itemId <= 0) return null;
            var eq = GameDBRuntime.GetEquipDesc(itemId);
            if (eq != null)
            {
                var en = B1WidgetResolvers.CleanEquipName(eq.EquipName);
                if (!string.IsNullOrEmpty(en)) return en;
            }
            var it = GameDBRuntime.GetItemDesc(itemId);
            return B1WidgetResolvers.CleanEquipName(it?.Name);
        }
        catch { return null; }
    }

    /// <summary>GSUIBiProp`1 包装取值（Value 属性 → MValue 字段）。
    /// 反编译 B1UI.Script.dll 实锤 2026-08-14：真实字段名为 MValue（旧代码 _value 是错的，靠 Value 属性兜住）。</summary>
    static int? ReadBiPropInt(object? prop)
    {
        if (prop == null) return null;
        try
        {
            object? v = null;
            var p = prop.GetType().GetProperty("Value");
            if (p != null) { try { v = p.GetValue(prop); } catch { } }
            if (v == null)
            {
                var f = prop.GetType().GetField("MValue", _flags);
                if (f != null) { try { v = f.GetValue(prop); } catch { } }
            }
            return v is int i ? i : null;
        }
        catch { return null; }
    }

    /// <summary>物品 ID → 名字（GameDB，本地化解析同背包链路）。</summary>
    static string? ResolveItemName(int itemId)
    {
        try
        {
            if (itemId <= 0) return null;
            var desc = GameDBRuntime.GetItemDesc(itemId);
            return B1WidgetResolvers.CleanEquipName(desc?.Name);
        }
        catch { return null; }
    }

    /// <summary>
    /// 当前选中商品详情（Y 键调用）。数据重建为主：聚焦格子的商品 ID（_focusedItemId）优先，
    /// 经 BuildShopItemDetail 从数据表重建（名字/品质/类型/携带上限/效果，装备走装备表链路）；
    /// 聚焦缓存失效时兜底读详情面板 BI_ItemDetail（面板在部分商店会滞后成上一个商品，
    /// 2026-08-31 石中人沽取实锤，只作最后手段）。买入/卖出页通用。
    /// </summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            if (topPage.GetType().Name != "UIShop" && topPage.GetType().Name != "UIEquipShop") return null;

            // 披挂铸造/装备商店（UIEquipShop）：详情=EquipDetailCompare 数据链路（2026-08-14）
            if (topPage.GetType().Name == "UIEquipShop")
            {
                var eqDesc = GetEquipShopDescription(topPage);
                if (!string.IsNullOrEmpty(eqDesc)) return eqDesc;
            }

            // 权威商品 ID：聚焦格子优先（2026-08-31 石中人沽取实锤——聚焦已是金花玉萼，
            // 但 BIItemDetail 面板和 DataStore.ActiveItem 都滞后成上一个商品铁中血，直接读会串货）。
            // 聚焦缓存失效（还没聚焦过）时回退 ActiveItem。
            int focusItemId = _focusedItemId > 0 ? _focusedItemId : (ReadGoodsItemId(ReadActiveGoods(topPage)) ?? 0);
            if (focusItemId > 0)
            {
                var dbText = BuildShopItemDetail(focusItemId, topPage);
                if (!string.IsNullOrEmpty(dbText)) return dbText;
            }

            // 兜底：面板文本（旧逻辑，聚焦缓存失效时用）
            var detail = topPage.GetType().GetField("BIItemDetail", _flags)?.GetValue(topPage) as UUserWidget;
            if (detail == null || !detail.IsValidLowLevel()) return null;

            var root = WidgetTreeDumper.GetWidgetTreeRoot(detail);
            if (root == null) return null;

            var name = ReadTreeText(root, "TxtNameRuby");
            var tier = ReadTreeText(root, "TxtTier");
            var type = ReadTreeText(root, "TxtItemType");
            var desc = ReadTreeText(root, "TxtEffectDesc");

            if (string.IsNullOrEmpty(name)) return null;

            var sb = new System.Text.StringBuilder(name);
            if (!string.IsNullOrEmpty(tier)) sb.Append('，').Append(tier);
            if (!string.IsNullOrEmpty(type)) sb.Append('，').Append(type);

            // 携带上限：物品表 carryMax_（>1 才有播报价值，装备类=1 不报）
            int? carryMax = ReadCarryMax(topPage);
            if (carryMax.HasValue && carryMax.Value > 1)
                sb.Append("，最多携带").Append(carryMax.Value).Append('个');

            if (!string.IsNullOrEmpty(desc)) sb.Append('。').Append(desc);
            else sb.Append("。该物品没有描述");
            var buyHint = ReadBuyHint(ReadActiveGoods(topPage));
            if (buyHint != null) sb.Append('，').Append(buyHint);
            return sb.ToString();
        }
        catch { return null; }
    }

    /// <summary>读取当前商品携带上限（ItemDesc.carryMax_ 裸字段，探针实锤清凉散=9）。</summary>
    static int? ReadCarryMax(GSUIPage topPage)
    {
        try
        {
            var itemId = ReadGoodsItemId(ReadActiveGoods(topPage));
            if (!itemId.HasValue || itemId.Value <= 0) return null;

            var desc = GameDBRuntime.GetItemDesc(itemId.Value);
            var f = desc?.GetType().GetField("carryMax_", _flags);
            var v = f?.GetValue(desc);
            return v is int i ? i : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 用商品 ID 重建 Y 键详情（2026-08-31 石中人沽取修复）：名字+品质+类型+携带上限+效果描述。
    /// 与游戏详情面板同源（VIItemDetail.OnItemIdChange：TxtName=Name / TxtTier=505+Quality /
    /// TxtItemType=1159+PackageType / TxtEffectDesc=EffectDesc / TxtNumMax=CarryMax）。
    /// 不再读 BIItemDetail 面板——部分商店聚焦格子更新后，面板与 ActiveItem 会滞后成上一个商品。
    /// </summary>
    static string? BuildShopItemDetail(int itemId, GSUIPage topPage)
    {
        try
        {
            var name = ResolveGoodsName(itemId);
            if (string.IsNullOrEmpty(name)) return null;

            var item = GameDBRuntime.GetItemDesc(itemId);

            // 装备（珍玩/法宝/武器/防具）：效果在装备/法宝表，不在 ItemDesc 的文本字段里。
            // 2026-08-31 石中人沽取实锤：金花玉萼 ItemType=Equip、PackageType=EquipTreasure，
            // ItemDesc.EffectDesc/HudEffectDesc/Desc 全空、BriefDesc 只是台词；效果是"携带效果"
            // （EquipFaBaoAttrDesc.CarryEffectDesc，VITreasureDesc.TxtSuitDesc 同源）。此前按消耗品
            // 四字段读→念台词/"该物品没有描述"，面板兜底又滞后成铁中血。装备整段走现成链路。
            if (item != null && item.ItemType == ResB1.ItemType.Equip)
            {
                var eqSb = new System.Text.StringBuilder(name!);
                int? eqCarryMax = ReadCarryMaxById(itemId);
                if (eqCarryMax.HasValue && eqCarryMax.Value > 1)
                    eqSb.Append("，最多携带").Append(eqCarryMax.Value).Append('个');
                var eqDesc = BagItemTracker.ResolveEquipDescription(itemId);
                if (!string.IsNullOrEmpty(eqDesc)) eqSb.Append('。').Append(eqDesc);
                var eqHint = ReadBuyHint(_focusedGoods);
                if (eqHint != null) eqSb.Append('，').Append(eqHint);
                return eqSb.ToString();
            }

            var sb = new System.Text.StringBuilder(name!);

            var tier = NpcInteractAnnouncer.ResolveItemTier(itemId);
            if (!string.IsNullOrEmpty(tier)) sb.Append('，').Append(tier);

            // 类型：GetUIWordDescFText(1159 + PackageType)，与面板 TxtItemType 同源。
            // PackageType 是 public 枚举属性，直接强转取值（反射读私有字段 packageType_ 会取不到）。
            if (item != null && (int)item.PackageType > 0)
            {
                var typeText = GSB1UIUtil.GetUIWordDescFText((EUIWordID)(1159 + (int)item.PackageType)).ToString();
                if (!string.IsNullOrEmpty(typeText)) sb.Append('，').Append(typeText);
            }

            int? carryMax = ReadCarryMaxById(itemId);
            if (carryMax.HasValue && carryMax.Value > 1)
                sb.Append("，最多携带").Append(carryMax.Value).Append('个');

            // 描述：**只认 EffectDesc**——它就是游戏详情面板 TxtEffectDesc 的唯一来源
            // （VIItemDetail.OnItemIdChange，反编译实锤），念出来与屏幕上那一行逐字一致。
            // HudEffectDesc 是 HUD 上那条**浓缩版**（同一件事换个说法，自带 \r\n 分行），
            // 只在 EffectDesc 为空时兜底，**绝不并列拼**：并列会让人听见同一件事说两遍——
            // 2026-10-11 用户实测千日醉「…恢复当前上限六成的生命，但会因醉酒踉跄片时。
            // 恢复60%最大值的生命。会因醉酒踉跄片时」，后面那两句正是 HudEffectDesc。
            // 全表口径（pb-idesc.ps1 解 pakdata\raw\ItemDesc.data）：952 行里 HudEffectDesc
            // 非空的 69 行，EffectDesc **全都非空**，即并列拼接从来没补充过任何新信息；
            // 0 行是"只有 HUD、没有面板文字"，所以降级成兜底不丢一个字。
            // 不读 BriefDesc/Desc——它们是背景故事/台词（金花玉萼实锤：Brief=黄袍员外卖货台词），
            // 拼进来会串（2026-08-31 用户实测念出台词）。
            string? desc = null;
            if (item != null)
            {
                var eff = B1WidgetResolvers.CleanEquipName(item.EffectDesc);
                if (!string.IsNullOrEmpty(eff)) desc = eff;
                else
                {
                    var hud = B1WidgetResolvers.CleanEquipName(item.HudEffectDesc);
                    if (!string.IsNullOrEmpty(hud)) desc = hud;
                }
            }
            if (!string.IsNullOrEmpty(desc)) sb.Append('。').Append(desc);
            else
            {
                // 非装备物品四字段都无效果文字时的最后兜底：读详情面板 TxtEffectDesc。
                // 注意面板在部分商店会滞后成上一个商品（石中人沽取实锤），这里只作最后手段，
                // 读不到就报"没有描述"，不再自拼。
                var panelDesc = ReadPanelEffectDesc(topPage);
                if (!string.IsNullOrEmpty(panelDesc)) sb.Append('。').Append(panelDesc);
                else sb.Append("。该物品没有描述");
            }

            var buyHint = ReadBuyHint(_focusedGoods);
            if (buyHint != null) sb.Append('，').Append(buyHint);
            return sb.ToString();
        }
        catch { return null; }
    }

    /// <summary>按商品 ID 读携带上限（与 ReadCarryMax 同源，但直接用 ID，不走滞后的 ActiveGoods）。</summary>
    static int? ReadCarryMaxById(int itemId)
    {
        try
        {
            if (itemId <= 0) return null;
            var desc = GameDBRuntime.GetItemDesc(itemId);
            var f = desc?.GetType().GetField("carryMax_", _flags);
            var v = f?.GetValue(desc);
            return v is int i ? i : null;
        }
        catch { return null; }
    }

    /// <summary>读详情面板 TxtEffectDesc（2026-08-31）：数据表四字段都无效果文字时的最后兜底。
    /// 面板在部分商店会滞后成上一个商品（石中人沽取实锤），读到的效果不一定对应当前聚焦商品，
    /// 只作最后手段，读不到由调用方报"没有描述"。</summary>
    static string? ReadPanelEffectDesc(GSUIPage topPage)
    {
        try
        {
            var detail = topPage.GetType().GetField("BIItemDetail", _flags)?.GetValue(topPage) as UUserWidget;
            if (detail == null || !detail.IsValidLowLevel()) return null;
            var root = WidgetTreeDumper.GetWidgetTreeRoot(detail);
            if (root == null) return null;
            var t = ReadTreeText(root, "TxtEffectDesc");
            return string.IsNullOrEmpty(t) ? null : t;
        }
        catch { return null; }
    }

    /// <summary>
    /// 披挂铸造/装备商店选中商品详情（2026-08-14 适配）：
    /// UIEquipShop.DataStore（DSEquipShop）.EquipDetailCompare（DSEquipDetailCompare）
    /// .SelectEquipDetail（DSEquipDetail）——GoodsId=商品装备 ID / AttrEffectId=属性 /
    /// CostItemList=锻造材料（游戏实时计算，含灵蕴与已有数量）/ SuitDetail=套装。
    /// 返回"名字。品阶。属性。需要：材料x个（已有y）。套装：XX。N件套：效果。描述"。
    /// </summary>
    static string? GetEquipShopDescription(GSUIPage topPage)
    {
        try
        {
            var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
            var cmp = ds?.GetType().GetField("EquipDetailCompare", _flags)?.GetValue(ds);
            var select = cmp?.GetType().GetField("SelectEquipDetail", _flags)?.GetValue(cmp);
            if (select == null)
            {
                // 交叉路径：页面级视图 VIEquipDetailCompare.DataStore
                var viewCmp = topPage.GetType().GetField("EquipDetailCompare", _flags)?.GetValue(topPage);
                var viewDs = viewCmp?.GetType().GetField("DataStore", _flags)?.GetValue(viewCmp);
                select = viewDs?.GetType().GetField("SelectEquipDetail", _flags)?.GetValue(viewDs);
                if (select == null) return null;
            }

            // 装备 ID 读取（2026-08-14 诊断实锤）：商店页（UIEquipShop）详情里
            // GoodsId=商店条目ID（210103 号段）≠ 装备ID（ItemId=11703 才是）——
            // 武器页 GoodsId 才是武器 ID，商店页 GoodsId 语义不同，必须 ItemId 优先。
            int equipId = ReadBiPropInt(select.GetType().GetField("ItemId", _flags)?.GetValue(select)) ?? 0;
            if (equipId <= 0)
                equipId = ReadBiPropInt(select.GetType().GetField("GoodsId", _flags)?.GetValue(select)) ?? 0;
            if (equipId <= 0) return null;

            var name = BagItemTracker.ResolveEquipName(equipId);
            if (string.IsNullOrEmpty(name)) return null;

            var parts = new List<string> { name! };

            // 品阶（2026-09-28 补）：09-19 那批只补了行囊/披挂页，铸造页一直不念品阶，
            // 而"名字完全一样的两套套装只能靠品阶区分"在铸造页同样成立。
            // 口径与行囊/披挂页一致：紧跟在名字后面（游戏详情面板里品阶就是名字上面那一行）。
            var tier = NpcInteractAnnouncer.ResolveItemTier(equipId);
            if (!string.IsNullOrEmpty(tier)) parts.Add(tier!);

            // 属性（AttrEffectId → CalcEquipAttrByAttrId，与披挂页/铸造页同款链路）
            var attrText = BagItemTracker.ResolveEquipAttributeText(equipId);
            if (!string.IsNullOrEmpty(attrText)) parts.Add(attrText!);

            // 锻造材料：详情 CostItemList 实时数据 → 数据表 ShopItemDesc.CostItem 兜底
            var costText = BagItemTracker.BuildEquipCostTextFromDetail(select);
            if (string.IsNullOrEmpty(costText))
                costText = BagItemTracker.ResolveShopEquipCostText(equipId);
            if (!string.IsNullOrEmpty(costText)) parts.Add(costText!);

            // 套装效果（EquipDesc.SuitId → BGW_GameDB.GetSuitDesc，2026-08-14）
            var suitText = BagItemTracker.ResolveEquipSuitText(equipId);
            if (!string.IsNullOrEmpty(suitText)) parts.Add(suitText!);

            // 文字描述
            var desc = B1WidgetResolvers.CleanEquipName(
                GameDBRuntime.GetEquipDesc(equipId)?.EquipEffectDesc);
            if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);

            // 可购买状态（灰=售罄/上限/材料不足，2026-08-16）
            var buyHint = ReadBuyHint(ReadActiveGoods(topPage));
            if (buyHint != null) parts.Add(buyHint!);

            var text = string.Join("。", parts);
            A11yLog.Info($"[ShopAnnouncer] 披挂铸造Y键: equipId={equipId} 材料={costText ?? "无"} 套装={suitText ?? "无"} 完整={text}");
            return text;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[ShopAnnouncer] 披挂铸造详情异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>按名字读取详情面板树内文本控件内容（富文本清理：剥标记/取 txt 属性）。</summary>
    static string? ReadTreeText(UnrealEngine.UMG.UWidget root, string childName)
    {
        try
        {
            var w = WidgetTreeDumper.FindChildByName(root, childName);
            if (w == null || !w.IsValidLowLevel()) return null;
            var s = ReadWidgetTextValue(w);
            if (string.IsNullOrEmpty(s)) return null;
            // 富文本（GSRichScaleText）：<zhy id="ia" txt="实际文本">占位</> → 取 txt 属性值
            var m = System.Text.RegularExpressions.Regex.Match(s, "txt=\"([^\"]*)\"");
            if (m.Success && !string.IsNullOrEmpty(m.Groups[1].Value))
                return m.Groups[1].Value;
            // 剥掉所有 <...> 标记（如 <ItemDetail_Desc_KW>火焚</>）
            var cleaned = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
            if (!string.IsNullOrEmpty(cleaned)) return cleaned;
            return s;
        }
        catch { return null; }
    }

    /// <summary>反射读取文本控件内容（GetText/Text 属性/Content 字段）。</summary>
    static string? ReadWidgetTextValue(object w)
    {
        try
        {
            var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
            var s = m?.Invoke(w, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
            var p = w.GetType().GetProperty("Text");
            s = p?.GetValue(w)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
            var f = w.GetType().GetField("Content", _flags);
            s = f?.GetValue(w)?.ToString();
            if (!string.IsNullOrEmpty(s) && s != "None") return s;
        }
        catch { }
        return null;
    }
}
