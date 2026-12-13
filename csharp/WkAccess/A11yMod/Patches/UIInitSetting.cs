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
/// </summary>
internal static class InitSettingPatch
{
    const string PageTypeName = "B1UI.GSUI.UIInitSetting";
    const string PageShortName = "UIInitSetting";   // 栈顶页按类型名认（E 键那条路用）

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

    /// <summary>进滑块视图（<c>ShowBriAnim</c> 跑完）→ 念一次。</summary>
    static void H_SliderShown() => SliderPageDetector.NotifySliderShown();

    /// <summary>回主视图/设置页（<c>ShowPbSettingAnim</c> 跑完）→ 复位，下次再进还会念。</summary>
    static void H_SliderHidden() => SliderPageDetector.NotifySliderHidden();

    // ── E 键 = 亮度那一步的「确定继续」（2026-12-13 用户要求）──

    static System.Reflection.MethodInfo? _clickConfirm;
    static bool _warnedNoConfirm;

    /// <summary>点一下这一页自己的「确定/继续」回调 <c>UIInitSetting.OnClickConfirm(bool IsNeedAudio)</c>
    /// （反编译：这个重载先放音效，再看亮度视图是否已经完全露出 → 走 <c>OnConfirmFinish</c>
    /// 或 <c>OnConfirmNext</c>，跟玩家用鼠标点那个按钮一模一样）。
    ///
    /// <para>给谁用：<see cref="KeyBindings.OnConfirmKey"/>（E 键）在
    /// <see cref="SliderPageDetector.IsActive"/> 为真时调它——那一步游戏只认手柄/回车，
    /// 键盘这边原本没有入口，用户要求"键盘按 E 就是确定继续"。</para>
    ///
    /// <para><b>只在亮度那一步认</b>：首次设置这一页还管语言/语音/字幕/帧率优先，
    /// 那些步骤按 E 不该被当成"确定"（会替玩家把流程往下推），所以闸放在调用方（IsActive），
    /// 这里只负责在页确实是 <c>UIInitSetting</c> 时把那一枪打出去。</para></summary>
    /// <returns>true = 真调到了那一页的确定回调。</returns>
    public static bool TryClickConfirm()
    {
        try
        {
            var page = GSG.UIMgr?.GetStackTopUIPage();
            if (page == null) return false;
            var type = page.GetType();
            if (type.Name != PageShortName) return false;

            // 出场动画还在跑 → 游戏自己的 OnClickConfirm 第一句就是「IsShowAnima 为真就 return」，
            // 这一下点下去不会有任何反应。这里先看一眼，别让玩家白按（也不误报"确定继续"）。
            if (ReflectCache.FieldValue(page, "IsShowAnima") is bool anim && anim)
            {
                A11yLog.Info("[SliderPage] E 忽略：亮度页还在出场动画里，等一下再按");
                return false;
            }

            var m = _clickConfirm;
            if (m == null)
            {
                // OnClickConfirm 有两个重载（无参 / bool），必须按参数类型取，不能按名字裸找（会撞 AmbiguousMatch）
                m = AccessTools.Method(type, "OnClickConfirm", new[] { typeof(bool) });
                if (m == null || m.GetParameters().Length != 1)
                {
                    if (!_warnedNoConfirm)
                    {
                        _warnedNoConfirm = true;
                        A11yLog.Warning($"[SliderPage] 找不到 {PageTypeName}.OnClickConfirm(bool) → "
                                         + "亮度那一步按 E 不会往下走（其余照旧）");
                    }
                    return false;
                }
                _clickConfirm = m;
            }

            m.Invoke(page, new object[] { true });
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SliderPage] 点确定失败（不影响游戏自己的按钮）: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }
}
