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
    static int _lastSelectId = -1;   // 上次选中棍子 ID（跳格子播报基线）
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

            // ── 详情区右侧目标武器 = 当前选中棍子（跳格子就变，2026-09-05 老师方案：只播名字）──
            var cmp = ReadField(ds, "EquipDetailCompare");
            var selectDetail = cmp == null ? null : ReadField(cmp, "SelectEquipDetail");
            int selectId = ReadGoodsId(selectDetail);

            // ── 打开页面：播报页面名（首次就绪即播，铸造页无"货币基线"需求）──
            if (_lastPageType < 0)
            {
                _lastPageType = pageType;
                _lastTreeId = ReadBiPropInt(ReadField(ds, "TreeId")) ?? 0;
                _lastSelectId = selectId;   // 打开页基线：页面名后不重复播当前棍名
                var name = ResolvePageName(topPage);
                A11yLog.Info($"[WeaponBuild] 打开: 类型={pageType}");
                OnAnnounce?.Invoke(name);
                return;
            }

            // ── 视图切换（列表↔树）：只认 pageType。TreeId 会随选中武器跨系列变化
            //    （=选中武器的根武器），不能当视图信号，否则跳格子会反复误播"返回列表"──
            if (pageType != _lastPageType)
            {
                _lastPageType = pageType;
                _lastTreeId = ReadBiPropInt(ReadField(ds, "TreeId")) ?? 0;
                A11yLog.Info($"[WeaponBuild] 视图切换: 类型={pageType}");
                OnAnnounce?.Invoke(pageType == 1 ? "锻造树" : "返回列表");
                return;
            }

            // ── 跳格子：只播选中棍子名（"X将重铸为Y"只留在 Y 键详情里）──
            if (selectId != _lastSelectId)
            {
                _lastSelectId = selectId;
                if (selectId > 0)
                {
                    var nm = BagItemTracker.ResolveEquipName(selectId);
                    if (!string.IsNullOrEmpty(nm)) OnAnnounce?.Invoke(nm!);
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[WeaponBuild] 轮询异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _lastPageType = -1;
        _lastTreeId = -1;
        _lastSelectId = -1;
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

            // ── 详情数据状态（IsFirstBuild/IsCurForge/IsUnlock）──
            if (detail != null)
            {
                if (ReadFieldBool(detail, "IsFirstBuild")) parts.Add("首次锻造");
                if (!ReadFieldBool(detail, "IsUnlock")) parts.Add("未解锁，不可锻造");
            }

            // ── 材料（优先详情区 CostItemList 实时数据，兜底数据表）──
            var costText = detail != null ? BagItemTracker.BuildEquipCostTextFromDetail(detail) : null;
            if (string.IsNullOrEmpty(costText)) costText = BuildCostTextFromTable(detailId);
            if (!string.IsNullOrEmpty(costText)) parts.Add(costText!);

            // ── 关键道具（解锁该武器所需的特殊材料，CostItemList 不含；漏报会误以为材料齐了）──
            var keyText = detail != null ? BagItemTracker.BuildKeyCostTextFromDetail(detail) : null;
            if (string.IsNullOrEmpty(keyText)) keyText = BuildKeyCostTextFromTable(detailId);
            if (!string.IsNullOrEmpty(keyText)) parts.Add(keyText!);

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

    /// <summary>关键道具文本（数据表兜底）：WeaponBuildDesc.KeyItemList（ResB1.ItemOne：Id+Num）。</summary>
    static string? BuildKeyCostTextFromTable(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            var desc = GameDBRuntime.GetWeaponBuildDesc(equipId);
            if (desc == null) return null;
            var keys = ReadField(desc, "keyItemList_") as System.Collections.IList;
            if (keys == null || keys.Count == 0) return null;

            var parts = new List<string>();
            foreach (var k in keys)
            {
                if (k == null) continue;
                int id = ReadFieldInt(k, "id_");
                int num = ReadFieldInt(k, "num_");
                if (id <= 0 || num <= 0) continue;
                var name = id == 1002 ? "灵蕴" : BagItemTracker.ResolveItemName(id);
                if (string.IsNullOrEmpty(name)) continue;
                parts.Add($"{name}{num}个");
            }
            return parts.Count > 0 ? "关键道具：" + string.Join("，", parts) : null;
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
