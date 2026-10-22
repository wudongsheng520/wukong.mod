using System.Threading;
using b1.EventDelDefine;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 攻击预警提示音（响铃版）。
///
/// 响铃来源（2026-10-11 用户定稿"只有两条"，2026-10-19 用户点名加了第三条表）：
///   ① 红圈铃（主力）：起手时按敌人当前 montage 名查表（优先官方红圈时刻表 attack-warnings，
///      无红圈数据的动画用判定框时刻表 attack-skeletons 兜底），把本动画的各段时刻排上铃，
///      动画钟播到"该时刻 − WARN_LEAD_MS(400ms)"就响一声"躲"；密集段（间隔&lt;0.5s）合并成一声。
///      **红圈事件本身不响铃**（2026-10-11 起连订阅都撤了，见下"信号"）。
///   ② 弹波生成铃：Evt_OnNotifyStateSpawnProjectileObj 一到（弹道出生）当场响一声"躲"，
///      无提前量；自带同怪 600ms 间隔 + 每招 2 声上限，且不走 350ms 全局闸。
///   ③ 弹道表铃（2026-10-19 加，用户原话「先试试看加表吧」）：①②两张表**都没有**这个动画时，
///      查 pak 解出来的**弹道生成时刻表** attack-waves，在"生成时刻 − 400ms"排铃。
///      只管 Boss/头目级（小怪的弹道招照旧只靠出生铃，免得一段变两声）。
///      这类招的伤害源是弹本身、判定框挂在弹上，所以红圈/判定框表里天然没有它们
///      （亢金星君 50 个招里有 24 个是这一类，她一场 21 分钟放了 327 次弹道）。
///      **不叠声**：表铃真响过之后 1.5 秒内的那声出生铃会被压掉，同一招只提醒一次、但早了 400ms。
/// 已撤（2026-10-11，用户原话"纯多余、自作多情"，**勿恢复**）："动画不在表内就按距离响默认提前量"
///   的保底铃，以及"红圈真出现时补一声"的兜底铃——两条铃的共用出口 FireBeep 与配套的
///   _lastBellPerUnit / _bellsPerCast / LEAD_MS / PredictContact / PassCastBellCap 一并删除。
///
/// 信号（全部客户端触发。2026-10-11 起只剩这四条——红圈开始/结束、判定框开始/结束、精确闪避窗口
///   这五条事件随探针一起**退订**了：它们既不响铃，也不再参与任何判断，挂着只是白跑回调）：
///   1) 全局 Evt_BGW_UnitCastSkillSuccess(attacker, skillId) —— 怪物起手放技能（排红圈铃的唯一入口）
///   2) 单位级 Evt_PlayMontageCallback —— 技能 montage 的开始/结束（排铃与撤铃的真锚点，见下"时序"）
///   3) 单位级 Evt_OnNotifyStateSpawnProjectileObj —— 弹波生成（2026-10-03 接入）。弹道出生的
///      实时锚点，载荷带弹道ID/飞行速度/波数/朝向；订阅按 actor 挂，天生知道是谁放的。
///      提前量 = 弹道飞行时间 = 距离÷速度，与红圈铃独立成账（见"弹波生成铃"段）。
///   4) 全局 Evt_BGW_BeHurt —— 命中时刻（只记战斗汇总日志，不参与任何调度）
///
/// 时序方案（预警窗口太短 16~266ms，盲人反应需 300~500ms，不能直接当提示音）：
///   - 排铃只认两张**官方表**（从游戏 pak 解出来的 attack-warnings 优先 / attack-skeletons 兜底）。
///     2026-10-11 清理：本机学出来的招式表（attack-movesets.json：起手→预警 WarnMs、预警→命中
///     HitLag、判定框/精确闪避窗口实测）整支删除——它自 2026-08-27 改"官方红圈唯一铃"起就只写不读；
///     同一次清理把 2026-09-28 起同样只写不读的"起手→命中"学习库残留（attack-timings.json）一并扫掉。
///   - 起手事件（锁定目标=玩家）才排铃；打别人、环境生物（青蛙/兔妖）都不排。
///   - 命中事件：只记汇总日志，不再配对/学习。
///
/// 单位级订阅防抖（血条状态闪烁会导致枚举忽有忽无、反复退订重订）：
///   起手事件回调里对攻击者按需订阅 + 周期扫描补充 + 连续缺席且近 60 秒无战斗活动才退订
///   （Boss 战保活，防漏预警）。
///
/// 时序（2026-10-11 用户要求**彻底撤掉 100ms 轮询**后重做）：
///   开局/收局全改订阅——单位级 <c>Evt_PlayMontageCallback</c>（游戏每次播放技能 montage 时广播
///   OnStarted / OnCompleted / OnBlendOut / OnInterrupted，见 BGS_PlayMontageProxyMgr）：
///     · OnStarted → 当场按动画名查表排铃（**不必再轮询等动画开播**；灵虚子那类"起手事件早于
///       动画 0~2s"由它兜住。起手时动画已经在播的，仍由起手回调自己排——同一张表、同一个排铃函数）；
///     · OnCompleted / OnBlendOut / OnInterrupted → 按 montage 对象精确撤掉这一招的铃
///       （**不必再轮询比对动画名**）。
///   到点响铃：一次性定时器（<c>Timer.Change</c> 到"最近一条铃的计划时刻"，响完重排；
///   **没铃挂着就 Change(Infinite) 停表——挂机/跑图时零唤醒**）。到点先校验一次动画钟
///   （还是那条动画吗？播到了吗？），对不上就地撤铃、读早了按当前播放位置重排。
///   2026-10-11 之前是 100ms 常驻周期定时器，每拍唤醒线程池线程并投递游戏线程；已整支删除。
///   （为什么到点还得有定时器：红圈铃要求"红圈出现前 400ms"，而游戏里那个时刻**没有任何事件**——
///   拿 3657 个动画的红圈时刻与判定框时刻对过，红圈离判定框中位数只有 0.109s、p75 0.346s，
///   红圈自己都不够早。所以提前量只能靠推算 + 到点唤醒，事件能管的只是"开局/收局"。）
/// 多攻击者：350ms 响铃闸统一挡（SpatialBeep 单声道，最紧急优先）；红圈铃撞闸延后 120ms 重试（至多 3 次）。
/// </summary>
public static class AttackAlertMonitor
{
    // ── 开关与参数 ──
    /// <summary>提示音总开关（Ctrl+G）。默认开启。</summary>
    public static volatile bool Enabled = true;

    /// <summary>攻击预警提示音开关设置（设置菜单/快捷键共用入口）。</summary>
    public static void SetEnabled(bool on) => Enabled = on;
    // 2026-10-11 清理：删掉 public const int LEAD_MS = 700（"命中前 700ms 响躲音"，2026-08-22 广智
    // 锁血实测用户反应中位 ~600ms 定下来的）。它只剩"起手默认提前量保底铃"一处引用，该铃当天撤掉。

    // 2026-10-11 清理：招式测绘探针整体删除（`ProbeEnabled` 开关 + ProbeLogWarn / ProbeLogSweep /
    // ProbeLogWarnEnd / ProbeLogSweepEnd 四条打印 + "铃→判定框"对账那一套）。它当初只为攒招式表的
    // 数据；招式表当天删除后，探针打出来的东西同样没有任何读者——**只写不读的负资产，不留**。
    // 连带退订了只服务它的五条事件：Evt_AttackWarnningCheckBegin/End、Evt_SweepCheckBegin/End、
    // Evt_SweepCheckInPreciseDodgeRange（最后一条连玩家侧兜底订阅 SubscribePlayer 一起撤）。

    // ── 全局订阅（BGW_EventCollection 单例，与 BattleDamageMonitor 同模式）────────
    static BGW_EventCollection? _global;
    static BGW_EventCollection.Del_BGW_UnitCastSkillSuccess? _onCast;
    static Del_Void_ActorActorFloat? _onHurt;
    static bool _globalSubscribed;

    // ── 2026-10-12 新增（第 1.2 条）：订"某个单位进战斗" ────────────────────────
    // 替掉什么：原来靠 RefreshUnitSubs 每 3 秒（实际约 4 秒）一次 cached:false 的
    // WorldEntityScanner.GetEnemyActors() 全量枚举，把场上所有敌人逐个补订预警事件。
    // 依据（反编译实锤）：
    //   · 事件声明 b1\BGS_EventCollectionCS.cs:1007
    //     <c>public Del_UnitInBattle Evt_BGS_UnitInBattle</c>，委托
    //     b1.EventDelDefine\Del_UnitInBattle.cs:3
    //     = (BGUCharacterCS BGUChr, string UnitGuid, int BattleInfoExtendID, bool CanForceLeaveBattle)
    //     —— 载荷直接带 actor，不用再全量枚举去认人；
    //   · 发点 b1\BUS_BattleStateComp.cs:1568（只在"这一拍刚变交战"时发，天然是边沿事件）；
    //   · 官方订阅 b1\BGS_GlobalBattleStateSystem.cs:27、b1\BUS_QuestSpawnWavesComp.cs:552；
    //   · 取事件集 b1\BGS_GSEventCollection.cs:5511/5516
    //     <c>BGS_GSEventCollection.Get(UObject)</c>（public static）。
    // 顺带补的功能洞：起手回调 OnUnitCastSkill 要求"锁定目标必须是玩家"才订阅
    // （见下面的 :502-503 判据），所以**正在打你毛猴/别的目标的怪永远不被订阅**，
    // 它之后朝你吐弹道就会漏"弹波铃"。改成进战斗即订阅，这个洞顺带补上。
    // 坑：这条事件对每个进战斗的单位都发（含友方/召唤物），得自己筛敌我
    // （BGUIsEnemyTeam + BGUIsUnitDead，与 WorldEntityScanner.IsHostileAlive 同口径）。
    static BGS_GSEventCollection? _battleEvents;          // 一条够用（game state 那条；Get 返回的就是它）
    static Del_UnitInBattle? _onUnitInBattle;
    static bool _battleEventsSubscribed;
    static bool _eventDriven;                             // 订上了 → RefreshUnitSubs 早退（全场枚举消失）
    static bool _gotUnitInBattleEvent;                    // 第一次真收到（实机对账一行 Info）

    /// <summary>本支的订阅扫描是否已被游戏事件接管（SceneMonitor 的 2 秒心跳据此给全场枚举上闸）。</summary>
    public static bool EventDriven => _eventDriven;

    // ── 单位级预警订阅簿（key = actor.Address 原生指针）────────
    sealed class UnitSub
    {
        public long Key;
        public AActor Actor = null!;
        public BUS_GSEventCollection? Col;
        public Del_OnNotifyStateSpawnProjectileObj? OnSpawnBullet;   // 弹波生成（2026-10-03：弹道出生即响一声）
        public Del_PlayMontageCallback? OnMontageCb;   // 2026-10-11：动画开始/结束（替代 100ms 轮询等开播/比对换动画）
        public Del_SetIsEnableCollisionHitMove? OnHitMove;   // 2026-10-22：位移窗（BANS_GSCloseHitMove）开启
        public int LastSkill;      // 最近一次起手的技能号（动画开始事件排铃时要用；0 = 本场还没起手过）
        public string Name = "?";
        public int MissCount;      // 连续缺席计数（防抖退订）
        public long LastActivity;   // 最近一次起手/预警/命中时刻（战斗中不退订）
    }
    static readonly Dictionary<long, UnitSub> _unitSubs = new();
    static long _lastUnitScanMs;

    // ── 最近起手账本（单位 → 最近一次起手的技能号与时刻）────────
    // 2026-10-11：这里原来是一份 PendingAttack 挂起清单（每段一条、每单位上限 8 条），专供招式表
    // 学习配对（认段/学延迟）；招式表删除后那份清单再没有任何读者，收成这一条账。
    // 现在唯一的读点是弹波铃：弹波出生时归账到"该怪最近一次起手"，按招限流（同一招最多 2 声）。
    static readonly Dictionary<long, (int Skill, long Cast)> _lastCastMs = new();

    // 官方骨架/预警表单铃（2026-08-26 一铃制）：无学习数据的攻击按 pak 表首段位置排【唯一一声】铃，
    // 动画钟触发（位置≥目标−提前量即响），免疫起手事件漂移/中途变速；墙钟 FireAt 仅作兜底。
    sealed class SkeletonBell
    {
        public long Key;
        public AActor? Actor;
        public string Name = "?";
        public int Skill;
        public long Cast;           // 起手 tick
        public string CastKey = ""; // 分组键："动画名#起手tick"
        public float Pos;           // 目标判定框位置（动画秒；到点校验与日志用）
        public long FireAt;         // 计划响铃 tick（2026-10-11 起是**主**时钟：一次性定时器按它排）
        public int LeadMs;          // 提前量（统一 WARN_LEAD_MS）
        public long MontageAddr;    // 本铃属于哪个 montage 对象（0=未知）——动画结束/打断事件按它精确撤铃
        public int ReArm;           // 到点校验发现"动画还没播到"（变速/暂停）→ 按当前播放位置重排，最多 2 次
        public int RetryCount;      // 撞车延迟重试次数（≥3 撤：防密集段乱序补响）
        public bool FromWaves;      // 这条铃来自弹道生成时刻表（2026-10-19）：响过就压掉紧随的出生铃
    }
    static readonly List<SkeletonBell> _skeletonBells = new();
    // 2026-10-11 清理：_skeletonFired（已响骨架铃记录）与 MAX_SKELETON_FIRED / SKELETON_RECON_WINDOW_MS /
    // SKELETON_RECON_TOL_S 三个常量只服务探针的"铃→判定框"对账，随探针一并删除。
    static readonly Dictionary<string, List<List<float>>> _skeletons = new();   // 动画名 → 变体(判定框位置秒)列表
    // 预警时刻表（2026-08-26）：动画名 → 官方红圈预警时刻(秒)。BANS_GSAttackWarnning。
    // 唯一预警铃（2026-08-27 用户定稿）的主数据源：连招每段原生都有红圈，逐段提醒。
    // 实测预警→判定框仅 ~100ms（给明眼玩家的最后闪红），盲人铃需提前 WARN_LEAD_MS 响。
    static readonly Dictionary<string, List<List<float>>> _warnings = new();   // 动画名 → 变体(官方预警时刻秒)列表
    // 弹道生成时刻表（2026-10-19 用户要求"先试试看加表"）：动画名 → 该动画里弹道出生的时刻(秒)。
    // 来源＝pak 解出来的 attack-waves.bundled.json（官方数据，不是本机学的）。**只在"两张表都没有这个
    // 动画"、且攻击者是 Boss/头目级**时才用它排铃：这些招的伤害源是弹本身、判定框挂在弹上，所以红圈表
    // 与判定框表里根本没有它们（亢金星君 50 个招里有 24 个是这一类；她一场 21 分钟放 327 次弹道，
    // 那些招此前一声表铃都没有）。铃的时刻 = 生成时刻 − WARN_LEAD_MS（与红圈铃同一个提前量）。
    static readonly Dictionary<string, List<List<float>>> _waves = new();
    const int WARN_LEAD_MS = 400;   // 唯一预警铃提前量：红圈出现前 400ms 响（≈判定框前 500ms，落在已验证 500~700ms 区间）
    const float MERGE_GAP_S = 0.5f; // 密集段合并阈值（2026-08-27 用户反馈"响几声没规律"）：间隔 <0.5s 的连续红圈段
                                    // 合并成一声（取组内第一段）——350ms 内玩家只能按一次闪避，逐段响是噪音且必撞闸乱序。

    // 全局响铃闸：350ms 内只放一声（SpatialBeep 单声道；连招多段/多怪合并）
    static long _lastBellMs;
    const int BELL_GATE_MS = 350;
    // 2026-10-11 清理：这里原来还有两本"普通铃"的账——_lastBellPerUnit（同怪最近响铃时刻，
    // 防同招重复铃）与 _bellsPerCast（每招响铃计数，配 MAX_BELLS_PER_CAST=3 闸）。两本账只被
    // FireBeep / PassCastBellCap / HasBellWithin 三处读写，随"起手默认提前量保底铃"一起删除。
    // 骨架铃自己的计数账（下面这本）保留：红圈/判定框铃仍靠它限流。
    static readonly Dictionary<long, (long Cast, int Count)> _skeletonRingsPerCast = new();
    const int MAX_SKELETON_RING_PER_CAST = 5;    // 骨架铃每招最多真响 5 声（一铃制下实际只用 1）

    // ── 弹波生成铃（2026-10-03 用户要求）────────────────────────────────
    // 触发点：BANS_GSSpawnBullets 的动画通知窗口一开，游戏立刻往**该单位的事件集合**广播
    // Evt_OnNotifyStateSpawnProjectileObj（BANS_GSSpawnBullets.cs:1014；载荷 FGSProjecttileObjSpawnNSInfo
    // 含弹道ID / 飞行速度 / 波数 / 每波发数 / 朝向）。这是"弹道刚出生"的精确实时锚点，
    // 且因为订阅按 actor 挂，天生知道是谁放的（不必像读弹道对象那样反查主人）。
    // 与红圈铃的分工：红圈铃响在"抬手"（对远程太早——翻滚无敌帧会先过期）；弹波铃响在
    // "弹道出生"，提前量 = 弹道飞行时间 = 距离 ÷ 速度 —— 慢波/远距离够用，贴脸高速弹仍不够
    // （黄风大圣实测中位仅 240ms，见 docs\开发进度-攻击预警探针.md 第五节）。
    // 闸门策略：**不走 350ms 全局闸**——弹波是独立伤害源，被红圈铃撞掉就等于没有；
    // 防吵只靠同怪 WAVE_BELL_MIN_GAP_MS 间隔 + 每招 MAX_WAVE_BELLS_PER_CAST 声上限。
    // 也**不与他人混账**：弹波有自己的同怪间隔账（_lastWaveBellMs），与红圈铃互不压制。
    static readonly Dictionary<long, (long Cast, int Count)> _waveBellsPerCast = new();
    static readonly Dictionary<long, long> _lastWaveBellMs = new();   // unitKey → 最近弹波铃 tick
    const int WAVE_BELL_MIN_GAP_MS = 600;    // 同怪两铃最小间隔（一波多发/连发时防连响）
    const int MAX_WAVE_BELLS_PER_CAST = 2;   // 同一招最多响 2 声
    const int WAVE_CAST_LOOKBACK_MS = 8000;  // 归账用：弹波铃认最近 8s 内的起手（对 _lastCastMs 的窗口）

    static bool _warningsLoaded;  // 预警表一次性载入守卫（同上）
    // 2026-10-11 补回：骨架表自己的载入守卫。原先那行 EnsureSkeletonsLoaded() 是挂在"招式表加载"
    // 函数里的（借 _segmentsLoaded 当守卫），招式表整支删除时它跟着一起没了 → 兜底表从此一条也没载入
    // （实机日志：11:13 那场还有「🗂 官方骨架表: 4811 条」，11:26 起只剩「🚨 预警表: 3984 条」）。
    // 兜底表必须在场：骨架表 4838 条里有 1173 个动画不在预警表内，缺了它这些招整招不响铃
    // （二郎神 AM_mgd_erlangshen_01_atk_18/23/58/72 等）。现在它独立成表、独立守卫。
    static bool _skeletonsLoaded;
    static bool _wavesLoaded;     // 弹道生成时刻表一次性载入守卫（2026-10-19）
    // 弹道表铃"真响过"的账（2026-10-19）：压掉同一次出手里紧跟着的那声"弹波出生铃"——
    // 表已经在弹道出生前 400ms 提醒过，出生时再响一次就成了同一招两声，玩家会以为有两波。
    static readonly Dictionary<long, long> _lastWaveTableRingMs = new();
    const int WAVE_TABLE_SUPPRESS_MS = 1500;   // 最近 1.5 秒内响过弹道表铃 → 这一声出生铃就不响了

    // ── 位移窗铃（2026-10-22，冲撞类招式）────────────────────────────
    // 起因：青背龙「远距离冲撞」实测提醒不及时。查 pak：他那一招是 AM_LYS_WuDuLong_03A_Atk_05，
    // 全长 9.35 秒，红圈排在 2.200 秒、判定排在 2.333 秒——**第一声铃要到 1.80 秒才响**，而它的
    // 身体位移在这段静默期里早就开始了；且这招的伤害是"撞到/推到"（碰撞位移），表里的红圈时刻
    // 跟"撞上你"没有固定对应关系。全 19 招里只有这一招挂了 BANS_GSCloseHitMove（关闭碰撞位移的窗口，
    // 全游戏 274 处用到；青背龙这一招另有 BANS_GSCollisionResponseToChannel）。
    // 这条铃的锚点因此不是"起手"，也不是"表里的时刻"，而是**游戏自己那个位移窗口打开的瞬间**：
    // BANS_GSCloseHitMove 一开始就广播 Evt_SetIsEnableCollisionHitMove(…, BANS_CloseHitMove, uid)
    // （反编译 BANS_GSCloseHitMove.GSNotifyBeginCS → BUS_CollisionHitMoveComp.OnSetIsEnableCollisionHitMove），
    // 纯事件、零轮询。音色按用户 2026-10-22 口径「统一所有音色」：与"躲"同为 1224.wav，
    // 只靠时机区分——早响 = 它开始动了（给方向，让你先转向/后撤），紧贴判定的 = 现在翻滚。
    // 只给 Boss/头目级、且**起手时离你 ≥4 米**才响（近身的招表铃已经够用，免得白吵）。
    static readonly Dictionary<long, long> _lastMoveBellMs = new();   // unitKey → 最近位移窗铃 tick
    const int MOVE_BELL_MIN_GAP_MS = 800;     // 同怪两铃最小间隔（一次冲撞里可能开两个窗口）
    const double MOVE_BELL_MIN_DIST_M = 4.0;  // 起手距离下限（米）：贴脸放招不响

    // 2026-09-28 清理：删除"起手→命中"学习库（原 _timings / TimingEntry / LearnTiming /
    // SaveTimingsNow / EnsureTimingsLoaded / SaveTimingsSoon / TimingsPath）——它只写不读。
    // 2026-10-11 清理：招式表整套一并删除（_segments / SegmentInfo / attack-movesets.bundled.json
    // 的读取、学习、落盘、版本头，以及只服务它的 PendingAttack 挂起清单与配套的四个配对常量）。
    // 理由同比更彻底：响铃自 2026-08-27 起只认官方红圈/判定框表，学出来的时长一个读者都没有；
    // 数据源全部以游戏 pak 解出来的两张官方表为准，不再有任何"本机学出来的表"。

    // ── 到点响铃定时器（2026-10-11：从 100ms 常驻轮询改成"只在真有铃挂着时才跑一次"的表）──
    // 无铃 → Change(Infinite)：表停着，一次都不醒。原 _schedTimer（100ms 周期）与 Tick() 已整支删除。
    static Timer? _bellTimer;

    const int UNIT_SCAN_INTERVAL_MS = 3000;   // 订阅扫描节流
    const int UNSUB_GRACE = 3;                // 连续 3 次扫描缺席才退订
    const int UNIT_INACTIVE_MS = 60000;       // 近 60 秒无战斗活动才允许退订（Boss 战保活）
    // 2026-10-11 清理：PRECISE_HIT_LAG_MS（250）、MAX_ACTIONABLE_LEAD_MS（900，"太早刹车"）、
    // MIN_UNIT_BELL_GAP_MS（900，同怪两铃最小间隔）、MAX_BELLS_PER_CAST（3，每招响铃上限）四条常量，
    // 原先只服务"挂起攻击到点响的普通铃"（FireBeep / PredictContact / PassCastBellCap 三处）。
    // 起手默认提前量保底铃当天撤掉后那条路径整体删除，四条常量随之删除（不留"备查"）。
    // 2026-10-11 清理：LEARN_MIN_MS / LEARN_MAX_MS（学习样本下限 300ms / 上限 8000ms）原先只被
    // 已删除的 LearnTiming（"起手→命中"库）使用，2026-09-28 起就没有任何引用，已删（不留"备查"）。
    // 同一次清理：COMBO_HIT_MS / COMBO_FOLLOW_WINDOW_MS（连招延续判定）只服务命中配对，
    // 随招式表一起删除。

    // ════════════════ 生命周期 ════════════════

    /// <summary>尝试订阅（SceneMonitor.OnTick 轮询驱动，内部防重 + 节流）。</summary>
    public static void TryInit(UObject context)
    {
        try
        {
            EnsureWarningsLoaded();
            EnsureSkeletonsLoaded();   // 预警表优先、它在后：排铃时 _warnings 先查，查不到才落到 _skeletons
            EnsureWavesLoaded();       // 2026-10-19：再往后一张——两张表都没有的弹道招用它（只对 Boss/头目级）
            SubscribeGlobal(context);
            SubscribeUnitInBattle(context);   // 2026-10-12 第 1.2 条：订"单位进战斗"，替掉 3 秒全场枚举补订
            RefreshUnitSubs();
            EnsureBellTimer();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] TryInit 异常: {ex.Message}");
        }
    }

    /// <summary>卸载/热重载：退订全部事件、停调度器、清空状态（程序集复用必须复位）。</summary>
    public static void Stop()
    {
        try
        {
            if (_global != null)
            {
                if (_onCast != null) _global.Evt_BGW_UnitCastSkillSuccess -= _onCast;
                if (_onHurt != null) _global.Evt_BGW_BeHurt -= _onHurt;
            }
        }
        catch { }
        // 2026-10-12：退订"单位进战斗"
        try
        {
            if (_battleEventsSubscribed && _battleEvents != null && _onUnitInBattle != null)
                _battleEvents.Evt_BGS_UnitInBattle -= _onUnitInBattle;
        }
        catch { }
        _battleEvents = null;
        _onUnitInBattle = null;
        _battleEventsSubscribed = false;
        _eventDriven = false;
        _gotUnitInBattleEvent = false;
        foreach (var key in _unitSubs.Keys.ToList()) UnsubscribeUnit(key);
        _unitSubs.Clear();
        _lastCastMs.Clear();
        _skeletonBells.Clear();
        _skeletonRingsPerCast.Clear();
        _waveBellsPerCast.Clear();
        _lastWaveBellMs.Clear();
        _lastMoveBellMs.Clear();   // 2026-10-22：位移窗铃的同怪间隔账一并清
        try { _bellTimer?.Dispose(); } catch { }
        _bellTimer = null;
        _global = null;
        _onCast = null;
        _onHurt = null;
        _globalSubscribed = false;
        _lastUnitScanMs = 0;
    }

    // ════════════════ 订阅管理 ════════════════

    static void SubscribeGlobal(UObject context)
    {
        if (_globalSubscribed) return;
        try
        {
            _global = BGW_EventCollection.Get(context);
            if (_global == null) return;
            _onCast = OnUnitCastSkill;
            _onHurt = OnBeHurt;
            _global.Evt_BGW_UnitCastSkillSuccess += _onCast;
            _global.Evt_BGW_BeHurt += _onHurt;
            _globalSubscribed = true;
            A11yLog.Info("[AttackAlert] ✅ 全局事件订阅完成（起手/命中）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 全局订阅失败: {ex.Message}");
        }
    }

    // 2026-10-11 清理：SubscribePlayer / UnsubscribePlayer 整体删除（连同 _playerBus / _playerBusKey /
    // _onPreciseWinPlayer 三个字段）——它只服务探针那条 🎯精确闪避窗口 日志；而那个事件自 2026-08-26
    // 起不响铃、2026-10-11 起连学习也没有了，挂着纯属白跑。

    /// <summary>2026-10-12 第 1.2 条：订"某个单位进战斗"（<c>Evt_BGS_UnitInBattle</c>）。
    /// 依据见上面「2026-10-12 新增」那段注释；订阅成功留一行 Info，失败一行 Warning。
    /// 注意事件只能 <c>+=</c>（官方用 <c>Delegate.Combine</c>，见 BIS_BossRushBattleManager.cs:40/42）。</summary>
    static void SubscribeUnitInBattle(UObject context)
    {
        if (_battleEventsSubscribed) return;
        try
        {
            var col = BGS_EventCollectionCS.Get(context);
            if (col == null) return;   // 世界还没起来：下轮心跳再试
            _onUnitInBattle = OnUnitInBattle;
            col.Evt_BGS_UnitInBattle += _onUnitInBattle;
            _battleEvents = col;
            _battleEventsSubscribed = true;
            _eventDriven = true;
            A11yLog.Info("[AttackAlert] ✅ 已订阅 Evt_BGS_UnitInBattle（单位进战斗即订阅预警，替掉 3 秒全场枚举）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 单位进战斗订阅失败（老的全场枚举兜底照跑）: {ex.Message}");
        }
    }

    /// <summary>某个单位进战斗（游戏线程回调，载荷直接带 actor）。
    /// 发点 b1\BUS_BattleStateComp.cs:1568；声明 b1\BGS_EventCollectionCS.cs:1007。
    /// 这里只做"当场订阅"，**不再跑任何全场枚举**：
    ///   · 跳过玩家自己与已在册单位；
    ///   · 自己筛敌我（这条事件对每个进战斗单位都发，含友方/召唤物/中立）——
    ///     口径与 WorldEntityScanner.IsHostileAlive 一致：BGUIsEnemyTeam(玩家,它) 且 !BGUIsUnitDead；
    ///     读不到玩家（还没进游戏）就先不订，等它下次真起手时由 OnUnitCastSkill 那条老路兜住。
    ///   · 顺带补的功能洞：原先只有"锁定目标=玩家"的怪才被订阅，正在打毛猴/别的目标的怪永远漏
    ///     —— 现在进战斗就订上，它之后朝你吐弹道就有"弹波铃"了。</summary>
    static void OnUnitInBattle(BGUCharacterCS BGUChr, string UnitGuid, int BattleInfoExtendID, bool CanForceLeaveBattle)
    {
        try
        {
            if (!_gotUnitInBattleEvent)
            {
                _gotUnitInBattleEvent = true;
                A11yLog.Info($"[AttackAlert] 📣 首次收到 Evt_BGS_UnitInBattle（单位进战斗，事件驱动补订生效）：{UnitGuid}");
            }
            if (!GameState.IsInGame) return;
            var actor = BGUChr;
            if (actor == null || actor.IsDestroyed) return;

            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (ReferenceEquals(actor, player)) return;                  // 玩家自己
            if (!WorldEntityScanner.IsHostileAlive(player, actor)) return;   // 友方/召唤物/中立：不订

            long key = KeyOf(actor);
            if (key == 0) return;
            EnsureUnitSubscribed(actor, key);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 单位进战斗处理异常: {ex.Message}");
        }
    }

    /// <summary>按需订阅（起手事件回调里调用，锁定目标的攻击者立刻挂上预警事件）。</summary>
    static void EnsureUnitSubscribed(AActor actor, long key)
    {
        if (_unitSubs.ContainsKey(key)) return;
        SubscribeUnit(actor, key);
    }

    /// <summary>周期扫描补充订阅（3 秒节流），连续缺席 UNSUB_GRACE 次才退订（防抖动）。
    /// 2026-10-11 起它还兼管一件原先由 100ms 调度 Tick 顺手做的事：不在游戏里就整体复位
    /// （起手账与响铃账作废）。本函数每 2 秒被 SceneMonitor 的后备表调一次，够用。
    /// <b>2026-10-12（第 1.2 条）：订上 <c>Evt_BGS_UnitInBattle</c> 之后这里整支早退</b>——
    /// 补订改由那条事件在"单位进战斗"当拍完成，全场枚举（这笔最贵的开销，每 3~4 秒一次
    /// <c>cached:false</c>）从此不再发生。退订宽限记账（MissCount / LastActivity）保留：
    /// 事件路径下不退订也不漏铃，兜底路径下照旧按老规矩收摊。</summary>
    static void RefreshUnitSubs()
    {
        var now = Environment.TickCount;
        if (now - _lastUnitScanMs < UNIT_SCAN_INTERVAL_MS) return;
        _lastUnitScanMs = now;

        // 离开游戏（回主菜单/换档）：起手账与响铃账全部作废，防串到下一场
        if (!GameState.IsInGame) { ResetBattleState(); return; }

        // ── 2026-10-12 事件驱动早退（第 1.2 条）──
        // 订上了就交给 Evt_BGS_UnitInBattle：这里不再枚举任何东西。
        // 唯一例外见下面那行"缓存暖场"——它只在换图之后的第一拍发生一次。
        if (_eventDriven) { WarmSceneCacheOnce(); return; }

        // ── 以下为兜底老路径（与 2026-10-12 之前逐字相同）──
        List<AActor> enemies;
        // 强制枚举（默认 cached=false）：本路径是 3s 周期缓存刷新者——战斗订阅要最新，
        // 顺带把 WorldEntityScanner 的场景缓存刷新到最新，CombatGate/TryCollectBosses/菜单共用（2026-08-27）
        try { enemies = WorldEntityScanner.GetEnemyActors(); }
        catch { return; }

        var alive = new HashSet<long>();
        foreach (var actor in enemies)
        {
            long key = KeyOf(actor);
            if (key == 0) continue;
            alive.Add(key);
            if (!_unitSubs.ContainsKey(key)) SubscribeUnit(actor, key);
        }

        foreach (var kv in _unitSubs.ToList())
        {
            if (alive.Contains(kv.Key))
            {
                kv.Value.MissCount = 0;
                continue;
            }
            // 连续缺席 UNSUB_GRACE 次 + 近 60 秒无战斗活动才退订
            // （2026-08-22：Boss 战时血条状态会闪烁导致枚举忽有忽无，活跃单位绝不退订，防漏预警）
            if (++kv.Value.MissCount >= UNSUB_GRACE &&
                now - kv.Value.LastActivity > UNIT_INACTIVE_MS)
                UnsubscribeUnit(kv.Key);
        }
    }

    /// <summary>2026-10-12 补的"缓存暖场"（第 1.2 条的配套，不改任何既有文件）：
    /// 撤掉这笔 3 秒 <c>cached:false</c> 全量枚举之后，<see cref="WorldEntityScanner"/> 的场景缓存
    /// 就少了一个周期性刷新者（原来它的注释明写"本路径是 3s 周期缓存刷新者"，CombatGate /
    /// TryCollectBosses / 菜单共用那份缓存）。换图时 <c>SceneMonitor</c> 会
    /// <c>InvalidateCache()</c>，缓存因此会**空着**——这里只在这种时候各补一次强制枚举。
    /// 判据很便宜：缓存有内容就直接返回（<c>GetEnemyActors(cached:true)</c> 在缓存为空时
    /// 自己会重建，所以"空"只会出现在换图后的第一拍）。
    /// <b>不改任何不在本次名单里的文件</b>，所以用这个办法而不是给 WorldEntityScanner 加属性。</summary>
    static void WarmSceneCacheOnce()
    {
        try
        {
            if (WorldEntityScanner.GetEnemyActors(cached: true).Count > 0) return;   // 缓存在场：什么都不做
            var enemies = WorldEntityScanner.GetEnemyActors();                        // 换图后第一拍：补一次
            if (enemies.Count > 0)
                A11yLog.Debug($"[AttackAlert] 场景缓存暖场（换图后补一次全量枚举，收 {enemies.Count} 个敌人）");
        }
        catch { }
    }

    /// <summary>不在游戏里（回主菜单/换档）整体复位：起手账、响铃、闸门账一律清空，表停掉。
    /// 2026-10-11 前这几行在 100ms 调度 Tick 的开头，Tick 已撤，挪到这里（3 秒节流够用）。</summary>
    static void ResetBattleState()
    {
        _lastCastMs.Clear();
        _skeletonBells.Clear();
        _waveBellsPerCast.Clear();
        _lastWaveBellMs.Clear();
        _lastMoveBellMs.Clear();
        try { _bellTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
    }


    /// <summary>记录单位战斗活动（起手/预警/命中时调用，游戏线程）。</summary>
    static void TouchActivity(long key)
    {
        if (_unitSubs.TryGetValue(key, out var sub)) sub.LastActivity = Environment.TickCount;
    }

    static void SubscribeUnit(AActor actor, long key)
    {
        try
        {
            var col = BUS_EventCollectionCS.Get(actor);
            var sub = new UnitSub
            {
                Key = key,
                Actor = actor,
                Col = col,
                Name = EnemyTracker.ResolveEnemyName(actor),
            };
            if (col != null)
            {
                sub.OnSpawnBullet = (ref FGSProjecttileObjSpawnNSInfo info, bool needStop, EProjectileSpawnMethod method, int uid)
                    => OnBulletSpawn(sub, info, method, uid);
                sub.OnMontageCb = (reason, montage, state) => OnMontageCallback(sub, reason, montage, state);
                sub.OnHitMove = (isEnable, reqType, reqId) => OnCloseHitMove(sub, reqType);
                // 2026-10-11：红圈开始/结束、判定框开始/结束、精确闪避窗口五条订阅撤掉（它们只服务探针；
                // "保活"这件事起手事件已经做了——每次攻击都先发 Evt_BGW_UnitCastSkillSuccess）。
                col.Evt_OnNotifyStateSpawnProjectileObj += sub.OnSpawnBullet;   // 弹波生成铃（2026-10-03）
                col.Evt_PlayMontageCallback += sub.OnMontageCb;                 // 动画开始/结束（2026-10-11，替代 100ms 轮询）
                col.Evt_SetIsEnableCollisionHitMove += sub.OnHitMove;           // 位移窗（2026-10-22，冲撞类招式）
            }
            _unitSubs[key] = sub;
            // Boss/头目订阅变更记 Info（诊断漏响用）；小怪 Debug 防刷屏
            if (IsBigUnit(actor)) A11yLog.Info($"[AttackAlert] 📡 订阅单位: {sub.Name}（预警集合 {(col != null ? "就绪" : "无")}）");
            else A11yLog.Debug($"[AttackAlert] 📡 订阅单位: {sub.Name}（预警集合 {(col != null ? "就绪" : "无")}）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 订阅单位失败: {ex.Message}");
        }
    }

    static void UnsubscribeUnit(long key)
    {
        if (!_unitSubs.TryGetValue(key, out var sub)) return;
        try
        {
            if (sub.Col != null)
            {
                if (sub.OnSpawnBullet != null) sub.Col.Evt_OnNotifyStateSpawnProjectileObj -= sub.OnSpawnBullet;
                if (sub.OnMontageCb != null) sub.Col.Evt_PlayMontageCallback -= sub.OnMontageCb;
                if (sub.OnHitMove != null) sub.Col.Evt_SetIsEnableCollisionHitMove -= sub.OnHitMove;
            }
        }
        catch { }
        _unitSubs.Remove(key);
        _lastCastMs.Remove(key);   // 退订即忘掉起手账（2026-10-11：原来那份挂起清单是随表清空的）
        _lastWaveTableRingMs.Remove(key);   // 2026-10-19：弹道表铃的"刚响过"账一并忘掉（防 actor 地址复用串账）
        _lastMoveBellMs.Remove(key);        // 2026-10-22：位移窗铃的同怪间隔账同理
        A11yLog.Debug($"[AttackAlert] 📴 退订单位: {sub.Name}");
    }

    /// <summary>是否 Boss/头目级单位（血条类型 BossBar/EliteBar；订阅变更日志分级用）。</summary>
    static bool IsBigUnit(AActor actor)
    {
        try
        {
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar == null) return false;
            return bar.BarType == BtlShare.EBGUBloodBarType.BossBar ||
                   bar.BarType == BtlShare.EBGUBloodBarType.EliteBar;
        }
        catch { return false; }
    }

    // ════════════════ 事件回调（游戏线程） ════════════════

    /// <summary>单位动画开始/结束（2026-10-11 接入，**替代 100ms 轮询**里"等动画开播"与"比对动画已换"两件事）。
    /// 游戏侧来源：BGS_PlayMontageProxyMgr 为每次技能 montage 建一个 UBGUPlayMontageCallbackProxy，
    /// 引擎回调一到就往**该单位的事件集合**广播 Evt_PlayMontageCallback(Reason, Montage, State)
    /// （Reason：NormalSkill/ChargeSkill/EngageSkill…；State：OnStarted/OnCompleted/OnBlendOut/
    ///  OnInterrupted/OnPlayFailed）。这里就是红圈铃的开局与收局：
    ///   · OnStarted → 当场按动画名查表排铃（起手事件早于动画 0~2s 的招靠它兜住；起手时动画已在播的
    ///     仍由起手回调排，两条入口同一个排铃函数、同一张表）；
    ///   · OnCompleted/OnBlendOut/OnInterrupted → 按 montage 对象精确撤掉这一招还没响的铃。</summary>
    static void OnMontageCallback(UnitSub sub, EMontageBindReason reason, UAnimMontage? montage, EMontageCallbackState state)
    {
        try
        {
            if (montage == null) return;
            if (!Enabled || !GameState.IsInGame) return;
            long mAddr = MontageKeyOf(montage);

            if (state == EMontageCallbackState.OnStarted)
            {
                // 只认"整身动画"：上身/左臂/右臂/附加层（UpperBody/LeftArm/RightArm/Additive）是**叠加**动作，
                // 不替换当前攻击动画，所以既不能拿它排铃、更不能拿它撤掉这招的铃（判据与游戏自己的
                // OnMoveWithAnimMontage 同源：UGSE_AnimFuncLib.GetMontageSlotName / MontageIsValidAdditive）。
                if (!IsFullBodyMontage(montage)) return;
                // 本场还没起手过的单位（巡逻/待机/受击/变身动画）不排铃：那不是"在打人的动画"，排了就骗滚
                if (sub.LastSkill <= 0) return;
                string animName = "";
                try { animName = montage.GetName(); } catch { }
                if (animName.Length == 0) return;

                // 新的整身动画开播 = 这只怪之前那条整身动画已经结束：它没响完的铃当场作废
                // （连招下一段 / 被打断改招 / 同一招连着放第二遍）。这里**按单位清空**而不是"只清不同
                // montage 的"：同一招连着放两遍时 montage 对象是同一个，只比地址会留下上一遍的铃重复响。
                DropBellsOfUnit(sub.Key);

                if (!_warnings.ContainsKey(animName) && !_skeletons.ContainsKey(animName) &&
                    !_waves.ContainsKey(animName)) return;   // 不在表内：静默
                var (_, pos, ok, _) = CurrentMontageOf(sub.Actor);
                float startPos = ok ? pos : 0f;
                TouchActivity(sub.Key);
                ScheduleSkeletonBells(sub.Key, sub.Actor, sub.Name, sub.LastSkill, animName, startPos,
                                      Environment.TickCount, mAddr, MontageRateOf(sub.Actor));
                A11yLog.Debug($"[AttackAlert] ▶动画开始 {sub.Name} 技能={sub.LastSkill} 动画={animName} 起播={startPos:F2}s 原因={reason}");
                return;
            }

            // 播完/淡出/被打断/播失败：这一招的铃到此为止（叠加动作不算，见上）
            if (!IsFullBodyMontage(montage)) return;
            DropBellsOfMontage(sub.Key, mAddr);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 动画事件处理异常: {ex.Message}");
        }
    }

    /// <summary>是否"整身"动画（会替换当前动画的）。叠加层（UpperBody/LeftArm/RightArm 槽、附加层）返回 false，
    /// 它们跑起来不影响正在播的攻击动画，不能用来排铃也不能用来撤铃。读不到就按整身处理（宁可多撤少排铃）。</summary>
    static bool IsFullBodyMontage(UAnimMontage? montage)
    {
        if (montage == null) return false;
        try
        {
            if (UGSE_AnimFuncLib.MontageIsValidAdditive(montage)) return false;
            var slot = UGSE_AnimFuncLib.GetMontageSlotName(montage, 0);
            if (slot.Equals(B1GlobalFNames.UpperBody) || slot.Equals(B1GlobalFNames.LeftArm) ||
                slot.Equals(B1GlobalFNames.RightArm)) return false;
            return true;
        }
        catch { return true; }
    }

    /// <summary>撤掉该单位全部未响铃（新的整身动画开播时清旧账）。</summary>
    static void DropBellsOfUnit(long key)
    {
        for (int i = _skeletonBells.Count - 1; i >= 0; i--)
        {
            var b = _skeletonBells[i];
            if (b.Key != key) continue;
            _skeletonBells.RemoveAt(i);
            A11yLog.Debug($"[AttackAlert] ⏱撤铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（已换动画）");
        }
    }

    /// <summary>撤掉该单位这条 montage 的未响铃（动画播完/淡出/被打断）。</summary>
    static void DropBellsOfMontage(long key, long mAddr)
    {
        if (mAddr == 0) return;
        for (int i = _skeletonBells.Count - 1; i >= 0; i--)
        {
            var b = _skeletonBells[i];
            if (b.Key != key || b.MontageAddr != mAddr) continue;
            _skeletonBells.RemoveAt(i);
            A11yLog.Debug($"[AttackAlert] ⏱撤铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（动画已结束）");
        }
    }

    static void OnUnitCastSkill(AActor actor, int skillId)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (ReferenceEquals(actor, player)) return;   // 玩家自己的技能

            // 只关心冲玩家来的攻击（实测：锁定目标判断可靠）
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(actor);
            if (target == null || !ReferenceEquals(target, player)) return;

            // 环境生物（兔子/青蛙那类 2.0 SZLC 野生动物，2026-09-21 用户要求排除）：
            // 它们不会打人，可游戏给它们挂了"敌对"旗、也会抛"放技能"事件 → 以前会把青蛙这类
            // 动作当成起手排预警铃（实机日志：🔇撞车延迟 青蛙 技能=471801）。这里直接不排铃，
            // 也不订阅它的预警事件（订阅在下面按需做）。名字表见 EnemyTracker.IsAmbientPrey。
            if (EnemyTracker.IsAmbientPrey((actor as BGUCharacterCS)?.GetResID() ?? 0) ||
                EnemyTracker.IsAmbientPreyByName(actor))
            {
                A11yLog.Debug($"[AttackAlert] 🐇 环境生物放技能：不排预警铃（技能={skillId}）");
                return;
            }

            long key = KeyOf(actor);
            if (key == 0) return;
            EnsureUnitSubscribed(actor, key);
            TouchActivity(key);
            // 记住这一招的技能号：起手早于动画时，铃由"动画开始事件"补排，那时要靠它认招
            if (_unitSubs.TryGetValue(key, out var usub)) usub.LastSkill = skillId;

            // 新一轮起手：清掉该攻击者旧的单铃（防旧招的铃串到新攻击；一铃制）
            _skeletonBells.RemoveAll(b => b.Key == key);

            var name = EnemyTracker.ResolveEnemyName(actor);

            // 2026-09-28 删除：这里原来还算了"起手时攻击者血量百分比"（hpTxt），注释写着"记入日志"，
            // 但那行日志早已不打这个字段——全项目搜过，hpTxt 只有赋值、没有任何读取点，等于每次敌人
            // 起手白读两次 GetAttrValue。要恢复这条线索，请把它真的拼进日志再提交，别再留"赋值不用"。

            var (castAnim, castPos, castOk, castMontage) = CurrentMontageOf(actor);

            // 响铃调度（2026-08-27 用户定稿·唯一预警铃）：起手统一排"红圈铃"——动画钟按播放位置
            // 触发（免疫起手事件漂移/变速），连招每段原生红圈逐段响。
            // 红圈唯一铃：响铃只认"官方红圈预警"——动画钟播到红圈前 WARN_LEAD_MS 即响"躲"
            // （连招每段原生都有红圈，逐段响；变速按播放位置自适应）。
            var nowCast = Environment.TickCount;
            // 起手账：弹波铃出生时按它归账（招式表那套分段挂起清单 2026-10-11 已随表删除）
            _lastCastMs[key] = (skillId, nowCast);

            if (castOk && castAnim.Length > 0)
            {
                if (_warnings.ContainsKey(castAnim) || _skeletons.ContainsKey(castAnim) || _waves.ContainsKey(castAnim))
                {
                    // 红圈表/判定框表有数据：排红圈铃（动画钟逐段触发）
                    // 2026-10-19：两张表都没有、但弹道表有（Boss/头目级的弹道招）也走这里，见排铃函数
                    ScheduleSkeletonBells(key, actor, name, skillId, castAnim, castPos, nowCast,
                                          MontageKeyOf(castMontage), MontageRateOf(actor));
                }
                // 2026-10-11 撤掉：这里原来还有一条"动画不在红圈/判定框表 → 按距离响一声默认提前量
                // 保底铃"（12m 内 = 起手后 0.5s，更远 = 1.2s；配 LEAD_MS=700 与"太早刹车"）。
                // 用户当天定稿原话：这条保底铃"纯多余、自作多情"，撤掉——表里查不到的招就整招不响，
                // 铃只留红圈/判定框表与弹波两条来源。
                LogCombatEvent("cast");
                return;
            }
            // 动画未开播/读不到（灵虚子起手事件常早于动画 0~2s）：什么都不做，等这条动画的 OnStarted
            // 事件（OnMontageCallback）按实际起播位置排铃——2026-10-11 前靠 100ms Tick 轮询等开播，已撤。
            LogCombatEvent("cast");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 起手处理异常: {ex.Message}");
        }
    }

    // 2026-10-11 清理：OnWarnBegin（红圈开始）与 OnSweepBegin（判定框开启）两个整身删除。
    // 它们那会儿只剩"TouchActivity 保活 + 探针打印/对账"两项；保活这件事**起手事件已经做了**
    // （每次攻击都先发 Evt_BGW_UnitCastSkillSuccess），所以订阅、回调、还有只被它们读的
    // ProbeLogWarn / ProbeLogSweep / ReconcileSkeletonSweep 一起撤——留着就是白跑游戏回调。

    static void OnBeHurt(AActor victim, AActor attacker, float dmg)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (!ReferenceEquals(victim, player)) return;   // 只关心玩家受击

            // 非战斗单位的伤害源（烧伤/毒区/环境/无血条弹波等）不配对、不响铃——
            // 2026-08-22 广智实测：火焚"伤害=9"每 1.5s 一跳刷屏且不可闪避；
            // 2026-08-23：火区 actor 也有血条数据（血条判定拦不住）→ 伤害恰好=9 一并按环境处理。
            // 2026-08-26：无血条攻击者日志明示（幽魂冲击波子弹无血条,疑似被这条静默了）
            if (dmg == 9f || BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(attacker) == null)
            {
                string aname = "?";
                try { aname = attacker.GetName(); } catch { }
                A11yLog.Info($"[AttackAlert] 👻未知来源受击 t={Environment.TickCount} 伤害={dmg:F0} 攻击者={aname}（无血条/疑似弹波，不响铃）");
                return;
            }

            long key = KeyOf(attacker);
            if (key == 0) return;
            TouchActivity(key);

            // 2026-10-11：招式表删除后，命中事件不再配对/学习——原来的"取候选挂起 → 按预警/判定框/
            // 窗口实测锚点认段 → 学 HitLag/SweepHitLag"整块撤掉，连招延续判定（_lastHitTick）随之删除。
            // 这里只剩记一笔战斗汇总（本回调仍在用：它也是"未知来源受击"那行日志的唯一出口）。
            LogCombatEvent("hit");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 命中处理异常: {ex.Message}");
        }
    }

    // ════════════════ 响铃调度 ════════════════

    // ── 战斗事件日志聚合（2026-08-27 性能优化，老师方案）──
    // 起手/命中/响铃每事件一条 Info 是战斗期磁盘 IO 大头（每秒 10~50 条），
    // 改 5 秒节流汇总；低频/异常路径（对账/撤铃/完美闪避/未知来源受击）保留完整日志。
    static long _aggLogMs;
    static int _aggCast, _aggHit, _aggBeep;

    static void LogCombatEvent(string kind)
    {
        if (kind == "hit") _aggHit++;
        else if (kind == "cast") _aggCast++;
        else _aggBeep++;
        var now = Environment.TickCount;
        if (now - _aggLogMs < 5000) return;
        _aggLogMs = now;
        int total = _aggCast + _aggHit + _aggBeep;
        if (total == 0) return;
        A11yLog.Info($"[AttackAlert] ⚡5s 战斗事件汇总: 起手 {_aggCast} / 命中 {_aggHit} / 响铃 {_aggBeep}");
        _aggCast = _aggHit = _aggBeep = 0;
    }

    /// <summary>建表（一次性，Timeout.Infinite 起步：没铃时它永远不醒）。</summary>
    static void EnsureBellTimer()
    {
        if (_bellTimer != null) return;
        _bellTimer = new Timer(_ =>
        {
            try { FThreading.RunOnGameThread(OnBellDeadline); }
            catch { }
        }, null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>把表排到"最近一条铃的计划时刻"；一条铃都没有就停表（Change(Infinite)）。
    /// 2026-10-11：这是全类**唯一**的定时器，且只在真挂着铃时才走——挂机/跑图/看 UI 时一次都不唤醒。</summary>
    static void ArmNextBellDeadline()
    {
        if (_bellTimer == null) return;
        try
        {
            long due = long.MaxValue;
            for (int i = 0; i < _skeletonBells.Count; i++)
                if (_skeletonBells[i].FireAt < due) due = _skeletonBells[i].FireAt;
            if (due == long.MaxValue)
            {
                _bellTimer.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }
            long wait = due - Environment.TickCount;
            if (wait < 1) wait = 1;                       // 已经过点：立刻校验一次
            if (wait > int.MaxValue - 1) wait = int.MaxValue - 1;
            _bellTimer.Change((int)wait, Timeout.Infinite);   // 一次性：响完在下面重排
        }
        catch { }
    }

    /// <summary>到点（游戏线程）：逐条校验并响铃，然后重排下一拍。
    /// 校验只有两条：① 还是这条 montage 吗（换了就撤——原来靠 100ms 轮询比对动画名，现由动画开始/
    /// 结束事件撤，这里只兜"事件漏发"）；② 动画真的播到"目标−提前量"了吗——没播到（中途变速/暂停）
    /// 就按当前位置重算到点时刻再等一次（最多 2 次），播到了、或动画钟读不到，就响。
    /// 2026-10-11 前的 100ms 常驻 Tick（过期清理 + 全量扫铃 + 等开播补排 + 对账清理）已整支删除：
    /// 过期清理挪到 RefreshUnitSubs / OnBeHurt，等开播挪到 OnMontageCallback，对账清理挪到这里。</summary>
    static void OnBellDeadline()
    {
        try
        {
            if (!GameState.IsInGame || _skeletonBells.Count == 0)
            {
                ArmNextBellDeadline();
                return;
            }

            long now = Environment.TickCount;
            if (!Enabled)
            {
                _skeletonBells.Clear();      // 总开关关了：铃全撤，表停
                ArmNextBellDeadline();
                return;
            }

            // 2026-10-11 撤掉：这里原来是"挂起攻击到点响铃"的循环（含 MAX_ACTIONABLE_LEAD_MS
            // "太早刹车"与 FireBeep 调用），只服务已删除的起手默认提前量保底铃。

            // 官方骨架/预警表单铃：动画钟逐段触发；350ms/每招上限在 FireSkeletonBell 内统一挡。
            // 2026-10-11 改法：这里不再"每 100ms 全量扫一遍位置"，而是只处理"计划时刻已经到了"的铃，
            // 到点校验一次（还是这条 montage 吗 / 播到了吗）。挂起攻击的"等动画开播"改由
            // OnMontageCallback（动画开始事件）当场补排，本处不再需要。
            for (int i = _skeletonBells.Count - 1; i >= 0; i--)
            {
                var b = _skeletonBells[i];
                if (now < b.FireAt) continue;                       // 还没到点（表按最早一条排的，正常不会走到）

                // ① 还是这条 montage 吗：换了说明这条攻击已经结束（动画结束事件漏发时在这里兜底）
                var (animName, pos, ok, curMontage) = CurrentMontageOf(b.Actor);
                if (ok)
                {
                    if (animName.Length == 0)
                    {
                        // 读到了但当前没有 montage 在播：这条攻击的动画已经停了（结束事件漏发时兜底）
                        // → 撤铃不响（2026-10-11 前这里会照计划响，等于对着已经收招的攻击喊"躲"）
                        _skeletonBells.RemoveAt(i);
                        A11yLog.Debug($"[AttackAlert] ⏱撤铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（动画已结束）");
                        continue;
                    }
                    long curAddr = MontageKeyOf(curMontage);
                    bool sameAnim = b.MontageAddr != 0 && curAddr != 0
                        ? b.MontageAddr == curAddr
                        : (b.CastKey.Length > 0 && b.CastKey.StartsWith(animName + "#", StringComparison.OrdinalIgnoreCase));
                    if (!sameAnim)
                    {
                        _skeletonBells.RemoveAt(i);
                        A11yLog.Debug($"[AttackAlert] ⏱撤铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（动画已切换）");
                        continue;
                    }
                    // ② 播到了吗：没播到（变速/暂停/读早）→ 按当前播放位置重算到点时刻，再等一次
                    float need = b.Pos - b.LeadMs / 1000f;
                    if (pos < need - 0.05f && b.ReArm < 2)
                    {
                        b.ReArm++;
                        float rate = MontageRateOf(b.Actor);
                        float rest = (need - pos) / (rate > 0.05f ? rate : 1f);
                        b.FireAt = now + (long)Math.Round(Math.Max(0.05f, rest) * 1000.0);
                        A11yLog.Debug($"[AttackAlert] ⏱铃重排 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（动画在 {pos:F2}s，还差 {rest:F2}s，第{b.ReArm}次）");
                        continue;
                    }
                }
                _skeletonBells.RemoveAt(i);
                FireSkeletonBell(b);
            }

            ArmNextBellDeadline();     // 表已空/已重排：回到"等最近的铃"或彻底停表
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 铃到点处理异常: {ex.Message}");
            ArmNextBellDeadline();
        }
    }

    /// <summary>红圈铃排程（2026-08-27 用户定稿·唯一预警铃）：把本动画里"还没播过"的红圈段全排上，
    /// 每段一条铃，各带自己的计划响铃时刻（t − WARN_LEAD_MS）。排完把一次性表排到最早那一条。
    /// 两个入口共用本函数：起手事件（动画已在播）与动画开始事件（起手早于动画 0~2s 的招）。
    /// 数据源：官方红圈时刻表（attack-warnings）优先；无红圈数据的动画用判定框时刻表兜底
    /// （判定框与红圈成对出现、同宽，仅差 ~0.1s，见类头"为什么到点还得有定时器"）。
    /// 2026-10-11：FireAt 从"墙钟兜底"升级为**主时钟**（原先只用来在动画钟读不到时兜底），
    /// 因此这里要带上 montage 对象地址（结束/打断事件按它精确撤铃）与播放倍率（变速招按倍率折算）。</summary>
    static void ScheduleSkeletonBells(long key, AActor? actor, string name, int skill, string animName,
        float castPos, long castTick, long montageAddr, float rate)
    {
        try
        {
            if (skill <= 0 || string.IsNullOrEmpty(animName) || actor == null || actor.IsDestroyed) return;
            // 转身动画（Turn_*）不是攻击：不给铃，防骗滚（2026-08-27 灵虚子 102553 实测）
            if (animName.IndexOf("Turn_", StringComparison.OrdinalIgnoreCase) >= 0) return;
            List<float>? positions = null;
            bool fromWaves = false;
            if (_warnings.TryGetValue(animName, out var wVariants) && wVariants.Count > 0)
                positions = wVariants[0];
            else if (_skeletons.TryGetValue(animName, out var skVariants) && skVariants.Count > 0)
            {
                // 无红圈数据：判定框时刻兜底（黑风大王等动画不带 BANS_GSAttackWarnning）
                positions = skVariants[0];
            }
            else if (_waves.TryGetValue(animName, out var wvVariants) && wvVariants.Count > 0 && IsBigUnit(actor))
            {
                // 两张表都没有（2026-10-19）：弹道生成时刻表兜底，铃打在"生成前 WARN_LEAD_MS"。
                // 这类招的伤害源是弹本身、判定框挂在弹上，红圈/判定框表里根本没有它们，而弹波出生铃
                // 又没有提前量（弹速很快时来不及）。**只给 Boss/头目级**：小怪的弹道招一直靠出生铃，
                // 加表会让小怪的同一招从一声变两声，先不动它们。
                positions = wvVariants[0];
                fromWaves = true;
            }
            if (positions == null || positions.Count == 0) return;

            var chosen = positions.Where(t => t >= castPos + 0.05f).ToList();
            if (chosen.Count == 0) return;

            // 密集段合并（2026-08-27 用户反馈"响几声没规律"）：间隔 < MERGE_GAP_S 的连续段合并成一声
            // （取组内第一段）——350ms 内玩家只能按一次闪避，密集段逐声是噪音且必撞 350ms 闸乱序补响
            // （102502 实测：4 段挤在 0.4s 内，第 2~4 声全被延迟重试，顺序打乱）。
            // 间隔 ≥ 阈值的段各自独立响（可分辨、有规律）。
            var merged = new List<float>();
            foreach (var t in chosen)
                if (merged.Count == 0 || t - merged[merged.Count - 1] >= MERGE_GAP_S) merged.Add(t);

            int leadMs = WARN_LEAD_MS;
            long now = Environment.TickCount;
            float useRate = rate > 0.05f ? rate : 1f;
            foreach (var t in merged)
            {
                // 计划时刻 = 现在 + (目标时刻 − 提前量 − 当前播放位置) ÷ 倍率
                double restS = (t - leadMs / 1000.0 - castPos) / useRate;
                _skeletonBells.Add(new SkeletonBell
                {
                    Key = key,
                    Actor = actor,
                    Name = name,
                    Skill = skill,
                    Cast = castTick,
                    CastKey = animName + "#" + castTick,
                    Pos = t,
                    FireAt = now + (long)Math.Round(Math.Max(0.0, restS) * 1000.0),
                    LeadMs = leadMs,
                    MontageAddr = montageAddr,
                    FromWaves = fromWaves,
                });
            }
            if (fromWaves)
                A11yLog.Info($"[AttackAlert] 🌊波表铃 {name} 技能={skill} 动画={animName} 排 {merged.Count} 段"
                             + $"（弹道生成时刻表，起播 {castPos:F2}s）");
            ArmNextBellDeadline();    // 排上就立刻把表排到最早那一条（2026-10-11：表只在有铃时走）
            LogCombatEvent("beep");   // 红圈铃排铃（聚合，2026-08-27：每铃一条 Info 是战斗期 IO 大头）
        }
        catch { }
    }

    /// <summary>montage 对象身份（原生指针）。铃按它认"我属于哪一次动画播放"，动画结束/打断事件
    /// 拿同一个值来精确撤铃（同名动画重播也不会串账：新一次播放的地址相同，但排铃时旧账已被撤）。</summary>
    static long MontageKeyOf(UAnimMontage? montage)
    {
        try { return montage == null ? 0 : montage.Address.ToInt64(); }
        catch { return 0; }
    }

    /// <summary>该单位当前 montage 的播放倍率（读不到按 1 倍）。排铃折算计时用。</summary>
    static float MontageRateOf(AActor? actor)
    {
        try
        {
            if (actor == null || actor.IsDestroyed) return 1f;
            var anim = actor.GetComponentByClass<USkeletalMeshComponent>()?.GetAnimInstance();
            if (anim == null) return 1f;
            var montage = anim.GetCurrentActiveMontage();
            if (montage == null) return 1f;
            float r = anim.Montage_GetPlayRate(montage);
            return r > 0.05f ? r : 1f;
        }
        catch { return 1f; }
    }

    /// <summary>动画钟（2026-08-26）：读敌人当前正在播放的 montage 名字 + 播放位置（秒）+ 对象本身。
    /// 返回 (名字, 位置, ok, montage)；ok=false = 读取失败，名字空 = 当前无 montage。
    /// 2026-10-11 起多返回 montage 对象：排铃要记 montage 地址（结束事件按它撤铃）。</summary>
    static (string Name, float Pos, bool Ok, UAnimMontage? Montage) CurrentMontageOf(AActor? actor)
    {
        try
        {
            if (actor == null || actor.IsDestroyed) return ("", 0, true, null);
            var mesh = actor.GetComponentByClass<USkeletalMeshComponent>();
            if (mesh == null) return ("", 0, false, null);
            var anim = mesh.GetAnimInstance();
            if (anim == null) return ("", 0, false, null);
            var montage = anim.GetCurrentActiveMontage();
            if (montage == null) return ("", 0, true, null);
            string name;
            try { name = montage.GetName(); } catch { name = ""; }
            if (name.Length == 0) return ("", 0, false, montage);
            float pos = anim.Montage_GetPosition(montage);
            return (name, pos, true, montage);
        }
        catch { return ("", 0, false, null); }
    }

    /// <summary>骨架铃到点响（游戏线程）。守卫：目标仍是玩家 + 每招响铃上限 + 350ms 全局闸（撞车延后重试）。
    /// 2026-10-11：返回值随"铃→判定框"对账一起删除（原来 true=真响了进对账记录，false=被守卫吞掉），改 void。</summary>
    static void FireSkeletonBell(SkeletonBell b)
    {
        try
        {
            if (!Enabled) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (b.Actor == null || b.Actor.IsDestroyed) return;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(b.Actor);
            if (target != null && !ReferenceEquals(target, player)) return;   // 目标换人 → 不响
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;
            // 骨架铃不走同怪 900ms 防吵闸（2026-08-26 实机修）：多段连招的后续段铃被它整段吞掉
            // （102509 排 5 段只响第 1 段，后 4 段连环吞）。骨架铃有"动画钟播到才响"的天然约束，
            // 不会连环吵；防叠音只靠 350ms 全局闸 + 每招 5 声上限（下述 PassBellGate/PassSkeletonCastCap）。
            if (!PassBellGate())
            {
                // 撞车重试有上限（2026-08-27）：密集段合并后仍可能撞车，无限重试会乱序补响
                // （102502 实测：第 4 段铃拖到命中后才响）。重试 ≥3 次仍被吞 → 撤，防乱序。
                if (++b.RetryCount >= 3)
                {
                    A11yLog.Info($"[AttackAlert] 🔇撤铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（350ms闸重试{b.RetryCount}次仍被吞，防乱序）");
                    return;
                }
                b.FireAt = Environment.TickCount + 120;
                _skeletonBells.Add(b);
                A11yLog.Info($"[AttackAlert] 🔇撞车延迟 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（骨架铃，350ms闸，120ms后重试）");
                return;
            }
            // 骨架铃独立预算 + 只算真响（2026-08-26 战测：与普通铃共预算、吞铃烧预算 → 连招第3+段全静默挨打）
            if (!PassSkeletonCastCap(b.Key, b.Cast))
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（骨架铃，本招已达{MAX_SKELETON_RING_PER_CAST}声上限）");
                return;
            }
            var ap = b.Actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(b.Actor);
            // 2026-10-13：PlayDodge 换了音色（1224.wav，0.5 秒），调用点这里不用动——响的还是共享那条
            // 声道（当天先开过"第四条独立声道"、用户当天拍板撤掉，口径见 SpatialBeep.PlayDodge）。
            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);
            // 2026-10-11 清理：这里原来还记一笔 _lastBellPerUnit[b.Key]（同怪最近响铃时刻）；那本账
            // 只被"红圈到达兜底铃"读，随它一起删除（红圈铃现在只靠下面这本每招计数账限流）。
            if (b.FromWaves) _lastWaveTableRingMs[b.Key] = Environment.TickCount;   // 2026-10-19：这一声已经提前 400ms 提醒过
            LogCombatEvent("beep");   // 骨架铃响铃（聚合，2026-08-27：每铃一条 Info 是战斗期 IO 大头）
            return;
        }
        catch { return; }
    }

    /// <summary>弹波生成铃（2026-10-03）：游戏在这只怪放弹波的瞬间广播本事件（载荷带弹道ID/速度/波数）。
    /// 每次生成都记一条 Info（试玩期要数据，含被吞的）；响铃受同怪间隔 + 每招上限约束，
    /// 不走 350ms 全局闸（理由见常量段注释）。HRTF 未就绪 → 念"躲"。</summary>
    static void OnBulletSpawn(UnitSub sub, FGSProjecttileObjSpawnNSInfo? info, EProjectileSpawnMethod method, int uid)
    {
        try
        {
            if (!Enabled || !GameState.IsInGame) return;
            var actor = sub.Actor;
            if (actor == null || actor.IsDestroyed) return;
            TouchActivity(sub.Key);
            // 环境生物（青蛙/兔妖等）也会放弹波，不排铃（与 OnUnitCastSkill 同口径）
            if (EnemyTracker.IsAmbientPrey((actor as BGUCharacterCS)?.GetResID() ?? 0) ||
                EnemyTracker.IsAmbientPreyByName(actor)) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(actor);
            if (target != null && !ReferenceEquals(target, player)) return;   // 打别人（含友方召唤物）→ 不响
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;

            int pid = -1, waves = 0, perWave = 0;
            string spdTxt = "?";
            if (info != null)
            {
                pid = info.ProjectileID;
                waves = info.SpawnWave;
                perWave = info.SpawnNumPerWave;
                var spd = info.ProjectileFlySpd.Spd;
                spdTxt = $"{spd.LeftValue:F0}~{spd.RightValue:F0}";
            }
            double dist = DistanceToPlayerM(actor);
            A11yLog.Info($"[AttackAlert] 🌊弹波生成 {sub.Name} 弹道ID={pid} 通知ID={uid} 方式={method} 弹速={spdTxt} 波={waves}×{perWave} 距={dist:F1}m");

            long now = Environment.TickCount;
            // 归账到该怪最近一次起手（找不到就当独立一波，只受同怪间隔约束）
            long castTick = 0;
            if (_lastCastMs.TryGetValue(sub.Key, out var cast) && now - cast.Cast <= WAVE_CAST_LOOKBACK_MS)
                castTick = cast.Cast;
            // 2026-10-19：这一次出手刚才已经响过"弹道表铃"（表里预测的生成时刻 − 400ms），
            // 出生这一拍就不再响第二声——否则同一招两声，玩家会当成两波都要躲。
            if (_lastWaveTableRingMs.TryGetValue(sub.Key, out var wt) && now - wt < WAVE_TABLE_SUPPRESS_MS)
            {
                A11yLog.Info($"[AttackAlert] 🔇吞弹波铃 {sub.Name} 弹道ID={pid}（{now - wt}ms 前已响过弹道表铃）");
                return;
            }
            if (_lastWaveBellMs.TryGetValue(sub.Key, out var lastTick) && now - lastTick < WAVE_BELL_MIN_GAP_MS)
            {
                A11yLog.Info($"[AttackAlert] 🔇吞弹波铃 {sub.Name} 弹道ID={pid}（同怪{WAVE_BELL_MIN_GAP_MS}ms闸）");
                return;
            }
            if (castTick > 0)
            {
                _waveBellsPerCast.TryGetValue(sub.Key, out var e);
                if (e.Cast != castTick) e = (castTick, 0);
                if (e.Count >= MAX_WAVE_BELLS_PER_CAST)
                {
                    A11yLog.Info($"[AttackAlert] 🔇吞弹波铃 {sub.Name} 弹道ID={pid}（本招已达{MAX_WAVE_BELLS_PER_CAST}声上限）");
                    return;
                }
                _waveBellsPerCast[sub.Key] = (castTick, e.Count + 1);
            }

            _lastWaveBellMs[sub.Key] = now;
            var ap = actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            // 2026-10-13：同骨架铃——PlayDodge 里换成了 1224.wav 音色（共享声道，见 SpatialBeep.PlayDodge）。
            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);
            LogCombatEvent("beep");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 弹波铃异常: {ex.Message}");
        }
    }

    /// <summary>位移窗铃（2026-10-22）：单位一开「关闭碰撞位移」窗口（BANS_GSCloseHitMove）就响一声"叮"。
    /// 这一声的意思是"它开始动了"，方位按该单位给；与"躲"分工见常量段注释。
    /// 守卫与其他铃同口径：只认锁定目标=玩家的 Boss/头目、环境生物不响、页面被挡不响。</summary>
    static void OnCloseHitMove(UnitSub sub, ECollisionHitMoveEnableReqType reqType)
    {
        try
        {
            // 只认这一种请求类型：别的（Dead/Buff/AnimSync/Interact…）都不是"冲撞开局"
            if (reqType != ECollisionHitMoveEnableReqType.BANS_CloseHitMove) return;
            if (!Enabled || !GameState.IsInGame) return;
            var actor = sub.Actor;
            if (actor == null || actor.IsDestroyed) return;
            TouchActivity(sub.Key);
            if (!IsBigUnit(actor)) return;   // 只给 Boss/头目（小怪用这条会吵）
            if (EnemyTracker.IsAmbientPrey((actor as BGUCharacterCS)?.GetResID() ?? 0) ||
                EnemyTracker.IsAmbientPreyByName(actor)) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(actor);
            if (target != null && !ReferenceEquals(target, player)) return;   // 打别人 → 不响
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;

            double dist = DistanceToPlayerM(actor);
            long now = Environment.TickCount;
            if (dist >= 0 && dist < MOVE_BELL_MIN_DIST_M)
            {
                A11yLog.Info($"[AttackAlert] 🔇吞位移铃 {sub.Name} 距={dist:F1}m（近身，表铃已覆盖）");
                return;
            }
            if (_lastMoveBellMs.TryGetValue(sub.Key, out var last) && now - last < MOVE_BELL_MIN_GAP_MS)
            {
                A11yLog.Info($"[AttackAlert] 🔇吞位移铃 {sub.Name}（同怪{MOVE_BELL_MIN_GAP_MS}ms闸）");
                return;
            }
            // 刚响过"躲"就别掐它（共享声道，Play 会把它 Stop 掉）
            if (_lastBellMs != 0 && now - _lastBellMs < BELL_GATE_MS)
            {
                A11yLog.Info($"[AttackAlert] 🔇吞位移铃 {sub.Name}（{now - _lastBellMs}ms 前刚响过躲铃）");
                return;
            }
            _lastMoveBellMs[sub.Key] = now;
            var ap = actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            // 2026-10-22 用户口径「统一所有音色，都用我那个自定义的音色」：这条也用 1224.wav 那条
            // （与"躲"同音色、同声道）。区分只靠时机：早响的那声是"它动了"，紧贴判定的那声是"躲"。
            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("它动了", interrupt: true);
            A11yLog.Info($"[AttackAlert] 🏃位移窗铃 {sub.Name} 距={dist:F1}m 请求={reqType}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 位移窗铃异常: {ex.Message}");
        }
    }

    // 2026-10-11 清理：这里原来是 FireBeep（响一个挂起攻击的"普通铃"：同怪 900ms 闸 + 350ms 全局闸
    // 撞车延迟重试 + 每招 3 声上限）与 HasBellWithin（同招重复铃判定）。它们是"起手默认提前量保底铃"
    // 与"红圈到达兜底铃"的共用出口，两条铃当天都被用户撤掉，这两个函数连同 _lastBellPerUnit /
    // _bellsPerCast / MIN_UNIT_BELL_GAP_MS / MAX_BELLS_PER_CAST 一并删除（全仓已无调用点）。

    /// <summary>全局响铃闸：350ms 内只放一声，返回 false = 本次被吞。</summary>
    static bool PassBellGate()
    {
        var now = Environment.TickCount;
        if (now - _lastBellMs < BELL_GATE_MS) return false;
        _lastBellMs = now;
        return true;
    }



    // 2026-10-11 清理：这里原来是 AnchorOf（挂起段的调度锚点）、PredictContact（该段"预测命中时刻"，
    // 供 MAX_ACTIONABLE_LEAD_MS"太早刹车"用）与 PassCastBellCap（每招 3 声上限闸）三个函数。
    // 它们只服务"起手默认提前量保底铃"，该铃当天撤掉后一并删除；红圈/判定框铃的限流仍由下面
    // PassSkeletonCastCap 独立记账。

    /// <summary>骨架铃独立响铃计数闸（2026-08-26 战测）：同一攻击者同一次起手最多 MAX_SKELETON_RING_PER_CAST 声。
    /// 2026-10-11：原先的"普通铃"账（_bellsPerCast / MAX_BELLS_PER_CAST=3）已删除，本闸现在是唯一的每招限流。</summary>
    static bool PassSkeletonCastCap(long key, long castTick)
    {
        if (_skeletonRingsPerCast.TryGetValue(key, out var e) && e.Cast == castTick)
        {
            if (e.Count >= MAX_SKELETON_RING_PER_CAST) return false;
            _skeletonRingsPerCast[key] = (castTick, e.Count + 1);
            return true;
        }
        _skeletonRingsPerCast[key] = (castTick, 1);
        return true;
    }


    /// <summary>官方骨架表加载（2026-08-25）：attack-skeletons.bundled.json，
    /// JSONL {"k":"1024_102432","v":"1.931:2.071:3.467:4.433|…"}，v=变体列表，变体=判定框位置(动画秒)冒号分隔。</summary>
    static void EnsureSkeletonsLoaded()
    {
        if (_skeletonsLoaded) return;
        _skeletonsLoaded = true;   // 只载入一次：静态表文件，会话内不会变（2026-08-26 治每 2s 重读刷屏）
        try
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "attack-skeletons.bundled.json");
            if (!File.Exists(path)) { A11yLog.Info("[AttackAlert] 🗂 官方骨架表: 无文件（跳过）"); return; }
            int skipped = 0;
            foreach (var line in File.ReadAllLines(path, System.Text.Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{")) continue;
                string? k = ExtractStr(line, "\"k\":");
                string? v = ExtractStr(line, "\"v\":");
                if (string.IsNullOrEmpty(k) || string.IsNullOrEmpty(v)) continue;
                // 受击/死亡动画也带判定框模板（_bh_/_die_ 前缀），播放时敌方非攻击状态，
                // 若被误配会朝"正在挨打的怪"排"躲"铃（2026-08-26 加载时过滤）
                if (k!.IndexOf("_bh_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    k.IndexOf("_die_", StringComparison.OrdinalIgnoreCase) >= 0)
                { skipped++; continue; }
                var variants = new List<List<float>>();
                foreach (var varStr in v!.Split('|'))
                {
                    var lst = new List<float>();
                    foreach (var p in varStr.Split(':'))
                        if (float.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0.05f)
                            lst.Add(f);
                    if (lst.Count > 0) variants.Add(lst);
                }
                if (variants.Count > 0)
                {
                    // 同动画多行(补丁重复挂载)取判定框最全的一条,防残缺行覆盖(2026-08-26 修)
                    if (!_skeletons.TryGetValue(k!, out var existing) || existing[0].Count < variants[0].Count)
                        _skeletons[k!] = variants;
                }
            }
            A11yLog.Info($"[AttackAlert] 🗂 官方骨架表: {_skeletons.Count} 条已载入{(skipped > 0 ? $"（过滤受击/死亡动画 {skipped} 条）" : "")}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 骨架表加载失败: {ex.Message}");
        }
    }

    /// <summary>弹道生成时刻表加载（2026-10-19）：attack-waves.bundled.json，
    /// JSONL {"k":"动画名","v":"t1:t2:..."}，v=该动画里弹道出生的时刻(动画秒)。
    /// 只在红圈表与判定框表都没有这个动画时被查（见排铃函数），且只对 Boss/头目级生效。
    /// 受击/死亡动画过滤与另两张表同口径。</summary>
    static void EnsureWavesLoaded()
    {
        if (_wavesLoaded) return;
        _wavesLoaded = true;   // 只载入一次：静态表文件，会话内不会变
        try
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "attack-waves.bundled.json");
            if (!File.Exists(path)) { A11yLog.Info("[AttackAlert] 🌊 弹道表: 无文件（跳过，第三张表不参与）"); return; }
            int filtered = 0;
            foreach (var line in File.ReadAllLines(path, System.Text.Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{")) continue;
                string? k = ExtractStr(line, "\"k\":");
                string? v = ExtractStr(line, "\"v\":");
                if (string.IsNullOrEmpty(k) || string.IsNullOrEmpty(v)) continue;
                if (k!.IndexOf("_bh_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    k.IndexOf("_die_", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                // 这张表是"弹道出生时刻"，入场/死亡/走路这几类动画也可能带弹道（入场特效、尸块），
                // 但它们不是"要躲的攻击"——对 Boss/头目级排铃会变成"一上场就响一声躲"（2026-10-19 加过滤）。
                string lk = k.ToLowerInvariant();
                if (lk.Contains("_enter") || lk.Contains("enter_") || lk.Contains("_die") ||
                    lk.Contains("_bwalk") || lk.Contains("_walk") || lk.Contains("_run"))
                { filtered++; continue; }
                var lst = new List<float>();
                foreach (var p in v!.Split(':'))
                    if (float.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0.05f)
                        lst.Add(f);
                if (lst.Count == 0) continue;
                var variants = new List<List<float>> { lst };
                if (!_waves.TryGetValue(k!, out var existing) || existing[0].Count < variants[0].Count)
                    _waves[k!] = variants;
            }
            if (_waves.Count > 0)
                A11yLog.Info($"[AttackAlert] 🌊 弹道表: {_waves.Count} 条已载入（两张表都没有的弹道招，只对 Boss/头目级）"
                             + (filtered > 0 ? $"（过滤入场/死亡/走路 {filtered} 条）" : ""));
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 弹道表加载失败: {ex.Message}");
        }
    }

    /// <summary>预警时刻表加载（2026-08-26）：attack-warnings.bundled.json，
    /// JSONL {"k":"动画名","v":"t1:t2:..."}，v=官方红圈预警时刻(动画秒，250ms 合并)。</summary>
    static void EnsureWarningsLoaded()
    {
        if (_warningsLoaded) return;
        _warningsLoaded = true;   // 只载入一次：静态表文件，会话内不会变（2026-08-26 治每 2s 重读刷屏）
        try
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "attack-warnings.bundled.json");
            if (!File.Exists(path)) { A11yLog.Info("[AttackAlert] 🚨 预警表: 无文件（跳过）"); return; }
            foreach (var line in File.ReadAllLines(path, System.Text.Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{")) continue;
                string? k = ExtractStr(line, "\"k\":");
                string? v = ExtractStr(line, "\"v\":");
                if (string.IsNullOrEmpty(k) || string.IsNullOrEmpty(v)) continue;
                // 受击/死亡动画过滤（与骨架表同口径）
                if (k!.IndexOf("_bh_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    k.IndexOf("_die_", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var lst = new List<float>();
                foreach (var p in v!.Split(':'))
                    if (float.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0.05f)
                        lst.Add(f);
                if (lst.Count == 0) continue;
                // 同名多行(补丁重复挂载)取最全一条（与骨架表同构：变体列表）
                var variants = new List<List<float>> { lst };
                if (!_warnings.TryGetValue(k!, out var existing) || existing[0].Count < variants[0].Count)
                    _warnings[k!] = variants;
            }
            if (_warnings.Count > 0)
                A11yLog.Info($"[AttackAlert] 🚨 预警表: {_warnings.Count} 条已载入");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 预警表加载失败: {ex.Message}");
        }
    }


    // ════════════════ 工具 ════════════════

    static long KeyOf(AActor actor)
    {
        try { return actor.Address.ToInt64(); }
        catch { return 0; }
    }

    /// <summary>攻击者到玩家的直线距离（米，UE 单位 cm ÷ 100）。</summary>
    static double DistanceToPlayerM(AActor actor)
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return -1;
            var pp = player.GetActorLocation();
            var ap = actor.GetActorLocation();
            double dx = ap.X - pp.X;
            double dy = ap.Y - pp.Y;
            double dz = ap.Z - pp.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0;
        }
        catch { return -1; }
    }

    // 极简 JSONL 字段提取（格式自产自销）
    static string? ExtractStr(string line, string key)
    {
        int i = line.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return null;
        i += key.Length;
        if (i < line.Length && line[i] == '"') i++;
        int j = line.IndexOf('"', i);
        if (j < 0) return null;
        return line.Substring(i, j - i);
    }

}
