using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
// 注意：本命名空间下 B1UI.GSUI.CultureInfo 与 System.Globalization.CultureInfo 同名，
// 引用时必须写全名，不能只写 CultureInfo。
using CultureInfo = System.Globalization.CultureInfo;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 地形探针（Ctrl+D4，2026-09-13 新增）：按一下，把"当前坐标 + 地形高度 + 附近地标"打进日志并播报。
///
/// 【为什么需要】地形高度场已经从 pak 离线解出来了，但"这张地形贴在世界哪个坐标上"需要用
/// 游戏内的真实坐标来反解归位。站在任何一个土地庙前按一下，日志里就有了一组
/// (世界X, 世界Y, 世界Z, 关卡, 地形高度) 的配对，拿它就能把该关卡永久钉死。
///
/// 【怎么判读】看日志里「地形Z」和「玩家Z」两个数：
///   · 差值 ≤ 3 米        → 归位正确，地形高度可以直接用
///   · 差值很大 / 显示未归位 → 该关卡还没归位，把这一行发给开发
/// </summary>
internal static class TerrainDebug
{
    static List<(string Name, double X, double Y)> _shrines;
    static string _shrinePath;
    static bool _shrineTried;

    /// <summary>Ctrl+D4 回调：打印 + 播报当前地形诊断。</summary>
    internal static void Dump()
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("[TerrainProbe] ═══════════ 地形探针 ═══════════");
            sb.AppendLine("[TerrainProbe] 地图名     = " + (GameState.CurrentMapName ?? "(空)"));
            sb.AppendLine("[TerrainProbe] 关卡编号   = " + GameState.CurrentLevelId);
            string token = ExtractToken(GameState.CurrentMapName);
            sb.AppendLine("[TerrainProbe] 关卡 token = " + (token.Length > 0 ? token : "(空)"));

            var pawn = WkUtils.GetControlledPawn();
            double px = 0, py = 0, pz = 0;
            bool havePlayer = pawn != null && !pawn.IsDestroyed;
            if (havePlayer)
            {
                var p = pawn!.GetActorLocation();
                px = p.X; py = p.Y; pz = p.Z;
                sb.AppendLine("[TerrainProbe] 玩家世界坐标 = ("
                    + F(px) + ", " + F(py) + ", " + F(pz) + ")   即 ("
                    + F(px / 100) + "m, " + F(py / 100) + "m, " + F(pz / 100) + "m)");
            }
            else sb.AppendLine("[TerrainProbe] 玩家 = 取不到（未进游戏？）");

            // 地形
            sb.AppendLine("[TerrainProbe] 本关卡地形 = " + TerrainHeight.Describe(GameState.CurrentMapName));
            sb.AppendLine("[TerrainProbe] 地形索引   = " + TerrainHeight.IndexCount + " 张");
            double? hz = null; string picked = null; int cands = 0;
            if (havePlayer)
                hz = TerrainHeight.GetHeightBest(px, py, pz, out picked, out cands);
            if (hz.HasValue)
            {
                sb.AppendLine("[TerrainProbe] 地形高度Z  = " + F(hz.Value) + "   ← 取自 " + picked
                    + "（该点共落在 " + cands + " 张重叠地形上，取最贴近玩家高度的）");
                double d = pz - hz.Value;
                sb.AppendLine("[TerrainProbe] 玩家Z-地形Z = " + F(d) + "  (" + F(d / 100) + " 米)  → "
                    + (Math.Abs(d) <= 300 ? "对得上" : "差值较大（地标本体可能不在裸地形上，如桥/塔/楼顶）"));
            }
            else sb.AppendLine("[TerrainProbe] 地形高度Z  = 取不到（该 XY 无地形覆盖）");

            double? slope = havePlayer ? TerrainHeight.GetSlopeAtCurrent(px, py) : null;
            if (slope.HasValue) sb.AppendLine("[TerrainProbe] 脚下坡度   = " + F(slope.Value) + " 度");

            // 最近地标
            if (havePlayer)
            {
                var near = FindNearestShrine(px, py);
                if (near.HasValue)
                    sb.AppendLine("[TerrainProbe] 最近地标   = " + near.Value.Name
                        + "   距 " + F(near.Value.Dist / 100) + " 米   地标世界XY=(" + F(near.Value.X) + ", " + F(near.Value.Y) + ")");
                else
                    sb.AppendLine("[TerrainProbe] 最近地标   = 无（地标表缺失？路径 " + (_shrinePath ?? "未找到") + "）");
            }

            // 给开发用的一行紧凑格式
            sb.AppendLine("[TerrainProbe] ★样本行: "
                + (token.Length > 0 ? token : "?") + " | level=" + GameState.CurrentLevelId
                + " | x=" + F(px) + " y=" + F(py) + " z=" + F(pz)
                + " | terrainZ=" + (hz.HasValue ? F(hz.Value) : "null")
                + " | tile=" + (picked ?? "-")
                + " | overlap=" + cands
                + " | slope=" + (slope.HasValue ? F(slope.Value) : "null"));
            sb.AppendLine("[TerrainProbe] ══════════════════════════════");

            var text = sb.ToString();
            foreach (var line in text.Split('\n'))
                if (line.Trim().Length > 0) A11yLog.Info(line.TrimEnd());

            A11yTolk.Speak(BuildSpeech(token, havePlayer, px, py, pz, hz, slope), interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error("[TerrainProbe] 异常: " + ex.Message);
            A11yTolk.Speak("地形探针出错", interrupt: true);
        }
    }

    static string BuildSpeech(string token, bool havePlayer, double px, double py, double pz,
                              double? hz, double? slope)
    {
        if (!havePlayer) return "地形探针：取不到玩家位置";
        var sb = new StringBuilder();
        sb.Append("地形探针。坐标 ").Append(F(px / 100)).Append("，").Append(F(py / 100)).Append(" 米");
        if (hz.HasValue)
        {
            double d = pz - hz.Value;
            sb.Append("。地形高度对得上" );
            sb.Append("，差值 ").Append(F(d / 100)).Append(" 米");
            if (slope.HasValue) sb.Append("，坡度 ").Append(F(slope.Value)).Append(" 度");
        }
        else sb.Append("。这个关卡还没有地形数据");
        sb.Append("。关卡 ").Append(string.IsNullOrEmpty(token) ? "未知" : token);
        return sb.ToString();
    }

    static string F(double v) => v.ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>从 "…/HFS01/HFS01_PersistentLevel" 或 "HFS01_Forest" 提取关卡 token。</summary>
    static string ExtractToken(string mapName)
    {
        if (string.IsNullOrEmpty(mapName)) return "";
        try
        {
            int idx = mapName.LastIndexOf('/');
            string t = idx >= 0 ? mapName.Substring(idx + 1) : mapName;
            int sep = t.IndexOf('_');
            if (sep > 0) t = t.Substring(0, sep);
            return t.Length >= 2 ? t : "";
        }
        catch { return ""; }
    }

    /// <summary>查询用关卡名：优先完整关卡段（TerrainHeight 内部会做后缀展开）。</summary>
    static string PickQueryName(string mapName, string token)
    {
        if (string.IsNullOrEmpty(mapName)) return token;
        int idx = mapName.LastIndexOf('/');
        string t = idx >= 0 ? mapName.Substring(idx + 1) : mapName;
        return t.Length >= 2 ? t : token;
    }

    /// <summary>最近土地庙（只按 XY 平面距离）。</summary>
    static (string Name, double X, double Y, double Dist)? FindNearestShrine(double px, double py)
    {
        LoadShrines();
        if (_shrines == null || _shrines.Count == 0) return null;
        string best = null; double bx = 0, by = 0, bd = double.MaxValue;
        foreach (var s in _shrines)
        {
            double dx = s.X - px, dy = s.Y - py;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d < bd) { bd = d; best = s.Name; bx = s.X; by = s.Y; }
        }
        if (best == null) return null;
        return (best, bx, by, bd);
    }

    static void LoadShrines()
    {
        if (_shrineTried) return;
        _shrineTried = true;
        _shrines = new List<(string, double, double)>();
        string modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
        foreach (var cand in new[]
        {
            Path.Combine(modDir, "shrine-world-coords.jsonl"),
            Path.Combine(modDir, "game-coords.json"),
            @"E:\mod\wukong.mod\csharp\WkAccess\shrine-world-coords.jsonl",
        })
        {
            if (!File.Exists(cand)) continue;
            try
            {
                if (cand.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var line in File.ReadLines(cand, Encoding.UTF8))
                    {
                        if (line.IndexOf("\"v\"", StringComparison.Ordinal) < 0) continue;
                        string nm = JsonField(line, "k");
                        string v = JsonField(line, "v");
                        if (nm == null || v == null) continue;
                        var parts = v.Split(',');
                        if (parts.Length < 2) continue;
                        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)) continue;
                        if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) continue;
                        _shrines.Add((nm, x, y));
                    }
                }
                else
                {
                    foreach (var line in File.ReadLines(cand, Encoding.UTF8))
                    {
                        string nm = JsonField(line, "name");
                        if (nm == null) continue;
                        double x = JsonNum(line, "x"), y = JsonNum(line, "y");
                        if (double.IsNaN(x) || double.IsNaN(y)) continue;
                        _shrines.Add((nm, x, y));
                    }
                }
                if (_shrines.Count > 0) { _shrinePath = cand; A11yLog.Info("[TerrainProbe] 地标表 " + _shrines.Count + " 条 <- " + cand); return; }
            }
            catch (Exception ex) { A11yLog.Warning("[TerrainProbe] 读地标表失败 " + cand + ": " + ex.Message); }
        }
        if (_shrines.Count == 0) _shrines = null;
    }

    // ── 极简 JSON 取值（不引依赖，够用） ──

    static string JsonField(string line, string key)
    {
        string pat = "\"" + key + "\"";
        int i = line.IndexOf(pat, StringComparison.Ordinal);
        if (i < 0) return null;
        i = line.IndexOf(':', i + pat.Length);
        if (i < 0) return null;
        i = line.IndexOf('"', i);
        if (i < 0) return null;
        int j = line.IndexOf('"', i + 1);
        if (j < 0) return null;
        return line.Substring(i + 1, j - i - 1);
    }

    static double JsonNum(string line, string key)
    {
        string pat = "\"" + key + "\"";
        int i = line.IndexOf(pat, StringComparison.Ordinal);
        if (i < 0) return double.NaN;
        i = line.IndexOf(':', i + pat.Length);
        if (i < 0) return double.NaN;
        i++;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
        int j = i;
        while (j < line.Length && (char.IsDigit(line[j]) || line[j] == '-' || line[j] == '+' || line[j] == '.' || line[j] == 'e' || line[j] == 'E')) j++;
        return double.TryParse(line.Substring(i, j - i), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
    }
}
