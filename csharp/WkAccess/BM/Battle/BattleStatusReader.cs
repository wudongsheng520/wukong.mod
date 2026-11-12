using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 战斗状态读取：玩家三围（血量/法力/棍势）+ 气力/神力 + 交互守卫查询。
/// 供状态键查询（BattleSpeaker）使用。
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

    /// <summary>气力/神力的百分比快照（2026-10-13 新热键用：手柄双击 X / 双击 RB、键盘 Shift+H
    /// ——键盘那头当天先给的 P、同日因撞游戏拍照键改绑）。
    /// <para><b>气力</b> = <c>EBGUAttrFloat.Stamina</c>(158) / <c>StaminaMax</c>(8)：
    /// 就是游戏屏幕上那行「气力」（词表 108=气力，见 docs\披挂页玩家属性菜单校准-20261011.md §2.1）；
    /// 游戏自己的气力组件认的也是 158（<c>b1\BUS_StaminaComp.cs:66</c>）。</para>
    /// <para><b>神力</b> = <c>EBGUAttrFloat.CurEnergy</c>(188) / <c>TransEnergyMax</c>：
    /// 变身用的那条"神通力"，游戏自己的神力条绑的就是这两个号
    /// （<c>b1.UI\DSTransCS.cs:18</c>，变化处理 <c>b1.UI\BI_TransCS.cs:154-160</c> 写死 188）。</para>
    /// <para>两个百分比都可能为 <c>null</c>：气力 = 上限读不到，神力 = 上限为 0
    /// （还没解锁变身/精魄那类能力）→ 调用方省略那一段，绝不念成「神力0%」。</para></summary>
    public struct StaminaEnergyStatus
    {
        public int? StaminaPct;
        public int? EnergyPct;
    }

    /// <summary>读当前操控 pawn 的气力/神力百分比（返回 null = 玩家不可用）。</summary>
    public static StaminaEnergyStatus? ReadStaminaEnergy()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return null;
            return new StaminaEnergyStatus
            {
                StaminaPct = PercentOf(BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Stamina),
                                       BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.StaminaMax)),
                EnergyPct = PercentOf(BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.CurEnergy),
                                      BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.TransEnergyMax)),
            };
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BattleStatusReader] 读取气力/神力异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>化身元气/法宝元气的百分比快照（2026-11-12 新热键用：键盘 <c>Alt+H</c>、手柄
    /// 类型二连按三下 <c>X</c> / 类型一连按三下 <c>RB</c>）。
    /// <para><b>化身元气</b> = <c>EBGUAttrFloat.VigorEnergy</c>(202) / <c>VigorEnergyMax</c>(17)：
    /// 精魄那条池子，<b>上限就是身上那件精魄的消耗值</b>（<c>b1\BUS_MagicallyChangeComp.cs:930</c>
    /// 换精魄时 <c>VigorEnergyMax = soulSkillDesc.CastEnergy</c>），所以"满 = 100% = 能放"。</para>
    /// <para><b>法宝元气</b> = <c>EBGUAttrFloat.FabaoEnergy</c>(201) / <c>FabaoEnergyMax</c>(16)：
    /// 法宝那条池子，上限同样来自装备（<c>b1\BUS_FaBaoManagerComp.cs:212</c>）。
    /// 游戏自己判"装满可带/可放"的标准就是 <c>FabaoEnergy / FabaoEnergyMax == 1</c>
    /// （同文件 :108-109），跟这里播报的百分比是同一个数。</para>
    /// <para>两条都<b>不省略</b>：上限 &lt;= 0（还没精魄/没法宝，新手刚开档）记 0%
    /// ——用户 2026-11-12 口径"都报 0%"。这一点<b>故意与神力不同</b>（神力上限为 0 时那一段根本不念，
    /// 见 <see cref="ReadStaminaEnergy"/>）：没精魄 = 上限 0 = 连攒的地方都没有，报 0% 是实话，
    /// 而神力那句念"0%"容易被听成"已经满了但没放"。</para></summary>
    public struct VigorFabaoStatus
    {
        public int VigorPct;    // 化身元气百分比；上限 <= 0 记 0
        public int FabaoPct;    // 法宝元气百分比；上限 <= 0 记 0
    }

    /// <summary>读当前操控 pawn 的化身元气/法宝元气百分比（返回 null = 玩家本体读不到：
    /// 切图、还没进游戏、pawn 为空 —— 这种情况调用方念"无法读取玩家状态"，不念 0/0）。</summary>
    public static VigorFabaoStatus? ReadVigorFabao()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return null;
            return new VigorFabaoStatus
            {
                VigorPct = PercentOf(BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.VigorEnergy),
                                     BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.VigorEnergyMax)) ?? 0,
                FabaoPct = PercentOf(BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.FabaoEnergy),
                                     BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.FabaoEnergyMax)) ?? 0,
            };
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BattleStatusReader] 读取元气异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>百分比（0-100 四舍五入，夹在 0-100 内防切图时读到负数）；上限 &lt;= 0 = 这条读不到 → null。</summary>
    static int? PercentOf(float cur, float max)
    {
        if (!(max > 0f)) return null;
        float pct = cur / max * 100f;
        if (pct < 0f) pct = 0f;
        if (pct > 100f) pct = 100f;
        return (int)System.Math.Round(pct);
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
