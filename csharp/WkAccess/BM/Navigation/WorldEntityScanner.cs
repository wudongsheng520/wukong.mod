using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 世界实体全量枚举（2026-08-10 起统一使用 UWorld 官方 GetAllActorsOfClassList 枚举）：
/// 怪物/Boss 按 BUC_UnitBarInfoData（BarType ∈ Boss/Enemy/Elite）过滤，
/// 交互物按 BUC_InteractData 过滤，土地庙按 BGURebirthPointBase 过滤。
/// 2026-09-20：血条数据没被游戏点亮的单位（BarType=None，第六章花果山的天兵就是这类）
/// 追加游戏口径判敌（BGUIsEnemyTeam + BGUIsUnitDead）——这类单位血条字段全是空的，
/// 只靠血条过滤会"看着怪打你却扫不到"（用户实测），详见 EnsureCache 的补漏分支。
/// 2026-08-28：任务 NPC 兼挂血条+交互组件时（如马面），同时进敌人与交互物两列表，
/// 右键交互扫描与下十字怪物扫描都能扫到。
/// 之前用 ECS 反射枚举（BGW_ECSWorld → EntityManager → Archetype → Chunk）不稳定会漏单位，
/// 官方枚举每次稳定全量（探针实锤：ECS 282/275 实体时有时无，牯护院 EliteBar 扫不到）。
/// </summary>
public static class WorldEntityScanner
{
    // ── 三合一枚举 + 场景缓存（2026-08-27 性能优化，老师方案）──
    // 一次 GetAllActorsOfClassList 分流收集三类目标（交互物/敌人/土地庙），缓存供多个
    // 消费者共享——之前每个调用方各自全量枚举：CombatGate 兜底 2s、AttackAlertMonitor 3s、
    // RebirthPointLibrary 20s 各一遍，菜单翻站还一次枚举两遍。
    // cached=true 用缓存（陈旧度 ≤ 最近一次强制枚举，由 3s 战斗订阅周期刷新）；
    // cached=false（默认）强制重新枚举（按键扫描/战斗订阅要最新）并刷新缓存。
    // 场景切换（进图/传送）由 SceneMonitor 调 InvalidateCache 失效。
    static List<AActor>? _cacheInteractables;
    static List<AActor>? _cacheEnemies;
    static List<AActor>? _cacheLandmarks;
    static string? _cacheMapName;
    static bool _cacheValid;

    /// <summary>场景切换（进图/传送落地）时调用：缓存失效，下次枚举重建。</summary>
    public static void InvalidateCache()
    {
        _cacheValid = false;
        _cacheMapName = null;
        _cacheInteractables = null;
        _cacheEnemies = null;
        _cacheLandmarks = null;
        // 2026-10-23：boss 房间闸门的缓存也跨图重来（万一这张图读不到房间表，下一张图再试）
        _roomByGuid = null;
        _roomMapFailed = false;
        _roomLogged.Clear();
    }

    /// <summary>确保缓存有效（一次全量枚举按组件分流三类；跨图保护：地图名变化自动失效）。</summary>
    static void EnsureCache(bool cached)
    {
        if (cached && _cacheValid && _cacheEnemies != null) return;
        string mapName = "";
        try { mapName = WkUtils.GetWorld()?.GetName() ?? ""; } catch { }
        if (cached && _cacheValid && _cacheEnemies != null && _cacheMapName == mapName) return;

        var interactables = new List<AActor>();
        var enemies = new List<AActor>();
        var landmarks = new List<AActor>();
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null)
            {
                A11yLog.Debug("[WorldEntityScanner] World 不可用");
            }
            else
            {
                var actors = world.GetAllActorsOfClassList<AActor>();
                if (actors == null)
                {
                    A11yLog.Debug("[WorldEntityScanner] GetAllActorsOfClassList 不可用");
                }
                else
                {
                    // 排除玩家自己（玩家单位也有数据组件，不属于"可交互物"/敌人）
                    var playerPawn = WkUtils.GetControlledPawn();
                    bool HasPlayerPawn() => playerPawn != null && !playerPawn.IsDestroyed;

                    foreach (var actor in actors)
                    {
                        if (actor == null || actor.IsDestroyed) continue;
                        if (HasPlayerPawn() && ReferenceEquals(actor, playerPawn)) continue;

                        // 土地庙：地标导航专用（交互物扫描也排除它，归左键导航）
                        if (actor as BGURebirthPointBase != null) { landmarks.Add(actor); continue; }

                        // 敌人：血条组件 + BarType ∈ Boss/Enemy/Elite（站桩可扫）。
                        // 尸体判定用血量（2026-08-11 修复）：血条"死"标志不可靠（实测误报两次：
                        // 广智战前状态、玩家死亡重置都会把活怪标成"死"），用 IsDead 过滤会把战前
                        // 状态的活怪从全量扫描里漏掉。真尸体血量归零同样被过滤；活怪血量 >0 必扫到。
                        var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
                        if (bar != null && bar.BloodBarPercent > 0f)
                        {
                            var bt = bar.BarType;
                            if (bt == BtlShare.EBGUBloodBarType.BossBar ||
                                bt == BtlShare.EBGUBloodBarType.EnemyBar ||
                                bt == BtlShare.EBGUBloodBarType.EliteBar)
                            {
                                // 2026-10-23：同一场 boss 战里"还没上场的那具身体"不进列表（白衣秀士两条）
                                if (IsDormantBossBody(actor, out _)) continue;
                                enemies.Add(actor);
                                // 任务 NPC（如马面，EnemyBar）兼挂交互组件时并入交互物列表供右键扫描；
                                // BossBar/EliteBar 是 boss/精英，归下键怪物扫描，不进右键交互物（2026-09-05 修虎先锋误报）
                                if (bt == BtlShare.EBGUBloodBarType.EnemyBar)
                                {
                                    var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                                    if (idata != null && idata.InteractiveUnitCommDesc != null) interactables.Add(actor);
                                }
                                continue;
                            }
                        }

                        // 2026-09-20 补漏（第六章花果山"没血条的天兵"，用户实测 + 探针实锤）：
                        // 血条口径失灵的单位（没有血条数据 / BarType=None）问游戏自己的敌我判断。
                        // 起因：花果山犬天兵（resId=1888）血条数据组件在，但整条数据没被游戏点亮
                        // （BarType=None、BloodBarPercent=0、IsInBattle=False、IsDead=False），
                        // 上面那套血条过滤永远收不到 → 下键说"附近没有怪物"、战斗闸门也不进战斗。
                        // 游戏口径对照实锤（2026-09-20 06:17 花果山，同一帧）：
                        //   犬天兵 8/16/34/41m  BGUIsEnemyTeam=True  BGUIsUnitDead=False  → 收
                        //   尸体   2m          BGUIsEnemyTeam=True  BGUIsUnitDead=True   → 不收
                        //   猪八戒 5m(resId=5099) BGUIsEnemyTeam=False                    → 不收（友军不误报）
                        // 只在血条口径失灵时才走这条路：条型正常的单位（1~5 章全部怪）行为一字不变。
                        if ((bar == null || bar.BarType == BtlShare.EBGUBloodBarType.None)
                            && HasPlayerPawn() && playerPawn is AActor pawnActor
                            && actor is BGUCharacterCS chrAct && IsHostileAlive(pawnActor, chrAct))
                        {
                            // 2026-10-23：同一条闸门（没血条口径的单位也会是 boss 战的第二具身体）
                            if (IsDormantBossBody(actor, out _)) continue;
                            enemies.Add(actor);
                            continue;
                        }

                        // 交互物：有 BUC_InteractData 组件
                        var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                        if (data != null && data.InteractiveUnitCommDesc != null) interactables.Add(actor);
                    }
                }
            }
            A11yLog.Debug($"[WorldEntityScanner] 枚举分流: 交互物 {interactables.Count} / 敌人 {enemies.Count} / 土地庙 {landmarks.Count}");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[WorldEntityScanner] 枚举异常: {ex.Message}");
        }

        _cacheInteractables = interactables;
        _cacheEnemies = enemies;
        _cacheLandmarks = landmarks;
        _cacheMapName = mapName;
        _cacheValid = true;
    }

    /// <summary>枚举所有带 BUC_InteractData 组件的交互物 actor（cached=true 用场景缓存，默认强制最新）。
    /// 2026-08-10：与怪物扫描同步改用 UWorld 官方枚举（GetAllActorsOfClassList），
    /// 不再反射 ECS 内部结构（ECS 枚举已实锤不稳定会漏单位）。</summary>
    public static List<AActor> GetInteractableActors(bool cached = false)
    {
        EnsureCache(cached);
        return _cacheInteractables ?? new List<AActor>();
    }

    /// <summary>枚举所有敌人/Boss actor（全量，静默站桩也能扫到；cached=true 用场景缓存，默认强制最新）。</summary>
    /// <remarks>
    /// 过滤条件：有 BUC_UnitBarInfoData（战斗单位）且 BarType ∈ {BossBar, EnemyBar, EliteBar}。
    /// 站桩怪物同样有血条组件（只是血条 UI 不显示），因此无需进入战斗。
    /// 2026-09-20 追加第二条口径（血条口径失灵时）：血条数据没被游戏点亮的单位
    /// （没有血条数据 / BarType=None，实测第六章花果山的天兵就是这类）改问游戏自己——
    /// BGUIsEnemyTeam(玩家, 单位) 判敌 + BGUIsUnitDead 排尸体。条型正常的单位仍走血条口径，
    /// 行为与从前一字不差。详见 EnsureCache 里的补漏分支。
    /// 2026-08-10 修复：改用 UWorld 官方全量枚举（GetAllActorsOfClassList）替代 ECS 反射枚举——
    /// 探针实锤 ECS ArchList 枚举不稳定（同一位置两次枚举实体数 282/275，牯护院 EliteBar 时有时无，
    /// 导致"怪物就在眼前却扫不到"）；World Actor 枚举每次稳定抓到全部单位（含 Boss/精英）。
    /// </remarks>
    public static List<AActor> GetEnemyActors(bool cached = false)
    {
        EnsureCache(cached);
        return _cacheEnemies ?? new List<AActor>();
    }

    /// <summary>枚举所有土地庙（BGURebirthPointBase）actor，用于地标导航（cached=true 用场景缓存，默认强制最新）。
    /// 2026-08-10：统一改用 UWorld 官方枚举（与怪物/交互物扫描一致，ECS 反射枚举已弃用）。</summary>
    public static List<AActor> GetLandmarkActors(bool cached = false)
    {
        EnsureCache(cached);
        return _cacheLandmarks ?? new List<AActor>();
    }

    // ── 游戏口径判敌 / 判交战 / 读血（2026-09-20 第六章花果山"没血条的天兵"）──────────
    // 这三支都是游戏自己暴露的 API（BtlSvr.Main 的 BGUFunctionLibraryCS），
    // 用于血条数据（BUC_UnitBarInfoData）没被点亮的单位——那类单位上全套血条字段恒为
    // None/0/False，靠血条判敌判交战全都失灵。

    /// <summary>游戏口径判敌且活着：BGUIsEnemyTeam(玩家, 单位) 为真 且 BGUIsUnitDead 为假。
    /// 实锤（2026-09-20 花果山）：犬天兵 True/False，猪八戒 False，尸体 True/True。</summary>
    public static bool IsHostileAlive(AActor player, BGUCharacterCS unit)
    {
        try
        {
            if (!BGUFunctionLibraryCS.BGUIsEnemyTeam(player, unit)) return false;
            return !BGUFunctionLibraryCS.BGUIsUnitDead(unit);
        }
        catch { return false; }
    }

    /// <summary>单位是否在交战：血条数据（能读到时）优先，读不到或没点亮时问游戏自己。
    /// 第六章花果山实锤：犬天兵肉搏时 BGUIsUnitInBattle=True，玩家自己也 True，
    /// 所以这条只能当"是否在打"用，敌我仍要靠 IsHostileAlive。</summary>
    public static bool IsUnitInBattle(AActor unit, BUC_UnitBarInfoData? bar)
    {
        if (bar != null && bar.IsInBattle) return true;
        try { return BGUFunctionLibraryCS.BGUIsUnitInBattle(unit); }
        catch { return false; }
    }

    /// <summary>血量百分比（游戏属性口径）：BUC_UnitBarInfoData 没被点亮的单位（第六章天兵）
    /// 血条字段恒为 0，扫怪不能照念"0%"——改用属性 Hp/HpMax。读不到返回 -1（播报自动省略血量段）。</summary>
    public static float ReadHpPercent(AActor unit)
    {
        try
        {
            float hp = BGUFunctionLibraryCS.GetAttrValue(unit, BtlShare.EBGUAttrFloat.Hp);
            float max = BGUFunctionLibraryCS.GetAttrValue(unit, BtlShare.EBGUAttrFloat.HpMax);
            if (max <= 0f) return -1f;
            return Math.Max(0f, Math.Min(100f, hp / max * 100f));
        }
        catch { return -1f; }
    }

    // ── boss 战"一房多具身体"闸门（2026-10-23，起因：白衣秀士扫到两个）─────────────────────
    // 玩家反馈（实机）：打白衣秀士时下键扫到两个「白衣秀士」，一个在打、一个是这个 boss 的二阶段，
    // 锁定目标被干扰。机制：这 boss 的两具身体**同时存在**，都带血条、都敌对，mod 原来的口径
    // （有血条 / 敌对且活着）两条都收 → 扫怪两条、回车可能锁到还没上场的那具（游戏挑目标有
    // "看得见 + CameraLockDist + 不可锁定状态"几道闸；拒锁后 mod 会先退强行锁定 + 带路导航，
    // 10 米以外还会把准心转过去、再连试两次原生锁（2026-10-28 口径），玩家听到"强行锁定成功"
    // 却打不到）。
    //
    // 判据只用游戏自己的数据与函数，不猜名字、不猜距离（2026-10-23 反编译核对）：
    //   ① 一场 boss 战 = 一个 boss 房间：官方表 `FUStBossRoomConfigDesc`（`BGW_GameDB` 启动时缓存成
    //      「关卡 → {房间ID: GUID 列表}」，一个房间列着这场战会出场的**全部身体**）。
    //      解表核对（`pakdata\raw\FUStBossRoomConfigDesc.data`）：85 个房间 / 103 个 GUID；
    //      白衣秀士 = 房间 1002（关卡 10 黑风山）= `UGuid.HFS.Baiyi0` + `UGuid.HFS.BaiyiT2` 两具。
    //      同表里还有别的"一房多具"：黑熊精 XiongR0/XiongX0、红孩儿+夜叉王、石猿+MGD.JSDS.P2、
    //      道士 DaoShi.Fight/Daoshi.P2；也有**两具同时上场**的（云里雾/雾里云、兴烘掀/掀烘兴）——
    //      所以闸门不能是"一个房间只留一具"，只能看"这一具此刻在不在战斗"。
    //   ② 在不在战斗：原生函数 `BGUIsUnitInBattle`（游戏自己维护的每单位战斗状态；游戏的 boss 房间
    //      状态也是拿这个口径在 `BGS_GlobalBattleStateSystem.OnUnitInBattle` 里按 GUID 逐个置位的）。
    //   ③ 单位 GUID：`BGU_DataUtil.GetActorGuid`（= `BUC_GuidData.GetFinalGuid`，与房间表里那些
    //      `UGuid.*` 键、与游戏 `Evt_BGS_UnitInBattle` 载荷里的 UnitGuid 是同一套字符串）。
    //
    // 规则：这具属于"一房多具"的房间 + 同房间有别的活体已经在战斗 + 它自己没在战斗 ⇒ 还没上场，
    // 敌人列表不收它——下键扫怪、回车/长按锁定、传送、带路导航、战斗播报读的都是这一份列表。
    //   · 同场多 boss（两具都进战斗）→ 两具都放行，一点不受影响；
    //   · 战斗没开始（房间里谁都没进战斗）→ 老行为不变，站桩的 boss 照样能扫；
    //   · 一阶段被打死/退战 → 二阶段上场时自己会进战斗 → 自动放行（一阶段尸体血量为 0 本来就被滤掉）。
    // 任何一步读不到（没有房间表 / 拿不到 GUID / 查不到房间）一律返回 false：宁可多扫，不可把真怪滤掉。

    static Dictionary<string, List<string>>? _roomByGuid;   // 单位 GUID → 同房间全部身体 GUID
    static readonly HashSet<string> _roomLogged = new(StringComparer.Ordinal);
    static bool _roomMapFailed;
    static int _roomMapRetryAt;   // 建表失败后最早再试的时刻（纯限流，不是轮询：只在扫怪时被问到才看）

    /// <summary>GUID → 同房间全部身体（只收"一房多具"的房间，单身体房间没必要掺和）。
    /// 第一次用到时建一次并缓存；<see cref="InvalidateCache"/>（换图）时重来。
    /// 建表失败（例如游戏 DB 还没初始化）不永久拉黑：隔 60 秒再试一次，免得整张图都吃不到这道闸。</summary>
    static Dictionary<string, List<string>>? RoomByGuid()
    {
        if (_roomByGuid != null) return _roomByGuid;
        if (_roomMapFailed && unchecked(Environment.TickCount - _roomMapRetryAt) < 0) return null;
        try
        {
            var rooms = BGW_GameDB.GetAllBossRoomsInAllLevel();
            if (rooms == null)
            {
                _roomMapFailed = true;
                _roomMapRetryAt = unchecked(Environment.TickCount + 60000);
                return null;
            }

            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            int multi = 0;
            foreach (var kv in rooms)
            {
                var list = kv.Value;
                if (list == null || list.Count < 2) continue;
                multi++;
                foreach (var g in list)
                {
                    if (string.IsNullOrEmpty(g)) continue;
                    if (!map.ContainsKey(g)) map.Add(g, list);
                }
            }
            _roomByGuid = map;
            A11yLog.Info($"[Scan] boss 房间表：房间 {rooms.Count} 个（一房多具 {multi} 个），GUID 索引 {map.Count} 条");
        }
        catch (Exception ex)
        {
            _roomMapFailed = true;
            _roomMapRetryAt = unchecked(Environment.TickCount + 60000);
            A11yLog.Warning($"[Scan] boss 房间表读不到（这一分钟先不放闸，稍后自动再试）: {ex.Message}");
        }
        return _roomByGuid;
    }

    /// <summary>这具身体是不是"同一场 boss 战里还没上场的那具"（判据见本节头注释）。
    /// true = 该从敌人列表里挡掉；<paramref name="fighting"/> 只是给日志/播报用的"谁在打"。</summary>
    public static bool IsDormantBossBody(AActor? actor, out string? fighting)
    {
        fighting = null;
        try
        {
            if (actor == null || actor.IsDestroyed) return false;
            var map = RoomByGuid();
            if (map == null || map.Count == 0) return false;

            string guid = BGU_DataUtil.GetActorGuid(actor);
            if (string.IsNullOrEmpty(guid)) return false;
            if (!map.TryGetValue(guid, out var members) || members == null) return false;

            // ① 它自己在战斗 → 它就是"当前这具"，放行
            if (InBattle(actor)) return false;

            // ② 同房间有没有别的活体已经在战斗（有 → 这场战开打了，它还没上场）
            var world = WkUtils.GetWorld();
            if (world == null) return false;
            foreach (var g in members)
            {
                if (string.IsNullOrEmpty(g) || string.Equals(g, guid, StringComparison.Ordinal)) continue;
                AActor? other = null;
                try { other = BGU_DataUtil.GetActorByGuid(world, g); } catch { }
                if (other == null || other.IsDestroyed) continue;
                try { if (BGUFunctionLibraryCS.BGUIsUnitDead(other)) continue; } catch { }
                if (!InBattle(other)) continue;

                fighting = $"{ActorLabel(other)}（{g}）";
                if (_roomLogged.Add(guid))
                    A11yLog.Info($"[Scan] boss 房间闸门：挡下 {ActorLabel(actor)}（{guid}）"
                                 + $"——同一场 boss 战的 {fighting} 正在战斗，这具还没上场");
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            // 只记一次：异常时按"放行"处理（门坏了不能把真怪一起关掉）
            if (_roomLogged.Add("闸门异常")) A11yLog.Warning($"[Scan] boss 房间闸门异常（按放行处理）: {ex.Message}");
            return false;
        }
    }

    static bool InBattle(AActor unit)
    {
        try { return BGUFunctionLibraryCS.BGUIsUnitInBattle(unit); } catch { return false; }
    }

    static string ActorLabel(AActor a)
    {
        try { return $"{a.GetName()} [{WkUtils.GetClassName(a)}]"; } catch { return "?"; }
    }

}