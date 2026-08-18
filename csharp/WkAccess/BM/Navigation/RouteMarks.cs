using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 路线标记点（2026-08-17，Ctrl+M）：在当前位置落一个带提示语的标记（如墙缝"向前跳跃"），
/// 导航跟随中靠近（水平 10m 内）自动播报提示，离开 25m 后再靠近可再报。
/// 标记按地图存放，跨会话保留（maps/marks.json）；为"以后的盲人玩家"烘进随 mod 打包的固定数据时，
/// 把 marks.json 内容并入 bundled 标记列表即可。
/// </summary>
public static class RouteMarks
{
    class Mark
    {
        public string Map = "";
        public float X, Y, Z;
        public string Note = "";
        public bool NearSpoken;   // 本次靠近是否已报（离开 25m 后复位）
    }

    static readonly List<Mark> _marks = new();
    static bool _loaded;
    static bool _bundledLoaded;

    static string MarksFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "maps", "marks.json");
    /// <summary>内置固定标记（2026-08-17）：随 mod 打包（bundled-marks.json），重装/换机不丢。
    /// 与用户标记（Ctrl+M → marks.json）同格式，加载时按"同图 5m 内"去重，防双播。</summary>
    static string BundledMarksFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "bundled-marks.json");

    /// <summary>mod 初始化时加载历史标记（2026-08-17）。</summary>
    public static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        _marks.AddRange(ParseFile(MarksFile));
        if (_marks.Count > 0) A11yLog.Info($"[路线标记] 加载标记: {_marks.Count} 个");
    }

    /// <summary>加载内置固定标记（2026-08-17）：随 mod 发布，所有玩家默认生效。
    /// 用户已自己标过（同图 5m 内）则跳过，防靠近时双播。</summary>
    public static void LoadBundled()
    {
        if (_bundledLoaded) return;
        _bundledLoaded = true;
        try
        {
            var bundled = ParseFile(BundledMarksFile);
            int added = 0;
            foreach (var bm in bundled)
            {
                bool dup = false;
                foreach (var m in _marks)
                {
                    if (m.Map != bm.Map) continue;
                    double dx = m.X - bm.X, dy = m.Y - bm.Y;
                    if (System.Math.Sqrt(dx * dx + dy * dy) / 100.0 < 5.0) { dup = true; break; }
                }
                if (!dup) { _marks.Add(bm); added++; }
            }
            if (added > 0) A11yLog.Info($"[路线标记] 内置标记加载: {added} 个");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 内置标记加载失败: {ex.Message}");
        }
    }

    /// <summary>解析标记文件（marks.json / bundled-marks.json 同格式）。</summary>
    static List<Mark> ParseFile(string filePath)
    {
        var result = new List<Mark>();
        try
        {
            if (!File.Exists(filePath)) return result;
            var text = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
            var p = new AreasData.JsonParser(text);
            var arr = p.ParseArray();
            foreach (var obj in arr)
            {
                if (obj is not Dictionary<string, object> od) continue;
                string map = "", note = "";
                float x = 0, y = 0, z = 0;
                foreach (var kv in od)
                {
                    switch (kv.Key)
                    {
                        case "map": map = kv.Value as string ?? ""; break;
                        case "note": note = kv.Value as string ?? ""; break;
                        case "x": x = (float)Num(kv.Value); break;
                        case "y": y = (float)Num(kv.Value); break;
                        case "z": z = (float)Num(kv.Value); break;
                    }
                }
                if (map == "") continue;
                result.Add(new Mark { Map = map, X = x, Y = y, Z = z, Note = note });
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 解析失败: {filePath}: {ex.Message}");
        }
        return result;
    }

    /// <summary>Ctrl+M：在当前位置落一个标记（游戏线程）。note 缺省"向前跳跃"。</summary>
    public static void AddCurrent(string note = "向前跳跃")
    {
        try
        {
            bool inGame = false;
            FThreading.RunOnGameThread(() => inGame = GameState.IsInGame);
            if (!inGame)
            {
                A11yTolk.Speak("请进入游戏后再标记", interrupt: true);
                return;
            }
            FVector pos = default;
            bool has = false;
            FThreading.RunOnGameThread(() =>
            {
                var pawn = WkUtils.GetControlledPawn();
                if (pawn != null && !pawn.IsDestroyed)
                {
                    pos = pawn.GetActorLocation();
                    has = true;
                }
            });
            if (!has)
            {
                A11yTolk.Speak("无法获取当前位置", interrupt: true);
                return;
            }
            _marks.Add(new Mark { Map = GameState.CurrentMapName, X = pos.X, Y = pos.Y, Z = pos.Z, Note = note });
            Save();
            A11yLog.Info($"[路线标记] 新标记: ({pos.X:F0},{pos.Y:F0},{pos.Z:F0}) {note}");
            A11yTolk.Speak($"已标记：{note}", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线标记] 标记异常: {ex.Message}");
        }
    }

    /// <summary>跟随循环每轮调用（跟随线程，pos 已确认有效）：
    /// 当前地图上有标记在水平 10m 内 → 播报提示（一次靠近只报一次）。</summary>
    public static void CheckNearby(FVector playerPos)
    {
        try
        {
            foreach (var m in _marks)
            {
                if (m.Map != GameState.CurrentMapName) continue;
                double dx = m.X - playerPos.X, dy = m.Y - playerPos.Y;
                double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                if (dist <= 10.0)
                {
                    if (!m.NearSpoken)
                    {
                        m.NearSpoken = true;
                        A11yLog.Info($"[路线标记] 靠近标记({dist:F0}m): {m.Note}");
                        A11yTolk.Speak($"前方标记：{m.Note}", interrupt: true);
                    }
                }
                else if (dist > 25.0)
                {
                    m.NearSpoken = false;   // 离开 25m：下次靠近再报
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 靠近检查异常: {ex.Message}");
        }
    }

    /// <summary>标记落盘（maps/marks.json，同 path-cache.json 目录）。</summary>
    static void Save()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("[\n");
            bool first = true;
            foreach (var m in _marks)
            {
                if (!first) sb.Append(",\n");
                first = false;
                sb.Append("  {\"map\":\"").Append(m.Map).Append("\",\"x\":")
                  .Append(m.X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"y\":")
                  .Append(m.Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"z\":")
                  .Append(m.Z.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"note\":\"")
                  .Append(m.Note).Append("\"}");
            }
            sb.Append("\n]\n");
            var dir = Path.GetDirectoryName(MarksFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(MarksFile, sb.ToString(), System.Text.Encoding.UTF8);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 保存失败: {ex.Message}");
        }
    }

    static long Num(object v)
    {
        if (v is long l) return l;
        if (v is double d) return (long)d;
        if (v is int i) return i;
        return 0;
    }
}
