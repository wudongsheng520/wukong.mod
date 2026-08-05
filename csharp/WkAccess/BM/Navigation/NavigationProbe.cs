using System.Collections.Generic;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using UnrealEngine.Engine;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 阶段 0 探针（扫图方案可行性验证，2026-08-05）：
///   Ctrl+D4 直线推进对比（P1 短距 sweep 传送落点 + P2 空气墙判定对比：sweep 落点 vs 射线 vs GSPathFind）
///   Ctrl+D5 锁血开关（P3：Hp 持续写为 HpMax，防扫描途中被怪打死）
///   Ctrl+D6 九点采样循环稳定性（P4：中心+8方向 2m，连续 100 次传送-采样，验证漂移/失败率）
/// 所有探针结束都会把玩家传送回原位。
/// </summary>
internal static class NavigationProbe
{
    // ── 锁血（P3） ──

    static readonly object HealthLock = new();
    static volatile bool _healthLockRunning;
    static int _healthLockRefs;
    static Thread? _healthThread;

    /// <summary>开启锁血（引用计数：探针临时开启用，P3 手动开关也用）。开启瞬间立即写一次。</summary>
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

    // ── P1+P2 直线推进对比（Ctrl+D4） ──

    const float WalkStepCm = 200f;        // 每步 2 米
    const int WalkSteps = 10;             // 共 20 米
    const float JudgeDistCm = 300f;       // 射线/GSPathFind 判定距离

    sealed class StepResult
    {
        public int Step;
        public FVector Target;
        public bool SweepOk;          // SetActorLocation sweep 是否成功
        public FVector Actual;        // 实际落点
        public float DevCm;           // 实际落点与目标偏差
        public bool HitBlocked;       // hit.BlockingHit
        public FVector HitPoint;      // 命中点（撞墙时）
        public bool? RayOk;           // 射线判定
        public bool? PathOk;          // GSPathFind 判定
    }

    public static void RunWalkProbe()
    {
        A11yLog.Warning("[NavProbe] === P1+P2 直线推进开始（正对前方，2m/步 x 10 步 = 20m）===");
        bool wasLocked;
        lock (HealthLock) wasLocked = _healthLockRefs > 0;
        StartHealthLock();
        ThreadPool.QueueUserWorkItem(_ => WalkProbeLoop(wasLocked));
    }

    static void WalkProbeLoop(bool restoreLock)
    {
        var results = new List<StepResult>();
        FVector origin = default;
        double rad = 0;
        bool hasOrigin = false;
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                origin = player.GetActorLocation();
                hasOrigin = true;
                rad = PathGuidance.GetPlayerYaw() * System.Math.PI / 180.0;
            });
            if (!hasOrigin)
            {
                A11yLog.Error("[NavProbe] 玩家无效，中止");
                A11yTolk.Speak("玩家无效，探针中止", true);
                if (!restoreLock) StopHealthLock();
                return;
            }

            float cos = (float)System.Math.Cos(rad);
            float sin = (float)System.Math.Sin(rad);
            FVector cur = origin;

            for (int i = 1; i <= WalkSteps; i++)
            {
                FVector target = new(cur.X + cos * WalkStepCm, cur.Y + sin * WalkStepCm, cur.Z);
                var r = new StepResult { Step = i, Target = target };
                int step = i;
                FThreading.RunOnGameThread(() =>
                {
                    var player = WkUtils.GetControlledPawn();
                    if (player == null || player.IsDestroyed) return;
                    r.SweepOk = player.SetActorLocation(target, true, out var h, true);
                    var ip = h.ImpactPoint;
                    r.Actual = player.GetActorLocation();
                    r.DevCm = DistanceCm(target, r.Actual);
                    r.HitBlocked = h.BlockingHit;
                    r.HitPoint = new FVector(ip.X, ip.Y, ip.Z);
                    var start = player.GetActorLocation();
                    r.RayOk = PathGuidance.CanWalkDirection(start, rad, JudgeDistCm, JudgeDistCm + 100f);
                    r.PathOk = !(PathGuidance.IsLineThrough(start, rad, JudgeDistCm) ?? false);
                });
                results.Add(r);

                string sweepDesc = !r.SweepOk ? "撞墙" : (r.DevCm < 10f ? "OK" : $"滑动{r.DevCm:F0}cm");
                A11yLog.Info($"[NavProbe] 步{step}: sweep={sweepDesc} 射线={(r.RayOk == true ? "通" : "堵")} 寻路图={(r.PathOk == true ? "通" : "堵")} 偏差={r.DevCm:F0}cm hit={r.HitBlocked}");

                if (!r.SweepOk || r.DevCm >= 60f)
                {
                    float dz = r.HitPoint.Z - origin.Z;
                    A11yLog.Warning($"[NavProbe] 第 {step} 步被挡（偏差 {r.DevCm:F0}cm），命中点=({r.HitPoint.X:F0},{r.HitPoint.Y:F0},{r.HitPoint.Z:F0}) 与起点高差={dz:F0}cm，停止推进");
                    if (System.Math.Abs(dz) > 60f)
                    {
                        A11yTolk.Speak($"前方是陡坡或悬崖，不是墙。请换一块平地再测试", true);
                    }
                    else
                    {
                        A11yTolk.Speak($"第{step}步被阻挡，阻挡物距你约{step * WalkStepCm / 100f:F1}米", true);
                    }
                    break;
                }
                cur = r.Actual;
                Thread.Sleep(180);
            }

            A11yLog.Warning($"[NavProbe] === 汇总（{results.Count} 步）===");
            foreach (var r in results)
            {
                A11yLog.Info($"[NavProbe] 步{r.Step}: sweep={(r.SweepOk ? (r.DevCm < 10f ? "OK" : $"滑{r.DevCm:F0}") : "BLOCK")} 射线={(r.RayOk == true ? "通" : "堵")} 寻路图={(r.PathOk == true ? "通" : "堵")}");
            }
            int blockStep = results.FindIndex(r => !r.SweepOk || r.DevCm >= 60f);
            if (blockStep >= 0)
                A11yTolk.Speak($"第{blockStep + 1}步撞墙，墙距约{((blockStep + 1) * WalkStepCm) / 100f:F1}米", true);
            else
                A11yTolk.Speak("全程通畅，推进20米无阻挡", true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[NavProbe] P1 异常: {ex}");
        }
        finally
        {
            // 恢复原位（sweep=false 强制放回，避免卡墙失败）
            if (hasOrigin)
            {
                try
                {
                    FThreading.RunOnGameThread(() =>
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player != null && !player.IsDestroyed)
                        {
                            player.SetActorLocation(origin, false, out var hit, true);
                            A11yLog.Info($"[NavProbe] 已恢复原位=({origin.X:F0},{origin.Y:F0},{origin.Z:F0})");
                        }
                    });
                }
                catch { }
            }
            if (!restoreLock) StopHealthLock();
            A11yLog.Warning("[NavProbe] === P1+P2 结束 ===");
        }
    }

    // ── P4 九点采样稳定性（Ctrl+D6） ──

    const int StabilityLoopCount = 100;   // 传送次数
    const float StabilityRadiusCm = 200f; // 八方向半径 2 米
    const float DriftThresholdCm = 30f;   // 漂移阈值

    public static void RunStabilityProbe()
    {
        A11yLog.Warning($"[NavProbe] === P4 九点采样稳定性开始（中心+8方向2m，循环 {StabilityLoopCount} 次传送）===");
        bool wasLocked;
        lock (HealthLock) wasLocked = _healthLockRefs > 0;
        StartHealthLock();
        ThreadPool.QueueUserWorkItem(_ => StabilityProbeLoop(wasLocked));
    }

    static void StabilityProbeLoop(bool restoreLock)
    {
        FVector origin = default;
        bool hasOrigin = false;
        int failCount = 0;
        int driftCount = 0;
        int okCount = 0;
        float maxDrift = 0;
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                origin = player.GetActorLocation();
                hasOrigin = true;
            });
            if (!hasOrigin)
            {
                A11yLog.Error("[NavProbe] 玩家无效，中止");
                if (!restoreLock) StopHealthLock();
                return;
            }

            // 9 点：中心 + 8 方向
            var offsets = new List<FVector>();
            for (int d = 0; d < 8; d++)
            {
                double a = d * System.Math.PI / 4.0;
                offsets.Add(new FVector((float)System.Math.Cos(a) * StabilityRadiusCm,
                    (float)System.Math.Sin(a) * StabilityRadiusCm, 0));
            }

            for (int i = 0; i < StabilityLoopCount; i++)
            {
                FVector offset = offsets[i % offsets.Count];
                FVector target = new(origin.X + offset.X, origin.Y + offset.Y, origin.Z);
                bool sweepOk = false;
                FThreading.RunOnGameThread(() =>
                {
                    var player = WkUtils.GetControlledPawn();
                    if (player == null || player.IsDestroyed) return;
                    sweepOk = player.SetActorLocation(target, true, out var hit, true);
                });
                Thread.Sleep(150);
                FVector sample = default;
                FThreading.RunOnGameThread(() =>
                {
                    var player = WkUtils.GetControlledPawn();
                    if (player != null && !player.IsDestroyed) sample = player.GetActorLocation();
                });

                float dev = sweepOk ? DistanceCm(target, sample) : -1f;
                if (!sweepOk) failCount++;
                else if (dev > DriftThresholdCm) { driftCount++; maxDrift = System.Math.Max(maxDrift, dev); }
                else okCount++;
                if (i % 10 == 9)
                    A11yLog.Info($"[NavProbe] P4 进度 {i + 1}/{StabilityLoopCount}: 成功={okCount} 失败={failCount} 漂移={driftCount} 最大漂移={maxDrift:F0}cm");
                Thread.Sleep(50);
            }
            A11yLog.Warning($"[NavProbe] P4 汇总: 成功={okCount} 传送失败={failCount} 漂移>{DriftThresholdCm}cm={driftCount} 最大漂移={maxDrift:F0}cm");
            A11yTolk.Speak($"稳定性测试完成。传送成功{okCount}次，失败{failCount}次，漂移{driftCount}次，最大漂移{maxDrift:F0}厘米", true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[NavProbe] P4 异常: {ex}");
        }
        finally
        {
            if (hasOrigin)
            {
                try
                {
                    FThreading.RunOnGameThread(() =>
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player != null && !player.IsDestroyed)
                        {
                            player.SetActorLocation(origin, false, out var hit, true);
                            A11yLog.Info($"[NavProbe] 已恢复原位=({origin.X:F0},{origin.Y:F0},{origin.Z:F0})");
                        }
                    });
                }
                catch { }
            }
            if (!restoreLock) StopHealthLock();
            A11yLog.Warning("[NavProbe] === P4 结束 ===");
        }
    }

    static float DistanceCm(FVector a, FVector b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return (float)System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    // ── P11 空气墙 Actor 枚举（F2）：读取全图空气墙位置+尺寸并落盘 ──

    public static void RunAirWallEnum()
    {
        A11yLog.Warning("[NavProbe] === P11 空气墙枚举开始 ===");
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
                            A11yLog.Error("[NavProbe] P11 BGWBlockingVolume 类加载失败");
                            return;
                        }
                        var actors = UGameplayStatics.GetAllActorsOfClass(world, cls);
                        A11yLog.Info($"[NavProbe] P11 BGWBlockingVolume: {actors?.Length ?? 0} 个");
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
                                    A11yLog.Info($"[NavProbe] P11   {WkUtils.GetClassName(a)} {a.GetName()} 位置=({loc.X:F0},{loc.Y:F0},{loc.Z:F0}) 半尺寸=({extent.X:F0},{extent.Y:F0},{extent.Z:F0})");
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
                        A11yLog.Warning($"[NavProbe] P11 已保存 {total} 个空气墙: {path}");
                        A11yTolk.Speak($"空气墙枚举完成，共{total}个", true);
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[NavProbe] P11 枚举异常: {ex}");
                    }
                });
            }
            catch { }
            A11yLog.Warning("[NavProbe] === P11 结束 ===");
        });
    }

    // ── P9 碰撞通道全测（Ctrl+D9）：空气墙在哪个通道（RemoveInvisibleWalls 揭示通道2=Pawn） ──

    public static void RunChannelProbe()
    {
        A11yLog.Warning("[NavProbe] === P9 碰撞通道全测开始（前方 300cm 水平射线 x14 通道 + 垂直投射）===");
        ThreadPool.QueueUserWorkItem(_ => ChannelProbeLoop());
    }

    static void ChannelProbeLoop()
    {
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    var player = WkUtils.GetControlledPawn();
                    if (player == null || player.IsDestroyed) return;
                    var pos = player.GetActorLocation();
                    double rad = PathGuidance.GetPlayerYaw() * System.Math.PI / 180.0;
                    RunChannelTrace(pos, rad);
                    A11yTolk.Speak("通道测试完成", true);
                }
                catch (Exception ex)
                {
                    A11yLog.Error($"[NavProbe] P9 异常: {ex}");
                }
            });
        }
        catch { }
        A11yLog.Warning("[NavProbe] === P9 结束 ===");
    }

    /// <summary>14 通道水平射线 + 垂直投射测试（游戏线程内执行）。</summary>
    static void RunChannelTrace(FVector pos, double rad)
    {
        try
        {
            float cos = (float)System.Math.Cos(rad), sin = (float)System.Math.Sin(rad);
            var world = WkUtils.GetWorld();
            if (world == null) return;
            var line = b1.BGW_NativeFuncs.LineTraceSimpleNoIgnores;

            var hStart = new FVector(pos.X, pos.Y, pos.Z + 120f);
            var hEnd = new FVector(pos.X + cos * 300f, pos.Y + sin * 300f, pos.Z + 120f);
            A11yLog.Info($"[NavProbe] P9 玩家=({pos.X:F0},{pos.Y:F0},{pos.Z:F0}) 水平射线 ({hStart.X:F0},{hStart.Y:F0})->({hEnd.X:F0},{hEnd.Y:F0})");
            for (int i = 0; i < 14; i++)
            {
                bool hit = false;
                if (line != null)
                {
                    var s = hStart; var e = hEnd;
                    var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(2048);
                    try
                    {
                        hit = line(world.Address, ref s, ref e, (ETraceTypeQuery)i, false, buf, false);
                    }
                    finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                }
                A11yLog.Info($"[NavProbe] P9 通道{i + 1}: {(hit ? "命中" : "----")}");
            }

            var top = new FVector(pos.X + cos * 200f, pos.Y + sin * 200f, pos.Z + 900f);
            var bottom = new FVector(pos.X + cos * 200f, pos.Y + sin * 200f, pos.Z - 1800f);
            for (int i = 0; i < 3; i++)
            {
                bool hit = false;
                if (line != null)
                {
                    var s = top; var e = bottom;
                    var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(2048);
                    try
                    {
                        hit = line(world.Address, ref s, ref e, (ETraceTypeQuery)i, false, buf, false);
                    }
                    finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                }
                A11yLog.Info($"[NavProbe] P9 垂直投射通道{i + 1}: {(hit ? "有地面" : "无地面")}");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[NavProbe] RunChannelTrace 异常: {ex}");
        }
    }

    // ── P10 自动传送到空气墙测试点并测通道（Alt+D9） ──

    /// <summary>2026-08-05 23:12 用户确认的空气墙位置（寻路图判堵、射线判通）。</summary>
    static readonly FVector AirWallTestPoint = new(-53266f, 19268f, -1953f);

    public static void RunAirWallAutoTest()
    {
        A11yLog.Warning($"[NavProbe] === P10 自动空气墙测试开始（传送到 {AirWallTestPoint.X:F0},{AirWallTestPoint.Y:F0} 并测 14 通道）===");
        bool wasLocked;
        lock (HealthLock) wasLocked = _healthLockRefs > 0;
        StartHealthLock();
        ThreadPool.QueueUserWorkItem(_ => AirWallAutoTestLoop(wasLocked));
    }

    static void AirWallAutoTestLoop(bool restoreLock)
    {
        FVector origin = default;
        bool hasOrigin = false;
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                origin = player.GetActorLocation();
                hasOrigin = true;
            });
            if (!hasOrigin)
            {
                A11yLog.Error("[NavProbe] 玩家无效，P10 中止");
                if (!restoreLock) StopHealthLock();
                return;
            }

            // 传送到测试点
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player != null && !player.IsDestroyed)
                    player.SetActorLocation(AirWallTestPoint, false, out var hit, true);
            });
            A11yLog.Info("[NavProbe] P10 已传送，等待场景稳定 2.5s");
            Thread.Sleep(2500);

            // 地面验证 + 8 方向通道矩阵
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                var pos = player.GetActorLocation();
                var world = WkUtils.GetWorld();
                var line = b1.BGW_NativeFuncs.LineTraceSimpleNoIgnores;
                if (world == null || line == null) return;

                // 垂直投射验地（通道1）
                bool ground = false;
                {
                    var top = new FVector(pos.X, pos.Y, pos.Z + 900f);
                    var bottom = new FVector(pos.X, pos.Y, pos.Z - 1800f);
                    var s = top; var e = bottom;
                    var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(2048);
                    try { ground = line(world.Address, ref s, ref e, ETraceTypeQuery.TraceTypeQuery1, false, buf, false); }
                    finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                }
                A11yLog.Info($"[NavProbe] P10 落地位置=({pos.X:F0},{pos.Y:F0},{pos.Z:F0}) 脚下有地面={ground}");
                if (!ground)
                {
                    A11yLog.Warning("[NavProbe] P10 落点无地面（悬空），跳过通道测试");
                    return;
                }

                // 8 方向 x 重点通道矩阵
                int[] channels = { 1, 2, 3, 5, 12, 13, 14 };
                for (int d = 0; d < 8; d++)
                {
                    double a = d * System.Math.PI / 4.0;
                    float cos = (float)System.Math.Cos(a), sin = (float)System.Math.Sin(a);
                    var hStart = new FVector(pos.X, pos.Y, pos.Z + 120f);
                    var hEnd = new FVector(pos.X + cos * 300f, pos.Y + sin * 300f, pos.Z + 120f);
                    var hits = new bool[7];
                    for (int c = 0; c < channels.Length; c++)
                    {
                        var s = hStart; var e = hEnd;
                        var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(2048);
                        try { hits[c] = line(world.Address, ref s, ref e, (ETraceTypeQuery)(channels[c] - 1), false, buf, false); }
                        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                    }
                    A11yLog.Info($"[NavProbe] P10 方向{d}({d * 45}度): 通1={hits[0]} 通2={hits[1]} 通3={hits[2]} 通5={hits[3]} 通12={hits[4]} 通13={hits[5]} 通14={hits[6]}");
                }
            });

            A11yTolk.Speak("空气墙自动测试完成", true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[NavProbe] P10 异常: {ex}");
        }
        finally
        {
            // 传送回原位
            if (hasOrigin)
            {
                try
                {
                    Thread.Sleep(1500);
                    FThreading.RunOnGameThread(() =>
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player != null && !player.IsDestroyed)
                            player.SetActorLocation(origin, false, out var hit, true);
                    });
                    A11yLog.Info($"[NavProbe] P10 已恢复原位");
                }
                catch { }
            }
            if (!restoreLock) StopHealthLock();
            A11yLog.Warning("[NavProbe] === P10 结束 ===");
        }
    }

    // ── P5 寻路图范围/坐标口径验证（Ctrl+D7） ──

    static readonly float[] PathMapDistsM = { 5f, 10f, 30f, 50f, 100f, 200f, 500f };

    public static void RunPathMapProbe()
    {
        A11yLog.Warning("[NavProbe] === P5 寻路图范围/坐标验证开始 ===");
        ThreadPool.QueueUserWorkItem(_ => PathMapProbeLoop());
    }

    static void PathMapProbeLoop()
    {
        try
        {
            FVector pos = default;
            double yaw = 0;
            bool ok = false;
            FThreading.RunOnGameThread(() =>
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                pos = player.GetActorLocation();
                yaw = PathGuidance.GetPlayerYaw();
                ok = true;
            });
            if (!ok)
            {
                A11yLog.Error("[NavProbe] 玩家无效，P5 中止");
                return;
            }

            A11yLog.Warning($"[NavProbe] 玩家坐标=({pos.X:F0},{pos.Y:F0},{pos.Z:F0}) 朝向={yaw:F1}度");

            // 坐标口径：区域名 + 最近地标点
            try
            {
                AreasData.TryLoad();
                var area = AreasData.FindArea(pos.X, pos.Y, pos.Z);
                A11yLog.Warning($"[NavProbe] 所在区域: {(area != null ? "命中" : "未命中")}");
                var near = AreasData.GetNearby(pos.X, pos.Y, pos.Z, new[] { "teleport", "start", "dazuo", "rebirth", "stupa" }, 5000);
                if (near.Count > 0)
                {
                    for (int i = 0; i < System.Math.Min(near.Count, 3); i++)
                    {
                        var p = near[i];
                        A11yLog.Warning($"[NavProbe] 最近点[{i}]: {p.Name} ({p.Category}) 距玩家 {(System.Math.Sqrt(System.Math.Pow(p.X - pos.X, 2) + System.Math.Pow(p.Y - pos.Y, 2) + System.Math.Pow(p.Z - pos.Z, 2)) / 100f):F1}m 坐标=({p.X:F0},{p.Y:F0},{p.Z:F0})");
                    }
                }
                else
                {
                    A11yLog.Warning("[NavProbe] 5km 内无地标点（区域隔离异常？）");
                }
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[NavProbe] 坐标对照异常: {ex.Message}");
            }

            // 距离扫描：朝当前朝向，不同距离查询
            double rad = yaw * System.Math.PI / 180.0;
            var distResults = new List<(float m, bool blocked)>();
            foreach (float m in PathMapDistsM)
            {
                bool? blocked = PathGuidance.IsLineThrough(pos, rad, m * 100f);
                bool b = blocked ?? false;
                distResults.Add((m, b));
                A11yLog.Info($"[NavProbe] 前方 {m:F0}m: {(blocked == null ? "API不可用" : (b ? "堵" : "通"))}");
            }

            // 8 方向 100m 扇区
            for (int d = 0; d < 8; d++)
            {
                double dr = (yaw + d * 45.0) * System.Math.PI / 180.0;
                bool? blocked = PathGuidance.IsLineThrough(pos, dr, 10000f);
                A11yLog.Info($"[NavProbe] 方向 {d * 45}度(相对正前): 100m {(blocked == null ? "API不可用" : (blocked.Value ? "堵" : "通"))}");
            }

            var fw = distResults.FirstOrDefault();
            A11yTolk.Speak(fw.blocked ? $"前方5米内有阻挡" : "前方通畅，可远距离寻路", true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[NavProbe] P5 异常: {ex}");
        }
        A11yLog.Warning("[NavProbe] === P5 结束 ===");
    }
}
