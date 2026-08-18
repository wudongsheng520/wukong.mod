using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 传送助手（2026-08-18，Ctrl+T）：把玩家一键传送到指定标记点。
/// 用途：主线走不通（如卧虎寺 NavMesh 断）时，先传送到目标点再往回走——
/// 用"反向逆推"发现真正可行的路线（同白雾泽↔广谋思路：正向寻路断 36m，
/// 玩家反向实测录制后内置复用）。
///
/// 实现（反编译实锤）：b1.BGUFuncLibActorTransformCS.BGUSetActorLocation
/// (AActor, FVector NewLocation, bool bSweep, bool bTeleport, bool bNeedReturnHitResult,
/// bool bForceUpdate)——游戏官方封装（PlayerHidden 等 GM 用同款），
/// 不自己拼 FHitResult。仅同图坐标有效。
/// </summary>
public static class TeleportHelper
{
    // 预置传送点（当前地图坐标，cm）。需要更多点时在此处添加。
    // 坐标来源：areas.json（2026-08-18），卧虎寺-寺门 = 黄风岭 HFM02。
    static readonly (string Name, string MapToken, float X, float Y, float Z)[] _presets =
    {
        ("卧虎寺-寺门", "HFM02", -57702f, 20989f, -2384f),
    };

    /// <summary>Ctrl+T：按顺序依次尝试预置点，取当前地图可用的第一个；成功后播报。</summary>
    public static void TeleportToPreset()
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null)
            {
                A11yTolk.Speak("无法获取角色位置", interrupt: true);
                return;
            }

            string map = GameState.CurrentMapName;
            foreach (var p in _presets)
            {
                // 地图匹配：仅当坐标属于当前地图时才传送（跨图坐标无效/危险）
                if (map.IndexOf(p.MapToken, StringComparison.OrdinalIgnoreCase) < 0) continue;

                // BGUSetActorLocation(actor, pos, bSweep, bTeleport, NeedReturnHitResult, bForceUpdate)
                // ——按位置传参（C# 绑定层参数名与反射 dump 有出入，具名会编译失败，2026-08-18）
                b1.BGUFuncLibActorTransformCS.BGUSetActorLocation(
                    pawn, new FVector(p.X, p.Y, p.Z), false, true, false, false);

                FVector pos = pawn.GetActorLocation();
                A11yLog.Info($"[Teleport] 已传送: {p.Name} @ ({pos.X:F0},{pos.Y:F0},{pos.Z:F0})");
                A11yTolk.Speak($"已传送到{p.Name}", interrupt: true);
                return;
            }

            A11yLog.Warning($"[Teleport] 无可用的传送点（当前地图 {map}）");
            A11yTolk.Speak("当前地图没有预置传送点", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Teleport] 传送异常: {ex.GetType().Name}: {ex.Message}");
            A11yTolk.Speak("传送失败", interrupt: true);
        }
    }
}
