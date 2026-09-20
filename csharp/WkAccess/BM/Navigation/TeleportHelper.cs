using WkAccess.A11y;
using WkAccess.A11y.UE;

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

    static volatile bool _alive = true;

    /// <summary>mod 初始化/热重载时调用（静态字段复用必须复位，2026-08-18）。</summary>
    public static void SetAlive() => _alive = true;

    /// <summary>mod 卸载时调用：后续延迟任务放弃执行（防残留播报/清导航，2026-08-18）。</summary>
    public static void Stop() => _alive = false;

    /// <summary>
    /// 执行一次传送（调用方已确认同图+已解析坐标；游戏线程）。
    /// 完成后回调 NavMenu.OnTeleportArrived（解除导航/解锁/退出）。
    /// interactTarget（2026-09-19）：目标若是交互物/会交互的怪，落地后自动转向它的交互点
    /// （游戏要求"人在它正面 90° 内"才给交互提示，盲人没法自己转；实测不转就没提示）。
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

            A11yLog.Info($"[传送] 开始: {name} @ ({x:F0},{y:F0},{z:F0}) 落点偏移{offsetCm / 100.0:F1}米");
            Speak($"正在前往{name}");

            // 坐标瞬移（延时后执行，先播"正在前往"再咻）+ 落地核验/自动补踢（2026-08-19）
            System.Threading.Tasks.Task.Run(async () =>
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

                    // 落点偏移（2026-08-31 加；2026-09-19 起由调用方给值）：沿"目标→玩家传送前位置"
                    // 方向退 offsetCm，避免与目标（宝箱/交互物/怪物）重叠导致贴脸无法交互。
                    // 默认 2 米；活体敌人 5 米（大个子身体半径大，2 米会落在它身上卡死，见 NavMenu.LockedTargetOffsetCm）。
                    // 方向取"目标→玩家"，落在玩家来向一侧。
                    double landX = x, landY = y;
                    if (haveBefore)
                    {
                        double odx = beforeX - x, ody = beforeY - y;
                        double olen = System.Math.Sqrt(odx * odx + ody * ody);
                        if (olen > 1.0)   // 方向可用（>1cm）就退；只有和目标重合才退不了
                        {
                            double ok = offsetCm / olen;
                            landX = x + odx * ok;
                            landY = y + ody * ok;
                        }
                    }

                    bool landed = false;
                    double lastCheck = 0;   // 最后一次核验的"距目标/位移"（日志用）
                    for (int attempt = 1; attempt <= 3; attempt++)
                    {
                        if (!_alive) return;
                        DoSet(name, (float)landX, (float)landY, z, attempt);
                        if (attempt == 3) break;   // 第三次踢完不再核验（留给"已到达"播报判断）

                        await System.Threading.Tasks.Task.Delay(VerifyGapMs);
                        if (!_alive) return;
                        FThreading.RunOnGameThread(() =>
                        {
                            if (!_alive) return;
                            var p = WkUtils.GetControlledPawn();
                            if (p == null || p.IsDestroyed) { landed = true; return; }
                            var cur = p.GetActorLocation();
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
                        A11yLog.Info($"[传送] 第{attempt}次瞬移未落地（距目标{lastCheck:F0}米），自动补踢#{attempt + 1}");
                    }

                    // 落地结果日志：距目标距离（核验循环结束时）
                    FThreading.RunOnGameThread(() =>
                    {
                        if (!_alive) return;
                        var p = WkUtils.GetControlledPawn();
                        if (p != null && !p.IsDestroyed)
                        {
                            var cur = p.GetActorLocation();
                            double dx = cur.X - x, dy = cur.Y - y;
                            double d = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                            if (!landed)
                                A11yLog.Warning($"[传送] 多次补踢仍未落地: {name}，当前距目标{d:F0}米");
                            else
                                A11yLog.Info($"[传送] 落地核验: {name} @ ({cur.X:F0},{cur.Y:F0},{cur.Z:F0}) 距目标{d:F0}米");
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
                    await System.Threading.Tasks.Task.Delay(PreDelayMs + PostDelayMs);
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
