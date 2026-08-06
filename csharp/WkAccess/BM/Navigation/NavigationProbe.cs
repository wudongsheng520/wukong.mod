using System.Collections.Generic;
using System.Text;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using UnrealEngine.Engine;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 探针/工具集（2026-08-06 清理：历史探针 P1-P10 使命完成已删）：
///   Ctrl+D5 锁血开关（Hp 持续写为 HpMax，防传送/扫描途中被怪打死；F3/F6 自动扫描内部依赖）
///   F2 空气墙枚举（BGWBlockingVolume 位置+尺寸落盘 maps/&lt;map&gt;-airwalls.json）
///   Ctrl+D0 精确导航探针 P-A/P-B：GSPathFind_FindPathAllForCS 参数语义 + buffer 布局（阶段1）
/// </summary>
internal static class NavigationProbe
{
    // ── 锁血（P3，保留） ──

    static readonly object HealthLock = new();
    static volatile bool _healthLockRunning;
    static int _healthLockRefs;
    static Thread? _healthThread;

    /// <summary>开启锁血（引用计数：自动扫描/传送补扫临时开启用）。开启瞬间立即写一次。</summary>
    public static void StartHealthLock()
    {
        lock (HealthLock)
        {
            _healthLockRefs++;
            if (_healthLockRunning) return;
            _healthLockRunning = true;
            _healthThread = new Thread(HealthLockLoop) { IsBackground = true, Name = "NavProbeHealthLock" };
            _healthThread.Start();
            A11yLog.Warning("[NavProbe] 锁血已开启");
        }
        ApplyHealthLock();
    }

    /// <summary>关闭锁血（引用计数归零才真正关闭）。</summary>
    public static void StopHealthLock()
    {
        lock (HealthLock)
        {
            if (_healthLockRefs > 0) _healthLockRefs--;
            if (_healthLockRefs > 0) return;
            _healthLockRunning = false;
            _healthThread = null;
            A11yLog.Warning("[NavProbe] 锁血已关闭");
        }
    }

    /// <summary>手动开关（Ctrl+D5）。</summary>
    public static void ToggleHealthLock()
    {
        lock (HealthLock)
        {
            if (_healthLockRefs > 0)
            {
                _healthLockRefs = 0;
                _healthLockRunning = false;
                _healthThread = null;
                A11yLog.Warning("[NavProbe] 锁血已关闭");
                A11yTolk.Speak("锁血已关闭", true);
                return;
            }
        }
        StartHealthLock();
        A11yTolk.Speak("锁血已开启", true);
    }

    static void HealthLockLoop()
    {
        while (_healthLockRunning)
        {
            try { FThreading.RunOnGameThread(ApplyHealthLock); } catch { }
            Thread.Sleep(100);
        }
    }

    static void ApplyHealthLock()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            float hpMax = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.HpMax);
            if (hpMax > 0)
                BGUFunctionLibraryCS.BGUSetAttrValue(player, EBGUAttrFloat.Hp, hpMax);
        }
        catch { }
    }

    // ── 空气墙枚举（F2，保留：BGWBlockingVolume 位置+尺寸落盘） ──

    public static void RunAirWallEnum()
    {
        A11yLog.Warning("[NavProbe] === 空气墙枚举开始 ===");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var world = WkUtils.GetWorld();
                        if (world == null) return;
                        var mapName = GameState.CurrentMapName;
                        var sb = new System.Text.StringBuilder();
                        sb.AppendLine("{");
                        sb.AppendLine($"  \"map\": \"{mapName}\",");
                        var all = new List<string>();
                        int total = 0;
                        UClass cls = null;
                        try { cls = b1.BGUFunctionLibraryManaged.FindOrLoadClass("/Script/UnrealExtent.BGWBlockingVolume"); } catch { }
                        if (cls == null)
                        {
                            A11yLog.Error("[NavProbe] BGWBlockingVolume 类加载失败");
                            return;
                        }
                        var actors = UGameplayStatics.GetAllActorsOfClass(world, cls);
                        A11yLog.Info($"[NavProbe] BGWBlockingVolume: {actors?.Length ?? 0} 个");
                        if (actors != null)
                        {
                            foreach (var a in actors)
                            {
                                if (a == null || a.IsDestroyed) continue;
                                var loc = a.GetActorLocation();
                                a.GetActorBounds(false, out var origin, out var extent);
                                all.Add($"    {{\"x\":{(int)loc.X},\"y\":{(int)loc.Y},\"z\":{(int)loc.Z},\"cx\":{(int)origin.X},\"cy\":{(int)origin.Y},\"cz\":{(int)origin.Z},\"sx\":{(int)extent.X},\"sy\":{(int)extent.Y},\"sz\":{(int)extent.Z}}}");
                                total++;
                                if (total <= 15)
                                    A11yLog.Info($"[NavProbe]   {WkUtils.GetClassName(a)} {a.GetName()} 位置=({loc.X:F0},{loc.Y:F0},{loc.Z:F0}) 半尺寸=({extent.X:F0},{extent.Y:F0},{extent.Z:F0})");
                            }
                        }
                        sb.AppendLine($"  \"count\": {total},");
                        sb.AppendLine("  \"walls\": [");
                        sb.AppendLine(string.Join(",\n", all));
                        sb.AppendLine("  ]");
                        sb.AppendLine("}");
                        var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
                        var dir = Path.Combine(modDir, "maps");
                        Directory.CreateDirectory(dir);
                        var safeName = mapName.Replace("/", "_").Replace("\\", "_").Replace(":", "_");
                        var path = Path.Combine(dir, $"{safeName}-airwalls.json");
                        File.WriteAllText(path, sb.ToString(), System.Text.Encoding.UTF8);
                        A11yLog.Warning($"[NavProbe] 已保存 {total} 个空气墙: {path}");
                        A11yTolk.Speak($"空气墙枚举完成，共{total}个", true);
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[NavProbe] 枚举异常: {ex}");
                    }
                });
            }
            catch { }
            A11yLog.Warning("[NavProbe] === 空气墙枚举结束 ===");
        });
    }

    // ── P-A/P-B 探针：GSPathFind_FindPathAllForCS 参数语义 + buffer 布局（精确导航大方向二 阶段1） ──

    /// <summary>渐进探针阶段：每按一次 Ctrl+D0 执行一个阶段（崩溃后重启从阶段 0 重来，日志定位）</summary>
    static int _probeStage;

    /// <summary>
    /// 精确导航探针 P-A（Ctrl+D0）：渐进式探测 GSPathFind 图数据可导出性。
    /// 进度：① 阶段0 已验证 IsPointFree(0,...) 可用 → mapId=0 有效 ② FindPathAll 布局连崩两次（参数语义未知，native 越界）
    /// 新方向：GetMapBlockVal(mapId, UInt16, UInt16) 纯读、UInt16 参数无越界风险——若能导出整图，离线重建+自跑 A*，绕开 FindPathAll。
    /// 阶段规划：
    ///   0: IsPointFree(0,...) 验证（已过）
    ///   1: GetMapBlockVal 抽样（几个关键格）
    ///   2: GetMapBlockVal 网格扫描（512×512 步长 8，统计值分布）
    ///   3: 全量导出落盘 maps/&lt;map&gt;-gspath.json（阶段2有数据才执行）
    /// </summary>
    public static void FindPathAllProbe()
    {
        int stage = _probeStage;
        _probeStage = (stage + 1) % 4;
        A11yLog.Warning($"[P-A] === 阶段 {stage} 开始 ===");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed)
                        {
                            A11yLog.Error("[P-A] 玩家无效");
                            return;
                        }
                        var pos = player.GetActorLocation();
                        if (pos.X > -2000f)
                        {
                            A11yLog.Error($"[P-A] 玩家 X={pos.X:F0} 在图外区（X>-2000），拒绝调用 GSPathFind（防崩）");
                            return;
                        }
                        A11yLog.Warning($"[P-A] 阶段{stage} 玩家=({pos.X:F0},{pos.Y:F0},{pos.Z:F0})");

                        switch (stage)
                        {
                            case 0: ProbeIsPointFree((int)pos.X, (int)pos.Y); break;
                            case 1: ProbeGetMapBlockVal(); break;
                            case 2: ProbeGridScan(); break;
                            case 3: ProbeExportFullMap(); break;
                        }
                        A11yLog.Warning($"[P-A] === 阶段 {stage} 结束 ===");
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[P-A] 阶段{stage} 异常: {ex}");
                    }
                });
            }
            catch { }
        });
    }

    /// <summary>阶段0：IsPointFree(mapId=0, x, y, unitSize, unitType)——最轻量，验证 mapId=0 是否有效图句柄。</summary>
    static void ProbeIsPointFree(int sx, int sy)
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_IsPointFree;
        if (f == null) { A11yLog.Error("[P-A] IsPointFree 委托未绑定"); return; }
        A11yLog.Warning($"[P-A] 阶段0: IsPointFree(0, {sx}, {sy}, (char)2, (char)0) 调用...");
        int r = f(0, sx, sy, (char)2, (char)0);
        A11yLog.Warning($"[P-A] 阶段0: 返回={r} (0=空闲/可走, 1=阻挡)");
        // 再验证一个远点，确认图有数据（非全 0 空图）
        int r2 = f(0, sx + 5000, sy + 5000, (char)2, (char)0);
        A11yLog.Warning($"[P-A] 阶段0: 远点(+50m,+50m) 返回={r2}");
    }

    /// <summary>阶段1：GetMapBlockVal 抽样——探测格子索引语义（0/边界/越界），确定图尺寸。</summary>
    static void ProbeGetMapBlockVal()
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_GetMapBlockVal;
        if (f == null) { A11yLog.Error("[P-A] GetMapBlockVal 委托未绑定"); return; }
        A11yLog.Warning("[P-A] 阶段1: GetMapBlockVal(0, 格子x, 格子y) 抽样");
        int[] probes = { 0, 1, 10, 100, 255, 256, 300, 511, 512, 1000, 65535 };
        foreach (int v in probes)
        {
            try
            {
                int r = f(0, (ushort)v, (ushort)v);
                A11yLog.Warning($"[P-A]   格({v},{v}) -> {r}");
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[P-A]   格({v},{v}) 异常: {ex.Message}");
            }
        }
        // 零附近十字扫描：判断原点语义
        var sb = new System.Text.StringBuilder("[P-A] 阶段1 原点带: ");
        for (int i = 0; i < 8; i++)
        {
            sb.Append($"({i},0)={f(0, (ushort)i, 0)} ");
        }
        A11yLog.Warning(sb.ToString());
    }

    /// <summary>阶段2：GetMapBlockVal 网格扫描——512×512 步长 8，统计值分布（判断图是否有阻挡数据）。</summary>
    static void ProbeGridScan()
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_GetMapBlockVal;
        if (f == null) { A11yLog.Error("[P-A] GetMapBlockVal 委托未绑定"); return; }
        A11yLog.Warning("[P-A] 阶段2: 512×512 网格扫描（步长 8）开始");
        var dist = new Dictionary<int, int>();
        int nonzero = 0, total = 0;
        for (int y = 0; y < 512; y += 8)
        {
            for (int x = 0; x < 512; x += 8)
            {
                int r = f(0, (ushort)x, (ushort)y);
                dist[r] = dist.TryGetValue(r, out var c) ? c + 1 : 1;
                if (r != 0) nonzero++;
                total++;
            }
        }
        A11yLog.Warning($"[P-A] 阶段2: 采样 {total} 格，非零 {nonzero}，值分布: {string.Join(" ", dist.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}x{kv.Value}"))}");
        // 再扫大范围 4096×4096 步长 64（探测图尺寸上限）
        int big = 0;
        for (int y = 0; y < 4096; y += 64)
        {
            for (int x = 0; x < 4096; x += 64)
            {
                try { if (f(0, (ushort)x, (ushort)y) != 0) big++; }
                catch { }
            }
        }
        A11yLog.Warning($"[P-A] 阶段2: 4096×4096 步长64 非零={big}");
    }

    /// <summary>阶段3：全量导出寻路图（512×512 每格 1 值，紧凑位图）落盘 maps/&lt;map&gt;-gspath.json。</summary>
    static void ProbeExportFullMap()
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_GetMapBlockVal;
        if (f == null) { A11yLog.Error("[P-A] GetMapBlockVal 委托未绑定"); return; }
        A11yLog.Warning("[P-A] 阶段3: 全量导出 512×512 开始（262144 次读取）");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var sb = new System.Text.StringBuilder(512 * 512 / 8 * 4 + 512);
        sb.Append("{\"map\":\"").Append(GameState.CurrentMapName).Append("\",\"size\":512,\"bits\":\"");
        int run0 = 0;
        for (int y = 0; y < 512; y++)
        {
            for (int x = 0; x < 512; x++)
            {
                int r = f(0, (ushort)x, (ushort)y);
                // 值 0=空(可走)，非 0=阻挡 → 位图（每格 1 bit，行主序）
                sb.Append(r == 0 ? '0' : '1');
                if (r == 0) run0++;
            }
        }
        sb.Append("\",\"zero\":" + run0 + ",\"ms\":" + sw.ElapsedMilliseconds + "}");
        try
        {
            var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
            var dir = Path.Combine(modDir, "maps");
            Directory.CreateDirectory(dir);
            var safeName = GameState.CurrentMapName.Replace("/", "_").Replace("\\", "_").Replace(":", "_");
            var path = Path.Combine(dir, $"{safeName}-gspath.json");
            File.WriteAllText(path, sb.ToString(), System.Text.Encoding.UTF8);
            A11yLog.Warning($"[P-A] 阶段3: 已导出 {path} ({sw.ElapsedMilliseconds}ms, 空 {run0}/262144)");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[P-A] 阶段3 落盘失败: {ex.Message}");
        }
    }
}
