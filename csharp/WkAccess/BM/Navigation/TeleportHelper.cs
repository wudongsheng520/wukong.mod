using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 传送执行（2026-08-18，导航系统升级"传送"）：
/// 复刻游戏原生传送的体验（探针实测：游戏传送 = 坐标瞬间跳变 + 黑屏/读条仪式感）。
/// 盲人视角的"仪式感"用语音+停顿模拟，且停顿放在"咻之后"——
/// 恰好符合游戏真实加载逻辑：角色先到新坐标，场景才以新位置为中心流式加载。
///
/// 流程：播"正在前往XX" → 约 0.8s 后坐标瞬移（BGUSetActorLocation，游戏官方封装，同图有效）
///      → 静置约 1.8s（场景加载 + 角色落地稳定）→ 播"已到达XX" → 交给 NavMenu 解除导航。
///
/// 同图判定由调用方（NavMenu）完成：站点解析出实时实体（Actor != null）= 当前世界有该目标 = 可瞬移；
/// 只有坐标无实体的（跨图/未加载）= 不瞬移，提示走过去。全链路仅游戏线程可用。
/// </summary>
public static class TeleportHelper
{
    const int PreDelayMs = 800;     // "正在前往" → 坐标就位（模拟过场开始）
    const int PostDelayMs = 1800;   // 坐标就位 → "已到达"（场景加载 + 落地稳定）

    static volatile bool _alive = true;

    /// <summary>mod 初始化/热重载时调用（静态字段复用必须复位，2026-08-18）。</summary>
    public static void SetAlive() => _alive = true;

    /// <summary>mod 卸载时调用：后续延迟任务放弃执行（防残留播报/清导航，2026-08-18）。</summary>
    public static void Stop() => _alive = false;

    /// <summary>
    /// 执行一次传送（调用方已确认同图+已解析坐标；游戏线程）。
    /// 完成后回调 NavMenu.OnTeleportArrived（解除导航/解锁/退出）。
    /// </summary>
    public static void StartTeleport(string name, float x, float y, float z)
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed)
            {
                Speak("无法获取角色位置，传送失败");
                return;
            }

            A11yLog.Info($"[传送] 开始: {name} @ ({x:F0},{y:F0},{z:F0})");
            Speak($"正在前往{name}");

            // 坐标瞬移（延时后执行，先播"正在前往"再咻）
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(PreDelayMs);
                    if (!_alive) return;   // mod 已卸载/重载：放弃执行（2026-08-18）
                    FThreading.RunOnGameThread(() =>
                    {
                        try
                        {
                            if (!_alive) return;
                            var p = WkUtils.GetControlledPawn();
                            if (p == null || p.IsDestroyed) return;
                            // BGUSetActorLocation(actor, pos, bSweep, bTeleport, NeedReturnHitResult, bForceUpdate)
                            // ——按位置传参（C# 绑定参数名与反射 dump 有出入，具名会编译失败，2026-08-18 沿用 Ctrl+T 验证写法）
                            b1.BGUFuncLibActorTransformCS.BGUSetActorLocation(
                                p, new FVector(x, y, z), false, true, false, false);
                            var cur = p.GetActorLocation();
                            A11yLog.Info($"[传送] 坐标已就位: {name} @ ({cur.X:F0},{cur.Y:F0},{cur.Z:F0})");
                        }
                        catch (Exception ex)
                        {
                            A11yLog.Error($"[传送] 坐标就位异常: {ex.Message}");
                        }
                    });
                }
                catch { }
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
                            if (p != null && !p.IsDestroyed)
                            {
                                var cur = p.GetActorLocation();
                                double dx = cur.X - x, dy = cur.Y - y;
                                double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                                Speak(dist < 80 ? $"已到达{name}" : $"已到达{name}，距离目标{Math.Max(0, (int)dist)}米");
                            }
                            else
                            {
                                Speak($"已到达{name}");
                            }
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

    static void Speak(string text)
    {
        try { A11yTolk.Speak(text, interrupt: true); }
        catch (Exception ex) { A11yLog.Error($"[传送] 播报异常: {ex.Message}"); }
    }
}
