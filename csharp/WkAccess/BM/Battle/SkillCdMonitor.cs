using System.Threading;
using b1.EventDelDefine;   // 2026-10-12：Del_UnitSimpleStateUpdated / Del_Param_APawn
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Battle;

/// <summary>
/// 技能无冷却开关（2026-09-24 用户需求：Ctrl+U 切换，设置菜单 → 战斗辅助 → 技能无冷却）。
///
/// <para><b>来源：这是游戏自己的"取消技能CD"官方做法，不是我们发明的。</b>
/// 反编译 <c>BtlSvr.Main.dll</c> 拿到两段铁证：</para>
///
/// <para>① 判定点 —— <c>b1.GSSkillCastChecker.CheckCoolDown()</c> 的头 4 条 IL：</para>
/// <code>
///   call   GSSkillCastChecker::get_SimpleStateData()
///   ldc.i4.s 33                                   // EBGUSimpleState.CancelSkillCD
///   callvirt IBUC_SimpleStateData::HasSimpleState(EBGUSimpleState)
///   brfalse.s IL_0011
///   ldc.i4.1 / ret                                // 有 33 号状态 → 直接返回"冷却检查通过"
///   ...（后面才是真正去查 IBUC_SkillInstsData::GetSkillCooldownTime）
/// </code>
/// <para>也就是说：<b>身上挂着 33 号 SimpleState，技能冷却判定当场短路为"没CD"</b>。
/// <c>CheckPreCoolDown()</c> 同样是这 4 行（前置CD一起免疫）。</para>
///
/// <para>② 官方开关 —— <c>b1.BGWConsoleCommands.OnGSCancelSkillCD(IntPtr)</c>（游戏控制台指令，参数默认 1）：
/// <c>UGameplayStatics.GetAllActorsOfClass(GetThis(), UClass.GetClass&lt;BGUPlayerCharacterCS&gt;())</c>
/// 拿到<b>全部玩家角色</b>，逐个 <c>BGUSetUnitSimpleState(actor, 33, arg&lt;=0)</c>。
/// 注意它取的是 <c>BGUPlayerCharacterCS</c> 而<b>不是全部单位</b> —— 官方口径就是"只给玩家免CD，敌人照常"。
/// 另外 <c>b1.GSGameCoustomConfig.CancelSkillCD</c>（dev 配置）走的是另一条路：
/// <c>BUS_UnitStateSystem.OnBeginPlay</c> 里 <c>if (DebugConfig.CancelSkillCD) OnUnitSimpleStateSet(33, false)</c>
/// —— 那是"每个单位出生都挂"，开了敌人也没CD，<b>所以我们不用它，只用它的做法</b>。</para>
///
/// <para>写法照抄 <see cref="InvisibleMonitor"/>（同一条通道、同一个坑）：先 <c>BGUHasUnitSimpleState</c>
/// 查后 <c>BGUSetUnitSimpleState(player, CancelSkillCD, false)</c> 设，保证状态层数恒为 1；
/// 1 秒轮询 + 切场景/传送落地即时重挂，兜住"过场把状态清掉"。</para>
///
/// <para><b>2026-09-24 用户实机实测结论</b>：<b>战斗技能的冷却确实免了</b>——核心目的达成，
/// 用户明确说"够用了"，所以功能就此定稿，不再深挖其他类别（法宝那种走另一条链路
/// <c>IBUC_SkillInstsData::GetSkillCooldownTime</c> / <c>FaBaoCoolDownPercentage</c> 的
/// 是否也免，本次没有逐一验证，<b>不要按"全都免"来宣传</b>）。</para>
///
/// <para><b>只挂当前操控的这只 pawn</b>：变身/换角色后控的是另一只，轮询会自己追上；
/// 关开关时除了当前 pawn，还会把上一次挂过的那只一起清（变身期间按关，原身被收起来
/// 不在 controlled pawn 上，不清的话变回来会"还无CD"）。</para>
///
/// <para><b>2026-10-12（性能改造第 1.3 条）：1 秒表改事件驱动。</b>
/// 替掉什么：原来每秒在游戏线程"先查后设"重挂 SimpleState 33，只为兜住"过场/切场景把状态清掉"。
/// 现在改成订游戏自己的状态通知，只认"被摘"就补挂：</para>
/// <list type="bullet">
/// <item>事件声明 <c>b1\BUS_EventCollectionCS.cs:1623</c>
/// （<c>public Del_UnitSimpleStateUpdated Evt_UnitSimpleStateUpdated;</c>，单位级集子；
/// 懒建 getter 是 <c>b1\BUS_GSEventCollection.cs:11944</c>；取集子 <c>BUS_EventCollectionCS.Get(actor)</c>，
/// 声明在同文件 <c>:3350</c>。委托 <c>b1.EventDelDefine\Del_UnitSimpleStateUpdated.cs:3</c>
/// = <c>(EBGUSimpleState SimpleStateID, bool IsRemove = false)</c>）。</item>
/// <item>发点 <c>b1\BUS_UnitStateSystem.cs:95</c>（<c>Evt_UnitSimpleStateUpdated.Invoke(SimpleState, IsRemove)</c>），
/// 它上游是 <c>:30</c> 订的 <c>Evt_UnitSetSimpleState</c>。</item>
/// <item>官方订阅范式 <c>b1\BUS_ForceFightControllerLogicComp.cs:58</c>。</item>
/// <item>换角色/变身另订一条：<c>b1\BPS_EventCollectionCS.cs:102</c> <c>Evt_BPS_OnControlledPawnChange</c>
/// （委托 <c>b1.EventDelDefine\Del_Param_APawn.cs</c>，载荷 = 新 pawn），
/// 发点 <c>b1\BGUFuncLibPlayer.cs:43</c>/<c>:72</c>；取集子 <c>BPS_EventCollectionCS.GetLocal(WorldContext)</c>
/// （同文件 <c>:289</c>）。</item>
/// </list>
/// <para><b>坑（关键）：我们自己 <c>BGUSetUnitSimpleState</c> 也会触发同一条广播</b>——链路是
/// <c>b1\BGUFunctionLibraryCS.cs:4087</c> → <c>:4091</c>（<c>Evt_UnitSetSimpleState.Invoke</c>）→
/// <c>b1\BUS_UnitStateSystem.cs:30</c>（<c>OnUnitSimpleStateSet</c>）→ <c>:95</c>
/// （<c>Evt_UnitSimpleStateUpdated.Invoke</c>）。所以回调里<b>只对 <c>IsRemove == true</c> 反应</b>：
/// 我们挂状态走的是 false 方向，不会被自己回灌；<see cref="Apply"/> 本身又是"先查后设"，
/// 一跳必收敛，不会形成回写风暴。两个方向都反应就会自激。
/// 另外该事件对<b>该单位所有</b> SimpleState 都发，必须按 stateID 过滤。</para>
/// <para><b>兜底</b>：1 秒表整支保留，但订上事件后回调第一句就早退（<see cref="EventDriven"/> 为真），
/// 只在"事件没订上"或"还没订到当前 pawn 的集子"时才按老办法重挂；切场景/传送落地那条
/// <see cref="ResumeAfterSceneChange"/> 也原样保留。
/// <para><b>⚠ 2026-10-13 补救</b>：<see cref="SetEnabled"/>（开关打开）与
/// <see cref="ResumeAfterSceneChange"/>（过场/传送落地）原来都转发给会早退的 <see cref="Poll"/>，
/// 于是这两拍一起被那句早退吃掉——<b>打开开关不挂状态</b>（隐身那边同一处回归，
/// 用户实机报出来的；见 <c>docs\隐身开关失效-排查与修复-20261013.md</c>）。现在改走
/// <see cref="ReapplyNow"/>（无条件重挂）。</para>
/// </summary>
public static class SkillCdMonitor
{
    static Timer? _pollTimer;
    static bool _started;

    /// <summary>上一次确认挂上状态的 pawn（用于①只在换人时打一条日志 ②关开关时连它一起清）。</summary>
    static AActor? _lastApplied;

    // ── 2026-10-12（第 1.3 条）：事件驱动 ──────────────────────────────────────
    static BUS_GSEventCollection? _unitCol;        // 当前已订的单位集子（按 pawn 换；Get 返回的就是它）
    static AActor? _subscribedUnit;                // 已订在那个 pawn 上（引用比对用）
    static Del_UnitSimpleStateUpdated? _onStateUpdated;
    static bool _stateSubscribed;
    static BPS_GSEventCollection? _playerCol;      // 玩家控制器那条集子（换 pawn 通知）
    static Del_Param_APawn? _onControlledPawnChange;
    static bool _pawnChangeSubscribed;
    static bool _eventDriven;                      // 订上状态事件即为真 → 1 秒表早退
    static bool _gotStateEvent;                    // 第一次真收到"被摘"广播（实机对账一行 Info）

    /// <summary>本支 1 秒表是否已被游戏事件接管（SceneMonitor 的 2 秒心跳据此给它上闸）。</summary>
    public static bool EventDriven => _eventDriven;

    /// <summary>技能无冷却开关（设置菜单 / Ctrl+U 共用）。默认关闭。</summary>
    public static bool Enabled;

    /// <summary>技能无冷却开关设置（设置菜单/快捷键共用入口）：开 → 游戏线程挂状态，关 → 摘状态。
    /// <b>2026-10-13：开这一支改走 <see cref="ReapplyNow"/></b>——原来转发的 <see cref="Poll"/>
    /// 在"事件已订上"时会早退，"把开关打开"这一拍就什么都没干（与
    /// <see cref="InvisibleMonitor"/> 同一处回归，见那个类的 <c>ReapplyNow</c> 注释）。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        if (on) FThreading.RunOnGameThread(() => ReapplyNow("开关开"));
        else FThreading.RunOnGameThread(Remove);
    }

    /// <summary>启动轮询兜底定时器（游戏线程重挂状态）。
    /// 低频兜底（1s）：状态被清的时机是过场/切场景，那种时候 <see cref="SceneMonitor"/> 会即时重挂，
    /// 平时的 1s 只是兜"变身/复活换了 pawn"这类没事件的换人。
    /// 2026-10-12：事件（<see cref="OnUnitSimpleStateUpdated"/> / <see cref="OnControlledPawnChange"/>）
    /// 订上之后，本表回调第一句就早退——它只剩"补订"与"事件挂不上时的兜底"两件事。</summary>
    public static void TryInit()
    {
        if (_started) return;
        _started = true;
        _pollTimer = new Timer(_ =>
        {
            try
            {
                if (!Enabled) return;   // 未开启不投递游戏线程（零开销）
                FThreading.RunOnGameThread(Poll);
            }
            catch { }
        }, null, 1000, 1000);
        A11yLog.Debug("[SkillCd] ✅ 技能无冷却轮询已启动 (1000ms)");
    }

    /// <summary>切场景/传送落地后即时重挂（SceneMonitor 事件回调调用，与隐身同一批调用点）。
    /// <b>2026-10-13：改走 <see cref="ReapplyNow"/></b>——原来转发给会早退的 <see cref="Poll"/>，
    /// 事件订上之后这四个调用点其实一直是空转。</summary>
    public static void ResumeAfterSceneChange()
    {
        if (!Enabled) return;
        try { FThreading.RunOnGameThread(() => ReapplyNow("过场/传送落地")); } catch { }
    }

    /// <summary><b>无条件</b>重挂一次 33 号状态（"开关刚打开"与"过场/传送落地"这两拍走这里）。
    /// 2026-10-13：与 <see cref="InvisibleMonitor.ReapplyNow"/> 同一处回归——
    /// <see cref="Poll"/> 在"事件已订上 + 还是这个 pawn"时整支早退，而
    /// <see cref="SetEnabled"/> 与 <see cref="ResumeAfterSceneChange"/> 当时都转发给它，
    /// 于是<b>菜单里把技能无冷却打开这一下也被吞了</b>（开关显示开、33 号状态没挂上，且一声不响）。
    /// 1 秒表（<see cref="Poll"/>）的早退原样保留，这条强制路径不构成新一轮轮询。</summary>
    public static void ReapplyNow(string why)
    {
        try
        {
            if (!Enabled) return;
            if (GameState.IsTutorialMap) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            TryInitEvents(player);   // 顺带补订（世界刚起来 / 刚换了 pawn）
            Apply(player);           // 先查后设；真补上了它自己会留一行 Info
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SkillCd] 强制重挂异常（{why}）: {ex.Message}");
        }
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
        // 关闭时摘掉状态，防热重载残留（新实例按 WkConfig 再贴回来）
        try
        {
            if (Enabled)
                FThreading.RunOnGameThread(Remove);
        }
        catch { }
        Enabled = false;
        _lastApplied = null;
    }

    /// <summary>轮询兜底（游戏线程）：开启期间持续确保 33 号状态在玩家身上。
    /// 2026-10-12：先补订事件（换 pawn / 世界刚起来没订上时靠这里），订上了就整支早退。</summary>
    public static void Poll()
    {
        try
        {
            if (!Enabled) return;
            if (GameState.IsTutorialMap) return;   // 教学序章没技能，别去碰（与隐身同口径）
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;

            // 事件驱动替换（第 1.3 条）：订阅幂等，换 pawn 时这里也能补上。
            TryInitEvents(player);

            // 订上了就交给事件：状态"被摘"的那一刻会当场补挂，不用每秒重查。
            // ⚠ 只在这里早退 = 只给 1 秒表省事；"开关打开 / 过场落地"走 ReapplyNow，**不**经过这一句
            // （2026-10-13 修的回归：那两拍原来也走这里，于是被这句一起吃掉）。
            if (_eventDriven && ReferenceEquals(_subscribedUnit, player)) return;

            // 兜底老路径：还没订上（事件集没就绪），照老办法先查后设
            Apply(player);
        }
        catch { }
    }

    // ════════════════ 事件订阅（2026-10-12，第 1.3 条）════════════════

    /// <summary>补订两条事件（幂等）：
    /// ① <c>BUS_EventCollectionCS.Get(player).Evt_UnitSimpleStateUpdated</c>（状态被摘的广播，b1\BUS_UnitStateSystem.cs:95）；
    /// ② <c>BPS_EventCollectionCS.GetLocal(world).Evt_BPS_OnControlledPawnChange</c>（换角色/变身，b1\BGUFuncLibPlayer.cs:43/72）。
    /// 哪条订不上都不影响另一条；两条都没订上时 <see cref="Poll"/> 走老办法。</summary>
    static void TryInitEvents(AActor player)
    {
        SubscribeUnitStates(player);
        SubscribePawnChange();
    }

    /// <summary>① 订当前 pawn 单位集子上的"状态被摘"通知。换 pawn（变身/换角色）时按引用比对自动重订。</summary>
    static void SubscribeUnitStates(AActor player)
    {
        if (!Enabled) return;
        if (_stateSubscribed && ReferenceEquals(_subscribedUnit, player)) return;

        // 换 pawn：老的集子挂在老单位身上（它已经被收起来/销毁），退订失败也无妨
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
            A11yLog.Info("[SkillCd] ✅ 已订阅 Evt_UnitSimpleStateUpdated（单位级，只认“被摘”补挂 CancelSkillCD）");
            // 订上那一刻立刻按老办法跑一次：GSBindProp/播发式通知值不变不回调，不能等它自己响
            Apply(player);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SkillCd] 状态通知订阅失败（1 秒表兜底照跑）: {ex.Message}");
        }
    }

    /// <summary>② 订"操控的 pawn 变了"（变身/换角色）。载荷直接是新 pawn，
    /// 所以这一拍就能给新 pawn 挂状态、并把订阅搬到新单位集子上。</summary>
    static void SubscribePawnChange()
    {
        if (!Enabled) return;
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
            A11yLog.Info("[SkillCd] ✅ 已订阅 Evt_BPS_OnControlledPawnChange（变身/换角色即补挂）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SkillCd] 换角色订阅失败（变身仍由 1 秒表兜底）: {ex.Message}");
        }
    }

    /// <summary>状态广播回调（游戏线程，单位级）。<b>只对"被摘"反应</b>——见类注释那个坑：
    /// 我们自己 <c>BGUSetUnitSimpleState</c> 也走同一广播（false 方向），
    /// 如果两个方向都反应就会自激回写。按 stateID 过滤（该事件对该单位所有 SimpleState 都发），
    /// 且 <see cref="Apply"/> 是"先查后设"，一跳必收敛。</summary>
    static void OnUnitSimpleStateUpdated(EBGUSimpleState state, bool isRemove)
    {
        try
        {
            if (!Enabled || !isRemove) return;
            if (state != EBGUSimpleState.CancelSkillCD) return;          // 按 stateID 过滤
            var unit = _subscribedUnit;
            if (unit == null || unit.IsDestroyed) return;
            if (GameState.IsTutorialMap) return;                          // 教学序章不碰（与老轮询同口径）
            if (!_gotStateEvent)
            {
                _gotStateEvent = true;
                A11yLog.Info("[SkillCd] 📣 首次收到 Evt_UnitSimpleStateUpdated(IsRemove=true)：33 号状态被过场清掉 → 当拍补回");
            }
            Apply(unit);   // 先查后设：已经在了就原地返回（不会二次广播）
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SkillCd] 状态事件处理异常: {ex.Message}");
        }
    }

    /// <summary>换操控 pawn（变身/换角色）：当拍把订阅搬到新单位的集子上并挂状态。
    /// 发点 b1\BGUFuncLibPlayer.cs:43/72。原身那一只由 <see cref="_lastApplied"/> 记账，
    /// 关开关时照旧连它一起清（<see cref="Remove"/> 的老逻辑一个字没改）。</summary>
    static void OnControlledPawnChange(APawn pawn)
    {
        try
        {
            if (!Enabled) return;
            var actor = pawn as AActor;
            if (actor == null || actor.IsDestroyed) return;
            if (GameState.IsTutorialMap) return;
            SubscribeUnitStates(actor);
            Apply(actor);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SkillCd] 换角色处理异常: {ex.Message}");
        }
    }

    /// <summary>挂状态（先查后设，保证层数恒为 1）。</summary>
    static void Apply(AActor player)
    {
        bool changed = !ReferenceEquals(_lastApplied, player);
        _lastApplied = player;
        if (BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.CancelSkillCD)) return;
        BGUFunctionLibraryCS.BGUSetUnitSimpleState(player, EBGUSimpleState.CancelSkillCD, false);
        if (changed)
            A11yLog.Info("[SkillCd] ✅ 技能无冷却：已给当前玩家挂上 CancelSkillCD(33)");
    }

    /// <summary>摘状态（先查后删）：当前操控的 pawn + 上一次挂过的那只（覆盖变身期间关开关）。</summary>
    public static void Remove()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            Clear(player);
            if (_lastApplied != null && !ReferenceEquals(_lastApplied, player))
                Clear(_lastApplied);
        }
        catch { }
        _lastApplied = null;
    }

    /// <summary>清掉某只单位身上的 33 号状态（幂等；传 null/已销毁 直接返回）。</summary>
    static void Clear(AActor? unit)
    {
        try
        {
            if (unit == null || unit.IsDestroyed) return;
            if (!BGUFunctionLibraryCS.BGUHasUnitSimpleState(unit, EBGUSimpleState.CancelSkillCD)) return;
            BGUFunctionLibraryCS.BGUSetUnitSimpleState(unit, EBGUSimpleState.CancelSkillCD, true);
        }
        catch { }
    }
}
