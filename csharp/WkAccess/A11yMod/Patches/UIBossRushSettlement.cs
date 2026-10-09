using CommB1;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// Boss 挑战（复战/连战）结算页的**事件钩子**（2026-10-08 四改：把 200ms 轮询换成游戏自己的回调）。
///
/// <para><b>为什么能这么做（反编译 <c>B1UI_GSE.Script.dll</c> 实锤）</b>：
/// <list type="bullet">
/// <item>结算页 <c>B1UI.GSUI/UIBossRushSettlement.cs</c>：<c>OnUIPageConstructImpl</c>（:81）、
/// <c>OnUIPageDestructImpl</c>（:99）、<c>OnSettlementInitInfoChange</c>（:139，结算数据就位，
/// 顺带把摘要那几个控件填好）、阶段机在 <c>DataStore.CurrentDisplayPageState</c>。</item>
/// <item>阶段切换的**收尾**在 <c>B1UI.GSUI/DSBossRushSettlement.cs:124</c> 的
/// <c>EndSwitchPageState()</c>：动画播完把 <c>CurrentDisplayPageState</c> 写进目标态
/// （<c>SwitchPageState</c> 里那个 <c>PlayWidgetAnimationByInfoName(..., 收尾回调)</c> 调它）。
/// 挂它＝"这一阶段真的就位了"，比轮询拍脑袋准。</item>
/// <item>奖励格子 <c>B1UI.GSUI/VIBossRushAward.cs:170</c> 的
/// <c>SetFocusItem(DSRoleItem, bool PlayAnim)</c>：**揭奖动画每换一件都会调它**（:60/:74 的
/// <c>OnGSButtonFocused</c> 与 :167 的初始聚焦），面板文本就是在这里写进去的。</item>
/// </list></para>
///
/// <para><b>全挂上才走事件路</b>：五条里只要有一条没挂上，就调
/// <c>BossRushSettlementAnnouncer.SetEventHooks(false)</c> 让它退回原来的 200ms 轮询
/// （那套代码原样留着当保底）。宁可退回旧路，也不留半吊子的事件路。</para>
///
/// <para>为什么按名字挂、每条自己 try/catch：同 <see cref="QuickItemSelectPatch"/>——
/// 属性式 <c>[HarmonyPatch]</c> 一旦找不到目标会连累 <c>PatchAll()</c> 后面所有补丁。</para>
/// </summary>
internal static class BossRushSettlementPatch
{
    // 2026-10-11 清理：这里原来有一个 public static bool Mounted（"五条钩子是否都挂上了"），
    // 全仓没人读——真正被消费的是下一行的 SetEventHooks(ok)（它才是"退回 200ms 兜底"的闸），已删。

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        bool ok = true;
        ok &= Hook(harmony, typeof(UIBossRushSettlement), "OnUIPageConstructImpl", null, nameof(H_Construct), "页面构造");
        ok &= Hook(harmony, typeof(UIBossRushSettlement), "OnUIPageDestructImpl", null, nameof(H_Destruct), "页面销毁");
        ok &= Hook(harmony, typeof(UIBossRushSettlement), "OnSettlementInitInfoChange", null, nameof(H_InitInfo), "结算数据就位");
        ok &= Hook(harmony, typeof(DSBossRushSettlement), "EndSwitchPageState", null, nameof(H_StateSettled), "阶段切换收尾");
        ok &= Hook(harmony, typeof(VIBossRushAward), "SetFocusItem",
                   new[] { typeof(DSRoleItem), typeof(bool) }, nameof(H_AwardFocus), "奖励格子焦点");
        BossRushSettlementAnnouncer.SetEventHooks(ok);
        A11yLog.Info(ok
            ? "[BossRushSettle] ✅ 事件钩子全挂上：构造／销毁／数据就位／阶段收尾／奖励焦点（不再轮询）"
            : "[BossRushSettle] ⚠ 有钩子没挂上（见上面各行）→ 退回 200ms 轮询兜底（功能不受影响）");
    }

    static bool Hook(Harmony harmony, Type targetType, string targetName, Type[]? argTypes,
                     string hookName, string label)
    {
        try
        {
            var target = argTypes == null
                ? AccessTools.Method(targetType, targetName)
                : AccessTools.Method(targetType, targetName, argTypes);
            if (target == null)
            {
                A11yLog.Warning($"[BossRushSettle] 找不到 {targetType.Name}.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(BossRushSettlementPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[BossRushSettle] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[BossRushSettle] ✅ 已挂：{targetType.Name}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[BossRushSettle] 挂 {targetType.Name}.{targetName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    // ── 五个 postfix：只做转发，播报逻辑全在 BossRushSettlementAnnouncer（保持分层）──

    static void H_Construct() => BossRushSettlementAnnouncer.NotifyPageBuilt();

    static void H_Destruct() => BossRushSettlementAnnouncer.NotifyPageTornDown();

    static void H_InitInfo() => BossRushSettlementAnnouncer.NotifyDataMaybeReady();

    static void H_StateSettled() => BossRushSettlementAnnouncer.NotifyPageStateSettled();

    static void H_AwardFocus() => BossRushSettlementAnnouncer.NotifyAwardFocusChanged();
}
