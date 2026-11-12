using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 活体落脚点搜索（2026-11-12，起因：「石子」）。
///
/// <para><b>病根</b>：石子坐在第六章一座很窄的石尖上，他的身体中心在
/// (-24496.5, 70059.8, 2318.9)（关卡数据里那颗 3 米半径的碰撞胶囊），
/// 而"人站得住的地面"到底在哪、离他多远，光看坐标猜不出来——写死一个点，不是悬空掉下去，
/// 就是落地离他三四米、近战够不着（两次实机日志：落点 (-24260,70138,2440) 人在 1 秒内掉到 1966，
/// 再坠 18.7 米摔死；另一个点站住了却打不着）。</para>
///
/// <para><b>做法</b>：用游戏自己的射线尺子（<c>UBGUSelectUtil.LineTraceSimple</c>，TraceTypeQuery1＝世界静态，
/// 与 <c>BUS_ProceduralMapGeneratorComp</c> 找地面、以及已撤下的 CliffProbe 同口径）在目标周围撒圈，
/// 逐点往下打，把"脚下真有地面、且高度在他身体附近、四邻平得不至于一踩就滑走"的点挑出来，
/// 取离他最近的那个。传送直接落到这个点上，不再需要人工写坐标。</para>
///
/// <para><b>判据（都是厘米）</b>：
/// ① 射线命中地面，且地面高度落在 [中心-Z下探 4 米, 中心+2 米] —— 再低就够不着他，再高是悬空平台；
/// ② 四邻（±0.6 米）都命中、且与中心点高差 ≤ 45 厘米 —— 坡面/崖棱一落地就滑走，宁可站远一点；
/// ③ 合格点里按"到他的三维距离"取最近；一样近就取更平的。</para>
///
/// <para>找不到就明确返回 false，由调用方决定要不要照旧传（日志里带上整张高度图，供离线看形状）。</para>
/// </summary>
public static class BossLanding
{
    /// <summary>采样圈半径（厘米）：1 米起、近处 20~40 厘米一格，远到 12 米兜底（他的台子再大也够找）。</summary>
    static readonly float[] RingsCm = { 100f, 140f, 180f, 220f, 260f, 300f, 350f, 400f, 460f, 520f, 600f, 700f, 800f, 900f, 1000f, 1200f };

    /// <summary>每圈的方向数（15° 一个，够密又不至于把一帧的射线数堆到几百条）。</summary>
    const int Dirs = 24;

    /// <summary>射线起点相对"中心高度"往上抬多少（厘米）——抬到他自己头顶上方，免得从身体里起算。</summary>
    const float UpCm = 350f;

    /// <summary>往下打多深（厘米）。</summary>
    const float DownCm = 3000f;

    /// <summary>合格落点的高度窗口（相对中心，厘米）：下探 4 米（坐在高台上、脚在下面）到上抬 2 米。</summary>
    const double BandBelowCm = 400.0;
    const double BandAboveCm = 200.0;

    /// <summary>平整度：四邻与本点的高差容差（厘米），以及四邻采样距离。</summary>
    const float FlatTolCm = 45f;
    const float FlatStepCm = 60f;

    /// <summary>
    /// 在 <paramref name="center"/>（活体身体中心）周围找一块"站得住又够得着"的地面。
    /// <b>必须在游戏线程调用</b>（内部用 LineTraceSimple）。
    /// </summary>
    /// <param name="pawn">玩家角色（射线的请求者，决定碰撞过滤）。</param>
    /// <param name="center">搜索圆心：活体的身体中心，拿不到活体时给站点坐标。</param>
    /// <param name="landing">选中的落脚点（地面高度 + 5 厘米余量，免得一落地就嵌进地里）。</param>
    /// <param name="diag">一行诊断（进日志/播报用）：半径、方位、地面高度、相对中心的高差、平整度。</param>
    public static bool TryFindStand(APawn pawn, FVector center, out FVector landing, out string diag)
    {
        landing = default;
        diag = "";
        if (pawn == null || pawn.IsDestroyed) { diag = "没有玩家角色"; return false; }

        int traced = 0, hits = 0;
        double bestScore = double.MaxValue;
        float bx = 0, by = 0, bz = 0, bestRing = 0, bestFlat = 0;
        int bestDir = -1;
        var ringHits = new int[RingsCm.Length];

        for (int k = 0; k < RingsCm.Length; k++)
        {
            float r = RingsCm[k];
            for (int d = 0; d < Dirs; d++)
            {
                double rad = d * 360.0 / Dirs * Math.PI / 180.0;
                float x = center.X + (float)(Math.Cos(rad) * r);
                float y = center.Y + (float)(Math.Sin(rad) * r);
                traced++;
                if (!TraceDown(pawn, x, y, center.Z, out float gz)) continue;
                ringHits[k]++;

                double dz = gz - center.Z;
                if (dz < -BandBelowCm || dz > BandAboveCm) continue;   // 太深够不着 / 太高是另一层

                // 平整度：四邻都得有地面，且别比中心点低/高太多（坡面会滑，崖棱一迈就掉）
                float flat = 0f;
                if (!Flat(pawn, x, y, center.Z, gz, out flat)) continue;

                hits++;
                // 打分：到他的三维距离（水平 + 高差同等看待），越近越好；平整度当次级权重
                double score = Math.Sqrt((double)r * r + dz * dz) + flat * 0.1;
                if (score < bestScore)
                {
                    bestScore = score; bx = x; by = y; bz = gz;
                    bestRing = r; bestFlat = flat; bestDir = d;
                }
            }
        }

        // 高度图（诊断用）：13×13、1 米一格，值 =(地面高度 - 中心高度)/100 米，"-"=没打到地面
        var grid = new System.Text.StringBuilder();
        int mapHits = 0, mapMiss = 0;
        const int half = 6;
        const float cell = 100f;
        var rows = new List<string>();
        for (int gy = -half; gy <= half; gy++)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(gy < 0 ? "-" : "+");
            for (int gx = -half; gx <= half; gx++)
            {
                float x = center.X + gx * cell, y = center.Y + gy * cell;
                if (TraceDown(pawn, x, y, center.Z, out float gz))
                {
                    mapHits++;
                    sb.AppendFormat("{0,4}", (int)Math.Round((gz - center.Z) / 100.0));
                }
                else { mapMiss++; sb.Append("   -"); }
            }
            rows.Add(sb.ToString());
        }
        grid.Append($"[落脚点] 高度图（米，相对他身体中心；- = 没打到地面）中心=({center.X:F0},{center.Y:F0},{center.Z:F0})：");
        A11yLog.Info(grid.ToString());
        foreach (var row in rows) A11yLog.Info("[落脚点] " + row);
        A11yLog.Info($"[落脚点] 采样 命中{mapHits} 落空{mapMiss}(高度图) / 射线{traced} 圈内命中{string.Join("/", ringHits)}");

        if (bestDir < 0)
        {
            diag = $"半径{RingsCm[0] / 100:F1}~{RingsCm[RingsCm.Length - 1] / 100:F1}米共{traced}条射线，"
                 + $"高度窗口 {BandBelowCm / 100:F1}~-{BandAboveCm / 100:F1}米内没有合格地面";
            return false;
        }

        landing = new FVector(bx, by, bz + 5f);   // 抬 5 厘米：正好贴地容易第一帧就嵌进去
        diag = $"半径{bestRing / 100:F1}米 方位{bestDir * 360 / Dirs}° 地面{z18(bz, center.Z)}"
             + $" 到他的三维距离{bestScore / 100:F1}米 平整度{bestFlat / 100:F1}米";
        return true;
    }

    /// <summary>相对中心的高差，写成"上/下几米"。</summary>
    static string z18(float gz, float cz)
    {
        double d = (gz - cz) / 100.0;
        return (d >= 0 ? "上" : "下") + Math.Abs(d).ToString("F1") + "米";
    }

    /// <summary>四邻平整度检查：四个方向都要有地面，与中心点高差的最大值 ≤ <see cref="FlatTolCm"/>。</summary>
    static bool Flat(APawn pawn, float x, float y, float centerZ, float gz, out float worst)
    {
        worst = 0f;
        for (int i = 0; i < 4; i++)
        {
            float nx = x + (i == 0 ? FlatStepCm : i == 1 ? -FlatStepCm : 0f);
            float ny = y + (i == 2 ? FlatStepCm : i == 3 ? -FlatStepCm : 0f);
            if (!TraceDown(pawn, nx, ny, centerZ, out float nz)) return false;
            float d = Math.Abs(nz - gz);
            if (d > worst) worst = d;
            if (d > FlatTolCm) return false;
        }
        return true;
    }

    /// <summary>从 (x,y, 中心高度+3.5 米) 往下打 30 米，取命中点高度。落空返回 false。</summary>
    static bool TraceDown(APawn pawn, float x, float y, float centerZ, out float groundZ)
    {
        groundZ = 0f;
        try
        {
            var start = new FVector(x, y, centerZ + UpCm);
            var end = new FVector(x, y, centerZ + UpCm - DownCm);
            int r = UBGUSelectUtil.LineTraceSimple(pawn, start, end, ETraceTypeQuery.TraceTypeQuery1,
                                                   false, out b1.FHitResultSimple hit, null);
            if (r <= 0) return false;
            groundZ = hit.HitLocation.Z;
            return true;
        }
        catch { return false; }
    }
}
