using System.Collections;
using System.Reflection;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

public enum ScanCategory
{
    Interactable,  // 可交互物品
    Monster,       // 怪物
    Boss,          // Boss
}

/// <summary>单个扫描目标：名称 + 类别 + 相对方位角 + 距离。</summary>
public class ScanTarget
{
    public string Name = "";
    public ScanCategory Category;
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
/// 信号源（探针已确认，定稿）：
///   交互物 = ECS 全量枚举（BUC_InteractData 组件）+ 游戏交互清单 + InteractIconDic 兜底
///   怪物/Boss = ECS 全量枚举（BUC_UnitBarInfoData.BarType ∈ Boss/Enemy/Elite，站桩可扫）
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
                        Category = ScanCategory.Interactable,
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
                        Category = ScanCategory.Interactable,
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
                                Category = ScanCategory.Interactable,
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

    /// <summary>交互物名字：土地庙固定报"土地庙"；其他优先具体名（本地化），回退类型名。</summary>
    static string ResolveInteractName(AActor actor, object? iconObj)
    {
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
        try
        {
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data?.InteractiveUnitCommDesc != null)
            {
                var resolved = B1WidgetResolvers.ResolveFText(data.InteractiveUnitCommDesc.Name);
                if (!string.IsNullOrEmpty(resolved))
                {
                    if (resolved == "复活点") return "土地庙";
                    return resolved;
                }
            }
        }
        catch { }

        // 类型名回退
        if (type.HasValue && InteractTypeNames.TryGetValue(type.Value, out var name)) return name;
        return "可交互物品";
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

            // ECS 全量枚举：站桩怪物同样可扫到（不依赖战斗血条）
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

                    // 名字：先运行时解析，再查地图静态表（Boss/头目 坐标匹配，50 米兜底——实测 Boss actor
                    // 位置与 areas.json 记录坐标偏差可达 40 米，25 米会漏匹配回退"Boss"）
                    string name = EnemyTracker.ResolveEnemyName(unit);
                    if (name == "怪物")
                    {
                        var near = AreasData.GetNearest(pos.X, pos.Y, pos.Z, new[] { "boss", "toumu" }, 50.0);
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
                        Category = isBoss ? ScanCategory.Boss : ScanCategory.Monster,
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

    public const double BuildingScanRadius = 300.0;   // 建筑搜索半径（米）

    /// <summary>扫描并排序附近建筑（近→远）。每次按键重扫。</summary>
    public static List<ScanTarget> ScanBuildings()
    {
        _lastBuildings = CollectBuildings();
        return _lastBuildings;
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
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > BuildingScanRadius) continue;
                    result.Add(new ScanTarget
                    {
                        Category = ScanCategory.Interactable,
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos),
                        Position = pos,
                        Name = type == EInteractType.RebirthPoint ? "土地庙" : "打坐点",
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
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > BuildingScanRadius) continue;
                    result.Add(new ScanTarget
                    {
                        Category = ScanCategory.Interactable,
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos),
                        Position = pos,
                        Name = "土地庙",
                        Actor = actor,
                    });
                    seen.Add(actor);
                }
                catch { }
            }

            result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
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
