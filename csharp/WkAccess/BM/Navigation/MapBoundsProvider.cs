using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 地图尺寸提供器（2026-08-06）：从游戏行旅图资产读取当前地图的世界范围，
/// 动态决定左键短按（建筑扫描）的探测半径。
///
/// 数据源：/Game/00Main/Design/MapArea/DA_MapArea_Base_{levelId}
///   GSMapAreaBaseData.OriginPos（世界坐标原点）+ MapSize（像素尺寸）× MapScale（cm/像素）
///   = 地图世界范围（cm）。反编译 + Ctrl+D3 探针实测确认（黑风山 ≈1.5km×1.5km，与扫图吻合）。
///
/// 半径公式：地图对角线 × 比例系数，夹在 [Min, Max] 内（失败回退固定值）。
/// </summary>
public static class MapBoundsProvider
{
    // ── 固定回退值（资产加载失败/未找到时使用，与旧版行为一致）──
    public const double DefaultBuildingRadius = 150.0;   // 左键短按建筑扫描（米）

    // 对角线比例：黑风山对角线 ~2.1km → 建筑 150m（7%）
    const double BuildingRadiusRatio = 0.07;
    const double BuildingRadiusMin = 80.0, BuildingRadiusMax = 400.0;

    static int _cachedLevelId = -1;
    static double _buildingRadius = DefaultBuildingRadius;
    static bool _resolved;
    static int _lastAttemptMs;
    static double _boundW, _boundH, _boundOx, _boundOy;   // 当前地图边界框（成功解析后缓存，判"点是否在当前图"用，2026-08-18）

    /// <summary>左键短按（建筑扫描）探测半径（米）。</summary>
    public static double BuildingScanRadius
    {
        get { EnsureResolved(); return _buildingRadius; }
    }

    /// <summary>
    /// 传送"同图判定"（2026-09-18 重做）：**先比地图编号，而不是比坐标边界框**。
    ///
    /// 老办法（只看 DA_MapArea_Base 边界框）对第 3~6 章不可靠：那些章节的地图资产加载不到
    /// （实测日志 `[MapBounds] 候选资产ID=50 加载失败(null)`，第 5 章几十次从没成功过），
    /// 于是退回固定候选表 [10,1,1000,1010,20]，撞上哪张算哪张——玩家在火焰山却被套上黑风山/
    /// 黄风岭的框，同图的点（如离灰烬台 530 米的春秋寨）被判"不在当前地图，走过去吧"。
    ///
    /// 新判定（只用 mod 已有数据，不碰游戏内部接口）：
    ///   ① 实时目标（世界里有活实体）→ 一定同图，直接放行；
    ///   ② 目标名能在游戏原生土地庙表查到 → 比 MapID（FUStRebirthPointDesc.MapID，权威）；
    ///   ③ 目标名在 areas.json 里有登记 → 比它登记的那张图（按点名找，不按坐标范围）；
    ///   ④ 以上都判不出 → 退回老边界框逻辑（保持原行为，不乱放行）。
    /// 为什么不能按坐标范围判：火焰山(50) 与碧水洞(70) 的坐标范围大面积重叠（碧水洞-水火道
    /// (96268,-68920) 距火焰山灰铜战车仅百余米），范围判定必然把两个关卡混成一个。
    ///
    /// ── 2026-10-01 追加：<paramref name="trustedCoords"/>「站点自带实测坐标」放行 ──
    /// 起因（实机）：第 6 章「识蕴（石敢当身上）」坐标取自关卡数据
    /// <c>BYS_Volume:BP_OverlapBoxForSeq_C_3</c>（剧情触发盒），整条判定链**没有任何一环认识它**——
    /// ① 静态坐标没有 actor；② 它不是土地庙，原生表查不到；③ areas.json 里没有"识蕴"这个点（它是丹药素材），
    /// 按点名也查不到 → 目标图编号 -1 → 退回第 ④ 步老边界框。而第 6 章的地图资产
    /// <c>DA_MapArea_Base_98</c> 实测<b>加载失败</b>（<c>[MapBounds] 候选资产ID=98 加载失败(null)</c>），
    /// 于是拿黑风山(10) 的 1500×1500 米方框去套花果山的点 → 判"跨图，不瞬移"，
    /// 而那一站明明就在花果山（当前=98）。日志：<c>判不出图编号（当前=98 目标=-1），退回边界框：拒绝</c>。
    ///
    /// 结论：**站点自带实测坐标是人工按章节录进 story.json 的（写在哪个章节就是哪张图的点），
    /// 比"退回一张加载失败的地图资产去猜"可信得多**，因此图编号判不出时直接放行。
    /// 判得出编号时仍按编号走——这一条只补第 ④ 步的窟窿，不放宽"确知跨图"的拦截。
    /// </summary>
    public static bool IsSameMap(FVector pos, string? stationName, bool hasLiveActor, bool trustedCoords = false)
    {
        int cur = CurrentMapId();
        if (hasLiveActor)
        {
            // 活实体是当前世界里的对象，坐标必然同一张图（Boss/宝箱/香炉等动态锁走这条）
            A11yLog.Info($"[MapCheck] {Tag(stationName)} → 实时目标，同图放行（当前图={cur}）");
            return true;
        }
        int tgt = TargetMapId(pos, stationName, cur);
        if (cur > 0 && tgt > 0)
        {
            bool same = cur == tgt;
            A11yLog.Info($"[MapCheck] {Tag(stationName)} → 图编号 当前={cur} 目标={tgt} ⇒ {(same ? "同图，可瞬移" : "跨图，不瞬移")}");
            return same;
        }
        // 站点自带实测坐标（story.json 直接写 x/y/z）→ 放行（2026-10-01 追加，见下方 <paramref name="trustedCoords"/> 说明）。
        // 放在"图编号已确认跨图"之后：能判出编号且确实不同图时，仍按跨图拒绝。
        if (trustedCoords)
        {
            A11yLog.Info($"[MapCheck] {Tag(stationName)} → 站点自带实测坐标（当前图={cur} 目标={tgt}），同图放行");
            return true;
        }
        bool legacy = IsPointInCurrentMapLegacy(pos);
        A11yLog.Info($"[MapCheck] {Tag(stationName)} → 判不出图编号（当前={cur} 目标={tgt}），退回边界框：{(legacy ? "放行" : "拒绝")}");
        return legacy;
    }

    static string Tag(string? name) => string.IsNullOrEmpty(name) ? "(无名目标)" : name!;

    /// <summary>当前所在地图编号：关卡 ID → 地图名 → 0（未知，交给上层兜底）。
    /// 两个来源都要求"是已知章节地图"才认，挡住 1000/1010 这类非章节关卡号。</summary>
    public static int CurrentMapId()
    {
        try
        {
            int lv = GameState.CurrentLevelId;
            if (IsKnownMap(lv)) return lv;
            int byName = AreasData.MapIdFromMapName(GameState.CurrentMapName);
            if (IsKnownMap(byName)) return byName;
        }
        catch { }
        return 0;
    }

    static bool IsKnownMap(int mapId) => mapId > 0 && AreasData.ChapterFromMapId(mapId) > 0;

    /// <summary>目标属于哪张图：原生土地庙表 MapID → areas.json 登记归属 → -1（判不出）。</summary>
    static int TargetMapId(FVector pos, string? stationName, int curMapId)
    {
        if (string.IsNullOrEmpty(stationName)) return -1;
        try
        {
            int byShrine = RebirthPointLibrary.FindMapIdByStationName(stationName!);
            if (byShrine > 0) return byShrine;
            return AreasData.MapIdOfRegisteredPoint(stationName!, pos.X, pos.Y, pos.Z, curMapId);
        }
        catch { return -1; }
    }

    /// <summary>
    /// 老边界框判定（2026-08-18 版，2026-09-18 起只当兜底用，见 IsSameMap）：
    /// 目标坐标是否落在当前地图边界框内：落在框内 = 同图（无论该站有无实时实体，都能瞬移）；框外 = 跨图。
    /// 边界框来自游戏地图资产（DA_MapArea_Base），解析失败则按玩家距离判断——3km 内视为同图。
    /// </summary>
    static bool IsPointInCurrentMapLegacy(FVector pos)
    {
        EnsureResolved();
        if (_resolved)
        {
            try
            {
                double halfW = _boundW / 2.0, halfH = _boundH / 2.0;
                double ox = _boundOx, oy = _boundOy;
                double margin = 20000;   // 容差 200m（与 PlayerInside 一致）
                return pos.X >= ox - halfW - margin && pos.X <= ox + halfW + margin &&
                       pos.Y >= oy - halfH - margin && pos.Y <= oy + halfH + margin;
            }
            catch { }
        }
        // 边界框缺失（资产未加载/解析失败）：按玩家距离保守判断——3km 内视为同图，更远不传
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed) return true;
            var p = pawn.GetActorLocation();
            double dx = p.X - pos.X, dy = p.Y - pos.Y;
            double distM = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
            return distM <= 3000;
        }
        catch { return true; }
    }

    static void EnsureResolved()
    {
        int levelId = GameState.CurrentLevelId;
        // 成功结果按 levelId 缓存；失败结果按时间缓存（防刷屏/重复加载）
        if (_resolved && levelId == _cachedLevelId) return;
        if (!_resolved && _cachedLevelId == levelId && Environment.TickCount - _lastAttemptMs < 60000) return;
        _cachedLevelId = levelId;
        _lastAttemptMs = Environment.TickCount;
        _resolved = TryResolve(levelId);
    }

    static bool TryResolve(int levelId)
    {
        try
        {
            // 2026-09-05 修复：levelId 取不到（热重载后事件不重放）时，老逻辑靠"玩家落在哪个框内"
            // 猜地图，黑风山(10)/黄风岭(20) XY 重叠会误判。改为优先用地图名推导编号（权威）。
            int mapId = levelId > 0 ? levelId : AreasData.MapIdFromMapName(GameState.CurrentMapName);

            var list = new List<int>();
            if (mapId > 0) list.Add(mapId);
            if (levelId > 0) list.Add(levelId);
            foreach (var c in new[] { 10, 1, 1000, 1010, 20 }) list.Add(c);

            foreach (var id in list)
            {
                var data = LoadBase(id);
                if (data == null)
                {
                    A11yLog.Info($"[MapBounds] 候选资产ID={id} 加载失败(null)");
                    continue;
                }

                double wCm = data.MapSize.X * data.MapScale;
                double hCm = data.MapSize.Y * data.MapScale;
                if (wCm <= 1 || hCm <= 1)
                {
                    A11yLog.Info($"[MapBounds] 候选资产ID={id} 尺寸异常({wCm:F0}x{hCm:F0}cm)");
                    continue;
                }

                // 地图名推导出的 id 是权威来源，不要求"玩家在框内"；其余候选仍做归属校验
                if (id != mapId && !PlayerInside(data, wCm, hCm))
                {
                    A11yLog.Info($"[MapBounds] 候选资产ID={id} 玩家不在范围内(尺寸{wCm / 100.0:F0}x{hCm / 100.0:F0}m)");
                    continue;
                }

                double diagM = System.Math.Sqrt(wCm * wCm + hCm * hCm) / 100.0;
                _buildingRadius = Clamp(diagM * BuildingRadiusRatio, BuildingRadiusMin, BuildingRadiusMax);
                // 缓存边界框（判"点是否在当前图"用，2026-08-18）
                _boundW = wCm; _boundH = hCm; _boundOx = data.OriginPos.X; _boundOy = data.OriginPos.Y;
                A11yLog.Warning($"[MapBounds] levelId={levelId} 资产ID={id} 地图={wCm / 100.0:F0}x{hCm / 100.0:F0}米 对角线={diagM:F0}米 → 建筑扫描={_buildingRadius:F0}米");
                return true;
            }
            A11yLog.Info($"[MapBounds] 无可用地图资产（levelId={levelId}），回退默认范围");
            return false;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[MapBounds] 解析地图尺寸异常: {ex.Message}");
            return false;
        }
    }

    static b1.GSMapAreaBaseData? LoadBase(int id)
    {
        try
        {
            string path = $"/Game/00Main/Design/MapArea/DA_MapArea_Base_{id}.DA_MapArea_Base_{id}";
            return UnrealEngine.Runtime.UObject.LoadObject<b1.GSMapAreaBaseData>(
                null, path, null, UnrealEngine.Runtime.ELoadFlags.None);
        }
        catch { return null; }
    }

    /// <summary>
    /// 玩家位置是否落在该地图范围内。
    /// OriginPos = 地图中心世界坐标（探针实测：玩家 (-59390,21185) vs 黑风山中心 (989,425)，
    /// 半宽 750m 内命中）；世界范围 = [OriginPos - 尺寸/2, OriginPos + 尺寸/2]。
    /// </summary>
    static bool PlayerInside(b1.GSMapAreaBaseData data, double wCm, double hCm)
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed) return true;   // 取不到玩家时不做校验（保守放行）
            var pos = pawn.GetActorLocation();
            double x = pos.X, y = pos.Y;
            double halfW = wCm / 2.0, halfH = hCm / 2.0;
            double ox = data.OriginPos.X, oy = data.OriginPos.Y;
            double margin = 20000;   // 容差 200m（流送边界/资产中心微偏）
            return x >= ox - halfW - margin && x <= ox + halfW + margin &&
                   y >= oy - halfH - margin && y <= oy + halfH + margin;
        }
        catch { return true; }
    }

    static double Clamp(double v, double min, double max)
        => v < min ? min : (v > max ? max : v);
}
