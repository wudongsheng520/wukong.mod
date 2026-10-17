using System;
using System.Threading;

namespace WkAccess.A11y;

/// <summary>
/// 击败横幅的"占用闸"（2026-10-17，用户要求原话：**打死 boss 的时候击败横幅出现，
/// 这个时候任何播报都要暂时为这个横幅播报让路**）。
///
/// ── 为什么不能靠"删掉撞车那一句"解决 ────────────────────────────────────
/// 横幅那句话是抢断式开口，而全 Mod 有一百多处抢断式开口，任何一处都可能把它掐掉；
/// 2026-10-13 那次实机就是「进入剧情CG」与横幅相隔 16 毫秒撞车、两个抢断式撞在同一拍必丢一句。
/// 当时的处置是把 CG 那一句整条撤掉——**只治了那一个症状**。这里改成给横幅装闸：
/// 横幅开口期间，其余播报全被压住，谁也别想抢。
///
/// ── 开/关全是事件，没有轮询 ───────────────────────────────────────────
/// · <b>关闸</b>：横幅自己开口那一拍（我们发的话，时刻精确；实机日志里横幅开口比"页面 24 激活"
///   事件还早 15 毫秒，所以不能等页面事件来关闸）。
/// · <b>放闸</b>（哨子通道可用时）：NVDA 的句尾哨子回调 = **真念完**。
///   这条通道在本机已验证可用（实机日志：「speakSsml+哨子=可用」「哨子通道打通：第一句被动播报
///   由哨子确认念完（1219ms）」）。哨子是回调，不是问话，更不是轮询。
/// · <b>放闸</b>（哨子不可用时：非 NVDA 读屏 / 老 NVDA / 探测没过）：退化为"页面 24 收起"游戏事件。
///   页面生命周期是游戏事实，不是估时。
/// · <b>兜底</b>：一支**一次性**护栏表（自估念完时刻 + 15 秒），只在上面的事件都没来时救命，
///   写法与 <c>PopupSpeaker.ArmDropGuard</c> 同款——一次性定时器，不是轮询。
/// · <b>退化保险</b>：连"页面 24 激活"事件都没见过（3 秒内没来）＝我们手里根本没有"横幅在屏幕上"
///   的事件证据，那就退回改动前的行为（不占用），别把别人的播报白压十几秒。
///
/// ── 占用期间别人的话 ─────────────────────────────────────────────────
/// **压着不丢**（用户 2026-10-17 选"全等"，连「躲」也等、不设豁免），放行时按原顺序补念，
/// 见 <see cref="A11yTolk.EndHold"/>；被动通道那边由 <see cref="PassiveSpeech.SetBannerHold"/> 堵住
/// ——它是**绕过 A11yTolk 直接对 NVDA 开口**的，不堵它横幅就会被一条掉落/战斗追踪掐掉。
/// </summary>
public static class BannerHold
{
    const string Prefix = "[横幅让路]";
    /// <summary>哨子路线的护栏余量：哨子/页面事件一个都没来时，最多比"自估念完时刻"再多等这么久
    /// （一次性表）。这里给得宽，是因为它只兜"哨子通道卡住"这种病态。</summary>
    const int GuardSlackMs = 15000;
    /// <summary>退化路线（页面 24 收起）的护栏余量：**故意收紧**。
    /// 这一档本来就没有"真念完"的判据（老 NVDA / 别的读屏拿不到哨子），
    /// 再按宽余量压着别人的播报，就等于让那些用户白白静默十几秒——那是回归，不是改进。
    /// 所以退化路线的占用上限 = 自估念完时刻 + 3 秒，日志里写清楚"这一档是护栏放的"。</summary>
    const int PageSlackMs = 3000;
    /// <summary>退化保险的观察窗：这么久还没等到"页面 24 激活"就认为没有页面事件可用。</summary>
    const int PageProbeMs = 3000;

    static readonly object _lock = new();
    static bool _holding;
    /// <summary>放行改看"页面 24 收起"（拿不到哨子回执时的退化路线）。</summary>
    static bool _pageMode;
    /// <summary>这一代里见过"页面 24 激活"事件吗（退化保险判据）。</summary>
    static bool _pageSeen;
    static Timer? _guard;        // 主护栏（一次性，可重挂）
    static Timer? _pageProbe;    // 退化保险（一次性）
    static int _gen;             // 代次：一次占用一代，过期回调（上一代的哨子/表）一律作废
    static int _holdStartMs;     // 本次占用开始时刻（TickCount）
    static int _estMs;           // 这一句的自估时长（退化路线算剩余预算用）

    /// <summary>横幅占用中吗（诊断用）。</summary>
    public static bool Holding { get { lock (_lock) return _holding; } }

    /// <summary>横幅要开口了（<c>DefeatBannerSpeaker</c> 唯一调用点）：关闸 + 念这一句 + 念完放行。</summary>
    public static void SpeakBanner(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        // 设置菜单的静音闸口径**照旧优先**：开着时横幅照样不出声、照样留痕（与改动前一致）。
        // 不能因为改成直连就绕过它——那会把"菜单里全静音"这条现有承诺弄坏。
        if (A11yTolk.Suppressed)
        {
            A11yTolk.Speak(text, interrupt: true);
            return;
        }

        int gen;
        bool mark;
        lock (_lock)
        {
            gen = ++_gen;
            _holding = true;
            _pageMode = false;
            _pageSeen = false;
            _holdStartMs = Environment.TickCount;
            _estMs = A11yTolk.EstimateSpeechMs(text);
            ArmGuardLocked(gen, _estMs + GuardSlackMs, "护栏超时（既没哨子也没页面收起）");
            mark = MarkReady();
        }

        A11yTolk.BeginHold();                 // 主动播报闸
        PassiveSpeech.SetBannerHold(true);    // 被动通道闸（它绕过 A11yTolk 直接开口，必须单独堵）
        NvdaDirect.YieldToPriority = true;    // 别人卡在"被掐了就重发"循环里的那一条立刻收手

        A11yLog.Info($"{Prefix} 🔒 关闸：横幅开口期间任何播报排队等（这一句=\"{Head(text)}\"）"
                     + $"｜放行判据={(mark ? "NVDA 哨子回调（真念完）" : "页面 24 收起（哨子通道不可用）")}"
                     + $"｜护栏={_estMs + GuardSlackMs}ms");

        if (!mark)
        {
            // 哨子通道没就绪：可能就是"这次会话还没被动播报过、探测还没跑"。顺手把探测踢起来
            // （后台线程做，见 PassiveSpeech.EnsureDirectProbe），本局仍走退化路线，下一次横幅能吃到哨子。
            if (A11yTolk.IsNvdaReader()) PassiveSpeech.EnsureDirectProbe();
            SpeakNoMark(text, gen);
            return;
        }

        // 哨子只在 synchronous 模式下回调，而那个调用是**阻塞**的（官方 API 设计），
        // 所以必须丢到后台线程上（与 PassiveSpeech 同一条规矩：绝不占游戏线程）。
        var t = new Thread(() => SpeakViaMark(text, gen)) { IsBackground = true };
        try { t.Name = "WkAccess.BannerHold"; } catch { }
        t.Start();
    }

    /// <summary>页面开/关（<c>SceneMonitor.OnEvtUIActived</c> 转发；只在退化路线上当判据）。</summary>
    public static void NotifyPageActive(EnPageID page, bool active)
    {
        if (page != EnPageID.Defeated) return;
        if (active)
        {
            lock (_lock) { if (_holding) _pageSeen = true; }
            return;
        }
        int gen;
        bool hit;
        lock (_lock)
        {
            gen = _gen;
            hit = _holding && _pageMode;
        }
        if (hit) Release(gen, "页面 24 收起（游戏事件）");
    }

    /// <summary>热重载/卸载（<c>ModMain.DeInit</c>）：撤掉闸、丢掉压着的、废止所有在飞回调。</summary>
    public static void Stop()
    {
        lock (_lock)
        {
            _holding = false;
            _pageMode = false;
            _pageSeen = false;
            _gen++;
            DisposeTimersLocked();
        }
        NvdaDirect.YieldToPriority = false;
        PassiveSpeech.SetBannerHold(false);
        A11yTolk.AbandonHold("mod 卸载");
    }

    // ── 内部 ──────────────────────────────────────────────────────────

    /// <summary>哨子通道此刻可用吗（认到 NVDA + 直连探测通过）。探测由被动通道第一次开口时做，
    /// 打到 boss 那一刻通常早就做完了（战斗追踪/掉落都走那条通道）。</summary>
    static bool MarkReady() => A11yTolk.IsNvdaReader() && NvdaDirect.DirectOn;

    /// <summary>走哨子通道念（后台线程）：先掐掉当前朗读（＝改动前 <c>interrupt:true</c> 的立刻出声），
    /// 再用句尾哨子拿"真念完"的回执。</summary>
    static void SpeakViaMark(string text, int gen)
    {
        bool marked;
        int elapsed = 0;
        int err = 0;
        int attempts = 0;
        try
        {
            // 顺序要紧：先把"这次掐断是横幅干的"记在被动通道账上（此刻它那条还在飞），
            // 再 cancelSpeech。反过来的话，它可能已经读完账（记成"哨子没响也没人抢断"），
            // 连着三次就会把整条哨子通道误停用。
            PassiveSpeech.NotifyBannerInterrupt();
            NvdaDirect.CancelSpeech();
            var r = NvdaDirect.SpeakWithEndMark(text, out elapsed, out err, out attempts);
            marked = r == NvdaDirect.SpeakResult.Marked;
            if (!marked)
            {
                A11yLog.Warning($"{Prefix} ⚠ 哨子没回报真念完（结果={r} 返回码={err} 开口={attempts} 次，"
                                 + $"{elapsed}ms）→ 放行改看页面 24 收起");
            }
        }
        catch (Exception ex)
        {
            marked = false;
            A11yLog.Warning($"{Prefix} 横幅直连开口异常：{ex.GetType().Name}: {ex.Message} → 放行改看页面 24 收起");
        }

        if (marked)
        {
            A11yLog.Info($"{Prefix} ✅ 横幅念完（哨子 {elapsed}ms，开口 {attempts} 次）");
            Release(gen, "哨子回报念完");
            return;
        }

        // 没拿到回执：不猜、也不立刻放行——改看"页面 24 收起"这个游戏事件（护栏仍然兜底）。
        EnterPageMode(gen);
    }

    /// <summary>没有哨子通道时：走 Tolk 老路立刻出声（与改动前行为一致），放行改看页面收起。</summary>
    static void SpeakNoMark(string text, int gen)
    {
        EnterPageMode(gen);
        try { A11yTolk.Speak(text, interrupt: true, bypassBannerHold: true); }
        catch (Exception ex) { A11yLog.Warning($"{Prefix} 横幅开口异常：{ex.Message}"); }
    }

    /// <summary>进入"看页面收起"的退化路线：起一次性的退化保险（见 <see cref="PageProbeMs"/>），
    /// 并把主护栏**收紧**成"自估念完 + 3 秒"的剩余预算（见 <see cref="PageSlackMs"/>）。</summary>
    static void EnterPageMode(int gen)
    {
        bool live;
        int remain;
        lock (_lock)
        {
            live = _holding && gen == _gen;
            if (live)
            {
                _pageMode = true;
                remain = _estMs + PageSlackMs - (Environment.TickCount - _holdStartMs);
                ArmGuardLocked(gen, remain, $"退化路线护栏（自估念完 +{PageSlackMs / 1000} 秒）");
                ArmPageProbeLocked(gen);
            }
            else remain = 0;
        }
        if (!live) return;
        A11yLog.Info($"{Prefix} ⏳ 放行改看「页面 24 收起」事件（不按字数猜念完没有）；"
                     + $"本档占用上限 {Math.Max(0, remain)}ms（自估念完 +{PageSlackMs / 1000} 秒）；"
                     + $"若 {PageProbeMs}ms 内连「页面 24 激活」都没见过，就退回改动前行为（不占用）");
    }

    /// <summary>放闸（幂等：只有当前代次能放，过期回调一律忽略）。</summary>
    static void Release(int gen, string reason)
    {
        lock (_lock)
        {
            if (!_holding || gen != _gen) return;
            _holding = false;
            _pageMode = false;
            _pageSeen = false;
            DisposeTimersLocked();
        }
        NvdaDirect.YieldToPriority = false;
        PassiveSpeech.SetBannerHold(false);
        A11yTolk.EndHold(reason);
    }

    /// <summary>一次性主护栏表（只在锁内调；可重挂，重挂即换判据）。</summary>
    static void ArmGuardLocked(int gen, int ms, string why)
    {
        try { _guard?.Dispose(); } catch { }
        _guard = null;
        if (ms < 0) ms = 0;
        try
        {
            _guard = new Timer(_ => Release(gen, $"{why}，{ms}ms 到点"), null, ms, Timeout.Infinite);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{Prefix} 护栏表起不来：{ex.Message}");
        }
    }

    /// <summary>一次性退化保险表（只在锁内调）：窗口内没见过"页面 24 激活"就退回改动前行为。</summary>
    static void ArmPageProbeLocked(int gen)
    {
        try { _pageProbe?.Dispose(); } catch { }
        _pageProbe = null;
        try
        {
            _pageProbe = new Timer(_ =>
            {
                bool release;
                lock (_lock) release = _holding && gen == _gen && _pageMode && !_pageSeen;
                if (release) Release(gen, "没等到「页面 24 激活」事件 → 退回改动前行为（不占用）");
            }, null, PageProbeMs, Timeout.Infinite);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{Prefix} 退化保险表起不来：{ex.Message}");
        }
    }

    static void DisposeTimersLocked()
    {
        try { _guard?.Dispose(); } catch { }
        _guard = null;
        try { _pageProbe?.Dispose(); } catch { }
        _pageProbe = null;
    }

    static string Head(string? t, int n = 24)
        => string.IsNullOrEmpty(t) ? "" : (t!.Length > n ? t.Substring(0, n) + "…" : t);
}
