using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 世界实体全量枚举（2026-08-10 起统一使用 UWorld 官方 GetAllActorsOfClassList 枚举）：
/// 怪物/Boss 按 BUC_UnitBarInfoData（BarType ∈ Boss/Enemy/Elite）过滤，
/// 交互物按 BUC_InteractData 过滤，土地庙按 BGURebirthPointBase 过滤。
/// 2026-08-28：任务 NPC 兼挂血条+交互组件时（如马面），同时进敌人与交互物两列表，
/// 右键交互扫描与下十字怪物扫描都能扫到。
/// 之前用 ECS 反射枚举（BGW_ECSWorld → EntityManager → Archetype → Chunk）不稳定会漏单位，
/// 官方枚举每次稳定全量（探针实锤：ECS 282/275 实体时有时无，牯护院 EliteBar 扫不到）。
/// </summary>
public static class WorldEntityScanner
{
    // ── 三合一枚举 + 场景缓存（2026-08-27 性能优化，老师方案）──
    // 一次 GetAllActorsOfClassList 分流收集三类目标（交互物/敌人/土地庙），缓存供多个
    // 消费者共享——之前每个调用方各自全量枚举：CombatGate 兜底 2s、AttackAlertMonitor 3s、
    // RebirthPointLibrary 20s 各一遍，菜单翻站还一次枚举两遍。
    // cached=true 用缓存（陈旧度 ≤ 最近一次强制枚举，由 3s 战斗订阅周期刷新）；
    // cached=false（默认）强制重新枚举（按键扫描/战斗订阅要最新）并刷新缓存。
    // 场景切换（进图/传送）由 SceneMonitor 调 InvalidateCache 失效。
    static List<AActor>? _cacheInteractables;
    static List<AActor>? _cacheEnemies;
    static List<AActor>? _cacheLandmarks;
    static string? _cacheMapName;
    static bool _cacheValid;

    /// <summary>场景切换（进图/传送落地）时调用：缓存失效，下次枚举重建。</summary>
    public static void InvalidateCache()
    {
        _cacheValid = false;
        _cacheMapName = null;
        _cacheInteractables = null;
        _cacheEnemies = null;
        _cacheLandmarks = null;
    }

    /// <summary>确保缓存有效（一次全量枚举按组件分流三类；跨图保护：地图名变化自动失效）。</summary>
    static void EnsureCache(bool cached)
    {
        if (cached && _cacheValid && _cacheEnemies != null) return;
        string mapName = "";
        try { mapName = WkUtils.GetWorld()?.GetName() ?? ""; } catch { }
        if (cached && _cacheValid && _cacheEnemies != null && _cacheMapName == mapName) return;

        var interactables = new List<AActor>();
        var enemies = new List<AActor>();
        var landmarks = new List<AActor>();
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null)
            {
                A11yLog.Debug("[WorldEntityScanner] World 不可用");
            }
            else
            {
                var actors = world.GetAllActorsOfClassList<AActor>();
                if (actors == null)
                {
                    A11yLog.Debug("[WorldEntityScanner] GetAllActorsOfClassList 不可用");
                }
                else
                {
                    // 排除玩家自己（玩家单位也有数据组件，不属于"可交互物"/敌人）
                    var playerPawn = WkUtils.GetControlledPawn();
                    bool HasPlayerPawn() => playerPawn != null && !playerPawn.IsDestroyed;

                    foreach (var actor in actors)
                    {
                        if (actor == null || actor.IsDestroyed) continue;
                        if (HasPlayerPawn() && ReferenceEquals(actor, playerPawn)) continue;

                        // 土地庙：地标导航专用（交互物扫描也排除它，归左键导航）
                        if (actor as BGURebirthPointBase != null) { landmarks.Add(actor); continue; }

                        // 敌人：血条组件 + BarType ∈ Boss/Enemy/Elite（站桩可扫）。
                        // 尸体判定用血量（2026-08-11 修复）：血条"死"标志不可靠（实测误报两次：
                        // 广智战前状态、玩家死亡重置都会把活怪标成"死"），用 IsDead 过滤会把战前
                        // 状态的活怪从全量扫描里漏掉。真尸体血量归零同样被过滤；活怪血量 >0 必扫到。
                        var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
                        if (bar != null && bar.BloodBarPercent > 0f)
                        {
                            var bt = bar.BarType;
                            if (bt == BtlShare.EBGUBloodBarType.BossBar ||
                                bt == BtlShare.EBGUBloodBarType.EnemyBar ||
                                bt == BtlShare.EBGUBloodBarType.EliteBar)
                            {
                                enemies.Add(actor);
                                // 任务 NPC（如马面，EnemyBar）兼挂交互组件时并入交互物列表供右键扫描；
                                // BossBar/EliteBar 是 boss/精英，归下键怪物扫描，不进右键交互物（2026-09-05 修虎先锋误报）
                                if (bt == BtlShare.EBGUBloodBarType.EnemyBar)
                                {
                                    var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                                    if (idata != null && idata.InteractiveUnitCommDesc != null) interactables.Add(actor);
                                }
                                continue;
                            }
                        }

                        // 交互物：有 BUC_InteractData 组件
                        var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                        if (data != null && data.InteractiveUnitCommDesc != null) interactables.Add(actor);
                    }
                }
            }
            A11yLog.Debug($"[WorldEntityScanner] 枚举分流: 交互物 {interactables.Count} / 敌人 {enemies.Count} / 土地庙 {landmarks.Count}");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[WorldEntityScanner] 枚举异常: {ex.Message}");
        }

        _cacheInteractables = interactables;
        _cacheEnemies = enemies;
        _cacheLandmarks = landmarks;
        _cacheMapName = mapName;
        _cacheValid = true;
    }

    /// <summary>枚举所有带 BUC_InteractData 组件的交互物 actor（cached=true 用场景缓存，默认强制最新）。
    /// 2026-08-10：与怪物扫描同步改用 UWorld 官方枚举（GetAllActorsOfClassList），
    /// 不再反射 ECS 内部结构（ECS 枚举已实锤不稳定会漏单位）。</summary>
    public static List<AActor> GetInteractableActors(bool cached = false)
    {
        EnsureCache(cached);
        return _cacheInteractables ?? new List<AActor>();
    }

    /// <summary>枚举所有敌人/Boss actor（全量，静默站桩也能扫到；cached=true 用场景缓存，默认强制最新）。</summary>
    /// <remarks>
    /// 过滤条件：有 BUC_UnitBarInfoData（战斗单位）且 BarType ∈ {BossBar, EnemyBar, EliteBar}。
    /// 站桩怪物同样有血条组件（只是血条 UI 不显示），因此无需进入战斗。
    /// 2026-08-10 修复：改用 UWorld 官方全量枚举（GetAllActorsOfClassList）替代 ECS 反射枚举——
    /// 探针实锤 ECS ArchList 枚举不稳定（同一位置两次枚举实体数 282/275，牯护院 EliteBar 时有时无，
    /// 导致"怪物就在眼前却扫不到"）；World Actor 枚举每次稳定抓到全部单位（含 Boss/精英）。
    /// </remarks>
    public static List<AActor> GetEnemyActors(bool cached = false)
    {
        EnsureCache(cached);
        return _cacheEnemies ?? new List<AActor>();
    }

    /// <summary>枚举所有土地庙（BGURebirthPointBase）actor，用于地标导航（cached=true 用场景缓存，默认强制最新）。
    /// 2026-08-10：统一改用 UWorld 官方枚举（与怪物/交互物扫描一致，ECS 反射枚举已弃用）。</summary>
    public static List<AActor> GetLandmarkActors(bool cached = false)
    {
        EnsureCache(cached);
        return _cacheLandmarks ?? new List<AActor>();
    }
}