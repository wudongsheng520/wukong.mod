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
/// 信号（Phase 0 探针实锤，全部客户端触发）：
///   1) 全局 Evt_BGW_UnitCastSkillSuccess(attacker, skillId) —— 怪物起手放技能
///   2) 单位级 Evt_AttackWarnningCheckBegin/End —— 游戏自带攻击预警（红光）开始/结束
///   3) 全局 Evt_BGW_BeHurt —— 命中时刻（学习器数据源）
///   4) 全局 Evt_BGW_OnSkillValidAttackFrameEnded —— 攻击判定结束（仅日志，不再取消挂起铃：
///      多段攻击每段间都会触发它，取消会误杀下一段的铃）
///
/// 时序方案（探针结论：预警窗口太短 16~266ms，盲人反应需 300~500ms，不能直接当提示音）：
///   - 学习器：按（怪物ResID/类名 + 技能ID）记录"起手→命中"实测时长（EMA α=0.35，离群拒绝），
///     ≥1 样本即用，持久化 attack-timings.json（JSONL，防抖 5s 落盘 + 脏标记防重写）。
///     样本窗口 300ms~8s（2026-08-23 放宽上限：广智蓄力招 4296ms 此前被 4s 上限拒收）。
///   - 起手事件（锁定目标=玩家）：有学习数据 → 命中前 LEAD_MS 响"躲"音；
///     无数据 → 按距离预估默认提前量（远程更久），预警事件可改期到预警时刻（更准）。
///   - 预警事件：命中配对锚点（预警后 0~800ms 的命中=同一招）；
///     去重（2026-08-23）：同一怪 1.5s 内已响过铃 → 红光晚铃不补第二声（实测 214 声预警铃里
///     211 声是同一招的重复第二声）；没响过铃的（没学过的招/首遇）仍响"躲"音兜底，保证不闷声打人。
///   - 命中事件：学习并作废该攻击未响的铃；连招延续（1s 内同怪再中）不再学习；
///     段间隔学习（2026-08-23）：窗口 2.5s→6s 覆盖起手后 5~6s 落下的延迟段，补铃按最近样本最短调度。
///
/// 单位级订阅防抖（探针发现：血条状态闪烁会导致枚举忽有忽无、反复退订重订）：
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
    /// <summary>招式测绘探针（2026-08-25）：把预警事件全部 12 个参数打进日志（摸清 Boss 招式表用）。
    /// 广智招式表已建档完毕，2026-08-25 转 false 减少日志量；新 Boss 需要排查时再打开。</summary>
    public static bool ProbeEnabled = false;
    /// <summary>提前量：命中前多少毫秒响"躲"音。
    /// 2026-08-22 广智锁血实测：用户铃→按键反应中位约 600ms（范围 494~876ms），
    /// 500ms 提前量偏紧（精准铃到命中仅 ~450ms 来不及），上调至 700ms 留出按键+闪避起手余量。</summary>
    public const int LEAD_MS = 700;

    // ── 全局订阅（BGW_EventCollection 单例，与 BattleDamageMonitor 同模式）────────
    static BGW_EventCollection? _global;
    static BGW_EventCollection.Del_BGW_UnitCastSkillSuccess? _onCast;
    static Del_Void_ActorActorFloat? _onHurt;
    static Del_BGW_OnSkillValidAttackFrameEnded? _onFrameEnd;
    static b1.EventDelDefine.Del_Void? _onPreciseDodge;   // 完美闪避（客户端触发待验证，能响就记）
    static bool _globalSubscribed;

    // ── 玩家闪避订阅（玩家自己的 BUS 事件集合；观察"铃→闪避→命中"时间线用）────────
    static BUS_GSEventCollection? _playerBus;
    static long _playerBusKey;          // 玩家 actor 原生指针（换 pawn 时重订阅）
    static b1.EventDelDefine.Del_Void? _onPlayerDodge;    // Evt_CastDodgeSkillSuccess：闪避技施放成功
    static b1.EventDelDefine.Del_Void_Int? _onPlayerRoll; // Evt_InputRoll：闪避输入

    // ── 单位级预警订阅簿（key = actor.Address 原生指针）────────
    sealed class UnitSub
    {
        public long Key;
        public AActor Actor = null!;
        public BUS_GSEventCollection? Col;
        public Del_AttackWarnningCheckBegin? OnBegin;
        public Del_AttackWarnningCheckEnd? OnEnd;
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
        public int Notify = -1;   // 招式表段落编号（-1 = 非分段的旧式挂起；仅日志，跨遭遇不稳定）
        public bool IsSegment;    // 招式表分段挂起（热重载后 Notify 归 -1，配对/校时按此判定——2026-08-25 修）
        public int BeginMs;       // 段落判定在动画内的时间（毫秒，分段响铃调度用）
        public float LagMs;       // 该段扫击延迟 EMA（命中 ≈ 起手 + BeginMs + LagMs）
        public long TCast;        // 起手 tick
        public long TWarn = -1;   // 预警 tick（-1 = 该攻击无预警事件）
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
        public long FireAt;
    }
    static readonly List<FollowupBell> _followups = new();
    const int MAX_FOLLOWUPS = 8;

    // 全局响铃闸：350ms 内只响一声（SpatialBeep 单声道；连招多段/多怪合并）
    static long _lastBellMs;
    const int BELL_GATE_MS = 350;
    // 同怪最近响铃时刻：预警铃去重用（同一招已响过铃 → 红光晚铃不补第二声）
    static readonly Dictionary<long, long> _lastBellPerUnit = new();
    const int WARN_SUPPRESS_AFTER_BELL_MS = 1500;   // 同怪 1.5s 内响过铃 → 预警铃让位（2026-08-23）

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

    // ── 招式表（2026-08-25 测绘积累）：技能 → 预警段落序列 ────────
    // 探针实锤：每个攻击段落有固定编号 + 动画内判定时间 NotifyBegin（毫秒级稳定），
    // 但编号每次遭遇会变（实例句柄）→ 身份一律按"段内时间"去重匹配，编号只作日志。
    // LagMs = 该段"判定开始→实际命中"的扫击延迟（按段 EMA 学习，稳定 ±数十毫秒）。
    sealed class SegmentInfo
    {
        public int Notify = -1;   // 预警通知编号（仅日志；跨遭遇不稳定）
        public int BeginMs;       // 动画内判定开始时间（毫秒）
        public float LagMs;       // 扫击延迟 EMA（命中时刻 ≈ 起手 + BeginMs + LagMs）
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
    const int SEG_BELL_COALESCE_MS = 550;     // 分段响铃合并窗：预测命中相距 <550ms 的段只响第一声（2026-08-25 防连响成串）
    const int COMBO_HIT_MS = 1000;            // 同怪连续命中间隔（连招延续判定）
    const int LEARN_MIN_MS = 300;             // 学习样本下限（过滤异常快）
    const int LEARN_MAX_MS = 8000;            // 学习样本上限（2026-08-23：广智蓄力招 4296ms 此前被 4s 上限拒收）
    const int SAVE_DEBOUNCE_MS = 5000;        // 学习库落盘防抖

    // ════════════════ 生命周期 ════════════════

    /// <summary>尝试订阅（SceneMonitor.OnTick 轮询驱动，内部防重 + 节流）。</summary>
    public static void TryInit(UObject context)
    {
        try
        {
            EnsureTimingsLoaded();
            EnsureSegmentsLoaded();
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
                if (_onFrameEnd != null) _global.Evt_BGW_OnSkillValidAttackFrameEnded -= _onFrameEnd;
            }
        }
        catch { }
        foreach (var key in _unitSubs.Keys.ToList()) UnsubscribeUnit(key);
        _unitSubs.Clear();
        _pending.Clear();
        _followups.Clear();
        _lastHitTick.Clear();
        _lastHitSkill.Clear();
        _skillGap.Clear();
        _lastBellPerUnit.Clear();
        try { _schedTimer?.Dispose(); } catch { }
        _schedTimer = null;
        SaveTimingsNow();
        SaveSegmentsNow();
        UnsubscribePlayer();
        _global = null;
        _onCast = null;
        _onHurt = null;
        _onFrameEnd = null;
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
            _onFrameEnd = OnAttackFrameEnd;
            _onPreciseDodge = () => A11yLog.Info($"[AttackAlert] ✨完美闪避 t={Environment.TickCount}");
            _global.Evt_BGW_UnitCastSkillSuccess += _onCast;
            _global.Evt_BGW_BeHurt += _onHurt;
            _global.Evt_BGW_OnSkillValidAttackFrameEnded += _onFrameEnd;
            _global.Evt_BBC_OnPreciseDodgeSuccess += _onPreciseDodge;
            _globalSubscribed = true;
            A11yLog.Info("[AttackAlert] ✅ 全局事件订阅完成（起手/命中/攻击帧结束/完美闪避）");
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
            col.Evt_CastDodgeSkillSuccess += _onPlayerDodge;
            col.Evt_InputRoll += _onPlayerRoll;
            A11yLog.Info("[AttackAlert] ✅ 玩家闪避事件订阅完成（闪避施放/闪避输入）");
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
            }
        }
        catch { }
        _playerBus = null;
        _playerBusKey = 0;
        _onPlayerDodge = null;
        _onPlayerRoll = null;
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
                col.Evt_AttackWarnningCheckBegin += sub.OnBegin;
                col.Evt_AttackWarnningCheckEnd += sub.OnEnd;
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

            // 只关心冲玩家来的攻击（探针实锤：锁定目标判断可靠）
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
            // 起手时攻击者血量百分比（招式测绘：Boss 阶段与招式选择的相关性）
            string hpTxt = "";
            try
            {
                float hp = BGUFunctionLibraryCS.GetAttrValue(actor, EBGUAttrFloat.Hp);
                float hpMax = BGUFunctionLibraryCS.GetAttrValue(actor, EBGUAttrFloat.HpMax);
                if (hpMax > 0) hpTxt = $" 血={hp / hpMax * 100:F0}%";
            }
            catch { }

            // 招式表驱动（2026-08-25）：每个段落一个铃（起手 + 段内时间 - LEAD_MS），
            // 多段连招逐段精准响，不再依赖"起手→命中"学习（那学的是"你被第几段打中"）。
            if (_segments.TryGetValue(idKey, out var segs) && segs.Count > 0)
            {
                var nowCast = Environment.TickCount;
                // 2026-08-25 响铃合并：按预测命中时刻排序，两段预测命中相距 <550ms 只响第一声——
                // 双段 400ms 内的连击一声即可覆盖（闪避窗口只有一个），防幽魂 102425 八段表连响成串
                var kept = new List<SegmentInfo>();
                foreach (var s in segs.OrderBy(x => x.BeginMs + x.LagMs))
                {
                    if (kept.Count > 0 &&
                        (s.BeginMs + s.LagMs) - (kept[kept.Count - 1].BeginMs + kept[kept.Count - 1].LagMs) < SEG_BELL_COALESCE_MS)
                        continue;
                    kept.Add(s);
                }
                foreach (var s in kept)
                {
                    _pending.Add(new PendingAttack
                    {
                        Key = key,
                        Actor = actor,
                        Name = name,
                        Skill = skillId,
                        Notify = s.Notify,
                        IsSegment = true,
                        BeginMs = s.BeginMs,
                        LagMs = s.LagMs,
                        TCast = nowCast,
                        BeepAt = nowCast + Math.Max(1, s.BeginMs + (int)Math.Round(s.LagMs) - LEAD_MS),
                        Learned = true,
                    });
                }
                A11yLog.Info($"[AttackAlert] 🔥起手 t={nowCast} {name} 技能={skillId} 距离={dist:F1}m{hpTxt} → 招式表分段响铃 {kept.Count}/{segs.Count} 段（{string.Join("/", kept.Select(x => x.BeginMs))}ms）");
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
        ProbeLogWarn(sub, duration, fromId, groupId, notifyId, weaponIdx, shapes, offset, filter, hitLv, dir, anim, notifyBeginTime);
        try
        {
            if (!GameState.IsInGame) return;
            var now = Environment.TickCount;
            TouchActivity(sub.Key);

            // 招式表段落配对：按"段内时间"匹配本段挂起（编号跨遭遇会变，2026-08-25 起不再按编号），
            // 记预警锚点 + 校时，预警本身不补铃
            if (notifyId > 0)
            {
                PendingAttack? byNotify = null;
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    var cand = _pending[i];
                    if (cand.Key != sub.Key || cand.Consumed || !cand.IsSegment) continue;
                    long age = now - cand.TCast;
                    if (age < 0 || age > HIT_WINDOW_MS) continue;
                    if (Math.Abs(age - cand.BeginMs) <= 400) { byNotify = cand; break; }   // 时间身份匹配
                }
                if (byNotify != null)
                {
                    byNotify.TWarn = now;
                    // 实测"起手→本段判定"与表值的偏移（动画启动延迟/播放漂移），
                    // 其余未响段落的铃按【绝对时间】重排（替换式，防漂移累加——2026-08-25 修复）
                    long lag = now - (byNotify.TCast + byNotify.BeginMs);
                    if (lag > -600 && lag < 1500 && Math.Abs(lag) > 40)
                    {
                        // 其余未响段落的铃按【绝对时间】重排（替换式，防漂移累加——2026-08-25 修复）：
                        // 命中_i ≈ 起手 + BeginMs_i + 当前漂移(lag) + (扫击_i − 扫击_当前段)
                        for (int i = _pending.Count - 1; i >= 0; i--)
                        {
                            var cand = _pending[i];
                            if (cand.Key != sub.Key || cand.Consumed || !cand.IsSegment || cand.BeepKind != 0) continue;
                            if (ReferenceEquals(cand, byNotify)) continue;
                            cand.BeepAt = cand.TCast + cand.BeginMs + lag + (int)Math.Round(cand.LagMs - byNotify.LagMs) - LEAD_MS;
                        }
                        A11yLog.Info($"[AttackAlert] 📐分段校时 {sub.Name} Begin={byNotify.BeginMs}ms 偏移={lag}ms（该攻击其余段铃重排）");
                    }
                    return;
                }
            }

            // 招式表积累（2026-08-25 改）：配对没命中的预警才建档——已配对的段早就在表里，
            // 再按动画时间建档会产生重复段（幽魂 102425 实测同一招两种动画时钟 → 表碎片化 + 多余铃）
            RecordSegment(sub, notifyId, now);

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
                if (HasPendingFollowup(sub.Key)) { A11yLog.Debug($"[AttackAlert] 预警让位补铃 {sub.Name} t={now}"); return; }
                if (HasBellRecently(sub.Key)) { A11yLog.Debug($"[AttackAlert] 预警铃去重 {sub.Name} t={now}"); return; }
                FireWarnDodge(sub.Key, sub.Actor, sub.Name, -1);
                return;
            }

            if (matched.TWarn >= 0)
            {
                // 该攻击已有一段预警：后续段预警 → 有补铃挂起或近期已响过铃时让位静默
                if (HasPendingFollowup(sub.Key)) return;
                if (HasBellRecently(sub.Key)) { A11yLog.Debug($"[AttackAlert] 预警铃去重 {sub.Name} t={now}"); return; }
                FireWarnDodge(sub.Key, sub.Actor, sub.Name, matched.Skill);
                return;
            }

            matched.TWarn = now;
            if (matched.Learned) return;       // 学习调度中：第一段由精准铃覆盖，后续段走上面的分支

            // 无数据攻击：默认铃还没响 → 取消默认、改在预警时刻响（更准）；
            // 默认铃已响过 → 本次攻击已有铃声，不再补
            if (matched.BeepKind == 0)
            {
                matched.BeepKind = 9;   // 作废默认铃
                FireWarnDodge(sub.Key, sub.Actor, sub.Name, matched.Skill);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 预警开始处理异常: {ex.Message}");
        }
    }

    /// <summary>招式测绘探针：预警事件全部 12 个参数打进日志（2026-08-25，摸清 Boss 招式表用）。
    /// 与起手/命中行按时间戳对齐后，可得每招的：技能ID→预警组/通知编号、判定形状、动画名、时长。</summary>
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
            sb.Append(']');
            A11yLog.Info(sb.ToString());
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 预警参数记录异常: {ex.Message}");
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

    static void OnBeHurt(AActor victim, AActor attacker, float dmg)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (!ReferenceEquals(victim, player)) return;   // 只关心玩家受击

            // 非战斗单位的伤害源（烧伤/毒区/环境等）不配对、不响铃，日志降级——
            // 2026-08-22 广智实测：火焚"伤害=9"每 1.5s 一跳刷屏且不可闪避；
            // 2026-08-23：火区 actor 也有血条数据（血条判定拦不住）→ 伤害恰好=9 一并按环境处理
            if (dmg == 9f || BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(attacker) == null)
            {
                A11yLog.Debug($"[AttackAlert] 🔥环境伤害 t={Environment.TickCount} 伤害={dmg}");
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

            // 配对优先级①（分段）：按"最近预期命中时刻"认段（2026-08-25 修复：预警锚点窗口 800ms
            //   宽于段间距 700~850ms，命中会串到下一段 → 扫击延迟学错段。
            //   预期 = 起手 + BeginMs + LagMs；误差窗 1000ms 内取最近者）
            PendingAttack? p = null;
            long bestD = long.MaxValue;
            foreach (var c in cands)
            {
                if (!c.IsSegment) continue;
                long d = Math.Abs(now - (c.TCast + c.BeginMs + (long)Math.Round(c.LagMs)));
                if (d < bestD) { bestD = d; p = c; }
            }
            if (bestD > 1000) p = null;
            // ② 非分段：命中紧跟预警（0~800ms）→ 该预警所属攻击（最可靠锚点）
            if (p == null)
                p = cands.Where(x => !x.IsSegment && x.TWarn >= 0 && now - x.TWarn >= 0 && now - x.TWarn <= WARN_HIT_WINDOW_MS)
                         .OrderBy(x => now - x.TWarn).FirstOrDefault();
            // ③ 无锚点且不是连招延续 → 最近起手
            if (p == null && !isComboContinuation)
                p = cands.OrderByDescending(x => x.TCast).FirstOrDefault();

            if (p != null)
            {
                bool isSegment = p.IsSegment;   // 招式表分段
                // 分段攻击不学"起手→命中"——打中哪段取决于玩家躲没躲过前面的段，学来无意义；
                // 改学该段的"扫击延迟"（命中 ≈ 起手 + BeginMs + LagMs，按段 EMA）
                if (!isSegment) LearnTiming(attacker, p, now);
                else LearnSegmentLag(attacker, p, now);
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
                    ScheduleFollowupBell(key, p.Actor, p.Name, now + delay);
                    scheduled = true;
                }
                _lastHitSkill[key] = skillKey;
                A11yLog.Info($"[AttackAlert] 💥命中 t={now} {p.Name} 技能={p.Skill}{(isSegment ? $" 段Notify={p.Notify}(表{p.BeginMs}ms)" : "")} 伤害={dmg} 起手→命中={now - p.TCast}ms{(p.TWarn >= 0 ? $" 预警→命中={now - p.TWarn}ms" : "")}{(scheduled ? $" 已按最短段间隔{minGap:F0}ms补继续躲铃" : "")}");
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

    static void OnAttackFrameEnd(AActor attacker, int skillId)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || ReferenceEquals(attacker, player)) return;
            long key = KeyOf(attacker);
            if (key == 0) return;
            TouchActivity(key);

            // 注意（2026-08-22 修复）：不再在此取消挂起铃——幽魂多段攻击每段之间都会触发
            // "攻击帧结束"，取消会误杀下一段的精准铃（用户实测"部分出招没提示音"）。
            // 落空攻击的挂起铃由 8 秒过期清理兜底。
            A11yLog.Info($"[AttackAlert] 🔚攻击帧结束 t={Environment.TickCount} {EnemyTracker.ResolveEnemyName(attacker)} 技能={skillId}");
        }
        catch { }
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
            if (!PassBellGate()) return;
            var ap = f.Actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(f.Actor);
            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);
            _lastBellPerUnit[f.Key] = Environment.TickCount;
            A11yLog.Info($"[AttackAlert] 🔊继续躲铃 {f.Name} 距离={dist:F1}m（连招后续段）");
        }
        catch { }
    }

    /// <summary>登记补铃计划：攻击者新一轮起手时清掉旧的（防旧计划串场）。</summary>
    static void ScheduleFollowupBell(long key, AActor? actor, string name, long fireAt)
    {
        if (actor == null || actor.IsDestroyed) return;
        // 同攻击者已有未到点的补铃 → 不重复登记
        foreach (var f in _followups)
            if (f.Key == key && f.FireAt > Environment.TickCount) return;
        if (_followups.Count >= MAX_FOLLOWUPS) _followups.RemoveAt(0);
        _followups.Add(new FollowupBell { Key = key, Actor = actor, Name = name, FireAt = fireAt });
    }

    /// <summary>响一个挂起攻击的铃（游戏线程）。</summary>
    static void FireBeep(PendingAttack p)
    {
        try
        {
            // 守卫：攻击者活着、仍锁定玩家、无输入型 UI
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (p.Actor == null || p.Actor.IsDestroyed) return;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(p.Actor);
            if (target != null && !ReferenceEquals(target, player)) return;   // 目标换人 → 不响
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;
            if (!PassBellGate())
            {
                // 2026-08-25：闸内到期 → 顺延到闸口重试，而不是吞掉——吞掉会永久丢铃
                // （实测幽魂 102425 八段表连响，把 102421 的两声铃全挤掉，玩家挨打前只剩杂铃）。
                // 但顺延只对"还来得及"的铃：顺延后距预测命中 <300ms 的铃作废（命中在即，响了也来不及）。
                long deferTo = _lastBellMs + BELL_GATE_MS;
                long predictedHit = p.TCast + p.BeginMs + (int)Math.Round(p.LagMs);
                if (deferTo > predictedHit - 300) { p.BeepKind = 2; return; }
                p.BeepAt = deferTo;
                return;   // 不标记已响，下轮再试（命中会作废未响铃，不会误响给已吃的招）
            }
            p.BeepKind = 2;   // 统一响"躲"音（2026-08-22 用户定稿：低沉的"注意"音无意义，全部用明亮音色）

            var ap = p.Actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(p.Actor);

            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);   // HRTF 未就绪 → TTS 兜底

            _lastBellPerUnit[p.Key] = Environment.TickCount;   // 记每单位响铃时刻（连招段间距闸用）
            A11yLog.Info($"[AttackAlert] 🔊躲铃 {p.Name} 技能={p.Skill}{(p.Notify >= 0 ? $" 段Notify={p.Notify}(表{p.BeginMs}ms)" : "")} 距离={dist:F1}m 学习={(p.Learned ? "是" : "否")}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 响铃异常: {ex.Message}");
        }
    }

    /// <summary>预警时刻的"躲"音（无数据攻击取消默认铃改期 / 连招各段 / 无挂起记录的兜底）。</summary>
    static void FireWarnDodge(long key, AActor? actor, string name, int skill)
    {
        try
        {
            if (!Enabled) return;
            if (actor == null || actor.IsDestroyed) return;
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;
            if (!PassBellGate()) return;
            var ap = actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(actor);
            if (SpatialBeep.IsReady) SpatialBeep.PlayDodge(az, dist);
            else A11yTolk.Speak("躲", interrupt: true);
            _lastBellPerUnit[key] = Environment.TickCount;
            A11yLog.Info($"[AttackAlert] 🔊躲铃 {name} 技能={skill} 距离={dist:F1}m（预警时刻）");
        }
        catch { }
    }

    /// <summary>同一怪最近 WARN_SUPPRESS_AFTER_BELL_MS 内响过铃 → true（红光晚铃去重）。</summary>
    static bool HasBellRecently(long key)
    {
        return _lastBellPerUnit.TryGetValue(key, out var lb) &&
               Environment.TickCount - lb < WARN_SUPPRESS_AFTER_BELL_MS;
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

    /// <summary>招式表积累：把预警段落的 (编号, 段内时间) 并入该技能的招式表（2026-08-25）。
    /// 2026-08-25 改：段身份用"起手后实际毫秒"（nowTick−起手），不再用动画内 NotifyBeginTime——
    /// 幽魂 102425 实测同一招有两种动画时钟（偏移 ~460/~1950ms），按动画时间建档会产生重复段、
    /// 表碎片化并造成多余铃。编号仅作日志。</summary>
    static void RecordSegment(UnitSub sub, int notifyId, long nowTick)
    {
        try
        {
            if (notifyId <= 0) return;
            if (sub.Actor == null || sub.Actor.IsDestroyed) return;
            // 时间锚：优先未消费挂起（招式表按技能归档），否则取 8s 内最近挂起（连招后续段/已消费攻击的预警）
            PendingAttack? anchor = null;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != sub.Key || cand.Consumed) continue;
                if (nowTick - cand.TCast >= 0 && nowTick - cand.TCast <= HIT_WINDOW_MS) { anchor = cand; break; }
            }
            if (anchor == null)
            {
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    var cand = _pending[i];
                    if (cand.Key != sub.Key) continue;
                    if (nowTick - cand.TCast >= 0 && nowTick - cand.TCast <= HIT_WINDOW_MS) { anchor = cand; break; }
                }
            }
            if (anchor == null) return;   // 无时间锚不建档（如环境/陷阱预警）
            var key = TimingKeyOf(sub.Actor, anchor.Skill);
            if (!_segments.TryGetValue(key, out var list)) { list = new List<SegmentInfo>(); _segments[key] = list; }
            int ms = (int)(nowTick - anchor.TCast);
            var existing = list.FirstOrDefault(x => Math.Abs(x.BeginMs - ms) <= 120);
            if (existing != null)
            {
                existing.BeginMs = (existing.BeginMs + ms) / 2;   // 重复观察取平均（防抖）
                existing.Notify = notifyId;                       // 编号换新（仅日志）
                return;
            }
            list.Add(new SegmentInfo { Notify = notifyId, BeginMs = ms });
            list.Sort((a, b) => a.BeginMs.CompareTo(b.BeginMs));
            _segmentsDirty = true;
            A11yLog.Info($"[AttackAlert] 📐招式表+1: {key} Begin={ms}ms（共{list.Count}段）");
            SaveSegmentsSoon();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 招式表记录异常: {ex.Message}");
        }
    }

    /// <summary>段级扫击延迟学习（2026-08-25）：命中时刻 ≈ 起手 + BeginMs + LagMs，
    /// 实测 101101 第一段 = 起手+4343ms 稳定 ±20ms → 按段学延迟后铃可精确到 ±100ms。</summary>
    static void LearnSegmentLag(AActor attacker, PendingAttack p, long hitTick)
    {
        try
        {
            float lag = (hitTick - p.TCast) - p.BeginMs;
            if (lag < -400 || lag > 1500) return;   // 异常样本拒收
            var key = TimingKeyOf(attacker, p.Skill);
            if (!_segments.TryGetValue(key, out var list)) return;
            var seg = list.FirstOrDefault(x => Math.Abs(x.BeginMs - p.BeginMs) <= 120);
            if (seg == null) return;
            // 离群护栏（2026-08-25）：已有 EMA 时，偏差超 700ms 的样本拒收（防串段样本污染）
            if (seg.LagMs > 0 && Math.Abs(lag - seg.LagMs) > 700)
            {
                A11yLog.Debug($"[AttackAlert] 段延迟样本离群丢弃: {key} 段{p.BeginMs}ms {lag:F0}ms（EMA {seg.LagMs:F0}ms）");
                return;
            }
            seg.LagMs = seg.LagMs <= 0 ? lag : seg.LagMs * 0.65f + lag * 0.35f;   // EMA α=0.35
            _segmentsDirty = true;
            A11yLog.Info($"[AttackAlert] 📐段延迟学习 {key} 段{p.BeginMs}ms 扫击延迟={lag:F0}ms（EMA {seg.LagMs:F0}ms）");
            SaveSegmentsSoon();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 段延迟学习异常: {ex.Message}");
        }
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
            foreach (var kv in _segments) kv.Value.Sort((a, b) => a.BeginMs.CompareTo(b.BeginMs));
            if (_segments.Count > 0)
                A11yLog.Info($"[AttackAlert] 📐 招式表加载: {_segments.Count} 条（内置实时库）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 招式表加载失败: {ex.Message}");
        }
    }

    /// <summary>招式表文件解析合并：overwrite=false 只补缺（内置快照打底），true 覆盖同段（本机学习更新）。
    /// JSONL：{"k":"resId_skillId","s":"4183:160,4777:250"}（BeginMs:LagMs）；
    /// 兼容旧格式 "47299:1001"（Notify:BeginMs，首段数字>10000 判定）。</summary>
    static void LoadSegmentsFile(string path, bool overwrite)
    {
        if (!File.Exists(path)) return;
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
                if (kv.Length == 2 && int.TryParse(kv[0], out var a) && int.TryParse(kv[1], out var b))
                {
                    int begin, lag = 0;
                    if (a > 10000) { begin = b; }          // 旧格式 notify:begin
                    else { begin = a; lag = b; }           // 新格式 begin:lag
                    if (begin <= 0) continue;
                    var existing = list.FirstOrDefault(x => Math.Abs(x.BeginMs - begin) <= 120);
                    if (existing != null)
                    {
                        if (overwrite)
                        {
                            existing.BeginMs = (existing.BeginMs + begin) / 2;
                            if (lag != 0) existing.LagMs = lag;   // 本机更新的延迟覆盖内置快照
                        }
                        continue;
                    }
                    list.Add(new SegmentInfo { Notify = -1, BeginMs = begin, LagMs = lag });
                }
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
            var sb = new System.Text.StringBuilder();
            foreach (var kv in _segments)
            {
                sb.Append("{\"k\":\"").Append(kv.Key)
                  .Append("\",\"s\":\"").Append(string.Join(",", kv.Value.Select(x => x.BeginMs + ":" + (int)Math.Round(x.LagMs))))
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
