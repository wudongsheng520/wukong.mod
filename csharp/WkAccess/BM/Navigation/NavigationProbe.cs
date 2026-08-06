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
    /// 精确导航探针（Ctrl+D0）v3：放弃 FindPathAll/GetMapBlockVal（连崩 3 次，native 无校验，游戏封死完整寻路 API）。
    /// 改用已验证安全且权威的 IsLineThrough（线段判定）验证"AI 加密网格"方案可行性：
    ///   阶段0: IsPointFree 点判定对照（已过：返回 0=可走，mapId=0 有效）
    ///   阶段1: IsLineThrough 已知墙内/墙外对照（用玩家附近空气墙坐标验证判据权威）
    ///   阶段2: IsLineThrough 性能（1000 次 5m 段计时）+ 5m 网格局部采样正确性
    ///   阶段3: AI 网格原型：从玩家位置 5m 步长 BFS 300m，统计节点/耗时，落盘 fine 图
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
                            case 1: ProbeLineThroughControl((int)pos.X, (int)pos.Y); break;
                            case 2: ProbeLineThroughPerf((int)pos.X, (int)pos.Y); break;
                            case 3: ProbeAiGrid((int)pos.X, (int)pos.Y, pos.Z); break;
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

    /// <summary>阶段1：IsLineThrough 对照——玩家附近已知空气墙处判堵，开阔处判通。</summary>
    static void ProbeLineThroughControl(int sx, int sy)
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_IsLineThroughForCS;
        if (f == null) { A11yLog.Error("[P-A] IsLineThroughForCS 委托未绑定"); return; }
        A11yLog.Warning("[P-A] 阶段1: IsLineThrough 对照（空气墙坐标来自 airwalls.json）");
        // 已知黑风山空气墙样本（从 airwalls.json 摘取，均为 X<0 图内）
        var walls = new (int x, int y, int sx, int sy)[]
        {
            (-68701, 40341, 477, 413),
            (-12463, 31016, 3746, 1329),
            (-59215, 20581, 1120, 553),
            (-15517, 40438, 1569, 1677),
        };
        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4096);
        try
        {
            foreach (var w in walls)
            {
                // 从墙中心向外 10m 的线段（跨墙边界）：应判"被挡"
                char r1 = f(w.x - 500, w.y, w.x + 500, w.y, (char)2, (char)0, buf);
                char r2 = f(w.x, w.y - 500, w.x, w.y + 500, (char)2, (char)0, buf);
                A11yLog.Warning($"[P-A]   墙({w.x},{w.y}): 横穿={((int)r1 != 0 ? "被挡" : "通畅")} 纵穿={((int)r2 != 0 ? "被挡" : "通畅")}");
            }
            // 玩家前方 10m 直线（开阔地）：应判通畅
            char r3 = f(sx, sy, sx + 1000, sy, (char)2, (char)0, buf);
            A11yLog.Warning($"[P-A]   玩家正东 10m: {(r3 == 0 ? "通畅" : "被挡")}");
            char r4 = f(sx, sy, sx, sy + 1000, (char)2, (char)0, buf);
            A11yLog.Warning($"[P-A]   玩家正北 10m: {(r4 == 0 ? "通畅" : "被挡")}");
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
    }

    /// <summary>阶段2：IsLineThrough 性能——1000 次 5m 段计时；并验证 5m 网格局部判定稳定。</summary>
    static void ProbeLineThroughPerf(int sx, int sy)
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_IsLineThroughForCS;
        if (f == null) { A11yLog.Error("[P-A] IsLineThroughForCS 委托未绑定"); return; }
        A11yLog.Warning("[P-A] 阶段2: IsLineThrough 性能（1000 次 5m 段）");
        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4096);
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int blocked = 0;
            // 沿玩家北向 500m 每 5m 一段，交替横纵方向
            for (int i = 0; i < 1000; i++)
            {
                int x = sx + (i % 10) * 500;
                int y = sy + (i / 10) * 500;
                char r = (i % 2 == 0)
                    ? f(x, y, x + 500, y, (char)2, (char)0, buf)
                    : f(x, y, x, y + 500, (char)2, (char)0, buf);
                if (r != 0) blocked++;
            }
            sw.Stop();
            A11yLog.Warning($"[P-A] 阶段2: 1000 次耗时 {sw.ElapsedMilliseconds}ms（单次 {sw.ElapsedMilliseconds / 1000.0:F3}ms）被挡 {blocked}");

            // 5m 网格局部采样：以玩家为中心 50m 网格（10×10=100 点），横向相邻判定，统计通畅率
            int ok = 0, n = 0;
            for (int gy = 0; gy < 10; gy++)
            {
                for (int gx = 0; gx < 10; gx++)
                {
                    int x = sx + gx * 500, y = sy + gy * 500;
                    if (f(x, y, x + 500, y, (char)2, (char)0, buf) == 0) ok++;
                    n++;
                }
            }
            A11yLog.Warning($"[P-A] 阶段2: 玩家周边 50×50m 横向 5m 段通畅 {ok}/{n}");
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
    }

    /// <summary>阶段3：AI 网格原型——从玩家位置 5m 步长 BFS 300m（IsLineThrough 判据），统计节点/耗时。</summary>
    static void ProbeAiGrid(int sx, int sy, float sz)
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_IsLineThroughForCS;
        if (f == null) { A11yLog.Error("[P-A] IsLineThroughForCS 委托未绑定"); return; }
        const int Step = 500;          // 5m
        const int MaxDist = 30000;     // 300m
        const int MaxNodes = 20000;
        A11yLog.Warning("[P-A] 阶段3: AI 网格 BFS 原型（5m 步长 300m 半径）");
        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4096);
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var visited = new System.Collections.Generic.HashSet<(int, int)>();
            var queue = new Queue<(int x, int y)>();
            queue.Enqueue((sx, sy));
            visited.Add((sx, sy));
            int dirs = 8;
            int[] dx = { 500, 354, 0, -354, -500, -354, 0, 354 };
            int[] dy = { 0, 354, 500, 354, 0, -354, -500, -354 };
            int nodes = 0;
            while (queue.Count > 0 && nodes < MaxNodes)
            {
                var (x, y) = queue.Dequeue();
                nodes++;
                for (int d = 0; d < dirs; d++)
                {
                    int nx = x + dx[d], ny = y + dy[d];
                    long distSq = (long)(nx - sx) * (nx - sx) + (long)(ny - sy) * (ny - sy);
                    if (distSq > (long)MaxDist * MaxDist) continue;
                    if (!visited.Add((nx, ny))) continue;
                    // 只检查 X<-2000 的节点（图内），图外节点跳过不扩散
                    if (nx > -2000 || ny < -20000 || ny > 120000)
                    {
                        visited.Remove((nx, ny));
                        continue;
                    }
                    char r = f(x, y, nx, ny, (char)2, (char)0, buf);
                    if (r == 0) queue.Enqueue((nx, ny));
                    else visited.Remove((nx, ny));
                }
            }
            sw.Stop();
            double perNode = nodes > 0 ? sw.ElapsedMilliseconds / (double)nodes : 0;
            A11yLog.Warning($"[P-A] 阶段3: 节点 {nodes}，队列清空，耗时 {sw.ElapsedMilliseconds}ms（单节点 {perNode:F3}ms）");
            A11yLog.Warning($"[P-A] 阶段3: 结论——{(nodes > 2000 ? "AI 网格方案可行（节点量足）" : "节点过少，需检查判据/坐标过滤")}");
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
    }
}
