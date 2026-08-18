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
/// 2026-08-12（实测日志定位）：林外导航"方向正确→走反了"循环——路径中段有急回头弯
///   （段方向 162° 突变），而弯道播报扫描卡在"已越过的弯道"（return false 中断），
///   回头弯永远不播 → 玩家盲走撞弯，方向引导按最近顶点在去/回两段间翻转。
///   修复①：弯道播报越过已播弯道后继续扫描下一弯；修复②：方向引导按路径进度
///   取"玩家前方"段的走向（不再用最近顶点，弯心不再横跳）。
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
    /// <summary>备用目标坐标（2026-08-14）：主坐标（Boss 实测活动区，水面/崖下）NavMesh 不可达时，
    /// 用备用坐标（areas.json 岸边点）重试寻路。一次性，用完即清。</summary>
    static FVector? _backupGoal;
    static int _offRouteCount;              // 连续偏离次数（防重规划死循环）
    static long _startTick;                 // 跟随启动时间：起步后 3 秒内不播转弯（防起步播报被吞）
    static bool _endReachedSpoken;          // "已到路线尽头"提示只播一次
    static int _endReplanCount;             // 截断续航次数（2026-08-15：防自动续航死循环）
    static volatile bool _needReplan;       // 目标切换旗子：跟随线程下一轮用新目标重新寻路
    static object? _owner;                  // 导航发起者（NavMenu 锁槽引用）：解锁时只停自己发起的导航
    static List<string>? _pathHints;        // 当前路线的提示点（组合路线专用，"索引:文本"，2026-08-18）
    static int _lastHintSpoken;             // 已播报到的提示索引（去重）
    static List<string>? _lastCacheHints;   // TryCacheRoute 命中路线的提示点（等待 ComputeRoute 消费）

    // 窄段居中引导（2026-08-19，用户需求：独木桥/黑路防掉）
    static List<(int start, int end)> _narrowZones = new();  // 导航路线上的窄段索引区间（按寻路顺序）
    static int _narrowActiveZone = -1;      // 当前所在窄段索引，-1=不在窄段
    static int _narrowApproachedZone = -2;  // 已播"即将进入窄段"的区段索引

    const float TurnAheadCm = 1500f;    // 弯道提前 15m 播报
    const float TurnNowCm = 300f;       // 弯道到点 3m 内播"左转/右转"
    const float OffRouteCm = 4000f;     // 偏离 40m 重规划
    const float ArriveCm = 800f;        // 到达 8m
    const int ProgressStepM = 50;       // 每 50m 播报进度
    const int MaxEndReplans = 3;        // 截断续航最多重规划次数（2026-08-15）
    const float EndReplanProgressCm = 500f; // 续航重规划后终点需比旧终点前进 5m 才算有进展（2026-08-15）

    /// <summary>是否正在跟随中（任务引导等入口防重复触发用）。</summary>
    public static bool IsFollowing => _running;

    /// <summary>当前导航发起者（NavMenu 锁槽引用；系统导航已移除 2026-08-11）。</summary>
    public static object? CurrentOwner => _owner;

    /// <summary>
    /// 短按上键（跟随中）：以相机朝向为基准，对比当前路线段方向，播报偏左/偏右/走反/方向正确。
    /// 2026-08-19：**窄段内自动切换功能**——在窄段中（_narrowActiveZone>=0）改成"精确转向引导"：
    /// 直接报"往左/右转 X 度"或"正中"，并叮一声空间音指示中线方向；出窄段自动恢复正常方位播报。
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
            if (pos == default) return;

            // 窄段内：自动切换为精确转向引导（2026-08-19）
            if (_narrowActiveZone >= 0)
            {
                SpeakNarrowCenter();
                return;
            }

            int near = NearestIndex(pos);
            // 2026-08-12（实测日志定位）：按路径进度取"玩家前方"的第一段——急弯/回头弯处
            // 去/回两段重叠，最近顶点会随玩家一两步走动在段间翻转（方向正确→走反了→循环）。
            // 以"已走过的路径长度"为准：最近顶点已走过的段不算数，取还没走到的下一段方向。
            float walkedEst = _cumCm[near];
            int seg = near;
            while (seg < _path.Count - 2 && _cumCm[seg + 1] < walkedEst + 50f) seg++;
            double segAng = SegAngle(seg);
            double rel = NormalizeDeg(segAng - yaw);   // 路线相对相机：正=路线在相机顺时针方向（右侧），应向右转

            string word = HeadingToWord(rel);
            A11yLog.Info($"[路线跟随] 朝向引导: 路线角={segAng:F0}° 相机={yaw:F0}° 相对={rel:F0}° -> {word}");
            A11yTolk.Speak(word, true);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 朝向引导异常: {ex.Message}");
        }
    }

    const float NarrowCenterDeg = 5f;   // 偏角 ≤5° 判定"正中"（在 4m 前方约 0.35m 内）

    /// <summary>窄段精确转向引导（2026-08-19，上键短按、_narrowActiveZone>=0 时调用）：
    /// 取"前方 4m 的路线中线点"相对玩家朝向的偏角——直接播"往左/右转 X 度"，在线上则"正中"，
    /// 播报同时叮一声空间音指向中线方向（方位上玩家边听边对准）。</summary>
    static void SpeakNarrowCenter()
    {
        try
        {
            double az = 0;
            bool got = false;
            FThreading.RunOnGameThread(() =>
            {
                FVector pos = default;
                var player = WkUtils.GetControlledPawn();
                if (player != null && !player.IsDestroyed) pos = player.GetActorLocation();
                if (pos == default || _path.Count < 2) return;
                int near = NearestIndex(pos);
                var ahead = PointAlongPath(_cumCm[near] + 400f, out bool ok);   // 前方 4m
                if (ok)
                {
                    az = EnvironmentScanner.RecalcAzimuth(ahead);   // 0..360 顺时针，相对玩家朝向
                    got = true;
                }
            });
            if (!got) return;
            if (az > 180) az -= 360;                       // → -180..180（负=左，正=右）
            double a = Math.Abs(az);
            int deg = (int)Math.Round(a);
            try { if (SpatialBeep.IsReady) SpatialBeep.Play(az, 4); } catch { }   // 叮一声指中线方向

            if (a <= NarrowCenterDeg)
            {
                A11yTolk.Speak("正中", interrupt: true);
                A11yLog.Info($"[路线跟随] 窄段精确: 正中(偏角{az:F0}°)");
            }
            else
            {
                string w = az > 0 ? $"往右转{deg}度" : $"往左转{deg}度";
                A11yTolk.Speak(w, interrupt: true);
                A11yLog.Info($"[路线跟随] 窄段精确: {w}(偏角{az:F0}°)");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 窄段精确异常: {ex.Message}");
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
    /// backup = 备用坐标（可选）：主坐标（Boss 实测活动区，水面/崖下）NavMesh 不可达时重试用（2026-08-14）。
    /// 导航进行中再次调用 = 切换目标（2026-08-09 修复"只停不启"：写入新坐标+插重规划旗子，
    /// 跟随线程下一轮检测到即重新寻路，不断线不重启线程）。</summary>
    public static void StartFollowTo(string name, float goalX, float goalY, float goalZ, object? owner = null, FVector? backup = null)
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
                    _backupGoal = backup;
                    _needReplan = true;
                    _offRouteCount = 0;
                    _endReachedSpoken = false;
                    _endReplanCount = 0;
                    A11yLog.Info($"[路线跟随] 导航中切换目标: {name}");
                    return;
                }
            }
            _targetName = name;
            _goalX = goalX; _goalY = goalY; _goalZ = goalZ;
            _backupGoal = backup;
            _running = true;
            _stop = false;
            _offRouteCount = 0;
            _endReachedSpoken = false;
            _endReplanCount = 0;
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
            _backupGoal = null;   // 备用坐标一次性（2026-08-14）
            A11yLog.Debug("[路线跟随] 按发起者停止导航");
        }
    }

    /// <summary>停止路线跟随（mod 卸载/重载时调用，防止线程残留继续播报）。
    /// 2026-08-18：热重载后需重新从磁盘加载缓存（static 标志不随重载复位，
    /// 否则 LoadPathCache 直接 return 永不重新加载——组合路线被跳过）。
    /// SavePathCache 兜底在复位标志之前执行（否则被 _cacheLoadFailed 拦）。</summary>
    public static void Stop()
    {
        lock (Lock)
        {
            _stop = true;
            _running = false;
            _thread = null;
            _owner = null;
            _backupGoal = null;   // 备用坐标一次性（2026-08-14）
        }
        SavePathCache(force: true);   // 缓存落盘兜底（2026-08-13）
        _cacheLoaded = false;
        _cacheLoadFailed = false;
        _bundledLoaded = false;
        _pathCache.Clear();
        _bundledPaths.Clear();
        // 窄段居中状态复位（2026-08-19：热重载后避免残留滴答/区间）
        try
        {
            SpatialBeep.Stop();
            _narrowZones.Clear();
            _narrowActiveZone = -1;
            _narrowApproachedZone = -2;
        }
        catch { }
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
                bool hasPos = false;
                FThreading.RunOnGameThread(() =>
                {
                    var player = WkUtils.GetControlledPawn();
                    if (player != null && !player.IsDestroyed)
                    {
                        pos = player.GetActorLocation();
                        yaw = PathGuidance.GetPlayerYaw();
                        hasPos = true;
                    }
                });
                if (_path.Count == 0) break;

                // 跳点标记提醒（2026-08-17）：附近有用户标记（如墙缝"向前跳跃"）→ 播报提示。
                if (hasPos) RouteMarks.CheckNearby(pos);

                // 组合路线提示点（2026-08-18）：走到提示索引附近（20m）→ 播报一次（如"此处钻缝"）
                CheckPathHints(pos, hasPos);

                int near = NearestIndex(pos);
                float walked = _cumCm[near];
                float remaining = _totalCm - walked;
                bool replanned = false;

                // 窄段状态维护（2026-08-19）：进出窄段翻转 _narrowActiveZone（上键短按据此自动切换
                // 功能），返回 true=在窄段内（本段抑制转弯/进度播报，保持安静——信息改手动触发）。
                bool inNarrow = NarrowGuidance(near, walked);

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
                // 路线走完但目标未到（截断路径）：自动续航（2026-08-15 实测：苍狼林林外约 200m 处
                // NavMesh 瓦片按玩家位置流式加载，超范围寻路被截断，玩家走到截断处需手动重开导航）。
                // 现改为：到达截断处自动重规划续航；重规划后若终点没有前进（瓦片仍未加载/目标不可达），
                // 连续 MaxEndReplans 次后退回原"已到路线尽头"提示（仍继续跟随，不中断方向引导）。
                if (remaining < ArriveCm)
                {
                    if (_endReplanCount < MaxEndReplans)
                    {
                        var goalV = new FVector(_goalX, _goalY, _goalZ);
                        float oldEndGap = _path.Count > 0 ? DistanceCm(_path[_path.Count - 1], goalV) : float.MaxValue;
                        _endReplanCount++;
                        A11yTolk.Speak("自动续航", interrupt: true);
                        if (!ComputeRoute(pos))
                        {
                            A11yLog.Warning("[路线跟随] 截断续航重规划失败，停止");
                            break;
                        }
                        near = NearestIndex(pos);
                        walked = _cumCm[near];
                        remaining = _totalCm - walked;
                        float newEndGap = _path.Count > 0 ? DistanceCm(_path[_path.Count - 1], goalV) : float.MaxValue;
                        if (newEndGap < oldEndGap - EndReplanProgressCm)
                            _endReplanCount = 0;   // 有进展：清零，允许下次截断再续航
                        A11yLog.Warning($"[路线跟随] 截断续航: 终点距目标 {oldEndGap / 100f:F0}m -> {newEndGap / 100f:F0}m (count={_endReplanCount})");
                        // 抑制续航后的立即转弯/进度播报（同初始起步，避免掐断"自动续航"语音）
                        _startTick = Environment.TickCount;
                        _lastProgressM = (int)(remaining / (ProgressStepM * 100f)) * ProgressStepM;
                        replanned = true;   // 本轮跳过偏离检查（新路径以当前位置为起点）
                    }
                    else if (!_endReachedSpoken)
                    {
                        _endReachedSpoken = true;
                        A11yTolk.Speak($"已到路线尽头，距{_targetName}还有{goalDist / 100f:F0}米，继续朝提示方向走", interrupt: true);
                        A11yLog.Warning($"[路线跟随] 路径尽头但未到目标: 距目标 {goalDist / 100f:F0}m（可能路径截断）");
                    }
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
                    _endReplanCount = 0;   // 偏离重规划=全新路线，截断续航计数清零
                    Thread.Sleep(2000);
                    continue;
                }
                _offRouteCount = 0;

                // 弯道/进度播报（起步播报已在寻路后立即执行）
                // 同轮不互掐（2026-08-10 修复）：弯道指令时效性最强，
                // 本轮播过弯道则跳过进度播报，否则两个打断式连发会互吞
                // 2026-08-19：窄段内不播弯道/进度——居中滴答优先级最高，抢话会让盲人抓不住中线
                if (!inNarrow)
                {
                    if (!AnnounceTurn(near, walked, remaining))
                        AnnounceProgress(remaining, yaw, near);
                }

                // 窄段内保持安静（信息改为上键短按手动触发，2026-08-19），正常节拍即可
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
                _backupGoal = null;   // 备用坐标一次性（2026-08-14）
            }
            // 导航结束：关闭窄段居中滴答、复位窄段状态（2026-08-19）
            try
            {
                SpatialBeep.Stop();
                _narrowActiveZone = -1;
                _narrowApproachedZone = -2;
            }
            catch { }
        }
    }

    /// <summary>手动录制路线入库（2026-08-17，Ctrl+R 录制开关停止时调用，游戏线程）：
    /// 校验长度/断点（>100m 视为传送），同图同起点/终点去重，写入路径缓存。</summary>
    public static void AddWalkedPath(List<FVector> points)
    {
        lock (Lock)
        {
            try
            {
                if (points == null || points.Count < 3)
                {
                    A11yTolk.Speak("记录太短，未保存", interrupt: true);
                    return;
                }
                var from = points[0];
                var to = points[points.Count - 1];
                float len = 0;
                for (int i = 1; i < points.Count; i++)
                {
                    float seg = DistanceCm(points[i - 1], points[i]);
                    if (seg > 10000f)   // 相邻采样点 >100m = 传送断点，路线不可用
                    {
                        A11yTolk.Speak("路线中有传送断点，未保存", interrupt: true);
                        return;
                    }
                    len += seg;
                }
                if (len < 3000f)   // 30m 内的短途没有缓存价值
                {
                    A11yTolk.Speak("记录太短，未保存", interrupt: true);
                    return;
                }

                // 去重：起点/终点与缓存路径两端 50m 内命中即视为已记（口径与 TryCacheRoute 一致）
                foreach (var cp in _pathCache)
                {
                    if (cp.Map != GameState.CurrentMapName) continue;
                    if (DistanceCm(from, cp.From) < CacheMatchCm && DistanceCm(to, cp.To) < CacheMatchCm)
                    {
                        A11yTolk.Speak("这条路线已经记录过了", interrupt: true);
                        return;
                    }
                }
                if (_pathCache.Count >= CacheMax) _pathCache.RemoveAt(0);
                _pathCache.Add(new CachedPath
                {
                    Map = GameState.CurrentMapName,
                    From = from,
                    To = to,
                    Points = new List<FVector>(points),
                });
                SavePathCache(force: true);
                A11yLog.Info($"[路线跟随] 手动足迹入库: ({from.X:F0},{from.Y:F0})->({to.X:F0},{to.Y:F0}) {points.Count}点 {len / 100f:F0}m");
                A11yTolk.Speak($"路线已记录，共{points.Count}个点{len / 100f:F0}米", interrupt: true);
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[路线跟随] 手动足迹入库失败: {ex.Message}");
            }
        }
    }

    static long _lastClearPromptMs;

    /// <summary>
    /// 清空用户路线缓存（2026-08-17，Ctrl+K）：双按确认防误触（5 秒内再按才清）。
    /// 只清用户录的路线（Ctrl+S / Ctrl+R），内置固定路线（bundled-paths.json）保留。
    /// </summary>
    public static void ClearPathCachePrompt()
    {
        lock (Lock)
        {
            long now = Environment.TickCount;
            if (now - _lastClearPromptMs < 5000)
            {
                _lastClearPromptMs = 0;
                int n = _pathCache.Count;
                _pathCache.Clear();
                SavePathCache(force: true);
                A11yLog.Info($"[路线跟随] 清空路径缓存: {n} 条");
                A11yTolk.Speak($"已清空{n}条路线缓存", interrupt: true);
            }
            else
            {
                _lastClearPromptMs = now;
                A11yTolk.Speak($"再按一次Ctrl加K确认清空路线缓存，当前共{_pathCache.Count}条", interrupt: true);
            }
        }
    }

    static long _lastComposePromptMs;

    /// <summary>
    /// 拼接组合路线（2026-08-18，Ctrl+P，用户要求：卧虎寺↔沙大狼 隔黄风庙双向石缝，
    /// NavMesh 不认石缝导致导航断）。
    ///
    /// 用法（用户先录三段 Ctrl+S，按顺序）：
    ///   路线1 = 起点→目标（如卧虎寺→沙大狼，后半段导航会断，但前半段可用）
    ///   路线2 = 半路停点 A→石缝口（AI 断一截，交互扫到石缝走过去）
    ///   路线3 = 石缝另一侧→目标（沙大狼）
    /// 3 = 倒数第 3/2/1 条入库路线（Ctrl+S 顺序追加，最后三段即这三段）。
    ///
    /// 拼接规则：
    ///   1. 顺接：路线2 起点在路线1 路径上的最接近点 → 路线1 截到该点为止
    ///   2. 缝口：路线2 终点（缝口A）与路线3 起点（缝口B）不连续，视为"钻缝跳跃"——
    ///      在路线2 终点处加提示"此处钻入黄风庙双向石缝，钻出后继续"（跟随走到附近播报）
    ///   3. 组合 = 路线1截段 + 路线2 + 路线3，From=路线1起点，To=路线3终点
    ///
    /// 双按确认防误拼（5 秒内再按才拼）。拼接结果存进 _pathCache（用户可 Ctrl+K 清掉）。
    /// </summary>
    public static void ComposeFromCachePrompt()
    {
        lock (Lock)
        {
            long now = Environment.TickCount;
            if (now - _lastComposePromptMs < 5000)
            {
                _lastComposePromptMs = 0;
                if (ComposeFromCache())
                    A11yLog.Info("[路线跟随] 组合路线拼接完成");
                return;
            }
            _lastComposePromptMs = now;
            int n = _pathCache.Count;
            A11yTolk.Speak($"再按一次Ctrl加P执行路线拼接，当前缓存的路线共{n}条", interrupt: true);
        }
    }

    /// <summary>执行拼接（返回成功与否；播报结果）。只拼同图最后三段，规则见 ComposeFromCachePrompt 注释。</summary>
    static bool ComposeFromCache()
    {
        try
        {
            // 取同图最后三条入库路线（用户 Ctrl+S 顺序追加，末尾即最近）
            var recents = new List<CachedPath>();
            for (int i = _pathCache.Count - 1; i >= 0 && recents.Count < 3; i--)
            {
                if (_pathCache[i].Map != GameState.CurrentMapName) continue;
                recents.Add(_pathCache[i]);
            }
            if (recents.Count < 3)
            {
                A11yTolk.Speak("拼接需要三段路线，当前不足，请先按顺序录三段", interrupt: true);
                return false;
            }
            // 按用户操作顺序：recents[2]=路线1  recents[1]=路线2  recents[0]=路线3
            var r1 = recents[2];
            var r2 = recents[1];
            var r3 = recents[0];
            if (r1.Points.Count < 3 || r2.Points.Count < 3 || r3.Points.Count < 3)
            {
                A11yTolk.Speak("三段路线中有过短，无法拼接", interrupt: true);
                return false;
            }

            // ── 规则1：路线2 起点在路线1 路径上的投影 → 截断路线1 到该点为止 ──
            var pivot = r2.From;
            int cutIdx = 0;
            double bestD = double.MaxValue;
            for (int i = 0; i < r1.Points.Count; i++)
            {
                double dx = r1.Points[i].X - pivot.X, dy = r1.Points[i].Y - pivot.Y;
                double d = dx * dx + dy * dy;
                if (d < bestD) { bestD = d; cutIdx = i; }
            }

            // ── 分段去重 + 拼接（2026-08-18 重写）──
            //   seg1 = 路线1 截段（起点→拐点A，段内去重）
            //   seg2 = 路线2（拐点A→缝口A，段内去重）
            //   seg3 = 路线3（缝口B→目标，段内去重）
            // 段与段之间绝不合并：缝口A（seg2末尾）与 缝口B（seg3开头）是钻缝跳跃边界，
            // 必须保留各自坐标，否则提示索引会挤到同一点（实测 bug：hints 4,4）。
            // 拼接顺序 = seg1 末接 seg2 首（A点顺接） + seg2 末接 seg3 首（钻缝跳跃）。

            // 段内去重：相邻 <20m 视为噪声，只保留更前一个（保首保尾）。
            List<FVector> DedupSeg(IEnumerable<FVector> src)
            {
                var r = new List<FVector>();
                var arr = src.ToList();
                for (int i = 0; i < arr.Count; i++)
                {
                    if (r.Count > 0 && i < arr.Count - 1
                        && DistanceCm(r[r.Count - 1], arr[i]) < 2000f)
                        continue;   // 段内中间点 <20m → 丢弃（保尾：末点总是保留）
                    r.Add(arr[i]);
                }
                return r;
            }

            var seg1 = DedupSeg(r1.Points.Take(cutIdx + 1));
            var seg2 = DedupSeg(r2.Points);
            var seg3 = DedupSeg(r3.Points);
            var hints = new List<string>();   // 组合路线钻缝提示点（"索引:文本"）
            if (seg1.Count < 2 || seg2.Count < 2 || seg3.Count < 2)
            {
                A11yTolk.Speak("三段路线去过重后过短，无法拼接", interrupt: true);
                return false;
            }

            var combined = new List<FVector>(seg1);

            // 顺接：段1末(A) 与 段2首(A') 若离 >8m 补插 A'（保证路径连续）
            double gap12 = DistanceCm(combined[combined.Count - 1], seg2[0]);
            if (gap12 > 800f && DistanceCm(combined[combined.Count - 1], seg2[0]) > 10000f)
                combined.Add(seg2[0]);   // 真分离才插（>100m），8-100m 属正常相邻不必插

            // 缝合口A：段2 全部接上，末尾即钻缝前提示
            int hintIdxA = combined.Count + seg2.Count - 1;
            combined.AddRange(seg2);
            hints.Add($"{hintIdxA}:此处钻入黄风庙双向石缝，钻出后继续");

            // 钻缝跳跃：缝口A（段2末）→ 缝口B（段3首）不连续，直接接段3，
            // 玩家钻出后落在缝口B 附近继续。段3首 = 钻出后提示。
            int hintIdxB = combined.Count;
            combined.AddRange(seg3);
            hints.Add($"{hintIdxB}:已钻出石缝，继续前进");


            if (combined.Count < 3)
            {
                A11yTolk.Speak("拼接结果过短，未保存", interrupt: true);
                return false;
            }

            var combo = new CachedPath
            {
                Map = GameState.CurrentMapName,
                From = r1.From,
                To = r3.To,
                Points = combined,
                Hints = hints,
            };
            // 去重：与现有组合路线同起点/终点则删旧重建（2026-08-18 优化后重拼用：
            // 旧组合路线由旧逻辑生成可能带接缝回头路，重拼时覆盖而非报"已存在"）
            for (int i = _pathCache.Count - 1; i >= 0; i--)
            {
                var cp = _pathCache[i];
                if (cp.Hints == null) continue;
                if (DistanceCm(combo.From, cp.From) < CacheMatchCm && DistanceCm(combo.To, cp.To) < CacheMatchCm)
                {
                    _pathCache.RemoveAt(i);
                    A11yLog.Info("[路线跟随] 旧组合路线已移除，重建");
                }
            }
            if (_pathCache.Count >= CacheMax) _pathCache.RemoveAt(0);
            _pathCache.Add(combo);
            SavePathCache(force: true);
            float len = 0;
            for (int i = 1; i < combined.Count; i++) len += DistanceCm(combined[i - 1], combined[i]);
            A11yLog.Info($"[路线跟随] 组合路线入库: {combo.From.X:F0},{combo.From.Y:F0} -> {combo.To.X:F0},{combo.To.Y:F0} {combined.Count}点 {len / 100f:F0}m");
            A11yTolk.Speak($"组合路线已保存，共{combined.Count}个点，约{len / 100f:F0}米，含钻缝提示", interrupt: true);
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线跟随] 拼接异常: {ex.GetType().Name}: {ex.Message}");
            A11yTolk.Speak("拼接失败", interrupt: true);
            return false;
        }
    }

    /// <summary>缓存路径（2026-08-13）：NavMesh 寻路成功的路径自动缓存，反向复用解决 NavMesh 缺口。
    /// 实测背景：白雾泽→广谋可走（玩家实测到达），广谋→白雾泽 NavMesh 断 36m——反向复用即可。
    /// 仅跟随线程访问（ComputeRoute 单线程），无需加锁。</summary>
    class CachedPath
    {
        public string Map = "";
        public FVector From;
        public FVector To;
        public List<FVector> Points = new();
        /// <summary>路径提示点（2026-08-18，Ctrl+P 组合路线用）："路径点索引:播报文本"。
        /// 如缝口 A 处 "12:此处钻入黄风庙双向石缝"——跟随走到该索引附近播报一次。
        /// 普通路线（Ctrl+S / bundled）为 null，完全不影响现有逻辑。</summary>
        public List<string>? Hints;
    }

    static readonly List<CachedPath> _pathCache = new();
    /// <summary>内置固定路线（2026-08-16）：随 mod 打包，清理/重装不丢。与运行时缓存分开存放，不参与落盘。</summary>
    static readonly List<CachedPath> _bundledPaths = new();
    const int CacheMax = 50;          // 缓存上限（防无限增长）
    const float CacheMatchCm = 5000f; // 起点/终点匹配半径 50m（2026-08-16：30→50，覆盖广谋Boss场地离NavMesh端点约37m的断口）
    const float TruncatedCm = 2500f;  // 路径终点离目标 >25m 视为截断（探针实测缺口 36-69m）

    /// <summary>缓存持久化路径（maps/path-cache.json，5 秒防抖；跨会话保留已验证可走路线）。</summary>
    static string CachePathFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "maps", "path-cache.json");
    /// <summary>内置路线文件（bundled-paths.json，随 mod 打包，与 path-cache.json 同格式）。</summary>
    static string BundledPathFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "bundled-paths.json");
    static long _lastCacheSaveMs;
    static bool _cacheLoaded;
    static bool _cacheLoadFailed;   // 加载失败标记（2026-08-18）：阻止后续 Save 用空/坏内存覆盖磁盘好数据
    static bool _bundledLoaded;

    /// <summary>mod 启动时加载历史缓存（2026-08-13：重启游戏后仍可用已验证路线）。
    /// 2026-08-18 保护：加载失败（文件损坏）时置 _cacheLoadFailed，SavePathCache 会拒绝落盘，
    /// 防止"读坏→内存空→Save 覆盖"循环把用户录的路线冲掉。</summary>
    public static void LoadPathCache()
    {
        if (_cacheLoaded) return;
        _cacheLoaded = true;
        try
        {
            var loaded = ParsePathFile(CachePathFile);
            _pathCache.AddRange(loaded);
            if (loaded.Count > 0) A11yLog.Info($"[路线跟随] 路径缓存加载: {loaded.Count} 条");
        }
        catch (Exception ex)
        {
            _cacheLoadFailed = true;
            A11yLog.Warning($"[路线跟随] 路径缓存加载失败（已禁止覆盖保存）: {ex.Message}");
        }
    }

    /// <summary>加载内置固定路线（2026-08-16）：随 mod 打包的已验证路线（如白雾泽↔广谋反向复用），
    /// 清理/重装/重开新档都不丢。与用户运行时缓存（Ctrl+S）分开存放，不参与落盘，防污染用户缓存。</summary>
    public static void LoadBundledPaths()
    {
        if (_bundledLoaded) return;
        _bundledLoaded = true;
        try
        {
            var loaded = ParsePathFile(BundledPathFile);
            _bundledPaths.AddRange(loaded);
            if (loaded.Count > 0) A11yLog.Info($"[路线跟随] 内置路径加载: {loaded.Count} 条");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 内置路径加载失败: {ex.Message}");
        }
    }

    /// <summary>解析路径文件（path-cache.json / bundled-paths.json 同格式）→ CachedPath 列表。</summary>
    static List<CachedPath> ParsePathFile(string filePath)
    {
        var result = new List<CachedPath>();
        if (!File.Exists(filePath)) return result;
        var text = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
        var p = new AreasData.JsonParser(text);
        var arr = p.ParseArray();
        foreach (var obj in arr)
        {
            if (obj is not Dictionary<string, object> od) continue;
            string map = "";
            FVector from = default, to = default;
            List<FVector>? pts = null;
            foreach (var kv in od)
            {
                switch (kv.Key)
                {
                    case "map": map = kv.Value as string ?? ""; break;
                    case "from":
                    case "to":
                        if (kv.Value is Dictionary<string, object> pd)
                        {
                            double x = 0, y = 0, z = 0;
                            foreach (var pk in pd)
                            {
                                switch (pk.Key)
                                {
                                    case "x": x = Num(pk.Value); break;
                                    case "y": y = Num(pk.Value); break;
                                    case "z": z = Num(pk.Value); break;
                                }
                            }
                            if (kv.Key == "from") from = new FVector((float)x, (float)y, (float)z);
                            else to = new FVector((float)x, (float)y, (float)z);
                        }
                        break;
                    case "points":
                        if (kv.Value is List<object> lp)
                        {
                            pts = new List<FVector>();
                            foreach (var pv in lp)
                            {
                                if (pv is not Dictionary<string, object> pd2) continue;
                                double x = 0, y = 0, z = 0;
                                foreach (var pk in pd2)
                                {
                                    switch (pk.Key)
                                    {
                                        case "x": x = Num(pk.Value); break;
                                        case "y": y = Num(pk.Value); break;
                                        case "z": z = Num(pk.Value); break;
                                    }
                                }
                                pts.Add(new FVector((float)x, (float)y, (float)z));
                            }
                        }
                        break;
                }
            }
            if (map == "" || pts == null || pts.Count < 3) continue;
            // 可选提示点（2026-08-18，组合路线用）
            List<string>? hints = null;
            if (od.TryGetValue("hints", out var hintsVal) && hintsVal is List<object> hintList)
            {
                hints = new List<string>();
                foreach (var hv in hintList)
                {
                    if (hv is string hs && !string.IsNullOrEmpty(hs)) hints.Add(hs);
                }
                if (hints.Count == 0) hints = null;
            }
            result.Add(new CachedPath { Map = map, From = from, To = to, Points = pts, Hints = hints });
        }
        return result;
    }

    /// <summary>
    /// 计算路线：优先 NavMesh 实时寻路（FindPathToLocation），失败或截断时查路径缓存（2026-08-13），
    /// 返回 false = 无路径。
    /// </summary>
    static bool ComputeRoute(FVector origin)
    {
        var goal = new FVector(_goalX, _goalY, _goalZ);
        var newPath = ComputePathOnly(origin, goal, out string mode);
        bool usedCache = false;
        if (newPath == null || newPath.Count < 2)
        {
            // NavMesh 失败 → 路径缓存兜底（反向复用已验证可走路径）
            if (TryCacheRoute(origin, goal, out var cachePath, out var cacheHints))
            {
                newPath = cachePath;
                _lastCacheHints = cacheHints;
                usedCache = true;
                A11yLog.Warning($"[路线跟随] NavMesh 无路径，用缓存路线{(cacheHints != null ? "(组合路线)" : "")}");
            }
            else if (TryBackupGoal(origin, ref goal, out var bkPath))
            {
                // 2026-08-14：主坐标（Boss 实测活动区，水面/崖下）NavMesh 不可达时，
                // 换备用坐标（areas.json 岸边点）重试——目标已切到备用坐标（到达判定跟随）
                newPath = bkPath;
                A11yLog.Warning($"[路线跟随] 主坐标不可达，备用坐标重试成功，目标切换到备用位置");
            }
            else
            {
                // 排队式（2026-08-10 修复）：打断式会掐掉刚播的"已锁定，XX，方位，距离"尾句
                SpeakNoPath(origin, goal);
                A11yLog.Warning($"[路线跟随] 无路径（NavMesh 寻路失败，且无缓存路线/备用坐标）");
                return false;
            }
        }
        else
        {
            // NavMesh 有路径但截断（终点离目标 >25m）→ 查缓存，命中则替换
            float endGap = DistanceCm(newPath[newPath.Count - 1], goal);
            if (endGap > TruncatedCm)
            {
                if (TryCacheRoute(origin, goal, out var cachePath, out var cacheHints))
                {
                    A11yLog.Warning($"[路线跟随] NavMesh 路径截断(终点距目标{endGap / 100f:F0}m)，用缓存路线替换{(cacheHints != null ? "(组合路线)" : "")}");
                    newPath = cachePath;
                    _lastCacheHints = cacheHints;
                    usedCache = true;
                }
            }
        }
        if (usedCache)
        {
            // 语音确认（2026-08-13）：排队式不掐起步播报
            A11yTolk.Speak("沿上次走过的路线", interrupt: false);
            // 缓存路径起点可能离玩家 40m+（如广谋→白雾泽反向：路径起点在玩家 45m 外）——
            // 直接判偏离会误报"离路线太远"停止。把玩家当前位置拼为虚拟起点（限 80m），
            // 第一段直线引导进入路线，导航从脚下开始（2026-08-13）。
            try
            {
                float startGap = DistanceCm(origin, newPath[0]);
                if (startGap > 2500 && startGap <= 8000)
                {
                    newPath.Insert(0, origin);
                    A11yLog.Warning($"[路线跟随] 缓存路径起点距玩家 {startGap / 100f:F0}m，虚拟起点拼接");
                    A11yTolk.Speak($"前方{startGap / 100f:F0}米直走，进入路线", interrupt: false);
                }
            }
            catch { }
        }

        // 建累计距离
        _path = newPath;
        // 提示点：仅缓存路径带 hints 时保留（组合路线专用，2026-08-18）；
        // NavMesh 实时 / 备用坐标路径无 hints，清空防残留。
        _pathHints = null;
        if (usedCache && _lastCacheHints != null)
        {
            _pathHints = _lastCacheHints;
            _lastCacheHints = null;
        }
        _lastHintSpoken = -1;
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
        UpdateNarrowZones();   // 路线变了 → 重算窄段区间（2026-08-19）
        return true;
    }

    /// <summary>
    /// 手动记录当前导航路径到缓存（2026-08-13，Ctrl+S）：自动记录已按用户要求移除——
    /// 重规划/测试会产生大量重复路径占满缓存（实测 13 条里 9 条垃圾）。只记玩家确认有价值的路线。
    /// 去重：起点/终点 30m 内已有同向路径则不重复存。
    /// </summary>
    public static void SaveCurrentPath()
    {
        lock (Lock)
        {
            if (!_running || _path.Count < 3)
            {
                A11yTolk.Speak("没有可保存的路线，请先导航一次", interrupt: true);
                return;
            }
            var from = _path[0];
            var to = _path[_path.Count - 1];
            foreach (var cp in _pathCache)
            {
                if (cp.Map != GameState.CurrentMapName) continue;
                if (DistanceCm(from, cp.From) < CacheMatchCm && DistanceCm(to, cp.To) < CacheMatchCm)
                {
                    A11yTolk.Speak("这条路线已经记录过了", interrupt: true);
                    return;
                }
            }
            if (_pathCache.Count >= CacheMax) _pathCache.RemoveAt(0);
            _pathCache.Add(new CachedPath
            {
                Map = GameState.CurrentMapName,
                From = from,
                To = to,
                Points = new List<FVector>(_path),
            });
            SavePathCache(force: true);
            A11yTolk.Speak($"路线已记录，共{_path.Count}个点", interrupt: true);
            A11yLog.Info($"[路线跟随] 手动记录路线: ({from.X:F0},{from.Y:F0})->({to.X:F0},{to.Y:F0})");
        }
    }

    /// <summary>缓存落盘（防抖；mod 卸载时 force=true 兜底保存）。
    /// 2026-08-18 保护：加载失败（_cacheLoadFailed）时不落盘，防"空/坏内存覆盖磁盘好数据"。</summary>
    public static void SavePathCache(bool force = false)
    {
        if (_cacheLoadFailed)
        {
            if (force) A11yLog.Warning("[路线跟随] 缓存加载失败，已跳过保存（保护磁盘数据）");
            return;
        }
        long now = Environment.TickCount;
        if (!force && now - _lastCacheSaveMs < 5000) return;
        _lastCacheSaveMs = now;
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("[\n");
            bool first = true;
            foreach (var cp in _pathCache)
            {
                if (!first) sb.Append(",\n");
                first = false;
                sb.Append("  {\"map\":\"").Append(cp.Map).Append("\",\"from\":{\"x\":")
                  .Append(cp.From.X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"y\":")
                  .Append(cp.From.Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"z\":")
                  .Append(cp.From.Z.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append("},\"to\":{\"x\":")
                  .Append(cp.To.X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"y\":")
                  .Append(cp.To.Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"z\":")
                  .Append(cp.To.Z.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append("},\"points\":[");
                bool firstPt = true;
                foreach (var pt in cp.Points)
                {
                    if (!firstPt) sb.Append(',');
                    firstPt = false;
                    sb.Append("{\"x\":").Append(pt.X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture))
                      .Append(",\"y\":").Append(pt.Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture))
                      .Append(",\"z\":").Append(pt.Z.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append('}');
                }
                sb.Append("]");
                // 2026-08-18 修复：hints 必须写进路线对象内部，紧跟在 points 之后，最后才关对象。
                // 旧代码先写 "}" 把对象关了，hints 挂到顶层数组外面 → 整个文件变坏 JSON（实测"数组预期逗号,位置1711"）。
                if (cp.Hints != null && cp.Hints.Count > 0)
                {
                    sb.Append(",\"hints\":[");
                    for (int i = 0; i < cp.Hints.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append('"').Append(cp.Hints[i]).Append('"');
                    }
                    sb.Append(']');
                }
                sb.Append('}');
            }
            sb.Append("\n]\n");
            var dir = Path.GetDirectoryName(CachePathFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // 2026-08-18：用无 BOM 的 UTF8 写（带 BOM 会被 JsonParser 解析失败——已加 BOM 跳过兜底，
            // 但写入侧不留 BOM 更干净）
            var noBom = new System.Text.UTF8Encoding(false);
            File.WriteAllText(CachePathFile, sb.ToString(), noBom);
            A11yLog.Debug($"[路线跟随] 路径缓存已保存: {_pathCache.Count} 条");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 路径缓存保存失败: {ex.Message}");
        }
    }

    static long Num(object v)
    {
        if (v is long l) return l;
        if (v is double d) return (long)d;
        if (v is int i) return i;
        return 0;
    }

    /// <summary>路径缓存匹配（2026-08-13）：起点/终点与缓存路径两端 50m 内命中即复用（正向/反向）。
    /// 同时查运行时缓存（Ctrl+S）与内置固定路线（bundled-paths.json）。多条命中取最短。返回 false = 无匹配。
    /// 2026-08-18：命中路线的提示点（组合路线）经 out hints 带出。反向时提示索引需逆序换算。</summary>
    static bool TryCacheRoute(FVector origin, FVector goal, out List<FVector> path, out List<string>? hints)
    {
        path = new List<FVector>();
        hints = null;
        List<FVector>? best = null;
        double bestLen = double.MaxValue;
        bool bestReverse = false;
        foreach (var cp in _pathCache.Concat(_bundledPaths))
        {
            if (cp.Map != GameState.CurrentMapName) continue;
            bool reverse;
            if (DistanceCm(origin, cp.From) <= CacheMatchCm && DistanceCm(goal, cp.To) <= CacheMatchCm)
                reverse = false;
            else if (DistanceCm(origin, cp.To) <= CacheMatchCm && DistanceCm(goal, cp.From) <= CacheMatchCm)
                reverse = true;
            else
                continue;
            double len = 0;
            for (int i = 1; i < cp.Points.Count; i++)
                len += DistanceCm(cp.Points[i - 1], cp.Points[i]);
            if (len < bestLen)
            {
                bestLen = len;
                best = new List<FVector>(cp.Points);
                // 2026-08-19 修复（回归）：a428009 加提示点时误删了反转——反向导航从此拿到
                // 正向存储路径，终点/方向全错（实测日志"路线角=-66°"背对目标）。恢复反转。
                if (reverse) best.Reverse();
                bestReverse = reverse;
            }
        }
        if (best == null || best.Count < 2) return false;
        path = best;
        // 带出提示点：反向拼接时把"段内索引"映射到反转后的新索引
        foreach (var cp in _pathCache.Concat(_bundledPaths))
        {
            if (cp.Map != GameState.CurrentMapName || cp.Hints == null || cp.Hints.Count == 0) continue;
            bool reverse;
            if (DistanceCm(origin, cp.From) <= CacheMatchCm && DistanceCm(goal, cp.To) <= CacheMatchCm)
                reverse = false;
            else if (DistanceCm(origin, cp.To) <= CacheMatchCm && DistanceCm(goal, cp.From) <= CacheMatchCm)
                reverse = true;
            else
                continue;
            if (cp.Points.Count != best.Count) continue;
            // 确认是同一路径（比较首点）
            float d0 = DistanceCm(cp.Points[0], bestReverse ? best[best.Count - 1] : best[0]);
            if (d0 > 100f) continue;
            var h = new List<string>();
            // 先解析全部提示（索引,文本）
            var parsed = new List<(int idx, string txt)>();
            foreach (var hint in cp.Hints)
            {
                int idx = Num(hint.Split(':')[0]) is long l ? (int)l : 0;
                string txt = hint.Contains(':') ? hint.Substring(hint.IndexOf(':') + 1) : hint;
                if (idx < 0 || idx >= cp.Points.Count) continue;
                parsed.Add((idx, txt));
            }
            if (!reverse)
            {
                foreach (var p in parsed) h.Add($"{p.idx}:{p.txt}");
            }
            else
            {
                // 反向：物理端口索引镜像（Count-1-idx），且文本按相遇顺序交换——
                // "此处钻入"这类提示随行走方向绑定端口，反向时先到的原"钻出"口才是钻入口
                // （实测盲走：若不交换，反向先喊"已钻出"，玩家在入口被误导）。
                for (int j = 0; j < parsed.Count; j++)
                {
                    int src = parsed.Count - 1 - j;
                    int newIdx = cp.Points.Count - 1 - parsed[src].idx;
                    h.Add($"{newIdx}:{parsed[j].txt}");
                }
            }
            hints = h;
            break;
        }
        return true;
    }

    /// <summary>
    /// 备用坐标重试（2026-08-14）：主坐标（Boss 实测活动区，水面/崖下）NavMesh 不可达时，
    /// 换备用坐标（areas.json 社区坐标，常在岸边可到达处）再寻路一次。成功后把导航目标切到
    /// 备用坐标——到达/偏离/进度判定全部跟随新目标。一次性：用完即清，防重试循环。
    /// 返回 true = 备用寻路成功（path 为备用路径，goal 已切到备用坐标）。
    /// </summary>
    static bool TryBackupGoal(FVector origin, ref FVector goal, out List<FVector> path)
    {
        path = new List<FVector>();
        if (!_backupGoal.HasValue) return false;
        var bk = _backupGoal.Value;
        _backupGoal = null;   // 一次性（无论成败）
        // 与主坐标几乎相同（<1m）：没有重试意义
        if (Math.Abs(bk.X - goal.X) < 100 && Math.Abs(bk.Y - goal.Y) < 100 && Math.Abs(bk.Z - goal.Z) < 100)
            return false;
        var retry = ComputePathOnly(origin, bk, out _);
        if (retry == null || retry.Count < 2) return false;
        _goalX = bk.X; _goalY = bk.Y; _goalZ = bk.Z;
        goal = bk;
        path = retry;
        // 排队式（不掐"已锁定，XX，方位，距离"尾句，2026-08-10 同款）
        A11yTolk.Speak("主目标不可达，改用备用位置", false);
        return true;
    }

    /// <summary>无路径播报（2026-08-14 增强）：带目标大致方位/距离——盲人至少能判断往哪边走
    /// （如湖心 Boss：沿湖绕到对岸）。</summary>
    static void SpeakNoPath(FVector origin, FVector goal)
    {
        try
        {
            double az = 0;
            FThreading.RunOnGameThread(() => az = EnvironmentScanner.RecalcAzimuth(goal));
            double dx = goal.X - origin.X, dy = goal.Y - origin.Y;
            double distM = Math.Sqrt(dx * dx + dy * dy) / 100.0;
            var dirWord = EnvironmentScanner.AzimuthToWord(az);
            A11yTolk.Speak($"到{_targetName}没有可走路径，目标大致在{dirWord}{distM:F0}米", false);
        }
        catch
        {
            A11yTolk.Speak($"到{_targetName}没有可走路径", false);
        }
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
    static bool AnnounceTurn(int near, float walked, float remaining)
    {
        if (Environment.TickCount - _startTick < 3000) return false;
        for (int i = Math.Max(near, 1); i < _path.Count - 1; i++)
        {
            double d0 = SegAngle(i - 1);
            double d1 = SegAngle(i);
            double delta = NormalizeDeg(d1 - d0);
            if (Math.Abs(delta) > 30.0)
            {
                float turnDist = _cumCm[i] - walked;
                // 2026-08-12（实测日志定位）：弯道已在身后（turnDist<0）时原逻辑直接 return false——
                // 前一个弯道播报完、玩家越过它之后，扫描卡死在"已越过"的弯上，后续急弯（含
                // 162° 回头弯）永远轮不到播报 → 玩家盲走撞弯，方向引导在弯心来回横跳。
                // 越过即 continue，继续找下一个弯道。
                if (turnDist < 0) continue;
                // >=0 而非 >0（2026-08-11 修复）：玩家正好站在弯道点（0m）时原判定跳过，
                // 下一轮已越过变负数 → "到点左转/右转"永远丢失。0m 也按到点播。
                if (turnDist < TurnAheadCm)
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

    /// <summary>组合路线提示点播放（2026-08-18，Ctrl+P 拼缝路线用）：
    /// 走到提示索引附近（20m）播报一次；全部提示点都离开 30m 后复位（走过头返回可重播，防错过）。
    /// 如"此处钻入黄风庙双向石缝，钻出后继续"。</summary>
    static void CheckPathHints(FVector pos, bool hasPos)
    {
        try
        {
            if (!hasPos || _pathHints == null || _path.Count < 2) return;

            bool anyNear = false;
            for (int i = 0; i < _pathHints.Count; i++)
            {
                var hint = _pathHints[i];
                if (string.IsNullOrEmpty(hint)) continue;
                int sep = hint.IndexOf(':');
                if (sep <= 0) continue;
                if (!int.TryParse(hint.Substring(0, sep), out int idx)) continue;
                if (idx < 0 || idx >= _path.Count) continue;
                double dx = _path[idx].X - pos.X, dy = _path[idx].Y - pos.Y;
                double distM = Math.Sqrt(dx * dx + dy * dy) / 100.0;
                if (distM <= 25.0) anyNear = true;
                if (distM > 20.0) continue;
                if (_lastHintSpoken == i) continue;   // 该提示未离开再去重窗口前不重复
                _lastHintSpoken = i;
                string txt = hint.Substring(sep + 1);
                A11yLog.Info($"[路线跟随] 组合提示({idx}): {txt}");
                A11yTolk.Speak(txt, interrupt: true);
            }
            // 全部提示都远离（>25m）→ 复位去重，下次靠近可重播
            if (!anyNear) _lastHintSpoken = -1;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 组合提示异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static float DistanceCm(FVector a, FVector b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return (float)Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>窄段区间计算（2026-08-19）：把本图用户"窄段起/终"标记投影到当前导航路线上，
    /// 在路线上的相邻投影索引成对组成窄段区间（按寻路顺序，起终方向自适应——反向导航也能算对）。
    /// 标记离路线 >30m 视为不在本路线上，忽略。路线每次重算（初/重规划）都会刷新。</summary>
    static void UpdateNarrowZones()
    {
        _narrowZones.Clear();
        _narrowActiveZone = -1;
        _narrowApproachedZone = -2;
        try
        {
            if (_path.Count < 4 || GameState.CurrentMapName == "") return;
            var marks = new List<RouteMarks.NarrowMarkRef>();
            RouteMarks.CollectNarrowMarks(marks);
            if (marks.Count < 2) return;

            // 每个标记投影到路线上最近点（记录距离+索引）
            var proj = new List<(float dist, int idx)>();
            foreach (var m in marks)
            {
                int idx = NearestIndex(m.Pos);
                float d = DistanceCm(_path[idx], m.Pos) / 100.0f;
                if (d < 30f) proj.Add((d, idx));
            }
            if (proj.Count < 2) return;
            proj.Sort((a, b) => a.idx.CompareTo(b.idx));

            // 相邻投影成对成区段（起→终 或 终→起都能配对；起终由用户先打起点后打终点，
            // 反向导航时两者索引顺序仍相邻——按邻对组合即可，不依赖起终语义）
            for (int i = 0; i + 1 < proj.Count; i += 2)
            {
                int a = proj[i].idx, b = proj[i + 1].idx;
                if (a > b) { int t = a; a = b; b = t; }
                if (b - a >= 2)
                    _narrowZones.Add((a, b));
            }
            if (_narrowZones.Count > 0)
                A11yLog.Info($"[路线跟随] 窄段区间: {_narrowZones.Count} 段 (路线点 {string.Join(" / ", _narrowZones.Select(z => $"{z.start}-{z.end}"))})");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 窄段区间计算异常: {ex.Message}");
        }
    }

    /// <summary>窄段状态维护（2026-08-19，跟随线程每轮调用）：只负责两件事——
    /// ① 接近下一窄段 20m 内播报一次"前方X米进入窄段"；② 进出窄段时翻转 _narrowActiveZone（供
    /// 上键短按自动切换功能）、播"已通过窄段"。
    /// 不再持续放滴答/自动纠偏（用户要求"太吵→改手动触发"，2026-08-19）。
    /// 返回 true = 当前在窄段内（调用方抑制常规转弯/进度播报，保持安静）。</summary>
    static bool NarrowGuidance(int near, float walked)
    {
        try
        {
            if (_narrowZones.Count == 0) return false;

            // 当前所在窄段
            int active = -1;
            for (int i = 0; i < _narrowZones.Count; i++)
            {
                if (near >= _narrowZones[i].start && near <= _narrowZones[i].end) { active = i; break; }
            }

            // 接近预告（只照顾"前方最近一段"）
            if (active < 0)
            {
                for (int i = 0; i < _narrowZones.Count; i++)
                {
                    if (_narrowZones[i].start > near && _narrowZones[i].start < _path.Count)
                    {
                        float dist = _cumCm[_narrowZones[i].start] - walked;
                        if (dist > 0 && dist <= 2000f && _narrowApproachedZone != i)
                        {
                            _narrowApproachedZone = i;
                            A11yTolk.Speak($"前方{dist / 100f:F0}米进入窄段，此后短按上键播精确转向", interrupt: true);
                            A11yLog.Info($"[路线跟随] 窄段接近提醒: 前方{dist / 100f:F0}m");
                        }
                        break;
                    }
                }
            }

            // 不在窄段
            if (active < 0)
            {
                // 刚从窄段出来 → 播报通过（上键功能随即恢复正常方位）
                if (_narrowActiveZone >= 0)
                {
                    _narrowActiveZone = -1;
                    A11yTolk.Speak("已通过窄段，短按上键恢复正常方位", interrupt: false);
                    A11yLog.Info("[路线跟随] 已通过窄段");
                }
                return false;
            }

            // 首次进入窄段
            if (_narrowActiveZone != active)
            {
                _narrowActiveZone = active;
                A11yLog.Info($"[路线跟随] 进入窄段 {active} (路线点 {_narrowZones[active].start}-{_narrowZones[active].end})");
            }
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 窄段状态异常: {ex.Message}");
            return _narrowActiveZone >= 0;
        }
    }

    /// <summary>沿路线取离起点累计距离 targetCm 处的插值点（世界坐标）。ok=false 表示超长失败。</summary>
    static FVector PointAlongPath(float targetCm, out bool ok)
    {
        ok = false;
        if (_path.Count < 2) return default;
        int i = 0;
        while (i < _path.Count - 2 && _cumCm[i + 1] < targetCm) i++;
        if (i >= _path.Count - 1) return _path[_path.Count - 1];   // 已到尾点，直接返回（不置 ok）
        float a = _cumCm[i], b = _cumCm[i + 1];
        float t = (b > a) ? (targetCm - a) / (b - a) : 0f;
        if (t < 0) t = 0;
        if (t > 1) t = 1;
        ok = true;
        return new FVector(
            _path[i].X + (_path[i + 1].X - _path[i].X) * t,
            _path[i].Y + (_path[i + 1].Y - _path[i].Y) * t,
            _path[i].Z + (_path[i + 1].Z - _path[i].Z) * t);
    }
}
