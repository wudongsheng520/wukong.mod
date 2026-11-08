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
/// 流程：播"正在前往XX" → 约 0.8s 后坐标瞬移（BGUSetActorLocation，游戏官方封装，同图有效）
///      → 落地核验（2026-08-19：瞬移后确认玩家真离开原地，没走就自动补踢，最多3次）
///      → 静置约 1.8s → 播"已到达XX" → 交给 NavMenu 解除导航。
/// 2026-10-20 起**怪物传送**是另一条更短的线：不预载、不等那 0.8s，按下就搬人；
/// "已到达"也只等 400ms（用户实机反馈"秒传了、可播报姗姗来迟"），且不念"正在前往"。
///
/// 2026-09-24 落点统一（用户要求"所有传送都改交互点锚点"）：
///   ① 落点计算收到本类里做（原先只有锁定点传送走锚点、剧情站点传送走固定 2 米偏移）：
///      目标带交互数据（土地庙/宝箱/门/机关/NPC…）→ 一律用游戏自己的交互锚点，
///      Z 取锚点高度；拿不到交互数据的（Boss/怪/纯坐标）才退回调用方给的固定偏移（见 offsetCm）。
///      起因（用户实测）：浮屠界-上层站点用"重生点坐标 + 固定 2 米偏移"，人落在平台外，
///      0.5 秒就比落点低 3.6 米、当场摔 420 血，再往下掉到锚点下方 13 米；
///      同一处改走锚点落点就稳稳站在地板上（日志 09-24 02:16 vs 02:17）。
///   ② 落空保护：锚点落点靠"锚点高度=地板高度"这个假设，一旦核验时发现人已掉到落点下方
///      FallCm 以上，就判定那块是空的 → 分两种收拾（2026-09-29 分开）：
///        非活体（土地庙等）：改用"目标原点 + 0 偏移"重踢（土地庙的目标原点就是游戏的重生点，最保险）；
///        活体（怪/Boss）：**它的目标原点就是它自己的身体**，踢过去就是卡在它身上
///        （2026-09-29 蟋蟀击杀点实锤）→ 改成"同一个落点 XY、顺着已经掉到的高度往下钉"。
///   ③ 落点距离/方向由游戏自己的配置算（见 InteractLanding）：够得着距离用
///      InteractDistance、方向优先取"玩家来向那一侧"，不合格才落到物件正前方。
///
/// 2026-09-24 晚：**撤掉"落点微调"机制**（用户要求："不要那个挪移的机制了，就先用着游戏自带的算法"）。
/// 原机制是落地后拿游戏的最佳交互目标当裁判、没提示就绕着锚点换 5 个站位把人"站"出提示。
/// 撤掉的原因（实机 + 日志）：同一落点三次结果不一样（没提示/没提示/有提示），
/// "没提示"那两次提示都在落定 1~2 秒后自己弹了出来——主要矛盾是"落定瞬间还在下落/翻滚、
/// 游戏按规则不给交互"，不是落点错；这时换站位纯属白挪，还把人挪到别处，
/// 用户体感就是"挪了好几次还要自己找"。现在只保留：按游戏配置算好的落点 + 落地后自动转向。
///
/// 2026-10-03 晚（用户拍板）：**入口加"传送预加载"**——传送先在目的地放一个游戏自己的流送源，
/// 让那个点附近的地面先加载出来，再走下面的搬人节奏，落地之后源再留 2 秒才撤。
/// 依据是当天 5 轮"传送预加载探针"的实机数据（放源真能把 4 公里外的那一片地拉起来，而撤源会把它卸回去）。
/// **2026-10-10 用户改了口径**：不再"远距才预载、近距跳过"——"距离近"不等于"地在那儿"（10-10 两次传
/// `1004 黑风洞崖岸前`，直线 232 / 262 米，跳过预载后摔穿虚空），现在**每条传送都放源**，
/// 距离只用来决定"至少等多久"：近距离至少 2 秒、越远越久、最多 8 秒。实现与全部参数见
/// <see cref="TeleportPreloader"/>；预载不可用时（游戏接口缺失/放源失败/异常）会静默退回原来的传送。
///
/// 2026-11-08（用户拍板「搬完就转镜头吧」）：**朝向改成"搬完当帧就转"**——原先只在"已到达"那一拍
/// （怪物 400ms / 普通 2.6 秒后）转，而游戏给交互提示要求人此刻就在能互动距离内、镜头也对着目标；
/// 落到会滑走的地方（第六章蟋蟀击杀点，锚点在巨蟋蟀背甲上）时 0.4 秒人就滑出去 4~7 米，等转头早没提示了。
/// 现在坐标一写进去就在同一个游戏线程动作里转向（方向用落点算，不读人物坐标——刚搬完读到的还是旧值），
/// "已到达"那拍仍按真实位置再对一次。详见 <see cref="FaceFromLanding"/>。
/// </summary>
public static class TeleportHelper
{
    const int PreDelayMs = 800;     // "正在前往" → 第一次坐标瞬移（模拟过场开始）
    const int PostDelayMs = 1800;   // 坐标就位 → "已到达"（场景加载 + 落地稳定）
    /// <summary>怪物传送的"已到达"延时（2026-10-20 用户实机反馈："怪物秒传了，但我都把怪物打死了，
    /// 播报才姗姗来迟"）。怪物传送本来就不预载、不跨区，1.8 秒只是在拖播报；
    /// 400 毫秒刚好够第一跳落地（搬人任务 `Task.Delay(0)` + 下一帧执行），又不会让人先砍两刀才听见。
    /// 落地核验/补踢照旧跑（500ms 一次、最多 3 次），只是播报不再等它——报错的位置由那几条日志兜着。</summary>
    const int MonsterArriveDelayMs = 400;
    const int VerifyGapMs = 500;    // 每次瞬移后核验落地的间隔（2026-08-19）
    const int ArriveThresholdM = 200;  // 距目标 ≤ 此值 = 已落地（容忍坐标兜底误差）
    const int MovedThresholdM = 150;   // 距瞬移前位置 ≥ 此值 = 已离开原地
    const double FallCm = 250;         // 人已掉到落点下方 ≥ 此值 = 锚点落点悬空，改保底落点重踢（2026-09-24）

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
    /// offsetCm：只在"拿不到交互锚点"时生效的固定偏移（默认 2 米；活体敌人由调用方给 2 米）。
    /// monsterTeleport（2026-10-20 用户拍板）：**怪物传送专用**——
    ///   ① 不放流送源、不预载（用户原话："我既然扫到了怪物，就说明它在我附近，大概率不需要预加载"）；
    ///   ② 连"正在前往"后的那 0.8 秒停顿也省掉，按下就搬人（"直接传送"）；
    ///   ③ 落点固定 2 米（调用方 offsetCm 给 200，见 NavMenu.LockedTargetOffsetCm）；
    ///   ④ 不念"正在前往"，"已到达"只等 400ms（<see cref="MonsterArriveDelayMs"/>）——
    ///      2026-10-20 实机反馈"秒传了，可我都把怪打死了播报才来"。
    /// 其余传送（剧情站/宝箱/交互物）一个字不变：照样预载、照样 0.8 秒。
    /// 道理：预载是给"跨区传送"防摔虚空用的（2026-09-30 / 10-03 实录），战斗中的怪物就在同一片
    /// 已加载的地面上，那 2 秒纯属白等——2026-10-20 用户实机抱怨"传送要等两秒"就是它。
    /// </summary>
    public static void StartTeleport(string name, float x, float y, float z, float offsetCm = 200f,
                                    AActor? interactTarget = null, bool monsterTeleport = false)
    {
        try
        {
            // 传送预加载（2026-10-03 用户拍板；2026-10-10 改成"每条传送都预载"，见 TeleportPreloader 的类注释）：
            // 先在目的地放一个游戏自己的流送源、把那个点附近的地面加载出来
            // （至少 2 秒、越远越久、最多 8 秒），再按下面的节奏搬人；
            // 落地之后流送源再多留 2 秒才撤（撤早了目的地那几块地会被卸回去）。
            // 返回 null = 读现场异常，本次不预载（放源失败返回的是"已完成的任务"：马上搬人，
            // 并由预载那边念"正在前往"）→ 一切照旧，包含下面那句"正在前往"。
            // **怪物传送例外（2026-10-20）**：不放源、不等，见方法注释。
            var preload = monsterTeleport ? null : TeleportPreloader.Arm(name, x, y, z);
            bool preloading = preload != null;
            // 怪物传送连"咻之前那 0.8 秒"也省掉：用户要的是"直接传送"（2026-10-20）。
            int preDelay = monsterTeleport ? 0 : PreDelayMs;

            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed)
            {
                Speak("无法获取角色位置，传送失败");
                return;
            }

            // ── 统一落点（2026-09-24 用户要求"所有传送都改交互点锚点"）──
            // 目标带交互数据 → 游戏交互锚点 + 按游戏配置算出的距离/方向，Z 取锚点高度；拿不到才用固定偏移。
            float landX = x, landY = y, landZ = z;
            bool anchorLanding = false;
            float offset = offsetCm;
            // 活体敌人（怪物/Boss）：以前靠"调用方给 ≥4 米的避让偏移"反推，2026-10-20 怪物落点收到 2 米后
            // 这个反推就不成立了，改成显式标记（monsterTeleport），旧口径留作兼容：
            // 这类目标默认不参与"贴到物件正前方"（大个子身体半径远超 3 米，贴上去会卡住，2026-09-19 实锤）；
            // 例外与"落空兜底绝不踢到它身上"都靠这个标记，所以提到方法作用域（2026-09-29）。
            bool liveEnemy = monsterTeleport || offsetCm >= 400f;
            try
            {
                var ppos = pawn.GetActorLocation();
                if (interactTarget != null && !interactTarget.IsDestroyed &&
                    InteractLanding.TryComputeLanding(interactTarget, ppos, liveEnemy, out var landingPt, out var diag))
                {
                    landX = landingPt.X; landY = landingPt.Y; landZ = landingPt.Z;
                    offset = 0f;
                    anchorLanding = true;
                    A11yLog.Info($"[传送] 交互落点: {name} {diag}");
                }
            }
            catch (Exception ex) { A11yLog.Warning($"[传送] 交互落点计算失败: {ex.Message}"); }

            A11yLog.Info($"[传送] 开始: {name} @ ({x:F0},{y:F0},{z:F0}) 落点偏移{offset / 100.0:F1}米"
                         + (anchorLanding ? $"（锚点落点 {landX:F0},{landY:F0},{landZ:F0}）" : ""));
            // 预载时"正在前往XX"由 TeleportPreloader 在"可以搬人"的那一刻念（免得玩家干等几秒听不到动静）。
            // 怪物传送（2026-10-20）：**这句不念**——它是秒传，紧接着就是"已到达"，两句抢断式开口撞在一起
            // 只会听见半句"正在前往…"被掐掉；直接等 400ms 报"已到达"更干净。
            if (!preloading && !monsterTeleport) Speak($"正在前往{name}");

            // 坐标瞬移（延时后执行，先播"正在前往"再咻）+ 落地核验/自动补踢（2026-08-19）
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    // 预载：先等目的地地面加载好（至少 2 秒、按距离递增、最多 8 秒），再走原来的节奏
                    if (preload != null) await preload;
                    await System.Threading.Tasks.Task.Delay(preDelay);   // 怪物传送 = 0（2026-10-20）
                    if (!_alive) return;   // mod 已卸载/重载：放弃执行（2026-08-18）

                    // 瞬移前的玩家位置（"是否真的落地"的判定基准）
                    bool haveBefore = false;
                    double beforeX = 0, beforeY = 0;
                    FThreading.RunOnGameThread(() =>
                    {
                        if (!_alive) return;
                        var p = WkUtils.GetControlledPawn();
                        if (p != null && !p.IsDestroyed)
                        {
                            var l = p.GetActorLocation();
                            beforeX = l.X; beforeY = l.Y;
                            haveBefore = true;
                        }
                    });

                    // 第 1 次瞬移的落点：锚点落点（调用前已算好）；没有交互锚点才退回固定偏移——
                    // 沿"目标→玩家传送前位置"方向退 offset 米，避免与目标（宝箱/交互物/怪物）重叠导致贴脸无法交互。
                    // 方向取"目标→玩家"，落在玩家来向一侧（2026-08-31；2026-09-19 起偏移由调用方给值）。
                    double curLandX = landX, curLandY = landY, curLandZ = landZ;
                    if (!anchorLanding && haveBefore)
                    {
                        double odx = beforeX - x, ody = beforeY - y;
                        double olen = System.Math.Sqrt(odx * odx + ody * ody);
                        if (olen > 1.0)   // 方向可用（>1cm）就退；只有和目标重合才退不了
                        {
                            double ok = offset / olen;
                            curLandX = x + odx * ok;
                            curLandY = y + ody * ok;
                        }
                    }

                    bool landed = false;
                    bool fallDetected = false;   // 锚点落点悬空（脚下没地板）→ 之后改用保底落点
                    double fallZ = 0;            // 悬空时"已经掉到"的高度（活体补踢用）
                    bool fallZValid = false;
                    double lastCheck = 0;   // 最后一次核验的"距目标/位移"（日志用）
                    float usedZ = (float)curLandZ;   // 最后一次实际用的落点高度（日志用）
                    for (int attempt = 1; attempt <= 3; attempt++)
                    {
                        if (!_alive) return;
                        // 落点悬空后的保底（2026-09-24；2026-09-29 按"活体/非活体"分开）：
                        //   非活体（土地庙等）：改用"目标原点 + 0 偏移"——土地庙的目标原点就是游戏
                        //     自己的重生点（最保险），交互物也一直是这么兜的（原行为不变）。
                        //   活体（怪/Boss）：**它的目标原点就是它自己的身体**，踢过去 = 钻进它怀里
                        //     （2026-09-29 蟋蟀击杀点 12:11 卡模实锤：人落在距目标 0 米、动不了）。
                        //     改成"同一个落点 XY、顺着已经掉到的高度往下钉"——人最后停在落点正下方
                        //     能站的地方，离怪远、不会再卡；三次都没钉住就随它落，不再动它。
                        bool useSafe = fallDetected && anchorLanding && !liveEnemy;
                        bool useGround = fallDetected && anchorLanding && liveEnemy && fallZValid;
                        float sx = useGround ? (float)curLandX : (useSafe ? x : (float)curLandX);
                        float sy = useGround ? (float)curLandY : (useSafe ? y : (float)curLandY);
                        float sz = useGround ? (float)fallZ : (useSafe ? z : (float)curLandZ);
                        usedZ = sz;
                        DoSet(name, sx, sy, sz, attempt, interactTarget);
                        if (attempt == 3) break;   // 第三次踢完不再核验（留给"已到达"播报判断）

                        await System.Threading.Tasks.Task.Delay(VerifyGapMs);
                        if (!_alive) return;
                        bool falling = false;
                        double dropCm = 0;
                        FThreading.RunOnGameThread(() =>
                        {
                            if (!_alive) return;
                            var p = WkUtils.GetControlledPawn();
                            if (p == null || p.IsDestroyed) { landed = true; return; }
                            var cur = p.GetActorLocation();
                            // 脚下没地板（2026-09-24 加）：锚点落点的前提是"锚点高度=地板高度"，
                            // 人已掉到落点下方 FallCm 还在往下 → 那块是空的，不能把人丢在那儿。
                            if (anchorLanding)
                            {
                                dropCm = cur.Z - sz;
                                if (dropCm < -FallCm) { falling = true; fallZ = cur.Z; fallZValid = true; return; }
                            }
                            double dx = cur.X - x, dy = cur.Y - y;
                            double dTarget = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                            lastCheck = dTarget;
                            // 已到目标附近 → 落地
                            if (dTarget <= ArriveThresholdM) { landed = true; return; }
                            // 没到目标但已明显离开原地（坐标兜底有误差时，以"离开原地"为准）
                            if (haveBefore)
                            {
                                double bx = cur.X - beforeX, by = cur.Y - beforeY;
                                double moved = System.Math.Sqrt(bx * bx + by * by) / 100.0;
                                if (moved >= MovedThresholdM) { landed = true; lastCheck = moved; }
                            }
                        });
                        if (landed) break;
                        if (falling)
                        {
                            fallDetected = true;
                            string next = liveEnemy
                                ? $"改用落点正下方({curLandX:F0},{curLandY:F0})的 {fallZ:F0} 重踢#{attempt + 1}"
                                : $"改用目标原点重踢#{attempt + 1}";
                            A11yLog.Warning($"[传送] 落点悬空: {name} 已掉到落点下方{dropCm / 100.0:F1}米，{next}");
                            continue;
                        }
                        A11yLog.Info($"[传送] 第{attempt}次瞬移未落地（距目标{lastCheck:F0}米），自动补踢#{attempt + 1}");
                    }

                    // 落地结果日志：距目标距离 + 相对落点的落差（核验循环结束时）
                    FThreading.RunOnGameThread(() =>
                    {
                        if (!_alive) return;
                        var p = WkUtils.GetControlledPawn();
                        if (p != null && !p.IsDestroyed)
                        {
                            var cur = p.GetActorLocation();
                            double dx = cur.X - x, dy = cur.Y - y;
                            double d = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                            string drop = anchorLanding ? $" 落差{(cur.Z - usedZ) / 100.0:F1}米" : "";
                            if (landed)
                                A11yLog.Info($"[传送] 落地核验: {name} @ ({cur.X:F0},{cur.Y:F0},{cur.Z:F0}) 距目标{d:F0}米{drop}");
                            else if (fallDetected && liveEnemy)
                                // 第三次是"钉到落点正下方"，按设计不再核验：这里只把真实位置记下来
                                A11yLog.Info($"[传送] 活体落点悬空，已钉在落点正下方: {name} @ ({cur.X:F0},{cur.Y:F0},{cur.Z:F0}) 距目标{d:F0}米{drop}");
                            else
                                A11yLog.Warning($"[传送] 多次补踢仍未落地: {name}，当前距目标{d:F0}米{drop}");
                        }
                    });
                }
                catch (Exception ex)
                {
                    A11yLog.Error($"[传送] 瞬移任务异常: {ex.Message}");
                }
            });

            // "已到达"播报 + 导航解除（传完全程后）
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    // 预载：与搬人那条线等同一个等待任务，两条线的相对节奏（咻 → 1.8 秒 → 已到达）不变
                    // 怪物传送（2026-10-20）：只有 400ms——秒传之后马上报，别等玩家把怪打完才出声。
                    if (preload != null) await preload;
                    await System.Threading.Tasks.Task.Delay(monsterTeleport ? MonsterArriveDelayMs : preDelay + PostDelayMs);
                    if (!_alive) return;   // mod 已卸载/重载：放弃执行（2026-08-18）
                    FThreading.RunOnGameThread(() =>
                    {
                        try
                        {
                            if (!_alive) return;
                            var p = WkUtils.GetControlledPawn();
                            string arrival;
                            if (p != null && !p.IsDestroyed)
                            {
                                var cur = p.GetActorLocation();
                                double dx = cur.X - x, dy = cur.Y - y;
                                double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                                // 指向目标的空间"叮"（2026-08-31）：落点偏移后盲人听声找目标
                                if (SpatialBeep.IsReady && dist < 100)
                                {
                                    var target = new FVector(x, y, z);
                                    double az = EnvironmentScanner.RecalcAzimuth(target);
                                    NavMenu.PlayNearBeep(target, az, dist);
                                }
                                arrival = dist < 80 ? $"已到达{name}" : $"已到达{name}，距离目标{Math.Max(0, (int)dist)}米";
                                // 稳定后的真实位置（2026-09-29 加）：落点悬空时这里的高差才是"最后站哪了"
                                A11yLog.Info($"[传送] 到达核验: {name} @ ({cur.X:F0},{cur.Y:F0},{cur.Z:F0})"
                                             + $" 距目标{dist:F0}米 高度差{(cur.Z - z) / 100.0:F1}米");
                            }
                            else
                            {
                                arrival = $"已到达{name}";
                            }
                            // 交互目标（2026-09-19）：落地后把镜头/角色转向交互点——游戏的交互提示要求
                            // "你在它正面 90° 内"，盲人没法自己转；实测（06:00 日志）不转就没有提示、转了提示就出来。
                            // 只转向、不播报交互范围状态（2026-09-19 用户要求：只要精准传送，不要一堆播报）。
                            if (interactTarget != null && !interactTarget.IsDestroyed)
                                FaceInteractTarget(interactTarget);
                            Speak(arrival);
                            // 传送途中弹过的交互提示会被这句"已到达"抢断——到达之后再补报一遍
                            // （走排队线，接在这句后面念，见 InteractMonitor.ForceReannounce）。
                            InteractMonitor.ForceReannounce();
                        }
                        catch { Speak($"已到达{name}"); }
                        NavMenu.OnTeleportArrived();
                    });
                    // 落地之后再让预载的流送源留一会儿（SettleMs）再撤：
                    // 撤早了目的地那几块地会被卸回去（探针阶段4 实测），人虽然已经站在那儿，
                    // 但脚下那几秒正是游戏按"人的新位置"重新流送的窗口，多撑一会儿更稳。
                    TeleportPreloader.ReleaseAfterArrival();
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

    /// <summary>在游戏线程执行一次坐标瞬移（BGUSetActorLocation，游戏官方封装，同图有效）。
    /// BGUSetActorLocation(actor, pos, bSweep, bTeleport, NeedReturnHitResult, bForceUpdate)
    /// ——按位置传参（C# 绑定参数名与反射 dump 有出入，具名会编译失败，2026-08-18 沿用 Ctrl+T 验证写法）。
    /// <para>faceTarget（2026-11-08 加）：搬完人**当帧就把镜头转过去**，见 <see cref="FaceFromLanding"/>。</para></summary>
    static void DoSet(string name, float x, float y, float z, int attempt, AActor? faceTarget)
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
                var cur = p.GetActorLocation();
                A11yLog.Info($"[传送] 瞬移#{attempt}: {name} 目标=({x:F0},{y:F0},{z:F0}) 当前=({cur.X:F0},{cur.Y:F0},{cur.Z:F0})");
                // 搬完就转镜头（2026-11-08 用户口径）：命令与"坐标就位"在同一个游戏线程动作里，
                // 中间不留任何等待——晚一步就可能错过游戏给交互提示的那几十毫秒（见 FaceFromLanding）。
                if (faceTarget != null && !faceTarget.IsDestroyed)
                    FaceFromLanding(faceTarget, x, y, z);
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[传送] 坐标就位异常: {ex.Message}");
            }
        });
    }

    static void Speak(string text)
    {
        try { A11yTolk.Speak(text, interrupt: true); }
        catch (Exception ex) { A11yLog.Error($"[传送] 播报异常: {ex.Message}"); }
    }

    /// <summary>搬完人当帧就把镜头/角色转向交互点（2026-11-08 用户拍板「搬完就转镜头吧」）。
    /// <para><b>为什么必须提前</b>：游戏给交互提示要同时满足"人离交互锚点 ≤ 能互动距离（这个目标 2 米）
    /// + 目标在镜头画面里 + 人朝它 ≤90°"（2026-09-24 反编译口径，见 <see cref="InteractLanding"/>）。
    /// 而落点只要沾在站不住的地方（第六章蟋蟀击杀点的锚点在巨蟋蟀背甲上，离它身体 13.5 米、高 8.9 米），
    /// 人搬过去会滑走：2026-11-08 21:09~21:15 实机五次，0.41 秒后人都已在锚点外 4.5~7.6 米。
    /// 原先"转头"是跟着"已到达"走的（怪物 400ms / 普通 2.6 秒后），到那时候圈早就出了。
    /// 现在搬完那一帧就转：基准=落点（脚底），方向=落点→锚点，于是人还在圈里的头几十毫秒镜头已经对着目标。
    /// 21:09:15 那次之所以能弹出「蟋蟀击杀点，抓住」，靠的就是锁怪流程提前把镜头转过去了
    /// （21:09:14.938「自动转向完成：已对准」→ 传送 → 43 毫秒后提示就来）。
    /// <para><b>为什么用落点算方向</b>：刚调完 <c>BGUSetActorLocation</c> 那一帧读人物坐标还是旧的，
    /// 详见 <see cref="InteractLanding.TryGetFacingYawFrom"/>。</para>
    /// <para>不读人的位置、不等待、不改位置；拿不到锚点/控制器就静默跳过（与落地后那次同款）。
    /// "已到达"那一拍还会再对一次朝向（人已经滑开时以真实位置为准），两处不冲突。</para></summary>
    static bool FaceFromLanding(AActor target, float x, float y, float z)
    {
        try
        {
            if (!InteractLanding.TryGetFacingYawFrom(target, new FVector(x, y, z), out float yaw)) return false;
            var ctrl = WkUtils.GetPlayerController();
            if (ctrl == null) return false;
            var cur = ctrl.GetControlRotation();
            ctrl.SetControlRotation(new FRotator(cur.Pitch, yaw, 0f));
            A11yLog.Info($"[传送] 搬完即转向交互点（yaw={yaw:F1}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[传送] 搬完转向交互点失败: {ex.Message}");
            return false;
        }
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
