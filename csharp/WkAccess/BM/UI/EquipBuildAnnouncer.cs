using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 装备铸造页（UIEquipBuild / EnPageID.EquipBuild=48）朗读。
///
/// 2026-09-10 首版「盲写」：该页此前从未实测——交易/铸造/强化批里唯一未适配者，
/// 记录于 docs/开发进度-交易页面可用状态.md 待办第三批「等游戏内解锁后再适配」；
/// 用户 2026-09-10 解锁，日志实锤「未知页面激活: EquipBuild (ID=48)」。
/// 结构按兄弟页面推测（UIWeaponBuild/UIEquipShop 共享 EquipDetailCompare 对比链路；
/// DSEquipDetail 含 GoodsId/IsUnlock/IsFirstBuild/CurLevel/MaxLevel/CostItemList），
/// 未实测勿作准——打开页面时打「结构自检」日志（dump DataStore/详情区字段名 +
/// 判灰方法存在性），实测后按真实结构修正。
///
/// 已知（反编译/文档记录，接线待验证）：
/// - 顶层页面 = UIEquipBuild（base=UIRolePage），DataStore = DSEquipBuild
/// - 权威判灰（docs/开发进度-交易页面可用状态.md）：DSEquipBuild.IsCanEquipBuild(装备ID, out 是否满级)
///   + IsBuildCostEnoughByTargetID
///
/// 播报口径：打开报页面名「装备铸造」→ 选中装备变化报名字（2026-09-05 跳格子口径）
/// → Y 键详情（名/属性/状态/材料/描述）。
/// 措辞（首次铸造/将强化为/已满级 等动词）待实机校正。
/// </summary>
public static class EquipBuildAnnouncer
{
    /// <summary>装备铸造播报触发（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static bool _firstPollPending;   // 打开页首个就绪轮询：报页面名
    static int _lastSelectId = -1;   // 上次选中装备 ID（跳格子播报基线）
    static int _pollTick;
    static System.Threading.Timer? _timer;
    const int PollIntervalMs = 100;

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.EquipBuild) TryStart();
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

            bool isEquip = topPage.GetType().Name == "UIEquipBuild";
            if (!_active && isEquip) TryStart();
            if (!_active) return;

            if (!isEquip)
            {
                StopListening();
                return;
            }

            PollOnce(topPage);
        }
        catch { }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _firstPollPending = true;
        _lastSelectId = -1;
        A11yLog.Info("[EquipBuild] 装备铸造页监听启动");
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
                        if (topPage.GetType().Name != "UIEquipBuild") { StopListening(); return; }
                        PollOnce(topPage);
                    });
                }
                catch { }
            }, null, PollIntervalMs, PollIntervalMs);
        }
    }

    static void PollOnce(GSUIPage topPage)
    {
        try
        {
            if (Environment.TickCount - _pollTick < PollIntervalMs) return;
            _pollTick = Environment.TickCount;

            var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
            if (ds == null) return;

            // ── 详情区右侧目标装备 = 当前选中（与兵器铸造同族链路，盲写推测）──
            var cmp = ReadField(ds, "EquipDetailCompare");
            var selectDetail = cmp == null ? null : ReadField(cmp, "SelectEquipDetail");
            int selectId = ReadGoodsId(selectDetail);
            if (selectId <= 0)
            {
                // 兜底：条目数据对象（ItemPanel.ActiveItem → EquipId/ItemId）
                var ip = ReadField(ds, "ItemPanel");
                var activeProp = ip == null ? null : ReadField(ip, "ActiveItem");
                var item = activeProp?.GetType().GetProperty("Value")?.GetValue(activeProp);
                selectId = ReadItemEquipId(item);
            }

            if (_firstPollPending)
            {
                _firstPollPending = false;
                _lastSelectId = selectId;   // 页面名后不重复播当前装备名
                DumpStructure(topPage, ds, cmp);   // 结构自检（盲写首版必备，实测后删）
                OnAnnounce?.Invoke("装备铸造");
                return;
            }

            // ── 跳格子：只播选中装备名（详情只留在 Y 键里，2026-09-05 口径）──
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
            A11yLog.Warning($"[EquipBuild] 轮询异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 结构自检（2026-09-10 盲写首版）：dump DataStore/详情区/目标详情的字段名与
    /// 判灰方法存在性，一次进页留痕，下一轮按真实结构修正。
    /// </summary>
    static void DumpStructure(GSUIPage topPage, object ds, object? cmp)
    {
        try
        {
            var dsType = ds.GetType();
            var dsFields = dsType.GetFields(_flags);
            var dsNames = dsFields.Length > 60
                ? string.Join(",", dsFields.Take(60).Select(f => f.Name)) + ",…"
                : string.Join(",", dsFields.Select(f => f.Name));
            A11yLog.Info($"[EquipBuild] 结构自检: 页面={topPage.GetType().Name} DataStore={dsType.Name} 字段[{dsFields.Length}]: {dsNames}");

            foreach (var m in new[] { "IsCanEquipBuild", "IsBuildCostEnoughByTargetID" })
            {
                try
                {
                    A11yLog.Info($"[EquipBuild] 结构自检: {dsType.Name}.{m} 存在=" +
                        (dsType.GetMethod(m, _flags) != null || dsType.GetMethod(m) != null));
                }
                catch { }
            }

            if (cmp != null)
            {
                var ct = cmp.GetType();
                var cf = ct.GetFields(_flags);
                A11yLog.Info($"[EquipBuild] 结构自检: EquipDetailCompare={ct.Name} 字段[{cf.Length}]: " +
                    string.Join(",", cf.Select(f => f.Name)));

                var sd = ReadField(cmp, "SelectEquipDetail");
                if (sd != null)
                {
                    var sf = sd.GetType().GetFields(_flags);
                    var snames = sf.Length > 60
                        ? string.Join(",", sf.Take(60).Select(f => f.Name)) + ",…"
                        : string.Join(",", sf.Select(f => f.Name));
                    A11yLog.Info($"[EquipBuild] 结构自检: SelectEquipDetail={sd.GetType().Name} 字段[{sf.Length}]: {snames}");
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[EquipBuild] 结构自检异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 当前装备详情（Y 键调用）。
    /// 优先读详情区 DSEquipDetail（原/目标装备 + 实时材料拥有数，游戏 UI 同源）；
    /// 字段缺失时走条目兜底。盲写首版，措辞待实机校正。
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

            // 详情主体：有目标装备（强化/铸造目标）→ 读目标；否则读当前装备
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
                if (!string.IsNullOrEmpty(from) && from != name) parts.Insert(0, $"{from}将强化为");
            }

            // ── 属性（装备表 AttrEffectId，与披挂铸造/兵器铸造同款链路）──
            try
            {
                var attrText = BagItemTracker.ResolveEquipAttributeText(detailId);
                if (!string.IsNullOrEmpty(attrText)) parts.Add(attrText!);
            }
            catch { }

            // ── 状态（IsUnlock/IsFirstBuild/等级上限；措辞待实机校正）──
            if (detail != null)
            {
                if (ReadFieldBool(detail, "IsFirstBuild")) parts.Add("首次铸造");
                if (!ReadFieldBool(detail, "IsUnlock")) parts.Add("未解锁，不可铸造");
                int cur = ReadLevelInt(detail, "CurLevel");
                int max = ReadLevelInt(detail, "MaxLevel");
                if (max > 0 && cur >= max) parts.Add("已满级，不可强化");
            }

            // ── 材料（详情区 CostItemList 实时数据；不足由文本链路标注）──
            try
            {
                var costText = detail != null ? BagItemTracker.BuildEquipCostTextFromDetail(detail) : null;
                if (!string.IsNullOrEmpty(costText)) parts.Add(costText!);
            }
            catch { }
            try
            {
                var keyText = detail != null ? BagItemTracker.BuildKeyCostTextFromDetail(detail) : null;
                if (!string.IsNullOrEmpty(keyText)) parts.Add(keyText!);
            }
            catch { }

            // ── 文字描述 ──
            try
            {
                var desc = B1WidgetResolvers.CleanEquipName(
                    GameDBRuntime.GetEquipDesc(detailId)?.EquipEffectDesc);
                if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);
            }
            catch { }

            return parts.Count > 0 ? string.Join("。", parts) : null;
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

    /// <summary>从条目数据对象解析装备 ID（EquipId/_EquipId/ItemId，GSUIBiProp 包装）。</summary>
    static int ReadItemEquipId(object? item)
    {
        if (item == null) return 0;
        foreach (var field in new[] { "EquipId", "_EquipId", "ItemId", "_ItemId" })
        {
            var v = ReadBiPropInt(ReadField(item, field));
            if (v.HasValue && v.Value > 0) return v.Value;
        }
        return 0;
    }

    /// <summary>等级类字段取值：GSUIBiProp 包装或裸 int。</summary>
    static int ReadLevelInt(object? detail, string name)
    {
        var raw = ReadField(detail, name);
        var v = ReadBiPropInt(raw);
        if (v.HasValue) return v.Value;
        return raw is int i ? i : 0;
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
