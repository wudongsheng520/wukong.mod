using System.Threading;
using b1.EventDelDefine;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 攻击预警提示音（Phase 1 · 响铃版 + 学习器）。
///
/// 信号（Phase 0 探针实锤，全部客户端触发）：
///   1) 全局 Evt_BGW_UnitCastSkillSuccess(attacker, skillId) —— 怪物起手放技能
///   2) 单位级 Evt_AttackWarnningCheckBegin/End —— 游戏自带攻击预警（红光）开始/结束
///   3) 全局 Evt_BGW_BeHurt —— 命中时刻（学习器数据源）
///   4) 全局 Evt_BGW_OnSkillValidAttackFrameEnded —— 攻击判定结束（取消落空的挂起铃）
///
/// 时序方案（探针结论：预警窗口太短 16~266ms，盲人反应需 300~500ms，不能直接当提示音）：
///   - 学习器：按（怪物ResID/类名 + 技能ID）记录"起手→命中"实测时长（EMA α=0.35，离群拒绝），
///     持久化 attack-timings.json（JSONL，防抖 5s 落盘 + Stop 强制保存）。
///   - 起手事件（锁定目标=玩家）：有学习数据 → 命中前 LEAD_MS 响"躲"音（高频短促）；
///     无数据 → 起手立即响"注意"音（低频，宁早勿晚兜底）。
///   - 预警事件：只做标记；若该攻击没有挂起记录（订阅后第一招等）→ 立即响"注意"音。
///   - 命中事件：学习并作废该攻击未响的铃（已被打中，铃无意义）；连招多段只学第一段。
///   - 攻击帧结束：作废该攻击者所有未响的挂起铃（落空/被断）。
///
/// 单位级订阅防抖（探针发现：血条状态闪烁会导致枚举忽有忽无、反复退订重订）：
///   起手事件回调里对攻击者按需订阅 + 周期扫描补充 + 连续 UNSUB_GRACE 次缺席才退订。
///
/// 响铃调度：50ms 周期定时器（线程池）→ 全部状态操作回游戏线程，无锁。
/// 多攻击者：350ms 内到点的铃合并（SpatialBeep 单声道，最紧急优先）。
/// </summary>
public static class AttackAlertMonitor
{
    // ── 开关与参数 ──
    /// <summary>提示音总开关（Ctrl+G）。默认开启。</summary>
    public static volatile bool Enabled = true;
    /// <summary>提前量：命中前多少毫秒响"躲"音（盲人生理反应 300~500ms）。</summary>
    public const int LEAD_MS = 500;

    // ── 全局订阅（BGW_EventCollection 单例，与 BattleDamageMonitor 同模式）────────
    static BGW_EventCollection? _global;
    static BGW_EventCollection.Del_BGW_UnitCastSkillSuccess? _onCast;
    static Del_Void_ActorActorFloat? _onHurt;
    static Del_BGW_OnSkillValidAttackFrameEnded? _onFrameEnd;
    static bool _globalSubscribed;

    // ── 单位级预警订阅簿（key = actor.Address 原生指针）────────
    sealed class UnitSub
    {
        public long Key;
        public AActor Actor = null!;
        public BUS_GSEventCollection? Col;
        public Del_AttackWarnningCheckBegin? OnBegin;
        public Del_AttackWarnningCheckEnd? OnEnd;
        public string Name = "?";
        public int MissCount;   // 连续缺席计数（防抖退订）
    }
    static readonly Dictionary<long, UnitSub> _unitSubs = new();
    static long _lastUnitScanMs;

    // ── 挂起攻击（一次起手一条；连招多段命中不重复响铃）────────
    sealed class PendingAttack
    {
        public long Key;          // attacker.Address
        public AActor? Actor;     // 响铃时算方位（可能已销毁 → 空判）
        public string Name = "?";
        public int Skill = -1;
        public long TCast;        // 起手 tick
        public long TWarn = -1;   // 预警 tick（-1 = 该攻击无预警事件）
        public long BeepAt = -1;  // 计划响铃 tick
        public int BeepKind;      // 0=未响 1=注意 2=躲 9=已作废/已合并
        public bool Learned;      // 是否用学习数据调度
        public bool Consumed;     // 已处理第一次命中（连招后续段不再学习）
    }
    static readonly List<PendingAttack> _pending = new();

    // ── 学习库：resId/类名_技能ID → 起手→命中毫秒 ────────
    sealed class TimingEntry
    {
        public int N;       // 累计样本数
        public float Ms;    // EMA 均值（毫秒）
    }
    static readonly Dictionary<string, TimingEntry> _timings = new();
    static bool _timingsLoaded;
    static long _lastSaveMs;

    // ── 调度定时器 ──
    static Timer? _schedTimer;

    const int UNIT_SCAN_INTERVAL_MS = 3000;   // 订阅扫描节流
    const int UNSUB_GRACE = 3;                // 连续 3 次扫描缺席才退订
    const int PENDING_TTL_MS = 8000;          // 起手 8 秒无结果 → 丢弃
    const int HIT_WINDOW_MS = 5000;           // 命中与起手的最大间隔
    const int COALESCE_MS = 350;              // 多攻击者响铃合并窗口
    const int LEARN_MIN_MS = 300;             // 学习样本下限（过滤异常快）
    const int LEARN_MAX_MS = 4000;            // 学习样本上限（过滤异常慢）
    const int SAVE_DEBOUNCE_MS = 5000;        // 学习库落盘防抖

    // ════════════════ 生命周期 ════════════════

    /// <summary>尝试订阅（SceneMonitor.OnTick 轮询驱动，内部防重 + 节流）。</summary>
    public static void TryInit(UObject context)
    {
        try
        {
            EnsureTimingsLoaded();
            SubscribeGlobal(context);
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
        try { _schedTimer?.Dispose(); } catch { }
        _schedTimer = null;
        SaveTimingsNow();
        _global = null;
        _onCast = null;
        _onHurt = null;
        _onFrameEnd = null;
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
            if (++kv.Value.MissCount >= UNSUB_GRACE) UnsubscribeUnit(kv.Key);
        }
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
                    => OnWarnBegin(sub, duration);
                sub.OnEnd = (fromId, notifyInstId) => { };
                col.Evt_AttackWarnningCheckBegin += sub.OnBegin;
                col.Evt_AttackWarnningCheckEnd += sub.OnEnd;
            }
            _unitSubs[key] = sub;
            A11yLog.Debug($"[AttackAlert] 📡 订阅单位: {sub.Name}（预警集合 {(col != null ? "就绪" : "无")}）");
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

            var name = EnemyTracker.ResolveEnemyName(actor);
            var idKey = TimingKeyOf(actor, skillId);

            // 新起手顶掉该攻击者旧的挂起攻击（含未响的旧铃）
            for (int i = _pending.Count - 1; i >= 0; i--)
                if (_pending[i].Key == key) _pending.RemoveAt(i);

            var p = new PendingAttack
            {
                Key = key,
                Actor = actor,
                Name = name,
                Skill = skillId,
                TCast = Environment.TickCount,
            };

            if (_timings.TryGetValue(idKey, out var e) && e.N >= 2)
            {
                // 有学习数据：命中前 LEAD_MS 响"躲"音
                long lead = Math.Max(0, (long)e.Ms - LEAD_MS);
                p.BeepAt = p.TCast + lead;
                p.Learned = true;
                if (lead <= 0) p.BeepAt = p.TCast + 1;   // 学习时长 ≤ 提前量：立即响（宁早勿晚）
            }
            else
            {
                // 无数据：起手即响"注意"音（宁早勿晚兜底；首次命中后即进入学习）
                p.BeepAt = p.TCast;
                p.Learned = false;
            }

            _pending.Add(p);
            A11yLog.Debug($"[AttackAlert] 🔥起手 {name} 技能={skillId} → {(p.Learned ? $"命中前{LEAD_MS}ms 响躲音（学习 {e.Ms:F0}ms）" : "立即响注意音（无数据）")}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 起手处理异常: {ex.Message}");
        }
    }

    static void OnWarnBegin(UnitSub sub, float duration)
    {
        try
        {
            if (!GameState.IsInGame) return;
            var now = Environment.TickCount;

            // 标记该单位最近一次挂起攻击的预警时刻
            bool hasPending = false;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (_pending[i].Key != sub.Key) continue;
                hasPending = true;
                if (_pending[i].TWarn < 0)
                {
                    _pending[i].TWarn = now;
                    break;
                }
            }

            // 无挂起记录的预警（订阅后第一招/起手被过滤）→ 立即响"注意"音兜底
            if (!hasPending)
                FireImmediate(sub.Actor, sub.Name, -1);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 预警开始处理异常: {ex.Message}");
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

            long key = KeyOf(attacker);
            if (key == 0) return;
            var now = Environment.TickCount;

            // 取该攻击者最近、未消费、窗口内的挂起攻击（连招多段共用一个起手）
            PendingAttack? p = null;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var cand = _pending[i];
                if (cand.Key != key || cand.Consumed) continue;
                long age = now - cand.TCast;
                if (age < 0 || age > HIT_WINDOW_MS) continue;
                p = cand;
                break;
            }

            if (p != null)
            {
                LearnTiming(attacker, p, now);
                p.Consumed = true;
                // 已被打中 → 未响的铃作废（响铃无意义）
                if (p.BeepKind == 0) p.BeepKind = 9;
                A11yLog.Debug($"[AttackAlert] 💥命中 {p.Name} 技能={p.Skill} 伤害={dmg} 起手→命中={now - p.TCast}ms");
            }
            else
            {
                A11yLog.Debug($"[AttackAlert] 💥命中(无挂起) {EnemyTracker.ResolveEnemyName(attacker)} 伤害={dmg}");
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

            // 攻击判定结束：还没响的挂起铃作废（攻击落空/被断）
            for (int i = 0; i < _pending.Count; i++)
            {
                var p = _pending[i];
                if (p.Key == key && p.BeepKind == 0) p.BeepKind = 9;
            }
            A11yLog.Debug($"[AttackAlert] 🔚攻击帧结束 {EnemyTracker.ResolveEnemyName(attacker)} 技能={skillId}");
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

    /// <summary>50ms 周期（游戏线程）：过期清理 + 到点响铃 + 近铃合并。</summary>
    static void Tick()
    {
        try
        {
            if (!GameState.IsInGame)
            {
                _pending.Clear();   // 离开游戏：挂起全部作废
                return;
            }
            var now = Environment.TickCount;

            // 过期清理
            for (int i = _pending.Count - 1; i >= 0; i--)
                if (now - _pending[i].TCast > PENDING_TTL_MS) _pending.RemoveAt(i);

            if (!Enabled) return;

            // 到点响铃
            for (int i = 0; i < _pending.Count; i++)
            {
                var p = _pending[i];
                if (p.BeepKind != 0 || p.BeepAt < 0 || now < p.BeepAt) continue;

                FireBeep(p);

                // 合并：350ms 内到点的其他铃吞掉（SpatialBeep 单声道，最紧急优先）
                for (int j = 0; j < _pending.Count; j++)
                {
                    var q = _pending[j];
                    if (q.BeepKind == 0 && q.BeepAt >= 0 && q.BeepAt - now <= COALESCE_MS)
                        q.BeepKind = 9;
                }
                break;   // 一轮最多响一声
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 调度异常: {ex.Message}");
        }
    }

    /// <summary>响一个挂起攻击的铃（游戏线程）。</summary>
    static void FireBeep(PendingAttack p)
    {
        p.BeepKind = p.Learned ? 2 : 1;
        var kind = p.BeepKind;
        try
        {
            // 守卫：攻击者活着、仍锁定玩家、无输入型 UI
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (p.Actor == null || p.Actor.IsDestroyed) return;
            var target = BGUFunctionLibraryCS.GetUnitLockTargetActor(p.Actor);
            if (target != null && !ReferenceEquals(target, player)) return;   // 目标换人 → 不响
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;

            var ap = p.Actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(p.Actor);

            if (SpatialBeep.IsReady)
            {
                if (kind == 2) SpatialBeep.PlayDodge(az, dist);
                else SpatialBeep.PlayAttention(az, dist);
            }
            else
            {
                // HRTF 未就绪 → TTS 兜底
                A11yTolk.Speak(kind == 2 ? "躲" : "注意", interrupt: true);
            }
            A11yLog.Info($"[AttackAlert] 🔊{(kind == 2 ? "躲" : "注意")}铃 {p.Name} 技能={p.Skill} 距离={dist:F1}m 学习={(p.Learned ? "是" : "否")}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AttackAlert] 响铃异常: {ex.Message}");
        }
    }

    /// <summary>立即响"注意"音（预警无挂起记录的兜底）。</summary>
    static void FireImmediate(AActor? actor, string name, int skill)
    {
        try
        {
            if (!Enabled) return;
            if (actor == null || actor.IsDestroyed) return;
            if (EnvironmentScanSpeaker.IsInputPageBlocked()) return;
            var ap = actor.GetActorLocation();
            double az = EnvironmentScanner.RecalcAzimuth(ap);
            double dist = DistanceToPlayerM(actor);
            if (SpatialBeep.IsReady) SpatialBeep.PlayAttention(az, dist);
            else A11yTolk.Speak("注意", interrupt: true);
            A11yLog.Info($"[AttackAlert] 🔊注意铃 {name} 技能={skill} 距离={dist:F1}m（预警兜底）");
        }
        catch { }
    }

    // ════════════════ 学习库 ════════════════

    static string TimingsPath =>
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "attack-timings.json");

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
                if (delta < e.Ms * 0.5f || delta > e.Ms * 1.6f)
                {
                    A11yLog.Debug($"[AttackAlert] 学习样本离群丢弃: {p.Name} 技能={p.Skill} {delta}ms（均值{e.Ms:F0}ms）");
                    return;
                }
            }

            e.Ms = e.N == 0 ? delta : e.Ms * 0.65f + delta * 0.35f;
            e.N++;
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
