// 无限隐身（2026-08-16 用户需求）——**2026-12-11 起是「调试版专有」**：
// 正式版 v1.0.0 也不要这个功能（用户原话「隐身这个功能正式版也不需要了」），
// `WKA_STABLE` 下整份文件不编译（玩家版里连类型名、1 秒轮询与两条事件订阅都不存在）。
// 菜单那条（`battle.invisible`）与 `ModMain` / `SceneMonitor` 的调用点各进同一道闸。
#if !WKA_STABLE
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
/// <para><b>⚠ 2026-10-13 补救（用户报"开了隐身、跑图时怪还打我"）</b>：上面那句"兜底"当时只想到了 1 秒表，
/// 却让 <see cref="SetInvisible"/>（开关打开）与 <see cref="ResumeAfterSceneChange"/>（过场/传送落地）
/// 也受了同一句早退的连累——<b>它们转发给 PollInvisible，而 PollInvisible 在事件订上后会整支早退，
/// 于是"打开开关"这一拍根本没挂状态</b>。现在这两拍改走 <see cref="ReapplyNow"/>（无条件重设）。
/// 排查过程与实机日志见 <c>docs\隐身开关失效-排查与修复-20261013.md</c>。</para>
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

    /// <summary>无限隐身开关设置（设置菜单/快捷键共用入口）：开丢游戏线程重设、关移除隐身。
    /// <b>2026-10-13：开这一支改走 <see cref="ReapplyNow"/></b>——原来转发的
    /// <see cref="PollInvisible"/> 在"事件已订上"时会早退，于是"把开关打开"这一拍什么都没干
    /// （详见 <see cref="ReapplyNow"/> 的注释）。</summary>
    public static void SetInvisible(bool on)
    {
        InvisibleEnabled = on;
        if (on) FThreading.RunOnGameThread(() => ReapplyNow("开关开"));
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
    /// 2026-08-27：状态被清的时机就是切场景，事件驱动替代高频轮询）。
    /// <b>2026-10-13：改走 <see cref="ReapplyNow"/></b>——同上，原来转发给会早退的
    /// <see cref="PollInvisible"/>，这四个调用点（PostLoadMapWithWorld / PostSeamlessTravel /
    /// OpenLevelFinished / TeleportFinished）在事件订上之后其实一直是空转。</summary>
    public static void ResumeAfterSceneChange()
    {
        if (!InvisibleEnabled) return;
        try { FThreading.RunOnGameThread(() => ReapplyNow("过场/传送落地")); } catch { }
    }

    /// <summary><b>无条件</b>重设一次隐身层（"开关刚打开"与"过场/传送落地"这两拍走这里）。
    ///
    /// <para><b>为什么非有这一条不可（2026-10-13 修的回归；用户报"我开了隐身，跑图时怪还打我"）</b>：
    /// 第 1.4 条事件驱动改造给 <see cref="PollInvisible"/> 加了一句
    /// <c>if (_eventDriven &amp;&amp; ReferenceEquals(_subscribedUnit, player)) return;</c>，
    /// 而当时 <see cref="SetInvisible"/> 与 <see cref="ResumeAfterSceneChange"/> 都是"转发给 PollInvisible"，
    /// 于是这两拍被那句早退一起吃掉了：<b>菜单里把开关打开，身上一层状态都没挂</b>——
    /// 开关显示"开"、怪照打，而且一声不响（<see cref="ApplyInvisible"/> 不留日志，日志里看不出任何异常）。
    /// 实机日志实锤（2026-10-13 当天一局）：<c>14:21:33 [Settings] battle.invisible = True</c> 之后
    /// 两分半钟没有任何挂层动作（期间 14:21:55 进战斗、怪开始打人），直到 <c>14:24:06</c> 游戏自己
    /// 摘了一次 <c>CantBeBaseTarget</c>（坠落保护那套 set/remove）才被广播"顺带"补上两层。</para>
    ///
    /// <para>早退本身是为了"事件订上后别再每秒重查"，那只该留给 1 秒表；<b>开关与过场这两拍本来就低频，
    /// 而且正是"状态很可能不在"的时刻</b>，没有理由省这一下。1 秒表（<see cref="PollInvisible"/>）
    /// 的早退原样保留——这条强制路径不是新一轮轮询，只在用户动开关 / 过场落地时各跑一次。</para></summary>
    public static void ReapplyNow(string why)
    {
        try
        {
            if (!InvisibleEnabled) return;
            if (GameState.IsTutorialMap) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            TryInitEvents(player);   // 顺带补订（世界刚起来 / 刚换了 pawn）
            bool hadImp = BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.Imperceptible);
            bool hadCbt = BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.CantBeBaseTarget);
            ApplyInvisible(player);
            bool nowImp = BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.Imperceptible);
            bool nowCbt = BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.CantBeBaseTarget);
            if (!hadImp || !hadCbt)
                A11yLog.Info($"[InvisibleMonitor] {why}：补挂隐身层 Imperceptible {Mark(hadImp)}→{Mark(nowImp)}，"
                             + $"CantBeBaseTarget {Mark(hadCbt)}→{Mark(nowCbt)}");
            else
                A11yLog.Debug($"[InvisibleMonitor] {why}：两层都在，无需重挂");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[InvisibleMonitor] 强制重设隐身异常（{why}）: {ex.Message}");
        }
    }

    static string Mark(bool on) => on ? "有" : "无";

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
            // ⚠ 只在这里早退 = 只给 1 秒表省事；"开关打开 / 过场落地"走 ReapplyNow，**不**经过这一句
            // （2026-10-13 修的回归：那两拍原来也走这里，于是被这句一起吃掉）。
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
#endif
