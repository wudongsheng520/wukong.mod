using WkAccess.A11y;
using WkAccess.A11y.UE;
using CommB1;

namespace WkAccess.BM.UI;

/// <summary>
/// 背包物品/装备/天赋跟踪器 — 记录当前聚焦的可读对象，供"查看描述"（Y 键）等手动触发功能使用。
/// 每次聚焦实时更新（不缓存数据），天然免疫物品消耗/更换导致的数据过期。
/// </summary>
public static class BagItemTracker
{
    /// <summary>当前聚焦对象的类型</summary>
    public enum BagFocusKind
    {
        None,     // 未聚焦到可读对象
        BagItem,  // 行囊物品（含随身之物）
        Equip,    // 披挂装备（含珍玩槽）
        Talent,   // 修行天赋/技能
        SoulSkill,// 精魄（披挂页精魄槽/更换精魄列表，2026-08-14）
    }

    static BagFocusKind _currentKind = BagFocusKind.None;
    static int _currentItemId;    static int _currentEquipId;
    static int _currentTalentId;
    static int _currentSoulSkillId;

    /// <summary>此刻聚焦的是不是披挂页的**葫芦槽**（<c>EEquipSlotType.EquipHulu</c>，槽位号 8）。
    /// 2026-12-14 加：葫芦要额外念「当前装的酒 + 背景典故」两段，其它装备不念
    /// （见 <see cref="AppendGourdExtras"/>）。只在 <see cref="UpdateFromEquipSlot"/> 里更新。</summary>
    static bool _isGourdSlot;

    /// <summary>当前聚焦背包物品的 ID（行囊物品/随身之物）</summary>
    public static int CurrentItemId => _currentItemId;

    /// <summary>当前聚焦精魄的 ID（披挂页精魄槽/更换精魄列表，2026-08-14）</summary>
    public static int CurrentSoulSkillId => _currentSoulSkillId;

    /// <summary>当前聚焦天赋的 ID（0＝此刻焦点不是天赋）。与 <see cref="ResolveCurrentName"/> 取的是
    /// <b>同一个</b> id（同走 <see cref="CurrentTalentIdOrReload"/>：变身/rank 天赋聚焦时容器名解析不到，
    /// 用页面上的 CurSelectedTalent 兜底），供 Y 键句尾补报"能不能学"用（见 <see cref="TalentLearnGate"/>）。</summary>
    public static int CurrentTalentId
        => _currentKind == BagFocusKind.Talent ? CurrentTalentIdOrReload() : 0;

    /// <summary>清除跟踪状态（离开行囊/披挂界面时调用，避免 Y 键读到残留对象）</summary>
    public static void Clear()
    {
        _currentKind = BagFocusKind.None;
        _currentItemId = 0;
        _currentEquipId = 0;
        _currentTalentId = 0;
        _currentSoulSkillId = 0;
    }

    /// <summary>聚焦行囊物品格时调用：解析并记录物品 ID</summary>
    public static void UpdateFromSlot(UUserWidget w)
    {
        _currentKind = BagFocusKind.BagItem;
        _currentEquipId = 0;
        _currentTalentId = 0;
        _currentItemId = TryGetItemId(w);
    }

    /// <summary>聚焦随身之物快捷槽时调用：解析并记录物品 ID</summary>
    public static void UpdateFromQuickSlot(UUserWidget w)
    {
        _currentKind = BagFocusKind.BagItem;
        _currentEquipId = 0;
        _currentTalentId = 0;
        _currentItemId = TryGetQuickItemId(w);
    }

    /// <summary>聚焦披挂装备/珍玩槽时调用：解析并记录装备 ID</summary>
    public static void UpdateFromEquipSlot(UUserWidget w)
    {
        _currentKind = BagFocusKind.Equip;
        _currentItemId = 0;
        _currentTalentId = 0;
        _currentSoulSkillId = 0;
        _currentEquipId = TryGetEquipId(w);
        _isGourdSlot = IsGourdSlotWidget(w);   // 葫芦槽走额外两段（当前酒 / 背景典故，2026-12-14）
    }

    /// <summary>这个格子是不是披挂页的葫芦槽（控件名 <c>BI_EquipSlotItem_8</c> =
    /// <c>EEquipSlotType.EquipHulu</c>；见 <see cref="EquipLayout"/> 的行4 布局）。</summary>
    static bool IsGourdSlotWidget(UUserWidget w)
    {
        try
        {
            var name = w.GetFName().ToString();
            if (string.IsNullOrEmpty(name) || !name.Contains("SlotItem_")) return false;
            return B1WidgetResolvers.ParseSlotIndex(name) == (int)EEquipSlotType.EquipHulu;
        }
        catch { return false; }
    }

    /// <summary>聚焦精魄槽时调用：解析并记录精魄 ID（2026-08-14 适配：披挂页法宝旁的
    /// 精魄槽，EEquipSlotType.SoulSkill=7；精魄数据在 Wear.WearSoulSkill.SoulSkillId）。</summary>
    public static void UpdateFromSoulSkillSlot(UUserWidget w)
    {
        _currentKind = BagFocusKind.SoulSkill;
        _currentItemId = 0;
        _currentEquipId = 0;
        _currentTalentId = 0;
        _currentSoulSkillId = TryGetSoulSkillIdFromSlot(w);
    }

    /// <summary>聚焦精魄条目时调用：直接记录已解析出的精魄 ID
    /// （更换精魄列表/二级替换页条目，2026-08-14）。</summary>
    public static void UpdateFromSoulSkillEntry(int soulSkillId)
    {
        _currentKind = BagFocusKind.SoulSkill;
        _currentItemId = 0;
        _currentEquipId = 0;
        _currentTalentId = 0;
        _currentSoulSkillId = soulSkillId;
    }

    /// <summary>聚焦二级替换列表条目时调用：直接记录已解析出的装备 ID
    /// （2026-08-09 修复：动态条目名含实例编号，槽位解析拿不到 ID → Y 键无描述）。</summary>
    public static void UpdateFromEquipEntry(int itemId)
    {
        _currentKind = BagFocusKind.Equip;
        _currentItemId = 0;
        _currentTalentId = 0;
        _currentEquipId = itemId;
    }

    /// <summary>通用条目数据对象更新 tracker（2026-08-13 修复：葫芦替换页条目类名未注册
    /// extractor，UIScreenTextProvider 通用兜底能解析 ID/名字但不更新 tracker →
    /// 替换页里光标切换装备后 Y 键仍读旧装备）。装备/物品按数据对象类型或 ID 归属判定。
    /// 2026-08-14 再修：精魄判定提到最前——更换精魄条目数据是 DSEquipSlot 包装（内含
    /// SoulSkillSlot(DSRoleSoulSkill)），原顺序被装备分支抢先命中 → Y 键误走装备表。</summary>
    public static void UpdateFromDataStore(object? ds, int itemId)
    {
        try
        {
            if (ds == null || itemId <= 0) return;
            var typeName = ds.GetType().Name;
            if (typeName is "DSRoleSoulSkill"
                || (GameDBRuntime.GetEquipDesc(itemId) == null
                    && GameDBRuntime.GetSoulSkillDesc(itemId) != null))
            {
                // 精魄（2026-08-14）：更换精魄列表条目/精魄槽数据 → 精魄 kind，Y 键走精魄描述
                _currentKind = BagFocusKind.SoulSkill;
                _currentEquipId = 0;
                _currentItemId = 0;
                _currentTalentId = 0;
                _currentSoulSkillId = itemId;
            }
            else if (typeName is "DSRoleEquip" or "DSEquipSlot" or "DSAccessoryProp"
                     || GameDBRuntime.GetEquipDesc(itemId) != null)
            {
                _currentKind = BagFocusKind.Equip;
                _currentItemId = 0;
                _currentTalentId = 0;
                _currentSoulSkillId = 0;
                _currentEquipId = itemId;
            }
            else if (typeName is "DSRoleItem" or "DSShortcutItem"
                     || GameDBRuntime.GetItemDesc(itemId) != null)
            {
                _currentKind = BagFocusKind.BagItem;
                _currentEquipId = 0;
                _currentTalentId = 0;
                _currentSoulSkillId = 0;
                _currentItemId = itemId;
            }
        }
        catch { }
    }

    /// <summary>按商品 ID 更新 tracker（2026-08-13：披挂铸造/装备商店页切分类后格子聚焦事件
    /// 延迟 1-2 秒才触发，期间 Y 键读旧分类残留——商店轮询每 100ms 已读到当前选中商品，
    /// 直接同步 tracker 让 Y 键立即正确）。装备/物品按 ID 归属判定。</summary>
    public static void UpdateFromShopGoods(int itemId)
    {
        try
        {
            if (itemId <= 0) return;
            if (GameDBRuntime.GetEquipDesc(itemId) != null)
            {
                _currentKind = BagFocusKind.Equip;
                _currentItemId = 0;
                _currentTalentId = 0;
                _currentEquipId = itemId;
            }
            else if (GameDBRuntime.GetItemDesc(itemId) != null)
            {
                _currentKind = BagFocusKind.BagItem;
                _currentEquipId = 0;
                _currentTalentId = 0;
                _currentItemId = itemId;
            }
        }
        catch { }
    }

    /// <summary>聚焦修行天赋条目时调用：解析并记录天赋 ID</summary>
    public static void UpdateFromTalentSlot(UUserWidget w)
    {
        _currentKind = BagFocusKind.Talent;
        _currentItemId = 0;
        _currentEquipId = 0;
        _currentTalentId = TryGetTalentId(w);
    }

    /// <summary>
    /// 从行囊格子控件解析物品 ID。
    /// 链路：格子控件 → CurEntryItemObj(UserObjectListEntryParams) → DataStore(DSRoleItem) → ItemId
    /// </summary>
    public static int TryGetItemId(UUserWidget w)
    {
        return TryGetIdFromDataStore(TryGetEntryDataStore(w));
    }

    /// <summary>
    /// 从列表条目控件解析"条目数据对象"。
    /// 链路：条目控件 → CurEntryItemObj(UserObjectListEntryParams) → DataStore。
    /// 行囊/披挂二级替换列表/随身之物等 TileView 列表条目通用（USharp 包装字段，反射读取）。
    /// </summary>
    public static object? TryGetEntryDataStore(UUserWidget w)
    {
        try
        {
            var entryField = w.GetType().GetField("CurEntryItemObj",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var entry = entryField?.GetValue(w);
            if (entry == null) return null;

            var dsField = entry.GetType().GetField("DataStore",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return dsField?.GetValue(entry);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 从条目数据对象解析物品/装备 ID（按运行时类型名分派，兼容各列表数据源）：
    /// DSRoleItem.ItemId / DSShortcutItem.ItemId / DSAccessoryProp.Id /
    /// DSEquipSlot.EquipSlot(DSRoleEquip).EquipId / DSRoleEquip.EquipId / DSRoleSoulSkill.SoulSkillId。
    /// </summary>
    public static int TryGetIdFromDataStore(object? ds)
    {
        if (ds == null) return 0;
        try
        {
            var typeName = ds.GetType().Name;
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

            switch (typeName)
            {
                case "DSRoleItem":
                case "DSShortcutItem":
                case "DSRoleEquip":
                case "DSAccessoryProp":
                    var id = ReadIntProperty(ds, typeName == "DSAccessoryProp" ? "Id" : "ItemId")
                             ?? ReadIntProperty(ds, "EquipId")
                             ?? ReadIntField(ds, "_ItemId")
                             ?? ReadIntField(ds, "_EquipId")
                             ?? ReadIntField(ds, "_Id");
                    return id != null && id > 0 ? id.Value : 0;
                case "DSRoleSoulSkill":
                    var soulId = ReadIntProperty(ds, "SoulSkillId") ?? ReadIntField(ds, "_SoulSkillId");
                    return soulId != null && soulId > 0 ? soulId.Value : 0;
                case "DSEquipSlot":
                    // 槽位数据：EquipSlot(DSRoleEquip) → EquipId
                    var equipField = ds.GetType().GetField("EquipSlot", flags);
                    if (equipField?.GetValue(ds) is object inner)
                        return TryGetIdFromDataStore(inner);
                    var soulField = ds.GetType().GetField("SoulSkillSlot", flags);
                    if (soulField?.GetValue(ds) is object inner2)
                        return TryGetIdFromDataStore(inner2);
                    return 0;
                case "DSGoodsItem":
                    // 披挂铸造/装备商店商品条目（2026-08-13 探针实测：ItemId 是 GSUIBiProp 字段，
                    // 通用 default 分支只查属性/_ItemId 字段会漏 → 格子聚焦提取为空、名字靠商店
                    // 轮询延迟播报、Y 键 tracker 无记录）
                    var goodsId = ReadIntProperty(ds, "ItemId") ?? ReadIntField(ds, "ItemId");
                    return goodsId != null && goodsId > 0 ? goodsId.Value : 0;
                case "DSRoleWine":
                    // 酒升阶页格子条目（2026-08-14 反编译实锤：WineId 公开 int 属性 /
                    // _WineId 私有 GSUIBiProp 字段；default 分支只认 ItemId/EquipId 全漏
                    // → 酒格子聚焦 ID 恒 0、名字恒读不出（用户实测"一个都没播报"））
                    var wineId = ReadIntProperty(ds, "WineId") ?? ReadIntField(ds, "_WineId");
                    return wineId != null && wineId > 0 ? wineId.Value : 0;
                case "DSUniqueItem`1":
                    // 泡制更换子视图（WineConfig/MatConfig）列表条目包装（2026-08-14 反编译
                    // 实锤：Uid + Item(T) 两个公开字段，真实数据在 Item 里，可能再包一层
                    // 或直接是 DSRoleWine/DSRoleItem）→ 递归解包
                    var itemField = ds.GetType().GetField("Item", flags);
                    if (itemField?.GetValue(ds) is object innerItem)
                        return TryGetIdFromDataStore(innerItem);
                    return 0;
                default:
                    return ReadIntProperty(ds, "ItemId") ?? ReadIntProperty(ds, "EquipId")
                           ?? ReadIntField(ds, "_ItemId") ?? ReadIntField(ds, "_EquipId") ?? 0;
            }
        }
        catch
        {
            return 0;
        }
    }

    static int? ReadIntProperty(object obj, string name)
    {
        try
        {
            var p = obj.GetType().GetProperty(name);
            return p?.GetValue(obj) is int v && v > 0 ? v : null;
        }
        catch { return null; }
    }

    /// <summary>沿继承链查找字段（2026-08-14：DSCostItem.ItemId 声明在基类 DSShowTips，
    /// GetField 默认不搜基类 → 必须逐层 BaseType 查找，否则材料读不到）。</summary>
    static object? GetFieldInHierarchy(object obj, string name)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            for (var t = obj.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, flags);
                if (f != null) return f.GetValue(obj);
            }
        }
        catch { }
        return null;
    }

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
                var f = prop.GetType().GetField("MValue",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (f != null) { try { v = f.GetValue(prop); } catch { } }
            }
            if (v is int i) return i;
            return null;
        }
        catch { return null; }
    }

    static bool ReadBoolProp(object? prop)
    {
        if (prop == null) return false;
        try
        {
            var p = prop.GetType().GetProperty("Value");
            var v = p?.GetValue(prop);
            if (v is bool b) return b;
            var f = prop.GetType().GetField("MValue",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            v = f?.GetValue(prop);
            return v is bool b2 && b2;
        }
        catch { return false; }
    }

    /// <summary>
    /// 判断成本条目是否已被游戏隐藏（2026-08-16 灵蕴重复播报根因）：
    /// 详情 CostItemList（GSUIBiList）在切换精魄/装备时复用旧 DSCostItem 条目，
    /// 对多余条目只调 SetCanVisable(false) 而不从 ValueList 移除——旧条目仍留在列表里。
    /// 不按 CanVisable 过滤会把上一个目标的成本（常为同样的灵蕴）再读一遍。
    /// 游戏自身 GetIsShowCost 也只认 CanVisable 字段（反编译 IL 实锤）。
    /// </summary>
    static bool IsCostItemHidden(object? item)
    {
        if (item == null) return false;
        try
        {
            var prop = GetFieldInHierarchy(item, "CanVisable");
            if (prop == null) return false;   // 读不到字段时当作可见，避免误吞正常成本
            var p = prop.GetType().GetProperty("Value");
            if (p?.GetValue(prop) is bool b) return !b;
            var f = prop.GetType().GetField("MValue",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return f?.GetValue(prop) is bool b2 && !b2;
        }
        catch { return false; }
    }

    static int GetIntField(object? obj, string name)
    {
        try
        {
            var v = GetFieldInHierarchy(obj, name);
            return v is int i ? i : 0;
        }
        catch { return 0; }
    }

    static int? ReadIntField(object obj, string name)
    {
        try
        {
            var f = obj.GetType().GetField(name,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var v = f?.GetValue(obj);
            if (v is int iv && iv > 0) return iv;
            // GSUIBiProp`1<int> 包装：先取 .Value/.GetValue()
            if (v != null)
            {
                var prop = v.GetType().GetProperty("Value");
                if (prop?.GetValue(v) is int pv && pv > 0) return pv;
                var m = v.GetType().GetMethod("GetValue", Type.EmptyTypes);
                if (m?.Invoke(v, null) is int mv && mv > 0) return mv;
            }
            return null;
        }
        catch { return null; }
    }

    /// <summary>从随身之物快捷槽解析物品 ID（兄弟序号 → ShortcutsList.Position）</summary>
    static int TryGetQuickItemId(UUserWidget w)
    {
        try
        {
            var pos = B1WidgetResolvers.GetQuickItemPosition(w) - 1;
            if (pos < 0 || GSG.GamePlayer == null) return 0;
            foreach (var s in GSG.GamePlayer.Actor.Wear.ShortcutsList.ValueList)
            {
                if (s.Position == pos && s.ItemId > 0) return s.ItemId;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>从披挂装备/珍玩槽解析装备 ID（FName 槽位 → EquipList.Position / Accessorylist.Pos → Id）</summary>
    static int TryGetEquipId(UUserWidget w)
    {
        try
        {
            var name = w.GetFName().ToString();
            var idx = B1WidgetResolvers.ParseSlotIndex(name);
            if (idx < 0 || GSG.GamePlayer == null) return 0;

            var slotType = (EEquipSlotType)idx;
            // 精魄槽（EEquipSlotType.SoulSkill=7）：精魄独立存于 Wear.WearSoulSkill
            // （2026-08-14 反编译实锤：DSActorWear._WearSoulSkill / DSWearSoulSkill.SoulSkillId）
            if (slotType == EEquipSlotType.SoulSkill)
                return TryGetSoulSkillIdFromSlot(w);
            // 珍玩槽：饰品独立存于 WearAccessory.Accessorylist（Pos = 槽位索引 - 9）
            if (slotType >= EEquipSlotType.EquipAccessory && slotType < EEquipSlotType.QuickItem)
            {
                var accPos = idx - 9;
                foreach (var a in GSG.GamePlayer.Actor.Wear.WearAccessory.Accessorylist.ValueList)
                {
                    if (a.Pos == accPos) return a.Id;
                }
                return 0;
            }

            var position = DSEquipMain.GetEquipTypeBySlotType(slotType);
            foreach (var ew in GSG.GamePlayer.Actor.Wear.EquipList.ValueList)
            {
                if (ew.Position == position) return ew.Id;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>从精魄槽解析精魄 ID（Wear.WearSoulSkill.SoulSkillId：
    /// 公开属性 getter 直读 mData，兜底 _SoulSkillId 绑定包装字段）。</summary>
    static int TryGetSoulSkillIdFromSlot(UUserWidget w)
    {
        try
        {
            if (GSG.GamePlayer == null) return 0;
            var wearSoul = GSG.GamePlayer.Actor.Wear.WearSoulSkill;
            if (wearSoul == null) return 0;
            var p = wearSoul.GetType().GetProperty("SoulSkillId");
            var v = p?.GetValue(wearSoul);
            if (v is int i && i > 0) return i;
            var f = wearSoul.GetType().GetField("_SoulSkillId",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var fv = f?.GetValue(wearSoul);
            if (fv is int fi && fi > 0) return fi;
            // GSUIBiProp 包装
            if (fv != null)
            {
                var prop = fv.GetType().GetProperty("Value");
                if (prop?.GetValue(fv) is int pv && pv > 0) return pv;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>
    /// 从天赋条目父级容器名解析天赋 ID（常规天赋 TalentItemCon_{id}）。
    /// 变身/rank 天赋容器名是 Con_{idx}（无 id）→ 返回 0，Y 键时由
    /// ResolveCurrentName/Description 重新读 CurSelectedTalent 补上。
    /// </summary>
    static int TryGetTalentId(UUserWidget w)
    {
        try
        {
            var parent = w.GetParent();
            while (parent != null && parent.IsValidLowLevel())
            {
                var fname = parent.GetFName().ToString();
                if (fname.StartsWith("TalentItemCon_"))
                {
                    if (int.TryParse(fname.Substring("TalentItemCon_".Length), out var cid))
                        return cid;
                }
                parent = parent.GetParent();
            }
        }
        catch { }
        return 0;
    }

    /// <summary>解析当前聚焦对象的名称（实时查询）</summary>
    public static string? ResolveCurrentName()
    {
        switch (_currentKind)
        {
            case BagFocusKind.BagItem: return ResolveItemName(_currentItemId);
            case BagFocusKind.Equip: return ResolveEquipName(_currentEquipId);
            case BagFocusKind.Talent: return ResolveTalentName(CurrentTalentIdOrReload());
            case BagFocusKind.SoulSkill: return ResolveSoulSkillName(_currentSoulSkillId);
            default: return null;
        }
    }

    /// <summary>此刻焦点是不是披挂页的葫芦槽（2026-12-14，当前酒/泡酒物那条链路用）。</summary>
    public static bool IsGourdSlotFocused => _isGourdSlot;

    /// <summary>解析当前聚焦对象的描述（实时查询）</summary>
    public static string? ResolveCurrentDescription()
    {
        switch (_currentKind)
        {
            case BagFocusKind.BagItem: return ResolveItemDescription(_currentItemId);
            // 葫芦槽（2026-12-14）：先走通用装备描述，再补「当前装的酒」和「背景典故」两段
            // （用户要求"锁听即锁见"：面板上显出来的那两行就得念；背景那句面板上不显示，
            //  但它是这条物品唯一有味道的文字，用户拍板一起念）。
            case BagFocusKind.Equip: return _isGourdSlot
                ? AppendGourdExtras(ResolveEquipDescription(_currentEquipId), _currentEquipId)
                : ResolveEquipDescription(_currentEquipId);
            case BagFocusKind.Talent: return ResolveTalentDescription(CurrentTalentIdOrReload());
            case BagFocusKind.SoulSkill: return ResolveSoulSkillDescription(_currentSoulSkillId);
            default: return null;
        }
    }

    /// <summary>葫芦槽的额外两段（2026-12-14）：
    /// <b>① 当前装的酒</b>——读披挂页葫芦面板（<c>GourdDetail.WineDesc</c>）上那两行，
    /// 面板没显示就不念（免得念上一次的残留）；<b>② 背景典故</b>——物品表 <c>BriefDesc</c>
    /// （如「他就把那葫芦都倾出来，就都吃了，如吃炒豆相似。」），屏幕上不显示，按用户要求补。
    /// 两段都没有就原样返回通用描述，绝不硬编。
    /// <para><b>实机 2026-12-14 查清的底</b>：上清宝葫芦（ID 18010）物品表的
    /// EffectDesc / Desc / TypeName / HudEffectDesc <b>全是空</b>，装备表的 EquipEffectDesc 也空，
    /// 面板上「葫芦说明」那一格（<c>TxtHuluDesc</c>）同样是空的——游戏自己就没写功能说明；
    /// 表里唯一有字的是 <c>BriefDesc</c>（就是上面那句），面板上显出来的只有盛酒量与当前酒。</para></summary>
    static string? AppendGourdExtras(string? baseText, int gourdId)
    {
        try
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(baseText)) parts.Add(baseText!);

            var wine = ReadGourdWineText();
            if (!string.IsNullOrEmpty(wine)) parts.Add(wine!);

            var soak = ReadGourdSoakText();
            if (!string.IsNullOrEmpty(soak)) parts.Add(soak!);

            var brief = B1WidgetResolvers.CleanRichText(
                B1WidgetResolvers.ResolveFText(GameDBRuntime.GetItemDesc(gourdId)?.BriefDesc));
            if (!string.IsNullOrEmpty(brief)
                && !parts.Contains(brief!, StringComparer.Ordinal)) parts.Add(brief!);

            var text = parts.Count > 0 ? string.Join("。", parts) : null;
            A11yLog.Info($"[BagItemTracker] 葫芦附加: 酒={wine ?? "无"} 泡酒物={soak ?? "无"} "
                          + $"背景={brief ?? "无"} → 完整={text ?? "无"}");
            return text;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BagItemTracker] 葫芦附加异常: {ex.GetType().Name}: {ex.Message}");
            return baseText;
        }
    }

    /// <summary>葫芦的「当前酒」与「泡酒物」（2026-12-14 第二版：改读**数据层**，不再依赖面板）：
    /// 当前酒 = <c>GSG.GamePlayer.Actor.Wear.WineId</c>（实机 2026-12-14 探针实锤 = 2007）；
    /// 泡酒物 = 背包酒列表 <c>Bag.WineList</c> 里 WineId 对上的那条 <c>ItemList</c>
    /// （探针实锤：2007 那条挂着 2314、2306、2309 三样）。
    /// <para><b>为什么不再只读面板</b>：面板那块（<c>BIWineDesc</c>）只有"点进去、面板显示出来"
    /// 的时候才是真值，用户不点进去就听不到；而泡酒物那块面板里一直是设计模板字
    /// （「药材名」「年头如何，效果便这般这般那般那般」），从来读不到真数据。
    /// 现在两层：数据层优先，读不到才退回面板文字；模板字一律不念。</para></summary>
    static string? ReadGourdWineText()
    {
        try
        {
            // ① 数据层：当前酒 ID → 物品表名字/效果
            var wineId = 0;
            try { wineId = GSG.GamePlayer?.Actor?.Wear?.WineId ?? 0; } catch { wineId = 0; }
            if (wineId > 0)
            {
                var d = GameDBRuntime.GetItemDesc(wineId);
                var nm = B1WidgetResolvers.CleanEquipName(d?.Name);
                var ef = B1WidgetResolvers.CleanRichText(B1WidgetResolvers.ResolveFText(d?.EffectDesc));
                if (!string.IsNullOrEmpty(nm) && !IsTemplateText(nm))
                {
                    if (!string.IsNullOrEmpty(ef) && !IsTemplateText(ef)) return $"当前酒：{nm}。{ef}";
                    return $"当前酒：{nm}";
                }
            }

            // ② 退回面板文字（面板显示过才有真值；模板字不念）
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top == null) return null;
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var gourd = top.GetType().GetField("GourdDetail", F)?.GetValue(top);
            if (gourd == null) return null;
            var wineDesc = gourd.GetType().GetField("WineDesc", F)?.GetValue(gourd);
            if (wineDesc == null) return null;

            var name = B1WidgetResolvers.CleanRichText(
                B1WidgetResolvers.ResolveLocKey(ReadFieldTextOrString(wineDesc, "TxtName")));
            var desc = B1WidgetResolvers.CleanRichText(
                B1WidgetResolvers.ResolveLocKey(ReadFieldTextOrString(wineDesc, "TxtDesc")));
            if (!string.IsNullOrEmpty(name) && IsTemplateText(name)) name = null;
            if (!string.IsNullOrEmpty(desc) && IsTemplateText(desc)) desc = null;

            if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(desc)) return null;
            if (string.IsNullOrEmpty(desc)) return $"当前酒：{name}";
            if (string.IsNullOrEmpty(name)) return desc;
            return $"当前酒：{name}。{desc}";
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BagItemTracker] 读葫芦当前酒异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>葫芦的泡酒物（数据层）：背包酒列表里对应当前酒的那条 <c>ItemList</c>，
    /// 每样念「名字（效果）」。没泡东西 / 读不到 → null（不硬编、不念模板）。</summary>
    static string? ReadGourdSoakText()
    {
        try
        {
            int wineId = 0;
            try { wineId = GSG.GamePlayer?.Actor?.Wear?.WineId ?? 0; } catch { wineId = 0; }
            if (wineId <= 0) return null;

            var list = GSG.GamePlayer?.Bag?.WineList?.Protobuf;
            if (list == null) return null;

            for (int i = 0; i < list.Count; i++)
            {
                var w = list[i];
                if (w == null) continue;
                if (ReadIntMember(w, "WineId") != wineId) continue;

                var items = w.ItemList;
                if (items == null || items.Count == 0) return null;

                var parts = new List<string>();
                for (int k = 0; k < items.Count; k++)
                {
                    int id = ReadIntMember(items[k], "ItemId");
                    if (id <= 0) continue;
                    var d = GameDBRuntime.GetItemDesc(id);
                    var nm = B1WidgetResolvers.CleanEquipName(d?.Name);
                    if (string.IsNullOrEmpty(nm) || IsTemplateText(nm)) continue;
                    var ef = B1WidgetResolvers.CleanRichText(B1WidgetResolvers.ResolveFText(d?.EffectDesc));
                    if (!string.IsNullOrEmpty(ef) && !IsTemplateText(ef)) parts.Add($"{nm}（{ef}）");
                    else parts.Add(nm!);
                }
                return parts.Count > 0 ? "泡酒物：" + string.Join("、", parts) : null;
            }
            return null;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BagItemTracker] 读葫芦泡酒物异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>反射读一个 int 成员（先属性后字段；用于 protobuf 的 WineId / ItemId）。</summary>
    static int ReadIntMember(object o, string name)
    {
        try
        {
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var t = o.GetType();
            var p = t.GetProperty(name, F);
            var v = p != null ? p.GetValue(o) : t.GetField(name, F)?.GetValue(o);
            return v == null ? 0 : Convert.ToInt32(v);
        }
        catch { return 0; }
    }

    /// <summary>这串字是不是游戏界面里的**设计模板字**（不是真数据）。命中就别念。</summary>
    static bool IsTemplateText(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        return s.Contains("这般这般") || s.Contains("药材名") || s.Contains("名字名字")
            || s == "品质" || s == "法术名" || s.Contains("某某");
    }

    /// <summary>从一个对象取某个字段的文字：字段本身是文本控件就读控件，是字符串就原样用。</summary>
    static string? ReadFieldTextOrString(object owner, string fieldName)
    {
        try
        {
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var v = owner.GetType().GetField(fieldName, F)?.GetValue(owner);
            if (v == null) return null;
            if (v is string s) return s;
            return ReadTextReflect(v);
        }
        catch { return null; }
    }

/// <summary>
    /// 当前天赋 ID：聚焦时容器名解析不到（变身/rank 天赋）会存 0；
    /// Y 键时 CurSelectedTalent 已延迟更新，重新读一次兜底。
    /// </summary>
    static int CurrentTalentIdOrReload()
    {
        if (_currentTalentId > 0) return _currentTalentId;
        return SpellBuildAnnouncer.GetCurSelectedTalentId();
    }

    /// <summary>按物品 ID 查名字（实时查询，不缓存）</summary>
    public static string? ResolveItemName(int itemId)
    {
        try
        {
            if (itemId <= 0) return null;
            var desc = GameDBRuntime.GetItemDesc(itemId);
            return B1WidgetResolvers.CleanEquipName(desc?.Name);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按装备 ID 查名字（实时查询，不缓存）</summary>
    public static string? ResolveEquipName(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            var desc = GameDBRuntime.GetEquipDesc(equipId);
            return B1WidgetResolvers.CleanEquipName(desc?.EquipName);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按天赋 ID 查名字（本地化 key → 中文）</summary>
    public static string? ResolveTalentName(int talentId)
    {
        try
        {
            if (talentId <= 0) return null;
            var desc = GameDBRuntime.GetTalentSDesc(talentId);
            return B1WidgetResolvers.CleanEquipName(desc?.Name);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按精魄 ID 查名字（2026-08-14 适配：物品表 GetItemDesc，与土地庙拾遗页
    /// 解析同链路，探针实锤；GetSoulSkillDesc.SkillName 备选）。</summary>
    public static string? ResolveSoulSkillName(int soulSkillId)
    {
        try
        {
            if (soulSkillId <= 0) return null;
            var item = GameDBRuntime.GetItemDesc(soulSkillId);
            var name = B1WidgetResolvers.CleanEquipName(item?.Name);
            if (!string.IsNullOrEmpty(name)) return name;
            var soul = GameDBRuntime.GetSoulSkillDesc(soulSkillId);
            return B1WidgetResolvers.CleanEquipName(soul?.SkillName);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 按精魄 ID 查描述（2026-08-14 适配）。
    /// 链路：SoulSkillDesc.EffectTalentDesc（精魄效果描述，本地化 key → ResolveFText 解析）
    /// + AttrEffectId 属性（与装备同款 CalcEquipAttrByAttrId）
    /// + 物品表 EffectDesc/BriefDesc/Desc 兜底拼接。
    /// </summary>
    public static string? ResolveSoulSkillDescription(int soulSkillId)
    {
        try
        {
            if (soulSkillId <= 0) return null;
            var parts = new List<string>();

            // 1) 精魄效果描述（SoulSkillDesc.EffectTalentDesc）
            var soul = GameDBRuntime.GetSoulSkillDesc(soulSkillId);
            if (soul != null)
            {
                var effectDesc = B1WidgetResolvers.CleanEquipName(soul.EffectTalentDesc);
                if (!string.IsNullOrEmpty(effectDesc))
                {
                    // 本地化 key（如 "SoulSkill_xxx_Desc"）→ 中文；纯文本原样保留
                    var resolved = B1WidgetResolvers.ResolveFText(effectDesc);
                    if (!string.IsNullOrEmpty(resolved) && resolved != effectDesc)
                        parts.Add(resolved);
                    else if (effectDesc.Length > 2)
                        parts.Add(effectDesc);
                }
                // 精魄属性（AttrEffectId，装备同款计算链路）
                if (soul.AttrEffectId > 0)
                {
                    var attr = BuildEquipAttrText(soul.AttrEffectId);
                    if (!string.IsNullOrEmpty(attr)) parts.Add(attr!);
                }
            }

            // 2) 物品表描述兜底（EffectDesc/BriefDesc/Desc 拼接，与行囊物品同款）
            var item = GameDBRuntime.GetItemDesc(soulSkillId);
            if (item != null)
            {
                foreach (var raw in new[] { item.EffectDesc, item.BriefDesc, item.Desc })
                {
                    var d = B1WidgetResolvers.CleanEquipName(raw);
                    if (!string.IsNullOrEmpty(d) && !parts.Contains(d, StringComparer.Ordinal))
                        parts.Add(d!);
                }
            }

            return parts.Count > 0 ? string.Join("。", parts) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 按物品 ID 查描述。
    /// 优先读取背包详情面板（UIBagMain.ItemDetail.TxtEffectDesc）的最终渲染文本——
    /// 游戏选中物品时会自动更新该面板（本地化已完成），GetItemDesc().Desc 为空不可用。
    ///
    /// <para><b>2026-10-11 加"对号"（用户报：行囊页焦点停在甲上，按 N 念出来的是乙的描述）：</b>
    /// 面板文字只有在<b>面板自己认的物品 ID 与本次要念的 itemId 相同</b>时才采用；对不上、
    /// 或者那个 ID 根本读不到，就把面板文字整段丢掉、直接走方案 3 查表。<b>名字与描述必须同一件</b>
    /// 是这条链现在唯一的硬约束——为什么需要它、它根除的是哪一类毛病，见
    /// <see cref="ReadDetailPanelItemId"/> 的说明。</para>
    /// </summary>
    public static string? ResolveItemDescription(int itemId)
    {
        try
        {
            if (itemId <= 0) return null;

            // 对号（2026-10-11）：面板文字"是谁的"与"我们要念哪一件"是两份互不相干的状态，
            // 中间隔着游戏自己的"选中物品"，它可能还没跟上光标——
            //   ① 行囊页有<b>两个</b>详情面板：网格那份（ItemDetail）和"随身之物/快捷格"那一行那份
            //      （ItemSlotDetail）。光标挪到随身行时游戏改写的是后者，ItemDetail 仍停在网格上一次
            //      选中的那件（游戏只在"选中物品变了"时才重写它，光标挪到随身行它不动）；
            //   ② 面板被设成"空"（-1）时 VIItemDetail.OnItemIdChange 什么都不做，旧文字照旧挂着。
            // 这两种情况照读面板 = **名字念甲、描述念乙**。对号即可根除这一整类"串货"
            // （商店页 2026-08-31「石中人沽取」踩的是同一个坑，那边的修法是不读面板、按 ID 重建）。
            if (ReadDetailPanelItemId() == itemId)
            {
                // 方案 1：详情面板文本（最终显示效果）。面板是富文本控件，GetText 会带
                // 高亮标签（<ItemDetail_Desc_KW>暴击率</>，2026-08-27 更换随身之物页 Y 键实测），
                // 需走 CleanRichText 剥标签；行囊页纯文本过一遍无副作用。
                var desc = B1WidgetResolvers.CleanRichText(ReadDetailPanelText("TxtEffectDesc"));
                if (!string.IsNullOrEmpty(desc)) return desc;

                // 方案 2：故事背景文本
                desc = B1WidgetResolvers.CleanRichText(ReadDetailPanelText("TxtStory"));
                if (!string.IsNullOrEmpty(desc)) return desc;
            }

            // 方案 3：回退到 GameDB（2026-08-13 修复：避凶药等物品 Desc 为空但
            // EffectDesc/BriefDesc 有内容；2026-08-13 再修：原"第一个有货就返回"导致
            // BriefDesc"这去处凶多吉少"漏播——三个字段全部尝试并拼接）
            var item = GameDBRuntime.GetItemDesc(itemId);
            if (item != null)
            {
                var parts = new List<string>();
                foreach (var raw in new[] { item.EffectDesc, item.BriefDesc, item.Desc })
                {
                    var d = B1WidgetResolvers.CleanEquipName(raw);
                    if (!string.IsNullOrEmpty(d) && !parts.Contains(d, StringComparer.Ordinal))
                        parts.Add(d!);
                }
                if (parts.Count > 0) return string.Join("。", parts);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按物品 ID 读"泡制/泡酒物效果"（只取 EffectDesc 单字段，不含故事背景）。
    /// 泡制页酒与泡酒物格子的效果源（与游戏 VIMatDetail.TxtEffectDesc 同源）。</summary>
    public static string? ResolveItemEffectDesc(int itemId)
    {
        try
        {
            if (itemId <= 0) return null;
            var desc = GameDBRuntime.GetItemDesc(itemId);
            return B1WidgetResolvers.CleanEquipName(desc?.EffectDesc);
        }
        catch { return null; }
    }

    /// <summary>按装备 ID 查基础属性文本（2026-08-14 兵器铸造页 Y 键详情复用；
    /// 与 ResolveEquipDescription 的属性段同款链路，返回如"攻击 30。防御 6"）。</summary>
    public static string? ResolveEquipAttributeText(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            var desc = GameDBRuntime.GetEquipDesc(equipId);
            if (desc == null || desc.AttrEffectId <= 0) return null;
            return BuildEquipAttrText(desc.AttrEffectId);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 套装效果文本（2026-08-14 适配：青铜臂鞲等套装装备 Y 键播报套装效果）。
    /// 数据链路（IL 实锤）：EquipDesc.SuitId → BGW_GameDB.GetSuitDesc → FUStSuitDesc
    /// （SuitName 套装名 + SuitInfo 效果列表：TriggerNum 触发件数 + SuitEffectDesc 效果描述）。
    /// 返回如"套装：玄铁甲。2件套：效果A。4件套：效果B"。
    /// 调用点（2026-09-28 对齐，四处口径完全一致）：铸造页 ShopAnnouncer（本来就有）、
    /// 行囊/披挂页 ResolveEquipDescription（补）、披挂强化页 EquipBuildAnnouncer（补）、
    /// 商店页装备类商品走 ResolveEquipDescription（顺带补上）。
    /// 注：08-14 写这个函数时注释写的是"套装装备 Y 键播报"，但实际只接进了铸造页，
    /// 行囊/披挂页漏了这根线，直到 2026-09-28 用户报"披挂页 Y 键念不出套装效果"才补上。
    ///
    /// 2026-09-30 补神珍（Red）专属追加行（用户报"行者套装升到神珍，Y 键描述毫无变化"）：
    /// <b>SuitInfo 本身与品阶无关</b>——同一个套装的 2/4 件套文字从凡品到神珍逐字相同
    /// （反编译 + 表格实锤，见 ResolveRedQualitySuitText 注释），所以光读 SuitInfo 永远看不出升级。
    /// 神珍的新效果存在 <c>FUStSuitDesc.RedQualityInfo.RedQualityEffectDesc</c>，由本函数尾部拼上。
    /// </summary>
    public static string? ResolveEquipSuitText(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            var equip = GameDBRuntime.GetEquipDesc(equipId);
            if (equip == null) return null;
            int suitId = GetIntField(equip, "suitId_");
            if (suitId <= 0) return null;

            var suit = b1.BGW_GameDB.GetSuitDesc(suitId);
            if (suit == null) return null;

            var parts = new List<string>();
            var suitName = B1WidgetResolvers.CleanEquipName(GetStringField(suit, "suitName_"));
            if (!string.IsNullOrEmpty(suitName)) parts.Add($"套装：{suitName}");

            var infos = GetFieldInHierarchy(suit, "suitInfo_") as System.Collections.IList;
            int lastTrigger = 0;
            if (infos != null)
            {
                foreach (var info in infos)
                {
                    if (info == null) continue;
                    int trigger = GetIntField(info, "triggerNum_");
                    var effect = B1WidgetResolvers.CleanEquipName(GetStringField(info, "suitEffectDesc_"));
                    if (trigger <= 0 || string.IsNullOrEmpty(effect)) continue;
                    // 本地化 key → 中文（ResolveFText 原样返回则保留文本）
                    var resolved = B1WidgetResolvers.ResolveFText(effect);
                    if (!string.IsNullOrEmpty(resolved) && resolved != effect) effect = resolved;
                    parts.Add($"{trigger}件套：{effect}");
                    lastTrigger = trigger;
                }
            }
            // 神珍专属追加行（2026-09-30）：游戏只在红品（神珍）才多渲染这一行
            var redText = ResolveRedQualitySuitText(equipId, suit, lastTrigger);
            if (!string.IsNullOrEmpty(redText)) parts.Add(redText!);
            return parts.Count > 0 ? string.Join("。", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 神珍（ItemQuality.Red = 6）专属套装追加效果（2026-09-30 用户报"行者套装升到最高品阶，
    /// 披挂铸造和背包里的 Y 键描述都跟原来一模一样"）。
    ///
    /// 根因（反编译 + 游戏表格双证）：
    /// ① 套装主体 <c>FUStSuitDesc.SuitInfo</c> 是"一套一行、与品阶无关"，2/4 件套文字从凡品到
    ///    神珍逐字相同——所以只读 SuitInfo 的话，升级前后念出来必然一字不差。
    ///    实锤：pak 解出的 FUStSuitDesc 表里 id=4（日行千里/行者套装）只有两条 SuitInfo
    ///    （TriggerNum=2「少许增加疾奔速度」、TriggerNum=4「疾奔时，每秒可垒叠…自然消散」），
    ///    没有任何按品阶分叉的字段。
    /// ② 神珍的新效果单独存在 <c>FUStSuitDesc.RedQualityInfo</c>（AttrEffectID / TalentID /
    ///    RedQualityEffectDesc），游戏<b>只</b>在 <c>ItemDesc.Quality == ItemQuality.Red</c> 且
    ///    AttrEffectID 或 TalentID > 0 时才多渲染一行：B1UI.GSUI\DSSuitDetail.cs:86-96 ——
    ///    命中就 SuitDescSP.SetSuitInfo(ConvertRedQualityInfoToSuitInfo(...))，否则 SetVisable(false)。
    ///    ConvertRedQualityInfoToSuitInfo（同文件 :104-115）把件数取成 <c>SuitInfos.Last().TriggerNum</c>
    ///    （即最后一条基础套装效果的件数，日行千里=4），文案取 RedQualityEffectDesc。
    /// ③ 我们此前只走 ①，神珍那行从来没念过。
    ///
    /// 例：日行千里 RedQualityInfo = { TalentID=900421, RedQualityEffectDesc="疾奔时，每秒获得些微棍势" }
    /// （同一份表里另有 5 套也有神珍行：浪里白条/走石飞砂/龙血玄黄/乘风乱舞/举步生风）。
    ///
    /// 口播格式：<c>{件数}件套（神珍）：{文案}</c>——游戏 UI 这行只画圆点表示件数、不写"N件套"三个字，
    /// 这里保留件数前缀与上一行对仗，另加"（神珍）"让耳朵能听出它是升级后才出现的（用户看不见颜色）。
    /// </summary>
    static string? ResolveRedQualitySuitText(int equipId, object suit, int lastTrigger)
    {
        try
        {
            // 游戏的前置条件之一：只有红品（神珍）才显示。ResB1.ItemQuality: Red = 6
            // （与 NpcInteractAnnouncer.ResolveItemTier 的 6→"神珍" 同一枚举）。
            var item = GameDBRuntime.GetItemDesc(equipId);
            if (item == null || Convert.ToInt32(item.Quality) != 6) return null;

            var red = GetFieldInHierarchy(suit, "redQualityInfo_");
            if (red == null) return null;
            // 游戏的前置条件之二：AttrEffectID / TalentID 至少要有一个（否则是空壳，如"心灵福至"）
            int attrId = GetIntField(red, "attrEffectID_");
            int talentId = GetIntField(red, "talentID_");
            if (attrId <= 0 && talentId <= 0) return null;

            var desc = B1WidgetResolvers.CleanEquipName(GetStringField(red, "redQualityEffectDesc_"));
            if (string.IsNullOrEmpty(desc)) return null;
            var resolved = B1WidgetResolvers.ResolveFText(desc);
            if (!string.IsNullOrEmpty(resolved) && resolved != desc) desc = resolved;
            // 留痕（2026-09-30）：神珍这件到底有没有追加行、文案是什么，一行看清——
            // 只在按 Y 且该件是神珍时打，不会刷屏。
            A11yLog.Info($"[BagItemTracker] 神珍套装行: equipId={equipId} 件数={lastTrigger} attr={attrId} talent={talentId} 文案={desc}");

            return lastTrigger > 0 ? $"{lastTrigger}件套（神珍）：{desc}" : $"神珍套装：{desc}";
        }
        catch { return null; }
    }

    static string? GetStringField(object? obj, string name)
    {
        try
        {
            var v = GetFieldInHierarchy(obj, name);
            return v as string;
        }
        catch { return null; }
    }

    /// <summary>
    /// 从详情数据读锻造材料文本（DSEquipDetail.CostItemList，游戏 UI 同源实时计算：
    /// 武器=CalcBuildWeaponCostItem、商店商品=ShopItemDesc.CostItem+灵蕴，反编译 IL 实锤 2026-08-14）。
    /// 返回如"需要：蚕丝3个（已有5），灵蕴2700（已有15907，不足）"。
    /// </summary>
    public static string? BuildEquipCostTextFromDetail(object? detail)
    {
        try
        {
            if (detail == null) return null;
            var list = GetFieldInHierarchy(detail, "CostItemList");
            var valueList = list?.GetType().GetProperty("ValueList")?.GetValue(list) as System.Collections.IList;
            if (valueList == null || valueList.Count == 0) return null;

            var parts = new List<string>();
            foreach (var c in valueList)
            {
                if (c == null) continue;
                // 跳过游戏已隐藏的复用条目（切换目标后旧条目 SetCanVisable(false) 但仍在 ValueList 里）
                if (IsCostItemHidden(c)) continue;
                int itemId = ReadBiPropInt(GetFieldInHierarchy(c, "ItemId")) ?? 0;
                int cost = ReadBiPropInt(GetFieldInHierarchy(c, "CostNum")) ?? 0;
                int own = ReadBiPropInt(GetFieldInHierarchy(c, "OwnNum")) ?? 0;
                if (itemId <= 0 || cost <= 0) continue;
                var matName = itemId == 1002 ? "灵蕴" : ResolveItemName(itemId);
                if (string.IsNullOrEmpty(matName)) continue;
                var s = own > 0 ? $"{matName}{cost}个（已有{own}）" : $"{matName}{cost}个";
                if (!ReadBoolProp(GetFieldInHierarchy(c, "IsEnough"))) s += "，不足";
                parts.Add(s);
            }
            return parts.Count > 0 ? "需要：" + string.Join("，", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 从详情数据读关键道具文本（DSEquipDetail.KeyCostItemList，与 CostItemList 同结构）。
    /// 关键道具 = WeaponBuildDesc.KeyItemList，是"解锁该武器"所需的特殊材料（如鳞棍·蟠龙的蟠龙鳞），
    /// 普通材料（CostItemList）不含它 → 之前 Y 键漏报，用户以为材料齐了却造不了。
    /// 返回如"关键道具：蟠龙鳞1个（已有0，不足）"。
    /// </summary>
    public static string? BuildKeyCostTextFromDetail(object? detail)
    {
        try
        {
            if (detail == null) return null;
            var list = GetFieldInHierarchy(detail, "KeyCostItemList");
            var valueList = list?.GetType().GetProperty("ValueList")?.GetValue(list) as System.Collections.IList;
            if (valueList == null || valueList.Count == 0) return null;

            var parts = new List<string>();
            foreach (var c in valueList)
            {
                if (c == null) continue;
                if (IsCostItemHidden(c)) continue;
                int itemId = ReadBiPropInt(GetFieldInHierarchy(c, "ItemId")) ?? 0;
                int cost = ReadBiPropInt(GetFieldInHierarchy(c, "CostNum")) ?? 0;
                int own = ReadBiPropInt(GetFieldInHierarchy(c, "OwnNum")) ?? 0;
                if (itemId <= 0 || cost <= 0) continue;
                var matName = itemId == 1002 ? "灵蕴" : ResolveItemName(itemId);
                if (string.IsNullOrEmpty(matName)) continue;
                var s = own > 0 ? $"{matName}{cost}个（已有{own}）" : $"{matName}{cost}个";
                if (!ReadBoolProp(GetFieldInHierarchy(c, "IsEnough"))) s += "，不足";
                parts.Add(s);
            }
            return parts.Count > 0 ? "关键道具：" + string.Join("，", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 商店商品成本材料文本（数据表兜底，UI 详情未就绪时用）：
    /// ShopItemDesc.CostItem（ItemOne：Id+Num）+ 灵蕴（商店成本货币）。
    /// </summary>
    public static string? ResolveShopEquipCostText(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            var desc = GameDBRuntime.GetShopItemDesc(equipId);
            if (desc == null) return null;
            var cost = GetFieldInHierarchy(desc, "costItem_") as System.Collections.IList;
            if (cost == null || cost.Count == 0) return null;

            var parts = new List<string>();
            foreach (var c in cost)
            {
                if (c == null) continue;
                int id = GetIntField(c, "id_");
                int num = GetIntField(c, "num_");
                if (id <= 0 || num <= 0) continue;
                var matName = id == 1002 ? "灵蕴" : ResolveItemName(id);
                if (string.IsNullOrEmpty(matName)) continue;
                parts.Add($"{matName}{num}个");
            }
            return parts.Count > 0 ? "需要：" + string.Join("，", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>按装备 ID 查描述：品阶 → 基础属性数值 → 套装效果 → 文字描述
    /// （2026-08-12 需求：柳木棍无描述也要播报攻击力；2026-08-13 修正：有描述时属性也要读，
    /// 格式如"攻击 30。防御 6。{效果描述}"）。
    /// 2026-08-20：法宝（辟火罩等）优先走三表拼装（品阶/元气消耗/属性/激活/携带/背景故事）。
    /// 2026-09-28：补套装效果（头冠/衣甲/臂甲/腿甲），此前行囊/披挂页 Y 键漏念，
    /// 只有铸造页念得出来。</summary>
    public static string? ResolveEquipDescription(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            // 法宝分支：法宝属性表（EquipFaBaoAttrDesc）命中即走法宝专用拼装
            // （反编译实锤：披挂页法宝详情 = 物品表 + 法宝属性表 + 装备表三源，同一 ID 三表通用）
            var faBao = GameDBRuntime.GetEquipFaBaoAttrDesc(equipId);
            if (faBao != null)
                return ResolveFaBaoDescription(equipId, faBao);

            var desc = GameDBRuntime.GetEquipDesc(equipId);
            var parts = new List<string>();
            // 0) 品阶（2026-09-19 用户需求）：披挂页/行囊页 Y 键原本不念品阶，两套「大圣套装」
            //    名字完全一样，只能靠品阶区分（凡品 vs 神珍）。品阶是 ItemDesc.Quality
            //    （GetUIWordDescFText(505+Quality) 链路，与法宝分支同一函数），放最前面——
            //    与游戏详情面板排版一致（名字下面第一行就是品阶），也让人第一耳朵就听到。
            var tier = NpcInteractAnnouncer.ResolveItemTier(equipId);
            if (!string.IsNullOrEmpty(tier)) parts.Add(tier!);
            // 1) 基础属性数值（始终优先，游戏 UI 详情同款链路）
            if (desc != null && desc.AttrEffectId > 0)
            {
                var attr = BuildEquipAttrText(desc.AttrEffectId);
                if (!string.IsNullOrEmpty(attr)) parts.Add(attr!);
            }
            // 2) 套装效果（2026-09-28 补）：只有头冠/衣甲/臂甲/腿甲有 SuitId，武器/珍玩/葫芦
            //    查出来是空 → 自动不念，不会多嘴。
            //    这份数据 2026-08-14 就写好了（ResolveEquipSuitText），但当时只接过一根线——
            //    铸造页（ShopAnnouncer.GetEquipShopDescription），行囊/披挂页一直漏接，
            //    于是披挂页 Y 键念品阶、属性、自带效果，唯独套装效果念不出来（用户 2026-09-28 报）。
            //    位置照游戏详情面板排版：BI_EquipDetail 里属性区（AttrCon）下面紧挨着就是
            //    套装区（RetainerMaskSuitDesc），也跟铸造页一致（套装名 + N件套效果）。
            var suitText = ResolveEquipSuitText(equipId);
            if (!string.IsNullOrEmpty(suitText)) parts.Add(suitText!);
            // 3) 文字描述（属性之后拼接）
            var effectDesc = B1WidgetResolvers.CleanEquipName(desc?.EquipEffectDesc);
            if (!string.IsNullOrEmpty(effectDesc)) parts.Add(effectDesc!);
            // 4) 功能描述兜底（2026-08-31）：葫芦等"装备+物品同 ID"对象，EquipEffectDesc
            // 为空，功能描述在物品表 ItemDesc.EffectDesc（与 VIMatDetail.TxtEffectDesc 同源，
            // 反编译实锤）。复用 ResolveItemEffectDesc 只取 EffectDesc 单字段，不混入故事背景。
            var itemEffect = ResolveItemEffectDesc(equipId);
            if (!string.IsNullOrEmpty(itemEffect) && !parts.Contains(itemEffect!, StringComparer.Ordinal))
                parts.Add(itemEffect!);
            var text = parts.Count > 0 ? string.Join("。", parts) : null;
            // 留痕（与铸造页 ShopAnnouncer 那条同款：一次按键一行，不是每帧）。
            // 披挂页 Y 键原本没有日志，"套装效果到底接上没"只能靠耳朵；2026-09-28 补这根线时
            // 就是拿铸造页那条日志当证据的，所以这里也留一条，出问题能直接回看。
            A11yLog.Info($"[BagItemTracker] 装备Y键: equipId={equipId} 品阶={tier ?? "无"} 套装={suitText ?? "无"} 完整={text}");
            return text;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 法宝详情拼装（2026-08-20 游戏 UI 反编译实锤，披挂页 BI_TreasureDetail 同款数据源）：
    /// 品阶 = ItemDesc.Quality（GetUIWordDescFText(505+Quality) 链路，复用 NpcInteractAnnouncer.ResolveItemTier）；
    /// 元气消耗 = EquipFaBaoAttrDesc.CastEnergy 比 BGWUIConfigDataAsset.CastEnergyLevel 阈值（与游戏同源资产）；
    /// <para>**2026-11-12 改名：念作「法宝元气消耗」**。官方 Wiki「元气」词条写明元气分<b>化身元气</b>（施展化身）与
    /// <b>法宝元气</b>（激活法宝）两条，打斗时同时恢复；反编译 `b1\BUS_FaBaoManagerComp.cs:212` 也把
    /// `EquipFaBaoAttrDesc.CastEnergy` 直接写进 `EBGUAttrFloat.FabaoEnergyMax`（法宝元气上限）。
    /// 加「法宝」两个字是为了跟精魄那条「化身元气消耗」区分开——两条是独立池子。</para>
    /// 属性 = EquipDesc.AttrEffectId（原有 BuildEquipAttrText）；
    /// 激活效果 = ItemDesc.EffectDesc（VITreasureDetail.TxtActiveDesc）；
    /// 携带效果 = EquipFaBaoAttrDesc.CarryEffectDesc（最多 3 行，VITreasureDesc.TxtSuitDesc）；
    /// 背景故事 = ItemDesc.BriefDesc（VIItemStory.TxtStory，放最后）。
    /// </summary>
    static string? ResolveFaBaoDescription(int faBaoId, ResB1.EquipFaBaoAttrDesc faBao)
    {
        try
        {
            var parts = new List<string>();

            // 1) 品阶
            var tier = NpcInteractAnnouncer.ResolveItemTier(faBaoId);
            if (!string.IsNullOrEmpty(tier)) parts.Add(tier!);

            // 2) 法宝元气消耗（高/中/低；阈值资产读不到则跳过该行，宁缺毋滥。2026-11-12 由「元气消耗」改名，
            //    法宝与精魄是两条独立的元气池：法宝=法宝元气，精魄=化身元气）
            var energy = ResolveFaBaoEnergyLevel(faBao.CastEnergy);
            if (!string.IsNullOrEmpty(energy)) parts.Add(energy!);

            // 3) 基础属性（现有链路，如"火焚耐性 30"）
            var equip = GameDBRuntime.GetEquipDesc(faBaoId);
            if (equip != null && equip.AttrEffectId > 0)
            {
                var attr = BuildEquipAttrText(equip.AttrEffectId);
                if (!string.IsNullOrEmpty(attr)) parts.Add(attr!);
            }

            // 4) 激活效果 + 背景故事（物品表，背景故事最后再加）
            string? story = null;
            var item = GameDBRuntime.GetItemDesc(faBaoId);
            if (item != null)
            {
                var active = B1WidgetResolvers.CleanEquipName(item.EffectDesc);
                if (!string.IsNullOrEmpty(active)) parts.Add($"激活效果：{active}");
                story = B1WidgetResolvers.CleanEquipName(item.BriefDesc);
            }

            // 5) 携带效果（法宝属性表，最多 3 行；第一行带标签，后续行直接读，同游戏排版）
            int carryIdx = 0;
            foreach (var raw in faBao.CarryEffectDesc)
            {
                var line = B1WidgetResolvers.CleanEquipName(raw);
                if (string.IsNullOrEmpty(line)) continue;
                parts.Add(carryIdx == 0 ? $"携带效果：{line}" : line!);
                carryIdx++;
                if (carryIdx >= 3) break;
            }

            // 6) 背景故事放最后
            if (!string.IsNullOrEmpty(story)) parts.Add($"背景故事：{story}");

            return parts.Count > 0 ? string.Join("。", parts) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 法宝"法宝元气消耗"分级（2026-08-20 反编译实锤，与游戏 DSRZDDetail.GetEnergyLevel 同款算法）：
    /// 阈值 = BGWUIConfigDataAsset.CastEnergyLevel（UE 数据资产，float 数组，降序 [高阈值, 中阈值]，只取前两个）；
    /// CastEnergy ≥ 第 1 个 → 高；≥ 第 2 个 → 中；否则 低（游戏 UI 词条 1439/1438/1437 同义）。
    /// 资产或上下文读不到时返回 null（调用方跳过该行，不瞎报）。
    /// 措辞 2026-11-12 由「元气消耗：X」改成「法宝元气消耗：X」——元气分法宝/化身两条，加限定词免得和精魄那条混。
    /// </summary>
    static string? ResolveFaBaoEnergyLevel(float castEnergy)
    {
        try
        {
            var cfg = b1.BGW.BGW_PreloadAssetMgr.Get(GSG.Context)?.UIConfigDataAsset;
            var levels = cfg?.CastEnergyLevel.ToList();
            if (levels == null || levels.Count == 0) return null;

            int level = 0;
            int num = 2;
            for (int i = 0; i < levels.Count && i < num; i++)
            {
                if (castEnergy >= levels[i]) { level = num - i; break; }
            }
            return level switch
            {
                2 => "法宝元气消耗：高",
                1 => "法宝元气消耗：中",
                _ => "法宝元气消耗：低",
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 装备基础属性文本：RoleAttrHelper.CalcEquipAttrByAttrId（游戏 UI 详情面板同款计算，
    /// 2026-08-12 反编译实锤 + 探针实测：柳木棍=AtkBase 30 / 头冠=DefBase 6 / 上装=DefBase 14+StaminaMaxBase 10 /
    /// 葫芦=BloodBottomNumMaxBase 5）。返回如"攻击 30。防御 6"。
    /// 注：基础属性不随强化等级变化，强化数值后续按需接入（DSEquipDetail.WearAttrEffectId 等）。
    /// </summary>
    static string? BuildEquipAttrText(int attrEffectId)
    {
        try
        {
            var list = b1.RoleAttrHelper.CalcEquipAttrByAttrId(attrEffectId);
            if (list == null || list.Attrs == null || list.Attrs.Count == 0) return null;
            var parts = new List<string>();
            foreach (var a in list.Attrs)
            {
                if (a == null) continue;
                // 掉落加成类属性（灵蕴/经验/通用掉落）：是"携带效果"的数值化，值 1000 是内部千分比基准
                // （1000=100%），直接念"灵蕴掉落加成 1000"既重复又费解，携带效果那句已说清楚，整行不播
                // （2026-08-31 金花玉萼 SpiritDropAddition 实锤）。
                // 变身能量消耗速度（EnergyConsumeSpeedMul，白狐毫 -2000）：同理是变身维持时间的
                // 内部倍率，描述句"少许增加变身的维持时间"已覆盖，整行不播——2026-09-10 披挂页
                // 更换饰品子页 Y 键漏英文"EnergyConsumeSpeedMul -2000"实锤。
                if (a.Type == BtlShare.EBGUAttrFloat.SpiritDropAddition
                    || a.Type == BtlShare.EBGUAttrFloat.ExpDropAddition
                    || a.Type == BtlShare.EBGUAttrFloat.CommDropAddition
                    || a.Type == BtlShare.EBGUAttrFloat.EnergyConsumeSpeedMul)
                    continue;
                var name = AttrTypeToName(a.Type) ?? a.Type.ToString();  // 未知属性兜底显示枚举名，不丢信息
                parts.Add($"{name} {FormatAttrValue(a.Type, a.Value)}");
            }
            return parts.Count > 0 ? string.Join("。", parts) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>装备属性枚举 → 中文名。<b>口径 = 游戏屏幕上那一行</b>（2026-10-11 照屏幕校准）：
    /// 屏幕的名字是 <c>GetUIWordDescFText(100 + 属性号)</c>（VIEquipAttr.cs:83 / VIAttrV2.cs:47），
    /// 所以这里逐个抄词表原文（dump：<c>docs/audio/uiword-table-dump.txt</c>），注释里的数字就是词表 id。
    /// Base 后缀=装备基础值（探针实测 2026-08-12），无后缀=玩家实时属性。
    ///
    /// <para>词表给"无后缀的三个上限"和"Base 系"起的名字不同：<c>HpMax(1)/MpMax(2)/StaminaMax(8)</c>
    /// 分别是 生命/法力/气力（面板那三行的行名），而 <c>HpMaxBase(101)/MpMaxBase(102)/StaminaMaxBase(108)</c>
    /// 才是 生命上限/法力上限/气力上限。装备行实测带的都是 Base 系，所以两边都按词表写死。</para>
    ///
    /// <para>2026-08-14 补全四灾+阴阳的理由（披挂铸造页实测播报出英文枚举名：锦鳞护臂 PoisonDefBase 3 /
    /// 青铜臂鞲 BurnDefBase 4）依然成立；2026-10-11 又把 4 个仍然会漏英文的补上
    /// （暴击率减免/承受暴击率减免/暴击伤害减免/承受暴击伤害减免，词表 267/217/268/218）。</para></summary>
    static string? AttrTypeToName(BtlShare.EBGUAttrFloat t)
    {
        return t switch
        {
            BtlShare.EBGUAttrFloat.Atk or BtlShare.EBGUAttrFloat.AtkBase => "攻击",              // 253 / 203
            BtlShare.EBGUAttrFloat.Def or BtlShare.EBGUAttrFloat.DefBase => "防御",              // 254 / 204
            BtlShare.EBGUAttrFloat.Hp => "生命",                                                // 无词条（251 不存在）
            BtlShare.EBGUAttrFloat.HpMax => "生命",                                             // 101（面板那行的行名）
            BtlShare.EBGUAttrFloat.HpMaxBase => "生命上限",                                      // 201
            BtlShare.EBGUAttrFloat.Mp => "法力",                                                // 无词条（252 不存在）
            BtlShare.EBGUAttrFloat.MpMax => "法力",                                             // 102
            BtlShare.EBGUAttrFloat.MpMaxBase => "法力上限",                                      // 202
            BtlShare.EBGUAttrFloat.Stamina => "气力",                                           // 无词条（258 不存在）
            BtlShare.EBGUAttrFloat.StaminaMax => "气力",                                        // 108
            BtlShare.EBGUAttrFloat.StaminaMaxBase => "气力上限",                                 // 208
            BtlShare.EBGUAttrFloat.StaminaRecover or BtlShare.EBGUAttrFloat.StaminaRecoverBase => "气力恢复",  // 259 / 209
            // 棍势：词表里**没有**这个词（291/239 都不存在）→ 屏幕上是空白标题，只能沿用 Mod 自己的说法
            BtlShare.EBGUAttrFloat.Pevalue => "棍势",
            BtlShare.EBGUAttrFloat.PevalueMaxBase => "棍势上限",
            BtlShare.EBGUAttrFloat.CritRate or BtlShare.EBGUAttrFloat.CritRateBase => "暴击率",   // 261 / 211
            BtlShare.EBGUAttrFloat.CritMultiplier or BtlShare.EBGUAttrFloat.CritMultiplierBase => "暴击伤害",  // 262 / 212
            BtlShare.EBGUAttrFloat.CritRateDef => "暴击率减免",                                  // 267（原先漏 → 念英文）
            BtlShare.EBGUAttrFloat.CritRateDefBase => "承受暴击率减免",                           // 217（原先漏 → 念英文）
            BtlShare.EBGUAttrFloat.CritDmgMulDef => "暴击伤害减免",                               // 268（原先漏 → 念英文）
            BtlShare.EBGUAttrFloat.CritDmgMulDefBase => "承受暴击伤害减免",                        // 218（原先漏 → 念英文）
            BtlShare.EBGUAttrFloat.DmgAddition or BtlShare.EBGUAttrFloat.DmgAdditionBase => "伤害加成",  // 269 / 219
            BtlShare.EBGUAttrFloat.DmgDef or BtlShare.EBGUAttrFloat.DmgDefBase => "伤害减免",     // 270 / 220
            // 四灾+阴阳 · 耐性（Def 系；名字一律照词表：232~235 / 282~285）
            BtlShare.EBGUAttrFloat.FreezeDef or BtlShare.EBGUAttrFloat.FreezeDefBase => "寒冻耐性",   // 282 / 232
            BtlShare.EBGUAttrFloat.BurnDef or BtlShare.EBGUAttrFloat.BurnDefBase => "火焚耐性",       // 283 / 233
            BtlShare.EBGUAttrFloat.PoisonDef or BtlShare.EBGUAttrFloat.PoisonDefBase => "毒伤耐性",   // 284 / 234
            BtlShare.EBGUAttrFloat.ThunderDef or BtlShare.EBGUAttrFloat.ThunderDefBase => "雷蛰耐性", // 285 / 235
            BtlShare.EBGUAttrFloat.YinDef or BtlShare.EBGUAttrFloat.YinDefBase => "阴伤耐性",         // 词表无 244/296
            BtlShare.EBGUAttrFloat.YangDef or BtlShare.EBGUAttrFloat.YangDefBase => "阳伤耐性",       // 词表无 245/297
            // 四灾+阴阳 · 攻击（Atk 系，异常伤害；词表里 228~231 / 278~281 都不存在 → 自造名）
            BtlShare.EBGUAttrFloat.FreezeAtk or BtlShare.EBGUAttrFloat.FreezeAtkBase => "冻伤攻击",
            BtlShare.EBGUAttrFloat.BurnAtk or BtlShare.EBGUAttrFloat.BurnAtkBase => "火焚攻击",
            BtlShare.EBGUAttrFloat.PoisonAtk or BtlShare.EBGUAttrFloat.PoisonAtkBase => "毒伤攻击",
            BtlShare.EBGUAttrFloat.ThunderAtk or BtlShare.EBGUAttrFloat.ThunderAtkBase => "雷伤攻击",
            BtlShare.EBGUAttrFloat.YinAtk or BtlShare.EBGUAttrFloat.YinAtkBase => "阴伤攻击",
            BtlShare.EBGUAttrFloat.YangAtk or BtlShare.EBGUAttrFloat.YangAtkBase => "阳伤攻击",
            // 葫芦：屏幕管"能盛多少酒"叫葫芦盛酒量（词表 236 = BloodBottomNumMaxBase）；
            // 当前剩余（186）没有词条，沿用 Mod 既有说法"饮数"（PopupSpeaker/NpcInteractAnnouncer 同口径）
            BtlShare.EBGUAttrFloat.BloodBottomNumMax or BtlShare.EBGUAttrFloat.BloodBottomNumMaxBase => "葫芦盛酒量",
            BtlShare.EBGUAttrFloat.BloodBottomNum => "饮数",                                     // 词表无 286（当前剩余）
            // 掉落加成（珍玩/法宝携带效果的数值化，金花玉萼 SpiritDropAddition 2026-08-31 商店 Y 键漏英文实锤）
            BtlShare.EBGUAttrFloat.SpiritDropAddition => "灵蕴掉落加成",
            BtlShare.EBGUAttrFloat.ExpDropAddition => "经验掉落加成",
            BtlShare.EBGUAttrFloat.CommDropAddition => "掉落加成",
            _ => null,
        };
    }

    /// <summary>非百分比：屏幕念的就是 <c>(int)</c> 截断后的整数
    /// （DSEquipDetail.cs:691 <c>SetEffectAttrValue((int)attr5.Value)</c> → VIEquipAttr.cs:104 <c>$"{Value}"</c>）。
    /// 全限定 CultureInfo：B1UI.GSUI 里也有同名类型（全局 using），裸写会歧义。</summary>
    static string FormatAttrNum(float v)
        => ((int)v).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>属性值格式化：百分比属性按屏幕换算后补 %，其余取整。</summary>
    static string FormatAttrValue(BtlShare.EBGUAttrFloat t, float v)
        => IsPercentAttr(t) ? FormatPercent(v) : FormatAttrNum(v);

    /// <summary>百分比属性（游戏内部 ×100 存储，即"万分比"：1% = 100；播报要除以 100 并补 %）。
    /// 2026-09-11 用户实机校准：几丁棍 CritRateBase=500，游戏详情面板显示"暴击率 5%"。
    ///
    /// <para><b>2026-10-11 照屏幕放开全部 14 种</b>：游戏自己那张表就是
    /// <c>VIEquipAttr.ShowPercentage</c>（VIEquipAttr.cs:173-195，与 <c>VIAttrV2</c> :91-113 逐项相同）——
    /// AtkMul/DefMul/CritRateBase/CritMultiplierBase/CritRateDefBase/CritDmgMulDefBase/
    /// DmgAdditionBase/DmgDefBase/CritRate/CritMultiplier/CritRateDef/CritDmgMulDef/DmgAddition/DmgDef，
    /// 全都走同一个 ×0.1，不存在"两套基准"（旧注释的担心已被反编译证伪）。
    /// 掉落加成（1000=100%）确实不是同一套，但它们在那张表里**不占位**，
    /// 所以既不会被当百分比，也早就整行不播了（见 BuildEquipAttrText 的跳过名单）。</para></summary>
    static bool IsPercentAttr(BtlShare.EBGUAttrFloat t)
        => t == BtlShare.EBGUAttrFloat.AtkMul || t == BtlShare.EBGUAttrFloat.DefMul
        || t == BtlShare.EBGUAttrFloat.CritRateBase || t == BtlShare.EBGUAttrFloat.CritMultiplierBase
        || t == BtlShare.EBGUAttrFloat.CritRateDefBase || t == BtlShare.EBGUAttrFloat.CritDmgMulDefBase
        || t == BtlShare.EBGUAttrFloat.DmgAdditionBase || t == BtlShare.EBGUAttrFloat.DmgDefBase
        || t == BtlShare.EBGUAttrFloat.CritRate || t == BtlShare.EBGUAttrFloat.CritMultiplier
        || t == BtlShare.EBGUAttrFloat.CritRateDef || t == BtlShare.EBGUAttrFloat.CritDmgMulDef
        || t == BtlShare.EBGUAttrFloat.DmgAddition || t == BtlShare.EBGUAttrFloat.DmgDef;

    /// <summary>照 VIEquipAttr.UpdateEffectAttrValue:99 换算：<c>(int)((int)v * 0.1f) * 0.1f</c> ——
    /// 先 <c>(int)</c> 截断（DSEquipDetail 存进去的就是 int），再 ×0.1，**只截一次**：
    /// 保一位小数、截断不四舍五入（500→"5%"、250→"2.5%"、1234→"12.3%"，不是 12.34%）。
    /// 注意装备这条链**没有**玩家面板那两步补偿（暴击伤害 +13000 / 伤害减免封顶 8000）。</summary>
    static string FormatPercent(float v)
    {
        int raw = (int)v;
        float p = (float)(int)(raw * 0.1f) * 0.1f;
        return p.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>
    /// 按天赋 ID 查描述（对外入口）。对 raw 结果统一做富文本清理：
    /// 剥 &lt;...&gt; 标签 / {} [] 占位 / "B1HeavyAttack" 等输入动作 token（棍法描述漏英文）。
    /// </summary>
    public static string? ResolveTalentDescription(int talentId)
    {
        return B1WidgetResolvers.CleanRichText(ResolveTalentDescriptionRaw(talentId));
    }

    /// <summary>
    /// 按天赋 ID 查描述（原始）。
    /// 数据链路（反编译 VILegacyTalentDesc/VISpellDetail 确认）：
    /// BGW_GameDB.GetTalentDisplayDesc(id) → FUStTalentDisplayDesc → EffectDesc(key)
    /// → GSLocalization.ToFText 解析为中文。
    /// </summary>
    static string? ResolveTalentDescriptionRaw(int talentId)
    {
        try
        {
            if (talentId <= 0) return null;

            // ── 方案 1：BGW_GameDB.GetTalentDisplayDesc → GetTalentDisplayCfg → EffectDesc（开发者同款）──
            try
            {
                var td = b1.BGW_GameDB.GetTalentDisplayDesc(talentId);
                if (td != null)
                {
                    // 已学等级（常规天赋 FindTalent.Level；棍法 legacy 天赋单级，保持默认 1）。
                    // 必须用 ActorHelper(PlayerActor) 而非 Actor(DSRoleActor)——后者无 FindTalent。
                    var level = 1;
                    try
                    {
                        var talent = GSG.GamePlayer?.ActorHelper?.FindTalent(talentId);
                        if (talent != null && talent.Level > 0) level = talent.Level;
                    }
                    catch { }

                    var cfgM = typeof(b1.BGW_GameDB).GetMethod("GetTalentDisplayCfg",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                    var cfg = cfgM?.Invoke(null, new object[] { td, level });
                    if (cfg != null)
                    {
                        foreach (var p in cfg.GetType().GetProperties(
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
                        {
                            try
                            {
                                var v = p.GetValue(cfg);
                                if (v == null) continue;
                                var s = v.ToString();
                                if (string.IsNullOrEmpty(s) || s.Contains("System.") || s == p.Name) continue;
                                if (p.Name.Contains("Desc") || p.Name.Contains("Effect") || p.Name.Contains("Brief"))
                                {
                                    var resolved = B1WidgetResolvers.ResolveFText(s);
                                    A11yLog.Debug($"[TalentDesc] {talentId} Lv{level} {p.Name} key={s} => {resolved}");
                                    if (!string.IsNullOrEmpty(resolved) && resolved != s)
                                        return resolved;
                                    if (!string.IsNullOrEmpty(s) && !s.StartsWith("FUSt"))
                                        return s;
                                }
                            }
                            catch { }
                        }
                        // 无 Desc 字段时返回第一个有值文本字段
                        foreach (var p in cfg.GetType().GetProperties(
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
                        {
                            try
                            {
                                var v = p.GetValue(cfg);
                                if (v == null) continue;
                                var s = v.ToString();
                                if (string.IsNullOrEmpty(s) || s.Contains("System.") || s == p.Name) continue;
                                if (s.Length > 4)
                                {
                                    A11yLog.Debug($"[TalentDesc] {talentId} Lv{level} {p.Name} = {s}");
                                    return s;
                                }
                            }
                            catch { }
                        }
                    }
                    else A11yLog.Warning($"[TalentDesc] GetTalentDisplayCfg({talentId}, {level}) = null");
                }
                else A11yLog.Warning($"[TalentDesc] GetTalentDisplayDesc({talentId}) = null");
            }
            catch (Exception ex) { A11yLog.Warning($"[TalentDesc] BGW_GameDB 链路异常: {ex.Message}"); }

            // ── 方案 2：修行页技能描述（ContentSkillRoot.TxtSkillDesc）──
            try
            {
                var top = GSG.UIMgr?.GetStackTopUIPage();
                if (top != null)
                {
                    var topName = top.GetType().Name;
                    if (topName == "UITalentMain" || topName == "UILearnTalent")
                    {
                        var root = top.GetRootBUIWidget();
                        if (root != null)
                        {
                            var skillDesc = ReadChildText(root, "TxtSkillDesc");
                            if (!string.IsNullOrEmpty(skillDesc)) return skillDesc;

                            // 详情面板描述滚动区（已解锁天赋的描述）
                            var con = WidgetTreeDumper.FindChildByName(root, "DescCon_Spell");
                            if (con != null && con.IsValidLowLevel())
                            {
                                var desc = FindFirstTextRecursive(con, 0, 14);
                                if (!string.IsNullOrEmpty(desc)) return desc;
                            }

                            // 天赋说明/解锁条件
                            var tips = ReadChildText(root, "TxtSPCostTips");
                            if (!string.IsNullOrEmpty(tips)) return tips;
                        }
                    }
                }
            }
            catch { }

            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取背包详情面板（UIBagMain.ItemDetail）指定名称的文本控件内容</summary>
    static string? ReadDetailPanelText(string textFieldName)
    {
        try
        {
            var detail = ReadDetailPanel();
            if (detail == null) return null;

            var txtField = detail.GetType().GetField(textFieldName,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var txt = txtField?.GetValue(detail);
            if (txt == null) return null;

            return ReadTextReflect(txt);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>栈顶页的 <c>ItemDetail</c> 视图对象（行囊页 = <c>VIItemDetail</c>；读不到返回 null）。
    /// 只取页面自己声明的那个字段，不沿继承链找——与加"对号"之前的取法逐字一致。</summary>
    static object? ReadDetailPanel()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;

            var detailField = topPage.GetType().GetField("ItemDetail",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            return detailField?.GetValue(topPage);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 详情面板<b>自己认的物品 ID</b>——就是它此刻显示的那一件；读不到返回 null。
    ///
    /// <para><b>为什么需要它（2026-10-11 用户报"行囊页焦点是甲、N 键念出来的是乙的描述"）</b>：
    /// <see cref="ReadDetailPanelText"/> 读的是"面板上此刻的文字"，而那段文字是<b>游戏自己的选中物品</b>
    /// 决定的（<c>UIBagMain.ShowDetail</c> ← <c>DataStore.ItemPanelDS.ActiveItem</c>，由
    /// <c>VIItemPanel.OnAiming</c> 在"真实焦点变化"时写入），跟"我们此刻要念哪一件"是两份状态。
    /// 只要它们没对齐，面板文字就不是这一件的——照读就是"名字念甲、描述念乙"。
    /// 面板的 ID 与那段文字是<b>同一处回调里一起写的</b>（<c>VIItemDetail.OnItemIdChange</c> 用同一个
    /// NewValue 既填文字又留 ID），所以拿它对一下，就能判断这段文字到底是不是这一件的。</para>
    ///
    /// <para><b>链路</b>（反编译实锤）：栈顶页字段 <c>ItemDetail</c>（VIItemDetail 视图）
    /// → 字段 <c>DataStore</c>（DSItemDetail，继承 DSDetailBase）
    /// → 公有字段 <c>ItemId</c>（GSUIBiProp&lt;int&gt;）。任一环读不到（换了页、有弹窗压在栈顶、
    /// 游戏以后改了字段名）都返回 null，<b>调用方一律当作"对不上"</b>——宁可用表里那份糙一点的文字，
    /// 也不念一件不属于当前焦点的东西。</para>
    /// </summary>
    static int? ReadDetailPanelItemId()
    {
        try
        {
            var detail = ReadDetailPanel();
            if (detail == null) return null;

            var ds = GetFieldInHierarchy(detail, "DataStore");
            if (ds == null) return null;

            return ReadBiPropInt(GetFieldInHierarchy(ds, "ItemId"));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按名称读取子文本控件内容</summary>
    static string? ReadChildText(UnrealEngine.UMG.UWidget root, string childName)
    {
        try
        {
            var w = WidgetTreeDumper.FindChildByName(root, childName);
            if (w == null || !w.IsValidLowLevel()) return null;
            return ReadTextReflect(w);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>反射读取文本控件内容（兼容 UTextBlock / URichTextBlock / GSScaleText 等）</summary>
    static string? ReadTextReflect(object txt)
    {
        try
        {
            var m = txt.GetType().GetMethod("GetText", Type.EmptyTypes);
            var s = m?.Invoke(txt, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;

            var prop = txt.GetType().GetProperty("Text");
            s = prop?.GetValue(txt)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
        }
        catch { }
        return null;
    }

    /// <summary>递归查找第一个有文本的控件（描述滚动区内）</summary>
    static string? FindFirstTextRecursive(UnrealEngine.UMG.UWidget widget, int depth, int maxDepth)
    {
        if (depth > maxDepth || widget == null || !widget.IsValidLowLevel()) return null;
        try
        {
            var deref = WidgetTreeDumper.Dereference(widget);
            if (deref != widget) return FindFirstTextRecursive(deref!, depth + 1, maxDepth);

            var cn = WkUtils.GetClassName(widget);
            if (cn is "TextBlock" or "GSScaleText" or "GSRichScaleText" or "RichTextBlock"
                or "GSInputRichTextBlock" or "UTextBlock")
            {
                var s = ReadTextReflect(widget);
                if (!string.IsNullOrEmpty(s)) return s;
            }

            if (widget is UnrealEngine.UMG.UPanelWidget panel)
            {
                var cc = panel.GetChildrenCount();
                for (int i = 0; i < cc; i++)
                {
                    var found = FindFirstTextRecursive(panel.GetChildAt(i), depth + 1, maxDepth);
                    if (!string.IsNullOrEmpty(found)) return found;
                }
            }
        }
        catch { }
        return null;
    }
}
