using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 弹窗引导条（<c>UIGuidePopbox</c>，页 65/67）的钩子（2026-10-10 性能改造 §四.6·6.2）。
///
/// <para><b>原来</b>：2 秒轮询 SceneMonitor.OnTick 里 <c>GetAllShowingPage()</c> 找一个类名叫
/// <c>UIGuidePopbox</c> 的页、再反射读三个文本控件，进页面后最多等 2 秒才念。</para>
///
/// <para><b>现在</b>：挂游戏自己的 <c>UIGuidePopbox.UpdatePageContent()</c> 后置——正文正是在
/// 那个方法里写完的（反编译实锤 <c>_decomp-b1ui\B1UI.GSUI\UIGuidePopbox.cs:190</c>，
/// 正文写在 <c>:229 TxtInputGuide.SetText</c> / <c>:232 TxtTitle.SetText</c> /
/// <c>:239 TxtGuide.SetText</c>；调用者 <c>:169</c>（OnShowIn 内）与 <c>:275</c>（RefreshContent 内））。
/// <b>这条最干净：正文刚写完就念，晚绑定与热重载都由"方法被调用"天然覆盖。</b></para>
///
/// <para>该页类型在游戏程序集里是 <c>internal</c>（<c>UIGuidePopbox.cs:17</c>），编译期写不出
/// <c>typeof</c>，所以运行期按全名找类型、回调形参用公开基类 <see cref="GSUIPage"/>。
/// 挂法照 <see cref="WeaponBuildPatch"/>：自己 try/catch，挂不上只写一行警告。</para>
/// </summary>
internal static class GuidePopboxPatch
{
    const string PageTypeName = "B1UI.GSUI.UIGuidePopbox";

    public static bool Mounted { get; private set; }

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        Mounted = Hook(harmony, "UpdatePageContent", nameof(H_ContentWritten), "正文写完");
        A11yLog.Info(Mounted
            ? "[GuidePopbox] ✅ 已挂 UIGuidePopbox.UpdatePageContent（正文写完即念，本页零轮询）"
            : "[GuidePopbox] ⚠ 钩子没挂上 → 引导弹窗只在页面激活那一刻试念一次（见 GuidePopboxSpeaker），"
              + "晚绑定内容可能念不到；把上面那行日志发我");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var type = FindPageType();
            if (type == null)
            {
                A11yLog.Warning($"[GuidePopbox] 找不到类型 {PageTypeName}，钩子「{label}」未挂");
                return false;
            }
            var target = AccessTools.Method(type, targetName);
            if (target == null)
            {
                A11yLog.Warning($"[GuidePopbox] 找不到 {PageTypeName}.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(GuidePopboxPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[GuidePopbox] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[GuidePopbox] ✅ 已挂：{PageTypeName}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[GuidePopbox] 挂 {PageTypeName}.{targetName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>运行期找那个 internal 页面类型：① 借公开基类 <see cref="GSUIPage"/> 的程序集按全名取；
    /// ② Harmony 的全名查找。</summary>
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

    /// <summary>页面正文刚写完 → 直接念（读的三个控件这时都已是最终值）。</summary>
    static void H_ContentWritten(GSUIPage __instance) => GuidePopboxSpeaker.NotifyPageContentUpdated(__instance);
}
