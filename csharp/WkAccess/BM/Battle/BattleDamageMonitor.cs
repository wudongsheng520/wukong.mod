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

    /// <summary>秒怪开关（2026-08-11 用户需求：Ctrl+D 切换）。默认关闭 = 正常游戏；
    /// 开启后命中即秒（小怪/Boss/精英一律），跑图不被战斗耽误；关掉不跳剧情。</summary>
    public static bool OneHitKillEnabled;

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
                BattleSpeaker.OnMonsterDamage((int)dmg);
                TryOneHitKill(victim);
            }
        }
        catch { }
    }

    /// <summary>一棍秒怪（2026-08-11 用户需求：跑图效率）：命中即把目标血量归零，
    /// 小怪/Boss/精英一律秒（用户定稿"一棍下去就秒了"，不分敌种）。
    /// 原理：BGUSetAttrValue 设 Hp=0 → 游戏血量判定自动触发死亡。教学序章不生效。
    /// Ctrl+D 开关（OneHitKillEnabled）——关闭时完全正常游戏（不跳剧情）。</summary>
    static void TryOneHitKill(AActor victim)
    {
        try
        {
            if (!OneHitKillEnabled) return;
            if (GameState.IsTutorialMap) return;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(victim);
            if (bar == null || bar.IsDead) return;
            BGUFunctionLibraryCS.BGUSetAttrValue(victim, EBGUAttrFloat.Hp, 0f);
            A11yLog.Info($"[OneHitKill] 秒杀: {victim.GetName()}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[OneHitKill] 异常: {ex.Message}");
        }
    }
}
