using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 简单提示（<c>UISimpleTips</c>，页 50）的"内容就位"钩子（2026-10-10 性能改造 §四.6·6.1(4)）。
///
/// <para>游戏自己在 <c>B1UI.GSUI\UISimpleTips.cs:35 OnUILateShowImpl</c> 里绑
/// <c>DataStore.FocusWidget</c>（<c>:38</c>）；<c>DataStore</c> 是
/// <c>GSG.DStoreSvc.GetDSTips()</c>（服务级单例，<c>:25</c>），prop 声明在
/// <c>DSTips.cs:125</c>（<c>GSUIBiProp&lt;BUI_Widget&gt;</c>）→ 订它的 <c>OnValueChanged</c>
/// 就跟着游戏同一瞬间动作。因为 DSTips 是共用的，回调里先用纯托管闸
/// （<c>GameState.IsPageOpen(SimpleTips)</c>）挡掉别的页面带来的变化。</para>
///
/// <para>该页是 <c>internal</c> → 运行期按全名找类型。挂法照 <see cref="WeaponBuildPatch"/>。</para>
/// </summary>
internal static class UISimpleTipsPatch
{
    const string PageTypeName = "B1UI.GSUI.UISimpleTips";

    public static bool Mounted { get; private set; }

    public static void Apply(Harmony harmony)
    {
        Mounted = Hook(harmony, "OnUILateShowImpl", nameof(H_LateShow), "页面晚显示");
        A11yLog.Info(Mounted
            ? "[SimpleTips] ✅ 已挂 UISimpleTips.OnUILateShowImpl（订 DSTips.FocusWidget，本页零轮询）"
            : "[SimpleTips] ⚠ 钩子没挂上 → 本页只剩通用路径（页面激活窗口表）会念；把上面那行日志发我");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var type = FindPageType();
            if (type == null) { A11yLog.Warning($"[SimpleTips] 找不到类型 {PageTypeName}，钩子「{label}」未挂"); return false; }
            var target = AccessTools.Method(type, targetName);
            if (target == null) { A11yLog.Warning($"[SimpleTips] 找不到 {PageTypeName}.{targetName}，钩子「{label}」未挂"); return false; }
            var postfix = AccessTools.Method(typeof(UISimpleTipsPatch), hookName);
            if (postfix == null) { A11yLog.Warning($"[SimpleTips] 找不到自身 {hookName}，钩子「{label}」未挂"); return false; }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[SimpleTips] ✅ 已挂：{PageTypeName}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[SimpleTips] 挂 {PageTypeName}.{targetName} 异常（钩子「{label}」降级为不挂）: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    static Type? FindPageType()
    {
        try
        {
            var t = typeof(GSUIPage).Assembly.GetType(PageTypeName, throwOnError: false);
            if (t != null) return t;
        }
        catch { }
        try { return AccessTools.TypeByName(PageTypeName); } catch { }
        return null;
    }

    /// <summary>页面晚显示（游戏正是在这里绑 FocusWidget）→ 订上并立刻按当前值对账一次。</summary>
    static void H_LateShow(GSUIPage __instance)
    {
        try
        {
            var ds = AccessTools.Field(__instance.GetType(), "DataStore")?.GetValue(__instance);
            if (ds == null)
            {
                A11yLog.Warning("[SimpleTips] 拿不到 DataStore，本次订不上 prop（本项无兜底）");
                return;
            }
            var prop = AccessTools.Field(ds.GetType(), "FocusWidget")?.GetValue(ds) as GSUIBiProp<BUI_Widget>;
            PopupSpeaker.HookSimpleTips(prop);
            PopupSpeaker.NotifyPageContentReady();   // 订阅那一刻按当前值对账
        }
        catch (Exception ex) { A11yLog.Warning($"[SimpleTips] 订 prop 异常: {ex.GetType().Name}: {ex.Message}"); }
    }
}
