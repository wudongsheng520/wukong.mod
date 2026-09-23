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
///
/// 2026-09-24 落点统一（用户要求"所有传送都改交互点锚点"）：
///   ① 落点计算收到本类里做（原先只有锁定点传送走锚点、剧情站点传送走固定 2 米偏移）：
///      目标带交互数据（土地庙/宝箱/门/机关/NPC…）→ 一律用游戏自己的交互锚点 + clamp(R×0.8, 2米, 5米)，
///      Z 取锚点高度；拿不到交互数据的（Boss/怪/纯坐标）才退回调用方给的固定偏移（见 offsetCm）。
///      起因（用户实测）：浮屠界-上层站点用"重生点坐标 + 固定 2 米偏移"，人落在平台外，
///      0.5 秒就比落点低 3.6 米、当场摔 420 血，再往下掉到锚点下方 13 米；
///      同一处改走锚点落点就稳稳站在地板上（日志 09-24 02:16 vs 02:17）。
///   ② 落空保护：锚点落点靠"锚点高度=地板高度"这个假设，一旦核验时发现人已掉到落点下方
///      FallCm 以上，就判定那块是空的 → 改用"目标原点 + 0 偏移"重踢（土地庙的目标原点
///      就是游戏自己的重生点，最保险）。
///   ③ 落点微调（同一需求的下半段）：锚点落点保证"站得住"，但不保证"提示弹得出来"——
///      用户实测宝箱落点距锚点 5 米、也自动转向了，游戏就是不给提示，得自己摸过去试。
///      所以落定之后再拿游戏自己的最佳交互目标当裁判，没提示就绕着锚点换几个站位，见 RefineToInteractPrompt。
///      2026-09-24 晚修正：换站位之前先"等站稳"——同一落点三次结果不同（没提示/没提示/有提示），
///      而"没提示"那两次提示都晚 1~2 秒才自己弹出来，说明主要矛盾是落地动画没结束、游戏不给判，
///      不是落点不对。详见 RefineToInteractPrompt 的注释。
///
/// 2026-08-19 实测修复"第一次传送原地不动、第二次才成功"（玩家反馈两种目标均复现）：
/// ①"坐标已就位"立即 GetActorLocation 读到的是瞬移前旧位置——游戏的落地是异步的，
///    一旦成功就是秒落（卧虎寺第二次落地到交互仅 ~0.3s），失败就是彻底不落（二进制）。
/// ②每个新目的地第一次瞬移都踢不进去、第二次必成 → 改成"核验位移 + 没动自动补踢"，
///    把过去"手动再传一次"自动化，无需玩家重复操作。
///
/// 同图判定由调用方（NavMenu）完成：目标坐标落在当前地图边界框内 = 可瞬移；
/// 坐标在框外（跨图/未游览）= 不瞬移，提示走过去。全链路仅游戏线程可用。
/// </summary>
public static class TeleportHelper
{
    const int PreDelayMs = 800;     // "正在前往" → 第一次坐标瞬移（模拟过场开始）
    const int PostDelayMs = 1800;   // 坐标就位 → "已到达"（场景加载 + 落地稳定）
    const int VerifyGapMs = 500;    // 每次瞬移后核验落地的间隔（2026-08-19）
    const int ArriveThresholdM = 200;  // 距目标 ≤ 此值 = 已落地（容忍坐标兜底误差）
    const int MovedThresholdM = 150;   // 距瞬移前位置 ≥ 此值 = 已离开原地
    const double FallCm = 250;         // 人已掉到落点下方 ≥ 此值 = 锚点落点悬空，改保底落点重踢（2026-09-24）
    const int RefineWaitMs = 7000;     // "已到达"最多等落点微调这么久（2026-09-24 首版 4000；
                                       // 09-24 晚调大：微调现在会先等"站稳"最多 2.8 秒再看提示，
                                       // 4 秒会把还在等站稳的微调直接掐断，于是"说了到了、提示随后才弹"）
    const double SettleEpsCm = 20;     // 判定"人已经站稳"的 Z 抖动容差（见 StableOnGround）

    static float _lastSrcZ;            // 上一次采样时玩家的 Z（StableOnGround 用；0 = 还没采过）

    static volatile bool _alive = true;

    /// <summary>mod 初始化/热重载时调用（静态字段复用必须复位，2026-08-18）。</summary>
    public static void SetAlive() { _alive = true; _lastSrcZ = 0; }

    /// <summary>mod 卸载时调用：后续延迟任务放弃执行（防残留播报/清导航，2026-08-18）。</summary>
    public static void Stop() => _alive = false;

    /// <summary>
    /// 执行一次传送（调用方已确认同图+已解析坐标；游戏线程）。
    /// 完成后回调 NavMenu.OnTeleportArrived（解除导航/解锁/退出）。
    /// interactTarget（2026-09-19 加，2026-09-24 起要求所有入口都传）：
    ///   ① 落点：它带交互数据就用游戏自己的交互锚点算落点（见类注释 ①，这是统一后的主路径）；
    ///   ② 朝向：落地后自动转向它的交互点（游戏要求"人在它正面 90° 内"才给交互提示，盲人没法自己转）；
    ///   ③ 微调：落地后若游戏没把提示弹到它身上，就绕着交互锚点换几个站位把它"站"出来（见类注释 ③）。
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
            // 目标带交互数据 → 交互锚点 + clamp(R×0.8, 2米, 5米)，Z 取锚点高度；拿不到才用固定偏移。
            float landX = x, landY = y, landZ = z;
            bool anchorLanding = false;
            float offset = offsetCm;
            InteractLanding.LandingPlan plan = default;
            try
            {
                var ppos = pawn.GetActorLocation();
                // 调用方给 ≥4 米的避让偏移 = 活体敌人（NavMenu.LockedTargetOffsetCm 的 5 米口径）：
                // 这类目标不参与"贴到物件正前方"（大个子身体半径远超 3 米，贴上去会卡住，2026-09-19 实锤）。
                bool liveEnemy = offsetCm >= 400f;
                if (interactTarget != null && !interactTarget.IsDestroyed &&
                    InteractLanding.TryComputeLanding(interactTarget, ppos, liveEnemy, out var p, out var diag))
                {
                    plan = p;
                    landX = p.Landing.X; landY = p.Landing.Y; landZ = p.Landing.Z;
                    offset = 0f;
                    anchorLanding = true;
                    A11yLog.Info($"[传送] 交互落点: {name} {diag}");
                }
            }
            catch (Exception ex) { A11yLog.Warning($"[传送] 交互落点计算失败: {ex.Message}"); }

            A11yLog.Info($"[传送] 开始: {name} @ ({x:F0},{y:F0},{z:F0}) 落点偏移{offset / 100.0:F1}米"
                         + (anchorLanding ? $"（锚点落点 {landX:F0},{landY:F0},{landZ:F0}）" : ""));
            Speak($"正在前往{name}");

            // 坐标瞬移（延时后执行，先播"正在前往"再咻）+ 落地核验/自动补踢（2026-08-19）
            // 末尾接落点微调（2026-09-24）：核验落地之后、播"已到达"之前，把交互提示"站"出来。
            var landTask = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(PreDelayMs);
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
                    double lastCheck = 0;   // 最后一次核验的"距目标/位移"（日志用）
                    float usedZ = (float)curLandZ;   // 最后一次实际用的落点高度（日志用）
                    for (int attempt = 1; attempt <= 3; attempt++)
                    {
                        if (!_alive) return;
                        // 落点悬空后的保底（2026-09-24）：改用"目标原点 + 0 偏移"——
                        // 土地庙的目标原点就是游戏自己的重生点（最保险），交互物/怪则是它自己身上。
                        bool useSafe = fallDetected && anchorLanding;
                        float sx = useSafe ? x : (float)curLandX;
                        float sy = useSafe ? y : (float)curLandY;
                        float sz = useSafe ? z : (float)curLandZ;
                        usedZ = sz;
                        DoSet(name, sx, sy, sz, attempt);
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
                                if (dropCm < -FallCm) { falling = true; return; }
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
                            A11yLog.Warning($"[传送] 落点悬空: {name} 已掉到落点下方{dropCm / 100.0:F1}米"
                                             + $"，改用目标原点重踢#{attempt + 1}");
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
                            if (!landed)
                                A11yLog.Warning($"[传送] 多次补踢仍未落地: {name}，当前距目标{d:F0}米{drop}");
                            else
                                A11yLog.Info($"[传送] 落地核验: {name} @ ({cur.X:F0},{cur.Y:F0},{cur.Z:F0}) 距目标{d:F0}米{drop}");
                        }
                    });

                    // ── 落点微调（2026-09-24，用户需求"精准传到交互提示弹出的位置"，宝箱尤甚）──
                    // 只在"锚点落点 + 有交互目标"时做：拿游戏自己的最佳交互目标当裁判，没有提示就往目标跟前挪。
                    // 已交互过的目标（宝箱已开/采集物已采/大门已开）直接跳过——游戏对它们压根不会再给提示，
                    // 挨个站位纯属白折腾（2026-09-24 用户实测：传一个【已激活】的宝箱，mod 还在找开箱提示）。
                    if (_alive && anchorLanding && interactTarget != null && !interactTarget.IsDestroyed)
                    {
                        if (EnvironmentScanner.IsInteractDone(interactTarget))
                            A11yLog.Info($"[传送] 微调跳过: {name} 已交互过（游戏不会再给交互提示）");
                        else
                        {
                            _lastSrcZ = 0;   // 清掉上一次的 Z 基准：站稳判定要从这一次落地重新起算
                            await RefineToInteractPrompt(name, interactTarget, plan);
                        }
                    }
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
                    await System.Threading.Tasks.Task.Delay(PreDelayMs + PostDelayMs);
                    if (!_alive) return;   // mod 已卸载/重载：放弃执行（2026-08-18）
                    // 等落点微调收尾（最多再 RefineWaitMs）：播报里的距离/提示音/朝向都要用最终站位，
                    // 否则会出现"说到了、其实还在挪"的自相矛盾。正常传送这时早就跑完了，等于没等。
                    try { await System.Threading.Tasks.Task.WhenAny(landTask, System.Threading.Tasks.Task.Delay(RefineWaitMs)); }
                    catch { }
                    if (!_alive) return;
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
                            // 微调期间弹过的交互提示会被这句"已到达"抢断——到达之后再补报一遍
                            // （走排队线，接在这句后面念，见 InteractMonitor.ForceReannounce）。
                            InteractMonitor.ForceReannounce();
                        }
                        catch { Speak($"已到达{name}"); }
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

    /// <summary>在游戏线程执行一次坐标瞬移（BGUSetActorLocation，游戏官方封装，同图有效）。
    /// BGUSetActorLocation(actor, pos, bSweep, bTeleport, NeedReturnHitResult, bForceUpdate)
    /// ——按位置传参（C# 绑定参数名与反射 dump 有出入，具名会编译失败，2026-08-18 沿用 Ctrl+T 验证写法）。</summary>
    static void DoSet(string name, float x, float y, float z, int attempt)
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

    /// <summary>
    /// 落点微调（2026-09-24，用户需求："能不能精准传到交互提示弹出的位置，宝箱尤其"）。
    ///
    /// 定位：**兜底**。落点本身已经按游戏真判据算好了（物件正前方 InteractDistance×0.6，见 InteractLanding），
    /// 正常情况落地就有提示、这里一步不挪。只有算出来的落点仍然弹不出提示时才动——
    /// 拿**游戏自己的判定当裁判**：BPS_PlayerInteractComp 每帧算出的 BestInteractEntityRef
    /// （<see cref="InteractMonitor.IsBest"/>）就是"屏幕上弹着谁"的唯一真相。
    ///
    /// ── 2026-09-24 实机修正：为什么"同一个落点有时弹、有时不弹" ──
    /// 用户反馈"还是得挪好几次"。查日志（棺材01，04:03）发现落点**每次都是同一个点、也都转向了**，
    /// 三次结果却是：没提示 → 没提示 → 有提示；而"没提示"那两次，提示都在落定 1~2 秒之后自己弹了出来
    /// （04:03:29 补报、04:03:43 弹出）。说明问题多半不在落点，而在**等得不够**：
    /// 瞬移之后角色还在空中/落地翻滚，游戏"攻击/跳跃/被击退/翻滚中不给交互"这道门还没开，
    /// 这时换站位纯属白挪（还把人挪到别处，用户体感就是"挪了好几次还要自己找"）。
    /// 所以这里先**等站稳**（<see cref="StableOnGround"/>：Z 不再变化 = 落地了、不是下落中），
    /// 站稳之前不判提示也不换站位；等稳了再看，一到就停。
    ///
    /// 全程静默（只写日志）：声音交给"已到达X"之后的交互补报（<see cref="InteractMonitor.ForceReannounce"/>）。
    /// 悬空保护同首次落点：站过去脚下空 2.5 米就退回原处并放弃，别再往里送。
    /// </summary>
    static async System.Threading.Tasks.Task<bool> RefineToInteractPrompt(string name, AActor target, InteractLanding.LandingPlan plan)
    {
        const double FallCmLocal = 250;
        const double MinCm = 120;      // 再近就贴进物件碰撞里了
        var spots = new (double Dist, double Deg, string Label)[]
        {
            (250, 0, "正面"), (130, 0, "正面贴脸"), (180, 90, "侧面"), (180, -90, "另一侧"), (200, 180, "背面"),
        };

        try
        {
            // 朝向必须先给：游戏挑交互目标要求"玩家正面与它夹角 ≤90°"，盲人自己转不了。
            FaceInteractTarget(target);

            // 先看当前落点有没有提示——落点按真判据算好后，绝大多数传送到这儿就结束（一步不挪）。
            // 但"落定瞬间"往往还在下落/翻滚中（那时游戏按规则不给提示），所以这里边等站稳边看：
            // 没站稳就先不判、也不换站位；最多等 StallWaitMs（超时按站稳处理，别为浮空平台卡死）。
            const int StallWaitMs = 2800;
            int waited = 0;
            while (waited < StallWaitMs)
            {
                await System.Threading.Tasks.Task.Delay(200);
                if (!_alive) return false;
                waited += 200;

                if (InteractMonitor.IsBest(target))
                {
                    A11yLog.Info($"[传送] 微调: {name} 落点已有交互提示（{InteractMonitor.BestLabel}）");
                    return true;
                }
                if (StableOnGround()) break;   // 站稳了，提示还是没有 → 落点确实不行，开始换站位
            }

            if (InteractMonitor.IsBest(target))
            {
                A11yLog.Info($"[传送] 微调: {name} 落点已有交互提示（{InteractMonitor.BestLabel}）");
                return true;
            }
            if (waited >= 200)
                A11yLog.Info($"[传送] 微调: {name} 落点等了 {waited / 1000.0:F1} 秒仍没提示"
                             + $"，开始换站位（提示目标={BestLabelOrNone()}）");
            else
                A11yLog.Info($"[传送] 微调: {name} 落点没提示（当前提示目标={BestLabelOrNone()}），开始换站位");

            // 候选站位 = 绕锚点旋转的几档 + 最后一档"备用方向"（两个落点口径里没用上的那个）
            var cands = new List<(double Ux, double Uy, double Dist, string Label)>();
            foreach (var (dist0, deg, label) in spots)
            {
                // 站位距离不超过首次落点（别越挪越远），也不近于 MinCm
                double dist = System.Math.Min(dist0, System.Math.Max(plan.DistCm, MinCm));
                double rad = deg * System.Math.PI / 180.0;
                double cos = System.Math.Cos(rad), sin = System.Math.Sin(rad);
                cands.Add((plan.Ux * cos - plan.Uy * sin, plan.Ux * sin + plan.Uy * cos, dist, $"{label}({deg:F0}°)"));
            }
            if (plan.DistAltCm > 0 && (plan.UxAlt != 0 || plan.UyAlt != 0))
                cands.Add((plan.UxAlt, plan.UyAlt, System.Math.Min(plan.DistAltCm, InteractLanding.MAX_CM), "备用方向"));

            int index = 0;
            foreach (var (cux, cuy, cdist, label) in cands)
            {
                if (!_alive) return false;
                double dist = cdist;
                var land = InteractLanding.LandingFromAnchor(plan.Anchor, cux, cuy, dist);

                // 挪之前先记下"现在站的地方"：一是用来跳过重复站位，二是悬空时退回这儿
                double bx = 0, by = 0, bz = 0;
                bool haveBefore = false;
                FThreading.RunOnGameThread(() =>
                {
                    var p = WkUtils.GetControlledPawn();
                    if (p == null || p.IsDestroyed) return;
                    var l = p.GetActorLocation();
                    bx = l.X; by = l.Y; bz = l.Z; haveBefore = true;
                });
                if (haveBefore)
                {
                    double gx = land.X - bx, gy = land.Y - by;
                    if (System.Math.Sqrt(gx * gx + gy * gy) < 40) continue;   // 跟现在站的地方几乎一样，不用挪
                }
                double backX = bx, backY = by, backZ = bz;   // 悬空退回点（上面那份"挪之前"的站位，之后不再改）

                index++;
                FThreading.RunOnGameThread(() =>
                {
                    if (!_alive) return;
                    var p = WkUtils.GetControlledPawn();
                    if (p == null || p.IsDestroyed) return;
                    b1.BGUFuncLibActorTransformCS.BGUSetActorLocation(p, land, false, true, false, false);
                });
                A11yLog.Info($"[传送] 微调#{index}: {name} 站位={label} 距锚点{dist / 100.0:F1}米");

                // 两拍观察：先判脚下有没有地板（同首次落点的悬空保护），再看提示出来没有
                bool dropped = false;
                for (int i = 0; i < 2; i++)
                {
                    await System.Threading.Tasks.Task.Delay(i == 0 ? 200 : 300);
                    if (!_alive) return false;
                    FThreading.RunOnGameThread(() =>
                    {
                        var p = WkUtils.GetControlledPawn();
                        if (p == null || p.IsDestroyed) return;
                        var cur = p.GetActorLocation();
                        if (cur.Z < land.Z - FallCmLocal) dropped = true;
                    });
                    if (dropped)
                    {
                        A11yLog.Warning($"[传送] 微调#{index} 站位悬空（脚下空），退回原处并放弃微调: {name}");
                        FThreading.RunOnGameThread(() =>
                        {
                            var p = WkUtils.GetControlledPawn();
                            if (p == null || p.IsDestroyed) return;
                            b1.BGUFuncLibActorTransformCS.BGUSetActorLocation(
                                p, new FVector((float)backX, (float)backY, (float)backZ), false, true, false, false);
                        });
                        return false;
                    }
                    if (InteractMonitor.IsBest(target))
                    {
                        A11yLog.Info($"[传送] 微调命中: {name} 交互提示已弹出（{InteractMonitor.BestLabel}）");
                        return true;
                    }
                }
                FaceInteractTarget(target);   // 站到新位置后重新转正（方向变了）
            }

            // 全都失败：把"战斗门"状态带上——游戏的 CheckInBattle 会把交互提示直接掐掉（挪到哪儿都没用）。
            // 只写日志，不播报（2026-09-24 用户明确说不要这句提示）。
            bool inCombat = false;
            try { inCombat = CombatGate.IsActive; } catch { }
            A11yLog.Warning($"[传送] 微调未命中: {name} 换了 {index} 个站位仍没有交互提示"
                            + $"（当前提示目标={BestLabelOrNone()} 战斗门={inCombat}），落点保持原地");
            return false;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[传送] 落点微调异常: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    static string BestLabelOrNone()
        => string.IsNullOrEmpty(InteractMonitor.BestLabel) ? "无" : InteractMonitor.BestLabel;

    /// <summary>人是否已经站稳在地上（2026-09-24 加，落点微调用）。
    /// 判据只有一条：**这次采样的 Z 和上次比几乎没变**（容差 20cm）——竖直方向不动了，
    /// 说明人已经落地、不再下落，也不是被瞬移后的补间/翻滚带着走。
    /// 为什么只看 Z：XY 会被人自己按方向键影响，Z 不会；瞬移后的"还在空中"必然是 Z 在变。
    /// 采样在游戏线程做（GetActorLocation 要求），每次调用推进一次采样。
    /// 第一次调用（没有基准）不算稳，返回 false。</summary>
    static bool StableOnGround()
    {
        bool stable = false;
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                var p = WkUtils.GetControlledPawn();
                if (p == null || p.IsDestroyed) return;
                float z = p.GetActorLocation().Z;
                if (_lastSrcZ != 0 && System.Math.Abs(z - _lastSrcZ) <= SettleEpsCm) stable = true;
                _lastSrcZ = z;
            }
            catch { }
        });
        return stable;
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
