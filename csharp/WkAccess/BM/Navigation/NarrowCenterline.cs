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
///      **2026-10-29 曾整块撤掉过（用户当时说"保留密集声呐中线就好"），2026-11-02 按用户要求恢复，
///      但恢复范围只管桥**：楼梯那种宽过道不报（判据 <see cref="WarnLateral"/>）。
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
        /// <summary>说话用的名词（空 = 沿用老措辞"桥/桥面"）。2026-10-29 加：浮屠界楼梯要念"楼梯"。</summary>
        public string Label = "";
        /// <summary>只在"导航目标 z ≥ 这个值"时才生效（NegativeInfinity = 不判）。2026-10-29 加：
        /// 蛛丝桥是死路，靠近就该接管；楼梯是过道，站在梯脚往别处走时不能抢信标——所以按目标高度开门。</summary>
        public float GoalAboveZ = float.NegativeInfinity;
        /// <summary>静默模式（2026-10-29 用户要求：轮藏那座独木桥「只要他的过桥机制…不要那些播报」）：
        /// 仍然钉中线（信标／自动转视角／滴答），但"上桥了""过了桥""偏左X米""左转右转"一概不出声。
        /// 日志照写，方便排查。</summary>
        public bool Silent;
        public List<FVector> Pts = new();
        public List<float> Cum = new();                 // 每点累计里程 cm
        public List<(float along, int dir)> Bends = new();   // 转折：沿线里程 + 方向（+1 右转 / −1 左转）
        public float Total;
    }

    static readonly List<Line> _lines = new();
    static Line? _active;
    static bool _inside;
    static float _offsetCm;      // 带符号横向偏移：>0 = 人在**行进方向**的右手边（2026-10-29 起按方向翻过）
    static float _alongCm;       // 沿线里程 cm（0 = 线首端，永远是存储方向，不翻）
    static float _lineLenCm;
    static int _bendIndex = -1;  // 正在报的转折序号
    static int _bendStage;       // 0=还没报提前 1=已报提前 2=已报到点
    /// <summary>行进方向：+1 = 按存储方向走（线首→线尾），−1 = 反着走。2026-10-29 加：
    /// 原来只看"沿线的里程"、默认人总是从线首走向线尾，所以反着过桥/下楼时锚点会落在身后、
    /// 把人生往回拽（蛛丝桥从西往东、浮屠界梯顶往别处走都会这样）。</summary>
    static int _dir = 1;

    /// <summary>当前是否在窄桥范围内。</summary>
    public static bool Inside => _inside;

    /// <summary>是不是反着走（-1）。2026-10-29 给"上下楼梯"这类措辞用。</summary>
    public static bool Reverse => _inside && _dir < 0;

    /// <summary>已经走到"行进方向那一头"1 米以内：信标不再钉中线，转折与纠偏也不再念
    /// （人已经把这段走完了；再念就变成站在终点被往回拽的那种骚扰）。</summary>
    public static bool Finished => _inside && (_dir > 0 ? _alongCm > _lineLenCm - 100f : _alongCm < 100f);

    /// <summary>当前中线说话用的名词（空 = 沿用老措辞"桥"）。2026-10-29 加，浮屠界楼梯用"楼梯"。</summary>
    public static string Label => _active?.Label ?? "";

    /// <summary>当前中线是不是静默模式（不播报，只保留钉中线/滴答/自动转视角）。2026-10-29 加。§silent</summary>
    public static bool Silent => _active?.Silent ?? false;

    /// <summary>这一条要不要报「偏左/偏右X米」（2026-11-02 用户要求恢复，但**只管桥**）：
    /// 桥面只有 1.3~1.4 米宽，踩空就掉下去，横向偏量是保命信息；楼梯宽、报出来只是吵。
    /// 判据走数据里的 label——「楼梯」不报，其余（蛛丝桥那种空 label、独木桥）都报。
    /// <para><b>§silent 不管这一条</b>：静默开关当初管的是"上桥了/过了桥/桥面右转"这类<b>叙述</b>播报
    /// （2026-10-29 用户对轮藏那座 19 米独木桥的要求）；横向偏量是**保命**信息，桥上照报——
    /// 2026-11-02 用户口径「只针对独木桥生效，楼梯那些不需要生效」。要连它一起闭嘴再说。</para></summary>
    public static bool WarnLateral => _active != null && _active.Label != "楼梯";

    /// <summary>横向偏量（绝对值，cm）。</summary>
    public static float LateralCm => System.Math.Abs(_offsetCm);

    /// <summary>带符号横向偏移（cm）：>0 = 偏右，&lt;0 = 偏左（行走方向为坐标增大方向）。</summary>
    public static float OffsetCm => _offsetCm;

    /// <summary>沿线里程（cm）：0 = 中线首端（上桥那侧）。</summary>
    public static float AlongCm => _alongCm;

    // 2026-10-08 清理：LineCount（已登记中线条数）全仓无人调，已删。

    /// <summary>登记中线（bundled-narrow.json，每条：map + label + activeGoalAboveZ + line）。
    /// 2026-10-29 由"每座桥一条"扩成"桥或楼梯都能登记"：label 决定说话用词、activeGoalAboveZ 决定开门条件。</summary>
    public static void SetLines(List<(string map, string label, bool silent, float goalAboveZ, List<FVector> pts)>? lines)
    {
        _lines.Clear();
        if (lines != null)
        {
            foreach (var item in lines)
            {
                var pts = item.pts;
                if (pts == null || pts.Count < 2) continue;
                var line = new Line
                {
                    Map = item.map ?? "",
                    Label = item.label ?? "",
                    Silent = item.silent,
                    GoalAboveZ = item.goalAboveZ,
                    Pts = new List<FVector>(pts),
                };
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
        _dir = 1;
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
        _alongCm = 0f;
        _dir = 1;
        _bendIndex = -1;
        _bendStage = 0;
    }

    /// <summary>每轮跟随调用一次：算玩家相对中线在哪里，维护"在不在中线范围内"。返回 true = 在范围内。
    /// 2026-10-29 加 <paramref name="goal"/>：两条闸门都要过——
    /// ① 目标高度（<see cref="Line.GoalAboveZ"/>，空的线不判）；
    /// ② **目标要在这条线的前方**（目标沿线里程 ≥ 人沿线里程 + 3 米）。
    /// ②是 2026-10-29 实机事故补的：站在**梯顶**往二层别处导航时，目标 z 仍然够高（z 闸门放行），
    /// 而人在中线末端、锚点被夹到终点（＝脚下方那个梯顶），于是信标一直指"往回下楼梯"，
    /// 人越往前走偏量越大、纠偏一直喊，来回鬼打墙。加上"目标在前方"就解决：目标在这一头，线就不接管。</summary>
    public static bool Update(FVector player, FVector goal)
    {
        bool wasInside = _inside;
        int prevDir = _dir;
        _inside = false;
        if (_lines.Count == 0) { _active = null; return false; }

        Line? best = null;
        int bestDir = 1;
        float bestLat = float.MaxValue, bestAlong = 0f, bestOffset = 0f;
        string map = GameState.CurrentMapName;
        foreach (var line in _lines)
        {
            if (line.Map.Length > 0 && line.Map != map) continue;   // 只认当前地图的中线
            // 闸门① 目标高度（空 = 不判）：楼梯是过道，站在梯脚往一层别处走时不能抢信标
            if (!float.IsNegativeInfinity(line.GoalAboveZ) && goal.Z < line.GoalAboveZ) continue;
            if (!Closest(line, player, out float lat, out float along, out float offset, out float pz)) continue;
            if (System.Math.Abs(player.Z - pz) > MaxDepthCm) continue;                 // 上下层不认
            if (lat > MaxLateralCm) continue;                                          // 横向太远不认
            if (along < -TailMarginCm || along > line.Total + TailMarginCm) continue;   // 两端 5 米缓冲
            // 闸门② 方向（2026-10-29）：只在"目标落在行进方向前方"时接管，并定出正走还是反走。
            // **已经在同一条线上走就不再重算**——爬到线尾时目标的投影可能翻到另一头，重算会把人往回拽
            // （2026-10-29 梯顶鬼打墙的第二层原因）。只有刚上线才用目标判一次，判不出来就不接管。
            int dir;
            if (wasInside && ReferenceEquals(line, _active))
            {
                dir = _dir;
            }
            else
            {
                dir = GoalDir(line, player, goal, along);
                if (dir == 0) continue;
            }
            if (lat < bestLat)
            {
                bestLat = lat; bestAlong = along; bestOffset = offset; best = line; bestDir = dir;
            }
        }
        if (best == null) { _active = null; return false; }

        _active = best;
        _inside = true;
        _dir = bestDir;
        _alongCm = bestAlong;
        _offsetCm = bestOffset * bestDir;   // 换成"行进方向的左右"：反着走时左右翻，纠偏措辞才不会反
        _lineLenCm = best.Total;
        if (!wasInside || bestDir != prevDir)
        {
            // 刚上线／半路掉头：转折提醒状态复位（换方向后要从头数）
            _bendIndex = -1;
            _bendStage = 0;
        }
        return true;
    }

    /// <summary>用目标判"该往线的哪一头走"：+1 正走 / −1 反走 / 0 判不出（目标就在线的这一头，不该接管）。
    /// 目标贴着线 → 比沿线里程；目标离线很远（>40m）→ 投影被夹到某一端、没有方向信息，改比高度。</summary>
    static int GoalDir(Line line, FVector player, FVector goal, float along)
    {
        if (!Closest(line, goal, out float goalLat, out float goalAlong, out _, out _)) return 0;
        float d = goalAlong - along;
        if (d >= 300f) return 1;
        if (d <= -300f) return -1;
        if (goalLat > 4000f && goal.Z > player.Z + 300f) return 1;
        if (goalLat > 4000f && goal.Z < player.Z - 300f) return -1;
        return 0;
    }

    /// <summary>中线信标锚点：行进方向前方 LookaheadCm 处（快到那一头就钉在线尾）。</summary>
    public static bool TryAnchor(out FVector anchor)
    {
        anchor = default;
        if (!_inside || _active == null) return false;
        if (Finished) return false;   // 已经走到这一头了：交回普通引导，别再钉线尾把人拽回去
        float target = _alongCm + _dir * LookaheadCm;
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
        if (_dir > 0)
        {
            for (int i = 0; i < bends.Count; i++)
                if (bends[i].along > _alongCm - BendNowCm) { idx = i; break; }   // 已过掉的不再报
        }
        else
        {
            for (int i = bends.Count - 1; i >= 0; i--)
                if (bends[i].along < _alongCm + BendNowCm) { idx = i; break; }   // 反着走：找身后的上一个
        }
        if (idx < 0) return false;
        if (idx != _bendIndex) { _bendIndex = idx; _bendStage = 0; }
        float ahead = _dir > 0 ? bends[idx].along - _alongCm : _alongCm - bends[idx].along;
        // 转折方向要按行进方向翻：存储方向的"右转"，反着走就是左转（2026-10-29）
        string word = bends[idx].dir * _dir > 0 ? "右转" : "左转";
        // 名词走数据（2026-10-29）：没配 label 的老中线仍念"桥面"，配了的念自己的（如"楼梯"）
        string surf = _active.Label.Length > 0 ? _active.Label : "桥面";
        if (_bendStage == 0 && ahead <= BendAheadCm)
        {
            _bendStage = 1;
            float m = ahead / 100f;
            text = m <= 2f ? $"前方{surf}{word}" : $"前方{m:F0}米，{surf}{word}";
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
