using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 世界实体全量枚举（2026-08-10 起统一使用 UWorld 官方 GetAllActorsOfClassList 枚举）：
/// 怪物/Boss 按 BUC_UnitBarInfoData（BarType ∈ Boss/Enemy/Elite）过滤，
/// 交互物按 BUC_InteractData 过滤，土地庙按 BGURebirthPointBase 过滤。
/// 之前用 ECS 反射枚举（BGW_ECSWorld → EntityManager → Archetype → Chunk）不稳定会漏单位，
/// 官方枚举每次稳定全量（探针实锤：ECS 282/275 实体时有时无，牯护院 EliteBar 扫不到）。
/// </summary>
public static class WorldEntityScanner
{

    /// <summary>枚举所有带 BUC_InteractData 组件的交互物 actor（全量，含远处）。
    /// 2026-08-10：与怪物扫描同步改用 UWorld 官方枚举（GetAllActorsOfClassList），
    /// 不再反射 ECS 内部结构（ECS 枚举已实锤不稳定会漏单位）。</summary>
    public static List<AActor> GetInteractableActors()
    {
        var result = new List<AActor>();
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null)
            {
                A11yLog.Debug("[WorldEntityScanner] World 不可用");
                return result;
            }
            var actors = world.GetAllActorsOfClassList<AActor>();
            if (actors == null)
            {
                A11yLog.Debug("[WorldEntityScanner] GetAllActorsOfClassList 不可用");
                return result;
            }

            // 排除玩家自己（玩家单位也有交互数据组件，不属于"可交互物"）
            var playerPawn = WkUtils.GetControlledPawn();
            bool HasPlayerPawn() => playerPawn != null && !playerPawn.IsDestroyed;

            foreach (var actor in actors)
            {
                if (actor == null || actor.IsDestroyed) continue;
                if (HasPlayerPawn() && ReferenceEquals(actor, playerPawn)) continue;
                // 组件判断：有 BUC_InteractData 才是交互物
                var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                if (data == null || data.InteractiveUnitCommDesc == null) continue;
                result.Add(actor);
            }
            A11yLog.Debug($"[WorldEntityScanner] World Actor 交互物: {result.Count}");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[WorldEntityScanner] 枚举异常: {ex.Message}");
        }
        return result;
    }

    /// <summary>枚举所有敌人/Boss actor（全量，静默站桩也能扫到）。</summary>
    /// <remarks>
    /// 过滤条件：有 BUC_UnitBarInfoData（战斗单位）且 BarType ∈ {BossBar, EnemyBar, EliteBar}。
    /// 站桩怪物同样有血条组件（只是血条 UI 不显示），因此无需进入战斗。
    /// 2026-08-10 修复：改用 UWorld 官方全量枚举（GetAllActorsOfClassList）替代 ECS 反射枚举——
    /// 探针实锤 ECS ArchList 枚举不稳定（同一位置两次枚举实体数 282/275，牯护院 EliteBar 时有时无，
    /// 导致"怪物就在眼前却扫不到"）；World Actor 枚举每次稳定抓到全部单位（含 Boss/精英）。
    /// </remarks>
    public static List<AActor> GetEnemyActors()
    {
        var result = new List<AActor>();
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null)
            {
                A11yLog.Debug("[WorldEntityScanner] World 不可用");
                return result;
            }
            var actors = world.GetAllActorsOfClassList<AActor>();
            if (actors == null)
            {
                A11yLog.Debug("[WorldEntityScanner] GetAllActorsOfClassList 不可用");
                return result;
            }

            var playerPawn = WkUtils.GetControlledPawn();
            bool HasPlayerPawn() => playerPawn != null && !playerPawn.IsDestroyed;

            foreach (var actor in actors)
            {
                if (actor == null || actor.IsDestroyed) continue;
                if (HasPlayerPawn() && ReferenceEquals(actor, playerPawn)) continue;

                var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
                if (bar == null) continue;
                // 尸体判定用血量（2026-08-11 修复）：血条"死"标志不可靠（实测误报两次：
                // 广智战前状态、玩家死亡重置都会把活怪标成"死"，见 导航方案 2026-08-10 定稿），
                // 用 IsDead 过滤会把战前状态的活怪从全量扫描里漏掉（"怪物就在眼前却扫不到"）。
                // 真尸体血量归零同样被过滤；活怪（哪怕被误标死）血量 >0 必被扫到。
                if (bar.BloodBarPercent <= 0f) continue;   // 尸体不再播报
                var bt = bar.BarType;
                if (bt != BtlShare.EBGUBloodBarType.BossBar &&
                    bt != BtlShare.EBGUBloodBarType.EnemyBar &&
                    bt != BtlShare.EBGUBloodBarType.EliteBar) continue;
                result.Add(actor);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[WorldEntityScanner] 敌人枚举异常: {ex.Message}");
        }
        return result;
    }

    /// <summary>枚举所有土地庙（BGURebirthPointBase）actor，用于地标导航。
    /// 2026-08-10：统一改用 UWorld 官方枚举（与怪物/交互物扫描一致，ECS 反射枚举已弃用）。</summary>
    public static List<AActor> GetLandmarkActors()
    {
        var result = new List<AActor>();
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return result;
            var actors = world.GetAllActorsOfClassList<AActor>();
            if (actors == null) return result;

            foreach (var actor in actors)
            {
                if (actor == null || actor.IsDestroyed) continue;
                if (actor as BGURebirthPointBase == null) continue;
                result.Add(actor);
            }
            A11yLog.Debug($"[WorldEntityScanner] World Actor 土地庙: {result.Count}");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[WorldEntityScanner] 土地庙枚举异常: {ex.Message}");
        }
        return result;
    }
}
