using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;

namespace WkAccess.BM.Battle;

/// <summary>
/// 战斗伤害事件监听：订阅 BGW_EventCollection.Evt_BGW_BeHurt（游戏线程回调），
/// 转发给 BattleSpeaker（合并窗口播报）。
/// 信号验证结论（2026-08-04 实测）：BBC 行为卡事件（Evt_BBC_OnMonsterBeHurted /
/// OnPlayerBeHurted）在客户端不触发；Evt_BGW_BeHurt 双向覆盖：
///   被击者=玩家 → 受击；攻击者=玩家 → 打怪。
/// </summary>
public static class BattleDamageMonitor
{
    static BGW_EventCollection? _events;
    static bool _subscribed;

    /// <summary>尝试订阅（与 SceneMonitor/EnemyTracker 同模式，轮询驱动，防重）。</summary>
    public static void TryInit(UObject context)
    {
        if (_subscribed) return;
        try
        {
            _events = BGW_EventCollection.Get(context);
            if (_events == null) return;

            _events.Evt_BGW_BeHurt += OnBeHurt;
            _subscribed = true;
            A11yLog.Debug("[BattleDamageMonitor] ✅ 伤害事件订阅完成");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BattleDamageMonitor] 订阅失败: {ex.Message}");
        }
    }

    public static void Stop()
    {
        if (_events != null)
        {
            try
            {
                _events.Evt_BGW_BeHurt -= OnBeHurt;
            }
            catch { }
        }
        _events = null;
        _subscribed = false;
    }

    /// <summary>通用被伤害（主路）：被击者=玩家 → 受击；攻击者=玩家 → 打怪。dmg&lt;=0（格挡/无伤）跳过。</summary>
    static void OnBeHurt(AActor victim, AActor attacker, float dmg)
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            bool hasPlayer = player != null && !player.IsDestroyed;
            if (!hasPlayer) return;

            if (ReferenceEquals(victim, player))
            {
                BattleSpeaker.OnPlayerDamage((int)dmg);
                return;
            }
            if (ReferenceEquals(attacker, player))
            {
                BattleSpeaker.OnMonsterDamage((int)dmg, isDot: false);
            }
        }
        catch { }
    }
}
