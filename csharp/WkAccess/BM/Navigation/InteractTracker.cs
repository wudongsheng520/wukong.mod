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

    public static int Count => _interactables.Count;

    /// <summary>由 Tick 补丁每帧更新全量交互列表。</summary>
    public static void UpdateFrom(EntitySharedRefList? list)
    {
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
