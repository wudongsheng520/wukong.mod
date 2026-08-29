using System.Collections.Generic;
using b1.ECS;
using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 交互物跟踪器：从 H_TickForInteractiveActor 补丁获取游戏维护的
/// 全量交互列表（BPC_PlayerInteractData.InteractiveActors）——权威信号，只读不干预。
/// </summary>
public static class InteractTracker
{
    // 交互物集合：actor（引用相等）→ 交互类型
    static readonly Dictionary<AActor, EInteractType> _interactables = new(new ActorRefComparer());

    /// <summary>由 Tick 补丁每帧更新全量交互列表。
    /// 2026-08-11 回退：原"变化检测"优化用反射调 Actor() 解析 actor，反射失败 → 列表永久为空 →
    /// X 键交互守卫失效（土地庙前按 X 仍播血量，用户实锤）。功能优先，恢复无条件重建 + 编译期调用。
    /// 2026-08-21 性能优化：改为 100ms 重建一次（时间节流，不碰数据来源与判定逻辑）。
    /// 原每帧无条件重建是 mod 最大常驻开销（60Hz × 字典清空重填 + 每交互物 ECS 查询 +
    /// 托管包装分配）；附近交互列表变化很慢，100ms 延迟对 X 键守卫/扫描完全不可感知。</summary>
    static long _lastRebuildMs;
    const int REBUILD_INTERVAL_MS = 100;
    /// <summary>上次更新的条目数（2026-08-27 性能优化：交互列表绝大多数帧不变，
    /// count 相同直接跳过重建——省掉全量 Clear+重填+每交互物 ECS 查询；
    /// count 变化（拾取/掉落/进出范围）才重建。同进同出的极端情况延迟一个周期更新，
    /// 100ms 对 X 键守卫/扫描完全不可感知）。</summary>
    static int _lastCount = -1;

    public static void UpdateFrom(EntitySharedRefList? list)
    {
        var now = Environment.TickCount;
        if (now - _lastRebuildMs < REBUILD_INTERVAL_MS) return;
        _lastRebuildMs = now;
        int count = list?.Count ?? 0;
        if (count == _lastCount) return;   // 交互列表没变化：跳过重建
        _lastCount = count;
        lock (_interactables)
        {
            _interactables.Clear();
            if (list == null) return;
            foreach (var entityRef in list)
            {
                try
                {
                    var actor = entityRef.Actor();
                    if (actor == null || actor.IsDestroyed) continue;
                    _interactables[actor] = GetInteractType(actor);
                }
                catch { }
            }
        }
    }

    /// <summary>获取当前所有交互物（actor + 类型）。</summary>
    public static IEnumerable<(AActor Actor, EInteractType Type)> GetInteractables()
    {
        List<(AActor, EInteractType)> snapshot;
        lock (_interactables) snapshot = _interactables.Select(kv => (kv.Key, kv.Value)).ToList();
        return snapshot;
    }

    /// <summary>交互类型（BUC_InteractData.InteractiveUnitCommDesc.InteractType）。</summary>
    static EInteractType GetInteractType(AActor actor)
    {
        try
        {
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data?.InteractiveUnitCommDesc != null) return data.InteractiveUnitCommDesc.InteractType;
        }
        catch { }
        return EInteractType.None;
    }
}

/// <summary>AActor 引用相等比较器。</summary>
internal sealed class ActorRefComparer : IEqualityComparer<AActor>
{
    public bool Equals(AActor? a, AActor? b) => ReferenceEquals(a, b);
    public int GetHashCode(AActor o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
}
