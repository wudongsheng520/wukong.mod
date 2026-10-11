using System.Threading;
using b1.EventDelDefine;   // 2026-10-12：Del_UnitSimpleStateUpdated / Del_Param_APawn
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
///
/// <para><b>2026-10-12（性能改造第 1.4 条）：1 秒表改事件驱动。</b>
/// 替掉什么：原来每秒重挂 66 + 38 两层状态，只为兜住"过场/切场景/变身把状态清掉"。
/// 现在订游戏自己那条"单位状态被摘"的通知，筛 <c>Imperceptible(66) || CantBeBaseTarget(38)</c>
/// 且 <c>IsRemove == true</c> 就补挂——依据与 <see cref="SkillCdMonitor"/> 同一条：
/// 声明 <c>b1\BUS_EventCollectionCS.cs:1623</c>、委托
/// <c>b1.EventDelDefine\Del_UnitSimpleStateUpdated.cs:3</c>、发点 <c>b1\BUS_UnitStateSystem.cs:95</c>、
/// 官方订阅范式 <c>b1\BUS_ForceFightControllerLogicComp.cs:58</c>。
/// <b>游戏自己就是这么置这两层的</b>（b1\BGS_MovieSystem.cs:180-181：
/// <c>BGUSetUnitSimpleState(actor, Imperceptible, false)</c> + <c>CantBeBaseTarget, false</c>），
/// 所以"被清掉"这件事必然伴随一次"被摘"广播，事件能完整替掉每秒重挂。</para>
/// <para><b>坑</b>：我们自己 <c>BGUSetUnitSimpleState</c> 也走同一广播
/// （<c>b1\BGUFunctionLibraryCS.cs:4087</c> → <c>:4091</c> → <c>b1\BUS_UnitStateSystem.cs:30</c> → <c>:95</c>），
/// 所以回调**只对 <c>IsRemove == true</c> 反应**；<see cref="ApplyInvisible"/> 是"先查后设"，
/// 一跳必收敛，两个方向都反应就会自激回写风暴。该事件对该单位所有 SimpleState 都发，必须按 stateID 过滤。</para>
/// <para><b>兜底</b>：1 秒表整支保留，订上事件后回调第一句就早退（<see cref="EventDriven"/> 为真），
/// 只在"事件没订上 / 还没订到当前 pawn"时按老办法重设；<see cref="ResumeAfterSceneChange"/> 原样保留。</para>
/// </summary>
public static class InvisibleMonitor
{
    static Timer? _pollTimer;
    static bool _started;

    /// <summary>无限隐身开关（KeyBindings Ctrl+I 切换）。默认关闭。</summary>
    public static bool InvisibleEnabled;

    // ── 2026-10-12（第 1.4 条）：事件驱动 ──────────────────────────────────────
    static BUS_GSEventCollection? _unitCol;        // 当前已订的单位集子（按 pawn 换；Get 返回的就是它）
    static AActor? _subscribedUnit;
    static Del_UnitSimpleStateUpdated? _onStateUpdated;
    static bool _stateSubscribed;
    static BPS_GSEventCollection? _playerCol;      // 玩家控制器那条集子（换 pawn 通知）
    static Del_Param_APawn? _onControlledPawnChange;
    static bool _pawnChangeSubscribed;
    static bool _eventDriven;                      // 订上状态事件即为真 → 1 秒表早退
    static bool _gotStateEvent;                    // 第一次真收到"隐身层被摘"（实机对账一行 Info）

    /// <summary>本支 1 秒表是否已被游戏事件接管（SceneMonitor 的 2 秒心跳据此给它上闸）。</summary>
    public static bool EventDriven => _eventDriven;

    /// <summary>无限隐身开关设置（设置菜单/快捷键共用入口）：开丢游戏线程重设、关移除隐身。</summary>
    public static void SetInvisible(bool on)
    {
        InvisibleEnabled = on;
        if (on) FThreading.RunOnGameThread(PollInvisible);
        else FThreading.RunOnGameThread(RemoveInvisible);
    }

    /// <summary>启动轮询兜底定时器（游戏线程重设隐身状态）。
    /// 2026-08-27 性能优化（老师方案）：状态被清的时机是过场/切场景，无需 250ms 常驻重设——
    /// 降到 1s 低频兜底；切场景事件（SceneMonitor 回调）即时重设，恢复延迟无感。</summary>
    public static void TryInit()
    {
        if (_started) return;
        _started = true;
        _pollTimer = new Timer(_ =>
        {
            try
            {
                if (!InvisibleEnabled) return;   // 未开启不投递游戏线程（零开销）
                FThreading.RunOnGameThread(PollInvisible);
            }
            catch { }
        }, null, 1000, 1000);
        A11yLog.Debug("[InvisibleMonitor] ✅ 隐身轮询已启动 (1000ms)");
    }

    /// <summary>切场景/传送落地后即时重设隐身状态（SceneMonitor 事件回调调用；
    /// 2026-08-27：状态被清的时机就是切场景，事件驱动替代高频轮询）。</summary>
    public static void ResumeAfterSceneChange()
    {
        if (!InvisibleEnabled) return;
        try { FThreading.RunOnGameThread(PollInvisible); } catch { }
    }

    public static void Stop()
    {
        _started = false;
        try { _pollTimer?.Dispose(); } catch { }
        _pollTimer = null;
        // 2026-10-12：退订"状态被摘"与"换 pawn"两条事件（热重载防重复回写）
        try
        {
            if (_stateSubscribed && _unitCol != null && _onStateUpdated != null)
                _unitCol.Evt_UnitSimpleStateUpdated -= _onStateUpdated;
            if (_pawnChangeSubscribed && _playerCol != null && _onControlledPawnChange != null)
                _playerCol.Evt_BPS_OnControlledPawnChange -= _onControlledPawnChange;
        }
        catch { }
        _unitCol = null;
        _subscribedUnit = null;
        _onStateUpdated = null;
        _stateSubscribed = false;
        _playerCol = null;
        _onControlledPawnChange = null;
        _pawnChangeSubscribed = false;
        _eventDriven = false;
        _gotStateEvent = false;
        // 关闭时移除隐身状态，防热重载残留
        try
        {
            if (InvisibleEnabled)
                FThreading.RunOnGameThread(RemoveInvisible);
        }
        catch { }
        InvisibleEnabled = false;
    }

    /// <summary>轮询兜底（游戏线程）：开启期间持续确保隐身状态存在。
    /// 2026-10-12：先补订事件（换 pawn / 世界刚起来没订上时靠这里），订上了就整支早退。</summary>
    public static void PollInvisible()
    {
        try
        {
            if (!InvisibleEnabled) return;
            if (GameState.IsTutorialMap) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;

            // 事件驱动替换（第 1.4 条）：订阅幂等，换 pawn 时这里也能补上。
            TryInitEvents(player);

            // 订上了就交给事件：隐身层"被摘"的那一刻会当场补挂，不用每秒重查。
            if (_eventDriven && ReferenceEquals(_subscribedUnit, player)) return;

            // 兜底老路径：还没订上（事件集没就绪），照老办法先查后设
            ApplyInvisible(player);
        }
        catch { }
    }

    // ════════════════ 事件订阅（2026-10-12，第 1.4 条）════════════════

    /// <summary>补订两条事件（幂等）：① 单位状态被摘（b1\BUS_UnitStateSystem.cs:95）；
    /// ② 换角色/变身（b1\BGUFuncLibPlayer.cs:43/72）。与 <see cref="SkillCdMonitor"/> 同一套范式。</summary>
    static void TryInitEvents(AActor player)
    {
        SubscribeUnitStates(player);
        SubscribePawnChange();
    }

    /// <summary>① 订当前 pawn 单位集子上的"状态被摘"通知。换 pawn 时按引用比对自动重订。</summary>
    static void SubscribeUnitStates(AActor player)
    {
        if (!InvisibleEnabled) return;
        if (_stateSubscribed && ReferenceEquals(_subscribedUnit, player)) return;

        try
        {
            if (_stateSubscribed && _unitCol != null && _onStateUpdated != null)
                _unitCol.Evt_UnitSimpleStateUpdated -= _onStateUpdated;
        }
        catch { }
        _unitCol = null;
        _onStateUpdated = null;
        _stateSubscribed = false;

        try
        {
            var col = BUS_EventCollectionCS.Get(player);
            if (col == null) return;
            _onStateUpdated = OnUnitSimpleStateUpdated;
            col.Evt_UnitSimpleStateUpdated += _onStateUpdated;   // 只能 +=（官方 Delegate.Combine）
            _unitCol = col;
            _subscribedUnit = player;
            _stateSubscribed = true;
            _eventDriven = true;
            A11yLog.Info("[InvisibleMonitor] ✅ 已订阅 Evt_UnitSimpleStateUpdated（单位级，"
                         + "只认 Imperceptible(66)/CantBeBaseTarget(38) 被摘）");
            // 订上那一刻立刻按老办法跑一次（先查后设，幂等）
            ApplyInvisible(player);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[InvisibleMonitor] 状态通知订阅失败（1 秒表兜底照跑）: {ex.Message}");
        }
    }

    /// <summary>② 订"操控的 pawn 变了"（变身/换角色，隐身要搬到新身上）。</summary>
    static void SubscribePawnChange()
    {
        if (!InvisibleEnabled) return;
        if (_pawnChangeSubscribed) return;
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return;
            var col = BPS_EventCollectionCS.GetLocal(world);
            if (col == null) return;
            _onControlledPawnChange = OnControlledPawnChange;
            col.Evt_BPS_OnControlledPawnChange += _onControlledPawnChange;   // 只能 +=
            _playerCol = col;
            _pawnChangeSubscribed = true;
            A11yLog.Info("[InvisibleMonitor] ✅ 已订阅 Evt_BPS_OnControlledPawnChange（变身/换角色即补挂隐身）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[InvisibleMonitor] 换角色订阅失败（变身仍由 1 秒表兜底）: {ex.Message}");
        }
    }

    /// <summary>状态广播回调（游戏线程，单位级）。<b>只对"被摘"反应</b>（见类注释的坑），
    /// 且只认 66 / 38 两个 stateID。</summary>
    static void OnUnitSimpleStateUpdated(EBGUSimpleState state, bool isRemove)
    {
        try
        {
            if (!InvisibleEnabled || !isRemove) return;
            if (state != EBGUSimpleState.Imperceptible && state != EBGUSimpleState.CantBeBaseTarget) return;
            var unit = _subscribedUnit;
            if (unit == null || unit.IsDestroyed) return;
            if (GameState.IsTutorialMap) return;   // 与老轮询同口径
            if (!_gotStateEvent)
            {
                _gotStateEvent = true;
                A11yLog.Info($"[InvisibleMonitor] 📣 首次收到 Evt_UnitSimpleStateUpdated(IsRemove=true, {state})"
                             + "：隐身层被过场清掉 → 当拍补回");
            }
            ApplyInvisible(unit);   // 先查后设：已经在了就原地返回（不会二次广播）
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[InvisibleMonitor] 状态事件处理异常: {ex.Message}");
        }
    }

    /// <summary>换操控 pawn（变身/换角色）：当拍把订阅搬到新单位的集子上并重设隐身。
    /// 发点 b1\BGUFuncLibPlayer.cs:43/72。</summary>
    static void OnControlledPawnChange(APawn pawn)
    {
        try
        {
            if (!InvisibleEnabled) return;
            var actor = pawn as AActor;
            if (actor == null || actor.IsDestroyed) return;
            if (GameState.IsTutorialMap) return;
            SubscribeUnitStates(actor);
            ApplyInvisible(actor);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[InvisibleMonitor] 换角色处理异常: {ex.Message}");
        }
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
