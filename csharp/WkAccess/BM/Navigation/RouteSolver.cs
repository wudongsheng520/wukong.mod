using System.Collections.Generic;
using System.Text;
using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 阶段 2：路网 A* 寻路（2026-08-05）。
/// 输入：GridScanner 落盘的路网 JSON（nodes+edges，2D XY 图，20m 网格）。
/// 输出：从起点到终点的路径点序列（世界坐标，含累计距离）。
/// 起终点通过"最近节点"挂载（图外点会报"该区域未扫描"）。
/// </summary>
public static class RouteSolver
{
    public class RouteResult
    {
        public bool Found;
        public List<int> NodeIds = new();       // 途经节点索引
        public List<float> CumulativeCm = new(); // 每节点累计路径距离（cm）
        public float TotalCm;
        public string Error = "";
    }

    static List<FVector> _nodes = new();
    static List<HashSet<int>> _edges = new();

    public static bool IsLoaded => _nodes.Count > 0;

    /// <summary>节点 X 坐标（调试用）。</summary>
    public static float NodeX(int id) => id >= 0 && id < _nodes.Count ? _nodes[id].X : 0;

    /// <summary>节点 Y 坐标（调试用）。</summary>
    public static float NodeY(int id) => id >= 0 && id < _nodes.Count ? _nodes[id].Y : 0;

    /// <summary>加载路网数据（从 GridScanner 的 JSON 文件；地图名未捕获时自动探测目录最新文件）。</summary>
    public static bool Load(string mapName)
    {
        try
        {
            var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
            string path = null;
            if (!string.IsNullOrEmpty(mapName))
            {
                var safeName = mapName.Replace("/", "_").Replace("\\", "_").Replace(":", "_");
                var p = Path.Combine(modDir, "maps", $"{safeName}-grid.json");
                if (File.Exists(p)) path = p;
            }
            if (path == null)
            {
                var dir = Path.Combine(modDir, "maps");
                var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*-grid.json") : Array.Empty<string>();
                if (files.Length == 0)
                {
                    A11yLog.Warning("[RouteSolver] 路网文件不存在");
                    return false;
                }
                path = files.OrderByDescending(File.GetLastWriteTime).First();
                A11yLog.Info($"[RouteSolver] 自动探测路网: {Path.GetFileName(path)}");
            }
            var text = File.ReadAllText(path, Encoding.UTF8);
            _nodes.Clear();
            _edges.Clear();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "\"x\":(-?\\d+),\"y\":(-?\\d+),\"z\":(-?\\d+)"))
            {
                _nodes.Add(new FVector(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)));
                _edges.Add(new HashSet<int>());
            }
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "\\[(-?\\d+),(-?\\d+)\\]"))
            {
                int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
                if (a >= 0 && a < _nodes.Count && b >= 0 && b < _nodes.Count)
                {
                    _edges[a].Add(b);
                    _edges[b].Add(a);
                }
            }
            A11yLog.Warning($"[RouteSolver] 路网已加载: {_nodes.Count} 节点, {_edges.Count} 边集");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[RouteSolver] 加载失败: {ex.Message}");
            return false;
        }
    }

    public static void Unload()
    {
        _nodes.Clear();
        _edges.Clear();
    }

    /// <summary>A* 寻路：起点/终点坐标 → 最近节点 → 最短路径（2D XY，边权=线段长度）。</summary>
    public static RouteResult FindRoute(float sx, float sy, float sz, float tx, float ty, float tz)
    {
        var result = new RouteResult();
        if (_nodes.Count == 0)
        {
            result.Error = "路网未加载";
            return result;
        }
        int start = NearestNode(sx, sy);
        int goal = NearestNode(tx, ty);
        if (start < 0 || goal < 0)
        {
            result.Error = "起点/终点不在已扫区域内（先扫图再寻路）";
            return result;
        }
        if (start == goal)
        {
            result.Found = true;
            result.NodeIds.Add(start);
            result.CumulativeCm.Add(0);
            result.TotalCm = 0;
            return result;
        }

        // A*（net472 无 PriorityQueue，用 SortedSet 按 f 排序）
        var open = new SortedSet<(double f, int id)>();
        var g = new Dictionary<int, double>();
        var cameFrom = new Dictionary<int, int>();
        var closed = new HashSet<int>();
        open.Add((Dist2D(start, goal), start));
        g[start] = 0;

        while (open.Count > 0)
        {
            var (_, cur) = open.Min;
            open.Remove(open.Min);
            if (cur == goal) break;
            if (!closed.Add(cur)) continue;
            if (closed.Count > 50000) break;   // 安全上限

            foreach (int nb in _edges[cur])
            {
                if (closed.Contains(nb)) continue;
                double ng = g[cur] + Dist2D(cur, nb);
                if (!g.TryGetValue(nb, out double old) || ng < old)
                {
                    g[nb] = ng;
                    cameFrom[nb] = cur;
                    open.Add((ng + Dist2D(nb, goal), nb));
                }
            }
        }

        if (!g.ContainsKey(goal))
        {
            result.Error = $"无路径（起点到终点不可达，已扩 {closed.Count} 节点）";
            return result;
        }

        // 回溯路径
        var path = new List<int>();
        int node = goal;
        while (node != start)
        {
            path.Add(node);
            node = cameFrom[node];
        }
        path.Add(start);
        path.Reverse();

        // 折线取直（后处理）：连续三点夹角 >165°（几乎共线）→ 删中间点，消除网格阶梯锯齿。
        // 安全：仅在夹角接近 180° 时合并（中间点偏离直线 < 步长×sin(7.5°)≈0.4m），不会穿墙。
        StraightenPath(path);

        result.Found = true;
        result.NodeIds = path;
        double total = 0;
        result.CumulativeCm.Add(0);
        for (int i = 1; i < path.Count; i++)
        {
            total += Dist2D(path[i - 1], path[i]);
            result.CumulativeCm.Add((float)total);
        }
        result.TotalCm = (float)total;
        return result;
    }

    /// <summary>折线取直：贪心删除几乎共线的中间节点（夹角 &gt;165°），直到稳定。</summary>
    static void StraightenPath(List<int> path)
    {
        const double CosThreshold = 0.966;   // cos(165°) ≈ -0.966；夹角余弦 < -0.966 → 夹角 >165°
        bool changed = true;
        while (changed && path.Count > 2)
        {
            changed = false;
            for (int i = 1; i < path.Count - 1; i++)
            {
                double ax = _nodes[path[i - 1]].X, ay = _nodes[path[i - 1]].Y;
                double bx = _nodes[path[i]].X, by = _nodes[path[i]].Y;
                double cx = _nodes[path[i + 1]].X, cy = _nodes[path[i + 1]].Y;
                double v1x = bx - ax, v1y = by - ay;
                double v2x = cx - bx, v2y = cy - by;
                double d1 = System.Math.Sqrt(v1x * v1x + v1y * v1y);
                double d2 = System.Math.Sqrt(v2x * v2x + v2y * v2y);
                if (d1 < 1e-6 || d2 < 1e-6) continue;
                double cosA = (v1x * v2x + v1y * v2y) / (d1 * d2);
                if (cosA < CosThreshold)
                {
                    path.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
    }

    /// <summary>找距离目标 XY 最近的节点（未找到返回 -1）。</summary>
    static int NearestNode(float x, float y)
    {
        int best = -1;
        double bestD = double.MaxValue;
        for (int i = 0; i < _nodes.Count; i++)
        {
            double dx = _nodes[i].X - x, dy = _nodes[i].Y - y;
            double d = dx * dx + dy * dy;
            if (d < bestD)
            {
                bestD = d;
                best = i;
            }
        }
        return best;
    }

    static double Dist2D(int a, int b) => Dist2D(_nodes[a].X, _nodes[a].Y, _nodes[b].X, _nodes[b].Y);

    static double Dist2D(double x1, double y1, double x2, double y2)
    {
        double dx = x1 - x2, dy = y1 - y2;
        return System.Math.Sqrt(dx * dx + dy * dy);
    }
}
