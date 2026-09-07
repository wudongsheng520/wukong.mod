using System.Text;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 路线录制器（2026-09-07 开发工具）：
/// Ctrl+R = 人肉走一遍录制开关；Ctrl+E = 自动捕获开关（下一次成功导航的 NavMesh 路线直接存为内置）；
/// Ctrl+T = 删除最后录制/捕获的一条路线。
///
/// 用途：有些路段 NavMesh 正向算出的路线是"死路"（走到挡墙/断崖，如小雷音寺-寺门方向），
/// 反向却能走通（广谋→白雾泽同款问题）。把"反向实测走通"的路线（人肉录制或自动捕获）
/// 写入内置路线表（bundled-paths.json）并即时注入内存 —— TryCacheRoute 按两端 50m
/// 双向匹配，正向导航自动反向复用，无需重启。
///
/// 用法（人肉录制）：站到起点（如小雷音寺-寺门）→ Ctrl+R 开始 → 锁定终点（如魔将·劫波，
/// 该方向 NavMesh 是通的）跟随导航走回 → 到达后 Ctrl+R 结束 → 语音播报保存结果。
/// 用法（自动捕获）：站到起点 → Ctrl+E 武装 → 锁定终点导航（NavMesh 给出完整路线即自动保存）。
/// 录错了 → Ctrl+T 删除最后一条（只删录制器加的，不碰随包发布的内置路线），并同步重写文件。
///
/// 采样：独立 200ms 定时器（回调调度到游戏线程执行），位移 ≥1 米记一个点；
/// 单次位移 &gt;60 米（传送/死亡/坠落复活）视为轨迹断层，本次录制自动作废。
/// 落盘：整表重写 mod 目录 bundled-paths.json（随包旧条目与 note 原样保留）。
/// 热重载：ModMain.DeInit → Stop() 停定时器并丢弃未完成录制。
/// </summary>
public static class RouteRecorder
{
    const int SampleMs = 200;          // 采样周期
    const double MinStepCm = 100;      // 采样最小步进：位移 ≥1 米才记点
    const double JumpAbortCm = 6000;   // 单次位移 >60 米 = 传送/死亡/坠落 → 作废本次录制
    const int MaxPoints = 6000;        // 轨迹点数上限（到顶自动结束保存）
    const double MinLengthCm = 800;    // 全长不足 8 米不保存（防误触开关）
    const string PathFile = "bundled-paths.json";
    const string RepoModDir = @"E:\mod\wukong.mod\csharp\WkAccess";

    static Timer? _timer;
    static volatile bool _recording;
    static volatile bool _captureArmed;   // Ctrl+E：下一次成功 NavMesh 路线自动捕获为内置路线
    static readonly object Gate = new();
    static readonly List<FVector> _points = new();
    static readonly List<RouteFollower.CachedPath> _saved = new();   // 本会话录制/捕获注入的路线（Ctrl+T 删除对象）
    static FVector _last;
    static bool _hasLast;
    static string _map = "";

    /// <summary>是否正在录制。</summary>
    public static bool IsRecording => _recording;

    /// <summary>Ctrl+E 开关：武装"下一次导航自动捕获"。已武装再按 = 取消。</summary>
    public static void ToggleCapture()
    {
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                _captureArmed = !_captureArmed;
                if (_captureArmed)
                {
                    A11yLog.Info("[RouteRecorder] 🎯 路线捕获已武装：下一次成功导航将自动保存该路线");
                    SpeakSafe("路线捕获已开启，下一次成功导航将自动保存该路线");
                }
                else
                {
                    A11yLog.Info("[RouteRecorder] 路线捕获已取消");
                    SpeakSafe("路线捕获已取消");
                }
            });
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[RouteRecorder] 捕获开关异常: {ex.Message}");
            SpeakSafe("路线捕获开关异常");
        }
    }

    /// <summary>RouteFollower 调用（跟随线程，ComputeRoute 内）：NavMesh 成功给出"完整可走"
    /// 路线（终点距目标 ≤25m，未截断）且捕获开关已武装时，把该路线自动存为内置路线。
    /// 用途：把"反向能走通"的怪物导航路线直接捕获（如小雷音寺-寺门→魔将·劫波），
    /// 正向导航时由内置路线优先逻辑反向复用，不用人肉走一遍录制。捕获后开关自动解除。</summary>
    public static bool TryCaptureNavPath(string map, List<FVector> points)
    {
        try
        {
            if (!_captureArmed) return false;
            _captureArmed = false;
            if (map.Length == 0 || points == null || points.Count < 3)
            {
                A11yLog.Warning("[RouteRecorder] 捕获失败：路线无效（地图/点数不足），请重新武装");
                return false;
            }
            double len = PathLength2D(points);
            if (len < 2000)
            {
                A11yLog.Warning($"[RouteRecorder] 捕获跳过：路线过短（{len / 100:F0} 米）");
                SpeakSafe("路线太短，未捕获，请重新开启捕获");
                return false;
            }
            string note = "路线捕获 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            var cp = RouteFollower.RegisterBundledRoute(map, points, note);
            if (cp == null)
            {
                SpeakSafe("路线捕获失败，请查看日志");
                return false;
            }
            lock (Gate) _saved.Add(cp);
            string err = RewriteFile(out string e2);
            string extra = err.Length == 0 ? CopyToRepo() : "，文件重写失败：" + e2;
            A11yLog.Info($"[RouteRecorder] 🎯 路线已自动捕获：{points.Count} 点，全长 {len / 100:F0} 米（{map}）{extra}");
            SpeakSafe($"路线已捕获并保存，{points.Count} 个点，全长 {len / 100:F0} 米{extra}，可直接反向导航");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[RouteRecorder] 捕获异常: {ex.Message}");
            SpeakSafe("路线捕获异常，请查看日志");
            return false;
        }
    }

    /// <summary>Ctrl+R 开关（任何线程可调）：录制中 → 结束并保存；未录制 → 从当前位置开始。</summary>
    public static void Toggle()
    {
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                if (_recording) FinishRecording();
                else BeginRecording();
            });
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[RouteRecorder] 开关异常: {ex.Message}");
            SpeakSafe("路线录制开关异常");
        }
    }

    /// <summary>Ctrl+T：删除最新一条录制路线（内存 + 落盘同步重写），随包内置路线不受影响。
    /// 优先删本会话录制清单的最后一条；清单为空（如重启过）则回退删内置表里 note 带
    /// "路线录制" 的最新一条——误录路线无论何时录的都能删掉。</summary>
    public static void DeleteLast()
    {
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                RouteFollower.CachedPath? cp = null;
                lock (Gate)
                {
                    if (_saved.Count > 0)
                    {
                        cp = _saved[_saved.Count - 1];
                        _saved.RemoveAt(_saved.Count - 1);
                    }
                }
                if (cp == null)
                {
                    // 重启过：内存清单空了，回退找文件/表里最新的录制条目
                    var routes = RouteFollower.BundledRouteSnapshot();
                    for (int i = routes.Count - 1; i >= 0; i--)
                    {
                        if (routes[i].Note.StartsWith("路线录制 "))
                        {
                            cp = routes[i];
                            break;
                        }
                    }
                }
                if (cp == null)
                {
                    SpeakSafe("没有可删除的录制路线");
                    return;
                }
                RouteFollower.RemoveBundledRoute(cp);
                string err = RewriteFile(out string e2);
                string extra = err.Length == 0 ? CopyToRepo() : "，文件重写失败：" + e2;
                A11yLog.Info($"[RouteRecorder] 🗑 已删除最新录制的路线（{cp.Points.Count} 点）{extra}");
                SpeakSafe("已删除最后录制的路线" + extra);
            });
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[RouteRecorder] 删除异常: {ex.Message}");
            SpeakSafe("删除路线失败");
        }
    }

    /// <summary>mod 卸载/热重载（ModMain.DeInit）：停定时器、丢弃未完成轨迹（不写盘）。</summary>
    public static void Stop()
    {
        try { AbortNoSave(); }
        catch { }
    }

    static void BeginRecording()
    {
        var player = WkUtils.GetControlledPawn();
        if (player == null || player.IsDestroyed)
        {
            SpeakSafe("请先进入游戏，再开始录制路线");
            return;
        }
        string map = GameState.CurrentMapName;
        if (map.Length == 0)
        {
            SpeakSafe("当前地图名未就绪，稍后再试");
            return;
        }
        StopTimer();
        var pos = player.GetActorLocation();
        lock (Gate)
        {
            _points.Clear();
            _points.Add(pos);
            _last = pos;
            _hasLast = true;
        }
        _map = map;
        _recording = true;
        _timer = new Timer(_ => { try { FThreading.RunOnGameThread(Sample); } catch { } },
            null, SampleMs, SampleMs);
        A11yLog.Info($"[RouteRecorder] ▶ 开始录制路线（{_map}，起点 {pos.X:F0},{pos.Y:F0},{pos.Z:F0}）");
        SpeakSafe("路线录制开始，走到终点后，再按Ctrl加R结束");
    }

    /// <summary>采样（游戏线程）：位移 ≥1 米记点；单次大位移作废；点数到顶自动保存。</summary>
    static void Sample()
    {
        try
        {
            if (!_recording) return;
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            var pos = player.GetActorLocation();
            FVector last;
            lock (Gate)
            {
                if (!_hasLast) return;
                last = _last;
            }
            double dx = pos.X - last.X, dy = pos.Y - last.Y, dz = pos.Z - last.Z;
            double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dist < MinStepCm) return;
            if (dist > JumpAbortCm)
            {
                A11yLog.Warning($"[RouteRecorder] ⏹ 轨迹中断（单次位移 {dist / 100:F0} 米，疑似传送/死亡），本次作废");
                AbortNoSave();
                SpeakSafe("路线录制中断，发生了传送或坠落，请重新录制");
                return;
            }
            bool full = false;
            lock (Gate)
            {
                _points.Add(pos);
                _last = pos;
                full = _points.Count >= MaxPoints;
            }
            if (full)
            {
                A11yLog.Info("[RouteRecorder] 轨迹达点数上限，自动结束保存");
                FinishRecording();
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[RouteRecorder] 采样异常: {ex.Message}");
        }
    }

    /// <summary>结束录制：即时注入内存内置路线表 + 整表重写落盘 + 开发机复制回仓库。</summary>
    static void FinishRecording()
    {
        StopTimer();
        _recording = false;
        List<FVector> pts;
        double len;
        lock (Gate)
        {
            pts = new List<FVector>(_points);
            len = PathLength2D(pts);
            _points.Clear();
            _hasLast = false;
        }
        if (pts.Count < 3 || len < MinLengthCm)
        {
            A11yLog.Warning($"[RouteRecorder] 轨迹过短（{pts.Count} 点，全长 {len / 100:F0} 米），不保存");
            SpeakSafe("路线太短，未保存，请重新录制");
            return;
        }
        string note = "路线录制 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        var cp = RouteFollower.RegisterBundledRoute(_map, pts, note);   // 免重启：立即进内存内置表
        if (cp == null)
        {
            SpeakSafe("路线保存失败，请查看日志");
            return;
        }
        lock (Gate) _saved.Add(cp);
        string extra = RewriteFile(out string err);
        if (err.Length == 0) extra = CopyToRepo();
        else extra = "，文件重写失败：" + err;
        A11yLog.Info($"[RouteRecorder] ⏹ 路线已保存：{pts.Count} 点，全长 {len / 100:F0} 米（{_map}）{extra}");
        SpeakSafe($"路线已保存，{pts.Count} 个点，全长 {len / 100:F0} 米{extra}，可直接反向导航");
    }

    /// <summary>丢弃未完成录制（采样中断 / mod 卸载），不写盘。</summary>
    static void AbortNoSave()
    {
        StopTimer();
        _recording = false;
        lock (Gate) { _points.Clear(); _hasLast = false; }
        _map = "";
    }

    /// <summary>整表重写 mod 目录 bundled-paths.json（含随包旧路线，note 原样保留）。
    /// 返回 "" = 成功，否则错误信息。</summary>
    static string RewriteFile(out string err)
    {
        err = "";
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, PathFile);
        try
        {
            var routes = RouteFollower.BundledRouteSnapshot();
            var sb = new StringBuilder();
            sb.Append('[');
            for (int i = 0; i < routes.Count; i++)
            {
                var r = routes[i];
                sb.Append(i > 0 ? ",\n{" : "\n{");
                sb.Append("\"map\":\"").Append(EscapeJson(r.Map)).Append('"');
                if (r.Note.Length > 0)
                    sb.Append(",\"note\":\"").Append(EscapeJson(r.Note)).Append('"');
                sb.Append(",\"from\":").Append(VecJson(r.From));
                sb.Append(",\"to\":").Append(VecJson(r.To));
                sb.Append(",\"points\":[");
                for (int k = 0; k < r.Points.Count; k++)
                {
                    if (k > 0) sb.Append(',');
                    sb.Append(VecJson(r.Points[k]));
                }
                sb.Append("]}");
            }
            sb.Append('\n').Append(']');
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return "";
        }
        catch (Exception ex)
        {
            err = ex.Message;
            return err;
        }
    }

    /// <summary>开发机：把落盘文件复制回仓库（同 SkillTableSyncer 路径约定）。返回播报附加语。</summary>
    static string CopyToRepo()
    {
        try
        {
            if (Directory.Exists(RepoModDir))
            {
                string src = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, PathFile);
                File.Copy(src, Path.Combine(RepoModDir, PathFile), true);
                return "，已复制到开发仓库";
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[RouteRecorder] 复制仓库失败: {ex.Message}");
        }
        return "";
    }

    static string VecJson(FVector v)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        return "{\"x\":" + ((int)Math.Round(v.X)).ToString(c)
             + ",\"y\":" + ((int)Math.Round(v.Y)).ToString(c)
             + ",\"z\":" + ((int)Math.Round(v.Z)).ToString(c) + "}";
    }

    static string EscapeJson(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>轨迹 2D 全长（厘米，与路线累计距离同口径，不含高度）。</summary>
    static double PathLength2D(List<FVector> pts)
    {
        double total = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            double dx = pts[i].X - pts[i - 1].X;
            double dy = pts[i].Y - pts[i - 1].Y;
            total += Math.Sqrt(dx * dx + dy * dy);
        }
        return total;
    }

    static void StopTimer()
    {
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    static void SpeakSafe(string text)
    {
        try { A11yTolk.Speak(text, interrupt: true); }
        catch { }
    }
}
