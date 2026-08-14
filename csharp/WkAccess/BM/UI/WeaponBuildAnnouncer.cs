using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 兵器铸造页（UIWeaponBuild / EnPageID.WeaponBuild=46、角色兵器铸造 RoleWeaponBuild=47）朗读。
///
/// 结构（2026-08-14 反编译实锤 + 用户 OCR 实机验证，勿猜）：
/// - 顶层页面 = UIWeaponBuild（base=UIRolePage），DataStore = DSWeaponBuild
///   - WeaponBuildPageType（EWeaponBuildPageType）：ScrollList=0 列表 / WeaponTree=1 武器树
///   - 列表模式：ItemPanel(DSItemPanel&lt;DSBagItem,DSBuildEquipItem&gt;).ActiveItem = 当前选中条目
///   - 详情/强化区：DataStore.EquipDetailCompare（DSEquipDetailCompare）
///     - CompareEquipDetail（DSEquipDetail）= 左侧原武器（当前持有）
///     - SelectEquipDetail（DSEquipDetail）= 右侧目标武器（锻造/重铸目标）
///     - 实机验证（2026-08-14）：列表只有一把武器（柳木棍）时，点确认进入"强化页"——
///       页面类型不变（仍 ScrollList），详情区变为"原兵器（左）将重铸为新兵器（右）"
///       （柳木棍→鳞棍·双蛇、攻击30→40、玉垂牙/辟精石/灵蕴材料，OCR 实锤）。
/// - 详情 DSEquipDetail：GoodsId / AttrEffectId / CostItemList(GSUIBiList&lt;DSCostItem&gt;) /
///   IsUnlock / IsCurForge / IsFirstBuild / CurLevel / MaxLevel / AttrList
/// - 材料 DSCostItem（base=DSShowTips）：ItemId(基类) / CostNum / OwnNum / IsEnough
/// - 数据表 WeaponBuildDesc（ResB1）：RequireWeapon（前置武器）/ CostItem（材料 Id+Num）
/// </summary>
public static class WeaponBuildAnnouncer
{
    /// <summary>兵器铸造播报触发（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static int _lastPageType = -1;   // 上次页面类型（-1=未初始化）
    static int _lastTreeId = -1;     // 上次武器树 ID
    static int _lastCompareId = -1;  // 上次原武器 ID（详情区左侧）
    static int _lastSelectId = -1;   // 上次目标武器 ID（详情区右侧）
    static bool _opened;             // 打开播报是否已发（防重开瞬间重复）
    static int _pollTick;
    static System.Threading.Timer? _timer;
    const int PollIntervalMs = 100;

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.WeaponBuild || pageId == EnPageID.RoleWeaponBuild) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听并释放定时器（mod 重载/卸载时调用）。</summary>
    public static void Stop()
    {
        _active = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    static void StopListening()
    {
        _active = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>外部轮询（SceneMonitor.OnTick 兜底调用，热重载后事件通道缺失时补启动）。</summary>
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

            bool isWeapon = topPage.GetType().Name == "UIWeaponBuild";
            if (!_active && isWeapon) TryStart();
            if (!_active) return;

            if (!isWeapon)
            {
                StopListening();
                return;
            }

            PollOnce(topPage);
        }
        catch { }
    }

    /// <summary>独立高频轮询体（定时器线程 → 游戏线程）。</summary>
    static void PollOnce(GSUIPage topPage)
    {
        try
        {
            if (Environment.TickCount - _pollTick < PollIntervalMs) return;
            _pollTick = Environment.TickCount;

            var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
            if (ds == null) return;

            // ── 页面类型：0=列表 1=武器树 ──
            int pageType = ReadBiPropInt(ReadField(ds, "WeaponBuildPageType")) ?? 0;

            // ── 详情/强化区：原武器（Compare）+ 目标武器（Select）──
            // 实机验证（2026-08-14）：点确认进强化页 = 详情区切换，页面类型不变。
            var cmp = ReadField(ds, "EquipDetailCompare");
            var compareDetail = cmp == null ? null : ReadField(cmp, "CompareEquipDetail");
            var selectDetail = cmp == null ? null : ReadField(cmp, "SelectEquipDetail");
            int compareId = ReadGoodsId(compareDetail);
            int selectId = ReadGoodsId(selectDetail);

            // 列表模式的 ActiveItem 作为补充信号（详情区可能延迟就绪）
            if (compareId <= 0 && selectId <= 0)
            {
                var ip = ReadField(ds, "ItemPanel");
                var activeProp = ip == null ? null : ReadField(ip, "ActiveItem");
                var item = activeProp?.GetType().GetProperty("Value")?.GetValue(activeProp);
                int listId = ReadItemEquipId(item);
                if (listId > 0) compareId = listId;
            }

            // ── 打开页面：播报页面名 + 当前内容（首次就绪即播，铸造页无"货币基线"需求）──
            if (_lastPageType < 0)
            {
                _lastPageType = pageType;
                _lastTreeId = ReadBiPropInt(ReadField(ds, "TreeId")) ?? 0;
                _lastCompareId = compareId;
                _lastSelectId = selectId;
                var name = ResolvePageName(topPage);
                A11yLog.Info($"[WeaponBuild] 打开: 类型={pageType} 原={compareId} 目标={selectId}");
                OnAnnounce?.Invoke(name);
                return;
            }

            // ── 视图切换（列表↔树）──
            int treeId = ReadBiPropInt(ReadField(ds, "TreeId")) ?? 0;
            if (pageType != _lastPageType || treeId != _lastTreeId)
            {
                _lastPageType = pageType;
                _lastTreeId = treeId;
                _lastCompareId = compareId;
                _lastSelectId = selectId;
                A11yLog.Info($"[WeaponBuild] 视图切换: 类型={pageType} 树={treeId} 原={compareId} 目标={selectId}");
                AnnounceCurrent(compareId, selectId, ds, pageType, treeId, "视图");
                return;
            }

            // ── 详情内容变化（原武器/目标武器）──
            if (compareId != _lastCompareId || selectId != _lastSelectId)
            {
                _lastCompareId = compareId;
                _lastSelectId = selectId;
                A11yLog.Info($"[WeaponBuild] 详情变化: 原={compareId} 目标={selectId}");
                AnnounceCurrent(compareId, selectId, ds, pageType, treeId, null);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[WeaponBuild] 轮询异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>按当前详情区内容播报：有目标武器 → "X将重铸/锻造为Y"；否则播当前武器名。</summary>
    static void AnnounceCurrent(int compareId, int selectId, object ds, int pageType, int treeId, string? reason)
    {
        try
        {
            string? text = null;
            if (selectId > 0 && selectId != compareId)
            {
                var from = BagItemTracker.ResolveEquipName(compareId);
                var to = BagItemTracker.ResolveEquipName(selectId);
                if (!string.IsNullOrEmpty(to))
                {
                    // 实机 OCR：标题"原兵器（左）将重铸为新兵器（右）"——已拥有原武器=重铸；
                    // 首造场景（无原武器）用"锻造"语义
                    if (!string.IsNullOrEmpty(from) && from != to)
                        text = $"{from}将重铸为{to}";
                    else
                        text = $"锻造{to}";
                }
            }
            else if (compareId > 0)
            {
                text = BagItemTracker.ResolveEquipName(compareId);
            }
            else if (selectId > 0)
            {
                text = BagItemTracker.ResolveEquipName(selectId);
            }

            if (!string.IsNullOrEmpty(text))
            {
                A11yLog.Info($"[WeaponBuild] 播报{(reason == null ? "" : "(" + reason + ")" )}: {text}");
                OnAnnounce?.Invoke(text!);
            }
        }
        catch { }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _lastPageType = -1;
        _lastTreeId = -1;
        _lastCompareId = -1;
        _lastSelectId = -1;
        _opened = false;
        A11yLog.Info("[WeaponBuild] 兵器铸造页监听启动");
        if (_timer == null)
        {
            _timer = new System.Threading.Timer(_ =>
            {
                try
                {
                    FThreading.RunOnGameThread(() =>
                    {
                        if (!_active) return;
                        var topPage = GSG.UIMgr?.GetStackTopUIPage();
                        if (topPage == null) { StopListening(); return; }
                        if (topPage.GetType().Name != "UIWeaponBuild") { StopListening(); return; }
                        PollOnce(topPage);
                    });
                }
                catch { }
            }, null, PollIntervalMs, PollIntervalMs);
        }
    }

    /// <summary>页面打开播报名：角色兵器铸造（IsInRole）或兵器铸造。</summary>
    static string ResolvePageName(GSUIPage topPage)
    {
        try
        {
            var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
            var isInRole = ds != null && ReadFieldBool(ds, "IsInRole");
            return isInRole ? "角色兵器铸造" : "兵器铸造";
        }
        catch { return "兵器铸造"; }
    }

    /// <summary>从 DSEquipDetail 读 GoodsId（GSUIBiProp 包装）。</summary>
    static int ReadGoodsId(object? detail)
    {
        if (detail == null) return 0;
        var v = ReadBiPropInt(ReadField(detail, "GoodsId"));
        if (v.HasValue && v.Value > 0) return v.Value;
        // 兜底：ItemId（部分详情场景）
        return ReadBiPropInt(ReadField(detail, "ItemId")) ?? 0;
    }

    /// <summary>从条目数据对象解析武器 ID（DSBuildEquipItem.EquipId，GSUIBiProp 包装）。</summary>
    static int ReadItemEquipId(object? item)
    {
        if (item == null) return 0;
        var v = ReadBiPropInt(ReadField(item, "EquipId"));
        if (v.HasValue && v.Value > 0) return v.Value;
        var raw = ReadField(item, "_EquipId");
        return ReadBiPropInt(raw) ?? 0;
    }

    /// <summary>
    /// 当前武器详情（Y 键调用）。
    /// 优先读详情区 DSEquipDetail（原/目标武器 + 实时材料拥有数，游戏 UI 同源）；
    /// 数据未就绪时回退 GameDB 数据表（属性/材料/前置武器）。
    /// </summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            if (topPage.GetType().Name != "UIWeaponBuild") return null;

            var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
            if (ds == null) return null;

            int pageType = ReadBiPropInt(ReadField(ds, "WeaponBuildPageType")) ?? 0;
            int treeId = ReadBiPropInt(ReadField(ds, "TreeId")) ?? 0;

            var cmp = ReadField(ds, "EquipDetailCompare");
            var compareDetail = cmp == null ? null : ReadField(cmp, "CompareEquipDetail");
            var selectDetail = cmp == null ? null : ReadField(cmp, "SelectEquipDetail");
            int compareId = ReadGoodsId(compareDetail);
            int selectId = ReadGoodsId(selectDetail);
            if (compareId <= 0 && selectId <= 0)
            {
                var ip = ReadField(ds, "ItemPanel");
                var activeProp = ip == null ? null : ReadField(ip, "ActiveItem");
                var item = activeProp?.GetType().GetProperty("Value")?.GetValue(activeProp);
                compareId = ReadItemEquipId(item);
            }

            // 详情主体：有目标武器（强化/重铸页）→ 读目标；否则读当前武器
            bool hasTarget = selectId > 0 && selectId != compareId;
            int detailId = hasTarget ? selectId : (compareId > 0 ? compareId : selectId);
            var detail = hasTarget ? selectDetail : (compareId > 0 ? compareDetail : selectDetail);
            if (detailId <= 0) return null;

            var name = BagItemTracker.ResolveEquipName(detailId);
            if (string.IsNullOrEmpty(name)) return null;

            var parts = new List<string> { name! };
            if (hasTarget && compareId > 0)
            {
                var from = BagItemTracker.ResolveEquipName(compareId);
                if (!string.IsNullOrEmpty(from) && from != name) parts.Insert(0, $"{from}将重铸为");
            }

            // ── 属性（装备表 AttrEffectId，与披挂铸造同款链路）──
            var attrText = BagItemTracker.ResolveEquipAttributeText(detailId);
            if (!string.IsNullOrEmpty(attrText)) parts.Add(attrText!);

            // ── 详情数据状态（IsFirstBuild/IsCurForge）──
            if (detail != null)
            {
                if (ReadFieldBool(detail, "IsFirstBuild")) parts.Add("首次锻造");
            }

            // ── 材料（优先详情区 CostItemList 实时数据，兜底数据表）──
            var costText = detail != null ? BuildCostTextFromDetail(detail) : null;
            if (string.IsNullOrEmpty(costText)) costText = BuildCostTextFromTable(detailId);
            if (!string.IsNullOrEmpty(costText)) parts.Add(costText!);

            // ── 前置武器（未解锁时）──
            if (!hasTarget)
            {
                var require = ReadRequireWeaponName(detailId);
                if (!string.IsNullOrEmpty(require)) parts.Add($"需要先拥有{require}");
            }

            // ── 文字描述 ──
            var desc = B1WidgetResolvers.CleanEquipName(
                GameDBRuntime.GetEquipDesc(detailId)?.EquipEffectDesc);
            if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);

            return parts.Count > 0 ? string.Join("。", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>从详情数据 CostItemList 读材料：DSCostItem（ItemId/CostNum/OwnNum/IsEnough）。
    /// 格式："需要玉垂牙8个（已有36），灵蕴2700（已有15907，不足）"。</summary>
    static string? BuildCostTextFromDetail(object detail)
    {
        try
        {
            var list = ReadField(detail, "CostItemList");
            var valueList = list?.GetType().GetProperty("ValueList")?.GetValue(list) as System.Collections.IList;
            if (valueList == null || valueList.Count == 0) return null;

            var parts = new List<string>();
            foreach (var c in valueList)
            {
                if (c == null) continue;
                int itemId = ReadBiPropInt(ReadField(c, "ItemId")) ?? 0;
                int cost = ReadBiPropInt(ReadField(c, "CostNum")) ?? 0;
                int own = ReadBiPropInt(ReadField(c, "OwnNum")) ?? 0;
                if (itemId <= 0 || cost <= 0) continue;
                var matName = itemId == 1002 ? "灵蕴" : BagItemTracker.ResolveItemName(itemId);
                if (string.IsNullOrEmpty(matName)) continue;
                var s = own > 0 ? $"{matName}{cost}个（已有{own}）" : $"{matName}{cost}个";
                if (!ReadFieldBool(c, "IsEnough")) s += "，不足";
                parts.Add(s);
            }
            return parts.Count > 0 ? "需要：" + string.Join("，", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>锻造材料文本（数据表兜底）：WeaponBuildDesc.CostItem（ResB1.ItemOne：Id+Num）。</summary>
    static string? BuildCostTextFromTable(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            var desc = GameDBRuntime.GetWeaponBuildDesc(equipId);
            if (desc == null) return null;
            var cost = ReadField(desc, "costItem_") as System.Collections.IList;
            if (cost == null || cost.Count == 0) return null;

            var parts = new List<string>();
            foreach (var c in cost)
            {
                if (c == null) continue;
                int id = ReadFieldInt(c, "id_");
                int num = ReadFieldInt(c, "num_");
                if (id <= 0 || num <= 0) continue;
                var matName = id == 1002 ? "灵蕴" : BagItemTracker.ResolveItemName(id);
                if (string.IsNullOrEmpty(matName)) continue;
                parts.Add($"{matName}{num}个");
            }
            return parts.Count > 0 ? "需要：" + string.Join("，", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>前置武器名（WeaponBuildDesc.RequireWeapon → EquipDesc.EquipName）。</summary>
    static string? ReadRequireWeaponName(int equipId)
    {
        try
        {
            var desc = GameDBRuntime.GetWeaponBuildDesc(equipId);
            if (desc == null) return null;
            int require = ReadFieldInt(desc, "requireWeapon_");
            if (require <= 0) return null;
            return BagItemTracker.ResolveEquipName(require);
        }
        catch { return null; }
    }

    // ── 反射工具 ──

    static object? ReadField(object? obj, string name)
    {
        try
        {
            return obj?.GetType().GetField(name, _flags)?.GetValue(obj);
        }
        catch { return null; }
    }

    static int ReadFieldInt(object? obj, string name)
    {
        try
        {
            var v = ReadField(obj, name);
            return v is int i ? i : 0;
        }
        catch { return 0; }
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
