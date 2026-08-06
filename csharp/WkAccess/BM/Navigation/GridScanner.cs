using System.Collections.Generic;
using System.Text;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using UnrealEngine.Engine;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 阶段 1：网格扫图器（2026-08-06 判据定稿版）。
/// 主判据：GSPathFind 线段判定（AI 权威，含空气墙，能沿路绕行——射线直射对山林地形误报已实测否决）。
/// 安全半径 500m（实测 500m 内查询安全、988m 图外坐标崩溃）；空气墙盒（BGWBlockingVolume 枚举）双保险。
/// 算法：种子点（玩家位置 + 旧图边界节点）→ 8 方向 BFS 扩散（20m 步长）→ 节点+边网络。
/// 追加合并：加载旧图从边界继续扩散；空气墙清单随扫描自动枚举并落盘。
/// </summary>
internal static class GridScanner
{
    const float StepCm = 500f;               // 步长 5 米（2026-08-06 加密：20m→5m，折线贴合真实道路）
    const int GridCellCm = 500;              // 节点去重网格尺寸（与步长一致）
    const int MaxNodes = 150000;             // 节点上限保护（5m 网格节点量约 20m 的 16 倍，多轮合并）
    const int ProgressSpeakEvery = 2000;     // 每 2000 节点播报一次进度（5m 网格节点多，减少播报频率）
    const string ScanDataDir = "maps";       // mod 目录下 maps/ 子目录
    // 判据定案（2026-08-06 v2）：AI 优先（图内 X<-2000 用 GSPathFind IsLineThrough，权威含空气墙/地形/山洞）；
    // 图外（X>-2000）回退纯射线（三通道 + 垂直投射 + 空气墙盒）防 GSPathFind 图外崩溃。
    const double MaxSpreadDistM = 400;       // 扩散半径上限（射线无图边界限制，受场景流送范围约束）
    const float RayDistCm = 1200f;           // 射线判定距离 12m（图外兜底用）
    const float RayGroundCm = 1300f;
    const int MaxQueryLenCm = 6000;          // 查询线段长度上限（护栏，防异常坐标）

    static readonly object Lock = new();
    static volatile bool _running;
    static Thread? _thread;
    static bool _stopped;

    // 图数据
    static readonly List<FVector> _nodes = new();
    static readonly List<HashSet<int>> _edges = new();
    static readonly Dictionary<long, int> _gridToNode = new();
    static readonly Queue<int> _frontier = new();
    static readonly HashSet<int> _visited = new();
    static string _mapName = "";

    // 空气墙清单（BGWBlockingVolume 枚举：位置 + 半尺寸，双保险）
    static readonly List<(float x, float y, float sx, float sy)> _airWalls = new();

    // 查询投递（GSPathFind 必须在游戏线程执行）
    static readonly object QueryLock = new();
    static readonly ManualResetEventSlim QueryDone = new(false);

    /// <summary>全新重扫开关：F3 自动扫图置 true（5m 加密重扫，不追加旧 20m 图）；Ctrl+D8 单点扫保持追加。</summary>
    static bool _freshScan;

    /// <summary>开始/停止扫描（Ctrl+D8）。</summary>
    public static void ToggleScan()
    {
        lock (Lock)
        {
            if (_running)
            {
                _stopped = true;
                A11yLog.Warning("[GridScanner] 停止请求已发出，扫描将在当前节点收尾后保存");
                A11yTolk.Speak("正在停止扫描", true);
                return;
            }
            _stopped = false;
            _thread = new Thread(ScanLoop) { IsBackground = true, Name = "GridScan" };
            _thread.Start();
            A11yTolk.Speak("开始扫描，请站在原地等待", true);
        }
    }

    /// <summary>全自动扫图（F3）：传送 → 落地验证 → 扫描 → 下一个，全程挂机。</summary>
    public static void ToggleAutoScan()
    {
        lock (Lock)
        {
            if (_running)
            {
                _stopped = true;
                A11yTolk.Speak("正在停止自动扫描", true);
                return;
            }
            _running = true;
            _stopped = false;
            _freshScan = true;   // F3：全新重扫（5m 加密，不追加旧图）
            BackupExistingGrid(); // 全新重扫前备份旧图（20m 版），防覆盖丢失
            _thread = new Thread(AutoScanMain) { IsBackground = true, Name = "AutoScan" };
            _thread.Start();
            A11yTolk.Speak("自动扫描启动，正在获取土地庙坐标", true);
        }
    }

    /// <summary>断口弥合（F5）：跨分量近距断口（&lt;60m）射线直连检测，通的补边接通。</summary>
    public static void ToggleGapMerge()
    {
        lock (Lock)
        {
            if (_running)
            {
                _stopped = true;
                A11yTolk.Speak("正在停止弥合", true);
                return;
            }
            _running = true;
            _stopped = false;
            _thread = new Thread(GapMergeMain) { IsBackground = true, Name = "GapMerge" };
            _thread.Start();
            A11yTolk.Speak("断口弥合开始", true);
        }
    }

    static void GapMergeMain()
    {
        try
        {
            // 1) 从内存图取节点/边（最后扫描状态），必要时加载
            lock (Lock)
            {
                if (_nodes.Count == 0)
                {
                    FThreading.RunOnGameThread(() => { _mapName = GameState.CurrentMapName; });
                    if (string.IsNullOrEmpty(_mapName)) _mapName = "unknown";
                    LoadExisting();
                    if (_nodes.Count == 0)
                    {
                        A11yLog.Warning("[弥合] 图未加载");
                        lock (Lock) _running = false;
                        return;
                    }
                }
            }
            int n = _nodes.Count;
            A11yLog.Info($"[弥合] 节点 {n} 个");

            // 2) 连通分量（BFS）
            var comp = new int[n];
            for (int i = 0; i < n; i++) comp[i] = -1;
            var adj = _edges.Select(e => e.ToArray()).ToArray();
            int compId = 0;
            for (int i = 0; i < n; i++)
            {
                if (comp[i] >= 0) continue;
                var q = new Queue<int>();
                q.Enqueue(i); comp[i] = compId;
                while (q.Count > 0)
                {
                    int cur = q.Dequeue();
                    foreach (int nb in adj[cur])
                        if (comp[nb] < 0) { comp[nb] = compId; q.Enqueue(nb); }
                }
                compId++;
            }
            A11yLog.Info($"[弥合] 分量 {compId} 个（主图之外 {compId - 1} 个孤立区）");
            if (compId <= 1)
            {
                A11yTolk.Speak("图已全部连通，无需弥合", true);
                lock (Lock) _running = false;
                return;
            }

            // 3) 收集跨分量近距对（<60m，全部收集，最多 200 对）
            const double GapMaxCm = 6000;
            const double GapMaxSq = GapMaxCm * GapMaxCm;
            var pairs = new List<(int a, int b, float d)>();
            for (int i = 0; i < n && pairs.Count < 200 && !_stopped; i++)
            {
                var ni = _nodes[i];
                for (int j = i + 1; j < n; j++)
                {
                    if (comp[i] == comp[j]) continue;
                    float dx = ni.X - _nodes[j].X, dy = ni.Y - _nodes[j].Y;
                    double dsq = dx * dx + dy * dy;
                    if (dsq < GapMaxSq)
                        pairs.Add((i, j, (float)System.Math.Sqrt(dsq)));
                }
            }
            A11yLog.Info($"[弥合] 跨分量近距断口候选 {pairs.Count} 对");

            // 4) 游戏线程 GSPathFind 定点探测（AI 权威，含山洞/弯道可走性；两点均在已扫图内，连线崩的概率极小）
            int merged = 0;
            var mergedPairs = new List<(int, int)>();
            foreach (var (a, b, d) in pairs)
            {
                if (_stopped) break;
                var na = _nodes[a]; var nb = _nodes[b];
                // Z 差保险：两点高度差 > 5m 不接（防上坡/下坡/深坑假路）
                if (System.Math.Abs(na.Z - nb.Z) > 500f)
                {
                    A11yLog.Info($"[弥合] 跳过: 节点{a}(z={na.Z:F0}) 与 {b}(z={nb.Z:F0}) 高差 {System.Math.Abs(na.Z - nb.Z):F0}cm");
                    continue;
                }
                // 预防性坐标过滤：明显超黑风山图范围的坐标（黄风寨跨章节区 X>10000 且 Y<-20000）不探测
                if (na.X > 10000f && na.Y < -20000f || nb.X > 10000f && nb.Y < -20000f)
                {
                    A11yLog.Info($"[弥合] 跳过: 断口 ({na.X:F0},{na.Y:F0})↔({nb.X:F0},{nb.Y:F0}) 疑跨章节坐标");
                    continue;
                }
                A11yLog.Info($"[弥合] 探测断口: ({na.X:F0},{na.Y:F0})↔({nb.X:F0},{nb.Y:F0}) 距离={d / 100f:F0}m");
                bool ok = false;
                FThreading.RunOnGameThread(() =>
                {
                    // X>0 图外区（贴寻路图边界，GSPathFind 必崩）→ 射线判定；X<0 图内区 → AI 探测（含山洞）
                    if (na.X > -2000f || nb.X > -2000f)
                    {
                        double rad = System.Math.Atan2(nb.Y - na.Y, nb.X - na.X);
                        ok = PathGuidance.CanWalkDirection(na, rad, d + 200f, d + 300f);
                    }
                    else
                    {
                        ok = DoLineCheck((int)na.X, (int)na.Y, (int)nb.X, (int)nb.Y);
                    }
                });
                A11yLog.Info($"[弥合] 探测结果: {(ok ? "确认可走，接通" : "判堵，保持断开")}");
                if (ok)
                {
                    Link(a, b);
                    mergedPairs.Add((a, b));
                    merged++;
                }
                Thread.Sleep(15);
            }

            // 5) 保存
            lock (Lock)
            {
                Save();
            }
            A11yLog.Warning($"[弥合] 完成: 补边 {merged} 对");
            if (merged > 0)
                A11yTolk.Speak($"断口弥合完成，接通{merged}处", true);
            else
                A11yTolk.Speak("断口弥合完成，但未找到可直连的断口", true);
            lock (Lock) _running = false;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[弥合] 异常: {ex}");
            lock (Lock) _running = false;
        }
    }

    /// <summary>盲区诊断与水填补扫（F4）：检查土地庙连通性 → 对不可达目标补扫一轮。</summary>
    public static void ToggleBlindSpotRepair()
    {
        lock (Lock)
        {
            if (_running)
            {
                _stopped = true;
                A11yTolk.Speak("正在停止补扫", true);
                return;
            }
            _running = true;
            _stopped = false;
            _thread = new Thread(BlindSpotMain) { IsBackground = true, Name = "BlindRepair" };
            _thread.Start();
            A11yTolk.Speak("盲区诊断开始", true);
        }
    }

    /// <summary>主图锚点：最大连通分量中离指定点最近的节点（-1=图未加载）。</summary>
    static int AnchorNode(int n, float x, float y)
    {
        if (n == 0) return -1;
        var comp = new int[n];
        for (int i = 0; i < n; i++) comp[i] = -1;
        var adj = _edges.Select(e => e.ToArray()).ToArray();
        int compId = 0;
        var compCount = new Dictionary<int, int>();
        for (int i = 0; i < n; i++)
        {
            if (comp[i] >= 0) continue;
            var q = new Queue<int>();
            q.Enqueue(i); comp[i] = compId;
            int cnt = 0;
            while (q.Count > 0)
            {
                int cur = q.Dequeue(); cnt++;
                foreach (int nb in adj[cur])
                    if (comp[nb] < 0) { comp[nb] = compId; q.Enqueue(nb); }
            }
            compCount[compId] = cnt;
            compId++;
        }
        int biggest = -1, biggestSize = 0;
        foreach (var kv in compCount)
            if (kv.Value > biggestSize) { biggestSize = kv.Value; biggest = kv.Key; }
        if (biggest < 0) return -1;
        int best = -1;
        double bestD = double.MaxValue;
        for (int i = 0; i < n; i++)
        {
            if (comp[i] != biggest) continue;
            double dx = _nodes[i].X - x, dy = _nodes[i].Y - y;
            double d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>传送补扫（F6）：传送到最近不可达土地庙 → 补扫 → 传回原位。</summary>
    public static void ToggleTeleportRepair()
    {
        lock (Lock)
        {
            if (_running)
            {
                _stopped = true;
                A11yTolk.Speak("正在停止传送补扫", true);
                return;
            }
            _running = true;
            _stopped = false;
            _thread = new Thread(TeleportRepairMain) { IsBackground = true, Name = "TeleportRepair" };
            _thread.Start();
            A11yTolk.Speak("传送补扫开始", true);
        }
    }

    static void TeleportRepairMain()
    {
        try
        {
            // 1) 玩家原位 + 土地庙点列表
            FVector origin = default;
            bool hasOrigin = false;
            var pts = new List<(float x, float y, float z, string name)>();
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                origin = player.GetActorLocation();
                hasOrigin = true;
                _mapName = GameState.CurrentMapName;
                AreasData.TryLoad();
                foreach (var p in AreasData.GetNearby(origin.X, origin.Y, origin.Z, new[] { "start", "teleport" }, 5000))
                {
                    if (p.X > 10000f && p.Y < -20000f) continue;
                    pts.Add((p.X, p.Y, p.Z, p.Name));
                }
            });
            if (!hasOrigin || pts.Count == 0)
            {
                A11yLog.Warning("[传送补扫] 玩家/土地庙点无效");
                lock (Lock) _running = false;
                return;
            }
            if (string.IsNullOrEmpty(_mapName)) _mapName = "unknown";
            lock (Lock)
            {
                if (_nodes.Count == 0)
                {
                    FThreading.RunOnGameThread(() => { _mapName = GameState.CurrentMapName; });
                    if (string.IsNullOrEmpty(_mapName)) _mapName = "unknown";
                    LoadExisting();
                }
            }
            RouteSolver.Load(_mapName);

            // 2) 找第一个不可达目标
            (float x, float y, float z, string name)? target = null;
            foreach (var p in pts)
            {
                var r = RouteSolver.FindRoute(origin.X, origin.Y, origin.Z, p.x, p.y, p.z);
                if (!r.Found)
                {
                    target = p;
                    break;
                }
            }
            if (target == null)
            {
                A11yTolk.Speak("所有土地庙都已连通，无需补扫", true);
                lock (Lock) _running = false;
                return;
            }
            var t = target.Value;
            A11yLog.Warning($"[传送补扫] 目标={t.name} ({t.x:F0},{t.y:F0},{t.z:F0})");
            A11yTolk.Speak($"正在传送到{t.name}补扫", true);

            // 3) 锁血 + 传送
            NavigationProbe.StartHealthLock();
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player != null && !player.IsDestroyed)
                    player.SetActorLocation(new FVector(t.x, t.y, t.z), false, out var h, true);
            });
            Thread.Sleep(2500);

            // 4) 落地验证（垂直投射）
            bool grounded = false;
            for (int w = 0; w < 40 && !_stopped; w++)
            {
                Thread.Sleep(500);
                bool g = false;
                FThreading.RunOnGameThread(() =>
                {
                    var player = WkUtils.GetControlledPawn();
                    if (player == null || player.IsDestroyed) return;
                    var pos = player.GetActorLocation();
                    var world = WkUtils.GetWorld();
                    var line = b1.BGW_NativeFuncs.LineTraceSimpleNoIgnores;
                    if (world == null || line == null) return;
                    var top = new FVector(pos.X, pos.Y, pos.Z + 900f);
                    var bottom = new FVector(pos.X, pos.Y, pos.Z - 1800f);
                    var s = top; var e = bottom;
                    var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(2048);
                    try { g = line(world.Address, ref s, ref e, ETraceTypeQuery.TraceTypeQuery1, false, buf, false); }
                    finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                });
                if (g) { grounded = true; break; }
            }
            if (!grounded)
            {
                A11yLog.Warning($"[传送补扫] {t.name} 落地失败（悬空），跳过");
                A11yTolk.Speak($"{t.name}无法落地，跳过", true);
            }
            else
            {
                // 5) 补扫（纯射线，从当前位置=目标点扫）
                A11yLog.Info($"[传送补扫] 落地成功，开始补扫");
                bool ok = ScanOneRound();
                A11yLog.Warning($"[传送补扫] 补扫完成: 成功={ok}");
            }

            // 6) 传回原位 + 解锁血
            Thread.Sleep(1000);
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player != null && !player.IsDestroyed)
                    player.SetActorLocation(origin, false, out var h, true);
            });
            NavigationProbe.StopHealthLock();
            lock (Lock) _running = false;
            A11yTolk.Speak("传送补扫完成，已返回原位", true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[传送补扫] 异常: {ex}");
            lock (Lock) _running = false;
        }
    }

    static void BlindSpotMain()
    {
        try
        {
            // 1) 玩家位置 + 土地庙点列表
            float ax = 0, ay = 0, az = 0;
            var pts = new List<(float x, float y, string name)>();
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                var loc = player.GetActorLocation();
                ax = loc.X; ay = loc.Y; az = loc.Z;
                _mapName = GameState.CurrentMapName;
                AreasData.TryLoad();
                foreach (var p in AreasData.GetNearby(ax, ay, az, new[] { "start", "teleport" }, 5000))
                {
                    // 剔除跨章节混入坐标（黄风寨区 X>10000 且 Y<-20000，非黑风山土地庙）
                    if (p.X > 10000f && p.Y < -20000f) continue;
                    pts.Add((p.X, p.Y, p.Name));
                }
            });
            if (pts.Count == 0)
            {
                A11yLog.Warning("[盲区] 无土地庙点");
                lock (Lock) _running = false;
                return;
            }
            if (string.IsNullOrEmpty(_mapName)) _mapName = "unknown";
            // 确保 GridScanner 图已加载（重载 mod 后内存为空）
            lock (Lock)
            {
                if (_nodes.Count == 0)
                {
                    FThreading.RunOnGameThread(() => { _mapName = GameState.CurrentMapName; });
                    if (string.IsNullOrEmpty(_mapName)) _mapName = "unknown";
                    LoadExisting();
                }
            }
            RouteSolver.Load(_mapName);

            // 2) 主图锚点：最大连通分量中离玩家最近的节点（防玩家站在孤立区导致误诊）
            int n = _nodes.Count;
            var anchor = AnchorNode(n, ax, ay);
            if (anchor >= 0)
            {
                float ox = ax, oy = ay;
                ax = _nodes[anchor].X;
                ay = _nodes[anchor].Y;
                A11yLog.Warning($"[盲区] 锚点=主图节点({ax:F0},{ay:F0})（玩家实际在 ({ox:F0},{oy:F0})，可能位于孤立区）");
            }
            else
            {
                A11yLog.Warning("[盲区] 图未加载，无法诊断");
                lock (Lock) _running = false;
                return;
            }

            // 2) 连通性诊断（玩家 → 各土地庙）
            var disconnected = new List<(float x, float y, string name)>();
            foreach (var p in pts)
            {
                var r = RouteSolver.FindRoute(ax, ay, az, p.x, p.y, 0);
                if (!r.Found) disconnected.Add(p);
            }
            A11yLog.Warning($"[盲区] 土地庙 {pts.Count} 个，玩家不可达 {disconnected.Count} 个");
            A11yTolk.Speak($"盲区诊断：{pts.Count}个土地庙中，{disconnected.Count}个不可达", true);

            // 3) 水填补扫：对不可达目标（按距离近→远）逐轮补扫（从主图锚点执行）
            int repaired = 0;
            FVector playerOrigin = default;
            bool hasOrigin = false;
            for (int round = 0; round < 3 && disconnected.Count > 0 && !_stopped; round++)
            {
                var target = disconnected[0];   // GetNearby 已按距离排序
                A11yTolk.Speak($"正在水填补扫：{target.name}", true);
                // 传送玩家到主图锚点（补扫以锚点为种子；扫完传回）
                FThreading.RunOnGameThread(() =>
                {
                    var p = WkUtils.GetControlledPawn();
                    if (p != null && !p.IsDestroyed)
                    {
                        if (!hasOrigin) { playerOrigin = p.GetActorLocation(); hasOrigin = true; }
                        p.SetActorLocation(new FVector(ax, ay, az), false, out var h, true);
                    }
                });
                Thread.Sleep(2500);
                if (!ScanOneRound()) break;
                RouteSolver.Load(_mapName);
                var r2 = RouteSolver.FindRoute(ax, ay, az, target.x, target.y, 0);
                if (r2.Found)
                {
                    repaired++;
                    disconnected.RemoveAt(0);
                    A11yLog.Warning($"[盲区] {target.name} 已连通（补扫第{round + 1}轮）");
                }
                else
                {
                    A11yLog.Warning($"[盲区] {target.name} 补扫后仍不可达（盲区更大，需靠近后补扫）");
                    break;
                }
            }
            // 传回玩家原位
            if (hasOrigin)
            {
                FThreading.RunOnGameThread(() =>
                {
                    var p = WkUtils.GetControlledPawn();
                    if (p != null && !p.IsDestroyed)
                        p.SetActorLocation(playerOrigin, false, out var h, true);
                });
            }

            lock (Lock) _running = false;
            if (disconnected.Count == 0)
                A11yTolk.Speak("全部土地庙已连通", true);
            else
                A11yTolk.Speak($"补扫完成，修复{repaired}个，仍有{disconnected.Count}个不可达", true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[盲区] 异常: {ex}");
            lock (Lock) _running = false;
        }
    }

    static void AutoScanMain()
    {
        try
        {
            // 1) 目标列表：当前地图区域 start/teleport（全部 13 个；X>0 点可能在图外 → 射线模式，不崩）
            var targets = new List<FVector>();
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                var loc = player.GetActorLocation();
                _mapName = GameState.CurrentMapName;
                AreasData.TryLoad();
                var pts = AreasData.GetNearby(loc.X, loc.Y, loc.Z, new[] { "start", "teleport" }, 5000);
                foreach (var p in pts)
                {
                    targets.Add(new FVector(p.X, p.Y, p.Z));
                }
            });
            if (targets.Count == 0)
            {
                A11yLog.Warning("[AutoScan] 无目标点（区域未识别？）");
                lock (Lock) _running = false;
                return;
            }
            A11yLog.Warning($"[AutoScan] 目标点 {targets.Count} 个，开始自动扫图");

            NavigationProbe.StartHealthLock();
            int ok = 0, fail = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                if (_stopped) break;
                var t = targets[i];
                A11yLog.Warning($"[AutoScan] 第{i + 1}/{targets.Count} 目标=({t.X:F0},{t.Y:F0},{t.Z:F0}) 模式=射线");
                A11yTolk.Speak($"正在扫描第{i + 1}个土地庙，共{targets.Count}个", true);

                // 2) 传送
                FThreading.RunOnGameThread(() =>
                {
                    var p = WkUtils.GetControlledPawn();
                    if (p != null && !p.IsDestroyed)
                        p.SetActorLocation(t, false, out var h, true);
                });

                // 3) 等场景加载 + 垂直投射落地验证（最多 20 秒）
                bool grounded = false;
                for (int w = 0; w < 40 && !_stopped; w++)
                {
                    Thread.Sleep(500);
                    bool g = false;
                    FThreading.RunOnGameThread(() =>
                    {
                        var p = WkUtils.GetControlledPawn();
                        if (p == null || p.IsDestroyed) return;
                        var pos = p.GetActorLocation();
                        var world = WkUtils.GetWorld();
                        var line = b1.BGW_NativeFuncs.LineTraceSimpleNoIgnores;
                        if (world == null || line == null) return;
                        var top = new FVector(pos.X, pos.Y, pos.Z + 900f);
                        var bottom = new FVector(pos.X, pos.Y, pos.Z - 1800f);
                        var s = top; var e = bottom;
                        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(2048);
                        try { g = line(world.Address, ref s, ref e, ETraceTypeQuery.TraceTypeQuery1, false, buf, false); }
                        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                    });
                    if (g)
                    {
                        FThreading.RunOnGameThread(() =>
                        {
                            var p = WkUtils.GetControlledPawn();
                            if (p != null && !p.IsDestroyed)
                            {
                                var pos = p.GetActorLocation();
                                A11yLog.Info($"[AutoScan] 落点=({pos.X:F0},{pos.Y:F0},{pos.Z:F0})");
                            }
                        });
                        grounded = true;
                        break;
                    }
                }
                if (!grounded)
                {
                    A11yLog.Warning($"[AutoScan] 点{i + 1} ({t.X:F0},{t.Y:F0}) 落地失败，跳过");
                    fail++;
                    continue;
                }

                // 4) 单点扫描（种子=玩家位置 → BFS → 保存）
                bool done = ScanOneRound();
                if (done) ok++; else fail++;
                A11yLog.Info($"[AutoScan] 第{i + 1}/{targets.Count} 完成: 成功={done}");
            }

            NavigationProbe.StopHealthLock();
            lock (Lock) _running = false;
            A11yLog.Warning($"[AutoScan] 全部结束: 成功={ok} 失败={fail} {( _stopped ? "(手动停止)" : "")}");
            A11yTolk.Speak($"自动扫描完成，成功{ok}个，失败{fail}个", true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[AutoScan] 异常: {ex}");
            lock (Lock) _running = false;
        }
    }

    static void ScanLoop()
    {
        try
        {
            // 延迟启动：刚进游戏/重载 mod 时游戏线程忙于流送加载
            Thread.Sleep(3000);
            ScanOneRound();
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[GridScanner] 扫描异常: {ex}");
        }
        finally
        {
            lock (Lock) _running = false;
        }
    }

    /// <summary>单轮扫描：取玩家位置为种子 → 枚举空气墙 → 旧图合并 → BFS → 保存。</summary>
    static bool ScanOneRound()
    {
        try
        {
            // 1) 游戏线程取种子 + 枚举空气墙
            var seeds = new List<FVector>();
            float px = 0, py = 0, pz = 0;
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player != null && !player.IsDestroyed)
                {
                    var loc = player.GetActorLocation();
                    px = loc.X; py = loc.Y; pz = loc.Z;
                    seeds.Add(loc);
                }
                _mapName = GameState.CurrentMapName;
                EnumerateAirWalls();
            });
            if (seeds.Count == 0)
            {
                A11yLog.Error("[GridScanner] 无种子点，中止");
                return false;
            }
            if (string.IsNullOrEmpty(_mapName)) _mapName = "unknown";

            lock (Lock)
            {
                _nodes.Clear();
                _edges.Clear();
                _gridToNode.Clear();
                _frontier.Clear();
                _visited.Clear();
                if (_freshScan)
                {
                    // 全新重扫：不加载旧图（5m 加密模式），从种子点全新扩散
                    _freshScan = false;   // 只第一轮全新，后续轮次（多土地庙）继续在当前图上合并
                    A11yLog.Warning("[GridScanner] 全新重扫模式（不追加旧图）");
                }
                else
                {
                    LoadExisting();             // 追加模式：加载旧图，从玩家位置继续扩散
                    // 旧图边界节点（度<8=有未探索方向）重新入队，新判据从边缘继续扩展
                    int boundarySeeds = 0;
                    for (int i = 0; i < _edges.Count; i++)
                    {
                        if (_edges[i].Count < 8)
                        {
                            _frontier.Enqueue(i);
                            boundarySeeds++;
                        }
                    }
                    if (boundarySeeds > 0)
                        A11yLog.Info($"[GridScanner] 旧图边界节点 {boundarySeeds} 个重新入队");
                }
                foreach (var s in seeds) AddSeed(s);
            }
            A11yLog.Warning($"[GridScanner] 开始：地图={_mapName} 种子={seeds.Count} 空气墙={_airWalls.Count} 已有节点={_nodes.Count}");

            while (!_stopped)
            {
                int cur;
                lock (Lock)
                {
                    if (_frontier.Count == 0) break;
                    cur = _frontier.Dequeue();
                    if (_visited.Contains(cur)) continue;
                    _visited.Add(cur);
                }

                FVector pos = _nodes[cur];
                // 扩散半径护栏（射线无图边界崩溃风险，400m 内流送场景有碰撞数据）
                float ddx = pos.X - px, ddy = pos.Y - py;
                if (ddx * ddx + ddy * ddy > MaxSpreadDistM * MaxSpreadDistM * 10000f)
                    continue;

                bool[] okDirs = QueryNodeDirs(pos);   // 8 方向一次投递（游戏线程）
                Thread.Sleep(5);                      // 节流：降低对游戏线程的冲击（5m 网格量大，5ms 平衡速度）

                for (int d = 0; d < 8; d++)
                {
                    if (_stopped) break;
                    if (!okDirs[d]) continue;
                    var off = DirOffset(d);
                    float nx = pos.X + off.X, ny = pos.Y + off.Y;
                    long key = GridKey(nx, ny);
                    lock (Lock)
                    {
                        if (_gridToNode.TryGetValue(key, out int nid))
                        {
                            Link(cur, nid);   // 已存在节点：仅补边
                            continue;
                        }
                        if (_nodes.Count >= MaxNodes)
                        {
                            A11yLog.Warning("[GridScanner] 节点数达上限，停止扩散");
                            _stopped = true;
                            break;
                        }
                        int nid2 = _nodes.Count;
                        _nodes.Add(new FVector(nx, ny, pos.Z));
                        _edges.Add(new HashSet<int>());
                        _gridToNode[key] = nid2;
                        _frontier.Enqueue(nid2);
                        Link(cur, nid2);
                    }
                }

                lock (Lock)
                {
                    if (_visited.Count > 0 && _visited.Count % ProgressSpeakEvery == 0)
                    {
                        A11yLog.Info($"[GridScanner] 进度: 已访问 {_visited.Count} 节点, 队列 {_frontier.Count}, 总节点 {_nodes.Count}");
                        A11yTolk.Speak($"扫描进度，已覆盖{_visited.Count}个格点", true);
                    }
                }
            }

            lock (Lock)
            {
                Save();
            }
            A11yLog.Warning($"[GridScanner] 完成: 节点={_nodes.Count} 边={(int)_edges.Sum(e => e.Count) / 2} 访问={_visited.Count} 队列={_frontier.Count}（{( _stopped ? "手动停止" : "队列清空")}）");
            A11yTolk.Speak($"扫描完成，共{_nodes.Count}个格点", true);
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[GridScanner] 异常: {ex}");
            return false;
        }
    }

    static void AddSeed(FVector s)
    {
        long key = GridKey(s.X, s.Y);
        if (_gridToNode.ContainsKey(key)) return;
        int id = _nodes.Count;
        _nodes.Add(s);
        _edges.Add(new HashSet<int>());
        _gridToNode[key] = id;
        _frontier.Enqueue(id);
    }

    static void Link(int a, int b)
    {
        _edges[a].Add(b);
        _edges[b].Add(a);
    }

    static long GridKey(float x, float y) =>
        ((long)((long)System.Math.Floor(x / GridCellCm) + 0x100000) << 24) ^
        ((long)System.Math.Floor(y / GridCellCm) + 0x100000) & 0xFFFFFF;

    /// <summary>8 方向偏移（对角方向保持 20m 长度）。</summary>
    static FVector DirOffset(int d)
    {
        double a = d * System.Math.PI / 4.0;
        return new FVector((float)(System.Math.Cos(a) * StepCm), (float)(System.Math.Sin(a) * StepCm), 0);
    }

    /// <summary>
    /// 节点 8 方向判定：一次投递游戏线程执行全部方向。
    /// 判据（2026-08-06 v2 升级）：
    ///   ① 空气墙盒（终点在盒内→堵，双保险，图内外都用）
    ///   ② AI 优先（图内 X&lt;-2000）：GSPathFind_IsLineThroughForCS——游戏 AI 寻路图权威判定，
    ///      含空气墙/地形/山洞可走性（08-05 实测空气墙判堵 1/1、能走判通 4/4、5m~500m 全距离有效）。
    ///      效果：穿山/穿空气墙的 20m 直线边被 AI 判堵 → 网格自动绕行 → 路线贴合真实道路。
    ///   ③ 图外（X&gt;-2000 或 GSPathFind 不可用）：回退纯射线（三通道 + 垂直投射）防崩溃。
    /// </summary>
    static bool[] QueryNodeDirs(FVector pos)
    {
        var result = new bool[8];
        lock (QueryLock)
        {
            QueryDone.Reset();
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    for (int d = 0; d < 8; d++)
                    {
                        var off = DirOffset(d);
                        float tx = pos.X + off.X, ty = pos.Y + off.Y;
                        // 1) 空气墙盒判定：终点 XY 在空气墙盒内 → 堵（双保险，图内外都用）
                        bool inWall = false;
                        foreach (var w in _airWalls)
                        {
                            if (System.Math.Abs(tx - w.x) <= w.sx && System.Math.Abs(ty - w.y) <= w.sy)
                            {
                                inWall = true;
                                break;
                            }
                        }
                        if (inWall)
                        {
                            result[d] = false;
                            continue;
                        }
                        // 2) AI 优先（图内：起终点均 X<-2000，GSPathFind 实测安全区）
                        bool inMap = pos.X < -2000f && tx < -2000f;
                        if (inMap)
                        {
                            bool? ai = AiLineFree((int)pos.X, (int)pos.Y, (int)tx, (int)ty);
                            if (ai.HasValue)
                            {
                                result[d] = ai.Value;
                                continue;
                            }
                        }
                        // 3) 图外 / AI 不可用：纯射线判据（三通道 + 垂直投射）
                        double rad = System.Math.Atan2(off.Y, off.X);
                        result[d] = PathGuidance.CanWalkDirection(pos, rad, RayDistCm, RayGroundCm);
                    }
                    QueryDone.Set();
                });
            }
            catch
            {
                return result;
            }
            QueryDone.Wait(5000);
        }
        return result;
    }

    /// <summary>
    /// GSPathFind AI 线段判定（图内专用）：true=通畅，false=被挡，null=API 不可用。
    /// 含空气墙/地形/山洞可走性（游戏 AI 权威判据）；200m 护栏防异常坐标（图外会崩，调用方保证坐标在图内）。
    /// </summary>
    static bool? AiLineFree(int sx, int sy, int ex, int ey)
    {
        int dx = ex - sx, dy = ey - sy;
        if (dx * dx + dy * dy > 20000 * 20000) return false;
        var f = b1.BGW_NativeFuncs.GSPathFind_IsLineThroughForCS;
        if (f == null) return null;
        try
        {
            var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4096);
            try
            {
                return f(sx, sy, ex, ey, (char)2, (char)0, buf) == 0;
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    /// <summary>GSPathFind 线段判定（断口探测专用；AI 权威含山洞可走性；200m 护栏防异常坐标）。</summary>
    static bool DoLineCheck(int sx, int sy, int ex, int ey)
    {
        int dx = ex - sx, dy = ey - sy;
        if (dx * dx + dy * dy > 20000 * 20000) return false;
        var f = b1.BGW_NativeFuncs.GSPathFind_IsLineThroughForCS;
        if (f == null) return true;
        try
        {
            var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4096);
            try
            {
                return f(sx, sy, ex, ey, (char)2, (char)0, buf) == 0;
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
        }
        catch { return true; }
    }

    /// <summary>枚举当前关卡空气墙（BGWBlockingVolume，游戏线程内执行）。清单随扫描落盘。</summary>
    static void EnumerateAirWalls()
    {
        _airWalls.Clear();
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return;
            UClass cls = null;
            try { cls = b1.BGUFunctionLibraryManaged.FindOrLoadClass("/Script/UnrealExtent.BGWBlockingVolume"); } catch { }
            if (cls == null) return;
            var actors = UGameplayStatics.GetAllActorsOfClass(world, cls);
            if (actors == null) return;
            foreach (var a in actors)
            {
                if (a == null || a.IsDestroyed) continue;
                var loc = a.GetActorLocation();
                a.GetActorBounds(false, out var origin, out var extent);
                // 只保留"水平方向有明显尺寸"且"覆盖玩家高度附近"的空气墙（竖向墙：sx/sy 大，sz 高）
                _airWalls.Add((loc.X, loc.Y, System.Math.Max(extent.X, 50f), System.Math.Max(extent.Y, 50f)));
            }
            A11yLog.Warning($"[GridScanner] 空气墙枚举: {_airWalls.Count} 个");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[GridScanner] 空气墙枚举失败: {ex.Message}");
        }
    }

    // ── 落盘（节点+边+断点） ──

    static string GetSavePath()
    {
        var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
        var dir = Path.Combine(modDir, ScanDataDir);
        Directory.CreateDirectory(dir);
        // 1) 地图名已知且文件存在 → 精确路径
        if (!string.IsNullOrEmpty(_mapName))
        {
            var safeName = _mapName.Replace("/", "_").Replace("\\", "_").Replace(":", "_");
            var p = Path.Combine(dir, $"{safeName}-grid.json");
            if (File.Exists(p)) return p;
        }
        // 2) 探测目录最新路网文件（地图名未捕获/跨会话时兜底）
        var files = Directory.GetFiles(dir, "*-grid.json");
        if (files.Length > 0)
            return files.OrderByDescending(File.GetLastWriteTime).First();
        // 3) 全新：用当前地图名（或占位）
        var name = string.IsNullOrEmpty(_mapName) ? "unknown" : _mapName;
        var safe = name.Replace("/", "_").Replace("\\", "_").Replace(":", "_");
        return Path.Combine(dir, $"{safe}-grid.json");
    }

    /// <summary>全新重扫前备份旧图（-grid.json → -grid20-backup.json），防 5m 重扫覆盖丢失 20m 版。</summary>
    static void BackupExistingGrid()
    {
        try
        {
            var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
            var dir = Path.Combine(modDir, ScanDataDir);
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir, "*-grid.json"))
            {
                if (f.EndsWith("-grid20-backup.json", StringComparison.OrdinalIgnoreCase)) continue;
                var bak = f.Replace("-grid.json", "-grid20-backup.json");
                if (!File.Exists(bak))
                {
                    File.Copy(f, bak);
                    A11yLog.Warning($"[GridScanner] 旧图已备份: {Path.GetFileName(bak)}");
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[GridScanner] 旧图备份失败: {ex.Message}");
        }
    }

    /// <summary>追加模式：加载已有路网（节点+边），网格去重后从玩家位置继续扩散。</summary>
    static void LoadExisting()
    {
        try
        {
            var path = GetSavePath();
            if (!File.Exists(path))
            {
                A11yLog.Info("[GridScanner] 无旧图，全新扫描");
                return;
            }
            var text = File.ReadAllText(path, Encoding.UTF8);
            var nodeMatches = System.Text.RegularExpressions.Regex.Matches(text, "\"x\":(-?\\d+),\"y\":(-?\\d+),\"z\":(-?\\d+)");
            var edgeMatches = System.Text.RegularExpressions.Regex.Matches(text, "\\[(-?\\d+),(-?\\d+)\\]");
            foreach (System.Text.RegularExpressions.Match m in nodeMatches)
            {
                var n = new FVector(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
                int id = _nodes.Count;
                _nodes.Add(n);
                _edges.Add(new HashSet<int>());
                _gridToNode[GridKey(n.X, n.Y)] = id;
            }
            foreach (System.Text.RegularExpressions.Match m in edgeMatches)
            {
                int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
                if (a >= 0 && a < _nodes.Count && b >= 0 && b < _nodes.Count)
                {
                    _edges[a].Add(b);
                    _edges[b].Add(a);
                }
            }
            A11yLog.Info($"[GridScanner] 已加载旧图: 节点={_nodes.Count} 边={edgeMatches.Count}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[GridScanner] 旧图加载失败（重新扫描）: {ex.Message}");
        }
    }

    static void Save()
    {
        try
        {
            var path = GetSavePath();

            var sb = new StringBuilder();
            sb.AppendLine($"{{");
            sb.AppendLine($"  \"map\": \"{_mapName}\",");
            sb.AppendLine($"  \"stepCm\": {(int)StepCm},");
            sb.AppendLine($"  \"nodeCount\": {_nodes.Count},");
            sb.AppendLine($"  \"nodes\": [");
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                sb.Append($"    {{\"x\":{(int)n.X},\"y\":{(int)n.Y},\"z\":{(int)n.Z}}}");
                sb.AppendLine(i < _nodes.Count - 1 ? "," : "");
            }
            sb.AppendLine($"  ],");
            sb.AppendLine($"  \"edges\": [");
            var edgeList = new List<(int, int)>();
            for (int i = 0; i < _edges.Count; i++)
                foreach (int j in _edges[i])
                    if (i < j) edgeList.Add((i, j));
            for (int k = 0; k < edgeList.Count; k++)
            {
                sb.Append($"    [{edgeList[k].Item1},{edgeList[k].Item2}]");
                sb.AppendLine(k < edgeList.Count - 1 ? "," : "");
            }
            sb.AppendLine($"  ],");
            sb.AppendLine($"  \"frontier\": [{string.Join(",", _frontier)}],");
            sb.AppendLine($"  \"visitedCount\": {_visited.Count}");
            sb.AppendLine($"}}");

            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            A11yLog.Warning($"[GridScanner] 已保存: {path} ({new FileInfo(path).Length / 1024}KB)");

            // 空气墙清单随扫描保存
            if (_airWalls.Count > 0)
            {
                var awSb = new StringBuilder();
                awSb.AppendLine("{");
                awSb.AppendLine($"  \"map\": \"{_mapName}\",");
                awSb.AppendLine($"  \"count\": {_airWalls.Count},");
                awSb.AppendLine("  \"walls\": [");
                for (int i = 0; i < _airWalls.Count; i++)
                {
                    var w = _airWalls[i];
                    awSb.Append($"    {{\"x\":{(int)w.x},\"y\":{(int)w.y},\"sx\":{(int)w.sx},\"sy\":{(int)w.sy}}}");
                    awSb.AppendLine(i < _airWalls.Count - 1 ? "," : "");
                }
                awSb.AppendLine("  ]");
                awSb.AppendLine("}");
                var safeName2 = Path.GetFileNameWithoutExtension(path).Replace("-grid", "");
                var awPath = Path.Combine(Path.GetDirectoryName(path) ?? ".", $"{safeName2}-airwalls.json");
                File.WriteAllText(awPath, awSb.ToString(), Encoding.UTF8);
                A11yLog.Warning($"[GridScanner] 空气墙清单已保存: {awPath} ({_airWalls.Count} 个)");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[GridScanner] 保存失败: {ex.Message}");
        }
    }
}
