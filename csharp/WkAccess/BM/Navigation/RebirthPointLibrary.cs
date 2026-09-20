using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 土地庙原生坐标库（2026-08-13）：
/// 游戏全局表（BGW_GameDB.GetAllRebirthPointDesc，protobuf，启动即全量）提供跨场景 ID→名字/MapID 索引；
/// 世界坐标不在全局表里（反编译实锤：FUStRebirthPointDesc 无坐标字段），只在场景 actor 上——
/// 场景加载时轮询枚举全部土地庙（BGURebirthPointBase，与建筑扫描同源），提取
/// ConfigID + BUC_RebirthPointData.RebirthPointRebirthTrans（游戏原生精确坐标）入库。
/// 持久化 game-coords.json（跨会话累积）：剧情导航站点解析（StoryData）兜底链第 2 层，
/// 取代 areas.json 社区坐标（实测偏差 30-40 米）。
/// 收集（2026-08-21 优化）：土地庙静态，走"进图/传送落地事件即时收集 + 60 秒兜底"
/// （SceneMonitor 地图事件 → NotifySceneReady；OnTick → PollCollect）；Boss/精英首见位置
/// 20 秒定期收集。全部方法仅游戏线程使用，无需加锁。
/// </summary>
public static class RebirthPointLibrary
{
    public class Entry
    {
        public string Name = "";     // 游戏 DB 名（与行旅图同源）
        public int MapId;            // 所属地图（FUStRebirthPointDesc.MapID）
        public FVector? Pos;         // 原生坐标（该地图被游览过才有）；null=未收集
    }

    /// <summary>ConfigID → 条目（ID 是全局唯一 key，比名字稳）。</summary>
    static readonly Dictionary<int, Entry> _byId = new();
    /// <summary>归一化游戏名 → ConfigID（站名匹配用；同名字不同地图取最近一次）。</summary>
    static readonly Dictionary<string, int> _idByName = new();
    /// <summary>Boss/精英首见位置（2026-08-13）：归一化名 → 位置。Boss 无 ConfigID 全局表，
    /// 只能现场见过时记录（首见位置≈出生点附近）。</summary>
    static readonly Dictionary<string, FVector> _bossPos = new();
    static readonly object Lock = new();
    static long _lastSaveMs;
    static long _lastCollectMs;
    static long _lastBossCollectMs;
    static bool _globalTableOk;

    static string DataPath => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "game-coords.json");

    // ── 生命周期 ──

    /// <summary>mod 启动时加载历史坐标（跨会话累积）。</summary>
    public static void TryLoad()
    {
        try
        {
            if (!File.Exists(DataPath)) return;
            var text = File.ReadAllText(DataPath, System.Text.Encoding.UTF8);
            var p = new AreasData.JsonParser(text);
            var arr = p.ParseArray();
            int n = 0;
            foreach (var obj in arr)
            {
                if (obj is not Dictionary<string, object> od) continue;
                int id = 0; string name = ""; double x = 0, y = 0, z = 0; int mapId = 0; string t = "shrine";
                foreach (var kv in od)
                {
                    switch (kv.Key)
                    {
                        case "id": id = (int)Num(kv.Value); break;
                        case "name": name = kv.Value as string ?? ""; break;
                        case "map": mapId = (int)Num(kv.Value); break;
                        case "x": x = Num(kv.Value); break;
                        case "y": y = Num(kv.Value); break;
                        case "z": z = Num(kv.Value); break;
                        case "t": t = kv.Value as string ?? "shrine"; break;
                    }
                }
                if (name == "") continue;
                // 原点脏数据不入库（2026-09-19 王灵官）：没出生的占位 Boss 单位挂在 (0,0,0)，
                // 早期版本把它的"首见位置"存进了 game-coords.json，导航直接指向全世界原点。
                if (!IsValidPos(new FVector((float)x, (float)y, (float)z))) continue;
                if (t == "boss")
                {
                    _bossPos[AreasData.NormalizeName(name)] = new FVector((float)x, (float)y, (float)z);
                    n++;
                    continue;
                }
                if (id <= 0) continue;
                _byId[id] = new Entry { Name = name, MapId = mapId, Pos = new FVector((float)x, (float)y, (float)z) };
                _idByName[AreasData.NormalizeName(name)] = id;
                n++;
            }
            if (n > 0) A11yLog.Info($"[RebirthPointLibrary] 原生坐标加载: {n} 个土地庙");
            SeedFromOfficialCoords();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[RebirthPointLibrary] 加载失败: {ex.Message}");
        }
    }

    // ── 官方坐标种子（2026-08-26）：shrine-coords.bundled.json，从游戏 pak 官方表
    // 链路：RebirthPointPosDesc（庙ID→2D地图坐标 PosX/PosY + MapSpriteId）→
    //       MapSpriteConfigDesc（MapSpriteId→Scale/XOffset/YOffset）逆变换出世界坐标。
    // 与旧版（TBShrineShowNpcConfigDesc 的 WolrdLocationGen = NPC 展示位，离真庙 23m~1171m）
    // 不同，逆变换坐标是土地庙图标位，实测 0.0m~0.7m 精确命中庙本体 actor（见 tools/PakPeek/gen_shrine_seed.py）。
    // 与 story-coords 同哲学：只补空位、不覆盖实测——进过图后场景 actor 的
    // RebirthPointRebirthTrans（原生精确坐标）自动覆盖，官方值只是"没去过也知道在哪"。
    // 静态数据每次启动重种，不写持久化（Save 跳过无名条目）。
    static bool _officialSeeded;
    static void SeedFromOfficialCoords()
    {
        if (_officialSeeded) return;
        _officialSeeded = true;
        try
        {
            var path = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "shrine-coords.bundled.json");
            if (!File.Exists(path)) return;
            var text = File.ReadAllText(path, System.Text.Encoding.UTF8);
            var p = new AreasData.JsonParser(text);
            var arr = p.ParseArray();
            int n = 0;
            foreach (var obj in arr)
            {
                if (obj is not Dictionary<string, object> od) continue;
                int id = 0; double x = 0, y = 0, z = 0;
                foreach (var kv in od)
                {
                    switch (kv.Key)
                    {
                        case "k": id = (int)Num(kv.Value); break;
                        case "v":
                            var sp = (kv.Value as string ?? "").Split(',');
                            if (sp.Length >= 3)
                            {
                                double.TryParse(sp[0], out x);
                                double.TryParse(sp[1], out y);
                                double.TryParse(sp[2], out z);
                            }
                            break;
                    }
                }
                if (id <= 0) continue;
                if (!_byId.TryGetValue(id, out var e)) { e = new Entry(); _byId[id] = e; }
                if (e.Pos != null) continue;   // 只补空位：实测/历史坐标优先
                e.Pos = new FVector((float)x, (float)y, (float)z);
                n++;
            }
            if (n > 0) A11yLog.Info($"[RebirthPointLibrary] 官方坐标种子: {n} 个土地庙");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[RebirthPointLibrary] 官方坐标种子失败: {ex.Message}");
        }
    }

    /// <summary>落盘（5 秒防抖；mod 卸载时 force=true 兜底保存）。</summary>
    public static void Save(bool force = false)
    {
        long now = Environment.TickCount;
        if (!force && now - _lastSaveMs < 5000) return;
        _lastSaveMs = now;
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("[\n");
            bool first = true;
            foreach (var kv in _byId)
            {
                var e = kv.Value;
                if (e.Pos == null) continue;
                if (e.Name == "") continue;   // 官方种子条目（无名）不入持久化：每次启动从 bundled 重种
                if (!first) sb.Append(",\n");
                first = false;
                var pos = e.Pos.Value;
                sb.Append("  {\"id\":").Append(kv.Key).Append(",\"name\":\"")
                  .Append(e.Name.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\",\"map\":")
                  .Append(e.MapId).Append(",\"x\":")
                  .Append(pos.X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"y\":")
                  .Append(pos.Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"z\":")
                  .Append(pos.Z.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append('}');
            }
            // Boss/精英条目（无 ID，t="boss"）
            foreach (var kv in _bossPos)
            {
                if (!first) sb.Append(",\n");
                first = false;
                var pos = kv.Value;
                sb.Append("  {\"id\":0,\"name\":\"")
                  .Append(kv.Key.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\",\"map\":0,\"t\":\"boss\",\"x\":")
                  .Append(pos.X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"y\":")
                  .Append(pos.Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"z\":")
                  .Append(pos.Z.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append('}');
            }
            sb.Append("\n]\n");
            File.WriteAllText(DataPath, sb.ToString(), System.Text.Encoding.UTF8);
            A11yLog.Debug($"[RebirthPointLibrary] 原生坐标已保存: {_byId.Count} 庙 + {_bossPos.Count} Boss");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[RebirthPointLibrary] 保存失败: {ex.Message}");
        }
    }

    // ── 收集（游戏线程调用，2 秒节流）──

    /// <summary>SceneMonitor.OnTick 钩子：低频兜底（2026-08-21 优化：原每 2 秒全图扫一遍
    /// 土地庙——庙是静态物体不会挪窝，纯属白干，是 mod 第二大常驻开销。改为：进图/传送落地
    /// 事件即时收集（NotifySceneReady）+ 60 秒兜底；Boss 首见位置仍 20 秒定期收集
    /// （Boss 会活动，首见位置要趁早记，20 秒足够在开打前入库）。</summary>
    public static void PollCollect()
    {
        long now = Environment.TickCount;
        TryCollectBosses(now);
        if (now - _lastCollectMs < 60000) return;
        _lastCollectMs = now;
        try
        {
            CollectShrines();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[RebirthPointLibrary] 收集异常: {ex.Message}");
        }
    }

    /// <summary>进图/传送落地即时收集（SceneMonitor 地图事件调用，2026-08-21）：
    /// 重置 60 秒兜底计时并立刻扫当前场景土地庙；Boss 首见位置也顺带补一次。</summary>
    public static void NotifySceneReady()
    {
        _lastCollectMs = Environment.TickCount;
        try
        {
            CollectShrines();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[RebirthPointLibrary] 场景就绪收集异常: {ex.Message}");
        }
        TryCollectBosses(Environment.TickCount);
    }

    static void CollectShrines()
    {
        bool changed = false;

        // ① 全局表：全量 ID→名字/MapID（跨场景索引；GameDB 数据就绪后每次只构建一次）
        if (!_globalTableOk)
        {
            try
            {
                var all = b1.BGW_GameDB.GetAllRebirthPointDesc();
                if (all != null && all.Count > 0)
                {
                    foreach (var kv in all)
                    {
                        var d = kv.Value;
                        if (d == null) continue;
                        var nm = ResolveName(kv.Key);   // 本地化键 → 中文（如"下层"）
                        if (!_byId.TryGetValue(kv.Key, out var e))
                        {
                            e = new Entry { Name = nm, MapId = d.MapID };
                            _byId[kv.Key] = e;
                            changed = true;
                        }
                        else
                        {
                            if (nm != "" && nm != e.Name) { e.Name = nm; changed = true; }   // 覆盖旧原始键
                            if (e.MapId == 0) e.MapId = d.MapID;
                        }
                        if (nm != "") _idByName[AreasData.NormalizeName(nm)] = kv.Key;
                    }
                    _globalTableOk = true;
                    A11yLog.Info($"[RebirthPointLibrary] 全局表加载: {all.Count} 个土地庙");
                    SeedFromStoryCoords();
                }
            }
            catch (Exception ex)
            {
                A11yLog.Debug($"[RebirthPointLibrary] 全局表暂不可用: {ex.Message}");
            }
        }

        // ② 当前场景土地庙 actor → 原生坐标（RebirthPointRebirthTrans，游戏数据组件，比 actor 位置更准）
        foreach (var actor in WorldEntityScanner.GetLandmarkActors(cached: true))
        {
            if (actor == null || actor.IsDestroyed) continue;
            try
            {
                var rp = BGU_DataUtil.GetReadOnlyData<BUC_RebirthPointData>(actor);
                if (rp == null || rp.RebirthPointConfigID <= 0) continue;
                var t = rp.RebirthPointRebirthTrans;
                if (t == null) continue;
                var pos = t.Translation;
                if (_byId.TryGetValue(rp.RebirthPointConfigID, out var e))
                {
                    if (e.Pos != null &&
                        Math.Abs(e.Pos.Value.X - pos.X) < 100 &&
                        Math.Abs(e.Pos.Value.Y - pos.Y) < 100 &&
                        Math.Abs(e.Pos.Value.Z - pos.Z) < 100) continue;   // 未变
                    e.Pos = pos;
                }
                else
                {
                    e = new Entry { Name = ResolveName(rp.RebirthPointConfigID), Pos = pos };
                    _byId[rp.RebirthPointConfigID] = e;
                    var nm = AreasData.NormalizeName(e.Name);
                    if (nm != "") _idByName[nm] = rp.RebirthPointConfigID;
                }
                changed = true;
            }
            catch { }
        }

        if (changed) Save();
    }

    /// <summary>Boss/精英首见位置收集（独立于土地庙：20 秒节流，SceneMonitor.OnTick 驱动）。
    /// 2026-08-21：从 CollectShrines 拆出——土地庙改事件驱动后，Boss 收集仍需低频常驻
    /// （Boss 可能在中途剧情后刷新，没有地图事件可挂）。</summary>
    static void TryCollectBosses(long now)
    {
        if (now - _lastBossCollectMs < 20000) return;
        _lastBossCollectMs = now;
        try
        {
            bool bossChanged = false;
            foreach (var actor in WorldEntityScanner.GetEnemyActors(cached: true))
            {
                if (actor == null || actor.IsDestroyed) continue;
                try
                {
                    var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
                    if (bar == null) continue;
                    if (bar.BarType != BtlShare.EBGUBloodBarType.BossBar &&
                        bar.BarType != BtlShare.EBGUBloodBarType.EliteBar) continue;
                    var nm = AreasData.NormalizeName(EnemyTracker.ResolveEnemyName(actor));
                    if (nm == "") continue;
                    if (_bossPos.ContainsKey(nm)) continue;   // 只记首见
                    // 原点占位单位（没出生的 Boss 挂在 (0,0,0)）不记：记了等于把该 Boss 的
                    // 坐标钉在全世界原点，之后菜单一直报"一千多米"（2026-09-19 王灵官实测）
                    if (!IsValidPos(actor.GetActorLocation())) continue;
                    _bossPos[nm] = actor.GetActorLocation();
                    bossChanged = true;
                    A11yLog.Debug($"[RebirthPointLibrary] 记录Boss首见位置: {nm}");
                }
                catch { }
            }
            if (bossChanged) Save();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[RebirthPointLibrary] Boss 收集异常: {ex.Message}");
        }
    }

    static string ResolveName(int id)
    {
        try
        {
            var d = b1.BGW_GameDB.GetRebirthPointDesc(id);
            if (d != null && !string.IsNullOrEmpty(d.Name))
            {
                var resolved = B1WidgetResolvers.ResolveFText(d.Name);
                if (!string.IsNullOrEmpty(resolved)) return resolved;
                return d.Name;   // 解析失败回退原始键
            }
        }
        catch { }
        return "";
    }

    // ── 查询（任意线程，只读）──

    /// <summary>
    /// 种子迁移（一次）：把 story-coords.json 的历史实测坐标按名字匹配进原生库——
    /// 未游览过的地图也能立即有坐标（旧坐标学习成果不浪费）。只补空位，不覆盖场景实测。
    /// </summary>
    static bool _seeded;
    static void SeedFromStoryCoords()
    {
        if (_seeded) return;
        _seeded = true;
        try
        {
            var path = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "story-coords.json");
            if (!File.Exists(path)) return;
            var text = File.ReadAllText(path, System.Text.Encoding.UTF8);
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
                if (!IsValidPos(new FVector((float)x, (float)y, (float)z))) continue;   // 原点脏数据不迁移
                // 先试土地庙（ID 索引），再试 Boss（名字索引）
                if (_idByName.TryGetValue(AreasData.NormalizeName(name), out int id))
                {
                    if (_byId.TryGetValue(id, out var e) && e.Pos != null) continue;   // 只补空位
                    e.Pos = new FVector((float)x, (float)y, (float)z);
                    n++;
                }
                else if (!_bossPos.ContainsKey(AreasData.NormalizeName(name)))
                {
                    _bossPos[AreasData.NormalizeName(name)] = new FVector((float)x, (float)y, (float)z);
                    n++;
                }
            }
            if (n > 0)
            {
                A11yLog.Info($"[RebirthPointLibrary] story-coords 种子迁移: {n} 个");
                Save();
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[RebirthPointLibrary] 种子迁移失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 按剧情站名查该土地庙"属于哪张地图"（原生 FUStRebirthPointDesc.MapID，权威；同图判定用，2026-09-18）。
    /// 站名常带区域前缀（"灰烬林-春秋寨" vs 游戏名"春秋寨"）：先整名匹配，再取最后一段匹配
    /// （与 FindPosByStationName 同思路）。返回 -1 = 查不到（不是土地庙 / 名字对不上）。
    /// 注意：只认土地庙，Boss 首见位置库（_bossPos）没有地图信息。
    /// </summary>
    public static int FindMapIdByStationName(string stationName)
    {
        try
        {
            var key = AreasData.NormalizeName(stationName);
            if (key.Length == 0) return -1;
            if (TryGetMapIdByName(key, out int mapId)) return mapId;
            int idx = key.LastIndexOf('·');
            if (idx >= 0 && idx < key.Length - 1 && TryGetMapIdByName(key.Substring(idx + 1), out mapId)) return mapId;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[RebirthPointLibrary] 查地图编号异常: {ex.Message}");
        }
        return -1;
    }

    /// <summary>归一化名 → MapID（查不到或 MapID=0 都算没有）。</summary>
    static bool TryGetMapIdByName(string normalizedName, out int mapId)
    {
        mapId = -1;
        if (!_idByName.TryGetValue(normalizedName, out int id)) return false;
        if (!_byId.TryGetValue(id, out var e) || e.MapId <= 0) return false;
        mapId = e.MapId;
        return true;
    }

    /// <summary>
    /// 按 Boss/精英站名查原生坐标（2026-08-13）：Boss 无 ConfigID 表，走首见位置库。
    /// 返回 null = 该 Boss 还没见过（未收集）。名字匹配与 StoryData.NameMatch 同思路（最后一段）。
    /// </summary>
    public static FVector? FindBossPosByStationName(string stationName)
    {
        var key = AreasData.NormalizeName(stationName);
        // 原点坐标一律当"没见过"（2026-09-19 王灵官）：内存里若还留着历史脏数据，
        // 放它出去就是导航到全世界原点（菜单报一千多米）
        if (_bossPos.TryGetValue(key, out var pos) && IsValidPos(pos)) return pos;
        int idx = key.LastIndexOf('·');
        if (idx >= 0 && idx < key.Length - 1 && _bossPos.TryGetValue(key.Substring(idx + 1), out pos) && IsValidPos(pos)) return pos;
        return null;
    }

    /// <summary>坐标是否有效（2026-09-19）：世界原点附近 = 没出生的占位单位 / 取位置失败。
    /// 全库统一门槛，任何一处（加载/收集/迁移/查询）都不放原点坐标出去。</summary>
    static bool IsValidPos(FVector p)
        => System.Math.Abs(p.X) + System.Math.Abs(p.Y) + System.Math.Abs(p.Z) > 100f;

    /// <summary>按剧情站名查原生坐标（站名最后一段与游戏名一致即匹配，与 StoryData.NameMatch 同思路）。
    /// 返回 null = 该站坐标还没收集到（地图没游览过）。</summary>
    public static FVector? FindPosByStationName(string stationName)
    {
        var key = AreasData.NormalizeName(stationName);
        if (_idByName.TryGetValue(key, out int id))
        {
            if (_byId.TryGetValue(id, out var e) && e.Pos != null && IsValidPos(e.Pos.Value)) return e.Pos;
            return null;
        }
        // 站名带区域前缀（如"苍狼林-林外"）：最后一段匹配
        int idx = key.LastIndexOf('·');
        if (idx >= 0 && idx < key.Length - 1 && _idByName.TryGetValue(key.Substring(idx + 1), out id))
        {
            if (_byId.TryGetValue(id, out var e) && e.Pos != null && IsValidPos(e.Pos.Value)) return e.Pos;
        }
        return null;
    }

    static long Num(object v)
    {
        if (v is long l) return l;
        if (v is double d) return (long)d;
        if (v is int i) return i;
        return 0;
    }
}
