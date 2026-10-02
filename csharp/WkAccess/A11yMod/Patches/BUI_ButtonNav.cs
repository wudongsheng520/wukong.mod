using UnrealEngine.SlateCore;   // EUINavigation（游戏自己的 using 也是这个命名空间）
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 临时诊断（2026-10-03，**验证完即撤**）：修行页上按方向键时，游戏那条"自定义导航"到底有没有被问到。
///
/// <para><b>为什么要它</b>：2026-10-03 实机日志已经把前两步钉死了 —— 进这一页焦点会落到键盘侧控件上、
/// 读屏念出来了、游戏自己的聚焦账也跟着走了（<c>框架账本=BI_AbilityIcon_KB_Basic_C</c>），回车能用；
/// 但用户只用键盘按方向键时，mod 这边**一个焦点事件都收不到**（<c>[焦点框]</c>、<c>[修行页朗读]</c>、
/// <c>[焦点回推]</c> 全无）。剩下的岔路只有两条，得靠这一行日志分开：</para>
/// <list type="number">
/// <item>游戏**问了**导航（这条日志会出现），只是给回来的目标在另一棵（被折叠的 GP）树上
/// → 那是导航图指错树，可以在键盘侧控件上把目标改成同一格的键盘侧控件（不是模拟手柄、不注入按键）；</item>
/// <item>游戏**根本没问**（一条日志都没有）→ 方向键在这一页压根没进到 UI 导航里，
/// 这一页对键盘就只有"鼠标点"这一条路。</item>
/// </list>
///
/// <para>只写日志：不改返回值、不改任何状态、不读控件树。只在焦点控件是这一页的图标类
/// （<c>BI_AbilityIcon*</c>/<c>BI_SkillIcon*</c>）时留痕，连发时 100ms 只留一条。</para>
/// </summary>
static class BUI_ButtonNavProbe
{
    static int _lastTick;
    static string _lastLine = "";

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。找不到方法只写日志、不挂。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(BUI_Button), "OnCustomWidgetNavigation",
                new[] { typeof(EUINavigation) });
            if (target == null)
            {
                A11yLog.Warning("[导航诊断] 找不到 BUI_Button.OnCustomWidgetNavigation，这条诊断未挂（其余照旧）");
                return;
            }
            var post = AccessTools.Method(typeof(BUI_ButtonNavProbe), nameof(Post));
            if (post == null)
            {
                A11yLog.Warning("[导航诊断] 找不到自身 Post，这条诊断未挂");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(post));
            A11yLog.Info("[导航诊断] ✅ 已挂补丁：BUI_Button.OnCustomWidgetNavigation（只写日志，验证完即撤）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[导航诊断] 挂补丁异常（降级为不挂）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>游戏问过"这个方向往哪走"之后：把问的是谁、方向、可不可以输入、给回来的目标记一行。</summary>
    static void Post(BUI_Button __instance, EUINavigation __0, UWidget __result)
    {
        try
        {
            if (__instance == null) return;
            var cn = WkUtils.GetClassName(__instance);
            if (!cn.StartsWith("BI_AbilityIcon", StringComparison.Ordinal)
                && !cn.StartsWith("BI_SkillIcon", StringComparison.Ordinal)) return;

            int now = Environment.TickCount;
            if (unchecked(now - _lastTick) < 100) return;      // 连发时只留一条
            _lastTick = now;

            string to = "无";
            if (__result != null)
            {
                to = WkUtils.GetClassName(__result);
                if (__result is BUI_Button b) to += $"#{SafeGsid(b)}";
            }
            bool canInput = false;
            try { canInput = __instance.IsCanInput(); } catch { }

            var line = $"[导航诊断] {cn}#{SafeGsid(__instance)} 方向={__0} 可输入={canInput} → 目标={to}";
            if (line == _lastLine) return;
            _lastLine = line;
            A11yLog.Info(line);
        }
        catch { }
    }

    static int SafeGsid(BUI_Button btn)
    {
        try { return btn.GetGSID(); } catch { return -1; }
    }
}
