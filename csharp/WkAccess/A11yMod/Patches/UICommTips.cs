using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 阻塞式通用提示（<c>UICommTips</c>，页 39 / 40 / 98）的"内容就位"钩子
/// （2026-10-10 性能改造 §四.6·6.1(4)）。
///
/// <para>游戏自己在 <c>B1UI.GSUI\UICommTips.cs:18 OnUIPageConstructImpl</c> 里按 PageID 分三种
/// 绑同一份 <c>DSCommTips</c>：98→<c>GMTipsData</c>（<c>:29</c>）、40→<c>BlockTipsData</c>（<c>:33</c>）、
/// 其它→<c>TipsData</c>（<c>:37</c>）。这里在构造后置里把三支 prop 全订上
/// （<c>GSUIBiProp&lt;DSTipsData&gt;</c>，声明见 <c>DSCommTips.cs:71/73/75</c>）——
/// 订 prop 的 <c>OnValueChanged</c>，内容一就位就念，不用等 200ms 那一拍。</para>
///
/// <para>该页是 <c>internal</c>、<c>DataStore</c> 是私有字段 → 运行期找类型 + 反射取字段
/// （<c>AccessTools.Field</c> 会沿继承链找）。挂法照 <see cref="WeaponBuildPatch"/>。</para>
/// </summary>
internal static class UICommTipsPatch
{
    const string PageTypeName = "B1UI.GSUI.UICommTips";

    public static bool Mounted { get; private set; }

    public static void Apply(Harmony harmony)
    {
        Mounted = Hook(harmony, "OnUIPageConstructImpl", nameof(H_Construct), "页面构造");
        A11yLog.Info(Mounted
            ? "[CommTips] ✅ 已挂 UICommTips.OnUIPageConstructImpl（三支提示 prop 订上，本页零轮询）"
            : "[CommTips] ⚠ 钩子没挂上 → 本页只剩通用路径（页面激活窗口表）会念；把上面那行日志发我");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var type = FindPageType();
            if (type == null) { A11yLog.Warning($"[CommTips] 找不到类型 {PageTypeName}，钩子「{label}」未挂"); return false; }
            var target = AccessTools.Method(type, targetName);
            if (target == null) { A11yLog.Warning($"[CommTips] 找不到 {PageTypeName}.{targetName}，钩子「{label}」未挂"); return false; }
            var postfix = AccessTools.Method(typeof(UICommTipsPatch), hookName);
            if (postfix == null) { A11yLog.Warning($"[CommTips] 找不到自身 {hookName}，钩子「{label}」未挂"); return false; }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[CommTips] ✅ 已挂：{PageTypeName}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[CommTips] 挂 {PageTypeName}.{targetName} 异常（钩子「{label}」降级为不挂）: {ex.GetType().Name}: {ex.Message}");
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

    /// <summary>页面构造完（DataStore 已建好、三支 prop 已就位）→ 全订上并立刻按当前值对账一次。</summary>
    static void H_Construct(GSUIPage __instance)
    {
        try
        {
            var ds = AccessTools.Field(__instance.GetType(), "DataStore")?.GetValue(__instance);
            if (ds == null)
            {
                A11yLog.Warning("[CommTips] 拿不到 DataStore，本次订不上 prop（本项无兜底）");
                return;
            }
            HookProp(ds, "BlockTipsData");
            HookProp(ds, "GMTipsData");
            HookProp(ds, "TipsData");
            // 订阅那一刻按当前值对账一次（GSUIBiProp.SetValue 值相等不发，不对账会漏"打开时内容已就位"）
            PopupSpeaker.NotifyPageContentReady();
        }
        catch (Exception ex) { A11yLog.Warning($"[CommTips] 订 prop 异常: {ex.GetType().Name}: {ex.Message}"); }
    }

    static void HookProp(object ds, string field)
    {
        try
        {
            var prop = AccessTools.Field(ds.GetType(), field)?.GetValue(ds) as GSUIBiProp<DSTipsData>;
            PopupSpeaker.HookCommTips(prop);
        }
        catch (Exception ex) { A11yLog.Warning($"[CommTips] 取 {field} 异常: {ex.Message}"); }
    }
}
