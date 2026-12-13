using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 「订任意 GSUIPage 的 <c>IsShowing</c>」的通用武器（2026-10-12 性能改造，3.1/3.2/3.3 共用）。
///
/// <para><b>订的是什么（反编译实锤）</b>：<c>_decomp-b1ui\GSE.GSUI\GSUIPage.cs:130</c>
/// 声明 <c>public readonly GSUIBiProp&lt;bool&gt; IsShowing</c>；唯一写点 <c>:326</c>
/// （<c>OnActiveShowingChange(bool)</c> 的<b>第一句</b>，在 <c>:327-330</c> 那道
/// "值没变就 return"的早退闸<b>之前</b>）—— 所以开页/关页两个方向都会发值，
/// 且"重复发同一个值"也被 <c>GSUIBiProp.SetValue</c> 自己按 <c>GSEquals</c> 挡掉
/// （<c>_decomp-b1ui\b1\GSUIBiProp.cs:18-34</c>）。官方就是这么订的：
/// <c>B1UI.GSUI\VIItemPanel.cs:119</c>、<c>B1UI.GSUI\VIObserveModel.cs:76</c>。</para>
///
/// <para><b>为什么需要这个类</b>：页面实例只有"构造那一刻"拿得到钩子
/// （基类私有 <c>GSUIPage.OnUIPageConstruct</c>，<c>GSUIPage.cs:406</c>）。本类提供一个静态事件
/// <see cref="PageConstructed"/> 把那个实例转出来，各模块的补丁订阅它、按 <c>page.PageID</c>
/// 认页，再调这里的 <see cref="Attach"/> / <see cref="Detach"/> 订/退订。</para>
///
/// <para><b>三个坑（照做）</b>：
/// ① <c>SetValue</c> 值不变不回调 → 订上时先读一次 <c>.Value</c> 手动喂给调用方
///    （<see cref="SyncNow"/>），补"订阅之前值就已经是 true"那一路；
/// ② 只能 <c>+=</c>、不能 <c>=</c> —— 官方 <c>BindValueToCustom</c> 用的是
///    <c>Delegate.Combine</c>（<c>_decomp-b1ui\GSE.GSUI\GSDObject.cs:92-107</c>），
///    用 <c>=</c> 会把官方那一串订阅整个抹掉（<c>VIItemPanel.OnChangeIsShowing</c> 就废了）；
/// ③ 退订必须拿"同一个委托实例"（<c>Delegate.Remove</c>），所以委托由调用方存字段、
///    <c>Detach</c> 时逐项 <c>-=</c> 并清引用，别让游戏那边留着 mod 的死回调。</para>
///
/// <para><b>关于 <see cref="SyncNow"/></b>：<c>Attach</c> 一般跑在构造后置里，
/// 那时游戏 <c>OnUIPageConstruct</c> 的 <c>:419 OnActiveShowingChange(true)</c> 还没执行，
/// 读到的是 <c>false</c>（各模块的 handler 都是幂等"复位"）；但 keep-alive 页
/// ResumeShow 之后再补订时读到的就是 <c>true</c> —— 那一次正好把"我已经开着"对账出来。
/// 两种情况都由 handler 自己决定要不要开口。</para>
/// </summary>
internal static class GSUIPagePropWatch
{
    // ── 页面构造钩子转出来的事件（GSUIPageConstructPatch 里转发，见该类注释）──

    /// <summary>任意页面构造完成（<c>GSUIPage.OnUIPageConstruct</c> 后置）。
    /// 由 <see cref="GSUIPageConstructPatch"/> 的 postfix 调 <see cref="FirePageConstructed"/> 触发。</summary>
    public static event Action<GSUIPage>? PageConstructed;

    /// <summary>补丁转发入口（<c>GSUIPageConstructPatch.H_Construct</c> 里加一行调用）。
    /// 整体 try/catch：它跑在游戏 UI 构造链里，抛出去会把页面构造带崩。</summary>
    public static void FirePageConstructed(GSUIPage? page)
    {
        if (page == null) return;
        try { PageConstructed?.Invoke(page); }
        catch (Exception ex)
        {
            A11yLog.Warning($"[PageProp] 页面构造转发异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>订阅页面构造事件（各模块补丁 <c>Apply</c> 里调）。
    /// 补丁自己的 <c>_watching</c> 闸负责挡"同一份程序集里 <c>Apply</c> 被调两次"；
    /// 热重载时新程序集是新静态状态，天生干净。</summary>
    public static void Subscribe(Action<GSUIPage> handler)
    {
        if (handler == null) return;
        PageConstructed += handler;
    }

    /// <summary>退订页面构造事件（模块 <c>Stop</c> 里调；热重载防旧程序集跟着新程序集一起响应）。</summary>
    public static void Unsubscribe(Action<GSUIPage> handler)
    {
        if (handler == null) return;
        PageConstructed -= handler;
    }

    // ── 订/退订本体 ──

    /// <summary>订上某页的 <c>IsShowing</c>。<paramref name="pageId"/> 是期望的页 ID
    /// （调用方从 <c>EnPageID</c> 取，别在补丁里写魔数）：不匹配、或同一实例已经订着 → 直接返回。</summary>
    /// <returns>true = 这一次真订上了（调用方可以据此写一行 Info / 跑一次老办法对账）。</returns>
    public static bool Attach(GSUIPage? page, int pageId, GSUIBiProp<bool>.ValueChangedHandler handler)
    {
        if (page == null || handler == null) return false;
        if (page.PageID != pageId) return false;
        if (ReferenceEquals(_page, page)) return false;   // 同一实例重复敲门（构造钩子 + 启动扫描）→ 不重复订

        Detach();   // 换页（旧页销毁了又新建）时先把上一份摘干净

        _page = page;
        _handler = handler;
        try
        {
            _prop = page.IsShowing;
            _prop.OnValueChanged += handler;                 // 只能 +=（官方用 Delegate.Combine）
            A11yLog.Info($"[PageProp] ✅ 已订 page{pageId} 的 IsShowing（页在不在台上改走游戏自己的 prop）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[PageProp] 订 page{pageId} 的 IsShowing 失败: {ex.GetType().Name}: {ex.Message}");
            Detach();
            return false;
        }

        // 坑①：SetValue 值不变不回调 → 订上时自己读一次 .Value 对账。
        SyncNow();
        return true;
    }

    /// <summary>退订并清引用（页面销毁 / 模块 <c>Stop</c> 时调）。</summary>
    public static void Detach()
    {
        try { if (_prop != null && _handler != null) _prop.OnValueChanged -= _handler; } catch { }
        _prop = null;
        _handler = null;
        _page = null;
    }

    /// <summary>按页 ID 取"游戏账上现存的页面实例"（热重载/启动时补订用）。
    /// <c>FindUIPage</c> 的 <c>WorldContext</c> 只作形参、体内不读（<c>GSUIMgr.cs:270-273</c>），
    /// 官方自己也传 null（<c>B1UI\GSG.cs:387</c>）。</summary>
    public static GSUIPage? FindPage(int pageId)
    {
        try { return GSG.UIMgr?.FindUIPage(null, pageId); }
        catch { return null; }
    }

    // ── 内部状态 ──

    static GSUIPage? _page;
    static GSUIBiProp<bool>? _prop;
    static GSUIBiProp<bool>.ValueChangedHandler? _handler;

    /// <summary>订上那一刻的对账：读一次 <c>.Value</c> 手动喂给 handler（<c>Reason = UiInit</c>，
    /// 与官方 <c>BindValueToCustom</c> 订阅后那次 <c>ActionChange?.Invoke(ChangeReason.UiInit, ...)</c>
    /// 同款，见 <c>GSDObject.cs:102</c>）—— 补上"订阅之前值就已经是 true"那一路。
    /// 注意它<b>会</b>在构造那一刻拿到 false 跑一次（那时 <c>:419</c> 还没执行），各模块的 handler
    /// 必须把 false 做成"复位/什么都不做"这种幂等动作（本仓这三个都是）。</summary>
    static void SyncNow()
    {
        try
        {
            if (_page == null || _handler == null) return;
            bool now = _page.IsShowing.Value;
            _handler(ChangeReason.UiInit, now, now);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[PageProp] IsShowing 首次对账异常: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
