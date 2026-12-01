using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 行旅图（大地图，<c>B1UI.GSUI.UIMap</c>，页 <c>EnPageID.Map</c> = 87）的事件钩子
/// （2026-12-02 用户需求：「切换到哪一张地图，这个也要适配一下」）。
///
/// <para><b>为什么挂这些</b>（反编译 <c>B1UI_GSE.Script.dll</c> 实锤，见 <see cref="MapAtlasAnnouncer"/> 类注释）：
/// <list type="bullet">
/// <item><c>DoUIAsTopingImpl</c>——地图页回到台上（开图那一拍、关掉压在上面的弹窗后回来）；</item>
/// <item><c>OnHideStart</c>——开始隐藏（关图），只用来复位"开着"标志；</item>
/// <item><c>OnChangeMapSpriteIdx</c>——图幅序号变了（<c>DSMap.SetMapSpriteIdx</c> 写 <c>MapSpriteIdx</c>）；</item>
/// <item><c>OnChangeSubActiveTab</c>——子页签变了，<b>这一支写 <c>TxtNameList</c>（图集名）</b>；</item>
/// <item><c>OnChangeActiveTab</c>——大页签变了（章节页签；它会把子页签刷到第一个）；</item>
/// <item><c>OnChangeWorkingMapSprite</c>——"当前显示的是哪一张图"变了（<c>DSMap.UpdateMapSpriteId</c>
/// 写 <c>WorkingMapSprite</c>，换图幅/换图集都会过它）。</item>
/// </list>
/// 前四条是正式用的，后两条是 2026-12-02 实机首测"切图不播报"之后补的候选事件源
/// （首测只挂到 开图/关图/换图幅/换子页签，用户切图时一条都没响 → 说明真正的信号在别处）。
/// 每条都带一行 <c>[行旅图·诊断]</c> 日志（<see cref="Diag"/>＝true 时），用来一次性看清
/// "按了哪个键 → 哪些回调真的跑 → 值变成什么"，定案后把诊断日志一关即可。</para>
///
/// <para><b>为什么按名字挂、不用 <c>[HarmonyPatch]</c> 属性走 PatchAll</b>：属性式补丁全在
/// <c>ModMain</c> 那一次 <c>PatchAll()</c> 里一起挂，任何一个目标找不到都会抛出去，连累后面所有补丁。
/// 这里每条自己 try/catch，挂不上只写一行警告、游戏里一切照旧。</para>
/// </summary>
internal static class MapAtlasPatch
{
    const string PageTypeName = "B1UI.GSUI.UIMap";

    /// <summary>诊断日志开关：2026-12-02 排查"切图不播报"用，当天定案后关闭（要再查改成 true）。
    /// 故意不用 <c>const</c>：常量会让编译器把下面那些日志语句判成"无法访问的代码"（CS0162）。</summary>
    static readonly bool Diag = false;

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
        ok &= Hook(harmony, type, "OnChangeMapSpriteIdx", nameof(H_MapSpriteIdxChanged), "图幅序号变");
        ok &= Hook(harmony, type, "OnChangeSubActiveTab", nameof(H_SubTabChanged), "子页签变（写图集名）");
        ok &= Hook(harmony, type, "OnChangeActiveTab", nameof(H_ActiveTabChanged), "大页签变");
        ok &= Hook(harmony, type, "OnChangeWorkingMapSprite", nameof(H_WorkingSpriteChanged), "当前图幅变");
        // 下面三条只写诊断（"键到没到页面""页面决定换没换"），不直接念
        ok &= Hook(harmony, type, "OnInputSwitchMapAtlasPre", nameof(H_AtlasPre), "输入：上一张图（诊断）");
        ok &= Hook(harmony, type, "OnInputSwitchMapAtlasNext", nameof(H_AtlasNext), "输入：下一张图（诊断）");
        ok &= Hook(harmony, type, "SwitchMapSprite", nameof(H_SwitchMapSprite), "页面换图动作（诊断）");

        A11yLog.Info(ok
            ? "[行旅图] ✅ 事件钩子全挂上：开图念图名／换图念图名或张数（零轮询）"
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

    // ── postfix：转发给播报器；诊断开关只影响日志 ──────────────────────

    /// <summary>页面回到台上（开图那一拍）→ 念一句当前图名。</summary>
    static void H_Shown(GSUIPage __instance)
    {
        DiagLog("DoUIAsTopingImpl", __instance);
#if !WKA_STABLE
        // 开发工具（2026-12-02「去查名字吧」）：开图这一拍把图集/图幅/区域/页签几张表导出一次，
        // 用来给"同图集下的小地图"配名字（图幅自己没有名字字段，只能从区域表反推）。成功即锁死。
        BM.Diag.MapNamesDumpOnce.TryDump(__instance, "开图");
#endif
        MapAtlasAnnouncer.NotifyShown(__instance);
    }

    /// <summary>页面开始隐藏——<b>注意这不是"关图"</b>：实机日志证明每按一次切图键游戏都会先调它
    /// （切图动画期间把地图藏起来）。所以它只写诊断、不参与任何判断。</summary>
    static void H_Hidden(GSUIPage __instance) => DiagLog("OnHideStart", __instance);

    /// <summary>图幅序号变了（十字键上下 / <c>W</c> <c>S</c>）。</summary>
    static void H_MapSpriteIdxChanged(GSUIPage __instance)
    {
        DiagLog("OnChangeMapSpriteIdx", __instance);
        MapAtlasAnnouncer.NotifyMaybeChanged(__instance);
    }

    /// <summary>子页签变了（写图集名的那一下）。</summary>
    static void H_SubTabChanged(GSUIPage __instance)
    {
        DiagLog("OnChangeSubActiveTab", __instance);
        MapAtlasAnnouncer.NotifyMaybeChanged(__instance);
    }

    /// <summary>大页签（章节页签）变了。</summary>
    static void H_ActiveTabChanged(GSUIPage __instance)
    {
        DiagLog("OnChangeActiveTab", __instance);
        MapAtlasAnnouncer.NotifyMaybeChanged(__instance);
    }

    /// <summary>"当前显示的是哪一张图"变了。</summary>
    static void H_WorkingSpriteChanged(GSUIPage __instance)
    {
        DiagLog("OnChangeWorkingMapSprite", __instance);
        MapAtlasAnnouncer.NotifyMaybeChanged(__instance);
    }

    /// <summary>输入：上一张图（<c>W</c> / 十字键上）——只记诊断。</summary>
    static void H_AtlasPre(GSUIPage __instance) => DiagLog("OnInputSwitchMapAtlasPre", __instance);

    /// <summary>输入：下一张图（<c>S</c> / 十字键下）——只记诊断。</summary>
    static void H_AtlasNext(GSUIPage __instance) => DiagLog("OnInputSwitchMapAtlasNext", __instance);

    /// <summary>页面换图动作（返回是否真换了）——只记诊断。</summary>
    static void H_SwitchMapSprite(GSUIPage __instance, bool __result)
        => DiagLog($"SwitchMapSprite→{__result}", __instance);

    /// <summary>诊断一行：哪个回调跑了 + 此刻读到的名字/序号/张数/解锁 + 页面开着没。</summary>
    static void DiagLog(string tag, GSUIPage page)
    {
        if (!Diag) return;
        MapAtlasAnnouncer.Diag(tag, page);
    }
}
