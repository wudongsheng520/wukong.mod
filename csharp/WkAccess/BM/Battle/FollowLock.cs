using b1.EventDelDefine;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.BM.Battle;

/// <summary>
/// 跟随锁定怪物（2026-10-27 用户需求；设置菜单 → 战斗辅助，紧跟「战斗追踪」，**默认关**）。
/// 口径与验收的定稿在 <c>docs\跟随锁定怪物-计划-20261027.md</c>，本文件与它一一对应。
///
/// <para><b>做什么（一句话）</b>：游戏锁上谁就跟谁；锁被拿走了提醒一声；它一变回能锁，
/// 立刻替玩家把原生锁定挂回去。</para>
///
/// <para><b>跟谁</b>：**游戏的原生锁定全都算**——玩家按回车锁的、打怪时游戏自动锁的、
/// 被打了游戏锁上攻击者的，一视同仁。只看"<c>GetUnitLockTargetActor(pawn)</c> 现在是不是一只活着的敌人"，
/// 不看 <c>Manual</c>/<c>Auto</c> 标记（游戏自己的「自动镜头锁定」会把自动选中的目标硬写成
/// <c>Manual</c>，靠它分不出谁锁的，反编译 <c>b1\BUS_SmartCastSkillComp.cs:552-556</c>）。
/// 宝箱、门、场景点一律不跟；剧情 CG 期间收到的锁也不跟（<c>CgSpeaker.IsInCg</c>）。</para>
///
/// <para><b>完全不管强行锁定</b>：mod 自己的锁槽（<see cref="NavMenu.ForceLockEnemy"/>，装槽 + 带路导航）
/// 与本功能毫无关系——它不武装本功能、本功能也不碰它。2026-10-27 那条「锁完等 Tab」的闸
/// （<see cref="AutoPath.NoteMonsterForcedLock"/>）只由强行锁定设置，本文件一次都不调它。</para>
///
/// <para><b>全程不轮询</b>（用户 2026-10-27 的硬约束，<see cref="AttackAlertMonitor"/> 那类
/// "每 N 毫秒问一次"在这里一个都没有）：回锁只有两处触发——
/// ① <b>目标自己的状态层变化</b>（<c>Evt_UnitSimpleStateUpdated</c>，增/删都算，单位级事件，
///    发点 <c>b1\BUS_UnitStateSystem.cs:95</c>）；
/// ② <b>玩家自己的动作</b>（重新扫到它 <see cref="OnScanned"/>、按回车走既有那一支）。
/// 锁上/丢锁也全是事件：<c>Evt_CameraLockTarget</c>（任何来源的锁都发）与清锁那三条
/// （<c>Evt_CameraLockCleared</c> / <c>Evt_Camera_ClearCamLock</c> / <c>Evt_ClearTargetInfo</c>，
/// 游戏每帧自查锁 <c>TickCanClearCameraLock</c> 的六条路全走同一个出口
/// <c>b1\BUS_PlayerInputActionComp.cs:1992-1997</c>）。</para>
///
/// <para><b>模组一个字都不写镜头</b>：原生锁定成功 = <b>游戏自己</b>按 <c>CamLockTurnSpeed</c>
/// 把角色和镜头带过去（原版行为，<c>b1\BUS_PlayerInputActionComp.cs:2011-2018</c>）；
/// 本文件不碰 <c>AddYawInput/AddPitchInput</c>，也不进 <see cref="CameraTurnKeys"/> 那支泵。</para>
///
/// <para><b>为什么绝不盲调锁定接口</b>：<c>BGUInputCameraLockTarget</c> 内部"选不到目标"时会顺手发
/// 清锁（<c>b1\BGUFuncLibInput.cs:302-305</c>）——盲调一次就把玩家现有的锁洗掉。所以动手前必须先跑
/// 纯查询 <c>SelectCameraLockTarget</c>（同文件 <c>:262-279</c>，无任何副作用），它选中了我们
/// 才真锁。它自己就把游戏的几道硬闸全过了一遍：死者、非敌人、<c>CantBeLock</c>、超过
/// <c>CameraLockDist+CameraLockDistTolerance</c>、锁定 socket 被禁、**必须投影在视口里**、视线不被墙挡。</para>
///
/// <para><b>丢锁怎么分辨（<see cref="OnLockCleared"/>）</b>：清锁通知在"本来就没锁"时也会发
/// （<c>Evt_ClearCameraLock</c> 是请求，处理函数不管有没有锁都发那三条）——所以只能当敲门砖，
/// 真值一律现读。现读为 <c>null</c> 还是"能锁"，就是玩家自己解的；现读为 <c>null</c> 且它
/// 死了则静默收工；其余（太远/看不见/挂状态）才念一句「锁定丢失」并继续等它变回来。</para>
///
/// <para><b>这扇门敲得有多勤（2026-10-27 晚 按用户提问收紧）</b>：那三条在"手上没锁东西 +
/// 玩家没在攻击"时<b>每帧</b>都发（<c>b1\BUS_PlayerInputActionComp.cs:385-388</c> → <c>:1992-1997</c>），
/// 跟本功能开不开、跟模组在不在都没关系（原版就这么清自己的锁定标记）。所以两道闸：
/// ① 同一帧的三条只处理头一条（<c>_lastClearedMs</c>，它们由同一个函数一次全调）；
/// ② 「锁定丢失」念过之后（<c>_lostNoticed</c>）<b>不再重算原因</b>，直接等目标自己的状态事件
/// ——否则等锁回来的那几秒里每帧都要重跑一遍那六条判据，结论永远是"还没变"。</para>
///
/// <para><b>几何类丢锁不自动回锁</b>（明确接受的代价）：走远、背对、隔墙这三类"不能锁"游戏
/// 一个通知都不发，没有可等的事件；本功能不为此起定时器，交给玩家重扫（<see cref="OnScanned"/>）
/// 或按回车。</para>
///
/// <para><b>播报只有两句</b>（用户 2026-10-27 定稿）：「锁定丢失」/「锁定成功」，
/// 都走排队式（<c>interrupt: false</c>，绝不掐掉攻击预警），同一只 3 秒内最多一次。
/// 其余一切细节只进日志（前缀 <c>[跟随锁定]</c>，原因用固定词便于 grep）。</para>
/// </summary>
public static class FollowLock
{
    // ── 开关 ──
    /// <summary>总开关（设置菜单／WkConfig.json 共用，**默认开**）。
    /// 关着 = 本功能不存在：不订阅、不播报、不回锁、零开销，游戏怎么锁还怎么锁。
    /// <para>2026-12-13（v1.5.0）从"默认关"改成"默认开"（用户口径：默认设置要和他自己现在用的
    /// 那套一样，他存档里这条是 <c>true</c>）。启动时字段直接为真，事件订阅照样由
    /// <see cref="OnSceneReady"/>（进图那一拍）挂上 —— <see cref="SetEnabled"/>(true) 走的也是同一条 Activate。</para></summary>
    public static bool Enabled = true;

    // ── 跟着谁 ──
    static AActor? _target;          // 跟着的那只（活着的敌人）
    static string _targetName = "";

    // ── 目标单位的状态层订阅（per-unit，照 AttackAlertMonitor 的订阅簿）──
    static BUS_GSEventCollection? _targetCol;
    static Del_UnitSimpleStateUpdated? _onTargetState;

    // ── 玩家侧（自己 pawn 的事件集）：锁上 + 三条清锁 ──
    static BUS_GSEventCollection? _playerCol;
    static AActor? _subscribedPawn;   // 现在订的是哪个 pawn 的集子（换图四个钩子重复调 = 空操作）
    static Del_CameraLockTarget? _onLockTarget;
    // Del_Void 在 b1.EventDelDefine 与 B1UI.GSUI 各有一份（全局 using 都引了），这里写全名免得 CS0104
    static b1.EventDelDefine.Del_Void? _onLockCleared;

    // ── 换 pawn（变身/换角色/死亡复活）：订阅要搬到新身上 ──
    static BPS_GSEventCollection? _pawnEvents;
    static Del_Param_APawn? _onPawnChanged;

    // ── 账（几样都只是"别重复开口 / 别刷屏"的闸，没有一条会自己跑起来）──
    const int PROBE_GAP_MS = 1000;        // "没问出来"那条日志一秒最多一行（不是定时器，也不影响真锁）
    const int SPEECH_GAP_MS = 3000;       // 同一只两句播报各自 3 秒限流（转阶段会一秒内反复丢/回）
    // 回锁被游戏拒之后怎么办（2026-10-27 晚 用户定：不改"20 秒死等"）：**不封死机会**，
    // 怪下次一有动静（状态变化/被你扫到）就再试一次；只挡"同一波状态连发"里的重复，1 秒。
    const int RETRY_GAP_MS = 1000;
    // 我们自己回锁被拒之后这 2 秒里，游戏会每帧喊"锁没了"（它没锁着东西就报没锁，见
    // BUS_PlayerInputActionComp.TickCanClearCameraLock 的 else 分支）。那一串绝不能当成
    // "玩家自己解的"——否则刚失败就把目标扔了，等于一次都没机会再试。
    const int FAIL_GRACE_MS = 2000;
    static long _lastMissMs;      // "问不出来"那条日志的节流（只节流日志，不节流查询）
    static long _lastLostMs;
    static long _lastOkMs;
    static long _retryGateMs;     // 这一时刻之前不再试（回锁被拒后 1 秒，只挡连发）
    static AActor? _lastFailTarget;   // 最近一次回锁被拒的是哪只
    static long _failGraceUntilMs;    // 上面那个"别误判成玩家解的"窗口的截止时刻
    static int _failStreak;           // 同一只连续被拒几次（第 2 次起只写 Debug，防刷屏）
    static bool _attempting;              // 自己触发的通知要挡住，否则递归
    static bool _lostNoticed;             // 这一轮丢锁已经记过账（三条清锁事件会连着来三次，只记一次）
    static bool _gotTargetStateEvent;     // 第一次真收到"目标状态层变化"（实机对账一行 Info，见 OnTargetState）
    // 同一帧三条清锁事件合并（2026-10-27 晚 用户问"等锁回来的时候是不是在空转"）：游戏在
    // "手上没锁东西 + 玩家没在攻击"时**每帧**都发那三条（b1\BUS_PlayerInputActionComp.cs:385-388
    // → :1992-1997），三条由同一个函数一次全调，所以同一毫秒内只处理头一条。
    static long _lastClearedMs = -1;
    static readonly long _qpcPerMs = Math.Max(1, System.Diagnostics.Stopwatch.Frequency / 1000);

    // ════════════════ 生命周期 ════════════════

    /// <summary>开关入口（设置菜单／启动贴 WkConfig.json 共用）。
    /// 打开：立刻订事件并现读一次当前的锁（正锁着一只活敌人就开始跟）；
    /// 关掉：立刻松手、退订，**不动游戏当前的锁**。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        try
        {
            if (on) FThreading.RunOnGameThread(() => Activate("开关打开"));
            else FThreading.RunOnGameThread(Deactivate);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 开关处理异常: {ex.Message}");
        }
    }

    /// <summary>进图/换图/传送落地后调一次（<c>SceneMonitor</c> 那几个 Post 钩子）：
    /// 事件集和 pawn 都换了对象，订阅要重挂。关着的时候第一句就返回（零开销）。</summary>
    public static void OnSceneReady()
    {
        if (!Enabled) return;
        Activate("进图");
    }

    /// <summary>换图前（<c>SceneMonitor.OnEvtPreLoadMap</c>）把旧图的一切扔掉：
    /// 旧 pawn/旧单位的订阅、跟着的那只。**不动开关**，也不改 WkConfig 里的值。</summary>
    public static void Reset()
    {
        try
        {
            UnsubscribeTarget();
            UnsubscribePlayer();
            UnsubscribePawnChange();
            ClearTarget();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 复位异常: {ex.Message}");
        }
    }

    /// <summary>热重载/卸载（<c>ModMain.DeInit</c>）：退订全部、清跟，开关归假
    /// （新实例照 WkConfig.json 把用户设的值贴回来）。不退的话旧程序集会被游戏继续回调。</summary>
    public static void Stop()
    {
        Enabled = false;
        Deactivate();
    }

    /// <summary>订事件 + 现读一次现有的锁。幂等（三处调用：开关打开、进图、换 pawn）。
    /// 拿不到 pawn（世界还没起来）就停在这儿，等进图那拍或换 pawn 通知再来一次——
    /// <b>不会为此起任何定时器。</b></summary>
    static void Activate(string why)
    {
        try
        {
            if (!Enabled) return;

            // 换 pawn 通知挂在世界级的玩家事件集上，比 pawn 本身先就绪，所以先订它
            SubscribePawnChange();

            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed)
            {
                A11yLog.Debug($"[跟随锁定] {why}：玩家角色还没就绪，等它就绪那拍再订");
                return;
            }

            SubscribePlayer(pawn);   // 同一个 pawn 重复调用是空操作（换图四个钩子会各来一次）

            // 开关打开 / 换图 / 换角色这一拍：**现读一次**（就这一次，不是轮询）
            var cur = LockedActor(pawn);
            if (cur == null)
            {
                A11yLog.Info($"[跟随锁定] {why}：现在没锁着谁，等游戏锁上");
                return;
            }
            if (!IsFollowable(cur))
            {
                A11yLog.Info($"[跟随锁定] {why}：锁着的是 {ActorName(cur)}（不是活着的敌人），不跟");
                return;
            }
            Follow(cur, $"{why}，现读已有锁");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 启用异常（{why}）: {ex.Message}");
        }
    }

    /// <summary>关掉：退订全部、清跟，静默。游戏当前的锁一个字都不动。</summary>
    static void Deactivate()
    {
        try
        {
            bool wasLive = _playerCol != null || _pawnEvents != null || _target != null;
            UnsubscribeTarget();
            UnsubscribePlayer();
            UnsubscribePawnChange();
            ClearTarget();
            // 冷启动贴配置时也会走到这里（默认关），那时什么都没订过 → 别留一行"已关闭"误导排查
            if (wasLive) A11yLog.Info("[跟随锁定] 已关闭：退订全部、不再跟（游戏当前的锁不动）");
            else A11yLog.Debug("[跟随锁定] 关闭：本来就没订过任何事件");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 关闭异常: {ex.Message}");
        }
    }

    // ════════════════ 订阅 ════════════════

    /// <summary>订玩家自己的那四条：锁上（<c>Evt_CameraLockTarget</c>）与清锁三条。
    /// 三条清锁共用一个回调——它们本来就是同一个出口（<c>OnClearCameraLock</c>）连着发的，
    /// 多挂两条只是防别的模块只发其中一条。
    /// <para>幂等：同一个 pawn 已订过就什么都不做（换图那四个钩子会各调一次 Activate，
    /// 不挡的话每次传送都会白退订重订四遍、刷四行日志）；换了 pawn 才真的搬订阅。</para></summary>
    static void SubscribePlayer(AActor pawn)
    {
        if (_playerCol != null && ReferenceEquals(_subscribedPawn, pawn)) return;
        UnsubscribePlayer();
        try
        {
            var col = BUS_EventCollectionCS.Get(pawn);
            if (col == null)
            {
                A11yLog.Warning("[跟随锁定] 拿不到玩家的事件集（进图那拍再订）");
                return;
            }
            _playerCol = col;   // 先记下：下面半途失败也能退干净
            _onLockTarget = OnLockTarget;
            _onLockCleared = OnLockCleared;
            col.Evt_CameraLockTarget += _onLockTarget;      // 只能 +=（官方用 Delegate.Combine）
            col.Evt_CameraLockCleared += _onLockCleared;
            col.Evt_Camera_ClearCamLock += _onLockCleared;
            col.Evt_ClearTargetInfo += _onLockCleared;
            _subscribedPawn = pawn;
            A11yLog.Info("[跟随锁定] ✅ 已订阅玩家的锁定事件（锁上 + 三条清锁）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 订阅锁定事件失败: {ex.Message}");
            UnsubscribePlayer();
        }
    }

    static void UnsubscribePlayer()
    {
        try
        {
            if (_playerCol != null)
            {
                if (_onLockTarget != null) _playerCol.Evt_CameraLockTarget -= _onLockTarget;
                if (_onLockCleared != null)
                {
                    _playerCol.Evt_CameraLockCleared -= _onLockCleared;
                    _playerCol.Evt_Camera_ClearCamLock -= _onLockCleared;
                    _playerCol.Evt_ClearTargetInfo -= _onLockCleared;
                }
            }
        }
        catch { }
        _playerCol = null;
        _subscribedPawn = null;
        _onLockTarget = null;
        _onLockCleared = null;
    }

    /// <summary>订"操控的 pawn 变了"（变身/换角色）：订阅搬到新身上并重读一次锁。
    /// 发点 <c>b1\BGUFuncLibPlayer.cs:43/72</c>，与 <see cref="InvisibleMonitor"/> 同一套范式。</summary>
    static void SubscribePawnChange()
    {
        if (_pawnEvents != null) return;
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return;
            var col = BPS_EventCollectionCS.GetLocal(world);
            if (col == null) return;
            _onPawnChanged = OnPawnChanged;
            col.Evt_BPS_OnControlledPawnChange += _onPawnChanged;   // 只能 +=
            _pawnEvents = col;
            A11yLog.Debug("[跟随锁定] ✅ 已订阅 Evt_BPS_OnControlledPawnChange（变身/换角色即重订）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 换角色订阅失败: {ex.Message}");
        }
    }

    static void UnsubscribePawnChange()
    {
        try
        {
            if (_pawnEvents != null && _onPawnChanged != null)
                _pawnEvents.Evt_BPS_OnControlledPawnChange -= _onPawnChanged;
        }
        catch { }
        _pawnEvents = null;
        _onPawnChanged = null;
    }

    /// <summary>订<b>目标单位</b>的状态层变化（就为等"它又能锁了"这一件事）。
    /// 单位级事件集，与 <see cref="AttackAlertMonitor"/> 的 per-unit 订阅同一个取法。</summary>
    static void SubscribeTarget(AActor target)
    {
        try
        {
            var col = BUS_EventCollectionCS.Get(target);
            if (col == null)
            {
                A11yLog.Warning($"[跟随锁定] {_targetName} 没有事件集（它变回能锁时不会有人叫我们）");
                return;
            }
            _onTargetState = OnTargetState;
            col.Evt_UnitSimpleStateUpdated += _onTargetState;   // 只能 +=
            _targetCol = col;
            A11yLog.Debug($"[跟随锁定] 📡 订阅目标状态层: {_targetName}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 订阅目标状态失败: {ex.Message}");
        }
    }

    static void UnsubscribeTarget()
    {
        try
        {
            if (_targetCol != null && _onTargetState != null)
                _targetCol.Evt_UnitSimpleStateUpdated -= _onTargetState;
        }
        catch { }
        _targetCol = null;
        _onTargetState = null;
    }

    // ════════════════ 事件回调（游戏线程） ════════════════

    /// <summary>游戏锁上了某个目标（任何来源：玩家回车、自动镜头锁定、被打反击锁、演出强制锁）。
    /// 载荷带 <c>LockTargetActor</c>。是活着的敌人就跟；不是（宝箱/门/场景点/空）就说明
    /// 游戏换到别的东西上了 → 静默松开原来那只。</summary>
    static void OnLockTarget(UnitLockTargetInfo info)
    {
        try
        {
            if (!Enabled || _attempting) return;   // 自己刚锁的那一下由 ProbeAndRelock 自己核对
            if (info == null) return;
            if (!GameState.IsInGame) return;

            AActor? actor = null;
            try { actor = info.LockTargetActor; } catch { }
            if (CgSpeaker.IsInCg)
            {
                // 过场里的锁不是"玩家要跟的那只"：不跟；万一游戏在过场里换了锁，
                // 原来那只也一并松开（否则过场之后它会自己锁回去，人已经不想跟了）
                if (_target != null && !ReferenceEquals(actor, _target))
                    StandDown("剧情 CG 里游戏换了锁 → 收工");
                else
                    A11yLog.Debug("[跟随锁定] 剧情 CG 里的锁：不跟");
                return;
            }

            if (actor == null || !IsFollowable(actor))
            {
                if (_target != null)
                {
                    string what = actor == null ? "空目标" : ActorName(actor);
                    A11yLog.Info($"[跟随锁定] 游戏锁到了别的东西上（{what}）→ 松开 {_targetName}");
                    UnsubscribeTarget();
                    ClearTarget();
                }
                return;
            }
            if (ReferenceEquals(actor, _target))
            {
                _lostNoticed = false;   // 游戏又把它锁回来了（玩家重按回车等）→ 下次真丢还要能再念
                return;
            }
            Follow(actor, "游戏原生锁定");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 锁上事件处理异常: {ex.Message}");
        }
    }

    /// <summary>清锁（三个事件共用一个回调）。敲门砖而已：真值一律现读。
    /// 三种去向：没丢（什么都不做）／换了目标（静默跟过去）／锁真没了（分辨玩家自己解
    /// 还是被游戏拿走，再决定念不念「锁定丢失」）。</summary>
    static void OnLockCleared()
    {
        try
        {
            if (!Enabled || _attempting) return;
            if (_target == null) return;

            // 三条清锁事件是游戏同一个函数一次全调的（OnClearCameraLock），同一帧里连着来三次。
            // 同一个毫秒内只处理头一条：结论一定一样，后两条纯重复查询（用户 2026-10-27 点名要合并）。
            long tickMs = System.Diagnostics.Stopwatch.GetTimestamp() / _qpcPerMs;
            if (tickMs == _lastClearedMs) return;
            _lastClearedMs = tickMs;

            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed) { StandDown("玩家角色没了"); return; }

            var now = LockedActor(pawn);
            if (ReferenceEquals(now, _target)) { _lostNoticed = false; return; }   // 其实没丢（清锁通知在不锁时也会发）

            if (CgSpeaker.IsInCg)
            {
                // 过场里锁被拿走是演出流程：**不念**，但也别留一个"过场之后还会自己锁回去"的幽灵目标
                StandDown("剧情 CG 里锁没了 → 收工");
                return;
            }

            if (now != null)
            {
                // 游戏换目标了（最常见：目标死了游戏自己挑了一个，受设置 AutoLockNewTarget 影响）
                if (IsFollowable(now))
                {
                    Follow(now, "游戏换了目标");
                }
                else
                {
                    A11yLog.Info($"[跟随锁定] 游戏换到 {ActorName(now)}（不是活着的敌人）→ 松开 {_targetName}");
                    UnsubscribeTarget();
                    ClearTarget();
                }
                return;
            }

            // 现读为 null：锁真的没了
            var t = _target;
            if (t == null) return;
            if (t.IsDestroyed) { StandDown("目标已销毁"); return; }

            // 我们自己的回锁刚被拒的那 2 秒里，游戏会每帧喊"锁没了"（它没锁着东西就报没锁）。
            // 那一串**不能**当成"玩家自己解的"——否则刚失败就把目标扔了，等于一次都没机会再试。
            if (ReferenceEquals(t, _lastFailTarget) && Environment.TickCount < _failGraceUntilMs)
            {
                A11yLog.Debug("[跟随锁定] 这串「锁没了」是自己回锁被拒留下的，不当成玩家解的（继续等它下次动静）");
                return;
            }

            // 已经记过账、正在等它回来（「锁定丢失」那声已经念过）：这一帧这声"没锁"就别再查一遍户口了。
            // 游戏在"手上没锁东西 + 玩家没在攻击"时**每帧**都发这三条清锁事件，等锁期间每一声都会把
            // ReasonOf 那六条判据重算一遍、结论永远是"还没变"，纯白算（用户 2026-10-27 问"等的时候是不是在空转"）。
            // 该干活的两条路都不经过这里：① 目标死 → 它自己的状态事件 → OnTargetState → ProbeAndRelock
            // → StandDown；② 玩家自己解 → 需要有锁，有锁时上面 `now == _target` 就已经返回了。
            // 只留最便宜的那次属性读，挡掉"目标被销毁了还留着幽灵引用"。
            if (_lostNoticed)
            {
                if (t.IsDestroyed) StandDown("目标已销毁");
                return;
            }

            string why = ReasonOf(pawn, t, out bool selfReleased);
            if (selfReleased)
            {
                // 玩家自己解的（再按一次回车 / 长按下键 / Alt+回车全解）：闭嘴收工，开关不变
                StandDown("玩家自己解的 → 收工");
                return;
            }
            if (why == "目标已死")
            {
                // 死了有「已击败 XXX」那条播报管，这里再念一句「锁定丢失」只是噪音（计划 §3.5）
                StandDown("目标已死 → 收工");
                return;
            }

            if (!_lostNoticed)
            {
                _lostNoticed = true;   // 三条清锁事件连着来三次，这一轮只记一行、只念一句
                A11yLog.Info($"[跟随锁定] 丢失 {_targetName}｜原因={why}（等它变回来）");
                SpeakLost();
            }   // 继续跟：等它的状态层变化把我叫醒
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 清锁事件处理异常: {ex.Message}");
        }
    }

    /// <summary>目标的任意状态层变化（增/删都算）→ 现读一次"现在能锁吗"，能就替玩家挂回去。
    /// 这里**不做时间节流**（为什么见 <see cref="ProbeAndRelock"/> 的注释）：一层状态变化常连带几层，
    /// 但"问"这一步是纯查询、无副作用，也天然收敛——问不出来只写一行限流日志，问出来就锁、
    /// 锁上了下一次事件第一句就早退。</summary>
    static void OnTargetState(EBGUSimpleState state, bool isRemove)
    {
        try
        {
            if (!Enabled || _target == null) return;
            if (!GameState.IsInGame) return;
            if (!_gotTargetStateEvent)
            {
                // 实机对账用：这一行出现 = "自动回锁"的触发器真的通了（整支功能最要紧的那根线）。
                // 一直没有它，说明这只怪的状态层变化没有发到单位集子上——那就要改订阅口径，别再猜。
                _gotTargetStateEvent = true;
                A11yLog.Info($"[跟随锁定] 📣 首次收到目标状态层事件（{state}{(isRemove ? " 摘下" : " 挂上")}）"
                             + "：自动回锁就靠它");
            }
            A11yLog.Debug($"[跟随锁定] 状态变化 {state}{(isRemove ? " 摘下" : " 挂上")} → 现读一次能不能锁");
            ProbeAndRelock($"状态 {state}{(isRemove ? " 摘下" : " 挂上")}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 目标状态处理异常: {ex.Message}");
        }
    }

    /// <summary>玩家又扫到了跟着的那只（<c>EnvironmentScanner.NextEnemyTarget</c> 播报后调的）：
    /// 给几何类丢锁留一条"人到跟前了"的手动出路（本功能不为它轮询）。
    /// 扫到的不是跟着的那只 → 什么都不做。</summary>
    public static void OnScanned(AActor? actor)
    {
        try
        {
            if (!Enabled || _target == null || actor == null) return;
            if (!ReferenceEquals(actor, _target)) return;
            ProbeAndRelock("玩家又扫到它");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 扫描回锁异常: {ex.Message}");
        }
    }

    /// <summary>变身/换角色：旧 pawn 的订阅作废，重订新的并重读一次锁。</summary>
    static void OnPawnChanged(APawn pawn)
    {
        try
        {
            if (!Enabled) return;
            var actor = pawn as AActor;
            if (actor == null || actor.IsDestroyed) return;
            UnsubscribeTarget();
            ClearTarget();
            UnsubscribePlayer();
            SubscribePlayer(actor);
            var cur = LockedActor(actor);
            if (cur != null && IsFollowable(cur)) Follow(cur, "换角色后现读已有锁");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[跟随锁定] 换角色处理异常: {ex.Message}");
        }
    }

    // ════════════════ 回锁 ════════════════

    /// <summary>试一次回锁。**先纯查询、再真锁**（盲调会把玩家现有的锁洗掉，见类注释）。
    ///
    /// <para><b>为什么"问"这一步不节流、"锁"这一步也不需要定时器</b>：每次触发都现读一次
    /// （<c>SelectCameraLockTarget</c> 是纯查询，无任何副作用，一轮就一次球体重叠 + 投影 + 视线），
    /// 它说"能锁"才动手；真锁上了下一次事件第一句就早退（<c>LockedActor == _target</c>）。
    /// 节流的只有**日志**（问不出来那条一秒最多记一行），免得转阶段时刷屏。
    /// （2026-10-27 实现时改过一次：原计划是"同一只 1 秒内最多问一次"，实测风险是
    /// 状态连发时最后那个"解除"事件正好落在节流窗口里 → 没人再来叫醒，功能就这么哑掉。
    /// 问一次很便宜，可靠性优先。）</para>
    ///
    /// <para><b>被游戏拒了怎么办</b>（2026-10-27 晚 实机日志暴露后按用户口径改）：
    /// 原来是"20 秒内不再试这一只"——那等于**错过就白等**，而实机那次被拒的原因极可能只是
    /// "你正在挥棍"（游戏锁定入口第一句就是它的战斗输入闸）。现在改成**不封死机会**：
    /// 只挡同一波状态连发里的重复（<see cref="RETRY_GAP_MS"/> = 1 秒），怪下次一有动静就再试；
    /// 连续被拒的日志从第二条起降成 Debug，免得刷屏。
    /// 配套还必须有 <see cref="FAIL_GRACE_MS"/> 那 2 秒：被拒之后游戏会每帧喊"锁没了"，
    /// 那一串要是被读成"玩家自己解的"，刚失败就把目标扔了 —— 见 <see cref="OnLockCleared"/>。</para></summary>
    static void ProbeAndRelock(string trigger)
    {
        var target = _target;
        if (_attempting || !Enabled || target == null) return;
        var pawn = WkUtils.GetControlledPawn();
        if (pawn == null || pawn.IsDestroyed) return;
        if (ReferenceEquals(LockedActor(pawn), target))
        {
            _lostNoticed = false;   // 已经锁着它（自己回来了/玩家又锁上了）：下一轮丢了要能再念
            _failStreak = 0;
            return;
        }

        var now = Environment.TickCount;
        if (now < _retryGateMs) return;   // 刚被拒过：同一秒里的状态连发别再试（1 秒后照常放行）
        if (!GuardsOk(out string blocked))
        {
            A11yLog.Debug($"[跟随锁定] 回锁暂缓（{trigger}）：{blocked}");
            return;
        }

        if (target.IsDestroyed) { StandDown("目标已销毁"); return; }
        if (target is not BGUCharacterCS chr) { StandDown("目标不是活体单位"); return; }
        if (!IsFollowable(target)) { StandDown("目标不再是活着的敌人"); return; }
        if (BGUFunctionLibraryCS.BGUHasUnitSimpleState(chr, EBGUSimpleState.CantBeLock))
        {
            if (now - _lastMissMs >= PROBE_GAP_MS)
            {
                _lastMissMs = now;
                A11yLog.Debug($"[跟随锁定] 回锁暂缓（{trigger}）：{_targetName} 自己还挂着 CantBeLock");
            }
            return;
        }

        // 距离这道闸只为"省一次白问"（球体重叠 + 逐 socket 投影 + 视线），用的是同一把尺子：
        // 目标单位自己的 CameraLockDist + Tolerance，量法与游戏一样带高度差。
        double limit = LockLimitMeters(target);
        if (limit > 0)
        {
            double dist = Meters3D(pawn, target);
            if (dist >= 0 && dist > limit)
            {
                if (now - _lastMissMs >= PROBE_GAP_MS)
                {
                    _lastMissMs = now;
                    A11yLog.Debug($"[跟随锁定] 回锁暂缓（{trigger}）：超出锁定距离（{dist:F0}m > {limit:F0}m）");
                }
                return;
            }
        }

        // 先问一句（纯查询，无副作用）：它现在能不能被我锁上？
        UnitLockTargetInfo? hit = null;
        try { hit = BGUFuncLibInput.SelectCameraLockTarget(pawn, target); } catch { }
        if (hit == null || !ReferenceEquals(hit.LockTargetActor, target))
        {
            if (now - _lastMissMs >= PROBE_GAP_MS)
            {
                _lastMissMs = now;
                A11yLog.Debug($"[跟随锁定] 放弃：纯查询没选中它（{trigger}，不在画面里/太远/被挡），不调锁定接口");
            }
            return;
        }

        _attempting = true;
        try { GameTargetLock.CallLock(pawn, target, $"跟随回锁 {_targetName}"); }
        finally { _attempting = false; }

        if (ReferenceEquals(LockedActor(pawn), target))
        {
            _lostNoticed = false;                   // 接回来了：以后真丢了还要能再念一次
            _failStreak = 0;
            _retryGateMs = 0;                       // 锁上了：把"刚被拒"的闸清掉
            _lastFailTarget = null;
            _failGraceUntilMs = 0;
            A11yLog.Info($"[跟随锁定] 回锁成功 {_targetName}（{trigger}，约 {Meters(pawn, target):F0} 米）");
            SpeakOk();
        }
        else
        {
            // 被拒：**不封死机会**，只压一秒（挡同一波连发），怪下次一有动静就再试
            _retryGateMs = Environment.TickCount + RETRY_GAP_MS;
            _lastFailTarget = target;
            _failGraceUntilMs = Environment.TickCount + FAIL_GRACE_MS;
            _failStreak++;
            string msg = $"[跟随锁定] 回锁失败 {_targetName}（{trigger}）：游戏没认，等它下次有动静再试"
                         + $"（连续第 {_failStreak} 次）";
            // 第一次进日志（Warning），同一只连续被拒从第二条起降到 Debug —— 不刷屏
            if (_failStreak <= 1) A11yLog.Warning(msg);
            else A11yLog.Debug(msg);
        }
    }

    /// <summary>回锁前的守卫（全是"现在不该动游戏状态"的场合）。与既有各模块同一套口径。</summary>
    static bool GuardsOk(out string why)
    {
        why = "";
        if (!GameState.IsInGame) { why = "非游戏内"; return false; }
        if (CgSpeaker.IsInCg) { why = "剧情 CG 中"; return false; }
        if (EnvironmentScanSpeaker.IsInputPageBlocked()) { why = "输入型页面开着（背包/土地庙/商店…）"; return false; }
        if (SettingsMenu.IsOpen || ReviewMode.IsOpen || PlayerAttrMenu.IsOpen) { why = "mod/属性界面开着"; return false; }
        if (NavMenu.CurrentMode != NavMenu.Mode.Idle) { why = "剧情站点/传送确认菜单开着"; return false; }
        if (!GameWindow.IsForeground()) { why = "游戏窗口不在前台"; return false; }
        return true;
    }

    // ════════════════ 跟住 / 松手 ════════════════

    /// <summary>开始跟这一只（换目标也走这里，**静默**：不播报、不抢）。</summary>
    static void Follow(AActor actor, string why)
    {
        if (actor == null || actor.IsDestroyed) return;
        if (actor is not BGUCharacterCS chr) return;
        var player = WkUtils.GetControlledPawn();
        if (player == null || player.IsDestroyed) return;
        if (!WorldEntityScanner.IsHostileAlive(player, chr)) return;   // 宝箱/门/场景点/友方/尸体
        if (ReferenceEquals(actor, _target)) return;

        string name = EnemyTracker.ResolveEnemyName(chr);
        string was = _target != null ? _targetName : "";

        UnsubscribeTarget();
        _target = actor;
        _targetName = string.IsNullOrWhiteSpace(name) ? "那只怪" : name;
        _lostNoticed = false;                 // 换了目标：上一轮"丢锁已记录"作废
        _retryGateMs = 0;                     // 换了目标：上一只"刚被拒"的闸作废
        _failStreak = 0;
        _lastFailTarget = null;
        _failGraceUntilMs = 0;
        _lastMissMs = 0;                     // 新目标不继承上一只的节流（否则第一下要等满 1 秒）
        SubscribeTarget(actor);

        double meters = Meters(player, actor);
        if (was.Length > 0)
            A11yLog.Info($"[跟随锁定] 换目标：{was} → {_targetName}（静默跟过去，{why}）");
        else
            A11yLog.Info($"[跟随锁定] 跟住：{_targetName}（{why}，约 {meters:F0} 米）");
    }

    /// <summary>松手（不播报）：退掉目标单位的状态订阅，忘掉跟着的那只。</summary>
    static void StandDown(string why)
    {
        if (_target == null) return;
        A11yLog.Info($"[跟随锁定] {why}（原目标 {_targetName}）");
        UnsubscribeTarget();
        ClearTarget();
    }

    static void ClearTarget()
    {
        _target = null;
        _targetName = "";
        _retryGateMs = 0;
        _failStreak = 0;
        _lastFailTarget = null;
        _failGraceUntilMs = 0;
        _lastMissMs = 0;
        _lostNoticed = false;
    }

    // ════════════════ 播报 ════════════════

    /// <summary>「锁定丢失」：排队式、同一只 3 秒一次。</summary>
    static void SpeakLost()
    {
        var now = Environment.TickCount;
        if (now - _lastLostMs < SPEECH_GAP_MS) return;
        _lastLostMs = now;
        Say("锁定丢失");
    }

    /// <summary>「锁定成功」：与回车那条路的用词一致，排队式、同一只 3 秒一次。</summary>
    static void SpeakOk()
    {
        var now = Environment.TickCount;
        if (now - _lastOkMs < SPEECH_GAP_MS) return;
        _lastOkMs = now;
        Say("锁定成功");
    }

    static void Say(string text)
    {
        try { A11yTolk.Speak(text, interrupt: false); }
        catch (Exception ex) { A11yLog.Warning($"[跟随锁定] 播报异常: {ex.Message}"); }
    }

    // ════════════════ 工具 ════════════════

    /// <summary>给"锁没了"归一个原因（游戏自己那六条清锁条件，逐条对）。固定词，便于 grep。
    /// <paramref name="selfReleased"/> 为真 = 它现在<b>本来还能锁</b>（活着 + 没挂 <c>CantBeLock</c> +
    /// 在自己那把 <c>CameraLockDist</c> 以内），说明锁是玩家自己解开的。
    ///
    /// <para><b>为什么这里不用 <c>SelectCameraLockTarget</c> 判"还能不能锁"</b>（2026-10-27 修）：
    /// 那个查询额外要求目标<b>投影在视口里、视线不被挡</b>，而游戏的清锁条件里**没有这两条**
    /// （反编译 <c>b1\BUS_PlayerInputActionComp.cs:329-389</c>）。拿它当判据会出现这种误判：
    /// 玩家背对/隔墙时按回车解锁 → 查询问不出来 → 被判成"丢了" → 不但误念一句「锁定丢失」，
    /// 还会继续跟、等它状态一变又自己锁回去——**功能反抗玩家**。所以这里只量游戏自己量的那四样。</para></summary>
    static string ReasonOf(AActor pawn, AActor target, out bool selfReleased)
    {
        selfReleased = false;
        try
        {
            if (target.IsDestroyed) return "目标已销毁";
            var chr = target as BGUCharacterCS;
            if (chr != null && BGUFunctionLibraryCS.BGUIsUnitDead(chr)) return "目标已死";
            if (BGUFunctionLibraryCS.BGUHasUnitSimpleState(pawn, EBGUSimpleState.PlayerCantLock)) return "玩家被禁锁";
            if (chr != null && BGUFunctionLibraryCS.BGUHasUnitSimpleState(chr, EBGUSimpleState.CantBeLock))
                return "状态=CantBeLock";

            // 六条里只剩"距离"：用**目标单位自己**的 CameraLockDist 同一把尺子（三维，与游戏一致）
            double dist = Meters3D(pawn, target);
            double limit = LockLimitMeters(target);
            if (dist >= 0 && limit > 0 && dist > limit)
                return $"超出锁定距离（{dist:F0}m > {limit:F0}m）";

            // 活着 + 没挂 CantBeLock + 在锁定距离内 → 游戏没有任何理由拿走它，只能是玩家自己解的
            selfReleased = true;
            return "玩家自己解";
        }
        catch (Exception ex)
        {
            return $"读不出来（{ex.Message}）";
        }
    }

    /// <summary>能不能跟它：得是<b>活着的敌人</b>（宝箱/门/场景点/友方/尸体一律不跟）。</summary>
    static bool IsFollowable(AActor actor)
    {
        try
        {
            if (actor == null || actor.IsDestroyed) return false;
            if (actor is not BGUCharacterCS chr) return false;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return false;
            return WorldEntityScanner.IsHostileAlive(player, chr);
        }
        catch { return false; }
    }

    /// <summary>游戏此刻锁着谁（<c>GetUnitLockTargetActor</c> = <c>BGUGetTargetInfo</c> 的目标 Actor）。</summary>
    static AActor? LockedActor(AActor pawn)
    {
        try { return BGUFunctionLibraryCS.GetUnitLockTargetActor(pawn); } catch { return null; }
    }

    /// <summary>水平距离（米）。**只用于日志**——盲人听"约 34 米"讲的就是地面距离，与
    /// <c>GameTargetLock</c>／扫描那一套同一个口径。</summary>
    static double Meters(AActor a, AActor b)
    {
        try
        {
            var pa = a.GetActorLocation();
            var pb = b.GetActorLocation();
            double dx = pb.X - pa.X, dy = pb.Y - pa.Y;
            return Math.Sqrt(dx * dx + dy * dy) / 100.0;
        }
        catch { return -1; }
    }

    /// <summary>三维距离（米）。**与游戏自己的判据同一个量法**：它的
    /// <c>IsCameraLockTargetTooFar</c>（<c>b1\BUS_PlayerInputActionComp.cs:1444-1467</c>）用的是
    /// <c>FVector.Dist</c>（含高度差）。叠层地图（浮屠塔、悬塑）上水平距离会骗人，量"能不能锁"
    /// 必须跟游戏一样带 z。</summary>
    static double Meters3D(AActor a, AActor b)
    {
        try
        {
            var pa = a.GetActorLocation();
            var pb = b.GetActorLocation();
            double dx = pb.X - pa.X, dy = pb.Y - pa.Y, dz = pb.Z - pa.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0;
        }
        catch { return -1; }
    }

    /// <summary>这只单位自己的锁定距离上限（米）= <c>CameraLockDist + CameraLockDistTolerance</c>，
    /// 与游戏 <c>IsCameraLockTargetTooFar</c> 用的是**同一个表的同一个字段**（注意取的是
    /// **目标单位**的 ResID，不是玩家的）。表里没配（0/0）或读不到 → -1，调用方按"不知道"处理、不当成太远。</summary>
    static double LockLimitMeters(AActor unit)
    {
        try
        {
            int resId = (unit as BGUCharacterCS)?.GetResID() ?? 0;
            if (resId <= 0) return -1;
            var desc = BGW_GameDB.GetUnitCommDesc(resId);
            if (desc == null) return -1;
            double cm = desc.CameraLockDist + desc.CameraLockDistTolerance;
            return cm > 0 ? cm / 100.0 : -1;
        }
        catch { return -1; }
    }

    static string ActorName(AActor? actor)
    {
        if (actor == null) return "无";
        try { return actor.GetName() ?? "?"; } catch { return "?"; }
    }
}
