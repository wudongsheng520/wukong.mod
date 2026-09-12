using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 轨迹记录（Ctrl+D8，2026-09-13 深夜新增）。
///
/// <para>按一次开始：每 1 秒在游戏线程读一次玩家位置，写一行 [轨迹] 日志
/// （t=序号 x=.. y=.. z=.. map=..）；再按一次停止。用途：测试内置路线时
/// 记录实际行进轨迹，离线把轨迹画出来与计划路线对比，看哪里偏航/撞墙。</para>
/// </summary>
internal static class TrajectoryRecorder
{
    static volatile bool _running;
    static volatile bool _alive = true;

    internal static void Toggle()
    {
        if (_running)
        {
            _running = false;
            A11yLog.Info("[轨迹] 记录停止");
            A11yTolk.Speak("轨迹记录停止", interrupt: true);
            return;
        }
        _running = true;
        A11yLog.Info("[轨迹] 记录开始（每秒一点，Ctrl+D8 停止）");
        A11yTolk.Speak("轨迹记录开始", interrupt: true);
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                int i = 0;
                while (_running && _alive)
                {
                    FThreading.RunOnGameThread(() =>
                    {
                        try
                        {
                            var p = WkUtils.GetControlledPawn();
                            if (p == null || p.IsDestroyed) return;
                            var l = p.GetActorLocation();
                            string mapName = GameState.CurrentMapName ?? "";
                            int mapId = AreasData.MapIdFromMapName(mapName);
                            A11yLog.Info("[轨迹] t=" + i + " map=" + mapId + " x=" + F(l.X)
                                + " y=" + F(l.Y) + " z=" + F(l.Z) + " " + mapName);
                        }
                        catch (Exception ex)
                        {
                            A11yLog.Error("[轨迹] 采样异常: " + ex.Message);
                        }
                    });
                    await System.Threading.Tasks.Task.Delay(1000);
                    i++;
                }
                if (_alive) A11yLog.Info("[轨迹] 记录结束，共 " + i + " 点");
            }
            catch (Exception ex)
            {
                A11yLog.Error("[轨迹] 任务异常: " + ex.Message);
            }
            finally { _running = false; }
        });
    }

    static string F(double v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
}
