using System.Collections.Generic;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 阶段 3：路线跟随播报（F7）——2026-08-06 改为 NavMesh 实时寻路。
/// 主寻路：AIFuncLibForCS.FindPathToLocation（怪物实际使用的 UE 导航系统，游戏 AI 真实路径：
///   含空气墙/悬崖/坡度，路径点即真实走法）。实测：同区域 17-20 点路径有效。
/// 回退：RouteSolver 网格 A*（NavMesh 断/跨区域时）。
/// 流程：玩家位置 → 最近目标（Boss/头目/终点/任务点）→ 实时路径 → 跟随播报：
///   起步播报目标名+全长+方向；弯道提前 15m 播报左转/右转；每 50m 播报剩余距离；
///   偏离路线 >40m 自动重规划；到达 <8m 播报完成。轮询 600ms。
/// </summary>
internal static class RouteFollower
{
    static readonly object Lock = new();
    static volatile bool _running;
    static Thread? _thread;
    static bool _stop;

    // 当前路线（世界坐标路径点）
    static List<FVector> _path = new();
    static List<float> _cumCm = new();      // 每点累计距离 cm
    static float _totalCm;
    static string _targetName = "";
    static string _targetCat = "";              // 目标类别（renwu/zhixian = 任务点，到达标记完成）
    static int _lastAnnouncedTurn = -1;      // 已播"前方X米转弯"的弯道点
    static int _lastAnnouncedTurnNow = -1;   // 已播"到点转弯"的弯道点
    static float _lastProgressM = 9999;
    static bool _started;
    static float _goalX, _goalY, _goalZ;
    static int _offRouteCount;              // 连续偏离次数（防重规划死循环）

    const float TurnAheadCm = 1500f;    // 弯道提前 15m 播报
    const float TurnNowCm = 300f;       // 弯道到点 3m 内播"左转/右转"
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
            // 选择最近实时目标：Boss 怪物 → 普通怪物 → 任务 NPC（areas.json 静态坐标已全部弃用）
            _targetName = "";
            _targetCat = "";
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                var pos = player.GetActorLocation();
                float bestD = float.MaxValue;
                string bestName = "";
                string bestCat = "";
                float bestX = 0, bestY = 0, bestZ = 0;

                // ① Boss（EnemyTracker 血条池）
                foreach (var (unit, isBoss) in EnemyTracker.GetEnemies())
                {
                    if (!isBoss) continue;
                    try
                    {
                        var p = unit.GetActorLocation();
                        float d = DistanceCm(pos, p);
                        if (d < bestD)
                        {
                            bestD = d; bestName = EnemyTracker.ResolveEnemyName(unit) ?? "Boss";
                            bestCat = "boss"; bestX = p.X; bestY = p.Y; bestZ = p.Z;
                        }
                    }
                    catch { }
                }
                // ② 普通怪物
                foreach (var (unit, isBoss) in EnemyTracker.GetEnemies())
                {
                    if (isBoss) continue;
                    try
                    {
                        var p = unit.GetActorLocation();
                        float d = DistanceCm(pos, p);
                        if (d < bestD)
                        {
                            bestD = d; bestName = EnemyTracker.ResolveEnemyName(unit) ?? "敌人";
                            bestCat = "boss"; bestX = p.X; bestY = p.Y; bestZ = p.Z;
                        }
                    }
                    catch { }
                }
                // ③ 任务 NPC（游戏交互列表）
                foreach (var (actor, type) in InteractTracker.GetInteractables())
                {
                    if (type != EInteractType.TaskNpc) continue;
                    try
                    {
                        var p = actor.GetActorLocation();
                        float d = DistanceCm(pos, p);
                        if (d < bestD)
                        {
                            bestD = d; bestName = "任务NPC";
                            bestCat = "renwu"; bestX = p.X; bestY = p.Y; bestZ = p.Z;
                        }
                    }
                    catch { }
                }

                if (bestD < float.MaxValue)
                {
                    _goalX = bestX; _goalY = bestY; _goalZ = bestZ;
                    _targetName = bestName;
                    _targetCat = bestCat;
                }
            });
            if (string.IsNullOrEmpty(_targetName))
            {
                A11yTolk.Speak("附近没有可导航目标", true);
                return;
            }
            _running = true;
            _stop = false;
            _offRouteCount = 0;
            _thread = new Thread(FollowMain) { IsBackground = true, Name = "RouteFollow" };
            _thread.Start();
        }
    }

    /// <summary>是否正在跟随中（任务引导等入口防重复触发用）。</summary>
    public static bool IsFollowing => _running;

    /// <summary>
    /// 短按上键（跟随中）：以相机朝向为基准，对比当前路线段方向，播报偏左/偏右/走反/方向正确；
    /// 同时探测前方 7m 障碍（三线射线+寻路图），不通时提示绕行方向。
    /// 相机朝向 = GetPlayerYaw；路线方向 = 路径最近点所在段的方向角。
    /// </summary>
    public static void SpeakHeadingGuide()
    {
        try
        {
            if (!_running || _path.Count < 2)
            {
                A11yTolk.Speak("未在导航中", true);
                return;
            }
            FVector pos = default;
            double yaw = 0;
            ObstacleRadar.ProbeResult probe = null;
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player != null && !player.IsDestroyed)
                {
                    pos = player.GetActorLocation();
                    yaw = PathGuidance.GetPlayerYaw();
                    probe = ObstacleRadar.ProbeForward();
                }
            });
            int near = NearestIndex(pos);
            // 当前段 = 最近点所在段；若玩家已过大部分段，看下一段
            int seg = near < _path.Count - 1 ? near : Math.Max(near - 1, 0);
            double segAng = SegAngle(seg);
            double rel = NormalizeDeg(segAng - yaw);   // 路线相对相机：正=路线在左侧

            string word = HeadingToWord(rel);
            string msg = word;
            // 前方障碍：方向正确但被挡 → 提示绕行；其他情况也带上
            if (probe != null && !probe.AllClear)
            {
                string distTxt = probe.CenterWallDistCm > 0f
                    ? $"前方{Math.Max(1, (int)Math.Round(probe.CenterWallDistCm / 100f))}米有障碍"
                    : "前方有障碍";
                if (probe.Left && probe.Right) msg = $"{word}，但{distTxt}，左右均可绕行";
                else if (probe.Left) msg = $"{word}，但{distTxt}，向左绕行";
                else if (probe.Right) msg = $"{word}，但{distTxt}，向右绕行";
                else msg = $"{word}，但{distTxt}，前方不通";
            }
            A11yLog.Info($"[路线跟随] 朝向引导: 路线角={segAng:F0}° 相机={yaw:F0}° 相对={rel:F0}° -> {word} 前方探测: 中={probe?.Center} 左={probe?.Left} 右={probe?.Right} 图={probe?.LineBlocked?.ToString() ?? "不可用"} 墙距={probe?.CenterWallDistCm ?? -1f:F0}cm");
            A11yTolk.Speak(msg, true);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 朝向引导异常: {ex.Message}");
        }
    }

    /// <summary>相对角 → 方向词：&lt;25° 方向正确；25-65° 偏左/偏右；65-115° 左转/右转；&gt;115° 走反。</summary>
    static string HeadingToWord(double rel)
    {
        double a = Math.Abs(rel);
        if (a < 25) return "方向正确，直行";
        if (rel > 0)
        {
            if (a < 65) return "偏左";
            if (a < 115) return "左转";
            return "走反了，回头";
        }
        else
        {
            if (a < 65) return "偏右";
            if (a < 115) return "右转";
            return "走反了，回头";
        }
    }

    /// <summary>以指定目标启动路线跟随（任务引导等调用）：设置目标后启动跟随循环。</summary>
    public static void StartFollowTo(string name, string category, float goalX, float goalY, float goalZ)
    {
        lock (Lock)
        {
            if (_running)
            {
                _stop = true;
                A11yTolk.Speak("停止路线跟随", true);
                return;
            }
            _targetName = name;
            _targetCat = category;
            _goalX = goalX; _goalY = goalY; _goalZ = goalZ;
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
            FVector origin = default;
            bool hasOrigin = false;
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                origin = player.GetActorLocation();
                hasOrigin = true;
            });
            if (!hasOrigin)
            {
                A11yTolk.Speak("未找到目标", true);
                lock (Lock) _running = false;
                return;
            }

            // 2) 首次寻路（NavMesh 优先，网格回退）
            if (!ComputeRoute(origin))
            {
                lock (Lock) _running = false;
                return;
            }
            A11yLog.Warning($"[路线跟随] 目标={_targetName} 全长={_totalCm / 100f:F0}m 路径点={_path.Count}");

            // 2.5) 起步播报（立即执行，不等循环——避免被进度播报抢占/吞掉）
            {
                // 进度基准初始化为全长 bucket：首次循环 remaining≈全长 时不再报进度（防打断起步播报）
                _lastProgressM = (int)(_totalCm / (ProgressStepM * 100f)) * ProgressStepM;
                double yaw0 = 0;
                FThreading.RunOnGameThread(() => yaw0 = PathGuidance.GetPlayerYaw());
                int seg0 = 0;
                string word0 = SegWord(seg0, yaw0);
                A11yTolk.Speak($"前往{_targetName}，全长{_totalCm / 100f:F0}米，{word0}直行", true);
                _started = true;
            }

            // 3) 跟随循环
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
                if (_path.Count == 0) break;

                int near = NearestIndex(pos);
                float walked = _cumCm[near];
                float remaining = _totalCm - walked;

                // 到达判断（剩余 <8m 或离终点 <8m）
                if (remaining < ArriveCm || DistanceCm(pos, _path[_path.Count - 1]) < ArriveCm)
                {
                    // 到达验证（所有目标）：附近 25m 有无任何交互物（NPC/宝箱/大钟等）。
                    // areas.json 静态坐标部分失效（马面人/申猴等已确认错位），空地到达应明说并跳过，
                    // 不能直接播"已到达"误导。真正有东西的点（土地公/大钟在）验证通过正常完成。
                    bool hasAnything = false;
                    FThreading.RunOnGameThread(() =>
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed) return;
                        var pp = player.GetActorLocation();
                        foreach (var (actor, type) in InteractTracker.GetInteractables())
                        {
                            if (type == EInteractType.None) continue;
                            var ap = actor.GetActorLocation();
                            double dx = ap.X - pp.X, dy = ap.Y - pp.Y, dz = ap.Z - pp.Z;
                            if (dx * dx + dy * dy + dz * dz < 25.0 * 25.0 * 100.0 * 100.0) { hasAnything = true; break; }
                        }
                    });
                    if (!hasAnything)
                    {
                        A11yTolk.Speak($"已到{_targetName}位置，但附近没有可交互的东西，可能位置不对或剧情未到，已跳过", true);
                        A11yLog.Warning($"[路线跟随] {_targetName} 到达但无交互物，标记跳过");
                        TaskProgress.MarkDone(TaskProgress.KeyOf(_targetName, _goalX, _goalY, _goalZ));
                        break;
                    }
                    A11yTolk.Speak($"已到达{_targetName}", true);
                    A11yLog.Warning("[路线跟随] 已到达");
                    // 任务点（renwu/zhixian）到达 → 标记完成，后续任务引导跳过
                    if (_targetCat == "renwu" || _targetCat == "zhixian")
                        TaskProgress.MarkDone(TaskProgress.KeyOf(_targetName, _goalX, _goalY, _goalZ));
                    break;
                }

                // 偏离判断：离路径最近点 >40m → 重规划（防死循环：连续 3 次停止）
                if (DistanceCm(pos, _path[near]) > OffRouteCm)
                {
                    _offRouteCount++;
                    if (_offRouteCount >= 3)
                    {
                        A11yTolk.Speak("当前位置离路线太远，无法导航，请返回道路上再试", true);
                        A11yLog.Warning("[路线跟随] 连续偏离 3 次，停止跟随");
                        break;
                    }
                    A11yTolk.Speak("已偏离路线，正在重新规划", true);
                    if (!ComputeRoute(pos))
                    {
                        A11yLog.Warning("[路线跟随] 重规划失败，停止");
                        break;
                    }
                    Thread.Sleep(2000);
                    continue;
                }
                _offRouteCount = 0;

                // 弯道/进度播报（起步播报已在寻路后立即执行）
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

    /// <summary>
    /// 单次 AI 路线播报（建筑/交互物锁定后短按触发）：现场 NavMesh 寻路（FindPathToLocation），
    /// 播"前往XX，AI路线全长X米，前方直行/方向词"。不启动跟随循环。
    /// </summary>
    public static void SpeakAiRouteOnce(string name, float goalX, float goalY, float goalZ)
    {
        try
        {
            var origin = default(FVector);
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player != null && !player.IsDestroyed) origin = player.GetActorLocation();
            });
            var path = ComputePathOnly(origin, new FVector(goalX, goalY, goalZ), out string mode);
            if (path == null || path.Count < 2)
            {
                A11yTolk.Speak($"到{name}没有可走路径", true);
                return;
            }
            double yaw = 0;
            FThreading.RunOnGameThread(() => yaw = PathGuidance.GetPlayerYaw());
            float total = 0;
            for (int i = 1; i < path.Count; i++) total += DistanceCm(path[i - 1], path[i]);
            string word = SegWord(0, yaw);
            A11yTolk.Speak($"前往{name}，AI路线全长{total / 100f:F0}米，{word}直行", true);
            A11yLog.Info($"[路线跟随] AI单次播报: {name} 全长={total / 100f:F0}m 模式={mode} 路径点={path.Count}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] AI单次播报异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 计算路线：优先 NavMesh 实时寻路（FindPathToLocation），返回 false = 无路径。
    /// NavMesh 不可用/断时回退网格 A*。
    /// </summary>
    static bool ComputeRoute(FVector origin)
    {
        var newPath = ComputePathOnly(origin, new FVector(_goalX, _goalY, _goalZ), out string mode);
        if (newPath == null || newPath.Count < 2)
        {
            A11yTolk.Speak($"到{_targetName}没有可走路径", true);
            A11yLog.Warning($"[路线跟随] 无路径（NavMesh+网格均失败）");
            return false;
        }

        // 建累计距离
        _path = newPath;
        _cumCm = new List<float> { 0f };
        float total = 0;
        for (int i = 1; i < _path.Count; i++)
        {
            float dx = _path[i].X - _path[i - 1].X, dy = _path[i].Y - _path[i - 1].Y;
            total += (float)Math.Sqrt(dx * dx + dy * dy);
            _cumCm.Add(total);
        }
        _totalCm = total;
        _lastAnnouncedTurn = -1;
        _lastAnnouncedTurnNow = -1;
        _lastProgressM = 9999;
        _started = false;
        A11yLog.Warning($"[路线跟随] 寻路模式={mode} 全长={total / 100f:F0}m 路径点={_path.Count}");
        return true;
    }

    /// <summary>寻路核心（NavMesh 优先，网格 A* 回退）：返回路径点列表，null=无路径。</summary>
    static List<FVector>? ComputePathOnly(FVector origin, FVector goal, out string mode)
    {
        var newPath = new List<FVector>();
        bool ok = false;
        var modeBox = "";
        FThreading.RunOnGameThread(() =>
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            // 主：NavMesh 实时寻路（怪物实际使用）
            try
            {
                var pts = b1.AIFuncLibForCS.FindPathToLocation(player,
                    new FVector(origin.X, origin.Y, origin.Z),
                    new FVector(goal.X, goal.Y, goal.Z));
                if (pts != null && pts.Count >= 2)
                {
                    newPath.AddRange(pts);
                    modeBox = "NavMesh";
                    ok = true;
                    return;
                }
                A11yLog.Info("[路线跟随] NavMesh 未返回路径，回退网格 A*");
            }
            catch (Exception ex)
            {
                A11yLog.Info($"[路线跟随] NavMesh 异常，回退网格 A*: {ex.Message}");
            }
            // 回退：网格 A*
            var r = RouteSolver.FindRoute(origin.X, origin.Y, origin.Z, goal.X, goal.Y, goal.Z);
            if (r.Found && r.NodeIds.Count >= 2)
            {
                for (int i = 0; i < r.NodeIds.Count; i++)
                    newPath.Add(new FVector(RouteSolver.NodeX(r.NodeIds[i]), RouteSolver.NodeY(r.NodeIds[i]), origin.Z));
                modeBox = "网格A*";
                ok = true;
            }
        });
        mode = modeBox;
        if (!ok || newPath.Count < 2) return null;
        return newPath;
    }

    /// <summary>
    /// 弯道播报（两级）：从当前位置向后找第一个方向变化 &gt;30° 的弯道——
    /// ①距弯道 15m 内播"前方X米左转/右转"（每弯道一次）；②进入 3m 内播"左转/右转"（到点提醒，每弯道一次）。
    /// </summary>
    static void AnnounceTurn(int near, float walked, float remaining)
    {
        for (int i = Math.Max(near, 1); i < _path.Count - 1; i++)
        {
            double d0 = SegAngle(i - 1);
            double d1 = SegAngle(i);
            double delta = NormalizeDeg(d1 - d0);
            if (Math.Abs(delta) > 30.0)
            {
                float turnDist = _cumCm[i] - walked;
                if (turnDist > 0 && turnDist < TurnAheadCm)
                {
                    string dir = delta > 0 ? "左转" : "右转";
                    if (turnDist < TurnNowCm)
                    {
                        // ② 到点：3m 内播"左转/右转"（每弯道一次，防重复）
                        if (_lastAnnouncedTurnNow != i)
                        {
                            _lastAnnouncedTurnNow = i;
                            A11yTolk.Speak(dir, true);
                            A11yLog.Info($"[路线跟随] 弯道到点: 点{i} {dir} 距离={turnDist / 100f:F1}m");
                        }
                    }
                    else if (_lastAnnouncedTurn != i)
                    {
                        // ① 提前：15m 内播"前方X米左转/右转"
                        _lastAnnouncedTurn = i;
                        A11yTolk.Speak($"前方{turnDist / 100f:F0}米{dir}", true);
                        A11yLog.Info($"[路线跟随] 弯道: 点{i} {dir} 距离={turnDist / 100f:F0}m");
                    }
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
        if (seg < 0) seg = 0;
        if (seg >= _path.Count - 1) seg = _path.Count - 2;
        if (seg < 0 || seg + 1 >= _path.Count) return 0;
        var a = _path[seg];
        var b = _path[seg + 1];
        return Math.Atan2(b.Y - a.Y, b.X - a.X) * 180.0 / Math.PI;
    }

    static double NormalizeDeg(double d)
    {
        while (d > 180) d -= 360;
        while (d < -180) d += 360;
        return d;
    }

    /// <summary>路径上离玩家最近的点索引（按 2D 距离）。</summary>
    static int NearestIndex(FVector pos)
    {
        int best = 0;
        double bestD = double.MaxValue;
        for (int i = 0; i < _path.Count; i++)
        {
            double dx = _path[i].X - pos.X, dy = _path[i].Y - pos.Y;
            double d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    static float DistanceCm(FVector a, FVector b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return (float)Math.Sqrt(dx * dx + dy * dy);
    }
}
