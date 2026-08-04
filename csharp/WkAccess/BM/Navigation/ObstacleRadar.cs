using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 上键通路雷达：短按 = 前方判定（通畅/不通），长按 = 360° 通路扫描（方位词 + 叮声）。
/// 方向基准 = 相机朝向（与怪物/交互物/坐标一致）。
/// 播报原则：只报"哪里能走"，最短；能跳过的矮障碍（1.2 米以下）算通畅。
/// </summary>
public static class ObstacleRadar
{
    const float BodyHalfWidthCm = 50f;        // 身体宽度：正中 ± 半米
    const float ForwardWallCm = 700f;         // 短按：前方 7 米墙检测
    const float ForwardGroundCm = 700f;       // 短按：前方 7 米处地面投射
    const float FullWallCm = 20000f;          // 长按：200 米墙检测
    const float FullGroundCm = 20000f;        // 长按：200 米处地面投射
    const int FullRayCount = 72;              // 长按：每 5° 一根
    const float FullRayStepDeg = 5f;
    const double PingDistM = 8.0;             // 叮声音量基准（固定，只提示方位）

    /// <summary>短按上键：前方判定。相机朝向 3 米内三线（正中+左右半米）全可走 → 通畅，否则不通。</summary>
    public static void ScanForwardAndSpeak()
    {
        try
        {
            var start = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (start == null) return;
            double rad = PathGuidance.GetPlayerYaw() * System.Math.PI / 180.0;
            float cos = (float)System.Math.Cos(rad);
            float sin = (float)System.Math.Sin(rad);

            bool center = PathGuidance.CanWalkDirection(start.Value, rad, ForwardWallCm, ForwardGroundCm);
            var left = new FVector(start.Value.X - sin * BodyHalfWidthCm,
                start.Value.Y + cos * BodyHalfWidthCm, start.Value.Z);
            var right = new FVector(start.Value.X + sin * BodyHalfWidthCm,
                start.Value.Y - cos * BodyHalfWidthCm, start.Value.Z);
            bool leftOk = PathGuidance.CanWalkDirection(left, rad, ForwardWallCm, ForwardGroundCm);
            bool rightOk = PathGuidance.CanWalkDirection(right, rad, ForwardWallCm, ForwardGroundCm);

            // 寻路图判定（含空气墙/悬崖；API 不可用时跳过，靠射线兜底）
            bool? lineBlocked = PathGuidance.IsLineThrough(start.Value, rad, ForwardWallCm);
            bool lineOk = !(lineBlocked ?? false);

            A11yLog.Info($"[ObstacleRadar] 前方判定: 中={center} 左={leftOk} 右={rightOk} 寻路图={lineBlocked?.ToString() ?? "不可用"} -> {(center && leftOk && rightOk && lineOk ? "通畅" : "不通")}");
            A11yTolk.Speak(center && leftOk && rightOk && lineOk ? "通畅" : "不通", interrupt: true);
        }
        catch (Exception ex) { A11yLog.Warning($"[ObstacleRadar] 前方判定异常: {ex.Message}"); }
    }

    /// <summary>长按上键：360° 通路扫描。每 5° 一根共 72 根，15 米判定；相邻可走线合并成通路 → 方位词+叮声依次播报；全堵 → 不通。</summary>
    public static void Scan360AndSpeak()
    {
        try
        {
            var start = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (start == null) return;
            double yaw = PathGuidance.GetPlayerYaw();

            var walkable = new bool[FullRayCount];
            for (int i = 0; i < FullRayCount; i++)
            {
                double worldDeg = yaw + i * FullRayStepDeg;
                double rad = worldDeg * System.Math.PI / 180.0;
                // 寻路图判定（含空气墙/悬崖；API 不可用时回退射线判定）
                bool? lineBlocked = PathGuidance.IsLineThrough(start.Value, rad, FullWallCm);
                walkable[i] = lineBlocked.HasValue ? !lineBlocked.Value
                    : PathGuidance.CanWalkDirection(start.Value, rad, FullWallCm, FullGroundCm);
            }

            var segs = MergeSegments(walkable);
            if (segs.Count == 0)
            {
                A11yLog.Info("[ObstacleRadar] 360° 扫描: 全堵 -> 不通");
                A11yTolk.Speak("不通", interrupt: true);
                return;
            }

            // 依次播报：该方向的叮声 + 方位词（离正前方近的段在前）
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    foreach (var seg in segs)
                    {
                        double rel = ((SegmentCenterWorldDeg(seg.from, seg.to, yaw) - yaw) % 360 + 360) % 360;
                        string word = EnvironmentScanner.AzimuthToWord(rel);
                        A11yLog.Info($"[ObstacleRadar] 360° 通路: {word} (rel={rel:F0} 段={seg.from}..{seg.to})");
                        if (SpatialBeep.IsReady) SpatialBeep.Play(rel, PingDistM);
                        Thread.Sleep(180);
                        FThreading.RunOnGameThread(() => A11yTolk.Speak(word, interrupt: true));
                        Thread.Sleep(450);
                    }
                }
                catch { }
            });
        }
        catch (Exception ex) { A11yLog.Warning($"[ObstacleRadar] 360° 扫描异常: {ex.Message}"); }
    }

    /// <summary>把可走线合并成连续区段（含首尾相接跨 0° 的段），返回 (起始索引, 结束索引) 列表。</summary>
    static List<(int from, int to)> MergeSegments(bool[] walkable)
    {
        var segs = new List<(int from, int to)>();
        int i = 0;
        while (i < walkable.Length)
        {
            if (!walkable[i]) { i++; continue; }
            int j = i;
            while (j + 1 < walkable.Length && walkable[j + 1]) j++;
            segs.Add((i, j));
            i = j + 1;
        }
        // 首尾相接（最后一个段到 71 且第一个段从 0 开始）→ 合并为跨 0° 段
        if (segs.Count >= 2 && segs[0].from == 0 && segs[segs.Count - 1].to == walkable.Length - 1)
        {
            segs[0] = (segs[segs.Count - 1].from, segs[0].to);
            segs.RemoveAt(segs.Count - 1);
        }
        return segs;
    }

    /// <summary>区段中心的世界方位角（度）。跨 0° 段取环绕平均。</summary>
    static double SegmentCenterWorldDeg(int from, int to, double yaw)
    {
        double a = yaw + from * FullRayStepDeg;
        double b = yaw + to * FullRayStepDeg;
        if (from > to) b += 360.0;   // 跨 0°
        return (a + b) / 2.0;
    }
}
