using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 内置路线标记（2026-08-17）：随 mod 打包的固定提示标记（如地狼墙缝"向前跳跃"），
/// 导航跟随中靠近（水平 10m 内）自动播报提示，离开 25m 后再靠近可再报。
/// 数据来自 bundled-marks.json（开发时落点后烘入，随 mod 发布，重装/换机不丢）。
/// </summary>
public static class RouteMarks
{
    class Mark
    {
        public string Map = "";
        public float X, Y, Z;
        public string Note = "";
        public bool NearSpoken;   // 本次靠近是否已报（离开 25m 后复位）
        public bool LevelSkipped; // 只因"不在同一层"被跳过（日志去重，2026-09-26）
    }

    /// <summary>垂直容差（米，2026-09-26）：水平进了 10 米圈、但和标记不在同一层就不报。
    /// 起因：盘丝洞六道断口上下叠在同一个平面投影里——用户在第六跳下面那条路上走时，
    /// 模组把 72 米高的"第2跳"标记念了出来。六条落差标记的 z 直接取自真实轨迹，
    /// 人站在同一层时高差 ≤1~5 米、到了下一层就是 10~18 米，所以 10 米一刀切得干净。</summary>
    const double MarkVerticalM = 10.0;

    static readonly List<Mark> _marks = new();
    static bool _loaded;

    static string BundledMarksFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "bundled-marks.json");

    /// <summary>mod 初始化时加载内置固定标记（随 mod 发布，所有玩家默认生效）。</summary>
    public static void LoadBundled()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            _marks.AddRange(ParseFile(BundledMarksFile));
            if (_marks.Count > 0) A11yLog.Info($"[路线标记] 内置标记加载: {_marks.Count} 个");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 内置标记加载失败: {ex.Message}");
        }
    }

    /// <summary>解析标记文件（bundled-marks.json）。</summary>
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
                    // 竖直方向另判一层（2026-09-26）：上下叠层的地图上，水平圈里可能有别的层的标记
                    double dz = System.Math.Abs(m.Z - playerPos.Z) / 100.0;
                    if (dz > MarkVerticalM)
                    {
                        if (!m.LevelSkipped)
                        {
                            m.LevelSkipped = true;
                            A11yLog.Info($"[路线标记] 忽略({dist:F0}m/垂直差{dz:F0}m，不在同一层): {m.Note}");
                        }
                        continue;
                    }
                    m.LevelSkipped = false;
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
                    m.LevelSkipped = false;
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 靠近检查异常: {ex.Message}");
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