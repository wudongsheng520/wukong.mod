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
            var r = ProbeForward();
            if (r == null) return;
            bool ok = r.Center && r.Left && r.Right && r.LineOk;
            A11yLog.Info($"[ObstacleRadar] 前方判定: 中={r.Center} 左={r.Left} 右={r.Right} 寻路图={r.LineBlocked?.ToString() ?? "不可用"} -> {(ok ? "通畅" : "不通")}");
            A11yTolk.Speak(ok ? "通畅" : "不通", interrupt: true);
        }
        catch (Exception ex) { A11yLog.Warning($"[ObstacleRadar] 前方判定异常: {ex.Message}"); }
    }

    /// <summary>前方探测结果：以相机朝向为基准。</summary>
    public sealed class ProbeResult
    {
        public bool Center, Left, Right;
        public bool? LineBlocked;
        public float CenterWallDistCm = -1f;   // 正中线最近墙距 cm（-1 = 无墙）
        public bool LineOk => !(LineBlocked ?? false);
        public bool AllClear => Center && Left && Right && LineOk;
    }

    /// <summary>
    /// 相机朝向 7 米三线（正中+左右半米）射线 + 寻路图空气墙判定。
    /// 需在游戏线程调用。返回 null = 玩家无效。
    /// </summary>
    public static ProbeResult ProbeForward()
    {
        var start = WkUtils.GetControlledPawn()?.GetActorLocation();
        if (start == null) return null;
        double rad = PathGuidance.GetPlayerYaw() * System.Math.PI / 180.0;
        float cos = (float)System.Math.Cos(rad);
        float sin = (float)System.Math.Sin(rad);

        var r = new ProbeResult();
        r.Center = PathGuidance.CanWalkDirection(start.Value, rad, ForwardWallCm, ForwardGroundCm);
        r.CenterWallDistCm = PathGuidance.GetWallDistCm(start.Value, rad, ForwardWallCm);
        var left = new FVector(start.Value.X - sin * BodyHalfWidthCm,
            start.Value.Y + cos * BodyHalfWidthCm, start.Value.Z);
        var right = new FVector(start.Value.X + sin * BodyHalfWidthCm,
            start.Value.Y - cos * BodyHalfWidthCm, start.Value.Z);
        r.Left = PathGuidance.CanWalkDirection(left, rad, ForwardWallCm, ForwardGroundCm);
        r.Right = PathGuidance.CanWalkDirection(right, rad, ForwardWallCm, ForwardGroundCm);
        r.LineBlocked = PathGuidance.IsLineThrough(start.Value, rad, ForwardWallCm);
        return r;
    }
}
