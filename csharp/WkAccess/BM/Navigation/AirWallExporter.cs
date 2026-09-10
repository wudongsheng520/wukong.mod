using System.Diagnostics;
using System.Text;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 空气墙 / 障碍体导出（2026-09-10，Phase 0 —— 临时诊断，验证完可删或加开关）。
///
/// 背景（pak 实证，非猜测）：空气墙的本体是游戏自家引擎扩展插件里的蓝图 actor
///   b1/Plugins/GSEngineExtent/Content/Temporary/GSE_OneWay_AirWall
/// 结构 = SceneRoot + BoxComponent（AreaClass=/Script/NavigationSystem.NavArea_Obstacle）
///        + ArrowComponent（单向朝向）。
/// 所以拿空气墙数据**不需要解包**、不需要碰 Nanite 渲染网格：运行时按类名枚举 actor，
/// 读 BoxComponent 的中心/尺寸/朝向就能拿到精确的"墙盒子"。
/// （N 网那个 Remove Invisible Walls 也是运行时 UE4SS Lua 直接操作这些 actor 的碰撞，
///   同样没有解包 —— 我们只是把"关掉它们"换成"记录它们"。）
///
/// 产出（mod 目录，追加、跨会话累积）：
///   airwalls.jsonl        每道墙一行：类名/位置/旋转/朝向/盒子中心尺寸/碰撞配置
///   airwall-census.jsonl  每关一行：全场 actor 类名分布（防"类名猜错漏抓"——若墙的真名
///                         不在命中表里，普查表里一定看得见，改过滤词再跑一轮即可）
///
/// 收集方式：每 4 秒扫一轮（流送会不断把新子层加载进来），按 (关卡,类名,坐标取整) 去重，
/// 所以同一个 actor 只读一次组件、只写一行。想收集全，就在这一章里多传送落地几次。
/// </summary>
public static class AirWallExporter
{
    /// <summary>轮询节流（秒）。流送加载靠它反复扫来补全，别调太大。</summary>
    const double IntervalSec = 4.0;

    /// <summary>单轮最多新写多少条（防大关卡第一轮瞬间刷爆文件）。</summary>
    const int MaxNewPerRound = 400;

    /// <summary>普查日志打印前 N 类。</summary>
    const int CensusTopLog = 25;

    const int CensusWriteMs = 20000;    // 普查表落盘节流
    const int CensusLogMs = 120000;     // 普查日志节流
    const int NearbyLogMs = 20000;      // "最近障碍体"日志节流

    /// <summary>类名命中词（小写子串匹配）。前面是"墙"类，后面是"体积/触发"类兜底。</summary>
    static readonly string[] ObstacleKeys =
    {
        "airwall", "air_wall", "wall", "boundary", "blocking", "blockvolume",
        "obstacle", "invisible", "trigger", "volume",
    };

    /// <summary>已导出的 actor 键（跨会话不去重——每次热重载重来一遍无害，文件append会重复，
    /// 后面离线处理时按坐标去重即可；这样也避免读旧文件的开销）。</summary>
    static readonly HashSet<string> _seen = new();

    /// <summary>关卡名 → (类名 → 数量) 普查表。</summary>
    static readonly Dictionary<string, Dictionary<string, int>> _censusByMap = new();

    static DateTime _lastRun = DateTime.MinValue;
    static long _lastCensusWriteMs;
    static long _lastCensusLogMs;
    static long _lastNearLogMs;
    static string _censusMap = "";
    static int _wallCount;

    static string ModDir => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
    static string WallPath => Path.Combine(ModDir, "airwalls.jsonl");
    static string CensusPath => Path.Combine(ModDir, "airwall-census.jsonl");

    // ── 生命周期 ──

    /// <summary>每轮 tick 调用（游戏线程，SceneMonitor.OnTick → Poll）。</summary>
    public static void Poll()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastRun).TotalSeconds < IntervalSec) return;
        _lastRun = now;
        try { Scan(); }
        catch (Exception ex) { A11yLog.Warning($"[AirWall] 导出异常: {ex.Message}"); }
    }

    /// <summary>mod 卸载/热重载：清状态（下次进来重新扫）。</summary>
    public static void Stop()
    {
        _seen.Clear();
        _censusByMap.Clear();
        _censusMap = "";
        _wallCount = 0;
        _lastRun = DateTime.MinValue;
        _lastCensusWriteMs = 0;
        _lastCensusLogMs = 0;
        _lastNearLogMs = 0;
    }

    // ── 主扫描 ──

    static void Scan()
    {
        var world = WkUtils.GetWorld();
        if (world == null) return;

        string map = "";
        try { map = world.GetName() ?? ""; } catch { }
        if (string.IsNullOrEmpty(map)) return;
        if (map.IndexOf("Transient", StringComparison.OrdinalIgnoreCase) >= 0) return;   // 过渡世界不扫

        var sw = Stopwatch.StartNew();
        List<AActor>? actors = null;
        try { actors = world.GetAllActorsOfClassList<AActor>(); } catch { }
        if (actors == null) return;

        if (_censusMap != map)
        {
            _censusMap = map;
            _wallCount = 0;
            _lastCensusWriteMs = 0;    // 换关立刻落盘 + 立刻打普查日志
            _lastCensusLogMs = 0;
            _lastNearLogMs = 0;
            A11yLog.Info($"[AirWall] 进入关卡 {map}：开始空气墙普查（全量枚举 {actors.Count} 个 actor，用时 {sw.ElapsedMilliseconds}ms）");
        }

        if (!_censusByMap.TryGetValue(map, out var census))
        {
            census = new Dictionary<string, int>();
            _censusByMap[map] = census;
        }

        var batch = new StringBuilder();
        int newWalls = 0;
        int withBounds = 0;
        int scanned = 0;
        var obs = new List<(string Cls, double X, double Y, double Z)>();

        // 普查表是"本关当前快照"：每轮重建，绝不能跨轮累加（否则数字越滚越大）
        census.Clear();

        foreach (var actor in actors)
        {
            if (actor == null || actor.IsDestroyed) continue;
            string cls = "";
            try { cls = actor.GetClass()?.GetName() ?? ""; } catch { }
            if (cls.Length == 0) continue;

            scanned++;
            census[cls] = census.TryGetValue(cls, out var n) ? n + 1 : 1;

            if (!IsObstacleClass(cls)) continue;
            bool isBlock = IsBlockClass(cls);   // 真挡路（Blocking 类）才进"最近障碍体"日志

            FVector p;
            try { p = actor.GetActorLocation(); } catch { continue; }

            string nm0 = "";
            try { nm0 = actor.GetName() ?? ""; } catch { }
            // 去重键用 (类名, actor名) —— 实测过用坐标做键会漏：跟屁虫式的体积
            // （PostProcessVolume 挂在玩家身上）每轮坐标都变 → 每 4 秒无限写新行。
            // 关卡内 actor 名唯一（UE 保证 _1/_2 后缀），名字为空才退回坐标。
            string key = nm0.Length > 0
                ? map + "|" + cls + "|" + nm0
                : map + "|" + cls + "|" + R(p.X) + "," + R(p.Y) + "," + R(p.Z);
            if (!_seen.Add(key)) continue;

            if (isBlock) obs.Add((cls, p.X, p.Y, p.Z));   // 只有真挡路的类进"最近障碍体"
            if (newWalls >= MaxNewPerRound) continue;     // 本轮配额满，下一轮继续

            var rec = BuildRecord(map, cls, actor, p, out bool hasBounds);
            if (rec == null) continue;
            batch.AppendLine(rec);
            newWalls++;
            if (hasBounds) withBounds++;
        }

        if (newWalls > 0)
        {
            try
            {
                File.AppendAllText(WallPath, batch.ToString(), Encoding.UTF8);
                _wallCount += newWalls;
                A11yLog.Info($"[AirWall] 空气墙导出：新增 {newWalls} 条（带界盒 {withBounds} 条；本关累计 {_wallCount} 条）");
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[AirWall] 写 airwalls.jsonl 失败: {ex.Message}");
            }
        }

        WriteCensusIfDue();
        LogCensusIfDue(map, census, scanned);
        LogNearbyIfDue(obs);
    }

    /// <summary>
    /// 节流打印"玩家身边最近的 3 个障碍体"（2026-09-10 加的诊断）：
    /// 撞墙/路线截断时，日志里就有"你正对着哪堵墙、多远、什么类"——
    /// 否则只知道卡住了，不知道是哪一堵。
    /// </summary>
    static void LogNearbyIfDue(List<(string Cls, double X, double Y, double Z)> obs)
    {
        long now = Environment.TickCount;
        if (_lastNearLogMs != 0 && now - _lastNearLogMs < NearbyLogMs) return;
        _lastNearLogMs = now;
        if (obs.Count == 0) return;
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed) return;
            var pp = pawn.GetActorLocation();
            var top = obs
                .Select(o => new
                {
                    o.Cls, o.X, o.Y, o.Z,
                    D = Math.Sqrt((o.X - pp.X) * (o.X - pp.X) + (o.Y - pp.Y) * (o.Y - pp.Y) + (o.Z - pp.Z) * (o.Z - pp.Z)) / 100.0,
                })
                .OrderBy(o => o.D)
                .Take(3);
            A11yLog.Info($"[AirWall] 玩家 ({R(pp.X)},{R(pp.Y)},{R(pp.Z)}) 最近障碍体: " +
                string.Join(" | ", top.Select(o => $"{o.Cls} 距{(int)Math.Round(o.D)}m @({R(o.X)},{R(o.Y)},{R(o.Z)})")));
        }
        catch { }
    }

    // ── 单条记录 ──

    static string? BuildRecord(string map, string cls, AActor actor, FVector p, out bool hasBounds)
    {
        hasBounds = false;
        try
        {
            var rot = actor.GetActorRotation();
            var fwd = actor.GetActorForwardVector();

            var sb = new StringBuilder(384);
            sb.Append("{\"v\":2,\"map\":\"").Append(Esc(map)).Append("\",\"cls\":\"").Append(Esc(cls)).Append('"');

            string nm = "";
            try { nm = actor.GetName() ?? ""; } catch { }
            sb.Append(",\"name\":\"").Append(Esc(nm)).Append('"');

            sb.Append(",\"x\":").Append(R(p.X))
              .Append(",\"y\":").Append(R(p.Y))
              .Append(",\"z\":").Append(R(p.Z));
            sb.Append(",\"yaw\":").Append(R(rot.Yaw))
              .Append(",\"pitch\":").Append(R(rot.Pitch))
              .Append(",\"roll\":").Append(R(rot.Roll));
            sb.Append(",\"fx\":").Append(R(fwd.X))
              .Append(",\"fy\":").Append(R(fwd.Y))
              .Append(",\"fz\":").Append(R(fwd.Z));

            bool collisionOn = true;
            try { collisionOn = actor.GetActorEnableCollision(); } catch { }
            sb.Append(",\"en\":").Append(collisionOn ? 1 : 0);

            // ① 世界轴对齐包围盒（GetActorBounds）——brush 类体积（BlockingVolume 是 AVolume→ABrush，
            //    只有 UBrushComponent 没有 UBoxComponent，实测 1334 条一个盒子都读不到）靠它拿尺寸。
            //    bOnlyCollidingComponents=true：只算有碰撞的部分，正好是"墙"的实体范围。
            try
            {
                actor.GetActorBounds(true, out var org, out var ext2, false);
                sb.Append(",\"aox\":").Append(R(org.X))
                  .Append(",\"aoy\":").Append(R(org.Y))
                  .Append(",\"aoz\":").Append(R(org.Z));
                sb.Append(",\"aex\":").Append(R(ext2.X))
                  .Append(",\"aey\":").Append(R(ext2.Y))
                  .Append(",\"aez\":").Append(R(ext2.Z));
                hasBounds = true;
            }
            catch { }

            // ② 盒子组件（BGW* 这类蓝图体积）：局部盒尺寸 + 世界中心 = 精确 OBB（含旋转）
            UBoxComponent? box = null;
            try { box = actor.GetComponentByClass<UBoxComponent>(); } catch { }
            if (box != null)
            {
                try
                {
                    var ext = box.GetScaledBoxExtent();
                    var bl = box.GetWorldLocation();
                    sb.Append(",\"bx\":").Append(R(ext.X))
                      .Append(",\"by\":").Append(R(ext.Y))
                      .Append(",\"bz\":").Append(R(ext.Z));
                    sb.Append(",\"bwx\":").Append(R(bl.X))
                      .Append(",\"bwy\":").Append(R(bl.Y))
                      .Append(",\"bwz\":").Append(R(bl.Z));
                    hasBounds = true;
                }
                catch { }

                string prof = "";
                try { prof = box.GetCollisionProfileName().ToString() ?? ""; } catch { }
                sb.Append(",\"prof\":\"").Append(Esc(prof)).Append('"');

                bool queryCol = true;
                try { queryCol = box.IsQueryCollisionEnabled(); } catch { }
                sb.Append(",\"qcol\":").Append(queryCol ? 1 : 0);
            }

            // 箭头：单向墙的朝向（OneWay 墙靠它判断哪边能过）
            UArrowComponent? arrow = null;
            try { arrow = actor.GetComponentByClass<UArrowComponent>(); } catch { }
            if (arrow != null)
            {
                try
                {
                    var af = arrow.GetForwardVector();
                    sb.Append(",\"ax\":").Append(R(af.X))
                      .Append(",\"ay\":").Append(R(af.Y))
                      .Append(",\"az\":").Append(R(af.Z));
                }
                catch { }
            }

            sb.Append('}');
            return sb.ToString();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AirWall] 记录失败 {cls}: {ex.Message}");
            return null;
        }
    }

    // ── 普查表 ──

    static void WriteCensusIfDue()
    {
        long now = Environment.TickCount;
        if (_lastCensusWriteMs != 0 && now - _lastCensusWriteMs < CensusWriteMs) return;
        _lastCensusWriteMs = now;
        try
        {
            var sb = new StringBuilder();
            foreach (var kvMap in _censusByMap)
                foreach (var kv in kvMap.Value.OrderByDescending(x => x.Value))
                    sb.Append("{\"map\":\"").Append(Esc(kvMap.Key))
                      .Append("\",\"cls\":\"").Append(Esc(kv.Key))
                      .Append("\",\"n\":").Append(kv.Value).AppendLine("}");
            File.WriteAllText(CensusPath, sb.ToString(), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AirWall] 写 airwall-census.jsonl 失败: {ex.Message}");
        }
    }

    static void LogCensusIfDue(string map, Dictionary<string, int> census, int scanned)
    {
        long now = Environment.TickCount;
        if (_lastCensusLogMs != 0 && now - _lastCensusLogMs < CensusLogMs) return;
        _lastCensusLogMs = now;
        try
        {
            var top = census.OrderByDescending(kv => kv.Value).Take(CensusTopLog)
                            .Select(kv => kv.Key + "=" + kv.Value);
            A11yLog.Info($"[AirWall] {map} 类名普查：{scanned} 个 actor / {census.Count} 类；Top{CensusTopLog}: {string.Join(" | ", top)}");

            var hit = census.Where(kv => IsObstacleClass(kv.Key)).OrderByDescending(kv => kv.Value).Take(15)
                            .Select(kv => kv.Key + "=" + kv.Value);
            A11yLog.Info($"[AirWall] {map} 障碍类命中({hit.Count()} 类): {string.Join(" | ", hit)}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AirWall] 普查日志异常: {ex.Message}");
        }
    }

    // ── 小工具 ──

    static bool IsObstacleClass(string cls)
    {
        var l = cls.ToLowerInvariant();
        foreach (var k in ObstacleKeys)
            if (l.Contains(k)) return true;
        return false;
    }

    /// <summary>真挡路的类（决定"最近障碍体"日志算谁）：只有 Blocking 系体积会挡人，
    /// PostProcess/Audio/CVar/Cloud 这些体积不挡路，混进去只会刷屏（实测 PostProcessVolume
    /// 挂在玩家身上跟着跑，永远 0 米最近）。</summary>
    static bool IsBlockClass(string cls)
    {
        var l = cls.ToLowerInvariant();
        return l.Contains("blocking") || l.Contains("blockvolume") || l.Contains("obstacle");
    }

    static long R(double v) => (long)Math.Round(v);

    static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
