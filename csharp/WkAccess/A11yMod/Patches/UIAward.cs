using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 获得 / 奖励展示弹窗（<c>UIAward</c>，页 42）的"内容就位"钩子
/// （2026-10-10 性能改造 §四.6·6.1(4)）。
///
/// <para>游戏自己的绑定在 <c>B1UI.GSUI\UIAward.cs:49
/// BindValueToCustom(AwardData.AwardList, OnAwardChange)</c>，回调 <c>:107</c>——
/// 挂它的后置与订那个 prop 的 <c>OnValueChanged</c> 是同一个瞬间（理由同
/// <see cref="UIDropSpecialPatch"/>：<c>ItemOne</c> 这类属性类型在本地反编译里查不到）。</para>
///
/// <para>该页是 <c>internal</c> → 运行期按全名找类型。挂法照 <see cref="WeaponBuildPatch"/>。</para>
/// </summary>
internal static class UIAwardPatch
{
    const string PageTypeName = "B1UI.GSUI.UIAward";

    public static bool Mounted { get; private set; }

    public static void Apply(Harmony harmony)
    {
        Mounted = Hook(harmony, "OnAwardChange", nameof(H_ContentChanged), "奖励列表变化");
        A11yLog.Info(Mounted
            ? "[Award] ✅ 已挂 UIAward.OnAwardChange（内容一就位就念，本页零轮询）"
            : "[Award] ⚠ 钩子没挂上 → 本页只剩通用路径（页面激活窗口表）会念；把上面那行日志发我");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var type = FindPageType();
            if (type == null) { A11yLog.Warning($"[Award] 找不到类型 {PageTypeName}，钩子「{label}」未挂"); return false; }
            var target = AccessTools.Method(type, targetName);
            if (target == null) { A11yLog.Warning($"[Award] 找不到 {PageTypeName}.{targetName}，钩子「{label}」未挂"); return false; }
            var postfix = AccessTools.Method(typeof(UIAwardPatch), hookName);
            if (postfix == null) { A11yLog.Warning($"[Award] 找不到自身 {hookName}，钩子「{label}」未挂"); return false; }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[Award] ✅ 已挂：{PageTypeName}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Award] 挂 {PageTypeName}.{targetName} 异常（钩子「{label}」降级为不挂）: {ex.GetType().Name}: {ex.Message}");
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

    /// <summary>奖励列表刚写进来 → 立刻按通用路径读一次并念。</summary>
    static void H_ContentChanged() => PopupSpeaker.NotifyPageContentReady();
}
