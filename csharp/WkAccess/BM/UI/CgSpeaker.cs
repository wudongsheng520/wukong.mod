using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 剧情过场(CG)提示（2026-08-10 探针实锤）：
/// CG 进入瞬间游戏会发 SetGamePause(UIAndBattleInput) 瞬时暂停脉冲（3-5ms 立即恢复），
/// 普通战斗/菜单暂停无此脉冲。监听暂停进入沿 → 播报"进入剧情CG"。
/// 5 秒防重复窗口（CG 内可能多次脉冲）。
/// </summary>
public static class CgSpeaker
{
    const int RepeatWindowMs = 5000;
    static long _lastCgTick = -RepeatWindowMs;

    /// <summary>SceneMonitor.OnEvtSetGamePause 调用：UIAndBattleInput 暂停进入沿 → 播报</summary>
    public static void NotifyPausePulse()
    {
        try
        {
            long now = Environment.TickCount;
            if (now - _lastCgTick < RepeatWindowMs) return;   // 防重复
            _lastCgTick = now;
            A11yLog.Info("[Cg] 进入剧情CG");
            A11yTolk.Speak("进入剧情CG", interrupt: true);
        }
        catch { }
    }
}
