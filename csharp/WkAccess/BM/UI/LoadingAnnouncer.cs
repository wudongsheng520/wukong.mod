using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 加载开始 / 加载完成播报（2026-12-13 用户需求）：进入加载页念一句「加载中」，
/// 加载完成念一句「加载完成」。玩家不用靠画面和卡顿猜什么时候在过图、什么时候能动了。
///
/// <para><b>「加载中」挂哪</b>：<c>Evt_PostLoadingScreenOpen</c>（GameInstance 级，加载屏出现的当拍）。
/// 2026-12-13 实机 5 次加载 5 次命中，是这条链上最早、最稳的一个信号。
/// 启动黑屏（<c>FullBlack</c>）、正常过图（<c>Full</c>）、连战（<c>BossRush</c>）都发，
/// 用户口径是**不区分类型，照念**。</para>
///
/// <para><b>「加载完成」挂哪</b>：<c>SetGamePause(LoadingScreen, false)</c>——游戏解除加载暂停，
/// 世界真的开始跑、人也已经能动。实测它比关屏早 **3.03 秒**（4 次加载全是 3.03~3.04 秒），
/// 关屏那一刻人已经能动三秒了，所以"完成"以解除暂停为准；关屏那条**不订**，
/// 万一某次只有开屏没有恢复就少念一句（2026-12-13 用户口径：漏了不影响）。</para>
///
/// <para>不用的那几个：<c>Evt_PostLoadingScreenWaitUserInputBegin</c>（只在"停下等你翻页"阶段发，
/// 玩家开了「自动关闭加载界面」就一次都没有）、<c>Evt_OnLoadingStepFinish</c>（全项目找不到发起点）、
/// <c>Evt_LoadingBeginFadeAway</c>（声明有、实机 0 次）。</para>
///
/// <para><b>零轮询</b>：只订两条事件，平时一次调用都不产生；订阅由 SceneMonitor 的退避闸
/// 调 <see cref="TryInit"/> 完成（订上即停表，换 GameInstance 按引用比对重订）。</para>
/// </summary>
public static class LoadingAnnouncer
{
    static BGW_EventCollection? _events;
    static b1.EventDelDefine.Del_Void? _onOpen;

    /// <summary>已经念过「加载中」、还没念「加载完成」。</summary>
    static bool _loading;

    /// <summary>事件集订上了没有（供 SceneMonitor 的退避闸"订上即停表"）。</summary>
    public static bool Subscribed => _events != null;

    public static void Start() => _loading = false;

    public static void Stop()
    {
        _loading = false;
        Unsubscribe();
    }

    /// <summary>SceneMonitor 按退避闸调（订上即停表；换 GameInstance 时引用变了会重订）。</summary>
    public static void TryInit(UObject world)
    {
        try
        {
            var col = BGW_EventCollection.Get(world);
            if (col == null) return;
            if (ReferenceEquals(col, _events)) return;

            Unsubscribe();
            _onOpen ??= OnOpen;
            col.Evt_PostLoadingScreenOpen += _onOpen;
            _events = col;
            A11yLog.Info("[加载播报] ✅ 已订加载屏开屏事件（念「加载中」；「加载完成」由解除加载暂停驱动）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载播报] 订阅异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void Unsubscribe()
    {
        try
        {
            if (_events != null)
            {
                if (_onOpen != null) _events.Evt_PostLoadingScreenOpen -= _onOpen;
            }
        }
        catch { }
        _events = null;
    }

    // ───────────────────────── 游戏事件 ─────────────────────────

    static void OnOpen()
    {
        _loading = true;
        Say("加载中", "开屏");
    }

    /// <summary>加载屏解除暂停（世界开始跑 = 加载完成那一刻）。由 SceneMonitor 的
    /// <c>Evt_SetGamePause</c> 处理器转发。</summary>
    public static void OnLoadingPauseEnded()
    {
        if (!_loading) return;
        Finish("解除暂停");
    }

    static void Finish(string why)
    {
        _loading = false;
        Say("加载完成", why);
    }

    static void Say(string text, string why)
    {
        A11yLog.Info($"[加载播报] {text}（{why}）");
        try { A11yTolk.Speak(text); } catch { }
    }
}
