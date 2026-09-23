using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 交互点落点与朝向（2026-09-19 用户需求"精准传到交互点旁边"，2026-09-19 二改：
/// 用户要求撤掉一切交互范围播报，只留"精准传送"这一个功能——所以本类只算落点和朝向，不参与任何播报）。
///
/// 调用方（2026-09-24 起统一）：**只有 TeleportHelper.StartTeleport 一个入口**——
/// 所有传送（剧情站点、设置面板站点、锁定点传送）都经它算落点，拿不到交互数据才退回固定偏移；
/// 落空（人掉到落点下方）由 TeleportHelper 改用"目标原点 + 0 偏移"重踢。
/// 起因：浮屠界-上层站点用固定 2 米偏移落在平台外，人当场掉下去摔了 420 血。
///
/// 关键事实（反编译 b1-Managed 实锤，BUS_InteractCompImpl / BUC_InteractData / BPS_PlayerInteractComp）：
///   ① 交互范围是"**离交互锚点**几米"，不是"离模型原点几米"——
///      锚点 = BUC_InteractData.QAInteractRangeAnchor 的世界坐标（没设才退回 actor 位置）；
///   ② 范围半径 R = BUC_InteractData.TrueActivableDistance（配置 ActivableDistance，可被关卡实例覆盖）。
///      实测蟋蟀 R=26 米——那是"多远还能激活"，不是"该站哪儿"；按 0.8R 落点会被推到 20.8 米外，
///      提示反而出不来（05:56 日志）。所以落点封顶 5 米。
///   ③ 游戏的交互提示还要求"玩家正面与目标夹角 ≤90°"（除非该交互物设了 IgnorePlayerOrientation）：
///      站在旁边但背对它 → 游戏压根不选它 → 没有提示（05:56 日志：进范围、它也没停，就是没提示）。
///      所以落地后由 mod 代转 yaw（06:00 日志：转了之后立刻出"抓住"提示）。
///   ④ 但"进了范围 + 转了正面"仍不保证有提示（2026-09-24 用户实机：宝箱落点距锚点 5 米、
///      自动转向了，游戏就是不给提示，得人自己摸过去试）——剩下的条件本类算不出来，
///      所以落点之后还有一道"用游戏自己的最佳交互目标当裁判"的微调，见 TeleportHelper.RefineToInteractPrompt。
/// </summary>
public static class InteractLanding
{
    /// <summary>落点取范围的百分比（0.8），再夹到 MIN_CM..MAX_CM 之间。</summary>
    public const double RATIO = 0.8;

    /// <summary>落点距锚点的最小距离（厘米）：正好落在锚点上是嵌进物件里。</summary>
    public const double MIN_CM = 200.0;

    /// <summary>落点距锚点的最大距离（厘米）。蟋蟀 R=26 米，不封顶就会被推到 20 米外；
    /// 小物件（宝箱等 R 只有 2~3 米）不受影响，仍按 0.8R 贴近。</summary>
    public const double MAX_CM = 500.0;

    /// <summary>读交互锚点世界坐标与激活范围 R（厘米）。成功 = 有交互数据且 R &gt; 0。</summary>
    public static bool TryReadRange(AActor actor, out FVector anchor, out double rangeCm)
    {
        anchor = default;
        rangeCm = 0;
        try
        {
            if (actor == null || actor.IsDestroyed) return false;
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data == null) return false;

            anchor = actor.GetActorLocation();
            try
            {
                var a = data.QAInteractRangeAnchor;   // 交互范围锚点（可能为空 → 用 actor 位置）
                if (a != null) anchor = a.GetWorldLocation();
            }
            catch { }

            rangeCm = data.TrueActivableDistance;
            return rangeCm > 0;
        }
        catch { return false; }
    }

    /// <summary>交互落点方案（2026-09-24 加）：把"锚点 + 来向 + 落点"整套交出去，而不是只给一个坐标。
    /// 起因：传送落点微调（TeleportHelper.RefineToInteractPrompt）要绕着同一个锚点换站位，
    /// 复用这里的锚点与来向，保证微调和首次落点口径完全一致。</summary>
    public struct LandingPlan
    {
        public FVector Anchor;    // 交互锚点世界坐标
        public double Ux;         // "锚点 → 玩家来向"的水平单位方向（首次落点与微调都沿它转）
        public double Uy;
        public double DistCm;     // 首次落点距锚点（clamp(R×0.8, 2米, 5米)）
        public FVector Landing;   // 首次落点

        public LandingPlan(FVector anchor, double ux, double uy, double distCm, FVector landing)
        {
            Anchor = anchor; Ux = ux; Uy = uy; DistCm = distCm; Landing = landing;
        }
    }

    /// <summary>算交互落点方案（锚点 + 方向 × clamp(R×0.8, 2 米, 5 米)）。方向取"锚点 → 玩家当前位置"，
    /// 即落在玩家来向那一侧；玩家与锚点重合时方向取不出来 → 返回 false（调用方退回固定偏移规则）。</summary>
    public static bool TryComputeLanding(AActor actor, FVector playerPos, out LandingPlan plan, out string diag)
    {
        plan = default;
        diag = "";
        if (!TryReadRange(actor, out var anchor, out var rangeCm)) return false;

        double dist = rangeCm * RATIO;
        if (dist < MIN_CM) dist = MIN_CM;
        if (dist > MAX_CM) dist = MAX_CM;

        double dx = playerPos.X - anchor.X, dy = playerPos.Y - anchor.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1.0) return false;

        double ux = dx / len, uy = dy / len;
        var landing = LandingFromAnchor(anchor, ux, uy, dist);
        plan = new LandingPlan(anchor, ux, uy, dist, landing);
        diag = $"锚点=({anchor.X:F0},{anchor.Y:F0},{anchor.Z:F0}) 范围R={rangeCm / 100.0:F1}米 落点距锚点={dist / 100.0:F1}米";
        return true;
    }

    /// <summary>从锚点沿给定水平单位方向取一个落点（Z 取锚点高度——首次落点与微调站位共用同一口径）。
    /// 微调站位靠 (ux,uy) 绕锚点旋转得到，见 TeleportHelper.RefineToInteractPrompt。</summary>
    public static FVector LandingFromAnchor(FVector anchor, double ux, double uy, double distCm)
        => new FVector(anchor.X + (float)(ux * distCm), anchor.Y + (float)(uy * distCm), anchor.Z);

    /// <summary>算出"正面朝向交互锚点"的 yaw（度）。UE 的 yaw：从 +X 轴朝 +Y 轴为正。</summary>
    public static bool TryGetFacingYaw(AActor actor, out float yaw)
    {
        yaw = 0;
        try
        {
            if (!TryReadRange(actor, out var anchor, out _)) return false;
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed) return false;
            var p = pawn.GetActorLocation();
            double dx = anchor.X - p.X, dy = anchor.Y - p.Y;
            if (Math.Abs(dx) < 1.0 && Math.Abs(dy) < 1.0) return false;   // 已在锚点正上/正下方，方向无意义
            yaw = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
            return true;
        }
        catch { return false; }
    }
}
