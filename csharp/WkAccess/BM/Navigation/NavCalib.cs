using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
// 注意：本命名空间下 B1UI.GSUI.CultureInfo 与 System.Globalization.CultureInfo 同名，必须写全名。
using CultureInfo = System.Globalization.CultureInfo;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 行旅图坐标标定（Ctrl+D5，2026-09-13 新增）。
///
/// <para>【为什么需要】pak 里的行旅图可走格子（1196 万格）用的是"像素格号"，
/// 从格号反推世界坐标差一个平移量。这个平移量在 pak 里找不到（精灵图资产
/// DA_MapArea_Sprite_* 在 pak 里没有属性流），只能拿游戏内的真实坐标反解。</para>
///
/// <para>【怎么用】站在任何一个土地庙/地标旁边按一下 Ctrl+D5。
/// 日志里会打出"当前世界坐标 + 最近的两个地标的世界坐标"，
/// 拿这一条就能把该章节的换算永久钉死。（解析代码见
/// <c>E:\mod\landextract\OffsetFit.cs</c>）</para>
///
/// <para>【为什么同时打两个地标】只对应一个地标时，方向可能有 180 度歧义；
/// 两个不同方向的地标才能唯一确定平移量。</para>
/// </summary>
internal static class NavCalib
{
    static List<Mark> _marks;
    static string _markPath;
    static bool _tried;

    /// <summary>Ctrl+D5 回调。</summary>
    internal static void Dump()
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("[NavCalib] ═══════════ 行旅图坐标标定 ═══════════");
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed)
            {
                A11yLog.Warning("[NavCalib] 取不到玩家");
                A11yTolk.Speak("标定：取不到玩家位置", interrupt: true);
                return;
            }
            var p = pawn.GetActorLocation();
            string mapName = GameState.CurrentMapName ?? "";
            string token = Token(mapName);
            int mapId = AreasData.MapIdFromMapName(mapName);

            sb.AppendLine("[NavCalib] 地图       = " + mapName);
            sb.AppendLine("[NavCalib] 关卡 token = " + token + " , 关卡编号 = " + GameState.CurrentLevelId
                + " , 地图编号(map) = " + mapId);
            sb.AppendLine("[NavCalib] 玩家世界XY = (" + F(p.X) + ", " + F(p.Y) + ")   玩家Z = " + F(p.Z));

            // 离线高度 vs 真实 Z 对比（2026-09-14：每次踩点既是采样又是验证）
            string hSpeech = "";
            try
            {
                var hOff = TerrainHeight.GetHeightBest(p.X, p.Y, p.Z, out string hTile, out int hCand);
                if (hOff.HasValue)
                {
                    double diff = hOff.Value - p.Z;
                    sb.AppendLine("[NavCalib] ★采样行: map=" + mapId + " x=" + F(p.X) + " y=" + F(p.Y)
                        + " z=" + F(p.Z) + " | 离线高 " + F(hOff.Value) + " 真实 " + F(p.Z)
                        + " 误差 " + F(diff) + "cm (" + F(diff / 100) + "米) 候选层 " + hCand
                        + " (" + hTile + ")");
                    hSpeech = "。离线高度 " + (hOff.Value / 100).ToString("F1", CultureInfo.InvariantCulture)
                        + " 米，差 " + Math.Abs(diff / 100).ToString("F1", CultureInfo.InvariantCulture) + " 米";
                }
                else
                {
                    sb.AppendLine("[NavCalib] ★采样行: map=" + mapId + " x=" + F(p.X) + " y=" + F(p.Y)
                        + " z=" + F(p.Z) + " | 离线高 无地形数据（空白区，正需要踩点）");
                    hSpeech = "。这里离线没有地形数据，正是需要踩点的空白区";
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("[NavCalib] ★采样行: map=" + mapId + " x=" + F(p.X) + " y=" + F(p.Y)
                    + " z=" + F(p.Z) + " | 高度对比失败: " + ex.Message);
            }

            var near = NearestMarks(p.X, p.Y, mapId, 3);
            // 诊断：地标池的构成（上一版在这里出过 bug —— 第一章取了第三章的地标）
            sb.AppendLine("[NavCalib] 地标池     = 总 " + _poolAll + " 条 , 同章节(map=" + mapId + ") "
                + _poolSame + " 条 , 本次取 " + _poolUsed + " 条"
                + (_poolSame == 0 ? "   ★同章节一条都没有，说明章节判定失败" : ""));
            if (near.Count == 0)
            {
                sb.AppendLine("[NavCalib] 附近地标   = 一个都没有（地标表缺失？路径 " + (_markPath ?? "未找到") + "）");
                sb.AppendLine("[NavCalib] ★标定行: map=" + mapId + " token=" + token
                    + " x=" + F(p.X) + " y=" + F(p.Y) + " | 无地标");
            }
            else
            {
                for (int i = 0; i < near.Count; i++)
                {
                    var m = near[i];
                    // 地标的世界坐标 -> 它应该在哪个像素格：floor(世界/100)
                    sb.AppendLine("[NavCalib] 地标" + (i + 1) + "     = " + m.Name
                        + "  世界(" + F(m.X) + ", " + F(m.Y) + ")"
                        + "  距 " + F(m.Dist / 100) + " 米"
                        + "  应在像素格(" + FloorDiv(m.X, 100) + ", " + FloorDiv(m.Y, 100) + ")"
                        + (m.SameChapter ? "" : "（非同章节，慎用）"));
                }
                var a = near[0];
                sb.AppendLine("[NavCalib] ★标定行: map=" + mapId + " token=" + token
                    + " player=(" + F(p.X) + "," + F(p.Y) + ")"
                    + " mark=" + a.Name + " markXY=(" + F(a.X) + "," + F(a.Y) + ")"
                    + " dist=" + F(a.Dist)
                    + (near.Count > 1 ? " mark2=" + near[1].Name + " mark2XY=(" + F(near[1].X) + "," + F(near[1].Y) + ")" : ""));
            }
            sb.AppendLine("[NavCalib] ═══════════════════════════════════");

            foreach (var line in sb.ToString().Split('\n'))
                if (line.Trim().Length > 0) A11yLog.Info(line.TrimEnd());

            string speech = near.Count == 0
                ? "标定：周围没有地标"
                : "标定成功。最近地标 " + near[0].Name + "，距离 " + F(near[0].Dist / 100) + " 米";
            speech += hSpeech;
            A11yTolk.Speak(speech, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error("[NavCalib] 异常: " + ex.Message);
            A11yTolk.Speak("标定出错", interrupt: true);
        }
    }

    static string F(double v) => v.ToString("F2", CultureInfo.InvariantCulture);
    static long FloorDiv(double v, double s) => (long)Math.Floor(v / s);

    static string Token(string mapName)
    {
        if (string.IsNullOrEmpty(mapName)) return "";
        int i = mapName.LastIndexOf('/');
        string t = i >= 0 ? mapName.Substring(i + 1) : mapName;
        int sep = t.IndexOf('_');
        if (sep > 0) t = t.Substring(0, sep);
        return t.Length >= 2 ? t : "";
    }

    /// <summary>
    /// 挑标定用地标。两条原则：
    /// <list type="number">
    /// <item>**只取同章节**。地标表的坐标跨章节会重叠，实测在第一章就被第三章的
    /// "浮屠界·安身寺"（458 米）抢了位 —— 那是假邻居。同章节必须硬筛，
    /// 同章节为空才退回全体并标记出来。</item>
    /// <item>**要分散**。只取最近的几个会挤在一起，解不出旋转/缩放（病态）。
    /// 这里按"距离 + 方向"挑：先把距离分档，每档最多取 1 个，保证覆盖不同方向。</item>
    /// </list>
    /// </summary>
    static List<Mark> NearestMarks(double px, double py, int mapId, int take)
    {
        LoadMarks();
        var res = new List<Mark>();
        if (_marks == null || _marks.Count == 0) return res;

        var pool = new List<Mark>();
        foreach (var m in _marks)
        {
            if (m.X == 0 && m.Y == 0) continue;      // 没采到坐标的占位
            double dx = m.X - px, dy = m.Y - py;
            m.Dist = Math.Sqrt(dx * dx + dy * dy);
            m.SameChapter = mapId > 0 && m.Map == mapId;
            pool.Add(m);
        }
        _poolAll = pool.Count;
        _poolSame = pool.Count(m => m.SameChapter);

        // 先同章节；同章节为空才退回全体（并标记"非同章节"）
        var use = pool.Where(m => m.SameChapter).ToList();
        if (use.Count == 0) use = pool;
        use.Sort((a, b) => a.Dist.CompareTo(b.Dist));

        // 分散取：按距离分档（每档 300 米），每档最多 1 个，避免全挤在一处
        var picked = new List<Mark>();
        var usedBucket = new HashSet<int>();
        foreach (var m in use)
        {
            int bucket = (int)(m.Dist / 30000.0);    // 300 米一档
            if (usedBucket.Contains(bucket)) continue;
            usedBucket.Add(bucket);
            picked.Add(m);
            if (picked.Count >= take) break;
        }
        // 不够就按距离补
        if (picked.Count < take)
            foreach (var m in use)
            {
                if (picked.Contains(m)) continue;
                picked.Add(m);
                if (picked.Count >= take) break;
            }
        picked.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        _poolUsed = picked.Count;
        return picked;
    }

    static int _poolAll, _poolSame, _poolUsed;

    static void LoadMarks()
    {
        if (_tried) return;
        _tried = true;
        _marks = new List<Mark>();
        string modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
        foreach (var cand in new[]
        {
            Path.Combine(modDir, "game-coords.json"),
            @"E:\mod\wukong.mod\csharp\WkAccess\game-coords.json",
        })
        {
            if (!File.Exists(cand)) continue;
            try
            {
                foreach (var line in File.ReadLines(cand, Encoding.UTF8))
                {
                    var s = line.Trim();
                    if (!s.StartsWith("{")) continue;
                    string nm = JsonStr(s, "name");
                    if (nm == null) continue;
                    double x = JsonNum(s, "x"), y = JsonNum(s, "y");
                    if (double.IsNaN(x) || double.IsNaN(y)) continue;
                    _marks.Add(new Mark { Name = nm, X = x, Y = y, Map = (int)JsonNum(s, "map") });
                }
                if (_marks.Count > 0) { _markPath = cand; A11yLog.Info("[NavCalib] 地标表 " + _marks.Count + " 条 <- " + cand); return; }
            }
            catch (Exception ex) { A11yLog.Warning("[NavCalib] 读地标表失败 " + cand + ": " + ex.Message); }
        }
        if (_marks.Count == 0) _marks = null;
    }

    static string JsonStr(string line, string key)
    {
        string pat = "\"" + key + "\":";
        int i = line.IndexOf(pat, StringComparison.Ordinal);
        if (i < 0) return null;
        i = line.IndexOf('"', i + pat.Length);
        if (i < 0) return null;
        int j = line.IndexOf('"', i + 1);
        return j < 0 ? null : line.Substring(i + 1, j - i - 1);
    }

    static double JsonNum(string line, string key)
    {
        string pat = "\"" + key + "\":";
        int i = line.IndexOf(pat, StringComparison.Ordinal);
        if (i < 0) return double.NaN;
        i += pat.Length;
        while (i < line.Length && line[i] == ' ') i++;
        int j = i;
        while (j < line.Length && (char.IsDigit(line[j]) || line[j] == '-' || line[j] == '+' || line[j] == '.')) j++;
        return double.TryParse(line.Substring(i, j - i), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
    }

    sealed class Mark
    {
        public string Name;
        public double X, Y, Dist;
        public int Map;
        public bool SameChapter;
    }
}
