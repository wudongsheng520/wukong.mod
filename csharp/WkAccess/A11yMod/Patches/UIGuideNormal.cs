using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 普通引导（<c>UIGuideNormal</c>，页 65）的"内容就位"钩子（2026-10-10 性能改造 §四.6·6.1(4)）。
///
/// <para>引导页的数据在服务级单例 <c>DSGuide</c> 上（<c>B1UI.GSUI\UIGuideBase.cs:51
/// GuideData = GSG.DStoreSvc.GetDStore&lt;DSGuide&gt;()</c>），游戏自己在
/// <c>:54 OnUIPageConstructImpl</c> 里绑 <c>GuideData.GroupGuideState</c>（<c>:60</c>）与
/// <c>NodeGuideState</c>（<c>:61</c>）。这里在页面构造后置里把这两支 prop 订上
/// （声明 <c>DSGuide.cs:57/59</c>，类型是它的两个嵌套 GSAction 子类）——
/// <b>DSGuide 是单例，订一次就够</b>（<c>ReferenceEquals</c> 去重），页面书写由通用路径负责。</para>
///
/// <para>本页的"晚绑定"就是实测最坏那个 17 秒（激活 17s 后弹窗才显示）→ 订 prop 之后
/// 内容一就位当拍就念，不再靠窗口表里的 200ms 重试。</para>
///
/// <para>该页是 <c>internal</c>、<c>GuideData</c> 是基类 <c>UIGuideBase</c> 的私有字段 →
/// 运行期找类型 + <c>AccessTools.Field</c>（沿继承链找）。挂法照 <see cref="WeaponBuildPatch"/>。</para>
/// </summary>
internal static class UIGuideNormalPatch
{
    const string PageTypeName = "B1UI.GSUI.UIGuideNormal";

    public static bool Mounted { get; private set; }

    public static void Apply(Harmony harmony)
    {
        Mounted = Hook(harmony, "OnUIPageConstructImpl", nameof(H_Construct), "页面构造");
        A11yLog.Info(Mounted
            ? "[GuideNormal] ✅ 已挂 UIGuideNormal.OnUIPageConstructImpl（订 DSGuide 两支状态 prop）"
            : "[GuideNormal] ⚠ 钩子没挂上 → 本页只剩通用路径（页面激活窗口表）会念；把上面那行日志发我");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var type = FindPageType();
            if (type == null) { A11yLog.Warning($"[GuideNormal] 找不到类型 {PageTypeName}，钩子「{label}」未挂"); return false; }
            var target = AccessTools.Method(type, targetName);
            if (target == null) { A11yLog.Warning($"[GuideNormal] 找不到 {PageTypeName}.{targetName}，钩子「{label}」未挂"); return false; }
            var postfix = AccessTools.Method(typeof(UIGuideNormalPatch), hookName);
            if (postfix == null) { A11yLog.Warning($"[GuideNormal] 找不到自身 {hookName}，钩子「{label}」未挂"); return false; }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[GuideNormal] ✅ 已挂：{PageTypeName}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[GuideNormal] 挂 {PageTypeName}.{targetName} 异常（钩子「{label}」降级为不挂）: {ex.GetType().Name}: {ex.Message}");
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

    /// <summary>页面构造完（游戏刚绑完 DSGuide 的两支 prop）→ 我们也订上并立刻对账一次。</summary>
    static void H_Construct(GSUIPage __instance)
    {
        try
        {
            var ds = AccessTools.Field(__instance.GetType(), "GuideData")?.GetValue(__instance);
            if (ds == null)
            {
                A11yLog.Warning("[GuideNormal] 拿不到 GuideData，本次订不上 prop（本项无兜底）");
                return;
            }
            var group = AccessTools.Field(ds.GetType(), "GroupGuideState")?.GetValue(ds) as GSUIBiProp<DSGuide.AUpdateGroupGuideState>;
            var node = AccessTools.Field(ds.GetType(), "NodeGuideState")?.GetValue(ds) as GSUIBiProp<DSGuide.AUpdateNodeGuideState>;
            PopupSpeaker.HookGuide(group, node);
            PopupSpeaker.NotifyPageContentReady();   // 订阅那一刻按当前值对账
        }
        catch (Exception ex) { A11yLog.Warning($"[GuideNormal] 订 prop 异常: {ex.GetType().Name}: {ex.Message}"); }
    }
}
