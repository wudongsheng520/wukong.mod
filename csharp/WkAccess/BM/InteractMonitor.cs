using b1.ECS;
using WkAccess.A11y;
using WkAccess.A11y.UE;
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

    // ── 当前"最佳交互目标"缓存（2026-09-24 加）──────────────────────────────
    // 用途：知道"游戏此刻把交互提示弹给了谁"，供需要时判断/补报（IsBest / BestLabel）。
    // 只在"最佳目标变了"那一帧解析 actor/文本，不新增每帧开销（本类原有的性能约束）。
    static AActor? _bestActor;
    static string _bestLabel = "";
    static bool _reannouncePending;

    /// <summary>这个 actor 现在就是游戏选中的最佳交互目标（= 屏幕上正弹着它的交互提示）。
    /// 比对用引用相等：actor 包装来自同一套 ECS（InteractTracker 的去重也用引用相等，见 ActorRefComparer）。</summary>
    public static bool IsBest(AActor? actor)
        => actor != null && !actor.IsDestroyed && ReferenceEquals(_bestActor, actor);

    /// <summary>当前最佳交互目标的名字（诊断日志用；没有目标时是空串）。</summary>
    public static string BestLabel => _bestLabel;

    /// <summary>交互提示补报用（2026-09-24）：把当前最佳交互目标的提示补报一次。
    /// 为什么需要：传送途中弹的那句提示会被紧随其后的"已到达X"抢断（两者都是抢断式播报），
    /// 于是用户听不到"现在能按 X 开这个箱子"。清空去重缓存 → 下一帧当作"最佳目标变了"，
    /// 这一遍改成**追加式开口**（interrupt:false，手上那句念完再接它），不再抢断"已到达X"。</summary>
    public static void ForceReannounce()
    {
        _reannouncePending = true;
        _lastBestRef = null;
        _lastUnitId = -1;
    }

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
        _bestActor = null;
        _bestLabel = "";
        _reannouncePending = false;
    }

    public static void Stop()
    {
        _lastBestRef = null;
        _lastUnitId = -1;
        _bestActor = null;
        _bestLabel = "";
        _reannouncePending = false;
    }

    public static void OnBestInteractChanged(EntitySharedRef? newRef)
    {
        if (newRef == _lastBestRef) return;
        _lastBestRef = newRef;

        if (newRef == null)
        {
            // 离开交互目标：重置 UnitID，允许下次靠近同一目标时重新播报
            _lastUnitId = -1;
            _bestActor = null;
            _bestLabel = "";
            _reannouncePending = false;
            return;
        }

        AActor? actor = null;
        try { actor = newRef.Actor(); } catch { }
        if (actor == null || actor.IsDestroyed) { _bestActor = null; _bestLabel = ""; return; }
        _bestActor = actor;   // 2026-09-24：只在"最佳目标变了"这一帧写（供 IsBest/BestLabel 查）

        if (!GameState.IsInGame) return;

        var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
        if (data == null) return;

        if (data.InteractiveUnitID == _lastUnitId) return;
        _lastUnitId = data.InteractiveUnitID;

        // 打坐奖励快照（2026-08-27 方案 A，老师方案）：靠近打坐点即拍快照（经验/等级/灵光点），
        // PopupSpeaker 检测 DropTalentPointNum 变化后差值播报（旧探针方案已废弃——奖励数据
        // MeditationDropData 是一帧瞬态，轮询转储永远抓不到，老师反编译实锤）
        if (data.InteractiveUnitCommDesc?.InteractType == EInteractType.MeditationPoint)
            PopupSpeaker.ArmMeditationSnapshot();

        var text = BuildSpeakText(data, actor);
        _bestLabel = text ?? "";
        if (!string.IsNullOrEmpty(text))
        {
            A11yLog.Info($"[Interact] {text} (UnitID={data.InteractiveUnitID})");
            if (_reannouncePending)
            {
                // 传送后补报（2026-09-24）：目的是别抢断"已到达X"，所以用读屏自己的追加式开口
                // （interrupt:false，手上这句念完再接它）。2026-10-01 用户拍板「不排队了」，
                // mod 自带的排队线（原 SpeechQueue）整体下线，这里改成它原来想达到的效果。
                _reannouncePending = false;
                A11yLog.Info($"[Interact] 传送后补报（追加式）: {text}");
                A11yTolk.Speak(text!, interrupt: false);
            }
            else OnInteractTextChanged?.Invoke(text!);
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

        // 拾取物（DropItem=3）：1003「火刀狼武器」/1024「白衣秀士武器」/3004「双头鼠刀」这几行
        // 的行名是开发遗留标签（游戏本地化表未覆盖，画面显示的就是这些错名——小黄龙战死后
        // 地上那把兵器（拾取后习得变身"金岚"）就挂在 1003 行上）→ 掉落数据真名优先，
        // 解析不到念中性词"兵器"（2026-09-16）。非模板行不改动，只留诊断日志。
        if (commDesc.InteractType == EInteractType.DropItem)
        {
            var pickupName = EnvironmentScanner.ResolvePickupItemName(actor);
            int resId = EnvironmentScanner.PickupItemResId(actor);
            A11yLog.Info($"[Pickup] 拾取物 unit={data.InteractiveUnitID} cls={WkUtils.GetClassName(actor)} 行名='{resolved}' ItemResID={resId} 真名='{pickupName}'");
            if (EnvironmentScanner.IsWeaponLabelUnit(data.InteractiveUnitID))
                return EnvironmentScanner.AppendDone(string.IsNullOrEmpty(pickupName) ? "兵器" : pickupName!, actor);
        }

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

        // 精魄（魂技能掉落物）：交互描述只有通用名"精魄"，掉落 actor 带
        // BUC_DropItemData.ItemResID（= 精魄物品 ID）→ 物品表补具体名字（拾遗页同链路），
        // 如"幽魂，收取"而非"精魄，收取"。
        if (resolved != null && resolved.Contains("精魄"))
        {
            var soulName = ResolveDropSoulName(actor);
            if (!string.IsNullOrEmpty(soulName))
                return EnvironmentScanner.AppendDone(soulName!, actor);
        }

        if (!string.IsNullOrEmpty(resolved))
            return EnvironmentScanner.AppendDone(resolved!, actor);

        // 类型名回退（无具体名时：宝箱/打坐点/掉落物…）
        return _typeNames.TryGetValue(commDesc.InteractType, out var name) ? name : null;
    }

    /// <summary>世界精魄掉落 actor → 具体精魄名（BUC_DropItemData.ItemResID → SoulSkill 判定 → 物品表名，
    /// 与拾遗页解析同链路）。解析失败返回 null（保持通用"精魄"播报，不影响现有逻辑）。</summary>
    static string? ResolveDropSoulName(AActor actor)
    {
        try
        {
            var drop = BGU_DataUtil.GetReadOnlyData<BUC_DropItemData>(actor);
            if (drop == null || drop.ItemResID <= 0) return null;
            if (GameDBRuntime.GetSoulSkillDesc(drop.ItemResID) == null) return null;
            var itemDesc = GameDBRuntime.GetItemDesc(drop.ItemResID);
            return B1WidgetResolvers.CleanEquipName(itemDesc?.Name);
        }
        catch { return null; }
    }

    static string? GetActionName(BUC_InteractData data)
    {
        if (data.ActionList.Count == 0) return null;
        return B1WidgetResolvers.ResolveFText(data.ActionList[0].InteractName);
    }
}

