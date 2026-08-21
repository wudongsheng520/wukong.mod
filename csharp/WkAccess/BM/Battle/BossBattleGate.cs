using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// Boss 战闸门（2026-08-21 用户需求）：Boss 战进行中禁用 左/上/右 三个辅助键，
/// 只保留下键（怪物扫描 + 锁定导航），避免战斗按键误触发辅助播报。
/// （LT 已无 mod 绑定——2026-08-21 交互物扫描/导航迁至右键，Boss 战中不涉及 LT；
///   LT+任意键组合静默是 XInputPoller 的独立机制，与 Boss 战无关，全天候生效。）
///
/// 检测信号（游戏官方口径，反编译实锤）：
///   BUC_UnitBarInfoData.PlayerInBossBattle —— 游戏每帧把玩家数据里的"是否 Boss 战"
///   （IsInBossBattle = HUD 顶部 Boss/头目 大血条正在显示）同步到每个战斗单位的血条数据上。
///   首选读玩家自己的该标志；读不到则退一步扫 Boss/头目单位上的 PlayerInBossBattle
///   或 IsInBattle（仇恨交战，游戏 BUS_UnitBarInfoComp.TickIsInBattle 每帧维护）。
///
/// 3 秒粘滞：Boss 转阶段/隐身短暂脱战不误恢复按键。游戏线程轮询（SceneMonitor.OnTick
/// 驱动，内部 1 秒节流）；IsActive 为 volatile，XInputPoller 轮询线程只读。
/// 进入/退出只写日志不播报——Boss 战开打正是要安静的时候，避免语音压住战斗音效。
/// </summary>
public static class BossBattleGate
{
    /// <summary>Boss 战进行中（volatile：XInputPoller 线程读，游戏线程写）。</summary>
    public static volatile bool IsActive;

    /// <summary>脱战粘滞时长（毫秒）：最后确认交战超过此时长才恢复按键。</summary>
    const int HYSTERESIS_MS = 3000;

    /// <summary>轮询节流（毫秒）：OnTick 每 2 秒驱动，节流后约 1 秒一次。</summary>
    const int POLL_INTERVAL_MS = 1000;

    static long _lastSeenInBattleMs;
    static long _lastPollMs;
    static bool _prevActive;

    /// <summary>游戏线程轮询（SceneMonitor.OnTick 调用，内部自带节流与异常保护）。</summary>
    public static void Poll()
    {
        var now = (long)Environment.TickCount;
        if (now - _lastPollMs < POLL_INTERVAL_MS) return;
        _lastPollMs = now;
        try
        {
            if (!GameState.IsInGame)
            {
                _lastSeenInBattleMs = 0;
                SetActive(false);
                return;
            }

            if (ReadBattleFlag())
            {
                _lastSeenInBattleMs = now;
                SetActive(true);
            }
            else if (IsActive && now - _lastSeenInBattleMs >= HYSTERESIS_MS)
            {
                SetActive(false);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BossBattleGate] 轮询异常: {ex.Message}");
        }
    }

    /// <summary>场景切换复位（PreLoadMap 时调用）：防 Boss 战标志跨图残留导致按键长期禁用。</summary>
    public static void Reset()
    {
        _lastSeenInBattleMs = 0;
        _lastPollMs = 0;
        SetActive(false);
    }

    /// <summary>读"是否 Boss 战"标志：首选玩家自己的血条数据，兜底扫 Boss/头目单位。</summary>
    static bool ReadBattleFlag()
    {
        // ① 玩家自己的 PlayerInBossBattle（游戏每帧同步，最省事）
        var player = WkUtils.GetControlledPawn();
        if (player != null && !player.IsDestroyed)
        {
            var playerBar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(player);
            if (playerBar != null && playerBar.PlayerInBossBattle) return true;
        }

        // ② 兜底：玩家数据读不到时，扫现有怪物枚举里的 Boss/头目单位。
        //    PlayerInBossBattle 全局同源（任意单位带真即为 Boss 战）；
        //    IsInBattle（仇恨交战）只认 Boss/头目——小怪混战不触发禁用（用户口径：只管 Boss 战）。
        foreach (var actor in WorldEntityScanner.GetEnemyActors())
        {
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar == null) continue;
            if (bar.PlayerInBossBattle) return true;
            if (bar.IsInBattle &&
                (bar.BarType == BtlShare.EBGUBloodBarType.BossBar ||
                 bar.BarType == BtlShare.EBGUBloodBarType.EliteBar))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>闸门状态切换（只写日志，不播报——战斗中保持安静）。进入时释放导航资源。</summary>
    static void SetActive(bool active)
    {
        if (active == _prevActive) return;
        _prevActive = IsActive = active;
        if (active)
        {
            A11yLog.Info("[BossBattleGate] ⚔️ 进入 Boss 战：禁用 左/上/右 辅助键（下键保留）");
            // 开战瞬间清理：退出剧情菜单/传送确认、松开建筑/交互/剧情锁（左/右/上 发起的导航），
            // 只留下键的怪物锁——避免"锁着东西却没按键能解锁"的卡死。
            NavMenu.ReleaseForBossBattle();
        }
        else
        {
            A11yLog.Info("[BossBattleGate] 🕊️ Boss 战结束：恢复 左/上/右 辅助键");
        }
    }
}
