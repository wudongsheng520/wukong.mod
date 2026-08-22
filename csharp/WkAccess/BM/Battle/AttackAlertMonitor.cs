using b1.EventDelDefine;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 攻击预警信号探针（Phase 0 · 纯日志版，不响铃）。
/// 目的：实机验证三类"攻击前"信号在客户端是否触发、参数语义、覆盖率：
///   1) 全局 Evt_BGW_UnitCastSkillSuccess(attacker, skillId) —— 任意单位起手放技能（普通快招的起手信号）
///   2) 单位级 Evt_AttackWarnningCheckBegin/End —— 游戏自带攻击预警系统（Boss 红光提示）开始/结束，
///      参数带预警总时长 Duration 与通知起始时间 NotifyBeginTime（精准调度数据源）。
///      发布方：BANS_GSAttackWarnning（攻击动画上的预警通知状态），挂在攻击者自己的 BUS_GSEventCollection 上。
///   3) Evt_BGW_BeHurt —— 命中时刻（与 1/2 配对，实测"起手→命中"时长 = Phase 2 学习器数据源）。
/// 全部 Info 级日志（文件日志最低级别 = Info），带 tick 毫秒便于校对时序。
/// 周期扫描场上敌人（复用 WorldEntityScanner.GetEnemyActors），对新敌人订阅其
/// BUS_GSEventCollection（BUS_EventCollectionCS.Get(actor)），敌人消失自动退订。
/// 事件均在游戏线程回调（与 BattleSpeaker 同假设），无锁。
/// </summary>
public static class AttackAlertMonitor
{
    // ── 全局订阅（BGW_EventCollection 单例，与 BattleDamageMonitor 同模式）────────
    static BGW_EventCollection? _global;
    static BGW_EventCollection.Del_BGW_UnitCastSkillSuccess? _onCast;
    static Del_Void_ActorActorFloat? _onHurt;
    static Del_BGW_OnSkillValidAttackFrameEnded? _onFrameEnd;
    static bool _globalSubscribed;

    // ── 单位级预警订阅簿（key = actor.Address 原生指针，跨 wrapper 稳定）────────
    sealed class UnitSub
    {
        public long Key;
        public AActor Actor = null!;
        public BUS_GSEventCollection? Col;
        public Del_AttackWarnningCheckBegin? OnBegin;
        public Del_AttackWarnningCheckEnd? OnEnd;
        public string Name = "?";
    }
    static readonly Dictionary<long, UnitSub> _unitSubs = new();
    static long _lastUnitScanMs;

    // ── 起手/预警 → 命中 配对簿（游戏线程单线程访问）────────
    sealed class Pending
    {
        public string Name = "?";
        public int Skill = -1;
        public long T0;       // Environment.TickCount（毫秒）
        public bool IsWarn;
    }
    static readonly List<KeyValuePair<long, Pending>> _pending = new();
    static long _lastPruneMs;

    const int UNIT_SCAN_INTERVAL_MS = 2000;   // 敌人订阅刷新节流
    const int PRUNE_INTERVAL_MS = 10000;      // 过期配对清理周期
    const int PENDING_TTL_MS = 15000;         // 起手 15 秒还没命中 → 丢弃（怪被打断/没打中）

    /// <summary>尝试订阅（SceneMonitor.OnTick 轮询驱动，内部防重 + 单位刷新节流）。</summary>
    public static void TryInit(UObject context)
    {
        try
        {
            SubscribeGlobal(context);
            RefreshUnitSubs();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] TryInit 异常: {ex.Message}");
        }
    }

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
            _global.Evt_BGW_UnitCastSkillSuccess += _onCast;
            _global.Evt_BGW_BeHurt += _onHurt;
            _global.Evt_BGW_OnSkillValidAttackFrameEnded += _onFrameEnd;
            _globalSubscribed = true;
            A11yLog.Info("[AttackAlert] ✅ 全局事件订阅完成（起手/命中/攻击帧结束）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 全局订阅失败: {ex.Message}");
        }
    }

    /// <summary>刷新单位级预警订阅：新敌人订阅、消失的退订（2 秒节流）。</summary>
    static void RefreshUnitSubs()
    {
        var now = Environment.TickCount;
        if (now - _lastUnitScanMs < UNIT_SCAN_INTERVAL_MS) return;
        _lastUnitScanMs = now;

        if (!GameState.IsInGame) return;

        List<AActor> enemies;
        try { enemies = WorldEntityScanner.GetEnemyActors(); }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 敌人枚举异常: {ex.Message}");
            return;
        }

        var alive = new HashSet<long>();
        foreach (var actor in enemies)
        {
            long key = KeyOf(actor);
            if (key == 0) continue;
            alive.Add(key);
            if (!_unitSubs.ContainsKey(key)) SubscribeUnit(actor, key);
        }

        foreach (var deadKey in _unitSubs.Keys.Where(k => !alive.Contains(k)).ToList())
            UnsubscribeUnit(deadKey);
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
                    => OnWarnBegin(sub, fromId, groupId, notifyId, weaponIdx, hitLv, dir, duration, notifyBeginTime);
                sub.OnEnd = (fromId, notifyInstId) => OnWarnEnd(sub, fromId, notifyInstId);
                col.Evt_AttackWarnningCheckBegin += sub.OnBegin;
                col.Evt_AttackWarnningCheckEnd += sub.OnEnd;
            }
            _unitSubs[key] = sub;
            A11yLog.Info($"[AttackAlert] 📡 订阅单位: {sub.Name}（预警事件集合 {(col != null ? "就绪" : "无")}）");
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
        A11yLog.Info($"[AttackAlert] 📴 退订单位: {sub.Name}");
    }

    // ── 全局事件回调 ──────────────────────────────────────────

    static void OnUnitCastSkill(AActor actor, int skillId)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (ReferenceEquals(actor, player)) return;   // 玩家自己的技能不记
            var name = EnemyTracker.ResolveEnemyName(actor);
            A11yLog.Info($"[AttackAlert] 🔥起手 t={Environment.TickCount} {name} 技能={skillId} 距离={DistanceToPlayer(actor)}m 锁定={DescribeLock(actor)}");
            AddPending(KeyOf(actor), name, skillId, isWarn: false);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 起手处理异常: {ex.Message}");
        }
    }

    static void OnWarnBegin(UnitSub sub, int fromId, int groupId, int notifyId, int weaponIdx,
        int hitLv, EHitActionDir dir, float duration, float notifyBeginTime)
    {
        try
        {
            if (!GameState.IsInGame) return;
            A11yLog.Info($"[AttackAlert] ⚠️预警开始 t={Environment.TickCount} {sub.Name} 距离={DistanceToPlayer(sub.Actor)}m 锁定={DescribeLock(sub.Actor)} 预警时长={duration:F2}s 通知起点={notifyBeginTime:F2}s 组={groupId} 通知ID={notifyId} 武器={weaponIdx} 打击等级={hitLv} 方向={dir}");
            AddPending(sub.Key, sub.Name, skill: -1, isWarn: true);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 预警开始处理异常: {ex.Message}");
        }
    }

    static void OnWarnEnd(UnitSub sub, int fromId, int notifyInstId)
    {
        try
        {
            if (!GameState.IsInGame) return;
            A11yLog.Info($"[AttackAlert] ⚠️预警结束 t={Environment.TickCount} {sub.Name} 通知ID={notifyInstId}");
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
            long key = KeyOf(attacker);
            var now = Environment.TickCount;

            // 找该攻击者最早的未配对条目
            var idx = -1;
            var bestT0 = long.MaxValue;
            for (int i = 0; i < _pending.Count; i++)
            {
                if (_pending[i].Key == key && _pending[i].Value.T0 < bestT0)
                {
                    bestT0 = _pending[i].Value.T0;
                    idx = i;
                }
            }

            if (idx >= 0)
            {
                var p = _pending[idx].Value;
                _pending.RemoveAt(idx);
                A11yLog.Info($"[AttackAlert] 💥命中配对 t={now} {p.Name} 技能={p.Skill} {(p.IsWarn ? "预警" : "起手")}→命中={now - p.T0}ms 伤害={dmg}");
            }
            else
            {
                A11yLog.Info($"[AttackAlert] 💥命中(无配对) t={now} 攻击者={EnemyTracker.ResolveEnemyName(attacker)} 伤害={dmg} ← 该攻击前无起手/预警事件");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 命中配对异常: {ex.Message}");
        }
    }

    static void OnAttackFrameEnd(AActor attacker, int skillId)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || ReferenceEquals(attacker, player)) return;
            A11yLog.Info($"[AttackAlert] 🔚攻击帧结束 t={Environment.TickCount} {EnemyTracker.ResolveEnemyName(attacker)} 技能={skillId}");
        }
        catch { }
    }

    // ── 工具 ──────────────────────────────────────────────────

    static long KeyOf(AActor actor)
    {
        try { return actor.Address.ToInt64(); }
        catch { return 0; }
    }

    /// <summary>攻击者到玩家的直线距离（米，UE 单位 cm ÷ 100）。</summary>
    static string DistanceToPlayer(AActor actor)
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return "?";
            var pp = player.GetActorLocation();
            var ap = actor.GetActorLocation();
            double dx = ap.X - pp.X;
            double dy = ap.Y - pp.Y;
            double dz = ap.Z - pp.Z;
            return (Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0).ToString("F1");
        }
        catch { return "?"; }
    }

    /// <summary>攻击者当前锁定目标是否玩家（过滤"不是打玩家"的攻击用）。</summary>
    static string DescribeLock(AActor actor)
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(actor);
            if (target == null) return "无";
            if (player != null && ReferenceEquals(target, player)) return "玩家";
            return "其他";
        }
        catch { return "?"; }
    }

    static void AddPending(long key, string name, int skill, bool isWarn)
    {
        if (key == 0) return;
        // 同一攻击者只保留最近一条（新起手顶替旧起手）
        for (int i = _pending.Count - 1; i >= 0; i--)
            if (_pending[i].Key == key) _pending.RemoveAt(i);
        _pending.Add(new KeyValuePair<long, Pending>(key,
            new Pending { Name = name, Skill = skill, T0 = Environment.TickCount, IsWarn = isWarn }));
        PrunePending(force: false);
    }

    static void PrunePending(bool force)
    {
        var now = Environment.TickCount;
        if (!force && now - _lastPruneMs < PRUNE_INTERVAL_MS) return;
        _lastPruneMs = now;
        for (int i = _pending.Count - 1; i >= 0; i--)
            if (now - _pending[i].Value.T0 > PENDING_TTL_MS) _pending.RemoveAt(i);
        if (_pending.Count > 32) _pending.RemoveRange(0, _pending.Count - 32);
    }

    /// <summary>卸载/热重载：退订全部事件并清空状态（程序集复用，必须复位）。</summary>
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
        _global = null;
        _onCast = null;
        _onHurt = null;
        _onFrameEnd = null;
        _globalSubscribed = false;
        _lastUnitScanMs = 0;
        _lastPruneMs = 0;
    }
}
