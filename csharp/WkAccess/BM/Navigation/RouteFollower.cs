using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 阶段 3：路线跟随播报（F7）。
/// 流程：玩家位置 → 最近目标（Boss/头目/终点/任务点）A* 寻路 → 实时跟随：
///   起步播报目标名+全长+方向；弯道提前 15m 播报左转/右转；每 50m 播报剩余距离；
///   偏离路线 >40m 自动重规划；到达 <8m 播报完成。
/// 轮询 600ms，投影 = 路线最近节点。
/// </summary>
internal static class RouteFollower
{
    static readonly object Lock = new();
    static volatile bool _running;
    static Thread? _thread;
    static bool _stop;

    static RouteSolver.RouteResult _route = new();
    static string _targetName = "";
    static float _totalCm;
    static int _lastAnnouncedTurn = -1;
    static float _lastProgressM = 9999;
    static bool _started;
    static float _goalX, _goalY, _goalZ;
    static int _offRouteCount;              // 连续偏离次数（防重规划死循环）

    const float TurnAheadCm = 1500f;    // 弯道提前 15m 播报
    const float OffRouteCm = 4000f;     // 偏离 40m 重规划
    const float ArriveCm = 800f;        // 到达 8m
    const int ProgressStepM = 50;       // 每 50m 播报进度

    public static void ToggleFollow()
    {
        lock (Lock)
        {
            if (_running)
            {
                _stop = true;
                A11yTolk.Speak("停止路线跟随", true);
                return;
            }
            _running = true;
            _stop = false;
            _offRouteCount = 0;
            _thread = new Thread(FollowMain) { IsBackground = true, Name = "RouteFollow" };
            _thread.Start();
        }
    }

    /// <summary>停止路线跟随（mod 卸载/重载时调用，防止线程残留继续播报）。</summary>
    public static void Stop()
    {
        lock (Lock)
        {
            _stop = true;
            _running = false;
            _thread = null;
        }
    }

    static void FollowMain()
    {
        try
        {
            // 1) 计算路线：玩家 → 最近 Boss/头目/终点/任务点
            FVector origin = default;
            bool hasOrigin = false;
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                origin = player.GetActorLocation();
                hasOrigin = true;
                var map = GameState.CurrentMapName;
                RouteSolver.Load(map);
                AreasData.TryLoad();
                var targets = AreasData.GetNearby(origin.X, origin.Y, origin.Z,
                    new[] { "boss", "toumu", "end", "renwu" }, 5000);
                if (targets.Count == 0)
                {
                    A11yLog.Warning("[路线跟随] 5km 内无目标");
                    return;
                }
                var t0 = targets[0];
                _goalX = t0.X; _goalY = t0.Y; _goalZ = t0.Z;
                _targetName = t0.Name;
            });
            if (!hasOrigin || string.IsNullOrEmpty(_targetName))
            {
                A11yTolk.Speak("未找到目标", true);
                lock (Lock) _running = false;
                return;
            }

            var r = RouteSolver.FindRoute(origin.X, origin.Y, origin.Z, _goalX, _goalY, _goalZ);
            if (!r.Found)
            {
                A11yTolk.Speak($"到{_targetName}没有可走路径", true);
                lock (Lock) _running = false;
                return;
            }
            _route = r;
            _totalCm = r.TotalCm;
            _lastAnnouncedTurn = -1;
            _lastProgressM = 9999;
            _started = false;
            A11yLog.Warning($"[路线跟随] 目标={_targetName} 全长={_totalCm / 100f:F0}m 节点={r.NodeIds.Count}");

            // 2) 跟随循环
            while (!_stop)
            {
                FVector pos = default;
                double yaw = 0;
                FThreading.RunOnGameThread(() =>
                {
                    var player = WkUtils.GetControlledPawn();
                    if (player != null && !player.IsDestroyed)
                    {
                        pos = player.GetActorLocation();
                        yaw = PathGuidance.GetPlayerYaw();
                    }
                });

                int near = NearestNode(pos);
                float walked = _route.CumulativeCm[near];
                float remaining = _totalCm - walked;

                // 到达判断
                if (remaining < ArriveCm || DistanceCm(pos, NodePos(_route.NodeIds[_route.NodeIds.Count - 1])) < ArriveCm)
                {
                    A11yTolk.Speak($"已到达{_targetName}", true);
                    A11yLog.Warning("[路线跟随] 已到达");
                    break;
                }

                // 偏离判断
                if (DistanceCm(pos, NodePos(near)) > OffRouteCm)
                {
                    // 防死循环：连续多次重规划后玩家仍离路网最近节点 >40m（路网空洞区/未覆盖区），
                    // 重规划无意义，停止跟随并播报原因（否则每 2 秒一次"已偏离"无限刷屏）。
                    _offRouteCount++;
                    if (_offRouteCount >= 3)
                    {
                        A11yTolk.Speak("当前位置离路线太远，无法导航，请返回道路上再试", true);
                        A11yLog.Warning("[路线跟随] 连续偏离 3 次，停止跟随（玩家在路网空洞区）");
                        break;
                    }
                    A11yTolk.Speak("已偏离路线，正在重新规划", true);
                    var r2 = RouteSolver.FindRoute(pos.X, pos.Y, pos.Z, _goalX, _goalY, _goalZ);
                    if (r2.Found)
                    {
                        _route = r2;
                        _totalCm = r2.TotalCm;
                        _lastAnnouncedTurn = -1;
                        _lastProgressM = 9999;
                        _started = false;
                        A11yLog.Warning("[路线跟随] 已重算路线");
                    }
                    Thread.Sleep(2000);
                    continue;
                }
                _offRouteCount = 0;

                // 起步播报
                if (!_started)
                {
                    _started = true;
                    int seg = near < _route.NodeIds.Count - 1 ? near : Math.Max(near - 1, 0);
                    string word = SegWord(seg, yaw);
                    A11yTolk.Speak($"前往{_targetName}，全长{_totalCm / 100f:F0}米，{word}直行", true);
                }

                AnnounceTurn(near, walked, remaining);
                AnnounceProgress(remaining, yaw, near);

                Thread.Sleep(600);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线跟随] 异常: {ex}");
        }
        finally
        {
            lock (Lock) _running = false;
        }
    }

    /// <summary>弯道播报：从当前位置向后找第一个方向变化 &gt;30° 的弯道，接近 15m 时播报一次。</summary>
    static void AnnounceTurn(int near, float walked, float remaining)
    {
        var ids = _route.NodeIds;
        for (int i = Math.Max(near, 1); i < ids.Count - 1; i++)
        {
            double d0 = SegAngle(i - 1);
            double d1 = SegAngle(i);
            double delta = NormalizeDeg(d1 - d0);
            if (Math.Abs(delta) > 30.0)
            {
                float turnDist = _route.CumulativeCm[i] - walked;
                if (turnDist > 0 && turnDist < TurnAheadCm && _lastAnnouncedTurn != i)
                {
                    _lastAnnouncedTurn = i;
                    string dir = delta > 0 ? "左转" : "右转";
                    A11yTolk.Speak($"前方{turnDist / 100f:F0}米{dir}", true);
                    A11yLog.Info($"[路线跟随] 弯道: 节点{i} {dir} 距离={turnDist / 100f:F0}m");
                }
                return;   // 只关注第一个弯道
            }
        }
    }

    /// <summary>进度播报：每 50m 报剩余距离 + 当前方向。</summary>
    static void AnnounceProgress(float remaining, double yaw, int near)
    {
        int bucket = (int)(remaining / (ProgressStepM * 100f)) * ProgressStepM;
        if (bucket < _lastProgressM - ProgressStepM + 1 && bucket > 0)
        {
            _lastProgressM = bucket;
            string word = SegWord(near, yaw);
            A11yTolk.Speak($"剩余{bucket}米，{word}", true);
            A11yLog.Info($"[路线跟随] 进度: 剩余{bucket}m");
        }
    }

    /// <summary>当前段方向词（相对玩家朝向）。</summary>
    static string SegWord(int seg, double yaw)
    {
        double ang = SegAngle(seg);
        double rel = NormalizeDeg(ang - yaw);
        return EnvironmentScanner.AzimuthToWord(rel);
    }

    static double SegAngle(int seg)
    {
        var ids = _route.NodeIds;
        if (seg < 0) seg = 0;
        if (seg >= ids.Count - 1) seg = ids.Count - 2;
        if (seg < 0) return 0;
        var a = NodePos(ids[seg]);
        var b = NodePos(ids[seg + 1]);
        return Math.Atan2(b.Y - a.Y, b.X - a.X) * 180.0 / Math.PI;
    }

    static double NormalizeDeg(double d)
    {
        while (d > 180) d -= 360;
        while (d < -180) d += 360;
        return d;
    }

    static int NearestNode(FVector pos)
    {
        var ids = _route.NodeIds;
        int best = 0;
        double bestD = double.MaxValue;
        for (int i = 0; i < ids.Count; i++)
        {
            var n = NodePos(ids[i]);
            double dx = n.X - pos.X, dy = n.Y - pos.Y;
            double d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    static FVector NodePos(int id) => new(RouteSolver.NodeX(id), RouteSolver.NodeY(id), 0);

    static float DistanceCm(FVector a, FVector b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return (float)Math.Sqrt(dx * dx + dy * dy);
    }
}
