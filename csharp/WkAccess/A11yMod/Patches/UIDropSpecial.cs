using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 特殊掉落 / 习得弹窗（<c>UIDropSpecial</c>，页 17）的"内容就位"钩子
/// （2026-10-10 性能改造 §四.6·6.1(4)）。
///
/// <para><b>为什么挂钩子而不是订 prop</b>：游戏自己就是在这个回调里接收内容的
/// （反编译实锤 <c>B1UI.GSUI\UIDropSpecial.cs:51
/// BindValueToCustom(SpecialData.DropData, OnDropItemChange)</c>，回调 <c>:54</c>）——
/// 挂它的后置与订那个 prop 的 <c>OnValueChanged</c> 是<b>同一个瞬间</b>，但不需要
/// 处理"页面每次新建、DS 每次新建、订了要退"的生命周期，也不会因为属性类型在
/// 本地反编译里找不到（<c>ItemOne</c> 就是这种）而写不出来。</para>
///
/// <para>该页是 <c>internal</c> → 运行期按全名找类型。挂法照 <see cref="WeaponBuildPatch"/>：
/// 自己 try/catch，挂不上只写一行警告（本项无兜底）。</para>
/// </summary>
internal static class UIDropSpecialPatch
{
    const string PageTypeName = "B1UI.GSUI.UIDropSpecial";

    public static bool Mounted { get; private set; }

    public static void Apply(Harmony harmony)
    {
        Mounted = Hook(harmony, "OnDropItemChange", nameof(H_ContentChanged), "掉落数据变化");
        A11yLog.Info(Mounted
            ? "[DropSpecial] ✅ 已挂 UIDropSpecial.OnDropItemChange（内容一就位就念，本页零轮询）"
            : "[DropSpecial] ⚠ 钩子没挂上 → 本页只剩通用路径（页面激活窗口表）会念；把上面那行日志发我");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var type = FindPageType();
            if (type == null) { A11yLog.Warning($"[DropSpecial] 找不到类型 {PageTypeName}，钩子「{label}」未挂"); return false; }
            var target = AccessTools.Method(type, targetName);
            if (target == null) { A11yLog.Warning($"[DropSpecial] 找不到 {PageTypeName}.{targetName}，钩子「{label}」未挂"); return false; }
            var postfix = AccessTools.Method(typeof(UIDropSpecialPatch), hookName);
            if (postfix == null) { A11yLog.Warning($"[DropSpecial] 找不到自身 {hookName}，钩子「{label}」未挂"); return false; }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[DropSpecial] ✅ 已挂：{PageTypeName}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[DropSpecial] 挂 {PageTypeName}.{targetName} 异常（钩子「{label}」降级为不挂）: {ex.GetType().Name}: {ex.Message}");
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

    /// <summary>内容刚写进卡片 → 立刻按通用路径读一次并念。</summary>
    static void H_ContentChanged() => PopupSpeaker.NotifyPageContentReady();
}
