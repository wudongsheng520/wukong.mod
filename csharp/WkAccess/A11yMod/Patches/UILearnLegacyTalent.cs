using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 根器页（<c>UILearnLegacyTalentV2</c>，页 31）的**事件钩子**
/// （2026-10-08 六改：把 200ms 轮询换成游戏自己的回调）。
///
/// <para><b>为什么能这么做（反编译 <c>B1UI_GSE.Script.dll</c> 实锤）</b>：
/// <list type="bullet">
/// <item>挑根器格子＝<c>UILearnLegacyTalentV2.cs:78</c> 的
/// <c>BindValueToCustom(LegacyDataStore.SelectedLegacyItemIdx, OnChangeSelectedLegacyItemIdx)</c>
/// —— 就是旧轮询一直比的那个字段，游戏自己有回调（:116）。</item>
/// <item>参悟模式里"光标落到哪个选项"＝<c>VILegacyTalentDesc.cs:48</c> 的
/// <c>MainButton.OnGSButtonFocused += OnLegacyTalentDescFocused</c>（:74）——
/// **每个选项自己的 GS 聚焦回调**，里面第一句就是
/// <c>GenALegacyDetail.SetCurSelectedDescPos(DataStore.TalentDescPos)</c>（:76），
/// 也就是旧轮询比的 <c>SelectedDescPos</c> 的唯一来源。选项自带序号
/// <c>DSLegacyTalentDesc.TalentDescPos</c> 是 1 基 1/2/3（<c>VILegacyDetail.cs:51</c> 的
/// <c>for (i = 1; i &lt;= 3; i++)</c> 传进去的），跟 <c>SelectedDescPos</c> 同一口径，
/// 所以后置里直接读它，不必等那条动作派发完。</item>
/// </list></para>
///
/// <para><b>为什么不用 <c>VILegacyDetail.CustomWidgetNav</c></b>：那是"方向键要挪到哪一个"
/// 的导航回调（<c>VILegacyDetail.cs:187</c>），它只是算出目标按钮并返回给引擎
/// （:241 <c>return LegacyTalentDescViewList[num - 1].GetBUIButton()</c>），真正把光标放上去的
/// 还是引擎聚焦 → 也就是上面那条 <c>OnLegacyTalentDescFocused</c>。挂聚焦回调一处，
/// 方向键/手柄导航、鼠标悬停、进参悟模式时 <c>VILegacyDetail.FocusEnter</c> 的
/// <c>SetFocusOn()</c>（:252/:259）三条路全覆盖，且不会一条动作响两次。</para>
///
/// <para>两个回调读的还是旧轮询读的那几个字段（<c>SelectedLegacyItemIdx</c> /
/// <c>TalentDescPos</c>），播报内容与判据都不变，只是不再有最长 200ms 的延迟、不再空转。</para>
///
/// <para><b>为什么按名字找页面类型</b>：<c>UILearnLegacyTalentV2</c> 是游戏程序集里的
/// <c>internal</c> 类，编译期拿不到（连 <c>typeof</c> 都写不出来），只能运行期按全名找——
/// 与 <see cref="TalentSpellLayoutBridge"/> 同款三层兜底；找不到只写一条日志、这条补丁不挂，
/// 其余照旧，绝不让它连累 mod 启动。<c>VILegacyTalentDesc</c> 本身是 <c>public</c>，
/// 直接 <c>typeof</c> 用（后置参数也直接用这个类型）。</para>
///
/// <para><b>为什么按名字挂、每条自己 try/catch</b>：同 <see cref="WeaponBuildPatch"/>。</para>
/// </summary>
internal static class LearnLegacyPatch
{
    const string PageTypeName = "B1UI.GSUI.UILearnLegacyTalentV2";

    /// <summary>三条钩子是否都挂上了。</summary>
    public static bool Mounted { get; private set; }

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        var pageType = FindPageType();
        bool ok = true;
        ok &= Hook(harmony, pageType, PageTypeName, "OnUIPageConstructImpl", nameof(H_Construct), "页面构造");
        ok &= Hook(harmony, pageType, PageTypeName, "OnChangeSelectedLegacyItemIdx", nameof(H_RelicSelection), "选中根器格子");
        ok &= Hook(harmony, pageType, PageTypeName, "OnChangeDisplayMode", nameof(H_DisplayMode), "进/出参悟模式");
        ok &= Hook(harmony, typeof(VILegacyTalentDesc), "VILegacyTalentDesc", "OnLegacyTalentDescFocused",
                   nameof(H_OptionFocused), "参悟选项聚焦");
        Mounted = ok;
        A11yLog.Info(ok
            ? "[LearnLegacy] ✅ 事件钩子全挂上：选中格子／参悟模式／参悟选项／构造（本页零定时器，不再轮询）"
            : "[LearnLegacy] ⚠ 有事件钩子没挂上（见上面各行）→ 本页已无轮询兜底，"
              + "对应那部分不会念；把上面几行日志发我补挂点");
    }

    static bool Hook(Harmony harmony, Type? targetType, string typeName, string targetName,
                     string hookName, string label)
    {
        try
        {
            if (targetType == null)
            {
                A11yLog.Warning($"[LearnLegacy] 找不到类型 {typeName}，钩子「{label}」未挂");
                return false;
            }
            var target = AccessTools.Method(targetType, targetName);
            if (target == null)
            {
                A11yLog.Warning($"[LearnLegacy] 找不到 {typeName}.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(LearnLegacyPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[LearnLegacy] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[LearnLegacy] ✅ 已挂：{typeName}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[LearnLegacy] 挂 {typeName}.{targetName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>找那个 internal 的页面类型，三层兜底（任何一层成功即返回）：
    /// ① 借同程序集的公开基类 <see cref="UIRolePage"/> 当把手按全名取
    /// （<c>typeof</c> 会强制把那个程序集加载进来）；② Harmony 的全名查找；
    /// ③ 已加载程序集里按简单名扫一遍。</summary>
    static Type? FindPageType()
    {
        try
        {
            var t = typeof(UIRolePage).Assembly.GetType(PageTypeName, throwOnError: false);
            if (t != null) return t;
        }
        catch { }

        try
        {
            var t = AccessTools.TypeByName(PageTypeName);
            if (t != null) return t;
        }
        catch { }

        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch { continue; }
                foreach (var t in types)
                    if (t != null && t.Name == "UILearnLegacyTalentV2") return t;
            }
        }
        catch { }
        return null;
    }

    // ── 四个 postfix：只做转发，播报逻辑全在 LearnLegacyTalentAnnouncer（保持分层）──

    /// <summary>页面构造完成：复位去重记忆（根器页不播页名，首个格子照旧播）。</summary>
    static void H_Construct(GSUIPage __instance) => LearnLegacyTalentAnnouncer.NotifyPageBuilt();

    /// <summary>挑根器格子（SelectedLegacyItemIdx 变化）。</summary>
    static void H_RelicSelection(GSUIPage __instance)
        => LearnLegacyTalentAnnouncer.NotifyRelicSelectionChanged(__instance);

    /// <summary>进/出参悟模式（进模式时清一次选项去重，紧跟的聚焦回调负责开口）。</summary>
    static void H_DisplayMode(GSUIPage __instance)
        => LearnLegacyTalentAnnouncer.NotifyDisplayModeChanged(__instance);

    /// <summary>参悟选项拿到聚焦（VILegacyTalentDesc 每个选项自己的 GS 聚焦回调）。</summary>
    static void H_OptionFocused(VILegacyTalentDesc __instance)
        => LearnLegacyTalentAnnouncer.NotifyOptionFocused(__instance);
}
