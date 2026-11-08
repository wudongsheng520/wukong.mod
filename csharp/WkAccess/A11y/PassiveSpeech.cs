using System;
using System.Collections.Generic;
using System.Threading;

namespace WkAccess.A11y;

/// <summary>
/// 被动播报协调（2026-10-07，用户拍板的"路线 B"）。
///
/// ── 哪些算"被动播报"（用户 2026-10-07 定的口径）──────────────────────────
/// **游戏自己要说的话**：掉落/开箱/采集的东西、教学弹窗、升级/灵光点、打坐奖励、
/// 「已击败 XXX」、通关结算…… 这些错过了没法让游戏再喊一遍——历史上"掉落念一半就没了"
/// 就是这么来的（2026-09-23 实机日志：掉落开口 23 毫秒后被 DefeatSpeaker 延迟 3.5 秒的
/// 「已击败」抢断，而且它永不重念）。
/// 玩家按键触发的播报（跳焦点/扫描/导航/详情/报方位…）**不走这里**——那是"你要的反馈"，
/// 必须跟手；让它排队等被动播报念完＝把跟手改坏，所以一个字不碰（仍旧 <see cref="A11yTolk"/>）。
/// 2026-10-08 起还有第三种走这里：<c>BM/Battle/CombatTracker</c>（「战斗追踪」）每 3 秒那句
/// Boss 方位播报——它既不是游戏说的话、也不是按键触发的，但同样是"错过一次不心疼、
/// 绝不能掐掉别人的话"，所以出口用 <see cref="Announce"/>，开口前先问 <see cref="IsSpeaking"/>。
///
/// ── 做法 ──────────────────────────────────────────────────────────
/// ① 同一时刻只让**一条**被动播报占着喇叭；占着期间后面来的被动播报**压着不念**（不抢断，
///    也不再"补念"——补念会让同一句听两遍，2026-10-01 用户已拍板不要）；
/// ② 什么时候放行不再按字数估：那一句走 <see cref="NvdaDirect"/> 直连 NVDA 的 SSML 通道，
///    句尾挂哨子，**哨子响 = 真念完了**（这是本次改动的全部意义）；
/// ③ 哨子没响/没念成的几种情况分开归因，绝不混成一句"没念完"：
///    · 期间有主动播报抢断（<see cref="NotifyActiveInterrupt"/> 记过账）→ 预期内，记 Info；
///    · 开口前被 cancelSpeech 掐掉（返回码 1223，一个字都没念）→ **重发**（<see cref="NvdaDirect"/> 内部做），
///      重发完还不行就把这一句交给 Tolk，通道继续用（2026-10-07 实机教训：这里原来会误停用整条通道）；
///    · NVDA 还在朗读、却已经同步返回（2026.3 起问得到）→ 前提不成立，立刻停用直连；
///    · 接口报错（返回码非 0 且不是 1223，例如 1717 不支持）→ 立刻停用直连；
///    · 其它（哨子静默，也不在朗读）→ 连续 3 次才停用直连（一次可能是玩家自己掐了话）。
/// ④ 停用直连 = **退回 Tolk 老路 = 回到今天的行为**，压着的那些立刻用老路补念一遍，
///    绝不出现"被动播报从此刻起彻底哑巴"；
/// ⑤ 非 NVDA 读屏（保益/争渡/JAWS/SA/SAPI）、NVDA 2024.1 以下、Tolk 没认到 NVDA —— 
///    一切照旧走 Tolk，行为与改动前**一字不差**。
///
/// 与 <see cref="A11yTolk"/> 的关系是单向通知 + 回退调用（同一程序集内互相引用，没有事件订阅，
/// 热重载时不留悬挂的委托）。
/// </summary>
public static class PassiveSpeech
{
    const string Prefix = "[被动播报]";

    static readonly object _lock = new();
    static readonly List<string> _queue = new();
    static readonly AutoResetEvent _wake = new(false);

    static volatile bool _alive = true;
    static bool _probeStarted;        // 后台探测线程是否已起（一个程序集只起一次）
    static Timer? _watchdog;

    /// <summary>击败横幅占用期（2026-10-17，见 <see cref="BannerHold"/>）：本通道一条都不开。
    /// 必堵这里：本通道是**绕过 <see cref="A11yTolk.Speak"/> 直接对 NVDA 开口**的，
    /// 不堵它，横幅念到一半就会被一条掉落/战斗追踪掐掉（那是最典型的"横幅被抢"）。
    /// 放行由 <see cref="SetBannerHold"/> 负责，即时唤醒，不靠轮询发现。</summary>
    static volatile bool _held;

    static bool _inFlight;            // 有一条被动播报正占着喇叭（直连通道里）
    static int _inFlightAt;           // 它是什么时候开口的（TickCount，看门狗/问话用）
    static string _inFlightText = ""; // 它是什么（给估算兜底 + 日志）
    static bool _interrupted;         // 这条占着喇叭期间，有没有主动播报来抢断
    static string _interruptReason = "";   // 抢断来自谁（只用于日志措辞：按键播报／击败横幅）
    static int _noMarkStreak;         // 连续"哨子没响且无抢断"的次数
    static bool _markEverWorked;      // 第一句由哨子确认（打一条 Info 给实机核对）
    static bool _retrySavedLogged;    // "重发救回一句"是否已经打过 Info（每局最多一条）

    /// <summary>被动播报现在是否占着喇叭（正在念，或压着还没念）。给别的模块问话用，
    /// 例如 <see cref="WkAccess.BM.UI.ChapterAwardAnnouncer"/> 用它判断"摘要念完没有"
    /// （此前只能按字数估 4~30 秒）。
    /// <para>2026-10-08：原来还有一个问话方——<c>NavMenu</c> 的 3 秒锁怪雷达（念之前问一句
    /// "现在有没有人在念"好让路），雷达当天撤掉、那处问话随之消失；同一天「战斗追踪」
    /// （<c>BM/Battle/CombatTracker.cs</c>）把这条问话接了回去：它每 3 秒开口前问
    /// <see cref="IsSpeaking"/>，有人念就跳过这一跳，自己的播报也走 <see cref="Announce"/>。
    /// 本类仍是"被动播报念完没有"的唯一准信。</para></summary>
    public static bool IsSpeaking
    {
        get
        {
            lock (_lock)
            {
                if (_queue.Count > 0) return true;
                if (!_inFlight) return false;
                // 挂死护栏：估时 + 10 秒还没结束就不算"在念"（问话方别被一个卡住的通道永远堵着）
                return Environment.TickCount - _inFlightAt < HangCapMs(_inFlightText);
            }
        }
    }

    /// <summary>被动播报通道**念空**了（队列空、也没有正在念的那一条）——2026-10-08 新增。
    /// <para>为什么要有它：以前"念完没有"只能反复问 <see cref="IsSpeaking"/>，那就是轮询
    /// （用户 2026-10-08 原话「我最讨厌轮询」）。现在多一条**事件式**的路：
    /// 需要"等摘要念完再开口"的模块（<c>BossRushSettlementAnnouncer</c> 的数据页）
    /// 挂在这里，不必自己起表。</para>
    /// <para>在**游戏线程**上回调（内部 <c>FThreading.RunOnGameThread</c>）；
    /// 通知方只做一次"从忙到闲"的跳变通知，重复订阅由订阅方自己负责拆线。
    /// 订阅方抛异常一律吞掉，不影响这条通道。</para></summary>
    public static event Action? OnIdle;

    /// <summary>
    /// 被动播报入口。等价于 <c>A11yTolk.Speak(text, interrupt: true)</c>，只是**能走直连时**
    /// 会带上哨子保护并与其他被动播报排队。任何一条走不通都自动退回 Tolk，调用方不用管。
    /// 线程不限（内部只做入队 + 唤醒）。
    /// </summary>
    public static void Announce(string text)
    {
        if (!_alive || string.IsNullOrEmpty(text)) return;

        // 静音闸（设置菜单开着）一律交回 Tolk：那一条留痕（"🔇 静音闸挡下"）只在它那儿，
        // 别在两处各写一份口径。
        if (A11yTolk.Suppressed)
        {
            A11yTolk.Speak(text, interrupt: true);
            return;
        }

        bool nvda = A11yTolk.IsNvdaReader();
        if (nvda && NvdaDirect.DirectOn)
        {
            lock (_lock) _queue.Add(text);
            _wake.Set();
            return;
        }

        // 今天那条路：没读屏 / 别家读屏 / 老 NVDA / 探测还没跑完 / 直连已停用
        A11yTolk.Speak(text, interrupt: true);

        // 第一次遇到被动播报（且读屏确实是 NVDA）→ 把能力探测丢到后台线程去，别占游戏线程；
        // 从**下一次**被动播报起走直连。探测结论见 NvdaDirect 那行「直连通道探测：…」日志。
        if (nvda && !_probeStarted) StartWorker();
    }

    /// <summary>主动播报要抢断了（<see cref="A11yTolk.Speak"/> 里 interrupt:true 时调用）。
    /// 只用来给"哨子没响"归因：正在念被动播报时被玩家按键的播报抢断，哨子自然不响，
    /// 这不是通道不灵——把这两件事混在一起会导致误降级，也会把真正的诊断信息埋掉。</summary>
    public static void NotifyActiveInterrupt()
    {
        try
        {
            lock (_lock) { if (_inFlight) { _interrupted = true; _interruptReason = "按键播报"; } }
        }
        catch { }
    }

    /// <summary>击败横幅要抢断（<see cref="BannerHold"/> 调，在它 cancelSpeech **之前**调）。
    /// 与 <see cref="NotifyActiveInterrupt"/> 同一件事，只是把归因写成"击败横幅"，
    /// 免得日志把横幅抢断说成"被按键播报掐断"，也免得把它算成"哨子不灵"（连着三次会误停用直连）。</summary>
    public static void NotifyBannerInterrupt()
    {
        try
        {
            lock (_lock) { if (_inFlight) { _interrupted = true; _interruptReason = "击败横幅"; } }
        }
        catch { }
    }

    /// <summary>击败横幅占用闸（2026-10-17，见 <see cref="BannerHold"/>）：开＝本通道一条都不开；
    /// 关＝立刻唤醒后台线程继续（<c>_wake.Set()</c>，不是等下一轮 500 毫秒兜底）。</summary>
    public static void SetBannerHold(bool on)
    {
        _held = on;
        if (!on)
        {
            try { _wake.Set(); } catch { }
        }
    }

    /// <summary>把直连能力探测踢起来（后台线程，幂等）。给 <see cref="BannerHold"/> 用：
    /// 横幅要靠"哨子回报真念完"才能精确放行；万一这次会话还没被动播报过、探测还没跑，
    /// 就先踢一脚——本局那次仍走退化路线（页面收起），下一次横幅就能吃到哨子。</summary>
    public static void EnsureDirectProbe()
    {
        if (!_alive) return;
        StartWorker();
    }

    /// <summary>把**还没开口**的一条撤掉（按文本全等，只撤一条）。
    /// <para>用途（2026-11-08 片尾报幕）：报幕那边一句一条地喂，收到"片尾结束了"就收工——
    /// 但工作线程可能还没把最后那条取走，它会在收工之后自己冒出来。收工前按原文撤一次即可；
    /// 已经在念的那条不受影响（那边由 <c>Tolk_Silence</c> 掐断）。</para>
    /// <para>不做成"清空整个队列"：这个队列里可能还压着别处的被动播报（掉落/成就），
    /// 别为了关片尾把别人的话一起吞了。</para></summary>
    public static bool TryRemoveQueued(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try { lock (_lock) return _queue.Remove(text); }
        catch { return false; }
    }

    /// <summary>热重载/卸载（ModMain.DeInit 调用）：旧程序集不再开口。记录文件不动。</summary>
    public static void Stop()
    {
        _alive = false;
        try { _watchdog?.Dispose(); } catch { }
        _watchdog = null;
        lock (_lock) _queue.Clear();
        try { _wake.Set(); } catch { }      // 让后台线程立刻醒来看见 _alive=false 收工
        NvdaDirect.ClearCallback();         // 别让哨子还回调旧程序集（每次开口都会重注册，清掉无害）
    }

    // ── 后台线程 ────────────────────────────────────────────────────────

    static void StartWorker()
    {
        lock (_lock)
        {
            if (_probeStarted) return;
            _probeStarted = true;
            // 不存字段：线程在跑的时候由运行时保活，存着反而落一个"只赋不读"的字段
            var t = new Thread(WorkerLoop) { IsBackground = true };
            try { t.Name = "WkAccess.PassiveSpeech"; } catch { }
            t.Start();
        }
    }

    static void WorkerLoop()
    {
        try { NvdaDirect.Probe(); }
        catch { }
        if (!NvdaDirect.DirectOn) return;    // 探测不过 → 线程收工，之后一切照 Tolk（Announce 已经这么走了）

        try { _watchdog = new Timer(WatchdogTick, null, 1000, 1000); } catch { }

        while (_alive && NvdaDirect.DirectOn)
        {
            // 击败横幅占用期（2026-10-17）：一条都不开——开新句会把横幅掐掉。
            // 放行时 SetBannerHold(false) 会 _wake.Set()，这里是即时醒来；500 毫秒只是原有兜底。
            if (_held) { _wake.WaitOne(500); continue; }

            string? text;
            lock (_lock)
            {
                if (_queue.Count > 0)
                {
                    text = _queue[0];
                    _queue.RemoveAt(0);
                    _inFlight = true;
                    _inFlightAt = Environment.TickCount;
                    _inFlightText = text;
                    _interrupted = false;
                    _interruptReason = "";
                }
                else
                {
                    text = null;
                    _inFlight = false;
                    _inFlightText = "";
                }
            }

            if (text == null)
            {
                _wake.WaitOne(500);   // 空闲：等唤醒（500ms 兜底轮询，丢一次唤醒也不会卡住）
                continue;
            }

            try { SpeakOne(text); }
            catch (Exception e)
            {
                A11yLog.Warning($"{Prefix} 直连开口异常：{e.GetType().Name}: {e.Message}");
                Degrade("开口异常");
            }
            finally
            {
                lock (_lock) { _inFlight = false; _inFlightText = ""; }
                // 2026-10-08：这一条念完之后通道空了 → 通知"念完了"（事件式，替代反复问 IsSpeaking）
                bool idle;
                lock (_lock) idle = _queue.Count == 0;
                if (idle) NotifyIdle();
            }
        }
    }

    /// <summary>说一条（阻塞到哨子响/被掐断/通道报错）。**只在后台线程上调用。**</summary>
    static void SpeakOne(string text)
    {
        var r = NvdaDirect.SpeakWithEndMark(text, out int elapsed, out int err, out int attempts);
        bool interrupted;
        string why;
        lock (_lock) { interrupted = _interrupted; why = _interruptReason.Length != 0 ? _interruptReason : "按键播报"; }

        switch (r)
        {
            case NvdaDirect.SpeakResult.Marked:
                _noMarkStreak = 0;
                if (!_markEverWorked)
                {
                    _markEverWorked = true;
                    // 这一行是"哨子真的在工作"的实机证据，特意留 Info
                    A11yLog.Info($"{Prefix} ✅ 哨子通道打通：第一句被动播报由哨子确认念完（{elapsed}ms）: \"{Head(text)}\"");
                }
                else
                {
                    A11yLog.Debug($"{Prefix} 念完（哨子 {elapsed}ms）: \"{Head(text)}\"");
                }
                // 重发救回来的那一句也留一条 Info（每局最多一条）：这是"1223 不再弄死通道"的实机证据。
                // 平时念完只记 Debug（文件日志门槛 Info），所以默认看不见——这条要特意看得见。
                if (attempts > 1 && !_retrySavedLogged)
                {
                    _retrySavedLogged = true;
                    A11yLog.Info($"{Prefix} ✅ 重发救回一句：开口前被掐（1223），第 {attempts} 次开口念完（{elapsed}ms）: \"{Head(text)}\"");
                }
                break;

            case NvdaDirect.SpeakResult.NoMark:
                if (interrupted)
                {
                    A11yLog.Info($"{Prefix} ⚡被动播报被{why}掐断（哨子没响，期间有抢断）: \"{Head(text)}\"");
                    _noMarkStreak = 0;
                    break;
                }
                bool? still = NvdaDirect.StillSpeaking();
                _noMarkStreak++;
                A11yLog.Warning($"{Prefix} 哨子没响，期间也没有抢断"
                                + (still == null ? "" : still.Value ? "，且 NVDA 仍在朗读（「同步返回＝念完」这个前提不成立）" : "，NVDA 已不在朗读")
                                + $": \"{Head(text)}\"（连续 {_noMarkStreak} 次）");
                if (still == true || _noMarkStreak >= NoMarkStreakLimit) Degrade("哨子不回调");
                break;

            // 1223：这一句**在开口前**被 cancelSpeech 掐掉了，一个字都没念出来。NvdaDirect
            // 那边已经自己重发过 MaxAttempts 次；这里只做两件事：① 把这一句交给老路念（不补就是
            // 静默丢失——第一次实机就是这么丢掉「等级提升，灵光点 +1」的）；② **通道照旧用**，
            // 绝不因为"这一句黄了"停掉整条腿（2026-10-07 实机教训，见 NvdaDirect.ErrorCancelled）。
            case NvdaDirect.SpeakResult.Cancelled:
                _noMarkStreak = 0;
                A11yLog.Warning($"{Prefix} ⚡这一句在开口前被掐掉（返回码 {err}，重发 {attempts} 次都没成"
                                + (interrupted ? $"，期间有{why}抢断" : "")
                                + $"）→ 这一句改走 Tolk，哨子通道继续用: \"{Head(text)}\"");
                SpeakViaTolk(text);
                break;

            case NvdaDirect.SpeakResult.Failed:
                A11yLog.Warning($"{Prefix} 直连开口失败（返回码 {err}"
                                + (err == 1717 ? " = RPC_S_UNKNOWN_IF" : "") + $"）: \"{Head(text)}\"");
                Degrade($"返回码 {err}");
                break;
        }
    }

    /// <summary>连续几次"哨子没响、也没人抢断"就认定通道不灵。取 3 而不是 1：
    /// 玩家自己按 NVDA 的"停止朗读"、或别的程序调了 cancelSpeech，都会表现成一模一样的
    /// "没哨子且没我们的抢断账"——一次就降级太容易误伤；而多等两次的代价很小
    /// （同步返回＝这句已经不在念了，下一条开口并不会真的掐掉谁）。
    /// 注：开口前就被掐掉（1223）**不走这条**——那种一个字都没念出来，处理方式是重发 + 交给 Tolk，
    /// 见 <see cref="SpeakOne"/> 的 Cancelled 分支。</summary>
    const int NoMarkStreakLimit = 3;

    /// <summary>停用直连并把手头压着的那些用 Tolk 老路补念一遍。绝不静默丢播报。</summary>
    static void Degrade(string reason)
    {
        List<string> leftover;
        lock (_lock)
        {
            if (!_alive) return;
            leftover = new List<string>(_queue);
            _queue.Clear();
        }
        NvdaDirect.Disable(reason);   // 不动原生回调槽：可能正有一条同步调用在里面，注销回调有风险
        A11yLog.Warning($"{Prefix} ⚠ 哨子通道停用（{reason}）：被动播报退回 Tolk 老路，"
                        + "＝回到改动前的行为（不再有哨子保护，也不会更差）");
        if (leftover.Count > 0)
        {
            var text = string.Join("。", leftover);
            A11yLog.Info($"{Prefix} 退回老路补念压着的 {leftover.Count} 条: \"{Head(text)}\"");
            SpeakViaTolk(text);
        }
    }

    /// <summary>看门狗：哨子和"同步返回"都没来 → 认定卡住。
    /// 官方变更日志记过这个坑（#20220：speechCanceled 没被接住会让同步调用**永久阻塞**，2026.2 已修），
    /// 这条就是防"撞上它＝被动播报从此哑巴"。上限取"估时 + 10 秒"。</summary>
    static void WatchdogTick(object? _)
    {
        try
        {
            if (!_alive || !NvdaDirect.DirectOn) return;
            string text;
            int at;
            bool inFlight;
            lock (_lock) { inFlight = _inFlight; text = _inFlightText; at = _inFlightAt; }
            if (!inFlight) return;
            int cap = HangCapMs(text);
            if (Environment.TickCount - at < cap) return;
            A11yLog.Warning($"{Prefix} ⚠ 直连开口卡住（{cap / 1000} 秒既没返回也没哨子）——本次放弃");
            Degrade("同步开口卡住不返回");
        }
        catch { }
    }

    static int HangCapMs(string text) => A11yTolk.EstimateSpeechMs(text) + 10_000;

    /// <summary>通道念空了：把 <see cref="OnIdle"/> 挪到游戏线程上通知（订阅方要碰游戏对象）。
    /// 只通知一次"从忙到闲"的跳变；订阅方自己 try/catch，这里再兜一层。</summary>
    static void NotifyIdle()
    {
        try
        {
            var h = OnIdle;
            if (h == null) return;
            FThreading.RunOnGameThread(() => { try { h(); } catch { } });
        }
        catch { }
    }

    /// <summary>从后台线程用 Tolk 说话：挪回游戏线程再开口。
    /// 理由：Tolk 那条路（读屏驱动/COM）一直是游戏线程在用，别在后台线程上另开一路。</summary>
    static void SpeakViaTolk(string text)
    {
        try { FThreading.RunOnGameThread(() => A11yTolk.Speak(text, interrupt: true)); }
        catch { try { A11yTolk.Speak(text, interrupt: true); } catch { } }
    }

    static string Head(string? t, int n = 20)
        => string.IsNullOrEmpty(t) ? "" : (t!.Length > n ? t.Substring(0, n) + "…" : t);
}
