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
/// 响铃来源（2026-10-11 用户定稿·**只有两条**，别再自作多情加第三条）：
///   ① 红圈铃（主力）：起手时按敌人当前 montage 名查表（优先官方红圈时刻表 attack-warnings，
///      无红圈数据的动画用判定框时刻表 attack-skeletons 兜底），把本动画的各段时刻排上铃，
///      动画钟播到"该时刻 − WARN_LEAD_MS(400ms)"就响一声"躲"；密集段（间隔&lt;0.5s）合并成一声。
///      **红圈事件本身不响铃**（只留探针日志与保活）。
///   ② 弹波生成铃：Evt_OnNotifyStateSpawnProjectileObj 一到（弹道出生）当场响一声"躲"，
///      无提前量；自带同怪 600ms 间隔 + 每招 2 声上限，且不走 350ms 全局闸。
/// 已撤（2026-10-11，用户原话"纯多余、自作多情"，**勿恢复**）："动画不在表内就按距离响默认提前量"
///   的保底铃，以及"红圈真出现时补一声"的兜底铃——两条铃的共用出口 FireBeep 与配套的
///   _lastBellPerUnit / _bellsPerCast / LEAD_MS / PredictContact / PassCastBellCap 一并删除。
///
/// 信号（全部客户端触发）：
///   1) 全局 Evt_BGW_UnitCastSkillSuccess(attacker, skillId) —— 怪物起手放技能（排红圈铃的唯一入口）
///   2) 单位级 Evt_AttackWarnningCheckBegin —— 游戏自带攻击预警（红光）开始（不响铃，只留探针日志）
///   3) 单位级 Evt_SweepCheckBegin/End —— 攻击判定框开启/关闭（每段攻击都有；判定框时刻表的来源）
///   4) 全局 GS 级 Evt_SweepCheckInPreciseDodgeRange —— 游戏自带精确闪避窗口（2026-08-25 修正：
///      单位级从不触发，窗口在动画里位置固定；只留探针日志，2026-08-26 起不响铃）
///   5) 全局 Evt_BGW_BeHurt —— 命中时刻（只记战斗汇总日志，不参与任何调度）
///   6) 单位级 Evt_OnNotifyStateSpawnProjectileObj —— 弹波生成（2026-10-03 接入）。弹道出生的
///      实时锚点，载荷带弹道ID/飞行速度/波数/朝向；订阅按 actor 挂，天生知道是谁放的。
///      提前量 = 弹道飞行时间 = 距离÷速度，与红圈铃独立成账（见"弹波生成铃"段）。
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
    const int WAVE_CAST_LOOKBACK_MS = 8000;  // 归账用：弹波铃认最近 8s 内的起手（对 _lastCastMs 的窗口）

    static bool _warningsLoaded;  // 预警表一次性载入守卫（同上）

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
        foreach (var key in _unitSubs.Keys.ToList()) UnsubscribeUnit(key);
        _unitSubs.Clear();
        _lastCastMs.Clear();
        _skeletonBells.Clear();
        _skeletonFired.Clear();
        _skeletonRingsPerCast.Clear();
        _waveBellsPerCast.Clear();
        _lastWaveBellMs.Clear();
        try { _bellTimer?.Dispose(); } catch { }
        _bellTimer = null;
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
    /// 2026-10-11 起它还兼管一件原先由 100ms 调度 Tick 顺手做的事：不在游戏里就整体复位
    /// （起手账与响铃账作废）。本函数每 2 秒被 SceneMonitor 的后备表调一次，够用。</summary>
    static void RefreshUnitSubs()
    {
        var now = Environment.TickCount;
        if (now - _lastUnitScanMs < UNIT_SCAN_INTERVAL_MS) return;
        _lastUnitScanMs = now;

        // 离开游戏（回主菜单/换档）：起手账与响铃账全部作废，防串到下一场
        if (!GameState.IsInGame) { ResetBattleState(); return; }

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

    /// <summary>不在游戏里（回主菜单/换档）整体复位：起手账、响铃、闸门账一律清空，表停掉。
    /// 2026-10-11 前这几行在 100ms 调度 Tick 的开头，Tick 已撤，挪到这里（3 秒节流够用）。</summary>
    static void ResetBattleState()
    {
        _lastCastMs.Clear();
        _skeletonBells.Clear();
        _waveBellsPerCast.Clear();
        _lastWaveBellMs.Clear();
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
        _lastCastMs.Remove(key);   // 退订即忘掉起手账（2026-10-11：原来那份挂起清单是随表清空的）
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
            // 动画未开播/读不到（灵虚子起手事件常早于动画 0~2s）：什么都不做，等这条动画的 OnStarted
            // 事件（OnMontageCallback）按实际起播位置排铃——2026-10-11 前靠 100ms Tick 轮询等开播，已撤。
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
            TouchActivity(sub.Key);
            ProbeLogWarn(sub, duration, fromId, groupId, notifyId, weaponIdx, shapes, offset, filter, hitLv, dir, anim, notifyBeginTime);

            // 2026-10-11：本回调已无调度职责——招式表（认段、学"起手→本段预警"）当天删除，
            // "红圈到达兜底铃"更早撤掉。剩下的只有上面两行：战斗活动保活 + 探针留痕。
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

            // 该单位最近一次起手的技能号（时间线对齐用；-1 = 8 秒内没起手）
            int skillHint = -1;
            if (_lastCastMs.TryGetValue(sub.Key, out var lc0) && now - lc0.Cast <= WAVE_CAST_LOOKBACK_MS)
                skillHint = lc0.Skill;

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
            A11yLog.Info(sb.ToString());
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 预警参数记录异常: {ex.Message}");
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

            // 该单位最近一次起手的技能号（时间线对齐用；-1 = 8 秒内没起手）
            int skillHint = -1;
            if (_lastCastMs.TryGetValue(sub.Key, out var lc1) && now - lc1.Cast <= WAVE_CAST_LOOKBACK_MS)
                skillHint = lc1.Skill;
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
              .Append(" Shapes=").Append(shapes != null ? shapes.Count : 0);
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
    /// 1) 对账：本判定框是否刚被骨架铃预告过（<see cref="ReconcileSkeletonSweep"/>，验收整条管线）；
    /// 2) 探针记录全部关键参数。
    /// 2026-08-27 起本事件不再改期/作废任何铃；2026-10-11 撤掉默认提前量保底铃后，它也不响兜底铃；
    /// 同日招式表删除后，原来的"学起手→判定框（RecordSweepSegment）+ 与挂起段配对"两块一并撤掉。</summary>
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
    /// 单位级从不触发，故全局订阅 + 按攻击者归位）。职责只剩探针记录
    /// （MontageTime = 窗口在动画里的固定位置）；2026-10-11 招式表删除后，原来的
    /// "学起手→窗口（RecordPreciseSegment）+ 与挂起段配对"一并撤掉。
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
            // 2026-10-11 起本回调只剩下面这条探针日志（学习/配对随招式表一起删除）。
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
                  .Append("s");
                A11yLog.Info(sb.ToString());
            }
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
            if (_lastCastMs.TryGetValue(sub.Key, out var cast) && now - cast.Cast <= WAVE_CAST_LOOKBACK_MS)
                castTick = cast.Cast;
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
