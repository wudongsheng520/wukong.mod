using System.Reflection;
using WkAccess.A11y;
using WkAccess.BM.Battle;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 击败横幅"真弹了"那一拍（2026-10-13，计划《击败横幅-原生接入-实施计划-20261013》方案 B）：
/// 后置补丁挂 <c>B1UI.GSUI.UI_Defeated.PlayAnimation()</c> —— 出横幅必过这里
/// （反编译 <c>_decomp-b1ui\B1UI.GSUI\UI_Defeated.cs:70-131</c> 常规分支、
/// <c>:140-208</c> 连战分支：两条分支要弹横幅都得先走完这个方法）。后置里把控件上
/// **那一刻真正的两块字**取出来交给 <see cref="DefeatBannerSpeaker"/>：
/// <c>TxtCompletedName</c>（URichTextBlock，主行，游戏在 <c>:119</c>/<c>:190</c> 刚 SetText 过）与
/// <c>TxtCompleted</c>（UTextBlock，副行）。
///
/// <para>这是"一切以游戏为准"的最紧口径：屏幕上是哪几个字，念的就是哪几个字
/// ——连"词条覆盖了单位名"（沙二郎→沙国王父子）这种事都不用我们复现，直接读现成的。</para>
///
/// <para><b>它和原生事件那条路的关系</b>：两条路都装着，谁先到谁开口，同一个 id 2 秒内只开口一次。
/// 按实机顺序，<b>通常是这条先到</b>——游戏自己的 <c>BPS_BattleMainInfoComp</c> 订事件比 mod 早，
/// 而它在自己那个回调体内就同步把横幅弹了（<c>KillSlowDownState</c> 置真 → <c>UIManaged</c> 收到 →
/// <c>ShowPage(24)</c> + <c>PlayAnimation()</c>），我们的事件回调排在它后面。
/// 所以在实机上"念的就是屏幕原文"是常态；事件那条路随后到达时只留一行"已播报过"的痕迹。</para>
///
/// <para>挂法与同目录其它手工补丁一致（自己 try/catch，挂不上只写一行警告）：
/// 属性式 <c>[HarmonyPatch]</c> 一旦找不到目标，会连累 <c>PatchAll()</c> 后面所有补丁；
/// 而 <c>UI_Defeated</c> 在 <c>B1UI_GSE.Script.dll</c> 里是 <c>internal</c> 类，只能按全名运行期找。</para>
/// </summary>
internal static class UIDefeatedPlayPatch
{
    const string TargetTypeName = "B1UI.GSUI.UI_Defeated";

    static Type? _type;
    static FieldInfo? _mainField;
    static FieldInfo? _subField;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = AccessTools.TypeByName(TargetTypeName);
            if (type == null)
            {
                A11yLog.Warning($"[DefeatBanner] 找不到 {TargetTypeName}："
                                + "横幅真弹那一拍未挂（仍走原生事件 Evt_DefeatedStateChange 那条路）");
                return;
            }
            var target = AccessTools.Method(type, "PlayAnimation", Type.EmptyTypes);
            if (target == null)
            {
                A11yLog.Warning($"[DefeatBanner] 找不到 {TargetTypeName}.PlayAnimation："
                                + "横幅兜底未挂（仍走原生事件那条路）");
                return;
            }
            var postfix = AccessTools.Method(typeof(UIDefeatedPlayPatch), nameof(H_PlayAnimation));
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            _type = type;
            A11yLog.Info("[DefeatBanner] ✅ 已挂 UI_Defeated.PlayAnimation"
                         + "（横幅真弹那一拍：兜底 + 照读控件上那两块字）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatBanner] 挂 {TargetTypeName}.PlayAnimation 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>横幅刚摆好（游戏自己的分支判断与 <c>SetText</c> 都跑完了）→ 把控件上真实的两块字交出去。</summary>
    static void H_PlayAnimation(object __instance)
    {
        try
        {
            if (__instance == null) return;
            var t = _type;
            if (t == null) return;
            _mainField ??= AccessTools.Field(t, "TxtCompletedName");
            _subField ??= AccessTools.Field(t, "TxtCompleted");
            string main = (_mainField?.GetValue(__instance) as URichTextBlock)?.GetText() ?? "";
            string sub = (_subField?.GetValue(__instance) as UTextBlock)?.GetText() ?? "";
            DefeatBannerSpeaker.OnBannerPlayed(main, sub);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatBanner] 读横幅控件文本异常: {ex.Message}");
        }
    }
}
