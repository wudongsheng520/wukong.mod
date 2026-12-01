using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 行旅图（大地图，<c>B1UI.GSUI.UIMap</c>，页 <c>EnPageID.Map</c> = 87）的四个事件钩子
/// （2026-12-02 用户需求：「切换到哪一张地图，这个也要适配一下」）。
///
/// <para><b>为什么挂这四个</b>（反编译 <c>B1UI_GSE.Script.dll</c> 实锤，见 <see cref="MapAtlasAnnouncer"/> 类注释）：
/// <list type="bullet">
/// <item><c>DoUIAsTopingImpl</c>——地图页回到台上（开图那一拍、关掉压在上面的弹窗后回来）；</item>
/// <item><c>OnHideStart</c>——开始隐藏（关图），只用来复位"开着"标志；</item>
/// <item><c>OnChangeMapSpriteIdx</c>——换图幅（<c>W</c>/<c>S</c> 与十字键上下 → <c>OnInputSwitchMapAtlasPre/Next</c>
/// → <c>DSMap.OnSwitchMapSpriteIdx</c>）；</item>
/// <item><c>OnChangeSubActiveTab</c>——换图集（子页签），这一支才是写 <c>TxtNameList</c>（图集名）的地方。</item>
/// </list>
/// 四条都只是转发，攒稿/去重/念什么全在 <see cref="MapAtlasAnnouncer"/>（保持分层，与
/// <see cref="ChapterAwardPatch"/> 同款）。</para>
///
/// <para><b>为什么按名字挂、不用 <c>[HarmonyPatch]</c> 属性走 PatchAll</b>：属性式补丁全在
/// <c>ModMain</c> 那一次 <c>PatchAll()</c> 里一起挂，任何一个目标找不到都会抛出去，连累后面所有补丁。
/// 这里每条自己 try/catch，挂不上只写一行警告、游戏里一切照旧。</para>
/// </summary>
internal static class MapAtlasPatch
{
    const string PageTypeName = "B1UI.GSUI.UIMap";

    /// <summary>挂补丁（<c>ModMain.Init</c> 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        var type = FindPageType();
        if (type == null)
        {
            A11yLog.Warning($"[行旅图] 找不到类型 {PageTypeName}，切图播报整块未挂（游戏里其余照旧）");
            return;
        }

        bool ok = true;
        ok &= Hook(harmony, type, "DoUIAsTopingImpl", nameof(H_Shown), "页面回到台上（开图）");
        ok &= Hook(harmony, type, "OnHideStart", nameof(H_Hidden), "页面开始隐藏（关图）");
        ok &= Hook(harmony, type, "OnChangeMapSpriteIdx", nameof(H_SpriteChanged), "换图幅");
        ok &= Hook(harmony, type, "OnChangeSubActiveTab", nameof(H_SubTabChanged), "换图集（子页签）");

        A11yLog.Info(ok
            ? "[行旅图] ✅ 四个事件钩子全挂上：开图念图名／换图念图名或张数（零轮询）"
            : "[行旅图] ⚠ 有钩子没挂上（见上面各行）：对应那一半不播报，切图本身不受影响");
    }

    static bool Hook(Harmony harmony, Type type, string targetName, string hookName, string label)
    {
        try
        {
            var target = AccessTools.Method(type, targetName);
            if (target == null)
            {
                A11yLog.Warning($"[行旅图] 找不到 {PageTypeName}.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(MapAtlasPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[行旅图] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[行旅图] 挂 {PageTypeName}.{targetName} 异常（钩子「{label}」降级为不挂）: "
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

    // ── 四个 postfix：只做转发 ──────────────────────────────────────

    /// <summary>页面回到台上（开图那一拍）→ 念一句当前图名。</summary>
    static void H_Shown(GSUIPage __instance) => MapAtlasAnnouncer.NotifyShown(__instance);

    /// <summary>页面开始隐藏（关图）→ 只复位标志，不开口。</summary>
    static void H_Hidden(GSUIPage __instance) => MapAtlasAnnouncer.NotifyHidden(__instance);

    /// <summary>换图幅（十字键上下 / <c>W</c> <c>S</c>）→ 攒一拍再看念什么。</summary>
    static void H_SpriteChanged(GSUIPage __instance) => MapAtlasAnnouncer.NotifyMaybeChanged(__instance);

    /// <summary>换图集（子页签，写图集名的那一下）→ 同一支攒稿。</summary>
    static void H_SubTabChanged(GSUIPage __instance) => MapAtlasAnnouncer.NotifyMaybeChanged(__instance);
}
