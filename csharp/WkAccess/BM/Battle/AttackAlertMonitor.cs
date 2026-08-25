using System.Threading;
using b1.EventDelDefine;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 攻击预警提示音（响铃版 + 学习器）。
///
/// 信号（全部客户端触发）：
///   1) 全局 Evt_BGW_UnitCastSkillSuccess(attacker, skillId) —— 怪物起手放技能
///   2) 单位级 Evt_AttackWarnningCheckBegin —— 游戏自带攻击预警（红光）开始
///   3) 单位级 Evt_SweepCheckBegin/End —— 攻击判定框开启/关闭（每段攻击都有；无红光技能的主锚点，2026-08-25 接入）
///   4) 全局 GS 级 Evt_SweepCheckInPreciseDodgeRange —— 游戏自带精确闪避窗口（2026-08-25 修正：单位级从不触发，
///      窗口在动画里位置固定 → 原生学习后响铃改到"窗口前 650ms"，按用户反应速度提前提醒"该按闪避"）
///   5) 全局 Evt_BGW_BeHurt —— 命中时刻（学习器数据源）
///
/// 时序方案（预警窗口太短 16~266ms，盲人反应需 300~500ms，不能直接当提示音）：
///   - 学习器：按（怪物ResID/类名 + 技能ID）记录"起手→命中"实测时长（EMA α=0.35，离群拒绝），
///     ≥1 样本即用，持久化 attack-timings.json（JSONL，防抖 5s 落盘 + 脏标记防重写）。
///     样本窗口 300ms~8s（2026-08-23 放宽上限：广智蓄力招 4296ms 此前被 4s 上限拒收）。
///   - 招式表（2026-08-25 重构：预警锚点制）：按 (技能 + 动画判定时间 NotifyBegin 聚类) 分段，
///     每段学两个实测时长：WarnMs="起手→本段预警"、HitLag="预警→命中"。
///     幽魂实测：起手事件相对动画起点漂移 -450~-1950ms（同一技能两个变体还不一样），
///     动画时间只作身份，调度一律用 WarnMs——起手只排"最早实测段"一声铃，其余段挂起休眠，
///     第一段预警到达确认本场漂移后按绝对时间补排/作废（命中已过的段不响废铃）。
///   - 起手事件（锁定目标=玩家）：有招式表 → 上表驱动；无表但有学习数据 → 命中前 LEAD_MS 响"躲"音；
///     无数据 → 按距离预估默认提前量（远程更久），预警事件可改期到预警时刻（更准）。
///   - 预警事件：命中配对锚点（预警后 0~800ms 的命中=同一招）；
///     去重（2026-08-23）：同一怪 1.5s 内已响过铃 → 红光晚铃不补第二声（实测 214 声预警铃里
///     211 声是同一招的重复第二声）；没响过铃的（没学过的招/首遇）仍响"躲"音兜底，保证不闷声打人。
///   - 命中事件：学习并作废该攻击未响的铃；连招延续（1s 内同怪再中）不再学习；
///     段间隔学习（2026-08-23）：窗口 2.5s→6s 覆盖起手后 5~6s 落下的延迟段，补铃按最近样本最短调度。
///
/// 单位级订阅防抖（血条状态闪烁会导致枚举忽有忽无、反复退订重订）：
///   起手事件回调里对攻击者按需订阅 + 周期扫描补充 + 连续缺席且近 60 秒无战斗活动才退订
///   （Boss 战保活，防漏预警）。
///
/// 响铃调度：50ms 周期定时器（线程池）→ 全部状态操作回游戏线程，无锁。
/// 多攻击者：350ms 响铃闸统一挡（SpatialBeep 单声道，最紧急优先）。
/// </summary>
public static class AttackAlertMonitor
{
    // ── 开关与参数 ──
    /// <summary>提示音总开关（Ctrl+G）。默认开启。</summary>
    public static volatile bool Enabled = true;
    /// <summary>提前量：命中前多少毫秒响"躲"音。
    /// 2026-08-22 广智锁血实测：用户铃→按键反应中位约 600ms（范围 494~876ms），
    /// 500ms 提前量偏紧（精准铃到命中仅 ~450ms 来不及），上调至 700ms 留出按键+闪避起手余量。</summary>
    public const int LEAD_MS = 700;

    /// <summary>招式测绘探针：把预警事件全部 12 个参数 + 该怪挂起铃决策状态打进日志。
    /// 2026-08-26 定稿：默认关闭（单铃方案已够用，探针日志极占空间）；排查时改回 true。</summary>
    public static volatile bool ProbeEnabled = false;

    // ── 全局订阅（BGW_EventCollection 单例，与 BattleDamageMonitor 同模式）────────
    static BGW_EventCollection? _global;
    static BGW_EventCollection.Del_BGW_UnitCastSkillSuccess? _onCast;
    static Del_Void_ActorActorFloat? _onHurt;
    static b1.EventDelDefine.Del_Void? _onPreciseDodge;   // 完美闪避（客户端触发待验证，能响就记）
    static bool _globalSubscribed;

    // ── 玩家闪避订阅（玩家自己的 BUS 事件集合；观察"铃→闪避→命中"时间线用）────────
    static BUS_GSEventCollection? _playerBus;
    static long _playerBusKey;          // 玩家 actor 原生指针（换 pawn 时重订阅）
    static b1.EventDelDefine.Del_Void? _onPlayerDodge;    // Evt_CastDodgeSkillSuccess：闪避技施放成功
    static b1.EventDelDefine.Del_Void_Int? _onPlayerRoll; // Evt_InputRoll：闪避输入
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
        public float WarnMs;      // 该段"起手→预警"EMA（响铃调度主锚点）
        public float HitLag;      // 该段"预警→命中"EMA（命中配对/补排用）
        public long TCast;        // 起手 tick
        public long TWarn = -1;   // 预警 tick（-1 = 该攻击无预警事件）
        public long TSweep = -1;  // 判定框开启 tick（-1 = 尚无；无红光段的命中配对锚点）
        public long TPrecise = -1;// 精确闪避窗口 tick（-1 = 尚无；2026-08-25 接入，命中配对/校时锚点）
        public float SweepMs;     // 该段"起手→判定框开启"实测最小值（无红光段的调度锚点）
        public float SweepHitLag; // 该段"判定框开启→命中"EMA（无实测用默认 300ms）
        public float PreciseMs;   // 该段"起手→精确闪避窗口"实测最小值（最贴合"该何时按闪避"的调度锚点）
        public bool Observed;     // 该段有实测锚点（预警 N>0 或判定框 SweepN>0 或窗口 PreciseN>0）
        public long BeepAt = -1;  // 计划响铃 tick
        public int BeepKind;      // 0=未响 2=已响 9=已作废
        public bool Learned;      // 是否用学习数据调度
        public bool Consumed;     // 已处理第一次命中（连招后续段不再学习）
    }
    static readonly List<PendingAttack> _pending = new();
    const int MAX_PENDING_PER_UNIT = 8;       // 每攻击者挂起上限（2026-08-25：分段响铃后 101105 五段连招需 5 条，升到 8）

    // 连招延续判定：同一攻击者 1000ms 内连续命中 = 同一招的后续段（不再学习）
    // （2026-08-22 广智实测：连招两段间隔约 900ms）
    static readonly Dictionary<long, long> _lastHitTick = new();
    // 每攻击者上一次命中的技能（"这招有后续段"学习用）
    static readonly Dictionary<long, string> _lastHitSkill = new();
    // 技能 → 段间隔学习（均值 + 最近样本队列；补铃按最近样本最短值调度，宁早勿晚）
    sealed class GapInfo
    {
        public float Ema;                              // EMA 均值（日志参考）
        public readonly Queue<float> Recent = new();   // 最近 KEEP 个实测样本（补铃取最小值）
        public const int KEEP = 5;
    }
    static readonly Dictionary<string, GapInfo> _skillGap = new();
    // 命中后 6s 内的再命中 → 记"上一招有后续段"
    // （2026-08-23 广智实测：起手后 5.3s/6s 才落下的延迟段此前被 2.5s 窗口漏学，只有 130ms 晚预警铃）
    const int COMBO_FOLLOW_WINDOW_MS = 6000;
    const int FOLLOWUP_MIN_DELAY_MS = 300;     // 补铃最早延迟（避免贴着第一段命中响）

    // 补铃计划（命中后延时"继续躲"铃，Tick 到点触发）
    sealed class FollowupBell
    {
        public long Key;
        public AActor? Actor;
        public string Name = "?";
        public long Cast;        // 所属起手 tick（同招闸认招用，2026-08-26）
        public long FireAt;
    }
    static readonly List<FollowupBell> _followups = new();
    const int MAX_FOLLOWUPS = 8;

    // 官方骨架铃（2026-08-25：从游戏 pak 解出的判定框时间骨架。"后续该躲段"在事件对齐后提前响，
    // 专治"连招第3+段没声"。骨架 = 该招各变体的判定框位置(动画秒)，事件给出现场对齐锚点后推算其余段时刻）
    // 2026-08-26 改四处：①每次预警/判定框事件都再锚定重排未响铃（治中途变速 BANS_GSSetAMSpeedRate
    // 造成的墙钟漂移）；②独立响铃预算：每招最多真响 5 声、与普通铃分账、被闸吞的不烧预算
    // （战测修复：此前与普通铃共用 3 声预算，Fast_32 五段连招后三段全静默挨打）；
    // ③每次起手最多排 4 个骨架铃（幽魂 30_1 一条 96 个判定点，不排满）；
    // ④动画钟轮询（战测铃→判定框漂到 984/1422/2141ms 后根治）：铃改由敌人当前 montage
    // 实际播放位置触发，墙钟 FireAt 只作读不到动画时的兜底。
    sealed class SkeletonBell
    {
        public long Key;
        public AActor? Actor;
        public string Name = "?";
        public int Skill;
        public long Cast;           // 起手 tick（0=时间桶兜底）；响铃时纳入每招响铃上限
        public string CastKey = ""; // 再锚定分组键："动画名#起手tick"（兜底用 "动画名#b桶"）
        public float Pos;           // 目标判定框位置（动画秒；对账匹配用）
        public long FireAt;         // 计划响铃 tick（动画钟读不到时的墙钟兜底）
        public int LeadMs;          // 提前量（骨架铃 600 / 预警兜底铃 400，2026-08-26）
        public long FiredAt = -1;   // 实际响铃 tick（-1=未响；对账起点）
        public int MismatchTicks;   // 连续检测到"当前 montage 已换"的次数（≥3 撤铃，2026-08-26）
    }
    static readonly List<SkeletonBell> _skeletonBells = new();
    static readonly List<SkeletonBell> _skeletonFired = new();  // 已响骨架铃记录（对账"铃→判定框"）
    const int MAX_SKELETON_BELLS_PER_CAST = 4;   // 每次起手最多排 4 个骨架铃（可响上限在响铃时另挡）
    const int MAX_SKELETON_FIRED = 64;           // 对账记录上限（防超长招撑爆）
    const int SKELETON_RECON_WINDOW_MS = 3000;   // 已响骨架铃 3s 内无判定框落地 → 提示
    const float SKELETON_RECON_TOL_S = 0.25f;    // 对账匹配容差（表内 250ms 合并）
    // 精确闪避窗口"按!"音（2026-08-26 用户提议"同步判定窗口"）：窗口→命中只有 16~266ms 做主铃来不及，
    // 作"第二反应"音——主铃近期响过（玩家有准备）时补一声，救"主铃被变速骗早"的场。
    static readonly Dictionary<long, (int Notify, long Tick)> _lastNowCue = new();
    const int NOW_CUE_AFTER_BELL_WINDOW_MS = 2500;   // 主铃后 2.5s 内的窗口才补"按!"
    const int NOW_CUE_MIN_GAP_MS = 400;              // 同怪两次"按!"最小间隔
    const int NOW_CUE_SAME_NOTIFY_MS = 600;          // 同段窗口重复广播去重
    static readonly Dictionary<string, List<List<float>>> _skeletons = new();   // 动画名 → 变体(判定框位置秒)列表
    // 弹波时刻表（2026-08-26）：动画名 → 波生成时刻(秒)。波 = BANS_GSSpawnBullets，
    // 每段判定框后 34~150ms 生成，是独立伤害源（实测波可飞约 2.9s 命中 25m 外玩家）。
    static readonly Dictionary<string, List<float>> _waves = new();
    // 预警时刻表（2026-08-26）：动画名 → 官方红圈预警时刻(秒)。BANS_GSAttackWarnning。
    // 黑风大王等 Boss 攻击动画无 BANS_GSSweepCheck，物理招全靠它兜底：
    // 实测预警→判定框仅 ~100ms（给明眼玩家的最后闪红），盲人铃需提前 WARN_LEAD_MS 响。
    static readonly Dictionary<string, List<List<float>>> _warnings = new();   // 动画名 → 变体(官方预警时刻秒)列表
    const int WARN_LEAD_MS = 400;   // 预警兜底铃：预警时刻前 400ms 响（≈判定框前 500ms，落在已验证 500~700ms 区间）
    // 波提醒状态：(动画#起手#波时刻) 已响集合 + 同怪波音最小间隔
    static readonly HashSet<string> _waveCued = new();
    static readonly Dictionary<long, long> _lastWaveTick = new();
    const int WAVE_CUE_MIN_GAP_MS = 600;      // 同怪两道波提示最小间隔（成对波 34ms 只响一声）
    const int MAX_WAVE_CUED = 400;            // 集合上限防无限涨

    // 全局响铃闸：350ms 内只响一声（SpatialBeep 单声道；连招多段/多怪合并）
    static long _lastBellMs;
    const int BELL_GATE_MS = 350;
    // 同怪最近响铃时刻：(cast, tick)——预警铃去重用（同一招已响过铃 → 红光晚铃不补第二声）。
    // 2026-08-26 闸门"认招不认怪"：换新招后第一声铃不受上一招 900ms 限制
    // （战测：boss 连发两招，前一招的铃把后一招的铃全吞，后一招挨打没声）。
    static readonly Dictionary<long, (long Cast, long Tick)> _lastBellPerUnit = new();
    const int WARN_SUPPRESS_AFTER_BELL_MS = 1500;   // 同怪 1.5s 内响过铃 → 预警铃让位（2026-08-23）
    // 每招响铃计数：(unitKey, castTick) → 已响次数（一次起手最多 MAX_BELLS_PER_CAST 声，防连环铃）
    static readonly Dictionary<long, (long Cast, int Count)> _bellsPerCast = new();
    // 骨架铃独立响铃计数（2026-08-26 战测修复：骨架铃与普通铃共用 3 声预算会把连招第3+段吞光——
    // 幽魂 Fast_32 五段连招实测预算被吞铃烧掉后 3.47/4.43/5.77 三段全静默挨打；分开计数 + 只算真响）
    static readonly Dictionary<long, (long Cast, int Count)> _skeletonRingsPerCast = new();
    const int MAX_SKELETON_RING_PER_CAST = 5;    // 骨架铃每招最多真响 5 声（超长招 30_1 也不会连环）

    // ── 学习库：resId/类名_技能ID → 起手→命中毫秒 ────────
    sealed class TimingEntry
    {
        public int N;       // 累计样本数
        public float Ms;    // EMA 均值（毫秒）
    }
    static readonly Dictionary<string, TimingEntry> _timings = new();
    static bool _timingsLoaded;
    static bool _timingsDirty;    // 有新学习未落盘（脏标记，防重载风暴重复写盘）
    static long _lastSaveMs;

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
    static bool _segmentsDirty;

    // ── 调度定时器 ──
    static Timer? _schedTimer;

    const int UNIT_SCAN_INTERVAL_MS = 3000;   // 订阅扫描节流
    const int UNSUB_GRACE = 3;                // 连续 3 次扫描缺席才退订
    const int UNIT_INACTIVE_MS = 60000;       // 近 60 秒无战斗活动才允许退订（Boss 战保活）
    const int PENDING_TTL_MS = 8000;          // 起手 8 秒无结果 → 丢弃
    const int HIT_WINDOW_MS = 8000;           // 命中与起手的最大间隔（2026-08-23：长蓄力招首段可晚至 6s）
    const int WARN_HIT_WINDOW_MS = 800;       // 命中与预警的最大间隔（配对锚点）
    const int DEFAULT_SWEEP_HIT_LAG_MS = 300; // 判定框开启→命中 默认值（无实测样本时；实测 EMA 覆盖）
    const int PRECISE_LEAD_MS = 780;          // 精确闪避窗口前响铃（2026-08-25 数据：650 时"按完翻滚落点"常差半拍到受击，上调给足反应+翻滚余量）
    const int MAX_ACTIONABLE_LEAD_MS = 900;   // 太早刹车：到点要响时距其"预测命中"还 >900ms → 延后，宁晚一档不乱早一档（治幽魂电波/早铃）
    const int PRECISE_HIT_LAG_MS = 250;       // 精确闪避窗口→命中落点 估计滞后（预测命中算提前量用）
    const int SKELETON_LEAD_MS = 600;         // 骨架铃：命中前 ~600ms 响（2026-08-26 战测：800 时落到"滚完攻击才到"的前摇尴尬区,改 600 让 540ms 反应+350ms 翻滚正好盖住命中)
    const int MIN_UNIT_BELL_GAP_MS = 900;     // 同怪两铃最小间隔（2026-08-25 用户反馈"叮叮叮太吵"：600→900）
    const int MAX_BELLS_PER_CAST = 3;         // 一次起手最多响 3 声（2026-08-25 数据：3+ 段连招被 2 声上限吞成"没叮声"，放开到 3 仍限流）
    const int COMBO_HIT_MS = 1000;            // 同怪连续命中间隔（连招延续判定）
    const int LEARN_MIN_MS = 300;             // 学习样本下限（过滤异常快）
    const int LEARN_MAX_MS = 8000;            // 学习样本上限（2026-08-23：广智蓄力招 4296ms 此前被 4s 上限拒收）
    const int SAVE_DEBOUNCE_MS = 5000;        // 学习库落盘防抖
    // 学习数据版本（2026-08-26）：文件首行 {"meta":"dataver=N"}，版本不符 → 整文件忽略——
    // 防旧版本代码学出来的脏数据（旧铃规则/幽灵段）在换代码后静默生效。
    const int DATA_VERSION = 2;
    const string DATA_HEADER_PREFIX = "{\"meta\":\"dataver=";

    // ════════════════ 生命周期 ════════════════

    /// <summary>尝试订阅（SceneMonitor.OnTick 轮询驱动，内部防重 + 节流）。</summary>
    public static void TryInit(UObject context)
    {
        try
        {
            EnsureTimingsLoaded();
            EnsureSegmentsLoaded();
            EnsureWavesLoaded();
            EnsureWarningsLoaded();
            if (ProbeEnabled)
                A11yLog.Info($"[AttackAlert] 🧪 招式测绘探针已开启（含原生判定框/精确闪避窗口，t={Environment.TickCount}）");
            SubscribeGlobal(context);
            SubscribePlayer();
            RefreshUnitSubs();
            StartScheduler();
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
        _followups.Clear();
        _skeletonBells.Clear();
        _skeletonFired.Clear();
        _waveCued.Clear();
        _lastWaveTick.Clear();
        _lastHitTick.Clear();
        _lastHitSkill.Clear();
        _skillGap.Clear();
        _lastBellPerUnit.Clear();
        _bellsPerCast.Clear();
        _skeletonRingsPerCast.Clear();
        _lastNowCue.Clear();
        try { _schedTimer?.Dispose(); } catch { }
        _schedTimer = null;
        SaveTimingsNow();
        SaveSegmentsNow();
        UnsubscribePlayer();
        _global = null;
        _onCast = null;
        _onHurt = null;
        _onPreciseDodge = null;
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
            _onPreciseDodge = () => A11yLog.Info($"[AttackAlert] ✨完美闪避 t={Environment.TickCount}");
            _global.Evt_BGW_UnitCastSkillSuccess += _onCast;
            _global.Evt_BGW_BeHurt += _onHurt;
            _global.Evt_BBC_OnPreciseDodgeSuccess += _onPreciseDodge;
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
            _onPlayerDodge = () => A11yLog.Info($"[AttackAlert] 🤸闪避 t={Environment.TickCount}");
            _onPlayerRoll = (i) => A11yLog.Info($"[AttackAlert] 🎮闪避输入 t={Environment.TickCount} 参数={i}");
            _onPreciseWinPlayer = (attacker, montageId, groupId, notifyId, montageTime) => OnPreciseWindow(attacker, montageId, groupId, notifyId, montageTime);
            col.Evt_CastDodgeSkillSuccess += _onPlayerDodge;
            col.Evt_InputRoll += _onPlayerRoll;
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
                if (_onPlayerDodge != null) _playerBus.Evt_CastDodgeSkillSuccess -= _onPlayerDodge;
                if (_onPlayerRoll != null) _playerBus.Evt_InputRoll -= _onPlayerRoll;
                if (_onPreciseWinPlayer != null) _playerBus.Evt_SweepCheckInPreciseDodgeRange -= _onPreciseWinPlayer;
            }
        }
        catch { }
        _playerBus = null;
        _playerBusKey = 0;
        _onPlayerDodge = null;
        _onPlayerRoll = null;
        _onPreciseWinPlayer = null;
    }

    /// <summary>按需订阅（起手事件回调里调用，锁定目标的攻击者立刻挂上预警事件）。</summary>
    static void EnsureUnitSubscribed(AActor actor, long key)
    {
        if (_unitSubs.ContainsKey(key)) return;
        SubscribeUnit(actor, key);
    }

    /// <summary>周期扫描补充订阅（3 秒节流），连续缺席 UNSUB_GRACE 次才退订（防抖动）。</summary>
    static void RefreshUnitSubs()
    {
        var now = Environment.TickCount;
        if (now - _lastUnitScanMs < UNIT_SCAN_INTERVAL_MS) return;
        _lastUnitScanMs = now;

        if (!GameState.IsInGame) return;

        List<AActor> enemies;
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
                col.Evt_AttackWarnningCheckBegin += sub.OnBegin;
                col.Evt_AttackWarnningCheckEnd += sub.OnEnd;
                col.Evt_SweepCheckBegin += sub.OnSweepBegin;
                col.Evt_SweepCheckEnd += sub.OnSweepEnd;
                col.Evt_SweepCheckInPreciseDodgeRange += sub.OnPreciseDodge;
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

            long key = KeyOf(actor);
            if (key == 0) return;
            EnsureUnitSubscribed(actor, key);
            TouchActivity(key);

            // 新一轮起手：清掉该攻击者旧的补铃计划（防旧连招铃串到新攻击）
            for (int i = _followups.Count - 1; i >= 0; i--)
                if (_followups[i].Key == key) _followups.RemoveAt(i);

            var name = EnemyTracker.ResolveEnemyName(actor);
            var idKey = TimingKeyOf(actor, skillId);

            // 清理该攻击者已完成使命的挂起（已命中消费的），并限制未响挂起数量（连招各段可分别配对）
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (_pending[i].Key == key && _pending[i].Consumed) _pending.RemoveAt(i);
            }
            var mine = _pending.Where(x => x.Key == key).ToList();
            int active = mine.Count(x => x.BeepKind == 0);
            if (active >= MAX_PENDING_PER_UNIT)
            {
                var oldest = mine.Where(x => x.BeepKind == 0).OrderBy(x => x.TCast).FirstOrDefault();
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

            double dist = DistanceToPlayerM(actor);
            // 起手时攻击者血量百分比（记入日志：Boss 阶段与招式选择的相关性）
            string hpTxt = "";
            try
            {
                float hp = BGUFunctionLibraryCS.GetAttrValue(actor, EBGUAttrFloat.Hp);
                float hpMax = BGUFunctionLibraryCS.GetAttrValue(actor, EBGUAttrFloat.HpMax);
                if (hpMax > 0) hpTxt = $" 血={hp / hpMax * 100:F0}%";
            }
            catch { }

            // 起手时探当前 montage（2026-08-26 排查幽魂踩踏/气波技能覆盖缺口：记下这招播的动画名+是否在骨架表）
            var (castAnim, castPos, castOk) = CurrentMontageOf(actor);
            if (castOk && castAnim.Length > 0)
                A11yLog.Info($"[AttackAlert] 🎬起手动画 {name} 技能={skillId} Montage={castAnim} 位置={castPos:F2}s 表内={_skeletons.ContainsKey(castAnim)}");

            // 招式表驱动（2026-08-25 重构：预警锚点制）。
            // 幽魂实测：同一技能"起手事件"相对动画起点的漂移可达 -450~-1950ms（两个变体还不一样），
            // 按动画时间排铃 = 命中后 1~2 秒才响的废铃。因此：
            //   - 全表无实测段（旧表迁移 N=0）→ 旧行为：每段按动画时间排铃（兼容广智）；
            //   - 有实测段 → 起手只排"最早实测段"一声铃，其余段挂起休眠，
            //     待第一段预警到达确认本场漂移后按绝对时间补排/作废（防多变体技能起手连响 4~8 声）。
            if (_segments.TryGetValue(idKey, out var segs) && segs.Count > 0)
            {
                var nowCast = Environment.TickCount;
                // 先全部挂起休眠（预警/判定框确认漂移/变体后再补排）
                var added = new List<PendingAttack>();
                for (int i = 0; i < segs.Count; i++)
                {
                    var s = segs[i];
                    // 段去重（2026-08-25）：同一物理段可能有预警/判定框/精确窗口三类通知，只立一个铃计划——
                    //   窗口段优先（铃响在"该按闪避"前 650ms，最贴合操作）；其余段若后方 900ms 内有窗口段/预警段
                    //   （同一段的先后通知），不单独立铃。
                    if (s.PreciseN <= 0 &&
                        (segs.Any(w => w.PreciseN > 0 && w.AnimBegin - s.AnimBegin >= 0 && w.AnimBegin - s.AnimBegin <= 900) ||
                         (s.SweepN > 0 && s.N == 0 && segs.Any(w => w.N > 0 && s.AnimBegin - w.AnimBegin >= 0 && s.AnimBegin - w.AnimBegin <= 900))))
                        continue;
                    var pa = new PendingAttack
                    {
                        Key = key,
                        Actor = actor,
                        Name = name,
                        Skill = skillId,
                        Notify = s.Notify,
                        BeginMs = s.AnimBegin,
                        WarnMs = s.WarnMs,
                        HitLag = s.HitLag,
                        SweepMs = s.SweepMs,
                        SweepHitLag = s.SweepHitLag,
                        PreciseMs = s.PreciseMs,
                        Observed = s.N > 0 || s.SweepN > 0 || s.PreciseN > 0,
                        TCast = nowCast,
                        BeepAt = -1,   // 休眠挂起，锚点确认后补排
                        Learned = true,
                    };
                    added.Add(pa);
                    _pending.Add(pa);
                }

                bool anyObserved = added.Any(x => x.Observed);
                long earliest = long.MaxValue;
                int scheduled = 0;
                if (anyObserved)
                {
                    // 2026-08-25 重构 + 2026-08-25 扩展：起手只唤醒"最早实测段"一声铃。
                    // 实测段 = 预警实测（N>0，锚点 WarnMs+HitLag）或判定框实测（SweepN>0，锚点 SweepMs+SweepHitLag）。
                    // 幽魂实测同一技能两个变体首段预警时刻接近（~+780/+830ms），这一声对哪个变体
                    // 都≈命中前 700ms；其余段等第一段锚点确认后补排/作废（防多变体起手连响 4~8 声假铃）。
                    PendingAttack? first = null;
                    foreach (var pa in added)
                    {
                        if (!pa.Observed) continue;
                        long beepAt = BellTimeFor(pa, 0);   // 窗口段=窗口前650ms，其余段=命中前700ms
                        if (beepAt == long.MinValue || beepAt < nowCast + 50) continue;   // 无锚点/已过/临头：不排
                        if (beepAt < earliest) { earliest = beepAt; first = pa; }
                    }
                    if (first != null) { first.BeepAt = earliest; scheduled = 1; }
                }
                else
                {
                    // 旧表迁移（无实测段）→ 旧行为：每段按动画时间排铃（广智兼容）
                    for (int i = 0; i < added.Count; i++)
                    {
                        long beepAt = nowCast + Math.Max(1, (int)Math.Round(added[i].WarnMs + added[i].HitLag) - LEAD_MS);
                        if (beepAt < nowCast + 50) continue;
                        added[i].BeepAt = beepAt;
                        scheduled++;
                        if (beepAt < earliest) earliest = beepAt;
                    }
                }
                A11yLog.Info($"[AttackAlert] 🔥起手 t={nowCast} {name} 技能={skillId} 距离={dist:F1}m{hpTxt} → 招式表 {segs.Count} 段（预警实测{segs.Count(x => x.N > 0)} 判定框实测{segs.Count(x => x.SweepN > 0)}）排铃{scheduled}个{(earliest < long.MaxValue ? $" 首铃+{earliest - nowCast}ms" : " 待锚点补排")}");
                return;
            }

            if (_timings.TryGetValue(idKey, out var e) && e.N >= 1)
            {
                // 有学习数据（≥1 样本即用）：命中前 LEAD_MS 响"躲"音
                long lead = Math.Max(0, (long)e.Ms - LEAD_MS);
                p.BeepAt = p.TCast + lead;
                p.Learned = true;
                if (lead <= 0) p.BeepAt = p.TCast + 1;   // 学习时长 ≤ 提前量：立即响（宁早勿晚）
            }
            else
            {
                // 无数据：按距离预估默认提前量（远程箭矢飞得慢 → 更长的默认）。
                // 若该招有预警事件，OnWarnBegin 会取消默认铃、改在预警时刻响（更准）。
                long defaultMs = dist > 12.0 ? 1900 : 1200;
                p.BeepAt = p.TCast + Math.Max(0, defaultMs - LEAD_MS);
                p.Learned = false;
            }

            _pending.Add(p);
            A11yLog.Info($"[AttackAlert] 🔥起手 t={Environment.TickCount} {name} 技能={skillId} 距离={dist:F1}m{hpTxt} → {(p.Learned ? $"命中前{LEAD_MS}ms 响躲铃（学习 {e.Ms:F0}ms）" : "默认提前响（预警可改期）")}");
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

            // 官方骨架（2026-08-25）：本事件给出动画内位置 → 提前排响该招后续该躲段
            ScheduleSkeletonFollowups(sub, skillHint, AnimNameOf(anim), notifyBeginTime, now);

            // 招式表段落配对（2026-08-25 重构）：按【动画时间身份】匹配本段挂起（NotifyBegin 聚类 ±120ms），
            // 只认同技能同起手（防跨招串段——旧"±400ms 时间近邻"实测会串到相邻段/上一招）。
            // 匹配成功后：记预警锚点 + 全场漂移校正（漂移 = 预警实测 − 起手 − 表内 WarnMs，
            // 幽魂实测可达 -1950ms），其余未响段按【绝对时间】补排；命中已过的段作废。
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
                    long drift = now - (byNotify.TCast + (long)Math.Round(byNotify.WarnMs));
                    if (Math.Abs(drift) <= 3000)
                    {
                        int resched = 0, cancelled = 0;
                        for (int i = _pending.Count - 1; i >= 0; i--)
                        {
                            var cand = _pending[i];
                            if (cand.Key != sub.Key || cand.Consumed || cand.BeginMs <= 0 || cand.BeepKind != 0) continue;
                            if (cand.Skill != skillHint || cand.TCast != castTick) continue;
                            long realHit = RealHitFor(cand, drift);   // 窗口段用窗口锚点，预警/判定框段用各自锚点（同一时间线漂移）
                            if (realHit == long.MinValue) continue;
                            if (realHit <= now - 100) { cand.BeepKind = 9; cancelled++; }        // 命中确定已发生：废铃
                            else
                            {
                                long bt = BellTimeFor(cand, drift);
                                if (bt == long.MinValue) continue;
                                if (bt <= now) { cand.BeepKind = 9; cancelled++; }   // 铃点已过：补响=废铃（实测铃→命中 16/31ms 纯噪音，2026-08-26 掐掉）
                                else { cand.BeepAt = bt; resched++; }
                            }
                        }
                        if (Math.Abs(drift) > 40 || cancelled > 0)
                            A11yLog.Info($"[AttackAlert] 📐分段校时 {sub.Name} 技能={skillHint} Anim={byNotify.BeginMs}ms 漂移={drift}ms（补排{resched} 作废{cancelled}）");
                    }
                    return;
                }
            }

            // 找该单位最近一条未消费、起手时间合理的挂起攻击
            PendingAttack? matched = null;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != sub.Key || cand.Consumed) continue;
                long age = now - cand.TCast;
                if (age < 250 || age > 8000) continue;   // 预警应落在起手后 0.25~8s（2026-08-23：长蓄力招放宽）
                matched = cand;
                break;
            }

            if (matched == null)
            {
                // 无未消费挂起 = 连招后续段 / 已消费攻击的预警。
                // 2026-08-23 去重定稿：同一怪 1.5s 内已响过铃（起手铃/补铃已覆盖本招）→ 红光晚铃不补第二声
                // （实测 214 声预警铃里 211 声是同一招的重复第二声，84 次命中前 <200ms 听到的正是它）；
                // 没响过铃的（没学过的招/首遇）保留预警铃兜底，保证不闷声打人。
                if (HasPendingFollowup(sub.Key)) { A11yLog.Info($"[AttackAlert] 🔕预警让位补铃 {sub.Name} t={now}（已排补铃，此段红光不响）"); return; }
                if (HasBellRecently(sub.Key)) { A11yLog.Info($"[AttackAlert] 🔕预警铃去重 {sub.Name} t={now}（同怪近1.5s已响过，此红光不补）"); return; }
                FireWarnDodge(sub.Key, sub.Actor, sub.Name, -1, -1);
                return;
            }

            if (matched.TWarn >= 0)
            {
                // 该攻击已有一段预警：后续段预警 → 有补铃挂起或近期已响过铃时让位静默
                if (HasPendingFollowup(sub.Key)) { A11yLog.Info($"[AttackAlert] 🔕预警让位补铃 {sub.Name} t={now}（连招后续段，已排补铃不响）"); return; }
                if (HasBellRecently(sub.Key)) { A11yLog.Info($"[AttackAlert] 🔕预警铃去重 {sub.Name} t={now}（连招后续段，近1.5s已响过不补）"); return; }
                FireWarnDodge(sub.Key, sub.Actor, sub.Name, matched.Skill, matched.TCast);
                return;
            }

            matched.TWarn = now;
            if (matched.Learned) return;       // 学习调度中：第一段由精准铃覆盖，后续段走上面的分支

            // 无数据攻击：默认铃还没响 → 取消默认、改在预警时刻响（更准）；
            // 默认铃已响过 → 本次攻击已有铃声，不再补
            if (matched.BeepKind == 0)
            {
                matched.BeepKind = 9;   // 作废默认铃
                FireWarnDodge(sub.Key, sub.Actor, sub.Name, matched.Skill, matched.TCast);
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
              .Append(" at=").Append(q.BeepAt - now)
              .Append(" kind=").Append(q.BeepKind)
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
    /// 3) 匹配招式表挂起段 → 纯判定框段做本场漂移校正（其余段按绝对时间补排/作废，同预警校时）；
    /// 4) 未收录的技能/新段 → 判定框时刻响兜底铃（未学习的默认铃还没响则改期到此，更准）。</summary>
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

            // 官方骨架（2026-08-25）：判定框开启事件给位置 → 排该招后续该躲段
            ScheduleSkeletonFollowups(sub, skillHint, AnimNameOf(anim), notifyBeginTime, now);

            // 招式表段落配对：按动画时间身份（NotifyBegin 聚类 ±120ms，同预警配对口径）匹配本段挂起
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
                    // 只对"纯判定框段"（无预警锚点）做校时：预警段由 OnWarnBegin 负责（更早），这里只确认
                    if (byAnim.WarnMs <= 0 && byAnim.SweepMs > 0)
                    {
                        long drift = now - (byAnim.TCast + (long)Math.Round(byAnim.SweepMs));
                        if (Math.Abs(drift) <= 3000)
                        {
                            int resched = 0, cancelled = 0;
                            for (int i = _pending.Count - 1; i >= 0; i--)
                            {
                                var cand = _pending[i];
                                if (cand.Key != sub.Key || cand.Consumed || cand.BeginMs <= 0 || cand.BeepKind != 0) continue;
                                if (cand.Skill != skillHint || cand.TCast != castTick) continue;
                                long realHit = RealHitFor(cand, drift);
                                if (realHit == long.MinValue) continue;
                                if (realHit <= now - 100) { cand.BeepKind = 9; cancelled++; }   // 命中确定已发生：废铃
                                else
                                {
                                    long bt = BellTimeFor(cand, drift);
                                    if (bt == long.MinValue) continue;
                                    if (bt <= now) { cand.BeepKind = 9; cancelled++; }   // 铃点已过：补响=废铃（实测铃→命中 16/31ms 纯噪音，2026-08-26 掐掉）
                                    else { cand.BeepAt = bt; resched++; }
                                }
                            }
                            if (Math.Abs(drift) > 40 || cancelled > 0)
                                A11yLog.Info($"[AttackAlert] 📐判定框校时 {sub.Name} 技能={skillHint} Anim={byAnim.BeginMs}ms 漂移={drift}ms（补排{resched} 作废{cancelled}）");
                        }
                    }
                    return;
                }
            }

            // 未收录的技能/新段：取消"判定框时刻"的零提前量兜底铃（2026-08-25 用户定调：
            // 判定框开启已离命中只剩 30~280ms，响了根本来不及按 = 纯噪音）。只响"该闪前一声"的准铃。
            // 这里仅负责：把未学习的默认铃作废（不按不可靠的起手瞎倒推），等该段积累锚点后由调度器提前响。
            PendingAttack? latest = null;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != sub.Key || cand.Consumed) continue;
                if (now - cand.TCast >= 0 && now - cand.TCast <= HIT_WINDOW_MS) { latest = cand; break; }
            }
            if (latest != null && !latest.Learned && latest.BeepKind == 0)
                latest.BeepKind = 9;   // 未学习默认铃作废 → 等锚点积累后再响（宁缺毋滥，不响错的）
            string ctx = latest != null
                ? $" 挂起sk={latest.Skill} kind={latest.BeepKind} cons={(latest.Consumed ? 1 : 0)}"
                : " 无挂起";
            A11yLog.Info($"[AttackAlert] 🔕判定框静默 {sub.Name} 技能={skillHint}（未配对/未学习段，兜底取消→此段不响，等锚点{ctx}）");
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
    /// 3) 匹配招式表挂起段 → 按窗口锚点做本场漂移校正（其余段按绝对时间补排/作废）；
    /// 4) 未收录段/技能 → 兜底响铃（同怪 500ms 内已响过/有铃将响则静默）。</summary>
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
            FireWindowNowCue(sub, attacker, notifyId, now);   // 窗口"按!"音（主铃已响过时补第二反应）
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
                    if (byAnim.PreciseMs > 0)
                    {
                        long drift = now - (byAnim.TCast + (long)Math.Round(byAnim.PreciseMs));
                        if (Math.Abs(drift) <= 3000)
                        {
                            int resched = 0, cancelled = 0;
                            for (int i = _pending.Count - 1; i >= 0; i--)
                            {
                                var cand = _pending[i];
                                if (cand.Key != key || cand.Consumed || cand.BeginMs <= 0 || cand.BeepKind != 0) continue;
                                if (cand.Skill != skillHint || cand.TCast != castTick) continue;
                                long realHit = RealHitFor(cand, drift);
                                if (realHit == long.MinValue) continue;
                                if (realHit <= now - 100) { cand.BeepKind = 9; cancelled++; }   // 窗口已过：废铃
                                else
                                {
                                    long bt = BellTimeFor(cand, drift);
                                    if (bt == long.MinValue) continue;
                                    if (bt <= now) { cand.BeepKind = 9; cancelled++; }   // 铃点已过：补响=废铃（实测铃→命中 16/31ms 纯噪音，2026-08-26 掐掉）
                                    else { cand.BeepAt = bt; resched++; }
                                }
                            }
                            if (Math.Abs(drift) > 40 || cancelled > 0)
                                A11yLog.Info($"[AttackAlert] 📐窗口校时 {sub.Name} 技能={skillHint} Anim={byAnim.BeginMs}ms 漂移={drift}ms（补排{resched} 作废{cancelled}）");
                        }
                    }
                    return;
                }
            }

            // 未收录段/技能：取消"精确闪避窗口"零提前量兜底铃（2026-08-25 用户定调：
            // 窗口事件 = "现在闪！"零提前量，响了来不及按 = 纯噪音）。已记住的段由调度器在窗口前
            // PRECISE_LEAD_MS 提前响；没记住的段安静，等记忆积累（宁缺毋滥，不响错的）。
            A11yLog.Info($"[AttackAlert] 🔕窗口静默 {sub.Name} 技能={skillHint}（未收录/未学习段，零提前兜底取消→此窗口不响，等锚点积累）");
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
                // 分段攻击不学"起手→命中"——打中哪段取决于玩家躲没躲过前面的段，学来无意义；
                // 改学该段"预警→命中"扫击延迟（按段 EMA，预警锚点配对）
                if (!isSegment) LearnTiming(attacker, p, now);
                else if (p.TWarn >= 0) LearnHitLag(attacker, p, now);
                else LearnSweepHitLag(attacker, p, now);
                p.Consumed = true;
                // 已被打中 → 未响的铃作废（响铃无意义）；其余段落的铃保留（每段各响各的）
                if (p.BeepKind == 0) p.BeepKind = 9;
                // 学过"这招有后续段" → 按最近样本最短的段间隔，在下一段命中前 LEAD_MS 补"继续躲"铃
                // （2026-08-23：段间隔时快时慢（如 101104 的 937/1503ms 双节奏），平均值两头都错；
                // 改为按最短补铃——快节奏正好提前 700ms，慢节奏铃早一点，宁可早不可晚）
                // （2026-08-25：有招式表的分段攻击不需要补铃——每段已有自己的铃）
                var skillKey = TimingKeyOf(attacker, p.Skill);
                bool scheduled = false;
                float minGap = 0;
                if (!isSegment && _skillGap.TryGetValue(skillKey, out var gapInfo) && gapInfo.Recent.Count > 0)
                {
                    minGap = gapInfo.Recent.Min();
                    long delay = (long)Math.Max(FOLLOWUP_MIN_DELAY_MS, minGap - LEAD_MS);
                    ScheduleFollowupBell(key, p.Actor, p.Name, p.TCast, now + delay);
                    scheduled = true;
                }
                _lastHitSkill[key] = skillKey;
                A11yLog.Info($"[AttackAlert] 💥命中 t={now} {p.Name} 技能={p.Skill}{(isSegment ? $" 段Anim={p.BeginMs}ms" : "")} 伤害={dmg} 起手→命中={now - p.TCast}ms{(p.TWarn >= 0 ? $" 预警→命中={now - p.TWarn}ms" : "")}{(p.TSweep >= 0 ? $" 判定框→命中={now - p.TSweep}ms" : "")}{(p.TPrecise >= 0 ? $" 窗口→命中={now - p.TPrecise}ms" : "")}{(scheduled ? $" 已按最短段间隔{minGap:F0}ms补继续躲铃" : "")}");
            }
            else
            {
                // 无挂起命中：若紧跟上次命中（2.5s 内）→ 上一招有后续段，学下段间隔
                if (hadRecentHit && _lastHitSkill.TryGetValue(key, out var prevSkill) && !string.IsNullOrEmpty(prevSkill))
                {
                    long gap = now - lastHit;
                    if (!_skillGap.TryGetValue(prevSkill, out var g)) { g = new GapInfo(); _skillGap[prevSkill] = g; }
                    g.Ema = g.Recent.Count == 0 ? gap : g.Ema * 0.6f + gap * 0.4f;   // EMA α=0.4
                    g.Recent.Enqueue(gap);
                    if (g.Recent.Count > GapInfo.KEEP) g.Recent.Dequeue();
                    A11yLog.Info($"[AttackAlert] 🧬学习后续段: {EnemyTracker.ResolveEnemyName(attacker)} 技能={prevSkill} 段间隔={gap}ms（均值{g.Ema:F0}ms，最近最短{g.Recent.Min():F0}ms，按最短提前{LEAD_MS}ms补铃）");
                }
                A11yLog.Info($"[AttackAlert] 💥命中(无挂起) t={now} {EnemyTracker.ResolveEnemyName(attacker)} 伤害={dmg} 连招延续={isComboContinuation}");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 命中处理异常: {ex.Message}");
        }
    }

    // ════════════════ 响铃调度 ════════════════

    static void StartScheduler()
    {
        if (_schedTimer != null) return;
        _schedTimer = new Timer(_ =>
        {
            try { FThreading.RunOnGameThread(Tick); }
            catch { }
        }, null, 50, 50);
    }

    /// <summary>50ms 周期（游戏线程）：过期清理 + 到点响铃 + 补铃计划（350ms 响铃闸在响铃函数内统一挡）。</summary>
    static void Tick()
    {
        try
        {
            if (!GameState.IsInGame)
            {
                _pending.Clear();      // 离开游戏：挂起全部作废
                _lastHitTick.Clear();
                _followups.Clear();
                _skeletonBells.Clear();
                _lastNowCue.Clear();
                _waveCued.Clear();
                _lastWaveTick.Clear();
                return;
            }

            var now = Environment.TickCount;

            // 过期清理
            for (int i = _pending.Count - 1; i >= 0; i--)
                if (now - _pending[i].TCast > PENDING_TTL_MS) _pending.RemoveAt(i);

            if (!Enabled) return;

            // 到点响铃（350ms 闸在 FireBeep 内统一挡）
            for (int i = 0; i < _pending.Count; i++)
            {
                var p = _pending[i];
                if (p.BeepKind != 0 || p.BeepAt < 0 || now < p.BeepAt) continue;
                // 太早刹车（2026-08-25 幽魂数据）：若这个铃距它"预测命中"还超过 MAX_ACTIONABLE_LEAD_MS，
                // 说明是电信/电波段靠陈旧锚点排的太早铃（实测早 1.0~3.4s），按"按完翻滚就盖不住"。
                // → 不响，把时刻推到命中前 ~0.9s 再响；命中已近的（≤0.9s）正常响。
                long contact = PredictContact(p);
                if (contact != long.MinValue && now < contact - MAX_ACTIONABLE_LEAD_MS)
                {
                    p.BeepAt = Math.Max(now + 50, contact - MAX_ACTIONABLE_LEAD_MS);
                    continue;
                }
                FireBeep(p);
                break;   // 一轮最多响一声
            }

            // 补铃计划（"继续躲"铃）：到点且攻击者仍锁定玩家才响
            for (int i = _followups.Count - 1; i >= 0; i--)
            {
                var f = _followups[i];
                if (now < f.FireAt) continue;
                _followups.RemoveAt(i);
                FireFollowup(f);
            }

            // 官方骨架铃：到点响（350ms/同怪900ms/每招上限 闸在 FireSkeletonBell 内统一挡）。
            // 2026-08-26 动画钟：优先按敌人当前 montage 实际播放位置触发（位置≥目标−600ms 即响，
            // 免疫中途变速的墙钟漂移——战测铃→判定框曾漂到 984/1422/2141ms）；墙钟 FireAt 仅作
            // "读不到动画"时的兜底。当前 montage 已换成别的 → 本铃所属攻击已结束，撤铃。
            if (_skeletonBells.Count > 0)
            {
                var groups = new Dictionary<long, List<SkeletonBell>>();
                for (int i = 0; i < _skeletonBells.Count; i++)
                {
                    var b = _skeletonBells[i];
                    if (!groups.TryGetValue(b.Key, out var gl)) { gl = new List<SkeletonBell>(); groups[b.Key] = gl; }
                    gl.Add(b);
                }
                foreach (var kv in groups)
                {
                    var (animName, pos, ok) = CurrentMontageOf(kv.Value[0].Actor);
                    if (ok && animName.Length > 0)
                    {
                        // 动画钟可用：本组一律按播放位置判定（不走墙钟）
                        for (int i = _skeletonBells.Count - 1; i >= 0; i--)
                        {
                            var b = _skeletonBells[i];
                            if (b.Key != kv.Key) continue;
                            bool sameAnim = b.CastKey.Length > 0 &&
                                b.CastKey.StartsWith(animName + "#", StringComparison.OrdinalIgnoreCase);
                            if (!sameAnim)
                            {
                                // 动画已换：连招被打断/分支段不会落地 → 连续 3 次才撤（防瞬时换动画误撤）
                                if (++b.MismatchTicks >= 3)
                                {
                                    _skeletonBells.RemoveAt(i);
                                    A11yLog.Debug($"[AttackAlert] ⏱撤骨架铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（动画已切换）");
                                }
                                continue;
                            }
                            b.MismatchTicks = 0;
                            if (pos >= b.Pos - b.LeadMs / 1000f)
                            {
                                _skeletonBells.RemoveAt(i);
                                if (FireSkeletonBell(b)) RecordSkeletonFired(b, now);   // 真响了的铃才进对账
                            }
                        }
                        continue;
                    }
                    if (ok)
                    {
                        // 读到了但当前无 montage 播放：攻击动画已结束 → 未响铃全部撤（同样 3 次防抖）
                        for (int i = _skeletonBells.Count - 1; i >= 0; i--)
                        {
                            var b = _skeletonBells[i];
                            if (b.Key != kv.Key) continue;
                            if (++b.MismatchTicks >= 3)
                            {
                                _skeletonBells.RemoveAt(i);
                                A11yLog.Debug($"[AttackAlert] ⏱撤骨架铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s（动画已结束）");
                            }
                        }
                        continue;
                    }
                    // 动画钟读不到：墙钟兜底（宁早勿静，旧行为）
                    for (int i = _skeletonBells.Count - 1; i >= 0; i--)
                    {
                        var b = _skeletonBells[i];
                        if (b.Key != kv.Key || now < b.FireAt) continue;
                        _skeletonBells.RemoveAt(i);
                        if (FireSkeletonBell(b)) RecordSkeletonFired(b, now);
                    }
                }
            }

            // 波提醒（2026-08-26）：动画钟轮询——敌人当前 montage 播到表内波生成时刻 → 响低沉"波"音。
            // 覆盖有未消费挂起的单位（含骨架铃覆盖不到的密集段/纯波招）。
            if (_waves.Count > 0)
            {
                var pollKeys = new HashSet<long>();
                for (int i = 0; i < _skeletonBells.Count; i++) pollKeys.Add(_skeletonBells[i].Key);
                for (int i = 0; i < _pending.Count; i++)
                    if (!_pending[i].Consumed && now - _pending[i].TCast <= HIT_WINDOW_MS) pollKeys.Add(_pending[i].Key);
                foreach (var key in pollKeys)
                {
                    if (!_unitSubs.TryGetValue(key, out var sub)) continue;
                    var (wAnim, wPos, wOk) = CurrentMontageOf(sub.Actor);
                    if (!wOk || wAnim.Length == 0 || !_waves.TryGetValue(wAnim, out var waveTimes)) continue;
                    long castTick = 0; int skill = -1;
                    for (int i = _pending.Count - 1; i >= 0; i--)
                    {
                        var c = _pending[i];
                        if (c.Key != key || c.Consumed) continue;
                        if (now - c.TCast >= 0 && now - c.TCast <= HIT_WINDOW_MS) { castTick = c.TCast; skill = c.Skill; break; }
                    }
                    if (castTick <= 0) continue;   // 无起手挂起不响波
                    foreach (var w in waveTimes)
                    {
                        if (wPos < w) continue;
                        string wk = wAnim + "#" + castTick + "#" + w.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
                        if (!_waveCued.Add(wk)) continue;
                        if (_waveCued.Count > MAX_WAVE_CUED) _waveCued.Clear();
                        FireWaveCue(sub, skill, w, now);
                    }
                }
            }

            // 对账清理：已响骨架铃超窗仍无判定框落地 → 提示（连招打断/分支段未出招都可能，仅观察）
            PurgeUnmatchedSkeletonFired(now);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 调度异常: {ex.Message}");
        }
    }

    /// <summary>命中后补的"继续躲"铃（有后续段的招；守卫与普通铃一致）。</summary>
    static void FireFollowup(FollowupBell f)
    {
        try
        {
            if (!Enabled) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (f.Actor == null || f.Actor.IsDestroyed) return;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(f.Actor);
            if (target != null && !ReferenceEquals(target, player)) return;   // 目标换人 → 不响
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;
            if (HasBellWithin(f.Key, f.Cast, MIN_UNIT_BELL_GAP_MS))
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {f.Name}（继续躲铃，同怪{MIN_UNIT_BELL_GAP_MS}ms闸）");
                return;
            }
            if (!PassBellGate())
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {f.Name}（继续躲铃，350ms闸）");
                return;
            }
            var ap = f.Actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(f.Actor);
            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);
            _lastBellPerUnit[f.Key] = (f.Cast, Environment.TickCount);
            A11yLog.Info($"[AttackAlert] 🔊继续躲铃 {f.Name} 距离={dist:F1}m（连招后续段）");
        }
        catch { }
    }

    /// <summary>登记补铃计划：攻击者新一轮起手时清掉旧的（防旧计划串场）。</summary>
    static void ScheduleFollowupBell(long key, AActor? actor, string name, long castTick, long fireAt)
    {
        if (actor == null || actor.IsDestroyed) return;
        // 同攻击者已有未到点的补铃 → 不重复登记
        foreach (var f in _followups)
            if (f.Key == key && f.FireAt > Environment.TickCount) return;
        if (_followups.Count >= MAX_FOLLOWUPS) _followups.RemoveAt(0);
        _followups.Add(new FollowupBell { Key = key, Actor = actor, Name = name, Cast = castTick, FireAt = fireAt });
    }

    /// <summary>官方骨架对齐排铃（2026-08-25）：红光/判定框事件给出"动画内位置"后，
    /// 用 pak 骨架表（按动画名索引）把该招后续"该躲段"全部按命中前 SKELETON_LEAD_MS 提前排响——
    /// 专治"连招第3+段没声"。
    /// 2026-08-26 改"每次事件再锚定"：同一 (动画#起手) 的未响铃全部撤下、按新锚点重排，
    /// 修正中途变速（BANS_GSSetAMSpeedRate/BANS_GSCalcAMScale 实测存在于幽魂通知表）造成的墙钟漂移；
    /// 每次起手最多排 MAX_SKELETON_BELLS_PER_CAST 个（超长招 30_1 一条 96 个判定点，不排满）。</summary>
    static void ScheduleSkeletonFollowups(UnitSub sub, int skill, string? animName, float myPos, long now)
    {
        try
        {
            if (skill <= 0 || myPos <= 0.05f || string.IsNullOrEmpty(animName)) return;
            if (_skeletons.Count == 0 && _warnings.Count == 0) return;
            bool warnFallback = false;
            if (!_skeletons.TryGetValue(animName!, out var variants) || variants.Count == 0)
            {
                // 无判定框数据 → 官方预警时刻兜底（黑风大王等攻击动画不带 BANS_GSSweepCheck，2026-08-26）
                if (!_warnings.TryGetValue(animName!, out var wVariants) || wVariants.Count == 0) return;
                variants = wVariants;
                warnFallback = true;
            }
            var positions = variants[0];   // 按动画名索引：一个动画一条时间线（已 250ms 合并）
            int leadMs = warnFallback ? WARN_LEAD_MS : SKELETON_LEAD_MS;
            long castTick = 0;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != sub.Key || cand.Consumed) continue;
                if (now - cand.TCast >= 0 && now - cand.TCast <= HIT_WINDOW_MS) { castTick = cand.TCast; break; }
            }
            string castKey = castTick > 0 ? animName + "#" + castTick : animName + "#b" + (now / 4000);

            // 再锚定：撤下该 (动画#起手) 全部未响铃（新锚点重排，漂移计入日志供对账）
            int replaced = 0, dropped = 0;
            long maxDrift = 0;
            for (int i = _skeletonBells.Count - 1; i >= 0; i--)
            {
                var b = _skeletonBells[i];
                if (b.Key != sub.Key || b.CastKey != castKey) continue;
                long newAt = now + (long)((b.Pos - myPos) * 1000.0) - b.LeadMs;
                _skeletonBells.RemoveAt(i);
                if (newAt - now < 250) { dropped++; continue; }   // 段已被锚点越过：撤排不重排
                long drift = Math.Abs(newAt - b.FireAt);
                if (drift > maxDrift) maxDrift = drift;
                replaced++;
            }

            int fired = 0;
            foreach (var p in positions)
            {
                double dtMs = (p - myPos) * 1000.0;
                if (dtMs < 300) continue;                       // 本段/太近 → 现有机制负责
                long wall = now + (long)dtMs - leadMs;
                if (wall - now < 250) continue;                 // 来不及 → 宁缺
                _skeletonBells.Add(new SkeletonBell { Key = sub.Key, Actor = sub.Actor, Name = sub.Name, Skill = skill, Cast = castTick, CastKey = castKey, Pos = p, FireAt = wall, LeadMs = leadMs });
                fired++;
                if (fired >= MAX_SKELETON_BELLS_PER_CAST) break;
            }
            if (fired > 0)
                A11yLog.Info($"[AttackAlert] {(warnFallback ? "🚨预警兜底排铃" : "🗂骨架排铃")} {sub.Name} 技能={skill} 动画={animName} 锚={myPos:F2}s → 后续{fired}段（提前{leadMs}ms）");
            else if (replaced > 0 || dropped > 0)
                A11yLog.Info($"[AttackAlert] 📐骨架再锚 {sub.Name} 技能={skill} 动画={animName} 锚={myPos:F2}s → 重排{replaced}段 撤排{dropped}段{(maxDrift > 40 ? $" 最大漂移±{maxDrift}ms（变速校正）" : "")}");
        }
        catch { }
    }

    /// <summary>事件动画名（安全取，失败返回空串）。</summary>
    static string AnimNameOf(UAnimSequenceBase? anim)
    {
        if (anim == null) return "";
        try { return anim.GetName(); } catch { return ""; }
    }

    /// <summary>动画钟（2026-08-26）：读敌人当前正在播放的 montage 名字 + 播放位置（秒）。
    /// 返回 (名字, 位置, ok)；ok=false = 反射读取失败（墙钟兜底），名字空 = 当前无 montage。</summary>
    static (string Name, float Pos, bool Ok) CurrentMontageOf(AActor? actor)
    {
        try
        {
            if (actor == null || actor.IsDestroyed) return ("", 0, true);
            var mesh = actor.GetComponentByClass<USkeletalMeshComponent>();
            if (mesh == null) return ("", 0, false);
            var anim = mesh.GetAnimInstance();
            if (anim == null) return ("", 0, false);
            var montage = anim.GetCurrentActiveMontage();
            if (montage == null) return ("", 0, true);
            string name;
            try { name = montage.GetName(); } catch { name = ""; }
            if (name.Length == 0) return ("", 0, false);
            float pos = anim.Montage_GetPosition(montage);
            return (name, pos, true);
        }
        catch { return ("", 0, false); }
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
            if (HasBellWithin(b.Key, b.Cast, MIN_UNIT_BELL_GAP_MS))
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {b.Name} 技能={b.Skill}（骨架铃，同怪{MIN_UNIT_BELL_GAP_MS}ms闸）");
                return false;
            }
            if (!PassBellGate())
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {b.Name} 技能={b.Skill}（骨架铃，350ms闸）");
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
            _lastBellPerUnit[b.Key] = (b.Cast, Environment.TickCount);
            A11yLog.Info($"[AttackAlert] 🔊骨架铃 {b.Name} 技能={b.Skill} 位置={b.Pos:F2}s 距离={dist:F1}m（官方骨架）");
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

    /// <summary>响一个挂起攻击的铃（游戏线程）。</summary>
    static void FireBeep(PendingAttack p)
    {
        // 统一响"躲"音（2026-08-22 用户定稿：低沉的"注意"音无意义，全部用明亮音色）
        p.BeepKind = 2;
        try
        {
            // 守卫：攻击者活着、仍锁定玩家、无输入型 UI
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (p.Actor == null || p.Actor.IsDestroyed) return;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(p.Actor);
            if (target != null && !ReferenceEquals(target, player)) return;   // 目标换人 → 不响
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;
            if (HasBellWithin(p.Key, p.TCast, MIN_UNIT_BELL_GAP_MS))
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {p.Name} 技能={p.Skill}{(p.BeginMs > 0 ? $" 段Anim={p.BeginMs}ms" : "")}（同怪{MIN_UNIT_BELL_GAP_MS}ms闸）");
                return;   // 同招密集连招合并，防叮叮叮（认招不认怪，2026-08-26）
            }
            if (!PassBellGate())
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {p.Name} 技能={p.Skill}{(p.BeginMs > 0 ? $" 段Anim={p.BeginMs}ms" : "")}（350ms闸）");
                return;   // 350ms 内已响过 → 吞掉
            }
            // 每招响铃上限放最后：被闸吞掉的铃不烧预算（2026-08-26 战测：吞铃烧预算导致连招后续段全静默）
            if (!PassCastBellCap(p.Key, p.TCast))
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {p.Name} 技能={p.Skill}{(p.BeginMs > 0 ? $" 段Anim={p.BeginMs}ms" : "")}（本招已达{MAX_BELLS_PER_CAST}声上限）");
                return;   // 一次起手最多 3 声，防幽魂式密集连招连环铃
            }

            var ap = p.Actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(p.Actor);

            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);   // HRTF 未就绪 → TTS 兜底

            _lastBellPerUnit[p.Key] = (p.TCast, Environment.TickCount);   // 记每单位响铃时刻（同招段间距闸用）
            A11yLog.Info($"[AttackAlert] 🔊躲铃 {p.Name} 技能={p.Skill}{(p.BeginMs > 0 ? $" 段Anim={p.BeginMs}ms" : "")} 距离={dist:F1}m 学习={(p.Learned ? "是" : "否")}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 响铃异常: {ex.Message}");
        }
    }

    /// <summary>锚点时刻的"躲"音（无数据攻击取消默认铃改期 / 判定框开启 / 精确闪避窗口 / 连招各段兜底）。
    /// castTick ≤ 0 = 无起手兜底铃（不参与同招闸）。</summary>
    static void FireWarnDodge(long key, AActor? actor, string name, int skill, long castTick, string why = "预警时刻")
    {
        try
        {
            if (!Enabled) return;
            if (actor == null || actor.IsDestroyed) return;
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;
            if (HasBellWithin(key, castTick, MIN_UNIT_BELL_GAP_MS))
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {name} 技能={skill}（{why}铃，同怪{MIN_UNIT_BELL_GAP_MS}ms闸）");
                return;
            }
            if (!PassBellGate())
            {
                A11yLog.Info($"[AttackAlert] 🔇吞铃 {name} 技能={skill}（{why}铃，350ms闸）");
                return;
            }
            var ap = actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(actor);
            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);
            _lastBellPerUnit[key] = (castTick, Environment.TickCount);
            A11yLog.Info($"[AttackAlert] 🔊躲铃 {name} 技能={skill} 距离={dist:F1}m（{why}）");
        }
        catch { }
    }

    /// <summary>精确闪避窗口"按!"音（2026-08-26 用户提议"同步判定窗口"的落地版）：
    /// 主铃（躲/骨架）近期响过、玩家有准备时，在窗口时刻补一声极短"哒"——主铃被变速骗早时，
    /// 玩家滚早了没挨打正悬着心，这声"哒"给第二反应机会。无主铃的窗口不响（16~266ms 来不及，纯惊吓）。</summary>
    static void FireWindowNowCue(UnitSub sub, AActor attacker, int notifyId, long now)
    {
        try
        {
            if (!Enabled) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(attacker);
            if (target != null && !ReferenceEquals(target, player)) return;   // 不是冲玩家 → 不响
            if (!_lastBellPerUnit.TryGetValue(sub.Key, out var lb) ||
                now - lb.Tick > NOW_CUE_AFTER_BELL_WINDOW_MS) return;         // 近期无主铃 → 不补
            if (_lastNowCue.TryGetValue(sub.Key, out var prev))
            {
                if (prev.Notify == notifyId && now - prev.Tick < NOW_CUE_SAME_NOTIFY_MS) return;   // 同段窗口重复广播
                if (now - prev.Tick < NOW_CUE_MIN_GAP_MS) return;                                  // 同怪太密
            }
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;
            if (!PassBellGate()) return;
            var ap = attacker.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(attacker);
            if (SpatialBeep.IsReady) SpatialBeep.PlayNow(az, dist);
            else A11yTolk.Speak("按", interrupt: true);
            _lastNowCue[sub.Key] = (notifyId, now);
            A11yLog.Info($"[AttackAlert] 🔔按铃 {sub.Name} 距离={dist:F1}m（精确闪避窗口第二反应）");
        }
        catch { }
    }

    /// <summary>波提醒响铃（2026-08-26）：低沉"波"音 + 日志。守卫：目标锁定玩家、同怪波音 600ms 间隔、全局 350ms 闸。
    /// 波飞得慢（实测 ~2.9s），波生成即响，玩家有时间移动/再滚。</summary>
    static void FireWaveCue(UnitSub sub, int skill, float wavePos, long now)
    {
        try
        {
            if (sub.Actor == null || sub.Actor.IsDestroyed) return;
            if (!Enabled) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(sub.Actor);
            if (target != null && !ReferenceEquals(target, player)) return;   // 不是冲玩家 → 不响
            if (_lastWaveTick.TryGetValue(sub.Key, out var lt) && now - lt < WAVE_CUE_MIN_GAP_MS) return;
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;
            if (!PassBellGate()) return;
            var ap = sub.Actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(sub.Actor);
            if (SpatialBeep.IsReady) SpatialBeep.PlayWave(az, dist);
            else A11yTolk.Speak("波", interrupt: true);
            _lastWaveTick[sub.Key] = now;
            A11yLog.Info($"[AttackAlert] 🌊波 {sub.Name} 技能={skill} 位置={wavePos:F2}s 距离={dist:F1}m（弹波生成）");
        }
        catch { }
    }

    /// <summary>同一怪最近 WARN_SUPPRESS_AFTER_BELL_MS 内响过铃 → true（红光晚铃去重）。</summary>
    static bool HasBellRecently(long key)
    {
        return _lastBellPerUnit.TryGetValue(key, out var e) &&
               Environment.TickCount - e.Tick < WARN_SUPPRESS_AFTER_BELL_MS;
    }

    /// <summary>同一次起手（cast 相同）最近 ms 毫秒内响过铃 → true（连招段间距闸）。
    /// 2026-08-26 认招不认怪：换新招（cast 不同/未知）不压新招的铃——350ms 全局闸仍防叠音。</summary>
    static bool HasBellWithin(long key, long castTick, int ms)
    {
        if (castTick <= 0) return false;   // 无起手的兜底铃不参与同招闸
        return _lastBellPerUnit.TryGetValue(key, out var e) &&
               e.Cast == castTick &&
               Environment.TickCount - e.Tick < ms;
    }

    /// <summary>该攻击者是否有未到点的"继续躲"补铃（有则连招段预警让位静默）。</summary>
    static bool HasPendingFollowup(long key)
    {
        var now = Environment.TickCount;
        foreach (var f in _followups)
            if (f.Key == key && f.FireAt > now) return true;
        return false;
    }

    /// <summary>全局响铃闸：350ms 内只放一声，返回 false = 本次被吞。</summary>
    static bool PassBellGate()
    {
        var now = Environment.TickCount;
        if (now - _lastBellMs < BELL_GATE_MS) return false;
        _lastBellMs = now;
        return true;
    }

    // ════════════════ 学习库 ════════════════

    static string TimingsPath =>
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "attack-timings.json");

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
            A11yLog.Info($"[AttackAlert] 📐段延迟学习 {key} 段{seg.AnimBegin}ms 预警→命中={lag:F0}ms（EMA {seg.HitLag:F0}ms）");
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
    /// 学习"起手→窗口"实测时长 PreciseMs（取最小值）。窗口位置在动画里固定 → 见过一次即可在窗口前
    /// PRECISE_LEAD_MS 响铃，真正实现"按完美闪避判定提前提醒"（考虑用户反应速度）。离群 -1500ms 拒收。</summary>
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
            A11yLog.Info($"[AttackAlert] 📐判定框延迟学习 {key} 段{seg.AnimBegin}ms 判定框→命中={lag:F0}ms（EMA {seg.SweepHitLag:F0}ms）");
            SaveSegmentsSoon();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 判定框延迟学习异常: {ex.Message}");
        }
    }

    /// <summary>挂起段的调度锚点：预警段 = (WarnMs, HitLag)；纯判定框段 = (SweepMs, SweepHitLag/默认300)。
    /// 精确闪避窗口段不在此列（由 RealHitFor/BellTimeFor 单独处理：铃在窗口前 PRECISE_LEAD_MS 响）。
    /// 两种锚点在同一时间线上（同一漂移），校时/补排/命中配对共用。</summary>
    static (float Anchor, float Lag) AnchorOf(PendingAttack p)
    {
        if (p.WarnMs > 0) return (p.WarnMs, p.HitLag);
        if (p.SweepMs > 0) return (p.SweepMs, p.SweepHitLag > 0 ? p.SweepHitLag : DEFAULT_SWEEP_HIT_LAG_MS);
        return (0, 0);
    }

    /// <summary>该段的"动作时刻"（用于命中配对/作废判定）：窗口段 = 窗口本身；其余 = 命中时刻。
    /// drift = 本场时间线漂移（0 = 按表内先验）。无锚点返回 long.MinValue。</summary>
    static long RealHitFor(PendingAttack p, long drift)
    {
        if (p.PreciseMs > 0) return p.TCast + (long)Math.Round(p.PreciseMs) + drift;
        var (anchor, lag) = AnchorOf(p);
        if (anchor <= 0) return long.MinValue;
        return p.TCast + (long)Math.Round(anchor) + drift + (long)Math.Round(lag);
    }

    /// <summary>该段的响铃时刻：窗口段 = 窗口前 PRECISE_LEAD_MS（按用户反应速度留量）；
    /// 其余段 = 命中前 LEAD_MS。无锚点返回 long.MinValue。</summary>
    static long BellTimeFor(PendingAttack p, long drift)
    {
        if (p.PreciseMs > 0) return p.TCast + (long)Math.Round(p.PreciseMs) + drift - PRECISE_LEAD_MS;
        var (anchor, lag) = AnchorOf(p);
        if (anchor <= 0) return long.MinValue;
        return p.TCast + (long)Math.Round(anchor) + drift + (long)Math.Round(lag) - LEAD_MS;
    }

    /// <summary>该段"预测命中时刻"（响铃"太早刹车"用）：优先用本场已确认的锚点，否则按表内先验 + 落点滞后估计。
    /// 无任何锚点返回 long.MinValue（不刹车）。</summary>
    static long PredictContact(PendingAttack p)
    {
        if (p.TPrecise >= 0) return p.TPrecise + PRECISE_HIT_LAG_MS;
        if (p.TSweep >= 0) return p.TSweep + (long)Math.Round(p.SweepHitLag > 0 ? p.SweepHitLag : DEFAULT_SWEEP_HIT_LAG_MS);
        if (p.TWarn >= 0) return p.TWarn + (long)Math.Round(p.HitLag);
        if (p.PreciseMs > 0) return p.TCast + (long)Math.Round(p.PreciseMs) + PRECISE_HIT_LAG_MS;
        var (anchor, lag) = AnchorOf(p);
        if (anchor <= 0) return long.MinValue;
        return p.TCast + (long)Math.Round(anchor) + (long)Math.Round(lag);
    }

    /// <summary>每招响铃计数闸：同一攻击者同一次起手最多 MAX_BELLS_PER_CAST 声（返回 false = 吞）。
    /// 2026-08-25 用户反馈"叮叮叮太吵"：幽魂 8 段连招此前每段都排铃，改为每招最多 2 声。
    /// 2026-08-26：只算真响——调用点移到同怪闸/全局闸之后，被闸吞掉的铃不再烧预算。</summary>
    static bool PassCastBellCap(long key, long castTick)
    {
        if (_bellsPerCast.TryGetValue(key, out var e) && e.Cast == castTick)
        {
            if (e.Count >= MAX_BELLS_PER_CAST) return false;
            _bellsPerCast[key] = (castTick, e.Count + 1);
            return true;
        }
        _bellsPerCast[key] = (castTick, 1);
        return true;
    }

    /// <summary>骨架铃独立响铃计数闸（2026-08-26 战测）：同一攻击者同一次起手最多 MAX_SKELETON_RING_PER_CAST 声，
    /// 与普通铃分账——普通铃 3 声预算被第一段占掉后，连招后续段的骨架铃仍能响（Fast_32 五段连招实测）。</summary>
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

    /// <summary>弹波时刻表加载（2026-08-26）：attack-waves.bundled.json，
    /// JSONL {"k":"动画名","v":"2.072:3.467:..."}，v=波生成时刻(动画秒，60ms 合并成对波)。</summary>
    static void EnsureWavesLoaded()
    {
        try
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "attack-waves.bundled.json");
            if (!File.Exists(path)) { A11yLog.Info("[AttackAlert] 🌊 弹波表: 无文件（跳过）"); return; }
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
                // 同名多行(补丁重复挂载)取最全一条
                if (!_waves.TryGetValue(k!, out var existing) || existing.Count < lst.Count)
                    _waves[k!] = lst;
            }
            if (_waves.Count > 0)
                A11yLog.Info($"[AttackAlert] 🌊 弹波表: {_waves.Count} 条已载入");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 弹波表加载失败: {ex.Message}");
        }
    }

    /// <summary>预警时刻表加载（2026-08-26）：attack-warnings.bundled.json，
    /// JSONL {"k":"动画名","v":"t1:t2:..."}，v=官方红圈预警时刻(动画秒，250ms 合并)。</summary>
    static void EnsureWarningsLoaded()
    {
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
    /// <summary>学习数据版本校验（2026-08-26）：首行须为 {"meta":"dataver=N"} 且 N==DATA_VERSION。
    /// 无版本头 = DATA_VERSION 引入前的旧数据 → 视为不符。文件不存在视为通过（无旧数据）。</summary>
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
            return int.TryParse(first.Substring(i, j - i), out var v) && v == DATA_VERSION;
        }
        catch { return false; }
    }

    static void LoadSegmentsFile(string path, bool overwrite)
    {
        if (!File.Exists(path)) return;
        if (!DataVersionOk(path))
        {
            A11yLog.Info($"[AttackAlert] 📐 招式表版本不符（dataver≠{DATA_VERSION}）→ 旧数据忽略，干净起步");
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

    static void SaveSegmentsNow()
    {
        if (!_segmentsDirty) return;
        try
        {
            // 2026-08-25：直接写内置文件（mod 目录里的 attack-movesets.bundled.json）——
            // 学完立即固化为内置数据，热加载/重装/换机都不丢；仓库同步只需把这个文件提交上去。
            // v5 九元组 AnimBegin:WarnMs:HitLag:N:SweepMs:SweepN:SweepHitLag:PreciseMs:PreciseN
            // （2026-08-25 加判定框锚点三字段 + 精确闪避窗口锚点两字段）。
            var sb = new System.Text.StringBuilder();
            sb.Append(DATA_HEADER_PREFIX).Append(DATA_VERSION).AppendLine("\"}");   // 版本头（2026-08-26 防旧数据残留）
            foreach (var kv in _segments)
            {
                sb.Append("{\"k\":\"").Append(kv.Key)
                  .Append("\",\"s\":\"").Append(string.Join(",", kv.Value.Select(x =>
                      x.AnimBegin + ":" + (int)Math.Round(x.WarnMs) + ":" + (int)Math.Round(x.HitLag) + ":" + x.N +
                      ":" + (int)Math.Round(x.SweepMs) + ":" + x.SweepN + ":" + (int)Math.Round(x.SweepHitLag) +
                      ":" + (int)Math.Round(x.PreciseMs) + ":" + x.PreciseN)))
                  .AppendLine("\"}");
            }
            File.WriteAllText(BundledSegmentsPath, sb.ToString(), System.Text.Encoding.UTF8);
            _segmentsDirty = false;
            _lastSaveMs = Environment.TickCount;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 招式表保存失败: {ex.Message}");
        }
    }

    static void SaveSegmentsSoon()
    {
        if (Environment.TickCount - _lastSaveMs < SAVE_DEBOUNCE_MS) return;
        SaveSegmentsNow();
    }

    static void EnsureTimingsLoaded()
    {
        if (_timingsLoaded) return;
        _timingsLoaded = true;   // 只尝试一次；失败下次热重载再试（与 AreasData 同口径）
        try
        {
            var path = TimingsPath;
            if (!File.Exists(path)) return;
            if (!DataVersionOk(path))
            {
                A11yLog.Info($"[AttackAlert] 📚 学习库版本不符（dataver≠{DATA_VERSION}）→ 旧数据忽略，干净起步");
                return;
            }
            // JSONL：{"k":"resId_skillId","n":3,"ms":975}
            foreach (var line in File.ReadAllLines(path, System.Text.Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("{")) continue;
                string? k = ExtractStr(line, "\"k\":");
                if (string.IsNullOrEmpty(k)) continue;
                int n = ExtractInt(line, "\"n\":");
                float ms = ExtractFloat(line, "\"ms\":");
                if (n > 0 && ms > 0)
                    _timings[k] = new TimingEntry { N = n, Ms = ms };
            }
            if (_timings.Count > 0)
                A11yLog.Info($"[AttackAlert] 📚 学习库加载: {_timings.Count} 条（attack-timings.json）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 学习库加载失败: {ex.Message}");
        }
    }

    static void SaveTimingsNow()
    {
        // 脏标记（2026-08-22）：无新学习就不写盘——连按 Ctrl+F5 重载时 Stop 反复调用，
        // 避免每次都重写一遍没变化的 attack-timings.json
        if (!_timingsDirty) return;
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(DATA_HEADER_PREFIX).Append(DATA_VERSION).AppendLine("\"}");   // 版本头（2026-08-26 防旧数据残留）
            foreach (var kv in _timings)
            {
                sb.Append("{\"k\":\"").Append(kv.Key).Append("\",\"n\":").Append(kv.Value.N)
                  .Append(",\"ms\":").Append(kv.Value.Ms.ToString("F0", System.Globalization.CultureInfo.InvariantCulture))
                  .AppendLine("}");
            }
            File.WriteAllText(TimingsPath, sb.ToString(), System.Text.Encoding.UTF8);
            _timingsDirty = false;
            _lastSaveMs = Environment.TickCount;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 学习库保存失败: {ex.Message}");
        }
    }

    static void SaveTimingsSoon()
    {
        if (Environment.TickCount - _lastSaveMs < SAVE_DEBOUNCE_MS) return;
        SaveTimingsNow();
    }

    /// <summary>学习一次"起手→命中"（EMA α=0.35 + 离群拒绝：与均值偏差超 ±50%/±40% 丢弃）。</summary>
    static void LearnTiming(AActor attacker, PendingAttack p, long hitTick)
    {
        try
        {
            var delta = hitTick - p.TCast;
            if (delta < LEARN_MIN_MS || delta > LEARN_MAX_MS) return;

            var idKey = TimingKeyOf(attacker, p.Skill);
            if (!_timings.TryGetValue(idKey, out var e))
            {
                e = new TimingEntry();
                _timings[idKey] = e;
            }

            if (e.N >= 2)
            {
                // 离群拒绝：与当前均值偏差过大（多段命中误配对/异常延迟）
                if (delta < e.Ms * 0.6f || delta > e.Ms * 1.5f)
                {
                    A11yLog.Debug($"[AttackAlert] 学习样本离群丢弃: {p.Name} 技能={p.Skill} {delta}ms（均值{e.Ms:F0}ms）");
                    return;
                }
            }

            e.Ms = e.N == 0 ? delta : e.Ms * 0.65f + delta * 0.35f;
            e.N++;
            _timingsDirty = true;
            A11yLog.Info($"[AttackAlert] 📈学习 {p.Name} 技能={p.Skill} 起手→命中={delta}ms（累计{e.N}次，均值{e.Ms:F0}ms）");
            SaveTimingsSoon();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 学习异常: {ex.Message}");
        }
    }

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

    static int ExtractInt(string line, string key)
    {
        int i = line.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return 0;
        i += key.Length;
        int j = i;
        while (j < line.Length && (char.IsDigit(line[j]) || line[j] == '-')) j++;
        return int.TryParse(line.Substring(i, j - i), out var v) ? v : 0;
    }

    static float ExtractFloat(string line, string key)
    {
        int i = line.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return 0;
        i += key.Length;
        int j = i;
        while (j < line.Length && (char.IsDigit(line[j]) || line[j] == '.' || line[j] == '-')) j++;
        return float.TryParse(line.Substring(i, j - i),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    }
}
