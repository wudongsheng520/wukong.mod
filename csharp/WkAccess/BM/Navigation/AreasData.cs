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

    /// <summary>水平距离最近点（限当前地图，2026-09-03 修复跨地图误匹配）：areas.json 各区域坐标是各自地图
    /// 的空间，不分地图搜最近会把其他地图的 Boss/头目点算进来（名字解析失败触发坐标兜底时误报别的图的目标）。
    /// 取代原不限地图的 GetNearestHorizontal（已删除，防误用）。
    /// 不限高度（老行为）——需要"同层"过滤请用 GetNearestInCurrentMap。</summary>
    public static Point? GetNearestHorizontalInCurrentMap(float px, float py, ICollection<string>? categories, double maxDistMeters)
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
    /// 按地图名（关卡代号）匹配章节——最可靠（2026-08-10 修复：位置匹配受重叠 range 干扰，
    /// 实测在苍狼林-林外附近被误判为第 4 章盘丝洞）。地图名形如
    /// "/Game/00Main/Maps/HFS01/HFS01_PersistentLevel" → 关卡 token "HFS01" → areas.json code 前缀匹配。
    /// </summary>
    public static int ChapterFromMapName(string mapName)
    {
        try
        {
            if (string.IsNullOrEmpty(mapName)) return -1;
            int idx = mapName.LastIndexOf('/');
            string levelToken = idx >= 0 ? mapName.Substring(idx + 1) : mapName;
            int sep = levelToken.IndexOf('_');
            if (sep > 0) levelToken = levelToken.Substring(0, sep);
            if (levelToken.Length < 2) return -1;
            foreach (var a in _areas)
            {
                if (string.IsNullOrEmpty(a.Code)) continue;
                if (a.Code.StartsWith(levelToken, StringComparison.OrdinalIgnoreCase))
                    return ChapterFromMapId(a.Map);
            }
        }
        catch { }
        return -1;
    }

    /// <summary>按地图名（关卡代号）匹配地图编号（如 "HFM02" → 20），失败返回 -1。
    /// 逻辑与 ChapterFromMapName 相同，只是返回 map 编号（MapBoundsProvider 选地图资产用）。</summary>
    public static int MapIdFromMapName(string mapName)
    {
        try
        {
            if (string.IsNullOrEmpty(mapName)) return -1;
            int idx = mapName.LastIndexOf('/');
            string levelToken = idx >= 0 ? mapName.Substring(idx + 1) : mapName;
            int sep = levelToken.IndexOf('_');
            if (sep > 0) levelToken = levelToken.Substring(0, sep);
            if (levelToken.Length < 2) return -1;
            foreach (var a in _areas)
            {
                if (string.IsNullOrEmpty(a.Code)) continue;
                if (a.Code.StartsWith(levelToken, StringComparison.OrdinalIgnoreCase))
                    return a.Map;
            }
        }
        catch { }
        return -1;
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
