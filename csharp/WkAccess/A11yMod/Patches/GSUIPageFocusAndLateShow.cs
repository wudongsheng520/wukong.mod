using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 两个共用同一个目标类（<c>GSE.GSUI.GSUIPage</c>）的框架级后置钩子（2026-10-12 性能改造，
/// 服务 <c>BM\UI\ConfirmSpeaker.cs</c> 的任务 3.4 ② 与 <c>BM\UI\PopupSpeaker.cs</c> 的任务 3.6·2）。
///
/// <para><b>① <c>GSUIPage.SetFocusWidget</c></b>（声明 <c>_decomp-b1ui\GSE.GSUI\GSUIPage.cs:1083</c>，
/// 公开虚方法）——它是"本页当前焦点控件"这本账的<b>唯一写点</b>（<c>:1101 FocusWidget = Widget</c>，
/// 全类里只有这一句在写它，<c>:372</c> 的页面隐藏清空也走这个方法本身）。
/// 后置拿到 <c>Widget</c> 形参（Harmony 的 <c>__1</c>，签名是
/// <c>SetFocusWidget(EFocusReason Reason, IFocusWidget Widget)</c>，<c>IFocusWidget</c> 在
/// <c>b1\IFocusWidget.cs:3</c>）→ 转给 <see cref="ConfirmSpeaker.OnFocusWidgetChanged"/>。
/// 只管确认弹窗那四页（<c>ConfirmSpeaker</c> 内部自己判），别的页面空转一句 <c>PageID</c> 判断。</para>
///
/// <para><b>② <c>GSUIPage.OnUILateShowImpl</c></b>（声明 <c>GSUIPage.cs:759</c>，
/// 调用点 <c>:501</c>——页面第 2 帧 <c>OnInitWidget()</c> 之后）——挂后置，让弹窗族页面
/// "晚显示"那一帧就先试读一次正文（<see cref="PopupSpeaker.NotifyPageLateShown"/>），
/// 省掉通用路径最多 200 毫秒的等待。⚠ 它<b>够不着</b>"实测 6~17 秒晚绑定"那种情况
/// （第 2 帧就来），所以 20 秒上界与那支窗口表一个字没动。</para>
///
/// <para><b>为什么合在一个文件里</b>：两个目标在同一个类上，<c>ModMain</c> 里也就一条接线。
/// 拆成两个方法只为了分开挂/分开记日志——挂不上互不影响，各自一行警告。</para>
///
/// <para><b>挂法照</b> <see cref="GSUIPageConstructPatch"/>：<c>AccessTools.Method</c> 按名字找、
/// 自己 try/catch，挂不上只写一行警告（绝不让 mod 起不来）。目标类型是编译期就引用的
/// <see cref="GSUIPage"/>，所以不用按全名找。</para>
/// </summary>
internal static class GSUIPageFocusAndLateShowPatch
{
    /// <summary>挂补丁。需要 <c>ModMain.Init</c> 在 <c>_harmony.PatchAll()</c> 之后加一行：
    /// <c>GSUIPageFocusAndLateShowPatch.Apply(_harmony);</c></summary>
    public static void Apply(Harmony harmony)
    {
        ApplyFocusWidget(harmony);
        ApplyLateShow(harmony);
    }

    // ── ① 焦点账本的唯一写点 ────────────────────────────────────────────────

    static void ApplyFocusWidget(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(GSUIPage), "SetFocusWidget");
            if (target == null)
            {
                A11yLog.Warning("[Confirm] 找不到 GSUIPage.SetFocusWidget，选项焦点事件未挂"
                                + "（选项切换仍由按钮 OnGSButtonFocused 那条路管）");
                return;
            }
            var postfix = AccessTools.Method(typeof(GSUIPageFocusAndLateShowPatch), nameof(H_SetFocusWidget));
            if (postfix == null)
            {
                A11yLog.Warning("[Confirm] 找不到自身 H_SetFocusWidget，选项焦点事件未挂");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[Confirm] ✅ 已挂 GSUIPage.SetFocusWidget（本页焦点账的唯一写点 → 确认弹窗选项即时播报）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Confirm] 挂 GSUIPage.SetFocusWidget 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>本页焦点控件刚被换掉（游戏线程）。<c>__1</c> = 新的 <c>IFocusWidget Widget</c>。
    /// <para>⚠ 后置是"方法跑完了"才进（所以两道闸——输入模式 <c>GameOnly</c> 直接 return、
    /// <c>Widget == FocusWidget</c> 不进分支——都已经过去了），但形参照样可能是"没被采纳"的那个：
    /// 比如那一拍 <c>SetFocusWidget</c> 走的是 <c>:1091</c> 的报错分支（控件不是本页子控件 /
    /// 本页不在栈顶）。这些一律交给 <see cref="ConfirmSpeaker.OnFocusWidgetChanged"/> 自己
    /// 用"页面实例 + 控件引用"去锚（它读的是页面字段，认不出来就什么都不做）。</para></summary>
    static void H_SetFocusWidget(GSUIPage __instance, object __1)
    {
        try { ConfirmSpeaker.OnFocusWidgetChanged(__instance, __1); }
        catch { }   // 绝不允许把异常抛回游戏的 UI 焦点链
    }

    // ── ② 页面"晚显示"（第 2 帧）后置 ──────────────────────────────────────

    static void ApplyLateShow(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(GSUIPage), "OnUILateShowImpl", Type.EmptyTypes);
            if (target == null)
            {
                A11yLog.Warning("[Popup] 找不到 GSUIPage.OnUILateShowImpl，弹窗族「晚显示先试读一次」未挂"
                                + "（通用路径仍由那支 20 秒窗口表兜着，只多 ≤200ms）");
                return;
            }
            var postfix = AccessTools.Method(typeof(GSUIPageFocusAndLateShowPatch), nameof(H_LateShow));
            if (postfix == null)
            {
                A11yLog.Warning("[Popup] 找不到自身 H_LateShow，弹窗族「晚显示先试读一次」未挂");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[Popup] ✅ 已挂 GSUIPage.OnUILateShowImpl（弹窗族页面晚显示那一帧先试读一次）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Popup] 挂 GSUIPage.OnUILateShowImpl 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>页面第 2 帧跑完（<c>OnInitWidget()</c> 之后）→ 命中弹窗族就先试读一次正文。</summary>
    static void H_LateShow(GSUIPage __instance)
    {
        try { PopupSpeaker.NotifyPageLateShown(__instance); }
        catch { }
    }
}
