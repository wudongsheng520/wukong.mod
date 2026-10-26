using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 崖边落差探测（2026-10-26）。
/// <para>来历：碧水洞「炼魔坑 → 兴烘掀、掀烘兴」那条路，NavMesh 把人送到一处台子上就断了，
/// 台下八米就是 boss 斗场，可读屏用户看不见"哪一步迈出去会掉下去"，在台子上转了四十分钟。
/// 模组手上一直没有"地面有多高"这把尺子（见 docs\浮屠界-同层导航-20261024.md 第八节留下的第三步），
/// 这里把它补上：以玩家为圆心撒一圈向下射线，量每个采样点的地面高度，<b>报最近的一处落差</b>。</para>
/// <para>射线用游戏自己的 <c>UBGUSelectUtil.LineTraceSimple</c>（与 <c>BUS_ProceduralMapGeneratorComp</c>
/// 找地面同一个口径，TraceTypeQuery1＝世界静态）。起点取"玩家脚下往上 1.5 米"，避免埋在台阶里；
/// 往下打 25 米，够覆盖本作最常见的 10~20 米层距，又不会打到虚空。</para>
/// <para><b>只在"路被截断且目标明显在下方"时自动跑一次</b>（见 RouteFollower.ComputeRoute），
/// 不占键位、不打扰正常导航；结果既播报（能跳／不能跳）也写日志（13×13 高度图，供离线烘路线）。</para>
/// </summary>
public static class CliffProbe
{
    /// <summary>采样环：半径（厘米）。近处密一点，"往前一步"这个判断靠 1.5~3 米这两圈。</summary>
    static readonly float[] RingCm = { 150f, 300f, 450f, 650f, 900f, 1200f, 1600f };

    /// <summary>每个环上的方向数（每 22.5° 一个，与 <see cref="EnvironmentScanner.AzimuthToWord"/> 对齐）。</summary>
    const int RingDirs = 16;

    /// <summary>高度图：半宽格数与格距（厘米）。13×13、2 米一格 → 覆盖 ±12 米。</summary>
    const int HalfCells = 6;
    const int CellCm = 200;

    /// <summary>往下打多深（厘米）。</summary>
    const float DownCm = 2500f;

    /// <summary>起点抬高（厘米）：人站在 0.5 米高的石头上也不会从石头里起算。</summary>
    const float UpCm = 150f;

    /// <summary>"算跳得下去"的高度区间（米）：太浅是台阶（走就行），太深会摔死。
    /// 下限 3 米是 2026-10-26 首测的教训：走廊中段 (208336,-40450) 那圈报了「右方3米落差2.8米」，
    /// 实际是走廊自己往下走的一级坡/台阶，走过去就行——把门槛从 2 米提到 3 米，这种就不出声了。</summary>
    const double JumpMinM = 3.0;
    const double JumpMaxM = 16.0;

    static long _lastScanMs;
    static bool _busy;

    /// <summary>同一个地方别反复扫（毫秒）。</summary>
    const long ThrottleMs = 8000;

    /// <summary>
    /// 扫一圈并播报。**必须在游戏线程调用**（内部用 LineTraceSimple）。
    /// </summary>
    /// <param name="player">玩家位置（厘米）。</param>
    /// <param name="why">由头，只进日志（截断续航／玩家重询…）。</param>
    /// <returns>播报的句子；没扫成返回 null。</returns>
    public static string? Scan(FVector player, string why)
    {
        if (_busy) return null;
        long now = Environment.TickCount;
        if (now - _lastScanMs < ThrottleMs) return null;
        _lastScanMs = now;
        _busy = true;
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed)
            {
                A11yLog.Warning("[落差探测] 读不到玩家角色，跳过");
                return null;
            }

            float pz = player.Z;
            int hitCount = 0, missCount = 0;

            // 方向汇总：每个方位取"环上最低的那块地面"，落差 = 那个高度 - 脚下
            var dirDropCm = new float[RingDirs];
            var dirDistM = new double[RingDirs];
            for (int i = 0; i < RingDirs; i++) { dirDropCm[i] = 0f; dirDistM[i] = 0; }

            for (int d0 = 0; d0 < RingDirs; d0++)
            {
                double a = d0 * 360.0 / RingDirs;
                double rad = a * Math.PI / 180.0;
                double dx = Math.Cos(rad), dy = Math.Sin(rad);   // UE：+X=0°，+Y=90°（与 CalcAzimuth 同口径）
                float best = 0f;          // 负得越多＝越低
                double bestM = 0;
                for (int k = 0; k < RingCm.Length; k++)
                {
                    float r = RingCm[k];
                    float x = player.X + (float)(dx * r);
                    float y = player.Y + (float)(dy * r);
                    if (!TraceGround(pawn, x, y, pz, out float gz)) continue;
                    float dz = gz - pz;
                    if (dz < best) { best = dz; bestM = r / 100.0; }
                }
                dirDropCm[d0] = best;
                dirDistM[d0] = bestM;
            }

            // 高度图（供离线看形状：能不能走、哪儿是边）
            var grid = new List<string>();
            for (int gy = -HalfCells; gy <= HalfCells; gy++)
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("  ");
                for (int gx = -HalfCells; gx <= HalfCells; gx++)
                {
                    float x = player.X + gx * CellCm;
                    float y = player.Y + gy * CellCm;
                    if (TraceGround(pawn, x, y, pz, out float gz))
                    {
                        hitCount++;
                        sb.AppendFormat("{0,5}", (int)Math.Round((gz - pz) / 100.0 * 10));   // 分米，相对脚下
                    }
                    else
                    {
                        missCount++;
                        sb.Append("    -");
                    }
                }
                grid.Add(sb.ToString());
            }

            A11yLog.Info($"[落差探测] 由头={why} 人=({player.X:F0},{player.Y:F0},{player.Z:F0})"
                         + $" 采样={RingDirs}向×{RingCm.Length}圈 命中={hitCount} 落空={missCount}");
            for (int d0 = 0; d0 < RingDirs; d0++)
            {
                A11yLog.Info($"[落差探测] 方位{d0 * 360 / RingDirs,3}° 最低地面 {dirDropCm[d0] / 100.0,6:F1}m"
                             + (dirDropCm[d0] < -50 ? $"（最近在 {dirDistM[d0]:F1}m）" : "（同层）"));
            }
            A11yLog.Info("[落差探测] 高度图（分米，相对脚下；正=高，负=低，- =没打到地面）：");
            foreach (var row in grid) A11yLog.Info("[落差探测] " + row);

            // ── 播报：挑"跳得下去"里最近的一处 ──
            int pick = -1;
            double pickScore = double.MaxValue;
            for (int d0 = 0; d0 < RingDirs; d0++)
            {
                double dropM = -dirDropCm[d0] / 100.0;
                if (dropM < JumpMinM || dropM > JumpMaxM) continue;
                if (dirDistM[d0] <= 0) continue;
                if (dirDistM[d0] < pickScore) { pickScore = dirDistM[d0]; pick = d0; }
            }

            string say;
            if (pick >= 0)
            {
                double dropM = -dirDropCm[pick] / 100.0;
                double yaw = 0;
                try { yaw = PathGuidance.GetPlayerYaw(); } catch { }
                double rel = (pick * 360.0 / RingDirs) - yaw;
                rel = ((rel % 360) + 360) % 360;
                string word = EnvironmentScanner.AzimuthToWord(rel);
                say = $"前面是崖：{word}{dirDistM[pick]:F0}米，落差{dropM:F0}米，可以跳下去";
                A11yLog.Info($"[落差探测] 结论：{word} {dirDistM[pick]:F1}m 落差 {dropM:F1}m（跳得下去）");
            }
            else
            {
                // 没有像样的落差 → 说清楚"四周是什么"，别让人以为能跳
                double lowest = 0;
                int lowDir = 0;
                for (int d0 = 0; d0 < RingDirs; d0++)
                    if (dirDropCm[d0] < lowest) { lowest = dirDropCm[d0]; lowDir = d0; }
                if (lowest <= -100)
                    say = $"四周最低处落差{-lowest / 100.0:F0}米，不够跳，往前走走看";
                else
                    say = "四周都是平地，落差不到一米，别再找跳的地方了";
                A11yLog.Info($"[落差探测] 结论：无可用落差（最低 {lowest / 100.0:F1}m，方位{lowDir * 360 / RingDirs}°）");
            }

            A11yTolk.Speak(say, interrupt: false);
            return say;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[落差探测] 异常: {ex.Message}");
            return null;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>从 (x,y) 玩家脚下往上 1.5 米往下打 25 米，取命中点的 Z。落空返回 false。</summary>
    static bool TraceGround(APawn pawn, float x, float y, float playerZ, out float groundZ)
    {
        groundZ = 0f;
        try
        {
            var start = new FVector(x, y, playerZ + UpCm);
            var end = new FVector(x, y, playerZ - DownCm);
            int r = UBGUSelectUtil.LineTraceSimple(pawn, start, end, ETraceTypeQuery.TraceTypeQuery1,
                                                   false, out b1.FHitResultSimple hit, null);
            if (r <= 0) return false;
            groundZ = hit.HitLocation.Z;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
