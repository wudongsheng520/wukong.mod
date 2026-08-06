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
    /// 精确导航探针 P-A/P-B（Ctrl+D0）：渐进式探测 GSPathFind_FindPathAllForCS。
    /// 第一次实测：全 0 参数组合直接崩溃（native 越界）——原因推断 = 布局猜错，首位应为 mapId（NewOneMap 返回 0 即当前图句柄）。
    /// 本版改为：一次按键只测一个候选布局（状态机），日志先行，崩溃可从日志定位到阶段。
    /// 安全：只在图内安全坐标调用（X&lt;-2000），buffer 65536 清零后传入。
    /// </summary>
    public static void FindPathAllProbe()
    {
        int stage = _probeStage;
        _probeStage = (stage + 1) % 6;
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
                        double yaw = PathGuidance.GetPlayerYaw() * System.Math.PI / 180.0;
                        int sx = (int)pos.X, sy = (int)pos.Y;
                        int exPos = sx + (int)(System.Math.Cos(yaw) * 10000f);
                        int eyPos = sy + (int)(System.Math.Sin(yaw) * 10000f);
                        if (exPos > -2000)
                        {
                            A11yLog.Error("[P-A] 终点 X 落在图外区，已改用正北方向");
                            exPos = sx; eyPos = sy + 10000;
                        }
                        A11yLog.Warning($"[P-A] 阶段{stage} 起点=({sx},{sy}) 终点=({exPos},{eyPos}) 玩家Z={pos.Z:F0}");

                        switch (stage)
                        {
                            case 0: ProbeIsPointFree(sx, sy); break;
                            case 1: ProbeFindPathLayoutA(sx, sy, exPos, eyPos); break;
                            case 2: ProbeFindPathLayoutB(sx, sy, exPos, eyPos); break;
                            case 3: ProbeFindPathLayoutC(sx, sy, exPos, eyPos); break;
                            case 4: ProbeFindPathLayoutD(sx, sy, exPos, eyPos); break;
                            case 5: ProbeFindPathLayoutE(sx, sy, exPos, eyPos); break;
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

    /// <summary>阶段1：FindPathAll(mapId=0, sx, sy, ex, ey, maxPoints=100, unitSize=2, unitType=0, buf)</summary>
    static void ProbeFindPathLayoutA(int sx, int sy, int exPos, int eyPos)
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_FindPathAllForCS;
        if (f == null) { A11yLog.Error("[P-A] FindPathAllForCS 委托未绑定"); return; }
        A11yLog.Warning($"[P-A] 阶段1: FindPathAll(0,{sx},{sy},{exPos},{eyPos}, 100, 2, (char)0, buf)");
        int ret = CallFindPathAll(f, 0, sx, sy, exPos, eyPos, 100, 2, (char)0);
        A11yLog.Warning($"[P-A] 阶段1: 返回={ret}");
        if (ret > 0) AnalyzeBuffer("阶段1", _lastDump);
    }

    /// <summary>阶段2：FindPathAll(sx, sy, ex, ey, mapId=0, maxPoints=100, unitSize=2, unitType=0, buf)——mapId 在第5位</summary>
    static void ProbeFindPathLayoutB(int sx, int sy, int exPos, int eyPos)
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_FindPathAllForCS;
        if (f == null) { A11yLog.Error("[P-A] FindPathAllForCS 委托未绑定"); return; }
        A11yLog.Warning($"[P-A] 阶段2: FindPathAll({sx},{sy},{exPos},{eyPos}, 0, 100, 2, (char)0, buf)");
        int ret = CallFindPathAll(f, sx, sy, exPos, eyPos, 0, 100, 2, (char)0);
        A11yLog.Warning($"[P-A] 阶段2: 返回={ret}");
        if (ret > 0) AnalyzeBuffer("阶段2", _lastDump);
    }

    /// <summary>阶段3：FindPathAll(sx, sy, ex, ey, maxPoints=100, unitSize=2, unitType=0, (char)0, buf)——6+1 布局，末位 char=0</summary>
    static void ProbeFindPathLayoutC(int sx, int sy, int exPos, int eyPos)
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_FindPathAllForCS;
        if (f == null) { A11yLog.Error("[P-A] FindPathAllForCS 委托未绑定"); return; }
        A11yLog.Warning($"[P-A] 阶段3: FindPathAll({sx},{sy},{exPos},{eyPos}, 100, 2, 0, (char)0, buf)");
        int ret = CallFindPathAll(f, sx, sy, exPos, eyPos, 100, 2, 0, (char)0);
        A11yLog.Warning($"[P-A] 阶段3: 返回={ret}");
        if (ret > 0) AnalyzeBuffer("阶段3", _lastDump);
    }

    /// <summary>阶段4：FindPathAll(sx, sy, ex, ey, maxPoints=100, unitSize=2, 0, (char)2, buf)——p8=unitSize=2</summary>
    static void ProbeFindPathLayoutD(int sx, int sy, int exPos, int eyPos)
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_FindPathAllForCS;
        if (f == null) { A11yLog.Error("[P-A] FindPathAllForCS 委托未绑定"); return; }
        A11yLog.Warning($"[P-A] 阶段4: FindPathAll({sx},{sy},{exPos},{eyPos}, 100, 2, 0, (char)2, buf)");
        int ret = CallFindPathAll(f, sx, sy, exPos, eyPos, 100, 2, 0, (char)2);
        A11yLog.Warning($"[P-A] 阶段4: 返回={ret}");
        if (ret > 0) AnalyzeBuffer("阶段4", _lastDump);
    }

    /// <summary>阶段5：FindPathAll(sx, sy, ex, ey, maxPoints=100, 0, 0, (char)2, buf)——unitSize 在 p8，p6/p7=0</summary>
    static void ProbeFindPathLayoutE(int sx, int sy, int exPos, int eyPos)
    {
        var f = b1.BGW_NativeFuncs.GSPathFind_FindPathAllForCS;
        if (f == null) { A11yLog.Error("[P-A] FindPathAllForCS 委托未绑定"); return; }
        A11yLog.Warning($"[P-A] 阶段5: FindPathAll({sx},{sy},{exPos},{eyPos}, 100, 0, 0, (char)2, buf)");
        int ret = CallFindPathAll(f, sx, sy, exPos, eyPos, 100, 0, 0, (char)2);
        A11yLog.Warning($"[P-A] 阶段5: 返回={ret}");
        if (ret > 0) AnalyzeBuffer("阶段5", _lastDump);
    }

    static byte[] _lastDump = new byte[0];

    /// <summary>调用 FindPathAllForCS（buffer 清零 65536），调用后立刻 dump 前 256 字节。</summary>
    static int CallFindPathAll(object f,
        int p1, int p2, int p3, int p4, int p5, int p6, int p7, char p8)
    {
        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(65536);
        try
        {
            System.Runtime.InteropServices.Marshal.Copy(new byte[65536], 0, buf, 65536);
            int ret = (int)f.GetType().GetMethod("Invoke").Invoke(f, new object[] { p1, p2, p3, p4, p5, p6, p7, p8, buf });
            _lastDump = new byte[256];
            System.Runtime.InteropServices.Marshal.Copy(buf, _lastDump, 0, 256);
            return ret;
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>分析 buffer：按 12B(3×float)/16B(4×float)/8B(2×int)/4B(int) 尝试解析，找出像路径点的布局。</summary>
    static void AnalyzeBuffer(string tag, byte[] b)
    {
        try
        {
            int firstNonZero = -1;
            for (int i = 0; i < b.Length; i++)
            {
                if (b[i] != 0) { firstNonZero = i; break; }
            }
            A11yLog.Warning($"[P-A] {tag} 首非零偏移={firstNonZero} 前32字节={BitConverter.ToString(b, 0, 32)}");

            var s12 = new System.Text.StringBuilder($"[{tag} 12B-float] ");
            for (int i = 0; i < 8 * 12; i += 12)
            {
                if (i + 12 > b.Length) break;
                float x = BitConverter.ToSingle(b, i), y = BitConverter.ToSingle(b, i + 4), z = BitConverter.ToSingle(b, i + 8);
                if (x != 0 || y != 0 || z != 0)
                    s12.Append($"({x:F0},{y:F0},{z:F0}) ");
            }
            A11yLog.Warning(s12.ToString());

            var s8 = new System.Text.StringBuilder($"[{tag} 8B-int] ");
            for (int i = 0; i < 12 * 8; i += 8)
            {
                if (i + 8 > b.Length) break;
                int x = BitConverter.ToInt32(b, i), y = BitConverter.ToInt32(b, i + 4);
                if (x != 0 || y != 0)
                    s8.Append($"({x},{y}) ");
            }
            A11yLog.Warning(s8.ToString());
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[P-A] 分析异常: {ex.Message}");
        }
    }
}
