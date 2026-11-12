using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 剧情路线表（story.json，2026-08-09 网络攻略核稿）：
/// 按章节存储"剧情顺序路点表"（土地庙/Boss，标可选/隐藏），提供当前章节判定与站点解析。
/// 站点只记名字不记坐标——运行时优先匹配游戏实时 actor（土地庙名来自游戏 DB，
/// 与行旅图 UI 同源）；Boss 匹配最近的 BossBar/EliteBar 血条怪；两者都失败才回退
/// areas.json 静态坐标（社区数据可能错位，回退时播报"坐标可能不准"并记日志校对）。
/// </summary>
public static class StoryData
{
    public class StoryStation
    {
        public string Name = "";
        public string Kind = "shrine";   // shrine | boss
        public bool Optional;            // 可打可不打：不卡进度
        public bool Hidden;              // 隐藏站：锁定播报带说明
        public bool Final;               // 章节最终站
        public string Note = "";
        public int UnitId = 0;   // 任务NPC的 InteractiveUnitID（别名NPC用：黄袍员外=朱子真 2008）
        public string NavBackup = "";   // 备用导航点名：主坐标在隐藏地图内不可达时改导到入口（如藏龙洞→沙瀑入口）
        public float ArriveRadius = 0;  // 到达判定半径（米，0=用默认值 = RouteFollower.ArriveCm，2026-10-04 起 3 米）：
                                        // 站点坐标落在**过场触发盒正中**时，默认的"平面半径就算到"会把人留在
                                        // 盒子外面（2026-09-29 铁球路实测：当时默认 8 米，到达时离盒心平面 7.95m，
                                        // 而盒子沿路人走的那条轴半长只有 3.93m → 停在盒子前脸外 1.7m，
                                        // 听见"已到达"却触发不了剧情）。这一项让该站必须真的走进半径内才算到
                                        // （铁球路写 3 ⇒ 必然已在盒内；现在默认也是 3，这一项留着当显式记录）。
        public List<string> AlsoAt = new();   // 该站点在 areas.json 里的其它名字（同一移动NPC的多处落脚点）：
                                              // 活体扫不到时在"站点名 + alsoAt"这些候选里取**离玩家最近**的一处。
                                              // 2026-09-23 新增（朱子真/黄袍员外：枕石坪给醒酒石 → 卧虎寺院内给碧藕）
        public float LiveRadius = 0;    // 邻近活体兜底半径（米，0=关闭）：名字对不上、又不是血条 Boss 的"特殊活体"
                                        // （2026-09-19 第六章凤翅将军：会跑的骑乘怪）用"离静态坐标近 + 有交互数据"认它
        public float TeleportOffsetCm = 200f;   // 传送落点偏移（厘米），默认 200＝2 米（全项目口径，2026-10-20 定）。
                                        // 只在"目标没有交互锚点"时生效（见 TeleportHelper.StartTeleport）；
                                        // 写 0 ＝ 精确钉在站点坐标上。**只给「石子」写 0**（2026-11-12）：
                                        // 那场战斗的台子只有两三米宽，默认 2 米偏移沿"目标→玩家来向"一退就落到崖外
                                        // （实测两次：落点 (-24264,70338) 那儿没地板，1 秒后掉到 1980，再坠 43.7 米）。
                                        // 别的站都不写，继续用 2 米——落点要跟目标留出距离，防贴进模型。
        public FVector? StandPos;        // 「站立点」（story.json 写 standX/standY/standZ）：活体 Boss 的坐标是
                                        // **它自己身体的中心**，常常悬在空中或嵌在崖里（2026-11-12 石子：
                                        // 本体 (-24497,70060,2319)，传过去直接掉崖）。站点写了站立点时，只要
                                        // 活体在 StandRadiusM 米内，就把目标换成这个站立点——站点仍然"跟活体"
                                        // （人跑了就退回活体坐标），但落到地上的那个点是能站的。
        public float StandRadiusM = 12f;   // 站立点的生效半径（米）：活体离站立点超过它就当"他挪窝了"，退回活体坐标
        public FVector? Pos;     // 站点自带实测坐标（story.json 直接写 x/y/z，取自实机传送日志）——固定不动的门/洞口最可靠
    }

    public class StoryLine
    {
        public string Name = "";              // 线路名：主线 / 支线1·xxx
        public List<StoryStation> Route = new();
    }

    public class StoryChapter
    {
        public int ChapterId;
        public string Name = "";
        public List<StoryStation> Route = new();   // 旧版扁平路线（无 lines 时当主线）
        public List<StoryLine> Lines = new();       // 新版多线路（有 lines 时用）
    }

    /// <summary>站点解析结果：实时目标（actor 优先）或静态坐标兜底。</summary>
    public class StationResolve
    {
        public FVector Pos;
        public AActor? Actor;            // 实时目标（土地庙/存活 Boss）；null=静态坐标
        public bool CoordsFallback;      // 用了 areas.json 静态坐标（可能错位）
        /// <summary>备用坐标（另一来源）：主坐标寻路失败时重试用（2026-08-14）。
        /// 场景：Boss 实测坐标在活动区（水面/崖下）NavMesh 不可达，areas.json 岸边坐标反而可走。</summary>
        public FVector? BackupPos;
    }

    static List<StoryChapter> _chapters = new();
    static bool _loaded;

    /// <summary>
    /// 坐标学习（持久化 story-coords.json）：解析到实时 actor（活的 Boss / 土地庙）时记录其真实位置，
    /// 之后兜底优先用它——areas.json 是过时社区数据（实测偏差可达 30-40 米），"见过"的位置永远更准。
    /// key = 归一化站名。Boss 是活动单位，记录的是其活动区中心，靠近后导航用实时位置。
    /// </summary>
    static readonly Dictionary<string, FVector> _knownPos = new();

    /// <summary>「同名多战场」告警每站只打一次（解析在菜单里会被反复调用，不去重就把日志刷满）。</summary>
    static readonly HashSet<string> _warnedAmbiguous = new();

    static string CoordsPath => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "story-coords.json");

    public static void TryLoad()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            AreasData.TryLoad();
            LoadKnownCoords();
            var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
            var path = Path.Combine(modDir, "story.json");
            if (!File.Exists(path))
            {
                A11yLog.Warning($"[StoryData] story.json 不存在 ({path})");
                return;
            }
            var text = File.ReadAllText(path, System.Text.Encoding.UTF8);
            _chapters = ParseStory(text);
            A11yLog.Warning($"[StoryData] 剧情表加载成功: {_chapters.Count} 章, 共{_chapters.Sum(c => c.Route.Count)}站");
            foreach (var c in _chapters)
                A11yLog.Info($"[StoryData]   第{c.ChapterId}章 {c.Name}: {c.Route.Count}站");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[StoryData] 加载失败: {ex.Message}");
        }
    }

    public static StoryChapter? GetChapter(int chapterId)
    {
        TryLoad();
        foreach (var c in _chapters)
            if (c.ChapterId == chapterId) return c;
        return null;
    }

    /// <summary>当前章节的线路列表：有 lines 用 lines，否则把旧 Route 包成一条"主线"（2026-08-31 两级菜单）。</summary>
    public static List<StoryLine> GetLines(StoryChapter ch)
    {
        if (ch.Lines != null && ch.Lines.Count > 0) return ch.Lines;
        var fallback = new List<StoryLine>();
        if (ch.Route != null && ch.Route.Count > 0)
            fallback.Add(new StoryLine { Name = "主线", Route = ch.Route });
        return fallback;
    }

    /// <summary>坐标是否有效（2026-09-19）：世界原点附近 = 没出生的占位单位 / 取位置失败。
    /// 记进去会把站点导航到 (0,0,0)（story-coords.json 里就躺着一条"王灵官":0,0,0）。</summary>
    static bool IsValidPos(FVector p)
        => System.Math.Abs(p.X) + System.Math.Abs(p.Y) + System.Math.Abs(p.Z) > 100f;

    /// <summary>记录实测坐标到内存（位置变化 &gt;3m 才记）。
    /// 2026-09-30 起不再落盘 story-coords.json（该文件 101 条已被 game-coords.json 的 294 条
    /// 完全覆盖：名字 101/101 重叠、其中 92 条误差在 1m 内，RebirthPointLibrary.SeedFromStoryCoords()
    /// 还专门做过一次性搬家）；2026-10-11 把那次"只断写、留着写入口当后手"的 ~50 行死代码
    /// （PersistKnownCoords 开关 + SaveKnownCoords + 落盘防抖）一并删了——它们永远不会执行，
    /// 读取侧（见 <see cref="LoadKnownCoords"/>）与文件本身原样保留。</summary>
    static void RecordKnownPos(string key, FVector pos)
    {
        if (!IsValidPos(pos)) return;   // 原点坐标不学（2026-09-19 王灵官脏数据根治）
        bool changed = !_knownPos.TryGetValue(key, out var old) ||
                       System.Math.Abs(old.X - pos.X) + System.Math.Abs(old.Y - pos.Y) > 300;
        if (!changed) return;
        _knownPos[key] = pos;           // 只学在内存里（本次会话导航用），不落盘
    }

    /// <summary>启动时加载 story-coords.json（一份静态兜底坐标源）。
    /// 写侧已于 2026-09-30 停掉、2026-10-11 把写入口整段删掉（见 <see cref="RecordKnownPos"/>），
    /// 但文件里可能有还没搬进 game-coords.json 的坐标，导航兜底链仍需要它——所以读取保留。
    /// 真要退役第二步（确认无遗漏后连文件一起删），把这一调用和 <see cref="CoordsPath"/> 一并去掉即可。</summary>
    static void LoadKnownCoords()
    {
        try
        {
            if (!File.Exists(CoordsPath)) return;
            var text = File.ReadAllText(CoordsPath, System.Text.Encoding.UTF8);
            var p = new AreasData.JsonParser(text);
            var arr = p.ParseArray();
            int n = 0;
            foreach (var obj in arr)
            {
                if (obj is not Dictionary<string, object> od) continue;
                string name = ""; double x = 0, y = 0, z = 0;
                foreach (var kv in od)
                {
                    switch (kv.Key)
                    {
                        case "name": name = kv.Value as string ?? ""; break;
                        case "x": x = Num(kv.Value); break;
                        case "y": y = Num(kv.Value); break;
                        case "z": z = Num(kv.Value); break;
                    }
                }
                if (name == "") continue;
                _knownPos[AreasData.NormalizeName(name)] = new FVector((float)x, (float)y, (float)z);
                n++;
            }
            if (n > 0) A11yLog.Info($"[StoryData] 校准坐标加载: {n} 个站点");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[StoryData] 校准坐标加载失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 当前剧情章节（需游戏线程）。四层，按证据强度从强到弱：
    /// ① 地图名（关卡文件名）→ 章节：内置关卡代号表 + areas.json code 前缀（最可靠）；
    /// ② 关卡编号 GameState.CurrentLevelId → 章节（与传送同图判定同源；主图编号就是 areas.json 的 map 值）；
    /// ③ 章节旅行事件的原始值 GameState.CurrentChapter → 章节：**实锤它是图编号制式**
    ///    （日志 `📖 NextChapterTravelBegin: Chapter=40 / 50`，与 areas.json 的 map 值同尺度），
    ///    所以先按图编号解释。走隐藏子图（浮屠塔是从通用门进去的，不触发章节旅行）时它仍停在
    ///    "你最后旅行到的主图"，正好是本关的章节——比坐标兜底靠谱得多；
    /// ④ 玩家位置 → 区域 → map → 章节（最后兜底：areas.json 各 range 大面积重叠，最不可靠）。
    ///
    /// 2026-09-20 浮屠塔实机修复：站在浮屠塔里长按上键，菜单报"第4章 盘丝岭"（实际第 3 章）。
    /// 链路：关卡名 FTT02 不在 areas.json（无 FTT 条目）→ ①落空；旧代码紧接着就掉进④坐标判定，
    /// 实机位 (54971,88960,-16492) 同时落在 4 个 range 框里，而"黄花观"(map 40) 的框中心
    /// (561m) 比"小西天-6"(592m) 更近 → 判成第 4 章（模拟复算一致）。
    /// 修法：①补关卡代号表（不再依赖 areas.json 完整性，碧水洞同类问题一并免疫）；
    /// ②③提到坐标之前（旧代码把③写死成"1~6 才认"，而事件值是 10/20/30/40/50/70/98，一直是死分支）。
    /// </summary>
    public static int GetCurrentChapter()
    {
        string mapName = GameState.CurrentMapName;
        int mapChapter = AreasData.ChapterFromMapName(mapName);
        if (mapChapter > 0) return mapChapter;

        // ② 关卡编号（主图编号 = areas.json 的 map 值；浮屠塔这类独立子图编号未登记，会落空）
        int lv = GameState.CurrentLevelId;
        int lvChapter = AreasData.ChapterFromMapId(lv);
        if (lvChapter > 0)
        {
            A11yLog.Info($"[StoryData] 章节判定: 关卡名[{ShortMapName(mapName)}]认不出，"
                         + $"改按关卡编号 {lv} → 第{lvChapter}章");
            return lvChapter;
        }

        // ③ 章节旅行事件值（图编号制式）
        int ev = GameState.CurrentChapter;
        int evChapter = AreasData.ChapterFromMapId(ev);
        if (evChapter <= 0 && ev >= 1 && ev <= 6) evChapter = ev;   // 兼容"事件直接给章节号"的旧设想
        if (evChapter > 0)
        {
            int posChk = PosChapter();
            if (posChk > 0 && posChk != evChapter)
                A11yLog.Warning($"[StoryData] 章节不一致: 事件值 {ev} 推导={evChapter}, 位置推导={posChk}"
                                + $"（位置受 range 重叠干扰，以事件值为准；关卡名={ShortMapName(mapName)}）");
            A11yLog.Info($"[StoryData] 章节判定: 关卡名[{ShortMapName(mapName)}]/关卡编号[{lv}]都认不出，"
                         + $"改按章节事件值 {ev} → 第{evChapter}章");
            return evChapter;
        }

        // ④ 坐标兜底
        int posChapter = PosChapter();
        A11yLog.Info($"[StoryData] 章节判定: 关卡名[{ShortMapName(mapName)}]/关卡编号[{lv}]/事件值[{ev}]全认不出，"
                     + $"退回坐标判定 → 第{posChapter}章（range 重叠，可能不准）");
        return posChapter;
    }

    /// <summary>玩家位置所在区域的章节（-1=未知）。坐标兜底专用（range 重叠，仅最后手段）。</summary>
    static int PosChapter()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return -1;
            var p = player.GetActorLocation();
            return AreasData.ChapterFromPosition(p.X, p.Y, p.Z);
        }
        catch { return -1; }
    }

    /// <summary>日志用短关卡名（"…/FTT02/FTT02_persistentlevel" → "FTT02_persistentlevel"）。</summary>
    static string ShortMapName(string mapName)
    {
        if (string.IsNullOrEmpty(mapName)) return "空";
        int idx = mapName.LastIndexOf('/');
        return idx >= 0 && idx < mapName.Length - 1 ? mapName.Substring(idx + 1) : mapName;
    }

    /// <summary>站点名与游戏名匹配（2026-08-10 修复：areas.json 社区名带区域前缀"苍狼林-林外"，
    /// 游戏 DB 真名是短名"林外"——站名最后一段与游戏名一致即匹配）。入参为已归一化名。</summary>
    static bool NameMatch(string aNorm, string bNorm)
    {
        if (aNorm == bNorm) return true;
        int idx = aNorm.LastIndexOf('·');
        if (idx >= 0 && idx < aNorm.Length - 1 && aNorm.Substring(idx + 1) == bNorm) return true;
        idx = bNorm.LastIndexOf('·');
        if (idx >= 0 && idx < bNorm.Length - 1 && bNorm.Substring(idx + 1) == aNorm) return true;
        return false;
    }

    /// <summary>活体名是否算这一站：站点名 + alsoAt 别名逐个比（2026-09-23 移动NPC 改名支持）。
    /// 场景：朱子真（黄袍员外）剧情搬家后重新生成，UnitID 可能对不上，名字仍是"朱子真"。</summary>
    static bool NpcNameHit(StoryStation st, AActor actor)
        => StationNameMatch(st, AreasData.NormalizeName(EnvironmentScanner.ResolveNpcName(actor)));

    /// <summary>Boss 用的同款名字匹配（站点名 + alsoAt）。2026-09-23：独角仙/蝜蝂 同名两写法。</summary>
    static bool BossNameHit(StoryStation st, AActor actor)
        => StationNameMatch(st, AreasData.NormalizeName(EnvironmentScanner.ResolveUnitName(actor, out _)));

    /// <summary>站点名 + alsoAt 别名（站名排第一）。</summary>
    static IEnumerable<string> StationNames(StoryStation st)
    {
        yield return st.Name;
        foreach (var a in st.AlsoAt)
            if (!string.IsNullOrEmpty(a)) yield return a;
    }

    /// <summary>归一化后的名字算不算这一站（站名或别名任一命中）。</summary>
    static bool StationNameMatch(StoryStation st, string normName)
    {
        if (string.IsNullOrEmpty(normName)) return false;
        foreach (var n in StationNames(st))
            if (NameMatch(AreasData.NormalizeName(n), normName)) return true;
        return false;
    }

    /// <summary>点到玩家的平方距离（厘米²）——只用来比大小选最近，不开根号。</summary>
    static double Dist2(AreasData.Point p, float px, float py, float pz)
    {
        double dx = p.X - px, dy = p.Y - py, dz = p.Z - pz;
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>
    /// 解析站点目标（需游戏线程）：
    /// shrine → 实时土地庙 actor（按名匹配）→ areas.json teleport 兜底；
    /// boss → 最近的 BossBar/EliteBar 存活怪（按名匹配）→ areas.json boss/toumu 兜底。
    /// 名字均经归一化（- 与 · 等价，区域前缀容错）。完全失败返回 null（调用方播"未找到"并记日志）。
    /// </summary>
    public static StationResolve? ResolveStation(StoryStation st, float px, float py, float pz)
    {
        var key = AreasData.NormalizeName(st.Name);

        // 站点自带实测坐标（story.json 直接写 x/y/z，取自实机传送日志）：固定不动的点（门/洞口/机关）
        // 直接采信——不做实时匹配、也不走 areas.json 兜底，所以不会播"坐标可能不准"。
        // 带 UnitID 的站另有"实时优先"路径（见 interact 分支），这里只兜没写 UnitID 的站。2026-09-18
        if (st.Pos.HasValue && st.UnitId <= 0)
        {
            A11yLog.Debug($"[StoryData] {st.Name} 用站点自带实测坐标");
            return new StationResolve { Pos = st.Pos.Value, BackupPos = ResolveBackupPos(st, new[] { "teleport" }) };
        }

        if (st.Kind == "shrine")
        {
            // ① 实时土地庙 actor（交互列表优先，ECS 全量补充——与建筑扫描同源）
            var seen = new HashSet<AActor>(new ActorRefComparer());
            foreach (var (actor, type) in InteractTracker.GetInteractables())
            {
                if (type != EInteractType.RebirthPoint) continue;
                if (EnvironmentScanner.IsZhaoHunFan(actor)) continue;   // 招魂幡不参与导航匹配
                if (actor == null || actor.IsDestroyed || !seen.Add(actor)) continue;
                if (!NameMatch(key, AreasData.NormalizeName(EnvironmentScanner.ResolveBuildingName(actor, EInteractType.RebirthPoint)))) continue;
                var rp = EnvironmentScanner.ResolveBuildingPosition(actor, EInteractType.RebirthPoint, actor.GetActorLocation());
                RecordKnownPos(key, rp);
                return new StationResolve { Pos = rp, Actor = actor, BackupPos = ResolveBackupPos(st, new[] { "teleport" }) };
            }
            foreach (var actor in WorldEntityScanner.GetLandmarkActors(cached: true))
            {
                if (actor == null || actor.IsDestroyed || !seen.Add(actor)) continue;
                if (EnvironmentScanner.IsZhaoHunFan(actor)) continue;   // 招魂幡不参与导航匹配
                if (!NameMatch(key, AreasData.NormalizeName(EnvironmentScanner.ResolveBuildingName(actor, EInteractType.RebirthPoint)))) continue;
                var rp = EnvironmentScanner.ResolveBuildingPosition(actor, EInteractType.RebirthPoint, actor.GetActorLocation());
                RecordKnownPos(key, rp);
                return new StationResolve { Pos = rp, Actor = actor, BackupPos = ResolveBackupPos(st, new[] { "teleport" }) };
            }
            // ② 原生坐标库（2026-08-13：游戏原生坐标，ID 直查、跨场景；替代 areas.json 社区坐标）
            //    该站地图游览过即有坐标——比 story-coords（仅剧情站）覆盖更全，比 areas.json（偏差 40m）准
            var native = RebirthPointLibrary.FindPosByStationName(st.Name);
            if (native.HasValue)
            {
                A11yLog.Debug($"[StoryData] {st.Name} 用原生坐标库坐标");
                return new StationResolve { Pos = native.Value, BackupPos = ResolveBackupPos(st, new[] { "teleport" }) };
            }
            // ③ 本会话见过真实位置（比 areas.json 准，实测位置不带"可能不准"提示）
            if (_knownPos.TryGetValue(key, out var known))
            {
                A11yLog.Debug($"[StoryData] {st.Name} 用本会话见过的真实位置");
                return new StationResolve { Pos = known, BackupPos = ResolveBackupPos(st, new[] { "teleport" }) };
            }
            // ④ areas.json 静态坐标兜底（过时社区数据，可能偏差 40 米）
            var pt = AreasData.FindPointByName(st.Name, new[] { "teleport" });
            if (pt != null)
            {
                A11yLog.Debug($"[StoryData] {st.Name} 无实时actor，回退areas.json坐标");
                return new StationResolve
                {
                    Pos = new FVector(pt.X, pt.Y, pt.Z),
                    CoordsFallback = true,
                    BackupPos = ResolveBackupPos(st, new[] { "teleport" }),
                };
            }
            return null;
        }

        if (st.Kind == "npc")
        {
            // ① 全场景任务 NPC actor（全量枚举，不能用 InteractTracker——那是玩家"近身可交互"
            //    清单，从菜单选站时 NPC 不在身边，永远扫不到）。
            // 2026-09-10 治本：候选源并成两路——交互物清单 + 全场景血条单位（含 Boss/精英）。
            //    交互物清单自 2026-09-05（修虎先锋误报）不收 BossBar/EliteBar 单位，辰龙类
            //    "Boss 血条 + 剧情交互"杂交角色（交付 UnitID=3013）被排除 → 站点永远匹配不到
            //    活体、一路静态坐标，角色挪窝后导航指空位。杂交角色有血条，怪物全量枚举里有他，
            //    补此路即可命中。两路重叠（EnemyBar+交互单位）由 seen 去重。
            var seen = new HashSet<AActor>(new ActorRefComparer());
            var candidates = new List<AActor>(WorldEntityScanner.GetInteractableActors(cached: true));
            candidates.AddRange(WorldEntityScanner.GetEnemyActors(cached: true));
            AActor? nameHit = null;   // UnitID 没命中时的"名字命中"备选（2026-09-23 新增，见下）
            foreach (var actor in candidates)
            {
                if (actor == null || actor.IsDestroyed || !seen.Add(actor)) continue;
                var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                if (data?.InteractiveUnitCommDesc == null) continue;

                if (st.UnitId > 0 && data.InteractiveUnitID == st.UnitId)
                {
                    // UnitID 精确匹配即身份（别名NPC同款，黄袍员外=朱子真）：杂交角色的交互类型
                    // 未必是 TaskNpc（辰龙"交付"），不再被 TaskNpc 类型闸误杀（2026-09-10）
                    var np = actor.GetActorLocation();
                    return new StationResolve { Pos = np, Actor = actor };
                }

                // 名字命中（第二机会，2026-09-23 朱子真/黄袍员外改名时加）：UnitID 对不上时按活体名认人
                // ——同一个人换实例/换 UnitID（剧情搬家后重新生成）时，UnitID 会落空，名字却还是那个名字。
                // 仍保留 TaskNpc 类型闸（防 Boss 站桩杂交互数据误配），且**整轮扫完没有 UnitID 命中才采用**，
                // 不抢 UnitID 精确匹配的位置。
                if (data.InteractiveUnitCommDesc.InteractType != EInteractType.TaskNpc) continue;
                if (nameHit == null && NpcNameHit(st, actor)) nameHit = actor;
            }
            if (nameHit != null)
            {
                A11yLog.Info($"[StoryData] {st.Name} UnitID={st.UnitId} 这一轮没命中，改用名字命中的活体（第二机会）");
                return new StationResolve { Pos = nameHit.GetActorLocation(), Actor = nameHit };
            }
            // ② 站点自带实测坐标（2026-09-23 新增。第二章「双头鼠」实机暴露的坑）
            //    以前 npc 站只有两条路：活体 → areas.json 第三方坐标，**story.json 里写的 x/y/z 被整段忽略**。
            //    而 NPC 往往是"玩家靠近才刷"的（TAMER 生成器按距离出怪）：在菜单里选站时玩家还在百米外，
            //    活体压根没生成 → 匹配必落空 → 只能掉到 areas.json。
            //    第二章双头鼠就是活教材：站点里写了官方解包坐标 (-23265,-20956,2858)，用户传过去却仍被送到
            //    第三方点 (-32436,-19346,1544)——离真身 93 米，来回三趟都没找到（日志 "(静态坐标兜底)"）。
            //    层级顺序与 boss/interact 站对齐：活体 > 站点自带坐标 > areas.json 兜底。
            if (st.Pos.HasValue)
            {
                A11yLog.Info($"[StoryData] {st.Name} 无实时活体，改用站点自带坐标 "
                             + $"({st.Pos.Value.X:F0},{st.Pos.Value.Y:F0},{st.Pos.Value.Z:F0})");
                return new StationResolve { Pos = st.Pos.Value };
            }
            // ②b 已移除：跨章 NPC（袁守诚/戌狗等）的 known pos 会用错章节坐标
            // ③ areas.json 第三方小地图"人物"坐标兜底（社区数据，可能偏差 30-40 米）：
            //    站点名 + alsoAt 别名一起当候选，**取离玩家最近的一处**。
            //    2026-09-23：移动 NPC 会随剧情搬家（朱子真=黄袍员外：枕石坪给醒酒石 → 卧虎寺院内给碧藕），
            //    areas.json 两处都记着，但只按站名查永远只拿到第一处（"黄袍员外（酒猪）"=枕石坪）→
            //    玩家站在卧虎寺时被导去 895 米外的老位置（实机日志：锁定播报"(静态坐标兜底)"，
            //    路线全长 77 米却"终点距目标 852 米"）。两处相隔 895 米，取最近即可选对。
            var npPt = AreasData.FindNearestPointByName(st.Name, new[] { "renwu" }, px, py, pz);
            string npName = npPt != null ? st.Name : "";
            double npD = npPt != null ? Dist2(npPt, px, py, pz) : double.MaxValue;
            foreach (var alt in st.AlsoAt)
            {
                if (string.IsNullOrEmpty(alt)) continue;
                var pa = AreasData.FindNearestPointByName(alt, null, px, py, pz);   // null=不限类别（别名可能是 zhixian）
                if (pa == null) continue;
                double d = Dist2(pa, px, py, pz);
                if (d < npD) { npD = d; npName = alt; npPt = pa; }
            }
            if (npPt != null)
            {
                if (st.AlsoAt.Count > 0)
                    A11yLog.Info($"[StoryData] {st.Name} 无实时活体，静态候选取最近: {npName} "
                                 + $"({npPt.X:F0},{npPt.Y:F0},{npPt.Z:F0}) 距玩家 {System.Math.Sqrt(npD) / 100:F0} 米");
                else
                    A11yLog.Debug($"[StoryData] {st.Name} 无实时actor，回退areas.json坐标");
                return new StationResolve { Pos = new FVector(npPt.X, npPt.Y, npPt.Z), CoordsFallback = true };
            }
            return null;
        }

        // 支线交互/剧情点（2026-09-04 拨浪鼓三处）：直接用 areas.json 的 zhixian 静态坐标。
        // 这类交互物同名多实例（都叫"黄风庙主角摇拨浪鼓"），实时匹配无法区分 1/2/3，
        // 而位置固定——静态坐标最省事可靠；CoordsFallback 会播"坐标可能不准"诚实提示。
        if (st.Kind == "interact")
        {
            // ① 带 UnitID 的交互物（门/机关，如第五章「大型通用门」=2019）：按 UnitID 找实时 actor。
            //    候选源与 npc 站同源（近身交互清单 + 全场景交互物 + 血条单位）；UnitID 精确匹配即身份，
            //    不做类型闸——门的交互类型不是 TaskNpc（2026-09-18）。
            //    好处：解析成实时目标后，导航/传送的"同图判定"直接放行，不受跨图误判影响。
            if (st.UnitId > 0)
            {
                var seenI = new HashSet<AActor>(new ActorRefComparer());
                var cands = new List<AActor>(WorldEntityScanner.GetInteractableActors(cached: true));
                cands.AddRange(WorldEntityScanner.GetEnemyActors(cached: true));
                AActor? hit = null;
                double hitD2 = double.MaxValue;
                foreach (var actor in cands)
                {
                    if (actor == null || actor.IsDestroyed || !seenI.Add(actor)) continue;
                    var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                    if (idata == null || idata.InteractiveUnitID != st.UnitId) continue;
                    // UnitID 可能只是"类型号"（同类型多实例）→ 取离站点自带坐标（没写就离玩家）最近的那个
                    var refPos = st.Pos ?? new FVector(px, py, pz);
                    double d2 = Dist2(actor.GetActorLocation(), refPos);
                    if (d2 < hitD2) { hitD2 = d2; hit = actor; }
                }
                if (hit != null && (!st.Pos.HasValue || hitD2 <= 10000f * 10000f))
                {
                    var ip = hit.GetActorLocation();
                    A11yLog.Info($"[StoryData] {st.Name} 用实时交互物（UnitID={st.UnitId}）@ ({ip.X:F0},{ip.Y:F0},{ip.Z:F0})");
                    return new StationResolve { Pos = ip, Actor = hit, BackupPos = ResolveBackupPos(st, new[] { "teleport" }) };
                }
                if (hit != null)
                    A11yLog.Warning($"[StoryData] {st.Name} UnitID={st.UnitId} 命中的交互物离自带坐标 {System.Math.Sqrt(hitD2) / 100:F0} 米，"
                                    + "判为同类型号误配 → 改用自带坐标");
            }

            // ② 站点自带实测坐标（x/y/z）：固定不动的门/洞口，实测坐标就是准的
            if (st.Pos.HasValue)
            {
                A11yLog.Debug($"[StoryData] {st.Name} 用站点自带实测坐标");
                return new StationResolve { Pos = st.Pos.Value, BackupPos = ResolveBackupPos(st, new[] { "teleport" }) };
            }

            var pt = AreasData.FindPointByName(st.Name, new[] { "zhixian" });
            // 2026-09-10：zhixian 查不到就放开类别。地面过渡点/洞口在第三方数据里多为 start
            //    （井底入口/浮屠塔入口/小雷音寺入口是 zhixian，盘丝洞入口是 start），点名字全图
            //    唯一，放宽不会串点；仍是静态坐标，CoordsFallback 照旧播"可能不准"。
            if (pt == null) pt = AreasData.FindPointByName(st.Name, null);
            if (pt != null)
                return new StationResolve { Pos = new FVector(pt.X, pt.Y, pt.Z), CoordsFallback = true };
            return null;
        }

        // boss：① 最近的 BossBar/EliteBar 存活怪（按全链路名字匹配）
        AActor? best = null;
        double bestD = double.MaxValue;
        foreach (var actor in WorldEntityScanner.GetEnemyActors(cached: true))
        {
            if (actor == null || actor.IsDestroyed) continue;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar == null) continue;
            if (bar.BarType != BtlShare.EBGUBloodBarType.BossBar &&
                bar.BarType != BtlShare.EBGUBloodBarType.EliteBar) continue;
            // 2026-09-10 治本：名字匹配改 ResolveUnitName 全链路（交互真名→卡片表→坐标兜底），
            // 不只查卡片表——辰龙类"Boss血条+剧情交互"杂交单位无卡无名，旧匹配恒落空 →
            // 锁站永远走静态坐标，角色挪窝（战后换位置）后导航指空位。真 Boss 卡片表早命中，行为不变。
            if (!BossNameHit(st, actor)) continue;
            var p = actor.GetActorLocation();
            // 2026-09-19（第六章王灵官实测）：没出生的占位 Boss 单位挂在世界原点 (0,0,0)，
            // 名字匹配得上、血条类型也对，于是被当成"活体真身"——日志实锤 6 次
            // "[StoryData] 记录Boss真实位置: 王灵官 @ (0,0,0)"，导航目标变全世界原点
            // （菜单报"左前方 1491 米"）。原点坐标一律跳过，继续往下走真身坐标。
            if (!IsValidPos(p))
            {
                A11yLog.Info($"[StoryData] {st.Name} 跳过原点占位单位（未出生，坐标 0,0,0）");
                continue;
            }
            double dx = p.X - px, dy = p.Y - py, dz = p.Z - pz;
            double d = dx * dx + dy * dy + dz * dz;
            if (d < bestD) { bestD = d; best = actor; }
        }
        if (best != null)
        {
            var bp = best.GetActorLocation();
            RecordKnownPos(key, bp);
            A11yLog.Info($"[StoryData] 记录Boss真实位置: {st.Name} @ ({bp.X:F0},{bp.Y:F0},{bp.Z:F0})");
            // 站立点（2026-11-12）：活体坐标是"身体中心"，可能悬空/嵌崖（石子传过去直接掉崖）。
            // 站点写了 stand 点、且活体就在它附近 → 目标换成站立点，并把 Actor 置空
            // （不带 actor 才不会走"交互锚点落点"那套，传送就精确落在站立点上，配合 tpOffset=0）。
            // 活体跑远了（> StandRadiusM）就不认站立点，退回活体坐标——站点仍然"跟活体"。
            if (st.StandPos is FVector sp)
            {
                double sdx = (double)(sp.X - bp.X), sdy = (double)(sp.Y - bp.Y);
                double sd = System.Math.Sqrt(sdx * sdx + sdy * sdy);
                if (sd <= (double)st.StandRadiusM * 100.0)
                {
                    A11yLog.Info($"[StoryData] {st.Name} 用站立点 ({sp.X:F0},{sp.Y:F0},{sp.Z:F0})"
                                 + $"（活体在 {sd / 100.0:F1} 米内）");
                    return new StationResolve { Pos = sp, BackupPos = FindAreasPosAlias(st, new[] { "boss", "toumu" }) };
                }
                A11yLog.Info($"[StoryData] {st.Name} 活体离站立点 {sd / 100.0:F0} 米"
                             + $"（> {st.StandRadiusM:F0} 米）→ 不认站立点，退回活体坐标");
            }
            return new StationResolve { Pos = bp, Actor = best, BackupPos = FindAreasPosAlias(st, new[] { "boss", "toumu" }) };
        }
        // ①b 邻近活体兜底（2026-09-19 第六章凤翅将军）：
        //    它不是 BossBar/EliteBar 血条 Boss（你是骑上去抓它、不是打死它），名字也对不上
        //    （游戏里没卡没名，扫描按"最近的 areas.json 点"叫它"蟋蟀击杀点"），所以 ① 永远匹配不到
        //    → 站点一路静态坐标，追不上它。这里给"会跑的特殊活体"一条路：
        //    在站点静态坐标 liveRadius 米内找一个"敌人 + 带交互数据"的活体（骑乘/剧情杂交单位的指纹，
        //    普通小怪没有交互数据），找到就用它的实时坐标 → 站点从此实时追踪它。
        //    只在 story.json 显式写了 liveRadius 的站生效（别的站行为完全不变）。
        if (st.LiveRadius > 0)
        {
            var anchor = FindAreasPointAlias(st, new[] { "boss", "toumu" });
            if (anchor != null)
            {
                var anchorPos = new FVector(anchor.X, anchor.Y, anchor.Z);
                double r2 = (double)st.LiveRadius * 100.0 * ((double)st.LiveRadius * 100.0);   // 米 → 厘米²
                AActor? near = null;
                double nearD2 = double.MaxValue;
                var seenLive = new HashSet<AActor>(new ActorRefComparer());
                foreach (var actor in WorldEntityScanner.GetEnemyActors(cached: true))
                {
                    if (actor == null || actor.IsDestroyed || !seenLive.Add(actor)) continue;
                    // 指纹：带交互数据的敌人（骑乘/杂交特殊单位）；普通小怪没有交互数据，不会误配
                    if (BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor) == null) continue;
                    var ap = actor.GetActorLocation();
                    if (!IsValidPos(ap)) continue;
                    double d2 = Dist2(ap, anchorPos);
                    if (d2 > r2) continue;
                    if (d2 < nearD2) { nearD2 = d2; near = actor; }
                }
                if (near != null)
                {
                    var np = near.GetActorLocation();
                    RecordKnownPos(key, np);
                    A11yLog.Info($"[StoryData] {st.Name} 邻近活体兜底命中: @ ({np.X:F0},{np.Y:F0},{np.Z:F0})"
                                 + $"（距静态点 {System.Math.Sqrt(nearD2) / 100:F0} 米，半径 {st.LiveRadius:F0} 米）");
                    return new StationResolve { Pos = np, Actor = near, BackupPos = FindAreasPosAlias(st, new[] { "boss", "toumu" }) };
                }
                A11yLog.Info($"[StoryData] {st.Name} 邻近活体兜底：半径 {st.LiveRadius:F0} 米内没找到带交互数据的活体");
            }
        }
        // ②③④ 静态兜底：原生坐标库 → 本会话记录 → areas.json，2026-09-28 起先收成一份候选清单再定
        //    为什么不能"谁优先级高就用谁"就完事：这三处数据源**全按名字存坐标**，一个名字只能存一处，
        //    而同一个名字可能对应两个战场——黑手道人（碎玉池 / 黄花观）、赤尻马猴（第1次半血逃跑 /
        //    第2次得安身法）、疯虎（areas.json 里两处相隔 1.6 公里）。于是"没扫到活体"时，
        //    两个同名站点被解析到同一个点。实机日志 2026-09-28 05:28:20、05:29:27：
        //    第4章第40站「黑手道人（打败后交互画卷解锁紫云山地图）」静态兜底被导去 1447~1895 米外的
        //    碎玉池（原生库里那一处），和第8站「黑手道人」撞成一处，用户在菜单里看到两条同名站同一方向。
        //    规则：候选之间最远超过 AmbiguousDistCm 米 = 判为"同名多战场"，此时单条名字记录不可信，
        //    取离玩家最近的一处（人站在哪个战场附近，八成要去的就那一处），并写 Warning 把候选
        //    清单打进日志；不歧义时沿用老优先级（候选按老顺序入列，pick=0 就是老行为，一字不变）。
        //    （要彻底固定某一站的战场，正路是给那一站写 x/y/z —— 见第4章两处「黑手道人」的备注。）
        const double AmbiguousDistCm = 30000;   // 30 万厘米 = 300 米
        FVector? bNative = null;
        foreach (var n in StationNames(st))
        {
            bNative = RebirthPointLibrary.FindBossPosByStationName(n);
            if (bNative.HasValue) break;
        }
        // 本会话见过真实位置（比 areas.json 准，实测位置不带"可能不准"提示）
        // 原点坐标除外（历史脏数据，如 story-coords.json 里的"王灵官":0,0,0）
        bool bKnownOk = _knownPos.TryGetValue(key, out var bknown) && IsValidPos(bknown);
        var bCands = new List<(string Src, FVector Pos)>();
        if (bNative.HasValue) bCands.Add(("原生坐标库", bNative.Value));
        if (bKnownOk) bCands.Add(("本会话记录", bknown));
        foreach (var n in StationNames(st))
        {
            // areas.json 静态兜底（过时社区数据，可能偏差 40 米）：同名多点时取离玩家最近的一处
            var ap = AreasData.FindNearestPointByName(n, new[] { "boss", "toumu" }, px, py, pz);
            if (ap != null) bCands.Add(("areas.json", new FVector(ap.X, ap.Y, ap.Z)));
        }
        if (bCands.Count == 0) return null;
        var player = new FVector(px, py, pz);
        int pick = 0;
        double farCm = 0;
        for (int i = 0; i < bCands.Count; i++)
            for (int j = i + 1; j < bCands.Count; j++)
                farCm = System.Math.Max(farCm, System.Math.Sqrt(Dist2(bCands[i].Pos, bCands[j].Pos)));
        if (farCm > AmbiguousDistCm)
        {
            double nearD = double.MaxValue;
            for (int i = 0; i < bCands.Count; i++)
            {
                double d = Dist2(bCands[i].Pos, player);
                if (d < nearD) { nearD = d; pick = i; }
            }
            // 取哪一处每次都算（玩家位置在变），告警每站只打一次
            if (_warnedAmbiguous.Add(st.Name))
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < bCands.Count; i++)
                    sb.Append(i == pick ? "【取】" : "").Append(bCands[i].Src)
                      .Append($"({bCands[i].Pos.X:F0},{bCands[i].Pos.Y:F0},{bCands[i].Pos.Z:F0} 距玩家"
                              + $"{System.Math.Sqrt(Dist2(bCands[i].Pos, player)) / 100:F0}米) ");
                A11yLog.Warning($"[StoryData] {st.Name} 同名多战场: {bCands.Count}处候选最远相距 {farCm / 100:F0}米, "
                                + $"取离玩家最近的一处 {sb}（要让这一站固定指某一个战场，就在 story.json 给它写 x/y/z）");
            }
        }
        else
        {
            var src = bCands[0].Src;
            A11yLog.Debug(src == "原生坐标库" ? $"[StoryData] {st.Name} 用原生坐标库Boss位置"
                        : src == "本会话记录" ? $"[StoryData] {st.Name} 用本会话见过的真实位置"
                                             : $"[StoryData] {st.Name} 无存活Boss，回退areas.json坐标");
        }
        var chosen = bCands[pick];
        bool fromAreas = chosen.Src == "areas.json";
        return new StationResolve
        {
            Pos = chosen.Pos,
            CoordsFallback = fromAreas,
            // 备用坐标（另一来源）：主坐标寻路失败时重试用（areas.json 与游戏内实测互为备用）
            BackupPos = fromAreas
                ? (bNative ?? (bKnownOk ? bknown : (FVector?)null))
                : FindAreasPosAlias(st, new[] { "boss", "toumu" }),
        };
    }

    /// <summary>两点距离平方（比较远近用，省一次开方）。</summary>
    static double Dist2(FVector a, FVector b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>查 areas.json 坐标（备用坐标用；查不到返回 null）。</summary>
    static FVector? FindAreasPos(string name, string[] categories)
    {
        try
        {
            var pt = AreasData.FindPointByName(name, categories);
            return pt != null ? new FVector(pt.X, pt.Y, pt.Z) : null;
        }
        catch { return null; }
    }

    /// <summary>别名版 areas.json 查询（2026-09-23）：站名查不到就按 alsoAt 别名逐个再查。
    /// 用途：站点改名后（黄袍员外→朱子真、蝜蝂→独角仙）仍能对上数据表里的老名字。</summary>
    static AreasData.Point? FindAreasPointAlias(StoryStation st, string[] categories)
    {
        foreach (var n in StationNames(st))
        {
            var p = AreasData.FindPointByName(n, categories);
            if (p != null) return p;
        }
        return null;
    }

    /// <summary>FindAreasPos 的别名版（返回 FVector）。</summary>
    static FVector? FindAreasPosAlias(StoryStation st, string[] categories)
    {
        var p = FindAreasPointAlias(st, categories);
        return p != null ? new FVector(p.X, p.Y, p.Z) : null;
    }

    /// <summary>站的备用导航坐标：story.json 配了 navBackup 点名（隐藏地图入口）就优先用，
    /// 否则按类别查 areas.json 同名点。navBackup 查不到（名字写错/点不存在）时静默回退原逻辑。</summary>
    static FVector? ResolveBackupPos(StoryStation st, string[] fallbackCategories)
    {
        if (!string.IsNullOrEmpty(st.NavBackup))
        {
            var p = AreasData.FindPointByName(st.NavBackup, null);   // null = 不限类别（start/teleport/boss 都行）
            if (p != null) return new FVector(p.X, p.Y, p.Z);
        }
        return FindAreasPos(st.Name, fallbackCategories);
    }

    // ── story.json 解析（复用 AreasData.JsonParser）────────────

    static List<StoryChapter> ParseStory(string text)
    {
        var list = new List<StoryChapter>();
        var p = new AreasData.JsonParser(text);
        var arr = p.ParseArray();
        foreach (var obj in arr)
        {
            if (obj is not Dictionary<string, object> od) continue;
            var ch = new StoryChapter();
            foreach (var kv in od)
            {
                switch (kv.Key)
                {
                    case "chapter": ch.ChapterId = (int)Num(kv.Value); break;
                    case "name": ch.Name = kv.Value as string ?? ""; break;
                    case "route":
                        if (kv.Value is List<object> rt)
                            foreach (var rv in rt)
                                if (rv is Dictionary<string, object> rd)
                                    ch.Route.Add(ParseStation(rd));
                        break;
                    case "lines":
                        if (kv.Value is List<object> ln)
                            foreach (var lv in ln)
                                if (lv is Dictionary<string, object> ld)
                                {
                                    var line = new StoryLine();
                                    foreach (var lk in ld)
                                    {
                                        switch (lk.Key)
                                        {
                                            case "name": line.Name = lk.Value as string ?? ""; break;
                                            case "route":
                                                if (lk.Value is List<object> rt2)
                                                    foreach (var rv in rt2)
                                                        if (rv is Dictionary<string, object> rd2)
                                                            line.Route.Add(ParseStation(rd2));
                                                break;
                                        }
                                    }
                                    ch.Lines.Add(line);
                                }
                        break;
                }
            }
            list.Add(ch);
        }
        return list;
    }

    /// <summary>单个站点 JSON 对象 → StoryStation（route 与 lines 共用，2026-08-31）。</summary>
    static StoryStation ParseStation(Dictionary<string, object> rd)
    {
        var st = new StoryStation();
        double sx = 0, sy = 0, sz = 0;
        bool hasX = false, hasY = false;
        double stx = 0, sty = 0, stz = 0;
        bool hasStX = false, hasStY = false;
        foreach (var rk in rd)
        {
            switch (rk.Key)
            {
                case "name": st.Name = rk.Value as string ?? ""; break;
                case "kind": st.Kind = rk.Value as string ?? "shrine"; break;
                case "optional": st.Optional = rk.Value is bool b1 && b1; break;
                case "hidden": st.Hidden = rk.Value is bool b2 && b2; break;
                case "final": st.Final = rk.Value is bool b3 && b3; break;
                case "note": st.Note = rk.Value as string ?? ""; break;
                case "unitId": st.UnitId = (int)Num(rk.Value); break;
                case "liveRadius": st.LiveRadius = (float)Num(rk.Value); break;
                case "navBackup": st.NavBackup = rk.Value as string ?? ""; break;
                case "arriveRadius": st.ArriveRadius = (float)Num(rk.Value); break;
                case "tpOffset": st.TeleportOffsetCm = (float)Num(rk.Value); break;
                case "alsoAt":
                    if (rk.Value is List<object> al)
                        foreach (var av in al)
                            if (av is string asName && asName.Length > 0) st.AlsoAt.Add(asName);
                    break;
                case "x": sx = Num(rk.Value); hasX = true; break;
                case "y": sy = Num(rk.Value); hasY = true; break;
                case "z": sz = Num(rk.Value); break;
                case "standX": stx = Num(rk.Value); hasStX = true; break;
                case "standY": sty = Num(rk.Value); hasStY = true; break;
                case "standZ": stz = Num(rk.Value); break;
                case "standRadius": st.StandRadiusM = (float)Num(rk.Value); break;
            }
        }
        if (hasX && hasY) st.Pos = new FVector((float)sx, (float)sy, (float)sz);
        if (hasStX && hasStY) st.StandPos = new FVector((float)stx, (float)sty, (float)stz);
        return st;
    }

    static long Num(object v)
    {
        if (v is long l) return l;
        if (v is double d) return (long)d;
        if (v is int i) return i;
        return 0;
    }
}
