using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 路线网规划器（2026-10-24 落地）：把"一堆内置路线"当成一张**有向网**来找路。
/// <para>由来＝<c>docs\路线网-规划器设想.md</c>（2026-10-16 用户初衷）：站在地图上随便哪个点，
/// 对某个站点发起导航问路 → 先找**离自己最近、且顺着走能到目的地**的那条内置路线 → 用游戏导航把人
/// 带到接驳点 → 沿线走 → **在站点上换乘**另一条线 → 到达目标站。那份文档里的一句话口径是
/// **「数据是网，寻路是腿；现在只有网，没有腿」**，这个类就是那条腿。</para>
/// <para><b>为什么要有它</b>：老口径（<see cref="RouteFollower"/> 的 <c>TryCacheRoute</c>）是
/// "点对点对号入座"——人得站在某条线的头上、目标得刚好是这条线的另一头，两个端点**同时**命中才用得上
/// 内置路线。于是「只有站在枢纽才灵」：站在不济谷要去地狼，附近几条线没有一条是"不济谷→地狼"直达的，
/// 就只剩游戏自己的导航（那一段常常问不出路）。</para>
/// <para><b>它做的事（与设想文档 §二 的四步一一对应）</b>：
/// ① 把人和这张网里**每一条**折线做投影，得到"最近接驳点"（<b>沿线任意一点</b>，不只看两端）；
/// ② 从接驳点顺着这条线走到某一端站点 = "上车"；
/// ③ 在站点上换乘下一条线（端点归并口径与 <c>RouteFollower.EndpointHit</c> 完全一致：
///    平面 ≤50m 且高差 ≤5m 算同一个站），按**总里程**挑最省的那条链；
/// ④ 把「接驳段 ＋ 若干段内置折线 ＋ 最后几十米」拼成**一条折线**交回去。</para>
/// <para><b>为什么拼成一条折线、而不是另写一套跟随</b>：拼好之后走路的是原来那套跟随
/// （进度播报/到点播报/偏离续接/窄桥纠偏/末端闸门/截断续航）一个字都不用改——换乘站在折线上
/// 只是"接缝"，走过去自然接上。另一个好处：**规划是无状态的**，任何一次重规划（偏离、截断续航、
/// 玩家按刷新）都从当前位置重新算一遍，算出来还是同一张网的延续。</para>
/// <para><b>只对第一、第二章生效</b>（用户 2026-10-24 定）：这两章的网够密，第三章之后路线稀疏、
/// 坐标也缺，给不出好答案，那几个章仍走老路（有单条直达就用，没有就交游戏自己问路）。
/// 判据见 <see cref="AppliesHere"/>（按关卡名判章节，与 <see cref="AreasData.ChapterFromMapName"/> 同一套表）。</para>
/// <para><b>三条保守规矩</b>（没有一条是为了"多规划几条"，全是为了不把玩家带沟里）：
/// · **单行道**（设想文档 §四.2）：<c>oneway</c> 的边只建 From→To，反向根本不进图；
/// · **接驳段必须问得通 NavMesh**（§四.3）：人离接驳点 3m 以上就真的问一次游戏寻路，问不通就换下一个
///   候选——**绝不按直线把人带过墙**。候选按总里程排好序，第一条接不上自动退第二条（最多问 4 次）；
/// · **总里程闸**：算出来的全程超过直线 1.5 倍再加 200m 就放弃，交回游戏导航——绕得离谱的"规划"
///   比没有规划更糟（用户口径：有内置就用内置，没内置就游戏自己问路）。</para>
/// </summary>
internal static class RoutePlanner
{
    // ── 门限 ──
    /// <summary>接驳距离上限 200m：人离某条线超过这个距离就不算"附近有这条线"。</summary>
    const float AccessMaxCm = 20000f;
    /// <summary>接驳点的高度闸门 8m：叠层图上"同一平面位置、上下差几十米"的两条线不能当同一条。</summary>
    const float AccessMaxZCm = 800f;
    /// <summary>人离接驳点 3m 以内就不问 NavMesh 了——那点距离直着走就行，省一次同步寻路。</summary>
    const float AccessNavMinCm = 300f;
    /// <summary>接驳段最多问几次 NavMesh（每次都是游戏线程上的同步寻路，要克制）。</summary>
    const int MaxAccessQueries = 4;
    /// <summary>两个端点算"同一个站"的口径：平面 ≤50m、高差 ≤5m —— **与 <c>RouteFollower.EndpointHit</c>
    /// 完全一致**，不然规划说"这里能换乘"、跟随时那条边又命中不了，两边对不上。</summary>
    const float NodeMergeCm = 5000f;
    const float NodeMergeZCm = 500f;
    /// <summary>拼折线时丢掉与上一个点重合（&lt;1m）的点，免得折线上多出零长段。</summary>
    const float DupPointCm = 100f;
    /// <summary>末段直着走到目标站的上限 20m：折线末点离目标 20m 以内就把目标点补上去（保证"走到门口"有指引）；
    /// 更远的（≤50m 端点闸门能放过的最大值）不硬接一条可能穿墙的直线，交回截断续航去问。</summary>
    const float GoalAttachCm = 2000f;
    /// <summary>上车那一段至少要走 1m：否则就是"人已经站在站点上、这趟线一米都不坐"＝纯走路，
    /// 那是游戏导航的活儿，不该由规划器假装规划出一条路线。</summary>
    const float MinRideCm = 100f;
    /// <summary>换乘次数上限（正常第一/二章两三跳，超过就不接——链越长、接缝越多，风险比收益大）。</summary>
    const int MaxTransfers = 3;
    /// <summary>总里程闸：全程 &gt; 直线×1.5 + 200m 就放弃规划（§四.3 的"退"）。</summary>
    const float DetourFactor = 1.5f;
    const float DetourSlackCm = 20000f;

    /// <summary>一条规划结果：折线 ＋ 换乘次数（只用于播报"换乘N次"与日志）。</summary>
    internal sealed class Plan
    {
        /// <summary>拼好的折线：玩家脚下 → 接驳段 → … → 目标站（或离目标 20m 内的末点）。</summary>
        public readonly List<FVector> Path = new();
        /// <summary>中途换乘次数（在站点上换线的次数；0 = 一条线坐到底，只是上车点在中间）。</summary>
        public int Transfers;
        /// <summary>接驳段长度（cm）——日志对账用。</summary>
        public float AccessCm;
        /// <summary>网内里程（cm）——日志对账用。</summary>
        public float NetCm;
        /// <summary>人可读的行程串，例如 <c>接驳45m → #74 80m → #2 222m</c>（只进日志）。</summary>
        public string Trace = "";
    }

    /// <summary>一个"上车候选"：从哪条线、哪个方向、哪里上车、坐多远到哪个站点。</summary>
    struct Cand
    {
        public int Entry;
        public int Exit;
        public int Seg;
        public float T;
        public bool Forward;
        public FVector Proj;
        public float OffCm;
        public float RideCm;
        public float CostCm;
    }

    /// <summary>有向边（只在内存里，不落地）。</summary>
    sealed class Edge
    {
        public int Entry;    // 指向哪条内置路线（Graph 里的下标）
        public int To;       // 目标节点
        public float LenCm;
    }

    /// <summary>按地图缓存的网：节点（归并后的物理站点）＋有向边＋每条路线的折线。换图即重建。</summary>
    sealed class Graph
    {
        public string Map = "";
        public readonly List<FVector> NodePos = new();
        public readonly List<List<Edge>> Adj = new();     // 正向邻接
        public readonly List<int> From = new();           // 每条路线：起点节点
        public readonly List<int> To = new();             // 每条路线：终点节点
        public readonly List<int> EntryIndex = new();     // 在 bundled-paths.json 里的下标（日志打 #N 用）
        public readonly List<bool> OneWay = new();
        public readonly List<float[]> Cum = new();        // 折线各点累计距离（cm）
        public readonly List<float> Len = new();
        public readonly List<List<FVector>> Points = new();
    }

    static Graph? _graph;

    /// <summary>规划器在这张图上生效吗（当前实现：只有第一、第二章，见类注释）。</summary>
    public static bool AppliesHere()
    {
        int ch = AreasData.ChapterFromMapName(GameState.CurrentMapName ?? "");
        return ch == 1 || ch == 2;
    }

    /// <summary>
    /// 规划一条从 origin 到 goal 的网内路线。返回 false = 这一步不该由规划器接手
    /// （不在第一、二章／目标站不在网里／附近 200m 内没有能到目标的线／接驳段问不通／绕得太离谱）。
    /// 返回 true 时 <paramref name="plan"/> 已填好（Path ≥2 点）。
    /// </summary>
    public static bool TryPlan(FVector origin, FVector goal, out Plan plan)
    {
        plan = new Plan();
        if (!AppliesHere()) return false;
        float straight = DistanceCm(origin, goal);
        if (straight < 300f) return false;                  // 已经站在目标上，别画蛇添足

        var paths = RouteFollower.BundledPaths;
        if (paths.Count == 0) return false;
        var g = BuildOrGetGraph(paths);
        if (g.NodePos.Count == 0) return false;

        // ① 目标站：目标坐标落在哪个（或哪几个）归并节点上。不在网里就不规划——
        //    设想文档 §五.1「目标站没挂线」那条还没定案，这里取最保守的做法：交回游戏导航。
        var targets = new List<int>();
        for (int i = 0; i < g.NodePos.Count; i++)
            if (SameStation(g.NodePos[i], goal)) targets.Add(i);
        if (targets.Count == 0) return false;

        // ② 反向搜一趟：每个节点"顺着有向边走到最近目标站"的网内里程 ＋ 末段直线距离
        float[] dist = new float[g.NodePos.Count];
        int[] nextEntry = new int[g.NodePos.Count];
        int[] nextNode = new int[g.NodePos.Count];
        CostToTargets(g, targets, goal, dist, nextEntry, nextNode);

        // ③ 上车候选表：人对每条线做投影（沿线任意一点），正/反两个方向都算一遍，按总里程排序
        var cands = new List<Cand>();
        for (int k = 0; k < g.From.Count; k++)
        {
            var pts = g.Points[k];
            if (!ProjectOn(pts, origin, out var proj, out int seg, out float t, out float off)) continue;
            if (off > AccessMaxCm) continue;
            if (Math.Abs(origin.Z - proj.Z) > AccessMaxZCm) continue;
            float segCm = SegLen(pts, seg);
            // 正向：接驳点 → To
            {
                int exit = g.To[k];
                float ride = g.Len[k] - (g.Cum[k][seg] + segCm * t);
                if (ride >= MinRideCm && dist[exit] < float.MaxValue)
                    cands.Add(new Cand { Entry = k, Exit = exit, Seg = seg, T = t, Forward = true,
                                         Proj = proj, OffCm = off, RideCm = ride, CostCm = off + ride + dist[exit] });
            }
            // 反向：接驳点 → From（单行道不走反向）
            if (!g.OneWay[k])
            {
                int exit = g.From[k];
                float ride = g.Cum[k][seg] + segCm * t;
                if (ride >= MinRideCm && dist[exit] < float.MaxValue)
                    cands.Add(new Cand { Entry = k, Exit = exit, Seg = seg, T = t, Forward = false,
                                         Proj = proj, OffCm = off, RideCm = ride, CostCm = off + ride + dist[exit] });
            }
        }
        if (cands.Count == 0) return false;
        cands.Sort((a, b) => a.CostCm.CompareTo(b.CostCm));

        // ④ 按候选顺序试：接驳段问不通就换下一条（§四.3"接驳段要能退"）
        int queries = 0;
        foreach (var c in cands)
        {
            List<FVector>? access = null;
            float accessLen;
            if (c.OffCm <= AccessNavMinCm)
            {
                accessLen = c.OffCm;
            }
            else
            {
                if (queries >= MaxAccessQueries) break;
                queries++;
                access = RouteFollower.NavPathForPlan(origin, c.Proj);
                if (access == null || access.Count < 2 || DistanceCm(access[access.Count - 1], c.Proj) > 1000f)
                {
                    A11yLog.Info($"[规划] 接驳段问不通（离 {Tag(g, c.Entry)} 起点 {c.OffCm / 100f:F0}m），退下一个候选");
                    continue;
                }
                accessLen = PathLen(access);
            }

            // 拼折线
            var p = plan.Path;
            p.Clear();
            if (access != null) foreach (var q in access) AddPoint(p, q);
            else { AddPoint(p, origin); AddPoint(p, c.Proj); }
            AppendRide(p, g, c.Entry, c.Seg, c.T, c.Forward);
            float net = c.RideCm;
            var trace = new List<string> { $"{Tag(g, c.Entry)} {c.RideCm / 100f:F0}m" };

            int node = c.Exit;
            int transfers = 0;
            bool ok = true;
            while (nextEntry[node] >= 0)
            {
                int e = nextEntry[node];
                int to = nextNode[node];
                bool forward = g.From[e] == node;
                AppendRide(p, g, e, -1, 0f, forward);
                net += g.Len[e];
                trace.Add($"{Tag(g, e)} {g.Len[e] / 100f:F0}m");
                transfers++;
                node = to;
                if (transfers > MaxTransfers) { ok = false; break; }
            }
            if (!ok) continue;

            // 末段：目标站就在眼前（≤20m）才补直线指引
            if (p.Count > 0 && DistanceCm(p[p.Count - 1], goal) <= GoalAttachCm) AddPoint(p, goal);
            if (p.Count < 2) continue;

            float planLen = PathLen(p);
            if (planLen > straight * DetourFactor + DetourSlackCm)
            {
                A11yLog.Info($"[规划] 候选#{g.EntryIndex[c.Entry] + 1} 绕得太远（全程 {planLen / 100f:F0}m，"
                             + $"直线 {straight / 100f:F0}m），不接");
                continue;
            }

            plan.Transfers = transfers;
            plan.AccessCm = accessLen;
            plan.NetCm = net;
            plan.Trace = string.Join(" → ", trace);
            A11yLog.Warning($"[规划] 换乘 {transfers} 次｜{plan.Trace}｜接驳 {plan.AccessCm / 100f:F0}m"
                            + $"｜全程 {planLen / 100f:F0}m（直线 {straight / 100f:F0}m，路径点 {p.Count}）");
            return true;
        }
        return false;
    }

    /// <summary>日志里的路线代号：数据文件里第几条（1 起）。</summary>
    static string Tag(Graph g, int entry) => $"#{g.EntryIndex[entry] + 1}";

    // ── 图 ────────────────────────────────────────────────────────────────

    static Graph BuildOrGetGraph(IReadOnlyList<RouteFollower.CachedPath> paths)
    {
        string map = GameState.CurrentMapName ?? "";
        var g = _graph;
        if (g != null && g.Map == map) return g;
        g = new Graph { Map = map };
        for (int i = 0; i < paths.Count; i++)
        {
            var cp = paths[i];
            if (cp.Map != map) continue;
            if (cp.Points.Count < 2) continue;          // 接力点链条目（relays）不进网
            int from = NodeFor(g, cp.From);
            int to = NodeFor(g, cp.To);
            var cum = new float[cp.Points.Count];
            for (int k = 1; k < cp.Points.Count; k++) cum[k] = cum[k - 1] + DistanceCm(cp.Points[k - 1], cp.Points[k]);
            float len = cum[cum.Length - 1];
            if (len < 100f) continue;                   // 零长条目没有意义
            int e = g.From.Count;
            g.From.Add(from); g.To.Add(to); g.EntryIndex.Add(i);
            g.OneWay.Add(cp.OneWay);
            g.Cum.Add(cum); g.Len.Add(len);
            g.Points.Add(new List<FVector>(cp.Points));
            g.Adj[from].Add(new Edge { Entry = e, To = to, LenCm = len });                     // 正向永远可走
            if (!cp.OneWay) g.Adj[to].Add(new Edge { Entry = e, To = from, LenCm = len });     // 单向边不建反向
        }
        _graph = g;
        A11yLog.Info($"[规划] 网已建：{map} 站点 {g.NodePos.Count} 个、内置路线 {g.From.Count} 条");
        return g;
    }

    static int NodeFor(Graph g, FVector p)
    {
        for (int i = 0; i < g.NodePos.Count; i++)
            if (SameStation(g.NodePos[i], p)) return i;
        g.NodePos.Add(p);
        g.Adj.Add(new List<Edge>());
        return g.NodePos.Count - 1;
    }

    /// <summary>反向 Dijkstra（O(n²)，站点几百个，够用）：dist[v] = 从 v 顺着有向边走到任一目标站的
    /// 网内里程 ＋ 该目标站到目标坐标的直线距离；nextEntry[v] = 下一步走哪条路线（-1 = 到头了），
    /// nextNode[v] = 走完那一步到哪个节点。</summary>
    static void CostToTargets(Graph g, List<int> targets, FVector goal,
                              float[] dist, int[] nextEntry, int[] nextNode)
    {
        int n = g.NodePos.Count;
        var done = new bool[n];
        for (int i = 0; i < n; i++) { dist[i] = float.MaxValue; nextEntry[i] = -1; nextNode[i] = -1; }
        // 反向邻接：原边 u→v 在反向图里是 v→u
        var rev = new List<List<Edge>>(n);
        for (int i = 0; i < n; i++) rev.Add(new List<Edge>());
        for (int u = 0; u < n; u++)
            foreach (var e in g.Adj[u]) rev[e.To].Add(new Edge { Entry = e.Entry, To = u, LenCm = e.LenCm });
        // 多源起点：每个目标站的初始代价 = 站到目标坐标的直线距离（末段要自己走过去）
        foreach (var t in targets) dist[t] = DistanceCm(g.NodePos[t], goal);
        for (int iter = 0; iter < n; iter++)
        {
            int v = -1; float best = float.MaxValue;
            for (int i = 0; i < n; i++) if (!done[i] && dist[i] < best) { best = dist[i]; v = i; }
            if (v < 0) break;
            done[v] = true;
            foreach (var e in rev[v])
            {
                float nd = best + e.LenCm;
                if (nd < dist[e.To]) { dist[e.To] = nd; nextEntry[e.To] = e.Entry; nextNode[e.To] = v; }
            }
        }
    }

    // ── 折线拼接 ───────────────────────────────────────────────────────────

    /// <summary>把某条路线的一段接进折线。<paramref name="seg"/> &lt; 0 = 整条边；
    /// 否则从第 seg 段的 t 位置（接驳点）接到该方向的那一端。</summary>
    static void AppendRide(List<FVector> path, Graph g, int entry, int seg, float t, bool forward)
    {
        var pts = g.Points[entry];
        if (seg < 0)
        {
            if (forward) { for (int i = 1; i < pts.Count; i++) AddPoint(path, pts[i]); }
            else { for (int i = pts.Count - 2; i >= 0; i--) AddPoint(path, pts[i]); }
            return;
        }
        if (forward) { for (int i = seg + 1; i < pts.Count; i++) AddPoint(path, pts[i]); }
        else { for (int i = seg; i >= 0; i--) AddPoint(path, pts[i]); }
    }

    static void AddPoint(List<FVector> path, FVector p)
    {
        if (path.Count > 0 && DistanceCm(path[path.Count - 1], p) < DupPointCm
            && Math.Abs(path[path.Count - 1].Z - p.Z) < DupPointCm) return;
        path.Add(p);
    }

    // ── 小工具 ─────────────────────────────────────────────────────────────

    static bool SameStation(FVector a, FVector b)
        => DistanceCm(a, b) <= NodeMergeCm && Math.Abs(a.Z - b.Z) <= NodeMergeZCm;

    /// <summary>折线上离 pos 最近的点（三维选段，与 <c>RouteFollower.ProjectNearestPoint</c> 同口径，
    /// 多返回一个段内比例 t —— 接驳点可能落在两点中间，里程要按 t 插值算）。</summary>
    static bool ProjectOn(List<FVector> line, FVector pos, out FVector proj, out int segIdx, out float tOut, out float offCm)
    {
        proj = default; segIdx = -1; tOut = 0f; offCm = 0f;
        if (line == null || line.Count < 2) return false;
        float best = float.MaxValue;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            float ax = line[i + 1].X - line[i].X, ay = line[i + 1].Y - line[i].Y;
            float len2 = ax * ax + ay * ay;
            float t = 0f;
            if (len2 > 0.01f)
            {
                t = ((pos.X - line[i].X) * ax + (pos.Y - line[i].Y) * ay) / len2;
                if (t < 0f) t = 0f;
                else if (t > 1f) t = 1f;
            }
            float fx = line[i].X + ax * t, fy = line[i].Y + ay * t;
            float fz = line[i].Z + (line[i + 1].Z - line[i].Z) * t;
            float dx = pos.X - fx, dy = pos.Y - fy, dz = pos.Z - fz;
            float d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (d < best)
            {
                best = d;
                proj = new FVector(fx, fy, fz);
                segIdx = i;
                tOut = t;
            }
        }
        offCm = best == float.MaxValue ? 0f : best;
        return segIdx >= 0;
    }

    static float SegLen(List<FVector> line, int seg)
        => seg + 1 < line.Count ? DistanceCm(line[seg], line[seg + 1]) : 0f;

    static float PathLen(List<FVector> pts)
    {
        float total = 0f;
        for (int i = 1; i < pts.Count; i++) total += DistanceCm(pts[i - 1], pts[i]);
        return total;
    }

    static float DistanceCm(FVector a, FVector b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return (float)Math.Sqrt(dx * dx + dy * dy);
    }
}
