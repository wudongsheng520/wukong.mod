using System.Diagnostics;
using WkAccess.A11y;
using WkAccess.A11yMod;

namespace WkAccess.BM.UI;

/// <summary>
/// 帧率播报（2026-11-28，用户要求：「加一个按 F1 播报当前画面帧率就可以」）。
/// 2026-11-29 加**实时播报**（`Ctrl+F1` 开关，见下面"实时播报"一节；2026-12-09 前是 `Alt+F1`）。
///
/// <para><b>数据从哪来</b>：游戏每帧都会调一次 <c>b1.BGW_EnhancedInputMgrV2.OnTickWithGroup(float DeltaTime, int)</c>
/// （<c>BGWGameInstanceCS.TickAllGameInstComp</c> 泵的，见 <c>A11yMod\Patches\GameFrameTickPatch.cs</c>），
/// <c>DeltaTime</c> 就是这一帧实际花了多少秒。那个钩子本来就在跑（手柄/声呐/导航都挂在上面），
/// 只是以前把 <c>DeltaTime</c> 丢掉了；本类顺手把它记下来——**没有新增任何定时器、线程或轮询**。</para>
///
/// <para><b>怎么算（F1 那一路）</b>：攒够 <see cref="WindowSec"/> 秒就把"帧数 ÷ 这段秒数"存成一次快照，
/// 然后重新攒；按 F1 那一刻，当前这段已经攒够 <see cref="MinPartialSec"/> 秒就直接用当前这段，
/// 不够就用上一次快照。窗口半秒左右：既够稳（60 帧时约 30 帧样本），又够"当下"。</para>
///
/// <para><b>实时播报（Ctrl+F1 开关，2026-11-29 用户需求：「长按 f1 可以开启实时帧率播报，每 1 秒播报一次
/// 当前帧率，且尽量不能被其他被动的信息播报所打断」→「帧率播报是绝对优先的，我需要绝对精确的时间点和
/// 帧率数」→「改成 alt+f1 吧」）</b>：同一个每帧钩子里再走一条"整秒网格"——
/// 每满 1.000 秒，就在**那之后的第一帧**念一个整数（那一秒里过了多少帧），再重新数。
/// 格点按整秒推进（<c>_rtWindowTicks += 整秒数 × 1 秒</c>），所以卡一下也不会把后面的时间点拖歪；
/// 卡顿超过 1 秒的那一格**作废不念**（绝不念"1 帧"这种假数）。
/// 开口走 <c>interrupt: true</c> + <c>bypassBannerHold: true</c>：到点就打断别人，不等、不让
/// ——被动通道（掉落/开箱/已击败/战斗追踪）本来就"只在没人念时开口"，所以这里不需要仲裁，
/// 抢断它对被动通道是预期内的事（<c>PassiveSpeech</c> 会把"哨子没响"归因为被主动播报抢断）。</para>
///
/// <para><b>范围闸</b>：只有"游戏在前台 + 在游戏里 + 不在非战斗主页面"（<c>MenuGate.OffBattleMain</c>：
/// 剧情 CG、背包/土地庙那类输入型页面、游戏界面输入态、mod 三扇门）时才念；否则这一格静默跳过，
/// **开关状态不变**，回到战斗主界面自动继续。挡下/恢复各只留一行日志，不刷屏。</para>
///
/// <para><b>已知偏差</b>：①量的是**游戏逻辑帧**（游戏线程每 tick 画一帧），开帧生成时屏幕上呈现的约为两倍；
/// ②整数帧、1.000 秒窗口，粒度 ±1 帧；③我们只能保证"调用开口"落在到点后的那一帧，
/// 从调用到真正出声的 10~50ms 由读屏自己决定。</para>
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

    // ── 实时播报（Ctrl+F1）：整秒网格 ────────────────────────────────────────────

    /// <summary>一个整秒 = 多少个 <see cref="Stopwatch"/> tick（本机约 1000 万，取机器自己的频率，不写死）。</summary>
    static readonly long RtOneSec = Stopwatch.Frequency;

    /// <summary>网格的走针。开关打开那一刻重启，之后只读、不重启（重启就漂了）。</summary>
    static readonly Stopwatch _rtSw = Stopwatch.StartNew();

    static bool _rtOn;               // 开关
    static int _rtFrames;            // 本格已数帧数
    static long _rtWindowTicks;      // 本格起点（以 _rtSw 的 ElapsedTicks 记）
    static int _rtGrid;              // 第几格（只用于日志对账）
    static bool _rtSilent;           // 上一格是不是被范围闸挡下了（只在变化时记日志）
    static string _rtSilentWhy = "";

    /// <summary>实时播报开关（<c>KeyboardHotkeys.ToggleRealtimeFps</c> 翻它，`Ctrl+F1`）。
    /// 打开/关闭都把网格归零重走：第一格从"开启那一刻"起算，所以开启后约 1 秒才出第一个数。</summary>
    public static bool Realtime
    {
        get => _rtOn;
        set
        {
            if (_rtOn == value) return;
            _rtOn = value;
            _rtSw.Restart();
            _rtWindowTicks = 0;
            _rtFrames = 0;
            _rtGrid = 0;
            _rtSilent = false;
            _rtSilentWhy = "";
            A11yLog.Info(value ? $"{T} 实时播报开" : $"{T} 实时播报关");
        }
    }

    /// <summary>每帧一次（<c>GameFrameTickPatch.H_Frame</c> 转进来）。只做一次加法，开销可忽略。</summary>
    public static void OnFrame(float delta)
    {
        // 暂停/切图的超大 delta 不算进窗口（那一下不是"帧率低"，是根本没在出帧）
        if (delta > 0f && delta <= 1f)
        {
            _sum += delta;
            _frames++;
            if (_sum >= WindowSec)
            {
                _fps = _frames / _sum;
                _sum = 0f;
                _frames = 0;
            }
        }
        if (_rtOn) RealtimeFrame(delta);
#if !WKA_STABLE || WKA_DEV_PERF
        PerfRecorder.OnFrame(delta);   // F4 性能录制（2026-11-29）：关着就是一次布尔判断；稳定版不编译
#endif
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

    /// <summary>热重载/卸载收尾（<c>ModMain.DeInit</c> 调）：关掉实时播报、清计数，
    /// 免得旧程序集留着一个"开着"的开关继续念。</summary>
    public static void Stop()
    {
        _rtOn = false;
        _rtFrames = 0;
        _rtWindowTicks = 0;
        _rtGrid = 0;
        _rtSilent = false;
        _rtSilentWhy = "";
    }

    /// <summary>实时网格的一帧（只在开关打开时走）。
    /// 走到整秒边界就在这一帧开口——这就是"跟着游戏帧走"：误差 ≤1 帧（60 帧约 16ms）。</summary>
    static void RealtimeFrame(float delta)
    {
        // 超长帧（加载/切图/暂停回来）：这一格作废，格点重新对齐，绝不把"这一格只有 1 帧"念出去
        if (delta > 1f)
        {
            _rtFrames = 0;
            _rtWindowTicks = _rtSw.ElapsedTicks;
            return;
        }

        _rtFrames++;
        long elapsed = _rtSw.ElapsedTicks - _rtWindowTicks;
        if (elapsed < RtOneSec) return;

        // 按"整秒数"推进格点（不是"念完再等一秒"）：卡顿之后时间点也不会越走越歪
        long steps = elapsed / RtOneSec;
        _rtWindowTicks += steps * RtOneSec;
        int n = _rtFrames;
        _rtFrames = 0;
        _rtGrid++;
        Announce(n, elapsed);
    }

    /// <summary>念一格：范围闸 + 开口。整段包一层 try/catch——这段跑在游戏的每帧泵里，
    /// 异常逃出去会污染游戏的 tick（全类只有这一处 try，不是套娃）。</summary>
    static void Announce(int frames, long elapsedTicks)
    {
        try
        {
            string why = "";
            if (!GameWindow.IsForeground() || !GameState.IsInGame || MenuGate.OffBattleMain(out why))
            {
                if (!_rtSilent)
                {
                    _rtSilent = true;
                    _rtSilentWhy = !GameWindow.IsForeground() ? "游戏窗口不在前台"
                                 : !GameState.IsInGame ? "非游戏内"
                                 : why;
                    A11yLog.Info($"{T} 实时 {frames} 不念：{_rtSilentWhy}"
                                 + "（开关保持，回到战斗主界面自动继续）");
                }
                return;
            }
            if (_rtSilent)
            {
                _rtSilent = false;
                A11yLog.Info($"{T} 实时播报恢复（{_rtSilentWhy} 已解除）");
            }

            double ms = elapsedTicks * 1000.0 / Stopwatch.Frequency;
            A11yLog.Info($"{T} 实时 {frames}（窗口 {ms:F1}ms、第 {_rtGrid} 格）");
            A11yTolk.Speak(frames.ToString(), interrupt: true, bypassBannerHold: true);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} 实时播报异常: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
