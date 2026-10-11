using WkAccess.A11y;
using WkAccess.BM;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 全局场景状态机"换状态那一刻"钩子（2026-10-12 性能改造 §六·决策 2）。
///
/// <para><b>替掉什么</b>：<c>SceneMonitor</c> 原来在 2 秒后备表里每秒读一次
/// <c>BGW_GameLifeTimeMgr.IsInFSMState(...)</c> / <c>IsInTravelLevel()</c> 来判
/// <c>GameState.Scene</c>——那是全项目唯一决定场景的地方（<c>Evt_PreLoadMap</c> 只写一个 Loading）。
/// 现在改成"游戏自己换状态的那一拍被叫一声"，最迟 2 秒的滞后跟着消失。</para>
///
/// <para><b>为什么挂点选它</b>——反编译实锤（<c>b1\FSMRuntimeInstance_GI_Global.cs</c>），
/// 全局状态机的每一次换状态都必然经过私有方法 <c>FreshActiveState(object, bool)</c>：
/// ① 外部触发 <c>TriggerEvent(...)</c>（:277-288）；② 子图返回 <c>TriggerSubGraphEvent(...)</c>
/// （:440-446，二十来个重载最后都落到这一句）；③ 状态机启动 <c>Start(...)</c>（:218-222）；
/// ④ 条件节点连锁（:246-250 自己递归自己）。四条路都是
/// <c>TriggerEventByString</c>（改 <c>ActiveNode</c>）→ <c>FreshActiveState</c>
/// （:254 建新状态、:255 <c>OnEnter()</c>）⇒ 挂它一个等于挂住全部换状态；
/// 也没有第二条旁路（<c>ForceShutDown</c> :224 只清不建，不需要通知）。</para>
///
/// <para><b>为什么是后置</b>：得等 <c>OnEnter()</c> 跑完再读——"传送/读档"那一档的
/// <c>TravelLevelContext</c> 就是在状态 <c>OnEnter</c> 里建的
/// （<c>FSMState_GI_Global_SubG_GI_Loading_TravelLevel.cs:91</c> 建、<c>:176</c> 清，
/// <c>IsInTravelLevel()</c> 读的就是它），前置读到的还是旧账。</para>
///
/// <para><b>兜底（不许出现"没人判场景"）</b>：钩子没挂上、或者挂上了但一次都没命中过
/// （<c>SceneMonitor._lifeTime</c> 还没就绪那种早命中不算数），那支每秒巡检照旧跑，
/// 日志里会点名；命中过之后才退成每 10 秒一次的对账。挂法照
/// <see cref="GSUIPageConstructPatch"/>：自己 try/catch、按字符串找类型与自身方法，
/// 挂不上只写一行警告，绝不让 mod 起不来。</para>
/// </summary>
internal static class GlobalFsmStatePatch
{
    const string TargetTypeName = "b1.FSMRuntimeInstance_GI_Global";
    const string TargetMethodName = "FreshActiveState";

    /// <summary>钩子挂上了没有（<c>SceneMonitor</c> 用它决定"每秒巡检"要不要继续留着）。</summary>
    public static bool Mounted { get; private set; }

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = FindTargetType();
            if (type == null)
            {
                A11yLog.Warning($"[SceneMonitor] 找不到 {TargetTypeName}，状态机钩子未挂（场景判定继续每秒巡检）");
                return;
            }
            var target = AccessTools.Method(type, TargetMethodName, new[] { typeof(object), typeof(bool) });
            if (target == null)
            {
                A11yLog.Warning($"[SceneMonitor] 找不到 {TargetTypeName}.{TargetMethodName}(object, bool)，"
                                + "状态机钩子未挂（场景判定继续每秒巡检）");
                return;
            }
            var postfix = AccessTools.Method(typeof(GlobalFsmStatePatch), nameof(H_FreshActiveState));
            if (postfix == null)
            {
                A11yLog.Warning("[SceneMonitor] 找不到自身 H_FreshActiveState，状态机钩子未挂（继续每秒巡检）");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            Mounted = true;
            A11yLog.Info($"[SceneMonitor] ✅ 已挂 {TargetTypeName}.{TargetMethodName}"
                         + "（场景判定改成「换状态那一拍」驱动；第一次命中会再留一行，命中之前每秒巡检照旧兜底）");
            // mod 起来时游戏可能已经在某个状态里（那一拍早过去了）→ 立刻自己对一次账
            SceneMonitor.NotifyFsmStateChanged();
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[SceneMonitor] 挂状态机钩子异常（降级为每秒巡检）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>按字符串找目标类型：优先用本 mod 已经在打的同一个程序集（BtlSvr.Main.dll），
    /// 退一步全 AppDomain 按名字找。全程不做编译期类型引用——将来游戏改了这个类，
    /// 最多是钩子挂不上，不会让 mod 加载失败。</summary>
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

    /// <summary>换完状态（新状态已建、<c>OnEnter()</c> 已跑）→ 让 SceneMonitor 当拍重判一次场景。</summary>
    static void H_FreshActiveState() => SceneMonitor.NotifyFsmStateChanged();
}
