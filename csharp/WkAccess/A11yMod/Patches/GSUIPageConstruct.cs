using WkAccess.A11y;
using WkAccess.BM;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 页面构造钩子（2026-10-10 性能改造 §四.6·6.4）：<c>SceneMonitor</c> 原来有一支 3 秒巡检
/// （<c>PollUiPages</c>）干两件事——① 把已经不在台面上的页从页面账里摘掉；
/// ② 把"热重载/页签切换后 <c>Evt_UIActived</c> 没来"的顶页补登记
/// （不补的话输入守卫失效，例如修行页按方向键会误触发扫怪）。
///
/// <para>现在：① 改成关页时定向复查（<c>Evt_UIActived(active=false)</c> → <c>RecheckPageShowing</c>）；
/// ② 改成这个后置补丁——挂 <c>GSUIPage.OnUIPageConstruct</c>（反编译实锤
/// <c>_decomp-b1ui\GSE.GSUI\GSUIPage.cs:406 private void OnUIPageConstruct()</c>，
/// 体内 <c>:417</c> 调虚方法 <c>OnUIPageConstructImpl()</c>、<c>:419</c> 紧接着
/// <c>OnActiveShowingChange(true)</c> 发 <c>Evt_UIActived</c>）。
/// <b>为什么挂这个私有方法而不是那个虚方法</b>：虚方法会被各页覆写，覆写里不一定调 <c>base</c>；
/// 而这个私有方法在基类里只有这一份实现，每个页面构造都必然经过它。</para>
///
/// <para>挂法照 <see cref="WeaponBuildPatch"/>：自己 try/catch，挂不上只写一行警告
/// （属性式 <c>[HarmonyPatch]</c> 一个目标找不到会连累 <c>PatchAll</c> 里后面所有补丁）。</para>
/// </summary>
internal static class GSUIPageConstructPatch
{
    public static bool Mounted { get; private set; }

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(GSUIPage), "OnUIPageConstruct", Type.EmptyTypes);
            if (target == null)
            {
                A11yLog.Warning("[SceneMonitor] 找不到 GSUIPage.OnUIPageConstruct，页面构造补登记未挂（顶页巡检已删）");
                return;
            }
            var postfix = AccessTools.Method(typeof(GSUIPageConstructPatch), nameof(H_Construct));
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            Mounted = true;
            A11yLog.Info("[SceneMonitor] ✅ 已挂 GSUIPage.OnUIPageConstruct（页面构造补登记，替掉 3 秒顶页巡检）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[SceneMonitor] 挂 GSUIPage.OnUIPageConstruct 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>页面构造完（基类私有方法跑完，<c>Evt_UIActived</c> 就在它体内发出）→ 补登记。</summary>
    static void H_Construct(GSUIPage __instance) => SceneMonitor.NotifyPageConstructed(__instance);
}
