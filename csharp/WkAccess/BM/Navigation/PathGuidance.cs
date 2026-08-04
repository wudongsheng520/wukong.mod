using System;
using System.Runtime.InteropServices;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 可通行判定（稳定版逻辑，2026-08-04 18:23 备份基准，用户实测可用）：
/// ① 水平射线（胸口 1.2 米高）三通道轮询：可见性(1) → 世界动态(4) → 世界静态委托——命中即"有墙"；
/// ② 垂直地面投射（前方探测点，头顶 9 米打到 18 米深）：有地面才可走（悬崖/深渊检测）。
/// 注：空气墙（ABGWBlockingVolume，通道5）不检测（通道5 对地形误报严重，已实测弃用）。
/// 距离参数化：墙检测距离 + 地面投射距离（短按 3 米 / 长按 15 米）。
/// </summary>
public static class PathGuidance
{
    const float RayStartHeightCm = 120f;      // 水平射线起点抬高（胸口高度）
    const float GroundProbeHeightCm = 900f;   // 垂直地面探测：从头顶 9 米向下打
    const float GroundProbeDepthCm = 1800f;   // 垂直地面探测：打到脚下 18 米深

    /// <summary>
    /// 沿方向能否通行（稳定版判定）：
    /// ① 前方 wallDistCm 水平射线（胸口高度，三通道）：无墙 → 通过；
    /// ② 前方 groundProbeDistCm 处垂直地面投射：有地面 → 通过（悬崖/深渊检测）。
    /// </summary>
    public static bool CanWalkDirection(FVector start, double worldAngleRad,
        float wallDistCm = 300f, float groundProbeDistCm = 400f)
    {
        try
        {
            float cos = (float)System.Math.Cos(worldAngleRad);
            float sin = (float)System.Math.Sin(worldAngleRad);

            // 1) 前方水平射线：有墙 → 不可走
            var hStart = new FVector(start.X, start.Y, start.Z + RayStartHeightCm);
            var hEnd = new FVector(start.X + cos * wallDistCm, start.Y + sin * wallDistCm, start.Z + RayStartHeightCm);
            if (LineHit(hStart, hEnd))
            {
                A11yLog.Debug("[PathGuidance] 绕行检测: 前方有墙");
                return false;
            }

            // 2) 前方垂直地面投射：无地面 → 不可走（悬崖/深坑）
            var probeX = start.X + cos * groundProbeDistCm;
            var probeY = start.Y + sin * groundProbeDistCm;
            var top = new FVector(probeX, probeY, start.Z + GroundProbeHeightCm);
            var bottom = new FVector(probeX, probeY, start.Z - GroundProbeDepthCm);
            if (!LineHit(top, bottom))
            {
                A11yLog.Debug("[PathGuidance] 绕行检测: 前方无地面（悬崖/深坑）");
                return false;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// 寻路图线段查询（游戏 AI 的权威通路判定，含空气墙/悬崖/实体墙）。
    /// 世界坐标线段，返回：true=被挡，false=通畅，null=API 不可用（回退射线判定）。
    /// </summary>
    public static bool? IsLineThrough(FVector start, double worldAngleRad, float distCm)
    {
        var isLine = b1.BGW_NativeFuncs.GSPathFind_IsLineThroughForCS;
        if (isLine == null) return null;
        try
        {
            int sx = (int)start.X, sy = (int)start.Y;
            int ex = sx + (int)(System.Math.Cos(worldAngleRad) * distCm);
            int ey = sy + (int)(System.Math.Sin(worldAngleRad) * distCm);
            var buf = Marshal.AllocHGlobal(4096);
            try
            {
                char r = isLine(sx, sy, ex, ey, (char)2, (char)0, buf);
                return r != 0;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
    }

    /// <summary>
    /// 物理射线命中检测（多通道轮询，任一命中即算挡路）：
    /// ① TraceTypeQuery1 可见性（岩石/墙/树等挡视线物体）
    /// ② TraceTypeQuery4 世界动态（可破坏物/动态碰撞体）
    /// ③ LineTraceForWorldStaticObjects 世界静态（不可见静态碰撞体）
    /// 注意：空气墙（TraceTypeQuery5）不在此列——通道5 对地形/坡面全命中（实测误报严重），已弃用。
    /// </summary>
    static bool LineHit(FVector start, FVector end)
    {
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return false;
            var line = b1.BGW_NativeFuncs.LineTraceSimpleNoIgnores;
            var buf = Marshal.AllocHGlobal(2048);
            try
            {
                if (line != null)
                {
                    var s = start; var e = end;
                    // 通道1：可见性
                    if (line(world.Address, ref s, ref e,
                        UnrealEngine.Engine.ETraceTypeQuery.TraceTypeQuery1, false, buf, false)) return true;
                    // 通道4：世界动态（可破坏物/动态碰撞体）
                    if (line(world.Address, ref s, ref e,
                        UnrealEngine.Engine.ETraceTypeQuery.TraceTypeQuery4, false, buf, false)) return true;
                }
                var ws = b1.BGW_NativeFuncs.LineTraceForWorldStaticObjects;
                if (ws != null)
                {
                    var s2 = start; var e2 = end;
                    // 世界静态（不可见静态碰撞体）
                    if (ws(world.Address, ref s2, ref e2, false, buf)) return true;
                }
                return false;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return true; }   // 检测失败保守判定"有墙"
    }

    /// <summary>玩家相机朝向（度，0=世界正北，顺时针）。方向判定统一基准。</summary>
    public static double GetPlayerYaw()
    {
        try
        {
            var world = WkUtils.GetWorld();
            var controller = UGSE_EngineFuncLib.GetFirstLocalPlayerController(world);
            if (controller == null) return 0;
            return controller.GetControlRotation().Yaw;
        }
        catch { return 0; }
    }
}
