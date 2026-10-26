using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 战斗闸门（2026-08-21 用户需求，同日扩展）：原先玩家进入战斗期间禁用 左/上/右 三个辅助键，
/// 只保留下键（怪物扫描 + 锁定导航），避免战斗按键误触发辅助播报。
///
/// <para><b>2026-10-07（盲人玩家反馈）：「闸门」这一层整段撤掉</b>——玩家原话
/// 「移除战斗状态对声呐信标的限制和对扫描建筑和交互物的限制，扫描不需要多按一次按键」。
/// 键盘的 O/U 战斗静默、手柄左/上/右 的"先按一下武装"（含三击分支）、RouteFollower 跟随循环的
/// 战斗整轮静默（声呐跟着停）全部删除。现在战斗中与战斗外是同一套规矩。
/// <b>本类继续存在也继续跑</b>，理由只有一个：它是全项目"这算不算一场战斗"的唯一判据，
/// 现在有三处在读它——① <c>A11yMod/Patches/CloudMoveGate</c> 的"战斗中不招云/不落云"；
/// ② 诊断日志（进/出战斗各一行，供玩家反馈时对时间轴）；
/// ③ <see cref="CombatTracker"/>（「战斗追踪」，2026-10-08 加：进战斗且场上找得到 Boss 时
/// 每 3 秒报一次 Boss 的方位和距离）。
/// （③ 那个位置原来站的是 <c>NavMenu</c> 那条战斗中每 3 秒的锁定目标雷达——2026-10-08 用户要求撤掉
/// 「它得先锁一只怪、一锁就连带起导航，只想听方位不值当」，当天换成了不装锁槽、不起导航的
/// 「战斗追踪」，见 <c>NavMenu</c> 里那段墓碑注释。）
/// 想恢复旧闸门：照 git 历史里 2026-10-07 之前那版把各处的 <c>CombatGate.IsActive</c> 判定加回去
/// （测试对账表里也留着旧口径的验收条）。</para>
///
/// 覆盖两类战斗：Boss/头目战（PlayerInBossBattle）与普通小怪混战（IsInBattle）。
/// LT 已无 mod 绑定（交互物扫描/导航迁至右键）；LT+任意键组合静默是 XInputPoller 的
/// 独立机制，与战斗闸门无关、全天候生效。
///
/// 检测信号（游戏官方口径，反编译实锤 + docs/idea/hud-system-analysis.md）：
///   BUC_UnitBarInfoData.IsInBattle —— 每个战斗单位"仇恨交战"标志，游戏每帧维护
///   （BUS_UnitBarInfoComp.TickIsInBattle，OnUIPageTickImpl 内调用），小怪/Boss 同源。
///   BUC_UnitBarInfoData.PlayerInBossBattle —— 游戏每帧把玩家数据里的"是否 Boss 战"
///   （IsInBossBattle = HUD 顶部 Boss/头目 大血条正在显示）同步到每个战斗单位的血条数据上。
///   首选读玩家自己的标志；读不到则退一步扫场上怪物（WorldEntityScanner.GetEnemyActors，
///   已过滤尸体）：PlayerInBossBattle 任意单位带真 = Boss 战；IsInBattle 任意单位（含
///   EnemyBar 小怪）带真 = 普通交战。
///
/// 1.5 秒粘滞：脱战/仇恨丢失短暂抖动不误恢复按键（Boss 转阶段、小怪拉脱都覆盖）。
/// 2026-08-30：3 秒 → 1.5 秒（用户实测脱战恢复太慢）。
/// 2026-09-20 扩口径（第六章花果山"没血条的天兵"）：花果山的犬天兵（resId=1888）血条数据组件在，
/// 但整条数据没被游戏点亮（BarType=None、血量 0、IsInBattle=False），血条口径判敌判交战全失灵——
/// 打起来不进战斗、下键还说"附近没有怪物"。现在敌人列表补上游戏口径 BGUIsEnemyTeam/BGUIsUnitDead，
/// 交战判据补上 BGUIsUnitInBattle 兜底（探针实锤：犬天兵肉搏时=True，友方猪八戒也 True，
/// 所以它只当"是否在打"，敌我仍由列表保证）。1~5 章条型正常的单位行为一字未变。
/// 2026-08-22：进入战斗不再终止导航——NavMenu 只退菜单（OnCombatStarted），
/// RouteFollower 跟随循环看到本闸自行整轮静默（线程保活），脱战自动续上。
/// <b>两处都已在 2026-10-07 撤掉</b>（见类注释）；本类现在只负责"算不算一场战斗"这个事实本身。
/// 游戏线程轮询（SceneMonitor.OnTick 驱动，内部 1 秒节流）；IsActive 为 volatile，
/// 读它的都是游戏线程（CloudMoveGate / 诊断日志 / CombatTracker；2026-10-08 前还有 NavMenu 雷达）。
/// 进入/退出只写日志不播报——战斗正是要安静的时候。
///
/// 2026-09-19 豁免单位（第六章凤翅将军）：它一靠近游戏就进 Boss 战，可它根本不是"要打的架"
/// （骑上去抓触须的坐骑），战斗静默反而把抓它那几秒全废——右键要"两短一长"才锁得上，它早飞了。
/// 现在判战斗时把它排除：敌人 + 带交互数据 + 游戏名里带"蟋蟀"（游戏叫它"蟋蟀击杀点"）三条同时满足
/// 才算豁免；认不出来照旧按战斗算（宁慢不错）；混战（还有别的怪在打你）也照旧算战斗。
/// 2026-09-19 二改（首版实测无效）：首版把"只有蟋蟀带着 Boss 战标志"和"一个单位都没认领标志"
/// 一起返回，调用方看到这个值就走了"认不出 → 照旧算 Boss 战"的兜底，豁免被吃掉——日志里
/// 🦗 行和 ⚔️ 行打在同一毫秒就是铁证。现在认人结果分三态（Unknown/Real/ExemptOnly），
/// 只有蟋蟀 → 直接放行；真认不出时才兜底算战斗（唯一例外：身边 200 米内有蟋蟀 → 也算它干的）。
/// 每次判到"有单位带 Boss 战标志"还会按 10 秒节流写一行 🔎 诊断，把单位名和是否豁免记进日志。
/// 2026-09-20 环境生物豁免（用户实测：2.0 神之猎场猎物兔子/鹤/鹿/鸡/犀牛/乌龟）：这批生物有血条数据
/// 组件（于是进了敌人列表、下键也扫得到），但游戏里**打不了也打不着**，只丰富环境；它们一靠近
/// 就把 mod 推进小怪战斗闸门 → 跑图时 左/上/右 静默、导航被暂停。判据两条任一命中即豁免：
/// ① 已知猎物单位ID（EnemyTracker.IsAmbientPrey，4180~4185，精确）；② 游戏口径敌我
/// （BGUIsEnemyTeam(玩家,它)=false，通用）。真怪两条都不命中，行为一字不变。
/// 2026-09-29 机关单位豁免（用户实机：火焰山环道那个滚来滚去的大铁球 resId 4499）：它跟猎物相反，
/// **会打人**，但属于"沿路机关"——一路滚过来、人只要在道上就一直在交战圈里，闸门一进，
/// 导航被暂停，用户就是卡在"没法顺着导航冲过这段路"。于是把它一并放进
/// <see cref="EnemyTracker.IsAmbientPrey"/> 那张 ID 表（精确到单位ID，零误伤）：
/// 不计战斗、十字键与导航照常；它该撞你还是撞你（豁免的只是"算不算一场战斗"）。
/// </summary>
public static class CombatGate
{
    /// <summary>战斗进行中（volatile：XInputPoller 线程读，游戏线程写）。</summary>
    public static volatile bool IsActive;

    /// <summary>**2026-10-26 第二轮（用户口径：撤掉"定期核对"）：本类不再有任何周期性动作。**
    /// <para>上一版（c80d254）在这里留过一个 <c>CheckActiveLive()</c>——镜头泵每 30ms 来问一次，
    /// 内部按 500ms 节流去看"当初顶住闸门的那个单位还在不在"。用户当场指出那还是周期性的东西，
    /// 而且必须有人来问才生效（镜头泵不在跑就等于没有）。整段已删除，换成**订游戏自己的
    /// "这个单位没了"的三条通知**（见 <see cref="SubscribeUnitSignals"/>）：
    ///   · <c>Evt_BGS_UnitLeaveBattle</c>——某单位脱战（发点 BUS_BattleStateComp.cs:1572）；
    ///   · <c>Evt_BGW_BeKilled</c>——某单位被打死（发点 BUS_DeadComp.cs:611）；
    ///   · <c>Evt_NotifyActorDestroy</c>——某单位彻底消失（发点 BIS_GlobalActorManager.cs:188）。
    /// 三条都只在**闸门亮着**时触发一次重算：零定时器、零全场枚举、零"有人来问才干活"。</para>
    /// <para>为什么非它们不可（2026-10-26 碧水洞实机排查，17:11 那一场）：玩家级的脱战边沿
    /// <c>Evt_NotifyPlayerLeaveBattle</c> 在"整包怪被一波带走"时**根本不发**——玩家身上那两张
    /// 名字表是 <c>BUC_BattleStateData.TickForValidUnit</c>（:119）静默清理的，清完不调
    /// <c>NotifyBattleStateChange</c>，于是玩家名义上脱战了、游戏一声不响。那一局闸门从
    /// 17:11:02 一直挂到 17:17 之后（日志里再没有一行「🕊️ 战斗结束」），自动转视角当然回不来。</para></summary>

    /// <summary>当前战斗层级（日志区分用）。</summary>
    enum CombatKind { None, Boss, Regular }

    /// <summary>脱战粘滞时长（毫秒）：最后确认交战超过此时长才恢复按键。
    /// 2026-08-30：3000 → 1500（用户实测脱战恢复太慢）。</summary>
    const int HYSTERESIS_MS = 1500;

    /// <summary>刷新节流（毫秒）：OnTick 每 2 秒驱动，节流后约 1 秒一次。</summary>
    const int POLL_INTERVAL_MS = 1000;

    /// <summary>豁免单位日志节流（毫秒）：蟋蟀在场时每 10 秒最多写一行，不刷屏。</summary>
    const int EXEMPT_LOG_INTERVAL_MS = 10000;

    /// <summary>"认不出是谁挑事"时，判定附近豁免单位（蟋蟀）的半径（米）。蟋蟀会飞、巡逻范围大，给得宽松。</summary>
    const double EXEMPT_NEARBY_RADIUS_M = 500.0;

    // ════════════════ 2026-10-12：事件驱动（第 1.1 + 1.5 条）════════════════
    // 替掉什么：① 1.1 那笔"认 Boss 就 cached:false 全量枚举 + 2 秒节流"（原 FRESH_BOSS_SCAN_MS，
    //   这里连同 _lastFreshBossScanMs 一起删除）；② 1.5 进/出战斗只能靠 1 秒轮询自己算。
    // 依据（反编译实锤，行号见 docs 与本次报告）：
    //   · 游戏口径"正在 Boss 战"就是 BossBarInfo.Count != 0
    //     —— b1\BPC_BattleMainInfoData.cs:160-163 IsInBossBattle() { return BossBarInfo.Count != 0; }
    //     ⚠ 这个游戏口径**只认 Boss 条**：头目/精英条进的是并列的另一张表 EliteBarInfo
    //     （b1\BPC_BattleMainInfoData.cs:41），所以 IsInBossBattle() 对头目战恒 false、
    //     头目单位的 PlayerInBossBattle 也就恒 false。2026-10-12 第三轮实机（打广智：
    //     头目条 07:31:53.596 亮起、事件也收到了，可闸门整场没进战斗、战斗追踪一声不响）
    //     就是踩在这里——**事件补了，判据却没把 EliteBarInfo 算进去**。本类读表一律
    //     "Boss 表 + 头目表"两张一起读（见 ReadBossBarActive / ResolveBossBarActors）。
    //   · 那张表在哪：b1\BPC_BattleMainInfoData.cs:38（GSBindList<UnitBarInfo> BossBarInfo）、
    //     接口 b1\IBPC_BattleMainInfoData.cs:10；取法是玩家控制器上的
    //     BGU_DataUtil.GetReadOnlyData<BPC_BattleMainInfoData>(控制器)
    //     —— 游戏自己在 b1\BUS_UnitBarInfoComp.cs:139 取的就是同一个数据对象。
    //   · 增删事件：b1\GSBindList.cs:67（OnAdd）/ :69（OnRemove）；游戏 HUD 也是订这两条
    //     —— B1UI.GSUI\BI_UnitBarListCS.cs:70-71。
    //   · 写点：b1\BPS_BattleMainInfoComp.cs:325（加）/ :334、:127（删），
    //     分别由 :528 Evt_SetBossBar（**带 actor 载荷**）与 b1\BUS_UnitBarInfoComp.cs:203
    //     Evt_TryRemoveBossBarInfo 驱动。
    //   · 进/出战斗边沿：b1\BGW_EventCollection.cs:1500/1504，发点
    //     b1\BGS_GlobalBattleStateSystem.cs:116/164（被 BGUChr.IsPlayerControlled() 守着）；
    //     官方订阅 B1UI.GSUI\BIS_BossRushBattleManager.cs:40/42。
    // 坑（写在最前面，改代码前先读）：
    //   · 事件只能 += 不能 = （官方用 Delegate.Combine，见 :40/42 那两行）。
    //   · 游戏的 IsInBattle 是"仇恨标志"（远处怪亮血条也置位），**不能**拿它当判据；
    //     BUS_UnitBarInfoComp.TickIsInBattle（:265）是 private void，订不了。
    //   · ExemptOnly/Unknown 三态与 1.5 秒粘滞是 mod 自己的政策，事件不带距离也不带单位，
    //     事件到了只当"可能要变"的敲门砖，判据仍按老口径现算。
    //   · 订阅成功后**立刻按老办法跑一次**（读者把静态表清过一次，不等事件也不能缺状态）。
    static BPC_BattleMainInfoData? _bossBarData;          // 已订的那张表（换图后游戏换对象 → 引用不同即重订）
    static bool _bossBarSubscribed;
    static BGW_EventCollection? _battleEvents;            // 全局事件集（进/出战斗）
    /// <summary>进/出战斗边沿（全限定：<c>Del_Void</c> 在 <c>b1.EventDelDefine</c> 与 <c>B1UI.GSUI</c> 里同名，
    /// 不写全名会 CS0104）。</summary>
    static b1.EventDelDefine.Del_Void? _onPlayerInBattle;
    static b1.EventDelDefine.Del_Void? _onPlayerLeaveBattle;
    static Action<UnitBarInfo>? _onBossBarAdd;             // b1\GSBindList.cs:67 OnAdd
    static Action<int, UnitBarInfo>? _onBossBarRemove;     // b1\GSBindList.cs:69 OnRemove
    /// <summary>头目那张表（<c>EliteBarInfo</c>）的增删——2026-10-12 第三轮实机补。
    /// 它和 Boss 表是**两张并列的表**（b1\BPC_BattleMainInfoData.cs:38/41），
    /// 写点 b1\BPS_BattleMainInfoComp.cs:OnSetEilteBar（加/删），由 :533 Evt_SetEilteBar 驱动。</summary>
    static Action<UnitBarInfo>? _onEliteBarAdd;
    static Action<int, UnitBarInfo>? _onEliteBarRemove;
    static bool _battleEventsSubscribed;
    /// <summary>③ 血条亮起/灭掉那两条事件（Boss + 头目），2026-10-12 补，见 <see cref="SubscribeBarActiveEvents"/>。</summary>
    static BPS_GSEventCollection? _barEvents;
    static b1.EventDelDefine.Del_SetBossBar? _onSetBossBar, _onSetEilteBar;
    static bool _barEventsSubscribed;
    static bool _eventDriven;                             // 任一订阅成功即为真（Poll 早退 + SceneMonitor 闸门）
    static bool _gotBossBarEvent;                         // 第一次真收到 Boss 条增删（实机对账一行 Info）
    static bool _gotBattleEdgeEvent;                      // 第一次真收到进/出战斗边沿（同上）

    // ════════════════ 2026-10-26 第二轮：单位级"没了"的三条通知 ════════════════
    // 见上面 IsActive 那段长注释（为什么玩家级的脱战边沿靠不住）。三条各自独立订阅、
    // 各自失败各自兜底；任何一条订上都不改变判据，只多一个"该重算一次了"的时机。
    /// <summary>单位级事件集（<c>Evt_BGS_UnitLeaveBattle</c> 所在的那张，与 AttackAlert
    /// 订 <c>Evt_BGS_UnitInBattle</c> 是同一张、同一个取法：<c>BGS_EventCollectionCS.Get(ctx)</c>）。</summary>
    static BGS_GSEventCollection? _unitEvents;
    /// <summary>某单位脱战（载荷 = 单位 GUID + BattleInfoExtendID）；<c>Del_Void_StringInt</c>，
    /// 声明 b1\BGS_EventCollectionCS.cs:1011。</summary>
    static b1.EventDelDefine.Del_Void_StringInt? _onUnitLeaveBattle;
    static bool _unitEventsSubscribed;
    /// <summary>击杀 + 单位彻底消失（都挂在 <c>BGW_EventCollection</c> 上，与进/出战斗边沿同一张集）。
    /// 击杀载荷 <c>(victim, attacker)</c>（声明 b1\BGW_EventCollection.cs:1334，
    /// DefeatSpeaker 已在用、16:55:35 实机验证过）；消失载荷只有 GUID（:671）。</summary>
    static BGW_EventCollection? _goneEvents;
    static b1.EventDelDefine.Del_Void_ActorActor? _onUnitKilled;
    static b1.EventDelDefine.Del_Void_String? _onActorGone;
    static bool _goneEventsSubscribed;
    static bool _gotUnitLeaveEvent;                       // 第一次真收到（实机对账各一行 Info）
    static bool _gotUnitKilledEvent;
    static bool _gotActorGoneEvent;

    /// <summary>本支轮询是否已被游戏事件接管（SceneMonitor 的 2 秒心跳据此给全场枚举上闸）。
    /// 订阅成功即真；失败保持 false → 老路径原样兜底，功能不会因为事件挂不上而消失。</summary>
    public static bool EventDriven => _eventDriven;
    /// <summary>2026-10-12 用：本类是否已经跑过至少一次"事件驱动的状态判定"（实机对账用）。</summary>
    static bool _eventPathUsed;
    /// <summary>最近一次写"豁免单位"日志的时刻。</summary>
    static long _lastExemptLogMs;
    /// <summary>最近一次写"Boss 战标志单位"诊断日志的时刻。</summary>
    static long _lastDiagLogMs;

    /// <summary>小怪交战距离门槛（3D 米）：超过此距离的仇恨不计战斗。
    /// 用 3D（含高低差）是因为这个 bug 正是"独木桥下/水潭里"的高度差场景；阈值可调。</summary>
    const double COMBAT_ENGAGE_DISTANCE_M = 30.0;

    static long _lastSeenInBattleMs;
    static long _lastPollMs;
    /// <summary>上一拍的状态（只有本类写；"变没变"靠它判，状态日志也只在这个边沿写一行）。</summary>
    static bool _prevActive;

    /// <summary>刚被击败的 Boss/头目（2026-10-12）。事件驱动之后战斗判定"只在事件来时重算"，
    /// 而被击败那一拍它的血条数据仍然报"在交战"、尸体还会在敌人缓存里留一会儿
    ///（实机牯护院死后 21 秒才从缓存里消失）——重算一旦落在这一段窗口里，闸门就会一直挂着
    /// "在战斗中"下不来，直到下一个事件（可能永远不来）。所以击杀当拍把死者记这儿，
    /// 重算时按引用跳过，<see cref="KilledIgnoreMs"/> 过后自动失效。</summary>
    static readonly List<(AActor Actor, long Until)> _recentlyKilled = new();
    /// <summary>死者"不算数"的时长：比死亡动画加尸体消失（实机 21 秒里前 ~1 秒是关键窗口）宽得多。</summary>
    const int KilledIgnoreMs = 8000;

    /// <summary>游戏线程轮询（SceneMonitor.OnTick 调用，内部自带节流与异常保护）。
    /// <b>2026-10-12 起：订阅上游戏事件后这里整支早退</b>——进/出战斗的边沿由游戏喊
    /// （Evt_NotifyPlayerInBattle / Evt_NotifyPlayerLeaveBattle），Boss/头目血条表的增删由
    /// BossBarInfo / EliteBarInfo 的 OnAdd/OnRemove 喊，再不需要每 2 秒"读玩家 Boss 标志 + 枚举全场认人"。
    /// 早退一律留兜底：事件没订上（_eventDriven=false）时老路径一字未改照跑——
    /// 认不出 Boss 那笔全量枚举也就只在这种情况下发生。</summary>
    public static void Poll()
    {
        var now = (long)Environment.TickCount;
        if (now - _lastPollMs < POLL_INTERVAL_MS) return;
        _lastPollMs = now;
        try
        {
            if (!GameState.IsInGame)
            {
                _lastSeenInBattleMs = 0;
                SetActive(false, CombatKind.None);
                return;
            }

            // 兜底语义保持不变：先尝试补订（世界起来前订不上、换图后事件集换对象都靠这里）。
            // 订阅本身是幂等的，订上之后这一句只做两次引用比对。真正的早退在下一行。
            TryInitSubscriptions();

            // ── 2026-10-12 事件驱动早退（第 1.1 + 1.5 条）──
            // 订上了就交给事件：进/出战斗的边沿、Boss 条的增删都会当场把状态算出来。
            // 这里不再枚举任何东西；SceneMonitor 那支 2 秒心跳也靠 EventDriven 给全场枚举上闸。
            //
            // 2026-10-26 修「调息后闸门永不下线」时**没有**在这里加轮询：那次先塞了个 500ms
            // 的"廉价核对"塞在读路径上，用户当场指出那还是周期性的东西——已撤（见上面 IsActive
            // 那段注释），现在改成订游戏的"单位脱战/死亡/消失"三条通知（SubscribeUnitSignals）。
            // 定时重算会让 2026-10-12 那次"退掉全场枚举"白做。
            if (_eventDriven) return;

            // ── 以下为兜底老路径（与 2026-10-12 之前逐字相同）──
            var kind = ReadCombatKind();
            if (kind != CombatKind.None)
            {
                _lastSeenInBattleMs = now;
                SetActive(true, kind);
            }
            else if (IsActive && now - _lastSeenInBattleMs >= HYSTERESIS_MS)
            {
                SetActive(false, CombatKind.None);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[CombatGate] 轮询异常: {ex.Message}");
        }
    }

    /// <summary>事件敲门砖：进/出战斗边沿或 Boss 条增删到了 → 当场按老口径算一次状态。
    /// 判据（30 米门槛、蟋蟀/环境猎物豁免、三态认人、1.5 秒粘滞）一个字没改——
    /// 事件不带距离也不带单位，它只是"现在可能要变"的通知，结论仍由 <see cref="ReadCombatKind"/> 现算。</summary>
    static void EvaluateNow()
    {
        try
        {
            if (_eventPathUsed == false)
            {
                _eventPathUsed = true;
                A11yLog.Info("[CombatGate] ✅ 事件驱动已接管战斗判定（全场枚举只在日志/兜底路径上出现）");
            }
            if (!GameState.IsInGame)
            {
                _lastSeenInBattleMs = 0;
                SetActive(false, CombatKind.None);
                return;
            }
            long now = Environment.TickCount;
            var kind = ReadCombatKind();
            if (kind != CombatKind.None)
            {
                _lastSeenInBattleMs = now;
                SetActive(true, kind);
            }
            else if (IsActive)
            {
                // 2026-10-12：事件路径**当场落闸**，不等 1.5 秒粘滞。
                // 粘滞原来是给"轮询"防抖的（2 秒一拍之间抖一下不算脱战），可它要生效必须有
                // "下一次重算"——事件路径没有下一次：实机 06:39:55 牯护院被打死那一拍，
                // 重算时尸体还报"在交战" → 判成在战斗，之后再没事件来，闸门就一直挂着。
                // 代价：真抖一下（Boss 转阶段那种）会多一进一出两行日志；2026-10-07 起这道闸
                // 已经不再挡任何按键，抖动的后果仅此而已。
                SetActive(false, CombatKind.None);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[CombatGate] 事件判定异常: {ex.Message}");
        }
    }

    /// <summary>有单位被打死：记下死者并当场重算一次。为什么非要它不可：见 <see cref="_recentlyKilled"/>——
    /// "尸体还算在交战"这段窗口里如果没人重算，闸门会一直挂着；这条通知正好在击杀那一毫秒到。
    /// <para>2026-10-26 起有两个调用口：<see cref="WkAccess.BM.Battle.DefeatSpeaker"/> 只转 Boss/头目，
    /// 本类自己订的 <c>Evt_BGW_BeKilled</c> 覆盖全部单位（小怪被杀也算——那正是碧水洞卡住的那一场）。
    /// 同一次死亡两条路都到也不怕：这里先查"是不是已经记过"，记过就不再重复入表。</para></summary>
    public static void NotifyUnitKilled(AActor victim)
    {
        try
        {
            if (victim == null) return;
            RememberKilled(victim);
            EvaluateNow();
        }
        catch { }
    }

    /// <summary>把死者记进"刚死的别算数"名单（同一次死亡被两条路各转一次也只记一笔）。</summary>
    static void RememberKilled(AActor victim)
    {
        if (victim == null) return;
        long now = Environment.TickCount;
        for (int i = _recentlyKilled.Count - 1; i >= 0; i--)
        {
            var (a, until) = _recentlyKilled[i];
            if (until <= now || a == null || a.IsDestroyed) _recentlyKilled.RemoveAt(i);
            else if (ReferenceEquals(a, victim)) return;   // 已经记过
        }
        _recentlyKilled.Add((victim, now + KilledIgnoreMs));
    }

    /// <summary>这只单位最近刚被打死（还在 <see cref="KilledIgnoreMs"/> 窗口里）→ 重算时不算它。</summary>
    static bool IsRecentlyKilled(AActor actor)
    {
        if (_recentlyKilled.Count == 0) return false;
        long now = Environment.TickCount;
        for (int i = 0; i < _recentlyKilled.Count; i++)
        {
            var (a, until) = _recentlyKilled[i];
            if (until > now && ReferenceEquals(a, actor)) return true;
        }
        return false;
    }

    /// <summary>场景切换复位（PreLoadMap 时调用）：防交战标志跨图残留导致按键长期禁用。
    /// 2026-10-12：顺手放开对旧图那张 Boss 表/全局事件集的引用（游戏会换新对象，TryInitSubscriptions
    /// 发现引用不同会自己重订）。<b>不动 <see cref="_eventDriven"/></b>：换图后没订上新表之前，
    /// 兜底老路径照跑，不会出现"事件没了、轮询也停了"的空窗。</summary>
    public static void Reset()
    {
        _lastSeenInBattleMs = 0;
        _lastPollMs = 0;
        _bossBarData = null;
        _bossBarSubscribed = false;
        _battleEvents = null;
        _battleEventsSubscribed = false;
        _barEvents = null;
        _barEventsSubscribed = false;
        _unitEvents = null;          // 2026-10-26：单位级事件集换图也换对象
        _unitEventsSubscribed = false;
        _goneEvents = null;
        _goneEventsSubscribed = false;
        _recentlyKilled.Clear();   // 旧图的单位引用不跨图留（新图另有新对象）
        SetActive(false, CombatKind.None);
    }

    /// <summary>热重载/卸载退订（2026-10-12 新增）。
    /// <b>需要 ModMain.DeInit 加一行 <c>CombatGate.Stop();</c></b>（ModMain 不在本次改造名单里，
    /// 这里只把入口留出来；不加也能跑——下次 SceneMonitor.OnTick 会重订，
    /// 代价是旧程序集那条回调可能多挂一轮）。</summary>
    public static void Stop()
    {
        try { UnsubscribeBossBarList(); } catch { }
        try { UnsubscribeBarActiveEvents(); } catch { }
        try { UnsubscribeUnitSignals(); } catch { }
        if (_battleEventsSubscribed && _battleEvents != null)
        {
            try
            {
                if (_onPlayerInBattle != null) _battleEvents.Evt_NotifyPlayerInBattle -= _onPlayerInBattle;
                if (_onPlayerLeaveBattle != null) _battleEvents.Evt_NotifyPlayerLeaveBattle -= _onPlayerLeaveBattle;
            }
            catch { }
        }
        _onPlayerInBattle = null;
        _onPlayerLeaveBattle = null;
        _battleEvents = null;
        _battleEventsSubscribed = false;
        _eventDriven = false;      // 热重载后由新实例重订；没订上之前老路径兜底
        _eventPathUsed = false;
        _gotBossBarEvent = false;
        _gotBattleEdgeEvent = false;
        _gotUnitLeaveEvent = false;
        _gotUnitKilledEvent = false;
        _gotActorGoneEvent = false;
    }

    // ════════════════ 订阅（2026-10-12，第 1.1 + 1.5 条）════════════════

    /// <summary>补订游戏事件（幂等，每 2 秒心跳里白跑几次引用比对）。每路各自独立：
    /// 哪条订不上，哪条相关的老路径就照旧兜底，互不牵连。</summary>
    static void TryInitSubscriptions()
    {
        try { SubscribeBossBarList(); } catch (Exception ex) { A11yLog.Warning($"[CombatGate] Boss 条订阅异常: {ex.Message}"); }
        try { SubscribeBattleEdges(); } catch (Exception ex) { A11yLog.Warning($"[CombatGate] 进/出战斗订阅异常: {ex.Message}"); }
        try { SubscribeBarActiveEvents(); } catch (Exception ex) { A11yLog.Warning($"[CombatGate] 血条事件订阅异常: {ex.Message}"); }
        try { SubscribeUnitSignals(); } catch (Exception ex) { A11yLog.Warning($"[CombatGate] 单位信号订阅异常: {ex.Message}"); }
    }

    // ════════════════ 2026-10-26 第二轮：单位级"没了"的三条通知 ════════════════

    /// <summary>订"某单位脱战 / 被打死 / 彻底消失"三条，并**只把它们当"该重算一次"的扳机**。
    /// <para>为什么是这三条而不是玩家级那条：玩家级的 <c>Evt_NotifyPlayerLeaveBattle</c> 在
    /// "整包怪被一波带走（秒怪最常见的用法）"时根本不发——玩家身上那两张名字表是
    /// <c>BUC_BattleStateData.TickForValidUnit</c>（b1\BUC_BattleStateData.cs:119）静默清理的，
    /// 清完不调 <c>NotifyBattleStateChange</c>。实机 17:11 那一局就是这么挂住的：闸门 17:11:02
    /// 亮起，之后日志里再没有一行「🕊️ 战斗结束」，直到 17:17 都还在「退出（进战斗）」。</para>
    /// <para><b>触发口径</b>：闸门亮着（<see cref="IsActive"/>）才重算；闸门没亮时事件再多也不做事
    /// ——"单位没了"只会让战斗变少，不会让它变多。零定时器：没有人来问、没有节拍、没有枚举。</para>
    /// <para><b>订阅依据</b>（反编译逐条核对过）：<c>Evt_BGS_UnitLeaveBattle</c> 声明
    /// b1\BGS_EventCollectionCS.cs:1011、发点 b1\BUS_BattleStateComp.cs:1572（单位自己脱战那一拍）；
    /// <c>Evt_BGW_BeKilled</c> 声明 b1\BGW_EventCollection.cs:1334、发点 b1\BUS_DeadComp.cs:611；
    /// <c>Evt_NotifyActorDestroy</c> 声明 :671、发点 b1\BIS_GlobalActorManager.cs:188
    ///（某个 GUID 的最后一个 actor 注销时发）。三条都只能 <c>+=</c>。</para></summary>
    static void SubscribeUnitSignals()
    {
        var world = WkUtils.GetWorld();
        if (world == null) return;   // 世界没起来：下轮心跳再试

        // ① 单位脱战（BGS 那张集子；与 AttackAlert 订 UnitInBattle 同一张、同一个取法）
        var unitCol = BGS_EventCollectionCS.Get(world);
        if (unitCol != null && !(_unitEventsSubscribed && ReferenceEquals(_unitEvents, unitCol)))
        {
            if (_unitEventsSubscribed && _unitEvents != null)
            {
                try { if (_onUnitLeaveBattle != null) _unitEvents.Evt_BGS_UnitLeaveBattle -= _onUnitLeaveBattle; } catch { }
                _unitEventsSubscribed = false;
            }
            _onUnitLeaveBattle = OnUnitLeaveBattle;
            unitCol.Evt_BGS_UnitLeaveBattle += _onUnitLeaveBattle;
            _unitEvents = unitCol;
            _unitEventsSubscribed = true;
            A11yLog.Info("[CombatGate] ✅ 已订阅 Evt_BGS_UnitLeaveBattle（单位脱战即重算——玩家级脱战边沿在"
                         + "「整包怪被一波带走」时不发，这条是补那个洞的）");
        }

        // ② 击杀 + ③ 彻底消失（BGW 那张集子；与进/出战斗边沿同一张）
        var goneCol = BGW_EventCollection.Get(world);
        if (goneCol != null && !(_goneEventsSubscribed && ReferenceEquals(_goneEvents, goneCol)))
        {
            if (_goneEventsSubscribed && _goneEvents != null)
            {
                try
                {
                    if (_onUnitKilled != null) _goneEvents.Evt_BGW_BeKilled -= _onUnitKilled;
                    if (_onActorGone != null) _goneEvents.Evt_NotifyActorDestroy -= _onActorGone;
                }
                catch { }
                _goneEventsSubscribed = false;
            }
            _onUnitKilled = OnUnitKilledSignal;
            _onActorGone = OnActorGoneSignal;
            goneCol.Evt_BGW_BeKilled += _onUnitKilled;
            goneCol.Evt_NotifyActorDestroy += _onActorGone;
            _goneEvents = goneCol;
            _goneEventsSubscribed = true;
            A11yLog.Info("[CombatGate] ✅ 已订阅 Evt_BGW_BeKilled / Evt_NotifyActorDestroy"
                         + "（单位被打死 / 彻底消失即重算——「锁它只念已经消失」那种残影不再顶住闸门）");
        }
    }

    /// <summary>退订单位级三条（热重载/换图换集子）。</summary>
    static void UnsubscribeUnitSignals()
    {
        if (_unitEventsSubscribed && _unitEvents != null)
        {
            try { if (_onUnitLeaveBattle != null) _unitEvents.Evt_BGS_UnitLeaveBattle -= _onUnitLeaveBattle; } catch { }
        }
        _unitEventsSubscribed = false;
        _unitEvents = null;
        _onUnitLeaveBattle = null;
        if (_goneEventsSubscribed && _goneEvents != null)
        {
            try
            {
                if (_onUnitKilled != null) _goneEvents.Evt_BGW_BeKilled -= _onUnitKilled;
                if (_onActorGone != null) _goneEvents.Evt_NotifyActorDestroy -= _onActorGone;
            }
            catch { }
        }
        _goneEventsSubscribed = false;
        _goneEvents = null;
        _onUnitKilled = null;
        _onActorGone = null;
    }

    /// <summary>某单位脱战（游戏线程回调，载荷 = 单位 GUID + BattleInfoExtendID）。
    /// 闸门亮着就重算一次；没亮什么都不做（脱战只会让战斗变少）。</summary>
    static void OnUnitLeaveBattle(string unitGuid, int battleInfoExtendId)
    {
        try
        {
            if (!_gotUnitLeaveEvent)
            {
                _gotUnitLeaveEvent = true;
                A11yLog.Info($"[CombatGate] 📣 首次收到 Evt_BGS_UnitLeaveBattle（单位脱战，事件驱动生效）：{unitGuid}");
            }
            if (!IsActive) return;
            EvaluateNow();
        }
        catch (Exception ex) { A11yLog.Warning($"[CombatGate] 单位脱战处理异常: {ex.Message}"); }
    }

    /// <summary>某单位被打死（载荷 = 死者、凶手）。死者先记账（不管闸门亮不亮——尸体在敌人缓存里
    /// 还会报"在交战"，下一次重算不该再算它），闸门亮着再当场重算一次。</summary>
    static void OnUnitKilledSignal(AActor victim, AActor killer)
    {
        try
        {
            if (!_gotUnitKilledEvent)
            {
                _gotUnitKilledEvent = true;
                A11yLog.Info("[CombatGate] 📣 首次收到 Evt_BGW_BeKilled（击杀信号，事件驱动生效）");
            }
            RememberKilled(victim);
            if (!IsActive) return;
            EvaluateNow();
        }
        catch (Exception ex) { A11yLog.Warning($"[CombatGate] 击杀信号处理异常: {ex.Message}"); }
    }

    /// <summary>某单位彻底消失（载荷只有 GUID）。闸门亮着就重算一次——这就是
    /// 「敌人缓存里留着一只已经消失的牛力士」那条路的解药：单位一注销就有通知。</summary>
    static void OnActorGoneSignal(string unitGuid)
    {
        try
        {
            if (!_gotActorGoneEvent)
            {
                _gotActorGoneEvent = true;
                A11yLog.Info($"[CombatGate] 📣 首次收到 Evt_NotifyActorDestroy（单位彻底消失，事件驱动生效）：{unitGuid}");
            }
            if (!IsActive) return;
            EvaluateNow();
        }
        catch (Exception ex) { A11yLog.Warning($"[CombatGate] 单位消失处理异常: {ex.Message}"); }
    }

    /// <summary>③ 订"Boss/头目血条亮起（灭掉）"这两条事件。
    /// <para><b>为什么非订不可</b>：头目（EliteBar）战既不会往 BossBarInfo 那张表里加条目
    ///（那张表只收 Boss 条，见 SubscribeBossBarList 的依据），游戏那条 Evt_NotifyPlayerInBattle
    /// 实机也没为它发过——实机 06:37:06 牯护院亮头目条开打，闸门直到 06:39:55 它被打死那一拍
    /// 才第一次"进入战斗"，整场头目战都没算战斗（战斗追踪因此一句方位都没念）；
    /// 而这两条血条事件同一场里是**真的来了**（RebirthPointLibrary 06:37:06.226
    /// 「首次收到 Evt_SetEilteBar」就是它）。订上 = "血条亮起来/灭掉了 → 重算一次"，
    /// 打死那一拍也会重算（配合 <see cref="_recentlyKilled"/> 落闸）。</para>
    /// <para><b>2026-10-12 第三轮实机（打广智）教训</b>：只补事件不够——判据（
    /// <see cref="ReadBossBarActive"/> / <see cref="ResolveBossBarActors"/>）当时只读 BossBarInfo，
    /// 头目条亮起时重算仍然找不到任何人，而事件路径**当场落闸、不会再看第二次**，于是整场静默。
    /// 现在判据把 EliteBarInfo 一起读（并且另外订了那张表的 OnAdd/OnRemove，顺序上更稳：
    /// 事件先到、表后写，订表才能保证重算时条目已经在表里）。</para>
    /// <para>依据：声明 <c>b1\BPS_EventCollectionCS.cs:209/211</c>（<c>Del_SetBossBar</c>，
    /// 载荷 = (单位 actor, 血量比例, IsAdd)），发点 <c>b1\BUS_UnitBarInfoComp.cs:528</c>/<c>:533</c>；
    /// 取集子 <c>BPS_EventCollectionCS.GetLocal(world)</c>——与 RebirthPointLibrary 同一张集子、同一个委托。
    /// 事件只当敲门砖，判据（30 米门槛/豁免/三态）一个字没改。</para></summary>
    static void SubscribeBarActiveEvents()
    {
        var world = WkUtils.GetWorld();
        if (world == null) return;                       // 世界没起来：下轮心跳再试
        var col = BPS_EventCollectionCS.GetLocal(world);
        if (col == null) return;
        if (_barEventsSubscribed && ReferenceEquals(_barEvents, col)) return;   // 已订同一张集

        if (_barEventsSubscribed && _barEvents != null)
        {
            try
            {
                if (_onSetBossBar != null) _barEvents.Evt_SetBossBar -= _onSetBossBar;
                if (_onSetEilteBar != null) _barEvents.Evt_SetEilteBar -= _onSetEilteBar;
            }
            catch { }
            _barEventsSubscribed = false;
        }

        _onSetBossBar ??= OnBarActived;
        _onSetEilteBar ??= OnBarActived;
        col.Evt_SetBossBar += _onSetBossBar;                 // 事件只能 +=（官方用 Delegate.Combine）
        col.Evt_SetEilteBar += _onSetEilteBar;
        _barEvents = col;
        _barEventsSubscribed = true;
        _eventDriven = true;
        A11yLog.Info("[CombatGate] ✅ 已订阅 Evt_SetBossBar / Evt_SetEilteBar"
                     + "（血条亮起/灭掉即重算战斗判定——头目战原来整场漏判）");
    }

    /// <summary>退订血条两条事件（热重载/换图换集子）。</summary>
    static void UnsubscribeBarActiveEvents()
    {
        if (_barEventsSubscribed && _barEvents != null)
        {
            try
            {
                if (_onSetBossBar != null) _barEvents.Evt_SetBossBar -= _onSetBossBar;
                if (_onSetEilteBar != null) _barEvents.Evt_SetEilteBar -= _onSetEilteBar;
            }
            catch { }
        }
        _barEventsSubscribed = false;
        _barEvents = null;
        _onSetBossBar = null;
        _onSetEilteBar = null;
    }

    /// <summary>Boss/头目血条亮起或灭掉 → 当拍算一次。IsAdd=false（死亡/离战/玩家死亡重置）
    /// 同样要算——那正是"这一场可能结束了"的时刻。</summary>
    static void OnBarActived(AActor actor, float percent, bool isAdd) => EvaluateNow();

    /// <summary>① 订"Boss 血条列表 + 头目血条列表"的增删（第 1.1 条）。
    /// 依据：b1\BPC_BattleMainInfoData.cs:38/41 声明并列两张表
    /// GSBindList&lt;UnitBarInfo&gt; <c>BossBarInfo</c> / <c>EliteBarInfo</c>、
    /// b1\GSBindList.cs:67/69 是它的 OnAdd/OnRemove 事件；游戏 HUD 就是这么订的
    /// （B1UI.GSUI\BI_UnitBarListCS.cs:70-71）。写点在 b1\BPS_BattleMainInfoComp.cs:325（Boss 加）/
    /// :334、:127（Boss 删）与 OnSetEilteBar（头目 加/删），分别由 :528 Evt_SetBossBar（带 actor 载荷）、
    /// b1\BUS_UnitBarInfoComp.cs:203 Evt_TryRemoveBossBarInfo 与 :533 Evt_SetEilteBar 驱动。
    /// <b>2026-10-12 第三轮补头目表</b>：头目条永远不会进 BossBarInfo，只订 Boss 表就永远等不到头目战。
    /// 订阅成功后**立刻跑一次**（Apply() 的老办法），不等事件也不缺状态。</summary>
    static void SubscribeBossBarList()
    {
        var data = ReadBossBarData();
        if (data == null) return;                 // 还没进游戏/控制器没起来：下轮心跳再试
        if (_bossBarSubscribed && ReferenceEquals(_bossBarData, data)) return;   // 已订且还是同一张表

        // 换图/换控制器：游戏换了新的数据对象 → 释放旧引用（旧表随旧对象一起销毁，退订失败也无妨）
        UnsubscribeBossBarList();

        _onBossBarAdd = OnBossBarAdd;
        _onBossBarRemove = OnBossBarRemove;
        _onEliteBarAdd = OnEliteBarAdd;
        _onEliteBarRemove = OnEliteBarRemove;
        data.BossBarInfo.OnAdd += _onBossBarAdd;
        data.BossBarInfo.OnRemove += _onBossBarRemove;
        data.EliteBarInfo.OnAdd += _onEliteBarAdd;
        data.EliteBarInfo.OnRemove += _onEliteBarRemove;
        _bossBarData = data;
        _bossBarSubscribed = true;
        _eventDriven = true;
        A11yLog.Info("[CombatGate] ✅ 已订阅 Boss/头目血条列表增删"
                     + $"（BossBarInfo + EliteBarInfo 的 OnAdd/OnRemove，当前 {data.BossBarInfo.Count}"
                     + $" / {data.EliteBarInfo.Count} 条）——Boss/头目认人改事件驱动");

        // 订上那一刻立刻按老办法跑一次（GSBindList 值不变不回调，不能等它自己响）
        EvaluateNow();
    }

    /// <summary>退订 Boss/头目血条列表（热重载/换表）。</summary>
    static void UnsubscribeBossBarList()
    {
        if (_bossBarSubscribed && _bossBarData != null)
        {
            try
            {
                if (_onBossBarAdd != null) _bossBarData.BossBarInfo.OnAdd -= _onBossBarAdd;
                if (_onBossBarRemove != null) _bossBarData.BossBarInfo.OnRemove -= _onBossBarRemove;
                if (_onEliteBarAdd != null) _bossBarData.EliteBarInfo.OnAdd -= _onEliteBarAdd;
                if (_onEliteBarRemove != null) _bossBarData.EliteBarInfo.OnRemove -= _onEliteBarRemove;
            }
            catch { }
        }
        _bossBarSubscribed = false;
        _onBossBarAdd = null;
        _onBossBarRemove = null;
        _onEliteBarAdd = null;
        _onEliteBarRemove = null;
        _bossBarData = null;
    }

    /// <summary>② 订"玩家进/出战斗"的边沿（第 1.5 条，半能——门槛/豁免/粘滞仍是 mod 自己的政策）。
    /// 依据：b1\BGW_EventCollection.cs:1500（Evt_NotifyPlayerInBattle）/ :1504（Evt_NotifyPlayerLeaveBattle），
    /// 载荷为空（Del_Void）；发点 b1\BGS_GlobalBattleStateSystem.cs:116/164，
    /// 两处都被 <c>BGUChr.IsPlayerControlled()</c> 守着（只对玩家角色发）；
    /// 官方订阅 B1UI.GSUI\BIS_BossRushBattleManager.cs:40/42。
    /// 注意：游戏的 IsInBattle 是"仇恨标志"（远处怪亮血条也会置位），
    /// 所以这里**只把事件当敲门砖**，绝不用它当判据。</summary>
    static void SubscribeBattleEdges()
    {
        var world = WkUtils.GetWorld();
        if (world == null) return;
        var col = BGW_EventCollection.Get(world);
        if (col == null) return;
        if (_battleEventsSubscribed && ReferenceEquals(_battleEvents, col)) return;   // 已订同一张集

        if (_battleEventsSubscribed && _battleEvents != null)
        {
            try
            {
                if (_onPlayerInBattle != null) _battleEvents.Evt_NotifyPlayerInBattle -= _onPlayerInBattle;
                if (_onPlayerLeaveBattle != null) _battleEvents.Evt_NotifyPlayerLeaveBattle -= _onPlayerLeaveBattle;
            }
            catch { }
            _battleEventsSubscribed = false;
        }

        _onPlayerInBattle = OnPlayerInBattle;
        _onPlayerLeaveBattle = OnPlayerLeaveBattle;
        col.Evt_NotifyPlayerInBattle += _onPlayerInBattle;          // 事件只能 +=（官方用 Delegate.Combine）
        col.Evt_NotifyPlayerLeaveBattle += _onPlayerLeaveBattle;
        _battleEvents = col;
        _battleEventsSubscribed = true;
        _eventDriven = true;
        A11yLog.Info("[CombatGate] ✅ 已订阅 Evt_NotifyPlayerInBattle / Evt_NotifyPlayerLeaveBattle"
                     + "（进/出战斗边沿，事件驱动；距离门槛/豁免/粘滞仍按 mod 自有政策现算）");
    }

    /// <summary>游戏喊"玩家进战斗了"（BGS_GlobalBattleStateSystem.cs:116）→ 当拍算一次。</summary>
    static void OnPlayerInBattle()
    {
        if (!_gotBattleEdgeEvent)
        {
            _gotBattleEdgeEvent = true;
            A11yLog.Info("[CombatGate] 📣 首次收到 Evt_NotifyPlayerInBattle（进战斗边沿，事件驱动生效）");
        }
        EvaluateNow();
    }

    /// <summary>游戏喊"玩家脱战了"（BGS_GlobalBattleStateSystem.cs:164）→ 当拍算一次；
    /// 1.5 秒粘滞照旧在 <see cref="EvaluateNow"/> 里生效，脱战不会当拍抖掉。</summary>
    static void OnPlayerLeaveBattle()
    {
        if (!_gotBattleEdgeEvent)
        {
            _gotBattleEdgeEvent = true;
            A11yLog.Info("[CombatGate] 📣 首次收到 Evt_NotifyPlayerLeaveBattle（脱战边沿，事件驱动生效）");
        }
        EvaluateNow();
    }

    /// <summary>Boss 血条新增（载荷 = 那条 UnitBarInfo，带 UnitGuid）→ 当拍算一次。
    /// 依据：BPS_BattleMainInfoComp.OnSetBossBar 的 IsAdd 分支（:321-328）→ GSBindList.Add → :224 OnAdd。</summary>
    static void OnBossBarAdd(UnitBarInfo info)
    {
        if (!_gotBossBarEvent)
        {
            _gotBossBarEvent = true;
            A11yLog.Info("[CombatGate] 📣 首次收到 BossBarInfo.OnAdd（Boss 血条出现，事件驱动认人生效）");
        }
        EvaluateNow();
    }

    /// <summary>Boss 血条移除 → 当拍算一次（BPS_BattleMainInfoComp.OnSetBossBar 的删除分支 :330-337、
    /// 以及 :127 OnTryRemoveBossBarInfo）→ GSBindList.Remove → :243 OnRemove。</summary>
    static void OnBossBarRemove(int index, UnitBarInfo info)
    {
        if (!_gotBossBarEvent)
        {
            _gotBossBarEvent = true;
            A11yLog.Info("[CombatGate] 📣 首次收到 BossBarInfo.OnRemove（Boss 血条消失，事件驱动认人生效）");
        }
        EvaluateNow();
    }

    /// <summary>头目血条新增（EliteBarInfo.OnAdd，写点 BPS_BattleMainInfoComp.OnSetEilteBar）→ 当拍算一次。
    /// 订表本身（而不是只订 Evt_SetEilteBar）是因为**顺序**：事件先到、表后写，事件那一拍重算时
    /// 表里可能还没这条，判据又会落空；订表则保证"条已经在表里了"才重算。</summary>
    static void OnEliteBarAdd(UnitBarInfo info)
    {
        if (!_gotBossBarEvent)
        {
            _gotBossBarEvent = true;
            A11yLog.Info("[CombatGate] 📣 首次收到 EliteBarInfo.OnAdd（头目血条出现，事件驱动认人生效）");
        }
        EvaluateNow();
    }

    /// <summary>头目血条移除（EliteBarInfo.OnRemove）→ 当拍算一次（"这一场可能结束了"的时刻）。</summary>
    static void OnEliteBarRemove(int index, UnitBarInfo info)
    {
        if (!_gotBossBarEvent)
        {
            _gotBossBarEvent = true;
            A11yLog.Info("[CombatGate] 📣 首次收到 EliteBarInfo.OnRemove（头目血条消失，事件驱动认人生效）");
        }
        EvaluateNow();
    }

    /// <summary>读玩家控制器上那张 Boss 表（b1\BPC_BattleMainInfoData.cs:38）。
    /// 取法与游戏自己一致（b1\BUS_UnitBarInfoComp.cs:139 取的是同一个数据对象）；
    /// 直接用 <c>GetReadOnlyData&lt;BPC_BattleMainInfoData&gt;</c>，与 mod 里读
    /// <c>BPC_PlayerRoleData</c> 的写法同源（BM\Navigation\MeditationOverview.cs:216）。
    /// 读不到返回 null（调用方一律当"还没就绪"处理，下轮再试）。</summary>
    static BPC_BattleMainInfoData? ReadBossBarData()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return null;
            var controller = player.GetController();
            if (controller == null) return null;
            return BGU_DataUtil.GetReadOnlyData<BPC_BattleMainInfoData>(controller);
        }
        catch { return null; }
    }

    /// <summary>游戏口径"正在 Boss 战" = BossBarInfo.Count != 0
    /// （b1\BPC_BattleMainInfoData.cs:160-163 IsInBossBattle()）。
    /// <b>2026-10-12 第三轮扩口径</b>：头目/精英那张并列表 <c>EliteBarInfo</c> 也算——
    /// 算"有没有一场要打的架"，头目和妖王在用户眼里是同一回事（战斗追踪的等阶表里
    /// EliteBar 本来就是第 2 档，见 <c>CombatTracker.BarRank</c>）；只认 Boss 表的话
    /// 头目战整场没有判据可用。读不到表返回 false。</summary>
    static bool ReadBossBarActive()
    {
        var data = ReadBossBarData();
        return data != null && (data.BossBarInfo.Count != 0 || data.EliteBarInfo.Count != 0);
    }

    /// <summary>把 Boss/头目两张表里的单位解成 actor 列表（认人要用 actor 判豁免）。
    /// UnitBarInfo 只有 UnitGuid（b1\UnitBarInfo.cs:5），走 b1\BGU_DataUtil.cs:267
    /// <c>GetActorByGuid(WorldContext, UnitGuid)</c> 解回 actor；解不出来的那条跳过
    /// （宁慢不错：真一个都解不出来 → 与老路径"没人认领标志"同为 Unknown）。
    /// 两张表合起来读：Boss 条（<c>BossBarInfo</c>）+ 头目条（<c>EliteBarInfo</c>）。</summary>
    static List<AActor> ResolveBossBarActors()
    {
        var list = new List<AActor>();
        try
        {
            var data = ReadBossBarData();
            if (data == null) return list;
            var world = WkUtils.GetWorld();
            if (world == null) return list;
            AddBarActors(world, data.BossBarInfo, list);
            AddBarActors(world, data.EliteBarInfo, list);
        }
        catch { }
        return list;
    }

    /// <summary>把一张血条表里的条目解成 actor，追加进 <paramref name="list"/>（同一只不重复加）。</summary>
    static void AddBarActors(UWorld world, GSBindList<UnitBarInfo> bars, List<AActor> list)
    {
        for (int i = 0; i < bars.Count; i++)
        {
            var info = bars[i];
            if (info == null || string.IsNullOrEmpty(info.UnitGuid)) continue;
            var actor = BGU_DataUtil.GetActorByGuid(world, info.UnitGuid);
            if (actor == null || actor.IsDestroyed) continue;
            if (list.Contains(actor)) continue;
            list.Add(actor);
        }
    }

    /// <summary>读当前交战状态：Boss 战 / 普通小怪战（近身才计）/ 无。
    /// 2026-10-12：Boss 那一半（③④）改走玩家控制器上的 BossBarInfo 表
    /// （游戏口径"正在 Boss 战"就是它非空，见 b1\BPC_BattleMainInfoData.cs:160-163），
    /// 不再需要"认不出就全量枚举"那一笔；小怪那一半（②）口径一字未改。
    /// 玩家自己的 PlayerInBossBattle 标志仍留着当**兜底**（Boss 表读不到时不能瞎放行）。</summary>
    static CombatKind ReadCombatKind()
    {
        var player = WkUtils.GetControlledPawn();
        bool havePlayer = player != null && !player.IsDestroyed;

        // ① 玩家自己的 Boss 战标志（游戏每帧维护，最省事）。Boss 战不加距离门槛。
        //    2026-09-19：这个标志只说"你在 Boss 战里"，不说"跟谁打"——要认人得看场上单位（见 IsExemptFromCombat）。
        bool playerBossFlag = false;
        if (havePlayer)
        {
            var playerBar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(player);
            playerBossFlag = playerBar != null && playerBar.PlayerInBossBattle;
        }

        // ①' 2026-10-12 新口径：游戏自己那两张血条表算（Boss 条 + 头目条非空 = 有一场架要打）。
        //    它比"每帧同步到每个单位血条数据上的 PlayerInBossBattle"更直接，也带得出是谁在打。
        //    2026-10-12 第三轮：**头目条（EliteBarInfo）必须一起算**——游戏自己的 IsInBossBattle()
        //    只认 Boss 条，头目战靠它永远认不出来（实机打广智：头目条亮起、事件收到，闸门却整场没进战斗）。
        bool bossBarActive = ReadBossBarActive();

        // ② 场上怪物：Boss 条/精英条 → Boss 战；交战（IsInBattle）且近身 → 小怪战。
        //    玩家 IsInBattle 只是"仇恨"标志，远处怪亮血条也会置位——必须加距离门槛，
        //    远处仇恨不算战斗（2026-08-30 修复：独木桥/悬崖边远处怪误禁键）。
        //    枚举用 cached=true（场景缓存由 AttackAlertMonitor 每 3 秒刷新，够新且省性能）。
        FVector? playerPos = havePlayer ? player.GetActorLocation() : (FVector?)null;
        foreach (var actor in WorldEntityScanner.GetEnemyActors(cached: true))
        {
            if (actor == null || actor.IsDestroyed) continue;
            if (IsRecentlyKilled(actor)) continue;   // 刚被打死的（尸体还在缓存里）不算"还在交战"
            // 2026-10-26 补：**血量已经 0 的单位不算"还在交战"**。实测（碧水洞）敌人缓存里留着一只
            // 「已经消失」的牛力士（按回车锁它只会念"已经消失"），血条数据却还报 IsInBattle，
            // 于是 30 米内的判定永远成立、闸门一直挂着"在战斗中"，自动转视角怎么都恢复不了。
            // 读不到血量（-1）时不当尸体，保持老口径。
            float hpPct = WorldEntityScanner.ReadHpPercent(actor);
            if (hpPct == 0f) continue;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar != null && bar.PlayerInBossBattle) continue;   // Boss 战单位单独处理（见 ③，要认人）
            if (!playerPos.HasValue) continue;
            if (!IsInCombatRange(playerPos.Value, actor)) continue;
            // 交战判据（2026-09-20 扩口径）：血条数据的 IsInBattle 优先；第六章花果山那类
            // "血条数据整个没被游戏点亮"的天兵（BarType=None、血量 0、IsInBattle 恒 False）
            // 退到游戏自己的 BGUIsUnitInBattle 兜底。敌我仍由敌人列表保证：
            // 血条口径 + （血条失灵时）BGUIsEnemyTeam 游戏口径，见 WorldEntityScanner.IsHostileAlive。
            if (!WorldEntityScanner.IsUnitInBattle(actor, bar)) continue;
            if (IsExemptFromCombat(actor)) continue;   // 蟋蟀型（骑乘/特殊单位）：不算战斗
            // 第一次判进交战时点名（2026-10-26）：以后日志里能一眼看出"是谁把闸门顶住的"。
            // 只写日志：闸门的"下线"不靠记住谁，靠游戏喊"那个单位脱战/死了/没了"（SubscribeUnitSignals）。
            if (!_prevActive)
            {
                try
                {
                    var p = actor.GetActorLocation();
                    double dm = Math.Sqrt(Math.Pow(p.X - playerPos.Value.X, 2) + Math.Pow(p.Y - playerPos.Value.Y, 2)
                                          + Math.Pow(p.Z - playerPos.Value.Z, 2)) / 100.0;
                    A11yLog.Info($"[CombatGate] 判交战：{EnvironmentScanner.ResolveUnitName(actor, out _)}"
                                 + $" @ {dm:F0}m  hp={hpPct:F0}%  IsInBattle=真");
                }
                catch { }
            }
            return CombatKind.Regular;
        }

        // ③ Boss 战：认一下是谁在打——只有豁免单位（蟋蟀）挑起的，不算战斗（2026-09-19 用户需求）
        if (bossBarActive || playerBossFlag)
        {
            switch (JudgeBossFight(allowFreshScan: !_eventDriven, logDiag: true))
            {
                case BossJudge.Real:
                    return CombatKind.Boss;
                case BossJudge.ExemptOnly:
                    // 2026-09-19 二改：以前这条和"认不出"共用返回值，结果豁免被兜底吃掉了
                    return CombatKind.None;
                default:
                    // 认不出是谁在挑事（标志只挂在玩家身上、场上没人认领）：宁慢不错 → 算 Boss 战。
                    // 唯一例外：身边就蹲着一只豁免单位（蟋蟀）→ 那就是它干的，不算战斗。
                    if (HasExemptNearby(playerPos)) return CombatKind.None;
                    return CombatKind.Boss;
            }
        }

        // ④ 玩家标志没亮，但场上有单位带着 Boss 战标志（标志同步少见滞后）→ 按单位判（不额外全量枚举）
        return JudgeBossFight(allowFreshScan: false, logDiag: false) == BossJudge.Real
            ? CombatKind.Boss : CombatKind.None;
    }

    /// <summary>Boss 战认人结果（2026-09-19 二改：三态——"只有蟋蟀"和"谁都没认出来"必须分开，
    /// 前者放行、后者照旧算战斗）。</summary>
    enum BossJudge
    {
        /// <summary>场上没有任何单位认领 Boss 战标志 → 不知道是谁挑的事。</summary>
        Unknown,
        /// <summary>有非豁免单位带着标志 → 真 Boss 战。</summary>
        Real,
        /// <summary>只有豁免单位（蟋蟀）带着标志 → 不算战斗。</summary>
        ExemptOnly,
    }

    /// <summary>Boss 战认人（三态）：有非豁免单位 → Real；只有豁免单位（蟋蟀）→ ExemptOnly；
    /// 一个都没认到 → Unknown。
    /// <para>2026-10-12 改事件驱动：认人的数据源换成<b>玩家控制器上的 Boss 血条表</b>
    /// （b1\BPC_BattleMainInfoData.cs:38 / :160-163）——它就是游戏口径的"正在 Boss 战"，
    /// 而且每条带 UnitGuid，解回 actor 就能按老规矩判豁免（三态语义、蟋蟀豁免、环境猎物豁免全不变）。
    /// 列表里那几条**天然都带着 Boss 战标志**（BPS_BattleMainInfoComp.cs:325 只往这张表里加），
    /// 所以不再逐个去读 PlayerInBossBattle。</para>
    /// <para>兜底：Boss 表读不到、或者表里条目解不出 actor（换图/单位已销毁）时，
    /// 退到老路径 <see cref="ScanBossFlagUnits"/>（cached=true 场景缓存，不强制全量）。
    /// <paramref name="allowFreshScan"/> 因为已无消费者而保留形参（调用点仍按语义传值），
    /// 事件驱动下传 false —— 1.1 那笔"2 秒节流全量枚举"就此不再发生。</para></summary>
    static BossJudge JudgeBossFight(bool allowFreshScan, bool logDiag)
    {
        // ① 游戏口径的 Boss 血条表（事件驱动的主力数据源）
        var bars = ResolveBossBarActors();
        if (bars.Count > 0)
        {
            var r = ScanBossUnits(bars, allFlagged: true, logDiag);
            if (r != BossJudge.Unknown) return r;
            // 表里有东西却一个都没解出 actor：落到下面的老路径（宁慢不错）
        }

        // ② 兜底老路径：场上带着 Boss 战标志的单位（场景缓存，不强制全量）
        var judge = ScanBossFlagUnits(WorldEntityScanner.GetEnemyActors(cached: true), logDiag,
                                      out bool anyFlagInFallback);
        if (judge != BossJudge.Unknown) return judge;
        // 2026-10-12：认不出时不再做 cached:false 的全量枚举（原 FRESH_BOSS_SCAN_MS 节流那一笔已删）——
        // Boss 条一到事件就把结论送来了，这里最多是"这一拍还没有人认领标志"。

        // 诊断日志：Boss 表在（游戏说这是 Boss 战）但一个 actor 都没解出来、老路径也没人认领标志时，
        // 仍按 10 秒节流留一行，免得"⚠ Boss 战认不出是谁"这种排查场景连线索都没有。
        if (logDiag && !anyFlagInFallback && bars.Count == 0 && ReadBossBarActive() && ThrottleDiag())
            A11yLog.Info("[CombatGate] 🔎 Boss 血条表非空但单位解不出来（guid→actor 失败，换图中？）→ 按老口径算 Boss 战");
        return BossJudge.Unknown;
    }

    /// <summary>扫一遍列表里"带着 Boss 战标志"的单位（老路径）。logDiag 时按 10 秒节流写一行诊断
    /// （把认到的单位名和是否豁免写进日志——这张表就是以后排查"到底谁在挑事"的唯一依据）。
    /// <paramref name="anyFlag"/> 回传"列表里到底有没有人带着标志"，供调用方区分
    /// "没人认领"与"认了但全是豁免"。</summary>
    static BossJudge ScanBossFlagUnits(List<AActor> list, bool logDiag, out bool anyFlag)
    {
        var flagged = new List<AActor>();
        anyFlag = false;
        foreach (var actor in list)
        {
            if (actor == null || actor.IsDestroyed) continue;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar == null || !bar.PlayerInBossBattle) continue;
            anyFlag = true;
            flagged.Add(actor);
        }
        return ScanBossUnits(flagged, allFlagged: false, logDiag);
    }

    /// <summary>Boss 战认人的公共尾巴：一串"正在 Boss 战"的单位里，只要有一只不豁免 → Real；
    /// 一只都没有但 <paramref name="allFlagged"/> 为真（事件通道：调用方已确认这些条目都带着标志）→ ExemptOnly；
    /// 列表为空 → Unknown。logDiag 时按 10 秒节流写一行"谁在挑事"的诊断。</summary>
    static BossJudge ScanBossUnits(List<AActor> units, bool allFlagged, bool logDiag)
    {
        bool anyFlag = false, anyReal = false;
        string names = null;
        int live = 0;   // 排除"已销毁 + 刚被打死"之后还剩几条：全被排掉时不能再说"有人认领标志"
        foreach (var actor in units)
        {
            if (actor == null || actor.IsDestroyed) continue;
            if (IsRecentlyKilled(actor)) continue;   // 刚死的 Boss 还挂在表里/缓存里 → 不算它
            live++;
            anyFlag = true;
            bool exempt = IsExemptFromCombat(actor);
            if (!exempt) anyReal = true;
            if (logDiag)
            {
                var n = EnvironmentScanner.ResolveUnitName(actor, out _);
                if (string.IsNullOrEmpty(n)) n = actor.GetName();
                names = names == null ? $"{n}{(exempt ? "(豁免)" : "")}"
                                      : $"{names}, {n}{(exempt ? "(豁免)" : "")}";
            }
            if (anyReal) break;   // 已经确定是真 Boss 战，后面的名字不用再查
        }
        if (allFlagged && live > 0) anyFlag = true;
        if (logDiag && anyFlag && ThrottleDiag())
            A11yLog.Info($"[CombatGate] 🔎 Boss 战标志单位: {names} → {(anyReal ? "判真 Boss 战" : "判豁免放行")}");
        if (anyReal) return BossJudge.Real;
        return anyFlag ? BossJudge.ExemptOnly : BossJudge.Unknown;
    }

    /// <summary>认不出是谁挑事时的兜底：方圆（默认 500 米内）有没有豁免单位（蟋蟀）。
    /// 蟋蟀会飞、巡逻范围大，半径给得宽松；只有"敌人 + 带交互数据 + 游戏名含蟋蟀"三合一的单位才算，
    /// 所以不会把别的 Boss 战误判成豁免。命中时按 10 秒节流写一行带距离的日志（方便以后调半径）。</summary>
    static bool HasExemptNearby(FVector? playerPos)
    {
        if (!playerPos.HasValue) return false;
        double r2 = EXEMPT_NEARBY_RADIUS_M * 100.0;
        r2 *= r2;
        foreach (var actor in WorldEntityScanner.GetEnemyActors(cached: true))
        {
            if (actor == null || actor.IsDestroyed) continue;
            if (!IsExemptFromCombat(actor)) continue;
            try
            {
                var p = actor.GetActorLocation();
                double dx = p.X - playerPos.Value.X, dy = p.Y - playerPos.Value.Y, dz = p.Z - playerPos.Value.Z;
                double d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > r2) continue;
                if (ThrottleDiag())
                {
                    A11yLog.Info($"[CombatGate] 🦗 豁免单位在 {Math.Sqrt(d2) / 100.0:F0} 米内，且没人认领 Boss 战标志 → 判豁免放行");
                }
                return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>诊断日志节流（10 秒一行）。</summary>
    static bool ThrottleDiag()
    {
        long now = Environment.TickCount;
        if (now - _lastDiagLogMs < EXEMPT_LOG_INTERVAL_MS) return false;
        _lastDiagLogMs = now;
        return true;
    }

    /// <summary>战斗豁免单位（"不是要打的架"的单位 → 不计战斗）：
    /// ① 环境生物（2026-09-20，神之猎场猎物兔子等）：见 IsAmbientCreature；
    /// ② 骑乘/特殊杂交单位（2026-09-19 用户需求，第六章凤翅将军）：
    /// 它一靠近游戏就进 Boss 战 → 十字键左/上/右曾进战斗静默（2026-10-07 起战斗已不再静默任何键）、菜单被自动关、
    /// 导航因"战斗中"暂停——可它根本不是要打的架，是骑上去抓的坐骑，抓它那几秒钟全废。
    /// 判据两条同时满足（宁可漏豁免，不可错豁免）：
    ///   ⓐ 敌人 + 带交互数据（骑乘/剧情杂交单位的指纹；普通小怪没有交互数据）
    ///   ⓑ 游戏给它的名字里带"蟋蟀"（游戏自己叫它"蟋蟀击杀点"，这名字不在我们的数据文件里）
    /// 读不到名字/读不出交互数据 → 照旧算战斗。</summary>
    static bool IsExemptFromCombat(AActor actor)
    {
        try
        {
            // ① 环境生物（2026-09-20 用户实测：神之猎场猎物兔子/鹤/鹿/鸡/犀牛/乌龟）。
            //    它们有血条数据组件（所以进了敌人列表、下键扫得到），但游戏里打不了也打不着，
            //    只是丰富环境；mod 却因此进战斗闸门 → 跑图时 左/上/右 全静默、导航被暂停。
            if (IsAmbientCreature(actor, out var why))
            {
                LogExemptThrottled(why);
                return true;
            }
            // ② 骑乘/特殊杂交单位（蟋蟀，2026-09-19）：见下面的注释
            if (BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor) == null) return false;   // 先查便宜的那条
            var name = AreasData.NormalizeName(EnvironmentScanner.ResolveUnitName(actor, out _));
            if (string.IsNullOrEmpty(name) || !name.Contains("蟋蟀")) return false;
            long now = Environment.TickCount;
            if (now - _lastExemptLogMs > EXEMPT_LOG_INTERVAL_MS)
            {
                _lastExemptLogMs = now;
                A11yLog.Info($"[CombatGate] 🦗 {name} 是豁免单位（骑乘/特殊）：不计战斗，十字键照常可用");
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>环境生物判定（2026-09-20，神之猎场猎物）：三条判据任一命中即豁免。
    ///   ① 已知环境猎物单位ID（<see cref="EnemyTracker.IsAmbientPrey"/>）——精确，零误伤；
    ///      （2026-10-15 起这张表还含占位空单位 1000/4191/1402 与机关大铁球 4499，日志里按名分原因）
    ///   ② 游戏口径敌我：玩家和它**不在敌对阵营**（BGUFunctionLibraryCS.BGUIsEnemyTeam 为 false）
    ///      ——通用兜底，以后游戏再往地图上撒环境生物（鸟/兽/虫）也能自动认出来；
    ///   ③ 资产名里的物种词命中环境生物词表（<see cref="EnemyTracker.IsAmbientPreyByName"/>，
    ///      2026-09-23 补老鼠：同批猎物拿不到 resId、又被游戏挂了"敌对"旗，①②都认不出它）。
    /// 真怪（敌对阵营）两条都不命中 → 照旧算战斗，行为一字不变；玩家读不到/异常 → 也算战斗（宁慢不错）。</summary>
    static bool IsAmbientCreature(AActor actor, out string why)
    {
        why = "";
        try
        {
            int resId = (actor as BGUCharacterCS)?.GetResID() ?? 0;
            if (EnemyTracker.IsAmbientPrey(resId))
            {
                why = EnemyTracker.IsPlaceholderUnit(resId) ? "占位空单位" : "猎场猎物";
                return true;
            }
            // 第二判据（2026-09-23 补老鼠）：拿不到 resId 的同批 2.0 猎场野生动物，按资产名认
            if (EnemyTracker.IsAmbientPreyByName(actor)) { why = "猎场野生动物"; return true; }

            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return false;
            if (!BGUFunctionLibraryCS.BGUIsEnemyTeam(player, actor)) { why = "非敌对阵营"; return true; }
        }
        catch { }
        return false;
    }

    /// <summary>环境生物豁免日志（10 秒节流）：把"念得出的名字 + 判据"记进日志，
    /// 以后调判据/查"谁在挑事"就看这几行。名字解析花钱，所以放节流之后。</summary>
    static void LogExemptThrottled(string why)
    {
        long now = Environment.TickCount;
        if (now - _lastExemptLogMs <= EXEMPT_LOG_INTERVAL_MS) return;
        _lastExemptLogMs = now;
        A11yLog.Info($"[CombatGate] 🐇 场上环境生物（{why}）：不计战斗，十字键/导航照常");
    }

    /// <summary>小怪是否近身交战（3D 距离 ≤ 门槛；UE 单位厘米 /100 = 米）。</summary>
    static bool IsInCombatRange(FVector playerPos, AActor enemy)
    {
        try
        {
            var p = enemy.GetActorLocation();
            double dx = p.X - playerPos.X;
            double dy = p.Y - playerPos.Y;
            double dz = p.Z - playerPos.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0 <= COMBAT_ENGAGE_DISTANCE_M;
        }
        catch { return false; }
    }

    /// <summary>闸门状态切换（只写日志，不播报——战斗中保持安静）。
    /// <b>2026-10-07 起不再挡任何东西</b>：原先这里还要 <c>NavMenu.OnCombatStarted()</c> 退菜单，
    /// 现在战斗中菜单照常可用（四个十字键都能按），那一句删除；"进战斗把扫怪指针回零"保留
    /// （那是手感优化，不是限制）。</summary>
    static void SetActive(bool active, CombatKind kind)
    {
        if (active == _prevActive) return;
        _prevActive = IsActive = active;
        if (active)
        {
            A11yLog.Info(kind == CombatKind.Boss
                ? "[CombatGate] ⚔️ 进入 Boss 战（2026-10-07 起不再禁用任何辅助键，只作日志/战斗判据）"
                : "[CombatGate] ⚔️ 进入战斗（小怪）（同上：不再禁用按键）");
            // 2026-09-22 用户需求：进战斗"刷新一次扫怪"——下键指针回零，战斗中第一下下键
            // 念的必定是距离最近的怪（跑图时按到一半的指针不会带进战斗）。
            EnvironmentScanner.ResetEnemyPointer();
            A11yLog.Info("[CombatGate] 扫怪指针已重置：下键从最近的怪开始");
        }
        else
        {
            A11yLog.Info("[CombatGate] 🕊️ 战斗结束（辅助键一直是可用的，本行只是对时间轴）");
        }
    }
}
