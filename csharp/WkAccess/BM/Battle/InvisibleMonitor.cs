using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Battle;

/// <summary>
/// 无限隐身开关（2026-08-16 用户需求：Ctrl+I 切换）。
/// 复刻游戏自带 GM 指令 b.Invisible / b.UnInvisible 的底层状态：
///   BGUSetUnitSimpleState(player, Imperceptible=66, false) + CantBeBaseTarget=38, false
/// 开启后玩家持续隐身（敌人不可感知/不可锁定），直到再次关闭。
/// 用 BGUHasUnitSimpleState 先查后设，保证状态层数恒为 1（避免重复叠加）。
/// 轮询兜底：每 250ms 在游戏线程重设状态（覆盖过场/切场景等状态被清的情况）。
/// </summary>
public static class InvisibleMonitor
{
    static Timer? _pollTimer;
    static bool _started;

    /// <summary>无限隐身开关（KeyBindings Ctrl+I 切换）。默认关闭。</summary>
    public static bool InvisibleEnabled;

    /// <summary>启动轮询兜底定时器（游戏线程重设隐身状态）。</summary>
    public static void TryInit()
    {
        if (_started) return;
        _started = true;
        _pollTimer = new Timer(_ =>
        {
            try
            {
                if (!InvisibleEnabled) return;
                FThreading.RunOnGameThread(PollInvisible);
            }
            catch { }
        }, null, 250, 250);
        A11yLog.Debug("[InvisibleMonitor] ✅ 隐身轮询已启动 (250ms)");
    }

    public static void Stop()
    {
        _started = false;
        try { _pollTimer?.Dispose(); } catch { }
        _pollTimer = null;
        // 关闭时移除隐身状态，防热重载残留
        try
        {
            if (InvisibleEnabled)
                FThreading.RunOnGameThread(RemoveInvisible);
        }
        catch { }
        InvisibleEnabled = false;
    }

    /// <summary>轮询兜底（游戏线程）：开启期间持续确保隐身状态存在。</summary>
    public static void PollInvisible()
    {
        try
        {
            if (!InvisibleEnabled) return;
            if (GameState.IsTutorialMap) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            ApplyInvisible(player);
        }
        catch { }
    }

    /// <summary>应用隐身（先查后设，保证层数恒为 1）。</summary>
    static void ApplyInvisible(AActor player)
    {
        if (!BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.Imperceptible))
            BGUFunctionLibraryCS.BGUSetUnitSimpleState(player, EBGUSimpleState.Imperceptible, false);
        if (!BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.CantBeBaseTarget))
            BGUFunctionLibraryCS.BGUSetUnitSimpleState(player, EBGUSimpleState.CantBeBaseTarget, false);
    }

    /// <summary>移除隐身（先查后删，清干净两层状态）。</summary>
    public static void RemoveInvisible()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.Imperceptible))
                BGUFunctionLibraryCS.BGUSetUnitSimpleState(player, EBGUSimpleState.Imperceptible, true);
            if (BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.CantBeBaseTarget))
                BGUFunctionLibraryCS.BGUSetUnitSimpleState(player, EBGUSimpleState.CantBeBaseTarget, true);
        }
        catch { }
    }
}
