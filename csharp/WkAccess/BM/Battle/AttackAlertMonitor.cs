using System.Threading;
using b1.EventDelDefine;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 攻击预警提示音（响铃版 + 招式表积累）。
///
/// 响铃来源（2026-10-11 用户定稿·**只有两条**，别再自作多情加第三条）：
///   ① 红圈铃（主力）：起手时按敌人当前 montage 名查表（优先官方红圈时刻表 attack-warnings，
///      无红圈数据的动画用判定框时刻表 attack-skeletons 兜底），把本动画的各段时刻排上铃，
///      动画钟播到"该时刻 − WARN_LEAD_MS(400ms)"就响一声"躲"；密集段（间隔&lt;0.5s）合并成一声。
///      **红圈事件本身不响铃**，只做学习与配对。
///   ② 弹波生成铃：Evt_OnNotifyStateSpawnProjectileObj 一到（弹道出生）当场响一声"躲"，
///      无提前量；自带同怪 600ms 间隔 + 每招 2 声上限，且不走 350ms 全局闸。
/// 已撤（2026-10-11，用户原话"纯多余、自作多情"，**勿恢复**）："动画不在表内就按距离响默认提前量"
///   的保底铃，以及"红圈真出现时补一声"的兜底铃——两条铃的共用出口 FireBeep 与配套的
///   _lastBellPerUnit / _bellsPerCast / LEAD_MS / PredictContact / PassCastBellCap 一并删除。
///
/// 信号（全部客户端触发）：
///   1) 全局 Evt_BGW_UnitCastSkillSuccess(attacker, skillId) —— 怪物起手放技能（排红圈铃的唯一入口）
///   2) 单位级 Evt_AttackWarnningCheckBegin —— 游戏自带攻击预警（红光）开始（只学习/配对）
///   3) 单位级 Evt_SweepCheckBegin/End —— 攻击判定框开启/关闭（每段攻击都有；判定框时刻表的来源）
///   4) 全局 GS 级 Evt_SweepCheckInPreciseDodgeRange —— 游戏自带精确闪避窗口（2026-08-25 修正：
///      单位级从不触发，窗口在动画里位置固定；只学习/配对，2026-08-26 起不响铃）
///   5) 全局 Evt_BGW_BeHurt —— 命中时刻（消费挂起 + 招式表段延迟学习的数据源）
///   6) 单位级 Evt_OnNotifyStateSpawnProjectileObj —— 弹波生成（2026-10-03 接入）。弹道出生的
///      实时锚点，载荷带弹道ID/飞行速度/波数/朝向；订阅按 actor 挂，天生知道是谁放的。
///      提前量 = 弹道飞行时间 = 距离÷速度，与红圈铃独立成账（见"弹波生成铃"段）。
///
/// 时序方案（预警窗口太短 16~266ms，盲人反应需 300~500ms，不能直接当提示音）：
///   - 2026-09-28 清理：删掉了"起手→命中"学习库（EMA 提前量那套）。它自 2026-08-27 改"官方红圈
///     唯一铃"起就不再参与任何调度，却仍在每次命中白算一遍并反复重写 attack-timings.json。
///   - 招式表（2026-08-25 重构：预警锚点制）：按 (技能 + 动画判定时间 NotifyBegin 聚类) 分段，
///     每段学两个实测时长：WarnMs="起手→本段预警"、HitLag="预警→命中"。
///     幽魂实测：起手事件相对动画起点漂移 -450~-1950ms（同一技能两个变体还不一样），
///     动画时间只作身份。2026-08-27 起响铃交给上面两条来源，招式表只作后台积累
///     （写 attack-movesets.json）；命中配对照旧用它认段。
///   - 起手事件（锁定目标=玩家）才排铃；打别人、环境生物（青蛙/兔妖）都不排。
///   - 命中事件：消费该次起手的挂起；连招延续（1s 内同怪再中）不再学习。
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

    /// <summary>招式测绘探针：把预警事件全部 12 个参数 + 该怪挂起铃决策状态打进日志。
    /// 2026-08-26 定稿：默认关闭（单铃方案已够用，探针日志极占空间）；排查时改回 true。</summary>
    public static volatile bool ProbeEnabled = false;

    // ── 全局订阅（BGW_EventCollection 单例，与 BattleDamageMonitor 同模式）────────
    static BGW_EventCollection? _global;
    static BGW_EventCollection.Del_BGW_UnitCastSkillSuccess? _onCast;
    static Del_Void_ActorActorFloat? _onHurt;
    static bool _globalSubscribed;

    // ── 玩家闪避订阅（玩家自己的 BUS 事件集合；观察"铃→闪避→命中"时间线用）────────
    static BUS_GSEventCollection? _playerBus;
    static long _playerBusKey;          // 玩家 actor 原生指针（换 pawn 时重订阅）
    static b1.EventDelDefine.Del_SweepCheckInPreciseDodgeRange? _onPreciseWinPlayer;  // 精确闪避窗口：疑似从被打者(玩家)集合广播，挂一份兜底

    // ── 单位级预警订阅簿（key = actor.Address 原生指针）────────
    sealed class UnitSub
    {
        public long Key;
        public AActor Actor = null!;
        public BUS_GSEventCollection? Col;
        public Del_AttackWarnningCheckBegin? OnBegin;
        public Del_AttackWarnningCheckEnd? OnEnd;   // 预警结束（探针时间线：预警窗口实际长度）
        public Del_SweepCheckBegin? OnSweepBegin;    // 攻击判定框开启（每段攻击都有；无红光技能主锚点）
        public Del_SweepCheckEnd? OnSweepEnd;        // 判定框关闭（探针：判定窗口实际长度）
        public Del_SweepCheckInPreciseDodgeRange? OnPreciseDodge;   // 游戏自带精确闪避窗口（未知攻击兜底铃）
        public Del_OnNotifyStateSpawnProjectileObj? OnSpawnBullet;   // 弹波生成（2026-10-03：弹道出生即响一声）
        public Del_PlayMontageCallback? OnMontageCb;   // 2026-10-11：动画开始/结束（替代 100ms 轮询等开播/比对换动画）
        public int LastSkill;      // 最近一次起手的技能号（动画开始事件排铃时要用；0 = 本场还没起手过）
        public string Name = "?";
        public int MissCount;      // 连续缺席计数（防抖退订）
        public long LastActivity;   // 最近一次起手/预警/命中时刻（战斗中不退订）
    }
    static readonly Dictionary<long, UnitSub> _unitSubs = new();
    static long _lastUnitScanMs;

    // ── 挂起攻击（一次起手一条；同一攻击者最多保留 3 条，连招各段可分别配对）────────
    sealed class PendingAttack
    {
        public long Key;          // attacker.Address
        public AActor? Actor;     // 响铃时算方位（可能已销毁 → 空判）
        public string Name = "?";
        public int Skill = -1;
        public int Notify = -1;   // 招式表段落编号（仅日志；跨遭遇不稳定）
        public int BeginMs;       // 段落 AnimBegin（身份标识；>0 = 招式表分段挂起）
        public float HitLag;      // 该段"预警→命中"EMA（命中配对/学习用）
        public long TCast;        // 起手 tick
        public long TWarn = -1;   // 预警 tick（-1 = 该攻击无预警事件）
        public long TSweep = -1;  // 判定框开启 tick（-1 = 尚无；无红光段的命中配对锚点）
        public long TPrecise = -1;// 精确闪避窗口 tick（-1 = 尚无；2026-08-25 接入，命中配对/校时锚点）
        public float SweepHitLag; // 该段"判定框开启→命中"EMA（无实测用默认 300ms）
        // 2026-10-11 清理：这里原来还有 WarnMs/SweepMs/PreciseMs 三个"本段调度锚点"拷贝，只被
        // PredictContact（"太早刹车"）读；撤掉默认提前量保底铃后没人读了，已删（学习库里的同名
        // 字段仍照常积累与落盘，是招式表 attack-movesets.json 的数据格式，不动）。
        // 2026-10-11 清理：这里原来还有一个 Observed（"该段有实测锚点"标志），只在下面 new PendingAttack
        // 的对象初始化里按 N/SweepN/PreciseN 算一次、全仓没有任何一处读它，已删。
        // 2026-10-11 清理：这里原来是 BeepAt（计划响铃 tick）与 BeepKind（0=未响/2=已响/9=已作废），
        // 只服务"起手默认提前量保底铃"的排程与作废；该铃当天撤掉后，连 FireBeep/PredictContact/
        // PassCastBellCap 一起删除（全仓已无任何读写点）。
        // 2026-10-11 清理：这里原来还有一个 Learned（"这一招是否用学习数据调度"），只在下面三处
        // 赋值（对象初始化 true、两条兜底分支 false），全仓没人读它，已删。
        public bool NeedAnimBell; // 起手时动画尚未开播/读不到：等动画开始事件补排红圈铃（灵虚子起手事件常早于动画 0~2s）
        public bool Consumed;     // 已处理第一次命中（连招后续段不再学习）
    }
    static readonly List<PendingAttack> _pending = new();
    const int MAX_PENDING_PER_UNIT = 8;       // 每攻击者挂起上限（2026-08-25：分段响铃后 101105 五段连招需 5 条，升到 8）

    // 连招延续判定：同一攻击者 1000ms 内连续命中 = 同一招的后续段（不再学习）
    // （2026-08-22 广智实测：连招两段间隔约 900ms）
    static readonly Dictionary<long, long> _lastHitTick = new();
    // 命中后 6s 内的再命中 → 记"上一招有后续段"（仅统计；一铃制下不补铃）
    // （2026-08-23 广智实测：起手后 5.3s/6s 才落下的延迟段此前被 2.5s 窗口漏学）
    const int COMBO_FOLLOW_WINDOW_MS = 6000;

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
        public float Pos;           // 目标判定框位置（动画秒；对账匹配用）
        public long FireAt;         // 计划响铃 tick（2026-10-11 起是**主**时钟：一次性定时器按它排）
        public int LeadMs;          // 提前量（统一 WARN_LEAD_MS）
        public long FiredAt = -1;   // 实际响铃 tick（-1=未响；对账起点）
        public long MontageAddr;    // 本铃属于哪个 montage 对象（0=未知）——动画结束/打断事件按它精确撤铃
        public int ReArm;           // 到点校验发现"动画还没播到"（变速/暂停）→ 按当前播放位置重排，最多 2 次
        public int RetryCount;      // 撞车延迟重试次数（≥3 撤：防密集段乱序补响）
    }
    static readonly List<SkeletonBell> _skeletonBells = new();
    static readonly List<SkeletonBell> _skeletonFired = new();  // 已响骨架铃记录（对账"铃→判定框"）
    const int MAX_SKELETON_FIRED = 64;           // 对账记录上限（防超长招撑爆）
    const int SKELETON_RECON_WINDOW_MS = 3000;   // 已响骨架铃 3s 内无判定框落地 → 提示
    const float SKELETON_RECON_TOL_S = 0.25f;    // 对账匹配容差（表内 250ms 合并）
    static readonly Dictionary<string, List<List<float>>> _skeletons = new();   // 动画名 → 变体(判定框位置秒)列表
    // 预警时刻表（2026-08-26）：动画名 → 官方红圈预警时刻(秒)。BANS_GSAttackWarnning。
    // 唯一预警铃（2026-08-27 用户定稿）的主数据源：连招每段原生都有红圈，逐段提醒。
    // 实测预警→判定框仅 ~100ms（给明眼玩家的最后闪红），盲人铃需提前 WARN_LEAD_MS 响。
    static readonly Dictionary<string, List<List<float>>> _warnings = new();   // 动画名 → 变体(官方预警时刻秒)列表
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
    const int WAVE_CAST_LOOKBACK_MS = 8000;  // 归账用：弹波铃认最近 8s 内的起手（与 HIT_WINDOW_MS 同口径）

    static long _lastSaveMs;      // 招式表落盘节流（SaveSegmentsSoon/SaveSegmentsNow 共用）
    static int _saveInFlight;     // 招式表后台写盘：0 = 空闲，1 = 后台线程正在写（防两个线程同时写同一文件）
    static bool _warningsLoaded;  // 预警表一次性载入守卫（同上）

    // 2026-09-28 清理：删除"起手→命中"学习库（原 _timings / TimingEntry / LearnTiming /
    // SaveTimingsNow / EnsureTimingsLoaded / SaveTimingsSoon / TimingsPath）。
    // 删除理由（老师审计核实）：该库只写不读——全项目 29 处引用全是"算/存/清"，
    // 没有任何一处拿它去调度响铃（响铃 2026-08-27 已改成"官方红圈唯一铃"，不再用 EMA 提前量；
    // 第 1084 行注释"段间隔学习已随唯一铃移除"即此事）。但它仍在每次命中时白算一遍
    // （含一次 DistanceToPlayerM 的 UObject 读取），并按脏标记反复重写 attack-timings.json。
    // 招式表（_segments / attack-movesets.bundled.json）才是现在真正参与调度的那一套，未动。

    // ── 招式表（2026-08-25 学习积累；2026-08-25 重构：预警锚点制）────────
    // 实测：每个攻击段落有固定动画内判定时间 NotifyBegin（毫秒级稳定，跨遭遇不变），
    // 但"起手事件"与动画起点的偏移会漂（幽魂 102425 实测 -450~-1950ms 两个变体，广智 ≈0），
    // 所以调度不用动画时间，改学"起手→本段预警"实测时长 WarnMs（按段 EMA）。
    // HitLag = 该段"预警→实际命中"扫击延迟（按段 EMA，实测 125~220ms）。
    // 身份按 AnimBegin（NotifyBegin 聚类）匹配；Notify 编号跨遭遇会变，只作日志。
    sealed class SegmentInfo
    {
        public int Notify = -1;   // 预警通知编号（仅日志；跨遭遇不稳定）
        public int AnimBegin;     // 动画内判定开始时间（毫秒，身份标识）
        public float WarnMs;      // 起手→本段预警实测【最小值】（调度主锚点；宁早勿晚，预警后按本场漂移校正）
        public float HitLag;      // 预警→命中扫击延迟 EMA（初值=旧 LagMs 钳制）
        public int N;             // 预警实测次数（0=无实测，仅动画时间先验）
        public float SweepMs;     // 起手→本段判定框开启实测【最小值】（无红光段的调度锚点，2026-08-25）
        public float SweepHitLag; // 判定框开启→命中扫击延迟 EMA（无实测用默认 300ms）
        public int SweepN;        // 判定框实测次数
        public float PreciseMs;   // 起手→本段精确闪避窗口实测【最小值】（"该何时按闪避"调度锚点，2026-08-25）
        public int PreciseN;      // 精确闪避窗口实测次数
    }
    static readonly Dictionary<string, List<SegmentInfo>> _segments = new();
    static bool _segmentsLoaded;
    static volatile bool _segmentsDirty;

    // ── 到点响铃定时器（2026-10-11：从 100ms 常驻轮询改成"只在真有铃挂着时才跑一次"的表）──
    // 无铃 → Change(Infinite)：表停着，一次都不醒。原 _schedTimer（100ms 周期）与 Tick() 已整支删除。
    static Timer? _bellTimer;

    const int UNIT_SCAN_INTERVAL_MS = 3000;   // 订阅扫描节流
    const int UNSUB_GRACE = 3;                // 连续 3 次扫描缺席才退订
    const int UNIT_INACTIVE_MS = 60000;       // 近 60 秒无战斗活动才允许退订（Boss 战保活）
    const int PENDING_TTL_MS = 8000;          // 起手 8 秒无结果 → 丢弃
    const int HIT_WINDOW_MS = 8000;           // 命中与起手的最大间隔（2026-08-23：长蓄力招首段可晚至 6s）
    const int WARN_HIT_WINDOW_MS = 800;       // 命中与预警的最大间隔（配对锚点）
    const int DEFAULT_SWEEP_HIT_LAG_MS = 300; // 判定框开启→命中 默认值（无实测样本时；实测 EMA 覆盖）
    // 2026-10-11 清理：PRECISE_HIT_LAG_MS（250）、MAX_ACTIONABLE_LEAD_MS（900，"太早刹车"）、
    // MIN_UNIT_BELL_GAP_MS（900，同怪两铃最小间隔）、MAX_BELLS_PER_CAST（3，每招响铃上限）四条常量，
    // 原先只服务"挂起攻击到点响的普通铃"（FireBeep / PredictContact / PassCastBellCap 三处）。
    // 起手默认提前量保底铃当天撤掉后那条路径整体删除，四条常量随之删除（不留"备查"）。
    const int COMBO_HIT_MS = 1000;            // 同怪连续命中间隔（连招延续判定）
    // 2026-10-11 清理：LEARN_MIN_MS / LEARN_MAX_MS（学习样本下限 300ms / 上限 8000ms）原先只被
    // 已删除的 LearnTiming（"起手→命中"库）使用，2026-09-28 起就没有任何引用，已删（不留"备查"）。
    const int SAVE_DEBOUNCE_MS = 5000;        // 招式表落盘防抖
    const int SAVE_WAIT_SYNC_MS = 3000;       // 同步落盘最多等"在写的后台任务"多久（实测写盘 ~10ms，正常毫秒级返回）
    // 招式表数据版本（2026-08-26）：文件首行 {"meta":"dataver=N"}，版本不符 → 整文件忽略——
    // 防旧版本代码学出来的脏数据（旧铃规则/幽灵段）在换代码后静默生效。
    // v3（2026-08-26）：招式表加变速分档字段（n2/ms2/d1/d2）；v3 起接受 v2（迁移为主档，实测数据不丢）。
    const int DATA_VERSION = 3;
    const string DATA_HEADER_PREFIX = "{\"meta\":\"dataver=";

    // ════════════════ 生命周期 ════════════════

    /// <summary>尝试订阅（SceneMonitor.OnTick 轮询驱动，内部防重 + 节流）。</summary>
    public static void TryInit(UObject context)
    {
        try
        {
            EnsureSegmentsLoaded();
            EnsureWarningsLoaded();
            if (ProbeEnabled)
                A11yLog.Info($"[AttackAlert] 🧪 招式测绘探针已开启（含原生判定框/精确闪避窗口，t={Environment.TickCount}）");
            SubscribeGlobal(context);
            SubscribePlayer();
            RefreshUnitSubs();
            EnsureBellTimer();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] TryInit 异常: {ex.Message}");
        }
    }

    /// <summary>卸载/热重载：退订全部事件、停调度器、保存学习库、清空状态（程序集复用必须复位）。</summary>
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
        foreach (var key in _unitSubs.Keys.ToList()) UnsubscribeUnit(key);
        _unitSubs.Clear();
        _pending.Clear();
        _skeletonBells.Clear();
        _skeletonFired.Clear();
        _lastHitTick.Clear();
        _skeletonRingsPerCast.Clear();
        _waveBellsPerCast.Clear();
        _lastWaveBellMs.Clear();
        try { _bellTimer?.Dispose(); } catch { }
        _bellTimer = null;
        SaveSegmentsNow();
        UnsubscribePlayer();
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
            A11yLog.Info("[AttackAlert] ✅ 全局事件订阅完成（起手/命中/完美闪避）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 全局订阅失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 订阅玩家自己的闪避事件（纯日志，观察"铃→闪避→命中"时间线，2026-08-22 用户锁血实测需求）。
    /// 玩家换 pawn（死亡复活等）时自动重订阅。
    /// </summary>
    static void SubscribePlayer()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            long key = KeyOf(player);
            if (key == 0) return;
            if (_playerBus != null && _playerBusKey == key) return;   // 已订阅同一 pawn

            UnsubscribePlayer();   // 换 pawn：退旧订新
            var col = BUS_EventCollectionCS.Get(player);
            if (col == null) return;
            _playerBus = col;
            _playerBusKey = key;
            _onPreciseWinPlayer = (attacker, montageId, groupId, notifyId, montageTime) => OnPreciseWindow(attacker, montageId, groupId, notifyId, montageTime);
            col.Evt_SweepCheckInPreciseDodgeRange += _onPreciseWinPlayer;   // 精确闪避窗口：攻击者集合不触发时从玩家集合兜底
            A11yLog.Info("[AttackAlert] ✅ 玩家闪避事件订阅完成（闪避施放/闪避输入/精确闪避窗口）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 玩家闪避订阅失败: {ex.Message}");
        }
    }

    static void UnsubscribePlayer()
    {
        try
        {
            if (_playerBus != null)
            {
                if (_onPreciseWinPlayer != null) _playerBus.Evt_SweepCheckInPreciseDodgeRange -= _onPreciseWinPlayer;
            }
        }
        catch { }
        _playerBus = null;
        _playerBusKey = 0;
        _onPreciseWinPlayer = null;
    }

    /// <summary>按需订阅（起手事件回调里调用，锁定目标的攻击者立刻挂上预警事件）。</summary>
    static void EnsureUnitSubscribed(AActor actor, long key)
    {
        if (_unitSubs.ContainsKey(key)) return;
        SubscribeUnit(actor, key);
    }

    /// <summary>周期扫描补充订阅（3 秒节流），连续缺席 UNSUB_GRACE 次才退订（防抖动）。
    /// 2026-10-11 起它还兼管两件原先由 100ms 调度 Tick 顺手做的事：不在游戏里就整体复位；
    /// 顺手清掉超时的挂起（TTL）。本函数每 2 秒被 SceneMonitor 的后备表调一次，够用。</summary>
    static void RefreshUnitSubs()
    {
        var now = Environment.TickCount;
        if (now - _lastUnitScanMs < UNIT_SCAN_INTERVAL_MS) return;
        _lastUnitScanMs = now;

        // 离开游戏（回主菜单/换档）：挂起与响铃账全部作废，防串到下一场
        if (!GameState.IsInGame) { ResetBattleState(); return; }
        PurgeExpiredPending(now);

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

    /// <summary>不在游戏里（回主菜单/换档）整体复位：挂起、响铃、闸门账一律清空，表停掉。
    /// 2026-10-11 前这几行在 100ms 调度 Tick 的开头，Tick 已撤，挪到这里（3 秒节流够用）。</summary>
    static void ResetBattleState()
    {
        _pending.Clear();
        _lastHitTick.Clear();
        _skeletonBells.Clear();
        _waveBellsPerCast.Clear();
        _lastWaveBellMs.Clear();
        try { _bellTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
    }

    /// <summary>挂起攻击超时清理（起手 8 秒无结果 → 丢弃）。原先在 100ms Tick 里，现由
    /// 3 秒的订阅扫描 + 命中回调两处顺手做（都只在有战斗事件时跑）。</summary>
    static void PurgeExpiredPending(long now)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
            if (now - _pending[i].TCast > PENDING_TTL_MS) _pending.RemoveAt(i);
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
                sub.OnBegin = (fromId, groupId, notifyId, weaponIdx, shapes, offset, filter, hitLv, dir, duration, anim, notifyBeginTime)
                    => OnWarnBegin(sub, duration, fromId, groupId, notifyId, weaponIdx, shapes, offset, filter, hitLv, dir, anim, notifyBeginTime);
                sub.OnEnd = (fromId, notifyInstId) => ProbeLogWarnEnd(sub, fromId, notifyInstId);
                sub.OnSweepBegin = (notifyId, weaponIdx, shapes, effectIds, abnormalList, sceneItemEffectIds, hitDestructible, hitAudioId, hitFxWeight, hitCheckConf, canHitBackBullet, protectTime, anim, atkReboundAm, lowAtkRebound, sweepGroupId, fromInstId, effBefore, effAfter, notifyBeginTime)
                    => OnSweepBegin(sub, notifyId, sweepGroupId, fromInstId, protectTime, anim, notifyBeginTime, shapes);
                sub.OnSweepEnd = (notifyInstId, fromInstId, notifyEndTime) => ProbeLogSweepEnd(sub, notifyInstId, fromInstId, notifyEndTime);
                sub.OnPreciseDodge = (attacker, montageId, groupId, notifyId, montageTime) => OnPreciseWindow(attacker, montageId, groupId, notifyId, montageTime);   // 兜底：个别单位若真发单位级事件，走同一处理
                sub.OnSpawnBullet = (ref FGSProjecttileObjSpawnNSInfo info, bool needStop, EProjectileSpawnMethod method, int uid)
                    => OnBulletSpawn(sub, info, method, uid);
                sub.OnMontageCb = (reason, montage, state) => OnMontageCallback(sub, reason, montage, state);
                col.Evt_AttackWarnningCheckBegin += sub.OnBegin;
                col.Evt_AttackWarnningCheckEnd += sub.OnEnd;
                col.Evt_SweepCheckBegin += sub.OnSweepBegin;
                col.Evt_SweepCheckEnd += sub.OnSweepEnd;
                col.Evt_SweepCheckInPreciseDodgeRange += sub.OnPreciseDodge;
                col.Evt_OnNotifyStateSpawnProjectileObj += sub.OnSpawnBullet;   // 弹波生成铃（2026-10-03）
                col.Evt_PlayMontageCallback += sub.OnMontageCb;                 // 动画开始/结束（2026-10-11，替代 100ms 轮询）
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
                if (sub.OnBegin != null) sub.Col.Evt_AttackWarnningCheckBegin -= sub.OnBegin;
                if (sub.OnEnd != null) sub.Col.Evt_AttackWarnningCheckEnd -= sub.OnEnd;
                if (sub.OnSweepBegin != null) sub.Col.Evt_SweepCheckBegin -= sub.OnSweepBegin;
                if (sub.OnSweepEnd != null) sub.Col.Evt_SweepCheckEnd -= sub.OnSweepEnd;
                if (sub.OnPreciseDodge != null) sub.Col.Evt_SweepCheckInPreciseDodgeRange -= sub.OnPreciseDodge;
                if (sub.OnSpawnBullet != null) sub.Col.Evt_OnNotifyStateSpawnProjectileObj -= sub.OnSpawnBullet;
                if (sub.OnMontageCb != null) sub.Col.Evt_PlayMontageCallback -= sub.OnMontageCb;
            }
        }
        catch { }
        _unitSubs.Remove(key);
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

                if (!_warnings.ContainsKey(animName) && !_skeletons.ContainsKey(animName)) return;   // 不在表内：静默
                var (_, pos, ok, _) = CurrentMontageOf(sub.Actor);
                float startPos = ok ? pos : 0f;
                TouchActivity(sub.Key);
                ScheduleSkeletonBells(sub.Key, sub.Actor, sub.Name, sub.LastSkill, animName, startPos,
                                      Environment.TickCount, mAddr, MontageRateOf(sub.Actor));
                // 起手时挂的"等开播"标记作罢：动画已经开播，铃排完了
                for (int i = 0; i < _pending.Count; i++)
                    if (_pending[i].Key == sub.Key) _pending[i].NeedAnimBell = false;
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
            PurgeExpiredPending(Environment.TickCount);   // 原先在 100ms Tick 里清，Tick 已撤（2026-10-11）

            // 新一轮起手：清掉该攻击者旧的单铃（防旧招的铃串到新攻击；一铃制）
            _skeletonBells.RemoveAll(b => b.Key == key);

            var name = EnemyTracker.ResolveEnemyName(actor);
            var idKey = TimingKeyOf(actor, skillId);

            // 清理该攻击者已完成使命的挂起（已命中消费的），并限制未响挂起数量（连招各段可分别配对）
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (_pending[i].Key == key && _pending[i].Consumed) _pending.RemoveAt(i);
            }
            var mine = _pending.Where(x => x.Key == key).ToList();
            // 未消费挂起数量上限（2026-10-11：原来这里按 BeepKind==0 数"还没响的铃"，随普通铃删除
            // 改成直接数未消费挂起——上面刚把该怪已消费的清掉了，所以两者等价）
            int active = mine.Count;
            if (active >= MAX_PENDING_PER_UNIT)
            {
                var oldest = mine.OrderBy(x => x.TCast).FirstOrDefault();
                if (oldest != null) _pending.Remove(oldest);
            }

            var p = new PendingAttack
            {
                Key = key,
                Actor = actor,
                Name = name,
                Skill = skillId,
                TCast = Environment.TickCount,
            };

            // 2026-09-28 删除：这里原来还算了"起手时攻击者血量百分比"（hpTxt），注释写着"记入日志"，
            // 但那行日志早已不打这个字段——全项目搜过，hpTxt 只有赋值、没有任何读取点，等于每次敌人
            // 起手白读两次 GetAttrValue。要恢复这条线索，请把它真的拼进日志再提交，别再留"赋值不用"。

            var (castAnim, castPos, castOk, castMontage) = CurrentMontageOf(actor);

            // 响铃调度（2026-08-27 用户定稿·唯一预警铃）：起手统一排"红圈铃"——动画钟按播放位置
            // 触发（免疫起手事件漂移/变速），连招每段原生红圈逐段响；学习/招式表只作后台积累。
            // 红圈唯一铃（2026-08-27 用户定稿）：响铃只认"官方红圈预警"——动画钟播到红圈前
            // WARN_LEAD_MS 即响"躲"（连招每段原生都有红圈，逐段响；变速按播放位置自适应）。
            // 招式表段挂起只保留【学习配对】（EMA/命中段集/窗口不再参与响铃）。
            var nowCast = Environment.TickCount;
            p.NeedAnimBell = false;
            if (_segments.TryGetValue(idKey, out var segs) && segs.Count > 0)
            {
                // 各段挂起：仅作命中/预警配对的学习载体，不设铃
                for (int i = 0; i < segs.Count; i++)
                {
                    var s = segs[i];
                    _pending.Add(new PendingAttack
                    {
                        Key = key,
                        Actor = actor,
                        Name = name,
                        Skill = skillId,
                        Notify = s.Notify,
                        BeginMs = s.AnimBegin,
                        HitLag = s.HitLag,
                        SweepHitLag = s.SweepHitLag,
                        TCast = nowCast,
                    });
                }
            }
            _pending.Add(p);

            if (castOk && castAnim.Length > 0)
            {
                if (_warnings.ContainsKey(castAnim) || _skeletons.ContainsKey(castAnim))
                {
                    // 红圈表/判定框表有数据：排红圈铃（动画钟逐段触发）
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
            // 动画未开播/读不到（灵虚子起手事件常早于动画 0~2s）：挂标记，等这条动画的 OnStarted
            // 事件（OnMontageCallback）按实际起播位置补排——2026-10-11 前靠 100ms Tick 轮询等开播，已撤
            p.NeedAnimBell = true;
            LogCombatEvent("cast");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 起手处理异常: {ex.Message}");
        }
    }

    static void OnWarnBegin(UnitSub sub, float duration, int fromId, int groupId, int notifyId, int weaponIdx,
        List<FUStCheckShape> shapes, FVector offset, ESweepCheckHitFilterType filter, int hitLv, EHitActionDir dir,
        UAnimSequenceBase? anim, float notifyBeginTime)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var now = Environment.TickCount;
            TouchActivity(sub.Key);
            ProbeLogWarn(sub, duration, fromId, groupId, notifyId, weaponIdx, shapes, offset, filter, hitLv, dir, anim, notifyBeginTime);

            // 本预警所属起手（该单位最近一条未消费挂起；招式表学习/校时都要用它）
            int skillHint = -1;
            long castTick = 0;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != sub.Key || cand.Consumed) continue;
                if (now - cand.TCast >= 0 && now - cand.TCast <= HIT_WINDOW_MS) { skillHint = cand.Skill; castTick = cand.TCast; break; }
            }

            // 招式表积累：按 NotifyBegin 聚类归档 AnimBegin 身份，并学习"起手→本段预警"实测时长
            RecordSegment(sub, notifyId, notifyBeginTime, skillHint, castTick);

            // 一铃制（2026-08-26）：预警事件只做【学习 + 锚点配对】，不再改期/作废起手定的那一铃
            if (notifyId > 0 && skillHint >= 0)
            {
                PendingAttack? byNotify = null;
                int ms = (int)Math.Round(notifyBeginTime * 1000);
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    var cand = _pending[i];
                    if (cand.Key != sub.Key || cand.Consumed || cand.BeginMs <= 0) continue;
                    if (cand.Skill != skillHint || cand.TCast != castTick) continue;
                    if (Math.Abs(ms - cand.BeginMs) <= 120) { byNotify = cand; break; }
                }
                if (byNotify != null)
                {
                    byNotify.TWarn = now;
                    return;
                }
            }

            // 2026-10-11 撤掉：这里原来是"红圈到达兜底"——动画钟的铃没排上（读不到动画/漂移/不在表内）
            // 时，红圈事件一到立刻补一声"躲"，保证不整招无声。用户当天定稿：这条自作多情的补铃也撤，
            // 红圈事件从此只做【学习 + 配对】，一声铃都不放（连 FireBeep/_lastBellPerUnit 一起删除）。

            // 非分段挂起（学习时长/默认/表单铃挂起）：记预警锚点供命中配对与日志，不碰铃
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != sub.Key || cand.Consumed) continue;
                long age = now - cand.TCast;
                if (age < 250 || age > 8000) continue;   // 预警应落在起手后 0.25~8s
                if (cand.TWarn < 0) cand.TWarn = now;
                break;
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 预警开始处理异常: {ex.Message}");
        }
    }

    /// <summary>招式测绘探针（2026-08-25 升级版）：预警事件全部 12 个参数打进日志，
    /// 并追加该怪当前全部挂起铃的决策状态（技能/段号/段内时间/距响铃剩余/状态/是否消费/预警锚点）。
    /// 与起手/命中/铃行按时间戳对齐后，可完整复盘"每个预警匹配了哪条挂起、铃何时响、为何吞"。</summary>
    static void ProbeLogWarn(UnitSub sub, float duration, int fromId, int groupId, int notifyId, int weaponIdx,
        List<FUStCheckShape> shapes, FVector offset, ESweepCheckHitFilterType filter, int hitLv, EHitActionDir dir,
        UAnimSequenceBase? anim, float notifyBeginTime)
    {
        if (!ProbeEnabled) return;
        try
        {
            var now = Environment.TickCount;

            // 该单位最近一条未消费挂起攻击的技能ID（时间线对齐用；-1 = 无，如连招后续段）
            int skillHint = -1;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != sub.Key || cand.Consumed) continue;
                if (now - cand.TCast >= 0 && now - cand.TCast <= HIT_WINDOW_MS) { skillHint = cand.Skill; break; }
            }

            string animName = "null";
            if (anim != null)
            {
                try
                {
                    animName = anim.GetName();
                    if (string.IsNullOrEmpty(animName)) animName = anim.GetType().Name;
                }
                catch { animName = anim.GetType().Name; }
            }

            var c = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder();
            sb.Append("[AttackAlert] 📐预警参数 ").Append(sub.Name)
              .Append(" t=").Append(now)
              .Append(" From=").Append(fromId)
              .Append(" Group=").Append(groupId)
              .Append(" Notify=").Append(notifyId)
              .Append(" Weapon=").Append(weaponIdx)
              .Append(" Dur=").Append(duration.ToString("F3", c))
              .Append("s Dir=").Append(dir)
              .Append(" HitLv=").Append(hitLv)
              .Append(" Filter=").Append(filter)
              .Append(" Offset=(").Append(offset.X.ToString("F0", c))
              .Append(',').Append(offset.Y.ToString("F0", c))
              .Append(',').Append(offset.Z.ToString("F0", c))
              .Append(") Anim=").Append(animName)
              .Append(" NotifyBegin=").Append(notifyBeginTime.ToString("F3", c))
              .Append(" SkillHint=").Append(skillHint)
              .Append(" Shapes[");
            if (shapes != null && shapes.Count > 0)
            {
                for (int i = 0; i < shapes.Count; i++)
                {
                    if (i > 0) sb.Append(" | ");
                    var s = shapes[i];
                    string socket = "?";
                    try { socket = s.SocketName.ToString(); } catch { }
                    sb.Append(s.IsCapsuleShape ? "胶囊" : "球")
                      .Append(" R=").Append(s.Radius.ToString("F0", c))
                      .Append(" Socket=").Append(socket)
                      .Append(" Rot=(").Append(s.Rotation.X.ToString("F0", c))
                      .Append(',').Append(s.Rotation.Y.ToString("F0", c))
                      .Append(',').Append(s.Rotation.Z.ToString("F0", c))
                      .Append(") Scale=(").Append(s.Scale.X.ToString("F2", c))
                      .Append(',').Append(s.Scale.Y.ToString("F2", c))
                      .Append(',').Append(s.Scale.Z.ToString("F2", c))
                      .Append(')');
                }
            }
            sb.Append(" Pending=[");
            AppendPendingDump(sb, sub.Key, now);
            sb.Append(']');
            A11yLog.Info(sb.ToString());
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 预警参数记录异常: {ex.Message}");
        }
    }

    /// <summary>挂起铃决策状态转储（预警/判定框探针共用）：技能/段号/段内时间/距响铃剩余/状态/消费/预警锚点/判定框锚点。</summary>
    static void AppendPendingDump(System.Text.StringBuilder sb, long key, long now)
    {
        bool first = true;
        for (int i = 0; i < _pending.Count; i++)
        {
            var q = _pending[i];
            if (q.Key != key) continue;
            if (!first) sb.Append(" | ");
            first = false;
            sb.Append("sk=").Append(q.Skill)
              .Append(" n=").Append(q.Notify)
              .Append(" b=").Append(q.BeginMs)
              .Append(" cons=").Append(q.Consumed ? 1 : 0)
              .Append(" warn=").Append(q.TWarn >= 0 ? (q.TWarn - now).ToString() : "-")
              .Append(" sweep=").Append(q.TSweep >= 0 ? (q.TSweep - now).ToString() : "-");
        }
    }

    /// <summary>判定框测绘探针（2026-08-25）：原生判定框参数 + 该怪挂起铃决策状态（与预警探针同款对齐复盘）。</summary>
    static void ProbeLogSweep(UnitSub sub, int notifyId, int sweepGroupId, int fromInstId, float protectTime,
        UAnimSequenceBase? anim, float notifyBeginTime, List<FUStCheckShape> shapes)
    {
        if (!ProbeEnabled) return;
        try
        {
            var now = Environment.TickCount;
            int skillHint = -1;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != sub.Key || cand.Consumed) continue;
                if (now - cand.TCast >= 0 && now - cand.TCast <= HIT_WINDOW_MS) { skillHint = cand.Skill; break; }
            }
            string animName = "null";
            if (anim != null)
            {
                try
                {
                    animName = anim.GetName();
                    if (string.IsNullOrEmpty(animName)) animName = anim.GetType().Name;
                }
                catch { animName = anim.GetType().Name; }
            }
            var c = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder();
            sb.Append("[AttackAlert] 📐判定框参数 ").Append(sub.Name)
              .Append(" t=").Append(now)
              .Append(" Notify=").Append(notifyId)
              .Append(" Group=").Append(sweepGroupId)
              .Append(" From=").Append(fromInstId)
              .Append(" Protect=").Append(protectTime.ToString("F3", c))
              .Append("s Anim=").Append(animName)
              .Append(" NotifyBegin=").Append(notifyBeginTime.ToString("F3", c))
              .Append(" SkillHint=").Append(skillHint)
              .Append(" Shapes=").Append(shapes != null ? shapes.Count : 0)
              .Append(" Pending=[");
            AppendPendingDump(sb, sub.Key, now);
            sb.Append(']');
            A11yLog.Info(sb.ToString());
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 判定框参数记录异常: {ex.Message}");
        }
    }

    /// <summary>招式测绘探针：预警结束事件（From/NotifyInst 与开始行配对，观察预警窗口实际长度）。</summary>
    static void ProbeLogWarnEnd(UnitSub sub, int fromId, int notifyInstId)
    {
        if (!ProbeEnabled) return;
        try
        {
            A11yLog.Info($"[AttackAlert] 📐预警结束 {sub.Name} t={Environment.TickCount} From={fromId} NotifyInst={notifyInstId}");
        }
        catch { }
    }

    /// <summary>攻击判定框开启（每段攻击都有，2026-08-25 接入——无红光技能的原生主锚点）。
    /// 1) 探针记录全部关键参数；2) 学习"起手→判定框开启"（RecordSweepSegment，按动画时间聚类）；
    /// 3) 与招式表挂起段配对，记判定框锚点（命中配对/段延迟学习用）。
    /// 2026-08-27 起本事件不再改期/作废任何铃；2026-10-11 撤掉默认提前量保底铃后，它也不响兜底铃。</summary>
    static void OnSweepBegin(UnitSub sub, int notifyId, int sweepGroupId, int fromInstId, float protectTime,
        UAnimSequenceBase? anim, float notifyBeginTime, List<FUStCheckShape> shapes)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var now = Environment.TickCount;
            TouchActivity(sub.Key);
            ProbeLogSweep(sub, notifyId, sweepGroupId, fromInstId, protectTime, anim, notifyBeginTime, shapes);

            // 对账：本判定框是否刚被骨架铃预告过 → 记"铃→判定框"实测间隔（验收整条管线）
            ReconcileSkeletonSweep(sub, AnimNameOf(anim), notifyBeginTime, now);

            // 本判定框所属起手（该单位最近一条未消费挂起；学习/校时都要用它）
            int skillHint = -1;
            long castTick = 0;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != sub.Key || cand.Consumed) continue;
                if (now - cand.TCast >= 0 && now - cand.TCast <= HIT_WINDOW_MS) { skillHint = cand.Skill; castTick = cand.TCast; break; }
            }

            // 原生学习：起手→本段判定框开启（无红光技能从此不用挨打也能学段）
            RecordSweepSegment(sub, notifyId, notifyBeginTime, skillHint, castTick);

            // 一铃制（2026-08-26）：判定框事件只做【学习 + 锚点配对】，不再改期/作废起手定的那一铃
            if (notifyId > 0 && skillHint >= 0)
            {
                PendingAttack? byAnim = null;
                int ms = (int)Math.Round(notifyBeginTime * 1000);
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    var cand = _pending[i];
                    if (cand.Key != sub.Key || cand.Consumed || cand.BeginMs <= 0) continue;
                    if (cand.Skill != skillHint || cand.TCast != castTick) continue;
                    if (Math.Abs(ms - cand.BeginMs) <= 120) { byAnim = cand; break; }
                }
                if (byAnim != null)
                {
                    byAnim.TSweep = now;
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 判定框处理异常: {ex.Message}");
        }
    }

    /// <summary>判定框关闭（探针时间线：与开启行配对观察判定窗口实际长度，作 SweepHitLag 默认值参考）。</summary>
    static void ProbeLogSweepEnd(UnitSub sub, int notifyInstId, int fromInstId, float notifyEndTime)
    {
        if (!ProbeEnabled) return;
        try
        {
            A11yLog.Info($"[AttackAlert] 📐判定框结束 {sub.Name} t={Environment.TickCount} From={fromInstId} NotifyInst={notifyInstId} NotifyEnd={notifyEndTime.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}s");
        }
        catch { }
    }

    /// <summary>精确闪避窗口（游戏自带"现在闪正好"信号；2026-08-25 修正：本事件从 GS 级全局广播，
    /// 单位级从不触发，故全局订阅 + 按攻击者归位）。职责：
    /// 1) 探针记录（MontageTime = 窗口在动画里的固定位置 → 原生可预测）；2) 学习"起手→窗口"（RecordPreciseSegment）；
    /// 3) 与招式表挂起段配对，记窗口锚点。
    /// 2026-08-26 起本事件不响铃（实测窗口落在命中前 3~187ms，纯噪音，"第二反应按铃"已撤）。</summary>
    static void OnPreciseWindow(AActor attacker, int montageId, int groupId, int notifyId, float montageTime)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (ReferenceEquals(attacker, player)) return;
            long key = KeyOf(attacker);
            if (key == 0) return;
            if (!_unitSubs.TryGetValue(key, out var sub)) return;   // 未订阅的怪不处理
            TouchActivity(key);

            var now = Environment.TickCount;
            // 一铃制（2026-08-26）：不再响"第二反应按铃"（实测命中前 3~187ms，纯噪音）。
            // 精确闪避窗口事件只做【学习 + 锚点配对】。
            if (ProbeEnabled)
            {
                var c = System.Globalization.CultureInfo.InvariantCulture;
                var sb = new System.Text.StringBuilder();
                sb.Append("[AttackAlert] 🎯精确闪避窗口 ").Append(sub.Name)
                  .Append(" t=").Append(now)
                  .Append(" Montage=").Append(montageId)
                  .Append(" Group=").Append(groupId)
                  .Append(" Notify=").Append(notifyId)
                  .Append(" MontageTime=").Append(montageTime.ToString("F3", c))
                  .Append("s Pending=[");
                AppendPendingDump(sb, key, now);
                sb.Append(']');
                A11yLog.Info(sb.ToString());
            }

            // 本窗口所属起手（该单位最近一条未消费挂起）
            int skillHint = -1;
            long castTick = 0;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != key || cand.Consumed) continue;
                if (now - cand.TCast >= 0 && now - cand.TCast <= HIT_WINDOW_MS) { skillHint = cand.Skill; castTick = cand.TCast; break; }
            }

            // 原生学习：起手→精确闪避窗口（按 MontageTime 聚类身份；见过一次即可提前响铃）
            RecordPreciseSegment(sub, notifyId, montageTime, skillHint, castTick);

            // 段配对 + 窗口锚点校时（2026-08-25：同预警/判定框校时口径，按绝对时间补排/作废）
            if (notifyId > 0 && skillHint >= 0)
            {
                PendingAttack? byAnim = null;
                int ms = (int)Math.Round(montageTime * 1000);
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    var cand = _pending[i];
                    if (cand.Key != key || cand.Consumed || cand.BeginMs <= 0) continue;
                    if (cand.Skill != skillHint || cand.TCast != castTick) continue;
                    if (Math.Abs(ms - cand.BeginMs) <= 120) { byAnim = cand; break; }
                }
                if (byAnim != null)
                {
                    byAnim.TPrecise = now;
                    return;
                }
            }

            // 未收录段/技能：一铃制下窗口事件不响铃、不改期——起手定的那一铃已覆盖本招
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 精确闪避处理异常: {ex.Message}");
        }
    }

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
            var now = Environment.TickCount;
            PurgeExpiredPending(now);   // 原先在 100ms Tick 里清，Tick 已撤（2026-10-11）：配对前先清超时挂起

            bool hadRecentHit = _lastHitTick.TryGetValue(key, out var lastHit) && now - lastHit < COMBO_FOLLOW_WINDOW_MS;
            bool isComboContinuation = hadRecentHit && now - lastHit < COMBO_HIT_MS;
            _lastHitTick[key] = now;

            // 候选：该攻击者未消费、窗口内的挂起攻击
            var cands = _pending.Where(x => x.Key == key && !x.Consumed &&
                                            now - x.TCast >= 0 && now - x.TCast <= HIT_WINDOW_MS).ToList();

            // 配对优先级①（分段）：按"最近预期动作时刻"认段（2026-08-25 升级：实测锚点制——
            //   预警段预期 = 预警实测时刻 + HitLag；判定框段预期 = 判定框实测时刻 + SweepHitLag（默认 300）；
            //   窗口段预期 = 窗口实测时刻 + 150（命中落点≈窗口内）。误差窗 1000ms 内取最近者）
            PendingAttack? p = null;
            long bestD = long.MaxValue;
            foreach (var c in cands)
            {
                if (c.BeginMs <= 0) continue;
                long expected;
                if (c.TWarn >= 0) expected = c.TWarn + (long)Math.Round(c.HitLag);
                else if (c.TPrecise >= 0) expected = c.TPrecise + 150;
                else if (c.TSweep >= 0) expected = c.TSweep + (long)Math.Round(c.SweepHitLag > 0 ? c.SweepHitLag : DEFAULT_SWEEP_HIT_LAG_MS);
                else continue;   // 无任何实测锚点的段不参与（防误配）
                long d = Math.Abs(now - expected);
                if (d < bestD) { bestD = d; p = c; }
            }
            if (bestD > 1000) p = null;
            // ② 非分段：命中紧跟预警（0~800ms）→ 该预警所属攻击（最可靠锚点）
            if (p == null)
                p = cands.Where(x => x.BeginMs <= 0 && x.TWarn >= 0 && now - x.TWarn >= 0 && now - x.TWarn <= WARN_HIT_WINDOW_MS)
                         .OrderBy(x => now - x.TWarn).FirstOrDefault();
            // ③ 无锚点且不是连招延续 → 最近起手
            if (p == null && !isComboContinuation)
                p = cands.OrderByDescending(x => x.TCast).FirstOrDefault();

            if (p != null)
            {
                bool isSegment = p.BeginMs > 0;   // 招式表分段（2026-08-25 起以 AnimBegin 身份判定，不再依赖编号）
                // 段延迟照旧学（供招式表段预测用）
                // 2026-09-28：删掉了这里的 LearnTiming（"起手→命中" EMA）——它随 2026-08-27
                // "官方红圈唯一铃"改版后已无人读，见类头注释与 _timings 删除说明。
                if (isSegment)
                {
                    if (p.TWarn >= 0) LearnHitLag(attacker, p, now);
                    else LearnSweepHitLag(attacker, p, now);
                }
                p.Consumed = true;
                // 2026-10-11 撤掉：这里原来还有一段"已被打中 → 本招未响的普通铃作废（BeepKind=9）"。
                // 普通铃当天删除后没有可作废的东西了；红圈/判定框铃不按命中撤，它由"动画已换"自动撤。
                LogCombatEvent("hit");
            }
            else
            {
                // 无挂起命中：仅日志（段间隔学习已随"唯一铃"移除，2026-08-27）
                LogCombatEvent("hit");
            }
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
                if (FireSkeletonBell(b)) RecordSkeletonFired(b, now);   // 真响了的铃才进对账
            }

            // 对账清理：已响骨架铃超窗仍无判定框落地 → 提示（连招打断/分支段未出招都可能，仅观察）
            PurgeUnmatchedSkeletonFired(now);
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
            if (_warnings.TryGetValue(animName, out var wVariants) && wVariants.Count > 0)
                positions = wVariants[0];
            else if (_skeletons.TryGetValue(animName, out var skVariants) && skVariants.Count > 0)
            {
                // 无红圈数据：判定框时刻兜底（黑风大王等动画不带 BANS_GSAttackWarnning）
                positions = skVariants[0];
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
                });
            }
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

    /// <summary>事件动画名（安全取，失败返回空串）。</summary>
    static string AnimNameOf(UAnimSequenceBase? anim)
    {
        if (anim == null) return "";
        try { return anim.GetName(); } catch { return ""; }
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

    /// <summary>骨架铃到点响（游戏线程）。守卫与普通铃一致：每招响铃上限 + 350ms 全局闸 + 同怪 900ms 闸（防叮叮叮）。
    /// 返回 true=真响了（进对账记录），false=被守卫吞掉。</summary>
    static bool FireSkeletonBell(SkeletonBell b)
    {
        try
        {
            if (!Enabled) return false;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return false;
            if (b.Actor == null || b.Actor.IsDestroyed) return false;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(b.Actor);
            if (target != null && !ReferenceEquals(target, player)) return false;   // 目标换人 → 不响
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return false;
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
                    return false;
                }
                b.FireAt = Environment.TickCount + 120;
                _skeletonBells.Add(b);
                A11yLog.Info($"[AttackAlert] 🔇撞车延迟 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（骨架铃，350ms闸，120ms后重试）");
                return false;
            }
            // 骨架铃独立预算 + 只算真响（2026-08-26 战测：与普通铃共预算、吞铃烧预算 → 连招第3+段全静默挨打）
            if (!PassSkeletonCastCap(b.Key, b.Cast))
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（骨架铃，本招已达{MAX_SKELETON_RING_PER_CAST}声上限）");
                return false;
            }
            var ap = b.Actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(b.Actor);
            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);
            // 2026-10-11 清理：这里原来还记一笔 _lastBellPerUnit[b.Key]（同怪最近响铃时刻）；那本账
            // 只被"红圈到达兜底铃"读，随它一起删除（红圈铃现在只靠下面这本每招计数账限流）。
            LogCombatEvent("beep");   // 骨架铃响铃（聚合，2026-08-27：每铃一条 Info 是战斗期 IO 大头）
            return true;
        }
        catch { return false; }
    }

    /// <summary>真响了的骨架铃进对账记录（响铃时刻作起点，等判定框落地测间隔）。</summary>
    static void RecordSkeletonFired(SkeletonBell b, long now)
    {
        b.FiredAt = now;
        _skeletonFired.Add(b);
        if (_skeletonFired.Count > MAX_SKELETON_FIRED) _skeletonFired.RemoveAt(0);
    }

    /// <summary>对账（2026-08-26）：判定框开启事件找最近响过的骨架铃（同动画、位置±250ms、3s 内），
    /// 记"铃→判定框"实测间隔——骨架表整条管线（解包→查表→锚定→提前量）的验收数据。</summary>
    static void ReconcileSkeletonSweep(UnitSub sub, string animName, float sweepPos, long now)
    {
        if (!ProbeEnabled) return;
        SkeletonBell? best = null;
        long bestLag = long.MaxValue;
        for (int i = _skeletonFired.Count - 1; i >= 0; i--)
        {
            var b = _skeletonFired[i];
            if (b.Key != sub.Key) continue;
            if (b.CastKey.Length == 0 || !b.CastKey.StartsWith(animName + "#", StringComparison.OrdinalIgnoreCase)) continue;
            if (Math.Abs(b.Pos - sweepPos) > SKELETON_RECON_TOL_S) continue;
            long lag = now - b.FiredAt;
            if (lag < 0 || lag > SKELETON_RECON_WINDOW_MS) continue;
            if (lag < bestLag) { bestLag = lag; best = b; }
        }
        if (best != null)
        {
            _skeletonFired.Remove(best);
            A11yLog.Info($"[AttackAlert] 🔬对账 ✅骨架铃→判定框 {bestLag}ms {sub.Name} 技能={best.Skill} 动画={animName} 位置={sweepPos:F2}s");
        }
    }

    /// <summary>对账清理：已响骨架铃超窗仍无判定框落地 → 移除并提示（连招被打断/分支段未出招/误报都可能，仅观察）。</summary>
    static void PurgeUnmatchedSkeletonFired(long now)
    {
        for (int i = _skeletonFired.Count - 1; i >= 0; i--)
        {
            var b = _skeletonFired[i];
            if (now - b.FiredAt <= SKELETON_RECON_WINDOW_MS) continue;
            _skeletonFired.RemoveAt(i);
            if (ProbeEnabled)
                A11yLog.Info($"[AttackAlert] 🔬对账 ⚠️骨架铃无判定框落地 {b.Name} 技能={b.Skill} 动画={b.CastKey.Split('#')[0]} 位置={b.Pos:F2}s");
        }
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
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var c = _pending[i];
                if (c.Key != sub.Key || c.Consumed) continue;
                if (now - c.TCast > WAVE_CAST_LOOKBACK_MS) continue;
                castTick = c.TCast;
                break;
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
            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);
            LogCombatEvent("beep");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 弹波铃异常: {ex.Message}");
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

    // ════════════════ 招式表（学习库） ════════════════

    static string SegmentsPath =>
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "attack-movesets.json");

    static string BundledSegmentsPath =>
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "attack-movesets.bundled.json");

    /// <summary>招式表积累（2026-08-25 重构）：按 NotifyBegin 聚类归档段的 AnimBegin 身份，
    /// 并学习"起手→本段预警"实测时长。WarnMs 取【最小值】（幽魂连招节奏实测 ±400ms 抖动，
    /// 均值混合会时早时晚；宁早勿晚，预警到达后按本场漂移校正补齐）。离群 -1500ms 拒收。
    /// N 记录实测次数——幽魂实测：起手事件与动画起点漂移可达 2 秒，动画时间只作身份不作调度。</summary>
    static void RecordSegment(UnitSub sub, int notifyId, float notifyBeginTime, int skillHint, long castTick)
    {
        try
        {
            if (notifyId <= 0 || notifyBeginTime <= 0) return;
            if (sub.Actor == null || sub.Actor.IsDestroyed) return;
            if (skillHint < 0) return;
            var now = Environment.TickCount;
            long warnAge = now - castTick;   // 起手→本段预警实测（调度主锚点）
            if (warnAge < 0 || warnAge > HIT_WINDOW_MS) return;
            var key = TimingKeyOf(sub.Actor, skillHint);
            if (!_segments.TryGetValue(key, out var list)) { list = new List<SegmentInfo>(); _segments[key] = list; }
            int ms = (int)Math.Round(notifyBeginTime * 1000);
            var existing = list.FirstOrDefault(x => Math.Abs(x.AnimBegin - ms) <= 120);
            if (existing != null)
            {
                existing.AnimBegin = (existing.AnimBegin + ms) / 2;   // 身份聚类取平均（防抖）
                if (existing.N == 0 || warnAge >= existing.WarnMs - 1500)
                    existing.WarnMs = existing.N == 0 ? warnAge : Math.Min(existing.WarnMs, warnAge);   // 取最小值
                existing.N++;
                existing.Notify = notifyId;                       // 编号换新（仅日志）
                _segmentsDirty = true;
                SaveSegmentsSoon();
                return;
            }
            list.Add(new SegmentInfo { Notify = notifyId, AnimBegin = ms, WarnMs = warnAge, N = 1 });
            list.Sort((a, b) => a.AnimBegin.CompareTo(b.AnimBegin));
            _segmentsDirty = true;
            A11yLog.Info($"[AttackAlert] 📐招式表+1: {key} Anim={ms}ms 起手→预警={warnAge}ms（共{list.Count}段）");
            SaveSegmentsSoon();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 招式表记录异常: {ex.Message}");
        }
    }

    /// <summary>段级扫击延迟学习（2026-08-25 重构）：学习"预警→命中"实测延迟 HitLag（EMA α=0.35），
    /// 样本 = 命中 tick − 本段预警 tick（预警锚点配对；幽魂实测稳定 125~220ms）。</summary>
    static void LearnHitLag(AActor attacker, PendingAttack p, long hitTick)
    {
        try
        {
            if (p.TWarn < 0) return;                       // 无预警锚点的命中不学（无法分辨段）
            float lag = hitTick - p.TWarn;
            if (lag < 50 || lag > 800) return;             // 异常样本拒收
            var key = TimingKeyOf(attacker, p.Skill);
            if (!_segments.TryGetValue(key, out var list)) return;
            var seg = list.FirstOrDefault(x => Math.Abs(x.AnimBegin - p.BeginMs) <= 120);
            if (seg == null) return;
            // 离群护栏（2026-08-25）：已有 EMA 时，偏差超 700ms 的样本拒收（防串段样本污染）
            if (seg.HitLag > 0 && Math.Abs(lag - seg.HitLag) > 700)
            {
                A11yLog.Debug($"[AttackAlert] 段延迟样本离群丢弃: {key} 段{p.BeginMs}ms {lag:F0}ms（EMA {seg.HitLag:F0}ms）");
                return;
            }
            seg.HitLag = seg.HitLag <= 0 ? lag : seg.HitLag * 0.65f + lag * 0.35f;   // EMA α=0.35
            _segmentsDirty = true;
            SaveSegmentsSoon();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 段延迟学习异常: {ex.Message}");
        }
    }

    /// <summary>原生判定框学习（2026-08-25 接入）：按 NotifyBegin 聚类归档 AnimBegin 身份（与预警同空间），
    /// 学习"起手→本段判定框开启"实测时长 SweepMs（取最小值，宁早勿晚）。
    /// 无红光技能第一次见过就能学段，不再依赖"挨打学习"；与预警聚类重合（±120ms）时合并进同一段。</summary>
    static void RecordSweepSegment(UnitSub sub, int notifyId, float notifyBeginTime, int skillHint, long castTick)
    {
        try
        {
            if (notifyId <= 0 || notifyBeginTime < 0.05f) return;   // 无编号/动画起点近 0 的判定框拒收（脏样本）
            if (sub.Actor == null || sub.Actor.IsDestroyed) return;
            if (skillHint < 0) return;
            var now = Environment.TickCount;
            long sweepAge = now - castTick;   // 起手→本段判定框开启实测（调度锚点）
            if (sweepAge < 0 || sweepAge >= HIT_WINDOW_MS - 200) return;   // 起手 7.8s 后才到的判定框=旧攻击误挂，拒收
            var key = TimingKeyOf(sub.Actor, skillHint);
            if (!_segments.TryGetValue(key, out var list)) { list = new List<SegmentInfo>(); _segments[key] = list; }
            int ms = (int)Math.Round(notifyBeginTime * 1000);
            var existing = list.FirstOrDefault(x => Math.Abs(x.AnimBegin - ms) <= 120);
            if (existing != null)
            {
                existing.AnimBegin = (existing.AnimBegin + ms) / 2;   // 身份聚类取平均（防抖）
                if (existing.SweepN == 0 || sweepAge >= existing.SweepMs - 1500)
                    existing.SweepMs = existing.SweepN == 0 ? sweepAge : Math.Min(existing.SweepMs, sweepAge);
                existing.SweepN++;
                _segmentsDirty = true;
                SaveSegmentsSoon();
                return;
            }
            list.Add(new SegmentInfo { Notify = notifyId, AnimBegin = ms, SweepMs = sweepAge, SweepN = 1 });
            list.Sort((a, b) => a.AnimBegin.CompareTo(b.AnimBegin));
            _segmentsDirty = true;
            A11yLog.Info($"[AttackAlert] 📐判定框段+1: {key} Anim={ms}ms 起手→判定框={sweepAge}ms（共{list.Count}段）");
            SaveSegmentsSoon();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 判定框段记录异常: {ex.Message}");
        }
    }

    /// <summary>原生精确闪避窗口学习（2026-08-25 接入）：按 MontageTime 聚类归档 AnimBegin 身份（与预警/判定框同空间），
    /// 学习"起手→窗口"实测时长 PreciseMs（取最小值）。窗口位置在动画里固定 → 仅作后台学习积累
    /// （2026-08-27 唯一铃后不再参与响铃）。离群 -1500ms 拒收。</summary>
    static void RecordPreciseSegment(UnitSub sub, int notifyId, float montageTime, int skillHint, long castTick)
    {
        try
        {
            if (notifyId <= 0 || montageTime < 0.05f) return;   // 无编号/动画起点近 0 拒收（脏样本）
            if (sub.Actor == null || sub.Actor.IsDestroyed) return;
            if (skillHint < 0) return;
            var now = Environment.TickCount;
            long winAge = now - castTick;   // 起手→窗口实测（调度锚点）
            if (winAge < 0 || winAge >= HIT_WINDOW_MS - 200) return;
            var key = TimingKeyOf(sub.Actor, skillHint);
            if (!_segments.TryGetValue(key, out var list)) { list = new List<SegmentInfo>(); _segments[key] = list; }
            int ms = (int)Math.Round(montageTime * 1000);
            var existing = list.FirstOrDefault(x => Math.Abs(x.AnimBegin - ms) <= 120);
            if (existing != null)
            {
                existing.AnimBegin = (existing.AnimBegin + ms) / 2;
                if (existing.PreciseN == 0 || winAge >= existing.PreciseMs - 1500)
                    existing.PreciseMs = existing.PreciseN == 0 ? winAge : Math.Min(existing.PreciseMs, winAge);
                existing.PreciseN++;
                _segmentsDirty = true;
                SaveSegmentsSoon();
                return;
            }
            list.Add(new SegmentInfo { Notify = notifyId, AnimBegin = ms, PreciseMs = winAge, PreciseN = 1 });
            list.Sort((a, b) => a.AnimBegin.CompareTo(b.AnimBegin));
            _segmentsDirty = true;
            A11yLog.Info($"[AttackAlert] 🎯窗口段+1: {key} Anim={ms}ms 起手→窗口={winAge}ms（共{list.Count}段）");
            SaveSegmentsSoon();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 窗口段记录异常: {ex.Message}");
        }
    }

    /// <summary>纯判定框段"判定框开启→命中"扫击延迟学习（2026-08-25 接入，与预警版 LearnHitLag 同款 EMA α=0.35 + 离群护栏）。</summary>
    static void LearnSweepHitLag(AActor attacker, PendingAttack p, long hitTick)
    {
        try
        {
            if (p.TSweep < 0) return;                      // 无判定框锚点的命中不学
            float lag = hitTick - p.TSweep;
            if (lag < 50 || lag > 800) return;             // 异常样本拒收
            var key = TimingKeyOf(attacker, p.Skill);
            if (!_segments.TryGetValue(key, out var list)) return;
            var seg = list.FirstOrDefault(x => Math.Abs(x.AnimBegin - p.BeginMs) <= 120);
            if (seg == null) return;
            if (seg.SweepHitLag > 0 && Math.Abs(lag - seg.SweepHitLag) > 700)
            {
                A11yLog.Debug($"[AttackAlert] 判定框延迟样本离群丢弃: {key} 段{p.BeginMs}ms {lag:F0}ms（EMA {seg.SweepHitLag:F0}ms）");
                return;
            }
            seg.SweepHitLag = seg.SweepHitLag <= 0 ? lag : seg.SweepHitLag * 0.65f + lag * 0.35f;   // EMA α=0.35
            _segmentsDirty = true;
            SaveSegmentsSoon();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 判定框延迟学习异常: {ex.Message}");
        }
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

    static void EnsureSegmentsLoaded()
    {
        if (_segmentsLoaded) return;
        _segmentsLoaded = true;
        try
        {
            // 2026-08-25：内置文件即实时库——先读旧版本机文件补缺（历史兼容），
            // 再读内置文件覆盖（最新，mod 保存时直接写它）。重装/换机靠仓库快照恢复。
            LoadSegmentsFile(SegmentsPath, overwrite: false);
            LoadSegmentsFile(BundledSegmentsPath, overwrite: true);
            foreach (var kv in _segments) kv.Value.Sort((a, b) => a.AnimBegin.CompareTo(b.AnimBegin));
            if (_segments.Count > 0)
                A11yLog.Info($"[AttackAlert] 📐 招式表加载: {_segments.Count} 条（内置实时库）");
            EnsureSkeletonsLoaded();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 招式表加载失败: {ex.Message}");
        }
    }

    /// <summary>官方骨架表加载（2026-08-25）：attack-skeletons.bundled.json，
    /// JSONL {"k":"1024_102432","v":"1.931:2.071:3.467:4.433|…"}，v=变体列表，变体=判定框位置(动画秒)冒号分隔。</summary>
    static void EnsureSkeletonsLoaded()
    {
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

    /// <summary>招式表文件解析合并：overwrite=false 只补缺（内置快照打底），true 覆盖同段（本机学习更新）。
    /// JSONL v3：{"k":"resId_skillId","s":"anim:warn:hitlag:n,..."}（AnimBegin:WarnMs:HitLag:N）；
    /// 兼容 v2 "begin:lag"（warn=begin，hitlag 钳制 0~350）与旧 "notify:begin"（首数字>10000）。</summary>
    /// <summary>学习数据版本校验（2026-08-26）：首行须为 {"meta":"dataver=N"}。
    /// v2 起接受（v3=新增分档字段，v2 数据迁移为主档，历次实测数据不丢）；
    /// 无版本头 = 版本机制引入前的旧数据 → 视为不符。文件不存在视为通过（无旧数据）。</summary>
    static bool DataVersionOk(string path)
    {
        try
        {
            if (!File.Exists(path)) return true;
            string? first = null;
            foreach (var line in File.ReadLines(path))
            {
                var t = line.TrimStart();
                if (t.Length > 0) { first = t; break; }
            }
            if (first == null || !first.StartsWith(DATA_HEADER_PREFIX, StringComparison.Ordinal)) return false;
            int i = DATA_HEADER_PREFIX.Length;
            int j = i;
            while (j < first.Length && char.IsDigit(first[j])) j++;
            return int.TryParse(first.Substring(i, j - i), out var v) && v >= 2 && v <= DATA_VERSION;
        }
        catch { return false; }
    }

    static void LoadSegmentsFile(string path, bool overwrite)
    {
        if (!File.Exists(path)) return;
        if (!DataVersionOk(path))
        {
            A11yLog.Info($"[AttackAlert] 📐 招式表无版本头/版本过旧（需 ≥2 ≤{DATA_VERSION}）→ 旧数据忽略，干净起步");
            return;
        }
        foreach (var line in File.ReadAllLines(path, System.Text.Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{")) continue;
            string? k = ExtractStr(line, "\"k\":");
            string? s = ExtractStr(line, "\"s\":");
            if (string.IsNullOrEmpty(k) || string.IsNullOrEmpty(s)) continue;
            if (!_segments.TryGetValue(k, out var list)) { list = new List<SegmentInfo>(); _segments[k!] = list; }
            foreach (var part in s!.Split(','))
            {
                var kv = part.Split(':');
                if (kv.Length < 2 || !int.TryParse(kv[0], out var a)) continue;
                int anim, warn, hit = 0, n = 0, sweep = 0, sweepN = 0, sweepHitLag = 0, precise = 0, preciseN = 0;
                if (a > 10000)
                {
                    // 旧旧格式 notify:begin → 动画时间即调度时间（漂移≈0 时代）
                    if (!int.TryParse(kv[1], out var b0) || b0 <= 0) continue;
                    anim = warn = b0;
                }
                else if (kv.Length >= 3 && int.TryParse(kv[2], out var h2) && int.TryParse(kv[1], out var w1))
                {
                    // v3：anim:warn:hitlag[:n]  /  v4（2026-08-25）：anim:warn:hitlag:n:sweep:sn:shl
                    // v5（2026-08-25）：anim:warn:hitlag:n:sweep:sn:shl:precise:pn
                    anim = a; warn = w1; hit = h2;
                    if (kv.Length >= 4 && int.TryParse(kv[3], out var n1)) n = n1;
                    if (kv.Length >= 7 && int.TryParse(kv[4], out var sw) && int.TryParse(kv[5], out var sn1) && int.TryParse(kv[6], out var shl1))
                    { sweep = sw; sweepN = sn1; sweepHitLag = shl1; }
                    if (kv.Length >= 9 && int.TryParse(kv[7], out var pm) && int.TryParse(kv[8], out var pn1))
                    { precise = pm; preciseN = pn1; }
                }
                else if (int.TryParse(kv[1], out var b1))
                {
                    // v2：begin:lag → warn=begin，hitlag=lag 钳制 0~350（负值/超大值为旧漂移污染）
                    anim = warn = a;
                    hit = Math.Max(0, Math.Min(350, b1));
                }
                else continue;
                if (anim <= 0) continue;
                if (warn <= 0 && sweepN <= 0 && preciseN <= 0) continue;   // v4/v5 起允许纯判定框/纯窗口段（WarnMs=0）
                var existing = list.FirstOrDefault(x => Math.Abs(x.AnimBegin - anim) <= 120);
                if (existing != null)
                {
                    if (overwrite)
                    {
                        existing.AnimBegin = (existing.AnimBegin + anim) / 2;
                        existing.WarnMs = warn;
                        existing.HitLag = hit;
                        existing.N = n;
                        existing.SweepMs = sweep;
                        existing.SweepN = sweepN;
                        existing.SweepHitLag = sweepHitLag;
                        existing.PreciseMs = precise;
                        existing.PreciseN = preciseN;
                    }
                    continue;
                }
                list.Add(new SegmentInfo { Notify = -1, AnimBegin = anim, WarnMs = warn, HitLag = hit, N = n, SweepMs = sweep, SweepN = sweepN, SweepHitLag = sweepHitLag, PreciseMs = precise, PreciseN = preciseN });
            }
        }
    }

    /// <summary>同步落盘（<see cref="Stop"/> 卸载/热重载、按 Ctrl+S 同步前调用：必须等盘上文件真的是此刻的）。</summary>
    static void SaveSegmentsNow() => SaveSegments(asyncWrite: false);

    /// <summary>
    /// 招式表落盘。2026-08-25：直接写内置文件（mod 目录里的 attack-movesets.bundled.json）——
    /// 学完立即固化为内置数据，热加载/重装/换机都不丢；仓库同步只需把这个文件提交上去。
    /// v5 九元组 AnimBegin:WarnMs:HitLag:N:SweepMs:SweepN:SweepHitLag:PreciseMs:PreciseN
    /// （2026-08-25 加判定框锚点三字段 + 精确闪避窗口锚点两字段）。
    ///
    /// 2026-09-28 性能修复（老师审计实测）：`File.WriteAllText` 写这张 309KB 的表实测量到 **9.6ms**，
    /// 而 60 帧下一帧只有 16.7ms——原来整段写在游戏线程上，于是战斗中学新招那段时间每 5 秒卡一下。
    /// 当时只把"写硬盘"挪到了后台，**拼字符串仍留在调用线程**。
    ///
    /// 2026-09-30 第二刀：拼字符串也搬走。实测这张表已有 2376 条 / 10317 段，而**每学到任意一条新招
    /// 都要把全表重拼一遍**（原 `kv.Value.Select(x => Math.Round(x.WarnMs) + ...)` 每条都分配字符串），
    /// 开销随累计招式单调上升——正是"越玩越卡"的来源。现在改成：
    ///   ① 调用线程（游戏线程）只做**快照**：把每段的标量值深拷出来（9 个 int/float，线性、无分配放大），
    ///      表再大也不做任何格式化；
    ///   ② **拼字符串 + 写硬盘都在后台线程**。
    /// 为什么快照必须深拷：<see cref="SegmentInfo"/> 的字段是**原地改**的（如 existing.AnimBegin = …），
    /// 只拷引用的话后台格式化会读到写一半的数据。
    /// 为什么拍快照不需要加锁：`_segments` 全部改动都在游戏线程（本方法由游戏线程调用），同线程串行天然安全；
    /// 快照完成后与 `_segments` 再无共享，后台线程可以放心慢慢格式化。
    /// 并发保护：<see cref="_saveInFlight"/> 保证同一时刻只有一个线程写这个文件；上一次还没写完就
    /// 跳过本次（脏标记留着，下个周期重试），绝不排队堆积。
    /// </summary>
    static void SaveSegments(bool asyncWrite)
    {
        if (!asyncWrite)
        {
            // 同步路径：先等在写的后台任务收尾，两个原因——
            //   ① 不能让两个线程同时写同一个文件；
            //   ② Stop()（卸载/热重载）时不能让后台线程还在写这个文件（程序集马上要被换掉）。
            // 所以这一步必须放在"脏不脏"判断**之前**：即使这批已经被后台写完了，也得等它真的写完才返回。
            int waited = 0;
            while (Volatile.Read(ref _saveInFlight) != 0 && waited < SAVE_WAIT_SYNC_MS) { Thread.Sleep(5); waited += 5; }
            if (Volatile.Read(ref _saveInFlight) != 0)
                A11yLog.Warning("[AttackAlert] 同步落盘等待后台写盘超时，仍按同步写（两张快照会先后落盘）");
        }
        else if (Interlocked.CompareExchange(ref _saveInFlight, 1, 0) != 0)
        {
            return;                            // 上一次还在写：跳过本次（脏标记不清，下个周期重试）
        }

        if (!_segmentsDirty) return;           // 后台那次已经把这批写完了，没有新东西要写

        // ① 调用线程只做这一步：拍快照（深拷标量，表再大也不做格式化）
        var snapshot = CaptureSegmentsSnapshot();

        // 快照已取走；之后的新学习会重新置脏。必须在格式化之前落定，否则与后台快速完成竞态。
        _segmentsDirty = false;
        _lastSaveMs = Environment.TickCount;

        if (!asyncWrite) { BackgroundFormatAndWrite(snapshot); return; }
        System.Threading.Tasks.Task.Run(() =>
        {
            try { BackgroundFormatAndWrite(snapshot); }
            finally { Interlocked.Exchange(ref _saveInFlight, 0); }
        });
    }

    /// <summary>招式表深拷贝快照的一行：每段 9 个标量字段（不含任何引用）。</summary>
    struct SegmentRow
    {
        public int AnimBegin, N, SweepN, PreciseN;
        public float WarnMs, HitLag, SweepMs, SweepHitLag, PreciseMs;
    }

    /// <summary>
    /// 拍招式表快照（2026-09-30）：只深拷每段的标量值，**不做任何格式化/字符串分配**。
    /// 调用线程（游戏线程）专用——与 <see cref="_segments"/> 的改动同线程，无需加锁。
    /// </summary>
    static List<KeyValuePair<string, List<SegmentRow>>> CaptureSegmentsSnapshot()
    {
        var snap = new List<KeyValuePair<string, List<SegmentRow>>>(_segments.Count);
        foreach (var kv in _segments)
        {
            var src = kv.Value;
            var rows = new List<SegmentRow>(src.Count);
            for (int i = 0; i < src.Count; i++)
            {
                var x = src[i];
                rows.Add(new SegmentRow
                {
                    AnimBegin = x.AnimBegin, WarnMs = x.WarnMs, HitLag = x.HitLag, N = x.N,
                    SweepMs = x.SweepMs, SweepN = x.SweepN, SweepHitLag = x.SweepHitLag,
                    PreciseMs = x.PreciseMs, PreciseN = x.PreciseN,
                });
            }
            snap.Add(new KeyValuePair<string, List<SegmentRow>>(kv.Key, rows));
        }
        return snap;
    }

    /// <summary>
    /// 把快照格式化成 JSONL 并落盘（2026-09-30：整段搬到后台线程，含字符串拼接）。
    /// 只读快照、不碰 <see cref="_segments"/>，因此不存在"一边写一边改"。
    /// </summary>
    static void BackgroundFormatAndWrite(List<KeyValuePair<string, List<SegmentRow>>> snapshot)
    {
        string payload;
        try
        {
            var sb = new System.Text.StringBuilder(snapshot.Count * 96);
            sb.Append(DATA_HEADER_PREFIX).Append(DATA_VERSION).AppendLine("\"}");   // 版本头（2026-08-26 防旧数据残留）
            foreach (var kv in snapshot)
            {
                var rows = kv.Value;
                var parts = new string[rows.Count];
                for (int i = 0; i < rows.Count; i++)
                {
                    var x = rows[i];
                    parts[i] = x.AnimBegin + ":" + (int)Math.Round(x.WarnMs) + ":" + (int)Math.Round(x.HitLag) + ":" + x.N
                             + ":" + (int)Math.Round(x.SweepMs) + ":" + x.SweepN + ":" + (int)Math.Round(x.SweepHitLag)
                             + ":" + (int)Math.Round(x.PreciseMs) + ":" + x.PreciseN;
                }
                sb.Append("{\"k\":\"").Append(kv.Key)
                  .Append("\",\"s\":\"").Append(string.Join(",", parts))
                  .AppendLine("\"}");
            }
            payload = sb.ToString();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 招式表序列化失败: {ex.Message}");
            _segmentsDirty = true;             // 没写成：重新置脏，下个周期重试
            return;
        }

        WriteSegmentsFile(payload);
    }

    /// <summary>只做"写硬盘"这一半（同步路径在调用线程直接调，异步路径在后台线程调）。</summary>
    static void WriteSegmentsFile(string payload)
    {
        try
        {
            File.WriteAllText(BundledSegmentsPath, payload, System.Text.Encoding.UTF8);
        }
        catch (Exception ex)
        {
            _segmentsDirty = true;             // 写失败：重新置脏等下个周期重试（旧版是"成功才清脏"）
            A11yLog.Warning($"[AttackAlert] 招式表保存失败: {ex.Message}");
        }
    }

    static void SaveSegmentsSoon()
    {
        if (Environment.TickCount - _lastSaveMs < SAVE_DEBOUNCE_MS) return;
        SaveSegments(asyncWrite: true);
    }

    // 2026-10-08 清理：FlushLearned（"Ctrl+S 技能表同步前先落盘再同步"那一半）随键盘绑定全撤
    // （2026-08-30 commit 9a0cfb8）失去唯一调用者，已删；落盘主路 SaveSegmentsSoon／
    // SaveSegmentsNow 与节流那套不变。

    // ════════════════ 工具 ════════════════

    static string TimingKeyOf(AActor actor, int skillId)
    {
        try
        {
            var unit = actor as BGUCharacterCS;
            if (unit != null)
            {
                int resId = unit.GetResID();
                if (resId > 0) return resId + "_" + skillId;
            }
            return WkUtils.GetClassName(actor) + "_" + skillId;
        }
        catch { return "x_" + skillId; }
    }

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
