using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 地图地标导航：玩家身边的地标（土地庙）通过 ECS 全量枚举 BGURebirthPointBase actor 获得，
/// 计算方向与距离 —— 迷路时的"我在哪、往哪走"。
/// 备注：FUStMapSymbolDesc（地图符号表）是"大地图传送点"，玩家关卡内的土地庙不在其中，故弃用。
/// </summary>
public static class MapLandmarkProvider
{
    public const double LandmarkScanRadius = 500.0;   // 地标搜索半径（米）

    static List<ScanTarget> _lastLandmarks = new();

    /// <summary>扫描附近地标（近→远）。</summary>
    public static List<ScanTarget> ScanLandmarks()
    {
        _lastLandmarks = CollectLandmarks();
        return _lastLandmarks;
    }

    static List<ScanTarget> CollectLandmarks()
    {
        var result = new List<ScanTarget>();
        try
        {
            var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (playerPos == null) return result;

            AreasData.TryLoad();

            // 首选：地图静态表（teleport 土地庙 + dazuo 打坐点，带名字）
            var area = AreasData.FindArea(playerPos.Value.X, playerPos.Value.Y, playerPos.Value.Z);
            if (area != null)
            {
                foreach (var p in area.Points)
                {
                    if (p.Category != "teleport" && p.Category != "dazuo") continue;
                    double dx = p.X - playerPos.Value.X;
                    double dy = p.Y - playerPos.Value.Y;
                    double dist = Math.Sqrt(dx * dx + dy * dy) / 100.0;
                    if (dist > LandmarkScanRadius) continue;
                    result.Add(new ScanTarget
                    {
                        Category = ScanCategory.Interactable,
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, p.X, p.Y),
                        Position = new FVector(p.X, p.Y, p.Z),
                        Name = p.Name,
                    });
                }
            }

            // 补充：ECS 枚举的土地庙 actor（运行时准确，名字回退"土地庙"）
            foreach (var actor in WorldEntityScanner.GetLandmarkActors())
            {
                try
                {
                    if (actor == null || actor.IsDestroyed) continue;
                    var pos = actor.GetActorLocation();
                    double dx = pos.X - playerPos.Value.X;
                    double dy = pos.Y - playerPos.Value.Y;
                    double dist = Math.Sqrt(dx * dx + dy * dy) / 100.0;
                    if (dist > LandmarkScanRadius) continue;

                    // 静态表匹配名字（可能已在静态表结果里，按位置去重）
                    bool dup = false;
                    foreach (var t in result)
                    {
                        if (Math.Abs(t.Position.X - pos.X) < 500 && Math.Abs(t.Position.Y - pos.Y) < 500)
                        { dup = true; break; }
                    }
                    if (dup) continue;

                    result.Add(new ScanTarget
                    {
                        Category = ScanCategory.Interactable,
                        Distance = dist,
                        Azimuth = CalcAzimuth(playerPos.Value, pos.X, pos.Y),
                        Position = pos,
                        Name = "土地庙",
                    });
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Landmark] 扫描异常: {ex.Message}");
        }

        result.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        if (result.Count > 6) result.RemoveRange(6, result.Count - 6);
        A11yLog.Debug($"[Landmark] 附近地标: {result.Count}");
        return result;
    }

    /// <summary>相对方位角（0=正前，顺时针 0..360），参考玩家朝向。</summary>
    static double CalcAzimuth(FVector playerPos, float tx, float ty)
    {
        double dx = tx - playerPos.X;
        double dy = ty - playerPos.Y;
        double az = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        double yaw = GetPlayerYaw();
        double rel = az - yaw;
        rel = ((rel % 360) + 360) % 360;
        return rel;
    }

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

    /// <summary>取最近的地标（迷路时只需知道最近的怎么走）。</summary>
    public static ScanTarget? NextLandmark()
    {
        if (_lastLandmarks.Count == 0) return null;
        return _lastLandmarks[0];
    }
}
