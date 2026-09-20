using System;
using System.Collections.Generic;
using System.IO;
using WkAccess.A11y;
using WkAccess.BM;

namespace WkAccess.BM.Navigation;/// <summary>
/// 地图静态数据（来自 11.17 地图 mod 的 areas.json，社区提取的完整地图数据）：
/// 22 个区域 + 地标点（Boss/头目/土地庙/打坐/药材/宝箱…），含名字与世界坐标。
/// 用途：给 ECS 枚举的怪物/土地庙 actor 匹配名字（运行时游戏表 B2D 为空，无法直接取名）。
/// 简易 JSON 解析器（net472 无 System.Text.Json，数据格式固定，手写递归下降）。
/// </summary>
public static class AreasData
{
    public class Point
    {
        public string Name = "";
        public string Category = "";
        public float X, Y, Z;
    }

    public class Area
    {
        public int Map;
        public string Code = "";   // 关卡代号（如 HFS01_PersistentLevel_C_0），章节判定用
        public float[] RangeX = new float[2];
        public float[] RangeY = new float[2];
        public float[] RangeZ = new float[2];
        public List<Point> Points = new();
    }

    static List<Area> _areas = new();
    static bool _loaded;

    /// <summary>地图编号 → 剧情章节（story.json 的 chapter 编号）。黑风山=10…花果山=98。</summary>
    static readonly Dictionary<int, int> MapToChapter = new()
    {
        { 10, 1 }, { 20, 2 }, { 25, 2 }, { 30, 3 }, { 31, 3 }, { 40, 4 }, { 50, 5 }, { 70, 5 }, { 80, 4 }, { 98, 6 },
        // 31 = 如意画轴/六六村（LYS_paintingworld_01，辰龙给药后开启，2026-09-10）
    };

    /// <summary>加载 areas.json（从 mod 目录，与 DLL 同级）。失败不阻塞。</summary>
    public static void TryLoad()
    {
        if (_loaded) return;
        try
        {
            // 与 SpatialBeep 相同的 mod 目录定位方式（BaseDirectory 是加载器目录，需拼 ModDir/ModName）
            var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
            var path = Path.Combine(modDir, "areas.json");
            if (!File.Exists(path))
            {
                A11yLog.Debug($"[AreasData] areas.json 不存在 ({path})");
                return;
            }
            var text = File.ReadAllText(path, System.Text.Encoding.UTF8);
            _areas = ParseAreas(text);
            _loaded = true;   // 2026-08-11 修复：成功才置位（失败保持 false，下次扫描自动重试，
                              // 原"先置位后加载"导致首次失败（文件未就绪等）后坐标兜底永久失效）
            A11yLog.Debug($"[AreasData] areas.json 加载完成: {_areas.Count} 区域, {CountPoints()} 点");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[AreasData] 加载失败: {ex.Message}");
        }
    }

    static int CountPoints()
    {
        int n = 0;
        foreach (var a in _areas) n += a.Points.Count;
        return n;
    }

    /// <summary>
    /// 玩家所在区域：范围匹配的全部区域中取"范围中心距玩家最近"的。
    /// （areas.json 各区域 range 大面积重叠，按 JSON 顺序取第一个会选错片区——
    /// 玩家在黑风岭却被当黄风岭/反之。中心最近 = 最聚焦的片区。）
    /// 只用 XY 平面距离（Z 多为全范围 ±999999，无区分度）。
    /// </summary>
    public static Area? FindArea(float x, float y, float z)
    {
        Area? best = null;
        double bestD = double.MaxValue;
        foreach (var a in _areas)
        {
            if (x < a.RangeX[0] || x > a.RangeX[1] ||
                y < a.RangeY[0] || y > a.RangeY[1] ||
                z < a.RangeZ[0] || z > a.RangeZ[1]) continue;
            double cx = (a.RangeX[0] + a.RangeX[1]) / 2.0 - x;
            double cy = (a.RangeY[0] + a.RangeY[1]) / 2.0 - y;
            double d = cx * cx + cy * cy;
            if (d < bestD)
            {
                bestD = d;
                best = a;
            }
        }
        return best;
    }

    /// <summary>当前地图关卡 token（如 "HFS01"）：从 CurrentMapName 提取，提取逻辑与 ChapterFromMapName 相同
    /// （兼容 "/Game/00Main/Maps/HFS01/HFS01_PersistentLevel" 与 "HFS01_PersistentLevel" 两种格式）。</summary>
    static string CurrentMapCodeToken()
    {
        var mapName = GameState.CurrentMapName;
        if (string.IsNullOrEmpty(mapName)) return "";
        try
        {
            int idx = mapName.LastIndexOf('/');
            string levelToken = idx >= 0 ? mapName.Substring(idx + 1) : mapName;
            int sep = levelToken.IndexOf('_');
            if (sep > 0) levelToken = levelToken.Substring(0, sep);
            return levelToken.Length >= 2 ? levelToken : "";
        }
        catch { return ""; }
    }

    /// <summary>当前地图内按水平距离找最近点（2026-09-03 修复跨地图误匹配）：areas.json 各区域坐标是各自地图
    /// 的空间，不分地图搜最近会把其他地图的 Boss/头目点算进来（名字解析失败触发坐标兜底时误报别的图的目标）。
    /// 取代原不限地图的 GetNearestHorizontal（已删除，防误用）。
    /// 不限高度（老行为）——需要"同层"过滤请用下面这个带 maxHeightDiffMeters 的重载。</summary>
    public static Point? GetNearestInCurrentMap(float px, float py, ICollection<string>? categories,
                                                double maxDistMeters)
        => GetNearestInCurrentMap(px, py, float.NaN, categories, maxDistMeters, 0);

    /// <summary>同上，多一个可选"同层"过滤（2026-09-17 加）：maxHeightDiffMeters &gt; 0 时，
    /// 除了水平距离，还要求 |点.Z - pz| ≤ 该值（米）——只比平面距离会让"上一层/下一层"的登记点抢先命中。
    /// 起因：八戒二战的名字被头顶 112 米的琴螂仙抢走（平面只差 17 米，老逻辑命中它就返回，
    /// 同层 22 米的【猪八戒】永远轮不到）。maxHeightDiffMeters ≤ 0 = 不限高度（老行为）。</summary>
    public static Point? GetNearestInCurrentMap(float px, float py, float pz, ICollection<string>? categories,
                                               double maxDistMeters, double maxHeightDiffMeters)
    {
        string token = CurrentMapCodeToken();
        Point? best = null;
        double bestDist = maxDistMeters * 100.0;   // 米→厘米
        double maxDz = maxHeightDiffMeters * 100.0;
        bool zFilter = maxHeightDiffMeters > 0 && !float.IsNaN(pz);
        foreach (var area in _areas)
        {
            if (!string.IsNullOrEmpty(token) && !area.Code.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                continue;                          // 只搜当前地图
            foreach (var p in area.Points)
            {
                if (categories != null && !categories.Contains(p.Category)) continue;
                if (zFilter && Math.Abs(p.Z - pz) > maxDz) continue;   // 同层过滤：上下层的登记点不算
                double dx = p.X - px, dy = p.Y - py;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = p;
                }
            }
        }
        return best;
    }

    /// <summary>地图编号 → 章节号（-1=未知）。</summary>
    public static int ChapterFromMapId(int mapId)
        => MapToChapter.TryGetValue(mapId, out var c) ? c : -1;

    /// <summary>玩家位置所在区域的章节号（FindArea → map → chapter），-1=未知。</summary>
    public static int ChapterFromPosition(float x, float y, float z)
    {
        var area = FindArea(x, y, z);
        return area == null ? -1 : ChapterFromMapId(area.Map);
    }

    /// <summary>
    /// 关卡文件名前缀 → 章节（2026-09-20 浮屠塔实机修复）。
    /// 为什么不只靠 areas.json 的 code：那张表是第三方小地图数据，**缺独立子图**——
    /// 浮屠塔在游戏里是独立关卡文件（实机日志 `Map=/Game/00Main/Maps/FTT02/FTT02_persistentlevel`），
    /// areas.json 里没有任何 FTT 条目 → "按地图名匹配"落空 → 掉进坐标兜底被大同小异的 range 框
    /// 判成第 4 章。碧水洞当年同款（areas.json code 写 BSD01、真实关卡名 BSD02），当时靠改数据补掉；
    /// 这里改成一份不依赖数据完整性的代号表兜底，取**最长的**命中前缀
    /// （`LYS_paintingworld_01` 同时命中 LYS，长的更稳）。
    /// 2026-09-20 二次修复：隐·梅山（`End_B01_PersistentLevel`）同样不在表里 → 在梅山里呼出主线菜单
    /// 被判成第 6 章花果山（实机日志 `章节判定: 关卡名[End_B01_PersistentLevel]/关卡编号[-1]/事件值[-1]`，
    /// 该图连 LevelId 都读不到、也没有章节事件，三条线索全空只能靠坐标猜）→ 补 ("End_B01", 3)。
    /// 2026-09-20 三次修复：石中境（`EndA02_PersistentLevel`）同样全空 → 在石中境里呼出主线菜单
    /// 被判成第 4 章盘丝岭（实机日志 `章节判定: 关卡名[EndA02_PersistentLevel]/关卡编号[61]/事件值[-1]`
    /// 全认不出 → 坐标兜底落进盘丝岭 range）→ 补 ("EndA02", 6)。
    /// End_A02 = 石中境 = 结局场地（关卡里只有两只实体：`TAMER_mgd_yuan`=石猿 与 `TAMER_mgd_jsds`=大圣残躯，
    /// 外加 EndA02_Seq_Cpt020/030/040 三段结局剧情），游戏里的终局之战就在这儿，算第 6 章（未竟）。
    /// 教训：这张表要按"日志里出现过的所有地图名"核一遍，别只补手里正在看的那张图。
    /// </summary>
    static readonly (string Token, int Chapter)[] LevelTokenToChapter =
    {
        ("HFS", 1),
        ("HFM_DuJiaoXian", 2), ("HFM", 2),
        ("LYS", 3), ("FTT", 3),   // FTT = 浮屠塔/浮屠界（小西天的独立子图，areas.json 未登记）
        ("End_B01", 3),           // End_B01 = 隐·梅山（浮屠塔画卷进的独立图，实机 2026-09-20；story.json 的「支线8·隐梅山」挂第 3 章）
        ("PSD", 4), ("ZYS", 4),
        ("HYS", 5), ("BSD", 5),   // BSD = 碧水洞（火焰山隐藏图，code 写 BSD01/BSD02 都能认）
        ("BYS", 6), ("EndA02", 6),// EndA02 = 石中境（结局场地：石猿 + 大圣残躯，实机 2026-09-20）
    };

    /// <summary>
    /// 按地图名（关卡文件名）匹配章节——最可靠（2026-08-10 修复：位置匹配受重叠 range 干扰，
    /// 实测在苍狼林-林外附近被误判为第 4 章盘丝洞）。地图名形如
    /// "/Game/00Main/Maps/HFS01/HFS01_PersistentLevel"。
    /// ① 关卡代号表（LevelTokenToChapter，含 areas.json 未登记的独立子图：浮屠塔 FTT02 / 隐·梅山 End_B01 —— 2026-09-20）；
    /// ② areas.json code 最长公共前缀（老逻辑，改成最长前缀：旧写法先把关卡名截到第一个下划线，
    ///    "HFM_DuJiaoXian_…" 被截成 "HFM" 从而命中黄风岭主图，同名次子图会串）。
    /// </summary>
    public static int ChapterFromMapName(string mapName)
    {
        try
        {
            if (string.IsNullOrEmpty(mapName)) return -1;
            int idx = mapName.LastIndexOf('/');
            string levelFile = idx >= 0 ? mapName.Substring(idx + 1) : mapName;
            if (levelFile.Length < 2) return -1;

            int bestCh = -1, bestLen = 0;
            foreach (var (token, chapter) in LevelTokenToChapter)
            {
                if (token.Length <= bestLen) continue;
                if (!levelFile.StartsWith(token, StringComparison.OrdinalIgnoreCase)) continue;
                bestLen = token.Length;
                bestCh = chapter;
            }
            if (bestCh > 0) return bestCh;

            foreach (var a in _areas)
            {
                if (string.IsNullOrEmpty(a.Code)) continue;
                int n = CommonPrefixLen(levelFile, a.Code);
                if (n < 3 || n <= bestLen) continue;
                bestLen = n;
                bestCh = ChapterFromMapId(a.Map);
            }
            if (bestCh > 0) return bestCh;
        }
        catch { }
        return -1;
    }

    /// <summary>按地图名（关卡名）匹配地图编号（如 ".../HYS01/HYS_PersistentLevel" → 50），失败返回 -1。
    /// 2026-09-18 改为"最长公共前缀"：老写法先把关卡名截到第一个下划线（"HFM_DuJiaoXian_PersistentLevel"
    /// → "HFM"），再按前缀取**第一个**命中，于是斯哈里国(HFM_DuJiaoXian…, map=25) 被判成黄风岭(20)。
    /// 现在拿完整关卡名和各图 code 比公共前缀长度，最长的赢：HYS_PersistentLevel→HYS_PersistentLevel_C_1_1(50)、
    /// HFM_DuJiaoXian_PersistentLevel→HFM_DuJiaoXian_Persist_C_0(25)。</summary>
    public static int MapIdFromMapName(string mapName)
    {
        try
        {
            if (string.IsNullOrEmpty(mapName)) return -1;
            int idx = mapName.LastIndexOf('/');
            string levelFile = idx >= 0 ? mapName.Substring(idx + 1) : mapName;
            if (levelFile.Length < 2) return -1;
            int bestMap = -1, bestLen = 0;
            foreach (var a in _areas)
            {
                if (string.IsNullOrEmpty(a.Code)) continue;
                int n = CommonPrefixLen(levelFile, a.Code);
                if (n < 2) continue;   // 至少两个字符才认（HYS/HFM…），防单字符乱配
                if (n > bestLen) { bestLen = n; bestMap = a.Map; }
            }
            return bestMap;
        }
        catch { }
        return -1;
    }

    /// <summary>公共前缀长度（忽略大小写；关卡名在不同平台大小写写法不一致）。</summary>
    static int CommonPrefixLen(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length), i = 0;
        while (i < n && char.ToUpperInvariant(a[i]) == char.ToUpperInvariant(b[i])) i++;
        return i;
    }

    /// <summary>
    /// 这个名字的点在 areas.json 里登记属于哪张地图（同图判定用，2026-09-18）。
    /// 关键：**按点名**找归属，不按坐标范围——第 5 章火焰山(50) 与碧水洞(70) 的坐标范围大面积重叠
    /// （碧水洞-水火道 (96268,-68920) 离火焰山灰铜战车那一片只有 100 多米），按范围判归属必然串图。
    /// 匹配顺序：整名 → 站名最后一段 → 点名以该段结尾；再用坐标就近（≤300 米）确认，
    /// 避免"打坐点/宝箱"这类同名点把别的图带进来。
    /// 命中多张图时：含 preferMapId（当前图）就按当前图算，否则只有唯一一张才算，仍不唯一返回 -1（交给上层兜底）。
    /// </summary>
    public static int MapIdOfRegisteredPoint(string name, float x, float y, float z, int preferMapId)
    {
        try
        {
            var key = NormalizeName(name);
            if (key.Length == 0) return -1;
            string seg = key;
            int cut = key.LastIndexOf('·');
            if (cut >= 0 && cut < key.Length - 1) seg = key.Substring(cut + 1);

            var near = new List<int>();    // 名字命中 + 坐标就近（强证据）
            var named = new List<int>();   // 仅名字命中（弱证据）
            foreach (var a in _areas)
            {
                foreach (var p in a.Points)
                {
                    var pn = NormalizeName(p.Name);
                    bool hit = pn == key || pn == seg || (seg.Length >= 2 && pn.EndsWith(seg, StringComparison.Ordinal));
                    if (!hit) continue;
                    if (!named.Contains(a.Map)) named.Add(a.Map);
                    double dx = p.X - x, dy = p.Y - y;
                    if (Math.Sqrt(dx * dx + dy * dy) <= 30000.0 && !near.Contains(a.Map)) near.Add(a.Map);
                }
            }
            if (near.Count > 0) return PickMap(near, preferMapId);
            if (named.Count > 0) return PickMap(named, preferMapId);
        }
        catch { }
        return -1;
    }

    /// <summary>候选地图集合里定夺：含当前图 → 当前图；否则唯一一张才算；多张各执一词 → -1。</summary>
    static int PickMap(List<int> candidates, int preferMapId)
    {
        if (preferMapId > 0 && candidates.Contains(preferMapId)) return preferMapId;
        return candidates.Count == 1 ? candidates[0] : -1;
    }

    /// <summary>名字归一化：去掉空白、" - "与"·"等价、剥掉括号注释（areas.json 条目带
    /// 「（酒猪）」「（任务1）」等说明，站点名是干净的，不剥对不上，2026-08-31 黄袍员外实锤）。</summary>
    public static string NormalizeName(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        bool inParen = false;   // 是否在括号里：括号里的注释（酒猪/任务1…）整个跳过
        foreach (var ch in s)
        {
            if (ch == '(' || ch == '（') { inParen = true; continue; }
            if (ch == ')' || ch == '）') { inParen = false; continue; }
            if (inParen) continue;   // 括号内的字，跳过
            if (char.IsWhiteSpace(ch)) continue;
            sb.Append(ch is '-' or '－' ? '·' : ch);
        }
        return sb.ToString();
    }

    /// <summary>去掉名字里的分隔符（·、-、－）。只给 areas.json 精确匹配用：第三方小地图数据
    /// 有的写"沙门村-村口"、有的写"斯哈里国沙门关"（不带连字符），站点名统一带"-"；
    /// NormalizeName 已把"-"转"·"，这里再剥掉"·"两边就对齐。不能改 NormalizeName 本身——
    /// NameMatch / RebirthPointLibrary 要靠"·"做区域前缀容错（"苍狼林-林外" vs 游戏短名"林外"）。</summary>
    static string RemoveSep(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch == '·' || ch == '-' || ch == '－') continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }
    /// 2026-08-10 修复：原只搜"当前位置所在区域"，但 areas.json 各区域 range 大面积重叠，
    /// 林外（X≈2986）附近会被误判为盘丝洞区域 → 黑风山的庙找不到 → 改全图搜（全名唯一不串）。
    /// </summary>
    public static Point? FindPointByName(string name, ICollection<string>? categories)
    {
        var key = NormalizeName(name);
        var keyNoSep = RemoveSep(key);
        foreach (var area in _areas)
        {
            foreach (var p in area.Points)
            {
                if (categories != null && !categories.Contains(p.Category)) continue;
                var pn = NormalizeName(p.Name);
                if (pn == key || RemoveSep(pn) == keyNoSep) return p;
            }
        }
        return null;
    }

    /// <summary>按归一化名找最近的点（同名多地点 NPC 用：选离玩家最近的一处。
    /// 不能用 FindPointByName——它返回"首条命中"，葫芦仙人/马哥跨章同名，首条会是别的章）。
    /// 找不到返回 null。</summary>
    public static Point? FindNearestPointByName(string name, ICollection<string>? categories, float px, float py, float pz)
    {
        var key = NormalizeName(name);
        var keyNoSep = RemoveSep(key);
        Point? best = null;
        double bestD = double.MaxValue;
        foreach (var area in _areas)
        {
            foreach (var p in area.Points)
            {
                if (categories != null && !categories.Contains(p.Category)) continue;
                var pn = NormalizeName(p.Name);
                if (pn != key && RemoveSep(pn) != keyNoSep) continue;
                double dx = p.X - px, dy = p.Y - py, dz = p.Z - pz;
                double d = dx * dx + dy * dy + dz * dz;
                if (d < bestD) { bestD = d; best = p; }
            }
        }
        return best;
    }

    // ── 简易 JSON 解析（仅支持本文件结构）────────────────────

    static List<Area> ParseAreas(string text)
    {
        var list = new List<Area>();
        var p = new JsonParser(text);
        var arr = p.ParseArray();
        foreach (var obj in arr)
        {
            if (obj is not Dictionary<string, object> od) continue;
            var area = new Area();
            foreach (var kv in od)
            {
                switch (kv.Key)
                {
                    case "map": area.Map = (int)ToLong(kv.Value); break;
                    case "code": area.Code = kv.Value as string ?? ""; break;
                    case "range_x": SetRange(area.RangeX, kv.Value); break;
                    case "range_y": SetRange(area.RangeY, kv.Value); break;
                    case "range_z": SetRange(area.RangeZ, kv.Value); break;
                    case "points":
                        if (kv.Value is List<object> pts)
                        {
                            foreach (var pv in pts)
                            {
                                if (pv is not Dictionary<string, object> pd) continue;
                                var pt = new Point();
                                foreach (var pk in pd)
                                {
                                    switch (pk.Key)
                                    {
                                        case "name": pt.Name = pk.Value as string ?? ""; break;
                                        case "category": pt.Category = pk.Value as string ?? ""; break;
                                        case "x": pt.X = ToFloat(pk.Value); break;
                                        case "y": pt.Y = ToFloat(pk.Value); break;
                                        case "z": pt.Z = ToFloat(pk.Value); break;
                                    }
                                }
                                area.Points.Add(pt);
                            }
                        }
                        break;
                }
            }
            list.Add(area);
        }
        return list;
    }

    static void SetRange(float[] dest, object value)
    {
        if (value is List<object> arr && arr.Count >= 2)
        {
            dest[0] = ToFloat(arr[0]);
            dest[1] = ToFloat(arr[1]);
        }
    }

    static float ToFloat(object v)
    {
        if (v is long l) return l;
        if (v is double d) return (float)d;
        if (v is int i) return i;
        return 0f;
    }

    static long ToLong(object v)
    {
        if (v is long l) return l;
        if (v is double d) return (long)d;
        if (v is int i) return i;
        return 0;
    }

    /// <summary>递归下降 JSON 解析器（对象→Dictionary, 数组→List, 字符串/数字/布尔）。StoryData 复用。</summary>
    internal class JsonParser
    {
        readonly string _s;
        int _i;

        public JsonParser(string s) { _s = s; }

        public List<object> ParseArray()
        {
            SkipWs();
            Expect('[');
            var list = new List<object>();
            SkipWs();
            if (Peek() == ']') { _i++; return list; }
            while (true)
            {
                list.Add(ParseValue());
                SkipWs();
                char c = Next();
                if (c == ']') break;
                if (c != ',') throw new Exception($"JSON 数组预期逗号, 位置 {_i}");
            }
            return list;
        }

        object ParseValue()
        {
            SkipWs();
            char c = Peek();
            if (c == '{') return ParseObject();
            if (c == '[') return ParseArray();
            if (c == '"') return ParseString();
            if (c == 't' || c == 'f') return ParseBool();
            return ParseNumber();
        }

        bool ParseBool()
        {
            if (_s.IndexOf("true", _i, StringComparison.Ordinal) == _i) { _i += 4; return true; }
            if (_s.IndexOf("false", _i, StringComparison.Ordinal) == _i) { _i += 5; return false; }
            throw new Exception($"JSON 预期布尔值, 位置 {_i}");
        }

        Dictionary<string, object> ParseObject()
        {
            Expect('{');
            var obj = new Dictionary<string, object>();
            SkipWs();
            if (Peek() == '}') { _i++; return obj; }
            while (true)
            {
                SkipWs();
                var key = ParseString();
                SkipWs();
                Expect(':');
                obj[key] = ParseValue();
                SkipWs();
                char c = Next();
                if (c == '}') break;
                if (c != ',') throw new Exception($"JSON 对象预期逗号, 位置 {_i}");
            }
            return obj;
        }

        string ParseString()
        {
            Expect('"');
            var sb = new System.Text.StringBuilder();
            while (true)
            {
                char c = Next();
                if (c == '"') break;
                if (c == '\\')
                {
                    char e = Next();
                    sb.Append(e switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        'u' => ParseUnicode(),
                        _ => e,
                    });
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        char ParseUnicode()
        {
            int code = Convert.ToInt32(_s.Substring(_i, 4), 16);
            _i += 4;
            return (char)code;
        }

        object ParseNumber()
        {
            int start = _i;
            while (_i < _s.Length && "-+.0123456789eE".IndexOf(_s[_i]) >= 0) _i++;
            var t = _s.Substring(start, _i - start);
            if (t.Contains(".") || t.Contains("e") || t.Contains("E")) return double.Parse(t, System.Globalization.CultureInfo.InvariantCulture);
            return long.Parse(t);
        }

        void SkipWs() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
        char Peek() { if (_i >= _s.Length) throw new Exception("JSON 意外结束"); return _s[_i]; }
        char Next() { char c = Peek(); _i++; return c; }
        void Expect(char c) { if (Next() != c) throw new Exception($"JSON 预期 '{c}', 位置 {_i}"); }
    }
}
