using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 自动采样（Ctrl+D7，2026-09-13 深夜新增）。
///
/// <para>按一次：把当前章节所有"空白区目标点"依次瞬移过去，每个点等流送 3 秒后自动打一条
/// ★采样行（真实坐标 + 真实 Z + 离线高度对比），全部采完自动传送回按键盘时的原点。</para>
///
/// <para>目标点来自随 mod 打包的 sampling-targets.json（离线生成：无地形高度的大空白区，
/// 150 米间距网格点，z = 附近已知高度 + 3 米安全垫）。再按一次 = 中途取消（不回原点）。</para>
/// </summary>
internal static class AutoSampler
{
    static volatile bool _running;
    static volatile bool _alive = true;

    internal static void Toggle()
    {
        if (_running)
        {
            _running = false;
            A11yTolk.Speak("自动采样取消", interrupt: true);
            A11yLog.Info("[AutoSample] 用户取消");
            return;
        }
        var targets = LoadTargets();
        if (targets == null || targets.Count == 0)
        {
            A11yTolk.Speak("当前地图没有自动采样目标", interrupt: true);
            return;
        }
        _running = true;
        A11yTolk.Speak("开始自动采样，共 " + targets.Count + " 个点", interrupt: true);

        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var pawn = WkUtils.GetControlledPawn();
                if (pawn == null || pawn.IsDestroyed) { _running = false; return; }
                FVector origin = default;
                FThreading.RunOnGameThread(() =>
                {
                    var p = WkUtils.GetControlledPawn();
                    if (p != null && !p.IsDestroyed) origin = p.GetActorLocation();
                });
                await System.Threading.Tasks.Task.Delay(200);
                if (!_alive || !_running) return;

                int done = 0, skipped = 0;
                for (int i = 0; i < targets.Count; i++)
                {
                    if (!_alive || !_running) return;
                    var t = targets[i];
                    // 1) 瞬移过去
                    FThreading.RunOnGameThread(() =>
                    {
                        try
                        {
                            var p = WkUtils.GetControlledPawn();
                            if (p == null || p.IsDestroyed) return;
                            b1.BGUFuncLibActorTransformCS.BGUSetActorLocation(
                                p, new FVector((float)t.X, (float)t.Y, (float)t.Z), false, true, false, false);
                        }
                        catch (Exception ex) { A11yLog.Error("[AutoSample] 瞬移异常: " + ex.Message); }
                    });
                    // 2) 等落地 + 地形流送
                    await System.Threading.Tasks.Task.Delay(3000);
                    if (!_alive || !_running) return;
                    // 3) 核验 + 采样
                    bool moved = false;
                    FThreading.RunOnGameThread(() =>
                    {
                        try
                        {
                            var p = WkUtils.GetControlledPawn();
                            if (p == null || p.IsDestroyed) return;
                            var cur = p.GetActorLocation();
                            double dx = cur.X - t.X, dy = cur.Y - t.Y;
                            double d = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                            if (d > 200) { skipped++; return; }   // 没瞬移成功，跳过
                            moved = true;
                            string mapName = GameState.CurrentMapName ?? "";
                            int mapId = AreasData.MapIdFromMapName(mapName);
                            string hPart;
                            var hOff = TerrainHeight.GetHeightBest(cur.X, cur.Y, cur.Z, out string hTile, out int hCand);
                            if (hOff.HasValue)
                            {
                                double diff = hOff.Value - cur.Z;
                                hPart = "离线高 " + F(hOff.Value) + " 真实 " + F(cur.Z) + " 误差 " + F(diff)
                                    + "cm (" + F(diff / 100) + "米) 候选层 " + hCand + " (" + hTile + ")";
                            }
                            else hPart = "离线高 无地形数据（空白区）";
                            A11yLog.Info("[AutoSample] ★采样行: map=" + mapId + " x=" + F(cur.X) + " y=" + F(cur.Y)
                                + " z=" + F(cur.Z) + " | " + hPart);
                            done++;
                        }
                        catch (Exception ex) { A11yLog.Error("[AutoSample] 采样异常: " + ex.Message); }
                    });
                    await System.Threading.Tasks.Task.Delay(400);
                    if (!moved) A11yLog.Info("[AutoSample] 跳过目标 " + (i + 1) + "（瞬移未生效）");
                    if ((i + 1) % 5 == 0)
                        A11yTolk.Speak("自动采样 " + (i + 1) + " / " + targets.Count, interrupt: true);
                }
                // 4) 回原点
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var p = WkUtils.GetControlledPawn();
                        if (p == null || p.IsDestroyed) return;
                        b1.BGUFuncLibActorTransformCS.BGUSetActorLocation(
                            p, new FVector(origin.X, origin.Y, origin.Z + 200), false, true, false, false);
                    }
                    catch (Exception ex) { A11yLog.Error("[AutoSample] 回原点异常: " + ex.Message); }
                });
                await System.Threading.Tasks.Task.Delay(800);
                A11yLog.Info("[AutoSample] 完成: 采样 " + done + " 个，跳过 " + skipped + " 个");
                A11yTolk.Speak("自动采样完成，采了 " + done + " 个点，已回到原地", interrupt: true);
            }
            catch (Exception ex)
            {
                A11yLog.Error("[AutoSample] 异常: " + ex.Message);
                A11yTolk.Speak("自动采样出错", interrupt: true);
            }
            finally { _running = false; }
        });
    }

    static List<SampleTarget> LoadTargets()
    {
        try
        {
            string modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
            foreach (var cand in new[]
            {
                Path.Combine(modDir, "sampling-targets.json"),
                @"E:\mod\wukong.mod\csharp\WkAccess\sampling-targets.json",
            })
            {
                if (!File.Exists(cand)) continue;
                string text = File.ReadAllText(cand, System.Text.Encoding.UTF8);
                int mapId = AreasData.MapIdFromMapName(GameState.CurrentMapName ?? "");
                string key = "\"" + mapId + "\"";
                int ki = text.IndexOf(key, StringComparison.Ordinal);
                if (ki < 0) return null;
                int li = text.IndexOf('[', ki);
                if (li < 0) return null;
                int ri = text.IndexOf(']', li);
                if (ri < 0) return null;
                string arr = text.Substring(li + 1, ri - li - 1);
                var list = new List<SampleTarget>();
                int p = 0;
                while ((p = arr.IndexOf('{', p)) >= 0)
                {
                    int e = arr.IndexOf('}', p);
                    if (e < 0) break;
                    var t = new SampleTarget
                    {
                        X = JNum(arr, p, e, "x"),
                        Y = JNum(arr, p, e, "y"),
                        Z = JNum(arr, p, e, "z"),
                        Label = JStr(arr, p, e, "label") ?? "",
                    };
                    if (!double.IsNaN(t.X) && !double.IsNaN(t.Y) && !double.IsNaN(t.Z)) list.Add(t);
                    p = e + 1;
                }
                return list;
            }
            return null;
        }
        catch (Exception ex)
        {
            A11yLog.Warning("[AutoSample] 目标文件读取失败: " + ex.Message);
            return null;
        }
    }

    static string JStr(string s, int from, int to, string k)
    {
        string pat = "\"" + k + "\"";
        int i = s.IndexOf(pat, from, to - from, StringComparison.Ordinal);
        if (i < 0) return null;
        i = s.IndexOf(':', i + pat.Length);
        if (i < 0 || i > to) return null;
        i = s.IndexOf('"', i + 1);
        if (i < 0 || i > to) return null;
        int j = s.IndexOf('"', i + 1);
        if (j < 0 || j > to) return null;
        return s.Substring(i + 1, j - i - 1);
    }
    static double JNum(string s, int from, int to, string k)
    {
        string pat = "\"" + k + "\"";
        int i = s.IndexOf(pat, from, to - from, StringComparison.Ordinal);
        if (i < 0) return double.NaN;
        i = s.IndexOf(':', i + pat.Length);
        if (i < 0 || i > to) return double.NaN;
        i++;
        while (i < s.Length && s[i] == ' ') i++;
        int j = i;
        while (j < s.Length && (char.IsDigit(s[j]) || s[j] == '-' || s[j] == '+' || s[j] == '.')) j++;
        return double.TryParse(s.Substring(i, j - i), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
    }

    static string F(double v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

    sealed class SampleTarget
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public string Label { get; set; }
    }
}
