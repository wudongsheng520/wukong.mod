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

    /// <summary>
    /// 精确导航探针 P-A/P-B（Ctrl+D0）：对 GSPathFind_FindPathAllForCS 做参数扫描。
    /// 签名：Int32 FindPathAllForCS(Int32 sx, Int32 sy, Int32 ex, Int32 ey, Int32 p5, Int32 p6, Int32 p7, Char p8, IntPtr buf)
    /// 目标：确定 ① 返回值含义（点数/字节数）② buffer 里路径点的布局（每点字节数/坐标类型）③ p5-p8 语义。
    /// 安全：只在图内安全坐标调用（当前玩家位置 + 前方 100m，X&lt;-2000 白名单），参数组合逐一探测并日志先行。
    /// </summary>
    public static void FindPathAllProbe()
    {
        A11yLog.Warning("[P-A] === FindPathAll 参数/格式探针开始 ===");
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
                        // 安全坐标：仅 X<-2000（图内主区，GSPathFind 实测安全）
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
                        A11yLog.Warning($"[P-A] 起点=({sx},{sy}) 终点=({exPos},{eyPos}) 距离=100m 玩家Z={pos.Z:F0}");

                        var f = b1.BGW_NativeFuncs.GSPathFind_FindPathAllForCS;
                        if (f == null)
                        {
                            A11yLog.Error("[P-A] FindPathAllForCS 委托未绑定（null）");
                            return;
                        }
                        A11yLog.Info($"[P-A] 委托已绑定: {f.Method?.Name}");

                        // 对照：先跑一次 IsLineThrough（已知可用），确认坐标在图内
                        var line = b1.BGW_NativeFuncs.GSPathFind_IsLineThroughForCS;
                        if (line != null)
                        {
                            var lbuf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4096);
                            try
                            {
                                char r = line(sx, sy, exPos, eyPos, (char)2, (char)0, lbuf);
                                A11yLog.Warning($"[P-A] 对照 IsLineThrough(unitSize=2,unitType=0): r={(int)r} ({(r == 0 ? "通畅" : "被挡")})");
                            }
                            catch (Exception ex2) { A11yLog.Warning($"[P-A] IsLineThrough 对照异常: {ex2.Message}"); }
                            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(lbuf); }
                        }

                        // 参数组合矩阵（p5,p6,p7, p8）：先全 0，再逐个变化
                        var combos = new (int p5, int p6, int p7, char p8)[]
                        {
                            (0, 0, 0, (char)0),       // 全默认
                            (0, 0, 0, (char)2),       // p8=unitSize 猜测
                            (0, 0, 0, (char)1),       // p8=unitSize 小
                            (10, 0, 0, (char)0),      // p5=10（最大点数?）
                            (100, 0, 0, (char)0),     // p5=100
                            (0, 2, 0, (char)0),       // p6=2（unitSize?）
                            (0, 0, 1, (char)0),       // p7=1（地图索引?）
                        };
                        for (int i = 0; i < combos.Length; i++)
                        {
                            var c = combos[i];
                            // 日志先行（崩溃时能从文件日志定位到哪一组）
                            A11yLog.Warning($"[P-A] >>> 组合[{i}] p5={c.p5} p6={c.p6} p7={c.p7} p8={(int)c.p8} 调用中...");
                            int ret = -1;
                            byte[] dump = null;
                            try
                            {
                                var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(65536);
                                try
                                {
                                    System.Runtime.InteropServices.Marshal.Copy(new byte[65536], 0, buf, 65536);
                                    ret = f(sx, sy, exPos, eyPos, c.p5, c.p6, c.p7, c.p8, buf);
                                    // 先 dump 前 256 字节（崩溃前已写日志；若此处崩，说明读 buffer 越界）
                                    dump = new byte[256];
                                    System.Runtime.InteropServices.Marshal.Copy(buf, dump, 0, 256);
                                    // 尝试多种点布局解析（12B=3×float；8B=2×int；16B=4×float）
                                    A11yLog.Warning($"[P-A] 组合[{i}] 返回={ret}");
                                    AnalyzeBuffer("组合[" + i + "]", dump, ret);
                                }
                                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                            }
                            catch (Exception ex)
                            {
                                A11yLog.Error($"[P-A] 组合[{i}] 异常: {ex.Message}");
                            }
                            // 第一个有合理返回的组合就停下（避免后续组合触发崩溃）
                            if (ret > 0) break;
                        }
                        A11yLog.Warning("[P-A] === 探针结束 ===");
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[P-A] 探针异常: {ex}");
                    }
                });
            }
            catch { }
        });
    }

    /// <summary>分析 buffer：按 12B(3×float)/16B(4×float)/8B(2×int)/4B(int) 尝试解析，找出像路径点的布局。</summary>
    static void AnalyzeBuffer(string tag, byte[] b, int ret)
    {
        try
        {
            // 找首个非全零偏移（路径点数据可能不在 buffer 开头）
            int firstNonZero = -1;
            for (int i = 0; i < b.Length; i++)
            {
                if (b[i] != 0) { firstNonZero = i; break; }
            }
            A11yLog.Warning($"[P-A] {tag} 首非零偏移={firstNonZero} 前32字节={BitConverter.ToString(b, 0, 32)}");

            // 尝试 12B 步长 float 三元组（FVector：x,y,z）
            var s12 = new System.Text.StringBuilder($"[{tag} 12B-float] ");
            for (int i = 0; i < System.Math.Min(ret, 8) * 12; i += 12)
            {
                if (i + 12 > b.Length) break;
                float x = BitConverter.ToSingle(b, i), y = BitConverter.ToSingle(b, i + 4), z = BitConverter.ToSingle(b, i + 8);
                if (x != 0 || y != 0 || z != 0)
                    s12.Append($"({x:F0},{y:F0},{z:F0}) ");
            }
            A11yLog.Warning(s12.ToString());

            // 尝试 8B 步长 int 对（cm 整数坐标）
            var s8 = new System.Text.StringBuilder($"[{tag} 8B-int] ");
            for (int i = 0; i < System.Math.Min(ret, 12) * 8; i += 8)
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
