using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 亮度滑块视图（设置页 34 <c>UIInitSetting</c> 内部的子界面）的钩子
/// （2026-10-10 性能改造 §四.6·6.3）。
///
/// <para><b>原来</b>：2 秒轮询取栈顶页、反射顶页的 <c>BrightnessCanvas</c> 字段、问
/// <c>IsVisible()</c>——也就是"进去了但一直没按键"那段最长要等 2 秒才念。</para>
///
/// <para><b>现在</b>：挂游戏自己的两个切换方法后置（反编译实锤
/// <c>_decomp-b1ui\B1UI.GSUI\UIInitSetting.cs</c>）：
/// 进滑块视图 <c>:271 private void ShowBriAnim()</c>（调用者 <c>:267</c>，在 <c>:263 OnConfirmNext()</c>
/// 里起动画后回调）；回主视图 <c>:284 private void ShowPbSettingAnim()</c>（调用者 <c>:302</c>，
/// 在 <c>:298 OnConfirmBack()</c> 内）。⚠ 计划原文写的 <c>ShowPbAnimFinish</c> 这个名字整份反编译里
/// 不存在（最近的是 <c>AnimShowPbFinish</c>）→ 用 <c>ShowBriAnim</c> / <c>ShowPbSettingAnim</c> 这一对。</para>
///
/// <para>焦点链路那两个入口（<see cref="SliderPageDetector.NotifyFocusSuppressed"/> /
/// <see cref="SliderPageDetector.NotifyFocusNormal"/>）<b>留着不动</b>：它们覆盖的是另一条路径，
/// 而且本来就是事件驱动。</para>
///
/// <para>该页类型是 <c>internal</c>（<c>UIInitSetting.cs:17</c>）→ 运行期按全名找类型、
/// 回调形参用公开基类 <see cref="GSUIPage"/>。挂法照 <see cref="WeaponBuildPatch"/>。</para>
///
/// <para><b>那一步的"确定"键不用我们管</b>（2026-12-13 记）：游戏自己把这页的确认接在
/// <c>ListenToInputAction(GSUIActionEn.Confirm, OnClickConfirm)</c> 上，而
/// <c>IA_GSUIConfirm</c> 的键盘键就是 <c>E</c>（输入映射表实锤）——所以按 E 本来就能往下走，
/// 这里不能再去替它点一次（会变成点两下）。</para>
/// </summary>
internal static class InitSettingPatch
{
    const string PageTypeName = "B1UI.GSUI.UIInitSetting";

    // 2026-10-11 清理：这里原来有一个 public static bool Mounted，全仓没人读（挂没挂看日志），已删。

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        bool ok = Hook(harmony, "ShowBriAnim", nameof(H_SliderShown), "进入亮度滑块视图");
        ok &= Hook(harmony, "ShowPbSettingAnim", nameof(H_SliderHidden), "退出亮度滑块视图");
        A11yLog.Info(ok
            ? "[SliderPage] ✅ 已挂 UIInitSetting 进出滑块视图两个回调（不再 2 秒轮询 BrightnessCanvas）"
            : "[SliderPage] ⚠ 有钩子没挂上（见上面各行）→ 滑块界面只在按键那条路会念；把上面几行日志发我");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var type = FindPageType();
            if (type == null)
            {
                A11yLog.Warning($"[SliderPage] 找不到类型 {PageTypeName}，钩子「{label}」未挂");
                return false;
            }
            var target = AccessTools.Method(type, targetName);
            if (target == null)
            {
                A11yLog.Warning($"[SliderPage] 找不到 {PageTypeName}.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(InitSettingPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[SliderPage] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[SliderPage] 挂 {PageTypeName}.{targetName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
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

    /// <summary>进滑块视图（<c>ShowBriAnim</c> 跑完）→ 念一次。
    /// 滑条收不收键盘由游戏自己管（<c>ShowBriAnimFinish</c> 里 <c>SetCanInput(true)</c>），
    /// 我们不碰 <c>CanInput</c>——碰它会触发 <c>StopScroll</c>，按住会当场断。</summary>
    static void H_SliderShown() => SliderPageDetector.NotifySliderShown();

    /// <summary>回主视图/设置页（<c>ShowPbSettingAnim</c> 跑完）→ 复位，下次再进还会念。</summary>
    static void H_SliderHidden() => SliderPageDetector.NotifySliderHidden();
}
