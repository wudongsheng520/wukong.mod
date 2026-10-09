using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 行囊页（<c>UIBagMain</c>，页 15）二级分类播报的钩子（2026-10-10 性能改造 §四.5·5.2）。
///
/// <para><b>为什么这么挂</b>：原来由 XInputPoller 的 33ms 循环每拍取一次栈顶页、再反射读
/// <c>DSBagMain.WorkingTab</c>。现在改成订那个 prop 的 <c>OnValueChanged</c>——
/// 游戏自己就在同一个方法里绑它（反编译实锤
/// <c>UIBagMain.cs:92 BindValueToCustom(DataStore.WorkingTab, OnChangeWorkingTab)</c>），
/// 所以拿 <c>OnUIPageConstructImpl</c> 后置拿实例最稳。</para>
///
/// <para><b>为什么不能像一级页签那样订一次就算</b>：行囊页不是保活页
/// （<c>B1GSUIMgr.cs:30 IsKeepAlive:false</c>），DataStore 每开一次新建，服务单例里也没有它
/// （<c>GSDStoreSvc</c> 无 <c>GetDSBagMain</c>）→ 必须"页面起来时订、关页时退"。</para>
///
/// <para><b>为什么按名字挂、参数写基类</b>：<c>UIBagMain</c> 在游戏程序集里是 <c>internal</c>
/// （编译期连 <c>typeof</c> 都写不出来，同 <see cref="LearnLegacyPatch"/> 那两个页），
/// 所以运行期按全名找类型，回调形参用公开基类 <see cref="GSUIPage"/>。
/// 每条自己 try/catch：属性式 <c>[HarmonyPatch]</c> 一个目标找不到会连累
/// <c>PatchAll</c> 里后面所有补丁。</para>
/// </summary>
internal static class BagMainPatch
{
    const string PageTypeName = "B1UI.GSUI.UIBagMain";

    /// <summary>钩子是否挂上了。</summary>
    public static bool Mounted { get; private set; }

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        bool ok = Hook(harmony, "OnUIPageConstructImpl", nameof(H_Construct), "页面构造");
        Mounted = ok;
        A11yLog.Info(ok
            ? "[BagMain] ✅ 已挂 UIBagMain.OnUIPageConstructImpl（行囊二级分类改订 WorkingTab，本页零轮询）"
            : "[BagMain] ⚠ 钩子没挂上 → 行囊页二级分类不会念（已无轮询兜底），把上面那行日志发我");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var type = FindPageType();
            if (type == null)
            {
                A11yLog.Warning($"[BagMain] 找不到类型 {PageTypeName}，钩子「{label}」未挂");
                return false;
            }
            var target = AccessTools.Method(type, targetName);
            if (target == null)
            {
                A11yLog.Warning($"[BagMain] 找不到 {PageTypeName}.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(BagMainPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[BagMain] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[BagMain] ✅ 已挂：{PageTypeName}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[BagMain] 挂 {PageTypeName}.{targetName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>找那个 internal 的页面类型：① 借同程序集的公开基类 <see cref="UIRolePage"/> 当把手
    /// 按全名取（<c>typeof</c> 会把该程序集加载进来）；② Harmony 的全名查找。</summary>
    static Type? FindPageType()
    {
        try
        {
            var t = typeof(UIRolePage).Assembly.GetType(PageTypeName, throwOnError: false);
            if (t != null) return t;
        }
        catch { }
        try { return AccessTools.TypeByName(PageTypeName); } catch { }
        return null;
    }

    /// <summary>页面构造完成（DataStore 刚建好）→ 订 WorkingTab 并建基线。</summary>
    static void H_Construct(GSUIPage __instance) => BagSubTabAnnouncer.NotifyPageBuilt(__instance);
}
