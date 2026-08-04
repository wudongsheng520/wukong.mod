using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using b1.ECS;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 世界实体全量枚举：遍历游戏 ECS（BGW_ECSWorld → EntityManager → Archetype → Chunk），
/// 按组件类型（BUC_InteractData）过滤，获得 20 米扫描所需的全部交互物 actor。
/// 游戏类型多为 internal，全程反射读取。仅在扫描按键时调用一次。
/// </summary>
public static class WorldEntityScanner
{
    static object? _world;

    /// <summary>获取 ECS 世界实例（优先 Get(WorldContext)，s_instance 反射兜底，缓存）。</summary>
    static object? GetEcsWorld()
    {
        if (_world != null) return _world;
        try
        {
            // 首选：GameInstanceSystemBase.Get(context)
            var world = WkUtils.GetWorld();
            if (world != null)
            {
                try
                {
                    var get = typeof(BGW_ECSWorld).GetMethod("Get",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                        null, new[] { typeof(UObject) }, null);
                    var w = get?.Invoke(null, new object[] { world });
                    if (w != null) { _world = w; return _world; }
                }
                catch { }
            }

            // 兜底：s_instance 静态数组
            var field = typeof(BGW_ECSWorld).GetField("s_instance",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            var instances = field?.GetValue(null) as IEnumerable;
            if (instances != null)
            {
                foreach (var w in instances)
                {
                    if (w != null) { _world = w; break; }
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[WorldEntityScanner] 获取 ECS World 失败: {ex.Message}");
        }
        return _world;
    }

    /// <summary>枚举全部 ECS 实体 actor（不做组件过滤，全量；调试/扫描蜘蛛导航用）。</summary>
    public static List<AActor> EnumAllEntities()
    {
        var result = new List<AActor>();
        try
        {
            var world = GetEcsWorld();
            if (world == null) return result;
            var worldType = world.GetType();
            var entMgr = ReadField(world, worldType, "EntMgr");
            if (entMgr == null) return result;
            var entMgrType = entMgr.GetType();
            var archList = ReadField(entMgr, entMgrType, "ArchList") as IEnumerable;
            int managerIdx = ReadInt(entMgr, entMgrType, "ManagerIdx");
            if (archList == null) return result;

            foreach (var arch in archList)
            {
                if (arch == null) continue;
                var archType = arch.GetType();
                int archIdx = ReadInt(arch, archType, "ArchIndex");
                var chunks = ReadField(arch, archType, "Chunks") as IEnumerable;
                if (chunks == null) continue;
                int ci = 0;
                foreach (var chunk in chunks)
                {
                    if (chunk == null) { ci++; continue; }
                    var chunkType = chunk.GetType();
                    int count = ReadInt(chunk, chunkType, "Count");
                    var isUsed = ReadField(chunk, chunkType, "IsUsed") as bool[];
                    var versions = ReadField(chunk, chunkType, "Versions") as int[];
                    if (isUsed == null) { ci++; continue; }
                    for (int i = 0; i < count && i < isUsed.Length; i++)
                    {
                        if (!isUsed[i]) continue;
                        try
                        {
                            var e = new Entity();
                            int version = versions != null && i < versions.Length ? versions[i] : 0;
                            e.SetChunkIndices(managerIdx, archIdx, ci, i, version);
                            var ref_ = new EntitySharedRef();
                            ref_.Set(e);
                            var actor = EntitySharedRefFuncLib.Actor(ref_);
                            if (actor != null && !actor.IsDestroyed) result.Add(actor);
                        }
                        catch { }
                    }
                    ci++;
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[WorldEntityScanner] 全量枚举异常: {ex.Message}");
        }
        return result;
    }

    /// <summary>枚举所有带 BUC_InteractData 组件的交互物 actor（全量，含远处）。</summary>
    public static List<AActor> GetInteractableActors()
    {
        var result = new List<AActor>();
        try
        {
            var world = GetEcsWorld();
            if (world == null)
            {
                A11yLog.Debug("[WorldEntityScanner] ECS World 不可用");
                return result;
            }

            var worldType = world.GetType();
            var entMgr = ReadField(world, worldType, "EntMgr");
            if (entMgr == null)
            {
                A11yLog.Debug("[WorldEntityScanner] EntMgr 不可用");
                return result;
            }
            var entMgrType = entMgr.GetType();
            var archList = ReadField(entMgr, entMgrType, "ArchList") as IEnumerable;
            int managerIdx = ReadInt(entMgr, entMgrType, "ManagerIdx");
            if (archList == null)
            {
                A11yLog.Debug("[WorldEntityScanner] ArchList 不可用");
                return result;
            }

            // 排除玩家自己（玩家单位也有交互数据组件，不属于"可交互物"）
            var playerPawn = WkUtils.GetControlledPawn();
            bool HasPlayerPawn() => playerPawn != null && !playerPawn.IsDestroyed;

            int archCount = 0, matchCount = 0;
            foreach (var arch in archList)
            {
                archCount++;
                if (arch == null) continue;
                var archType = arch.GetType();
                int archIdx = ReadInt(arch, archType, "ArchIndex");
                var chunks = ReadField(arch, archType, "Chunks") as IEnumerable;
                if (chunks == null) continue;

                int ci = 0;
                foreach (var chunk in chunks)
                {
                    if (chunk == null) { ci++; continue; }
                    var chunkType = chunk.GetType();
                    int count = ReadInt(chunk, chunkType, "Count");
                    var isUsed = ReadField(chunk, chunkType, "IsUsed") as bool[];
                    var versions = ReadField(chunk, chunkType, "Versions") as int[];
                    for (int i = 0; i < count && isUsed != null && i < isUsed.Length; i++)
                    {
                        if (!isUsed[i]) continue;
                        try
                        {
                            var e = new Entity();
                            int version = versions != null && i < versions.Length ? versions[i] : 0;
                            e.SetChunkIndices(managerIdx, archIdx, ci, i, version);
                            var ref_ = new EntitySharedRef();
                            ref_.Set(e);
                            var actor = EntitySharedRefFuncLib.Actor(ref_);
                            if (actor == null || actor.IsDestroyed) continue;
                            // 排除玩家自己
                            if (HasPlayerPawn() && ReferenceEquals(actor, playerPawn)) continue;
                            // 组件判断：有 BUC_InteractData 才是交互物
                            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                            if (data == null || data.InteractiveUnitCommDesc == null) continue;
                            result.Add(actor);
                            matchCount++;
                        }
                        catch { }
                    }
                    ci++;
                }
            }
            A11yLog.Debug($"[WorldEntityScanner] archetype={archCount} 交互物 actor 全量: {result.Count}");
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
    /// </remarks>
    /// <param name="verbose">是否打印枚举日志（高频轮询调用传 false，避免刷日志）。</param>
    public static List<AActor> GetEnemyActors(bool verbose = true)
    {
        var result = new List<AActor>();
        try
        {
            var world = GetEcsWorld();
            if (world == null)
            {
                A11yLog.Debug("[WorldEntityScanner] ECS World 不可用");
                return result;
            }

            var worldType = world.GetType();
            var entMgr = ReadField(world, worldType, "EntMgr");
            if (entMgr == null)
            {
                A11yLog.Debug("[WorldEntityScanner] EntMgr 不可用");
                return result;
            }
            var entMgrType = entMgr.GetType();
            var archList = ReadField(entMgr, entMgrType, "ArchList") as IEnumerable;
            int managerIdx = ReadInt(entMgr, entMgrType, "ManagerIdx");
            if (archList == null)
            {
                A11yLog.Debug("[WorldEntityScanner] ArchList 不可用");
                return result;
            }

            var playerPawn = WkUtils.GetControlledPawn();
            bool HasPlayerPawn() => playerPawn != null && !playerPawn.IsDestroyed;

            int archCount = 0, matchCount = 0;
            foreach (var arch in archList)
            {
                archCount++;
                if (arch == null) continue;
                var archType = arch.GetType();
                int archIdx = ReadInt(arch, archType, "ArchIndex");
                var chunks = ReadField(arch, archType, "Chunks") as IEnumerable;
                if (chunks == null) continue;

                int ci = 0;
                foreach (var chunk in chunks)
                {
                    if (chunk == null) { ci++; continue; }
                    var chunkType = chunk.GetType();
                    int count = ReadInt(chunk, chunkType, "Count");
                    var isUsed = ReadField(chunk, chunkType, "IsUsed") as bool[];
                    var versions = ReadField(chunk, chunkType, "Versions") as int[];
                    for (int i = 0; i < count && isUsed != null && i < isUsed.Length; i++)
                    {
                        if (!isUsed[i]) continue;
                        try
                        {
                            var e = new Entity();
                            int version = versions != null && i < versions.Length ? versions[i] : 0;
                            e.SetChunkIndices(managerIdx, archIdx, ci, i, version);
                            var ref_ = new EntitySharedRef();
                            ref_.Set(e);
                            var actor = EntitySharedRefFuncLib.Actor(ref_);
                            if (actor == null || actor.IsDestroyed) continue;
                            if (HasPlayerPawn() && ReferenceEquals(actor, playerPawn)) continue;

                            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
                            if (bar == null) continue;
                            if (bar.IsDead) continue;   // 尸体不再播报
                            var bt = bar.BarType;
                            if (bt != BtlShare.EBGUBloodBarType.BossBar &&
                                bt != BtlShare.EBGUBloodBarType.EnemyBar &&
                                bt != BtlShare.EBGUBloodBarType.EliteBar) continue;
                            result.Add(actor);
                            matchCount++;
                        }
                        catch { }
                    }
                    ci++;
                }
            }
            if (verbose)
                A11yLog.Debug($"[WorldEntityScanner] archetype={archCount} 敌人 actor 全量: {result.Count}");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[WorldEntityScanner] 敌人枚举异常: {ex.Message}");
        }
        return result;
    }

    /// <summary>枚举所有土地庙（BGURebirthPointBase）actor，用于地标导航。</summary>
    public static List<AActor> GetLandmarkActors()
    {
        var result = new List<AActor>();
        try
        {
            var world = GetEcsWorld();
            if (world == null) return result;

            var worldType = world.GetType();
            var entMgr = ReadField(world, worldType, "EntMgr");
            if (entMgr == null) return result;
            var entMgrType = entMgr.GetType();
            var archList = ReadField(entMgr, entMgrType, "ArchList") as IEnumerable;
            int managerIdx = ReadInt(entMgr, entMgrType, "ManagerIdx");
            if (archList == null) return result;

            int archCount = 0, matchCount = 0;
            foreach (var arch in archList)
            {
                archCount++;
                if (arch == null) continue;
                var archType = arch.GetType();
                int archIdx = ReadInt(arch, archType, "ArchIndex");
                var chunks = ReadField(arch, archType, "Chunks") as IEnumerable;
                if (chunks == null) continue;

                int ci = 0;
                foreach (var chunk in chunks)
                {
                    if (chunk == null) { ci++; continue; }
                    var chunkType = chunk.GetType();
                    int count = ReadInt(chunk, chunkType, "Count");
                    var isUsed = ReadField(chunk, chunkType, "IsUsed") as bool[];
                    var versions = ReadField(chunk, chunkType, "Versions") as int[];
                    for (int i = 0; i < count && isUsed != null && i < isUsed.Length; i++)
                    {
                        if (!isUsed[i]) continue;
                        try
                        {
                            var e = new Entity();
                            int version = versions != null && i < versions.Length ? versions[i] : 0;
                            e.SetChunkIndices(managerIdx, archIdx, ci, i, version);
                            var ref_ = new EntitySharedRef();
                            ref_.Set(e);
                            var actor = EntitySharedRefFuncLib.Actor(ref_);
                            if (actor == null || actor.IsDestroyed) continue;
                            if (actor as BGURebirthPointBase == null) continue;
                            result.Add(actor);
                            matchCount++;
                        }
                        catch { }
                    }
                    ci++;
                }
            }
            A11yLog.Debug($"[WorldEntityScanner] archetype={archCount} 土地庙 actor 全量: {result.Count}");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[WorldEntityScanner] 土地庙枚举异常: {ex.Message}");
        }
        return result;
    }

    static object? ReadField(object obj, System.Type type, string name)
    {
        try
        {
            var f = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return f?.GetValue(obj);
        }
        catch { return null; }
    }

    static int ReadInt(object obj, System.Type type, string name)
    {
        try
        {
            var f = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null) return (int)(f.GetValue(obj) ?? 0);
            var p = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null) return (int)(p.GetValue(obj, null) ?? 0);
        }
        catch { }
        return 0;
    }
}
