using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 加载小贴士探针的钩子（2026-11-07 夜，**只写日志、不出声**）：
/// 挂 <c>BGWGameInstance.RegisterLoadingTipsInfo</c> 的**无参前缀**，每调一次就给
/// <see cref="LoadingTipsProbe"/> 记一笔——一次加载会连着调 N 次（这批贴士一条一次，最多 7 条），
/// 数出来就是"这一批注册了几条"。
///
/// <para>为什么只数不读：参数是插件那边的结构体（<c>b1.Plugins.AsyncLoadingScreen.FLoadingTipsInfo</c>），
/// 在 <c>b1.NativePlugins</c> 里；为了不给探针引入编译期依赖（也免得碰 UStruct 的封送），
/// 前缀干脆不要参数，只记次数。标题那部分关屏时用 <c>GetLastUseTips()</c> 的 id 反查
/// <c>GameDBRuntime.GetLoadingTipsDesc</c> 补齐——id 是整数，稳。</para>
///
/// <para>挂法照 <c>ChapterCardPatch</c>：按全名找类型，挂不上只写一行警告，游戏照旧。</para>
/// </summary>
internal static class LoadingTipsProbePatch
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = AccessTools.TypeByName("b1.BGWGameInstanceCS")
                       ?? AccessTools.TypeByName("b1.UBGWGameInstance");
            if (type == null)
            {
                A11yLog.Warning("[贴士探针] 找不到 BGWGameInstanceCS，注册计数钩子未挂");
                return;
            }
            var target = AccessTools.Method(type, "RegisterLoadingTipsInfo");
            if (target == null)
            {
                A11yLog.Warning($"[贴士探针] 找不到 {type.FullName}.RegisterLoadingTipsInfo，注册计数钩子未挂");
                return;
            }
            var prefix = AccessTools.Method(typeof(LoadingTipsProbePatch), nameof(H_Register));
            if (prefix == null)
            {
                A11yLog.Warning("[贴士探针] 找不到自身 H_Register，注册计数钩子未挂");
                return;
            }
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            A11yLog.Info($"[贴士探针] ✅ 已挂 {type.Name}.RegisterLoadingTipsInfo（只数条数）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[贴士探针] 挂注册计数钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void H_Register()
    {
        try { LoadingTipsProbe.NoteRegistered(); }
        catch { /* 探针不许影响游戏 */ }
    }
}
