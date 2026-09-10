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

    static string CoordsPath => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "story-coords.json");
    static long _lastCoordsSaveMs;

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

    /// <summary>记录实测坐标（位置变化 &gt;3m 才写，落盘 5 秒防抖）。</summary>
    static void RecordKnownPos(string key, FVector pos)
    {
        bool changed = !_knownPos.TryGetValue(key, out var old) ||
                       System.Math.Abs(old.X - pos.X) + System.Math.Abs(old.Y - pos.Y) > 300;
        if (!changed) return;
        _knownPos[key] = pos;
        long now = Environment.TickCount;
        if (now - _lastCoordsSaveMs < 5000) return;
        _lastCoordsSaveMs = now;
        try { SaveKnownCoords(); }
        catch (Exception ex) { A11yLog.Warning($"[StoryData] 校准坐标保存失败: {ex.Message}"); }
    }

    /// <summary>启动时加载 story-coords.json（跨会话坐标学习）。</summary>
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

    static void SaveKnownCoords()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("[\n");
        bool first = true;
        foreach (var kv in _knownPos)
        {
            if (!first) sb.Append(",\n");
            first = false;
            sb.Append("  {\"name\":\"").Append(kv.Key).Append("\",\"x\":")
              .Append(kv.Value.X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"y\":")
              .Append(kv.Value.Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"z\":")
              .Append(kv.Value.Z.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append('}');
        }
        sb.Append("\n]\n");
        File.WriteAllText(CoordsPath, sb.ToString(), System.Text.Encoding.UTF8);
        A11yLog.Debug($"[StoryData] 校准坐标已保存: {_knownPos.Count} 个站点");
    }

    /// <summary>
    /// 当前剧情章节（需游戏线程）：
    /// ① 地图名关卡代号 → areas.json code 匹配（最可靠，2026-08-10 修复：位置匹配在
    ///    苍狼林-林外附近被重叠 range 误判为第 4 章，导致"剧情数据加载失败"）；
    /// ② 玩家位置 → 区域 → map → 章节（兜底）；
    /// ③ 事件值（Evt_NextChapterTravelBegin）最后兜底（若在 1-6 范围）。
    /// 位置与事件值不一致时记日志（实机确认事件编号制式用）。
    /// </summary>
    public static int GetCurrentChapter()
    {
        int mapChapter = AreasData.ChapterFromMapName(GameState.CurrentMapName);
        if (mapChapter > 0) return mapChapter;

        int posChapter = -1;
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player != null && !player.IsDestroyed)
            {
                var p = player.GetActorLocation();
                posChapter = AreasData.ChapterFromPosition(p.X, p.Y, p.Z);
            }
        }
        catch { }

        int ev = GameState.CurrentChapter;
        if (posChapter > 0 && ev >= 1 && ev <= 6 && ev != posChapter)
            A11yLog.Warning($"[StoryData] 章节不一致: 位置推导={posChapter}, 事件值={ev}（实机确认事件制式）");
        if (posChapter > 0) return posChapter;
        if (ev >= 1 && ev <= 6) return ev;
        return -1;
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

    /// <summary>
    /// 解析站点目标（需游戏线程）：
    /// shrine → 实时土地庙 actor（按名匹配）→ areas.json teleport 兜底；
    /// boss → 最近的 BossBar/EliteBar 存活怪（按名匹配）→ areas.json boss/toumu 兜底。
    /// 名字均经归一化（- 与 · 等价，区域前缀容错）。完全失败返回 null（调用方播"未找到"并记日志）。
    /// </summary>
    public static StationResolve? ResolveStation(StoryStation st, float px, float py, float pz)
    {
        var key = AreasData.NormalizeName(st.Name);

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
            foreach (var actor in candidates)
            {
                if (actor == null || actor.IsDestroyed || !seen.Add(actor)) continue;
                var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                if (data?.InteractiveUnitCommDesc == null) continue;

                if (st.UnitId > 0)
                {
                    // UnitID 精确匹配即身份（别名NPC同款，黄袍员外=朱子真）：杂交角色的交互类型
                    // 未必是 TaskNpc（辰龙"交付"），不再被 TaskNpc 类型闸误杀（2026-09-10）
                    if (data.InteractiveUnitID != st.UnitId) continue;
                }
                else
                {
                    // 无 UnitID：维持 TaskNpc 类型闸 + 名字匹配（防 Boss 站桩杂交互数据误配）
                    if (data.InteractiveUnitCommDesc.InteractType != EInteractType.TaskNpc) continue;
                    if (!NameMatch(key, AreasData.NormalizeName(EnvironmentScanner.ResolveNpcName(actor)))) continue;
                }

                var np = actor.GetActorLocation();
                return new StationResolve { Pos = np, Actor = actor };
            }
            // ② 已移除：跨章 NPC（袁守诚/戌狗等）的 known pos 会用错章节坐标
            // ③ areas.json 第三方小地图"人物"坐标兜底（社区数据，可能偏差 30-40 米；
            //    同名多地点 NPC 选离玩家最近的一处）
            var pt = AreasData.FindNearestPointByName(st.Name, new[] { "renwu" }, px, py, pz);
            if (pt != null)
                return new StationResolve { Pos = new FVector(pt.X, pt.Y, pt.Z), CoordsFallback = true };
            return null;
        }

        // 支线交互/剧情点（2026-09-04 拨浪鼓三处）：直接用 areas.json 的 zhixian 静态坐标。
        // 这类交互物同名多实例（都叫"黄风庙主角摇拨浪鼓"），实时匹配无法区分 1/2/3，
        // 而位置固定——静态坐标最省事可靠；CoordsFallback 会播"坐标可能不准"诚实提示。
        if (st.Kind == "interact")
        {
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
            if (!NameMatch(key, AreasData.NormalizeName(EnvironmentScanner.ResolveUnitName(actor, out _)))) continue;
            var p = actor.GetActorLocation();
            double dx = p.X - px, dy = p.Y - py, dz = p.Z - pz;
            double d = dx * dx + dy * dy + dz * dz;
            if (d < bestD) { bestD = d; best = actor; }
        }
        if (best != null)
        {
            var bp = best.GetActorLocation();
            RecordKnownPos(key, bp);
            A11yLog.Info($"[StoryData] 记录Boss真实位置: {st.Name} @ ({bp.X:F0},{bp.Y:F0},{bp.Z:F0})");
            return new StationResolve { Pos = bp, Actor = best, BackupPos = FindAreasPos(st.Name, new[] { "boss", "toumu" }) };
        }
        // ② 原生坐标库 Boss 首见位置（2026-08-13：见过的 Boss 统一入库，跨会话可用）
        var bNative = RebirthPointLibrary.FindBossPosByStationName(st.Name);
        if (bNative.HasValue)
        {
            A11yLog.Debug($"[StoryData] {st.Name} 用原生坐标库Boss位置");
            return new StationResolve { Pos = bNative.Value, BackupPos = FindAreasPos(st.Name, new[] { "boss", "toumu" }) };
        }
        // ③ 本会话见过真实位置（比 areas.json 准，实测位置不带"可能不准"提示）
        if (_knownPos.TryGetValue(key, out var bknown))
        {
            A11yLog.Debug($"[StoryData] {st.Name} 用本会话见过的真实位置");
            return new StationResolve { Pos = bknown, BackupPos = FindAreasPos(st.Name, new[] { "boss", "toumu" }) };
        }
        // ④ areas.json 静态坐标兜底（过时社区数据，可能偏差 40 米）
        var bp2 = AreasData.FindPointByName(st.Name, new[] { "boss", "toumu" });
        if (bp2 != null)
        {
            A11yLog.Debug($"[StoryData] {st.Name} 无存活Boss，回退areas.json坐标");
            return new StationResolve
            {
                Pos = new FVector(bp2.X, bp2.Y, bp2.Z),
                CoordsFallback = true,
                BackupPos = bNative ?? (bknown.X != 0 || bknown.Y != 0 || bknown.Z != 0 ? bknown : (FVector?)null),
            };
        }
        return null;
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
                case "navBackup": st.NavBackup = rk.Value as string ?? ""; break;
            }
        }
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
