using System.Collections.Generic;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM;
using WkAccess.BM.Battle;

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
/// 2026-08-22：战斗闸门——跟随循环看到 CombatGate.IsActive 即整轮静默（线程保活不杀），
///   脱战自动续上；进战斗不再解锁/停导航（NavMenu.OnCombatStarted 只退菜单）。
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
    static long _offRouteSince;             // 偏离开始时间戳（0=未偏离；2026-09-03 接大佬确认窗口）
    static float _offRouteStartProgress;    // 偏离起始的路径进度 cm（用于 9 米前进容忍）
    static long _startTick;                 // 跟随启动时间：起步后 3 秒内不播转弯（防起步播报被吞）
    static bool _endReachedSpoken;          // "已到路线尽头"提示只播一次
    static int _endReplanCount;             // 截断续航次数（2026-08-15：防自动续航死循环）
    static volatile bool _needReplan;       // 目标切换旗子：跟随线程下一轮用新目标重新寻路
    static object? _owner;                  // 导航发起者（NavMenu 锁槽引用）：解锁时只停自己发起的导航

    const float TurnAheadCm = 1500f;    // 弯道提前 15m 播报
    const float TurnNowCm = 300f;       // 弯道到点 3m 内播"左转/右转"
    const float OffRouteCm = 1800f;                 // 偏离 18m 触发（2026-09-03 接大佬，原 40m）
    const int OffRouteConfirmMs = 3500;             // 偏离持续 3.5 秒才重规划（确认窗口，防误触发）
    const float OffRouteProgressGraceCm = 900f;     // 偏离期间路径进度前进 ≥9m 视为赶路，不算偏离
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
    /// 相机朝向 = GetPlayerYaw；路线方向 = 路径最近点所在段的方向角。
    /// 2026-08-10：探墙/绕行提示已按用户要求移除（GSPathFind 在 X>-2000 区域原生崩溃）。
    /// 2026-08-29：念词前先响一声空间"叮"（信标），指向路线前方下一个路径点。
    /// 2026-09-03：曾按用户要求移除短按叮声（提交 4144449），因声呐信标仍在开发中，本提交恢复原版。
    /// 2026-09-11：叮声彻底移除（用户定稿：只留 Ctrl+A 声呐；短按上键只念方向词，不再叮）。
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
            // 2026-08-12（实测日志定位）：按路径进度取"玩家前方"的第一段——急弯/回头弯处
            // 去/回两段重叠，最近顶点会随玩家一两步走动在段间翻转（方向正确→走反了→循环）。
            // 以"已走过的路径长度"为准：最近顶点已走过的段不算数，取还没走到的下一段方向。
            float walkedEst = _cumCm[near];
            int seg = near;
            while (seg < _path.Count - 2 && _cumCm[seg + 1] < walkedEst + 50f) seg++;
            double segAng = SegAngle(seg);
            double rel = NormalizeDeg(segAng - yaw);   // 路线相对相机：正=路线在相机顺时针方向（右侧），应向右转

            // 2026-09-11（用户定稿）：短按上键的"叮"撤掉——与 Ctrl+A 声呐信标功能重叠，用户只留声呐。
            // 本方法不再发声，只念方向词。没有叮声要等，原"叮完停 300ms 再念词"的延迟与
            // SpeechGen 代际校验（防旧念词顶替新播报）一并移除，直接念。
            // 注：本方法由 XInputPoller / NavMenu 经 RunOnGameThread 调用，此处已在游戏线程。
            string word = HeadingToWord(rel);
            A11yLog.Info($"[路线跟随] 朝向引导: 路线角={segAng:F0}° 相机={yaw:F0}° 相对={rel:F0}° -> {word}");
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

    /// <summary>以指定目标启动路线跟随（左键/右键/剧情锁定调用）：完整跟随循环（弯道/进度/偏离/到达）。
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
                    _offRouteSince = 0L;
                    _offRouteStartProgress = 0f;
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
            _offRouteSince = 0L;
            _offRouteStartProgress = 0f;
            _endReachedSpoken = false;
            _endReplanCount = 0;
            _needReplan = false;
            NavigationBeacon.ResetRoute();   // 声呐信标：全新路线重置锚点（2026-09-03）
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
            NavigationBeacon.SuspendRoute();   // 声呐只闭嘴、总开关不动（2026-09-11）：下次导航自动接着响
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
            _backupGoal = null;   // 备用坐标一次性（2026-08-14）
            NavigationBeacon.SuspendRoute();   // 声呐只闭嘴、总开关不动（2026-09-11，同上）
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
                // 战斗闸门（2026-08-22 用户需求）：战斗中导航保持存活但整轮静默——
                // 不读坐标、不播报（弯道/进度/标记/偏离全静音）、不重规划、不判到达，
                // 线程纯睡眠等脱战（CombatGate 3 秒粘滞）；脱战后下一轮按正常逻辑原样恢复，
                // 无需重新呼菜单。由来：原进战斗即解锁+停导航，打完小怪要重新导航，跑图效率低。
                // 同时也防战斗闪避乱跑被连判 3 次"离路线太远"误停（偏离计数随轮次一起暂停）。
                if (CombatGate.IsActive)
                {
                    Thread.Sleep(600);
                    continue;
                }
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

                // 偏离判断（2026-09-03 接大佬确认窗口）：离路线 >18m 先不慌——持续 3.5 秒且没在前进才算偏离。
                // 前进容忍：偏离期间路径进度又前进 ≥9m 说明在赶路/抄近道，不算偏离。连续 3 次才停；刚切换目标本轮跳过。
                // 2026-09-08 重写：距离改"到路线的垂直投影距离"、进度改"沿路投影进度"——稀疏内置路线
                // （寺门↔劫波/寺门↔入口，长直段无中间点）走路段中点时距最近顶点 >18m，旧"距最近点"
                // 判定把正常走路误判成偏离，每 3.5 秒重规划一次（实测"走反了↔回头"横跳的另一半根因）。
                ProjectPolyline(_path, pos, out float projWalked, out float projOff);
                if (!replanned && projOff > OffRouteCm)
                {
                    // 首次触发：记录偏离开始时刻 + 起始进度
                    if (_offRouteSince == 0L)
                    {
                        _offRouteSince = Environment.TickCount;
                        _offRouteStartProgress = projWalked;
                    }
                    // 前进容忍：偏离期间路径进度前进 ≥9m → 清零，当没偏过
                    if (projWalked - _offRouteStartProgress >= OffRouteProgressGraceCm)
                    {
                        _offRouteSince = 0L;
                        _offRouteCount = 0;
                        continue;
                    }
                    // 确认窗口：持续不足 3.5 秒 → 继续观察，不重规划
                    if (Environment.TickCount - _offRouteSince < OffRouteConfirmMs)
                    {
                        Thread.Sleep(100);
                        continue;
                    }
                    // 确认偏离 → 重规划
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
                    _offRouteSince = 0L;
                    _offRouteStartProgress = 0f;
                    _endReplanCount = 0;   // 偏离重规划=全新路线，截断续航计数清零
                    Thread.Sleep(2000);
                    continue;
                }
                // 未偏离：清空偏离状态
                _offRouteSince = 0L;
                _offRouteStartProgress = 0f;
                _offRouteCount = 0;

                // 弯道/进度播报（起步播报已在寻路后立即执行）
                // 同轮不互掐（2026-08-10 修复）：弯道指令时效性最强，
                // 本轮播过弯道则跳过进度播报，否则两个打断式连发会互吞
                bool spoke = AnnounceTurn(near, walked, remaining);
                if (!spoke) spoke = AnnounceProgress(remaining, yaw, near);

                // 声呐信标（NavigationBeacon，接自大佬版）：导航中每 0.5 秒一声空间"叮"指向路线前方拐点
                // （2026-09-14 用户要求半秒一次）。响铃节流在 NavigationBeacon 内部（BeaconPingIntervalMs=500），
                // 这里每轮都喂一次；循环周期 600→200ms 也是本次改的——原来一轮 600ms，
                // 内部就算设 500ms 也只能 600ms 才轮到一次，半秒节奏出不来。
                // 战斗期间循环已整轮静默（CombatGate 闸门），叮自动让位。独立声道，不与扫描/预警叮抢。
                if (hasPos)
                {
                    NavigationBeacon.Update(_path, _cumCm, walked, pos, yaw, new FVector(_goalX, _goalY, _goalZ));
                }

                Thread.Sleep(200);   // 循环周期（600→200 于 2026-09-14：让声呐真按 500ms 出声）
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线跟随] 异常: {ex}");
        }
        finally
        {
            // 声呐挂起（2026-09-03）：导航结束/线程退出后不再响。
            // 2026-09-11 加当前线程校验：旧线程靠 _thread 判退（循环条件），被新导航顶替后
            // 它的 finally 不能去挂起新路线的声呐——否则"紧接着再发起一次导航"时，
            // 新导航刚 ResetRoute 就被旧线程挂起，声呐整段不响（本次用户报障的另一种成因）。
            bool beaconCurrent;
            lock (Lock)
            {
                beaconCurrent = ReferenceEquals(_thread, Thread.CurrentThread);
            }
            if (beaconCurrent) NavigationBeacon.SuspendRoute();
            lock (Lock)
            {
                _running = false;
                _owner = null;   // 导航结束：发起者解除绑定
                _backupGoal = null;   // 备用坐标一次性（2026-08-14）
            }
        }
    }

    /// <summary>内置固定路线（2026-08-16）：随 mod 打包的已验证可走路线，反向复用解决 NavMesh 缺口
    /// （白雾泽↔广谋、沙国王→地狼）。仅跟随线程访问（ComputeRoute 单线程），无需加锁。</summary>
    internal class CachedPath
    {
        public string Map = "";
        public string Note = "";
        public FVector From;
        public FVector To;
        public List<FVector> Points = new();
    }

    static readonly List<CachedPath> _bundledPaths = new();
    const float CacheMatchCm = 5000f; // 起点/终点匹配半径 50m（2026-08-16：30→50，覆盖广谋Boss场地离NavMesh端点约37m的断口）

    /// <summary>内置路线文件（bundled-paths.json，随 mod 打包）。</summary>
    static string BundledPathFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "bundled-paths.json");
    static bool _bundledLoaded;

    /// <summary>加载内置固定路线（2026-08-16）：随 mod 打包的已验证路线（白雾泽↔广谋、沙国王→地狼），
    /// 清理/重装/重开新档都不丢。</summary>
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

    /// <summary>解析路线文件（bundled-paths.json）→ CachedPath 列表。</summary>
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
            string note = "";
            FVector from = default, to = default;
            List<FVector>? pts = null;
            foreach (var kv in od)
            {
                switch (kv.Key)
                {
                    case "map": map = kv.Value as string ?? ""; break;
                    case "note": note = kv.Value as string ?? ""; break;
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
            result.Add(new CachedPath { Map = map, Note = note, From = from, To = to, Points = pts });
        }
        return result;
    }

    /// <summary>
    /// 计算路线：优先 NavMesh 实时寻路（FindPathToLocation），失败或截断时查内置路线（2026-08-16），
    /// 返回 false = 无路径。
    /// </summary>
    static bool ComputeRoute(FVector origin)
    {
        var goal = new FVector(_goalX, _goalY, _goalZ);
        string mode = "";
        List<FVector> newPath;
        bool usedCache = false;

        // ① 内置路线优先（2026-09-07）：实测路线端点命中（50m 内、方向不限）
        // 即直接用——NavMesh 可能给出"网格连通、实际被挡墙/断崖卡死"的错误路线（小雷音寺-寺门
        // 方向实测：正向撞墙、反向可走），实测路线是真实走通的，永远可走（广谋→白雾泽同款）。
        if (TryCacheRoute(origin, goal, out var cachePath))
        {
            newPath = cachePath;
            usedCache = true;
            mode = "内置";
            A11yLog.Warning("[路线跟随] 用内置路线（端点命中优先）");
        }
        else
        {
            // ② NavMesh 实时寻路（怪物实际使用的 UE 导航）
            var np = ComputePathOnly(origin, goal, out mode);
            // 部分路径过滤（2026-09-14 实测根因）：目标不可达/超出瓦片流式范围时，
            // FindPathToLocation 返回"走到最近可达点"的残缺路径（快活林→长生大道实测：
            // 直达 187m 走到悬崖边、续航连续 3 次只回 3m 死路径）——当作有效路径会把玩家
            // 领进断崖。只有"终点真的到目标（25m 内）"的直达路径才算有效；
            // 其余交给接力寻路（短跳+终点校验，每跳都是游戏 NavMesh 真实可走的路）。
            if (np == null || np.Count < 2 || DistanceCm(np[np.Count - 1], goal) > 2500)
            {
                // NavMesh 失败 → 备用坐标重试（2026-08-14：Boss 实测坐标在水面/崖下时，换岸边点）
                if (TryBackupGoal(origin, ref goal, out var bkPath))
                {
                    newPath = bkPath;
                    A11yLog.Warning($"[路线跟随] 主坐标不可达，备用坐标重试成功，目标切换到备用位置");
                }
                else
                {
                    // 接力寻路（2026-09-14）：远目标（几百米外）FindPathToLocation 常因 NavMesh
                    // 流式截断直接返回 null（实测 快活林→长生大道：直达 187m 后连续 3 次只回 3m 死路径）。
                    // 沿中间地标（areas.json 传送点）挑接力点先走一段——_goalX/_goalY/_goalZ 不动，
                    // 到点后"自动续航"继续向真实目标接力，逐跳链到终点（每跳前进>5m 计数自动清零）。
                    // 接力点走的是游戏 NavMesh 真实寻路，悬崖/断墙 NavMesh 自己过不去，不会再带进崖。
                    var relay = ComputeRelayHop(origin, goal, out var relayMode);
                    if (relay != null && relay.Count >= 2)
                    {
                        newPath = relay;
                        mode = relayMode;
                        A11yTolk.Speak("目标较远，分段接力导航", interrupt: false);
                    }
                    else
                    {
                        // 排队式（2026-08-10 修复）：打断式会掐掉刚播的"已锁定，XX，方位，距离"尾句
                        SpeakNoPath(origin, goal);
                        A11yLog.Warning($"[路线跟随] 无路径（NavMesh 寻路失败，且无内置路线/备用坐标/接力点）");
                        return false;
                    }
                }
            }
            else
            {
                newPath = np;
                // 直达路径已校验终点在目标 25m 内（2026-09-14）——远目标一律走接力分段
            }
        }
        if (usedCache)
        {
            // 语音确认（2026-08-13）：排队式不掐起步播报
            A11yTolk.Speak("沿内置路线行走", interrupt: false);
            // 内置路线起点可能离玩家 40m+（如广谋→白雾泽反向：路径起点在玩家 45m 外）——
            // 直接判偏离会误报"离路线太远"停止。把玩家当前位置拼为虚拟起点（限 80m），
            // 第一段直线引导进入路线，导航从脚下开始（2026-08-13）。
            try
            {
                float startGap = DistanceCm(origin, newPath[0]);
                if (startGap > 2500 && startGap <= 8000)
                {
                    // 2026-09-08 防"往回引导段"横跳：玩家已站在起点前方（沿路投影 >1m，即落点在首段
                    // 中间/更远、不在起点身后或身侧）时，Insert(0, origin) 会先造一段"回头走向起点"
                    // 的引导——重规划后又拼一遍，路线角 131°↔-65° 来回横跳（实测"走反了↔回头"死循环）。
                    // 改为"起点顺移到脚下"：把首点换成玩家当前位置，方向保持向前。
                    ProjectPolyline(newPath, origin, out float aheadCm, out _);
                    if (aheadCm >= 100f)
                    {
                        newPath[0] = origin;
                        A11yLog.Warning($"[路线跟随] 玩家已在路线起点前方 {aheadCm / 100f:F0}m，起点顺移到脚下（防往回引导段横跳）");
                    }
                    else
                    {
                        newPath.Insert(0, origin);
                        A11yLog.Warning($"[路线跟随] 内置路线起点距玩家 {startGap / 100f:F0}m，虚拟起点拼接");
                        A11yTolk.Speak($"前方{startGap / 100f:F0}米直走，进入路线", interrupt: false);
                    }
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

    static long Num(object v)
    {
        if (v is long l) return l;
        if (v is double d) return (long)d;
        if (v is int i) return i;
        return 0;
    }

    /// <summary>内置路线匹配（2026-08-16）：起点/终点与内置路线两端 50m 内命中即复用（正向/反向）。
    /// 多条命中取最短。返回 false = 无匹配。</summary>
    static bool TryCacheRoute(FVector origin, FVector goal, out List<FVector> path)
    {
        path = new List<FVector>();
        List<FVector>? best = null;
        double bestLen = double.MaxValue;
        foreach (var cp in _bundledPaths)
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

    /// <summary>
    /// 接力点寻路（2026-09-14）：直连失败时，挑"向目标前进"的中间点先走一段。
    /// 候选①：当前地图的地标（areas.json 的 teleport/zhixian/dazuo 点，含实测 z）——
    ///   要求它比起点离目标近 30m+、不在脚下（&gt;15m）、没到目标 50m 内、绕路 &lt;400m，
    ///   按"绕路代价 = 起点→地标 + 地标→目标"排序取前 3；每个地标先试"朝它走 160 米"的
    ///   中间点（z 沿程插值），z 投影失败再用玩家当前高度重试；地标 &lt;=180m 时也试地标本点。
    /// 候选②：起点→目标直线上的分位点（z 插值，同一套重试）。
    /// 全失败返回 null。接力成功路径仍走游戏 NavMesh——悬崖/断墙 NavMesh 过不去，天然安全。
    /// </summary>
    static List<FVector>? ComputeRelayHop(FVector origin, FVector goal, out string mode)
    {
        mode = "";
        float ox = origin.X, oy = origin.Y;
        float gx = goal.X, gy = goal.Y;
        double directD = Math.Sqrt((gx - ox) * (gx - ox) + (gy - oy) * (gy - oy));
        if (directD < 6000) return null;   // 60m 内都直连不上，接力没意义

        // 候选①：当前地图地标
        var cands = new List<(float X, float Y, float Z, string Name, double Score)>();
        try
        {
            int mapId = AreasData.MapIdFromMapName(GameState.CurrentMapName ?? "");
            foreach (var pt in AreasData.GetPointsByMap(mapId))
            {
                if (pt.Category != "teleport" && pt.Category != "zhixian" && pt.Category != "dazuo") continue;
                double dx = pt.X - ox, dy = pt.Y - oy;
                double dO = Math.Sqrt(dx * dx + dy * dy);
                if (dO < 1500 || dO > 60000) continue;               // 15m~600m 内
                double gx2 = pt.X - gx, gy2 = pt.Y - gy;
                double dG = Math.Sqrt(gx2 * gx2 + gy2 * gy2);
                if (dG > directD - 3000 || dG < 5000) continue;      // 比起点离目标近 30m+，且距目标 >50m
                double detour = dO + dG - directD;
                if (detour > 40000) continue;                        // 绕路 >400m 的地标不要
                cands.Add((pt.X, pt.Y, pt.Z, pt.Name, detour));
            }
        }
        catch { }
        cands.Sort((a, b) => a.Score.CompareTo(b.Score));

        int tried = 0;
        // 终点校验（2026-09-14）：FindPathToLocation 对"隔着断崖/墙"的点会返回部分路径
        // （走到最近可达点为止）——路径终点离接力点 >60m 一律视为失败，换下一个候选。
        List<FVector>? TryPoint(float tx, float ty, float tz, string tag, out string m)
        {
            var p = ComputePathOnly(origin, new FVector(tx, ty, tz), out m);
            if (p != null && p.Count >= 2)
            {
                var end = p[p.Count - 1];
                double edx = end.X - tx, edy = end.Y - ty;
                if (Math.Sqrt(edx * edx + edy * edy) <= 6000) m = m + "→" + tag;
                else { m = m + "✗" + tag; return null; }   // 部分路径：走到崖边/墙边就停了
            }
            return p;
        }

        // 每个地标：先"朝它走一半"、再"朝它走 140 米"、地标 &lt;=180m 时试地标本点
        foreach (var c in cands)
        {
            if (tried >= 6) break;
            double dx = c.X - ox, dy = c.Y - oy;
            double dO = Math.Sqrt(dx * dx + dy * dy);
            // 半程（z 插值）
            var p = TryPoint(ox + (float)(dx * 0.5), oy + (float)(dy * 0.5),
                origin.Z + (c.Z - origin.Z) * 0.5f, "接力-" + c.Name, out var m1);
            tried++;
            if (p != null && p.Count >= 2) { mode = m1; return p; }
            // 140 米截点（z 插值，再用玩家当前高度重试）
            float frac = (float)Math.Min(1.0, 14000.0 / dO);
            float tx = ox + (float)(dx * frac);
            float ty = oy + (float)(dy * frac);
            p = TryPoint(tx, ty, origin.Z + (c.Z - origin.Z) * frac, "接力-" + c.Name, out m1);
            tried++;
            if (p != null && p.Count >= 2) { mode = m1; return p; }
            p = TryPoint(tx, ty, origin.Z, "接力-" + c.Name + "(原高)", out m1);
            tried++;
            if (p != null && p.Count >= 2) { mode = m1; return p; }
            if (dO <= 18000)
            {
                p = TryPoint(c.X, c.Y, c.Z, "地标-" + c.Name, out m1);
                tried++;
                if (p != null && p.Count >= 2) { mode = m1; return p; }
            }
        }

        // 候选②：直线上分位点（离得近时通常已能直连，不用接力）
        foreach (var f in new[] { 0.2f, 0.35f, 0.5f, 0.65f, 0.8f })
        {
            if (tried >= 10) break;
            float tx = ox + (gx - ox) * f;
            float ty = oy + (gy - oy) * f;
            var p = TryPoint(tx, ty, origin.Z + (goal.Z - origin.Z) * f, "直线接力", out var m1);
            tried++;
            if (p != null && p.Count >= 2) { mode = m1; return p; }
        }
        return null;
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

    /// <summary>进度播报：每 50m 报剩余距离 + 当前方向。返回 true = 本轮已播报（持续信标让位用）。</summary>
    static bool AnnounceProgress(float remaining, double yaw, int near)
    {
        int bucket = (int)(remaining / (ProgressStepM * 100f)) * ProgressStepM;
        if (bucket < _lastProgressM - ProgressStepM + 1 && bucket > 0)
        {
            _lastProgressM = bucket;
            string word = SegWord(near, yaw);
            A11yTolk.Speak($"剩余{bucket}米，{word}", true);
            A11yLog.Info($"[路线跟随] 进度: 剩余{bucket}m");
            return true;
        }
        return false;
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

    /// <summary>
    /// 沿路投影（2026-09-08 重写偏离判定）：玩家位置向折线作垂直投影（2D，与累计距离同口径），
    /// 输出 沿路进度 progressCm（落点距路径首端的累计距离）与 垂直偏离 offCm。
    /// 稀疏内置路线（寺门↔入口这类几百米长直段没有中间点）下，走路段中点时"距最近顶点"就
    /// 会超过 18m——旧判定把正常走路误判成偏离，每 3.5 秒重规划一次，判定必须用投影。
    /// </summary>
    static void ProjectPolyline(List<FVector> path, FVector pos, out float progressCm, out float offCm)
    {
        progressCm = 0f;
        offCm = 0f;
        if (path == null || path.Count < 2) return;
        float bestOff = float.MaxValue;
        float segStart = 0f;
        for (int i = 0; i + 1 < path.Count; i++)
        {
            float ax = path[i + 1].X - path[i].X, ay = path[i + 1].Y - path[i].Y;
            float len2 = ax * ax + ay * ay;
            float segLen = len2 > 0f ? (float)Math.Sqrt(len2) : 0f;
            float t = 0f;
            if (len2 > 0.01f)
            {
                t = ((pos.X - path[i].X) * ax + (pos.Y - path[i].Y) * ay) / len2;
                if (t < 0f) t = 0f;
                else if (t > 1f) t = 1f;
            }
            float fx = path[i].X + ax * t, fy = path[i].Y + ay * t;
            float dx = pos.X - fx, dy = pos.Y - fy;
            float d = (float)Math.Sqrt(dx * dx + dy * dy);
            if (d < bestOff)
            {
                bestOff = d;
                progressCm = segStart + segLen * t;
            }
            segStart += segLen;
        }
        offCm = bestOff == float.MaxValue ? 0f : bestOff;
    }
}
