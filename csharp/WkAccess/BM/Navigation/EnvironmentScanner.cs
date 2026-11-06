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
    public const double ScanRadius = 100.0;   // 交互物扫描半径（米）
    public const double EnemyScanRadius = 60.0;   // 怪物扫描半径（米）
    public const int MaxTargets = 8;         // 单轮播报上限

    /// <summary>下键怪物扫描是否包含"环境生物"（Ctrl+Q 开关，2026-09-21 用户需求）：默认 <c>false</c> = 不扫。
    /// 环境生物＝非敌对阵营的小动物（兔子/鹤/鹿/鸡/犀牛/乌龟/青蛙那类，判据见 <see cref="IsAmbientForScan"/>）：
    /// 有血条数据所以以前下键会一个个念出来，可游戏里打不了也打不着，跑图时纯噪音。</summary>
    public static bool ScanAmbientCreatures;

    /// <summary>环境生物扫描开关设置（设置菜单/快捷键共用入口）。</summary>
    public static void SetScanAmbient(bool on) => ScanAmbientCreatures = on;

    // 指针状态（两个独立循环）
    static int _interactPtr;
    static int _enemyPtr;
    static List<ScanTarget> _lastInteract = new();
    static List<ScanTarget> _lastEnemies = new();

    /// <summary>最近一次右键短按播报的交互物目标（长按右键锁定用）。</summary>
    public static ScanTarget? LastSpokenInteract { get; private set; }
    /// <summary>最近一次下十字短按播报的怪物/Boss 目标（长按下十字锁定用）。</summary>
    public static ScanTarget? LastSpokenEnemy { get; private set; }

    /// <summary>最近一次**真的念出来**的扫描类型（2026-10-04 用户要求"锁定统一到回车"后的分发依据）：
    /// 回车按这个判断该锁哪一套 —— <see cref="ScanKind.Enemy"/> 走游戏原生锁定（锁不上退强行锁定）、
    /// <see cref="ScanKind.Building"/><see cref="ScanKind.Interact"/> 直接走 mod 自己的锁槽（强行锁定）。
    /// <para>只在"指针步进真的念出一个目标"时更新（三个 <c>NextXxxTarget</c> 里）：
    /// 空扫描（"附近没有建筑"）不动它，否则用户刚扫到怪、又对着空地按了一下 <c>U</c>，
    /// 回车就会不认那只怪。类型为 null = 这一次会话还没扫过任何东西。</para>
    /// <para>2026-10-09 起，同一处还顺带通知路标声呐（<see cref="WaypointSonar.OnTargetSpoken"/>，
    /// 声呐开着就"当场改钉到最新扫到的那个"）：挂在"真的念出来"这同一格上，空扫描同样不通知——
    /// 对着空地按一下不该把声呐从原来那只身上挪走。</para></summary>
    public static ScanKind? LastSpokenKind { get; private set; }

    /// <summary>把「刚扫到的怪」改记成这一只（2026-11-07，修「短下念的是行什、长下却报两分钟前那只
    /// 炎赫赫已经没了」）。<b>只在两处调</b>：① <c>NavMenu.SpeakEnemyLocked</c>——短按下键报「现在锁着谁」
    /// 时，那一下并没有重扫，可它才是玩家耳朵里的「当前目标」，长按就该锁它；② <c>GameTargetLock</c>
    /// 发现旧记录已作废、重扫出最近一只时。不改指针循环、不通知路标声呐（声呐只跟"真扫出来的那个"走）。</summary>
    public static void NoteEnemySpoken(AActor? actor, string name)
    {
        try
        {
            if (actor == null || actor.IsDestroyed) return;
            var pos = actor.GetActorLocation();
            var player = GetPlayerPosition();
            LastSpokenEnemy = new ScanTarget
            {
                Name = name ?? "",
                Position = pos,
                Distance = player.HasValue ? HorizontalDistance(player.Value, pos) : 0,
                Azimuth = player.HasValue ? CalcAzimuth(player.Value, pos) : 0,
                HealthPercent = -1,   // 报的时候现读，不存
                Actor = actor,
            };
            LastSpokenKind = ScanKind.Enemy;
        }
        catch (Exception ex) { A11yLog.Warning($"[Scan] 记「刚扫到的怪」异常: {ex.Message}"); }
    }

    /// <summary>「刚扫到的怪」这条记录还能不能用（2026-11-07）。<b>作废三种</b>：
    /// Actor 没了 / 已经死了 / 离玩家超过扫描半径（<see cref="EnemyScanRadius"/>）——
    /// 传送、跑远、换图之后那条老记录都落在最后一条上。
    /// <para>为什么要有它：这条记录是纯 mod 侧缓存，怪死了、人走了都没人通知它；
    /// 长按以前只认它，于是会去锁一个早就没了的东西、还念出它的名字（2026-11-07 实机那次）。</para>
    /// 读不到状态时不轻易判死（宁可照旧用）：只有"明确死了/明确太远"才作废。</summary>
    public static bool IsStaleEnemy(ScanTarget? t)
    {
        if (t == null) return true;
        var a = t.Actor;
        if (a == null || a.IsDestroyed) return true;
        try
        {
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(a);
            if (bar != null && bar.IsDead) return true;
        }
        catch { }
        try
        {
            var player = GetPlayerPosition();
            if (!player.HasValue) return false;
            return HorizontalDistance(player.Value, a.GetActorLocation()) > EnemyScanRadius;
        }
        catch { return true; }
    }

    /// <summary>重扫一次，返回<b>最近的活怪</b>（一只都没有 → null）。长按下键发现旧记录作废时用它改锁身边那只
    /// （2026-11-07）：走的是与下键短按同一条收集管线，所以"环境生物"开关、半径、名字兜底全都一致。</summary>
    public static ScanTarget? NearestLiveEnemy()
    {
        try
        {
            foreach (var t in ScanEnemies())
            {
                var a = t.Actor;
                if (a == null || a.IsDestroyed) continue;
                try
                {
                    var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(a);
                    if (bar != null && bar.IsDead) continue;
                }
                catch { }
                return t;
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[Scan] 重扫活怪异常: {ex.Message}"); }
        return null;
    }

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

    // ── 交互物扫描（右键）──────────────────────────────────────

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

            // 1) 全量：ECS 世界枚举（所有带交互组件的 actor，无内部距离限制，距离统一按 ScanRadius 过滤）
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

    /// <summary>装备/兵器表名（拾取兵器/变身类：ItemResID 可能落在装备表而非物品表）。</summary>
    static string? ResolveEquipName(int equipId)
    {
        try
        {
            var desc = b1.GameDBRuntime.GetEquipDesc(equipId);
            return B1WidgetResolvers.CleanEquipName(desc?.EquipName);
        }
        catch { return null; }
    }

    // ── 拾取物真名（2026-09-16）────────────────────────────────
    // 背景：拾取物（DropItem=3）的交互单元行名是开发遗留标签——小黄龙战死后地上那把兵器
    // （拾取后习得变身"金岚"）挂在 1003「火刀狼武器」行上；同类还有 1024「白衣秀士武器」、
    // 3004「双头鼠刀」。这几行游戏本地化表里没有条目（FUStInteractiveUnitCommDesc 的
    // Name 键只有 7 条，不含这些 id）→ 画面上显示的就是这些错名，玩家听到的"火刀狼武器"
    // 并不是 mod 读错。真名只能从掉落数据解析（与采集物"采集物测试"→"碧藕"、精魄→"幽魂"
    // 同思路）。

    /// <summary>拾取物掉落物品 ID（BUC_DropItemData.ItemResID）；0 = 无掉落数据。</summary>
    public static int PickupItemResId(AActor actor)
    {
        try
        {
            var drop = BGU_DataUtil.GetReadOnlyData<BUC_DropItemData>(actor);
            return drop == null ? 0 : drop.ItemResID;
        }
        catch { return 0; }
    }

    /// <summary>拾取物真名：掉落数据 ItemResID → 物品表名，回退装备/兵器表名。
    /// 返回 null = 解析失败（调用方保持游戏原标签）。</summary>
    public static string? ResolvePickupItemName(AActor actor)
    {
        try
        {
            int id = PickupItemResId(actor);
            if (id <= 0) return null;
            var name = ResolveItemName(id);
            if (string.IsNullOrEmpty(name)) name = ResolveEquipName(id);
            return string.IsNullOrEmpty(name) ? null : name;
        }
        catch { return null; }
    }

    /// <summary>武器拾取模板行（行名是"××武器/刀"开发遗留标签，游戏本地化表未覆盖）：
    /// 掉落数据也解析不出真名时念中性词"兵器"，而不是把错的持有者名字念给玩家。
    /// 1003 火刀狼武器 / 1024 白衣秀士武器 / 3004 双头鼠刀（三者交互半径与类型 DropItem(3) 相同）。</summary>
    public static bool IsWeaponLabelUnit(int unitId)
        => unitId == 1003 || unitId == 1024 || unitId == 3004;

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
    /// 已失去价值的交互物（持久状态 AfterInactive/BeforeInactive）追加【已激活】。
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
        int unitId = 0;
        try
        {
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data?.InteractiveUnitCommDesc != null)
            {
                resolved = B1WidgetResolvers.ResolveFText(data.InteractiveUnitCommDesc.Name);
                unitId = data.InteractiveUnitID;
                if (resolved == "复活点") return "土地庙";
            }
        }
        catch { }

        // 拾取物里"××武器/刀"模板行（1003/1024/3004）：行名是开发遗留标签（详见
        // ResolvePickupItemName）→ 掉落数据真名优先，解析不到念中性词"兵器"（2026-09-16）。
        // 判据用 unitId（BUC_InteractData.InteractiveUnitID）而不是 type：扫描主路径
        // ResolveInteractName(actor, null) 拿不到 UI 图标对象，type 恒为 null，按 type 判会漏
        // （2026-09-16 用户实测：右键扫描仍念"火刀狼武器"）。
        if (IsWeaponLabelUnit(unitId))
        {
            var real = ResolvePickupItemName(actor);
            return AppendDone(string.IsNullOrEmpty(real) ? "兵器" : real!, actor);
        }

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

    /// <summary>已交互/已失去价值的交互物追加标记（2026-09-05 措辞统一为【已激活】）：
    /// AfterInactive(3) 或 BeforeInactive(1) 均视为已交互（宝箱已开/佛头眼珠已收集/
    /// 已开大门/已摇拨浪鼓都落这两档，细分措辞对大门念"已收集"会很怪，统一【已激活】）。
    /// 判定口径见 <see cref="IsInteractDone"/>（白名单：只认宝箱/采集物/剧情道具，
    /// TaskNpc(马面)/boss 等即使 state 落 AfterInactive/BeforeInactive 也不加）。</summary>
    public static string AppendDone(string name, AActor actor)
        => IsInteractDone(actor) ? $"{name}【已激活】" : name;

    /// <summary>本轮回这个单位死了没有 —— 游戏自己的**死亡单位台账**（2026-10-01 新增）。
    /// `BIC_GlobalActorData.GetActorAliveState(键)`：表里没这个键 = 默认活着。
    /// 存档侧对应 `ArchiveB1.LevelArchiveBaseData.DeadUnitData`：
    /// 写 `BIS_LevelManager.cs:185-191`（`GlobalActorData.GetDeadUnitsDataToArchive()`），
    /// 读回 `:140-144`（`Evt_LoadActorAliveState`），进轮回整表重建（`:59-63`）⇒ **按本轮回**。
    /// 这是"boss 本轮回打没打过"的**权威判据**，游戏自己在 `FGuardCondition_UnitsDead` 里用的也是它。
    ///
    /// **影神图（`RoleCs.Collection.MonsterCollectionList[].StoryStatus.CollectionStage`）不是**：
    /// 它跨轮回保留（`b1ui-all.cs:213536-213547` 的轮回清理名单里没有 Collection），
    /// 只说明"曾经打死过"。二周目拿它判本轮回必然虚报。
    ///
    /// 返回 null = 台账读不到（不在游戏里 / 世界没就绪）——调用方**不许**把 null 当活着或死了，
    /// 只能退回别的判据。</summary>
    public static bool? IsUnitDead(UObject? world, string unitGuid)
    {
        if (world == null || string.IsNullOrEmpty(unitGuid)) return null;
        try
        {
            var gad = BGU_DataUtil.GetGameInstanceReadonlyData<IBIC_GlobalActorData, BIC_GlobalActorData>(world);
            if (gad == null) return null;
            return !gad.GetActorAliveState(unitGuid);
        }
        catch (Exception ex)
        {
            if (!_warnedUnitDead)
            {
                _warnedUnitDead = true;
                A11yLog.Error($"[EnvironmentScanner] 死亡单位台账读取异常（后续同类只记一次）: {ex.Message}");
            }
            return null;
        }
    }

    static bool _warnedUnitDead;

    /// <summary>这个交互物是不是"已经交互过、再也没价值了"（宝箱已开 / 采集物已采 / 大门已开 /
    /// 拨浪鼓已摇）。白名单只认 宝箱(StandardObj/StrangeBox)/采集物(Collection)——
    /// TaskNpc(马面)/boss 等即使 state 落 AfterInactive/BeforeInactive 也不算
    /// （血条单位死亡也落这档，不能当成"已激活"）。
    /// 2026-09-24 加：扫描播报给这类目标加"【已激活】"后缀，玩家一眼（一耳朵）知道不用再跑一趟。
    /// （原先还被传送落点微调用来跳过已开过的目标；那套微调已于 2026-09-24 晚撤掉。）
    ///
    /// ⚠️ 2026-10-01 已知局限：`BeforeInactive(1)` 是 `OnSendUpdateInteractGroup` 写的
    /// "此刻这个交互组不可交互"默认桶，**不代表已经干预过**（一份"开局什么都没做"的存档里
    /// 就有 180 条记录是 1）。这里保留 1 是因为**机关类**（大门/拨浪鼓）交互完确实落 1
    /// （团队实机探针），但它在宝箱上是假信号。
    /// ⇒ **两个概览（ChestOverview / RareMaterialOverview）已改成只认 3**，这里的后缀只是
    /// "可能已激活"的提示，**冲突时以概览为准**。要彻底修这里，得先按交互类型分开定判据。</summary>
    public static bool IsInteractDone(AActor actor)
    {
        try
        {
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data == null) return false;
            var type = data.InteractiveUnitCommDesc?.InteractType;
            if (type != EInteractType.StandardObj && type != EInteractType.StrangeBox && type != EInteractType.Collection)
                return false;
            var st = data.InteractUnitStatePersistent;
            return st == EBGUInteractUnitState.AfterInactive || st == EBGUInteractUnitState.BeforeInactive;
        }
        catch { return false; }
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
        var enemyList = new List<AActor>();
        int ambientFiltered = 0;   // 被"环境生物"开关挡掉的数量（只进日志，便于复盘）
        try
        {
            AreasData.TryLoad();
            var playerPos = GetPlayerPosition();
            if (playerPos == null)
            {
                A11yLog.Info("[Scan] 怪物扫描: 读不到玩家位置（GetControlledPawn 为空）");
                return result;
            }
            var player = WkUtils.GetControlledPawn();   // 环境生物判据要用（敌我阵营）

            // UWorld 全量枚举：站桩怪物同样可扫到（不依赖战斗血条）
            enemyList = WorldEntityScanner.GetEnemyActors();
            foreach (var unit in enemyList)
            {
                try
                {
                    if (unit == null || unit.IsDestroyed) continue;
                    var pos = unit.GetActorLocation();
                    var dist = HorizontalDistance(playerPos.Value, pos);
                    if (dist > EnemyScanRadius) continue;

                    // 环境生物开关（Ctrl+Q，默认不扫）：关着的时候小动物直接不进列表——
                    // 既不念、也不能长按下键锁定（2026-09-21 用户需求）
                    if (!ScanAmbientCreatures && IsAmbientForScan(unit, player))
                    {
                        ambientFiltered++;
                        continue;
                    }

                    var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(unit);
                    // 血量：血条数据被游戏点亮时用血条字段；第六章花果山那类"没点亮"的单位
                    // （BarType=None）血条字段恒为 0，照念会念成"0%"——改用游戏属性口径 Hp/HpMax
                    // （读不到给 -1，播报自动省略血量段）。2026-09-20 修。
                    float hpPct = bar != null ? bar.BloodBarPercent * 100f : -1f;
                    if (bar == null || bar.BarType == BtlShare.EBGUBloodBarType.None)
                        hpPct = WorldEntityScanner.ReadHpPercent(unit);

                    // 名字：先运行时解析，再查地图静态表（Boss/头目 坐标匹配，2026-08-11 修复：
                    // 实测坐标偏差可达 40+ 米（广智 areas.json 记录 vs story-coords 实测 ≈ 45 米），
                    // 且 Z 数据不一致，50 米 3D 上限会漏匹配回退"Boss"——改用 100 米水平距离，
                    // 与扫描半径（60m 水平）口径一致，覆盖偏差 + Boss 80m 活动范围）
                    // 2026-10-08 用户要求「不希望扫到怪物和boss」：没真名的单位由 ResolveUnitName 直接给
                    // 游戏自己的等级兜底词（妖王/头目/小妖，见 EnemyTracker.UnnamedWord），
                    // 所以这里**不再**把「怪物」改写成「Boss」（isBoss 那套提升逻辑一并删掉）。
                    string name = ResolveUnitName(unit, out _);   // 内部已含"限当前地图"坐标兜底（2026-09-03）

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
        // 扫怪结果进日志（与建筑扫描同款：名字@距离(血量%)）——"下键说附近没有怪物"这类反馈
        // 事后要能复盘，光靠播报是查不出来的（2026-09-20 花果山那次的教训）。
        A11yLog.Info($"[Scan] 怪物扫描: 敌人列表={enemyList.Count} 半径{EnemyScanRadius:F0}米内={result.Count}" +
                     (ambientFiltered > 0 ? $"（已滤环境生物 {ambientFiltered} 个，Ctrl+Q 可含）" : "") +
                     (result.Count > 0
                        ? ": " + string.Join(" | ", result.Select(DescribeEnemy))
                        : ""));
        return result;
    }

    /// <summary>环境生物判定（"下键扫不扫它"，2026-09-21 Ctrl+Q 开关用）：三条判据任一命中即算环境生物。
    ///   ① 已知 2.0 猎场环境生物单位ID（<see cref="EnemyTracker.IsAmbientPrey"/>，4180~4185 六只猎物 +
    ///      4718 青蛙、4499 大铁球、1000/4191/1402 占位空单位）——精确，零误伤。**这批游戏都挂了"敌对"阵营旗**
    ///      （用户实机确认它们不会打人），所以只能靠ID表，② 那条对它们不生效；
    ///   ② 游戏口径敌我：玩家和它**不在敌对阵营**（<c>BGUFunctionLibraryCS.BGUIsEnemyTeam</c> 为 false），
    ///      且它**没有交互数据** —— 通用兜底，以后游戏再撒"非敌对"的环境生物能自动认出来；
    ///      带交互数据的非敌对单位（第六章蟋蟀那类骑乘/剧情单位）不算环境生物、照旧扫得到；
    ///   ③ 资产名里的物种词命中「环境生物词表」（<see cref="EnemyTracker.IsAmbientPreyByName"/>，
    ///      2026-09-23 补老鼠）——同批 2.0 猎场野生动物里，死亡表没有资产路径、拿不到 resId 的那些。
    /// 判据与 <see cref="Battle.CombatGate"/> 的 IsAmbientCreature 同源（那边判"算不算战斗"，用同一张ID表）；
    /// 读不到玩家/异常 → 返回 false（宁可多扫，不可漏掉真怪）。
    /// 2026-09-29：同一张表还收进了火焰山环道的**大铁球**（4499，会打人但属"机关"）——
    /// 它也一样默认不列进扫怪结果，要含它按 Ctrl+Q（它不列进来只为少刷屏，不是因为它无害）。
    /// 2026-10-15：再收进**占位空单位**（1000/4191/1402，第六章打螳螂那关/水帘洞后山反复扫到的
    /// 「空单位」）——它不是怪，是游戏自己的占位 tamer（证据见 EnemyTracker.IsAmbientPrey 的注释），
    /// 默认不列；顺带也就不再进战斗闸门（同 CombatGate 那张表，两边判据同源）。</summary>
    static bool IsAmbientForScan(AActor unit, AActor? player)
    {
        try
        {
            int resId = (unit as BGUCharacterCS)?.GetResID() ?? 0;
            if (EnemyTracker.IsAmbientPrey(resId)) return true;
            if (EnemyTracker.IsAmbientPreyByName(unit)) return true;   // 第二判据：老鼠等拿不到 resId 的同批野生动物（2026-09-23）

            if (player == null || player.IsDestroyed) return false;
            if (BGUFunctionLibraryCS.BGUIsEnemyTeam(player, unit)) return false;   // 敌对 → 是真怪
            // 非敌对但带交互数据（骑乘/剧情单位）→ 不算环境生物
            if (BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(unit) != null) return false;
            return true;
        }
        catch { return false; }
    }

    /// <summary>扫描日志里单个怪物目标的描述。名字落到兜底词（妖王/头目/小妖，2026-10-08 前是"怪物/Boss/头目"）
    /// 时补上单位ID与类名——2026-09-20：新内容单位没有影神图卡时只念「怪物」，事后日志里什么线索都没有
    /// （那次神之猎场兔子只能靠攻击技能号 418355 反推 resId=4183）。正常解析出名字的目标不加后缀，日志不啰嗦。</summary>
    static string DescribeEnemy(ScanTarget t)
    {
        var s = $"{t.Name}@{t.Distance:F0}m{(t.HealthPercent >= 0 ? $"({t.HealthPercent:F0}%)" : "")}";
        if (EnemyTracker.IsUnnamedFallback(t.Name))
        {
            int resId = 0;
            string cls = "";
            try
            {
                if (t.Actor != null)
                {
                    resId = (t.Actor as BGUCharacterCS)?.GetResID() ?? 0;
                    cls = WkUtils.GetClassName(t.Actor);
                }
            }
            catch { }
            s += $"(res={resId} {cls})";
        }
        return s;
    }

    // ── 指针步进（按一次播一个，循环）──────────────────────────

    /// <summary>交互物指针步进，返回当前要播报的目标（null=无目标）。</summary>
    public static ScanTarget? NextInteractTarget()
    {
        if (_lastInteract.Count == 0) return null;
        _interactPtr %= _lastInteract.Count;   // 防越界（扫描数量变化时指针可能超界）
        var t = _lastInteract[_interactPtr];
        _interactPtr = (_interactPtr + 1) % _lastInteract.Count;
        LastSpokenInteract = t;   // 记录本次播报目标（长按右键锁定用）
        LastSpokenKind = ScanKind.Interact;   // 回车统一锁定的分发依据（2026-10-04）
        WaypointSonar.OnTargetSpoken(ScanKind.Interact, t);   // 路标声呐（2026-10-09）：开着就当场改钉到这一个
        return t;
    }

    /// <summary>怪物指针回零（下键下一次从"最近的那只"开始）。
    /// 2026-09-22 用户需求：进入战斗时由 <see cref="Battle.CombatGate"/> 重置一次——
    /// 战斗里第一下下键必定念贴脸那只，不会顺着跑图时按到一半的指针从中间某只念起。
    /// 只动怪物指针，交互物/建筑指针不受影响（指针本来是纯 mod 侧状态，与游戏锁定无关）。</summary>
    public static void ResetEnemyPointer() => _enemyPtr = 0;

    /// <summary>怪物指针步进，返回当前要播报的目标（null=无目标）。</summary>
    public static ScanTarget? NextEnemyTarget()
    {
        if (_lastEnemies.Count == 0) return null;
        _enemyPtr %= _lastEnemies.Count;   // 防越界（扫描数量变化时指针可能超界）
        var t = _lastEnemies[_enemyPtr];
        _enemyPtr = (_enemyPtr + 1) % _lastEnemies.Count;
        LastSpokenEnemy = t;   // 记录本次播报目标（长按下十字锁定用）
        LastSpokenKind = ScanKind.Enemy;   // 回车统一锁定的分发依据（2026-10-04）
        WaypointSonar.OnTargetSpoken(ScanKind.Enemy, t);   // 路标声呐（2026-10-09）：开着就当场改钉到这一个
        // 跟随锁定怪物（2026-10-27）：扫到的正是"跟着的那只"、而它现在没被锁着 → 试一次回锁。
        // 这是那个功能**唯一的人工出路**（几何类丢锁游戏不发通知，不轮询就只能靠玩家重新扫到它）。
        global::WkAccess.BM.Battle.FollowLock.OnScanned(t?.Actor);
        return t;
    }

    // ── 反向步进（键盘 Shift+O / Shift+U / Shift+I，2026-10-03 用户键位表）──
    //
    // 语义：把"往回翻"接到同一个指针上——就是"从刚念过的那个再往前退一格"。
    // 正向的 NextXxxTarget 是"先念、后进指针"，所以按键那一刻指针指向的是**下一个**要念的，
    // 刚念过的那个在 ptr-1；想让它念"刚念过的再往前一个"（ptr-2），把指针先退两步再走正向那一步
    // ——正向那一步会把指针补成 ptr-1，正好等于"刚念过的"（下一次正向会重念它，符合"翻回来"的手感）。
    //
    // 例（列表 4 项，下标 0~3）：正向念 0、1、2（此刻 ptr=3），接着反向依次念 1、0、3、2、1…
    // （一路往回退，退到头绕到末尾，不会卡在某一项）。三个指针各退各的，与正向混着按也不会乱。

    /// <summary>指针退到"上一个要念的位置"：站在"下一个要念的"位置 <paramref name="ptr"/> 上退两步，
    /// 负数按圈绕回末尾（ptr=0 时退回倒数第二个，这是"这一轮还没念过就按反向"的自然落点）。</summary>
    static int BackPtr(int ptr, int n) => (((ptr - 2) % n) + n) % n;

    /// <summary>交互物指针反向步进（键盘 Shift+O）：上一个播报过的交互物（绕圈）。</summary>
    public static ScanTarget? PrevInteractTarget()
    {
        if (_lastInteract.Count == 0) return null;
        _interactPtr = BackPtr(_interactPtr, _lastInteract.Count);
        return NextInteractTarget();
    }

    /// <summary>怪物/Boss 指针反向步进（键盘 Shift+I）：上一只播报过的怪（绕圈）。</summary>
    public static ScanTarget? PrevEnemyTarget()
    {
        if (_lastEnemies.Count == 0) return null;
        _enemyPtr = BackPtr(_enemyPtr, _lastEnemies.Count);
        return NextEnemyTarget();
    }

    /// <summary>建筑指针反向步进（键盘 Shift+U）：上一座播报过的建筑（绕圈）。</summary>
    public static ScanTarget? PrevBuildingTarget()
    {
        if (_lastBuildings.Count == 0) return null;
        _buildingPtr = BackPtr(_buildingPtr, _lastBuildings.Count);
        return NextBuildingTarget();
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

    /// <summary>该土地庙 actor 是否为招魂幡（隐藏复活点，非可传送真庙）。
    /// 招魂幡与真庙同名（照鉴湖 3003/3004、下层 3027/3005、龟岛 3008/3013），
    /// 不滤会导致扫描双份、剧情导航串到招魂幡（2026-09-01 实锤）。</summary>
    public static bool IsZhaoHunFan(AActor actor)
    {
        try
        {
            var rp = BGU_DataUtil.GetReadOnlyData<BUC_RebirthPointData>(actor);
            if (rp == null || rp.RebirthPointConfigID <= 0) return false;
            var desc = b1.BGW_GameDB.GetRebirthPointDesc(rp.RebirthPointConfigID);
            if (desc == null) return false;
            return desc.IsZhaoHunFan == EGSYesNo.Yes;
        }
        catch { }
        return false;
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

    /// <summary>锁定点传送用的"实时坐标"（2026-09-17）：土地庙取重生/交互点，其它单位取 actor 位置。
    /// 起因（用户实测）：左键扫描锁定传送取的是庙的"模型原点"（GetActorLocation），
    /// 比真实交互点偏 2 米、高 4 米，传过去被碰撞挤下去——濯垢泉两个入口落点差 7 米。
    /// 扫描播报的距离本来就用重生点，这里统一成同源，与剧情菜单传送口径一致。
    /// 非土地庙（宝箱/怪等）没有 BUC_RebirthPointData → 原样返回 actor 位置，行为不变。</summary>
    public static FVector ResolveLiveTargetPos(AActor actor)
    {
        var loc = actor.GetActorLocation();
        return ResolveBuildingPosition(actor, EInteractType.RebirthPoint, loc);
    }

    /// <summary>NPC 真实名字（任务 NPC 用）：读 BUC_InteractData.InteractiveUnitCommDesc.Name
    /// （本地化 key，ToFText 解析）。失败回退"NPC"。</summary>
    public static string ResolveNpcName(AActor actor)
    {
        try
        {
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data?.InteractiveUnitCommDesc != null)
            {
                var resolved = B1WidgetResolvers.ResolveFText(data.InteractiveUnitCommDesc.Name);
                if (!string.IsNullOrEmpty(resolved)) return resolved;
            }
        }
        catch { }
        return "NPC";
    }

    /// <summary>单位 → 正确名字（怪物扫描/击败播报共用，2026-09-03 抽公共函数）：
    /// ①任务 NPC（兼挂血条+交互组件）优先交互真名（修马面误报"火焰山土地"）；
    /// ②怪物名字表（影神图卡片）；③坐标兜底（限当前地图，修跨地图误匹配）。
    /// isBossLike：坐标兜底命中 boss 分类点 → true（调用方提升 isBoss，保留原扫描行为）。
    /// 2026-09-10：③对 Boss/精英级单位追加第二段 renwu（任务人物）分类兜底——修"辰龙"类
    /// NPC 型 Boss 念"Boss"：这类单位不挂交互组件、影神图无卡、图鉴未收录，名字三级全空，
    /// 而驻点在 areas.json 登记为 renwu（原只搜 boss/toumu，38m 内也匹配不上）。
    /// 先搜原分类再补搜 renwu：已有 boss/toumu 匹配的行为完全不变，renwu 只当额外救生网；
    /// 普通小怪不加 renwu（防把任务 NPC 点名字套到路过小怪头上）。
    /// 2026-09-17：③分两轮——先在"同层"（高度差 ≤ 25 米）登记点里找两类，找不到再整轮退回
    /// "只比平面距离"的老逻辑（老逻辑永远兜得住，只是会被上下层的点抢名字）。
    /// 2026-09-21：③**只对 Boss/精英级单位（BossBar/EliteBar）生效**，小怪与环境生物一律不借名字
    /// ——认不出就不借（详见 ③ 处注释与 docs/LESSONS-新内容单位名字.md 第五节）。
    /// 2026-10-08：没真名时**不再返回「怪物」**，而是 <see cref="EnemyTracker.UnnamedWord"/> 的等级兜底词
    /// （妖王/头目/小妖）；第②步的"是不是没解析出真名"改用 <see cref="EnemyTracker.IsUnnamedFallback"/> 判。</summary>
    public static string ResolveUnitName(AActor unit, out bool isBossLike)
    {
        isBossLike = false;
        // ① 任务 NPC（马面等）优先用交互组件真名，不走怪物卡片表——否则 ResID 在影神图表里可能错映射
        var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(unit);
        if (idata?.InteractiveUnitCommDesc != null)
        {
            var npc = ResolveNpcName(unit);
            if (npc != "NPC") return npc;
        }
        // ② 怪物名字表（没真名时返回等级兜底词：妖王/头目/小妖，2026-10-08 起不再是「怪物」）
        var name = EnemyTracker.ResolveEnemyName(unit);
        if (!EnemyTracker.IsUnnamedFallback(name)) return name;
        // ③ 坐标兜底（限当前地图 100m 水平匹配，2026-09-03 修跨地图误匹配）
        //    2026-09-17 分两轮："同层优先" → 再退回"只比平面距离"的老逻辑。
        //    起因（用户实测）：八戒二战时下键扫怪把满血在打的猪八戒念成"琴螂仙"——
        //    琴螂仙登记点在上一层（高 112 米）、平面只差 17 米，"头目"类一击命中就返回，
        //    同层 22 米的【猪八戒】（登记为 renwu）永远轮不到。同一函数也供击败播报使用。
        //    2026-09-21 收紧：**只给 Boss/精英级单位借名字**（isBig），小怪/环境生物一律不借。
        //    起因（用户实测，第一章苍狼林）：2.0 环境生物青蛙（resId=4718 Unit_szlc_Bullfrog_02_C，
        //    游戏自己的名字表里没有它）蹲在广智/赤髯龙登记点 74~99 米外，被借成了「广智」「赤髯龙」
        //    ——用户下键听到「广智，100%，左方，19米」，可广智早打死了、坐标也对不上（同一轮 5 只
        //    青蛙全被借名：1 只广智 + 4 只赤髯龙；名字按用户要求用游戏自己的词「青蛙」）。同一批踩坑还有
        //    4441/4442：在 1000 米高度差外被借成「火焰山土地/阴阳鱼」。小怪没有名字源就不借名字
        //    （2026-10-08 起小怪念等级兜底词「小妖」，这两个 unit 也已在手工表里定名「阴阳鱼」）；
        //    借 80~100 米外的 Boss 名是**编造**，比等级兜底词更糟。（LESSONS-新内容单位名字.md 第五节「遗留」的根治做法。）
        var pos = unit.GetActorLocation();
        var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(unit);
        bool isBig = bar != null && (bar.BarType == BtlShare.EBGUBloodBarType.BossBar ||
                                     bar.BarType == BtlShare.EBGUBloodBarType.EliteBar);
        int resId = (unit as BGUCharacterCS)?.GetResID() ?? 0;
        if (!isBig) return name;   // 小怪/环境生物：不借 Boss 登记点的名字（2026-09-21）
        AreasData.Point? near = null;
        bool sameFloorHit = false;
        foreach (bool firstRound in new[] { true, false })
        {
            double zTol = firstRound ? SameFloorZDiff : 0;   // 第一轮同层，第二轮不限高度（老逻辑）
            near = AreasData.GetNearestInCurrentMap(pos.X, pos.Y, pos.Z, new[] { "boss", "toumu" }, 100.0, zTol);
            // 2026-09-10 第二段：Boss/精英级单位再搜任务人物点（NPC 型 Boss 驻点登记在 renwu）
            if (near == null)
                near = AreasData.GetNearestInCurrentMap(pos.X, pos.Y, pos.Z, new[] { "renwu" }, 100.0, zTol);
            if (near != null) { sameFloorHit = firstRound; break; }
        }
        if (near != null)
        {
            isBossLike = near.Category == "boss";
            double dx = near.X - pos.X, dy = near.Y - pos.Y;
            double flat = Math.Sqrt(dx * dx + dy * dy) / 100.0;
            double dz = Math.Abs(near.Z - pos.Z) / 100.0;
            // 2026-09-17 从 Debug 提到 Info：名字是"借"地图登记点来的，出问题时必须能在日志里看见借了谁
            LogFallbackOnce(resId,
                $"[Scan] 坐标兜底: {near.Name}({near.Category}) 平面{flat:F0}米 高度差{dz:F0}米 {(sameFloorHit ? "同层" : "任意层(老逻辑)")} resId={resId}");
            return near.Name;
        }
        // 兜底也失败：Boss/精英级单位把单位ID+坐标记进日志（手工补"单位ID→名字"表的原始素材）
        LogFallbackOnce(resId, $"[Scan] 名字解析失败(Boss/精英): resId={resId} 位置=({pos.X:F0},{pos.Y:F0},{pos.Z:F0})");
        return name;   // 兜底失败：等级兜底词（妖王/头目/小妖，2026-10-08 起不再返回「怪物」）
    }

    /// <summary>"同层"高度容差（米，2026-09-17）：坐标兜底第一轮只收高度差不超过它的登记点。
    /// 取 25 米——本作关卡分层最密的是小西天（层界间隔 30 米），25 米既不把上下层算成同层，
    /// 又给登记点的高度噪声留余量；超出就交给第二轮（老逻辑）兜住，不会比原来更差。</summary>
    const double SameFloorZDiff = 25.0;

    /// <summary>兜底日志去重（resId → 上次那行）：按一次下键最多扫 8 个目标，
    /// 同一单位同一结果只记一次，防刷屏（2026-09-17）。</summary>
    static readonly Dictionary<int, string> _fallbackLogged = new();

    static void LogFallbackOnce(int resId, string line)
    {
        lock (_fallbackLogged)
        {
            if (_fallbackLogged.TryGetValue(resId, out var last) && last == line) return;
            _fallbackLogged[resId] = line;
        }
        A11yLog.Info(line);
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
                    if (type == EInteractType.RebirthPoint && IsZhaoHunFan(actor)) continue;   // 招魂幡不报（同名双份）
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
                    if (IsZhaoHunFan(actor)) continue;   // 招魂幡不报（同名双份）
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
        LastSpokenKind = ScanKind.Building;   // 回车统一锁定的分发依据（2026-10-04）
        WaypointSonar.OnTargetSpoken(ScanKind.Building, t);   // 路标声呐（2026-10-09）：开着就当场改钉到这一个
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
        double yaw = PathGuidance.GetPlayerYaw();
        double rel = az - yaw;
        rel = ((rel % 360) + 360) % 360;
        return rel;
    }
}
