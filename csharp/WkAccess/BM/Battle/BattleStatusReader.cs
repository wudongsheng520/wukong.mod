using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 战斗状态读取：玩家三围（血量/法力/棍势）+ 交互守卫查询。
/// 供 X 键查询（BattleSpeaker）使用。
/// </summary>
public static class BattleStatusReader
{
    /// <summary>交互守卫判定距离（米）：按 X 时面前这个距离内有可交互物 → 视为交互。</summary>
    public const double InteractGuardRadiusM = 5.0;

    /// <summary>玩家三围快照（float 值，UE 单位为数值本身）。</summary>
    public struct PlayerStatus
    {
        public float Hp;
        public float HpMax;
        public float Mp;
        public float MpMax;
        public float Stance;

        public bool IsValid => HpMax > 0;
    }

    /// <summary>读取玩家当前血量/法力/棍势（返回 null = 玩家不可用）。</summary>
    public static PlayerStatus? ReadPlayerStatus()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return null;
            return new PlayerStatus
            {
                Hp = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Hp),
                HpMax = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.HpMax),
                Mp = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Mp),
                MpMax = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.MpMax),
                Stance = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Pevalue),
            };
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BattleStatusReader] 读取玩家状态异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>面前 InteractGuardRadiusM 内是否有可交互物（X 键交互守卫）。
    /// 2026-08-11：改用游戏维护的交互列表（InteractTracker，补丁每帧同步，免全量世界枚举
    /// 大场景按 X 卡顿），距离含 Z 分量（垂直落差大不算"面前"，原 2D 距离会误判崖下交互物）。</summary>
    public static bool HasInteractableNearby()
    {
        try
        {
            var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (playerPos == null) return false;
            foreach (var (actor, _) in InteractTracker.GetInteractables())
            {
                try
                {
                    if (actor == null || actor.IsDestroyed) continue;
                    var pos = actor.GetActorLocation();
                    double dx = pos.X - playerPos.Value.X;
                    double dy = pos.Y - playerPos.Value.Y;
                    double dz = pos.Z - playerPos.Value.Z;
                    if (System.Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0 <= InteractGuardRadiusM)
                        return true;
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BattleStatusReader] 交互守卫查询异常: {ex.Message}");
        }
        return false;
    }
}
