#if !WKA_STABLE
using System.Globalization;
using System.Text;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Diag;

/// <summary>
/// 路线录制器（开发工具，2026-09-21 用户方案）：<c>Ctrl+E</c> 开/关，<c>Ctrl+Shift+E</c> 清空记录。
///
/// **干什么**：开关打开期间，凡是 mod 向游戏导航函数问出路线并采纳的每一次（发起导航、切换目标、
/// 玩家重询、CG 恢复自动重询、接力到达、接力换段、<b>走到路线尽头后的"截断续航"再规划</b>、
/// 偏离重规划），都把那条路线的**全部路径点**追加一行写进 mod 目录 <c>route-record.jsonl</c>。
/// 目的：NavMesh 在某处断开时（如观音禅院门口那 36 米），从"能导航的那一侧"录一条真实可走路线，
/// 事后固化成 <c>bundled-paths.json</c> 内置路线（白雾泽↔广谋、LYS 寺门↔入口、BYS 天真顶入口同款做法）。
///
/// **每行格式**（JSONL，一行一条，可直接交给固化脚本）：
/// <c>{"n":1,"time":"...","map":"...","reason":"截断续航","target":"苍狼林-观音禅院","mode":"NavMesh",
/// "from":{...},"goal":{...},"lenM":36.4,"points":[{...},...]}</c>
///
/// **稳定版**（<c>-p:Stable=true</c>）不编译本文件（csproj Compile Remove），玩家包里没有这两个键。
/// </summary>
internal static class RouteRecorder
{
    /// <summary>开关状态（True=正在录制）。</summary>
    public static bool Enabled { get; private set; }

    static int _count;   // 本次开启以来录到的条数（清空后归零，只用于播报/编号）

    static string FilePath => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "route-record.jsonl");

    /// <summary>Ctrl+E：开/关。开时清一次计数；关时播报本次共录了几条。</summary>
    public static void Toggle()
    {
        Enabled = !Enabled;
        if (Enabled)
        {
            _count = 0;
            A11yLog.Info($"[路线录制] 开（Ctrl+E 关 / Ctrl+Shift+E 清空）→ {FilePath}");
            A11yTolk.Speak("开始录制路线", true);
        }
        else
        {
            A11yLog.Info($"[路线录制] 关：本次共录制 {_count} 条 → {FilePath}");
            A11yTolk.Speak($"停止录制路线，共{_count}条", true);
        }
    }

    /// <summary>Ctrl+Shift+E：清空（计数归零 + 删记录文件）。</summary>
    public static void Clear()
    {
        int n = _count;
        _count = 0;
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线录制] 删文件失败: {ex.Message}");
        }
        A11yLog.Info($"[路线录制] 已清空（原 {n} 条）");
        A11yTolk.Speak("已清空录制路线", true);
    }

    /// <summary>录一条（只在开关打开、且路径点 ≥2 时写盘）。由 RouteFollower.ComputeRoute 在路线定稿后调用。</summary>
    public static void Record(string reason, string target, string mode, FVector origin, FVector goal, IReadOnlyList<FVector> path)
    {
        if (!Enabled || path == null || path.Count < 2) return;
        try
        {
            _count++;
            var sb = new StringBuilder(256 + path.Count * 48);
            sb.Append("{\"n\":").Append(_count)
              .Append(",\"time\":\"").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('"')
              .Append(",\"map\":\"").Append(Esc(MapName())).Append('"')
              .Append(",\"reason\":\"").Append(Esc(reason)).Append('"')
              .Append(",\"target\":\"").Append(Esc(target)).Append('"')
              .Append(",\"mode\":\"").Append(Esc(mode)).Append('"')
              .Append(",\"from\":").Append(Vec(origin))
              .Append(",\"goal\":").Append(Vec(goal))
              .Append(",\"lenM\":").Append(LenM(path))
              .Append(",\"points\":[");
            for (int i = 0; i < path.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Vec(path[i]));
            }
            sb.Append("]}");
            sb.Append('\n');
            File.AppendAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            A11yLog.Info($"[路线录制] #{_count} {reason}｜{target}｜模式={mode} 点={path.Count} 全长={LenM(path)}m");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线录制] 写盘失败: {ex.Message}");
        }
    }

    /// <summary>当前关卡包名（拿不到就空串，固化时按需手补）。</summary>
    static string MapName()
    {
        try { return GameState.CurrentMapName ?? ""; }
        catch { return ""; }
    }

    /// <summary>一个点 → JSON（坐标都是 cm，保留一位小数）。</summary>
    static string Vec(FVector p) =>
        "{\"x\":" + F(p.X) + ",\"y\":" + F(p.Y) + ",\"z\":" + F(p.Z) + "}";

    // 注意：不能写裸 CultureInfo —— B1UI.GSUI 里也有同名类型（全局 using），必须全限定
    static string F(double v) => v.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>折线全长（米，一位小数）。</summary>
    static string LenM(IReadOnlyList<FVector> pts)
    {
        double total = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            double dx = pts[i].X - pts[i - 1].X;
            double dy = pts[i].Y - pts[i - 1].Y;
            double dz = pts[i].Z - pts[i - 1].Z;
            total += Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        return (total / 100.0).ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
    }

    static string Esc(string s) =>
        string.IsNullOrEmpty(s) ? "" : s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
#endif
