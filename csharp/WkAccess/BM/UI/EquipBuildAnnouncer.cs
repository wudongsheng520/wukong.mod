using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 装备铸造页（UIEquipBuild / EnPageID.EquipBuild=48）朗读。
///
/// v2（2026-09-10 首轮实测后重写，用户反馈）：
/// 1. 打开页面不再播"装备铸造"——首格聚焦播报即到，页名会被它打断（实测吞字）；
/// 2. 格子朗读改「聚焦事件驱动」（商店 2026-08-27 同款方案）：BUI_Button.OnAddedToFocusPath
///    → NotifyCellFocus：CurEntryItemObj(UserObjectListEntryParams).DataStore 读物品 ID，
///    TileView.GetIndexForItem/GetColumnNum 读权威行列 → "名，X行Y格，共Z格"；零轮询延迟。
/// 3. Y 键详情只描述选中那件（SelectEquipDetail）——对比区左侧 CompareEquipDetail 是
///    「当前穿戴/持有」参照件（WearEquipUid），不是升级原料（v1 误播"X将强化为Y"，实测证伪）。
///
/// 结构（2026-09-10 结构自检实锤）：
/// - 顶层页面 = UIEquipBuild，DataStore = DSEquipBuild（15 字段：WorkingTab/SecTabList/
///   EquipDetailCompare/ItemPanelDS/CurSelectedSlotId/ItemGroupListDic/BuildEquipBagID…）
/// - 详情区 = DSEquipDetailCompare（CompareEquipDetail=参照/WearEquipUid、
///   SelectEquipDetail=选中件/TreeEquipUid、CurSelectPosition）
/// - DSEquipDetail（44 字段）：GoodsId/ItemId/Uid/IsUnlock/IsFirstBuild/IsCurForge/
///   Equiped/WearEquip/SuitDetail/CostItemList/KeyCostItemList/CurLevel/MaxLevel/AttrEffectId…
/// - 判灰方法（DSEquipBuild，存在性已实锤，暂未接线）：IsCanEquipBuild(装备ID,out 满级)/
///   IsBuildCostEnoughByTargetID
///
/// <para><b>2026-10-08 六改：100ms 轮询兜底整段删除</b>（用户要求：这一页也不许轮询）。
/// 原来那段"聚焦事件没到时由轮询按详情区选中变化补播名字"（连同它的定时器与会话首开结构自检）
/// 一并退役——本页格子播报现在**只有**聚焦事件一条路
/// （<c>BUI_Button.OnAddedToFocusPath</c> → <c>NotifyCellFocus</c>，名+行列）。
/// 热重载后补登记仍靠 <c>SceneMonitor.OnTick</c> 的 2 秒 <c>Poll()</c> 与页面激活事件，
/// 但那条路现在只判断"页面在不在台上"：不读字段、不播报、不空转。</para>
/// </summary>
public static class EquipBuildAnnouncer
{
    /// <summary>装备铸造播报触发（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static int _focusedItemId = -1;    // 最近聚焦格子物品 ID（Y 键详情兜底）
    static object? _focusedGoods;      // 最近聚焦格子的条目 DataStore
    static int _lastCellKey = -1;      // 最近播报的格子去重键（同一格不重播）
    static int _lastCellAnnounceTick;

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.EquipBuild) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听（mod 重载/卸载时调用）。六改后没有定时器可释放了。</summary>
    public static void Stop()
    {
        _active = false;
    }

    static void StopListening()
    {
        _active = false;
    }

    /// <summary>外部轮询（SceneMonitor.OnTick 每 2 秒兜底调用，热重载后事件通道缺失时补启动）。
    /// 六改后这里**只判断"这一页在不在台上"**（补登记/收摊），不再读字段、不再播报。</summary>
    public static void Poll()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null)
            {
                if (_active) StopListening();
                return;
            }

            bool isEquip = topPage.GetType().Name == "UIEquipBuild";
            if (!_active && isEquip) TryStart();
            if (!_active) return;

            if (!isEquip) StopListening();   // 页面已关闭：停止监听
        }
        catch { }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _lastCellKey = -1;
        _focusedItemId = -1;
        _focusedGoods = null;
        A11yLog.Info("[EquipBuild] 装备铸造页监听启动（聚焦事件驱动，本页零定时器）");
    }

    /// <summary>轮询体：结构自检（会话首次）+ 聚焦通道静默时的名字兜底播报。</summary>
    /// <summary>
    /// 格子聚焦入口（BUI_Button.OnAddedToFocusPath patch 调用，2026-09-10 商店同款方案）：
    /// 聚焦即播"名，X行Y格，共Z格"（空位播"空，X行Y格，共Z格"），零轮询延迟。
    /// </summary>
    public static void NotifyCellFocus(UnrealEngine.UMG.UUserWidget cell)
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;
            if (topPage.GetType().Name != "UIEquipBuild") return;
            if (!_active) TryStart();

            // 条目对象 → 物品数据（与商店同款链路：CurEntryItemObj(UserObjectListEntryParams).DataStore）
            object? entry = null;
            try
            {
                entry = cell.GetType().GetField("CurEntryItemObj",
                    _flags | System.Reflection.BindingFlags.FlattenHierarchy)?.GetValue(cell);
            }
            catch { }
            object? goods = null;
            try { goods = entry?.GetType().GetField("DataStore", _flags)?.GetValue(entry); } catch { }
            int itemId = ReadCellItemId(goods);

            // 缓存聚焦格子（Y 键详情从这读，详情区 SelectEquipDetail 兜底）
            _focusedItemId = itemId;
            _focusedGoods = goods;

            // 行列：TileView.GetIndexForItem(条目对象) 权威索引 + GetColumnNum（商店同款）
            string? posText = null;
            var pos = GetCellGridPos(topPage, entry);
            if (pos != null) posText = $"{pos.Value.Row}行{pos.Value.Col}格，共{pos.Value.Cols}格";

            // 空格子 → "空，X行Y格，共Z格"
            if (itemId <= 0)
            {
                int key = pos == null ? -2 : (pos.Value.Cols * 100 + pos.Value.Row) * 100 + pos.Value.Col;
                if (SameCellAsLast(key, 0)) return;
                var emptyText = posText != null ? $"空，{posText}" : "空";
                A11yLog.Info($"[EquipBuild] 空格(聚焦): {emptyText}");
                OnAnnounce?.Invoke(emptyText);
                return;
            }

            var name = ResolveCellName(itemId);
            if (string.IsNullOrEmpty(name))
            {
                A11yLog.Info($"[EquipBuild] 格子无名: itemId={itemId}（goods 类型={goods?.GetType().Name ?? "null"}）");
                return;
            }

            int cellKey = pos == null ? itemId : (pos.Value.Cols * 100 + pos.Value.Row) * 100 + pos.Value.Col;
            if (SameCellAsLast(cellKey, itemId)) return;

            var text = name!;
            if (posText != null) text += $"，{posText}";
            A11yLog.Info($"[EquipBuild] 格子(聚焦): {text}");
            OnAnnounce?.Invoke(text);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[EquipBuild] 聚焦处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>同一格子去重（1.5s 内同键不重播；重开页面键已复位）。</summary>
    static bool SameCellAsLast(int key, int itemId)
    {
        int now = Environment.TickCount;
        if (_lastCellKey == key && now - _lastCellAnnounceTick < 1500) return true;
        _lastCellKey = key;
        _lastCellAnnounceTick = now;
        return false;
    }

    /// <summary>
    /// 当前选中装备详情（Y 键调用）。只描述选中那件（SelectEquipDetail）——
    /// v1 误把对比区左侧（当前穿戴/持有参照件）当"升级前"，播"X将强化为Y"，用户实测证伪
    /// （两件独立装备）。字段缺失时回退聚焦格子缓存（名+属性+描述，无材料）。
    /// 2026-09-28：补品阶（名字后）与套装效果（属性后），与行囊/披挂页、铸造页口径统一
    /// ——此前这一页只有 名字/属性/状态/材料/描述，品阶和套装都念不出来。
    /// </summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            if (topPage.GetType().Name != "UIEquipBuild") return null;

            var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
            if (ds == null) return null;

            // ── 详情区选中件（目标=当前浏览的格子对应详情）──
            var cmp = ReadField(ds, "EquipDetailCompare");
            var selectDetail = cmp == null ? null : ReadField(cmp, "SelectEquipDetail");
            int selectId = ReadGoodsId(selectDetail);
            if (selectId <= 0) selectId = _focusedItemId;
            if (selectId <= 0) return null;

            var name = ResolveCellName(selectId);
            if (string.IsNullOrEmpty(name)) return null;

            var parts = new List<string> { name! };

            // ── 品阶（2026-09-28 补：与行囊/披挂页同款链路，紧跟名字）──
            try
            {
                var tier = NpcInteractAnnouncer.ResolveItemTier(selectId);
                if (!string.IsNullOrEmpty(tier)) parts.Add(tier!);
            }
            catch { }

            // ── 属性（装备表 AttrEffectId 链路）──
            try
            {
                var attrText = BagItemTracker.ResolveEquipAttributeText(selectId);
                if (!string.IsNullOrEmpty(attrText)) parts.Add(attrText!);
            }
            catch { }

            // ── 套装效果（2026-09-28 补：头冠/衣甲/臂甲/腿甲才有，其余查出来是空）──
            try
            {
                var suitText = BagItemTracker.ResolveEquipSuitText(selectId);
                if (!string.IsNullOrEmpty(suitText)) parts.Add(suitText!);
            }
            catch { }

            // ── 状态（选中件详情有数据才读）──
            bool hasDetail = selectDetail != null && selectId == ReadGoodsId(selectDetail);
            if (hasDetail)
            {
                // 2026-09-10 用户实机校正：该页实为披挂强化，"首次铸造"(IsFirstBuild) 误导已删
                if (!ReadFieldBool(selectDetail, "IsUnlock")) parts.Add("未解锁");
                if (ReadFieldBool(selectDetail, "Equiped")) parts.Add("已装备");

                // 强化材料（口播："强化需要：蚕丝3个（已有5），灵蕴2700（已有15907，不足）"）
                try
                {
                    var costText = BagItemTracker.BuildEquipCostTextFromDetail(selectDetail);
                    if (!string.IsNullOrEmpty(costText))
                        parts.Add("强化需要：" + StripNeedPrefix(costText!));
                }
                catch { }
                try
                {
                    var keyText = BagItemTracker.BuildKeyCostTextFromDetail(selectDetail);
                    if (!string.IsNullOrEmpty(keyText)) parts.Add(keyText!);
                }
                catch { }
            }
            else
            {
                A11yLog.Info($"[EquipBuild] Y键详情: 详情区未就绪，走格子缓存 itemId={selectId}");
            }

            // ── 文字描述 ──
            try
            {
                var desc = B1WidgetResolvers.CleanEquipName(
                    GameDBRuntime.GetEquipDesc(selectId)?.EquipEffectDesc);
                if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);
            }
            catch { }

            var text = parts.Count > 0 ? string.Join("。", parts) : null;
            // 留痕（2026-09-28：与行囊/披挂页、铸造页同款，一次按键一行）
            A11yLog.Info($"[EquipBuild] 装备Y键: equipId={selectId} 完整={text}");
            return text;
        }
        catch { return null; }
    }

    /// <summary>去掉材料文本的前缀"需要："（重拼"强化需要：…"，2026-09-10）。</summary>
    static string StripNeedPrefix(string s)
        => s.StartsWith("需要：", StringComparison.Ordinal) ? s.Substring(3) : s;

    // ── 反射工具 ──

    static object? ReadField(object? obj, string name)
    {
        try
        {
            return obj?.GetType().GetField(name, _flags)?.GetValue(obj);
        }
        catch { return null; }
    }

    static bool ReadFieldBool(object? obj, string name)
    {
        try
        {
            var v = ReadField(obj, name);
            if (v is bool b) return b;
            return ReadBiPropInt(v) == 1;
        }
        catch { return false; }
    }

    /// <summary>从 DSEquipDetail 读 GoodsId（GSUIBiProp 包装；兜底 ItemId）。</summary>
    static int ReadGoodsId(object? detail)
    {
        if (detail == null) return 0;
        var v = ReadBiPropInt(ReadField(detail, "GoodsId"));
        if (v.HasValue && v.Value > 0) return v.Value;
        return ReadBiPropInt(ReadField(detail, "ItemId")) ?? 0;
    }

    /// <summary>格子条目 DataStore → 物品/装备 ID（EquipId/GoodsId/ItemId 族，BiProp 或裸 int）。</summary>
    static int ReadCellItemId(object? goods)
    {
        if (goods == null) return 0;
        foreach (var field in new[] { "EquipId", "_EquipId", "GoodsId", "ItemId", "_ItemId" })
        {
            var v = ReadBiPropInt(ReadField(goods, field));
            if (v.HasValue && v.Value > 0) return v.Value;
            var raw = ReadField(goods, field);
            if (raw is int i && i > 0) return i;
        }
        return 0;
    }

    /// <summary>装备名（装备表优先，物品表兜底）。</summary>
    static string? ResolveCellName(int id)
    {
        if (id <= 0) return null;
        try
        {
            var equip = BagItemTracker.ResolveEquipName(id);
            if (!string.IsNullOrEmpty(equip)) return equip;
            return BagItemTracker.ResolveItemName(id);
        }
        catch { return null; }
    }

    /// <summary>当前聚焦格子行列：TileView.GetIndexForItem(条目对象) 权威索引（商店 2026-08-27
    /// 反编译同款）；列数 GetColumnNum。定位不到返回 null（调用方不加行列）。</summary>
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
                var giam = tv.GetType().GetMethod("GetItemAt", new[] { typeof(int) });
                if (giam != null)
                {
                    for (int i = 0; i < 64; i++)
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
        catch { return null; }
    }

    /// <summary>GSUIBiProp`1 包装取值（Value 属性 → MValue 字段；bool/int 通用）。</summary>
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
            if (v is int i) return i;
            if (v is bool b) return b ? 1 : 0;
            return null;
        }
        catch { return null; }
    }
}
