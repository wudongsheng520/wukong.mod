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
        public float StanceMax;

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
                StanceMax = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.PevalueMax),
            };
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BattleStatusReader] 读取玩家状态异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>面前 InteractGuardRadiusM 内是否有可交互物（X 键交互守卫）。</summary>
    public static bool HasInteractableNearby()
    {
        try
        {
            var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (playerPos == null) return false;
            foreach (var actor in WorldEntityScanner.GetInteractableActors())
            {
                try
                {
                    if (actor == null || actor.IsDestroyed) continue;
                    var pos = actor.GetActorLocation();
                    double dx = pos.X - playerPos.Value.X;
                    double dy = pos.Y - playerPos.Value.Y;
                    if (System.Math.Sqrt(dx * dx + dy * dy) / 100.0 <= InteractGuardRadiusM)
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
