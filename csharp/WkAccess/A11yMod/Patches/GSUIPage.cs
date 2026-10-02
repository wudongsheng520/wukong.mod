using WkAccess.A11y;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 键盘引擎焦点回推的两个触发点（实验，2026-10-02）。机制、闸、风险见 <see cref="KeyFocusReclaim"/> 类注释。
///
/// <para>为什么手工按名字挂、不用 <c>[HarmonyPatch]</c>：<c>ModMain.Init</c> 里的 <c>_harmony.PatchAll()</c>
/// 一旦找不到目标方法会**整块抛异常**，那会连累整个 mod 起不来（同 CloudMoveGate / GuideTipSpeaker /
/// DaShengModeGate 的处理）。这里找不到类型或方法 → 只写一条日志、这条触发点不挂，其余照旧。</para>
///
/// <para>两个触发点各自独立：一个挂不上不影响另一个（例如 <c>PageResetFocus</c> 是 protected virtual，
/// 将来游戏改了名字，输入触发那条仍在）。</para>
/// </summary>
static class KeyFocusReclaimPatch
{
    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        // ① 页面重新回到栈顶：等于"一返回就把焦点交还"（手柄不需要这一条，它靠②就够）
        Hook(harmony, "PageResetFocus", nameof(H_PageResetFocus), "页面回到栈顶");
        // ② 任意输入触发：游戏那句手柄专有的补写就住在 OnCurInputTypeTrigger 里，这里给它补一个键盘分支
        Hook(harmony, "OnCurInputTypeTrigger", nameof(H_InputTrigger), "输入触发");
    }

    static void Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var target = AccessTools.Method(typeof(GSUIPage), targetName);
            if (target == null)
            {
                A11yLog.Warning($"[焦点回推] 找不到 GSUIPage.{targetName}，触发点「{label}」未挂（其余照旧）");
                return;
            }
            var postfix = AccessTools.Method(typeof(KeyFocusReclaimPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[焦点回推] 找不到自身 {hookName}，触发点「{label}」未挂");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[焦点回推] ✅ 已挂补丁：GSUIPage.{targetName}（{label}，开关关着时空转）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[焦点回推] 挂 GSUIPage.{targetName} 异常（降级为不挂）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>页面回到栈顶之后：这时候游戏自己的 <c>SetFocusOn()</c> 常常被"账上已聚焦"挡回来，
    /// 引擎焦点就停在空中 —— 这里补一次。</summary>
    static void H_PageResetFocus(GSUIPage __instance) => KeyFocusReclaim.Try(__instance, "页面回到栈顶");

    /// <summary>任意输入触发之后：手柄那句补写原本就在这里，键盘把同一句话补上（等于"按键时兜底"）。
    /// 注意这个事件**每个活着的页面都会收到一遍**，所以由 <see cref="KeyFocusReclaim.Try"/> 自己
    /// 先挡掉"不是栈顶"的页面。</summary>
    static void H_InputTrigger(GSUIPage __instance) => KeyFocusReclaim.Try(__instance, "输入触发");
}
