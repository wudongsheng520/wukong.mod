// 群殴模式（2026-09-24 用户需求）——**2026-12-11 起是「调试版专有」**：
// 正式版 v1.0.0 不要这个功能（用户口径「群殴模式和查询毛猴数量也不要了，正式版不需要这么花哨」），
// `WKA_STABLE` 下整份文件不编译（玩家版里连类型名与那个每秒轮询线程都不存在）。
// 菜单两条（`battle.summonKeeper` / `battle.queryMonkeys`）与 `ModMain` 的启停在 SettingsRegistry /
// ModMain 里各进同一道闸。
#if !WKA_STABLE
using System.Threading;
using b1.EventDelDefine;   // 2026-10-12：Del_Void_SummonInstance / Del_Void_Bool / Del_Void_ServantInstance / Del_Param_APawn
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Battle;

/// <summary>
/// 群殴模式（2026-09-24 用户需求，**A 方案 + 上限**：只按住毛猴的寿命，不改数值、不做自动补召；
/// 场上最多留 18 只，超了收回最早的）：
/// 开着的时候，玩家自己召唤出来的身外身法毛猴不会因为「时间到」而消失，直到关掉开关。
///
/// ── 原理（2026-09-24 反编译 b1.Native / BtlSvr.Main 实锤）──
/// ① 毛猴是游戏「召唤系统」管的普通召唤物：放身外身法 → 技能效果发一条召唤请求 →
///    BGS_SummonManagerSystem 建 FSummonInstance，每只毛猴 = 一个 FServantInstanceBase，
///    身上带「能活多久」= AliveTime（来自数据表 FUStSummonCommDesc.SummonAliveTime，
///    天赋「每级少许增加毛猴的维持时间」/泡酒物加的就是这个数）。
/// ② 「时间到就消失」由 FServantInstanceBase.FServantPhaseProcessor_Unit.TickPhase 判定：
///        CurrentAliveTime += DeltaTime;
///        if (!bCantAliveTimeOver &amp;&amp; AliveTime &gt;= 0f &amp;&amp; CurrentAliveTime &gt;= AliveTime) → 进 LifeOver（消失）
///    所以只要把 bCantAliveTimeOver 按成 true，寿命判定就永远不成立 —— 这正是**游戏自己的**
///    「寿命不许结束」口径：BUS_BeImmobilizedComp 在单位被定身时就是这么把召唤物保住的
///    （解除定身时再置回 false）。
/// ③ 本类的做法：开关开着时每 1 秒在游戏线程把场上毛猴的 bCantAliveTimeOver 按成 true；
///    关掉时置回 false。两个要点：
///    · 关掉后它们为什么「立刻」消失：CurrentAliveTime 在按住期间照常累计（被按住的只是
///      「判定成不成立」），一放开下一帧就满足 CurrentAliveTime &gt;= AliveTime → 走游戏自己的
///      LifeOver/消失动作，**不是我们手动删的**（所以不会有硬删导致的残留/报错）。
///    · 常态零写入：只在「还不是 true」时才写；关着的时候定时器第一行就返回，连游戏线程都不投递。
/// ④ 只认毛猴，不碰别的召唤物：按 resId 白名单过滤 10011 / 10013 —— 游戏单位表里这两条的
///    单位类型都是 PlayerSummon、死亡配置都是
///    /Game/00MainHZ/Characters/Wukong/SummonMonkey/UDDConfig_Wukong_FS_dep01（FS = 分身），
///    就是身外身法吹出来的那几只（第三方「大圣完全体」mod 直呼召唤用的也是 SummonID 1001101）。
///    同族还有 10014（表里没抓到它的死亡配置行，身份**未证实**）→ 先不接管：真机上如果它也是
///    毛猴，日志会打「见到召唤物 resId=10014」，拿到证据往 <see cref="MonkeyResIds"/> 加一行即可。
///    精魄/石蛛/鼠司空那类召唤物（单位表里带 PlayerBar）一律不动。
///
/// ⑤ 一次施法几只：由技能挑中的「出生点组」决定 —— FSummonProcessor_SelectPoints 取
///    BGWMonkeySummonDataAsset.SummonSpawnPointList[SummonPointIndex] 里那一组 SpawnPoints，
///    SelectedPoints.Count 就是只数；GenerateSpawnInfo 给每个点各生一只（数据驱动，所以是 4）。
/// ⑥ 多批能不能并存 + 怎么认出「哪批最老」（2026-09-24 日志实锤 + 代码）：
///    · 能并存：每次施法 SummonGuid = Guid.NewGuid()（BUS_SummonCtrlComp.RequestSummon），
///      BGS_SummonManagerSystem.RequestSummon 拿到就 new 一个 FSummonInstance 并**追加**进
///      BGC_SummonData.SummonerSummonInstances[玩家] 这个 List —— 既不覆盖旧的、也没有数量上限；
///      一批什么时候退场只看它自己：FSummonInstance.OneTimeSummonTick 里"所有仆人都 Destroyed"
///      才 DoSummonEnd。所以原版就能叠（只要前一批还没到寿命），我们按住后旧批次不退休 → 累加。
///      实测：今天 6 次施法累到 4→8→12→16 只同时在场（每次 +4，与"回满气力 170→290"的耗蓝同步；
///      那次停在 16 是当时的上限在收人，不是游戏自己封顶——上限已改 18）。
///    · 哪批最老 = List 顺序：那个 List 是追加式的（只在整个实例结束时 Remove），所以
///      GetSummonInstancesBySummoner 返回的顺序就是「施法顺序：老的在前」，不需要时间戳。
///    · 顺路结掉一条旧疑问：场上有 4/8/12 只时照样能再吹出来 → **常驻不会占住召唤名额**。
///      （BAID_CheckSummonAmount 那个能按 resId 数召唤数量的节点是给 AI 决策用的，玩家这条技能路没吃它。）
///    · 上限怎么收：见 <see cref="MaxMonkeys"/> 与 Pass 第 2 遍 —— 走 servantInstance.Destroy()
///      （＝游戏 Evt_DestroySummonsByID 用的同一个入口，只置 ExpectPhase=LifeOver），
///      这条路由游戏自己的阶段机（ServantTamerStrategy，每帧最多处理 1 只）执行，
///      **不受我们的按住影响**；跟"关开关"那条路不同（那条走寿命判定，会被按住挡住）。
///
/// ── 为什么不换别的做法 ──
/// 取数据走游戏自己的 API：BGU_DataUtil.GetGameStateReadonlyData&lt;IBGC_SummonData, BGC_SummonData&gt;(player)
/// → GetSummonInstancesBySummoner(玩家 guid) → ServantInstances，全是 public；跟 mod 现有读血条
/// （BUC_UnitBarInfoData）/属性（BUC_AttrContainer）同一个程序集、同一条通道 —— 不需要 Harmony 补丁、
/// 不需要抢组件、不改游戏文件、不碰 pak、不写存档。
///
/// ── 边界（2026-09-24 与用户确认过，本轮明确不做）──
/// · 毛猴**被打死**：管不了（本功能只管「时间到」，不管「被打死」）。要「不死」得另做回血方案。
///   实测：07:36 那批就是被一点点打掉的（4→3→2→1→0），群殴模式拦不住。
/// · 传送/换图、读档、土地庙调息、剧情过场、玩家死亡复活：游戏自己会整体清场，常驻随之结束，
///   要重新放一次身外身法（自动补召 = 用户暂缓的 C 方案，本轮不做）。
///   注意这两条清场路的区别：Evt_DestroyAllSummons / TriggerAllServantLifeOver 是把 AliveTime 置 0
///   （**会被我们的按住挡住**），而调息走 ClearAllSummon → ShutdownSummon → DoSummonEnd 是直接拆
///   （不看寿命，**挡不住**）—— 所以调息之后就是没了。
///
/// ── 性能 ──
/// 每秒 1 次、对象数 = 玩家自己的召唤物（通常每批 4 只毛猴）、常态零写入；
/// 关着时零成本。对比：游戏自己每帧都在遍历所有召唤物跑 Tick，我们这点是噪声级。
/// 日志也不周期刷（2026-09-24 按用户要求去掉 10 秒心跳）：只有"数量变化/到上限"才写一条，
/// 毛猴稳稳挂着的时候一行都不写（原来心跳一小时 360 行、占整份日志 12.7%）。
/// 上限 18 只的理由：这游戏自己认的毛猴上限就是 18（2026-09-24 用户口径），所以 18 = 填满不越界；
/// 原定的 16 是当时保守压的。引擎侧参考值：角色总数上限 30（b.TRO.CounterCull.MaxCount），
/// 18 只毛猴 + 怪 + 玩家会吃满"总是 Tick 的角色数"，实机若发现毛猴变傻/掉帧，就是这个数在顶。
///
/// <para><b>2026-10-12（性能改造第 1.6 条）：那支 1 秒表改成"事件驱动 + 低频对账"。</b>
/// 能换的一半（都已订上，依据全是反编译实锤）：</para>
/// <list type="bullet">
/// <item>① "来了只新召唤物" → <c>b1\BGS_EventCollectionCS.cs:587</c>
/// <c>Evt_RegisterServantSvr</c>（委托 <c>b1.EventDelDefine\Del_Void_ServantInstance.cs</c>
/// = <c>(FServantInstanceBase)</c>，**能当场认领**）；发点 <c>b1\FTamerRef.cs:555</c>；
/// 官方订阅 <c>b1\BGS_SummonManagerSystem.cs:25</c>。撤掉"扫全场找新毛猴"。</item>
/// <item>② "被打死" → <c>b1\BGW_EventCollection.cs:1302</c> <c>Evt_BGW_OnSummonBeKilled</c>
/// （委托 <c>Del_Void_SummonInstance.cs</c>，载荷是**整批** FSummonInstance 而不是单只）；
/// 发点 <c>b1\FSummonInstance.cs:119</c>（<c>NotifyServantBeKilled</c>，只在
/// <c>SkillDamage</c> 死法下由 <c>BGS_SummonManagerSystem.OnUnitDead</c> 调到）。
/// 用途：被打死后当拍对一次账，把"毛猴减少到 N 只"这条日志与 <see cref="_lastHeldCount"/> 当拍更新。</item>
/// <item>③ "被定身结束后寿命判定又开了" → <c>b1\BUS_EventCollectionCS.cs:953</c>
/// <c>Evt_MarkSummonCantLifeOver</c>（委托 <c>Del_Void_Bool.cs</c>）；
/// 发点 <c>b1\BUS_BeImmobilizedComp.cs:214</c>(true) / <c>:342</c>(false)；
/// 官方订阅 <c>b1\BUS_SummonBehaviorComp.cs:48</c>（写点 <c>:56</c>，
/// <c>servantInstance.bCantAliveTimeOver = bCantLifeOver;</c>）——**我们写的标记就是被这里翻回去的**。
/// ⚠ 这条是**单位级**的（挂在召唤者身上，用 <c>BUS_EventCollectionCS.Get(...)</c> 取）；
/// 每只毛猴的单位集子在它 <c>AfterUnitBeginPlay</c> 之后才有，所以订在
/// <c>FServantInstanceBase.ServantEventCollection</c>（<c>b1\FServantInstanceBase.cs:212/:252</c>，
/// protected → 改为在 <see cref="CollectMonkeys"/> 里按 servant 懒订，
/// 见 <see cref="TrySubscribeMarkEvent"/>）。</item>
/// <item>④ 清场：<c>b1\BGS_EventCollectionCS.cs:583</c> <c>Evt_ClearAllSummon</c>
/// （发点 <c>b1\BIS_ResetActorManager.cs:60</c>）与 <c>b1\BUS_EventCollectionCS.cs:2469</c>
/// <c>Evt_DestroyAllSummons</c>（发点 <c>b1\BPS_PlayerPerformSystem.cs:468</c>、
/// <c>BUEffectDestroyAllSummons.cs:18</c>、<c>MovieInstance.cs:488</c>）——当拍作废本地账。</item>
/// </list>
/// <para><b>换不掉的一半（必须留低频对账）</b>：<c>b1\FSummonInstance.cs:102 DoSummonEnd()</c> 是
/// <c>private</c>、**不发任何通知**，"整批时间到散场"完全静默；而 18 只上限又要按
/// <c>SummonData</c> 的"老→新"顺序收人，只有 <see cref="CollectMonkeys"/> 数得准。
/// 所以 1 秒表整支保留，只把它降级成"对账兜底"（订上事件后 <see cref="Pass"/> 的
/// <see cref="PassReason.Periodic"/> 那一趟降到 <see cref="ReconcileIntervalMs"/>）。</para>
/// </summary>
public static class SummonKeeper
{
    /// <summary>轮询间隔（毫秒）。1 秒足够：毛猴寿命是几十秒量级，晚一秒按住不会掉；
    /// 口径与 2026-08-27 给「无限隐身」做过的优化一致（250ms → 1s 低频兜底）。</summary>
    const int PollIntervalMs = 1000;

    /// <summary>2026-10-12（第 1.6 条）：订上事件之后的低频对账间隔（毫秒）。
    /// 5 秒足够——真正躲不掉的那件事是 <c>FSummonInstance.DoSummonEnd()</c> 静默散场
    /// （见类注释"换不掉的一半"），它对"寿命"这件事没有任何时效要求；
    /// 到上限收人有 <c>Evt_RegisterServantSvr</c> 当拍触发，不靠这一拍。
    /// 事件没订上时仍按原来的 <see cref="PollIntervalMs"/> 走。</summary>
    const int ReconcileIntervalMs = 5000;

    /// <summary>场上毛猴上限（2026-09-24 用户定稿「直接改到18个」）：超过就收回最早的几只。
    /// 为什么是 18：**这游戏自己认的毛猴上限就是 18**（用户口径），所以 18 是"填满"而不是"越界"——
    /// 原来的 16 是当时按实机手感保守定的，压掉了 2 只。
    /// 为什么要上限：召唤系统自身没有数量闸（见类注释 ⑥），超了就会一直累加。</summary>
    const int MaxMonkeys = 18;

    /// <summary>毛猴 resId 白名单（见类注释 ④）。</summary>
    static readonly int[] MonkeyResIds = { 10011, 10013 };

    static Timer? _pollTimer;
    static volatile bool _started;
    static volatile bool _enabled;

    /// <summary>本轮场上还活着的毛猴，**按年龄从老到新**（复用缓冲，只在游戏线程访问）：
    /// 年龄顺序来自游戏自己的召唤列表顺序，见类注释 ⑥。</summary>
    static readonly List<FServantInstanceBase> _aliveMonkeys = new();

    /// <summary>见过的非毛猴召唤物 resId（只记一次，真机核对用）。只在游戏线程访问。</summary>
    static readonly HashSet<int> _seenOtherResIds = new();

    /// <summary>上一趟数到的「当前按住几只」：只用来判断数量有没有变化（变化才写日志）。</summary>
    static int _lastHeldCount;
    static bool _degradeLogged;

    // ── 2026-10-12（第 1.6 条）：事件驱动 ──────────────────────────────────────
    static BGS_GSEventCollection? _bgs;            // game state 那条集子（注册/清场）
    static BGW_EventCollection? _bgw;              // game instance 那条集子（被打死）
    static Del_Void_ServantInstance? _onRegisterServant;
    /// <summary>全限定：<c>Del_Void</c> 在 <c>b1.EventDelDefine</c> 与 <c>B1UI.GSUI</c> 里同名，
    /// 全局 using 两个命名空间都在 → 不写全名会 CS0104（2026-10-12）。</summary>
    static b1.EventDelDefine.Del_Void? _onClearAllSummon;
    static Del_Void_SummonInstance? _onSummonBeKilled;
    static bool _bgsSubscribed, _bgwSubscribed;
    static bool _eventDriven;                      // 订上注册或被打死即真 → 1 秒表降成 5 秒对账
    static bool _gotRegisterEvent, _gotBeKilledEvent;   // 第一次真收到（实机对账各一行 Info）
    static long _nextReconcileMs;                  // 下一次允许跑 Periodic 对账的时刻

    /// <summary>已按"定身结束"订阅过 <c>Evt_MarkSummonCantLifeOver</c> 的毛猴。
    /// 那个事件是**单位级**的，每只毛猴一条集子，所以在 <see cref="CollectMonkeys"/> 里懒订。
    /// key 直接用 servant 引用（FServantInstanceBase 是普通 C# 对象，默认引用相等的哈希够用）。</summary>
    static readonly Dictionary<FServantInstanceBase, Del_Void_Bool> _markHandlers = new();

    /// <summary>本支 1 秒表是否已被游戏事件接管（SceneMonitor 的 2 秒心跳据此给它上闸）。</summary>
    public static bool EventDriven => _eventDriven;

    /// <summary>本轮这一趟是干什么的：周期兜底 / 开关打开 / 开关关闭 / 事件认领（注册·被杀）。</summary>
    enum PassReason { Periodic, Enable, Disable, Claim }

    /// <summary>清点失败的原因（<see cref="CollectMonkeys"/> 的 out 参数）：给菜单查询挑播报用。</summary>
    enum CountFail { None, NoPlayer, NoData, NoGuid, NoInstances }

    /// <summary>群殴模式开关（设置菜单/快捷键共用入口；真值在 SettingsRegistry 那边的 WkConfig）。</summary>
    public static bool Enabled => _enabled;

    /// <summary>mod Init 时调用（热重载会再调一次）。启动 1 秒轮询；若配置里是开着的一开始就接管一次。
    /// 关着的时候定时器回调第一行就返回，不投递游戏线程（零开销，同 InvisibleMonitor 的写法）。
    /// 2026-10-12：定时器改成"由 <see cref="OnPollTick"/> 决定这一拍跑不跑"——
    /// 事件订上后 Periodic 降到 5 秒对账（见 <see cref="ReconcileIntervalMs"/>）。</summary>
    public static void TryInit()
    {
        _started = true;
        if (_pollTimer == null)
        {
            _pollTimer = new Timer(_ =>
            {
                try
                {
                    if (!_enabled) return;   // 关着 = 零开销
                    FThreading.RunOnGameThread(OnPollTick);
                }
                catch { }
            }, null, PollIntervalMs, PollIntervalMs);
        }
        A11yLog.Info("[SummonKeeper] 群殴模式轮询已启动（1000ms 心跳，关着时不投递游戏线程）");
        if (_enabled) FThreading.RunOnGameThread(() => Pass(PassReason.Enable));
    }

    /// <summary>1 秒心跳到点（游戏线程）：先补订事件，再决定这一拍要不要真跑对账。
    /// 事件订上后 Periodic 降到 <see cref="ReconcileIntervalMs"/>（5 秒）；
    /// 事件没订上就按老口径每秒跑一次（功能一字不少）。</summary>
    static void OnPollTick()
    {
        if (!_started || !_enabled) return;
        TryInitEvents();
        if (!_eventDriven) { Pass(PassReason.Periodic); return; }
        long now = Environment.TickCount;
        if (now - _nextReconcileMs < 0) return;      // 有符号减法：TickCount 回绕也不影响
        _nextReconcileMs = now + ReconcileIntervalMs;
        Pass(PassReason.Periodic);
    }

    // ════════════════ 事件订阅（2026-10-12，第 1.6 条）════════════════

    /// <summary>补订游戏事件（幂等；世界没起来时静默返回，下一拍再试）。
    /// 三条各自独立：哪条订不上，相关那一半就继续由 1 秒对账兜住。</summary>
    static void TryInitEvents()
    {
        SubscribeBgsEvents();
        SubscribeBgwEvents();
    }

    /// <summary>① game state 那条集子：<c>Evt_RegisterServantSvr</c>（新召唤物到场，b1\FTamerRef.cs:555）
    /// 与 <c>Evt_ClearAllSummon</c>（清场，b1\BIS_ResetActorManager.cs:60）。</summary>
    static void SubscribeBgsEvents()
    {
        if (_bgsSubscribed) return;
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return;
            var col = BGS_EventCollectionCS.Get(world);
            if (col == null) return;
            _onRegisterServant = OnRegisterServant;
            _onClearAllSummon = OnClearAllSummon;
            col.Evt_RegisterServantSvr += _onRegisterServant;   // 只能 +=（官方 Delegate.Combine）
            col.Evt_ClearAllSummon += _onClearAllSummon;
            _bgs = col;
            _bgsSubscribed = true;
            _eventDriven = true;
            A11yLog.Info("[SummonKeeper] ✅ 已订阅 Evt_RegisterServantSvr / Evt_ClearAllSummon"
                         + "（新毛猴到场即认领，替掉“扫全场找新毛猴”)");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SummonKeeper] 召唤注册订阅失败（1 秒对账兜底照跑）: {ex.Message}");
        }
    }

    /// <summary>② game instance 那条集子：<c>Evt_BGW_OnSummonBeKilled</c>（被打死，b1\FSummonInstance.cs:119）。</summary>
    static void SubscribeBgwEvents()
    {
        if (_bgwSubscribed) return;
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return;
            var col = BGW_EventCollection.Get(world);
            if (col == null) return;
            _onSummonBeKilled = OnSummonBeKilled;
            col.Evt_BGW_OnSummonBeKilled += _onSummonBeKilled;   // 只能 +=
            _bgw = col;
            _bgwSubscribed = true;
            _eventDriven = true;
            A11yLog.Info("[SummonKeeper] ✅ 已订阅 Evt_BGW_OnSummonBeKilled（毛猴被打死当拍对账）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SummonKeeper] 召唤被杀订阅失败（1 秒对账兜底照跑）: {ex.Message}");
        }
    }

    /// <summary>新召唤物到场（b1\FTamerRef.cs:555 发；载荷 = <c>FServantInstanceBase</c>）。
    /// <b>能当场认领</b>，所以撤掉"扫全场找新毛猴"：毛猴就按住 <c>bCantAliveTimeOver</c>，
    /// 非毛猴只按老规矩记一次 resId。到上限的收人交给紧接着的一趟 Pass（要按 SummonData 的老→新顺序数）。
    /// 注：本事件在 <c>RegisterServant</c>（b1\BGS_SummonManagerSystem.cs:47）**之前**发，
    /// 所以这一拍 <c>CollectMonkeys</c> 里可能还看不到它——下次对账会补上，按住晚几秒不影响寿命判定。</summary>
    static void OnRegisterServant(FServantInstanceBase servant)
    {
        try
        {
            if (!_enabled || servant == null) return;
            if (!_gotRegisterEvent)
            {
                _gotRegisterEvent = true;
                A11yLog.Info("[SummonKeeper] 📣 首次收到 Evt_RegisterServantSvr（新召唤物到场，事件驱动认领生效）");
            }
            int res = servant.ServantResId;
            if (!IsMonkey(res)) { NoteOtherResId(res); return; }
            if (servant.bCantAliveTimeOver == false) servant.bCantAliveTimeOver = true;   // 到场即按住
            // 顺带对一次账：到上限收人要看 SummonData 的"老→新"顺序（事件载荷没有顺序）
            _nextReconcileMs = 0;
            Pass(PassReason.Claim);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SummonKeeper] 召唤注册处理异常: {ex.Message}");
        }
    }

    /// <summary>毛猴被打死（b1\FSummonInstance.cs:119 发；载荷是**整批** FSummonInstance）。
    /// 当拍对一次账：让"毛猴减少到 N 只"这条日志与 <see cref="_lastHeldCount"/> 及时更新，
    /// 不必等下一拍对账（原来靠每秒扫描发现"变少"）。</summary>
    static void OnSummonBeKilled(FSummonInstance inst)
    {
        try
        {
            if (!_enabled) return;
            if (!_gotBeKilledEvent)
            {
                _gotBeKilledEvent = true;
                A11yLog.Info("[SummonKeeper] 📣 首次收到 Evt_BGW_OnSummonBeKilled（有毛猴被打死，当拍对账）");
            }
            _nextReconcileMs = 0;
            Pass(PassReason.Claim);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SummonKeeper] 召唤被杀处理异常: {ex.Message}");
        }
    }

    /// <summary>清场（b1\BIS_ResetActorManager.cs:60 发）：换图/复位把召唤物整体清掉。
    /// 当拍作废本地账——它们已经不在了，别把 <c>_lastHeldCount</c> 停在一个虚高的数上
    /// （否则下一条"毛猴减少到 N 只"会按错基准）。<b>不放开任何标记</b>：清场是游戏自己拆的，
    /// 我们的标记随对象一起消失。</summary>
    static void OnClearAllSummon()
    {
        try
        {
            if (!_enabled) return;
            _aliveMonkeys.Clear();
            _markHandlers.Clear();
            _lastHeldCount = 0;
            _nextReconcileMs = 0;
            A11yLog.Info("[SummonKeeper] 🗑 收到 Evt_ClearAllSummon（游戏整批清场）→ 本地毛猴账已作废");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SummonKeeper] 清场处理异常: {ex.Message}");
        }
    }

    /// <summary>③ "定身结束、寿命判定又开了"（b1\BUS_BeImmobilizedComp.cs:342 发 IsRemove=false 语义的
    /// <c>false</c>）：游戏把它翻回 false，我们若还在常驻就当场按回 true。
    /// 依据：<c>b1\BUS_SummonBehaviorComp.cs:56 servantInstance.bCantAliveTimeOver = bCantLifeOver;</c>
    /// —— 这就是"我们写的标记被翻回去"的唯一入口。只在 <see cref="_enabled"/> 时反应；
    /// 关开关那一趟本来就是"全部放开"，写入前再确认一次使开关语义不会被事件顶掉。</summary>
    static void OnMarkSummonCantLifeOver(FServantInstanceBase s, bool cantLifeOver)
    {
        try
        {
            if (cantLifeOver || !_enabled) return;      // 只认"被放开"那一半
            if (s == null) return;
            if (s.bCantAliveTimeOver) return;           // 已经在按着了 → 什么都不做（一跳收敛）
            s.bCantAliveTimeOver = true;
            A11yLog.Debug("[SummonKeeper] 定身结束把标记翻回 false → 当场按回 true");
        }
        catch { }
    }

    /// <summary>按 servant 懒订"定身结束"那条单位级事件（每只毛猴一条集子）。
    /// <c>FServantInstanceBase.ServantEventCollection</c> 是 protected（b1\FServantInstanceBase.cs:212），
    /// 所以这里用 servant 自己的 <c>Owner</c>（AActor，public，同文件 :204）取集子。
    /// 群殴模式关着时不订（零成本）；已经订过的不重订（<see cref="_markHandlers"/> 按引用记）。</summary>
    static void TrySubscribeMarkEvent(FServantInstanceBase s)
    {
        if (!_enabled || s == null) return;
        if (_markHandlers.ContainsKey(s)) return;
        try
        {
            var owner = s.Owner;
            if (owner == null || owner.IsDestroyed) return;
            var col = BUS_EventCollectionCS.Get(owner);
            if (col == null) return;
            var handler = new Del_Void_Bool(v => OnMarkSummonCantLifeOver(s, v));
            col.Evt_MarkSummonCantLifeOver += handler;   // 只能 +=（官方 Delegate.Combine）
            _markHandlers[s] = handler;
        }
        catch { }
    }

    /// <summary>mod DeInit 时调用。</summary>
    /// <remarks>只停轮询与退订，**不释放**已经按下的标记。原因：热重载（Ctrl+F5）时新实例会立刻重新接管，
    /// 这里若先放开、游戏恰好插一帧 Tick，毛猴就当场消失（用户会以为"热重载把猴子弄没了"）。
    /// 开关关着时本来就没有标记可释放；真卸载 mod 后残留的标记会被游戏自己清场（换图/复活/过场）带走。</remarks>
    public static void Stop()
    {
        _started = false;
        try { _pollTimer?.Dispose(); } catch { }
        _pollTimer = null;
        // 2026-10-12（第 1.6 条）：退订四条事件（注册/清场/被杀/定身结束）
        try
        {
            if (_bgsSubscribed && _bgs != null)
            {
                if (_onRegisterServant != null) _bgs.Evt_RegisterServantSvr -= _onRegisterServant;
                if (_onClearAllSummon != null) _bgs.Evt_ClearAllSummon -= _onClearAllSummon;
            }
            if (_bgwSubscribed && _bgw != null && _onSummonBeKilled != null)
                _bgw.Evt_BGW_OnSummonBeKilled -= _onSummonBeKilled;
        }
        catch { }
        _bgs = null;
        _bgw = null;
        _onRegisterServant = null;
        _onClearAllSummon = null;
        _onSummonBeKilled = null;
        _bgsSubscribed = false;
        _bgwSubscribed = false;
        _eventDriven = false;
        _gotRegisterEvent = false;
        _gotBeKilledEvent = false;
        _markHandlers.Clear();      // 单位级集子随单位一起没了，退订交回游戏
        A11yLog.Info("[SummonKeeper] 群殴模式轮询已停止");
    }

    /// <summary>开关入口（设置菜单与 Ctrl+X 共用，走 SettingsRegistry.SetBool → 这里）。
    /// 改完立刻在游戏线程跑一趟：开 = 当场接管场上已有的毛猴；关 = 当场放开（它们按游戏自己的流程散去）。
    /// 2026-10-12（第 1.6 条）：开的时候顺带把事件订上（订上后 1 秒表降成 5 秒对账）。</summary>
    public static void SetEnabled(bool on)
    {
        if (_enabled == on) return;   // 值没变（冷启动贴配置值 / 菜单里设同值）→ 不重复干活
        _enabled = on;
        _nextReconcileMs = 0;         // 这一趟之后紧接着还要跑第一趟
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                if (on) TryInitEvents();
                Pass(on ? PassReason.Enable : PassReason.Disable);
            });
        }
        catch (Exception ex) { A11yLog.Warning($"[SummonKeeper] 切换异常: {ex.Message}"); }
    }

    /// <summary>一趟干活：数出玩家自己的召唤物 → 毛猴按需按住/放开，其余只记一次日志。</summary>
    static void Pass(PassReason reason)
    {
        try
        {
            if (!_started) return;
            if (reason == PassReason.Periodic && !_enabled) return;

            // ── 第 1 遍：按「从老到新」收集场上还活着的毛猴 ──
            // （取值 + 过滤口径全在 CollectMonkeys 里，与菜单查询共用同一份，免得两处数出不同的数）
            if (CollectMonkeys(out var fail) < 0)
            {
                if (fail == CountFail.NoData && !_degradeLogged)
                {
                    _degradeLogged = true;
                    A11yLog.Warning("[SummonKeeper] 取不到召唤数据（GameState 的 IBGC_SummonData 为空）"
                                    + "→ 本功能自动跳过，其余功能不受影响");
                }
                return;
            }

            // ── 第 2 遍：超上限 → 收回最早的几只（关开关那一趟不收回，那是"全部放开"）──
            int over = 0;
            if (reason != PassReason.Disable && _aliveMonkeys.Count > MaxMonkeys)
            {
                over = _aliveMonkeys.Count - MaxMonkeys;
                for (int i = 0; i < over; i++)
                {
                    var s = _aliveMonkeys[i];
                    if (s.bCantAliveTimeOver) s.bCantAliveTimeOver = false;   // 先别按着了（免被下一趟又按住）
                    // Destroy() 就是游戏自己「这一只该走了」的入口（＝Evt_DestroySummonsByID 用的同一个），
                    // 它只把 ExpectPhase 置成 LifeOver —— 这条路由游戏自己的阶段机处理，**不受我们按住影响**，
                    // 所以到上限时能真的收掉（跟"关开关"那条路的区别就在这：那条走寿命判定，会被按住挡）。
                    s.Destroy();
                }
            }

            // ── 第 3 遍：留下的按住（开）/ 放开（关）──
            int held = 0;       // 当前被按住的毛猴（含已到点但被拦住没消失的）
            int changed = 0;    // 本轮真正改写标记的只数
            int released = 0;   // 本轮放开的只数

            for (int i = over; i < _aliveMonkeys.Count; i++)
            {
                var s = _aliveMonkeys[i];
                if (reason == PassReason.Disable)
                {
                    if (s.bCantAliveTimeOver) { s.bCantAliveTimeOver = false; released++; }
                }
                else
                {
                    if (!s.bCantAliveTimeOver) { s.bCantAliveTimeOver = true; changed++; }
                    if (s.bCantAliveTimeOver) held++;
                }
            }

            if (reason == PassReason.Enable && held > 0)
                SpeakAfterToggle($"已接管{held}只毛猴");
            else if (reason == PassReason.Disable && released > 0)
                SpeakAfterToggle("毛猴已收回");

            // 2026-10-12（第 1.6 条）：事件认领那一趟（Claim）不改日志口径——它复用下面那条
            // "群殴模式按住毛猴: 本轮N只"（实机对账"新毛猴到场 → 当拍按住"就看那一行），
            // 稳着的时候一行都不写（与老口径"静着不写"一致），不另加"只写不读"的备查探针。

            if (changed > 0 || released > 0)
                A11yLog.Info($"[SummonKeeper] 群殴模式{(reason == PassReason.Disable ? "放开" : "按住")}毛猴: "
                             + $"本轮{changed + released}只，当前按住{held}只");

            // 到上限收人：单独出一条日志 + 播报一句（否则玩家只听见"毛猴少了几只"，不知道为什么）
            if (over > 0)
            {
                A11yLog.Info($"[SummonKeeper] 已到上限 {MaxMonkeys} 只：收回最早的 {over} 只"
                             + $"（场上原有 {_aliveMonkeys.Count} 只 → 保留 {_aliveMonkeys.Count - over} 只）");
                SpeakAfterToggle($"毛猴已满{MaxMonkeys}只，收回最早{over}只");
            }

            // 只在「数量变化」时写日志（2026-09-24 用户要求"不需要心跳了，就变化那里写一下"）：
            // 数量不变时这里一个字都不写。原来的心跳（有毛猴时每 10 秒一条「毛猴常驻中: N 只」）
            // 已删——它一小时 360 行、占了整份日志的 12.7%，功能验证完之后没有信息量。
            // 现在两种变化各自有出处：变多 = 上面那条「本轮N只，当前按住M只」；
            // 变少 = 下面这条；掉到 0 = 再下面那条。都是"事件"驱动，静着不写。
            if (held > 0)
            {
                if (_lastHeldCount > held)
                    A11yLog.Info($"[SummonKeeper] 毛猴减少到 {held} 只（被打死或游戏自己清场）");
                _lastHeldCount = held;
            }
            else if (_lastHeldCount > 0)
            {
                _lastHeldCount = 0;
                A11yLog.Info("[SummonKeeper] 场上已无毛猴（被打死或游戏自己清场）");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SummonKeeper] 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ── 清点（共用口径）──────────────────────────────────────────────────────

    /// <summary>数出玩家自己场上**还活着**的毛猴，按「年龄从老到新」填进 <see cref="_aliveMonkeys"/>，
    /// 返回只数；返回 -1 = 没数成，原因见 <paramref name="fail"/>。**必须在游戏线程调用**。
    ///
    /// 「什么算一只活毛猴」的口径**只写在这一处**（resId 白名单 + 没在走消失/已死/已销毁）——
    /// 常驻/收人（<see cref="Pass"/>）与菜单查询（<see cref="QueryCountForMenu"/>）共用，
    /// 免得"菜单报的数"和"实际被按住的数"对不上（那种不一致最难查）。
    ///
    /// instances 的顺序 = 施法顺序（越靠前越老）：游戏把每次施法 new 出来的 FSummonInstance
    /// **追加**进这个 list，只有"整批都没了"才 Remove，所以顺序始终是老→新（见类注释 ⑥）。</summary>
    static int CollectMonkeys(out CountFail fail)
    {
        fail = CountFail.None;
        _aliveMonkeys.Clear();

        var player = WkUtils.GetControlledPawn();
        if (player == null || player.IsDestroyed) { fail = CountFail.NoPlayer; return -1; }

        var data = BGU_DataUtil.GetGameStateReadonlyData<IBGC_SummonData, BGC_SummonData>(player);
        if (data == null) { fail = CountFail.NoData; return -1; }

        string guid = BGU_DataUtil.GetActorGuid(player);
        if (string.IsNullOrEmpty(guid)) { fail = CountFail.NoGuid; return -1; }

        data.GetSummonInstancesBySummoner(guid, out var instances);
        if (instances == null) { fail = CountFail.NoInstances; return -1; }

        for (int i = 0; i < instances.Count; i++)
        {
            var inst = instances[i];
            if (inst == null) continue;
            var servants = inst.ServantInstances;
            if (servants == null) continue;

            for (int j = 0; j < servants.Count; j++)
            {
                var s = servants[j];
                if (s == null) continue;

                int res = s.ServantResId;
                if (!IsMonkey(res))
                {
                    NoteOtherResId(res);
                    continue;
                }

                // 已经在走消失/已死/已销毁的：不算数也不碰（按住了也回不来，反而可能打断消失流程）
                var phase = s.ActualPhase;
                if (phase == EServantPhase.LifeOver || phase == EServantPhase.Dead || phase == EServantPhase.Destroyed)
                    continue;

                _aliveMonkeys.Add(s);
                // 2026-10-12（第 1.6 条）：懒订"定身结束把标记翻回去"那条单位级事件
                // （发点 b1\BUS_BeImmobilizedComp.cs:342，写点 b1\BUS_SummonBehaviorComp.cs:56）。
                // 群殴模式关着时本函数直接不订（TrySubscribeMarkEvent 第一句就返回）。
                TrySubscribeMarkEvent(s);
            }
        }
        return _aliveMonkeys.Count;
    }

    // ── 对外查询：设置菜单里的「查询毛猴数量」（2026-09-24 用户需求）──────────────
    // 由来：用户想知道"我现在有几只毛猴"，原来只有按 Ctrl+F5 热重载、听那句「已接管N只毛猴」
    // 反推（热重载播报里碰巧带了只数，等于拿副作用当查询用）。现在设置菜单「战斗辅助」组里
    // 「群殴模式」正下方多了一条「查询毛猴数量」，两条路都能听到数：
    //  · ↑↓ 光标停到这一条上 → 自动念（排队式，接在"5/9，查询毛猴数量"后面，连成一句）
    //  · 按回车 → 再念一遍（抢断式，用户此刻只想听那个数）
    // 两个关键点（都是这个菜单环境的硬约束，写下来免得以后踩）：
    //  · 菜单的按键处理跑在**按键钩子线程**（KeyBindings → SettingsMenu），读游戏对象必须投到
    //    游戏线程，所以这里走 FThreading.RunOnGameThread（同 NavMenu/BagSubTabAnnouncer 的做法）。
    //  · 设置菜单开着时全局静音闸是 ON（SettingsMenu.Open 里置的，用来挡战斗/掉落那些噪声），
    //    菜单自己的播报一律 bypassSuppress:true —— 不然后门没走，这句话会被自己人闸掉，
    //    表现就是"按了回车没声"（＝功能不存在）。
    //
    // 与开关无关：**不需要先开群殴模式**，关着的时候照样数得准（白名单过滤跟开关不搭界），
    // 只是播报里会说明"群殴模式没开"，提醒这些毛猴到点会自己消失。
    // 只读：这条路不写游戏对象、不动寿命标记，纯数数（唯一写入是 _seenOtherResIds 那句一次性日志）。

    /// <summary>设置菜单入口（回车）：清点并播报当前毛猴数量，**抢断式**念（用户此刻只想听这个数）。</summary>
    public static void QueryCountForMenu() => QueryCount(interrupt: true);

    /// <summary>设置菜单入口（光标停到条目上就自动跑，见 <see cref="SettingDef.FocusAction"/>）：
    /// 同一份清点，但**排队式**念 —— 菜单刚念完"5/9，查询毛猴数量"，这句接在后面正好连成一句，
    /// 抢断式会把它从中间切掉。</summary>
    public static void QueryCountOnFocus() => QueryCount(interrupt: false);

    static void QueryCount(bool interrupt)
    {
        try
        {
            A11yLog.Info($"[SummonKeeper] 菜单查询毛猴数量：已投递游戏线程（{(interrupt ? "回车抢断" : "选中排队")}）");
            FThreading.RunOnGameThread(() => SpeakCountNow(interrupt));
        }
        catch (Exception ex)
        {
            // 投递都失败了（游戏线程不在/关卡卸载中）：也得让用户听见一句，否则"按了没反应"没法判断
            A11yLog.Warning($"[SummonKeeper] 菜单查询投递失败: {ex.Message}");
            SpeakMenu("查不到毛猴数量：游戏线程没响应", true);
        }
    }

    /// <summary>游戏线程里数一遍并念出来。数不成也要出声（让用户分清"没数成"和"没听见"）。</summary>
    static void SpeakCountNow(bool interrupt)
    {
        try
        {
            int n = CollectMonkeys(out var fail);
            if (n < 0)
            {
                switch (fail)
                {
                    case CountFail.NoPlayer: SpeakMenu("现在不在游戏里，数不了毛猴", interrupt); break;
                    case CountFail.NoData: SpeakMenu("读不到召唤数据，数不了毛猴", interrupt); break;
                    default: SpeakMenu("查不到毛猴数量", interrupt); break;
                }
                A11yLog.Warning($"[SummonKeeper] 菜单查询失败: {fail}");
                return;
            }

            // 播报口径（短、先说数、再说有没有常驻）：用户要的就是那个数，别的都是附注。
            // 到上限那句顺带提示"再吹就收最早的"，跟 Pass 里收人时播报的口径对得上。
            string text;
            if (n == 0) text = "场上没有毛猴";
            else if (!_enabled) text = $"当前毛猴 {n} 只，群殴模式没开";
            else if (n >= MaxMonkeys) text = $"当前毛猴 {n} 只，已到上限";
            else text = $"当前毛猴 {n} 只，都在常驻";

            A11yLog.Info($"[SummonKeeper] 菜单查询结果: 毛猴 {n} 只（群殴模式{(_enabled ? "开" : "关")}，上限 {MaxMonkeys}）");
            SpeakMenu(text, interrupt);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SummonKeeper] 菜单查询异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>菜单查询专用播报：走后门绕过静音闸（菜单开着时静音闸是 ON，见 <see cref="A11yTolk.Suppressed"/>）。
    /// <paramref name="interrupt"/> = true（回车）抢断念；false（选中即查）排队接在条目名后面。</summary>
    static void SpeakMenu(string text, bool interrupt)
    {
        try { A11yTolk.Speak(text, interrupt: interrupt, bypassSuppress: true); }
        catch (Exception ex) { A11yLog.Warning($"[SummonKeeper] 菜单播报异常: {ex.Message}"); }
    }

    static bool IsMonkey(int res)
    {
        for (int i = 0; i < MonkeyResIds.Length; i++)
            if (MonkeyResIds[i] == res) return true;
        return false;
    }

    /// <summary>见过的非毛猴召唤物（每个 resId 只记一次）：真机上核对「哪些召唤物被我们放过了」。</summary>
    static void NoteOtherResId(int res)
    {
        if (res == 0 || _seenOtherResIds.Contains(res)) return;
        _seenOtherResIds.Add(res);
        A11yLog.Info($"[SummonKeeper] 见到召唤物 resId={res}（非毛猴，不接管）");
    }

    /// <summary>开关动作的补充播报：接在设置项自己的「群殴模式：开/关」后面念（interrupt=false，不抢断）。
    /// 只在「真的接管了 / 真的收回了」时才出声——冷启动贴配置值时场上没毛猴，不会出声。</summary>
    static void SpeakAfterToggle(string text)
    {
        try { A11yTolk.Speak(text, interrupt: false); }
        catch (Exception ex) { A11yLog.Warning($"[SummonKeeper] 播报异常: {ex.Message}"); }
    }
}
#endif
