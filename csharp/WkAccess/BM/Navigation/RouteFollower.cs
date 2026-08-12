using System.Collections.Generic;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 阶段 3：路线跟随播报——2026-08-06 改为 NavMesh 实时寻路。
/// 主寻路：AIFuncLibForCS.FindPathToLocation（怪物实际使用的 UE 导航系统，游戏 AI 真实路径：
///   含空气墙/悬崖/坡度，路径点即真实走法）。实测：同区域 17-20 点路径有效。
/// 2026-08-09：按用户要求移除网格 A* 兜底（RouteSolver/GridScanner 一并清理）——NavMesh 失败即报无路径。
/// 2026-08-11：系统导航（F7 自动选最近目标）已按用户要求整体移除——入口只剩锁槽导航
///   （StartFollowTo，建筑/怪物/交互物/剧情站锁定）。
/// 2026-08-12：林外导航修复——目标（苍狼林-林外）在怪物导航区域外，路径在区域边界截断且尾段
///   "去了又回"（回折伪影），最近点在去/回两段间随走动翻转 → 方向引导"方向正确/走反了"死循环。
///   修复①（主）：路径尽头自动重新寻路——等效手动"解锁重导航"，新起点跨入下一片区域网格即可
///   拿到完整路径；新路径末点须比旧末点更近目标 ≥10m 才接受（防无效循环），每段导航限 3 次。
///   修复②（兜底）：自动切换失败/用尽时播"已到路线尽头，距目标还有X米"（原"剩余<8m"对截断
///   路径永不触发）；修复③（最后兜底）：方向引导尾段背离目标时直指目标；回折假弯道不播。
/// 流程：玩家位置 → 锁定目标 → 实时路径 → 跟随播报：
///   起步播报目标名+全长+方向；弯道提前 15m 播报左转/右转；每 50m 播报剩余距离；
///   偏离路线 >40m 自动重规划；到达 <8m 播报完成。轮询 600ms。
/// </summary>
internal static class RouteFollower
{
    static readonly object Lock = new();
    static volatile bool _running;
    static Thread? _thread;
    static volatile bool _stop;   // 2026-08-11：volatile——跟随线程无锁读、游戏线程锁内写，防热重载/停止时序读到旧值

    // 当前路线（世界坐标路径点）
    static List<FVector> _path = new();
    static List<float> _cumCm = new();      // 每点累计距离 cm
    static float _totalCm;
    static string _targetName = "";
    static int _lastAnnouncedTurn = -1;      // 已播"前方X米转弯"的弯道点
    static int _lastAnnouncedTurnNow = -1;   // 已播"到点转弯"的弯道点
    static float _lastProgressM = 9999;
    static float _goalX, _goalY, _goalZ;
    static int _offRouteCount;              // 连续偏离次数（防重规划死循环）
    static long _startTick;                 // 跟随启动时间：起步后 3 秒内不播转弯（防起步播报被吞）
    static bool _endReachedSpoken;          // "已到路线尽头"提示只播一次
    static int _tailReplans;                // 路径尽头自动重规划次数（每次导航重置，2026-08-12）
    static volatile bool _needReplan;       // 目标切换旗子：跟随线程下一轮用新目标重新寻路
    static object? _owner;                  // 导航发起者（NavMenu 锁槽引用）：解锁时只停自己发起的导航

    const float TurnAheadCm = 1500f;    // 弯道提前 15m 播报
    const float TurnNowCm = 300f;       // 弯道到点 3m 内播"左转/右转"
    const float OffRouteCm = 4000f;     // 偏离 40m 重规划
    const float ArriveCm = 800f;        // 到达 8m
    const float EndDistCm = 1500f;      // 距路径末点 15m 内视为已走完路径（截断/回折尾巴，2026-08-12）
    const float TailProgressCm = 1000f; // 路径尽头自动重规划：新路径末点须比旧末点更近目标 ≥10m（防无效循环）
    const int MaxTailReplans = 3;       // 每段导航路径尽头自动重规划上限（多区域逐段切换，2026-08-12）
    const int ProgressStepM = 50;       // 每 50m 播报进度

    /// <summary>是否正在跟随中（任务引导等入口防重复触发用）。</summary>
    public static bool IsFollowing => _running;

    /// <summary>当前导航发起者（NavMenu 锁槽引用；系统导航已移除 2026-08-11）。</summary>
    public static object? CurrentOwner => _owner;

    /// <summary>
    /// 短按上键（跟随中）：以相机朝向为基准，对比当前路线段方向，播报偏左/偏右/走反/方向正确。
    /// 相机朝向 = GetPlayerYaw；路线方向 = 路径最近点所在段的方向角。
    /// 2026-08-10：探墙/绕行提示已按用户要求移除（GSPathFind 在 X>-2000 区域原生崩溃）。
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
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player != null && !player.IsDestroyed)
                {
                    pos = player.GetActorLocation();
                    yaw = PathGuidance.GetPlayerYaw();
                }
            });
            int near = NearestIndex(pos);
            // 当前段 = 最近点所在段；若玩家已过大部分段，看下一段
            int seg = near < _path.Count - 1 ? near : Math.Max(near - 1, 0);
            double rel;
            // 2026-08-12 修复（林外导航"方向正确→走反了"无限循环）：怪物 NavMesh 到区域边界截断，
            // 路径尾段可能"去了又回"（末点折回靠近前点，两段方向相反、相距一两米）——最近点在
            // 去/回两段间随走动翻转，方向词跟着左右横跳。尾段若背离目标（与目标方位夹角>90°）
            // 即回折伪影，直接改指目标（路径已尽，剩余路程只认目标直线方位）。
            if (near >= _path.Count - 2)
            {
                double segAng = SegAngle(seg);
                double goalAng = Math.Atan2(_goalY - pos.Y, _goalX - pos.X) * 180.0 / Math.PI;
                double segVsGoal = Math.Abs(NormalizeDeg(segAng - goalAng));
                if (segVsGoal > 90.0)
                {
                    rel = NormalizeDeg(goalAng - yaw);
                    A11yLog.Info($"[路线跟随] 朝向引导: 尾段背离目标({segVsGoal:F0}°)回折，改指目标");
                }
                else
                {
                    rel = NormalizeDeg(segAng - yaw);
                }
            }
            else
            {
                rel = NormalizeDeg(SegAngle(seg) - yaw);   // 路线相对相机：正=路线在相机顺时针方向（右侧），应向右转
            }

            string word = HeadingToWord(rel);
            A11yLog.Info($"[路线跟随] 朝向引导: 路线角={SegAngle(seg):F0}° 相机={yaw:F0}° 相对={rel:F0}° -> {word}");
            A11yTolk.Speak(word, true);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 朝向引导异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 相对角 → 方向词（UE yaw 顺时针为正：rel&gt;0 = 路线在相机顺时针方向 = 右侧）。
    /// 语义（用户实测定稿，2026-08-06）：
    ///   "偏左/偏右" = 描述玩家偏离方向（你往左偏了 = 路线在右，需向右回正）——rel&gt;0 报"偏左"；
    ///   "左转/右转" = 行动指令（路线在右就"右转"对准）——rel&gt;0 报"右转"。
    /// 两个词的基准相反，不可统一对调。
    /// &lt;25° 方向正确；25-65° 偏；65-115° 转；&gt;115° 走反。
    /// </summary>
    static string HeadingToWord(double rel)
    {
        double a = Math.Abs(rel);
        if (a < 25) return "方向正确，直行";
        if (rel > 0)
        {
            if (a < 65) return "偏左";
            if (a < 115) return "右转";
            return "走反了，回头";
        }
        else
        {
            if (a < 65) return "偏右";
            if (a < 115) return "左转";
            return "走反了，回头";
        }
    }

    /// <summary>到达目标时触发（跟随线程，参数=目标名）。NavMenu 订阅后自动解锁锁定槽。</summary>
    public static event Action<string>? Arrived;

    /// <summary>以指定目标启动路线跟随（左键/LT/剧情锁定调用）：完整跟随循环（弯道/进度/偏离/到达）。
    /// owner = 导航发起者（锁槽引用），解锁对应锁槽时只有 owner 匹配才会停导航（互不误伤）。
    /// 导航进行中再次调用 = 切换目标（2026-08-09 修复"只停不启"：写入新坐标+插重规划旗子，
    /// 跟随线程下一轮检测到即重新寻路，不断线不重启线程）。</summary>
    public static void StartFollowTo(string name, float goalX, float goalY, float goalZ, object? owner = null)
    {
        lock (Lock)
        {
            _owner = owner;
            if (_running)
            {
                // 停止窗口内（StopIfOwner 打旗后旧线程还没退出，最多 600ms）切换目标：
                // 旧线程醒来会退出，_needReplan 无人消费 → 导航静默丢失（2026-08-11 排查）。
                // 翻回旗子走全新启动路径，保证新导航有线程在跑。
                if (_stop)
                {
                    _stop = false;
                    _running = false;
                }
                else
                {
                    _targetName = name;
                    _goalX = goalX; _goalY = goalY; _goalZ = goalZ;
                    _needReplan = true;
                    _offRouteCount = 0;
                    _endReachedSpoken = false;
                    _tailReplans = 0;
                    A11yLog.Info($"[路线跟随] 导航中切换目标: {name}");
                    return;
                }
            }
            _targetName = name;
            _goalX = goalX; _goalY = goalY; _goalZ = goalZ;
            _running = true;
            _stop = false;
            _offRouteCount = 0;
            _endReachedSpoken = false;
            _tailReplans = 0;
            _needReplan = false;
            _thread = new Thread(FollowMain) { IsBackground = true, Name = "RouteFollow" };
            _thread.Start();
        }
    }

    /// <summary>仅当导航由该发起者开启时才停止（锁槽解锁专用：长按哪里解锁就只停哪里的导航，不误停别人的）。</summary>
    public static void StopIfOwner(object? owner)
    {
        lock (Lock)
        {
            if (owner == null || !_running || !ReferenceEquals(_owner, owner)) return;
            _stop = true;
            _running = false;
            _thread = null;
            _owner = null;
            A11yLog.Debug("[路线跟随] 按发起者停止导航");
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
            _owner = null;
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

            // 2) 首次寻路（NavMesh 实时寻路）
            if (!ComputeRoute(origin))
            {
                lock (Lock) _running = false;
                return;
            }
            A11yLog.Warning($"[路线跟随] 目标={_targetName} 全长={_totalCm / 100f:F0}m 路径点={_path.Count}");

            // 2.5) 起步播报（立即执行，不等循环——避免被进度播报抢占/吞掉）
            //     排队式（interrupt:false）：不掐断"剧情：下一站…已锁定"等先行播报（2026-08-09 吞播报修复）
            {
                // 进度基准初始化为全长 bucket：首次循环 remaining≈全长 时不再报进度（防打断起步播报）
                _lastProgressM = (int)(_totalCm / (ProgressStepM * 100f)) * ProgressStepM;
                double yaw0 = 0;
                FThreading.RunOnGameThread(() => yaw0 = PathGuidance.GetPlayerYaw());
                int seg0 = 0;
                string word0 = SegWord(seg0, yaw0);
                A11yTolk.Speak($"前往{_targetName}，全长{_totalCm / 100f:F0}米，{word0}直行", interrupt: false);
            }
            _startTick = Environment.TickCount;

            // 3) 跟随循环
            // 线程身份校验（2026-08-11 高危修复）：热重载 Stop() 只置旗子不 Join，旧线程若卡在
            // 游戏线程队列里醒来时可能已被新线程顶替（_thread 已指向新线程）——校验"我还是当前
            // 线程"才继续跑，否则安静退出，杜绝双线程双播报/双解锁。
            while (!_stop && ReferenceEquals(Thread.CurrentThread, _thread))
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
                bool replanned = false;

                // 目标切换旗子：用新目标重新寻路（2026-08-09 切换目标修复）
                if (_needReplan)
                {
                    _needReplan = false;
                    if (ComputeRoute(pos))
                    {
                        replanned = true;   // 本轮跳过偏离检查（新路径下玩家必然"离路远"）
                        near = NearestIndex(pos);
                        walked = _cumCm[near];
                        remaining = _totalCm - walked;
                    }
                    else
                    {
                        A11yLog.Warning("[路线跟随] 切换目标后重规划失败，停止");
                        break;
                    }
                }

                // 到达判断（2026-08-09 用户要求：精确走到目标坐标才算到）：
                // 只认"玩家到目标坐标（2D）<8m"——不再看剩余路径长度/路径尾部，
                // 截断路径（瓦片未加载）不再导致提前报"已到达"。
                float goalDist = DistanceCm(pos, new FVector(_goalX, _goalY, _goalZ));
                if (goalDist < ArriveCm)
                {
                    // 排队式播报：不掐断"已抵达剧情点/已击败"等打勾播报（2026-08-09 吞播报修复）
                    A11yTolk.Speak($"已到达{_targetName}", interrupt: false);
                    A11yLog.Warning("[路线跟随] 已到达");
                    try { Arrived?.Invoke(_targetName); } catch { }
                    break;
                }
                // 2026-08-12（林外导航修复v2，按用户方案）：路径尽头自动切换区域导航——
                // 目标在怪物导航区域外时，路径在区域边界截断；走到尽头自动重新寻路（等效手动
                // "解锁重导航"：新起点已跨入下一片区域网格，FindPathToLocation 返回完整路径）。
                // 防无效循环：新路径末点须比旧末点更接近目标（≥10m 进展）才接受；无进展/失败
                // 即放弃，走下方"已到路线尽头"播报 + 直指目标兜底；每段导航最多自动切换 3 次。
                float endDist = DistanceCm(pos, _path[_path.Count - 1]);
                if (!replanned && endDist < EndDistCm && goalDist > ArriveCm * 3 && _tailReplans < MaxTailReplans)
                {
                    float oldEndGoalDist = DistanceCm(_path[_path.Count - 1], new FVector(_goalX, _goalY, _goalZ));
                    if (ComputeRoute(pos))
                    {
                        float newEndGoalDist = DistanceCm(_path[_path.Count - 1], new FVector(_goalX, _goalY, _goalZ));
                        if (newEndGoalDist < oldEndGoalDist - TailProgressCm)
                        {
                            _tailReplans++;
                            replanned = true;   // 本轮跳过偏离检查（新路径下玩家必然"离路远"）
                            A11yTolk.Speak("已到路线尽头，正在重新规划", true);
                            near = NearestIndex(pos);
                            walked = _cumCm[near];
                            remaining = _totalCm - walked;
                            A11yLog.Warning($"[路线跟随] 路径尽头自动切换区域导航: 末点距目标 {oldEndGoalDist / 100f:F0}m → {newEndGoalDist / 100f:F0}m");
                        }
                        else
                        {
                            _tailReplans = MaxTailReplans;
                            A11yLog.Info($"[路线跟随] 路径尽头重规划无进展(末点距目标 {oldEndGoalDist / 100f:F0}m → {newEndGoalDist / 100f:F0}m)，放弃自动切换");
                        }
                    }
                    else
                    {
                        _tailReplans = MaxTailReplans;
                        A11yLog.Info("[路线跟随] 路径尽头重规划失败，放弃自动切换");
                    }
                }
                // 路线走完但目标未到（截断路径，自动切换失败/用尽后的兜底）：明说还差多远，不沉默、不假到达
                // 2026-08-12（林外导航修复）：原条件"剩余<8m"对截断路径永不触发——
                // 怪物 NavMesh 在区域边界截断，路径末端距目标几十上百米，玩家走到路径尽头后
                // 只剩方向引导在"去/回"段间翻转。改为：距末点 15m 内且目标仍 >24m（正常到达不误触发）。
                // 注：末点距离按当前 _path 实时重算（上方自动切换成功会换新路径，旧 endDist 已失效）。
                float curEndDist = DistanceCm(pos, _path[_path.Count - 1]);
                if (!_endReachedSpoken && curEndDist < EndDistCm && goalDist > ArriveCm * 3)
                {
                    _endReachedSpoken = true;
                    A11yTolk.Speak($"已到路线尽头，距{_targetName}还有{goalDist / 100f:F0}米，继续朝提示方向走", interrupt: true);
                    A11yLog.Warning($"[路线跟随] 路径尽头但未到目标: 距末点 {curEndDist / 100f:F0}m，距目标 {goalDist / 100f:F0}m（目标可能在怪物导航区域外）");
                }

                // 偏离判断：离路径最近点 >40m → 重规划（防死循环：连续 3 次停止；刚切换目标的本轮跳过）
                if (!replanned && DistanceCm(pos, _path[near]) > OffRouteCm)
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
                // 同轮不互掐（2026-08-10 修复）：弯道指令时效性最强，
                // 本轮播过弯道则跳过进度播报，否则两个打断式连发会互吞
                if (!AnnounceTurn(near, walked, remaining, pos))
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
            lock (Lock)
            {
                _running = false;
                _owner = null;   // 导航结束：发起者解除绑定
            }
        }
    }

    /// <summary>
    /// 计算路线：优先 NavMesh 实时寻路（FindPathToLocation），返回 false = 无路径（网格兜底已移除）。
    /// </summary>
    static bool ComputeRoute(FVector origin)
    {
        var newPath = ComputePathOnly(origin, new FVector(_goalX, _goalY, _goalZ), out string mode);
        if (newPath == null || newPath.Count < 2)
        {
            // 排队式（2026-08-10 修复）：打断式会掐掉刚播的"已锁定，XX，方位，距离"尾句
            A11yTolk.Speak($"到{_targetName}没有可走路径", false);
            A11yLog.Warning($"[路线跟随] 无路径（NavMesh 寻路失败）");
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
        A11yLog.Warning($"[路线跟随] 寻路模式={mode} 全长={total / 100f:F0}m 路径点={_path.Count}");
        return true;
    }

    /// <summary>寻路核心（NavMesh 实时寻路）：返回路径点列表，null=无路径。</summary>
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
                A11yLog.Info("[路线跟随] NavMesh 未返回路径（跨区域/网格未加载）");
            }
            catch (Exception ex)
            {
                A11yLog.Info($"[路线跟随] NavMesh 异常: {ex.Message}");
            }
            // 网格 A* 兜底已于 2026-08-09 按用户要求移除（RouteSolver/GridScanner 一并清理）
        });
        mode = modeBox;
        if (!ok || newPath.Count < 2) return null;
        return newPath;
    }

    /// <summary>
    /// 弯道播报（两级）：从当前位置向后找第一个方向变化 &gt;30° 的弯道——
    /// ①距弯道 15m 内播"前方X米左转/右转"（每弯道一次）；②进入 3m 内播"左转/右转"（到点提醒，每弯道一次）。
    /// 起步后 3 秒内静默（防"前方X米转弯"掐断起步播报；600ms 轮询会自然补报）。
    /// 返回 true = 本轮已发出弯道播报（调用方应跳过同轮进度播报，防两个打断式互吞，2026-08-10）。
    /// </summary>
    static bool AnnounceTurn(int near, float walked, float remaining, FVector pos)
    {
        if (Environment.TickCount - _startTick < 3000) return false;
        for (int i = Math.Max(near, 1); i < _path.Count - 1; i++)
        {
            double d0 = SegAngle(i - 1);
            double d1 = SegAngle(i);
            double delta = NormalizeDeg(d1 - d0);
            if (Math.Abs(delta) > 30.0)
            {
                // 2026-08-12（林外导航修复）：最后一个弯道若转入"背离目标"的末段（>90°）=
                // 网格边界回折尾巴的假弯（真实道路的末段必然指向目的地），跳过不播——
                // 否则玩家在尾段会听到"左转/右转"与朝向引导的"直指目标"互相矛盾。
                if (i == _path.Count - 2)
                {
                    double goalAng = Math.Atan2(_goalY - pos.Y, _goalX - pos.X) * 180.0 / Math.PI;
                    double d1VsGoal = Math.Abs(NormalizeDeg(d1 - goalAng));
                    if (d1VsGoal > 90.0)
                    {
                        A11yLog.Info($"[路线跟随] 跳过回折伪影弯道: 点{i} 末段背离目标({d1VsGoal:F0}°)");
                        return false;
                    }
                }
                float turnDist = _cumCm[i] - walked;
                // >=0 而非 >0（2026-08-11 修复）：玩家正好站在弯道点（0m）时原判定跳过，
                // 下一轮已越过变负数 → "到点左转/右转"永远丢失。0m 也按到点播。
                if (turnDist >= 0 && turnDist < TurnAheadCm)
                {
                    // delta>0 = 路径顺时针偏转 = 向右转（与 yaw 顺时针坐标系一致）
                    string dir = delta > 0 ? "右转" : "左转";
                    if (turnDist < TurnNowCm)
                    {
                        // ② 到点：3m 内播"左转/右转"（每弯道一次，防重复）
                        if (_lastAnnouncedTurnNow != i)
                        {
                            _lastAnnouncedTurnNow = i;
                            A11yTolk.Speak(dir, true);
                            A11yLog.Info($"[路线跟随] 弯道到点: 点{i} {dir} 距离={turnDist / 100f:F1}m");
                            return true;
                        }
                    }
                    else if (_lastAnnouncedTurn != i)
                    {
                        // ① 提前：15m 内播"前方X米左转/右转"
                        _lastAnnouncedTurn = i;
                        A11yTolk.Speak($"前方{turnDist / 100f:F0}米{dir}", true);
                        A11yLog.Info($"[路线跟随] 弯道: 点{i} {dir} 距离={turnDist / 100f:F0}m");
                        return true;
                    }
                }
                return false;   // 只关注第一个弯道（本轮未播弯道，进度照常）
            }
        }
        return false;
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

    /// <summary>当前段方向词（相对玩家朝向）。rel 归一化到 0..360（AzimuthToWord 期望顺时针 0..360）。</summary>
    static string SegWord(int seg, double yaw)
    {
        double ang = SegAngle(seg);
        double rel = NormalizeDeg(ang - yaw);
        rel = ((rel % 360) + 360) % 360;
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
