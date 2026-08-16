using System.Collections;
using System.Reflection;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>单个扫描目标：名称 + 相对方位角 + 距离。</summary>
public class ScanTarget
{
    public string Name = "";
    /// <summary>相对玩家朝向的方位角（0=正前，顺时针 0..360）。</summary>
    public double Azimuth;
    /// <summary>水平距离（米）。</summary>
    public double Distance;
    /// <summary>目标世界坐标（动态转向时重算方位用）。</summary>
    public FVector Position;
    /// <summary>血量百分比（0~100），-1 = 未知（非活物目标）。</summary>
    public float HealthPercent = -1;
    /// <summary>目标 Actor（怪物/Boss/交互物；锁定导航实时跟踪位置、检测死亡/被交互用）。坐标等静态目标为 null。</summary>
    public AActor? Actor;
}

/// <summary>
/// 环境扫描器：按信号源枚举周围目标，计算方位角/距离，排序 + 指针循环。
/// 信号源（2026-08-10 定稿，均走 UWorld 官方 GetAllActorsOfClassList 全量枚举）：
///   交互物 = WorldEntityScanner（BUC_InteractData 组件）+ 游戏交互清单 + InteractIconDic 兜底
///   怪物/Boss = WorldEntityScanner（BUC_UnitBarInfoData.BarType ∈ Boss/Enemy/Elite，站桩可扫）
/// </summary>
public static class EnvironmentScanner
{
    public const double ScanRadius = 60.0;   // 交互物扫描半径（米）
    public const double EnemyScanRadius = 60.0;   // 怪物扫描半径（米）
    public const int MaxTargets = 8;         // 单轮播报上限

    // 指针状态（两个独立循环）
    static int _interactPtr;
    static int _enemyPtr;
    static List<ScanTarget> _lastInteract = new();
    static List<ScanTarget> _lastEnemies = new();

    /// <summary>最近一次 LT 短按播报的交互物目标（长按 LT 锁定用）。</summary>
    public static ScanTarget? LastSpokenInteract { get; private set; }
    /// <summary>最近一次下十字短按播报的怪物/Boss 目标（长按下十字锁定用）。</summary>
    public static ScanTarget? LastSpokenEnemy { get; private set; }

    /// <summary>交互类型 → 中文名（与 InteractMonitor 一致）。</summary>
    static readonly Dictionary<EInteractType, string> InteractTypeNames = new()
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

    // ── 交互物扫描（LT 键）──────────────────────────────────────

    /// <summary>扫描并排序交互物（近→远）。每次按键重扫。</summary>
    public static List<ScanTarget> ScanInteractables()
    {
        _lastInteract = CollectInteractables();
        return _lastInteract;
    }

    static List<ScanTarget> CollectInteractables()
    {
        var result = new List<ScanTarget>();
        try
        {
            var playerPos = GetPlayerPosition();
            if (playerPos == null)
            {
                A11yLog.Debug("[Scan] 玩家位置不可用");
                return result;
            }

            // 1) 全量：ECS 世界枚举（20 米内所有带交互组件的 actor）
            var allActors = WorldEntityScanner.GetInteractableActors();
            A11yLog.Debug($"[Scan] ECS 全量交互物: {allActors.Count}");

            var seen = new HashSet<AActor>(new ActorRefComparer());
            foreach (var actor in allActors)
            {
                try
                {
                    if (actor == null || actor.IsDestroyed) continue;
                    // 土地庙由左键导航负责，交互物扫描不再重复播报
                    if (actor as BGURebirthPointBase != null) continue;
                    var pos = actor.GetActorLocation();
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > ScanRadius) continue;

                    result.Add(new ScanTarget
                    {
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos),
                        Position = pos,
                        Name = ResolveInteractName(actor, null),
                        Actor = actor,
                    });
                    seen.Add(actor);
                }
                catch (Exception ex)
                {
                    A11yLog.Warning($"[Scan] 交互物条目异常: {ex.Message}");
                }
            }

            // 2) 补充：游戏交互清单（InteractiveActors，可能包含无组件但有交互数据的）
            foreach (var (actor, type) in InteractTracker.GetInteractables())
            {
                try
                {
                    if (actor == null || actor.IsDestroyed || seen.Contains(actor)) continue;
                    if (actor as BGURebirthPointBase != null) continue;   // 土地庙归左键导航
                    var pos = actor.GetActorLocation();
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > ScanRadius) continue;

                    result.Add(new ScanTarget
                    {
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos),
                        Position = pos,
                        Name = ResolveInteractName(actor, type),
                        Actor = actor,
                    });
                    seen.Add(actor);
                }
                catch { }
            }

            // 3) 兜底：UIInteract.InteractIconDic（只读反射）
            if (result.Count == 0)
            {
                var page = GSG.GSPageOP.FindUIPage((int)EnPageID.Interact);
                var dic = page == null ? null : ReadInteractIconDic(page);
                A11yLog.Debug($"[Scan] 兜底 InteractIconDic: {dic?.Count.ToString() ?? "null"} 项");
                if (dic != null)
                {
                    foreach (DictionaryEntry entry in dic)
                    {
                        try
                        {
                            var actor = entry.Key as AActor;
                            if (actor == null || actor.IsDestroyed || seen.Contains(actor)) continue;
                            if (actor as BGURebirthPointBase != null) continue;   // 土地庙归左键导航
                            var pos = actor.GetActorLocation();
                            var dist = HorizontalDistance(playerPos.Value, pos);
                            if (dist > ScanRadius) continue;

                            result.Add(new ScanTarget
                            {
                                Distance = dist,
                                Azimuth = CalcAzimuth(playerPos.Value, pos),
                                Position = pos,
                                Name = ResolveInteractName(actor, entry.Value),
                                Actor = actor,
                            });
                            seen.Add(actor);
                        }
                        catch (Exception ex)
                        {
                            A11yLog.Warning($"[Scan] 字典条目异常: {ex.Message}");
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Scan] 交互物扫描异常: {ex.Message}");
        }

        result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        if (result.Count > MaxTargets) result.RemoveRange(MaxTargets, result.Count - MaxTargets);
        foreach (var t in result)
        {
            A11yLog.Debug($"[Scan] 交互物: {t.Name} 距离={t.Distance:F0}米");
        }
        return result;
    }

    /// <summary>反射读取页面实例的 InteractIconDic（UIInteract 为 internal 类型）。</summary>
    static IDictionary? ReadInteractIconDic(GSUIPage page)
    {
        var field = page.GetType().GetField("InteractIconDic",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return field?.GetValue(page) as IDictionary;
    }

    // ── 入口雷达（右键短按，2026-08-17）────────────────────────
    // 全图枚举交互物，过滤"缝/钻/洞/门"入口关键词，不限 60m（找远处墙缝/大门）。
    // 解决"绕墙找不到该钻的缝"：播报方位距离 + LT 长按锁定导航；断头自动找缝见 NavMenu.OnRouteTruncated。

    static List<ScanTarget> _lastPassages = new();
    static int _passagePtr;

    /// <summary>入口扫描（缝/钻/洞/门），近→远。</summary>
    public static List<ScanTarget> ScanPassages(double maxDistM = 400.0)
    {
        _lastPassages = CollectPassages(maxDistM);
        return _lastPassages;
    }

    static List<ScanTarget> CollectPassages(double maxDistM)
    {
        var result = new List<ScanTarget>();
        try
        {
            var playerPos = GetPlayerPosition();
            if (playerPos == null) return result;
            var seen = new HashSet<AActor>(new ActorRefComparer());

            // 1) 全量交互物（UWorld 官方枚举，含远处）
            foreach (var actor in WorldEntityScanner.GetInteractableActors())
            {
                try
                {
                    if (actor == null || actor.IsDestroyed) continue;
                    if (actor as BGURebirthPointBase != null) continue;   // 土地庙不是入口
                    var pos = actor.GetActorLocation();
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > maxDistM) continue;
                    var name = ResolveInteractName(actor, null);
                    if (!IsPassageName(name)) continue;
                    result.Add(new ScanTarget
                    {
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos),
                        Position = pos,
                        Name = name,
                        Actor = actor,
                    });
                    seen.Add(actor);
                }
                catch { }
            }

            // 2) 补充：游戏交互清单（同 LT 扫描口径，防漏）
            foreach (var (actor, type) in InteractTracker.GetInteractables())
            {
                try
                {
                    if (actor == null || actor.IsDestroyed || seen.Contains(actor)) continue;
                    if (actor as BGURebirthPointBase != null) continue;
                    var pos = actor.GetActorLocation();
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > maxDistM) continue;
                    var name = ResolveInteractName(actor, type);
                    if (!IsPassageName(name)) continue;
                    result.Add(new ScanTarget
                    {
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos),
                        Position = pos,
                        Name = name,
                        Actor = actor,
                    });
                    seen.Add(actor);
                }
                catch { }
            }

            result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            foreach (var t in result)
                A11yLog.Debug($"[Scan] 入口: {t.Name} 距离={t.Distance:F0}米");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Scan] 入口扫描异常: {ex.Message}");
        }
        return result;
    }

    /// <summary>入口关键词判定：墙缝/石缝/钻入/洞口/门。</summary>
    public static bool IsPassageName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name.Contains("缝") || name.Contains("钻") || name.Contains("洞") || name.Contains("门");
    }

    /// <summary>入口指针步进（右键连按循环多个），记录 LastSpokenInteract 供 LT 长按锁定。</summary>
    public static ScanTarget? NextPassageTarget()
    {
        if (_lastPassages.Count == 0) return null;
        _passagePtr %= _lastPassages.Count;   // 防越界（扫描数量变化时指针可能超界）
        var t = _lastPassages[_passagePtr];
        _passagePtr = (_passagePtr + 1) % _lastPassages.Count;
        LastSpokenInteract = t;   // 记录本次播报目标（长按 LT 锁定用）
        return t;
    }

    /// <summary>
    /// 采集物掉落物品名（2026-08-06 反编译确认，采集前解析）：
    /// BUC_CollectionData.CollectionDropId → CollectionDropDesc → DropId → CommDropRuleDesc
    /// → randDrop[].ItemId（直接物品）/ dropLib[].DropId 递归 → DropItemOne.ItemId → GetItemDesc(ItemId).Name
    /// 比采集组名更精确（如"紫芝" vs"普通灵芝"）。返回 null = 非采集物/解析失败。
    /// </summary>
    public static string? ResolveCollectionDropItemName(AActor actor)
    {
        try
        {
            var cd = BGU_DataUtil.GetReadOnlyData<BUC_CollectionData>(actor);
            if (cd == null || cd.CollectionDropId <= 0) return null;

            // ① CollectionDropDesc（lv1 起，多级尝试）
            ResB1.CollectionDropDesc? dd = null;
            for (int lv = 1; lv <= 3; lv++)
            {
                try { dd = b1.GameDBRuntime.GetCollectionDropDesc(cd.CollectionDropId, lv); } catch { }
                if (dd != null) break;
            }
            if (dd == null) return null;

            // ② CommDropRuleDesc（DropId）
            if (dd.DropId <= 0) return null;
            var rule = b1.GameDBRuntime.GetCommDropRuleDesc(dd.DropId);
            if (rule == null) return null;

            // ③ 直接 randDrop 物品
            foreach (var item in rule.RandDrop)
            {
                if (item.ItemId > 0)
                {
                    var name = ResolveItemName(item.ItemId);
                    if (!string.IsNullOrEmpty(name)) return name;
                }
            }

            // ④ dropLib 库递归（DropLibConfig.DropId → 子规则）
            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            foreach (var lib in rule.DropLib)
            {
                if (lib.DropId > 0 && visited.Add(lib.DropId)) queue.Enqueue(lib.DropId);
            }
            while (queue.Count > 0)
            {
                int libId = queue.Dequeue();
                try
                {
                    var sub = b1.GameDBRuntime.GetCommDropRuleDesc(libId);
                    if (sub == null) continue;
                    foreach (var item in sub.RandDrop)
                    {
                        if (item.ItemId > 0)
                        {
                            var name = ResolveItemName(item.ItemId);
                            if (!string.IsNullOrEmpty(name)) return name;
                        }
                    }
                    foreach (var lib in sub.DropLib)
                    {
                        if (lib.DropId > 0 && visited.Add(lib.DropId)) queue.Enqueue(lib.DropId);
                    }
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    static string? ResolveItemName(int itemId)
    {
        try
        {
            var desc = b1.GameDBRuntime.GetItemDesc(itemId);
            return desc == null ? null : B1WidgetResolvers.ResolveFText(desc.Name);
        }
        catch { return null; }
    }

    /// <summary>
    /// 交互物是否已失去价值（宝箱已开等）：BUC_InteractData.InteractUnitStatePersistent == AfterInactive(3)。
    /// 反编译确认：游戏交互组件 UpdateInteractState 在交互完成后写入持久状态 AfterInactive（重开游戏仍保留）。
    /// 用于播报"宝箱【已开】"。
    /// </summary>
    public static bool IsInteractDone(AActor actor)
    {
        try
        {
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            return data != null && data.InteractUnitStatePersistent == EBGUInteractUnitState.AfterInactive;
        }
        catch { return false; }
    }

    /// <summary>
    /// 采集物真名兜底（2026-08-06 反编译确认）：本地化名是开发占位名（"采集物测试"）时，
    /// 优先掉落物品名（"紫芝"），回退采集组名（"普通灵芝"）。
    /// 返回 null = 非采集物或无法解析。
    /// </summary>
    public static string? ResolveCollectionGroupName(AActor actor)
    {
        try
        {
            var cd = BGU_DataUtil.GetReadOnlyData<BUC_CollectionData>(actor);
            if (cd == null || cd.GroupId <= 0) return null;
            var group = b1.BGW_GameDB.GetCollectionSpawnGroupDescByID(cd.GroupId);
            if (group == null) return null;
            var name = B1WidgetResolvers.ResolveFText(group.GroupName);
            return string.IsNullOrEmpty(name) ? null : name;
        }
        catch { return null;
        }
    }

    /// <summary>
    /// 交互物名字：土地庙固定报"土地庙"；其他优先具体名（本地化），
    /// 占位名（含"测试"）回退采集组名，再回退类型名。
    /// 已失去价值的交互物（宝箱已开：持久状态 AfterInactive）追加【已开】。
    /// </summary>
    static string ResolveInteractName(AActor actor, object? iconObj)
    {
        string name;
        // 先拿类型（供土地庙直判 + 回退用）
        EInteractType? type = null;
        try
        {
            if (iconObj != null)
            {
                var ds = iconObj.GetType().GetField("DataStore",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(iconObj);
                var it = ds?.GetType().GetProperty("InteractType",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(ds);
                if (it is EInteractType t) type = t;
            }
        }
        catch { }

        // 土地庙直接报"土地庙"（游戏本地化叫"复活点"，盲人语境"土地庙"更有代入感）
        if (type == EInteractType.RebirthPoint) return "土地庙";

        // 具体名（InteractiveUnitCommDesc.name_ 是本地化 key，需 ToFText 解析）
        string? resolved = null;
        try
        {
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data?.InteractiveUnitCommDesc != null)
            {
                resolved = B1WidgetResolvers.ResolveFText(data.InteractiveUnitCommDesc.Name);
                if (resolved == "复活点") return "土地庙";
            }
        }
        catch { }

        // 占位名（开发遗留"采集物测试"等）→ 采集物真名兜底：优先掉落物品名（"紫芝"），回退采集组名（"普通灵芝"）
        if (string.IsNullOrEmpty(resolved) || resolved.Contains("测试"))
        {
            var itemName = ResolveCollectionDropItemName(actor);
            if (!string.IsNullOrEmpty(itemName)) { name = itemName!; return AppendDone(name, actor); }
            var collName = ResolveCollectionGroupName(actor);
            if (!string.IsNullOrEmpty(collName)) { name = collName!; return AppendDone(name, actor); }
        }

        if (!string.IsNullOrEmpty(resolved))
        {
            name = resolved!;
            return AppendDone(name, actor);
        }

        // 类型名回退
        if (type.HasValue && InteractTypeNames.TryGetValue(type.Value, out var typeName)) name = typeName;
        else name = "可交互物品";
        return AppendDone(name, actor);
    }

    /// <summary>已失去价值的交互物（宝箱已开）追加【已开】。</summary>
    static string AppendDone(string name, AActor actor)
    {
        try
        {
            if (IsInteractDone(actor)) return $"{name}【已开】";
        }
        catch { }
        return name;
    }

    /// <summary>方位角 → 中文方向词（8 方位）。</summary>
    public static string AzimuthToWord(double az)
    {
        return az switch
        {
            >= 337.5 or < 22.5 => "前方",
            >= 22.5 and < 67.5 => "右前方",
            >= 67.5 and < 112.5 => "右方",
            >= 112.5 and < 157.5 => "右后方",
            >= 157.5 and < 202.5 => "后方",
            >= 202.5 and < 247.5 => "左后方",
            >= 247.5 and < 292.5 => "左方",
            _ => "左前方",
        };
    }

    // ── 怪物/Boss 扫描（下十字键）────────────────────────────────

    /// <summary>扫描并排序怪物/Boss（近→远）。</summary>
    public static List<ScanTarget> ScanEnemies()
    {
        _lastEnemies = CollectEnemies();
        return _lastEnemies;
    }

    static List<ScanTarget> CollectEnemies()
    {
        var result = new List<ScanTarget>();
        try
        {
            AreasData.TryLoad();
            var playerPos = GetPlayerPosition();
            if (playerPos == null) return result;

            // UWorld 全量枚举：站桩怪物同样可扫到（不依赖战斗血条）
            foreach (var unit in WorldEntityScanner.GetEnemyActors())
            {
                try
                {
                    if (unit == null || unit.IsDestroyed) continue;
                    var pos = unit.GetActorLocation();
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > EnemyScanRadius) continue;

                    var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(unit);
                    bool isBoss = bar != null && (bar.BarType == BtlShare.EBGUBloodBarType.BossBar ||
                                                  bar.BarType == BtlShare.EBGUBloodBarType.EliteBar);
                    float hpPct = bar != null ? bar.BloodBarPercent * 100f : -1f;

                    // 名字：先运行时解析，再查地图静态表（Boss/头目 坐标匹配，2026-08-11 修复：
                    // 实测坐标偏差可达 40+ 米（广智 areas.json 记录 vs story-coords 实测 ≈ 45 米），
                    // 且 Z 数据不一致，50 米 3D 上限会漏匹配回退"Boss"——改用 100 米水平距离，
                    // 与扫描半径（60m 水平）口径一致，覆盖偏差 + Boss 80m 活动范围）
                    string name = EnemyTracker.ResolveEnemyName(unit);
                    if (name == "怪物")
                    {
                        var near = AreasData.GetNearestHorizontal(pos.X, pos.Y, new[] { "boss", "toumu" }, 100.0);
                        if (near != null)
                        {
                            name = near.Name;
                            isBoss = isBoss || near.Category == "boss";
                            A11yLog.Debug($"[Scan] 坐标兜底: {near.Name} (resId={(unit as BGUCharacterCS)?.GetResID()})");
                        }
                    }
                    if (isBoss && name == "怪物") name = "Boss";

                    result.Add(new ScanTarget
                    {
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos),
                        Position = pos,
                        Name = name,
                        HealthPercent = hpPct,
                        Actor = unit,
                    });
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Scan] 怪物扫描异常: {ex.Message}");
        }

        result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        if (result.Count > MaxTargets) result.RemoveRange(MaxTargets, result.Count - MaxTargets);
        return result;
    }

    // ── 指针步进（按一次播一个，循环）──────────────────────────

    /// <summary>交互物指针步进，返回当前要播报的目标（null=无目标）。</summary>
    public static ScanTarget? NextInteractTarget()
    {
        if (_lastInteract.Count == 0) return null;
        _interactPtr %= _lastInteract.Count;   // 防越界（扫描数量变化时指针可能超界）
        var t = _lastInteract[_interactPtr];
        _interactPtr = (_interactPtr + 1) % _lastInteract.Count;
        LastSpokenInteract = t;   // 记录本次播报目标（长按 LT 锁定用）
        return t;
    }

    /// <summary>怪物指针步进，返回当前要播报的目标（null=无目标）。</summary>
    public static ScanTarget? NextEnemyTarget()
    {
        if (_lastEnemies.Count == 0) return null;
        _enemyPtr %= _lastEnemies.Count;   // 防越界（扫描数量变化时指针可能超界）
        var t = _lastEnemies[_enemyPtr];
        _enemyPtr = (_enemyPtr + 1) % _lastEnemies.Count;
        LastSpokenEnemy = t;   // 记录本次播报目标（长按下十字锁定用）
        return t;
    }

    // ── 建筑扫描（左十字键）：土地庙 + 打坐点（游戏实时交互列表）──

    static List<ScanTarget> _lastBuildings = new();
    static int _buildingPtr;
    public static ScanTarget? LastSpokenBuilding { get; private set; }

    /// <summary>左键短按（建筑扫描）探测半径（米）：按当前地图尺寸动态计算（MapBoundsProvider），失败回退 150 米。</summary>
    public static double BuildingScanRadius => MapBoundsProvider.BuildingScanRadius;

    /// <summary>扫描并排序附近建筑（近→远）。每次按键重扫。</summary>
    public static List<ScanTarget> ScanBuildings()
    {
        _lastBuildings = CollectBuildings();
        return _lastBuildings;
    }

    /// <summary>
    /// 建筑真实名字（以游戏数据为准，2026-08-06 反编译确认）：
    ///   土地庙 = actor 的 BUC_RebirthPointData.RebirthPointConfigID → BGW_GameDB.GetRebirthPointDesc(ID).Name
    ///            （本地化 key，ToFText 解析——行旅图 UI 同源名字）
    ///   打坐点 = BUC_InteractData.InteractiveUnitCommDesc.Name（本地化 key）
    /// 失败回退类型名。
    /// </summary>
    public static string ResolveBuildingName(AActor actor, EInteractType type)
    {
        try
        {
            if (type == EInteractType.RebirthPoint)
            {
                var rp = BGU_DataUtil.GetReadOnlyData<BUC_RebirthPointData>(actor);
                if (rp != null && rp.RebirthPointConfigID > 0)
                {
                    var desc = b1.BGW_GameDB.GetRebirthPointDesc(rp.RebirthPointConfigID);
                    if (desc != null && !string.IsNullOrEmpty(desc.Name))
                    {
                        var resolved = B1WidgetResolvers.ResolveFText(desc.Name);
                        if (!string.IsNullOrEmpty(resolved)) return resolved;
                    }
                }
            }
            else if (type == EInteractType.MeditationPoint)
            {
                var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                if (data?.InteractiveUnitCommDesc != null)
                {
                    var resolved = B1WidgetResolvers.ResolveFText(data.InteractiveUnitCommDesc.Name);
                    if (!string.IsNullOrEmpty(resolved)) return resolved;
                }
            }
        }
        catch { }
        return type == EInteractType.RebirthPoint ? "土地庙" : "打坐点";
    }

    /// <summary>
    /// 建筑精确坐标（以游戏数据为准）：土地庙优先用 BUC_RebirthPointData.RebirthPointRebirthTrans
    /// （actor 数据组件中的精确交互/重生位置，比 GetActorLocation 更准），失败回退 actor 位置。
    /// </summary>
    public static FVector ResolveBuildingPosition(AActor actor, EInteractType type, FVector fallback)
    {
        try
        {
            if (type == EInteractType.RebirthPoint)
            {
                var rp = BGU_DataUtil.GetReadOnlyData<BUC_RebirthPointData>(actor);
                if (rp != null)
                {
                    var t = rp.RebirthPointRebirthTrans;
                    if (t != null) return t.Translation;
                }
            }
        }
        catch { }
        return fallback;
    }

    static List<ScanTarget> CollectBuildings()
    {
        var result = new List<ScanTarget>();
        try
        {
            var playerPos = GetPlayerPosition();
            if (playerPos == null) return result;
            var seen = new HashSet<AActor>(new ActorRefComparer());

            // 土地庙（RebirthPoint）+ 打坐点（MeditationPoint），游戏实时交互列表
            foreach (var (actor, type) in InteractTracker.GetInteractables())
            {
                try
                {
                    if (actor == null || actor.IsDestroyed || seen.Contains(actor)) continue;
                    if (type != EInteractType.RebirthPoint && type != EInteractType.MeditationPoint) continue;
                    var pos = actor.GetActorLocation();
                    pos = ResolveBuildingPosition(actor, type, pos);
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > BuildingScanRadius) continue;
                    result.Add(new ScanTarget
                    {
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos),
                        Position = pos,
                        Name = ResolveBuildingName(actor, type),
                        Actor = actor,
                    });
                    seen.Add(actor);
                }
                catch { }
            }

            // 补充：ECS 全量土地庙 actor（交互列表可能漏）
            foreach (var actor in WorldEntityScanner.GetLandmarkActors())
            {
                try
                {
                    if (actor == null || actor.IsDestroyed || seen.Contains(actor)) continue;
                    var pos = actor.GetActorLocation();
                    pos = ResolveBuildingPosition(actor, EInteractType.RebirthPoint, pos);
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > BuildingScanRadius) continue;
                    result.Add(new ScanTarget
                    {
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos),
                        Position = pos,
                        Name = ResolveBuildingName(actor, EInteractType.RebirthPoint),
                        Actor = actor,
                    });
                    seen.Add(actor);
                }
                catch { }
            }

            result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            A11yLog.Info($"[Scan] 建筑扫描({BuildingScanRadius:F0}m)共{result.Count}个: " +
                string.Join(" | ", result.Select(t => $"{t.Name}@{t.Distance:F0}m")));
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Scan] 建筑扫描异常: {ex.Message}");
        }
        return result;
    }

    /// <summary>建筑指针步进，返回当前要播报的目标（null=无目标）。</summary>
    public static ScanTarget? NextBuildingTarget()
    {
        if (_lastBuildings.Count == 0) return null;
        _buildingPtr %= _lastBuildings.Count;
        var t = _lastBuildings[_buildingPtr];
        _buildingPtr = (_buildingPtr + 1) % _lastBuildings.Count;
        LastSpokenBuilding = t;   // 记录本次播报目标（长按左十字锁定用）
        return t;
    }

    // ── 几何计算 ───────────────────────────────────────────────

    /// <summary>
    /// 活物统一播报模板：名字，血量百分比，方位，距离米。
    /// 血量百分比 -1（未知）时省略；方位/距离由调用方传入（菜单选择项可不带方位）。
    /// </summary>
    public static string FormatAliveTarget(string name, float healthPercent, string? dirWord, double distMeters)
    {
        var sb = new System.Text.StringBuilder(name);
        if (healthPercent >= 0)
        {
            int pct = (int)System.Math.Round(healthPercent);
            sb.Append('，').Append(pct).Append('%');
        }
        if (!string.IsNullOrEmpty(dirWord))
            sb.Append('，').Append(dirWord);
        if (distMeters >= 0)
            sb.Append('，').Append((int)System.Math.Round(distMeters)).Append('米');
        return sb.ToString();
    }

    /// <summary>按目标世界坐标重算相对方位角（动态转向：叮响期间每帧调用）。</summary>
    public static double RecalcAzimuth(FVector targetPos)
    {
        var playerPos = GetPlayerPosition();
        if (playerPos == null) return 0;
        return CalcAzimuth(playerPos.Value, targetPos);
    }

    /// <summary>玩家位置（null=不可用）。</summary>
    static FVector? GetPlayerPosition()
    {
        var pawn = WkUtils.GetControlledPawn();
        if (pawn == null || pawn.IsDestroyed) return null;
        return pawn.GetActorLocation();
    }

    /// <summary>水平距离（忽略 Z）。UE 单位 = 厘米，换算为米。</summary>
    static double HorizontalDistance(FVector a, FVector b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy) / 100.0;
    }

    /// <summary>相对方位角（0=正前，顺时针 0..360），参考玩家朝向。</summary>
    static double CalcAzimuth(FVector playerPos, FVector targetPos)
    {
        double dx = targetPos.X - playerPos.X;
        double dy = targetPos.Y - playerPos.Y;
        // UE：+X=前 +Y=右 → atan2(dy,dx) 逆时针为正，0=正前
        double az = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        // 减去玩家朝向 yaw（UE yaw 顺时针为正，0=+X 前）
        double yaw = GetPlayerYaw();
        double rel = az - yaw;
        rel = ((rel % 360) + 360) % 360;
        return rel;
    }

    /// <summary>玩家控制旋转的 Yaw（度）。</summary>
    static double GetPlayerYaw()
    {
        try
        {
            var world = WkUtils.GetWorld();
            var controller = UGSE_EngineFuncLib.GetFirstLocalPlayerController(world);
            if (controller == null) return 0;
            return controller.GetControlRotation().Yaw;
        }
        catch { return 0; }
    }
}
