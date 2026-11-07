using WkAccess.A11y;
using WkAccess.BM.UI;
using ResB1;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 加载小贴士探针的钩子（2026-11-07 夜，**只写日志、不出声**）。
///
/// <para><b>① 这一批到底抽了哪几条、什么顺序</b>：挂 <c>LoadingTipsRandomMgr.FetchLoadingTipsV2</c>
/// 的后置，直接读返回值 <c>List&lt;LoadingTipsDesc&gt;</c>（id + 标题，顺序就是注册顺序）。
/// 默认模式下屏幕只放一条，比对"列表第 0 条"与"关屏时 <c>GetLastUseTips</c>"就能知道放的是不是它。</para>
///
/// <para><b>② 注册了几条</b>：挂 <c>BGWGameInstance.RegisterLoadingTipsInfo</c> 的无参前缀只数次数。
/// 第一版挂错了对象（挂到 <c>BGWGameInstanceCS</c> 上，Harmony 报"只能挂 UBGWGameInstance 声明的那个"，
/// 所以一直记 0）；这一版按报错说的挂 <c>b1.UBGWGameInstance</c> 的声明方法。</para>
///
/// <para>参数里那个插件结构体（<c>b1.Plugins.AsyncLoadingScreen.FLoadingTipsInfo</c>）一律不碰，
/// 免得给探针引入对 <c>b1.NativePlugins</c> 的封送依赖。</para>
/// </summary>
internal static class LoadingTipsProbePatch
{
    public static void Apply(Harmony harmony)
    {
        ApplyRegisterCounter(harmony);
        ApplyBatchCatcher(harmony);
    }

    /// <summary>② 数"注册了几条"。</summary>
    static void ApplyRegisterCounter(Harmony harmony)
    {
        try
        {
            // 2026-11-07 实机报错指明：声明在 b1.UBGWGameInstance 上（BGWGameInstanceCS 那个是继承来的，挂不了）
            var type = AccessTools.TypeByName("b1.UBGWGameInstance")
                       ?? AccessTools.TypeByName("b1.BGWGameInstanceCS");
            if (type == null)
            {
                A11yLog.Warning("[贴士探针] 找不到 UBGWGameInstance，注册计数钩子未挂");
                return;
            }
            var target = AccessTools.DeclaredMethod(type, "RegisterLoadingTipsInfo")
                         ?? AccessTools.Method(type, "RegisterLoadingTipsInfo");
            if (target == null)
            {
                A11yLog.Warning($"[贴士探针] 找不到 {type.FullName}.RegisterLoadingTipsInfo，注册计数钩子未挂");
                return;
            }
            var prefix = AccessTools.Method(typeof(LoadingTipsProbePatch), nameof(H_Register));
            if (prefix == null) return;
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            A11yLog.Info($"[贴士探针] ✅ 已挂 {type.Name}.RegisterLoadingTipsInfo（只数条数）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[贴士探针] 挂注册计数钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>① 抓这一批的有序列表。</summary>
    static void ApplyBatchCatcher(Harmony harmony)
    {
        try
        {
            var type = AccessTools.TypeByName("b1.LoadingTipsRandomMgr");
            if (type == null)
            {
                A11yLog.Warning("[贴士探针] 找不到 LoadingTipsRandomMgr，批次钩子未挂");
                return;
            }
            var target = AccessTools.Method(type, "FetchLoadingTipsV2");
            if (target == null)
            {
                A11yLog.Warning("[贴士探针] 找不到 LoadingTipsRandomMgr.FetchLoadingTipsV2，批次钩子未挂");
                return;
            }
            var postfix = AccessTools.Method(typeof(LoadingTipsProbePatch), nameof(H_FetchV2));
            if (postfix == null) return;
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[贴士探针] ✅ 已挂 LoadingTipsRandomMgr.FetchLoadingTipsV2（抓这一批的顺序）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[贴士探针] 挂批次钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void H_Register()
    {
        try { LoadingTipsProbe.NoteRegistered(); }
        catch { /* 探针不许影响游戏 */ }
    }

    static void H_FetchV2(List<LoadingTipsDesc>? __result)
    {
        try { LoadingTipsProbe.NoteBatch(__result, "FetchLoadingTipsV2"); }
        catch { /* 探针不许影响游戏 */ }
    }
}
