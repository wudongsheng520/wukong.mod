using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 土地庙炼精页（UISoulSkillStrength / EnPageID.SoulSkillStrength=73）朗读。
///
/// 2026-08-16 摸底（反编译 B1UI_GSE.Script.dll + GameDBRuntime 实锤）：
/// - 顶层页面 UISoulSkillStrength，DataStore=DSSoulSkillStrength；格子=BITileView
///   （VIItemPanel&lt;DSBagItem, DSRoleSoulSkill&gt;，条目数据 DSRoleSoulSkill.SoulSkillId，
///   格子名走聚焦提取路径已可读，本类不重复播）。
/// - 详情区 DataStore.RZDDetail（DSRZDDetail 继承 DSUpgradeDetail 继承 DSDetailBase）：
///   ItemId=当前精魄 ID；CurLevel/MaxLevel=强化等级；EffectDescList=升级效果；
///   CostItemList=升级材料（DSCostItem：ItemId/CostNum/OwnNum/IsEnough）。
/// - 精魄数据表 SoulSkillDesc（ResB1）：SkillName/CastEnergy(化身元气消耗)/Type(变化/模仿)/
///   EffectTalentDesc(效果)/UpgradeDesc(升级描述)/UpgradeCostMoney(灵蕴)/CostItem(材料)。
/// - 升级树 CommUpgradeNode&lt;SoulSkillDesc&gt;：ParentNode/ChildNode 链，据此算 1 基等级
///   （Node.Level 字段游戏侧有 root=0 的 off-by-one，不走它）。
///
/// 播报策略：打开页报"精魂强化"；Y 键读详情+数据表综合描述
/// （名字/类型/等级/化身元气消耗/效果/升级效果/材料）。
///
/// <para><b>2026-11-12 改名：原来念「神力消耗」，是错的。</b>精魄耗的是<b>化身元气</b>，
/// 不是神力——依据三条：① 官方 Wiki「元气」词条写明元气分<b>化身元气</b>（施展化身）与<b>法宝元气</b>（激活法宝）
/// 两条，与对手打斗时同时恢复；② 反编译 <c>b1\BUS_MagicallyChangeComp.cs:111/930</c> 把
/// <c>SoulSkillDesc.CastEnergy</c> 直接写进 <c>EBGUAttrFloat.VigorEnergyMax</c>（化身元气上限）；
/// ③ 游戏自己的精魄详情页 <c>B1UI.GSUI\VIRZDDetail.cs:108</c> 也是拿这个 CastEnergy 换算成
/// 元气档位词条（<c>EUIWordID 1437+GetEnergyLevel(CastEnergy)</c>）。
/// 神力是变身那条（<c>CurEnergy</c>/<c>TransEnergyMax</c>），由法术详情页 <c>TxtEnergy</c> 负责，与本页无关。</para>
///
/// 行列播报（2026-09-29 补）：格子原来只报精魄名，不报行列。格子控件由 BP 生成、类名不在
/// C# 侧（本页字段实锤：GSTileView BITileView + VIItemPanel ItemPanel + DSSoulSkillStrength
/// DataStore），所以按"页面 + 带 CurEntryItemObj"识别，补尾缀的代码在聚焦链路
/// A11yMod\Patches\BUI_Button.cs（H_FocusEnter），行列本身走 BagGridLocator.CellPosSuffix
/// 的权威索引；本类不重复播，也不接管播报（首格吞掉/重复抑制仍由 UIFocusBuffer 原样负责）。
/// </summary>
public static class SoulSkillStrengthAnnouncer
{
    /// <summary>炼精页播报触发（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static bool _firstFocusPending;   // 打开后首个格子聚焦待吞（防打断页面名"精魂强化"）

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.SoulSkillStrength) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听（mod 重载/卸载时调用）。</summary>
    public static void Stop() => _active = false;

    static void StopListening() => _active = false;

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _firstFocusPending = true;
        A11yLog.Info("[SoulSkillStrength] 炼精页监听启动");
        OnAnnounce?.Invoke("精魂强化");
    }

    /// <summary>打开后首个格子聚焦是否吞掉（true=吞）：页面名"精魂强化"播报期间，
    /// 首个格子的聚焦朗读（interrupt:true）会打断页面名，故吞掉首个、仅后续导航播格子名。
    /// BagTabAnnouncer 在炼精页守卫里调用。</summary>
    public static bool EatFirstFocus()
    {
        if (!_firstFocusPending) return false;
        _firstFocusPending = false;
        return true;
    }

    /// <summary>Y 键：当前选中精魄的综合描述（名字/类型/等级/化身元气消耗/效果/升级效果/材料）。</summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null || topPage.GetType().Name != "UISoulSkillStrength") return null;

            int itemId = ReadCurrentItemId(topPage);
            if (itemId <= 0) return null;

            var soul = GameDBRuntime.GetSoulSkillDesc(itemId);
            var parts = new List<string>();

            // 名字（物品表优先，与拾遗页/精魄槽同链路）
            var name = BagItemTracker.ResolveSoulSkillName(itemId);
            if (!string.IsNullOrEmpty(name)) parts.Add(name!);

            if (soul != null)
            {
                // 类型（变化/模仿，映射为猜测值，OCR 确认后再校）
                var typeName = SoulTypeName(soul.Type);
                if (!string.IsNullOrEmpty(typeName)) parts.Add(typeName!);

                // 化身元气消耗（2026-11-12 由「神力消耗」更正：精魄耗的是化身元气，不是神力。
                // 念作"化身元气消耗 N"而不是"化身元气 N"，是为了跟 Shift+H 那类"当前元气还剩多少"区分开）
                if (soul.CastEnergy > 0)
                    parts.Add($"化身元气消耗 {FormatNum(soul.CastEnergy)}");
            }

            // 等级（升级树链，1 基）
            var lv = ComputeLevel(itemId);
            if (lv.max > 1)
            {
                parts.Add($"等级 {lv.cur}，最高 {lv.max}");
                if (lv.cur >= lv.max) parts.Add("已满级，不可强化");
            }

            // 效果描述（SoulSkillDesc.EffectTalentDesc 本地化 + 物品 EffectDesc）
            if (soul != null)
            {
                var eff = B1WidgetResolvers.ResolveFText(soul.EffectTalentDesc);
                if (!string.IsNullOrEmpty(eff))
                {
                    var clean = B1WidgetResolvers.CleanRichText(eff!);
                    if (!string.IsNullOrEmpty(clean)) parts.Add(clean!);
                }
            }
            var itemEffect = B1WidgetResolvers.ResolveFText(GameDBRuntime.GetItemDesc(itemId)?.EffectDesc);
            if (!string.IsNullOrEmpty(itemEffect))
            {
                var clean = B1WidgetResolvers.CleanRichText(itemEffect!);
                if (!string.IsNullOrEmpty(clean) && !parts.Contains(clean!, StringComparer.Ordinal))
                    parts.Add(clean!);
            }

            // 升级效果（详情区 EffectDescList 优先，兜底数据表 UpgradeDesc）
            var detail = ReadDetail(topPage);
            var upEff = ReadUpgradeEffects(detail);
            if (string.IsNullOrEmpty(upEff)) upEff = ReadUpgradeEffectsFromTable(soul);
            if (!string.IsNullOrEmpty(upEff)) parts.Add($"升级效果，{upEff}");

            // 材料（详情区 CostItemList 实时数据优先，兜底数据表 CostItem+灵蕴）
            var cost = BagItemTracker.BuildEquipCostTextFromDetail(detail);
            if (string.IsNullOrEmpty(cost)) cost = BuildCostFromTable(soul);
            if (!string.IsNullOrEmpty(cost)) parts.Add(cost!);

            return parts.Count > 0 ? string.Join("。", parts) : null;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SoulSkillStrength] Y键详情异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    // ── 数据读取 ──

    /// <summary>详情数据对象 DataStore.RZDDetail（DSRZDDetail）。</summary>
    static object? ReadDetail(GSUIPage topPage)
    {
        var ds = ReadField(topPage, "DataStore");
        return ds == null ? null : ReadField(ds, "RZDDetail");
    }

    /// <summary>当前精魄 ID：详情区 RZDDetail.ItemId 优先，格子 ActiveItem 兜底。</summary>
    static int ReadCurrentItemId(GSUIPage topPage)
    {
        var detail = ReadDetail(topPage);
        int id = detail == null ? 0 : ReadBiPropInt(GetFieldInHierarchy(detail, "ItemId")) ?? 0;
        if (id > 0) return id;

        try
        {
            // 兜底：ItemPanel.DataStore.ActiveItem.Value（DSRoleSoulSkill.SoulSkillId）
            var ip = ReadField(topPage, "ItemPanel");
            var ipDs = ReadField(ip, "DataStore");
            var active = ReadField(ipDs, "ActiveItem");
            var item = active?.GetType().GetProperty("Value")?.GetValue(active);
            if (item != null)
            {
                var p = item.GetType().GetProperty("SoulSkillId", _flags);
                if (p?.GetValue(item) is int pid && pid > 0) return pid;
                id = ReadBiPropInt(ReadField(item, "_SoulSkillId")) ?? 0;
            }
        }
        catch { }
        return id;
    }

    /// <summary>沿升级树算 1 基等级：(当前, 最高)。Node.Level 游戏侧 root=0 off-by-one，不走。</summary>
    static (int cur, int max) ComputeLevel(int itemId)
    {
        try
        {
            var node = GameDBRuntime.GetSoulSkillNode(itemId);
            if (node == null) return (0, 0);

            int cur = 1;
            for (var p = ReadField(node, "ParentNode"); p != null; p = ReadField(p, "ParentNode"))
                cur++;

            object? root = node;
            for (var p = ReadField(node, "ParentNode"); p != null; p = ReadField(p, "ParentNode"))
                root = p;

            int max = 1;
            for (var c = ReadField(root, "ChildNode"); c != null; c = ReadField(c, "ChildNode"))
                max++;

            return (cur, max);
        }
        catch { return (0, 0); }
    }

    /// <summary>升级效果（详情区 EffectDescList：GSUIBiProp&lt;List&lt;DSEffectDesc&gt;&gt;
    /// → DSEffectDesc.EffectDesc 为 GSUIBiProp&lt;FText&gt;，游戏已本地化）。</summary>
    static string? ReadUpgradeEffects(object? detail)
    {
        try
        {
            if (detail == null) return null;
            var eff = GetFieldInHierarchy(detail, "EffectDescList");
            var list = eff?.GetType().GetProperty("Value")?.GetValue(eff);
            if (list is not System.Collections.IEnumerable en) return null;

            var parts = new List<string>();
            foreach (var e in en)
            {
                if (e == null || parts.Count >= 6) break;
                var ed = ReadField(e, "EffectDesc");
                var val = ed?.GetType().GetProperty("Value")?.GetValue(ed);
                var s = val?.ToString();
                if (string.IsNullOrEmpty(s) || s == "None") continue;
                var c = B1WidgetResolvers.CleanRichText(s!);
                if (!string.IsNullOrEmpty(c) && !parts.Contains(c!, StringComparer.Ordinal))
                    parts.Add(c!);
            }
            return parts.Count == 0 ? null : string.Join("。", parts);
        }
        catch { return null; }
    }

    /// <summary>升级效果兜底：SoulSkillDesc.UpgradeDesc（RepeatedField&lt;string&gt;，本地化 key）。</summary>
    static string? ReadUpgradeEffectsFromTable(object? soul)
    {
        try
        {
            if (soul == null) return null;
            var list = ReadField(soul, "upgradeDesc_") as System.Collections.IEnumerable;
            if (list == null) return null;

            var parts = new List<string>();
            foreach (var s in list)
            {
                if (s == null || parts.Count >= 6) break;
                var resolved = B1WidgetResolvers.ResolveFText(s.ToString());
                if (string.IsNullOrEmpty(resolved)) continue;
                var c = B1WidgetResolvers.CleanRichText(resolved!);
                if (!string.IsNullOrEmpty(c) && !parts.Contains(c!, StringComparer.Ordinal))
                    parts.Add(c!);
            }
            return parts.Count == 0 ? null : string.Join("。", parts);
        }
        catch { return null; }
    }

    /// <summary>材料兜底：SoulSkillDesc.CostItem（ItemOne：Id+Num）+ UpgradeCostMoney（灵蕴）。</summary>
    static string? BuildCostFromTable(object? soul)
    {
        try
        {
            if (soul == null) return null;
            var parts = new List<string>();

            var costItems = ReadField(soul, "costItem_") as System.Collections.IEnumerable;
            if (costItems != null)
            {
                foreach (var c in costItems)
                {
                    if (c == null) continue;
                    int id = ReadIntPropOrField(c, "Id", "id_");
                    int num = ReadIntPropOrField(c, "Num", "num_");
                    if (id <= 0 || num <= 0) continue;
                    var matName = id == 1002 ? "灵蕴" : BagItemTracker.ResolveItemName(id);
                    if (string.IsNullOrEmpty(matName)) continue;
                    parts.Add($"{matName}{num}个");
                }
            }

            int money = ReadIntPropOrField(soul, "UpgradeCostMoney", "upgradeCostMoney_");
            if (money > 0) parts.Add($"灵蕴{money}");

            return parts.Count == 0 ? null : "需要：" + string.Join("，", parts);
        }
        catch { return null; }
    }

    /// <summary>精魄类型（ResB1.SoulSkillType）→ 中文。映射为猜测值，待 OCR 确认。</summary>
    static string? SoulTypeName(object type)
    {
        try
        {
            int t = Convert.ToInt32(type);
            return t switch
            {
                0 => "变化",
                1 => "模仿",
                _ => null,
            };
        }
        catch { return null; }
    }

    static string FormatNum(float v) => v.ToString("0.##");

    // ── 反射工具 ──

    static object? ReadField(object? obj, string name)
    {
        try { return obj?.GetType().GetField(name, _flags)?.GetValue(obj); }
        catch { return null; }
    }

    /// <summary>沿继承链查找字段（DSRZDDetail 的 ItemId/CurLevel 等在基类 DSDetailBase/DSUpgradeDetail）。</summary>
    static object? GetFieldInHierarchy(object? obj, string name)
    {
        try
        {
            for (var t = obj?.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, _flags);
                if (f != null) return f.GetValue(obj);
            }
        }
        catch { }
        return null;
    }

    /// <summary>GSUIBiProp&lt;int&gt; 包装取值（Value 属性 → MValue 字段）。</summary>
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
            return null;
        }
        catch { return null; }
    }

    static int ReadIntPropOrField(object obj, string propName, string fieldName)
    {
        try
        {
            var p = obj.GetType().GetProperty(propName, _flags);
            if (p?.GetValue(obj) is int pv && pv > 0) return pv;
            var f = obj.GetType().GetField(fieldName, _flags);
            if (f?.GetValue(obj) is int fv && fv > 0) return fv;
        }
        catch { }
        return 0;
    }
}
