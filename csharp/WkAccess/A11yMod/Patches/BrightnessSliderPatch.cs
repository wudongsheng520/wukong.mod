using HarmonyLib;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 亮度滑条的两类钩子（全部挂在游戏自己的方法上，**没有任何定时器/轮询**）：
///
/// <para><b>① 值变了</b>：<c>B1UI.GSUI.DSQuanController.SetNum(ChangeReason, int)</c> 后置。
/// 它是游戏改这个滑条值的**唯一**出口（键盘 <c>OnKeyDownEvent → SetStartChangeDir →
/// OnInputChangeNum → SetNum</c>、鼠标点条 <c>OnClickSliderBar → SetNumAndScrollOffset → SetNum</c>、
/// 恢复默认 <c>OnInputResetAction → SetNum(50)</c> 全走它）→ 念数、改 gamma。</para>
///
/// <para><b>② 松手</b>：<c>VISlider.OnReleaseChange</c> / <c>VISlider.OnMouseRelease</c>（无参那个）
/// 后置 → 把最后那个值"存进设置"一次。<c>OnReleaseChange</c> 就是键盘左右键抬起
/// （<c>OnKeyUpEvent</c> 里调）和手柄扳机松开（输入动作 38/40）那两个入口，
/// 所以长按期间一个都不打扰，松手才落地一次。</para>
///
/// <para><b>只看我们认下的那个滑条</b>：<c>DSQuanController</c> 全游戏通用（音量、数量选择器、
/// 各种滑条都用它），所以每个后置第一句都是"this 的那个 DataStore 是不是
/// <see cref="BrightnessSpeaker.AttachedSlider"/>"，不是亮度那条直接返回。</para>
/// </summary>
internal static class BrightnessSliderPatch
{
    static bool _applied;

    public static void Apply(Harmony harmony)
    {
        if (_applied) return;
        _applied = true;

        bool ok = Hook(harmony, typeof(DSQuanController), "SetNum", nameof(H_SetNum), "值变了");

        // VISlider 是 internal（B1UI_GSE.Script.dll），编译期不可见 → 运行期按全名找类型。
        var viewType = FindType("B1UI.GSUI.VISlider");
        if (viewType == null)
        {
            A11yLog.Warning("[亮度朗读] 找不到类型 B1UI.GSUI.VISlider → 松手落地那两个钩子未挂"
                            + "（数值照念、gamma 照跟，只有存档要等页面关掉时补）");
        }
        else
        {
            ok &= Hook(harmony, viewType, "OnReleaseChange", nameof(H_Release), "松手（键盘/扳机）");
            ok &= Hook(harmony, viewType, "OnMouseRelease", nameof(H_Release), "松手（鼠标）", Type.EmptyTypes);
        }

        A11yLog.Info(ok
            ? "[亮度朗读] ✅ 已挂滑条的值变化 + 松手落地钩子（无定时器）"
            : "[亮度朗读] ⚠ 有滑条钩子没挂上（见上面各行）→ 可能只念数、不存档；把这行发我");
    }

    /// <summary>挂一个后置。<paramref name="paramTypes"/> 非 null 时用来在重载里挑具体那个。</summary>
    static bool Hook(Harmony harmony, Type type, string targetName, string postfixName, string label,
                     Type[]? paramTypes = null)
    {
        try
        {
            var target = paramTypes == null
                ? AccessTools.Method(type, targetName)
                : AccessTools.Method(type, targetName, paramTypes);
            if (target == null)
            {
                A11yLog.Warning($"[亮度朗读] 找不到 {type.Name}.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(BrightnessSliderPatch), postfixName);
            if (postfix == null)
            {
                A11yLog.Warning($"[亮度朗读] 找不到自身 {postfixName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[亮度朗读] 挂 {type.Name}.{targetName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>值落地（<c>SetNum</c> 后置）→ 交给朗读模块。异常绝不外泄：
    /// 它跑在游戏改值的调用链里。</summary>
    static void H_SetNum(DSQuanController __instance)
    {
        try
        {
            if (!(__instance is DSSlider ds)) return;
            if (!ReferenceEquals(ds, BrightnessSpeaker.AttachedSlider)) return;
            int now;
            try { now = ds.Num.Value; } catch { return; }
            BrightnessSpeaker.OnSliderNumSet(ds, now);
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[亮度朗读] SetNum 后置异常: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    /// <summary>松手（<c>OnReleaseChange</c> / <c>OnMouseRelease</c> 后置）→ 落地一次。</summary>
    static void H_Release(object __instance)
    {
        try
        {
            var ds = ReflectCache.FieldValue(__instance, "DataStore") as DSSlider;
            if (ds == null || !ReferenceEquals(ds, BrightnessSpeaker.AttachedSlider)) return;
            BrightnessSpeaker.FlushPending();
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[亮度朗读] 松手后置异常: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    /// <summary>按全名找游戏里的 internal 类型（找不到返回 null，钩子降级为不挂）。</summary>
    static Type? FindType(string fullName)
    {
        try
        {
            var t = typeof(GSUIPage).Assembly.GetType(fullName, throwOnError: false);
            if (t != null) return t;
        }
        catch { }
        try { return AccessTools.TypeByName(fullName); } catch { }
        return null;
    }
}
