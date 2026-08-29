using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 战斗闸门（2026-08-21 用户需求，同日扩展）：玩家进入战斗期间禁用 左/上/右 三个辅助键，
/// 只保留下键（怪物扫描 + 锁定导航），避免战斗按键误触发辅助播报。
/// 覆盖两类战斗：Boss/头目战（PlayerInBossBattle）与普通小怪混战（IsInBattle）。
/// LT 已无 mod 绑定（交互物扫描/导航迁至右键）；LT+任意键组合静默是 XInputPoller 的
/// 独立机制，与战斗闸门无关、全天候生效。
///
/// 检测信号（游戏官方口径，反编译实锤 + docs/idea/hud-system-analysis.md）：
///   BUC_UnitBarInfoData.IsInBattle —— 每个战斗单位"仇恨交战"标志，游戏每帧维护
///   （BUS_UnitBarInfoComp.TickIsInBattle，OnUIPageTickImpl 内调用），小怪/Boss 同源。
///   BUC_UnitBarInfoData.PlayerInBossBattle —— 游戏每帧把玩家数据里的"是否 Boss 战"
///   （IsInBossBattle = HUD 顶部 Boss/头目 大血条正在显示）同步到每个战斗单位的血条数据上。
///   首选读玩家自己的标志；读不到则退一步扫场上怪物（WorldEntityScanner.GetEnemyActors，
///   已过滤尸体）：PlayerInBossBattle 任意单位带真 = Boss 战；IsInBattle 任意单位（含
///   EnemyBar 小怪）带真 = 普通交战。
///
/// 3 秒粘滞：脱战/仇恨丢失短暂抖动不误恢复按键（Boss 转阶段、小怪拉脱都覆盖）。
/// 2026-08-22：进入战斗不再终止导航——NavMenu 只退菜单（OnCombatStarted），
/// RouteFollower 跟随循环看到本闸自行整轮静默（线程保活），脱战自动续上。
/// 游戏线程轮询（SceneMonitor.OnTick 驱动，内部 1 秒节流）；IsActive 为 volatile，
/// XInputPoller 轮询线程只读。进入/退出只写日志不播报——战斗正是要安静的时候。
/// </summary>
public static class CombatGate
{
    /// <summary>战斗进行中（volatile：XInputPoller 线程读，游戏线程写）。</summary>
    public static volatile bool IsActive;

    /// <summary>当前战斗层级（日志区分用）。</summary>
    enum CombatKind { None, Boss, Regular }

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
                SetActive(false, CombatKind.None);
                return;
            }

            var kind = ReadCombatKind();
            if (kind != CombatKind.None)
            {
                _lastSeenInBattleMs = now;
                SetActive(true, kind);
            }
            else if (IsActive && now - _lastSeenInBattleMs >= HYSTERESIS_MS)
            {
                SetActive(false, CombatKind.None);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[CombatGate] 轮询异常: {ex.Message}");
        }
    }

    /// <summary>场景切换复位（PreLoadMap 时调用）：防交战标志跨图残留导致按键长期禁用。</summary>
    public static void Reset()
    {
        _lastSeenInBattleMs = 0;
        _lastPollMs = 0;
        SetActive(false, CombatKind.None);
    }

    /// <summary>读当前交战状态：Boss 战 / 普通小怪战 / 无。</summary>
    static CombatKind ReadCombatKind()
    {
        // ① 玩家自己的血条数据（游戏每帧维护，最省事）：
        //    PlayerInBossBattle = Boss/头目战；IsInBattle = 普通交战（小怪仇恨同样置位）。
        var player = WkUtils.GetControlledPawn();
        if (player != null && !player.IsDestroyed)
        {
            var playerBar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(player);
            if (playerBar != null)
            {
                if (playerBar.PlayerInBossBattle) return CombatKind.Boss;
                if (playerBar.IsInBattle) return CombatKind.Regular;
            }
        }

        // ② 兜底：玩家数据读不到时，扫场上怪物（GetEnemyActors 已过滤尸体）。
        //    PlayerInBossBattle 全局同源（任意单位带真即为 Boss 战）；
        //    IsInBattle 不再区分血条类型——任意活怪（含 EnemyBar 小怪）带真即普通交战
        //    （2026-08-21 用户需求：小怪混战同样禁键）。
        foreach (var actor in WorldEntityScanner.GetEnemyActors(cached: true))
        {
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar == null) continue;
            if (bar.PlayerInBossBattle) return CombatKind.Boss;
            if (bar.IsInBattle) return CombatKind.Regular;
        }
        return CombatKind.None;
    }

    /// <summary>闸门状态切换（只写日志，不播报——战斗中保持安静）。进入时退菜单，导航保留自行暂停。</summary>
    static void SetActive(bool active, CombatKind kind)
    {
        if (active == _prevActive) return;
        _prevActive = IsActive = active;
        if (active)
        {
            A11yLog.Info(kind == CombatKind.Boss
                ? "[CombatGate] ⚔️ 进入 Boss 战：禁用 左/上/右 辅助键（下键保留）"
                : "[CombatGate] ⚔️ 进入战斗（小怪）：禁用 左/上/右 辅助键（下键保留）");
            // 开战瞬间：退出剧情菜单/传送确认（左/上/右 已静默，菜单留着也无法操作）。
            // 四个锁槽与导航全部保留（2026-08-22 改版）——RouteFollower 跟随循环检测本闸
            // 自行整轮静默（线程保活），脱战（3 秒粘滞）后自动续上，无需重新呼菜单。
            NavMenu.OnCombatStarted();
        }
        else
        {
            A11yLog.Info("[CombatGate] 🕊️ 战斗结束：恢复 左/上/右 辅助键");
        }
    }
}
