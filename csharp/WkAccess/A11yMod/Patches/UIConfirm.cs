using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 通用确认弹窗（<c>UIConfirm</c>，页 27/28）题面订阅的钩子（2026-10-10 性能改造 §四.6·6.6）。
///
/// <para><b>原来</b>：题面靠页面激活事件 + 本类自己的 200 ms 表一遍遍反射读
/// <c>DSConfirm.Title/Info</c>；"弹窗内容晚绑定"那几拍全靠重试。</para>
///
/// <para><b>现在</b>：挂 <c>UIConfirm.OnUIPageConstructImpl</c> 后置，拿页面实例订
/// <c>Title</c>/<c>Info</c> 两个 <c>GSUIBiProp&lt;FText&gt;</c>（反编译实锤
/// <c>_decomp-b1ui\B1UI.GSUI\DSConfirm.cs:175/177</c> 声明、
/// <c>:248/249</c> 与 <c>:281/282</c> 是写点）——题面一写进来就念，不用等下一拍。
/// 游戏自己绑的是控件（<c>UIConfirm.cs:44/46 BindFTextValueToTextBlockLoc / BindValueToRichTextBlock</c>），
/// 我们只能订 prop：<c>BindValueToCustom</c> 是 protected。</para>
///
/// <para><b>选项探针照旧保留</b>：<c>DSConfirm</c> 里没有"当前选中项"这个 prop
/// （只有 <c>:189 DefaultBtnId</c>），<c>ConfirmSpeaker</c> 的 200 ms 探针期一个判据不改。</para>
///
/// <para>该页类型是 <c>internal</c>（<c>UIConfirm.cs:10 internal class UIConfirm : GSUIPage</c>），
/// 编译期写不出 <c>typeof</c> → 运行期按全名找类型、回调形参用公开基类 <see cref="GSUIPage"/>。
/// 挂法照 <see cref="WeaponBuildPatch"/>：自己 try/catch，挂不上只写一行警告
/// （页 86/97 那两个确认页本来也走 <c>ConfirmSpeaker</c> 的激活事件 + 探针那条路，不受影响）。</para>
/// </summary>
internal static class UIConfirmPatch
{
    const string PageTypeName = "B1UI.GSUI.UIConfirm";

    public static bool Mounted { get; private set; }

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = FindPageType();
            if (type == null)
            {
                A11yLog.Warning($"[Confirm] 找不到类型 {PageTypeName}，题面订阅未挂（题面仍由激活事件 + 探针表读）");
                return;
            }
            var target = AccessTools.Method(type, "OnUIPageConstructImpl");
            if (target == null)
            {
                A11yLog.Warning($"[Confirm] 找不到 {PageTypeName}.OnUIPageConstructImpl，题面订阅未挂");
                return;
            }
            var postfix = AccessTools.Method(typeof(UIConfirmPatch), nameof(H_Construct));
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            Mounted = true;
            A11yLog.Info($"[Confirm] ✅ 已挂 {PageTypeName}.OnUIPageConstructImpl（题面改订 Title/Info 的 prop）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Confirm] 挂 {PageTypeName}.OnUIPageConstructImpl 异常: {ex.GetType().Name}: {ex.Message}");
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

    /// <summary>页面构造完成（DataStore 刚建好）→ 订题面 prop。</summary>
    static void H_Construct(GSUIPage __instance) => ConfirmSpeaker.NotifyPageBuilt(__instance);
}
