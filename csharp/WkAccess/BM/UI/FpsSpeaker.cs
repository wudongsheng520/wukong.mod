using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 帧率播报（2026-11-28，用户要求：「加一个按 F1 播报当前画面帧率就可以」）。
///
/// <para><b>数据从哪来</b>：游戏每帧都会调一次 <c>b1.BGW_EnhancedInputMgrV2.OnTickWithGroup(float DeltaTime, int)</c>
/// （<c>BGWGameInstanceCS.TickAllGameInstComp</c> 泵的，见 <c>A11yMod\Patches\GameFrameTickPatch.cs</c>），
/// <c>DeltaTime</c> 就是这一帧实际花了多少秒。那个钩子本来就在跑（手柄/声呐/导航都挂在上面），
/// 只是以前把 <c>DeltaTime</c> 丢掉了；本类顺手把它记下来——**没有新增任何定时器、线程或轮询**。</para>
///
/// <para><b>怎么算</b>：攒够 <see cref="WindowSec"/> 秒就把"帧数 ÷ 这段秒数"存成一次快照，
/// 然后重新攒；按 F1 那一刻，当前这段已经攒够 <see cref="MinPartialSec"/> 秒就直接用当前这段，
/// 不够就用上一次快照。窗口半秒左右：既够稳（60 帧时约 30 帧样本），又够"当下"。</para>
///
/// <para><b>已知偏差（2026-11-28 用户要去游戏里对比开关帧生成）</b>：这里量的是<b>游戏逻辑帧</b>
/// 的节奏。开着帧生成（DLSS 插帧，ini 里 <c>InsertFrame</c>）时，屏幕上呈现的帧数大约是它的两倍
/// ——所以那个数字不是"屏幕帧率"，是"游戏每秒真正算了几帧"。用户对比时心里要有这个刻度。</para>
/// </summary>
public static class FpsSpeaker
{
    const string T = "[帧率]";

    /// <summary>统计窗口（秒）。半秒在 60 帧下约 30 帧样本，误差一两帧以内。</summary>
    const float WindowSec = 0.5f;

    /// <summary>按 F1 时，当前这段至少攒了这么多秒才拿它当准数（否则用上一次满窗快照）。</summary>
    const float MinPartialSec = 0.2f;

    static float _sum;      // 本窗口累计帧时间（秒）
    static int _frames;     // 本窗口帧数
    static float _fps;      // 上一次满窗算出来的帧率

    /// <summary>每帧一次（<c>GameFrameTickPatch.H_Frame</c> 转进来）。只做一次加法，开销可忽略。</summary>
    public static void OnFrame(float delta)
    {
        // 暂停/切图的超大 delta 不算进窗口（那一下不是"帧率低"，是根本没在出帧）
        if (delta <= 0f || delta > 1f) return;
        _sum += delta;
        _frames++;
        if (_sum >= WindowSec)
        {
            _fps = _frames / _sum;
            _sum = 0f;
            _frames = 0;
        }
    }

    /// <summary>F1：念当前帧率（<see cref="A11yMod.KeyboardHotkeys.SpeakFps"/> 调）。</summary>
    public static void SpeakCurrent()
    {
        try
        {
            float sec = _sum;
            float fps = sec >= MinPartialSec ? _frames / sec : _fps;
            if (fps <= 0f)
            {
                A11yLog.Info($"{T} 还没有帧数据（累计 {sec:F2} 秒），本次不念");
                A11yTolk.Speak("帧率还没算出来，稍等一下再按", interrupt: true);
                return;
            }

            float avgMs = 1000f / fps;
            A11yLog.Info($"{T} 播报：{fps:F0} 帧（窗口 {sec:F2} 秒、平均每帧 {avgMs:F1} 毫秒）");
            A11yTolk.Speak($"帧率 {fps:F0}", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} 播报异常: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
