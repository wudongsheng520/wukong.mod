using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod.Patches;   // GSUIPagePropWatch（2026-10-12 §3.1：订页面 IsShowing）
using WkAccess.BM.Locale;

namespace WkAccess.BM.UI;

/// <summary>
/// 页面提示检测器 — 对特定 UI 页面提供"进入即播报"提示。
/// 三通道：
/// 1) 页面 prop 通道（2026-10-12 新增，主驱动）：订目标页的 <c>GSUIPage.IsShowing</c>
///    → true 就念、false 就复位（订法见 <c>A11yMod\Patches\GSUIPagePropWatch.cs</c>）；
/// 2) 事件通道（SceneMonitor.OnEvtUIActived 即时通知）→ 保留：同一句话由 <c>_announced</c>
///    去重，哪条腿先到都行；
/// 3) 轮询通道（SceneMonitor.OnTick 兜底，2 秒一拍）→ 只在 prop 没订上时跑（<see cref="EventDriven"/> 为闸）。
/// 离开目标页面后自动复位，可再次触发。
/// </summary>
public static class PageHintDetector
{
    /// <summary>
    /// 目标页面：用户协议（首次启动流程，滚动阅读后按确定）。
    /// 注意：不能用 const 声明游戏枚举类型的常量 —— CSharpManager 用 Mono.Cecil 读取
    /// mod 元数据时，const 常量必须解析其引用的外部程序集（B1UI_GSE.Script 藏在 pak 中
    /// 磁盘不可见），会导致 mod 加载失败。必须用 static readonly。
    /// </summary>
    public static readonly EnPageID TargetPage = EnPageID.AgreementPolicy;

    /// <summary>进入目标页面时触发，由 A11yMod 层订阅并朗读</summary>
    public static event Action<EnPageID>? OnPageEnter;

    // ── 2026-10-12：prop 驱动（替掉"每 2 秒看一次栈顶页"）──────────────────────
    // 依据：页 62 = UIAgreementPolicy，反编译 _decomp-b1ui\B1UI.GSUI\B1GSUIMgr.cs:77 注册
    // （IsKeepAlive:false → 每次进都重新构造，构造钩子必响，页面实例每次都是新的）。
    // IsShowing 的声明/写点见 GSUIPagePropWatch 的类注释（GSUIPage.cs:130 / :326）。

    /// <summary>是否已改由 prop 驱动（订上了目标页的 IsShowing）。
    /// 供 2 秒心跳做闸：true 时 <see cref="Poll"/> 自己直接返回，一拍都不跑。
    /// 页面销毁退订时把闸放回 false，避免"环境变了、prop 却没人订"这种静默失效。</summary>
    public static bool EventDriven => _eventDriven;

    static bool _eventDriven;
    /// <summary>热重载那条腿要"一次性"：Mod 启动时读一次页账对账，对完就不再重复
    /// （原来靠 2 秒轮询反复对账）。</summary>
    static bool _startupReconciled;
    static bool _announced;
    static GSUIPage? _page;

    /// <summary>当前目标页实例（没在台上时为 null）。2026-11-28 给
    /// <see cref="AgreementPolicyScroller"/> 备用：它在 <c>OnPageEnter</c> 里先用
    /// <c>GSUIMgr.FindUIPage</c> 取实例，取不到时退回这里这份（构造钩子手里就攥着实例）。</summary>
    public static GSUIPage? CurrentPage => _page;

    // 必须存成字段：Delegate.Remove 要拿"同一个委托实例"才摘得掉（坑③）。
    static readonly GSUIBiProp<bool>.ValueChangedHandler _onShowingChanged = HandleShowingChanged;

    /// <summary>事件通道：页面激活（打开）时由 SceneMonitor 调用</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == TargetPage) TryAnnounce();
    }

    /// <summary>轮询通道：每 2 秒兜底检测（热重载后已在页面时补播；离开后复位）。
    /// 2026-10-12：prop 订上之后这条腿就整支早退，只留作"订不上"的兜底。</summary>
    public static void Poll()
    {
        if (_eventDriven) return;   // prop 已在主驱动，这条腿不再读栈顶页
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;

            if ((EnPageID)topPage.PageID == TargetPage)
            {
                TryAnnounce();
            }
            else
            {
                _announced = false;
            }
        }
        catch
        {
            // 轮询失败不影响其他功能
        }
    }

    // ── 补丁转发（A11yMod\Patches\PageShowPropPatch.cs）──────────────────────

    /// <summary>目标页构造好了（构造后置补丁；<c>GSUIPageConstructPatch</c> 转发来的）。
    /// 只做一件事：订 <c>IsShowing</c>。订上那一刻按老办法跑一次（对账"构造时就已经在台上"）；
    /// "订阅之前值就已经是 true"那一路由 <c>GSUIPagePropWatch.Attach</c> 的首次读值补上。</summary>
    public static void NotifyPageBuilt(GSUIPage? page)
    {
        try
        {
            if (page == null || page.PageID != (int)TargetPage) return;
            _page = page;
            if (!GSUIPagePropWatch.Attach(page, (int)TargetPage, _onShowingChanged)) return;
            _eventDriven = true;
            TryAnnounce();   // 订上那一刻按老办法跑一次
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[PageHintDetector] 订用户协议页 prop 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>目标页销毁了（游戏 <c>GSUIPage.OnUIPageDestruct</c> 里 <c>:437 OnActiveShowingChange(false)</c>
    /// 会先把 <c>IsShowing</c> 置 false，这里只负责把订阅/闸收干净，别让游戏留着 mod 的死回调。</summary>
    public static void NotifyPageTornDown(GSUIPage? page)
    {
        try
        {
            if (page == null || page.PageID != (int)TargetPage) return;
            _page = null;
            GSUIPagePropWatch.Detach();
            _eventDriven = false;   // 订没了 → 2 秒兜底那支重新顶上
            _announced = false;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[PageHintDetector] 退订用户协议页 prop 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>热重载/启动时的<b>一次性</b>对账（补丁 <c>Apply</c> 里调）：
    /// 页 62 是 <c>IsKeepAlive:false</c>，热重载那一刻若用户正停在协议页，那个实例的构造事件
    /// 早就过去了 —— 直接从游戏页账里把实例捞出来补订（<c>GSUIMgr.FindUIPage</c>），
    /// 当场按老办法念一次。对完置位，不再重复。</summary>
    public static void ReconcileOnStartup()
    {
        if (_startupReconciled) return;
        _startupReconciled = true;
        try
        {
            var page = GSUIPagePropWatch.FindPage((int)TargetPage);
            if (page == null) return;
            A11yLog.Info("[PageHintDetector] 启动对账：用户协议页已在页账里，补订其 IsShowing");
            NotifyPageBuilt(page);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[PageHintDetector] 启动对账异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>mod 卸载/重载 → 退订、恢复干净。</summary>
    public static void Stop()
    {
        _page = null;
        GSUIPagePropWatch.Detach();
        _eventDriven = false;
        _announced = false;
    }

    /// <summary>IsShowing 变了（游戏 <c>SetValue</c> 里回调）：true → 念；false → 复位等下次。
    /// 整体 try/catch：它跑在游戏 UI 的 SetValue 里，抛出去会把游戏那边带崩。</summary>
    static void HandleShowingChanged(ChangeReason reason, bool oldValue, bool newValue)
    {
        try
        {
            if (newValue)
            {
                TryAnnounce();
            }
            else
            {
                _announced = false;   // 关页复位，重复进出都正确
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[PageHintDetector] IsShowing 回调异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void TryAnnounce()
    {
        if (_announced) return;
        _announced = true;
        A11yLog.Info($"[PageHintDetector] 进入目标页面: {EnumLocale.Page(TargetPage)} ({(int)TargetPage})");
        OnPageEnter?.Invoke(TargetPage);
    }
}
