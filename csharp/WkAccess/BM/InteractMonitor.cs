using b1.ECS;
using WkAccess.A11y;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.BM;

/// <summary>
/// 可交互物品无障碍检测 — 挂钩 BPS_PlayerInteractComp.TickForInteractiveActor，
/// 当最佳交互目标变化时播报物品类别和交互动作。
/// </summary>
public static class InteractMonitor
{
    /// <summary>当可交互目标文本变化时触发，由 A11yMod 层订阅并朗读</summary>
    public static event Action<string>? OnInteractTextChanged;

    static EntitySharedRef? _lastBestRef;
    static int _lastUnitId = -1;

    static readonly Dictionary<EInteractType, string> _typeNames = new()
    {
        { EInteractType.RebirthPoint,     "土地庙" },
        { EInteractType.StandardObj,      "宝箱" },
        { EInteractType.StrangeBox,       "宝箱" },
        { EInteractType.Collection,       "采集物" },
        { EInteractType.DropItem,         "掉落物" },
        { EInteractType.TaskNpc,          "NPC" },
        { EInteractType.MeditationPoint,  "打坐点" },
        { EInteractType.Rescue,           "救援目标" },
        { EInteractType.BoLangGu,         "拨浪鼓" },
        { EInteractType.RequireItem,      "道具交互" },
        { EInteractType.Focus,            "焦点" },
        { EInteractType.Cricket,          "蟋蟀" },
    };

    public static void Start()
    {
        _lastBestRef = null;
        _lastUnitId = -1;
    }

    public static void Stop()
    {
        _lastBestRef = null;
        _lastUnitId = -1;
    }

    public static void OnBestInteractChanged(EntitySharedRef? newRef)
    {
        if (newRef == _lastBestRef) return;
        _lastBestRef = newRef;

        if (newRef == null)
        {
            // 离开交互目标：重置 UnitID，允许下次靠近同一目标时重新播报
            _lastUnitId = -1;
            return;
        }
        if (!GameState.IsInGame) return;

        var actor = newRef.Actor();
        if (actor.IsNullOrDestroyed()) return;

        var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
        if (data == null) return;

        if (data.InteractiveUnitID == _lastUnitId) return;
        _lastUnitId = data.InteractiveUnitID;

        var text = BuildSpeakText(data, actor);
        if (!string.IsNullOrEmpty(text))
        {
            A11yLog.Info($"[Interact] {text} (UnitID={data.InteractiveUnitID})");
            OnInteractTextChanged?.Invoke(text!);
        }
    }

    static string? BuildSpeakText(BUC_InteractData data, AActor actor)
    {
        var objectName = GetObjectName(data, actor);
        var actionName = GetActionName(data);

        if (objectName != null && actionName != null) return $"{objectName}，{actionName}";
        if (objectName != null) return objectName;
        if (actionName != null) return actionName;
        return "可交互物品";
    }

    static string? GetObjectName(BUC_InteractData data, AActor actor)
    {
        var commDesc = data.InteractiveUnitCommDesc;
        if (commDesc == null) return null;

        // 土地庙固定报"土地庙"（游戏本地化叫"复活点"）
        if (commDesc.InteractType == EInteractType.RebirthPoint) return "土地庙";

        // 具体名（本地化 key 解析）优先——与扫描播报同源（如 StandardObj 类型的鬼火应报"采集鬼火"而非"宝箱"）
        string? resolved = null;
        try
        {
            resolved = B1WidgetResolvers.ResolveFText(commDesc.Name);
            if (resolved == "复活点") return "土地庙";
        }
        catch { }

        // 占位名（开发遗留"采集物测试"等）→ 采集物真名兜底：优先掉落物品名（"紫芝"），回退采集组名（"普通灵芝"）
        if (string.IsNullOrEmpty(resolved) || resolved.Contains("测试"))
        {
            var itemName = EnvironmentScanner.ResolveCollectionDropItemName(actor);
            if (!string.IsNullOrEmpty(itemName)) resolved = itemName;
            else
            {
                var collName = EnvironmentScanner.ResolveCollectionGroupName(actor);
                if (!string.IsNullOrEmpty(collName)) resolved = collName;
            }
        }

        if (!string.IsNullOrEmpty(resolved))
        {
            // 宝箱已开等失去价值 → 追加【已开】
            if (EnvironmentScanner.IsInteractDone(actor)) return $"{resolved}【已开】";
            return resolved;
        }

        // 类型名回退（无具体名时：宝箱/打坐点/掉落物…）
        return _typeNames.TryGetValue(commDesc.InteractType, out var name) ? name : null;
    }

    static string? GetActionName(BUC_InteractData data)
    {
        if (data.ActionList.Count == 0) return null;
        return B1WidgetResolvers.ResolveFText(data.ActionList[0].InteractName);
    }
}

