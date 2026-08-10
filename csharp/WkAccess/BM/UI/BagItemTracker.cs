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
    }

    static BagFocusKind _currentKind = BagFocusKind.None;
    static int _currentItemId;
    static int _currentEquipId;
    static int _currentTalentId;

    /// <summary>当前聚焦背包物品的 ID（行囊物品/随身之物）</summary>
    public static int CurrentItemId => _currentItemId;

    /// <summary>当前聚焦披挂装备的 ID</summary>
    public static int CurrentEquipId => _currentEquipId;

    /// <summary>当前聚焦修行天赋的 ID</summary>
    public static int CurrentTalentId => _currentTalentId;

    /// <summary>当前聚焦对象类型</summary>
    public static BagFocusKind CurrentKind => _currentKind;

    /// <summary>清除跟踪状态（离开行囊/披挂界面时调用，避免 Y 键读到残留对象）</summary>
    public static void Clear()
    {
        _currentKind = BagFocusKind.None;
        _currentItemId = 0;
        _currentEquipId = 0;
        _currentTalentId = 0;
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
        _currentEquipId = TryGetEquipId(w);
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

    /// <summary>从披挂装备/珍玩槽解析装备 ID（FName 槽位 → EquipList.Position → Id）</summary>
    static int TryGetEquipId(UUserWidget w)
    {
        try
        {
            var name = w.GetFName().ToString();
            var idx = B1WidgetResolvers.ParseSlotIndex(name);
            if (idx < 0 || GSG.GamePlayer == null) return 0;

            var slotType = (EEquipSlotType)idx;
            var position = DSEquipMain.GetEquipTypeBySlotType(slotType);
            foreach (var ew in GSG.GamePlayer.Actor.Wear.EquipList.ValueList)
            {
                if (ew.Position == position) return ew.Id;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>从天赋条目父级 Overlay 名解析天赋 ID（TalentItemCon_100601 → 100601）</summary>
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
                    if (int.TryParse(fname.Substring("TalentItemCon_".Length), out var id))
                        return id;
                    return 0;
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
            case BagFocusKind.Talent: return ResolveTalentName(_currentTalentId);
            default: return null;
        }
    }

    /// <summary>解析当前聚焦对象的描述（实时查询）</summary>
    public static string? ResolveCurrentDescription()
    {
        switch (_currentKind)
        {
            case BagFocusKind.BagItem: return ResolveItemDescription(_currentItemId);
            case BagFocusKind.Equip: return ResolveEquipDescription(_currentEquipId);
            case BagFocusKind.Talent: return ResolveTalentDescription(_currentTalentId);
            default: return null;
        }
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

    /// <summary>
    /// 按物品 ID 查描述。
    /// 优先读取背包详情面板（UIBagMain.ItemDetail.TxtEffectDesc）的最终渲染文本——
    /// 游戏选中物品时会自动更新该面板（本地化已完成），GetItemDesc().Desc 为空不可用。
    /// </summary>
    public static string? ResolveItemDescription(int itemId)
    {
        try
        {
            if (itemId <= 0) return null;

            // 方案 1：详情面板文本（最终显示效果）
            var desc = ReadDetailPanelText("TxtEffectDesc");
            if (!string.IsNullOrEmpty(desc)) return desc;

            // 方案 2：故事背景文本
            desc = ReadDetailPanelText("TxtStory");
            if (!string.IsNullOrEmpty(desc)) return desc;

            // 方案 3：回退到 GameDB（可能为空）
            var item = GameDBRuntime.GetItemDesc(itemId);
            return B1WidgetResolvers.CleanEquipName(item?.Desc);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按装备 ID 查描述（效果描述）</summary>
    public static string? ResolveEquipDescription(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            var desc = GameDBRuntime.GetEquipDesc(equipId);
            return B1WidgetResolvers.CleanEquipName(desc?.EquipEffectDesc);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 按天赋 ID 查描述。
    /// 数据链路（反编译 VILegacyTalentDesc/VISpellDetail 确认）：
    /// BGW_GameDB.GetTalentDisplayDesc(id) → FUStTalentDisplayDesc → EffectDesc(key)
    /// → GSLocalization.ToFText 解析为中文。
    /// </summary>
    public static string? ResolveTalentDescription(int talentId)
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
                    // 已学等级（Lv.99 说明有等级数据）
                    var level = 1;
                    try
                    {
                        var findM = GSG.GamePlayer?.Actor?.GetType().GetMethod("FindTalent");
                        var ft = findM?.Invoke(GSG.GamePlayer.Actor, new object[] { talentId });
                        var lvProp = ft?.GetType().GetProperty("Level");
                        if (lvProp?.GetValue(ft) is int lv && lv > 0) level = lv;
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
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;

            var detailField = topPage.GetType().GetField("ItemDetail",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var detail = detailField?.GetValue(topPage);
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
