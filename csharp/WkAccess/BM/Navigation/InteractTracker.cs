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

    // 变化检测缓存（2026-08-11）：补丁每帧调用 UpdateFrom，原实现每帧 Clear+全量 GetInteractType
    // （每个条目一次 GetReadOnlyData）——游戏线程每帧白干活。引用/长度/逐元素引用全同 → 跳过。
    static List<object> _lastEntries = new();

    /// <summary>由 Tick 补丁每帧更新全量交互列表（列表未变时跳过重建）。</summary>
    public static void UpdateFrom(EntitySharedRefList? list)
    {
        lock (_interactables)
        {
            var entries = new List<object>();
            if (list != null)
            {
                foreach (var e in list) entries.Add(e);
            }

            // 与上次逐元素比较：全同 = 内容未变，直接返回
            if (entries.Count == _lastEntries.Count)
            {
                bool same = true;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (!ReferenceEquals(entries[i], _lastEntries[i])) { same = false; break; }
                }
                if (same) return;
            }
            _lastEntries = entries;

            _interactables.Clear();
            foreach (var entityRef in entries)
            {
                try
                {
                    // 反射调用 Actor()（无 Microsoft.CSharp 动态绑定，2026-08-11）
                    var actor = entityRef.GetType().GetMethod("Actor")?.Invoke(entityRef, null) as AActor;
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
