using WkAccess.A11y;
using WkAccess.A11yMod;
using WkAccess.BM.UI;   // FpsSpeaker（2026-11-28：F1 帧率播报顺便用这一帧的 DeltaTime）

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 挂游戏自己的"每帧泵"（2026-10-12 性能改造 §第 4 批的公共挂点）。
///
/// <para><b>挂点</b>：<c>b1.BGW_EnhancedInputMgrV2.OnTickWithGroup(float DeltaTime, int TickGroup)</c>
/// ——它由 <c>BGWGameInstanceCS.TickAllGameInstComp(DeltaSeconds, 1024)</c>（反编译
/// <c>BGWGameInstanceCS.cs:684</c>）每帧泵一次；本类自己声明 <c>bTickEnabled =&gt; true</c>
/// （<c>:34</c>）、<c>GetTickGroupMask() =&gt; 1024</c>（<c>:260-263</c>）、在 <c>:494-516</c> 入表。
/// 游戏自己的导航系统就是这么写的（<c>BPS_NavigationSystem.cs:83-102</c> 自带 RefreshInterval 节流），
/// 不是我们发明的用法。</para>
///
/// <para><b>为什么是后置</b>：这一拍游戏自己已经把手柄/键盘输入处理完了，我们在它之后
/// 读到的按键状态才是"本帧最终态"；而且后置不改它的返回值（方法本身 void）。</para>
///
/// <para><b>兜底</b>：挂不上（类改名/方法签名变了）只写一行警告，
/// <see cref="GameFrameTick.StartDriver"/> 会因此起一支 33ms 的兜底泵线程，
/// 功能一个不少、只是没省下那支线程——绝不让"钩子挂不上"变成"手柄/声呐全哑"。
/// 挂上了但 10 秒不响同样会自动补起兜底泵（见 <see cref="GameFrameTick"/>）。</para>
///
/// <para><b>挂法照抄</b> <see cref="GlobalFsmStatePatch"/>：按字符串找类型与自身方法、
/// 自己 try/catch、挂不上只降级不抛。</para>
/// </summary>
internal static class GameFrameTickPatch
{
    const string TargetTypeName = "b1.BGW_EnhancedInputMgrV2";
    const string TargetMethodName = "OnTickWithGroup";

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用；必须在 <c>GameFrameTick.StartDriver</c> 之前）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = FindTargetType();
            if (type == null)
            {
                A11yLog.Warning($"[每帧钩子] 找不到 {TargetTypeName}，钩子未挂（将退化为 33ms 兜底泵线程）");
                return;
            }
            var target = AccessTools.Method(type, TargetMethodName, new[] { typeof(float), typeof(int) });
            if (target == null)
            {
                A11yLog.Warning($"[每帧钩子] 找不到 {TargetTypeName}.{TargetMethodName}(float, int)，"
                                + "钩子未挂（将退化为 33ms 兜底泵线程）");
                return;
            }
            var postfix = AccessTools.Method(typeof(GameFrameTickPatch), nameof(H_Frame));
            if (postfix == null)
            {
                A11yLog.Warning("[每帧钩子] 找不到自身 H_Frame，钩子未挂（将退化为 33ms 兜底泵线程）");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            GameFrameTick.HookMounted = true;
            A11yLog.Info($"[每帧钩子] ✅ 已挂 {TargetTypeName}.{TargetMethodName}"
                         + "（游戏每帧泵；手柄/声呐/镜头/导航/方位跟随改由它驱动，不再各自起线程）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[每帧钩子] 挂游戏每帧泵异常（降级为兜底泵线程）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>按字符串找目标类型：优先用本 mod 已经在打的同一个程序集，退一步全 AppDomain 按名字找。
    /// 全程不做编译期类型引用——将来游戏改了这个类，最多是钩子挂不上，不会让 mod 加载失败。</summary>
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

    /// <summary>游戏泵完这一帧 → 把到点的登记项各跑一次（<paramref name="TickGroup"/> 我们不用）。
    /// <para>2026-11-28：<paramref name="DeltaTime"/> 顺手转给 <see cref="FpsSpeaker"/> 记一笔
    /// （F1 报帧率用；以前这个参数是丢掉的。只是一个浮点加法，不新增任何定时器）。</para></summary>
    static void H_Frame(float DeltaTime, int TickGroup)
    {
        GameFrameTick.OnFrame();
        FpsSpeaker.OnFrame(DeltaTime);
    }
}
