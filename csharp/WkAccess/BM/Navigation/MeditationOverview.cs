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

    // ── 坐标兜底表里的字段（meditation-coords.bundled.json；Resolve 里按编号填）──
    /// <summary>兜底坐标表里有没有这个点。false = 完全按老行为（只说名字，不给方向距离）。</summary>
    public bool HasCoords;
    /// <summary>这个点**物理上**在哪张关卡图（10/20/25/30/40/50/70/80）。
    /// ⚠ 不是游戏表的 <see cref="MapId"/>：4006 紫云山巉岩上、5004 炼魔坑石屏前 在游戏表里算第 4/5 回，
    /// 实际在 map 80/70 的独立关卡里（要靠剧情/画卷进去），所以同图判定必须用这个字段。
    /// 0 = 表里没登记（那就只当没坐标）。</summary>
    public int LevelMapId;
    /// <summary>最近的土地庙名（"灰烬林-灰烬台"）+ 水平距离（米）；跨图时那句提示要用它指路。
    /// 空 / &lt;=0 = 没登记。</summary>
    public string NearShrine = "";
    public int NearShrineM = -1;

    // ── 运行时解析（BuildResolved 里填；同一 Entry 对象每次重建覆盖）──
    /// <summary>当前加载区域里的活体 actor（null = 这片区域现在没有它）。</summary>
    public AActor? Actor;
    /// <summary>是否在当前加载的这片区域里。**精确口径只有一条：枚举到了它的活体**（与宝箱概览同口径，
    /// 不按坐标判——子关卡之间空间重叠，坐标算出来的"就在几米外"会指向空地）。</summary>
    public bool SameMap;
    /// <summary>坐标兜底可用：表里有坐标 + **点的图 == 当前所在图**。true 时导航/传送走兜底坐标
    /// （播报带"约/估算"，因为那个 actor 还没加载，坐标是第三方数据、7 处实机互证水平差 0.3~5.4 米，
    /// 而打坐点的交互半径是 20 米）。</summary>
    public bool CoordsUsable;
    /// <summary>现在就能带路/传送：活体枚举到（精确）或者坐标兜底可用（估算）。</summary>
    public bool Reachable => SameMap || CoordsUsable;
    /// <summary>true = 已用过（灵光点已经领过，再来只能歇脚）；false = 没用过（第一次打坐还能拿一个）；
    /// null = 名单没读到 —— 读不到就**不说**"还能拿"，免得白跑一趟。</summary>
    public bool? Used;
    /// <summary>水平距离（米）；-1 = 不在本图/算不出。</summary>
    public double Distance = -1;
    /// <summary>方位角（0=正前，顺时针）；只有本图（精确或估算）才有意义。</summary>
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
///   ① 游戏表**没有坐标**，所以"在不在这一片区域"先看活体枚举；枚举不到时用**兜底坐标表**
///      （meditation-coords.bundled.json，24 个点全有，第三方小地图数据，7 处实机互证水平差 0.3~5.4 米）——
///      见下面「坐标兜底」一节。两条都没有才只说名字、不给方向距离；
///   ② 表里**没有子关卡名**，跨子关卡的指路靠地名 + 最近土地庙（兜底表里的 near/nearm 字段就是干这个的）；
///   ③ 一个点只有一个 actor，直接按编号配活体，不用 guid 那一套。
///
/// ── 坐标兜底（2026-10-01，用户实机报障后加的）────────────────────────
/// 用户报障原话：「我看本章打坐点概览……第1个，共4个，春秋寨崖像前，不在这片区域，没用过，还能拿一个
/// 灵光点，可是我就在春秋寨土地庙啊，怎么会不在这片区域？」——他在火焰山（HYS，图 50）的春秋寨土地庙，
/// 而 5002 春秋寨崖像前 距那座庙 290 米，**那个 actor 所在的流式子关卡还没加载**，于是活体枚举为 0，
/// 整章 4 个点全被念成"不在这片区域"、导航/传送也全被拒——功能等于废了。
///
/// 修法（本文件里三处）：① 兜底坐标表按**关卡图号**放行"坐标估算"的导航/传送；② 播报口径把"不在这片
/// 区域"换成"约 N 米（估算）"，不让盲人以为自己在别的地图；③ 真的跨图（紫云山 80 / 碧水洞 70 / 斯哈里国
/// 25）时，改成告诉他"先去哪座土地庙"（剧情站点能传送过去），比原来那句"先过去"能落地。
///
/// 三条铁律（写代码时别越线）：
///   ① **活体枚举到 → 永远走 actor 的实时坐标**（精确口径），兜底表只补空位；
///   ② 坐标兜底放行的条件只有一条：**点的图 == 当前所在图**（<see cref="MeditationEntry.LevelMapId"/>
///      vs <see cref="MapBoundsProvider.CurrentMapId"/>）。跨图瞬移＝掉进本图同名坐标的虚空，绝不放过；
///      当前图判不出（0，如浮屠塔这类非章节关卡）也一律不放行，与老行为一致；
///   ③ 兜底坐标一律当"估算"播报（约 N 米 + 估算），落地后 actor 一加载就自动回到精确口径；
///      两者偏差 &gt;30 米时打一行日志（发现表写错 / 游戏版本改了坐标用，见 Resolve 里的误差巡检）。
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

    // ── 坐标兜底表（meditation-coords.bundled.json）────────────────

    /// <summary>兜底坐标表的一行。字段含义与来源见 json 文件里那条 note。</summary>
    sealed class CoordRow
    {
        public int Map;
        public float X, Y, Z;
        public string Near = "";
        public int NearM = -1;
    }

    static Dictionary<int, CoordRow>? _coords;
    static bool _coordsWarned;

    /// <summary>读兜底坐标表（随 mod 打包，与 DLL 同级）。只在第一次用时读一次；读不到就整表为空
    /// （功能退回 2026-09-25 的老行为：枚举不到活体就只说名字，不会更糟）。
    /// 与 areas.json 同一套定位与解析（AreasData.JsonParser）。</summary>
    static void EnsureCoords()
    {
        if (_coords != null) return;
        var dict = new Dictionary<int, CoordRow>();
        try
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".",
                                    Common.ModDir, BuildInfo.ModName, "meditation-coords.bundled.json");
            if (!File.Exists(path))
            {
                if (!_coordsWarned)
                {
                    _coordsWarned = true;
                    A11yLog.Warning($"[Meditation] 坐标兜底表不存在 ({path})"
                                    + "→ 活体枚举不到的打坐点仍然只能报名字（不影响老行为）");
                }
            }
            else
            {
                var parsed = new AreasData.JsonParser(File.ReadAllText(path, System.Text.Encoding.UTF8)).ParseArray();
                foreach (var o in parsed)
                {
                    if (o is not Dictionary<string, object> od) continue;
                    int id = 0, map = 0, nearM = -1;
                    float x = 0, y = 0, z = 0;
                    string near = "";
                    foreach (var kv in od)
                    {
                        switch (kv.Key)
                        {
                            case "id": id = (int)Num(kv.Value); break;
                            case "map": map = (int)Num(kv.Value); break;
                            case "x": x = (float)Num(kv.Value); break;
                            case "y": y = (float)Num(kv.Value); break;
                            case "z": z = (float)Num(kv.Value); break;
                            case "near": near = kv.Value as string ?? ""; break;
                            case "nearm": nearM = (int)Num(kv.Value); break;
                        }
                    }
                    if (id <= 0 || map <= 0) continue;   // 表头那条 note（没有 id）自然跳过
                    dict[id] = new CoordRow { Map = map, X = x, Y = y, Z = z, Near = near, NearM = nearM };
                }
                A11yLog.Info($"[Meditation] 坐标兜底表加载完成: {dict.Count} 个点");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Meditation] 坐标兜底表读取异常（本次不用兜底）: {ex.Message}");
        }
        _coords = dict;
    }

    /// <summary>json 里的数字（AreasData 的 ToLong/ToFloat 是私有的，这里自己来一份）。</summary>
    static double Num(object v) => v switch
    {
        long l => l,
        double d => d,
        int i => i,
        _ => 0,
    };

    // ── 运行时解析（是否本图 + 距离方位）────────────────────────

    // 当前地图的 打坐点编号 → actor 索引（重建时机：地图名变了 / 强制要求刷新）
    static Dictionary<int, AActor>? _liveById;
    static string _liveMapName = "";

    /// <summary>找齐本图（当前加载的子关卡）里的打坐点 actor，按编号建索引。
    /// 两条路都走一遍（都便宜，且互为补漏）：
    ///   ① 游戏自己的打坐点 actor 类全量枚举（一个点一个 actor，最准）；
    ///   ② 游戏自己维护的交互列表 <see cref="InteractTracker"/>（BPC_PlayerInteractData.InteractiveActors）
    ///      里 InteractType=MeditationPoint 的条目——**近场兜底**（只有玩家跟前的交互物在表里）。
    /// 2026-10-01 修：②原先走的是 <see cref="WorldEntityScanner.GetInteractableActors"/>，**那条路对打坐点
    /// 是死的**——WorldEntityScanner 把 BGURebirthPointBase（打坐点就是这个基类的子类）一律分流进
    /// 土地庙 _cacheLandmarks，打坐点永远进不了交互物列表。实机铁证：第 4 回日志
    /// `按类5 交互物兜底0`（枚举到 5 个点、数据也读得到，兜底一个都没收到）。
    /// 两条路都空也不是失败：剩下的交给坐标兜底表。</summary>
    static void EnsureLiveIndex(bool force)
    {
        string map = "";
        try { map = WkUtils.GetWorld()?.GetName() ?? ""; } catch { }
        if (!force && _liveById != null && _liveMapName == map) return;

        var idx = new Dictionary<int, AActor>();
        int rawClass = 0, byClass = 0, trackerSeen = 0, byInteract = 0;
        try
        {
            var world = WkUtils.GetWorld();
            if (world != null)
            {
                var actors = world.GetAllActorsOfClassList<BGUMeditationPointBase>();
                if (actors != null)
                    foreach (var a in actors) { rawClass++; if (TryAdd(idx, a)) byClass++; }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[Meditation] 本图打坐点类枚举异常: {ex.Message}"); }

        try
        {
            foreach (var (a, type) in InteractTracker.GetInteractables())
            {
                if (type != EInteractType.MeditationPoint) continue;
                trackerSeen++;
                if (TryAdd(idx, a)) byInteract++;
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[Meditation] 打坐点交互表兜底异常: {ex.Message}"); }

        EnsureCoords();
        _liveById = idx;
        _liveMapName = map;
        A11yLog.Info($"[Meditation] 本图打坐点索引: 地图[{map}] {idx.Count} 个"
                     + $"（按类枚举{rawClass}→收{byClass} 交互表{trackerSeen}→补{byInteract}"
                     + $" 坐标表{(_coords?.Count ?? 0)}）");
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

    /// <summary>解析一条：是否在这片区域、活体、状态、距离方位。玩家位置读不到时也能给出状态与坐标
    /// （坐标还要给导航/传送用，所以不依赖玩家位置）。<paramref name="curMapId"/> = 当前所在关卡图号。</summary>
    static void Resolve(MeditationEntry e, FVector? playerPos, HashSet<int>? usedIds, int curMapId)
    {
        e.Actor = null;
        e.SameMap = false;
        e.CoordsUsable = false;
        e.Distance = -1;
        e.Azimuth = 0;
        e.HasCoords = false;
        e.LevelMapId = 0;
        e.NearShrine = "";
        e.NearShrineM = -1;
        e.X = e.Y = e.Z = 0;
        e.Used = usedIds == null ? (bool?)null : usedIds.Contains(e.Id);

        // 兜底坐标：有没有 / 在哪张图 / 最近哪座庙 / 能不能用（点的图 == 当前图；当前图判不出就不放行）
        EnsureCoords();
        float cx = 0, cy = 0, cz = 0;
        if (_coords != null && _coords.TryGetValue(e.Id, out var row))
        {
            e.HasCoords = true;
            e.LevelMapId = row.Map;
            e.NearShrine = row.Near;
            e.NearShrineM = row.NearM;
            cx = row.X; cy = row.Y; cz = row.Z;
            e.CoordsUsable = curMapId > 0 && row.Map == curMapId;
        }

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

        // 坐标：活体优先（精确口径），枚举不到才用兜底表（估算）
        if (e.Actor != null)
        {
            try
            {
                var p = e.Actor.GetActorLocation();
                e.X = p.X; e.Y = p.Y; e.Z = p.Z;
                if (e.HasCoords) CheckCoordDrift(e, cx, cy, cz);
            }
            catch { e.Actor = null; e.SameMap = false; }   // 取不到位置就别当活体（否则导航会指向 0,0,0）
        }
        else if (e.CoordsUsable)
        {
            e.X = cx; e.Y = cy; e.Z = cz;
        }

        // 距离方位：本图（精确或估算）才算，跨图的坐标算出来没有意义
        if (playerPos != null && (e.SameMap || e.CoordsUsable))
        {
            try
            {
                double dx = e.X - playerPos.Value.X, dy = e.Y - playerPos.Value.Y;
                e.Distance = Math.Sqrt(dx * dx + dy * dy) / 100.0;
                e.Azimuth = EnvironmentScanner.RecalcAzimuth(new FVector(e.X, e.Y, e.Z));
            }
            catch { }
        }
    }

    /// <summary>误差巡检（2026-10-01）：活体在时以 actor 为准，顺便对一下兜底表的账，同一编号只记一次
    /// （免得菜单每翻一项刷一行）。水平偏差 &gt;30 米 = 表可能配错了点或游戏改过摆位，那就按实测改
    /// meditation-coords.bundled.json。只比水平距离：表里的 z 是地面高度，与 actor 原点差几米是正常的。</summary>
    static readonly HashSet<int> _driftLogged = new();

    static void CheckCoordDrift(MeditationEntry e, float cx, float cy, float cz)
    {
        try
        {
            double dx = e.X - cx, dy = e.Y - cy;
            double h = Math.Sqrt(dx * dx + dy * dy) / 100.0;
            if (h <= 30.0 || !_driftLogged.Add(e.Id)) return;
            A11yLog.Warning($"[Meditation] 坐标兜底表与实测不符: {e.Id} {e.Name}"
                            + $" 实测({e.X:F0},{e.Y:F0},{e.Z:F0}) 表({cx:F0},{cy:F0},{cz:F0}) 水平差{h:F0}米"
                            + " → 请按实测改 meditation-coords.bundled.json");
        }
        catch { }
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
        int curMap = MapBoundsProvider.CurrentMapId();   // 当前图（判坐标兜底能不能用、也是日志里对账的关键数）
        foreach (var e in list) Resolve(e, playerPos, usedIds, curMap);
        list.Sort(CompareEntries);

        int used = 0, unknown = 0, here = 0, est = 0;
        foreach (var e in list)
        {
            if (e.Used == true) used++;
            if (e.Used == null) unknown++;
            if (e.SameMap) here++;
            else if (e.CoordsUsable) est++;
        }
        A11yLog.Info($"[Meditation] 第{chapter}回 打坐点（{list[0].Scene}）: 共{list.Count} 用过{used}"
                     + $" 没用{list.Count - used - unknown} 状态没读到{unknown} 本区域{here}"
                     + $" 坐标可去{est} 当前图[{curMap}]");
        // 坐标兜底明细：实机验收就看这一行（哪几个点走了估算、在哪、点的图登记对不对）
        if (est > 0)
        {
            var sb = new System.Text.StringBuilder($"[Meditation] 第{chapter}回 坐标兜底明细:");
            foreach (var e in list)
                if (e.CoordsUsable && !e.SameMap)
                    sb.Append($" {e.Id}@{e.X:F0},{e.Y:F0},{e.Z:F0}图[{e.LevelMapId}]{(int)Math.Round(e.Distance)}米");
            A11yLog.Info(sb.ToString());
        }
        // 唯一需要盯的失败模式①：名单读不到 → 本次不敢说"用过/没用"（会让盲人不知道该不该跑）
        if (usedIds == null && list.Count > 0)
            A11yLog.Warning($"[Meditation] 第{chapter}回: 名单没读到（角色进度未就绪？）"
                            + "→ 本次不报用过/没用，请把日志发回来");
        // 失败模式②：这片区域一个都没枚举到 → 剩下的全靠坐标兜底（都在其它图就是真过不去）
        if (here == 0 && list.Count > 0)
            A11yLog.Info($"[Meditation] 第{chapter}回: 这片区域里一个打坐点的活体都没有"
                         + $"（子关卡没加载 / 都在其它区域）→ 其中{est}个能用坐标兜底带路，"
                         + $"{list.Count - est}个只能报名字（当前图[{curMap}]）");
        return list;
    }

    /// <summary>没用过的在前 → 现在就能去的在前（精确的活体与估算的坐标一起排，近→远）→ 编号兜底
    /// （保证顺序稳定可预期）。</summary>
    static int CompareEntries(MeditationEntry a, MeditationEntry b)
    {
        bool aUsed = a.Used == true, bUsed = b.Used == true;
        if (aUsed != bUsed) return aUsed ? 1 : -1;
        bool aHere = a.Reachable, bHere = b.Reachable;
        if (aHere != bHere) return aHere ? -1 : 1;
        if (aHere && bHere)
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
    /// **本区域一个都没有时不播报这件事**（每条自己会念它在哪侧/多少米，摘要再补一句只是多占耳朵）。
    /// 名单读不到时就**一个字都不提"用过几个"**（提了就是编），改说读不到。</summary>
    public static string Header(int chapter, List<MeditationEntry> list)
    {
        if (list.Count == 0)
            return chapter <= 0 ? "不知道现在在第几回" : "这一回没有打坐点";
        int used = 0, here = 0, unknown = 0, est = 0;
        foreach (var e in list)
        {
            if (e.Used == true) used++;
            if (e.Used == null) unknown++;
            if (e.SameMap) here++;
            else if (e.CoordsUsable) est++;
        }
        string s;
        if (unknown > 0) s = $"共{list.Count}个，名单没读到（分不出用没用）";
        else s = $"共{list.Count}个，用过{used}个，还剩{list.Count - used}个没用";
        if (here > 0) s += $"，其中{here}个在这片区域";
        // 坐标兜底的几个要说一声"估算"：他好知道这几个为什么能给方向（活体还没加载）
        if (est > 0) s += $"，另有{est}个按坐标估算也能带路";
        return s;
    }

    /// <summary>列表里一条的播报（三种口径）：
    ///   活体在本图（精确）：「第1个，共5个，苍狼林山亭内，后方，4米，没用过，还能拿一个灵光点」
    ///   坐标兜底（估算，2026-10-01）：「第1个，共4个，春秋寨崖像前，左前，约290米（估算），没用过，还能拿一个灵光点」
    ///   真跨图：「第3个，共5个，紫云山巉岩上，不在这片区域，在隐-绕仙居那侧约91米（估算），已用过」
    /// **跨图的不念方位距离**——那是别的关卡的空间，念出来就是把人往空地指；只说离哪座土地庙近，
    /// 他可以用剧情站点先过去。（2026-10-01 之前这里一律念"不在这片区域"，用户在春秋寨土地庙看到
    /// 290 米外的点被念成"不在这片区域"，当场就懵了——见类注释里的报障原话。）</summary>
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
        else if (e.CoordsUsable)
        {
            if (e.Distance >= 0)
            {
                sb.Append('，').Append(EnvironmentScanner.AzimuthToWord(e.Azimuth));
                int m = (int)Math.Round(e.Distance);
                if (m > 0) sb.Append('，').Append("约").Append(m).Append("米（估算）");
                else sb.Append('，').Append("就在脚下（估算）");
            }
            else sb.Append('，').Append("就在这片区域（估算）");
        }
        else if (e.HasCoords && e.NearShrine.Length > 0 && e.NearShrineM > 0)
        {
            sb.Append('，').Append("不在这片区域，在").Append(e.NearShrine)
              .Append("那侧约").Append(e.NearShrineM).Append("米（估算）");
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

    /// <summary>导航到这个打坐点：锁定交互槽并开始跟随。去不了（真跨图且没坐标）→ 已播报原因并返回 false。</summary>
    public static bool TryNavigate(MeditationEntry e)
    {
        if (!Usable(e, "导航")) return false;
        return NavMenu.TryLockInteractPoint(NavName(e), e.X, e.Y, e.Z, e.Actor);
    }

    /// <summary>传送到这个打坐点：活体在（精确）或坐标兜底判定同图（估算）才传。跨图没有关卡加载，
    /// 坐标瞬移会把人丢到本图的同名坐标上（紫云山 80 / 碧水洞 70 这种独立图就是这么拦住的）。</summary>
    public static bool TryTeleport(MeditationEntry e)
    {
        if (!Usable(e, "传送")) return false;
        // 坐标兜底时 actor 为空，NavMenu 的同图判定认不出"春秋寨崖像前"这种不在 areas.json 里的点名，
        // 会退回老边界框逻辑乱判；我们自己已经按图号核对过（Usable 里那条铁律②），所以把坐标标成可信。
        return NavMenu.TryTeleportInteractPoint(NavName(e), e.X, e.Y, e.Z, e.Actor,
                                                trustedCoords: e.Actor == null && e.CoordsUsable);
    }

    /// <summary>导航/传送时念的名字：用过的补一句，免得对着已经领过灵光点的点还当宝贝带路。</summary>
    static string NavName(MeditationEntry e) => e.Used == true ? e.Name + "（已用过）" : e.Name;

    /// <summary>能不能去：① 这片区域里枚举到了活体（精确口径，<see cref="MeditationEntry.SameMap"/>）；
    /// ② 或者坐标兜底表里有它、且**点的图 == 当前图**（估算口径，<see cref="MeditationEntry.CoordsUsable"/>）。
    /// 都不行就给一句能让人接下去的话：说清它离哪座土地庙近（他可以用剧情站点先过去），
    /// 到了那边再打开概览就能带路。</summary>
    static bool Usable(MeditationEntry e, string action)
    {
        if (e.SameMap) return true;
        if (e.CoordsUsable)
        {
            A11yLog.Info($"[Meditation] {action}走坐标兜底（估算）: {e.Name} 编号[{e.Id}]"
                         + $" 图[{e.LevelMapId}] @({e.X:F0},{e.Y:F0},{e.Z:F0})");
            return true;
        }
        A11yLog.Info($"[Meditation] {action}跳过（去不了）: {e.Name} 编号[{e.Id}] 图[{e.Scene}]"
                     + $" 有坐标[{e.HasCoords}] 点的图[{e.LevelMapId}] 当前图[{MapBoundsProvider.CurrentMapId()}]");
        A11yTolk.Speak(RefuseLine(e), interrupt: true, bypassSuppress: true);
        return false;
    }

    /// <summary>去不了时那句话。知道它离哪座庙近就说那座庙（这句才落地：剧情站点能传送过去），
    /// 不知道就维持老说法。</summary>
    static string RefuseLine(MeditationEntry e)
    {
        if (e.HasCoords && e.NearShrine.Length > 0 && e.NearShrineM > 0)
            return $"它不在这片区域，在{e.NearShrine}那侧约{e.NearShrineM}米；"
                   + "先用剧情站点到那座土地庙，到了再打开概览就能带路";
        return $"它在{e.Name}，不在这片区域；先过去，到了再打开概览就能带路";
    }
}
