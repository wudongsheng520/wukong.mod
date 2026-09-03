using System;
using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 击败播报（2026-09-03，方案 C：临时探针轮询演进，老师拍板）：
/// Boss/头目死亡 → 语音播报"已击败 xxx"；小怪静默（混战不吵）。
/// 检测：血条死亡边沿（hp≤0 或已销毁，不碰不可靠的 IsDead）——秒杀瞬间单位会掉出
/// "存活列表"，本模块维护关注列表（Address→actor）追查，掉出后直读血条确认死亡
/// （探针实锤：幽魂 hp 6.5%-&gt;0.0% 边沿；"活着却掉出列表"分支不播报）。
/// 频率自适应（老师要求）：战斗（CombatGate.IsActive）250ms 高频盯梢；非战斗降到 1000ms，
/// 逛图零负担（保留低频兜底：剧情强制战斗 CombatGate 可能未置位）。
/// 名字：死亡边沿优先用"关注时解析的名字快照"（死亡瞬间坐标兜底可能失效），actor 未销毁则刷新。
/// 顺带 A（老师决策：顺手看一眼）：订阅 BGW_EventCollection.Evt_BGW_UnitDead（string 参数），
/// 字符串打进日志，观察能否反查单位——能则将来升级事件驱动，查不出也不影响（C 已兜住）。
/// </summary>
public static class DefeatSpeaker
{
    /// <summary>高频轮询间隔（战斗中，毫秒）。</summary>
    const int POLL_BATTLE_MS = 250;
    /// <summary>低频轮询间隔（非战斗，毫秒）。</summary>
    const int POLL_IDLE_MS = 1000;

    static long _lastPollMs;

    // 延迟播报存活/代际（2026-09-03 修复"已击败"被击杀结算播报潮吞掉）：Stop 时作废延迟任务
    static volatile bool _alive = true;
    static int _speechGen;

    // 关注表：仅 Boss/头目（Address → actor 引用，秒杀掉出列表后仍可直读血条）
    static readonly Dictionary<long, AActor> _watched = new();
    // 上次状态：死亡边沿判定 + 名字快照（死亡瞬间坐标兜底可能失效，用快照保底）
    static readonly Dictionary<long, (float Hp, bool Dead, string Name)> _last = new();

    static BGW_EventCollection? _global;
    static BGW_EventCollection.Del_BGW_Void_String? _onUnitDead;
    static bool _subscribed;

    /// <summary>初始化（顺手 A）：订阅 Evt_BGW_UnitDead 打 string 日志，探查参数语义。</summary>
    public static void TryInit(UObject context)
    {
        _alive = true;   // 热重载复位存活标志（延迟播报任务据此放弃）
        if (_subscribed) return;
        try
        {
            _global = BGW_EventCollection.Get(context);
            if (_global == null) return;
            _onUnitDead = OnUnitDeadLog;
            _global.Evt_BGW_UnitDead += _onUnitDead;
            _subscribed = true;
            A11yLog.Info("[DefeatSpeaker] ✅ 已订阅 Evt_BGW_UnitDead（探查 string 参数语义）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatSpeaker] 订阅失败: {ex.Message}");
        }
    }

    /// <summary>Evt_BGW_UnitDead 回调（顺手 A）：string 内容打进日志，观察能否反查单位。</summary>
    static void OnUnitDeadLog(string s)
    {
        try { A11yLog.Info($"[DefeatSpeaker] 🧪 Evt_BGW_UnitDead string=\"{s}\""); }
        catch { }
    }

    /// <summary>热重载退订 + 清空关注表。</summary>
    public static void Stop()
    {
        if (_subscribed && _global != null && _onUnitDead != null)
        {
            try { _global.Evt_BGW_UnitDead -= _onUnitDead; } catch { }
        }
        _subscribed = false;
        _global = null;
        _onUnitDead = null;
        _watched.Clear();
        _last.Clear();
        _lastPollMs = 0;
        _alive = false;    // 作废挂起的延迟播报（防卸载后残留开口）
        _speechGen++;      // 代际 +1：所有在途延迟播报据此放弃
    }

    /// <summary>Boss/头目死亡边沿监控（游戏线程调用；节流自适应战斗态）。</summary>
    public static void Poll()
    {
        try
        {
            int now = Environment.TickCount;
            int interval = CombatGate.IsActive ? POLL_BATTLE_MS : POLL_IDLE_MS;
            if (now - _lastPollMs < interval) return;
            _lastPollMs = now;

            // 强制枚举"当前 hp>0"的敌人（实时，非缓存），同时刷新全局缓存
            var alive = WorldEntityScanner.GetEnemyActors(cached: false);
            var aliveKeys = new HashSet<long>();

            foreach (var unit in alive)
            {
                if (unit == null || unit.IsDestroyed) continue;
                var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(unit);
                if (bar == null) continue;
                // 只关注 Boss/头目（"已击败"提示的对象；小怪太吵）
                if (bar.BarType != BtlShare.EBGUBloodBarType.BossBar && bar.BarType != BtlShare.EBGUBloodBarType.EliteBar)
                    continue;

                long key;
                try { key = unit.Address.ToInt64(); } catch { continue; }
                aliveKeys.Add(key);
                _watched[key] = unit;

                float hp = bar.BloodBarPercent;
                string name = EnvironmentScanner.ResolveUnitName(unit, out _);   // 名字快照（死亡瞬间可能拿不到定位）
                _last[key] = (hp, bar.IsDead, name);
            }

            // 追查"掉出存活列表"的 Boss/头目：秒杀后 hp 归零被过滤出列表，但 actor 可能还没销毁，
            // 直接读其血条确认死亡（防漏抓）。
            foreach (var kv in _watched.ToList())
            {
                if (aliveKeys.Contains(kv.Key)) continue;
                var actor = kv.Value;
                bool destroyed = actor == null || actor.IsDestroyed;

                if (!_last.TryGetValue(kv.Key, out var prev))
                {
                    _watched.Remove(kv.Key);
                    continue;
                }

                float hp = 0f;
                bool dead = true;
                if (actor != null && !actor.IsDestroyed)
                {
                    var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
                    if (bar != null) { hp = bar.BloodBarPercent; dead = bar.IsDead; }
                }

                bool prevAlive = prev.Hp > 0f && !prev.Dead;
                bool nowDead = destroyed || hp <= 0f || dead;
                if (prevAlive && nowDead)
                {
                    // 死亡边沿 → 播报。名字优先快照；actor 未销毁则尝试刷新（"怪物"说明刷新失败，保留快照）
                    string name = prev.Name;
                    if (actor != null && !actor.IsDestroyed)
                    {
                        try
                        {
                            var fresh = EnvironmentScanner.ResolveUnitName(actor, out _);
                            if (fresh != "怪物") name = fresh;
                        }
                        catch { }
                    }
                    if (name == "怪物" || name == "NPC") name = "头目";   // 名字都没解析出来，退而求其次
                    string speakText = $"已击败 {name}";
                    A11yLog.Info($"[DefeatSpeaker] 已击败 {name} (hp {prev.Hp:P1}->{hp:P1})");
                    // 延迟 2.5s 播报（2026-09-03 修复）：击杀瞬间"等级提升/获得灵魄/掉落"播报潮全用
                    // interrupt 互相抢断，立即播会被挤掉。等结算播报潮过去再出声，确保"已击败"完整。
                    int gen = ++_speechGen;
                    System.Threading.Tasks.Task.Run(async () =>
                    {
                        try
                        {
                            await System.Threading.Tasks.Task.Delay(2500);
                            if (gen != _speechGen || !_alive) return;   // 被新播报顶替 / mod 卸载 → 放弃
                            FThreading.RunOnGameThread(() => A11yTolk.Speak(speakText, interrupt: true));
                        }
                        catch { }
                    });
                }

                _watched.Remove(kv.Key);
                _last.Remove(kv.Key);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatSpeaker] 轮询异常: {ex.Message}");
        }
    }
}