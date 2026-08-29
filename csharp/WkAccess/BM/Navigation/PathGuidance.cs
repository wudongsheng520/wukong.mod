using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 方向基准（2026-08-10 精简）：探墙功能（CanWalkDirection/IsLineThrough/GetWallDistCm/GetGroundZ）
/// 已按用户要求整体移除——GSPathFind 线段查询在 X>-2000 区域会原生崩溃（林外闪退），
/// 且"前方通畅/不通"体验不佳。保留 GetPlayerYaw 作为方向判定的统一基准。
/// </summary>
public static class PathGuidance
{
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
