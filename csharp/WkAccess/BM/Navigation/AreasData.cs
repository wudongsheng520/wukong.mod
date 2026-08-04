using System;
using System.Collections.Generic;
using System.IO;
using WkAccess.A11y;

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
        public int Id, Map;
        public string Name = "";
        public float[] RangeX = new float[2];
        public float[] RangeY = new float[2];
        public float[] RangeZ = new float[2];
        public List<Point> Points = new();
    }

    static List<Area> _areas = new();
    static bool _loaded;
    static readonly Dictionary<string, string> CategoryNames = new()
    {
        { "teleport",  "土地庙" },
        { "dazuo",     "打坐点" },
        { "boss",      "Boss" },
        { "toumu",     "头目" },
        { "baoxiang",  "宝箱" },
        { "yaocai",    "药材" },
    };

    /// <summary>加载 areas.json（从 mod 目录，与 DLL 同级）。失败不阻塞。</summary>
    public static void TryLoad()
    {
        if (_loaded) return;
        _loaded = true;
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

    /// <summary>玩家所在区域（range 匹配），null=未找到。</summary>
    public static Area? FindArea(float x, float y, float z)
    {
        foreach (var a in _areas)
        {
            if (x >= a.RangeX[0] && x <= a.RangeX[1] &&
                y >= a.RangeY[0] && y <= a.RangeY[1] &&
                z >= a.RangeZ[0] && z <= a.RangeZ[1])
                return a;
        }
        return null;
    }

    /// <summary>在指定类别点中找距离最近的点（含名字/坐标），maxDist 米内。只扫玩家所在区域。</summary>
    public static Point? GetNearest(float px, float py, float pz, ICollection<string>? categories, double maxDistMeters)
    {
        Point? best = null;
        double bestDist = maxDistMeters * 100.0;   // 米→厘米
        var area = FindArea(px, py, pz);
        if (area == null) return null;
        foreach (var p in area.Points)
        {
            if (categories != null && !categories.Contains(p.Category)) continue;
            double dx = p.X - px, dy = p.Y - py, dz = p.Z - pz;
            double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = p;
            }
        }
        return best;
    }

    /// <summary>列出范围内（米）所有指定类别的点，按距离近→远排序。只扫玩家所在区域（跨章节坐标数值重叠，必须隔离）。</summary>
    public static List<Point> GetNearby(float px, float py, float pz, ICollection<string>? categories, double radiusMeters)
    {
        var list = new List<Point>();
        double radius = radiusMeters * 100.0;
        var area = FindArea(px, py, pz);
        if (area == null) return list;
        foreach (var p in area.Points)
        {
            if (categories != null && !categories.Contains(p.Category)) continue;
            double dx = p.X - px, dy = p.Y - py, dz = p.Z - pz;
            double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dist <= radius) list.Add(p);
        }
        list.Sort((x, y) =>
        {
            double d1 = SqrDist(x, px, py, pz), d2 = SqrDist(y, px, py, pz);
            return d1.CompareTo(d2);
        });
        return list;
    }

    static double SqrDist(Point p, float px, float py, float pz)
    {
        double dx = p.X - px, dy = p.Y - py, dz = p.Z - pz;
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>类别中文名（地图图标名 → 播报名）。</summary>
    public static string CategoryDisplayName(string category)
    {
        return CategoryNames.TryGetValue(category, out var n) ? n : category;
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
                    case "id": area.Id = (int)ToFloat(kv.Value); break;
                    case "map": area.Map = (int)ToFloat(kv.Value); break;
                    case "name": area.Name = kv.Value as string ?? ""; break;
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

    /// <summary>递归下降 JSON 解析器（对象→Dictionary, 数组→List, 字符串/数字/布尔）。</summary>
    class JsonParser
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
            return ParseNumber();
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
