using System.Collections.Generic;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 手动路线录制（2026-08-17，Ctrl+R 开关）：用户自己掌握何时开始/停止——
/// 按一下开始（每 500ms 采一个真实位置点，>2m 才记），再按一下停止并入路径缓存。
/// 不依赖导航（导航/步行/骑马都记）；传送断点（相邻采样 >100m）停止时校验拒绝入库。
/// 2026-08-17 下午按用户要求取代"到达自动入库"：录什么、录不录，全由玩家决定。
/// </summary>
public static class RouteRecorder
{
    static readonly object Lock = new();
    static readonly List<FVector> _samples = new();
    static Thread? _thread;
    static volatile bool _recording;
    static volatile bool _alive = true;

    public static bool IsRecording => _recording;

    /// <summary>mod 初始化/热重载时调用（静态字段复用必须复位）。</summary>
    public static void SetAlive() => _alive = true;

    /// <summary>mod 卸载时调用：停采样线程。</summary>
    public static void Stop()
    {
        _alive = false;
        _recording = false;
    }

    /// <summary>Ctrl+R：开始/停止录制。</summary>
    public static void Toggle()
    {
        try
        {
            if (_recording) { StopAndSave(); return; }

            bool inGame = false;
            FThreading.RunOnGameThread(() => inGame = GameState.IsInGame);
            if (!inGame)
            {
                A11yTolk.Speak("请进入游戏后再记录路线", interrupt: true);
                return;
            }
            lock (Lock) _samples.Clear();
            _recording = true;
            _thread = new Thread(SampleLoop) { IsBackground = true, Name = "RouteRecorder" };
            _thread.Start();
            A11yLog.Info("[路线录制] 开始");
            A11yTolk.Speak("开始记录路线，走完再按一次Ctrl加R保存", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线录制] 开关异常: {ex.Message}");
        }
    }

    static void SampleLoop()
    {
        while (_recording && _alive)
        {
            try
            {
                FVector pos = default;
                bool has = false;
                FThreading.RunOnGameThread(() =>
                {
                    var p = WkUtils.GetControlledPawn();
                    if (p != null && !p.IsDestroyed)
                    {
                        pos = p.GetActorLocation();
                        has = true;
                    }
                });
                if (has)
                {
                    lock (Lock)
                    {
                        if (_samples.Count == 0 || DistM(pos, _samples[_samples.Count - 1]) > 2.0)
                            _samples.Add(pos);
                        if (_samples.Count > 800) _samples.RemoveAt(0);   // 防无限增长（约 1.6km 上限）
                    }
                }
            }
            catch { }
            Thread.Sleep(500);
        }
    }

    static void StopAndSave()
    {
        _recording = false;
        List<FVector> snapshot;
        lock (Lock) snapshot = new List<FVector>(_samples);
        if (snapshot.Count == 0)
        {
            A11yTolk.Speak("没有录到位置，未保存", interrupt: true);
            return;
        }
        A11yLog.Info($"[路线录制] 停止: {snapshot.Count} 点");
        // 入库（游戏线程，与 Ctrl+S 保存同路径）
        FThreading.RunOnGameThread(() => RouteFollower.AddWalkedPath(snapshot));
    }

    static double DistM(FVector a, FVector b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
    }
}
