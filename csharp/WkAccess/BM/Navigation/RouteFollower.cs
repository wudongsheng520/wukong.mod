using System.Collections.Generic;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;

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
///   起步播报目标名+全长+方向；弯道提前 15m 播报左转/右转（15-30° 小弯到点播"稍左/稍右"）；
///   每 50m 播报剩余距离；偏离路线 >40m 自动重规划；到达 <8m 播报完成。轮询 600ms。
/// 2026-08-16（第二章复杂地形实测）：方向词/进度方向改看"路径前方 10 米"视线点（AimIndex，
///   45°+ 急弯视线截止）——路径本身绕墙走，看远点=提前拐弯，不再顶墙磨墙。
/// 自动寻路（右十字长按开关，2026-08-16 实测驱动 Unit_Player_Wukong_C / BGUCharacterMovementComponent）：
///   导航中模组代替玩家每 20ms 注入"前进"移动输入（AddMovementInput bForce），镜头朝路径前方 3 米
///   的节点自动转向（追节点：目标永远是前方实点，杜绝视线点退化导致的墙角打转）；
///   推任意摇杆直接退出自动寻路（右十字长按可重开）；卡住 1.6 秒自动跳，连跳两次仍不动则停止并播报。
///   自动寻路期间方向词静音、进度 100m 一报。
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

    const float TurnAheadCm = 1500f;    // 弯道提前 15m 播报
    const float TurnNowCm = 300f;       // 弯道到点 3m 内播"左转/右转"
    const float OffRouteCm = 4000f;     // 偏离 40m 重规划
    const float ArriveCm = 800f;        // 到达 8m
    const int ProgressStepM = 50;       // 每 50m 播报进度
    const int MaxEndReplans = 3;        // 截断续航最多重规划次数（2026-08-15）
    const float EndReplanProgressCm = 500f; // 续航重规划后终点需比旧终点前进 5m 才算有进展（2026-08-15）

    // ── 2026-08-16 第二章复杂地形绕墙引导 ──
    const float AimLookaheadCm = 1000f;    // 方向词/自动转向看路径前方 10 米（提前绕墙）
    const double AimSharpDeg = 45.0;       // 前方 45°+ 急弯视线截止（急弯交弯道播报，防回头弯横跳）
    const double TurnSlightDeg = 15.0;     // 15-30° 小弯也播（"稍左/稍右"，仅到点档）
    const int SlightTurnGapMs = 4000;      // 小弯到点播报最小间隔（密集弧线防刷屏）
    static long _lastSlightTick;           // 上次"稍左/稍右"播报时间

    // ── 2026-08-16 自动寻路（右十字长按开关，替代自动转向）──
    const int AutoWalkTickMs = 20;            // 驱动步进（50Hz 注入移动输入 + 转向）
    const float AutoWalkLookaheadCm = 300f;   // 转向目标 = 路径前方 3 米的节点（追节点）
    const double AutoWalkDegPerSec = 180.0;   // 最大转向速度（度/秒）
    const double AutoWalkDeadZoneDeg = 1.0;   // 误差 <1° 不转（防抖动）
    const float AutoWalkStuckDistCm = 40f;    // 1.6 秒内前进 <40cm 判卡住
    const int AutoWalkStuckTicks = 80;        // 卡住检测节拍 = 80×20ms = 1.6 秒
    const int AutoWalkJumpMax = 2;            // 最多连跳次数，仍不动则停止
    static volatile bool _autoWalk;           // 自动寻路开关（跨导航保持，XInputPoller 长按右十字切换）
    static FVector? _stuckRef;                // 卡住检测参照点（仅游戏线程读写）
    static int _stuckTick;                    // 卡住检测节拍计数（仅游戏线程读写）
    static int _jumpCount;                    // 连续跳跃计数（仅游戏线程读写）
    static bool _jumpMissingLogged;           // Jump 方法缺失只记一次日志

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
            if (_autoWalk)
            {
                A11yTolk.Speak("自动寻路中，方向由模组控制", true);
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
            // 2026-08-16（第二章复杂地形）：方向词看路径"前方 10 米"视线点（AimIndex）——
            // 路径本身绕墙走，看远点=提前拐弯，墙根前不再报"直行"让盲人顶墙磨墙。
            // 45°+ 急弯视线截止：回头弯前方向不横跳（2026-08-12 修复保持），急弯交弯道两级播报。
            int aim = AimIndex(near, _cumCm[near], pos);
            double aimAng = AimAngle(aim, near, pos);
            double rel = NormalizeDeg(aimAng - yaw);   // 路线相对相机：正=路线在相机顺时针方向（右侧），应向右转

            string word = HeadingToWord(rel);
            A11yLog.Info($"[路线跟随] 朝向引导: 前方10米角={aimAng:F0}° 相机={yaw:F0}° 相对={rel:F0}° -> {word}");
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

    /// <summary>
    /// 自动寻路开关（2026-08-16，右十字长按切换，XInputPoller 游戏线程调用，替代自动转向）：
    /// 开启后导航中模组每 20ms 注入"前进"移动输入并自动转向，玩家不用碰摇杆；
    /// 推任意摇杆直接退出（右十字长按可重开）。开关跨导航保持；无导航时开启仅提示、导航开始后生效。
    /// </summary>
    public static void ToggleAutoWalk()
    {
        _autoWalk = !_autoWalk;
        if (_autoWalk)
        {
            XInputPoller.ConsumeMoveStickTouched();   // 清掉开启前的旧拨杆（防一开就误退出，2026-08-16）
            XInputPoller.ConsumeLeftStickTouched();
            _stuckRef = null;
            _stuckTick = 0;
            _jumpCount = 0;
            A11yTolk.Speak(_running ? "自动寻路开启，站稳别动，动摇杆退出" : "自动寻路开启，开始导航后生效", true);
        }
        else
            A11yTolk.Speak("自动寻路关闭", true);
        A11yLog.Info($"[路线跟随] 自动寻路: {(_autoWalk ? "开" : "关")}");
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
            _backupGoal = null;   // 备用坐标一次性（2026-08-14）
        }
        SavePathCache(force: true);   // 缓存落盘兜底（2026-08-13）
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
            _lastSlightTick = 0;   // 小弯播报间隔复位（2026-08-16）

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
                if (_autoWalk)
                {
                    // 自动寻路开启（2026-08-16）：方向词静音，起步只说目标+全长+操作提示
                    A11yTolk.Speak($"前往{_targetName}，全长{_totalCm / 100f:F0}米，自动寻路，请勿推动摇杆", interrupt: false);
                }
                else
                {
                    string word0 = AimWord(origin, yaw0, 0);
                    A11yTolk.Speak($"前往{_targetName}，全长{_totalCm / 100f:F0}米，{word0}直行", interrupt: false);
                }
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

                // 自动寻路（2026-08-16，替代自动转向）：每 20ms 注入"前进"移动输入并朝路径前方
                // 3 米节点转向；推任意摇杆退出、卡住自动跳（AutoWalkTick 内守卫）。
                if (_autoWalk) AutoWalkTick();

                // 弯道/进度播报（起步播报已在寻路后立即执行）
                // 同轮不互掐（2026-08-10 修复）：弯道指令时效性最强，
                // 本轮播过弯道则跳过进度播报，否则两个打断式连发会互吞
                if (!AnnounceTurn(near, walked, remaining))
                    AnnounceProgress(remaining, pos, yaw, near);

                Thread.Sleep(_autoWalk ? AutoWalkTickMs : 600);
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
    static bool _bundledLoaded;

    /// <summary>mod 启动时加载历史缓存（2026-08-13：重启游戏后仍可用已验证路线）。</summary>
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
            A11yLog.Warning($"[路线跟随] 路径缓存加载失败: {ex.Message}");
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
            result.Add(new CachedPath { Map = map, From = from, To = to, Points = pts });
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
            if (TryCacheRoute(origin, goal, out var cachePath))
            {
                newPath = cachePath;
                usedCache = true;
                A11yLog.Warning($"[路线跟随] NavMesh 无路径，用缓存路线");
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
                if (TryCacheRoute(origin, goal, out var cachePath))
                {
                    A11yLog.Warning($"[路线跟随] NavMesh 路径截断(终点距目标{endGap / 100f:F0}m)，用缓存路线替换");
                    newPath = cachePath;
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

    /// <summary>缓存落盘（防抖；mod 卸载时 force=true 兜底保存）。</summary>
    public static void SavePathCache(bool force = false)
    {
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
                sb.Append("]}");
            }
            sb.Append("\n]\n");
            var dir = Path.GetDirectoryName(CachePathFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(CachePathFile, sb.ToString(), System.Text.Encoding.UTF8);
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
    /// 同时查运行时缓存（Ctrl+S）与内置固定路线（bundled-paths.json）。多条命中取最短。返回 false = 无匹配。</summary>
    static bool TryCacheRoute(FVector origin, FVector goal, out List<FVector> path)
    {
        path = new List<FVector>();
        List<FVector>? best = null;
        double bestLen = double.MaxValue;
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
                if (reverse) best.Reverse();
            }
        }
        if (best == null || best.Count < 2) return false;
        path = best;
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
    /// 弯道播报（两级）：从当前位置向后找第一个方向变化 &gt;15° 的弯道（2026-08-16 起小弯也算）——
    /// ①急弯（&gt;30°）距弯道 15m 内播"前方X米左转/右转"（每弯道一次）；②进入 3m 内播"左转/右转"（到点提醒，每弯道一次）。
    /// 小弯（15-30°）仅到点播"稍左/稍右"，且 4 秒间隔防密集弧线刷屏。
    /// 起步后 3 秒内静默（防"前方X米转弯"掐断起步播报；600ms 轮询会自然补报）。
    /// 返回 true = 本轮已发出弯道播报（调用方应跳过同轮进度播报，防两个打断式互吞，2026-08-10）。
    /// </summary>
    static bool AnnounceTurn(int near, float walked, float remaining)
    {
        if (_autoWalk) return false;   // 自动寻路中方向词静音（模组自己走，2026-08-16）
        if (Environment.TickCount - _startTick < 3000) return false;
        for (int i = Math.Max(near, 1); i < _path.Count - 1; i++)
        {
            double d0 = SegAngle(i - 1);
            double d1 = SegAngle(i);
            double delta = NormalizeDeg(d1 - d0);
            double absDelta = Math.Abs(delta);
            if (absDelta > TurnSlightDeg)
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
                    // delta>0 = 路径顺时针偏转 = 向右转（与 yaw 顺时针坐标系一致）。
                    // 15-30° 小弯（2026-08-16 第二章绕墙弧线）播"稍左/稍右"，仅到点档——
                    // 无提前档，防止绕墙连续弧线段连发刷屏。
                    bool sharp = absDelta > 30.0;
                    string dir = sharp ? (delta > 0 ? "右转" : "左转")
                                       : (delta > 0 ? "稍右" : "稍左");
                    if (turnDist < TurnNowCm)
                    {
                        // ② 到点：3m 内播（每弯道一次，防重复）；小弯加时间间隔防密集弧线刷屏
                        if (_lastAnnouncedTurnNow != i &&
                            (sharp || Environment.TickCount - _lastSlightTick > SlightTurnGapMs))
                        {
                            _lastAnnouncedTurnNow = i;
                            if (!sharp) _lastSlightTick = Environment.TickCount;
                            A11yTolk.Speak(dir, true);
                            A11yLog.Info($"[路线跟随] 弯道到点: 点{i} {dir} 距离={turnDist / 100f:F1}m");
                            return true;
                        }
                    }
                    else if (sharp && _lastAnnouncedTurn != i)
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

    /// <summary>进度播报：每 50m 报剩余距离 + 当前方向（看前方 10 米视线点，2026-08-16）；
    /// 自动寻路中稀疏到每 100m（模组自己走，少说话）。</summary>
    static void AnnounceProgress(float remaining, FVector pos, double yaw, int near)
    {
        int stepM = _autoWalk ? 100 : ProgressStepM;
        int bucket = (int)(remaining / (stepM * 100f)) * stepM;
        if (bucket < _lastProgressM - stepM + 1 && bucket > 0)
        {
            _lastProgressM = bucket;
            string word = AimWord(pos, yaw, near);
            A11yTolk.Speak($"剩余{bucket}米，{word}", true);
            A11yLog.Info($"[路线跟随] 进度: 剩余{bucket}m");
        }
    }

    /// <summary>
    /// 自动寻路单步（跟随线程调用，内部切游戏线程，2026-08-16 替代自动转向）：
    /// ①转向：朝路径前方 3 米节点转（追节点，目标永远是前方实点），每步最多 AutoWalkDegPerSec×步进；
    /// ②移动：按控制旋转 yaw 注入前进（AddMovementInput bForce，50Hz，实测驱动 BGUCharacterMovementComponent）；
    /// ③卡住：1.6 秒前进 <40cm 自动跳（ACharacter::Jump），连跳 2 次仍不动 → 停止自动寻路并播报。
    /// 守卫：菜单打开/输入页面/教学图/非游戏内时不动；推任意摇杆（玩家接管）→ 直接退出（右十字长按可重开）。
    /// 只改 yaw：保留玩家自己调的俯仰。控制旋转直接决定移动方向，不吃视觉镜头平滑。
    /// </summary>
    static void AutoWalkTick()
    {
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    if (!_autoWalk || !_running) return;
                    if (!GameState.IsInGame || NavMenu.CurrentMode == NavMenu.Mode.Selecting ||
                        GameState.IsTutorialMap || EnvironmentScanSpeaker.IsInputPageBlocked())
                    {
                        XInputPoller.ConsumeMoveStickTouched();   // 停摆期间的拨杆不算（防恢复后误退出）
                        XInputPoller.ConsumeLeftStickTouched();
                        return;
                    }
                    // 推任意摇杆 = 玩家接管：直接退出自动寻路（2026-08-16；左摇杆=想自己走，
                    // 右摇杆=想自己看，锁存检测保证快速拨杆不漏，右十字长按可重开）
                    if (XInputPoller.ConsumeMoveStickTouched() || XInputPoller.ConsumeLeftStickTouched())
                    {
                        _autoWalk = false;
                        A11yTolk.Speak("摇杆接管，自动寻路退出", true);
                        A11yLog.Info("[路线跟随] 摇杆接管，自动寻路退出");
                        return;
                    }

                    var player = WkUtils.GetControlledPawn();
                    if (player == null || player.IsDestroyed) return;
                    var pos = player.GetActorLocation();
                    if (_path.Count < 2) return;

                    var controller = UGSE_EngineFuncLib.GetFirstLocalPlayerController(WkUtils.GetWorld());
                    if (controller == null) return;
                    var rot = controller.GetControlRotation();

                    // ① 转向：追路径前方 3 米的节点（节点永远在玩家前方，杜绝视线点退化墙角打转）
                    int near = NearestIndex(pos);
                    float walked = _cumCm[near];
                    int tgt = near;
                    while (tgt < _path.Count - 1 && _cumCm[tgt + 1] - walked <= AutoWalkLookaheadCm) tgt++;
                    double target;
                    if (tgt == near)
                    {
                        target = tgt < _path.Count - 1
                            ? Math.Atan2(_path[tgt + 1].Y - pos.Y, _path[tgt + 1].X - pos.X) * 180.0 / Math.PI
                            : SegAngle(near);
                    }
                    else
                    {
                        target = Math.Atan2(_path[tgt].Y - pos.Y, _path[tgt].X - pos.X) * 180.0 / Math.PI;
                    }
                    double delta = NormalizeDeg(target - rot.Yaw);
                    double dirYaw = rot.Yaw;
                    if (Math.Abs(delta) > AutoWalkDeadZoneDeg)
                    {
                        double step = AutoWalkDegPerSec * (AutoWalkTickMs / 1000.0);
                        dirYaw = rot.Yaw + Math.Max(-step, Math.Min(step, delta));
                        controller.SetControlRotation(new FRotator(rot.Pitch, dirYaw, rot.Roll));
                    }

                    // ② 移动：朝控制旋转 yaw 水平注入"前进"（bForce=true，游戏自带重力）
                    double rad = dirYaw * Math.PI / 180.0;
                    var dir = new FVector((float)Math.Cos(rad), (float)Math.Sin(rad), 0f);
                    player.AddMovementInput(dir, 1.0f, true);

                    // ③ 卡住检测：每 1.6 秒查前进距离；<40cm 判卡 → 跳，连跳 2 次仍不动 → 停止
                    if (++_stuckTick >= AutoWalkStuckTicks)
                    {
                        _stuckTick = 0;
                        if (_stuckRef != null && DistanceCm(pos, _stuckRef.Value) < AutoWalkStuckDistCm)
                        {
                            if (_jumpCount < AutoWalkJumpMax && TryJump(player))
                            {
                                _jumpCount++;
                                A11yLog.Info($"[路线跟随] 自动寻路卡住，跳跃解卡 ({_jumpCount}/{AutoWalkJumpMax})");
                            }
                            else
                            {
                                _autoWalk = false;
                                A11yTolk.Speak("前方卡住，自动寻路已停止", true);
                                A11yLog.Warning($"[路线跟随] 自动寻路卡住且解卡失败（跳={_jumpCount}），停止自动寻路");
                                _stuckRef = null;
                                return;
                            }
                        }
                        else if (DistanceCm(pos, _stuckRef ?? pos) >= AutoWalkStuckDistCm)
                        {
                            _jumpCount = 0;   // 有前进：清零连跳计数
                        }
                        _stuckRef = pos;
                    }
                }
                catch (Exception ex)
                {
                    A11yLog.Warning($"[路线跟随] 自动寻路异常: {ex.Message}");
                }
            });
        }
        catch { }
    }

    /// <summary>反射调用 ACharacter::Jump（2026-08-16）：卡住解卡用；方法不存在则返回 false（只记一次日志）。</summary>
    static bool TryJump(APawn pawn)
    {
        try
        {
            var m = pawn.GetType().GetMethod("Jump", Type.EmptyTypes);
            if (m == null)
            {
                if (!_jumpMissingLogged)
                {
                    _jumpMissingLogged = true;
                    A11yLog.Warning($"[路线跟随] 未找到 Jump 方法（pawn 类型={WkUtils.GetClassName(pawn)}），解卡降级为直接停止");
                }
                return false;
            }
            m.Invoke(pawn, null);
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] Jump 调用异常: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 方向引导的"视线点"（2026-08-16）：从最近路径点沿路径往前找 10 米内的最远点，
    /// 遇到 45°+ 急弯（含回头弯）视线截止在弯前——急弯交给弯道两级播报，
    /// 避免回头弯处方向词在去/回两段间横跳（2026-08-12 修复的延续）。
    /// </summary>
    static int AimIndex(int near, float walked, FVector pos)
    {
        int idx = near;
        while (idx < _path.Count - 1 && _cumCm[idx + 1] - walked <= AimLookaheadCm)
        {
            if (idx + 1 <= _path.Count - 2)
            {
                double d0 = SegAngle(idx);
                double d1 = SegAngle(idx + 1);
                if (Math.Abs(NormalizeDeg(d1 - d0)) > AimSharpDeg) break;
            }
            idx++;
        }
        return idx;
    }

    /// <summary>视线点方向角（0=世界正北，顺时针）。视线点=玩家自己（急弯前/路径尽头）时退回脚下段方向。</summary>
    static double AimAngle(int aim, int near, FVector pos)
    {
        if (aim == near) return SegAngle(near);
        return Math.Atan2(_path[aim].Y - pos.Y, _path[aim].X - pos.X) * 180.0 / Math.PI;
    }

    /// <summary>前方视线点相对玩家朝向的方向词（8 方位，进度/起步播报用）。</summary>
    static string AimWord(FVector pos, double yaw, int near)
    {
        int aim = AimIndex(near, _cumCm[near], pos);
        double ang = AimAngle(aim, near, pos);
        double rel = ((NormalizeDeg(ang - yaw) % 360) + 360) % 360;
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
