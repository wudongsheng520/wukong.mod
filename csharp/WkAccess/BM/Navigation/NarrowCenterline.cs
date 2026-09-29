using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 窄桥引导（2026-09-26，第四章盘丝洞蛛丝桥）：把"从关卡数据里抠出来的桥面中线"当成一根已知折线，
/// 玩家走进它附近时——
///   ① 声呐信标不再指路线拐点，而是钉在"中线前方 3.5 米"那一点：人偏左，叮声就落在右耳，
///      朝叮声回中＝走在中线上（过桥主要靠这个，用户 2026-09-26 原话「就让信标引领我就好」）；
///   ② **桥面转折第一时间提醒**（同日用户原话「重点是如果那个桥需要转折，我要第一时间得到提醒」）：
///      中线方向变化 ≥20° 就算一个转折，提前 8 米报「前方X米，桥面右转」、到点再报一次「右转」；
///   ③ 横向偏量超过 1 米才出声纠偏（1 米以内交给叮声），上桥/过桥各一句。
/// 数据来源：<c>bundled-narrow.json</c>（就是桥面中线；2026-09-30 更正：原先记的是
/// bundled-paths.json 的 <c>"narrowline"</c> 条目，但该文件已不含任何 narrowline/narrow 键，
/// 数据在 2026-09-26 拆分时挪到了独立的 bundled-narrow.json，由 RouteFollower 载入。
/// 见该条目 note 的解包依据：PSD_GrayBox_Cave 里 9 块桥面碰撞板 + 实机摔死点 + NavMesh 吸附高）。
/// 注意 relays（接力点）与桥面中线是两回事：前者是"导航要经过的落脚点"，后者只是"这桥的中线长什么样"。
/// 生效范围卡得很死：横向 8 米、高差 4 米、沿线两端各 5 米缓冲——别的图、别的层（上下层差 20 米以上）
/// 一律不触发，所以不会影响任何既有路线。
/// </summary>
internal static class NarrowCenterline
{
    const float MaxLateralCm = 800f;     // 横向认定范围（桥宽 1.3~1.4 米；走到 8 米外说明已经不在桥上）
    const float MaxDepthCm = 400f;       // 高差认定范围（上下层差 20 米以上，4 米够区分）
    const float TailMarginCm = 500f;     // 两端各留 5 米缓冲（上桥/下桥那几步也算在桥内）
    const float LookaheadCm = 350f;      // 信标钉在"中线前方 3.5 米"处

    const float BendDeg = 20f;           // 中线方向变化 ≥20° 算一个转折（比常规弯道的 30° 严——窄桥上 20° 就得改向）
    const float BendAheadCm = 800f;      // 转折提前量：8 米先报一句
    const float BendNowCm = 180f;        // 到点：1.8 米内再报一句"左转/右转"

    /// <summary>横向偏量超过这个数就出声纠偏（米级以内靠叮声，超过 1 米才动嘴）。</summary>
    public const float WarnLateralCm = 100f;

    class Line
    {
        public string Map = "";
        public List<FVector> Pts = new();
        public List<float> Cum = new();                 // 每点累计里程 cm
        public List<(float along, int dir)> Bends = new();   // 转折：沿线里程 + 方向（+1 右转 / −1 左转）
        public float Total;
    }

    static readonly List<Line> _lines = new();
    static Line? _active;
    static bool _inside;
    static float _offsetCm;      // 带符号横向偏移：>0 = 人在中线右手边（+90° 那侧）
    static float _alongCm;       // 沿线里程 cm（0 = 线首端）
    static float _lineLenCm;
    static int _bendIndex = -1;  // 正在报的转折序号
    static int _bendStage;       // 0=还没报提前 1=已报提前 2=已报到点

    /// <summary>当前是否在窄桥范围内。</summary>
    public static bool Inside => _inside;

    /// <summary>横向偏量（绝对值，cm）。</summary>
    public static float LateralCm => System.Math.Abs(_offsetCm);

    /// <summary>带符号横向偏移（cm）：>0 = 偏右，&lt;0 = 偏左（行走方向为坐标增大方向）。</summary>
    public static float OffsetCm => _offsetCm;

    /// <summary>沿线里程（cm）：0 = 中线首端（上桥那侧）。</summary>
    public static float AlongCm => _alongCm;

    /// <summary>已登记的中线条数。</summary>
    public static int LineCount => _lines.Count;

    /// <summary>登记窄桥中线（bundled-narrow.json，每座桥一条：map + line）。</summary>
    public static void SetLines(List<(string map, List<FVector> pts)>? lines)
    {
        _lines.Clear();
        if (lines != null)
        {
            foreach (var item in lines)
            {
                var pts = item.pts;
                if (pts == null || pts.Count < 2) continue;
                var line = new Line { Map = item.map ?? "", Pts = new List<FVector>(pts) };
                float acc = 0f;
                line.Cum.Add(0f);
                for (int i = 0; i + 1 < line.Pts.Count; i++)
                {
                    acc += Seg(line.Pts[i], line.Pts[i + 1]);
                    line.Cum.Add(acc);
                }
                line.Total = acc;
                // 转折表：逐点算方向变化（用相邻两段的方向夹角）
                for (int i = 1; i + 1 < line.Pts.Count; i++)
                {
                    float ax = line.Pts[i].X - line.Pts[i - 1].X, ay = line.Pts[i].Y - line.Pts[i - 1].Y;
                    float bx = line.Pts[i + 1].X - line.Pts[i].X, by = line.Pts[i + 1].Y - line.Pts[i].Y;
                    float la = (float)System.Math.Sqrt(ax * ax + ay * ay), lb = (float)System.Math.Sqrt(bx * bx + by * by);
                    if (la < 1f || lb < 1f) continue;
                    ax /= la; ay /= la; bx /= lb; by /= lb;
                    double dot = ax * bx + ay * by;
                    if (dot > 1.0) dot = 1.0; else if (dot < -1.0) dot = -1.0;
                    float deg = (float)(System.Math.Acos(dot) * 180.0 / System.Math.PI);
                    if (deg < BendDeg) continue;
                    float cross = ax * by - ay * bx;      // >0 = 往方位角增大那侧拐（玩家右转）
                    line.Bends.Add((line.Cum[i], cross > 0f ? 1 : -1));
                }
                _lines.Add(line);
            }
        }
        _active = null;
        _inside = false;
        _offsetCm = 0f;
        _alongCm = 0f;
        _lineLenCm = 0f;
        _bendIndex = -1;
        _bendStage = 0;
        if (_lines.Count > 0)
        {
            int n = 0, b = 0;
            foreach (var l in _lines) { n += l.Pts.Count; b += l.Bends.Count; }
            A11yLog.Info($"[窄桥] 已登记 {_lines.Count} 条窄桥中线（共 {n} 点，其中转折 {b} 处，长 {_lines[0].Total / 100f:F1}m）");
        }
    }

    /// <summary>热重载复位。</summary>
    public static void Reset()
    {
        _lines.Clear();
        _active = null;
        _inside = false;
        _offsetCm = 0f;
        _bendIndex = -1;
        _bendStage = 0;
    }

    /// <summary>每轮跟随调用一次：算玩家相对中线在哪里，维护"在不在桥上"。返回 true = 在窄桥范围内。</summary>
    public static bool Update(FVector player)
    {
        bool wasInside = _inside;
        _inside = false;
        if (_lines.Count == 0) { _active = null; return false; }

        Line? best = null;
        float bestLat = float.MaxValue, bestAlong = 0f, bestOffset = 0f;
        string map = GameState.CurrentMapName;
        foreach (var line in _lines)
        {
            if (line.Map.Length > 0 && line.Map != map) continue;   // 只认当前地图的中线
            if (!Closest(line, player, out float lat, out float along, out float offset, out float pz)) continue;
            if (System.Math.Abs(player.Z - pz) > MaxDepthCm) continue;                 // 上下层不认
            if (lat > MaxLateralCm) continue;                                          // 横向太远不认
            if (along < -TailMarginCm || along > line.Total + TailMarginCm) continue;   // 两端 5 米缓冲
            if (lat < bestLat)
            {
                bestLat = lat; bestAlong = along; bestOffset = offset; best = line;
            }
        }
        if (best == null) { _active = null; return false; }

        _active = best;
        _inside = true;
        _alongCm = bestAlong;
        _offsetCm = bestOffset;
        _lineLenCm = best.Total;
        if (!wasInside)
        {
            // 刚上桥：转折提醒状态复位（进桥就重新数）
            _bendIndex = -1;
            _bendStage = 0;
        }
        return true;
    }

    /// <summary>窄桥信标锚点：中线前方 LookaheadCm 处（快到桥尾就钉在桥尾）。</summary>
    public static bool TryAnchor(out FVector anchor)
    {
        anchor = default;
        if (!_inside || _active == null) return false;
        float target = _alongCm + LookaheadCm;
        if (target > _lineLenCm) target = _lineLenCm;
        if (target < 0f) target = 0f;
        anchor = PointAt(_active, target);
        return true;
    }

    /// <summary>
    /// 桥面转折提醒（2026-09-26 用户要求「桥要转折要第一时间得到提醒」）：提前 8 米给一句"前方X米，桥面右转"，
    /// 到点（1.8 米内）再给一句"右转"。每个转折最多两句，过掉/进桥自动复位。取到就返回 true，调用方直接念。
    /// </summary>
    public static bool TryTakeBendCue(out string text)
    {
        text = "";
        if (!_inside || _active == null || _active.Bends.Count == 0) return false;
        var bends = _active.Bends;
        int idx = -1;
        for (int i = 0; i < bends.Count; i++)
        {
            if (bends[i].along > _alongCm - BendNowCm) { idx = i; break; }   // 已过掉的不再报
        }
        if (idx < 0) return false;
        if (idx != _bendIndex) { _bendIndex = idx; _bendStage = 0; }
        float ahead = bends[idx].along - _alongCm;
        string word = bends[idx].dir > 0 ? "右转" : "左转";
        if (_bendStage == 0 && ahead <= BendAheadCm)
        {
            _bendStage = 1;
            float m = ahead / 100f;
            text = m <= 2f ? $"前方桥面{word}" : $"前方{m:F0}米，桥面{word}";
            return true;
        }
        if (_bendStage <= 1 && ahead <= BendNowCm)
        {
            _bendStage = 2;
            text = word;
            return true;
        }
        return false;
    }

    // ── 几何 ────────────────────────────────────────────────────────────

    static float Seg(FVector a, FVector b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        return (float)System.Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>把玩家投影到折线上（2D）：lat=横向距离，along=沿线里程，offset=带符号横向偏移，pz=中线在该处的高度。</summary>
    static bool Closest(Line line, FVector p, out float lat, out float along, out float offset, out float pz)
    {
        lat = float.MaxValue; along = 0f; offset = 0f; pz = 0f;
        bool got = false;
        for (int i = 0; i + 1 < line.Pts.Count; i++)
        {
            FVector a = line.Pts[i], b = line.Pts[i + 1];
            float dx = b.X - a.X, dy = b.Y - a.Y;
            float seg = (float)System.Math.Sqrt(dx * dx + dy * dy);
            if (seg < 1f) continue;
            float t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (seg * seg);
            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
            float px = a.X + dx * t, py = a.Y + dy * t;
            float ddx = p.X - px, ddy = p.Y - py;
            float d = (float)System.Math.Sqrt(ddx * ddx + ddy * ddy);
            if (d < lat)
            {
                lat = d;
                along = line.Cum[i] + seg * t;
                // 行走方向 u = (dx,dy)/seg；右侧法线 n = (-u.y, u.x)（方位角 +90° 那侧）
                float ux = dx / seg, uy = dy / seg;
                offset = ddx * (-uy) + ddy * ux;
                pz = a.Z + (b.Z - a.Z) * t;
                got = true;
            }
        }
        return got;
    }

    static FVector PointAt(Line line, float target)
    {
        for (int i = 0; i + 1 < line.Pts.Count; i++)
        {
            float seg = Seg(line.Pts[i], line.Pts[i + 1]);
            if (seg < 1f) continue;
            if (line.Cum[i] + seg >= target)
            {
                float t = (target - line.Cum[i]) / seg;
                if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                FVector a = line.Pts[i], b = line.Pts[i + 1];
                return new FVector(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
            }
        }
        return line.Pts[line.Pts.Count - 1];
    }
}
