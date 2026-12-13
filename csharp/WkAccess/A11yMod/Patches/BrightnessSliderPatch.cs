using HarmonyLib;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 亮度滑条的**取值钩子**：挂 <c>B1UI.GSUI.DSQuanController.SetNum(ChangeReason, int)</c> 后置，
/// 值真正落地那一刻通知 <see cref="BrightnessSpeaker"/>（念数 + 把 gamma/存档落地）。
///
/// <para><b>为什么挂这里</b>：<c>SetNum</c> 是游戏改这个滑条值的**唯一**出口
/// （键盘 <c>OnKeyDownEvent → SetStartChangeDir → OnInputChangeNum → SetNum</c>、
/// 鼠标点条 <c>OnClickSliderBar → SetNumAndScrollOffset → SetNum</c>、恢复默认
/// <c>OnInputResetAction → SetNum(50)</c> 全走它），钉这儿不受 prop 通知链有没有触发影响。</para>
///
/// <para><b>只看我们认下的那个滑条</b>：<c>DSQuanController</c> 全游戏通用（音量、数量选择器、
/// 各种滑条都用它），所以后置里第一句就是 <c>this == BrightnessSpeaker.AttachedSlider</c>，
/// 不是亮度那条直接返回——不影响别的滑条，也不刷屏。</para>
///
/// <para><b>历史上还挂过三支只写日志的钩子</b>（<c>OnInputChangeNum</c>、
/// <c>VISlider.OnClickPressRight/Left</c>，2026-12-13 排查"键到了但值不动"时加的），
/// 定位完已撤；需要再查时照这三个名字加回来即可。</para>
/// </summary>
internal static class BrightnessSliderPatch
{
    static bool _applied;

    public static void Apply(Harmony harmony)
    {
        if (_applied) return;
        _applied = true;

        try
        {
            var target = AccessTools.Method(typeof(DSQuanController), "SetNum");
            var postfix = AccessTools.Method(typeof(BrightnessSliderPatch), nameof(H_SetNum));
            if (target == null || postfix == null)
            {
                A11yLog.Warning("[亮度朗读] 找不到 DSQuanController.SetNum → 滑条数值钩子未挂"
                                + "（本页数值不念、亮度也不会自动落地）");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[亮度朗读] ✅ 已挂滑条设值钩子（DSQuanController.SetNum 后置）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[亮度朗读] 挂 DSQuanController.SetNum 异常（钩子降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>值落地（<c>SetNum</c> 后置）→ 交给朗读模块。异常绝不外泄：
    /// 它跑在游戏改值的调用链里。</summary>
    static void H_SetNum(DSQuanController __instance)
    {
        try
        {
            if (!(__instance is DSSlider ds)) return;
            if (!ReferenceEquals(ds, BrightnessSpeaker.AttachedSlider)) return;
            int now;
            try { now = ds.Num.Value; } catch { return; }
            BrightnessSpeaker.OnSliderNumSet(ds, now);
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[亮度朗读] SetNum 后置异常: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }
}
