using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 兵器铸造页（UIWeaponBuild / EnPageID.WeaponBuild=46、角色兵器铸造 RoleWeaponBuild=47）朗读。
///
/// 结构（2026-08-14 反编译实锤，勿猜）：
/// - 顶层页面 = UIWeaponBuild（base=UIRolePage），DataStore = DSWeaponBuild
///   - WeaponBuildPageType（EWeaponBuildPageType）：ScrollList=0 列表 / WeaponTree=1 武器树
///   - 列表模式：ItemPanel(DSItemPanel&lt;DSBagItem,DSBuildEquipItem&gt;).ActiveItem = 当前选中条目
///   - 树模式：TreeId + WeaponTreeDic/TreeList（DSWeaponTree），当前树 SelectedEquipId = 选中武器
///   - DSWeaponTree.BuildEquipItemDic（Dictionary&lt;int,DSBuildEquipItem&gt;，key=EquipId）→ 节点状态
/// - 条目 DSBuildEquipItem：EquipId / CurEquipUid / CanBuild / IsBuild / IsFirstBuild /
///   CanUnlock / IsUnlock / IsSelected / BuildEquipItemStat(Selected/NotSelected/Deactive) /
///   BuildScene(Build=锻造新/Rebuild=重铸)
/// - 详情 DSEquipDetail（UIWeaponBuild.EquipDetailCompareDStore → DSEquipDetailCompare → SelectEquipDetail）：
///   GoodsId / AttrEffectId / CostItemList(GSUIBiList&lt;DSCostItem&gt;) / IsUnlock / IsCurForge / IsFirstBuild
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
    static int _lastEquipId = -1;    // 上次选中武器 ID
    static bool _firstItemPending;   // 打开后的首次选中就绪 = 静默基线（用户需求：按键才播）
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

            // ── 当前选中武器 ID（列表/树统一）──
            int equipId = 0;
            int treeId = 0;
            if (pageType == 1)
            {
                // 树模式：TreeId + 当前树的 SelectedEquipId
                treeId = ReadBiPropInt(ReadField(ds, "TreeId")) ?? 0;
                var tree = FindWeaponTree(ds, treeId);
                equipId = tree == null ? 0 : (ReadBiPropInt(ReadField(tree, "SelectedEquipId")) ?? 0);
            }
            else
            {
                // 列表模式：ItemPanel.ActiveItem → DSBuildEquipItem → EquipId
                var ip = ReadField(ds, "ItemPanel");
                var activeProp = ip == null ? null : ReadField(ip, "ActiveItem");
                var item = activeProp?.GetType().GetProperty("Value")?.GetValue(activeProp);
                equipId = ReadItemEquipId(item);
            }

            // ── 打开页面：播报页面名 ──
            if (_lastPageType < 0)
            {
                _lastPageType = pageType;
                _lastTreeId = treeId;
                _lastEquipId = equipId;
                _firstItemPending = true;
                var name = ResolvePageName(topPage);
                A11yLog.Info($"[WeaponBuild] 打开: 类型={pageType} 树={treeId} 武器={equipId}");
                OnAnnounce?.Invoke(name);
                return;
            }

            // ── 视图切换（列表↔树）──
            if (pageType != _lastPageType || treeId != _lastTreeId)
            {
                _lastPageType = pageType;
                _lastTreeId = treeId;
                _lastEquipId = equipId;
                _firstItemPending = true;   // 切视图后首个选中走静默基线
                A11yLog.Info($"[WeaponBuild] 视图切换: 类型={pageType} 树={treeId}（静默基线）");
                return;
            }

            // ── 选中变化 ──
            if (equipId != _lastEquipId)
            {
                bool silentBaseline = _firstItemPending && _lastEquipId <= 0;
                _firstItemPending = false;
                _lastEquipId = equipId;
                if (silentBaseline)
                {
                    A11yLog.Debug($"[WeaponBuild] 选中就绪(静默基线): {equipId}");
                    return;
                }
                if (equipId <= 0) return;

                var text = BuildSelectedText(equipId, ds, pageType, treeId);
                if (!string.IsNullOrEmpty(text))
                {
                    A11yLog.Info($"[WeaponBuild] 选中: {text}");
                    OnAnnounce?.Invoke(text!);
                }
                return;
            }

            // 选中未变但条目状态可能变化（锻造成功等）——低频刷新不播报，Y 键详情为准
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
        _lastEquipId = -1;
        _firstItemPending = false;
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

    /// <summary>从条目数据对象解析武器 ID（DSBuildEquipItem.EquipId，GSUIBiProp 包装）。</summary>
    static int ReadItemEquipId(object? item)
    {
        if (item == null) return 0;
        var v = ReadBiPropInt(ReadField(item, "EquipId"));
        if (v.HasValue && v.Value > 0) return v.Value;
        // 兜底：_EquipId 字段
        var raw = ReadField(item, "_EquipId");
        return ReadBiPropInt(raw) ?? 0;
    }

    /// <summary>按 TreeId 找当前武器树（WeaponTreeDic 优先，WeaponTreeList 兜底）。</summary>
    static object? FindWeaponTree(object ds, int treeId)
    {
        try
        {
            if (treeId > 0)
            {
                var dic = ReadField(ds, "WeaponTreeDic") as System.Collections.IDictionary;
                if (dic != null && dic.Contains(treeId)) return dic[treeId];
            }
            var list = ReadField(ds, "WeaponTreeList");
            var valueList = list?.GetType().GetProperty("ValueList")?.GetValue(list) as System.Collections.IList;
            if (valueList == null) return null;
            foreach (var t in valueList)
            {
                if (t == null) continue;
                var id = ReadField(t, "TreeId");
                if (id is int i && i == treeId) return t;
            }
            return valueList.Count > 0 ? valueList[0] : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 组装选中播报：武器名 + 状态。
    /// 状态优先级（反编译字段实锤）：未解锁 → 可解锁 → 可锻造 → 已锻造 → 已拥有。
    /// 列表模式从 ActiveItem 条目读状态；树模式从当前树的 BuildEquipItemDic 按 EquipId 找节点条目。
    /// </summary>
    static string? BuildSelectedText(int equipId, object ds, int pageType, int treeId)
    {
        try
        {
            var name = BagItemTracker.ResolveEquipName(equipId);
            if (string.IsNullOrEmpty(name)) return null;

            var item = FindBuildItem(ds, equipId, pageType, treeId);
            string? status = null;
            if (item != null)
            {
                bool isUnlock = ReadFieldBool(item, "IsUnlock");
                bool canUnlock = ReadFieldBool(item, "CanUnlock");
                bool isBuild = ReadFieldBool(item, "IsBuild");
                bool canBuild = ReadFieldBool(item, "CanBuild");
                if (!isUnlock)
                    status = canUnlock ? "可解锁" : "未解锁";
                else if (isBuild)
                    status = "已锻造";
                else if (canBuild)
                    status = "可锻造";
                else
                    status = "已解锁";
            }

            return string.IsNullOrEmpty(status) ? name : $"{name}，{status}";
        }
        catch { return null; }
    }

    /// <summary>查找当前选中武器对应的条目数据（列表=ActiveItem 本身；树=BuildEquipItemDic[EquipId]）。</summary>
    static object? FindBuildItem(object ds, int equipId, int pageType, int treeId)
    {
        try
        {
            if (pageType == 1)
            {
                var tree = FindWeaponTree(ds, treeId);
                if (tree == null) return null;
                var dic = ReadField(tree, "BuildEquipItemDic") as System.Collections.IDictionary;
                if (dic != null && dic.Contains(equipId)) return dic[equipId];
                // 兜底：遍历分支 ItemList
                var branchList = ReadField(tree, "EquipBranchList");
                var branches = branchList?.GetType().GetProperty("ValueList")?.GetValue(branchList) as System.Collections.IList;
                if (branches != null)
                {
                    foreach (var b in branches)
                    {
                        var items = ReadField(b, "ItemList") as System.Collections.IList;
                        if (items == null) continue;
                        foreach (var it in items)
                        {
                            if (ReadItemEquipId(it) == equipId) return it;
                        }
                    }
                }
                return null;
            }
            // 列表模式：直接用 ActiveItem
            var ip = ReadField(ds, "ItemPanel");
            var activeProp = ip == null ? null : ReadField(ip, "ActiveItem");
            var item = activeProp?.GetType().GetProperty("Value")?.GetValue(activeProp);
            return ReadItemEquipId(item) == equipId ? item : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 当前选中武器详情（Y 键调用）。
    /// 数据链路（反编译实锤 2026-08-14）：UIWeaponBuild.EquipDetailCompareDStore(DSEquipDetailCompareComm)
    /// → 无 SelectEquipDetail（那是 DSEquipDetailCompare 的字段）→ 实际详情在
    /// UIWeaponBuild.EquipDetailCompareDStore 之外：DSEquipShop/UIEquipShop 同款结构为
    /// DataStore.EquipDetailCompare(DSEquipDetailCompare).SelectEquipDetail(DSEquipDetail)。
    /// 武器页 DataStore 为 DSWeaponBuild，其 EquipDetailCompareDStore 是 Comm 版（仅 PrepareBuild/ShowForgedAnim），
    /// 详情本体在 UIWeaponBuild.BIEquipDetailCompare 面板 → DSEquipDetail 由面板数据驱动。
    /// 因此按以下优先级读详情：
    /// 1) UIWeaponBuild.EquipDetailCompare（VIEquipDetailCompare 视图）→ 数据在 DataStore.EquipDetailCompare 时读之；
    /// 2) 兜底：GameDB 数据表（GetEquipDesc 属性 + WeaponBuildDesc 材料）。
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

            // 当前选中武器 ID（列表/树统一）
            int pageType = ReadBiPropInt(ReadField(ds, "WeaponBuildPageType")) ?? 0;
            int equipId = 0;
            int treeId = ReadBiPropInt(ReadField(ds, "TreeId")) ?? 0;
            if (pageType == 1)
            {
                var tree = FindWeaponTree(ds, treeId);
                equipId = tree == null ? 0 : (ReadBiPropInt(ReadField(tree, "SelectedEquipId")) ?? 0);
            }
            else
            {
                var ip = ReadField(ds, "ItemPanel");
                var activeProp = ip == null ? null : ReadField(ip, "ActiveItem");
                var item = activeProp?.GetType().GetProperty("Value")?.GetValue(activeProp);
                equipId = ReadItemEquipId(item);
            }
            if (equipId <= 0) return null;

            var name = BagItemTracker.ResolveEquipName(equipId);
            if (string.IsNullOrEmpty(name)) return null;

            var parts = new List<string> { name! };

            // ── 属性（装备表 AttrEffectId，与披挂铸造同款链路）──
            var attrText = BagItemTracker.ResolveEquipAttributeText(equipId);
            if (!string.IsNullOrEmpty(attrText)) parts.Add(attrText!);

            // ── 状态 ──
            var buildItem = FindBuildItem(ds, equipId, pageType, treeId);
            if (buildItem != null)
            {
                if (!ReadFieldBool(buildItem, "IsUnlock"))
                {
                    parts.Add(ReadFieldBool(buildItem, "CanUnlock") ? "可解锁" : "未解锁");
                    // 前置武器（WeaponBuildDesc.RequireWeapon）——Y 键详情里播报升级条件
                    var require = ReadRequireWeaponName(equipId);
                    if (!string.IsNullOrEmpty(require)) parts.Add($"需要先拥有{require}");
                }
                else if (ReadFieldBool(buildItem, "IsBuild"))
                {
                    parts.Add(ReadFieldBool(buildItem, "IsFirstBuild") ? "可重铸" : "已锻造");
                }
                else if (ReadFieldBool(buildItem, "CanBuild"))
                {
                    parts.Add("可锻造");
                }
            }

            // ── 材料（WeaponBuildDesc.CostItem：材料名 x数量）──
            var costText = BuildCostText(equipId);
            if (!string.IsNullOrEmpty(costText)) parts.Add(costText!);

            // ── 文字描述 ──
            var desc = B1WidgetResolvers.CleanEquipName(
                GameDBRuntime.GetEquipDesc(equipId)?.EquipEffectDesc);
            if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);

            return parts.Count > 0 ? string.Join("。", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>锻造材料文本：WeaponBuildDesc.CostItem（ResB1.ItemOne：Id+Num）→ "需要：蚕丝3个，妖核1个"。</summary>
    static string? BuildCostText(int equipId)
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
                var matName = BagItemTracker.ResolveItemName(id);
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
