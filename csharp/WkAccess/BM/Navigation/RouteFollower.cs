using System.Collections.Generic;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;   // 2026-08-30：EnvironmentScanSpeaker.SpeechGen（双击作废延迟念词）
using WkAccess.BM.Battle;
using WkAccess.BM.UI;     // 2026-09-18：CgSpeaker（剧情 CG 闸门）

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
///   起步播报目标名+全长+方位；每 50m 播报"剩余N米，方位"；
///   偏离路线 >40m 自动重规划；到达 <3m 播报完成（2026-10-04：原 8m）。轮询 600ms。
/// 2026-10-03（用户两轮要求，最终定稿）：**只去掉"转向指令"，方位词一律保留**。
///   第一轮原话「导航时的左转右转之类的播报去掉，短按上键那句和"剩余X米"留着」，
///   第二轮补充「左前方xx米那个还是要留着的」——于是"前方X米左转/右转"与到点"左转/右转"
///   （原 AnnounceTurn 两级播报）连同 _startTick 抑制窗、_lastAnnouncedTurn/Now 去重位、
///   TurnAheadCm/TurnNowCm 阈值一起删除；而起步句与每 50m 进度句里的**方位词**
///   （前方/左前方/右前方…，来自 SegWord→AzimuthToWord）原样保留。
///   随时想问方向仍可短按上键 / 反斜杠 <see cref="SpeakHeadingGuide"/>——**2026-10-05 起口径照抄参考包**：
///   念「8 方位词 + 距离约N米」（如「右前，距离约123米」），原「偏左/偏右/走反/方向正确 + 空间叮」
///   按用户要求整体撤掉；声呐 NavigationBeacon 的"叮"照旧指路。
///   窄桥 <see cref="NarrowCenterline"/> 的桥面转折提醒与横向纠偏**不在其列**——那是"不掉桥"的
///   保命提示（2026-09-26 用户点名要的），只有人真的站在窄桥上才出声，原样保留。
/// 2026-10-05（用户需求，同一轮追加）：**到点自动播报**——导航中每跨过一个路径点（路线拐点）
///   自动念一次「方位，距离约N米」，口径与上面短按上键/反斜杠那句**完全同一段代码**
///   （<see cref="ComputeHeading"/>），词一模一样，不需要玩家按键。见 <see cref="AnnounceNodeArrival"/>：
///   ① 替掉当时那一档"剩余N米"进度句（同一轮只出一声，不重复报同一个数）；
///   ② 顶点过密（沿线不足 10m）不念，防连珠炮；③ 窄桥上不念，让位给纠偏滴答。
/// <b>2026-10-24（用户口径：玩家跟着声呐走、文字却念路线，两个方向对不上就懵）：语音一律改报声呐指的那个点</b>——
///   `\` / 手柄上十字短按（<see cref="TrySpeakBeaconPoint"/>）、到点自动播报
///   （<see cref="AnnounceNodeArrival"/>）、每 50m 进度句的方位词（<see cref="AnnounceProgress"/>）
///   三处全部取<b>信标这一拍真正拿去出声的那一个点</b>（<see cref="NavigationBeacon.TryGetAnchor"/>，
///   与"叮"同一个点、同一套公式），念「右前，14米」；原来那句「前，距离约86米」
///   （<see cref="SpeakHeadingGuide"/>，一字未改）挪到 `]` 键，同时兼作"声呐没信号"时的回退。
///   口径与取舍见 docs\声呐播报对齐-20261024.md。
/// <b>2026-10-24（第二件：浮屠界那种"上楼以后信标指后方"）：选点先看同层，再比远近</b>——
///   04:08 实录：人在塔里上了一层，三维最近点落到<b>楼下那层</b>（层高 33m，可它就在脚底下；
///   他这层往上走的那截在一百多米外），接回点选在「身后 6 米」，信标一路指后。
///   毛病是"近"和"同层"被当成了一回事。现在三处选点（<see cref="NearestIndex"/> /
///   <see cref="ProjectNearestPoint"/> / <see cref="ProjectPolyline"/>）都先按 ±3m 同层带
///   （<see cref="FloorBandCm"/>）把不同层的路段筛掉、再比远近；一段同层都没有（人真换层了）
///   就由 <see cref="FollowStep"/> 当场重算路线（<see cref="FloorDriftCm"/> / <see cref="FloorJumpCm"/>），
///   不再等"偏离 18m 持续 3.5 秒"。设计见 docs\浮屠界-同层导航-20261024.md。
/// 2026-08-22：战斗闸门——跟随循环看到 CombatGate.IsActive 即整轮静默（线程保活不杀），
///   脱战自动续上；进战斗不再解锁/停导航（当时 NavMenu.OnCombatStarted 只退菜单）。
/// <b>2026-10-07（盲人玩家反馈）：这一整套撤掉</b>——战斗中跟随循环与战斗外完全一样，
///   声呐照叮、进度与到点播报照念；NavMenu.OnCombatStarted 那个方法也已删除。
/// </summary>
internal static class RouteFollower
{
    static readonly object Lock = new();
    static volatile bool _running;
    /// <summary>本次导航的会话令牌（<b>2026-10-12 性能改造 §4.2</b>：原来这里是"跟随线程"这个引用，
    /// 用来判"我是否还是当前路线线程"——线程撤了，改由令牌认：<c>Stop</c>/<c>StopIfOwner</c>/新导航
    /// 把它清成 null 或换成新对象，旧的那一拍自己安静退场，杜绝双份播报/双份解锁。</summary>
    static volatile object? _session;
    /// <summary>这一拍在游戏每帧泵上的登记项（随会话起、随会话收）。</summary>
    static GameFrameTick.Entry? _tickEntry;
    /// <summary>剧情 CG 期间是否已挂起（原来是跟随循环里的局部变量 <c>cgPaused</c>，现改成跨拍字段）。</summary>
    static bool _cgPaused;
    /// <summary>下一次允许跑的时刻（TickCount）：偏离重规划后的静默期用
    /// （原来那句 <c>Thread.Sleep(2000)</c>，现在换成时间闸，不占线程）。</summary>
    static long _nextStepAtMs;
    static volatile bool _stop;   // 2026-08-11：volatile——跟随线程无锁读、游戏线程锁内写，防热重载/停止时序读到旧值

    // 当前路线（世界坐标路径点）
    static List<FVector> _path = new();
    static List<float> _cumCm = new();      // 每点累计距离 cm
    static float _totalCm;
    static string _targetName = "";
    // 弯道去重位 _lastAnnouncedTurn / _lastAnnouncedTurnNow 已于 2026-10-03 随转弯播报一起删除
    static float _lastProgressM = 9999;

    // ── 到点自动播报（2026-10-05 用户需求）──
    /// <summary>最后一个"已经跨过"的路径点下标（沿线累计距离口径）。每跨过一个新的就自动念一次
    /// 方位+剩余距离（<see cref="AnnounceNodeArrival"/>）。每次重新寻路（<see cref="ComputeRoute"/>）
    /// 都按玩家当前位置重算——新路线的第 0 点是玩家脚下，不清零会立刻多念一句。</summary>
    static int _lastNodeIdx;
    /// <summary>上一次**出过声**那个点的沿线累计距离（cm）：只用来判"新点离上次出声的点够不够远"
    /// （不足 <see cref="NodeMinGapCm"/> 就不念，防顶点过密的路线连珠炮）。</summary>
    static float _lastNodeCm;
    /// <summary>到点播报的最小间隔（毫秒）：筋斗云那种高速移动时，"每 10 米一声"仍可能一秒三声、
    /// 互相掐断成结巴——间隔不够就跳过这一声（日志照记，见 AnnounceNodeArrival）。</summary>
    const int NodeMinIntervalMs = 1200;
    static long _lastNodeTick;
    /// <summary>到点播报两点之间的最小沿线距离（10 米）。NavMesh 拐点一般在几十米以上，
    /// 但急弯/窄路会连着给出两三个很近的点，这条兜住"一个转弯念三遍"。</summary>
    const float NodeMinGapCm = 1000f;

    // ── 声呐点播报（2026-10-24 用户口径：语音一律跟着"叮"走）──
    /// <summary>声呐锚点多旧就不认（毫秒）。**与自动转视角的 <c>AutoPath.AnchorStaleMs</c> 同口径**——
    /// 声呐 0.5 秒一响，3 秒没更新就等于"它此刻没在响"（在背包/土地庙页里被闸挡住、刚换图重锚定、
    /// 路线挂起、刚发起导航还没算出锚点）。这时按键别拿"上一声"的老方向硬念，交给老口径接着说。</summary>
    const long BeaconAnchorStaleMs = 3000;
    static float _goalX, _goalY, _goalZ;
    /// <summary>备用目标坐标（2026-08-14）：主坐标（Boss 实测活动区，水面/崖下）NavMesh 不可达时，
    /// 用备用坐标（areas.json 岸边点）重试寻路。一次性，用完即清。</summary>
    static FVector? _backupGoal;
    static int _offRouteCount;              // 连续偏离次数（防重规划死循环）
    static long _offRouteSince;             // 偏离开始时间戳（0=未偏离；2026-09-03 接大佬确认窗口）
    static float _offRouteStartProgress;    // 偏离起始的路径进度 cm（用于 9 米前进容忍）
    static bool _endReachedSpoken;          // "已到路线尽头"提示只播一次
    static int _endReplanCount;             // 截断续航次数（2026-08-15：防自动续航死循环）
    static volatile bool _needReplan;       // 目标切换旗子：跟随线程下一轮用新目标重新寻路
    static volatile bool _needRepath;       // 玩家主动重询旗子（2026-09-16）：三连上键触发，同一目标重新寻路
    static volatile bool _repathSilent;     // 本次重询不播报（2026-09-18）：剧情 CG 结束后的自动重询用（用户要求静默）
    static object? _owner;                  // 导航发起者（NavMenu 锁槽引用）：解锁时只停自己发起的导航

    // 窄桥横向偏离播报去重/节流（2026-09-26 蛛丝桥；2026-10-29 随整块播报删过，2026-11-02 恢复）：-1=偏左 1=偏右 0=已回中
    static int _narrowWarnSide;
    static long _narrowWarnTick;

    // 弯道播报阈值 TurnAheadCm(15m)/TurnNowCm(3m) 已于 2026-10-03 随 AnnounceTurn 一起删除
    const float OffRouteCm = 1800f;                 // 偏离 18m 触发（2026-09-03 接大佬，原 40m）
    const int OffRouteConfirmMs = 3500;             // 偏离持续 3.5 秒才重规划（确认窗口，防误触发）
    const float OffRouteProgressGraceCm = 900f;     // 偏离期间路径进度前进 ≥9m 视为赶路，不算偏离
    /// <summary>到达判定半径（2026-10-04 用户要求：原来 8 米就算到、太松，改成 3 米才算到）。
    /// 只认"玩家到目标坐标"的距离（2D 平面），不看剩余路径长度。
    /// 3 米这个数的意义：土地庙/宝箱一类的交互距离约 6 米，落进 3 米之内 = 报"已到达"时人
    /// 已经在能交互的范围里（8 米的年代会有"报到达了却够不着"的毛病，2026-09-27 若仙庵就是这个症状）。
    /// 不放宽的两处：接力点链的途中共 15m（<see cref="RelayArriveCm"/>）、
    /// 剧情站可用 story.json 的 arriveRadius 单独覆盖（<see cref="_arriveOverrideCm"/>）。</summary>
    const float ArriveCm = 300f;        // 到达 3m（2026-10-04：原 800f/8 米）
    /// <summary>本站到达半径覆盖（厘米，0=用默认 ArriveCm）：站点坐标压在过场触发盒正中时，默认的
    /// "平面"半径会把人留在盒外（2026-09-29 铁球路：盒半长只有 3.93 米，当时的 8 米判定让人停在
    /// 盒子前脸外 1.7 米，听见"已到达"却触发不了剧情）。由 story.json 的 arriveRadius 字段（米）换算，
    /// 只在 NavMenu 锁剧情站时传进来；别的站一律 0 = 用默认值（现在是 3 米）。</summary>
    static float _arriveOverrideCm;
    const int ProgressStepM = 50;       // 每 50m 播报进度
    const int MaxEndReplans = 3;        // 截断续航最多重规划次数（2026-08-15）
    const float EndReplanProgressCm = 500f; // 续航重规划后终点需比旧终点前进 5m 才算有进展（2026-08-15）

    // ── 逐段接力（2026-09-19 用户要求："没有可走路径的时候，先导航我到最近的网格上"）──
    // 由来：第六章花果山整张图只烘了几块导航网格，目标（或它那一片瓦片）不在网格上时，
    // 一次问路必然失败，导航根本起不来（只有一句"没有可走路径"）。改为：沿"目标方位"
    // 二分试探"最远能问通的网格点"，先带玩家走到那儿；到了自动把目标换回真目标再问一次，
    // 一段段接力——每段都是实打实问出路径的，玩家始终走在可走的网格上，直到问通全程。
    const float InterimMinHopCm = 1500f;     // 落脚点至少离玩家 15m（比"到达判定 3m"大一截，
                                             // 否则落脚点一到就又触发再问，原地空转）
    const float InterimProgressCm = 300f;    // 每段必须比上一段更靠近真目标 ≥3m，否则收工（防原地打转）
    const int MaxInterimHops = 12;           // 接力段数上限
    const int MaxInterimQueries = 12;        // 一次接力最多问几次路（同步寻路在游戏线程上跑，要克制）
    static bool _interimMode;                // 当前路线是"接力落脚点"（_goal* 是落脚点，不是真目标）
    static float _finalX, _finalY, _finalZ;  // 接力模式下的真目标坐标
    static int _interimHops;                 // 已走过的接力段数
    static float _interimBestCm = float.MaxValue;  // 本段出发时距真目标的距离（进展判定用）
    const float CgStoryMoveCm = 10000f;      // CG 结束时比 CG 开始时远 100m 以上 = 剧情把玩家挪走了
    static float _lastGoalDistCm = -1f;      // 上一轮"到目标（接力模式=真目标）"的距离
    static float _cgStartDistCm = -1f;       // 进 CG 那一刻的距离（CG 结束比对用）

    // ── 接力点链（2026-09-20 用户方案：水帘洞-峰回路 → 石卵-天真顶）──
    // 由来：第六章 NavMesh 是运行时生成的（RecastNavMesh RuntimeGeneration=Dynamic），
    // 1413m 一次问路必然失败；上面那套"逐段接力"沿方位二分试探，长距离+大落差时 12 次
    // 预算会被远处几档吃光，近处落脚点还没轮到就报"没有可走路径"（2026-09-20 实测日志）。
    // 本方案改用**固定接力点表**：把关卡数据里解包出来的 20 个点（怪物站位
    // BP_BattlePaceSpawnPointActor = 地面真值、波次触发器、上段地面锚点，按 15m 空间聚类、
    // 每簇取离簇心最近者，1~2 点的零散点直接采纳）写进 bundled-paths.json 的 relays 字段。
    // 玩家从峰回路开启导航到天真顶时自动启用：一段一段用同一个怪物导航（FindPathToLocation）
    // 问路——每段只有几十米，运行时网格够得着；走到就换下一个点，走完全部点再把目标换回真目标。
    static bool _relayActive;                 // 当前路线走的是"接力点链"
    static List<FVector>? _relayList;         // 接力点序列（数据里已按实际走法排好序）
    static int _relayIndex;                   // 下一个要去的接力点下标
    // 2026-10-11 清理：这里原来还有一个 _relayNote（"数据条目备注，日志对账用"），只在启用接力链
    // 那一处赋值、全仓没人读——启用日志里那句话直接用形参 note（见下面 `｜{note}`），字段是多余的，已删。
    static float _relayFinalX, _relayFinalY, _relayFinalZ;   // 接力点链的真目标（天真顶）
    const float RelayArriveCm = 1500f;        // 接力点到点判定 15m（比"到达 3m"宽：点是怪物站位，不必踩正）
    const int RelaySkipTries = 3;             // 一个点问不通就顺延，最多连着试 3 个
    const float RelayProjectMaxCm = 4000f;    // 目标被网格吸附超过 40m = 这个点不在网格上（水池/半空锚点）→ 顺延
    static int _relayLastIndex = -1;          // 上一次规划的是哪一段（卡死保护用）
    static int _relaySameLegCount;            // 同一段连续"没靠近"的次数（卡死保护用）
    // ── 回到路线最近点（2026-09-20 用户需求："识别到我偏离了路线，就带我回路线里最近的点"）──
    // 由来（实测日志 06:38）：玩家在回头弯走错一侧后，第 14/15 段目标被网格吸附 53/60m 问不通，
    // 引擎只会"往前顺延"（越跳越远），第 17 段退化成 1m 假路径连规划 4 次，最后"路径尽头 595m"收工。
    // 全程连一句"已偏离路线"都没有——因为每轮重规划都置 replanned=true，把偏离检查屏蔽掉了。
    const float RelayLostCm = 10000f;         // 离链上最近的点超过 100m = 人已经在路线外面了
    const int RelayStallLimit = 3;            // 同一段连着 3 次重规划都没靠近 → 判定卡住
    const float RelayStallProgressCm = 500f;  // "靠近"的门槛：比本段历史最好成绩再近 5m 才算前进
    const float RelayRejoinHopCm = 2500f;     // 回路线的小步走步长 25m（网格随玩家位置动态生成，步子大了照样问不通）
    const int RelayRejoinTries = 3;           // 同一个最近点试到第 3 次还回不去 → 播报"先朝那个方向走一小段"
    static bool _relayRejoinActive;           // 正在"回到路线最近点"途中
    static int _relayRejoinIdx = -1;          // 锁定的最近点下标（回头弯两侧离得近，不锁会来回横跳）
    static int _relayRejoinTries;             // 同一个最近点已经试了几次
    static float _relayLegBestCm = float.MaxValue;   // 本段离接力点的历史最好成绩（判断"有没有在靠近"）

    /// <summary>导航被自动收工（不是到达、也不是玩家手动解锁）。参数=原因，仅供日志/上层记账。
    /// 目前只有一种：剧情 CG 把玩家挪到别处（2026-09-19 王灵官打完后 CG 送到下一站）。</summary>
    public static event Action<string>? AutoStopped;

    /// <summary>是否正在跟随中（任务引导等入口防重复触发用）。</summary>
    public static bool IsFollowing => _running;

    /// <summary>当前导航发起者（NavMenu 锁槽引用；系统导航已移除 2026-08-11）。</summary>
    public static object? CurrentOwner => _owner;

    /// <summary>朝向引导的"路线截断"判定门槛（照抄参考包的同名常量 TruncatedCm）：路线末点离目标超过
    /// 25m，而人已经走到末点 8m 以内（下面的 800f）时，算这条路线被 NavMesh 截断——
    /// 短按上键改报"到真目标的直线方位+直线距离"，不按截断段的走向报。</summary>
    const float TruncatedCm = 2500f;

    /// <summary>
    /// 短按上键 / 反斜杠（跟随中）：朝向引导——**口径照抄参考包**。
    /// <para>由来（2026-10-05）：用户原话「把这个 Mod 里面的那个短按手柄上键和键盘反斜杠键的那个
    /// 导航播报替换掉我现在游戏 Mod 用的那个导航播报，只替代这一个就可以」；追问"那声叮怎么办"时
    /// 用户选**「一起去掉，完全照抄参考包」**。参考包 =
    /// <c>E:\mod\黑神话悟空模组，增加修改器，全量接入更准确地图数据最终版</c> 里那份 WkAccess.dll
    /// （内部叫 forkA，解包源码见 <c>E:\mod\_decomp-forkA</c>）。它这一下念的是
    /// 「8 方位词 + 距离约N米」，例如「右前，距离约123米」：方位以相机朝向为基准
    /// （0=正前，顺时针每 45° 一档，见 <see cref="HeadingToWord"/>），
    /// 距离 = 沿当前路线还要走的米数。</para>
    /// <para>三条例外也照抄它：① 没在导航中 →「未在导航中」；② 已到路线尽头（跟随循环连着几次
    /// 续航都没问通路、置位 <see cref="_endReachedSpoken"/>）→ <see cref="SpeakNoPath"/>
    /// 「到XX没有可走路径，目标大致在…N米」；③ 路线被截断（路线末点离目标 &gt;25m、而人已走到末点
    /// 8m 以内，见 <see cref="TruncatedCm"/>）→ 改报"到真目标的直线方位 + 直线距离"。</para>
    /// <para>旧口径（2026-08-06 定稿，用到 2026-10-05）：念「偏左/偏右/左转/右转/走反了，回头/
    /// 方向正确，直行」，2026-08-29 起念词前再响一声空间"叮"（指向路线前方下一个路径点）。
    /// 用户 2026-10-05 要求换成参考包那套，**词和叮一起撤掉**——声呐信标（NavigationBeacon）
    /// 那边的"叮"不受影响，照旧指路。</para>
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
            var goal = new FVector(_goalX, _goalY, _goalZ);

            // ① 已到路线尽头（跟随循环连着 MaxEndReplans 次截断续航都没问通路，已播过"已到路线尽头"）：
            //    参考包这一下的口径是直接报"目标大致在哪、多远"（直线），不报路线段方向。
            if (_endReachedSpoken)
            {
                SpeakNoPath(pos, goal);
                return;
            }

            // ② 口径与"到点自动播报"共用 ComputeHeading（2026-10-05 抽出，两条路念的词一模一样）
            if (!ComputeHeading(pos, yaw, near, out double az, out double distM, out bool truncated, out float tailGap))
            {
                SpeakNoPath(pos, goal);
                return;
            }
            if (truncated)
                A11yLog.Info($"[路线跟随] 截断路线朝向引导改用目标: 终点距目标={tailGap / 100f:F0}m，目标剩余={distM:F0}m");

            string word = HeadingToWord(az);
            string text = $"{word}，距离约{distM:F0}米";
            A11yLog.Info($"[路线跟随] 朝向引导: 相机={yaw:F0}° 相对={az:F0}° -> {text}");
            A11yTolk.Speak(text, true);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 朝向引导异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 声呐指哪儿就念哪儿（2026-10-24 用户口径：「比如声呐现在在我右前方14米，那就播报右前14米」）。
    /// <para>取的是信标这一拍**真正拿去出声的那一个点**（<see cref="NavigationBeacon.TryGetAnchor"/>：
    /// 平时是路线前探 12 米那一点、窄桥上是"桥面中线前方 3.5 米"），用与"叮"**完全同一套公式**
    /// 算方位与距离（相对相机顺时针方位角 ＋ 三维米数），所以耳朵里"叮"在哪儿、嘴上就念哪儿，
    /// 不会再出现"叮在右耳、嘴上说左前"。词短、不带"约"、不带方向词后缀，导航中反复听不啰嗦。</para>
    /// <para>返回 false（由调用方按老口径接着念，见 <c>NavMenu.OnUpShortPress</c>）的四种情况：
    /// ① 没在导航；② 声呐没开／被页面闸挡住；③ 刚发起导航、锚点还没算出来；
    /// ④ 锚点超过 <see cref="BeaconAnchorStaleMs"/> 没更新（在菜单里站了一会儿）。</para>
    /// </summary>
    public static bool TrySpeakBeaconPoint()
    {
        try
        {
            if (!_running || _path.Count < 2) return false;
            // 先便宜地问一句有没有锚点（只读一把短锁），免得白跑一趟游戏线程
            if (!NavigationBeacon.TryGetAnchor(out _, out long ageMs, out _) || ageMs > BeaconAnchorStaleMs) return false;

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
            if (!hasPos) return false;
            if (!TryGetBeaconHeading(pos, yaw, out double az, out double distM, out bool narrow)) return false;

            string text = $"{HeadingToWord(az)}，{distM:F0}米";
            A11yLog.Info($"[路线跟随] 声呐播报: 相机={yaw:F0}° 相对={az:F0}° 锚点距={distM:F1}m"
                         + $"{(narrow ? "（窄桥中线）" : "")} 锚点存了{ageMs}ms -> {text}");
            A11yTolk.Speak(text, true);
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 声呐播报异常: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 「声呐锚点 → 方位 + 距离」的**唯一地基**（<see cref="TrySpeakBeaconPoint"/>、到点自动播报、
    /// 每 50m 进度句的方位词三处共用一份，保证三处说的方向永远和"叮"一致）。
    /// <para><paramref name="az"/> = 相对相机顺时针 0..360（<see cref="HeadingToWord"/> 与
    /// <see cref="EnvironmentScanner.AzimuthToWord"/> 都能直接吃）；<paramref name="distM"/> = 三维米数，
    /// **就是信标那一句"叮"用的同一个数**（<c>DistanceCm / 100</c>，含高低差）；
    /// <paramref name="narrow"/> = 这一点是窄桥中线（只给日志用）。</para>
    /// <para>返回 false = 没锚点或锚点太旧（超过 <see cref="BeaconAnchorStaleMs"/>）。</para>
    /// </summary>
    static bool TryGetBeaconHeading(FVector pos, double yaw, out double az, out double distM, out bool narrow)
    {
        az = 0; distM = 0; narrow = false;
        if (!NavigationBeacon.TryGetAnchor(out FVector a, out long ageMs, out narrow)) return false;
        if (ageMs > BeaconAnchorStaleMs) return false;
        double ang = Math.Atan2(a.Y - pos.Y, a.X - pos.X) * 180.0 / Math.PI;   // 与 NavigationBeacon 同一个公式
        az = ((ang - yaw) % 360.0 + 360.0) % 360.0;
        distM = DistanceCm(pos, a) / 100.0;
        return true;
    }

    /// <summary>
    /// 「方位 + 剩余距离」的**唯一口径**（2026-10-05 从 <see cref="SpeakHeadingGuide"/> 里抽出来）：
    /// 短按上键/反斜杠问方向、导航中到点自动播报（<see cref="AnnounceNodeArrival"/>）两条路都走这里，
    /// 保证用户听到的词完全一致。
    /// <para>返回 false = 这次该走"没有可走路径"那条口径（已到路线尽头 <see cref="_endReachedSpoken"/>，
    /// 或路径不够两个点），由调用方自己决定说不说。</para>
    /// <para><paramref name="az"/> = 相对相机的方位角（0=正前，顺时针 0..360，喂 <see cref="HeadingToWord"/>）；
    /// <paramref name="distM"/> = 还要走的米数（沿路剩余；截断路线时=到真目标的直线距离）；
    /// <paramref name="truncated"/>/<paramref name="tailGap"/> = 是否走了截断口径与路线末点离目标多远，只给日志用。</para>
    /// </summary>
    static bool ComputeHeading(FVector pos, double yaw, int near, out double az, out double distM, out bool truncated, out float tailGap)
    {
        az = 0; distM = 0; truncated = false; tailGap = 0f;
        if (_path.Count < 2 || _cumCm.Count < 2) return false;
        if (_endReachedSpoken) return false;
        var goal = new FVector(_goalX, _goalY, _goalZ);

        // 截断路线判定（照抄参考包的 2500cm / 800cm 两个数）：路线末点离目标 >25m，说明这条
        // 路线根本没通到目标；人又已经走到末点 8m 以内时，"当前路线段"指的是那条截断路的走向，
        // 报它会把人往错方向带——改报"到真目标的直线方位 + 直线距离"。
        tailGap = DistanceCm(_path[_path.Count - 1], goal);
        bool atTail = DistanceCm(pos, _path[_path.Count - 1]) <= 800f;
        truncated = tailGap > TruncatedCm && atTail;

        double rel;      // 相对相机（顺时针 0..360，0=正前）
        if (truncated)
        {
            double ang = Math.Atan2(goal.Y - pos.Y, goal.X - pos.X) * 180.0 / Math.PI;
            rel = NormalizeDeg(ang - yaw);
            distM = DistanceCm(pos, goal) / 100.0;
        }
        else
        {
            // 2026-08-12（实测日志定位）：按路径进度取"玩家前方"的第一段——急弯/回头弯处
            // 去/回两段重叠，最近顶点会随玩家一两步走动在段间翻转（方向正确→走反了→循环）。
            // 以"已走过的路径长度"为准：最近顶点已走过的段不算数，取还没走到的下一段方向。
            if (near < 0) near = 0;
            if (near > _path.Count - 1) near = _path.Count - 1;
            float walkedEst = _cumCm[near];
            int seg = near;
            while (seg < _path.Count - 2 && _cumCm[seg + 1] < walkedEst + 50f) seg++;
            double segAng = SegAngle(seg);
            rel = NormalizeDeg(segAng - yaw);
            distM = Math.Max(0.0, (_totalCm - _cumCm[near]) / 100.0);
        }
        az = ((rel % 360) + 360) % 360;   // rel(-180..180) → 0..360 顺时针（0=正前）
        return true;
    }

    /// <summary>
    /// 到点自动播报（2026-10-05 用户需求）：用户原话「在导航的过程中，我每到达一个节点后，
    /// 能自动播报一次方向距离的功能，播报就和短按手柄上键和键盘反斜杠键那个一样」。
    /// <para>口径：跨过一个路径点（NavMesh 拐点／内置折线的中间点）就自动念一次
    /// 「方位，距离约N米」——走的是和短按上键/反斜杠**同一段代码**（<see cref="ComputeHeading"/>），
    /// 词一模一样，玩家一个字都不用按。</para>
    /// <para><b>2026-10-24 改口径（用户定：自动播报也跟声呐走）</b>：念的内容换成
    /// **声呐指的那个点**（<see cref="TryGetBeaconHeading"/>，与"叮"同一个点、同一个数），
    /// 词也从「距离约N米」缩成「右前，14米」——和 `\` 那句一字不差。声呐没信号（在背包/土地庙页里、
    /// 刚换图重锚定、路线挂起）才退回原来的路线口径（<see cref="ComputeHeading"/>：「前，距离约86米」）。
    /// 触发条件**一个没动**（还是"跨过新路径点"），所以节拍与以前一样。</para>
    /// <para>四种情况不出声：① 没跨过新点（<paramref name="projWalked"/> 没越过下一个点的累计距离）；
    /// ② 新点离上次出声的点不足 <see cref="NodeMinGapCm"/>（顶点过密防连珠炮）；③ 距上次出声不足
    /// <see cref="NodeMinIntervalMs"/>（高速移动防互相掐断成结巴）；④ 剩下的路已不足到达半径
    /// （最后那一下由"已到达X"负责）。窄桥上由调用方整体让位给纠偏滴答。</para>
    /// <para>返回 true = 这一轮出过声，调用方据此跳过同一轮的"剩余N米"进度句（同一个数不念两遍）。</para>
    /// </summary>
    static bool AnnounceNodeArrival(float projWalked, FVector pos, double yaw)
    {
        try
        {
            if (_cumCm.Count < 2) return false;
            int passed = PassedNodeIndex(projWalked);
            if (passed <= _lastNodeIdx) return false;
            _lastNodeIdx = passed;                       // 记账先走：跳过的点下次不再重算
            if (_cumCm[passed] - _lastNodeCm < NodeMinGapCm) return false;
            float remaining = _totalCm - _cumCm[passed];
            if (remaining < ArriveCm) return false;      // 最后一下由"已到达X"说
            long now = Environment.TickCount;
            if (_lastNodeTick != 0L && now - _lastNodeTick < NodeMinIntervalMs) return false;

            string text;
            string source;
            if (TryGetBeaconHeading(pos, yaw, out double baz, out double bdistM, out bool bnarrow))
            {
                text = $"{HeadingToWord(baz)}，{bdistM:F0}米";
                source = $"声呐{(bnarrow ? "（窄桥中线）" : "")} 相对={baz:F0}° 锚点距={bdistM:F1}m";
            }
            else
            {
                int near = Math.Min(passed, _path.Count - 1);
                if (!ComputeHeading(pos, yaw, near, out double az, out double distM, out bool truncated, out float tailGap))
                    return false;                        // 已到路线尽头：自动播报不吭声（想问就按 ] 键）
                text = $"{HeadingToWord(az)}，{distM:F0}米";
                source = truncated
                    ? $"路线（截断，末点距目标 {tailGap / 100f:F0}m 改用直线） 相对={az:F0}° 剩={distM:F1}m"
                    : $"路线 相对={az:F0}° 剩={distM:F1}m";
            }

            _lastNodeCm = _cumCm[passed];
            _lastNodeTick = now;
            A11yLog.Info($"[路线跟随] 到点播报（第 {passed + 1}/{_path.Count} 点，沿线 {_cumCm[passed] / 100f:F0}m）: {text}｜{source}");
            A11yTolk.Speak(text, interrupt: true);   // 与短按上键/进度句同一个抢话口径：位置信息要最新的
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线跟随] 到点播报异常: {ex.Message}");
            return false;
        }
    }

    /// <summary>沿线进度（累计距离 cm）→ "已经跨过"的最后一个路径点下标：取最后一个累计距离不超过
    /// <paramref name="projWalked"/> 的点。用投影进度而不是"离谁最近"，是因为急弯/回头弯处最近顶点
    /// 会随一两步走动在去/回两段之间翻转（同 <see cref="NearestIndex"/> 注释里那套老毛病）。</summary>
    static int PassedNodeIndex(float projWalked)
    {
        int passed = 0;
        while (passed + 1 < _cumCm.Count && _cumCm[passed + 1] <= projWalked) passed++;
        return passed;
    }

    /// <summary>方位角（0=正前，顺时针为正）→ 8 方位词。**词表照抄参考包的 HeadingToWord**：
    /// 前 / 右前 / 右 / 右后 / 后 / 左后 / 左 / 左前——每档 45°、以 22.5° 为界起算。
    /// <para>注：本 mod 别处（每 50m 进度句、三类扫描）用的是
    /// <see cref="EnvironmentScanner.AzimuthToWord"/>，分档与这里**完全一致**，只是措辞多一个"方"字
    /// （"右前方"）。两套并存、互不影响；这里按用户"照抄参考包"的要求用短词。</para></summary>
    static string HeadingToWord(double rel)
    {
        double a = ((rel % 360) + 360) % 360;
        if (a >= 337.5 || a < 22.5) return "前";
        if (a < 67.5) return "右前";
        if (a < 112.5) return "右";
        if (a < 157.5) return "右后";
        if (a < 202.5) return "后";
        if (a < 247.5) return "左后";
        if (a < 292.5) return "左";
        return "左前";
    }

    /// <summary>到达目标时触发（跟随线程，参数=目标名）。NavMenu 订阅后自动解锁锁定槽。</summary>
    public static event Action<string>? Arrived;

    /// <summary>以指定目标启动路线跟随（左键/右键/剧情锁定调用）：完整跟随循环（弯道/进度/偏离/到达）。
    /// owner = 导航发起者（锁槽引用），解锁对应锁槽时只有 owner 匹配才会停导航（互不误伤）。
    /// backup = 备用坐标（可选）：主坐标（Boss 实测活动区，水面/崖下）NavMesh 不可达时重试用（2026-08-14）。
    /// arriveRadiusM = 本站到达半径覆盖（米，0=默认 ArriveCm 的 3 米）：剧情站的坐标压在过场触发盒正中时收紧它，
    /// 免得"已到达"落在盒子外面、人停下却触发不了剧情（2026-09-29 铁球路，见 _arriveOverrideCm）。
    /// 导航进行中再次调用 = 切换目标（2026-08-09 修复"只停不启"：写入新坐标+插重规划旗子，
    /// 跟随线程下一轮检测到即重新寻路，不断线不重启线程）。</summary>
    public static void StartFollowTo(string name, float goalX, float goalY, float goalZ, object? owner = null, FVector? backup = null, float arriveRadiusM = 0f)
    {
        // 2026-10-27：告诉自动转视角"新的一段导航开始了"——它据此结算"锁怪待 Tab"那道闸
        // （只管锁怪那一段：换成锁建筑/交互物/剧情站的导航时，镜头该跟信标就跟）。
        AutoPath.OnNavigationStarting();
        float arriveOverride = arriveRadiusM > 0f ? arriveRadiusM * 100f : 0f;
        bool startFollow = false;   // 2026-10-12 §4.2：FollowMain 现在当拍跑，必须"出锁再叫"（见方法尾）
        lock (Lock)
        {
            _owner = owner;
            _arriveOverrideCm = arriveOverride;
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
                    _interimMode = false;   // 新目标：接力状态清零（2026-09-19）
                    _interimHops = 0;
                    _interimBestCm = float.MaxValue;
                    _relayActive = false; _relayList = null; _relayIndex = 0; _relayLastIndex = -1; _relaySameLegCount = 0;   // 接力点链清零（2026-09-20）
                    _relayRejoinActive = false; _relayRejoinIdx = -1; _relayRejoinTries = 0; _relayLegBestCm = float.MaxValue;   // 回路线状态清零（2026-09-20）
                    _cachePath = null; _cacheGoal = default;   // 内置折线续接状态清零（2026-09-29）：新目标是另一回事
                    _lastGoalDistCm = -1f;
                    _cgStartDistCm = -1f;
                    _finalX = goalX; _finalY = goalY; _finalZ = goalZ;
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
            _interimMode = false;   // 全新导航：接力状态清零（2026-09-19）
            _interimHops = 0;
            _interimBestCm = float.MaxValue;
            _relayActive = false; _relayList = null; _relayIndex = 0; _relayLastIndex = -1; _relaySameLegCount = 0;   // 接力点链清零（2026-09-20）
            _relayRejoinActive = false; _relayRejoinIdx = -1; _relayRejoinTries = 0; _relayLegBestCm = float.MaxValue;   // 回路线状态清零（2026-09-20）
            _cachePath = null; _cacheGoal = default;   // 内置折线续接状态清零（2026-09-29）：全新导航
            _lastGoalDistCm = -1f;
            _cgStartDistCm = -1f;
            _finalX = goalX; _finalY = goalY; _finalZ = goalZ;
            NavigationBeacon.ResetRoute();   // 声呐信标：全新路线重置锚点（2026-09-03）
            // 2026-10-12 性能改造 §4.2：不再起跟随线程——起步（首次寻路 + 起步播报）照旧一次性做完，
            // 之后的"每 200ms 一拍"登记到游戏每帧泵上（见 FollowMain 末尾与 FollowStep）。
            // ⚠ 必须出了这把锁再叫：FollowMain 里有 FThreading.RunOnGameThread（不在游戏线程时会等
            // 游戏线程），而它自己的收尾路径要拿同一把锁——持锁等 = 死锁。
            startFollow = true;
        }
        if (startFollow) FThreading.RunOnGameThread(FollowMain);
    }

    /// <summary>玩家主动向当前目标重新询问一次路线（2026-09-16 用户要求，触发方式：导航中双击左摇杆）。
    /// 由来：盘丝洞上下交错，NavMesh 实时寻路经常在落差口/未加载瓦片处截断，静态中继点又不可靠，
    /// 改为把"重新问一次路"交给玩家自己掌握时机。
    /// 与自动"截断续航"的区别：不受 MaxEndReplans 限制、失败也不中断导航，只播报一句结果。</summary>
    public static void RequestRepath()
    {
        if (!_running)
        {
            A11yTolk.Speak("未在导航中", true);
            return;
        }
        _needRepath = true;
        _repathSilent = false;   // 玩家自己按的：永远要出声（防被 CG 恢复留下的静默标记吞掉播报）
        A11yLog.Info("[路线跟随] 玩家主动重询路线（左摇杆双击）");
        // 2026-10-27：锁怪（非原生）之后"镜头先不动、等你按 Tab"的那道闸，唯一的出口就在这一下。
        // 只管"玩家按的"这一条——CG 结束那种静默自动重询是内部直接置 _needRepath，不走这里。
        AutoPath.OnPlayerRequestedRepath();
    }

    /// <summary>仅当导航由该发起者开启时才停止（锁槽解锁专用：长按哪里解锁就只停哪里的导航，不误停别人的）。</summary>
    public static void StopIfOwner(object? owner)
    {
        lock (Lock)
        {
            if (owner == null || !_running || !ReferenceEquals(_owner, owner)) return;
            _stop = true;
            _running = false;
            _session = null;   // 2026-10-12 §4.2：作废这一拍（原 _thread = null）
            GameFrameTick.Unregister(_tickEntry);
            _tickEntry = null;
            _owner = null;
            _backupGoal = null;   // 备用坐标一次性（2026-08-14）
            // 声呐信标：只挂起本次路线，绝不动 Ctrl+A 总开关（2026-09-18 修复）。
            // NavigationBeacon.Stop() 内部就是 SetEnabled(false)——那是总开关，不是"停这一条路线"。
            // 手动解除导航（长按解锁/传送到达/交互物自动解锁）全走这里，于是总开关被悄悄关掉，
            // 下次发起导航 Update() 直接因 !_enabled 返回：叮声再也不响，只能再按一次 Ctrl+A 才回来。
            // 到达目标是线程自然收尾、走下面的 SuspendRoute()，所以"自动到达没事、手动解除出事"。
            NavigationBeacon.SuspendRoute();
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
            _session = null;   // 2026-10-12 §4.2：作废这一拍（原 _thread = null）
            GameFrameTick.Unregister(_tickEntry);
            _tickEntry = null;
            _owner = null;
            _backupGoal = null;   // 备用坐标一次性（2026-08-14）
            NavigationBeacon.SuspendRoute();   // 同上：路线级停止只挂起，不动 Ctrl+A 总开关（2026-09-18）
            // （mod 卸载/重载时 ModMain.DeInit 紧接着会调 NavigationBeacon.Stop() 关总开关，这里不必也不该代替它关）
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
            if (!ComputeRoute(origin, reason: "发起导航"))
            {
                lock (Lock) _running = false;
                return;
            }
            A11yLog.Warning($"[路线跟随] 目标={_targetName}{(_interimMode ? "（接力落脚点）" : "")}"
                            + $"{(_relayActive ? $"（接力点第 {_relayIndex + 1}/{(_relayList?.Count ?? 0)} 段）" : "")}"
                            + $"{(_planTransfers > 0 ? $"（规划路线，换乘 {_planTransfers} 次）" : "")}"
                            + $" 全长={_totalCm / 100f:F0}m 路径点={_path.Count}");

            // 2.5) 起步播报（立即执行，不等循环——避免被进度播报抢占/吞掉）
            //     排队式（interrupt:false）：不掐断"剧情：下一站…已锁定"等先行播报（2026-08-09 吞播报修复）
            {
                // 进度基准初始化为全长 bucket：首次循环 remaining≈全长 时不再报进度（防打断起步播报）
                _lastProgressM = (int)(_totalCm / (ProgressStepM * 100f)) * ProgressStepM;
                // 接力模式：这一段不是"前往王灵官"，是"走到落脚点"，别说成全长的距离（2026-09-19）
                // 接力点链（2026-09-29 用户要求）：过程播报全静音——开始导航只在启用链子时播一句
                // 「沿内置接力点行走」（在 TryRelayLegPlan 里），这里不再报"第 N 段/多少米/朝哪直行"。
                // 2026-10-03：句尾的方向词（"右前方直行"）也按用户要求去掉，只剩目标名+全长；
                // 方向提前一步由"已锁定，XX，方位，N米"那句给过，随时可用短按上键再问。
                string? startLine = _relayActive
                    ? null
                    : _interimMode
                        ? $"先走到落脚点，{_totalCm / 100f:F0}米"
                        // 2026-10-24：路线网规划出来的行程，在原来那句后面补一句换乘次数
                        // （用户口径「播报不要太啰嗦，发起导航的时候在原话上加句换乘x点就好」）。
                        : $"前往{_targetName}，全长{_totalCm / 100f:F0}米"
                          + (_planTransfers > 0 ? $"，换乘{_planTransfers}次" : "");
                if (startLine != null) A11yTolk.Speak(startLine, interrupt: false);
            }

            // 3) 跟随的每一拍（2026-10-12 性能改造 §4.2）
            // 原来这里是一支跟随线程里的 while 循环 + Thread.Sleep(200)；现在把循环体原样搬进
            // FollowStep，由游戏每帧泵按 200ms 节流调用——节拍、判据、播报一个字没改，
            // 省掉的是那支线程与"每拍往游戏线程投一趟"的往返。
            // 会话令牌（替原来的"线程身份校验"）：Stop/StopIfOwner/新导航 换掉它，旧的那一拍自己退场。
            _session = new object();
            _cgPaused = false;   // 剧情 CG 挂起状态复位（原来是循环里的局部变量）
            _nextStepAtMs = 0;
            // 换层闸门状态复位（2026-10-24）：新的一次导航从头计数、也不拿上一次的高度做"单拍跳变"判据
            _floorReplanCount = 0;
            _floorReplanTick = 0L;
            _lastTickZ = float.NaN;
            _tickEntry = GameFrameTick.Register("[路线跟随] 每 200ms 一拍", 200, FollowStep);
            A11yLog.Debug("[路线跟随] ✅ 已交给游戏每帧泵驱动（200ms 一拍，不再自起跟随线程）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线跟随] 起步异常: {ex}");
            lock (Lock) { _running = false; _owner = null; _session = null; }
        }
    }

    /// <summary>跟随的每一拍（游戏每帧泵按 200ms 节流；原来这支线程的循环体逐字搬进来）。
    /// 三处阻塞改成"拍与拍之间"：<c>Thread.Sleep(200)</c> → 由 200ms 节拍本身承担；
    /// CG 分支的 <c>Sleep(600)</c> 与偏离确认窗口的 <c>Sleep(100)</c> → 直接返回、下一拍再看；
    /// 偏离重规划后的 <c>Sleep(2000)</c> → <see cref="_nextStepAtMs"/> 时间闸。
    /// 循环里的 <c>continue</c> → <c>return</c>，<c>break</c> → 收尾后 return。</summary>
    static void FollowStep()
    {
        var session = _session;
        if (session == null) return;      // 已被 Stop/新导航接管：收尾归它，这里一个字都不碰
        if (_stop) { FinishFollow(session); return; }
        if (_nextStepAtMs != 0)
        {
            if (Environment.TickCount - _nextStepAtMs < 0) return;   // 静默期没到（原 Sleep(2000)）
            _nextStepAtMs = 0;
        }
        try
        {
            {
                // 剧情 CG 闸门（2026-09-18 用户定稿）：CG 期间导航"暂停"——整轮静默（不读坐标、不播报、
                // 不重规划、不判到达，线程保活）+ 声呐挂起（连正在响的那一声一起掐掉），别盖住 CG。
                // CG 结束即恢复；若 CG 里玩家已被演出送到目的地，恢复后第一轮就走原有的到达逻辑收尾结束导航
                // （用户要求：恢复的前提是"确实还没到目的地"——到了就让它正常报到达）。
                // 放在战斗闸门之前：两个闸门同时开着时先进 CG 分支，挂起/恢复的记账不会错位。
                // （战斗闸门 2026-10-07 已整段撤掉，这里只剩 CG 这一道。）
                if (CgSpeaker.IsInCg)
                {
                    if (!_cgPaused)
                    {
                        _cgPaused = true;
                        _cgStartDistCm = _lastGoalDistCm;   // 记住进 CG 那一刻离目标多远（CG 结束比对）
                        NavigationBeacon.SuspendRoute();   // 声呐立即挂起（含停掉专用声道正在响的样本）
                        A11yLog.Info("[路线跟随] 进入剧情CG：导航挂起（声呐停、播报静默，CG 结束自动恢复）");
                    }
                    return;   // 2026-10-12 §4.2：原来是 Thread.Sleep(600) + continue —— 下一拍（200ms 后）再看
                }
                if (_cgPaused)
                {
                    _cgPaused = false;
                    NavigationBeacon.ResetRoute();   // CG 里角色可能被演出挪走：重置声呐锚点，按当前进度重新起叮
                    // 2026-09-19（王灵官实测）：CG 里剧情可能把玩家送去下一站/另一片地图。若 CG 结束时
                    // 离目标比 CG 开始时远了 100m 以上，那就不是"走偏"而是"剧情推进"——不恢复导航
                    // （否则会朝旧目标一路接力，声呐响着把玩家往回带），静默收工。
                    // 2026-09-20 用户要求：这种「剧情把玩家送走」的场景**一律不播报**——原句
                    // 「剧情已推进，导航结束，距X还有N米」又长又没用、还跟过场抢耳朵，已删；
                    // 只留日志 + 解掉锁槽，一个声音都不出。
                    float nowDist = GetDistToTargetCm();
                    if (_cgStartDistCm > 0f && nowDist > _cgStartDistCm + CgStoryMoveCm)
                    {
                        A11yLog.Warning($"[路线跟随] 剧情CG结束：玩家被剧情挪走"
                                        + $"（{_cgStartDistCm / 100f:F0}m -> {nowDist / 100f:F0}m），导航不恢复（不播报）");
                        try { AutoStopped?.Invoke("剧情推进"); } catch { }
                        FinishFollow(session); return;
                    }
                    // 用户要求（2026-09-18）：CG 打断后恢复时，直接对目标重新问一次路、刷新路线——不播报。
                    // 复用"玩家主动重询"那条通道（失败保持原路线继续跟随，不会把导航问没了）。
                    _needRepath = true;
                    _repathSilent = true;
                    A11yLog.Info("[路线跟随] 剧情CG结束：导航恢复（自动重询路线，不播报）");
                }

                // 战斗闸门：**2026-10-07 按盲人玩家反馈整段撤掉**。原先（2026-08-22 起）战斗中
                // 导航保持存活但整轮静默——不读坐标、不播报、不重规划、不判到达，声呐也一起停；
                // 现在战斗里与战斗外一模一样：声呐照叮、进度照念、偏离照判。玩家原话是
                // "移除战斗状态对声呐信标的限制"，所以这里不再看 CombatGate。
                // （CombatGate 本身仍在跑：它只负责"这算不算一场战斗"，供击败播报认 Boss 等用。）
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
                    // 声呐信标"只在战斗主页面响"那条闸（2026-10-09 用户口径，见 NavigationBeacon.RefreshUiGate）：
                    // 判据要碰页面清单与游戏输入态，只有游戏线程能问——顺手搭在**这一趟已有的投递**里
                    // （本来就是每 200ms 取一次玩家坐标），一次投递都不多花。
                    NavigationBeacon.RefreshUiGate();
                });
                if (_path.Count == 0) { FinishFollow(session); return; }   // 2026-10-12 §4.2：原 break

                // 换层判据的"上一拍高度"（2026-10-24）：每拍都记一次，下面那些 return 的分支也不会漏。
                float prevZ = _lastTickZ;
                if (hasPos) _lastTickZ = pos.Z;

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
                    if (ComputeRoute(pos, reason: "切换目标"))
                    {
                        replanned = true;   // 本轮跳过偏离检查（新路径下玩家必然"离路远"）
                        near = NearestIndex(pos);
                        walked = _cumCm[near];
                        remaining = _totalCm - walked;
                    }
                    else
                    {
                        A11yLog.Warning("[路线跟随] 切换目标后重规划失败，停止");
                        FinishFollow(session); return;
                    }
                }

                // 玩家主动重询（2026-09-16 三连上键）：同一目标重新寻路。失败不中断导航——
                // 盘丝洞落差口本来就常问不到路，玩家要的是"再问一次"而不是"导航被停掉"。
                // 2026-09-18：剧情 CG 结束后也走这条（_repathSilent = 不播报，用户要求恢复时直接刷新路线别出声）。
                if (_needRepath)
                {
                    _needRepath = false;
                    bool silent = _repathSilent;
                    _repathSilent = false;
                    string who = silent ? "CG恢复自动重询" : "玩家主动重询";
                    var repathGoal = new FVector(_goalX, _goalY, _goalZ);
                    float oldEndGap = _path.Count > 0 ? DistanceCm(_path[_path.Count - 1], repathGoal) : float.MaxValue;
                    if (ComputeRoute(pos, reason: who))
                    {
                        near = NearestIndex(pos);
                        walked = _cumCm[near];
                        remaining = _totalCm - walked;
                        float newEndGap = _path.Count > 0 ? DistanceCm(_path[_path.Count - 1], repathGoal) : float.MaxValue;
                        float toGoal = DistanceCm(pos, repathGoal);
                        _endReplanCount = 0;        // 手动重询=玩家主动，重置自动续航计数
                        _endReachedSpoken = false;  // 允许之后再次播"路线尽头"
                        replanned = true;           // 本轮跳过偏离检查（新路径以当前位置为起点）
                        _lastProgressM = (int)(remaining / (ProgressStepM * 100f)) * ProgressStepM;
                        if (!silent) A11yTolk.Speak("导航路线已刷新", interrupt: false);
                        A11yLog.Warning($"[路线跟随] {who}: 终点距目标 {oldEndGap / 100f:F0}m -> {newEndGap / 100f:F0}m（距目标 {toGoal / 100f:F0}m）");
                    }
                    else
                    {
                        if (!silent) A11yTolk.Speak("没问到路", interrupt: false);
                        A11yLog.Warning($"[路线跟随] {who}失败（NavMesh 无路径），保持原路线继续跟随");
                    }
                }

                // 到达判断（2026-08-09 用户要求：精确走到目标坐标才算到）：
                // 只认"玩家到目标坐标（2D）<ArriveCm"——不再看剩余路径长度/路径尾部，
                // 截断路径（瓦片未加载）不再导致提前报"已到达"。
                // 2026-10-04 用户把 ArriveCm 从 8 米收紧到 3 米（见常量注释）。
                float goalDist = DistanceCm(pos, new FVector(_goalX, _goalY, _goalZ));
                // 接力落脚点到达（2026-09-19）：走到落脚点不算到达——把目标换回真目标再问一次路；
                // 问通了就接着走全程，问不通就再接力一段；连续没进展/到上限就收工（播"没有可走路径"）。
                if (_interimMode && goalDist < ArriveCm)
                {
                    _interimHops++;
                    float toFinal = DistanceCm(pos, new FVector(_finalX, _finalY, _finalZ));
                    if (_interimHops > MaxInterimHops || toFinal > _interimBestCm - InterimProgressCm)
                    {
                        A11yLog.Warning($"[路线跟随] 接力收工（第{_interimHops}段，距{_targetName}还有 {toFinal / 100f:F0}m，无进展）");
                        SpeakNoPath(pos, new FVector(_finalX, _finalY, _finalZ));
                        FinishFollow(session); return;
                    }
                    A11yLog.Info($"[路线跟随] 接力第{_interimHops}段落脚点到（距{_targetName}还有 {toFinal / 100f:F0}m），再问一次路");
                    _interimMode = false;
                    _goalX = _finalX; _goalY = _finalY; _goalZ = _finalZ;   // 换回真目标
                    if (!ComputeRoute(pos, fromInterimArrival: true, reason: "接力到达"))
                    {
                        A11yLog.Warning("[路线跟随] 接力再问失败，停止");
                        FinishFollow(session); return;   // ComputeRoute 内部已播"没有可走路径"
                    }
                    if (!_interimMode)
                        A11yTolk.Speak($"路通了，继续前往{_targetName}", interrupt: false);
                    near = NearestIndex(pos);
                    walked = _cumCm[near];
                    remaining = _totalCm - walked;
                    _endReplanCount = 0;
                    _endReachedSpoken = false;
                    _lastProgressM = (int)(remaining / (ProgressStepM * 100f)) * ProgressStepM;
                    replanned = true;                     // 本轮跳过偏离检查（新路径以当前位置为起点）
                }
                // 接力改动过 _goal*（换回真目标或换到新落脚点）→ 距离重新算一次，
                // 否则会拿"旧落脚点"的近距离误报"已到达"（2026-09-19）
                goalDist = DistanceCm(pos, new FVector(_goalX, _goalY, _goalZ));
                // 纵向距离（2026-10-19）：上面那条是**平面**距离，叠层地图里"人在楼下、目标在楼上"也能算 0 ——
                // 下面到达判定必须同时看这一条，否则浮屠界/盘丝洞会报假到达（见 ArriveZCm 的注释）
                float goalZCm = Math.Abs(pos.Z - _goalZ);
                // 记下"到真目标多远"（接力模式取真目标），进 CG 时快照、CG 结束比对用（2026-09-19）
                _lastGoalDistCm = _interimMode
                    ? DistanceCm(pos, new FVector(_finalX, _finalY, _finalZ))
                    : goalDist;
                // 到达判断：接力点链放宽到 15m（接力点是怪物站位，不必踩正——踩正反而常常够不着）；
                // 剧情站可用 story.json 的 arriveRadius 覆盖默认半径（坐标压在过场触发盒正中时收紧，2026-09-29）
                float arriveCm = (_relayActive && !_interimMode)
                    ? RelayArriveCm
                    : (_arriveOverrideCm > 0f ? _arriveOverrideCm : ArriveCm);
                // 内置折线到达闸门（2026-09-27 若仙庵实测，详见 CacheArriveEndCm 注释）：本次导航用过内置折线、
                // 且折线末点就在目标 ArriveCm 内（这条路真走到目标脚下）→ 必须真的走到折线末点跟前才算到。
                // 注意盯的是 _cacheEndPt（折线末点），不是当前路径末点——末尾"截断续航"会把路径换成一小段
                // NavMesh 腿（终点=目标），盯当前路径末点等于只要求走到目标附近 4m，实测就会停在庙外 5~7m。
                bool cacheEndGate = _cacheRouteNarrow
                    && DistanceCm(_cacheEndPt, new FVector(_goalX, _goalY, _goalZ)) < ArriveCm;
                float endPlanCm = cacheEndGate ? DistanceCm(pos, _cacheEndPt) : 0f;
                float endZCm = cacheEndGate ? Math.Abs(pos.Z - _cacheEndPt.Z) : 0f;
                bool endHit = cacheEndGate && endPlanCm < CacheArriveEndCm && endZCm < CacheArriveZCm;
                if (goalDist < arriveCm && goalZCm < ArriveZCm && (!cacheEndGate || endHit || goalDist < CacheArriveGoalCm))
                {
                    // ── 接力点链：到了一个点就自动换下一个（2026-09-20 用户方案）──
                    if (_relayActive && !_interimMode && _relayList != null && _relayList.Count > 0)
                    {
                        _relayIndex++;
                        // 这一脚是"回路线"走完的（目标=链上最近点）→ 播"已回到路线"，不播"第N段到了"
                        bool rejoined = _relayRejoinActive;
                        _relayRejoinActive = false; _relayRejoinIdx = -1; _relayRejoinTries = 0;
                        _relayLegBestCm = float.MaxValue;
                        // 过程播报静音（2026-09-29 用户要求）：到达每个点／走完全链都只记日志，不出声。
                        if (_relayIndex < _relayList.Count)
                        {
                            if (rejoined)
                                A11yLog.Warning($"[接力点] 已回到路线（第 {_relayIndex}/{_relayList.Count} 个点），继续往下走");
                            else
                                A11yLog.Warning($"[接力点] 第 {_relayIndex}/{_relayList.Count} 个点到达，继续下一段");
                        }
                        else
                        {
                            _relayActive = false;
                            _goalX = _relayFinalX; _goalY = _relayFinalY; _goalZ = _relayFinalZ;
                            A11yLog.Warning($"[接力点] {_relayList.Count} 个点全部走完，最后一段回真目标 {_targetName}");
                        }
                        if (!ComputeRoute(pos, reason: "接力点下一段"))
                        {
                            A11yLog.Warning("[接力点] 下一段规划失败，停止");
                            FinishFollow(session); return;
                        }
                        replanned = true;   // 本轮跳过偏离检查（新路径以当前位置为起点）
                        near = NearestIndex(pos);
                        walked = _cumCm[near];
                        remaining = _totalCm - walked;
                        goalDist = DistanceCm(pos, new FVector(_goalX, _goalY, _goalZ));
                        _lastGoalDistCm = _interimMode
                            ? DistanceCm(pos, new FVector(_finalX, _finalY, _finalZ))
                            : goalDist;
                        _endReplanCount = 0;
                        _endReachedSpoken = false;   // 换段后允许再播"已到路线尽头"
                        _lastProgressM = (int)(remaining / (ProgressStepM * 100f)) * ProgressStepM;
                    }
                    else
                    {
                        // 排队式播报：不掐断"已抵达剧情点/已击败"等打勾播报（2026-08-09 吞播报修复）
                        A11yTolk.Speak($"已到达{_targetName}", interrupt: false);
                        // 到达点坐标（2026-09-27 诊断）：盘丝洞叠层图上核对"报到达的地方跟目标是不是同一层"
                        A11yLog.Warning($"[路线跟随] 已到达 人=({pos.X:F0},{pos.Y:F0},{pos.Z:F0}) 目标=({_goalX:F0},{_goalY:F0},{_goalZ:F0}) 高差={(pos.Z - _goalZ) / 100f:F1}m" + (cacheEndGate ? $" 折线末点=({_cacheEndPt.X:F0},{_cacheEndPt.Y:F0},{_cacheEndPt.Z:F0}) 平面差={endPlanCm / 100f:F1}m" : ""));
                        try { Arrived?.Invoke(_targetName); } catch { }
                        FinishFollow(session); return;
                    }
                }
                // 内置折线末端闸门拦下了到达（2026-09-27）：本意是"提示一次就走完最后几米，别让人以为导航卡了"，
                // 2026-10-30 起这声提示已取消、只留日志（原因见下）；闸门本身不变，到达仍要走到折线末点跟前。
                // 2026-10-19：纵向闸门（ArriveZCm）拦下的到达也从这里播——两种拦法对用户是同一句话
                // 2026-10-30（用户实机反馈）：「到了长生大道，播完『还没到』紧接着就播『已到达』」——那一声是
                //   下面 cacheEnd 分支播的（00:50:01.485 日志「内置折线末端闸门 … 平面差 3.7m 高差 0.0m」，
                //   218ms 后 00:50:01.703 就「已到达」）。这个分支只在「离目标 <3m、但离折线末点 ≥3m」这条
                //   一两米的窄带里成立，人再走一步就过，播出来纯属噪音，**改成只记日志、不出声**。
                //   纵向闸门那一声（目标在你上方/下方 = 真上错层，浮屠界 66.1m 那次）保留：那是持续状态，
                //   不播的话人不知道「为什么死活不报到达」。
                else if (goalDist < arriveCm && !_cacheGateSpoke && (cacheEndGate || goalZCm >= ArriveZCm))
                {
                    _cacheGateSpoke = true;
                    if (goalZCm >= ArriveZCm)
                    {
                        // 平面已经贴到目标、但差着几十米高 = 人在楼上/楼下（浮屠界 09:18:43 实测 66.1m）
                        string vdir = pos.Z > _goalZ ? "，目标在你下方" : "，目标在你上方";
                        A11yLog.Warning($"[路线跟随] 到达纵向闸门：人=({pos.X:F0},{pos.Y:F0},{pos.Z:F0}) 目标=({_goalX:F0},{_goalY:F0},{_goalZ:F0}) 平面差 {goalDist / 100f:F1}m 高差 {goalZCm / 100f:F1}m（阈值 {ArriveZCm / 100f:F0}m），不报到达");
                        A11yTolk.Speak($"还没到{_targetName}{vdir}，继续朝信标走", interrupt: false);
                    }
                    else
                    {
                        // 已经站在目标平面 3m 内、但离折线末点还差几步（2026-09-27 若仙庵那类"停在庙外 5~7m"
                        // 的样本就是这条闸门拦下来的）。闸门继续拦到达，**但不再出声**（2026-10-30 见上）：
                        // 人跟着信标再走一步就真到了，这里播一句只会和随后的「已到达」撞在一起。
                        A11yLog.Warning($"[路线跟随] 内置折线末端闸门：人=({pos.X:F0},{pos.Y:F0},{pos.Z:F0}) 折线末点=({_cacheEndPt.X:F0},{_cacheEndPt.Y:F0},{_cacheEndPt.Z:F0}) 平面差 {endPlanCm / 100f:F1}m 高差 {endZCm / 100f:F1}m（目标 {goalDist / 100f:F0}m），到末点再报到达");
                    }
                }
                // 路线走完但目标未到（截断路径）：自动续航（2026-08-15 实测：苍狼林林外约 200m 处
                // NavMesh 瓦片按玩家位置流式加载，超范围寻路被截断，玩家走到截断处需手动重开导航）。
                // 现改为：到达截断处自动重规划续航；重规划后若终点没有前进（瓦片仍未加载/目标不可达），
                // 连续 MaxEndReplans 次后退回原"已到路线尽头"提示（仍继续跟随，不中断方向引导）。
                // 路线尽头判定（2026-10-25 用户确认改法）：**人真的站到折线末点跟前**才算走完——
                // 平面 ≤ ArriveCm（3m）且高差 ≤ ArriveZCm（8m）。
                // 老口径是 `remaining < ArriveCm`，而 remaining = 总长 − **最近路径点**的累计里程，
                // "最近"是空间概念：末段一长（折线末段 23.8m／30.5m 的现在有好几条），人只要侧偏十几米、
                // 被打飞、或者掉下半个台阶，最近的点就变成末点，remaining 当场塌到 0 —— 于是"路线走完"提前
                // 几米到十几米触发。实测 2026-10-24 19:06（#141 一念壁→不白，全长 49.8m）：才走到 33m
                // 就判完，1.4 秒内连播三声「自动续航」，紧接「已到路线尽头，距目标 13m」，人卡在原地打转。
                // 改成空间判定后：站不到末点跟前就不算走完，续航/尽头播报只在真到末点时各响一次。
                if (DistanceCm(pos, _path[_path.Count - 1]) <= ArriveCm
                    && Math.Abs(pos.Z - _path[_path.Count - 1].Z) <= ArriveZCm)
                {
                    if (_endReplanCount < MaxEndReplans)
                    {
                        var goalV = new FVector(_goalX, _goalY, _goalZ);
                        float oldEndGap = _path.Count > 0 ? DistanceCm(_path[_path.Count - 1], goalV) : float.MaxValue;
                        _endReplanCount++;
                        A11yTolk.Speak("自动续航", interrupt: true);

                        // 自动转视角（2026-10-26 用户口径：「续航成功还是要及时转视角，失败了不准转」）：
                        // 先静默退场、且这一次重规划不算恢复；等算完新终点再看有没有前进 5 米——
                        // 前进 = 续航成功 → 当场接回镜头；没路/原地打转 → 镜头一直留在玩家手里。
                        // 老版本把续航也算"路线重算=恢复"，走到截断处 1.4 秒内连甩三次镜头。
                        AutoPath.NoteRouteTruncated();

                        if (!ComputeRoute(pos, reason: "截断续航"))
                        {
                            AutoPath.NoteTruncationContinued(false, oldEndGap / 100.0);   // 没路：不接回
                            A11yLog.Warning("[路线跟随] 截断续航重规划失败，停止");
                            FinishFollow(session); return;
                        }
                        near = NearestIndex(pos);
                        walked = _cumCm[near];
                        remaining = _totalCm - walked;
                        float newEndGap = _path.Count > 0 ? DistanceCm(_path[_path.Count - 1], goalV) : float.MaxValue;
                        bool endProgressed = newEndGap < oldEndGap - EndReplanProgressCm;
                        if (endProgressed)
                            _endReplanCount = 0;   // 有进展：清零，允许下次截断再续航
                        A11yLog.Warning($"[路线跟随] 截断续航: 终点距目标 {oldEndGap / 100f:F0}m -> {newEndGap / 100f:F0}m (count={_endReplanCount})");
                        AutoPath.NoteTruncationContinued(endProgressed, newEndGap / 100.0);
                        // 抑制续航后的立即进度播报（同初始起步，避免掐断"自动续航"语音）
                        _lastProgressM = (int)(remaining / (ProgressStepM * 100f)) * ProgressStepM;
                        replanned = true;   // 本轮跳过偏离检查（新路径以当前位置为起点）
                    }
                    else if (!_endReachedSpoken)
                    {
                        _endReachedSpoken = true;
                        // 接力模式：goalDist 是到落脚点的距离，说给用户听要用真目标的距离（2026-09-19）
                        // 接力点链（2026-09-20）：同理，要报"离天真顶还有多远"，不是离本段接力点
                        float leftM = _relayActive
                            ? DistanceCm(pos, new FVector(_relayFinalX, _relayFinalY, _relayFinalZ)) / 100f
                            : (_interimMode
                                ? DistanceCm(pos, new FVector(_finalX, _finalY, _finalZ))
                                : goalDist) / 100f;
                        A11yTolk.Speak($"已到路线尽头，距{_targetName}还有{leftM:F0}米，继续朝提示方向走", interrupt: true);
                        A11yLog.Warning($"[路线跟随] 路径尽头但未到目标: 距目标 {leftM:F0}m（可能路径截断）");
                        // 2026-10-26 崖边落差探测（CliffProbe）按用户要求**先撤下**（源码与恢复说明归档在
                        // _backup\落差探测-CliffProbe-20261026\）。要用时把那两个文件放回来，这里补一句
                        // `FThreading.RunOnGameThread(() => CliffProbe.Scan(pos, "路线尽头"));`，
                        // 另见 ComputeRoute 截断分支里那处（搜索「崖边落差探测」）。
                    }
                }

                // 偏离判断（2026-09-03 接大佬确认窗口）：离路线 >18m 先不慌——持续 3.5 秒且没在前进才算偏离。
                // 前进容忍：偏离期间路径进度又前进 ≥9m 说明在赶路/抄近道，不算偏离。连续 3 次才停；刚切换目标本轮跳过。
                // 2026-09-08 重写：距离改"到路线的垂直投影距离"、进度改"沿路投影进度"——稀疏内置路线
                // （寺门↔劫波/寺门↔入口，长直段无中间点）走路段中点时距最近顶点 >18m，旧"距最近点"
                // 判定把正常走路误判成偏离，每 3.5 秒重规划一次（实测"走反了↔回头"横跳的另一半根因）。
                ProjectPolyline(_path, pos, out float projWalked, out float projOff, out bool noSameFloor, out float projZGap);

                // ── 换层闸门（2026-10-24）──
                // 两条触发，都是"脚下的路线已经不作数了"：
                //   ① 同层投影落空（noSameFloor）、且最近那段差 ≥5m（FloorDriftCm）——人换了一层
                //      （上楼走的是别的楼梯/从旁边跳上去/掉到下一层），离得最近的那段在另一层；
                //   ② 单拍 Z 跳 ≥5m：掉下去了/被托上去了/被传送了，路线同样作废。
                // 以前这两种都得等「偏离 18m 持续 3.5 秒」才重算；这 3.5 秒里信标一直在指楼下那截
                // （浮屠界 04:08 实录：接回点落到楼下、播"在身后 6 米"）。现在当场重问一次。
                // 节流：3 秒冷却 + 一轮导航最多 3 次，回到正常同层就清零（防"算完还是找不到同层"每拍重算）。
                bool zJump = hasPos && !float.IsNaN(prevZ) && Math.Abs(pos.Z - prevZ) >= FloorJumpCm;
                bool floorLost = noSameFloor && projZGap >= FloorDriftCm;
                if (!replanned && (floorLost || zJump)
                    && _floorReplanCount < MaxFloorReplans
                    && Environment.TickCount - _floorReplanTick >= FloorReplanCooldownMs)
                {
                    _floorReplanCount++;
                    _floorReplanTick = Environment.TickCount;
                    if (_floorReplanCount == 1) A11yTolk.Speak("换了一层，重新找路", interrupt: true);   // 第二次起静默，只记日志
                    A11yLog.Warning($"[路线跟随] 换层重算（第 {_floorReplanCount}/{MaxFloorReplans} 次）："
                                    + (zJump
                                        ? $"人 z 单拍跳 {Math.Abs(pos.Z - prevZ) / 100f:F1}m（掉下去/被托上去）"
                                        : $"折线上没有同层路段（±{FloorBandCm / 100f:F0}m），最近那段差 {projZGap / 100f:F1}m 高")
                                    + $"，人=({pos.X:F0},{pos.Y:F0},{pos.Z:F0})");
                    if (ComputeRoute(pos, reason: "换层重算"))
                    {
                        _offRouteSince = 0L;
                        _offRouteStartProgress = 0f;
                        _offRouteCount = 0;
                        _endReplanCount = 0;
                        // 800ms 静默：别跟刚播的「沿内置路线行走」抢耳朵（原来是偏离重规划后的 2 秒静默）
                        _nextStepAtMs = Environment.TickCount + 800;
                    }
                    else
                    {
                        A11yLog.Warning("[路线跟随] 换层重算失败（NavMesh 无路径），保持原路线继续跟随");
                    }
                    return;   // 这一拍收工，下一拍按新路线再看
                }
                // 回到正常同层：计数复位（下次真换层还能重算 3 次）
                if (!floorLost && !zJump) { _floorReplanCount = 0; }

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
                        return;   // 2026-10-12 §4.2：原 continue —— 这一拍收工，下一拍再看
                    }
                    // 确认窗口：持续不足 3.5 秒 → 继续观察，不重规划
                    if (Environment.TickCount - _offRouteSince < OffRouteConfirmMs)
                    {
                        return;   // 2026-10-12 §4.2：原 Thread.Sleep(100) + continue —— 下一拍（200ms 后）再看
                    }
                    // 确认偏离 → 重规划
                    _offRouteCount++;
                    if (_offRouteCount >= 3)
                    {
                        A11yTolk.Speak("当前位置离路线太远，无法导航，请返回道路上再试", true);
                        A11yLog.Warning("[路线跟随] 连续偏离 3 次，停止跟随");
                        FinishFollow(session); return;
                    }
                    // 内置路线续接（2026-09-29）：人还在这条内置折线的管辖里（本次导航用过折线、目标没换）
                    // → 由 ComputeRoute 播报"带你回到路线上最近的点…"，这里别先叠一句"正在重新规划"。
                    bool toCache = CacheRejoinApplies(pos, new FVector(_goalX, _goalY, _goalZ));
                    if (!toCache) A11yTolk.Speak("已偏离路线，正在重新规划", true);
                    if (!ComputeRoute(pos, reason: toCache ? "偏离回到内置路线" : "偏离重规划"))
                    {
                        A11yLog.Warning("[路线跟随] 重规划失败，停止");
                        FinishFollow(session); return;
                    }
                    _offRouteSince = 0L;
                    _offRouteStartProgress = 0f;
                    _endReplanCount = 0;   // 偏离重规划=全新路线，截断续航计数清零
                    _nextStepAtMs = Environment.TickCount + 2000;   // 2026-10-12 §4.2：原 Thread.Sleep(2000) 的静默期（时间闸，不占线程）
                    return;   // 2026-10-12 §4.2：原 continue —— 这一拍收工，下一拍再看
                }
                // 未偏离：清空偏离状态
                _offRouteSince = 0L;
                _offRouteStartProgress = 0f;
                _offRouteCount = 0;

                // 窄桥居中引导（2026-09-26 蛛丝桥）：走进关卡数据里抠出来的桥面中线范围就切换"过桥模式"——
                // 信标改钉中线（NavigationBeacon 内部读 NarrowCenterline），弯道/里程播报让位给横向纠偏。
                // 不在窄桥上时 NarrowCenterline.Update 只做一次投影，行为与原来完全一致。
                bool wasNarrow = NarrowCenterline.Inside;
                string prevSurf = NarrowCenterline.Label;   // 离开时 _active 已清空，名词要在 Update 之前抓
                bool inNarrow = hasPos && NarrowCenterline.Update(pos, new FVector(_finalX, _finalY, _finalZ));
                // 2026-10-29（用户实测：走到独木桥头**没听到「上独木桥了」**）：进线这一拍如果人已经偏出 1 米以上，
                // 下面的横向纠偏（interrupt=true）会在同一拍把进线播报抢掉——日志实证 15:52:50.347「进入独木桥」、
                // .348 就「纠偏 偏左1.9米」，两句话同毫秒。所以进线这一拍先让播报落地，转折/纠偏推迟到下一拍（200ms 后）。
                bool justEntered = inNarrow != wasNarrow;
                if (justEntered)
                {
                    // 名词走数据（2026-10-29）：没配 label 的老中线（蛛丝桥）措辞一字不改
                    string surf = inNarrow ? NarrowCenterline.Label : prevSurf;
                    string noun = surf.Length == 0 ? "窄桥" : surf;
                    if (inNarrow)
                    {
                        string verb = NarrowCenterline.Reverse ? "下" : "上";
                        // 静默中线（2026-10-29，§silent）：只钉中线不出声——用户要求「只要过桥机制，不要播报」。
                        if (!NarrowCenterline.Silent) A11yTolk.Speak(surf.Length == 0 ? "上桥了，跟滴答走中线" : $"{verb}{surf}了，跟滴答走中线", interrupt: true);
                        A11yLog.Warning($"[窄桥] 进入{noun}（{(NarrowCenterline.Reverse ? "反向" : "正向")}），中线偏量 {NarrowCenterline.OffsetCm / 100f:F1}m，信标钉中线");
                    }
                    else
                    {
                        if (!NarrowCenterline.Silent) A11yTolk.Speak(surf.Length == 0 ? "过桥了" : $"过了{surf}", interrupt: false);
                        A11yLog.Warning($"[窄桥] 已离开{noun}");
                        _narrowWarnSide = 0;   // 出桥复位：下次上桥还能从"没报过"开始（2026-11-02 随播报恢复）
                    }
                }
                if (inNarrow && !NarrowCenterline.Finished && !justEntered)
                {
                    // ① 桥面转折第一时间提醒（2026-09-26 用户要求）：中线方向变化 ≥20° 提前 8 米报、到点再报一次。
                    //    这条放在纠偏前面——转折没跟上会直接掉桥，比横向偏量更要紧。
                    if (NarrowCenterline.TryTakeBendCue(out string bendCue))
                    {
                        if (!NarrowCenterline.Silent) A11yTolk.Speak(bendCue, interrupt: true);   // §silent
                        A11yLog.Warning($"[窄桥] 桥面转折: {bendCue}（沿线 {NarrowCenterline.AlongCm / 100f:F0}m）");
                    }
                    // ② 横向偏量纠偏：>1 米才出声（1 米以内靠叮声自己找中线），按侧别去重 + 2 秒节流。
                    //    2026-11-02 恢复（用户原话「把那个偏离播报放回来吧，但只针对独木桥生效，楼梯那些不需要生效，
                    //    保留中线密集声呐中线就好」）。恢复时只加了一条闸：**只看桥、不看楼梯**——
                    //    判据在 NarrowCenterline.WarnLateral（label 是「楼梯」就不报；§silent 只静默叙述类播报，不挡这一条）。
                    //    历史：2026-10-29 曾按用户要求整块删过一次（当时想靠"叮声 + 自动转视角"两条兜住），
                    //    实机证明这两条任一被原生锁定或路线中断掐掉，人就完全没有横向提示了，2026-11-02 恢复。
                    if (NarrowCenterline.WarnLateral)
                    {
                        int side = NarrowCenterline.OffsetCm > NarrowCenterline.WarnLateralCm ? 1
                                 : (NarrowCenterline.OffsetCm < -NarrowCenterline.WarnLateralCm ? -1 : 0);
                        long nowTick = Environment.TickCount;
                        if (side != 0)
                        {
                            if (side != _narrowWarnSide || nowTick - _narrowWarnTick > 2000)
                            {
                                _narrowWarnSide = side;
                                _narrowWarnTick = nowTick;
                                string w = side > 0
                                    ? $"偏右{NarrowCenterline.LateralCm / 100f:F1}米，往左回"
                                    : $"偏左{NarrowCenterline.LateralCm / 100f:F1}米，往右回";
                                A11yTolk.Speak(w, interrupt: true);
                                A11yLog.Warning($"[窄桥] 纠偏: {w}（沿线 {NarrowCenterline.AlongCm / 100f:F0}m）");
                            }
                        }
                        else if (_narrowWarnSide != 0)
                        {
                            _narrowWarnSide = 0;   // 回中复位：下次偏出还能再报
                        }
                    }
                }

                // 进度播报（起步播报已在寻路后立即执行）
                // 2026-10-03：原来这里先问 AnnounceTurn（弯道"前方X米左转/右转"+"到点左转/右转"），
                // 它播了就跳过进度——用户要求导航时不出转向指令，AnnounceTurn 及其同轮互掐逻辑一并删除；
                // 进度句本身不变，仍是"剩余N米，方位"（方位词按用户要求保留）。
                // 2026-09-26：窄桥上不播里程——纠偏滴答优先级最高，抢话会让人抓不住中线
                // 2026-10-05（用户需求）：到点自动播报插在进度句前面，同一轮只出一声——跨过路径点时念
                // "方位，距离约N米"（口径同短按上键），这一档的"剩余N米"就不念了（同一个数不报两遍）。
                if (!inNarrow)
                {
                    // 本轮刚重新寻过路（接力换段/接力落脚点到/截断续航）→ projWalked 还是旧路线上的数，
                    // 拿它去比新路线的累计距离会凭空跨过好几个点：这一轮不问，下一轮按新路线重算
                    // （ComputeRoute 已把记账压在玩家所在的点上，那一句不会丢）。
                    bool nodeSpoke = !replanned && AnnounceNodeArrival(projWalked, pos, yaw);
                    if (nodeSpoke) _lastProgressM = (int)(remaining / (ProgressStepM * 100f)) * ProgressStepM;
                    else AnnounceProgress(remaining, yaw, near, pos);
                }

                // 声呐信标（NavigationBeacon，接自大佬版）：导航中每 0.5 秒一声空间"叮"指向路线前方拐点
                // （2026-09-14 用户要求半秒一次）。响铃节流在 NavigationBeacon 内部（BeaconPingIntervalMs=500），
                // 这里每轮都喂一次；循环周期 600→200ms 也是本次改的——原来一轮 600ms，
                // 内部就算设 500ms 也只能 600ms 才轮到一次，半秒节奏出不来。
                // 战斗期间**照常响**（2026-10-07 撤掉战斗闸门后：战斗中与战斗外一样）。独立声道，不与扫描/预警叮抢。
                // 2026-10-09 用户新口径：**只在战斗主页面响**（背包/土地庙/修行页/mod 的门/CG 里停、回来立刻恢复）——
                // 闸在 NavigationBeacon 内部（_uiGateOpen，由上面那趟投递里的 RefreshUiGate 刷新），这里照旧每轮喂一次。
                if (hasPos)
                {
                    NavigationBeacon.Update(_path, _cumCm, walked, pos, yaw, new FVector(_goalX, _goalY, _goalZ));
                }

                // 2026-10-12 §4.2：原这里是 Thread.Sleep(200)（循环周期 600→200 于 2026-09-14，
                // 让声呐真按 500ms 出声）——现在这一拍由游戏每帧泵按 200ms 节流，节拍不变、不占线程。
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线跟随] 异常: {ex}");
            FinishFollow(session);
        }
    }

    /// <summary>导航收尾（原来的 <c>finally</c> 块，2026-10-12 §4.2 搬成方法：一拍式调用里
    /// "退出"分好几种，收尾集中在这里）。
    /// <b>只在自己仍是会话主人时做</b>（2026-09-18 的高危修复口径）：<c>StopIfOwner</c> 打旗/换令牌后，
    /// 旧的那一拍最多还要 200ms 才轮到，这期间玩家若已重新发起导航，旧的再挂起信标、清
    /// <c>_running/_owner</c>，就会连新路线一起干掉（新导航没叮声）。</summary>
    static void FinishFollow(object session)
    {
        if (!ReferenceEquals(_session, session)) return;   // 已被新会话接管：一个字都不碰
        GameFrameTick.Unregister(_tickEntry);   // 2026-10-12 §4.2：从每帧泵上摘掉这一拍
        _tickEntry = null;
        _session = null;
        NavigationBeacon.SuspendRoute();   // 声呐信标挂起（2026-09-03）：导航结束/这一路退出后不再响
        _narrowWarnSide = 0;               // 窄桥纠偏状态复位（2026-09-26；2026-11-02 恢复播报时一并恢复）
        _cacheRouteNarrow = false;         // 内置折线到达闸门复位（2026-09-27）
        _cacheGateSpoke = false;
        _floorReplanCount = 0;             // 换层闸门复位（2026-10-24）
        _floorReplanTick = 0L;
        _lastTickZ = float.NaN;
        _cachePath = null;                 // 内置折线续接状态复位（2026-09-29）
        _cacheGoal = default;
        // 自动转视角（2026-10-24）：导航收工→运行时状态清零（不出声；开关与"退出"标记不动，
        // 下一次导航的第一次路线重算会把它们理顺）。位置在 _running=false 之前无所谓：它只清自己的字段。
        AutoPath.OnRouteStopped();
        lock (Lock)
        {
            _running = false;
            _owner = null;   // 导航结束：发起者解除绑定
            _backupGoal = null;   // 备用坐标一次性（2026-08-14）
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
        /// <summary>接力点链（2026-09-20）：有值时这条路线走"接力点分段导航"（一段一段问怪物导航），
        /// 不再用 Points 折线。</summary>
        public List<FVector> Relays = new();
        /// <summary>单向路线（2026-09-26 用户要求）：数据里写 <c>"oneway":true</c> 表示这条只能从 From 走到 To。
        /// 典型是"一路往下跳"的落差路——反向（To→From）照常会命中端点，但落差是跳下来的、爬不上去，
        /// 命中后只会把人往崖上引，所以反向匹配直接跳过（回程靠传送）。默认 false = 双向复用（其他内置路线照旧）。</summary>
        public bool OneWay;
        /// <summary>折线平面全长（cm，与日志里的"全长"同口径：各段平面距离累加）。加载时算一次，
        /// 给端点闸门（<see cref="CacheGateRatio"/>）和"命中多条按贴合度挑"用——以前是每次匹配现算。</summary>
        public float LenCm;
    }

    static readonly List<CachedPath> _bundledPaths = new();
    /// <summary>路线网规划器（2026-10-24）用：把已加载的内置路线交给它建网（只读遍历）。</summary>
    internal static IReadOnlyList<CachedPath> BundledPaths => _bundledPaths;
    /// <summary>路线网规划器（2026-10-24）用：单独问一次 NavMesh（不播报、不动任何跟随状态）——
    /// 它拿去问"接驳段"能不能顺着走，问不通就按直线带过去。</summary>
    internal static List<FVector>? NavPathForPlan(FVector a, FVector b) => ComputePathOnly(a, b, out _);
    const float CacheMatchCm = 5000f; // 起点/终点匹配半径上限 50m（2026-08-16：30→50，覆盖广谋Boss场地离NavMesh端点约37m的断口）
    /// <summary>端点闸门随路线长度收缩（2026-10-25 用户报的"50 米判定"问题）：闸门 = min(50m, max(10m, 0.45×全长))。
    /// <para><b>为什么</b>：50m 这个固定半径对长路线是"你在这个入口附近"，对**整条不到 50m 的路线就等于没判定**——
    /// 一条 12.1m 的路线（#126 袁守诚→赤尻马猴）用 50m 半径，等于"你站它 50m 外也算在它头上"。
    /// 实测 2026-10-24 19:06:06（一念壁→不白 #140，全长 49.8m）：人已经走到起点前方 44m 仍然命中，
    /// 折线首点还是起点 → 紧接着「起点顺移到脚下 / 全长=51m / 剩余50m」，把走掉的 44m 又还给人，
    /// 人被迫回头重走 → 用户原话"在中间转圈圈，从而无法到达目的地"。</para>
    /// <para><b>为什么正好是 0.45</b>：必须 &lt; 0.5。两端相距 L 时，闸门 &lt; L/2 意味着
    /// 「起点贴着 From」和「起点贴着 To」在三角不等式下不可能同时成立——**正向/反向的歧义分支直接消失**，
    /// 也就没有"人走到路线中段时方向翻面"这回事（那是老口径的方向判据含玩家位置的病根）。
    /// 0.45 还顺手留出 0.1L 的中段死区（路线正中间不单独命中任何一头）。</para>
    /// <para><b>影响面</b>：L ≥ 111.1m 时 0.45L ≥ 50m，**长路线一个字节不变**（广谋那条 #0 长 116.8m、
    /// 断口 37m，照旧 50m）。145 条里 32 条闸门变小：10 条 ≤50m、22 条 50~110m。最险的是
    /// #6 黑风山敲钟↔广谋（86.7m，要跨 37.6m 断口 → 新闸门 39.0m，余量 1.4m）——2026-10-25 用户确认可收：
    /// 「第一和第二章有路线规划器，你放心改就是了」（少了单条直达，规划器还能用接驳+换乘走到）。</para></summary>
    const float CacheGateRatio = 0.45f;
    /// <summary>闸门下限 10m（见 <see cref="CacheGateRatio"/>）：再短的路线也不低于这个，留给站点坐标误差
    /// （实测同图坐标点与路线端点差 0~3.6m）。</summary>
    const float CacheMinGateCm = 1000f;
    /// <summary>端点匹配的高度闸门（2026-09-26）：内置路线端点原先只看平面距离，盘丝洞这类叠层图会把
    /// 「同一 X/Y、差几十米高」的两层误判成同一条路线的两端——实测 10:50/11:19 从落点b（落点a 同样）
    /// 导航到「猪八戒剧情」，躺在 z≈8781~398 的「碎玉池→花间桥」那条（33 点/313 米）被误命中，
    /// 播报「沿内置路线行走」并把 313 米折线当成路线走。现有 10 条路线两端跟最近站点的最大高差只有
    /// 1.1 米，所以 5 米闸门放行全部真命中、挡掉这种几十米的假命中（判定见 EndpointHit）。</summary>
    const float CacheMatchZCm = 500f; // 端点高度容差 5m（配合上面 50m 平面半径）
    /// <summary>内置折线"走到才算到"闸门（2026-09-27 若仙庵实测）：折线是真人走通的一条路、末点就在目标脚下，
    /// 而当时"到目标平面 8m 就报到达"在盘丝洞这种上下叠层的图上会提前收工——实测：播报「已到达」时人还在若仙庵北
    /// 9.6m，够不着土地庙的交互距离（6.0m）→ 没有上香提示，用户报"播报我到达了，但周围没有土地庙"。
    /// 改为：本次导航用过内置折线、且折线末点确实落在目标 ArriveCm 内（=这条路真走到目标脚下）时，
    /// 到达判定改成**盯着折线末点**（记在 _cacheEndPt，不受后续截断续航换路径影响）：
    /// 离末点平面 ≤3m、高差 ≤4m 才算到（高差闸门专治"同一平面位置的上下层"假到达）。
    /// 折线末点离目标很远的老路线（如录到半路的）不受影响，照旧走 ArriveCm 判定。
    /// 2026-10-04：ArriveCm 由 8 米收紧到 3 米，本闸门的平面阈值同步 5m → 3m（否则它会比主判定更松、形同虚设）。</summary>
    const float CacheArriveEndCm = 300f;   // 内置折线：离折线末点 3m 以内才算到
    const float CacheArriveZCm = 400f;     // 且高差 ≤4m（防上下层同平面位置的假到达）
    const float CacheArriveGoalCm = 200f;  // 兜底：已贴到目标 2m 内也算到（比主判定更紧，不冲突）
    /// <summary>「到目标」的纵向闸门（2026-10-19 加，8m）：<c>goalDist</c> 与 <c>CacheArriveGoalCm</c> 全是**平面**
    /// 距离，叠层图上会把人判成"已经到了"。起因＝2026-10-19 09:18:43 实机（浮屠界-下层 → 浮屠界-上层那条 1168m
    /// 螺旋 #118）：人还在 -403 那一层、目标在三层 -337，日志先按末端闸门拦了一次
    /// <c>「内置折线末端闸门：… 平面差 2.1m 高差 65.0m」</c>，200 毫秒后却
    /// <c>「已到达 人=(84194,65263,-40293) 目标=(84130,65154,-33687) 高差=-66.1m 平面差=1.3m」</c>
    /// ——1.3m ≤ <c>CacheArriveGoalCm</c> 的 2m 兜底把 66 米高差放行了。用户原话「他说我到了，其实还没有到，
    /// 真实目的地在我头上六十多米」。
    /// 阈值取 8m：真到过点的实测高差是 0.03~1.6m，站点坐标自身的 z 误差见过 3.6m，两头加起来 5.2m；
    /// 而盘丝洞/浮屠界的层间距是 10~33m，8m 挡得住叠层假到达、放得过这些真误差。</summary>
    const float ArriveZCm = 800f;

    // ── 同层判定与换层重算（2026-10-24，用户转达的"先把高度查清楚再指路"落地第一、二步）──
    /// <summary>同层带（±3m）：路线点跟玩家高度差在这个范围内，才算"脚下这一层"的路段。
    /// <para><b>由来</b>（2026-10-24 04:08 浮屠界实测）：人在塔里上了一层，折线上"离他最近的点"落到了
    /// **楼下那层**——层高 33m，但楼下那截就在脚底下；他这一层往上走的那截虽然同层，却在一百多米外。
    /// 三维最近点选出来在**身后 6 米**，信标一路指后（日志 <c>接回最近点（在身后6m）</c>）。
    /// 毛病在于**「近」和「同层」不是一回事**：选点只看三维直线距离，上下叠着的图里必然挑错层。
    /// 现在三处选点（<see cref="NearestIndex"/> / <see cref="ProjectNearestPoint"/> /
    /// <see cref="ProjectPolyline"/>）先把不同层的路段从候选里剔掉，再比远近。</para>
    /// <para><b>为什么是 3m</b>：真到过点的实测高差是 0.03~1.6m（见 <see cref="ArriveZCm"/> 的注释），
    /// 再留出台阶和折线插值的余量；而盘丝洞/浮屠界的层间距是 10~33m——3m 挡得住上下层、放得过
    /// 同一层里的坡度起伏。</para></summary>
    const float FloorBandCm = 300f;

    /// <summary>换层重算的 Z 跳变阈值（5m）：单拍（200ms）内玩家高度变了这么多 = 掉下去/跳下去/被托上去，
    /// 脚下的路线已经不作数，当场重算，不等"偏离持续 3.5 秒"。平地上跳一下约 1.5m、爬 32° 的坡每拍
    /// 约 1.3m，都够不到 5m。</summary>
    const float FloorJumpCm = 500f;

    /// <summary>换层重算的高度门槛（5m）：同层投影落空、且最近那段跟自己差这么多高，才算"人真的在另一层"。
    /// 不只凭"落空"就重算，是因为 NavMesh 把起点吸附到网格上、人站在矮台/箱子上时，同层带也可能落空
    /// （那种落差一般只有一两米）。盘丝洞/浮屠界的层间距是 10~33m，5m 只放真换层进来。</summary>
    const float FloorDriftCm = 500f;

    /// <summary>换层重算的节流：冷却 3 秒 + 一轮导航最多 3 次（两条闸门防"重算完还是找不到同层"时每拍都算）。
    /// 一旦回到正常的同层状态，<see cref="_floorReplanCount"/> 清零、重新计数。</summary>
    const int FloorReplanCooldownMs = 3000;
    const int MaxFloorReplans = 3;
    static int _floorReplanCount;
    static long _floorReplanTick;
    /// <summary>上一拍的玩家高度（单拍 Z 跳变的判据；没在导航时是 NaN）。</summary>
    static float _lastTickZ = float.NaN;
    static bool _cacheRouteNarrow;         // 本次导航用过内置折线（用过就整段收紧到达判定）
    /// <summary>内置路线续接的"走到头了"门槛（2026-09-29）：玩家离折线末点 15m 以内就判折线走完，
    /// 续接让位给正常收尾（末端闸门 / 截断续航换 NavMesh 小腿）。</summary>
    const float CacheRejoinDoneCm = 1500f;
    static bool _cacheGateSpoke;           // 闸门拦下到达时的提示只报一次
    static FVector _cacheEndPt;            // 本次导航所用内置折线的末点（到达闸门用）
    /// <summary>本次导航正在走的那条内置折线（2026-09-29，行进方向已排好；虚拟起点那点改动不算在内）。
    /// 偏离重规划时靠它把玩家接回原路线——见 TryCacheRejoin。换目标/新导航/线程收尾时清空。</summary>
    static List<FVector>? _cachePath;
    /// <summary>上面那条折线配的目标坐标（2026-09-29）：目标换了就不是"接回原路线"了，不续接。</summary>
    static FVector _cacheGoal;
    /// <summary>本次导航是不是**路线网规划器**排出来的、中途要换乘几次（2026-10-24）。
    /// 只在起步播报里用一次：<c>「前往地狼，全长302米，换乘1次」</c>（用户口径：换乘播报别啰嗦，
    /// 就在原来那句上加一句）；跟随途中到了换乘站一声都不出。0 = 不是规划出来的路线。</summary>
    static int _planTransfers;

    /// <summary>内置路线文件（bundled-paths.json，随 mod 打包）。</summary>
    static string BundledPathFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "bundled-paths.json");

    /// <summary>窄桥中线文件（bundled-narrow.json，随 mod 打包）：过桥提示的唯一数据源，和内置路线无关。</summary>
    static string BundledNarrowFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "bundled-narrow.json");

    /// <summary>解析中线文件（bundled-narrow.json）：每条 = {map, label?, activeGoalAboveZ?, note, line:[{x,y,z},…]}。
    /// 2026-10-29：label／activeGoalAboveZ 都是可选键，缺省时行为与原来（蛛丝桥）一字不差。</summary>
    static List<(string map, string label, bool silent, float goalAboveZ, List<FVector> pts)> ParseNarrowFile(string filePath)
    {
        var result = new List<(string, string, bool, float, List<FVector>)>();
        if (!File.Exists(filePath))
        {
            A11yLog.Warning($"[窄桥] 中线文件不存在: {filePath}");
            return result;
        }
        var text = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
        var p = new AreasData.JsonParser(text);
        var arr = p.ParseArray();
        foreach (var obj in arr)
        {
            if (obj is not Dictionary<string, object> od) continue;
            string map = "";
            string label = "";
            bool silent = false;
            float goalAboveZ = float.NegativeInfinity;
            var pts = new List<FVector>();
            foreach (var kv in od)
            {
                switch (kv.Key)
                {
                    case "map": map = kv.Value as string ?? ""; break;
                    case "label": label = kv.Value as string ?? ""; break;
                    case "activeGoalAboveZ": goalAboveZ = (float)Num(kv.Value); break;
                    case "silent": silent = kv.Value is bool sb && sb; break;
                    case "line":
                        if (kv.Value is List<object> ll)
                        {
                            foreach (var pv in ll)
                            {
                                if (pv is not Dictionary<string, object> pd) continue;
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
                                pts.Add(new FVector((float)x, (float)y, (float)z));
                            }
                        }
                        break;
                }
            }
            if (pts.Count >= 2) result.Add((map, label, silent, goalAboveZ, pts));
        }
        A11yLog.Info($"[窄桥] 中线加载: {result.Count} 条");
        return result;
    }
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
            // 窄桥中线（2026-09-26 蛛丝桥）：单独一个文件（bundled-narrow.json），与内置路线无关——
            // 2026-09-26 用户要求"内置路线不需要了，但过桥提示还要"，所以桥面中线从路线条目里搬出来独立加载。
            try
            {
                var narrowLines = ParseNarrowFile(BundledNarrowFile);
                NarrowCenterline.SetLines(narrowLines);
            }
            catch (Exception nex)
            {
                A11yLog.Warning($"[窄桥] 中线加载失败: {nex.Message}");
            }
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
            List<FVector>? relays = null;
            bool oneWay = false;
            foreach (var kv in od)
            {
                switch (kv.Key)
                {
                    case "map": map = kv.Value as string ?? ""; break;
                    case "note": note = kv.Value as string ?? ""; break;
                    case "oneway": oneWay = kv.Value is bool ow && ow; break;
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
                    case "relays":
                        // 接力点链（2026-09-20）：与 points 同结构，只是语义是"一段一个点"
                        if (kv.Value is List<object> lr)
                        {
                            relays = new List<FVector>();
                            foreach (var pv in lr)
                            {
                                if (pv is not Dictionary<string, object> pd3) continue;
                                double x = 0, y = 0, z = 0;
                                foreach (var pk in pd3)
                                {
                                    switch (pk.Key)
                                    {
                                        case "x": x = Num(pk.Value); break;
                                        case "y": y = Num(pk.Value); break;
                                        case "z": z = Num(pk.Value); break;
                                    }
                                }
                                relays.Add(new FVector((float)x, (float)y, (float)z));
                            }
                        }
                        break;
                }
            }
            bool hasPoints = pts != null && pts.Count >= 3;
            bool hasRelays = relays != null && relays.Count >= 2;
            if (map == "" || (!hasPoints && !hasRelays)) continue;
            // 折线平面全长（2026-10-25）：闸门随长度收缩要用，加载时算一次（口径同日志"全长"：平面累加）
            float lenCm = 0f;
            if (hasPoints)
                for (int i = 1; i < pts!.Count; i++) lenCm += DistanceCm(pts[i - 1], pts[i]);
            result.Add(new CachedPath
            {
                Map = map,
                Note = note,
                From = from,
                To = to,
                Points = pts ?? new List<FVector>(),
                Relays = relays ?? new List<FVector>(),
                OneWay = oneWay,
                LenCm = lenCm,
            });
        }
        return result;
    }

    /// <summary>
    /// 接力点链匹配（2026-09-20）：起点/终点与数据条目两端 50m 内命中即启用（正向/反向）。
    /// 反向命中时把接力点序列反过来（从天真顶往下走）。
    /// </summary>
    static bool TryRelayRoute(FVector origin, FVector goal, out List<FVector> relays, out string note)
    {
        relays = new List<FVector>();
        note = "";
        foreach (var cp in _bundledPaths)
        {
            if (cp.Map != GameState.CurrentMapName) continue;
            if (cp.Relays.Count < 2) continue;
            bool reverse;
            if (EndpointHit(origin, cp.From) && EndpointHit(goal, cp.To))
                reverse = false;
            else if (EndpointHit(origin, cp.To) && EndpointHit(goal, cp.From))
            {
                if (cp.OneWay) continue;   // 单向路线（如六跳落差路）不反向复用（2026-09-26）
                reverse = true;
            }
            else
                continue;
            relays = new List<FVector>(cp.Relays);
            if (reverse) relays.Reverse();
            note = cp.Note;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 接力点链·单段规划（2026-09-20 用户方案）：把关卡数据解包出的接力点一段一段串起来，
    /// 每段都走同一个"怪物导航"（FindPathToLocation）——第六章 NavMesh 是运行时生成的，
    /// 一次问 1413m 必然失败，但每段只有几十米，网格够得着。
    /// 返回 false = 这条路线不是接力点链（调用方走原来的流程）；
    /// 返回 true 且 path.Count≥2 = 本段目标已定（_goal*）并问出路径；
    /// 返回 true 且 path.Count&lt;2 = 连着顺延 RelaySkipTries 个点都问不通（已播报，该收工了）。
    /// </summary>
    static bool TryRelayLegPlan(FVector origin, FVector goal, out List<FVector> path, out string mode, out bool usedInterim)
    {
        path = new List<FVector>();
        mode = "";
        usedInterim = false;

        // ① 首次命中：登记接力点链（此后本路线一直走链，直到走完或换目标）
        if (!_relayActive)
        {
            if (!TryRelayRoute(origin, goal, out var relays, out var note)) return false;
            // 人已经站在终点跟前（30m 内）→ 这条链没意义。否则"到了以后再看一眼"会被从头拖回起点：
            // 盘丝洞-底层那条链 400m，起点=猪八戒剧情，站在土地庙前重新发起导航会被送回剧情平台（2026-09-26）。
            float toGoalCm = DistanceCm(origin, goal);
            if (toGoalCm < 3000f)
            {
                A11yLog.Info($"[接力点] 已在{_targetName}附近（{toGoalCm / 100f:F0}m），不用接力链，直接问路");
                return false;
            }
            _relayList = relays;
            _relayActive = true;
            _relayIndex = 0;
            _relayLastIndex = -1;
            _relaySameLegCount = 0;
            _relayFinalX = goal.X; _relayFinalY = goal.Y; _relayFinalZ = goal.Z;   // 真目标（天真顶）
            A11yLog.Warning($"[接力点] ✅ 启用接力点链：{relays.Count} 个点 → {_targetName}｜{note}");
            // 开始导航只播这一句（2026-09-29 用户要求）：之后整条链的子过程（第 N 段到了、走完链子、
            // 回路线…）一声不吭，只记日志。转弯/进度/到达/偏离这些通用播报照旧，不归接力点链管。
            A11yTolk.Speak("沿内置接力点行走", interrupt: false);
        }
        var list = _relayList;
        if (list == null || list.Count == 0) { _relayActive = false; return false; }

        // ② 已经站在接力点上（15m 内）就跳过，防原地打转
        while (_relayIndex < list.Count && DistanceCm(origin, list[_relayIndex]) < RelayArriveCm) _relayIndex++;

        // ②b 卡死保护（2026-09-20 重写）：判据从"同一段规划了几次"改成"有没有在靠近本段接力点"。
        //   老写法（同一段规划满 6 次就顺延）两头不讨好：正常的长段（100 多米）一路本来就要重规划好几次，
        //   容易被误判；真卡死时又太慢——实测第 17/33 段连规划 4 次就被"截断续航"判成"路径尽头"收工了。
        //   新写法：比本段历史最好成绩再近 5m 才算"在前进"，否则记一次停滞；连着 RelayStallLimit 次停滞 = 卡住。
        float toRelayCm = _relayIndex < list.Count ? DistanceCm(origin, list[_relayIndex]) : 0f;
        if (_relayLastIndex == _relayIndex)
        {
            if (toRelayCm < _relayLegBestCm - RelayStallProgressCm)
            {
                _relayLegBestCm = toRelayCm;         // 确实在靠近：刷新最好成绩，停滞清零
                _relaySameLegCount = 0;
            }
            else _relaySameLegCount++;
        }
        else
        {
            _relayLastIndex = _relayIndex;
            _relayLegBestCm = toRelayCm;
            _relaySameLegCount = 0;
        }

        // ②c 回到路线最近点（2026-09-20 用户需求）：跑丢了 / 卡住了，别只会"往前顺延"——
        //     要能带玩家回链上离他最近的那个点（**可能是身后**，这是关键）。
        //   两条主动触发：① 离链上最近的点超过 RelayLostCm（100m，人已经在路线外面）
        //                ② 本段连着 RelayStallLimit 次没靠近（卡住）
        //   第三条（前面几个点全问不通）在下面 ④b 里兜底。
        //   到达/离开回路线状态由 TryRelayRejoin 自己维护。
        FindNearestRelay(list, origin, out int nearIdx, out float nearDistCm);
        // 触发条件都带"确实没在前进"的前提：正常走长段时人会短暂离两端接力点都很远
        // （177m 的缺口段，中点是离两头各 88m），不加前提会把正常赶路误判成"跑丢了"。
        bool lost = nearDistCm > RelayLostCm && _relaySameLegCount >= 1;
        bool stalled = _relaySameLegCount >= RelayStallLimit && nearDistCm > 3000f;
        if (lost || stalled)
        {
            if (TryRelayRejoin(origin, list, nearIdx, nearDistCm, lost ? "离路线太远" : "本段卡住",
                               out path, out mode, out usedInterim) && path.Count >= 2)
                return true;
            // 回路线这条也定不出目标 → 落到下面正常流程（③ 顺延 / ④ 逐段接力），别在这儿死等
        }
        else if (_relayRejoinActive && nearDistCm < RelayArriveCm * 2f)
        {
            // 不再满足触发条件 **且** 人已经回到链上 30m 内 = 真的回来了 → 收工，恢复正常分段。
            // （只按"不再触发"就清会在卡住时反复播"已偏离路线"，所以必须带上距离条件。）
            _relayRejoinActive = false; _relayRejoinIdx = -1; _relayRejoinTries = 0;
            A11yLog.Info($"[接力点] 已回到路线附近（离链上最近点 {nearDistCm / 100f:F0}m），恢复按接力点分段");
        }

        // ③ 从当前点起用怪物导航问路；问不通就顺延下一个点（最多连着试 RelaySkipTries 个）
        int tried = 0;
        for (int i = _relayIndex; i < list.Count && tried < RelaySkipTries; i++, tried++)
        {
            var g = list[i];
            var np = ComputePathOnly(origin, g, out _);
            if (np != null && np.Count >= 2)
            {
                // 怪物导航会把目标吸附到最近的可行走网格上（水池/半空锚点尤其明显）。
                // 本段的真正目标要取"路径终点"（= 吸附后的落点）：拿原始坐标当目标的话，
                // 玩家永远走不到那个坐标，到达判定永远不触发 → 卡死（2026-09-20 实测）。
                var endPt = np[np.Count - 1];
                float endGap = DistanceCm(endPt, g);       // 吸附偏移
                if (endGap > RelayProjectMaxCm)
                {
                    A11yLog.Warning($"[接力点] 第 {i + 1}/{list.Count} 段目标点不在网格上（吸附偏 {endGap / 100f:F0}m），顺延");
                    continue;
                }
                if (DistanceCm(origin, endPt) < RelayArriveCm)
                {
                    // 吸附后的落点就在脚下 = 这个点已经到了 → 直接下一个
                    A11yLog.Warning($"[接力点] 第 {i + 1}/{list.Count} 段吸附落点已在脚下，跳过该点");
                    _relayIndex = i + 1;
                    _relayLastIndex = _relayIndex;
                    _relaySameLegCount = 0;
                    continue;
                }
                if (IsDegeneratePath(np, origin, g))
                {
                    // 落点在脚下却离接力点很远 / 路径比自己的直线还短：怪物导航"假装问通了"，当问不通。
                    A11yLog.Warning($"[接力点] 第 {i + 1}/{list.Count} 段是退化路径（全长 {PathLenCm(np) / 100f:F0}m，"
                                    + $"落点还差 {DistanceCm(endPt, g) / 100f:F0}m），顺延");
                    continue;
                }
                _relayIndex = i;
                _goalX = endPt.X; _goalY = endPt.Y; _goalZ = endPt.Z;   // 用吸附后的落点当本段目标
                _interimMode = false;    // 接力点链自己管落脚点
                _interimHops = 0;        // 新一段 = 落脚点预算重新给（逐段接力的段数上限）
                path = np;
                mode = "接力点";
                A11yLog.Warning($"[接力点] 第 {i + 1}/{list.Count} 段 → 原始({g.X:F0},{g.Y:F0},{g.Z:F0})"
                                + $" 吸附到({endPt.X:F0},{endPt.Y:F0},{endPt.Z:F0}) 偏{endGap / 100f:F0}m"
                                + $" 直线 {DistanceCm(origin, endPt) / 100f:F0}m 路径点={np.Count} 全长={PathLenCm(np) / 100f:F0}m");
                return true;
            }
            A11yLog.Warning($"[接力点] 第 {i + 1}/{list.Count} 段问不通（怪物导航没返回路径），顺延下一个点");
        }

        // ③b 链被"跳过"走完（末尾几个点都是"吸附落点已在脚下"）→ 最后一段交回真目标（2026-09-26）。
        //   旧版这里直接落到 ④：末尾的点被跳掉时一路收工，明明离目标只剩十几米。
        //   实测盘丝洞-底层（20:21:17）：第 18/18 段"已在脚下"被跳 → "顺延+逐段接力+回路线+小步走都问不通，收工"，
        //   当时人离土地庙只有 16 米，用户听到的却是"没有可走路径"。
        //   到达处理那一支本来就有"点走完 → 回真目标"的逻辑，这里把"跳过走完"也补上，两条路殊途同归。
        if (_relayIndex >= list.Count)
        {
            _relayActive = false;
            _relayRejoinActive = false; _relayRejoinIdx = -1; _relayRejoinTries = 0;
            _relayIndex = 0; _relayLastIndex = -1; _relaySameLegCount = 0; _relayLegBestCm = float.MaxValue;
            _goalX = _relayFinalX; _goalY = _relayFinalY; _goalZ = _relayFinalZ;
            _interimMode = false;
            var fin = new FVector(_relayFinalX, _relayFinalY, _relayFinalZ);
            A11yLog.Warning($"[接力点] {list.Count} 个点走完（含跳过），最后一段回真目标 {_targetName}，"
                            + $"直线 {DistanceCm(origin, fin) / 100f:F0}m");
            var finPath = ComputePathOnly(origin, fin, out var finMode);
            if (finPath != null && finPath.Count >= 2 && !IsDegeneratePath(finPath, origin, fin))
            {
                path = finPath;
                mode = finMode;
                return true;
            }
            A11yLog.Warning("[接力点] 走完了，最后一段回真目标也问不通，收工");
            path = new List<FVector>();   // 空路径 = 调用方按"无路径"收尾（别再绕一圈顺延）
            return true;
        }

        // ④ 顺延也不通 → 退回"逐段接力"，朝当前接力点方向先挪一段（至少往前走，下段再问）
        if (_relayIndex < list.Count)
        {
            var rGoal = list[_relayIndex];
            if (TryInterimGoal(origin, rGoal, out var hopPath, out var hop))
            {
                _finalX = rGoal.X; _finalY = rGoal.Y; _finalZ = rGoal.Z;   // 落脚点再问时问"这个接力点"
                _goalX = hop.X; _goalY = hop.Y; _goalZ = hop.Z;
                _interimBestCm = DistanceCm(origin, rGoal);
                path = hopPath;
                mode = "逐段接力";
                usedInterim = true;
                A11yLog.Warning($"[接力点] 第 {_relayIndex + 1}/{list.Count} 段改用逐段接力，落脚点在前方"
                                + $" {DistanceCm(origin, hop) / 100f:F0}m（离接力点还有 {DistanceCm(hop, rGoal) / 100f:F0}m）");
                return true;
            }
        }

        // ④b 顺延和逐段接力都问不通 → 最后一次机会：按"回到路线最近点"再试一次（2026-09-20）。
        //     （②c 那次可能因为"最近点就在脚下"直接放行过；走到这里说明前面几个点确实全堵着。）
        if (TryRelayRejoin(origin, list, nearIdx, nearDistCm, "前面全问不通", out path, out mode, out usedInterim)
            && path.Count >= 2)
            return true;

        // ④c 回路线也定不出目标（典型：最近的点就在脚下 = 人其实站在链上，只是前面那段网格还没生成）→
        //     朝当前段方向小步挪一段（25m），等动态网格跟上再问。这是最后的保底，不再往前顺延。
        if (_relayIndex < list.Count
            && TryInterimGoal(origin, list[_relayIndex], out var stepPath, out var stepHop, RelayRejoinHopCm))
        {
            var sGoal = list[_relayIndex];
            _finalX = sGoal.X; _finalY = sGoal.Y; _finalZ = sGoal.Z;
            _goalX = stepHop.X; _goalY = stepHop.Y; _goalZ = stepHop.Z;
            _interimBestCm = DistanceCm(origin, sGoal);
            _interimMode = true;
            _interimHops = 0;
            path = stepPath;
            mode = "小步走";
            usedInterim = true;
            A11yLog.Warning($"[接力点] 第 {_relayIndex + 1}/{list.Count} 段前方网格未生成 → 先小步挪一段"
                            + $"（落脚点在前方 {DistanceCm(origin, stepHop) / 100f:F0}m，离它还有 {DistanceCm(stepHop, sGoal) / 100f:F0}m）");
            return true;
        }

        SpeakNoPath(origin, new FVector(_relayFinalX, _relayFinalY, _relayFinalZ));
        A11yLog.Warning($"[接力点] 第 {_relayIndex + 1}/{list.Count} 段：顺延+逐段接力+回路线+小步走都问不通，收工");
        return true;   // path 为空 = 失败（已播报）
    }

    /// <summary>接力点链上离 origin 最近的接力点（3D）：输出下标与距离（cm）。</summary>
    static void FindNearestRelay(List<FVector> list, FVector origin, out int idx, out float distCm)
    {
        idx = -1; distCm = float.MaxValue;
        for (int i = 0; i < list.Count; i++)
        {
            float d = DistanceCm(origin, list[i]);
            if (d < distCm) { distCm = d; idx = i; }
        }
    }

    /// <summary>退化路径判定（2026-09-20 实测）：怪物导航问不到目标时会把目标吸附到最近的网格上，
    /// 返回一条"终点离目标几十米 / 路径短得离谱"的假路径。这种"成功"必须当失败，
    /// 否则二分寻路（TryInterimGoal）会以为问通了、拿它当落脚点，玩家原地打转——
    /// 实测第 17/33 段就是这么卡的（落脚点在 83m 外，返回的路径只有 1m）。
    /// 真路径不可能比"起点到它自己终点"的直线还短，所以长度小于直线一半即判退化。</summary>
    static bool IsDegeneratePath(List<FVector> np, FVector origin, FVector want)
    {
        if (np == null || np.Count < 2) return true;
        var endPt = np[np.Count - 1];
        if (DistanceCm(endPt, want) > RelayProjectMaxCm) return true;                    // 吸附偏移太大
        if (PathLenCm(np) < 0.5f * DistanceCm(origin, endPt)) return true;               // 比自己直线还短
        return false;
    }

    /// <summary>
    /// 回到路线最近点（2026-09-20 用户需求）：人跑到路线外面（回头弯走错一侧最常见）或前面几个
    /// 接力点暂时问不通时，目标改成"链上离我最近的那个接力点"——**可能是身后**，这是关键：
    /// 老逻辑只会往前顺延（`_relayIndex++`），越跳越远，最后卡在一条 1m 假路径上。
    /// 做法：① 直接问最近点；② 问不通就朝它方向小步走（25m，动态网格跟得上）。
    /// 目标点锁在 _relayRejoinIdx 上直到回到链上（回头弯两侧离得近，不锁会来回横跳）；
    /// 站到最近点 15m 内 = 已回到路线，进度接到它后面。
    /// 返回 true = 已经定好本段目标（path≥2）或已判定"就在最近点上"（path 空，调用方按新进度分段）；
    /// 返回 false = 回路线这条也走不通（调用方继续原流程）。
    /// </summary>
    static bool TryRelayRejoin(FVector origin, List<FVector> list, int nearIdx, float nearDistCm, string reason,
                               out List<FVector> path, out string mode, out bool usedInterim)
    {
        path = new List<FVector>();
        mode = "";
        usedInterim = false;
        if (nearIdx < 0 || nearIdx >= list.Count) return false;

        // 锁定目标：还在回路线途中就继续去同一个点（换点 = 回头弯两侧横跳）
        if (_relayRejoinActive && _relayRejoinIdx >= 0 && _relayRejoinIdx < list.Count)
            nearIdx = _relayRejoinIdx;
        if (!_relayRejoinActive || _relayRejoinIdx != nearIdx)
        {
            _relayRejoinIdx = nearIdx;
            _relayRejoinTries = 0;
        }

        bool behind = nearIdx < _relayIndex;
        var rg = list[nearIdx];

        // 已经站在最近点上 → 算回到链上了，进度接到它后面，让调用方正常分段
        if (DistanceCm(origin, rg) < RelayArriveCm)
        {
            _relayRejoinActive = false; _relayRejoinIdx = -1; _relayRejoinTries = 0;
            _relayIndex = nearIdx + 1;
            _relayLastIndex = _relayIndex;
            _relaySameLegCount = 0;
            _relayLegBestCm = float.MaxValue;
            A11yLog.Warning($"[接力点] 已回到路线（第 {nearIdx + 1}/{list.Count} 个点就在脚下；{reason}）");
            return false;
        }

        _relayRejoinTries++;
        if (!_relayRejoinActive)
        {
            _relayRejoinActive = true;
            A11yLog.Warning($"[接力点] 回到路线最近点：{reason}；链上最近的是第 {nearIdx + 1}/{list.Count} 个点，"
                            + $"在{(behind ? "身后" : "前方")} {nearDistCm / 100f:F0}m（当前进度第 {_relayIndex + 1} 段）");
        }
        else if (_relayRejoinTries == RelayRejoinTries)
        {
            A11yLog.Warning($"[接力点] 回路线第 {_relayRejoinTries} 次尝试仍问不通（第 {nearIdx + 1} 个点）");
        }

        // ① 直接问最近点
        var np = ComputePathOnly(origin, rg, out _);
        if (np != null && np.Count >= 2 && !IsDegeneratePath(np, origin, rg))
        {
            var endPt = np[np.Count - 1];
            if (DistanceCm(origin, endPt) >= RelayArriveCm)
            {
                _relayIndex = nearIdx;
                _relayLastIndex = _relayIndex;
                _relayLegBestCm = nearDistCm;
                _relaySameLegCount = 0;
                _goalX = endPt.X; _goalY = endPt.Y; _goalZ = endPt.Z;
                _interimMode = false;
                _interimHops = 0;
                path = np;
                mode = "回路线";
                A11yLog.Warning($"[接力点] 回路线 → 第 {nearIdx + 1}/{list.Count} 个点 吸附偏{DistanceCm(endPt, rg) / 100f:F0}m"
                                + $" 直线 {DistanceCm(origin, endPt) / 100f:F0}m 路径点={np.Count} 全长={PathLenCm(np) / 100f:F0}m");
                return true;
            }
        }

        // ② 直接问不通 → 朝它方向小步走（步子压到 25m 以内）
        if (TryInterimGoal(origin, rg, out var hopPath, out var hop, RelayRejoinHopCm))
        {
            _relayIndex = nearIdx;
            _relayLastIndex = _relayIndex;
            _finalX = rg.X; _finalY = rg.Y; _finalZ = rg.Z;
            _goalX = hop.X; _goalY = hop.Y; _goalZ = hop.Z;
            _interimBestCm = DistanceCm(origin, rg);
            _interimMode = true;
            _interimHops = 0;      // 小步走的段数预算重新给（每段最多 MaxInterimHops 步）
            path = hopPath;
            mode = "回路线";
            usedInterim = true;
            A11yLog.Warning($"[接力点] 回路线·小步走：朝第 {nearIdx + 1}/{list.Count} 个点挪一段（落脚点在前方"
                            + $" {DistanceCm(origin, hop) / 100f:F0}m，离它还有 {DistanceCm(hop, rg) / 100f:F0}m）");
            return true;
        }
        return false;
    }

    /// <summary>折线长度（cm，2D）——接力点日志对账用。</summary>
    static float PathLenCm(List<FVector> pts)
    {
        float total = 0f;
        for (int i = 1; i < pts.Count; i++) total += DistanceCm(pts[i - 1], pts[i]);
        return total;
    }

    /// <summary>
    /// 计算路线：优先 NavMesh 实时寻路（FindPathToLocation），失败或截断时查内置路线（2026-08-16），
    /// 返回 false = 无路径。
    /// fromInterimArrival（2026-09-19）：本次调用是"走到接力落脚点之后的再问一次"，
    /// 只影响再接力时的播报用词。
    /// </summary>
    /// <param name="reason">本次寻路的由头（发起导航/截断续航/玩家重询/CG恢复自动重询/偏离重规划…），
    /// 用于播报措辞分流（"偏离"那条走内置路线续接时只播偏离，不叠"沿内置路线行走"）。</param>
    static bool ComputeRoute(FVector origin, bool fromInterimArrival = false, string reason = "")
    {
        // 接力模式下发起的重规划（玩家重询/CG 恢复/截断续航）一律问"真目标"——
        // 用户要的是"现在能不能直接到王灵官"，能就换回全程路线（2026-09-19）
        var goal = _interimMode
            ? new FVector(_finalX, _finalY, _finalZ)
            : new FVector(_goalX, _goalY, _goalZ);
        bool usedInterim = false;
        string mode = "";
        List<FVector> newPath;
        bool usedCache = false;
        bool rejoinSpoke = false;   // ⓪b 续接且已播过"带你回到路线上最近的点"（下面别叠"沿内置路线行走"）
        bool usedRelay = false;
        _planTransfers = 0;         // 每一次规划都重算（2026-10-24）：这一轮没走规划器就没有换乘播报

        // ⓪ 接力点链优先（2026-09-20 用户方案）：命中就把"一次问 1413m"拆成"一段几十米"，
        //    每段都走同一个怪物导航；本段目标由 TryRelayLegPlan 写进 _goal*。
        if (TryRelayLegPlan(origin, goal, out var relayPath, out var relayMode, out var relayInterim))
        {
            if (relayPath.Count < 2) return false;   // 全部接力点都问不通（TryRelayLegPlan 已播报）
            newPath = relayPath;
            mode = relayMode;
            usedInterim = relayInterim;
            usedRelay = true;
        }
        // ⓪b 内置路线续接（2026-09-29 用户需求）：本次导航正在走内置折线、折线又还没走到头时，
        //    任何一次重规划（自动偏离/玩家按刷新/剧情CG恢复/续航）都别拿"当前位置"去撞端点匹配
        //    （人一走到中途就撞不上：端点门限只有 50m，内置路线当场丢掉、掉进 NavMesh 碎步）——
        //    把人接回这条折线上离他最近的一点，继续沿原折线走。放在 ① 前面 = 内置路线优先。
        else if (TryCacheRejoin(origin, goal, out var rejoinPath, out float rejoinOffCm,
                                out float rejoinDistCm, out bool rejoinBehind))
        {
            newPath = rejoinPath;
            usedCache = true;
            mode = "内置";
            // 折线相关状态一律照旧不动：_cachePath/_cacheGoal 还是这条路线，_cacheEndPt（末端闸门）
            // 和 _cacheRouteNarrow 也保持——这次只是"接回原路线"，不是换路线。
            A11yLog.Warning($"[路线跟随] 内置路线续接：人离折线 {rejoinOffCm / 100f:F0}m，接回最近点"
                            + $"（在{(rejoinBehind ? "身后" : "前方")}{rejoinDistCm / 100f:F0}m，路径点={newPath.Count}）");
            // 播报只给"偏离"这条由头（别的由头如截断续航/玩家重询进来时，下面还会播"沿内置路线行走"）
            if (reason.StartsWith("偏离", StringComparison.Ordinal))
            {
                rejoinSpoke = true;
                A11yTolk.Speak($"已偏离路线，带你回到路线上最近的点，在{(rejoinBehind ? "身后" : "前方")}{rejoinDistCm / 100f:F0}米", interrupt: false);
            }
        }
        // ① 内置路线优先（2026-09-07）：实测路线端点命中（50m 内、方向不限）
        // 即直接用——NavMesh 可能给出"网格连通、实际被挡墙/断崖卡死"的错误路线（小雷音寺-寺门
        // 方向实测：正向撞墙、反向可走），实测路线是真实走通的，永远可走（广谋→白雾泽同款）。
        else if (TryCacheRoute(origin, goal, out var cachePath))
        {
            newPath = cachePath;
            usedCache = true;
            mode = "内置";
            _cacheRouteNarrow = true;   // 内置折线到达闸门（2026-09-27）：本次导航收紧末尾到达判定
            _cacheGateSpoke = false;
            // 记下折线的末点（这条路实际走到的地方）——末尾续航重规划会换掉 _path，闸门必须盯这个点
            _cacheEndPt = cachePath.Count > 0 ? cachePath[cachePath.Count - 1] : new FVector(goal.X, goal.Y, goal.Z);
            // 记下这条折线本身（偏离续接用，见 TryCacheRejoin）：存一份拷贝——下面"虚拟起点"那段
            // 会就地改 newPath（Insert(0)/换首点），续接判定要的是折线的原始几何。
            _cachePath = new List<FVector>(cachePath);
            _cacheGoal = goal;
            A11yLog.Warning("[路线跟随] 用内置路线（端点命中优先）");
        }
        // ①b 路线网规划（2026-10-24 用户要求）：没有"一条线直达"时，看能不能"接驳 + 换乘"走网内。
        //    只对第一~四章生效（<see cref="RoutePlanner.AppliesHere"/>；2026-12-03 扩到第三、四章）；
        //    其余章节连试都不试，老的两条路（单条直达 → 游戏自己问路）一个字不变。
        //    规划结果是一整条折线（接驳段 + 若干段内置线 + 末段），交回去的还是原来那套跟随逻辑，
        //    换乘站在折线上只是"接缝"，走过去自然接上——不需要另写一套状态机。
        else if (RoutePlanner.TryPlan(origin, goal, out var plan) && plan.Path.Count >= 2)
        {
            newPath = plan.Path;
            usedCache = true;
            mode = "规划";
            _planTransfers = plan.Transfers;
            _cacheRouteNarrow = true;   // 与内置折线同口径：末端闸门/偏离续接都照旧生效
            _cacheGateSpoke = false;
            _cacheEndPt = newPath.Count > 0 ? newPath[newPath.Count - 1] : new FVector(goal.X, goal.Y, goal.Z);
            _cachePath = new List<FVector>(newPath);
            _cacheGoal = goal;
        }
        else
        {
            // ② NavMesh 实时寻路（怪物实际使用的 UE 导航）
            var np = ComputePathOnly(origin, goal, out mode);
            if (np == null || np.Count < 2)
            {
                // NavMesh 失败 → 备用坐标重试（2026-08-14：Boss 实测坐标在水面/崖下时，换岸边点）
                if (TryBackupGoal(origin, ref goal, out var bkPath))
                {
                    newPath = bkPath;
                    A11yLog.Warning($"[路线跟随] 主坐标不可达，备用坐标重试成功，目标切换到备用位置");
                }
                // ③ 逐段接力（2026-09-19 用户要求）：沿"目标方位"二分试探最远能问通的网格点，
                //    先带玩家走到那儿（落脚点本身是问出路径的，实打实可走）；到了自动再问一次。
                else if (TryInterimGoal(origin, goal, out var hopPath, out var hopPoint))
                {
                    newPath = hopPath;
                    usedInterim = true;
                    mode = "逐段接力";
                    _finalX = goal.X; _finalY = goal.Y; _finalZ = goal.Z;
                    _goalX = hopPoint.X; _goalY = hopPoint.Y; _goalZ = hopPoint.Z;
                    _interimBestCm = DistanceCm(origin, goal);
                    float hopM = DistanceCm(origin, hopPoint) / 100f;
                    float leftM = DistanceCm(hopPoint, goal) / 100f;
                    if (fromInterimArrival)
                        A11yTolk.Speak($"落脚点到了，再往前{hopM:F0}米", false);
                    else
                        A11yTolk.Speak($"到{_targetName}没有直达路径，先带你走到前方{hopM:F0}米的落脚点", false);
                    A11yLog.Warning($"[路线跟随] 接力第{_interimHops + 1}段: 落脚点在前方 {hopM:F0}m（离{_targetName}还有 {leftM:F0}m）");
                }
                else
                {
                    // 排队式（2026-08-10 修复）：打断式会掐掉刚播的"已锁定，XX，方位，距离"尾句
                    SpeakNoPath(origin, goal);
                    A11yLog.Warning($"[路线跟随] 无路径（NavMesh 寻路失败，且无内置路线/备用坐标）");
                    return false;
                }
            }
            else
            {
                newPath = np;
                // NavMesh 有路径但截断（终点离目标 >25m）→ 保留原路径走"截断续航"
                // （内置路线已在①优先匹配过，此处无需再查）
                // 2026-10-26 崖边落差探测（CliffProbe）按用户要求**先撤下**（归档在
                // _backup\落差探测-CliffProbe-20261026\）。要用时把那两个文件放回来，此处补：
                //   var tailPt = np[np.Count - 1];
                //   if (DistanceCm(tailPt, goal) > 2500f && DistanceCm(tailPt, origin) < 1000f
                //       && goal.Z < origin.Z - 300f)
                //       FThreading.RunOnGameThread(() => CliffProbe.Scan(origin, reason));
            }
        }
        if (!usedInterim)
        {
            // 全程路线（内置/实时/备用坐标）：目标就是 goal，接力状态清掉（2026-09-19）
            _interimMode = false;
            // 接力点链：_goal* 已在 TryRelayLegPlan 里设成本段接力点，不能拿真目标覆盖（2026-09-20）
            if (!usedRelay) { _goalX = goal.X; _goalY = goal.Y; _goalZ = goal.Z; }
        }
        else
        {
            _interimMode = true;
        }
        if (usedCache)
        {
            // 语音确认（2026-08-13）：排队式不掐起步播报
            // （偏离续接那次已经播过"带你回到路线上最近的点"，不再叠一句，2026-09-29）
            if (!rejoinSpoke) A11yTolk.Speak("沿内置路线行走", interrupt: false);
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
        _lastProgressM = 9999;
        // 到点自动播报的记账（2026-10-05）：起点记在玩家"已经跨过"的那个路径点上（沿线投影口径，
        // 不是离得最近的那个——玩家正站在两点之间时，最近点可能是身后那个，一进循环就白念一句）。
        try
        {
            ProjectPolyline(_path, origin, out float initWalked, out _);
            _lastNodeIdx = PassedNodeIndex(initWalked);
            _lastNodeCm = _cumCm[_lastNodeIdx];
            _lastNodeTick = 0L;   // 新路线不继承上一条的最小间隔计时
        }
        catch { _lastNodeIdx = 0; _lastNodeCm = 0f; _lastNodeTick = 0L; }
        A11yLog.Warning($"[路线跟随] 寻路模式={mode} 全长={total / 100f:F0}m 路径点={_path.Count}");
        // 2026-12-04：游戏刚给出一条能用的路 ⇒ 此刻人肯定能操作。若 CG 状态还挂着（结束通知漏发那种），
        // 就地清掉——这是"用玩家动作/游戏应答当触发"，不是定时轮询（用户明确否掉轮询）。
        CgSpeaker.NoteUserIntent("刚算出一条可用路线");
        // 自动转视角（2026-10-24 用户口径第 6/9/12 条）：**任何一次路线重算都算恢复**——
        // 新导航、刷新路线、偏离重规划、截断续航、换乘下一段…全走这一个出口，所以只挂在这里一处。
        // 它自己负责"只有真退出过才播「转视角恢复」"，同一段导航里连续刷新不重复念。
        AutoPath.OnRouteRecomputed(mode);
#if !WKA_STABLE
        // 开发版路线录制（Ctrl+E 开/关，2026-09-21 用户方案；2026-10-06 从归档分支捞回）：
        // 把这一次问出来并采纳的路线整条落盘，供事后固化成 bundled-paths.json 内置路线
        // （NavMesh 断口处靠"从通的那一侧"录一条反向复用）。只在调试版编译，稳定版没有这个键。
        Diag.RouteRecorder.Record(reason, _targetName, mode, origin,
            new FVector(_goalX, _goalY, _goalZ), _path);
#endif
        return true;
    }

    static long Num(object v)
    {
        if (v is long l) return l;
        if (v is double d) return (long)d;
        if (v is int i) return i;
        return 0;
    }

    /// <summary>内置路线端点命中判定（2026-09-26）：平面 ≤ gateCm 且高差 ≤ CacheMatchZCm。
    /// 只用平面距离是 2026-09-26 之前的老口径，盘丝洞叠层图上会跨层误命中（见 CacheMatchZCm 注释）。
    /// 无 gate 参数的重载保留 50m 固定半径，给**接力点链**用（<see cref="TryRelayRoute"/>：那一套没有折线、
    /// 两端是怪物站位，谈不上"路线全长"，不该跟着折线一起收）。折线匹配一律走带 gate 的重载。</summary>
    static bool EndpointHit(FVector a, FVector b)
        => EndpointHit(a, b, CacheMatchCm);

    /// <summary>带闸门的端点命中（2026-10-25）：闸门由 <see cref="CacheGateRatio"/> 按折线全长算出来，
    /// 见 <see cref="CacheMatchCm"/> 上面那段注释。</summary>
    static bool EndpointHit(FVector a, FVector b, float gateCm)
        => DistanceCm(a, b) <= gateCm && Math.Abs(a.Z - b.Z) <= CacheMatchZCm;

    /// <summary>端点闸门（2026-10-25）：min(50m, max(10m, 0.45×折线平面全长))。由来见 <see cref="CacheGateRatio"/>。</summary>
    static float EndpointGateCm(float lenCm)
    {
        float g = lenCm * CacheGateRatio;
        if (g < CacheMinGateCm) g = CacheMinGateCm;
        return g < CacheMatchCm ? g : CacheMatchCm;
    }

    /// <summary>内置路线匹配（2026-08-16）：起点/终点与内置路线两端命中即复用（正向/反向）。
    /// 2026-09-26 加高度闸门（见 EndpointHit）：平面命中之外还要求高差 ≤ 5m，挡掉叠层图的跨层假命中。
    /// 2026-10-25 两处改口径（用户报"整条不超过 50 米的路线会让玩家在中间转圈圈"）：
    /// ① 闸门随折线全长收缩（<see cref="EndpointGateCm"/>）：短的路线不再"50m 外也算在它头上"；
    /// ② 命中多条时按**端点贴合度**挑，长度只做平手时的次判据（老口径"取最短"结构上偏袒短路线）。
    /// 返回 false = 无匹配。</summary>
    static bool TryCacheRoute(FVector origin, FVector goal, out List<FVector> path)
    {
        path = new List<FVector>();
        CachedPath? best = null;
        bool bestReverse = false;
        double bestFit = double.MaxValue;
        double bestLen = double.MaxValue;
        foreach (var cp in _bundledPaths)
        {
            if (cp.Map != GameState.CurrentMapName) continue;
            if (cp.Points.Count < 2) continue;   // 接力点链条目（relays）不走折线匹配（2026-09-20）
            float gate = EndpointGateCm(cp.LenCm);
            bool directHit = EndpointHit(origin, cp.From, gate) && EndpointHit(goal, cp.To, gate);
            bool reverseHit = !cp.OneWay && EndpointHit(origin, cp.To, gate) && EndpointHit(goal, cp.From, gate);
            if (!directHit && !reverseHit) continue;
            // 方向只看目标（2026-10-25）：老口径是「起点距+终点距之和最小」，含**玩家位置**——
            // 玩家一走动这个和就变，短路线两端又都在闸门圈里，人走到路线中段附近方向就有翻面的可能
            // （翻一次 = 整条折线连同信标、末端闸门一起掉头，用户看到的就是"转圈"）。
            // 改成只看"目标离哪一头更近"（留 5m 迟滞，防目标正好卡在两头中间时来回翻），
            // 一次导航里方向恒定。⚠️ 闸门收到 0.45L 之后正向/反向本来就不可能同时成立
            // （两端相距 L > 2×闸门），下面两行 if 只是兜底，正常走不到。
            bool reverse = DistanceCm(goal, cp.From) + 500f < DistanceCm(goal, cp.To);
            if (reverse && !reverseHit) reverse = false;
            if (!reverse && !directHit) reverse = true;
            // 贴合度（2026-10-25）：这一方向下"起点离线头多远 + 终点离线尾多远"，越小越贴。
            // 老口径是 `if (len < bestLen)`（取最短折线）——一条 12m 的线只要挨着，就能顶掉
            // 一条 300m、端点正好对得上的正路，短路线因此特别容易被错误地认下来。
            double fit = reverse
                ? DistanceCm(origin, cp.To) + DistanceCm(goal, cp.From)
                : DistanceCm(origin, cp.From) + DistanceCm(goal, cp.To);
            double len = cp.LenCm;
            bool better = fit < bestFit - 100.0                           // 贴合度差 1m 以上：比贴合
                       || (Math.Abs(fit - bestFit) <= 100.0 && len < bestLen);   // 贴合度打平：比长短
            if (better)
            {
                bestFit = fit;
                bestLen = len;
                best = cp;
                bestReverse = reverse;
            }
        }
        if (best == null || best.Points.Count < 2) return false;
        path = new List<FVector>(best.Points);
        if (bestReverse) path.Reverse();
        return true;
    }

    /// <summary>本次重规划会不会走"内置路线续接"（只做纯数学判定、不寻路）：偏离播报据此选用词
    /// （见 FollowMain 偏离分支），判定口径与 <see cref="TryCacheRejoin"/> 完全一致。</summary>
    static bool CacheRejoinApplies(FVector origin, FVector goal)
        => TryCacheRejoin(origin, goal, out _, out _, out _, out _, probeOnly: true);

    /// <summary>
    /// 内置路线续接（2026-09-29 用户需求："内置路线优先的情况下，如果发现玩家偏离了路线，
    /// 应该导航玩家回到内置路线上才对"）。
    /// 由来（2026-09-29 13:58 峰回路→天真顶入口实测）：拖着一条 1301m/25 点的内置折线跑图，
    /// 路上打了两拨小怪（战斗期间跟随线程整轮静默，脱战后人已经站在折线外 18m 以上）→
    /// 偏离 3.5 秒确认后自动重规划 → ① 端点匹配只看"当前位置离折线起点 ≤50m"，人一偏出去就撞不上，
    /// 这条内置路线当场被丢掉 → 掉进 ② NavMesh（这一段网格本来就是断的，当初才固化了折线）→
    /// 换成 15m 一截的"逐段接力"碎步，三次截断续航后「无路径」收工，导航死掉。
    /// 现在：只要本次导航正在走内置折线、目标没换、**这条折线还没走到头**，任何一次重规划都把玩家
    /// 接回**这条折线上离他最近的一点**（投影到线段上，不取最近顶点——稀疏折线中途偏 30m 也接得上），
    /// 继续沿原折线走。接回点可能在**身后**（跟接力点链那条"回路线"同口径）；前方/身后按折线在该点的
    /// 行进方向判定。
    /// 【为什么不按"偏离多少米"当门槛】2026-09-29 下午实机第一版就是按"离线 >18m 才续接"做的，
    /// 结果用户走到折线中途（离线只有几米）时下意识按"刷新路线"（左摇杆双击）→ 续接不生效 →
    /// 又掉回端点匹配（人离起点几百米，撞不上）→ NavMesh 碎步 → 路线照样截断
    /// （16:12:14、16:15:11 两次实测）。门槛必须是"折线还没走完"，不是"偏了多少米"。
    /// 【为什么不影响折线走完后的收尾】人已经走到折线末点 15m 内就返回 false，交回正常流程
    /// （内置折线末端闸门 / 截断续航换 NavMesh 小腿）——罗刹宫、铁球路那套收尾一字不变。
    /// probeOnly（只问"会不会续接"，不寻路）：给偏离播报选用词用，避免为了选一句话白问一次 NavMesh。
    /// 返回 true = 已定好路径（path ≥2），probeOnly 时 path 为空、只看返回值。
    /// </summary>
    static bool TryCacheRejoin(FVector origin, FVector goal, out List<FVector> path,
                               out float offCm, out float rejoinDistCm, out bool behind,
                               bool probeOnly = false)
    {
        path = new List<FVector>();
        offCm = 0f; rejoinDistCm = 0f; behind = false;
        var cp = _cachePath;
        if (cp == null || cp.Count < 2 || !_cacheRouteNarrow) return false;   // 本次导航没在用内置折线
        if (DistanceCm(goal, _cacheGoal) > 100f) return false;                // 目标换了：不是"接回原路线"
        // 折线已经走到头（末点就在跟前）→ 交回正常流程（末端闸门/截断续航），别把人钉在折线上
        if (DistanceCm(origin, cp[cp.Count - 1]) < CacheRejoinDoneCm) return false;
        // 同层闸门（2026-10-24）：折线上没有跟玩家同一层的路段（人上楼/掉下层走的是别的路）→ 不续接。
        // 以前这么接会把人往楼下拽：2026-10-24 04:08 浮屠界实测，接回点落到楼下那层（层高 33m），
        // 播放「接回最近点（在身后 6 米）」，信标一路指后。现在返回 false，让 ComputeRoute 掉到
        // ② NavMesh 从当前位置重排一条（上楼那条），不再拿旧折线的下一层当路线。
        if (!ProjectNearestPoint(cp, origin, out var proj, out int segIdx, out offCm, out float zGapCm))
        {
            if (!probeOnly)
                A11yLog.Warning($"[路线跟随] 内置路线不续接：折线上没有同层（±{FloorBandCm / 100f:F0}m）路段，"
                                + $"最近那段差 {zGapCm / 100f:F1}m 高（人换了一层），改问 NavMesh");
            return false;
        }
        rejoinDistCm = DistanceCm(origin, proj);
        if (probeOnly) return true;

        // 前方/身后：折线在接回点那一段的行进方向 · 玩家→接回点，同向=接回点在前方，反向=在身后
        int s = Math.Min(Math.Max(segIdx, 0), cp.Count - 2);
        behind = (cp[s + 1].X - cp[s].X) * (proj.X - origin.X) + (cp[s + 1].Y - cp[s].Y) * (proj.Y - origin.Y) < 0f;

        // 玩家 → 接回点这一小段：先问一次 NavMesh（中间有墙/坎时能绕开），问不到就直线过去
        // （偏离通常只有二三十米，走过去就行；这里绝不因为这段问不通而放弃整条内置路线）。
        // 人本来就贴着折线（≤3m）时不问——那点距离直走就行，省一次同步寻路。
        var leg = offCm > 300f ? ComputePathOnly(origin, proj, out _) : null;
        if (leg != null && leg.Count >= 2 && DistanceCm(leg[leg.Count - 1], proj) <= 1000f)
            path.AddRange(leg);
        else
        {
            path.Add(origin);
            path.Add(proj);
        }
        // 腿的落点跟接回点还差一点（网格吸附/截断）→ 补上接回点，保证人真的走上折线
        if (DistanceCm(path[path.Count - 1], proj) > 100f) path.Add(proj);
        // 接回点之后的折线顶点原样接上（<1m 的重复点丢掉，免得折线上多一个零长段）
        for (int i = segIdx + 1; i < cp.Count; i++)
            if (DistanceCm(path[path.Count - 1], cp[i]) > 100f) path.Add(cp[i]);
        return path.Count >= 2;
    }

    /// <summary>折线上离 pos 最近的点（2026-09-29，内置路线续接用）：投影到线段，z 按同一比例
    /// 在两端之间插值。**三维选段**（2026-10-19 改，与 <see cref="ProjectPolyline"/> 同批）：
    /// 浮屠界那种螺旋上，同一平面位置上下叠着两段（差 33.6m），2D 选段会把人接回上一层去。
    /// <para><b>2026-10-24 起只认同层</b>（<see cref="FloorBandCm"/>）：只按三维最近还不够——03:52 那条
    /// 螺旋里"楼下那截"就在脚底下，比"这层往上走的那截"（一百多米外）近得多，选出来必然错层。
    /// 没有同层路段就返回 false，并给出最近那段差多少高（日志用）；调用方（<see cref="TryCacheRejoin"/>）
    /// 据此放弃续接、改问 NavMesh，别把人往楼下拽（04:08 浮屠界实测：一路播"在身后 6 米"）。</para>
    /// <para>返回 false = 折线点不足、或折线上没有同层路段（人已在另一层，<paramref name="zGapCm"/>
    /// 是最近那段差多少高）。</para></summary>
    static bool ProjectNearestPoint(List<FVector> line, FVector pos, out FVector proj, out int segIdx, out float offCm,
                                    out float zGapCm)
    {
        zGapCm = 0f;
        if (ProjectNearestPointCore(line, pos, FloorBandCm, out proj, out segIdx, out offCm)) return true;
        if (ProjectNearestPointCore(line, pos, 0f, out var anyProj, out _, out _))
            zGapCm = Math.Abs(anyProj.Z - pos.Z);
        return false;
    }

    /// <summary>投影核心：bandCm &gt; 0 时只让同层（插值后高差 ≤bandCm）的路段参与比远近；
    /// bandCm = 0 即老口径（全路段三维最近）。</summary>
    static bool ProjectNearestPointCore(List<FVector> line, FVector pos, float bandCm,
                                        out FVector proj, out int segIdx, out float offCm)
    {
        proj = default; segIdx = -1; offCm = 0f;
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
            if (bandCm > 0f && Math.Abs(fz - pos.Z) > bandCm) continue;   // 不同层：不参战
            float dx = pos.X - fx, dy = pos.Y - fy, dz = pos.Z - fz;
            float d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (d < best)
            {
                best = d;
                proj = new FVector(fx, fy, fz);
                segIdx = i;
            }
        }
        offCm = best == float.MaxValue ? 0f : best;
        return segIdx >= 0;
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
    /// 逐段接力（2026-09-19 用户要求）：直达问不到路时，沿"目标方位"从远到近试探——
    /// 二分找出"最远还能问出路径的那个点"当落脚点（落脚点本身有实打实的路径，一定走得到），
    /// 玩家走到那儿再问一次真目标，一段段接力直到问通。
    /// 第六章花果山整图只有零星几块导航网格，目标那片没烘网格/没加载时，这是唯一能往前走的办法。
    /// 返回 true = 找到落脚点（path=到落脚点的路径，hop=落脚点坐标）。
    /// 2026-09-20 两处修正（实测第 17/33 段卡死）：
    ///   ① 候选梯子砍到 6 档：每档问不通还要用"脚下高度"再问一次，12 次的预算原本会在轮到
    ///      "正好 15m"那档之前就用光——而最小那档往往才是唯一走得通的（网格要小步喂）。
    ///   ② 拒绝"退化路径"：怪物导航会把问不到的目标吸附到最近网格上，返回 1m 的假路径。
    ///      以前只要有 2 个点就当问通了，于是拿假落脚点让玩家原地打转。
    /// hopCapCm &gt; 0 = 小步模式（只朝目标方向走一小段，用于"回到路线最近点"）：
    ///   网格随玩家位置动态生成，步子太大照样问不通，小步挪一段网格就跟上了。
    /// </summary>
    static bool TryInterimGoal(FVector origin, FVector goal, out List<FVector> path, out FVector hop, float hopCapCm = 0f)
    {
        path = new List<FVector>();
        hop = goal;
        float dx = goal.X - origin.X, dy = goal.Y - origin.Y, dz = goal.Z - origin.Z;
        double dist = Math.Sqrt((double)dx * dx + (double)dy * dy);
        if (dist < InterimMinHopCm * 2.0) return false;   // 目标就在脚边：接力没意义，直接报无路径
        if (hopCapCm > 0f && dist <= hopCapCm) return false;   // 小步模式：目标比一步还近，直接问它就够了（调用方已问过）

        int budget = MaxInterimQueries;
        // 候选落脚距离：由远到近，最后一档是"正好 15m"的兜底（1.0 已经在上面问过、失败了，所以从 0.75 起步）。
        // 档数刻意压到 6：每档失败还要用"脚下高度"补问一次，档太多会把预算吃光、兜底那档永远轮不到。
        double[] cand = hopCapCm > 0f
            ? new[] { (double)hopCapCm, hopCapCm * 0.8, (double)InterimMinHopCm }
            : new[] { dist * 0.75, dist * 0.50, dist * 0.35, dist * 0.25, dist * 0.15, (double)InterimMinHopCm };
        float bestF = 0f, bestZ = 0f, failF = 1f;
        List<FVector>? bestPath = null;
        foreach (double candCm in cand)
        {
            if (budget <= 0) break;
            if (candCm < InterimMinHopCm) continue;   // 比 15m 还近：不要（会跟到达判定打架）
            float f = (float)(candCm / dist);
            if (f > 1f) f = 1f;
            if (f >= failF) continue;                 // 已经问不过去的档，不用再问
            budget--;
            var p = new FVector(origin.X + dx * f, origin.Y + dy * f, origin.Z + dz * f);
            var np = ComputePathOnly(origin, p, out _);
            if (np == null && Math.Abs(dz) > 500f && budget > 0)
            {
                // 落差大（目标在平台/崖上，落脚点悬空）：再用玩家脚下高度问一次
                budget--;
                p = new FVector(p.X, p.Y, origin.Z);
                np = ComputePathOnly(origin, p, out _);
            }
            if (np != null && np.Count >= 2 && !IsDegeneratePath(np, origin, p))
            {
                bestF = f; bestZ = p.Z; bestPath = np;
                break;
            }
            if (np != null && np.Count >= 2)
                A11yLog.Warning($"[路线跟随] 落脚点({candCm / 100f:F0}m)是退化路径（终点偏"
                                + $"{DistanceCm(np[np.Count - 1], p) / 100f:F0}m 全长{PathLenCm(np) / 100f:F0}m），当问不通");
            failF = f;
        }
        if (bestPath == null) return false;

        // 细化：在"问通了"和"已知问不通"之间再二分两次，尽量往前多走一点（有收益才问）。
        // 小步模式不做细化——步子本来就是刻意压小的，多走反而容易又踩到没网格的地方。
        for (int i = 0; i < 2 && budget > 0 && hopCapCm <= 0f; i++)
        {
            float mid = (bestF + failF) * 0.5f;
            if (dist * (mid - bestF) < InterimProgressCm) break;
            budget--;
            var p = new FVector(origin.X + dx * mid, origin.Y + dy * mid, origin.Z + dz * mid);
            var np = ComputePathOnly(origin, p, out _);
            if (np != null && np.Count >= 2 && !IsDegeneratePath(np, origin, p)) { bestF = mid; bestZ = p.Z; bestPath = np; }
            else failF = mid;
        }

        path = bestPath;
        hop = new FVector(origin.X + dx * bestF, origin.Y + dy * bestF, bestZ);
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
    /// 进度播报：每 50m 报一次"剩余N米，方位"（方位 = 当前段走向相对玩家朝向的方位词，
    /// 如"剩余100米，左前方"）。
    /// 2026-10-03：方位词按用户第二轮要求**保留**（原话「左前方xx米那个还是要留着的」）；
    /// 同一天早些时候删掉的是转向指令——原弯道播报 AnnounceTurn
    /// （"前方X米左转/右转" + 到点"左转/右转"）整段删除，见类注释。
    /// <para><b>2026-10-24 改（用户口径「这个和声呐统一吧，毕竟是自动播报的，不要让玩家再懵逼了」）</b>：
    /// 那个方位词**改取声呐指的方向**（<see cref="TryGetBeaconHeading"/>），与耳朵里的"叮"对齐；
    /// 声呐没信号（被页面挡住、刚换图重锚定、路线挂起）才退回"当前段走向"的老口径。
    /// 剩余米数照旧是**沿路线的总里程**（这一档的用处就是"离终点还有多远"），措辞不变。</para>
    /// </summary>
    static void AnnounceProgress(float remaining, double yaw, int near, FVector pos)
    {
        int bucket = (int)(remaining / (ProgressStepM * 100f)) * ProgressStepM;
        if (bucket < _lastProgressM - ProgressStepM + 1 && bucket > 0)
        {
            _lastProgressM = bucket;
            bool sonar = TryGetBeaconHeading(pos, yaw, out double baz, out _, out _);
            string word = sonar ? EnvironmentScanner.AzimuthToWord(baz) : SegWord(near, yaw);
            A11yTolk.Speak($"剩余{bucket}米，{word}", true);
            A11yLog.Info($"[路线跟随] 进度: 剩余{bucket}m，{word}"
                         + $"{(sonar ? $"（方位取声呐 相对={baz:F0}°）" : "（方位取路线当前段）")}");
        }
    }

    /// <summary>当前段方向词（相对玩家朝向）。rel 归一化到 0..360（AzimuthToWord 期望顺时针 0..360）。
    /// 2026-10-03：一度随"去掉导航方向词"一起删除，当天按用户要求恢复——**方位词留着，转向指令去掉**。</summary>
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

    /// <summary>路径上离玩家最近的点索引（**三维**距离，2026-09-26 由二维改）。
    /// 起因：盘丝洞那类"上下叠着好几层、平面投影重合"的地图，二维口径会把"人在上层"判成
    /// "已到路线下层末段"——2026-09-25 折线版就是这么卡的（人站第一跳落点，二维离最下面
    /// 那条路只差 0.12 米，却差 72 米高，模组以为快到了，接着"截断续航"改 NavMesh 乱指）。
    /// 改成三维后：同一平面位置的两层能被高度分开（实测同一条 33 点路线，二维口径最坏会把
    /// 进度多算 99 米，三维口径最坏 16 米，且那 16 米只是顶点离散化的正常误差）。
    /// 注意 _cumCm 仍是二维累计（"剩余N米"报的是平面距离），改的只是"我在路线哪个点"。
    /// <para><b>2026-10-24 再加一层同层筛</b>：三维最近也还是"最近"，浮屠界那种"楼下那截就在脚底下、
    /// 你这层往上走的那截在一百多米外"的叠层图上，最近点依然会落到下一层。所以先在
    /// <see cref="FloorBandCm"/> 同层带里找；**找不到同层点**（人换了一层、或正走在楼层之间）才退回
    /// 全路径最近——那种时候 <see cref="FollowStep"/> 的换层闸门会当场重算路线，这里只是过渡一拍。</para></summary>
    static int NearestIndex(FVector pos)
    {
        int same = NearestIndexInBand(pos, FloorBandCm);
        return same >= 0 ? same : NearestIndexAny(pos);
    }

    /// <summary>只在同层（±bandCm）的路径点里找三维最近；一个都没有返回 -1（2026-10-24）。</summary>
    static int NearestIndexInBand(FVector pos, float bandCm)
    {
        int best = -1;
        double bestD = double.MaxValue;
        for (int i = 0; i < _path.Count; i++)
        {
            if (Math.Abs(_path[i].Z - pos.Z) > bandCm) continue;
            double dx = _path[i].X - pos.X, dy = _path[i].Y - pos.Y, dz = _path[i].Z - pos.Z;
            double d = dx * dx + dy * dy + dz * dz;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>不筛高度的全路径三维最近（换层/过渡状态下的兜底口径，即 2026-10-24 之前的行为）。</summary>
    static int NearestIndexAny(FVector pos)
    {
        int best = 0;
        double bestD = double.MaxValue;
        for (int i = 0; i < _path.Count; i++)
        {
            double dx = _path[i].X - pos.X, dy = _path[i].Y - pos.Y, dz = _path[i].Z - pos.Z;
            double d = dx * dx + dy * dy + dz * dz;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    static float DistanceCm(FVector a, FVector b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
        return (float)Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>读玩家当前位置到"当前目标"（接力模式=真目标）的 2D 距离（游戏线程取值；取不到返回 -1）。
    /// CG 结束判断"剧情是否把玩家挪走"用（2026-09-19）。</summary>
    static float GetDistToTargetCm()
    {
        FVector pos = default;
        bool ok = false;
        FThreading.RunOnGameThread(() =>
        {
            var p = WkUtils.GetControlledPawn();
            if (p != null && !p.IsDestroyed) { pos = p.GetActorLocation(); ok = true; }
        });
        if (!ok) return -1f;
        var goal = _interimMode
            ? new FVector(_finalX, _finalY, _finalZ)
            : new FVector(_goalX, _goalY, _goalZ);
        return DistanceCm(pos, goal);
    }

    /// <summary>
    /// 沿路投影（2026-09-08 重写偏离判定）：玩家位置向折线作垂直投影，输出 沿路进度 progressCm
    /// （落点距路径首端的累计距离）与 偏离量 offCm。
    /// 稀疏内置路线（寺门↔入口这类几百米长直段没有中间点）下，走路段中点时"距最近顶点"就
    /// 会超过 18m——旧判定把正常走路误判成偏离，每 3.5 秒重规划一次，判定必须用投影。
    /// <para><b>2026-10-19 改三维</b>（原来只有 2D）：浮屠界「下层→上层」那条 1168m 螺旋里，同一平面位置
    /// 上下叠着两段（相差 33.6m），2D 投影会挑中另一层的那一段——实测 09:15:23 起开始走、才 35 秒就报
    /// <c>「到点播报（第 87/121 点，沿线 843m）」</c>，而同一时刻 <c>「进度: 剩余1100m」</c>（NearestIndex 是
    /// 三维的，只走了 68m）。两个口径打架，播出来的方位是"另一层那段路"的方位 → 玩家照着走就是撞墙。
    /// 三维之后同一平面位置的上下两层靠 Z 分开（同 <see cref="NearestIndex"/> 2026-09-26 那次改动）。</para>
    /// </summary>
    static void ProjectPolyline(List<FVector> path, FVector pos, out float progressCm, out float offCm)
    {
        ProjectPolylineCore(path, pos, 0f, out progressCm, out offCm, out _);
    }

    /// <summary>同层版沿路投影（2026-10-24）：先只让同层（±<see cref="FloorBandCm"/>）的路段参与比远近；
    /// 一段同层都没有时退回全路径最近（保持老口径的偏离判定不会失灵），并置
    /// <paramref name="noSameFloor"/> = 人换了一层、<paramref name="zGapCm"/> = 最近那段差多少高。
    /// 调用方（<see cref="FollowStep"/>）拿它触发"当场重算"，不再等偏离 3.5 秒。
    /// <para>为什么进度也要按同层算：<c>projWalked</c> 是"到点播报/进度播报"的里程口径，挑到楼下那截
    /// 会凭空跨过几十上百个点（2026-10-19 实测两个口径打架：一个报 843m、一个报 68m）。</para></summary>
    static void ProjectPolyline(List<FVector> path, FVector pos, out float progressCm, out float offCm,
                                out bool noSameFloor, out float zGapCm)
    {
        noSameFloor = !ProjectPolylineCore(path, pos, FloorBandCm, out progressCm, out offCm, out zGapCm);
        if (noSameFloor) ProjectPolylineCore(path, pos, 0f, out progressCm, out offCm, out zGapCm);
    }

    /// <summary>沿路投影核心：bandCm &gt; 0 时只让同层（插值后高差 ≤bandCm）的路段参与；
    /// 返回 false = 没有任何路段可用（band 下没找到，调用方自己决定要不要退回全路径）。
    /// <paramref name="zGapCm"/> = 选中那段投影点跟玩家差多少高（band 命中时 ≤bandCm，退回全路径时
    /// 就是"另一层差多高"）。</summary>
    static bool ProjectPolylineCore(List<FVector> path, FVector pos, float bandCm,
                                    out float progressCm, out float offCm, out float zGapCm)
    {
        progressCm = 0f;
        offCm = 0f;
        zGapCm = 0f;
        if (path == null || path.Count < 2) return false;
        float bestOff = float.MaxValue;
        float bestZGap = 0f;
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
            float fz = path[i].Z + (path[i + 1].Z - path[i].Z) * t;
            if (bandCm > 0f && Math.Abs(fz - pos.Z) > bandCm)
            {
                segStart += segLen;
                continue;   // 不同层：不参战（里程照常累加，别把后面的段位错位）
            }
            float dx = pos.X - fx, dy = pos.Y - fy, dz = pos.Z - fz;
            float d = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (d < bestOff)
            {
                bestOff = d;
                bestZGap = Math.Abs(dz);
                progressCm = segStart + segLen * t;
            }
            segStart += segLen;
        }
        if (bestOff == float.MaxValue) { progressCm = 0f; offCm = 0f; return false; }
        offCm = bestOff;
        zGapCm = bestZGap;
        return true;
    }
}
