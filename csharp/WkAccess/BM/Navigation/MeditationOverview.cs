using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>一个打坐点（游戏表 <c>MeditationPointDesc</c> 的一行）+ 运行时解析结果。</summary>
public sealed class MeditationEntry
{
    /// <summary>打坐点编号（= 存档名单里记的那个数 = 游戏自己的 BUC_MeditationPointData.MeditationPointConfigID）。</summary>
    public int Id;
    /// <summary>地图编号（10/20/30/40/50）。÷10 = 第几回；表里没有 6 字头 → 第六回没有打坐点。</summary>
    public int MapId;
    /// <summary>地点名（"苍狼林山亭内"）。表里就是中文原文，不是本地化 key，拿来就能念。</summary>
    public string Name = "";
    /// <summary>这一章的地图名（"黑风山"）。**只进日志**——同一回里所有点都同图，逐个念纯属占耳朵。</summary>
    public string Scene = "";
    /// <summary>第一次打坐的奖励名（表 AwardList 第一项 → ItemDesc，24 行全是"灵光点×1"）。
    /// 从表里现读，读不到（不在游戏里/表异常）才回退"灵光点"。</summary>
    public string Award = "灵光点";

    // ── 运行时解析（BuildResolved 里填；同一 Entry 对象每次重建覆盖）──
    /// <summary>当前加载区域里的活体 actor（null = 这片区域现在没有它）。</summary>
    public AActor? Actor;
    /// <summary>是否在当前加载的这片区域里。**判据只有一条：枚举到了它的活体**（与宝箱概览同口径，
    /// 不按坐标判——子关卡之间空间重叠，坐标算出来的"就在几米外"会指向空地）。</summary>
    public bool SameMap;
    /// <summary>true = 已用过（灵光点已经领过，再来只能歇脚）；false = 没用过（第一次打坐还能拿一个）；
    /// null = 名单没读到 —— 读不到就**不说**"还能拿"，免得白跑一趟。</summary>
    public bool? Used;
    /// <summary>水平距离（米）；-1 = 不在本图/算不出。</summary>
    public double Distance = -1;
    /// <summary>方位角（0=正前，顺时针）；只有本图才有意义。</summary>
    public double Azimuth;
    public float X, Y, Z;
}

/// <summary>
/// 本章打坐点概览（2026-09-25 用户需求）：「这一回有几个打坐点、哪几个还没用过、剩下的在哪」。
///
/// **"用过没用过"怎么判**（用户最关心的一条，实机口径见下）：
///   存档里有一张"已经发过灵光点的打坐点"名单（<c>ActorProgress.AwardTalentPointMeditationList</c>，
///   里面装的是打坐点编号）。第一次在某个点坐下、拿到灵光点的那一下，游戏就把这个编号写进名单
///   （只写一次）；以后再到同一个点坐，名单里已经有它 → 不再给灵光点。所以：
///   **编号在名单里 = 用过；不在 = 没用过（还能拿一个灵光点）**。
///   游戏自己判的也是这张名单：`BUS_InteractCompImpl.UpdateFx` 拿 AwardMeditationList 把用过的点
///   光效关掉；`BUIAMeditation.DoInteractAction` 拿它决定这次要不要回血/结算奖励。我们与游戏看同一张纸，
///   不会出现"它说用过、我们报没用"。
///   ⚠ 存档里其实有三张长得很像的名单（AwardTalentPointMeditationList / AwardMeditationList /
///   MeditationsList）。离线扫 105 份逐章存档：三张**从头到尾完全一样**，所以拿字面最直白的那张当主判据，
///   另外两张也一并打进日志——万一哪天不一样，日志里能当场看出来（见 _saves-probe/med-scan.txt）。
///
/// 数据 = 游戏自己的打坐点总表 <c>GameDBRuntime.GetTBMeditationPointDesc()</c>（24 行，随游戏版本走，
/// **不需要打包任何清单文件**）。表里每行：编号 / 地名 / 地图编号(10~50) / 奖励。
///
/// 与宝箱概览的三点不同（都是数据本身决定的，不是偷懒）：
///   ① 表里**没有坐标**，所以"在不在这一片区域"只能靠活体枚举；不在本图的点只说名字，不给方向距离；
///   ② 表里**没有子关卡名**，跨子关卡的指路只能靠地名（"苍狼林山亭内"这种描述性名字就是干这个用的）；
///   ③ 一个点只有一个 actor，直接按编号配活体，不用 guid 那一套。
/// </summary>
public static class MeditationOverview
{
    // ── 游戏表（懒加载，读不到不缓存失败）────────────────────────

    static List<MeditationEntry>? _all;
    static bool _tableWarned;
    static bool _locWarned;

    /// <summary>打坐点总表（懒加载；不在游戏里/表没就绪时返回空表，下次再试）。
    /// 空表 = 菜单那一条报"这一回没有打坐点"或整组不可用，不会报错卡住。</summary>
    public static List<MeditationEntry> All
    {
        get
        {
            var cached = _all;
            if (cached != null) return cached;
            try
            {
                var list = Load(out int unresolved);
                if (list.Count == 0)
                {
                    // 游戏表读不到（绝大多数情况 = 还没进游戏）：**不缓存失败**，下次再读
                    if (!_tableWarned)
                    {
                        _tableWarned = true;
                        A11yLog.Warning("[Meditation] 打坐点表读不到（不在游戏里？），本功能暂不可用");
                    }
                    return list;
                }
                if (unresolved > 0)
                {
                    // 本地化还没就绪（地名还是 "MeditationPointDesc.4006.Name" 这种 key）：
                    // **不缓存**，下次读表时自动重试；本次照样把列表给出去（位置/状态是对的，
                    // 只有地名难看），并留一行日志——2026-09-25 实机就是这个症状。
                    if (!_locWarned)
                    {
                        _locWarned = true;
                        A11yLog.Warning($"[Meditation] 有 {unresolved}/{list.Count} 个地名没解析成中文"
                                        + "（本地化未就绪？）→ 本次先按原样显示，下次读表会自动重试");
                    }
                    return list;
                }
                _all = list;
                // 把 24 个"编号=地名"一次记全：实机对数时一眼就能看出本地化有没有解析对
                // （2026-09-25 第一次实机就是地名没解析，念成了 "MeditationPointDesc.4006.Name"）
                A11yLog.Info($"[Meditation] 打坐点表加载完成: {list.Count} 个点 —— "
                             + string.Join(" ", list.ConvertAll(e => $"{e.Id}={e.Name}")));
                return list;
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[Meditation] 打坐点表读取异常: {ex.Message}");
                return new List<MeditationEntry>();
            }
        }
    }

    /// <summary>读游戏自己的打坐点总表。<paramref name="unresolved"/> = 有几个地名没能解析成中文
    /// （本地化未就绪），调用方据此决定要不要缓存。</summary>
    static List<MeditationEntry> Load(out int unresolved)
    {
        unresolved = 0;
        var list = new List<MeditationEntry>();
        var table = GameDBRuntime.GetTBMeditationPointDesc();
        if (table == null) return list;
        foreach (var row in table.List)
        {
            if (row == null || row.Id <= 0) continue;
            var name = Loc(row.Name);
            var scene = Loc(row.SceneName);
            if (name.Length == 0 || B1WidgetResolvers.LooksLikeLocKey(name)) unresolved++;
            var e = new MeditationEntry
            {
                Id = row.Id,
                MapId = row.MapId,
                Name = name.Length > 0 ? name : "打坐点",
                Scene = scene,
            };
            // 奖励名从表里取（24 行全是 1006 灵光点 ×1）。ItemDesc.Name 同样是本地化 key。
            try
            {
                if (row.AwardList.Count > 0)
                {
                    var desc = GameDBRuntime.GetItemDesc(row.AwardList[0].Id);
                    var award = desc == null ? "" : Loc(desc.Name);
                    if (award.Length > 0 && !B1WidgetResolvers.LooksLikeLocKey(award)) e.Award = award;
                }
            }
            catch { }
            list.Add(e);
        }
        return list;
    }

    /// <summary>表里的文本字段全是**本地化 key**（实机 2026-09-25 实测：直接念会念成
    /// "MeditationPointDesc.4006.Name"），统一走 <see cref="B1WidgetResolvers.ResolveLocKey"/>：
    /// 像 key 才解析，已经是中文的原样返回，解析不出来也原样返回（不会把好好的中文弄丢）。
    /// 注意别用 ResolveFText 硬解析：对非 key 的中文再走一遍 ToFText 有解析成空的风险（同 ResolveLocKey 注释）。</summary>
    static string Loc(string? raw) => B1WidgetResolvers.ResolveLocKey(raw) ?? "";

    /// <summary>该点属于第几回（表里 MapId 10/20/30/40/50 → 1~5）。</summary>
    static int ChapterOf(MeditationEntry e) => e.MapId / 10;

    // ── "用过没用过"：读存档名单（只读）──────────────────────────

    static bool _stateWarned;
    static int _lastUsedCount = -1;

    /// <summary>读存档里的"已发灵光点打坐点"名单。返回 null = 没读到（不在游戏里 / 角色进度还没就绪），
    /// 此时调用方**不许**把点说成"没用过"。只读，不写任何东西。</summary>
    static HashSet<int>? ReadUsedIds()
    {
        try
        {
            var ctrl = WkUtils.GetPlayerController();
            if (ctrl == null) return null;
            var role = BGU_DataUtil.GetReadOnlyData<BPC_PlayerRoleData>(ctrl);
            var prog = role?.RoleData?.RoleCs?.Actor?.Progress;
            if (prog == null) return null;

            var used = new HashSet<int>();
            var main = prog.AwardTalentPointMeditationList;
            for (int i = 0; i < main.Count; i++) used.Add(main[i]);

            // 另外两张名单：只用于对账（不一致就记日志，别悄悄按错的判）
            var award = new HashSet<int>();
            var l1 = prog.AwardMeditationList;
            for (int i = 0; i < l1.Count; i++) award.Add(l1[i]);
            var med = new HashSet<int>();
            var l2 = prog.MeditationsList;
            for (int i = 0; i < l2.Count; i++) med.Add(l2[i].Id);

            // 只在"名单长度变了"时记一行（首次必记，带全部编号，方便实机对账）；
            // 不然菜单里每翻一项都刷 24 个编号，日志没法看。
            if (_lastUsedCount != used.Count)
            {
                _lastUsedCount = used.Count;
                A11yLog.Info($"[Meditation] 名单: 已发灵光点{used.Count} 已发{award.Count} 打坐{med.Count}"
                             + $"（已发灵光点=[{Join(used)}]）");
            }
            if (!used.SetEquals(award) || !used.SetEquals(med))
                A11yLog.Warning($"[Meditation] 三张名单不一致！已按「已发灵光点」判定，请把日志发回来对账："
                                + $" 已发灵光点=[{Join(used)}] 已发=[{Join(award)}] 打坐=[{Join(med)}]");
            return used;
        }
        catch (Exception ex)
        {
            if (!_stateWarned)
            {
                _stateWarned = true;   // 只记一次，别刷屏
                A11yLog.Error($"[Meditation] 名单读取异常（后续同类只记一次）: {ex.Message}");
            }
            return null;
        }
    }

    static string Join(HashSet<int> ids)
    {
        var arr = new List<int>(ids);
        arr.Sort();
        return string.Join(",", arr);
    }

    // ── 运行时解析（是否本图 + 距离方位）────────────────────────

    // 当前地图的 打坐点编号 → actor 索引（重建时机：地图名变了 / 强制要求刷新）
    static Dictionary<int, AActor>? _liveById;
    static string _liveMapName = "";

    /// <summary>找齐本图（当前加载的子关卡）里的打坐点 actor，按编号建索引。
    /// 两条路，先便宜的后贵的：
    ///   ① 游戏自己的打坐点 actor 类全量枚举（一个点一个 actor，最准）；
    ///   ② 兜底：全量交互物里认"挂了打坐点数据组件"的（类枚举失效时不会整张图空手）。
    /// 两条路都空 → 记一行日志（这是本功能唯一需要盯的失败模式：整章都会报"不在这片区域"）。</summary>
    static void EnsureLiveIndex(bool force)
    {
        string map = "";
        try { map = WkUtils.GetWorld()?.GetName() ?? ""; } catch { }
        if (!force && _liveById != null && _liveMapName == map) return;

        var idx = new Dictionary<int, AActor>();
        int byClass = 0, byInteract = 0;
        try
        {
            var world = WkUtils.GetWorld();
            if (world != null)
            {
                var actors = world.GetAllActorsOfClassList<BGUMeditationPointBase>();
                if (actors != null)
                    foreach (var a in actors) { if (TryAdd(idx, a)) byClass++; }

                if (idx.Count == 0)
                    foreach (var a in WorldEntityScanner.GetInteractableActors())
                        if (TryAdd(idx, a)) byInteract++;
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[Meditation] 本图打坐点枚举异常: {ex.Message}"); }

        _liveById = idx;
        _liveMapName = map;
        A11yLog.Info($"[Meditation] 本图打坐点索引: 地图[{map}] {idx.Count} 个"
                     + $"（按类{byClass} 交互物兜底{byInteract}）");
    }

    static bool TryAdd(Dictionary<int, AActor> idx, AActor? a)
    {
        try
        {
            if (a == null || a.IsDestroyed) return false;
            var mp = BGU_DataUtil.GetReadOnlyData<BUC_MeditationPointData>(a);
            if (mp == null) return false;
            int id = mp.MeditationPointConfigID;
            if (id <= 0) return false;
            if (idx.ContainsKey(id)) return false;
            idx[id] = a;
            return true;
        }
        catch { return false; }
    }

    /// <summary>解析一条：是否在这片区域、活体、状态、距离方位。玩家位置读不到时也能给出状态。</summary>
    static void Resolve(MeditationEntry e, FVector? playerPos, HashSet<int>? usedIds)
    {
        e.Actor = null;
        e.SameMap = false;
        e.Distance = -1;
        e.Azimuth = 0;
        e.Used = usedIds == null ? (bool?)null : usedIds.Contains(e.Id);

        try
        {
            EnsureLiveIndex(force: false);
            if (_liveById != null && _liveById.TryGetValue(e.Id, out var a) && a != null && !a.IsDestroyed)
            {
                e.Actor = a;
                e.SameMap = true;
            }
        }
        catch { }

        // 距离方位：**只对枚举到活体的点算**（表里没有坐标，没有活体就什么都算不出来）
        if (e.Actor != null && playerPos != null)
        {
            try
            {
                var p = e.Actor.GetActorLocation();
                e.X = p.X; e.Y = p.Y; e.Z = p.Z;
                double dx = e.X - playerPos.Value.X, dy = e.Y - playerPos.Value.Y;
                e.Distance = Math.Sqrt(dx * dx + dy * dy) / 100.0;
                e.Azimuth = EnvironmentScanner.RecalcAzimuth(new FVector(e.X, e.Y, e.Z));
            }
            catch { }
        }
    }

    /// <summary>取这一回的全部打坐点，解析好状态/距离并排好序（没用过的在前、本图的在前、近的在前）。
    /// 每次调用都重新解析（菜单每次进列表调一次，距离与名单都是进列表那一刻的实况）。</summary>
    public static List<MeditationEntry> BuildResolved(int chapter)
    {
        var list = new List<MeditationEntry>();
        foreach (var e in All) if (ChapterOf(e) == chapter) list.Add(e);
        if (list.Count == 0) return list;

        FVector? playerPos = null;
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn != null && !pawn.IsDestroyed) playerPos = pawn.GetActorLocation();
        }
        catch { }

        var usedIds = ReadUsedIds();
        EnsureLiveIndex(force: true);   // 进列表强制重枚举：子关卡是流式加载的，缓存的索引可能少了刚进来的点
        foreach (var e in list) Resolve(e, playerPos, usedIds);
        list.Sort(CompareEntries);

        int used = 0, unknown = 0, here = 0;
        foreach (var e in list) { if (e.Used == true) used++; if (e.Used == null) unknown++; if (e.SameMap) here++; }
        A11yLog.Info($"[Meditation] 第{chapter}回 打坐点（{list[0].Scene}）: 共{list.Count} 用过{used}"
                     + $" 没用{list.Count - used - unknown} 状态没读到{unknown} 本区域{here}");
        // 唯一需要盯的失败模式①：名单读不到 → 本次不敢说"用过/没用"（会让盲人不知道该不该跑）
        if (usedIds == null && list.Count > 0)
            A11yLog.Warning($"[Meditation] 第{chapter}回: 名单没读到（角色进度未就绪？）"
                            + "→ 本次不报用过/没用，请把日志发回来");
        // 失败模式②：这片区域一个都没枚举到 → 整章都会念"不在这片区域"，导航/传送全不给
        if (here == 0 && list.Count > 0)
            A11yLog.Info($"[Meditation] 第{chapter}回: 这片区域里一个打坐点都没有"
                         + "（子关卡没加载 / 都在其它区域），只能报名字");
        return list;
    }

    /// <summary>没用过的在前 → 本图的在前（近→远）→ 编号兜底（保证顺序稳定可预期）。</summary>
    static int CompareEntries(MeditationEntry a, MeditationEntry b)
    {
        bool aUsed = a.Used == true, bUsed = b.Used == true;
        if (aUsed != bUsed) return aUsed ? 1 : -1;
        if (a.SameMap != b.SameMap) return a.SameMap ? -1 : 1;
        if (a.SameMap && b.SameMap)
        {
            int c = a.Distance.CompareTo(b.Distance);
            if (c != 0) return c;
        }
        return a.Id.CompareTo(b.Id);
    }

    /// <summary>这一回的「用过 / 总数 / 状态没读到」（设置菜单第 1 层的值文本用）。
    /// **不建活体索引**（只查名单），所以翻一级菜单时它很便宜。</summary>
    public static (int Used, int Total, int Unknown) Summary(int chapter)
    {
        int total = 0, used = 0, unknown = 0;
        try
        {
            var ids = ReadUsedIds();
            foreach (var e in All)
            {
                if (ChapterOf(e) != chapter) continue;
                total++;
                if (ids == null) unknown++;
                else if (ids.Contains(e.Id)) used++;
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[Meditation] 统计异常: {ex.Message}"); }
        return (used, total, unknown);
    }

    // ── 播报文本 ────────────────────────────────────────────────

    /// <summary>进列表时的摘要：「共N个，用过D个，还剩M个没用」，本区域有的话再接「其中H个在这片区域」。
    /// **本区域一个都没有时不播报这件事**（每条自己会念"不在这片区域"，摘要再补一句只是多占耳朵）。
    /// 名单读不到时就**一个字都不提"用过几个"**（提了就是编），改说读不到。</summary>
    public static string Header(int chapter, List<MeditationEntry> list)
    {
        if (list.Count == 0)
            return chapter <= 0 ? "不知道现在在第几回" : "这一回没有打坐点";
        int used = 0, here = 0, unknown = 0;
        foreach (var e in list) { if (e.Used == true) used++; if (e.Used == null) unknown++; if (e.SameMap) here++; }
        string s;
        if (unknown > 0) s = $"共{list.Count}个，名单没读到（分不出用没用）";
        else s = $"共{list.Count}个，用过{used}个，还剩{list.Count - used}个没用";
        if (here > 0) s += $"，其中{here}个在这片区域";
        return s;
    }

    /// <summary>列表里一条的播报：
    ///   在这片区域：「第1个，共5个，苍狼林山亭内，后方，4米，没用过，还能拿一个灵光点」
    ///   不在这片：「第3个，共5个，照鉴湖雪树下，不在这片区域，已用过」
    /// **不在区域的不念方位距离**——那点坐标都没有，念出来就是把人往空地指。</summary>
    public static string ItemText(MeditationEntry e, int index, int total)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("第").Append(index + 1).Append("个，共").Append(total).Append("个，").Append(e.Name);
        if (e.SameMap && e.Distance >= 0)
        {
            sb.Append('，').Append(EnvironmentScanner.AzimuthToWord(e.Azimuth));
            int m = (int)Math.Round(e.Distance);
            if (m > 0) sb.Append('，').Append(m).Append('米');
            else sb.Append('，').Append("就在脚下");
        }
        else
        {
            sb.Append('，').Append("不在这片区域");
        }
        if (e.Used == true) sb.Append('，').Append("已用过");
        else if (e.Used == false) sb.Append('，').Append("没用过，还能拿一个").Append(e.Award);
        else sb.Append('，').Append("状态没读到");
        return sb.ToString();
    }

    // ── 导航 / 传送（走 NavMenu 的交互锁那一套，与右键锁定、宝箱概览同源）────

    /// <summary>导航到这个打坐点：锁定交互槽并开始跟随。不在这片区域 → 已播报原因并返回 false。</summary>
    public static bool TryNavigate(MeditationEntry e)
    {
        if (!Usable(e, "导航")) return false;
        return NavMenu.TryLockInteractPoint(NavName(e), e.X, e.Y, e.Z, e.Actor);
    }

    /// <summary>传送到这个打坐点：同区域才传（跨区域没有关卡加载，坐标瞬移会把人丢到本区域的对应坐标上）。</summary>
    public static bool TryTeleport(MeditationEntry e)
    {
        if (!Usable(e, "传送")) return false;
        return NavMenu.TryTeleportInteractPoint(NavName(e), e.X, e.Y, e.Z, e.Actor);
    }

    /// <summary>导航/传送时念的名字：用过的补一句，免得对着已经领过灵光点的点还当宝贝带路。</summary>
    static string NavName(MeditationEntry e) => e.Used == true ? e.Name + "（已用过）" : e.Name;

    /// <summary>能不能去：**必须在这片区域里枚举到它**（<see cref="MeditationEntry.SameMap"/>）。
    /// 不在就给一句能让人接下去的话：先到那张图（剧情站点 / 土地庙），到了再打开概览就能带路。</summary>
    static bool Usable(MeditationEntry e, string action)
    {
        if (e.SameMap) return true;
        A11yLog.Info($"[Meditation] {action}跳过（不在这片区域）: {e.Name} 编号[{e.Id}] 图[{e.Scene}]");
        A11yTolk.Speak($"它在{e.Name}，不在这片区域；先过去，到了再打开概览就能带路",
                       interrupt: true, bypassSuppress: true);
        return false;
    }
}
