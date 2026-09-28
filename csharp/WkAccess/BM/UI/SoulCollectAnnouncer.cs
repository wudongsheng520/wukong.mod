using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 土地庙拾遗页（UISoulSkillCollect / EnPageID.SoulSkillCollect=72）朗读。
///
/// 2026-08-13 摸底（用户 F1 实测）："拾遗"菜单打开的就是精魂收集页——
/// 收集妖怪掉落的精魄。页面无独立详情面板，格子数据：
///   ItemPanel.DataStore.ActiveItem.Value = DSSoulSkillDropRecord
///   （_SoulSkillId/_DropCount/_State 为 GSUIBiProp 包装；页面自身用
///   SoulSkillId → GameDBRuntime.GetItemDesc 解析名字，与商店页同链路，探针实锤）。
/// 确认键=长按收集（BIBtnLongPress → RequestBagCollectDropSoulSkill，成功后页面自动关闭）。
///
/// 播报策略（2026-08-13 用户确认 / 2026-09-29 改聚焦驱动）：
/// 打开页报"精魂收集。长按确认收集。"；首个格子静默基线（按键才播）；
/// 方向键切换格子即时播报"名字，N个，X行Y格，共Z格"；Y 键读当前格子。
///
/// 2026-09-29 改动（两件事一起解决）：
/// ① 补行列。原来只报"名字，N个"——行列要聚焦控件上的 CurEntryItemObj，轮询体拿不到。
/// ② 堵掉一句错的"装备 (空)"。格子控件类名是 BI_EquipItem 系，聚焦链路会落到通用装备提取器
///    （B1WidgetExtractors.cs:805），恒出一句"装备 (空)"；正确那句由 100ms 轮询补，
///    于是两句叠着念，还带 100ms 延迟。
/// 改法同商店/炼丹/披挂强化页：格子播报移到聚焦事件（NotifyCellFocus）里即时完成，
/// 聚焦链路不再扒文本（BUI_Button.cs 里该页 text 置空防双播）；PollOnce 退役成兜底
/// （只跟踪状态，_focusDriven 后不再出声），热重载后事件通道缺失时不至于哑掉。
/// 行列本身走 BagGridLocator.CellPosSuffix（GSTileView.GetIndexForItem + GetColumnNum），
/// 与行囊/商店/泡制/种植/炼精页逐字一致。
/// </summary>
public static class SoulCollectAnnouncer
{
    /// <summary>拾遗页播报触发（A11yMod 层订阅朗读）</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static int _lastSoulId = -1;   // 当前格子精魄 ID（-1=未初始化）
    static uint _lastCount;        // 当前格子数量
    static bool _firstPending;     // 打开后的首个真实格子待静默（用户需求：按键才播，2026-08-13）
    static bool _focusDriven;      // 格子聚焦事件到达过 → 播报交给聚焦链路（2026-09-29），轮询只留兜底
    static string? _lastPos;       // 上次播报格子的行列文本（同一格重复聚焦判重用，2026-09-29）
    static int _pollTick;
    static System.Threading.Timer? _timer;

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    const int PollIntervalMs = 100;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.SoulSkillCollect) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听并释放定时器（mod 重载/卸载时调用）。</summary>
    public static void Stop()
    {
        _active = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>页面关闭 → 停监听并销毁定时器（同 ShopAnnouncer 模式）。</summary>
    static void StopListening()
    {
        _active = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>
    /// 格子聚焦（A11yMod\Patches\BUI_Button.cs 调用）：本页格子播报的**主路径**（2026-09-29 改）。
    ///
    /// 改之前的毛病（日志实锤 05:11:46~48）：格子控件类名是 BI_EquipItem 系，聚焦链路落到通用
    /// 装备提取器，恒出一句错的"装备 (空)"；正确那句由 100ms 轮询补，于是"装备 (空)"和
    /// "蛇捕头，1个"叠着念，而且还带 100ms 延迟。商店/炼丹/披挂强化页都是同一个坑，都是改成
    /// 聚焦事件驱动解决的（那边还有一句原话："v1 轮询版已退役只留兜底"）。
    ///
    /// 数据源优先用**格子自己的条目对象**——它永远指向"这一格"，没有"页面 ActiveItem 滞后一拍"
    /// 的隐患；解析不出精魄 ID 时退回页面 ActiveItem（与轮询同源）。
    /// </summary>
    public static void NotifyCellFocus(UUserWidget? w)
    {
        try
        {
            if (!_active || w == null) return;

            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null || topPage.GetType().Name != "UISoulSkillCollect") return;

            var rec = ReadActiveRecord(topPage);          // 页面 ActiveItem（轮询同源，兜底）
            var ds = BagItemTracker.TryGetEntryDataStore(w);  // 格子自己的条目对象（首选）
            int soulId = ReadSoulId(ds);
            uint count = ReadDropCount(ds);
            if (soulId <= 0)
            {
                soulId = ReadSoulId(rec);
                count = ReadDropCount(rec);
            }
            else if (count == 0)
            {
                // 历史坑（2026-08-13 用户实测"幽魂0个"）：_DropCount 绑定包装游戏侧从不赋值，
                // 恒 0；公开属性 DropCount 才是真值。这里再取一次另一来源兜底，防报 0 个。
                count = ReadDropCount(rec);
            }
            if (soulId <= 0) return;   // 条目数据还没挂上：留给轮询兜底

            _focusDriven = true;

            // 行列在判重之前算：它也是"是不是同一格"的判据之一
            var pos = BagGridLocator.CellPosSuffix(w, "DSSoulSkillCollect");

            // 同一格重复聚焦不重播。原来这活儿是 UIFocusBuffer 干的（同控件同文本 → 视为焦点
            // 未真正变化），本页改成直报后绕过了它，得自己判一次，否则游戏刷新条目时会重复念。
            bool sameCell = soulId == _lastSoulId && count == _lastCount
                            && string.Equals(pos, _lastPos, StringComparison.Ordinal);
            _lastSoulId = soulId;
            _lastCount = count;
            _lastPos = pos;

            // 首个真实格子静默（防打断页面名"精魂收集。长按确认收集。"，2026-08-13 用户需求）
            if (_firstPending)
            {
                _firstPending = false;
                A11yLog.Debug($"[SoulCollectAnnouncer] 格子就绪(静默基线): {soulId} x{count}");
                return;
            }
            if (sameCell) return;

            var name = ResolveSoulName(soulId);
            if (string.IsNullOrEmpty(name)) return;
            var text = pos == null ? $"{name}，{count}个" : $"{name}，{count}个{pos}";
            A11yLog.Info($"[SoulCollectAnnouncer] 格子: {text}" + (pos == null ? "（行列未定位到）" : ""));
            OnAnnounce?.Invoke(text);
        }
        catch { }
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

            bool isSoulCollect = topPage.GetType().Name == "UISoulSkillCollect";
            if (!_active && isSoulCollect) TryStart();
            if (!_active) return;

            if (!isSoulCollect)
            {
                StopListening();   // 页面已关闭：停止监听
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

            var rec = ReadActiveRecord(topPage);
            int soulId = ReadSoulId(rec);
            uint count = ReadDropCount(rec);

            // 以 (ID, 数量) 为变化触发；ID=0（无格子/数据未挂上）只记状态不播报，
            // 且不消耗静默基线——首个真实格子仍是静默基线（用户需求：按键才播）
            if (soulId == _lastSoulId && count == _lastCount) return;
            _lastSoulId = soulId;
            _lastCount = count;
            if (soulId <= 0) return;

            // 聚焦驱动已接管（本页格子聚焦事件到达过，2026-09-29）→ 只跟踪状态，不再出声。
            // 留着这条兜底：万一聚焦链路没接通（热重载后事件通道缺失、或格子不走 BUI_Button），
            // 轮询仍按老样子把名字念出来（此时没有行列，但不会哑）。
            if (_focusDriven) return;

            if (_firstPending)
            {
                _firstPending = false;
                A11yLog.Debug($"[SoulCollectAnnouncer] 格子就绪(静默基线): {soulId} x{count}");
                return;
            }

            var name = ResolveSoulName(soulId);
            if (string.IsNullOrEmpty(name)) return;
            var text = $"{name}，{count}个";
            A11yLog.Info($"[SoulCollectAnnouncer] 格子(轮询兜底): {text}");
            OnAnnounce?.Invoke(text);
        }
        catch { }
    }

    /// <summary>读取当前选中格子数据对象（ItemPanel.DataStore.ActiveItem.Value = DSSoulSkillDropRecord）。</summary>
    static object? ReadActiveRecord(GSUIPage topPage)
    {
        var ip = topPage.GetType().GetField("ItemPanel", _flags)?.GetValue(topPage);
        var ipDs = ip?.GetType().GetField("DataStore", _flags)?.GetValue(ip);
        var activeProp = ipDs?.GetType().GetField("ActiveItem", _flags)?.GetValue(ipDs);
        return activeProp?.GetType().GetProperty("Value")?.GetValue(activeProp);
    }

    /// <summary>从 DSSoulSkillDropRecord 读取精魄 ID（即物品 ID）。
    /// 优先公开属性 SoulSkillId（getter 直读 mData，探针实锤 2026-08-13）；
    /// 回退绑定包装字段 _SoulSkillId。</summary>
    static int ReadSoulId(object? rec)
    {
        if (rec == null) return 0;
        try
        {
            var p = rec.GetType().GetProperty("SoulSkillId", _flags);
            if (p != null && p.GetValue(rec) is int pid && pid > 0) return pid;
        }
        catch { }
        var v = ReadBiProp(rec.GetType().GetField("_SoulSkillId", _flags)?.GetValue(rec));
        return v is int i && i > 0 ? i : 0;
    }

    /// <summary>从 DSSoulSkillDropRecord 读取数量。
    /// 优先公开属性 DropCount（getter 直读 mData，探针实锤 2026-08-13：绑定包装
    /// _DropCount 由 DropCountBind 同步、游戏侧从不赋值恒为 0，用户实测"幽魂0个"）；
    /// 回退绑定包装字段。</summary>
    static uint ReadDropCount(object? rec)
    {
        if (rec == null) return 0;
        try
        {
            var p = rec.GetType().GetProperty("DropCount", _flags);
            if (p != null && p.GetValue(rec) is uint pc) return pc;
        }
        catch { }
        var v = ReadBiProp(rec.GetType().GetField("_DropCount", _flags)?.GetValue(rec));
        if (v is uint u) return u;
        if (v is int i && i > 0) return (uint)i;
        return 0;
    }

    /// <summary>GSUIBiProp`1 包装取值（Value 属性 → MValue 字段），返回原始对象。
    /// 反编译 B1UI.Script.dll 实锤 2026-08-14：真实字段名为 MValue（旧代码 _value 是错的，靠 Value 属性兜住）。</summary>
    static object? ReadBiProp(object? prop)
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
            return v;
        }
        catch { return null; }
    }

    /// <summary>精魄 ID → 名字（GameDB 物品表，与页面自身解析同链路）。</summary>
    static string? ResolveSoulName(int soulId)
    {
        try
        {
            if (soulId <= 0) return null;
            var desc = GameDBRuntime.GetItemDesc(soulId);
            return B1WidgetResolvers.CleanEquipName(desc?.Name);
        }
        catch { return null; }
    }

    /// <summary>Y 键：当前格子文本（名字，N个 + 描述）。非拾遗页或无格子返回 null。
    /// 描述复用背包物品描述链路（GameDB 效果/简介拼接；拾遗页无详情面板，
    /// ReadDetailPanelText 读不到自动走 GameDB，2026-08-13）。</summary>
    public static string? GetCurrentRecordText()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null || topPage.GetType().Name != "UISoulSkillCollect") return null;
            var rec = ReadActiveRecord(topPage);
            int soulId = ReadSoulId(rec);
            if (soulId <= 0) return null;
            var name = ResolveSoulName(soulId);
            if (string.IsNullOrEmpty(name)) return null;
            var head = $"{name}，{ReadDropCount(rec)}个";
            var desc = BagItemTracker.ResolveItemDescription(soulId);
            return string.IsNullOrEmpty(desc) ? head : $"{head}。{desc}";
        }
        catch { return null; }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _lastSoulId = -1;
        _lastCount = 0;
        _lastPos = null;
        _firstPending = true;
        _focusDriven = false;   // 新一次打开：先按轮询兜底，收到格子聚焦事件后由聚焦链路接管
        A11yLog.Info("[SoulCollectAnnouncer] 拾遗页监听启动");
        OnAnnounce?.Invoke("精魂收集。长按确认收集。");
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
                        if (topPage.GetType().Name != "UISoulSkillCollect") { StopListening(); return; }
                        PollOnce(topPage);
                    });
                }
                catch { }
            }, null, PollIntervalMs, PollIntervalMs);
        }
    }
}
