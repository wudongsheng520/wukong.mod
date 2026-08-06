using System;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 上键通路雷达：短按 = 前方判定（通畅/不通）。
/// 方向基准 = 相机朝向（与怪物/交互物/坐标一致）。
/// 播报原则：只报"哪里能走"，最短；能跳过的矮障碍（1.2 米以下）算通畅。
/// </summary>
public static class ObstacleRadar
{
    const float BodyHalfWidthCm = 50f;        // 身体宽度：正中 ± 半米
    const float ForwardWallCm = 700f;         // 短按：前方 7 米墙检测
    const float ForwardGroundCm = 700f;       // 短按：前方 7 米处地面投射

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
}
