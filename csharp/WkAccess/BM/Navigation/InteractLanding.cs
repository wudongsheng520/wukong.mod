using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 交互点落点与朝向（2026-09-19 用户需求"精准传到交互点旁边"；2026-09-24 反编译出游戏真判据后重写口径）。
///
/// 调用方（2026-09-24 起统一）：**只有 TeleportHelper.StartTeleport 一个入口**——
/// 所有传送（剧情站点、设置面板站点、锁定点传送）都经它算落点，拿不到交互数据才退回固定偏移；
/// 落空（人掉到落点下方）由 TeleportHelper 改用"目标原点 + 0 偏移"重踢；
/// 落地后由 TeleportHelper.FaceInteractTarget 代转朝向（游戏要求"人在它正面 90° 内"）。
/// 2026-09-24 晚：原先还有一层"落地后没提示就绕着锚点换站位"的微调（RefineToInteractPrompt），
/// 已按用户要求撤掉——实测同一落点三次结果不同，提示都是晚 1~2 秒自己弹出来的，
/// 属于"落地动画没结束、游戏暂时不给判"，换站位没意义。现在就用这套按游戏配置算的落点。
/// 起因：浮屠界-上层站点用固定 2 米偏移落在平台外，人当场掉下去摔了 420 血。
///
/// ── 关键事实①：落点的"距离"该用哪个数（2026-09-24 反编译 b1.BUS_InteractCompImpl 实锤）──
/// 游戏每次 Tick 判"能不能交互"是**三道关**，缺一不可：
///   ① 玩家到**交互锚点**（QAInteractRangeAnchor）的距离 ≤ InteractiveUnitCommDesc.**InteractDistance**；
///      ——注意不是 ActivableDistance！后者只是"多远开始激活/高亮"（宝箱 10 米），
///      真正"够得着"的是 InteractDistance（宝箱只有 **3 米**）。实测配置：
///      宝箱/棺材 3 米、寺门 2.5~3 米、土地庙 6 米、小张 9.3 米。
///   ② 玩家要在**物件自己的正面扇形**里：以 Owner.GetActorForwardVector 为中心、InteractAngle/2 的锥内。
///      实测：宝箱/棺材 120°(±60°)、土地庙 150°(±75°)、门 180°(±90°)、小张 360°(不限)。
///      ——这就是"站在箱子侧面/背后不给提示"的原因。
///   ③ 玩家侧附加条件：目标图标要在镜头画面内（IsPositionInScreenViewport）、玩家正面 90° 内
///      （IgnorePlayerOrientation=Yes 的除外）、**战斗中不弹**（CheckInBattle）、不在攻击/跳跃/被击退/
///      冰冻中、不缺道具、物件不在冷却（InterActivePreCheckInvisable/Focus）。
///
/// 过去本类只用 ActivableDistance×0.8 定落点（宝箱 5 米）→ 第①关就过不去（要 3 米内），
/// 所以用户传送到宝箱**永远没提示**、只能自己摸过去试（2026-09-24 用户实机反馈 + 日志四次实锤）。
/// 现在：优先沿用"来向那一侧"的旧落点（历史验证过不悬空，且那个方向必然是玩家走过的地面）；
/// 一旦它过不了①②（距离超了、或不在物件正面扇形里）→ 改落"**物件正前方 InteractDistance×0.6**"
/// （正角 0°、距离 0.6 倍，稳稳在门内：宝箱 = 正前方 1.8 米）。
/// 2026-09-29 补：活体目标（怪/Boss）**只有游戏给它单独摆了锚点**（锚点离它身体 ≥3 米）才准贴过去，
/// 这种"击杀点"式的锚点贴过去才有交互；锚点就是它身体中心的活体仍旧退到 5 米外（2026-09-19 卡死教训）。
///
/// ── 关键事实②：朝向 ──
///   游戏挑目标还要求"玩家正面与目标夹角 ≤90°"（除非该交互物设了 IgnorePlayerOrientation）：
///   站在旁边但背对它 → 游戏压根不选它 → 没有提示（05:56 日志）。所以落地后由 mod 代转 yaw。
/// </summary>
public static class InteractLanding
{
    /// <summary>旧口径落点：激活范围(ActivableDistance) × 这个比例，再夹到 MIN_CM..MAX_CM（2026-09-19）。</summary>
    public const double RATIO = 0.8;

    /// <summary>旧口径落点距锚点的最小距离（厘米）：正好落在锚点上是嵌进物件里。
    /// 2026-09-24 起只用于"来向那一侧"的落点（新口径另有 FRONT_MIN_CM）。</summary>
    public const double MIN_CM = 200.0;

    /// <summary>旧口径落点距锚点的最大距离（厘米）。蟋蟀 R=26 米，不封顶就会被推到 20 米外。</summary>
    public const double MAX_CM = 500.0;

    /// <summary>新口径落点：物件正前方 InteractDistance × 这个比例（宝箱 3 米 × 0.6 = 1.8 米）。</summary>
    public const double FRONT_RATIO = 0.6;

    /// <summary>新口径落点距锚点的最小距离（厘米）：再近就贴进物件碰撞里了。</summary>
    public const double FRONT_MIN_CM = 80.0;

    /// <summary>新口径落点距锚点的最大距离（厘米）：3 米内本来就够得着，没必要退得更远
    /// （小张 9.3 米 × 0.6 = 5.6 米 → 收到 3 米，他 360° 无所谓方向）。</summary>
    public const double FRONT_MAX_CM = 300.0;

    /// <summary>判"旧落点是否本来就合格"时留的余量（0.9 = 别贴着门槛站，距离和角度都留 10%）。</summary>
    public const double GATE_MARGIN = 0.9;

    /// <summary>锚点与目标身体原点相距 ≥ 此值（厘米）＝锚点是游戏作者单独摆的一个"站这儿"的点，
    /// 而不是"它身体中心"。活体目标只有这种情况才准贴到锚点旁（2026-09-29 蟋蟀击杀点）。</summary>
    public const double DETACH_BODY_CM = 300.0;

    /// <summary>交互锚点 + 各项配置（厘米/度）。成功 = 拿得到交互数据。</summary>
    public struct InteractInfo
    {
        public FVector Anchor;          // 交互锚点世界坐标（QAInteractRangeAnchor，没设才退回 actor 位置）
        public FVector ActorPos;        // 目标自己的身体原点（判"锚点是不是单独摆的"用）
        public double ActivableCm;      // ActivableDistance：多远开始激活/高亮（旧口径用的那个）
        public double InteractCm;       // InteractDistance：真正"够得着"的距离（0 = 配置缺失）
        public double AngleDeg;         // InteractAngle：物件正面扇形的**总**角度（0 = 配置缺失）
        public bool HasForward;         // 物件朝向能不能取出来
        public double Fx, Fy;           // 物件朝向的水平单位向量（游戏判据②的锥轴）
    }

    /// <summary>交互落点方案（2026-09-24）：把"锚点 + 方向 + 落点 + 两个口径"整套交出去，
    /// 供 TeleportHelper 落点与朝向共用同一口径。</summary>
    public struct LandingPlan
    {
        public FVector Anchor;          // 交互锚点世界坐标
        public double Ux, Uy;           // 落点方向（水平单位向量）
        public double DistCm;           // 落点距锚点
        public FVector Landing;         // 落点
        public double UxAlt, UyAlt;     // 备用方向（两个口径里没用上的那个；诊断/备用）
        public double DistAltCm;
        public double InteractCm;       // 能互动距离（日志/诊断用）
        public double AngleDeg;         // 正面扇形总角（日志/诊断用）
        public bool FrontUsed;          // true = 来向那侧不合格，落点在物件正前方

        public LandingPlan(FVector anchor, double ux, double uy, double distCm, FVector landing,
                           double uxAlt, double uyAlt, double distAltCm,
                           double interactCm, double angleDeg, bool frontUsed)
        {
            Anchor = anchor; Ux = ux; Uy = uy; DistCm = distCm; Landing = landing;
            UxAlt = uxAlt; UyAlt = uyAlt; DistAltCm = distAltCm;
            InteractCm = interactCm; AngleDeg = angleDeg; FrontUsed = frontUsed;
        }
    }

    /// <summary>读交互锚点世界坐标与激活范围 R（厘米）。成功 = 有交互数据且 R &gt; 0。</summary>
    public static bool TryReadRange(AActor actor, out FVector anchor, out double rangeCm)
    {
        anchor = default;
        rangeCm = 0;
        if (!TryReadInfo(actor, out var info)) return false;
        anchor = info.Anchor;
        rangeCm = info.ActivableCm;
        return rangeCm > 0;
    }

    /// <summary>读交互数据全套（锚点 + ActivableDistance + InteractDistance + InteractAngle + 物件朝向）。
    /// 任何一项读不到不视为失败：缺的项按 0/无朝向记，由调用方决定退化口径。</summary>
    public static bool TryReadInfo(AActor actor, out InteractInfo info)
    {
        info = default;
        try
        {
            if (actor == null || actor.IsDestroyed) return false;
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data == null) return false;

            var anchor = actor.GetActorLocation();
            info.ActorPos = anchor;
            try
            {
                var a = data.QAInteractRangeAnchor;   // 交互范围锚点（可能为空 → 用 actor 位置）
                if (a != null) anchor = a.GetWorldLocation();
            }
            catch { }
            info.Anchor = anchor;
            info.ActivableCm = data.TrueActivableDistance;

            try
            {
                var desc = data.InteractiveUnitCommDesc;   // 交互单位通用描述（游戏配置表）
                if (desc != null)
                {
                    info.InteractCm = desc.InteractDistance;
                    info.AngleDeg = desc.InteractAngle;
                }
            }
            catch { }

            // 物件朝向 = 游戏判据②的锥轴（Owner.GetActorForwardVector）；取不出水平分量就当没有
            try
            {
                var f = actor.GetActorForwardVector();
                double len = Math.Sqrt(f.X * f.X + f.Y * f.Y);
                if (len > 0.01)
                {
                    info.Fx = f.X / len;
                    info.Fy = f.Y / len;
                    info.HasForward = true;
                }
            }
            catch { }

            return true;
        }
        catch { return false; }
    }

    /// <summary>算交互落点方案。三个口径：
    ///   旧（来向那侧）：锚点 + "锚点→玩家"方向 × clamp(ActivableDistance×0.8, 2米, 5米)；
    ///   近（宝箱那套）：锚点 + 方向 × clamp(InteractDistance×0.6, 0.8米, 3米)，方向优先物件正前方；
    ///   兜底（来向那侧）：同旧，只在上面两条都用不了时用。
    /// 先用旧的——它历史验证过、且"来向"必然是玩家走过的地面；只有旧的过不了游戏的①②关
    /// （距离超 InteractDistance，或不在物件正面扇形内）才改用近的（见类注释）。
    ///
    /// 活体敌人（调用方给 5 米避让偏移的怪/Boss）默认**不参与"贴到锚点旁"**——
    /// 2026-09-19 凤翅将军：贴到 2 米直接卡在它身上。但那条经验针对的是"锚点=它身体中心"的怪；
    /// 2026-09-29 蟋蟀击杀点（第六章跑图蟋蟀）：游戏给它单独摆了个交互锚点
    /// （锚点=(5574,140655,10759)，离它身体水平 13.5 米、高 8.9 米），能互动距离 2 米、正面 ±180°。
    /// 这种"锚点是单独摆的"（见 <see cref="DETACH_BODY_CM"/>）活体，反而必须贴到锚点旁——
    /// 老的 5 米口径把它往"来向那侧"推 5 米，正好推出平台边缘（日志 12:10:58 / 12:15:04 悬空 10~18 米）。
    /// 玩家与锚点水平重合、又没有物件朝向时返回 false（调用方退回固定偏移规则）；
    /// 配置里 ActivableDistance / InteractDistance 都是 0 的（不能用）同样返回 false。</summary>
    public static bool TryComputeLanding(AActor actor, FVector playerPos, bool liveEnemy,
                                         out LandingPlan plan, out string diag)
    {
        plan = default;
        diag = "";
        if (!TryReadInfo(actor, out var info)) return false;
        if (info.ActivableCm <= 0 && info.InteractCm <= 0) return false;   // 没有可用的距离配置

        // 旧口径方向：锚点 → 玩家当前位置（水平单位向量）
        double ax = 0, ay = 0;
        bool haveApproach = false;
        double dx = playerPos.X - info.Anchor.X, dy = playerPos.Y - info.Anchor.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len >= 1.0) { ax = dx / len; ay = dy / len; haveApproach = true; }

        bool haveOldDist = info.ActivableCm > 0;
        double distOld = haveOldDist ? Clamp(info.ActivableCm * RATIO, MIN_CM, MAX_CM) : 0;
        double distNew = Clamp(info.InteractCm * FRONT_RATIO, FRONT_MIN_CM, FRONT_MAX_CM);

        // 锚点是不是"游戏单独摆的一个点"（与目标身体原点分开 ≥3 米，水平或高度任一）
        double sepX = info.Anchor.X - info.ActorPos.X, sepY = info.Anchor.Y - info.ActorPos.Y;
        double sepCm = Math.Sqrt(sepX * sepX + sepY * sepY);
        double sepZCm = Math.Abs(info.Anchor.Z - info.ActorPos.Z);
        bool anchorDetached = sepCm >= DETACH_BODY_CM || sepZCm >= DETACH_BODY_CM;

        // 旧的落点在不在怪物身上也一样安全？——"锚点=它身体中心"的活体不许贴（2026-09-19 卡死）
        bool nearAllowed = info.InteractCm > 0 && (!liveEnemy || anchorDetached);

        // 旧落点过得了游戏的真判据吗（够得着 + 在正面扇形里）
        bool oldOk = haveApproach && haveOldDist;
        if (oldOk && info.InteractCm > 0)
        {
            oldOk = distOld <= info.InteractCm * GATE_MARGIN;
            if (oldOk && info.AngleDeg > 0 && info.HasForward)
            {
                double cos = ax * info.Fx + ay * info.Fy;
                if (cos > 1) cos = 1; else if (cos < -1) cos = -1;
                double ang = Math.Acos(cos) * 180.0 / Math.PI;
                oldOk = ang <= info.AngleDeg / 2.0 * GATE_MARGIN;
            }
        }

        double ux, uy, dist, aux, auy, adist;
        bool frontUsed;
        string mode;
        if (oldOk)
        {
            ux = ax; uy = ay; dist = distOld; frontUsed = false;
            mode = "来向那侧";
            aux = info.HasForward ? info.Fx : 0; auy = info.HasForward ? info.Fy : 0;
            adist = info.HasForward ? distNew : 0;
        }
        else if (nearAllowed && info.HasForward)
        {
            ux = info.Fx; uy = info.Fy; dist = distNew; frontUsed = true;
            mode = "锚点旁·物件正前方";
            aux = ax; auy = ay; adist = haveApproach ? distOld : 0;
        }
        else if (nearAllowed && liveEnemy && anchorDetached && haveApproach)
        {
            // 活体 + 锚点单独摆的 + 取不出物件朝向：沿"来向"贴到锚点旁（蟋蟀正面 ±180°，方向无所谓）
            ux = ax; uy = ay; dist = distNew; frontUsed = true;
            mode = "锚点旁·来向";
            aux = 0; auy = 0; adist = haveOldDist ? distOld : 0;
        }
        else if (haveApproach && haveOldDist)
        {
            // 物件朝向取不出来、锚点又贴着身体的活体 → 维持老行为
            ux = ax; uy = ay; dist = distOld; frontUsed = false;
            mode = "来向那侧(兜底)";
            aux = 0; auy = 0; adist = 0;
        }
        else return false;

        var landing = LandingFromAnchor(info.Anchor, ux, uy, dist);
        plan = new LandingPlan(info.Anchor, ux, uy, dist, landing, aux, auy, adist,
                               info.InteractCm, info.AngleDeg, frontUsed);
        diag = $"锚点=({info.Anchor.X:F0},{info.Anchor.Y:F0},{info.Anchor.Z:F0})"
             + $" 身体=({info.ActorPos.X:F0},{info.ActorPos.Y:F0},{info.ActorPos.Z:F0})"
             + $" 相距{sepCm / 100.0:F1}米/高差{(info.Anchor.Z - info.ActorPos.Z) / 100.0:F1}米"
             + $" 能互动距离={info.InteractCm / 100.0:F1}米/正面±{info.AngleDeg / 2.0:F0}°"
             + $" 落点=距锚点{dist / 100.0:F1}米({mode})"
             + $" 激活范围={info.ActivableCm / 100.0:F1}米";
        return true;
    }

    /// <summary>从锚点沿给定水平单位方向取一个落点（Z 取锚点高度）。</summary>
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

    static double Clamp(double v, double min, double max) => v < min ? min : (v > max ? max : v);
}
