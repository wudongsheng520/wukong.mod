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
    /// 目标坐标是否落在当前地图边界框内（2026-08-18，传送同图判定用）：
    /// 落在框内 = 同图（无论该站有无实时实体，都能瞬移）；框外 = 跨图（不瞬移）。
    /// 边界框来自游戏地图资产（DA_MapArea_Base），解析失败则回退则按玩家距离判断——
    /// 千级米内视为同图（跨图坐标通常远在万级米外）。
    /// </summary>
    public static bool IsPointInCurrentMap(FVector pos)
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
