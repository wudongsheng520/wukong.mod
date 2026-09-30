using WkAccess.A11y;
using WkAccess.BM.Battle;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 大圣模式常驻（2026-10-01 用户需求）—— **整个功能只打这一个补丁**，
/// 目标是 <c>b1.BUS_QiTianDaShengComp</c> 的私有小方法 <c>IsInHGSLevel()</c>（「我是不是在花果山」）。
/// 开关开着时让它恒回答「是」，于是原版那三条限制同时消失（原理见 <see cref="DaShengMode"/> 类注释
/// 与 <c>docs/大圣模式常驻-实施计划.md</c> 第 2 节）。
///
/// ── 为什么只改这一个方法是安全的 ──
/// 反编译实锤：这个私有方法全类只有自己 6 处调用，**外部没有任何调用点**（`LevelData.CurrentLevelID`
/// 那两处比较也只在这里出现），所以不存在"别的系统也被我们误判成在花果山"的外溢面。
///
/// ── 为什么按名字挂、不用 [HarmonyPatch] ──
/// <c>ModMain.Init</c> 里的 <c>_harmony.PatchAll()</c> 一旦找不到目标方法会**整块抛异常**，
/// 那会连累整个 mod 起不来。这里跟 CloudMoveGate / GuideTipSpeaker 一样手工挂：
/// 找不到类型或方法 → 只写一条日志、什么都不做（开关变成空转，游戏里一切照旧），
/// 绝不出现"半死不活"的中间态。
///
/// ── 出错了怎么办 ──
/// 前缀里任何异常都**放行走原逻辑**（return true），并且只留一条日志（不刷屏）——
/// 宁可这一帧没接管，也绝不崩游戏。
/// </summary>
static class DaShengModeGate
{
    const string TargetTypeName = "b1.BUS_QiTianDaShengComp";
    const string TargetMethodName = "IsInHGSLevel";

    /// <summary>补丁自身出过异常（只记一次，防每帧刷屏）。</summary>
    static volatile bool _errLogged;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = FindTargetType();
            if (type == null)
            {
                A11yLog.Warning($"[大圣模式] 找不到 {TargetTypeName}，补丁未挂（设置里那个开关将是空转）");
                return;
            }
            var target = AccessTools.Method(type, TargetMethodName);
            if (target == null)
            {
                A11yLog.Warning($"[大圣模式] 找不到 {TargetTypeName}.{TargetMethodName}，补丁未挂（开关空转，游戏照旧）");
                return;
            }
            var prefix = AccessTools.Method(typeof(DaShengModeGate), nameof(Prefix));
            if (prefix == null)
            {
                A11yLog.Warning("[大圣模式] 找不到自身 Prefix，补丁未挂");
                return;
            }
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            A11yLog.Info($"[大圣模式] ✅ 已挂补丁：{TargetTypeName}.{TargetMethodName}"
                         + "（开关关着时零影响；开开关后日志里会出现「补丁已命中」）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[大圣模式] 挂补丁异常（降级为开关空转）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>找目标类：优先用本 mod 已经在打的同一个程序集（BtlSvr.Main.dll），退一步全 AppDomain 按名字找。
    /// 全程按字符串找，不做编译期类型引用 —— 将来游戏改了这个类，最多是补丁挂不上，
    /// 不会让 mod 加载失败。</summary>
    static Type? FindTargetType()
    {
        try
        {
            var t = typeof(BPS_PlayerInteractComp).Assembly.GetType(TargetTypeName, throwOnError: false);
            if (t != null) return t;
        }
        catch { }
        try { return AccessTools.TypeByName(TargetTypeName); }
        catch { return null; }
    }

    /// <summary>前置补丁：开关开着 → 回答「在花果山」并跳过原方法；关着 → 原样放行（100% 原版）。</summary>
    static bool Prefix(ref bool __result)
    {
        try
        {
            if (!DaShengMode.Enabled) return true;
            DaShengMode.NotePatchHit();
            __result = true;
            return false;
        }
        catch (Exception ex)
        {
            if (!_errLogged)
            {
                _errLogged = true;
                A11yLog.Warning($"[大圣模式] 补丁异常，放行走原逻辑: {ex.GetType().Name}: {ex.Message}");
            }
            return true;   // 绝不半接管
        }
    }
}
