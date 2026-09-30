using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Battle;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 传送执行（2026-08-18 初版，2026-08-19 加"落地核验+自动重试"）：
/// 复刻游戏原生传送的体验（探针实测：游戏传送 = 坐标瞬间跳变 + 黑屏/读条仪式感）。
/// 盲人视角的"仪式感"用语音+停顿模拟，且停顿放在"咻之后"——
/// 恰好符合游戏真实加载逻辑：角色先到新坐标，场景才以新位置为中心流式加载。
///
/// 流程：播"正在前往XX" → 约 0.8s 后坐标瞬移（BGUSetActorLocation）+ **顺手清下落速度**
///      → **按住落点不放**（2026-10-01 起；最新一轮改成"真悬停"，见下）
///      → 悬停等不到地板就**有界下沉试探** → 站住就等着，没站住就**退回传送前的位置**
///      → 静置约 1.8s → 播"已到达XX"（没站住则播"没能到达XX，已退回原处"）→ 交给 NavMenu 解除导航。
///
/// ── 2026-09-30：悬停三件套（清速度 + 认游戏自己的落地信号 + 失败退回原地）──
/// （日期说明：本节按提交记录写 2026-09-30；本文件下面几节标的是"2026-10-01"，
///   那是上一轮会话写的日期、与提交记录差一天，未回改，读的时候不必纠结。）
/// 事故（用户实机："我传送了几次，虚空摔死了"）：传送到「浮屠界-下层」，落在
/// (86774,78816,-40447)，脚下什么都没有 → 自由落体 → 出界伤害 51999 → 三次死亡
/// （锁血扛了两次，用户关掉无敌后真死，重生在披霜道）。
/// 日志实锤：第 1 次按完 0.2 秒回读就已经比落点低 0.1 米，随后 −38.5 米、−132990、−199705
/// （落点下方 1592 米）；落点 Z 全程追着人往下改（旧代码 landZ = cur.Z），
/// 而 4 秒预算被一次 2.6 秒的游戏线程卡顿吃掉，只按了两次就没机会了。
/// 根因**不是跨图**（浮屠界-下层与照鉴湖同图 30，IsSameMap 根本不会拦），
/// 而是**同图里 4 公里外那个子关卡还没流式加载**（游戏线程卡 2.6 秒就是加载的动静），
/// 落点那片暂时没有碰撞。
///
/// 旧机制三条缺陷 → 新机制三条对策：
///   ① **只按位置、不改速度**：人带着几十米/秒的下落速度，按完 0.2 秒回读已经又掉下去十几米，
///      "按住落点"于是在体感上变成"追着往下掉"。
///      → 按的那一下**顺手把下落速度清零**（CharacterMovement.StopMovementImmediately + Velocity=0，
///        与瞬移同一次游戏线程往返，见 PressAt/StopFall）。悬停因此是真的：
///        按回落点后 0.5 秒内只掉约 1.2 米，下一个循环再按回去、再清零。
///   ② **拿 Z 猜"站住"**（旧口径：按完停在落点上方 0~300cm）：山神那几次人稳稳站在地上，
///      只因锚点是 NPC 胸口高度（比地板高 1.1 米）就永远判不合格，白按 4 秒还留了句
///      "该处可能确实没地板"。
///      → 改认**游戏自己的信号**：CharacterMovement.MovementMode（走/导航走 = 铁证，等于 IsWalking()）；
///        兜底口径是"不在下落模式、且竖直速度≈0"（云步/自定义移动状态下的落地），
///        **兜底必须带速度条件**——只按"没在下落"盖章就是 07:09 那次逃生门事故（人悬空、还没开始掉也满足）。
///   ③ **落点 Z 无限往下追**：没有上限，一路追到落点下方 1592 米。
///      → **有界下沉试探**：悬停等不到地板（锚点 Z 比真地板高，如蟋蟀击杀点高 8.9 米）就撒手，
///        顺着同一 XY 自由落体找地板，落差 ≤ <see cref="ProbeMaxFallCm"/>、时长 ≤ <see cref="ProbeMaxMs"/>；
///        还找不到 = 这块真没地板 → **退回传送前的位置**，而且**不再念"已到达"**
///        （这次事故有一半是"人在自由落体、耳朵里听见『已到达』"）。
///
/// 只动速度、不动移动模式/重力（DisableMovement / SetMovementMode / GravityScale 都不用）：
/// 游戏自己的状态机（<c>UBGUCharacterMovementComponent</c>，官方反编译确认它就是 UCharacterMovementComponent
/// 的子类）每帧都在管移动模式，跟它抢容易出别的事；清速度已经够——重力 0.5 秒只给人 490cm/s，
/// 按一次就归零一次，等效于悬停。
/// 也仍然不读别的状态、不打射线（多层的汉堡包地图里"从天上往下打"会停在最上层，是错的）。
///
/// ── 2026-10-01「按住落点」替代「补踢 3 次」──
/// （机制保留，判据与收敛方式见上面"悬停三件套"一节）
/// 旧机制（2026-08-19~09-29）：踢完等 500ms 核验，没落地就换个落点重踢，**最多 3 次、
/// 全程 1.5 秒就放弃**，然后照样念"已到达"。为什么不够（3.6MB 归档日志实测，全库 17 次"落点悬空"）：
///   ① 时间太短：第一脚只给 500ms，区域没流式加载好就开始判；三脚加起来 1.5 秒，
///      放弃之后人还在往下掉 —— 日志实锤「隐·璧水洞」每 500ms 掉 7~10 米（自由落体速度），
///      这时 mod 已经撒手，"虚空摔死"就发生在撒手后那几秒。
///   ② 掉的是"人"不是"状态"：日志 Z 逐次下降（水帘洞-峰回路 -12271 → -14313；
///      蟋蟀击杀点 9381 → 9733 → 8844），不是卡住不动。
///   ③ 落点会被换掉：非活体走"目标原点重踢"，于是精度丢了（蟋蟀那次最终"距目标0米"就是被挪走的）。
///
/// 新机制（用户拍板方案「按住」，2026-10-01）：**不换落点、不数次数，就反复把人按回同一个落点**，
/// 直到脚下真有地板为止。
///
/// ── 关键事实：游戏的"往上兜"（本机制成立的根据）──
/// 锚点落点的 Z 就是锚点高度，人按进地板里之后**游戏引擎自己会把胶囊体抬到地面上**，
/// 日志里表现为"落地高度总比目标高 +1.0~1.4 米"（胶囊体中心在脚底上方约 1 米的正常结果，
/// 不是 mod 加的偏移）。例：目标 50040 → 落地 50170（+1.3）；-193 → -53（+1.4）。
/// 地板在 → 0.5 秒内稳稳站住（这就是"现在传送其实挺好"的原因）；地板不在 → 往下掉。
///
/// 另一个用途：**Z 假设错了也能自己收敛**。锚点的 Z 不一定等于地板高度
/// （蟋蟀击杀点锚点在 10759，地却在 9869 附近，差 19 米）——按在 10759 上没人接，
/// 人就自由落体到 9869 被接住。
/// 2026-09-30 起这条收敛改走**有界下沉试探**（旧代码是"把落点 Z 改成实测高度继续按"，
/// 那个写法没有上限，见上面 ③）。
///
/// 不做的（用户明确不要）：不打射线（多层的汉堡包地图里"从天上往下打"会停在最上层，是错的）。
/// 一直按不住（脚下确实没地板）就悬停 <see cref="HoldMaxMs"/> + 下沉试探 <see cref="ProbeMaxMs"/>，
/// 然后退回原地并在日志留证。
///
/// ── 2026-10-01 追加：删掉"已离开原地"逃生门（用户拍板"直接删"）──
/// 原终止条件里有一条"一次都没掉过 + 已离开原地 150 米 = 视为落地"，本意是兜"坐标差得离谱、
/// 会白按到超时"的个别站点。但它在真实使用里恒真（**传送本来就跨几百上千米**，那条"离开原地"
/// 必然成立），等于把整套按住机制在它起作用之前就关掉；而且"一次都没掉过"≠"脚下有地板"——
/// 人悬空、还没开始掉的时候也满足它。
/// 实机事故（山脚-见鹿林）：落点 Z=7227 那块没地板，第 1 次按后 0.2 秒读到 7148（在落点上方 0.8 米）
/// → 逃生门盖章"视为落地" → 约 10ms 后撒手 → 人自由落体 1.8 秒掉到 1201（**-60.3 米**）
/// → 摔伤 51999 → 黑屏死亡重生。
/// 结论：**唯一的落地证据只能是游戏自己的落地状态**，其余口径（离开原地/距离够近/读数在窗口里）
/// 都不足以证明脚下有地板。逃生门删除后，这类情形会继续按到掉下来再接住，或者按满上限后留 Warning。
///
/// 2026-09-24 落点统一（用户要求"所有传送都改交互点锚点"）：
///   ① 落点计算收到本类里做（原先只有锁定点传送走锚点、剧情站点传送走固定 2 米偏移）：
///      目标带交互数据（土地庙/宝箱/门/机关/NPC…）→ 一律用游戏自己的交互锚点，
///      Z 取锚点高度；拿不到交互数据的（Boss/怪/纯坐标）才退回调用方给的固定偏移（见 offsetCm）。
///      起因（用户实测）：浮屠界-上层站点用"重生点坐标 + 固定 2 米偏移"，人落在平台外，
///      0.5 秒就比落点低 3.6 米、当场摔 420 血，再往下掉到锚点下方 13 米；
///      同一处改走锚点落点就稳稳站在地板上（日志 09-24 02:16 vs 02:17）。
///   ② 落空保护（2026-09-24 加；2026-10-01 被"按住落点"取代，最新一轮收敛成"有界下沉试探 + 退回原地"）：
///      锚点落点靠"锚点高度=地板高度"这个假设，人掉到落点下方 FallCm 以上就说明那块是空的。
///      旧做法是"换个落点重踢"——非活体改用"目标原点 + 0 偏移"（土地庙的目标原点就是游戏的重生点），
///      活体改成"同一落点 XY、顺着已掉到的高度往下钉"（因为活体的目标原点就是它自己的身体，
///      踢过去等于钻进它怀里，2026-09-29 蟋蟀击杀点实锤）。
///      现在统一成"按住落点"：**XY 死不换**（精度不丢）。
///   ③ 落点距离/方向由游戏自己的配置算（见 InteractLanding）：够得着距离用
///      InteractDistance、方向优先取"玩家来向那一侧"，不合格才落到物件正前方。
///
/// 2026-09-24 晚：**撤掉"落点微调"机制**（用户要求："不要那个挪移的机制了，就先用着游戏自带的算法"）。
/// 原机制是落地后拿游戏的最佳交互目标当裁判、没提示就绕着锚点换 5 个站位把人"站"出提示。
/// 撤掉的原因（实机 + 日志）：同一落点三次结果不一样（没提示/没提示/有提示），
/// "没提示"那两次提示都在落定 1~2 秒后自己弹了出来——主要矛盾是"落定瞬间还在下落/翻滚、
/// 游戏按规则不给交互"，不是落点错；这时换站位纯属白挪，还把人挪到别处，
/// 用户体感就是"挪了好几次还要自己找"。现在只保留：按游戏配置算好的落点 + 落地后自动转向。
/// </summary>
public static class TeleportHelper
{
    const int PreDelayMs = 800;     // "正在前往" → 第一次坐标瞬移（模拟过场开始）
    const int PostDelayMs = 1800;   // 按住结束 → "已到达"（场景加载 + 落地稳定的静置）
    const double FallCm = 250;         // 人已掉到落点下方 ≥ 此值 = 该处没地板，继续按住不放（2026-10-01）

    /// <summary>「按住落点」的重按间隔（2026-10-01）：间隔越小人越不容易掉远。
    /// 300ms 兼顾"掉得少"与"日志不刷屏"（含 <see cref="PressSettleReadMs"/> 的回读等待，
    /// 实测一次完整的"按 + 读"约 0.5~0.7 秒）。</summary>
    const int HoldGapMs = 300;

    /// <summary>「悬停」阶段的时间上限（初版 4 秒；最新一轮改 5 秒）：
    /// 这一段的唯一任务是"**等区域流式加载完**"，所以必须比加载本身长——
    /// 10-02 事故里一次瞬移的往返实测卡了 2.6 秒（就是加载），4 秒预算只够按两次。
    /// 正常站点（地板在）第一按 0.5 秒内就站住并放手，用不到这个上限。</summary>
    const int HoldMaxMs = 5000;

    /// <summary>按下之后等多久再回读位置（2026-09-30 加）：BGUSetActorLocation 之后引擎还要算完
    /// 落位与贴地，立刻回读会拿到旧值（水帘洞-天真顶那次按 11110、读回 41587 就是这个问题）。</summary>
    const int PressSettleReadMs = 200;

    /// <summary>「按住落点」最多按几次（2026-10-01）：按一次实测 0.5~0.7 秒，这里按 0.5 秒估，
    /// 再加 4 次余量，兜住"单次瞬移本身很慢"的情况，防按出天文数字。
    /// （原来的 <c>VerifyGapMs</c> 只在这里当估算因子、且名字已与实际机制不符，
    /// 2026-09-30 清理时删掉，把 0.5 秒直接写在这里。）</summary>
    const int HoldMaxPresses = HoldMaxMs / 500 + 4;

    /// <summary>判"被游戏接住了"的窗口（2026-10-01，厘米）：按完人停在落点**上方** 0~300cm。
    /// 依据（关键事实）：游戏的贴地动作固定把人抬到地板之上约 100~150cm（胶囊体中心在脚底上方约一米）。
    /// **2026-09-30 起只在"读不到 CharacterMovement"的老路上用**——
    /// 正常情况改认游戏自己的 MovementMode（见 <see cref="LooksLanded"/>）：
    /// 拿 Z 猜的口径会把"人稳稳站着、但锚点比地板高"（山神）误判成没站住。</summary>
    const double LandedUpMinCm = 0.0;
    const double LandedUpMaxCm = 300.0;

    /// <summary>"已稳定"需要连续几次都停在落点上方（2026-10-01）：单次可能是下落途中穿过该高度带，
    /// 连续两次（加一次重按）才算真站住，避免"路过一下"就误判落地。
    /// 2026-09-30 起同样只在老路上用。</summary>
    const int SettledNeedChecks = 2;

    /// <summary>撒手前的复读等待（2026-09-30 加）：悬停是"每 300ms 按一次"，
    /// "按完在原地"≠"撒手也站得住"；而且刚离开地面的那一两帧 MovementMode 可能还是"走"（滞后）。
    /// 所以盖章前必须先停手、等这一段时间、再看一次游戏自己怎么说。</summary>
    const int ConfirmWaitMs = 300;

    /// <summary>竖直速度"≈0"的门槛（厘米/秒，2026-09-30）：兜底口径用它区分"稳稳站着"（0）
    /// 和"正在掉"（清速度后 0.5 秒自由落体已经 −490）。见 <see cref="LooksLanded"/>。</summary>
    const double NoFallSpeedCm = 100.0;

    /// <summary>有界下沉试探的时长上限（2026-09-30）：悬停等不到地板时，撒手让角色顺着同一 XY
    /// 往下掉着找地板（锚点 Z 比真地板高时唯一的收敛手段）。
    /// 旧写法（落点 Z 无限往下追）在事故里追了 1592 米，这里给死上限。</summary>
    const int ProbeMaxMs = 2500;

    /// <summary>有界下沉试探的落差上限（厘米）：20 米够覆盖实测过的"锚点偏高"（蟋蟀击杀点 8.9 米），
    /// 又能在"这块真没地板"时很快收手。下落 20 米约 2 秒，与 <see cref="ProbeMaxMs"/> 同步封顶。</summary>
    const double ProbeMaxFallCm = 2000;

    /// <summary>有界下沉试探的轮询间隔（毫秒）：只读游戏状态、不瞬移，读得密一点没事。</summary>
    const int ProbePollMs = 100;

    /// <summary>按住全程上限（悬停 + 下沉试探 + 收尾余量）：StartTeleport 用它等
    /// "按住"任务收工再播到达/失败（原来只等 <see cref="HoldMaxMs"/>，
    /// 2026-09-30 加了试探段，必须一起算进去）。</summary>
    const int HoldTotalMs = HoldMaxMs + ProbeMaxMs + 800;

    static volatile bool _alive = true;

    /// <summary>mod 初始化/热重载时调用（静态字段复用必须复位，2026-08-18）。</summary>
    public static void SetAlive() => _alive = true;

    /// <summary>mod 卸载时调用：后续延迟任务放弃执行（防残留播报/清导航，2026-08-18）。</summary>
    public static void Stop() => _alive = false;

    /// <summary>
    /// 执行一次传送（调用方已确认同图+已解析坐标；游戏线程）。
    /// 完成后回调 NavMenu.OnTeleportArrived（解除导航/解锁/退出）。
    /// interactTarget（2026-09-19 加，2026-09-24 起要求所有入口都传）：
    ///   ① 落点：它带交互数据就用游戏自己的交互锚点 + 游戏配置算落点（见类注释 ①，统一后的主路径）；
    ///   ② 朝向：落地后自动转向它的交互点（游戏要求"人在它正面 90° 内"才给交互提示，盲人没法自己转）。
    /// offsetCm：只在"拿不到交互锚点"时生效的固定偏移（默认 2 米；活体敌人由调用方给 5 米）。
    /// </summary>
    public static void StartTeleport(string name, float x, float y, float z, float offsetCm = 200f, AActor? interactTarget = null)
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed)
            {
                Speak("无法获取角色位置，传送失败");
                return;
            }

            // ── 统一落点（2026-09-24 用户要求"所有传送都改交互点锚点"）──
            // 目标带交互数据 → 游戏交互锚点 + 按游戏配置算出的距离/方向，Z 取锚点高度；拿不到才用固定偏移。
            // 带 0 后缀 = 本次传送"初始算出来的"落点；读不到 CharacterMovement 的老路上会在局部变量里被校准
            // （见 HoldUntilLanded 的老口径分支）。
            float landX0 = x, landY0 = y, landZ0 = z;
            bool anchorLanding = false;
            float offset = offsetCm;
            // 调用方给 ≥4 米的避让偏移 = 活体敌人（NavMenu.LockedTargetOffsetCm 的 5 米口径）：
            // 只作为 InteractLanding 的入参——这类目标默认不参与"贴到物件正前方"
            // （大个子身体半径远超 3 米，贴上去会卡住，2026-09-19 实锤）；
            // 例外是游戏给它单独摆了交互锚点的活体（见 InteractLanding.DETACH_BODY_CM）。
            // 注：2026-09-29 时它还被用来决定"落空后往哪兜"，那段兜底已于 2026-10-01
            // 被"按住落点"取代，所以这里不再有这个用途。
            bool liveEnemy = offsetCm >= 400f;
            try
            {
                var ppos = pawn.GetActorLocation();
                if (interactTarget != null && !interactTarget.IsDestroyed &&
                    InteractLanding.TryComputeLanding(interactTarget, ppos, liveEnemy, out var p, out var diag))
                {
                    landX0 = p.Landing.X; landY0 = p.Landing.Y; landZ0 = p.Landing.Z;
                    offset = 0f;
                    anchorLanding = true;
                    A11yLog.Info($"[传送] 交互落点: {name} {diag}");
                }
            }
            catch (Exception ex) { A11yLog.Warning($"[传送] 交互落点计算失败: {ex.Message}"); }

            A11yLog.Info($"[传送] 开始: {name} @ ({x:F0},{y:F0},{z:F0}) 落点偏移{offset / 100.0:F1}米"
                         + (anchorLanding ? $"（锚点落点 {landX0:F0},{landY0:F0},{landZ0:F0}）" : ""));
            Speak($"正在前往{name}");

            // ── 按住落点（2026-10-01）：全程与"已到达"播报共用一个完成信号 ──
            // 为什么要这个信号：旧代码是"固定 0.8+1.8=2.6 秒后播已到达"，
            // 按住可能按到 5 秒+试探 2.5 秒，不能按固定时刻播（否则人还悬着就念"已到达"）。
            var holdDone = new ManualResetEventSlim(false);
            // 上下文（2026-09-30）：落点 + 传送前位置 + 结果。写它的只有"按住"任务，
            // 读它的是"已到达"任务（靠 holdDone 同步），所以不必再加锁。
            var ctx = new HoldCtx
            {
                Name = name,
                LandX = landX0, LandY = landY0, LandZ = landZ0,
                TargetX = x, TargetY = y,
                AnchorLanding = anchorLanding,
            };

            // 坐标瞬移 + 「按住落点不放」（2026-10-01 取代"补踢 3 次"）
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(PreDelayMs);
                    if (!_alive) return;   // mod 已卸载/重载：放弃执行（2026-08-18）

                    // 瞬移前的玩家位置（2026-09-30 起有了第二个用途：**没站住就退回这里**）：
                    // ① 算"玩家来向那一侧"的退让方向（2026-10-01 起不再兼任"是否已离开原地"的基准）；
                    // ② 落空兜底。事故复盘：人自由落体 1592 米摔死，就是"没站住但也没人管"的结果。
                    var locBefore = ReadLoc();
                    ctx.HaveBefore = locBefore.HasValue;
                    if (locBefore.HasValue)
                    {
                        ctx.BeforeX = locBefore!.Value.X;
                        ctx.BeforeY = locBefore!.Value.Y;
                        ctx.BeforeZ = locBefore!.Value.Z;
                    }

                    // 第 1 次瞬移的落点：锚点落点（调用前已算好）；没有交互锚点才退回固定偏移——
                    // 沿"目标→玩家传送前位置"方向退 offset 米，避免与目标（宝箱/交互物/怪物）重叠导致贴脸无法交互。
                    // 方向取"目标→玩家"，落在玩家来向一侧（2026-08-31；2026-09-19 起偏移由调用方给值）。
                    if (!anchorLanding && locBefore.HasValue)
                    {
                        double odx = ctx.BeforeX - x, ody = ctx.BeforeY - y;
                        double olen = System.Math.Sqrt(odx * odx + ody * ody);
                        if (olen > 1.0)   // 方向可用（>1cm）就退；只有和目标重合才退不了
                        {
                            double ok = offset / olen;
                            ctx.LandX = x + odx * ok;
                            ctx.LandY = y + ody * ok;
                        }
                    }

                    HoldUntilLanded(ctx);
                }
                catch (Exception ex)
                {
                    A11yLog.Error($"[传送] 瞬移任务异常: {ex.Message}");
                }
                finally
                {
                    holdDone.Set();   // 无论成败都放行"已到达"播报，别把播报卡死
                }
            });

            // "已到达"播报 + 导航解除（按住结束之后，而不是固定 2.6 秒）
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    // 等"按住"收工（悬停 + 下沉试探 + 退回原地）；给 800ms 余量
                    holdDone.Wait(HoldTotalMs);
                    holdDone.Dispose();
                    await System.Threading.Tasks.Task.Delay(PostDelayMs);
                    if (!_alive) return;   // mod 已卸载/重载：放弃执行（2026-08-18）
                    FThreading.RunOnGameThread(() =>
                    {
                        try
                        {
                            if (!_alive) return;
                            var p = WkUtils.GetControlledPawn();
                            bool rolled = !ctx.Landed && ctx.RolledBack;
                            string arrival;
                            if (p != null && !p.IsDestroyed)
                            {
                                var cur = p.GetActorLocation();
                                double dx = cur.X - x, dy = cur.Y - y;
                                double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                                if (ctx.Landed)
                                {
                                    // 指向目标的空间"叮"（2026-08-31）：落点偏移后盲人听声找目标
                                    if (SpatialBeep.IsReady && dist < 100)
                                    {
                                        var target = new FVector(x, y, z);
                                        double az = EnvironmentScanner.RecalcAzimuth(target);
                                        NavMenu.PlayNearBeep(target, az, dist);
                                    }
                                    arrival = dist < 80 ? $"已到达{name}" : $"已到达{name}，距离目标{Math.Max(0, (int)dist)}米";
                                    // 稳定后的真实位置（2026-09-29 加）：高差以"最后按在哪个高度"为基准，
                                    // 与"落地核验"的落差同口径，方便对照日志判断到底站住没有
                                    A11yLog.Info($"[传送] 到达核验: {name} @ ({cur.X:F0},{cur.Y:F0},{cur.Z:F0})"
                                                 + $" 距目标{dist:F0}米 高度差{(cur.Z - ctx.PressedZ) / 100.0:F1}米");
                                }
                                else
                                {
                                    // 没站住（2026-09-30）：**不能念"已到达"**——事故里人正在自由落体，
                                    // 耳朵里听到的却是"已到达"，等于告诉盲人"到了，可以往前走了"。
                                    arrival = rolled ? $"没能到达{name}，已退回原处" : $"没能到达{name}";
                                    A11yLog.Warning($"[传送] 到达失败: {name} @ ({cur.X:F0},{cur.Y:F0},{cur.Z:F0})"
                                                    + $" 距目标{dist:F0}米（{ctx.Reason}{(rolled ? "，已退回原地" : "，退不回原地：拿不到传送前位置")}）");
                                }
                            }
                            else
                            {
                                arrival = ctx.Landed ? $"已到达{name}" : $"没能到达{name}";
                            }
                            // 交互目标（2026-09-19）：落地后把镜头/角色转向交互点——游戏的交互提示要求
                            // "你在它正面 90° 内"，盲人没法自己转；实测（06:00 日志）不转就没有提示、转了提示就出来。
                            // 只转向、不播报交互范围状态（2026-09-19 用户要求：只要精准传送，不要一堆播报）。
                            // 2026-09-30：只在真站住时转向（没站住时人在原地/别处，转过去只会误导）。
                            if (ctx.Landed && interactTarget != null && !interactTarget.IsDestroyed)
                                FaceInteractTarget(interactTarget);
                            Speak(arrival);
                            // 传送途中弹过的交互提示会被这句"已到达"抢断——到达之后再补报一遍
                            // （走排队线，接在这句后面念，见 InteractMonitor.ForceReannounce）。
                            if (ctx.Landed) InteractMonitor.ForceReannounce();
                        }
                        catch { Speak(ctx.Landed ? $"已到达{name}" : $"没能到达{name}"); }
                        NavMenu.OnTeleportArrived();
                    });
                }
                catch { }
            });
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[传送] 启动异常: {ex.GetType().Name}: {ex.Message}");
            Speak("传送失败");
        }
    }

    /// <summary>读完一次角色位置。拿不到角色（或已销毁）返回 null。游戏线程内同步读取。</summary>
    static FVector? ReadLoc()
    {
        FVector? loc = null;
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                if (!_alive) return;
                var p = WkUtils.GetControlledPawn();
                if (p == null || p.IsDestroyed) return;
                loc = p.GetActorLocation();
            }
            catch { }
        });
        return loc;
    }

    /// <summary>角色 + 游戏自己的移动状态，一次读数（2026-09-30 加）。
    /// 位置从 GetActorLocation 拿，落地判据从 CharacterMovement 拿——
    /// 后者是**唯一权威的"脚下有地板"信号**（见 <see cref="LooksLanded"/>）。</summary>
    struct MoveState
    {
        public FVector Loc;
        public bool HaveMovement;   // 拿得到 CharacterMovementComponent 吗（拿不到整段退回老口径）
        public int Mode;            // EMovementMode 的数值（日志/判据用）
        public double VelZ;         // 竖直速度（厘米/秒）
    }

    /// <summary>一次游戏线程往返里读"角色位置 + 移动状态"（2026-09-30 加）。
    /// 读不到角色返回 null；读到角色但拿不到移动组件时 <see cref="MoveState.HaveMovement"/> = false。</summary>
    static MoveState? ReadState()
    {
        MoveState? st = null;
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                if (!_alive) return;
                var p = WkUtils.GetControlledPawn();
                if (p == null || p.IsDestroyed) return;
                var s = new MoveState { Loc = p.GetActorLocation() };
                var cm = GetMovement(p);
                if (cm != null)
                {
                    s.HaveMovement = true;
                    s.Mode = (int)cm.MovementMode;
                    try { s.VelZ = cm.Velocity.Z; } catch { }
                }
                st = s;
            }
            catch { }
        });
        return st;
    }

    /// <summary>拿角色的 CharacterMovementComponent（2026-09-30 加）。
    /// 路径：APawn → ACharacter → .CharacterMovement。
    /// 依据：游戏角色类是 <c>ABGUCharacter : ACharacter</c>（官方反编译），
    /// 移动组件是游戏自己的 <c>UBGUCharacterMovementComponent : UCharacterMovementComponent</c>，
    /// 所以读到的 MovementMode/Velocity 就是游戏自己在用的那一份。
    /// 拿不到（null）返回 null，调用方据此整段退回老口径（不清速度、按 Z 窗口判）。</summary>
    static UCharacterMovementComponent? GetMovement(APawn p)
    {
        try
        {
            var ch = p as ACharacter;
            if (ch == null || ch.IsDestroyed) return null;
            var cm = ch.CharacterMovement;
            if (cm == null || cm.IsDestroyed) return null;
            return cm;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[传送] 读移动组件失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>清下落速度（2026-09-30 加，"真悬停"的关键一步；用户拍板方案"改悬停"）。
    /// 只动速度、不动移动模式/重力：游戏自己的状态机每帧都在管移动模式，跟它抢容易出别的事；
    /// 而清速度已经够——重力 0.5 秒只给人 490cm/s，按一次归零一次，体感就是悬停。
    /// StopMovementImmediately 与直接写 Velocity 都做（前者是引擎标准入口、顺带更新组件速度）。</summary>
    static void StopFall(APawn p)
    {
        var cm = GetMovement(p);
        if (cm == null) return;
        try { cm.StopMovementImmediately(); } catch { }
        try { cm.Velocity = new FVector(0f, 0f, 0f); } catch { }
    }

    /// <summary>"游戏自己说站住了"（2026-09-30 加，取代"停在落点上方 0~300cm"）：
    ///   ① 铁证：MovementMode 是 MOVE_Walking / MOVE_NavWalking（等价于 IsWalking()）——
    ///      这是游戏自己跑完地面检测后的结论，不再需要 mod 拿 Z 去猜；
    ///   ② 兜底：不在 MOVE_Falling / MOVE_None、且竖直速度 ≈0（云步/自定义移动状态下的落地，人没在掉就算站住）。
    ///      **这个兜底必须带速度条件**：只按"没在下落"盖章就是 07:09 那次逃生门事故
    ///      （人悬空、还没开始掉的时候也满足"没在下落"）。
    ///   ③ 明确排除 MOVE_None：那是"游戏把移动关了"（加载/过场里会这样），重力也没了，
    ///      人悬着不动 ≠ 站住，得继续按到游戏把移动还回来。
    /// 读不到移动组件时本判据不参与（调用方走老口径）。</summary>
    static bool LooksLanded(MoveState st)
    {
        if (st.Mode == (int)EMovementMode.MOVE_Walking || st.Mode == (int)EMovementMode.MOVE_NavWalking) return true;
        if (st.Mode == (int)EMovementMode.MOVE_Falling) return false;
        // MOVE_None = 游戏把移动整个关掉了（过场/加载里会被临时关掉）：这时重力也没了，人悬着不等于站住。
        // 必须继续按着等游戏把移动还回来，否则就是在"假到达"上撒手——09-30 事故正是"人在虚空、mod 念已到达"。
        if (st.Mode == (int)EMovementMode.MOVE_None) return false;
        return Math.Abs(st.VelZ) < NoFallSpeedCm;
    }

    /// <summary>撒手前的复读（2026-09-30 加）：停手、等 <see cref="ConfirmWaitMs"/>、再看一次。
    /// 为什么必须复读：悬停期间每 300ms 都按一次，"按完在原地"不等于"撒手也站得住"；
    /// 而且瞬移进去的那一瞬，MovementMode 可能还是上一个状态的残留（滞后一两帧）。
    /// 只有"不按了、还站着"才盖章。</summary>
    static bool ConfirmStillOnGround()
    {
        Thread.Sleep(ConfirmWaitMs);
        var st = ReadState();
        return st.HasValue && st.Value.HaveMovement && LooksLanded(st.Value);
    }

    /// <summary>顺同一 XY 往下试探（2026-09-30 加，取代旧"落点 Z 追着人往下改"）。
    /// 用途：锚点 Z 比真地板高时（蟋蟀击杀点锚点 10759、真地板 9869 附近，差 8.9 米），
    /// 悬停在锚点高度永远等不到地板，得撒手让人掉——掉到真地板时游戏自己会把他接住（MovementMode → 走）。
    /// 双上限（落差 <see cref="ProbeMaxFallCm"/>、时长 <see cref="ProbeMaxMs"/>）兜住"这块真没地板"：
    /// 10-02 事故里旧写法没有上限，落点 Z 从 −24580 一路追到 −199705（落点下方 1592 米）才停，人摔死。
    /// 试探期间**不瞬移、不清速度**（就是要它掉），只轮询游戏自己的落地信号。</summary>
    static bool ProbeFall(out double fallCm)
    {
        double startZ = double.NaN;
        fallCm = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ProbeMaxMs)
        {
            if (!_alive) return false;
            Thread.Sleep(ProbePollMs);
            var st = ReadState();
            if (!st.HasValue) return false;
            if (double.IsNaN(startZ)) startZ = st.Value.Loc.Z;
            fallCm = startZ - st.Value.Loc.Z;
            if (LooksLanded(st.Value)) return true;
            if (fallCm >= ProbeMaxFallCm) return false;
        }
        return false;
    }

    /// <summary>在游戏线程执行一次坐标瞬移（BGUSetActorLocation，游戏官方封装，同图有效）**+ 清下落速度**。
    /// BGUSetActorLocation(actor, pos, bSweep, bTeleport, NeedReturnHitResult, bForceUpdate)
    /// ——按位置传参（C# 绑定参数名与反射 dump 有出入，具名会编译失败，2026-08-18 沿用 Ctrl+T 验证写法）。
    /// 2026-09-30：把"清速度"并进同一次游戏线程往返（省一次往返，也保证按位置与清速度之间引擎没机会积分）。
    /// 这里只负责"按"；按下之后的实际位置由 <see cref="PressAndReadState"/> 等一下再读
    /// （立刻读会拿到旧值，2026-09-30 加）。日志里那句"当前="是按下瞬间的读数（旧值），仅作对照。
    /// tag 只进日志（"瞬移#3"/"退回原地"），便于按日志区分两种瞬移。</summary>
    static void PressAt(string tag, string name, float x, float y, float z)
    {
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                if (!_alive) return;
                var p = WkUtils.GetControlledPawn();
                if (p == null || p.IsDestroyed) return;
                b1.BGUFuncLibActorTransformCS.BGUSetActorLocation(
                    p, new FVector(x, y, z), false, true, false, false);
                StopFall(p);
                var cur = p.GetActorLocation();
                A11yLog.Info($"[传送] {tag}: {name} 目标=({x:F0},{y:F0},{z:F0}) 当前=({cur.X:F0},{cur.Y:F0},{cur.Z:F0})");
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[传送] 坐标就位异常: {ex.Message}");
            }
        });
    }

    /// <summary>按一次（含清速度）+ 等一下 + 回读"位置 + 移动状态"
    /// （2026-09-30 起：中间那 200ms 等待是必须的，见 <see cref="PressSettleReadMs"/>）。
    /// 2026-09-30 起回读带上游戏自己的落地状态（见 <see cref="ReadState"/>）。</summary>
    static MoveState? PressAndReadState(string name, float x, float y, float z, int attempt)
    {
        PressAt($"瞬移#{attempt}", name, x, y, z);
        Thread.Sleep(PressSettleReadMs);
        return ReadState();
    }

    /// <summary>
    /// 按住落点不放：反复把人按回同一个落点（每次都清下落速度 = 真悬停），
    /// 直到**游戏自己说站在地上**为止（2026-09-30 起换判据；旧口径见 <see cref="LandedUpMinCm"/>）。
    ///
    /// 终止条件（任一命中）：
    ///   • 读到落地、并且停手 <see cref="ConfirmWaitMs"/> 后复读仍然落地 → 站住，放手；
    ///   • 悬停按满 <see cref="HoldMaxMs"/>（默认 5 秒）→ 进"有界下沉试探"；
    ///   • 下沉试探也找不到地板（落差/时长超上限）→ 判定"这块真没地板" → **退回传送前的位置**。
    ///
    /// 为什么这么改（2026-09-30 事故复盘，详见类注释）：
    ///   ① 只按位置不清速度 → 人带着几十米/秒的速度，按完回读已经又掉十几米，成了"追着往下掉"；
    ///   ② 拿 Z 猜落地（停在落点上方 0~300cm）→ 山神那种"锚点是 NPC 胸口高度"的站点永远判不合格；
    ///   ③ 落点 Z 无限往下追 → 事故里追到落点下方 1592 米，人出界摔死，而 mod 还在念"已到达"。
    ///
    /// 读不到 CharacterMovement 时**整段退回老口径**（不清速度 + Z 窗口 + 落点 Z 往下校准）：
    /// 至少不比改动前差，且日志会留一条 Warning 说明走了老路。
    /// </summary>
    static void HoldUntilLanded(HoldCtx ctx)
    {
        double landZ = ctx.LandZ;
        int settledHits = 0;
        bool fallLogged = false;   // 已经报过一次"掉了"（之后降级成 Info 免得刷屏）
        int attempt = 0;
        string outcome = "退出时未知";   // 循环为什么结束（收尾日志按它说话，不靠猜）
        bool landed = false;
        bool haveMovement = false;       // 这次传送读得到游戏自己的移动状态吗
        // 按一次实测 0.5~0.7 秒（含游戏线程往返 + HoldGapMs），HoldMaxPresses 留了余量
        var sw = System.Diagnostics.Stopwatch.StartNew();

        while (attempt < HoldMaxPresses && sw.ElapsedMilliseconds < HoldMaxMs)
        {
            if (!_alive) return;
            attempt++;

            var st = PressAndReadState(ctx.Name, (float)ctx.LandX, (float)ctx.LandY, (float)landZ, attempt);
            if (!st.HasValue) { outcome = "读不到角色位置（已销毁？）"; break; }
            var cur = st.Value.Loc;
            ctx.PressedZ = (float)landZ;
            haveMovement = st.Value.HaveMovement;

            if (haveMovement)
            {
                // ── 新判据（2026-09-30）：只认游戏自己说的"站在地上" ──
                if (LooksLanded(st.Value))
                {
                    if (ConfirmStillOnGround()) { landed = true; outcome = "站住"; break; }
                    A11yLog.Info($"[传送] 按住落点: {ctx.Name} 第{attempt}次读到落地，但停手复读时又离地了，继续按");
                }
                else if (cur.Z - landZ < -FallCm)
                {
                    // 掉到落点下方：这块（暂时）没地板。第一次说重话，之后降级成 Info 免得刷屏
                    double below = (landZ - cur.Z) / 100.0;
                    if (!fallLogged)
                    {
                        A11yLog.Warning($"[传送] 按住落点: {ctx.Name} 第{attempt}次按回{landZ:F0}仍掉到下方{below:F1}米，继续按（已清下落速度）");
                        fallLogged = true;
                    }
                    else A11yLog.Info($"[传送] 按住落点: {ctx.Name} 第{attempt}次按回{landZ:F0}掉到下方{below:F1}米，继续按");
                }
                else
                {
                    A11yLog.Info($"[传送] 按住落点: {ctx.Name} 第{attempt}次还没站住"
                                 + $"（模式{st.Value.Mode} 竖直速度{st.Value.VelZ:F0}），继续按");
                }
            }
            else
            {
                // ── 老口径（读不到 CharacterMovement 时的兜底，2026-10-01 的"停在落点上方 0~300cm"）──
                // 这条路上没有清速度，所以保留"落点 Z 往下校准"（它是这里唯一的收敛手段）。
                if (attempt == 1)
                    A11yLog.Warning($"[传送] 读不到 CharacterMovement，按老口径（Z 窗口）判落地: {ctx.Name}");

                double dz = cur.Z - landZ;   // 正 = 在落点上方
                if (dz < -FallCm)
                {
                    if (!fallLogged) { A11yLog.Warning($"[传送] 按住落点: {ctx.Name} 第{attempt}次按回{landZ:F0}仍掉到下方{-dz / 100.0:F1}米，继续按"); fallLogged = true; }
                    else A11yLog.Info($"[传送] 按住落点: {ctx.Name} 第{attempt}次按回{landZ:F0}掉到下方{-dz / 100.0:F1}米，继续按");
                    if (settledHits > 0) settledHits = 0;   // 一旦还在掉，"已稳定"计数作废

                    // 往实测高度再试一次：锚点 Z 偏高时（地板在更低处）人会掉到真地板高度被接住
                    double fallZ = cur.Z;
                    if (!double.IsNaN(fallZ) && !double.IsInfinity(fallZ) && fallZ < landZ) landZ = fallZ;
                }
                else if (dz >= LandedUpMinCm && dz <= LandedUpMaxCm)
                {
                    // 停在落点上方 = 游戏把人接到地板上了
                    settledHits++;
                    if (settledHits >= SettledNeedChecks)
                    {
                        landed = true;
                        outcome = "站住（Z 窗口·老口径）";
                        break;
                    }
                }
                else
                {
                    if (settledHits > 0) settledHits = 0;   // 高度不落在窗口内（例如悬在半空），重新数
                    A11yLog.Info($"[传送] 按住落点: {ctx.Name} 第{attempt}次高度差{dz / 100.0:F1}米，继续按");
                }
            }

            Thread.Sleep(HoldGapMs);
        }
        if (!landed && outcome == "退出时未知")
        {
            outcome = sw.ElapsedMilliseconds >= HoldMaxMs
                ? $"悬停按满{HoldMaxMs}ms"
                : $"悬停按满{HoldMaxPresses}次";
        }

        // ── 有界下沉试探（2026-09-30）：悬停等不到地板 → 顺着同一 XY 往下掉着找 ──
        double probeFallCm = 0;
        if (!landed && haveMovement && _alive)
        {
            A11yLog.Info($"[传送] 悬停没等到地板（{outcome}），改为顺着同一 XY 往下试探："
                         + $"落差上限{ProbeMaxFallCm / 100.0:F0}米/{ProbeMaxMs}ms，{ctx.Name}");
            if (ProbeFall(out probeFallCm))
            {
                landed = true;
                outcome = $"站住（往下试探{probeFallCm / 100.0:F1}米后落地）";
            }
            else
            {
                outcome = $"{outcome} + 往下试探{probeFallCm / 100.0:F1}米仍没地板";
            }
        }
        ctx.Landed = landed;
        ctx.Reason = outcome;

        // ── 退回传送前的位置（2026-09-30）：不站住就必须回去 ──
        // 事故复盘：旧代码在这里什么也不做、还念"已到达"，人才会一路掉到出界摔死。
        var final = ReadLoc();
        if (!landed && final.HasValue && ctx.HaveBefore && _alive)
        {
            PressAt("退回原地", ctx.Name, (float)ctx.BeforeX, (float)ctx.BeforeY, (float)ctx.BeforeZ);
            Thread.Sleep(PressSettleReadMs);
            ctx.RolledBack = true;
            A11yLog.Warning($"[传送] 没站住，已退回传送前位置: {ctx.Name} "
                            + $"({ctx.BeforeX:F0},{ctx.BeforeY:F0},{ctx.BeforeZ:F0})");
            final = ReadLoc();   // 退回之后再读，日志写人真正在哪
        }

        // 收尾日志：为什么退出 + 距目标距离 + 相对最后落点的高度差（与"到达核验"同口径）
        if (final.HasValue)
        {
            var f = final.Value;
            double dx = f.X - ctx.TargetX, dy = f.Y - ctx.TargetY;
            double d = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
            double drop = ctx.AnchorLanding ? (f.Z - ctx.PressedZ) / 100.0 : 0;
            string tail = ctx.AnchorLanding ? $" 落差{drop:F1}米" : "";
            if (landed)
                A11yLog.Info($"[传送] 落地核验: {ctx.Name} @ ({f.X:F0},{f.Y:F0},{f.Z:F0}) 距目标{d:F0}米{tail}"
                             + $"（按住{attempt}次，{outcome}）");
            else
                A11yLog.Warning($"[传送] 按住落点仍未站住: {ctx.Name} @ ({f.X:F0},{f.Y:F0},{f.Z:F0}) 距目标{d:F0}米{tail}"
                                + $"，悬停{attempt}次/{sw.ElapsedMilliseconds}ms（{outcome}）"
                                + (ctx.RolledBack ? "，已退回原地" : "，退不回原地（没读到传送前位置）"));
        }
    }

    /// <summary>一次"按住落点"的上下文（2026-09-30 加）：落点、目标、传送前位置、结果装一起，
    /// 免得参数列表越拉越长（原来已有 7 个参数，还要再加传送前坐标和结果）。
    /// 跨线程：写它的只有"按住"任务，读它的是"已到达"任务（靠 holdDone 事件同步）。</summary>
    sealed class HoldCtx
    {
        public string Name = "";
        public double LandX, LandY, LandZ;   // 落点（悬停阶段固定不变；2026-09-30 起不再往下追）
        public float TargetX, TargetY;       // 目标原点（收尾日志"距目标"用）
        public bool AnchorLanding;           // 是否锚点落点（决定日志里打不打"落差"）
        public bool HaveBefore;              // 有没有传送前位置（有才能退回原地）
        public double BeforeX, BeforeY, BeforeZ;
        public float PressedZ;               // 最后实际按在哪个高度（"落差"基准）
        public bool Landed;                  // 结果：游戏自己确认站住了
        public bool RolledBack;              // 结果：没站住，已退回传送前位置
        public string Reason = "退出时未知"; // 结果原因（日志/播报用）
    }

    static void Speak(string text)
    {
        try { A11yTolk.Speak(text, interrupt: true); }
        catch (Exception ex) { A11yLog.Error($"[传送] 播报异常: {ex.Message}"); }
    }

    /// <summary>把镜头/角色转过去正面朝向交互点（2026-09-19）。
    /// 依据：游戏挑交互目标时要求"玩家正面与目标夹角 ≤90°"（BPS_PlayerInteractComp.GetBestInteractiveActor，
    /// 除非该交互物设了 IgnorePlayerOrientation）；站在它旁边但背对它 → 游戏压根不选它 → 没有交互提示。
    /// 只改 yaw，俯仰角保持玩家原样；拿不到控制器/锚点就静默跳过（不影响落点与到达播报）。</summary>
    static bool FaceInteractTarget(AActor target)
    {
        try
        {
            if (!InteractLanding.TryGetFacingYaw(target, out float yaw)) return false;
            var ctrl = WkUtils.GetPlayerController();
            if (ctrl == null) return false;
            var cur = ctrl.GetControlRotation();
            ctrl.SetControlRotation(new FRotator(cur.Pitch, yaw, 0f));
            A11yLog.Info($"[传送] 已转向交互点（yaw={yaw:F1}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[传送] 转向交互点失败: {ex.Message}");
            return false;
        }
    }
}
