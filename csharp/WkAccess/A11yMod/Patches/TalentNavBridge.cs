using UnrealEngine.SlateCore;   // EUINavigation（游戏自己的 using 也是这个命名空间）
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 修行页方向键桥接（2026-10-03，键盘焦点框实验的第三半）。
///
/// <para><b>它解决的是什么</b>：这一页进得去、读得出来、回车也能用，唯独方向键按了没反应。
/// 当天实机日志（<c>[导航诊断]</c>，那条只写日志的临时探针，已撤）把原因钉死了 —— 方向键**确实进到了游戏的 UI 导航里**
/// （游戏每次都来问），但游戏给回来的落点全在**已经被折叠的手柄那棵树**上
/// （<c>方向=Right → 目标=BI_SkillIcon_GP_Left_C</c>），焦点过去不了，于是"按了跟没按一样"。
/// 根子在 <c>UITalentMain.OnCustomWidgetNav</c>（<c>_decomp-b1ui/B1UI.GSUI/UITalentMain.cs:651</c>）：
/// 两棵树注册的是同一个委托，而委托算目标时**只查 <c>GPItemDic</c></b>。<b>本补丁只改"落点"</b>：
/// 把游戏算出来的手柄侧落点换成同格的键盘侧控件（<c>KBItemDic</c> 同一个键）——
/// 方向怎么算仍然完全由游戏自己的 <c>SpellTypeNavDic</c> 决定。
/// <b>没有模拟手柄、没有注入按键</b>（用户明确否掉了那条路）。</summary>
///
/// <para><b>为什么挂在 <c>BUI_Button.OnCustomWidgetNavigation</c> 上</b>：这是游戏所有
/// "自定义导航"的唯一出口（<c>OnGSCustomWidgetNavigationDelegate</c> 被它调用、它的返回值就是
/// Slate 接下来要聚焦的控件），所以改这里的返回值等于"把这一页的导航图接对"，
/// 而且只在这一页、只在落点确实指错树时才动手（判据全在
/// <see cref="KeyFocusReclaim.TranslateNavTarget"/> 里）。</para>
///
/// <para><b>为什么手工按名字挂、不用 <c>[HarmonyPatch]</c>：</b>与
/// <see cref="KeyFocusReclaimPatch"/> 同理 —— <c>PatchAll()</c> 找不到目标会整块抛异常、
/// 连累整个 mod 起不来。这里找不到方法只写一条日志、这条桥不挂，其余照旧。</para>
///
/// <para><b>日志</b>：改成功 → <c>[导航桥接] … 游戏落点=…（折叠的手柄树）→ 键盘侧 …</c>；
/// 没改 → <c>[导航桥接] …，未改：{原因}</c>（原因就是哪条闸挡的）。连发（100ms 内）只留一条，
/// 但**翻译照做**，被限流的只是日志。开关：「界面显示 → 键盘焦点框」为父、「修行页键盘焦点」为子，
/// 两个都开着才生效。</para>
/// </summary>
static class TalentNavBridge
{
    static int _lastTick;
    static string _lastLine = "";

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(BUI_Button), "OnCustomWidgetNavigation",
                new[] { typeof(EUINavigation) });
            if (target == null)
            {
                A11yLog.Warning("[导航桥接] 找不到 BUI_Button.OnCustomWidgetNavigation，这条桥未挂（其余照旧）");
                return;
            }
            var post = AccessTools.Method(typeof(TalentNavBridge), nameof(Post));
            if (post == null)
            {
                A11yLog.Warning("[导航桥接] 找不到自身 Post，这条桥未挂");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(post));
            A11yLog.Info("[导航桥接] ✅ 已挂补丁：BUI_Button.OnCustomWidgetNavigation"
                         + "（只改修行页方向键的落点，开关关着时空转）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[导航桥接] 挂补丁异常（降级为不挂）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>游戏算完"这个方向往哪走"之后：把落点从折叠的手柄树翻译到键盘树（<c>ref</c> 改返回值）。</summary>
    static void Post(BUI_Button __instance, EUINavigation __0, ref UWidget __result)
    {
        try
        {
            if (__instance == null) return;
            var cn = WkUtils.GetClassName(__instance);
            if (!LooksLikeTalentIcon(cn)) return;

            var target = __result as BUI_Button;
            // 先翻译（这一步不受下面的日志限流影响），再决定要不要写日志。
            var kb = KeyFocusReclaim.TranslateNavTarget(__instance, target, out string why);

            int now = Environment.TickCount;
            bool quiet = unchecked(now - _lastTick) < 100;
            _lastTick = now;
            if (!quiet)
            {
                bool canInput = false;
                try { canInput = __instance.IsCanInput(); } catch { }
                string line = kb != null
                    ? $"[导航桥接] {cn}#{SafeGsid(__instance)} 方向={__0} 可输入={canInput} 游戏落点={Name(target)}"
                      + $"（折叠的手柄树）→ 键盘侧 {Name(kb)}"
                    : $"[导航桥接] {cn}#{SafeGsid(__instance)} 方向={__0} 可输入={canInput} 游戏落点={Name(target)}，未改：{why}";
                if (line != _lastLine) { _lastLine = line; A11yLog.Info(line); }
            }

            if (kb != null) __result = kb;
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[导航桥接] 异常: {ex.Message}");
        }
    }

    /// <summary>只看修行页那两个图标家族（这一页的 GP/KB 双树全是它们），其余页面一次都不进来。</summary>
    static bool LooksLikeTalentIcon(string cn)
        => cn.StartsWith("BI_AbilityIcon", StringComparison.Ordinal)
           || cn.StartsWith("BI_SkillIcon", StringComparison.Ordinal);

    static string Name(BUI_Button? b)
        => b == null ? "无" : $"{WkUtils.GetClassName(b)}#{SafeGsid(b)}";

    static int SafeGsid(BUI_Button btn)
    {
        try { return btn.GetGSID(); } catch { return -1; }
    }
}
