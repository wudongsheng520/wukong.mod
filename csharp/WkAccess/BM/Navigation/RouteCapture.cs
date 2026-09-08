using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 路线录制（2026-09-08 用户需求）：绕陡壁长线分段实测——自动续航产生的每段寻路线都要留下。
/// Ctrl+E = 待命开关：待命期间，每次导航真正生成一条新路线（发起导航 / 切换目标 / 自动续航）
/// 都自动把这路线追加落盘（route-capture.json，每段一行）；走偏触发的"偏离重规划"是废段，跳过。
/// Ctrl+T = 清空全部记录。文件实时追加写，热重载/崩溃不丢；关掉后交作者离线拼接成内置路线。
/// </summary>
public static class RouteCapture
{
    static readonly object Lock = new();
    static bool _armed;              // 待命状态
    static int _seq;                 // 文件内累计段号（跨热重载/多次待命延续，清空归零）
    static int _sessionCount;        // 本次待命录了几段（关闭时播报）
    static double _sessionLenCm;     // 本次待命累计长度

    /// <summary>待命是否开启（供其它模块查询/调试）。</summary>
    public static bool IsArmed { get { lock (Lock) return _armed; } }

    static string CaptureFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "route-capture.json");

    /// <summary>Ctrl+E：待命开关切换。开 = 开始自动记录；关 = 停止并播报本次段数/长度。</summary>
    public static void ToggleArm()
    {
        lock (Lock)
        {
            _armed = !_armed;
            if (_armed)
            {
                try { _seq = CountLines(CaptureFile); } catch { _seq = 0; }
                _sessionCount = 0;
                _sessionLenCm = 0;
                A11yLog.Info("[路线录制] 待命：导航发起/切换目标/自动续航的路线将自动记录（偏离重规划不记）");
                A11yTolk.Speak("路线录制待命，每次导航生成的路线将自动记录", true);
            }
            else
            {
                int n = _sessionCount;
                double meters = _sessionLenCm / 100.0;
                A11yLog.Info($"[路线录制] 关闭：本次共记录 {n} 段，约 {meters:F0} 米");
                A11yTolk.Speak(n > 0
                    ? $"路线录制结束，共记录 {n} 段，约 {meters:F0} 米，已保存。按Ctrl+T可清空重录"
                    : "路线录制结束，本次没有录到路线", true);
            }
        }
    }

    /// <summary>Ctrl+T：清空全部记录（内存计数 + 文件）。</summary>
    public static void ClearAll()
    {
        lock (Lock)
        {
            _seq = 0;
            _sessionCount = 0;
            _sessionLenCm = 0;
            try
            {
                if (File.Exists(CaptureFile)) File.Delete(CaptureFile);
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[路线录制] 清空文件失败: {ex.Message}");
            }
            A11yLog.Info("[路线录制] 已清空全部记录");
            A11yTolk.Speak("路线记录已清空", true);
        }
    }

    /// <summary>
    /// 跟随器每生成一条路线调用一次（跟随线程）。reason ∈ 导航发起/切换目标/自动续航/偏离重规划。
    /// 只记前三类；每段一行 JSON 实时追加写盘。
    /// </summary>
    public static void OnRouteGenerated(List<FVector>? path, string mode, string reason)
    {
        if (path == null || path.Count < 2) return;
        lock (Lock)
        {
            if (!_armed) return;
            if (reason == "偏离重规划") return;   // 走偏自动重规划的废段不记

            double lenCm = 0;
            for (int i = 1; i < path.Count; i++)
            {
                double dx = path[i].X - path[i - 1].X, dy = path[i].Y - path[i - 1].Y;
                lenCm += Math.Sqrt(dx * dx + dy * dy);
            }
            _seq++;
            _sessionCount++;
            _sessionLenCm += lenCm;

            var sb = new System.Text.StringBuilder(256 + path.Count * 28);
            sb.Append("{\"seq\":").Append(_seq)
              .Append(",\"time\":\"").Append(DateTime.Now.ToString("HH:mm:ss")).Append('"')
              .Append(",\"reason\":\"").Append(reason).Append('"')
              .Append(",\"mode\":\"").Append(mode).Append('"')
              .Append(",\"lenM\":").Append((lenCm / 100.0).ToString("F1", System.Globalization.CultureInfo.InvariantCulture))
              .Append(",\"points\":[");
            for (int i = 0; i < path.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('{')
                  .Append("\"x\":").Append(((double)path[i].X).ToString("F1", System.Globalization.CultureInfo.InvariantCulture))
                  .Append(",\"y\":").Append(((double)path[i].Y).ToString("F1", System.Globalization.CultureInfo.InvariantCulture))
                  .Append(",\"z\":").Append(((double)path[i].Z).ToString("F1", System.Globalization.CultureInfo.InvariantCulture))
                  .Append('}');
            }
            sb.Append("]}\n");
            try
            {
                File.AppendAllText(CaptureFile, sb.ToString(), System.Text.Encoding.UTF8);
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[路线录制] 写文件失败: {ex.Message}");
            }
            A11yLog.Info($"[路线录制] 已记录 第{_seq}段 reason={reason} mode={mode} 点={path.Count} 长={lenCm / 100.0:F0}米");
        }
    }

    static int CountLines(string file)
    {
        int n = 0;
        if (!File.Exists(file)) return 0;
        using var r = new StreamReader(file, System.Text.Encoding.UTF8);
        while (r.ReadLine() != null) n++;
        return n;
    }
}
