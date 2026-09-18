using WkAccess.A11y;
using b1.EventDelDefine;

namespace WkAccess.BM.UI;

/// <summary>
/// 剧情 CG 状态 + 播报（2026-09-18 重做：全面取代原来的"暂停脉冲"判定）。
///
/// 老办法（2026-08-10 ~ 2026-09-18）：CG 进入瞬间游戏会发一个 SetGamePause(UIAndBattleInput)
/// 瞬时暂停脉冲（3-5ms 立即恢复），靠它判"进 CG 了"。两个硬伤：
/// ① **只有开始没有结束**——CG 里导航线程照跑、声呐照响（2026-09-18 实机日志 07:10 那次 CG
///    里连叮两声，用户反馈严重影响听 CG）；② 脉冲本身很糙，别处也可能出现。
///
/// 新办法：订阅游戏电影系统自己的事件（BGS_EventCollectionCS.Get(world)，与 BGW_EventCollection 同族）：
///   Evt_PlayMovieInstance(int SequenceId, MovieInstance Instance)     → 有 CG 开始
///   Evt_MovieInstanceFinish(int MovieInstanceIndex, int SequenceId)   → 有 CG 结束
///   Evt_TerminateAllMovies()                                          → 全部终止（切场景等）→ 清零
/// 用"按 CG 编号记账"而不是布尔：一段 CG 可能叠多个 MovieInstance（正片/预卷/循环），
/// 只认第一段进、最后一段出，播报与导航闸门都不抖；收到"没有对应开始的结束"也不改状态。
///
/// 对导航（用户 2026-09-18 定稿）：IsInCg 为真时 RouteFollower 跟随循环整轮静默（线程保活）
/// 且声呐挂起；CG 结束恢复，并对目标重新问一次路刷新路线（静默，不播报）——
/// 若 CG 里玩家已被送到目的地，恢复后第一轮按正常"到达"收尾。
/// 战斗静默（CombatGate）照旧，两者互不影响。
///
/// 播报：进 CG 念"进入剧情CG"（保持原样，只在最外层进时念一次）；结束不播报；不提示能否跳过。
/// 兜底：切场景复位 + 超时强制复位（防事件漏发把导航永久静默）。
/// </summary>
public static class CgSpeaker
{
    /// <summary>CG 进行中（volatile：导航跟随线程只读）。</summary>
    public static volatile bool IsInCg;

    /// <summary>单段 CG 超时（毫秒）：超过就强制复位，只写日志不播报（5 分钟，长过任何过场）。</summary>
    const int MaxCgMs = 300000;

    /// <summary>超时检查节流（毫秒）。</summary>
    const int PollIntervalMs = 15000;

    static readonly object Sync = new();
    /// <summary>正在放的 CG：seqId → 叠层数（一段 CG 可能叠多个 MovieInstance：正片/预卷/循环）。
    /// 按 id 记账而不是单纯计数：2026-09-18 实机日志出现过"只有结束、没有开始"的 CG（seq=50105101/50309001，
    /// 游戏自己某些路径不发开始事件），单纯计数器会被这种"野结束"提前归零、把还在放的 CG 判成结束了。</summary>
    static readonly Dictionary<int, int> _active = new();
    static long _lastBeginTick;
    static long _lastPollMs;
    static bool _warnedLong;   // 单段 CG 的"已持续 60 秒"提示只写一次（诊断用）
    static bool _nullLogged;   // "事件集暂不可用"只提示一次（诊断用）
    static bool _subscribed;
    static BGS_GSEventCollection? _events;
    static Del_Void_PlayMovieInstance? _onBegin;
    static Del_Void_IntInt? _onFinish;
    static b1.EventDelDefine.Del_Void? _onTerminateAll;   // 全限定：Del_Void 在 B1UI.GSUI 里也有同名类型

    /// <summary>订阅游戏电影事件（SceneMonitor 每轮尝试，成功即止；world = WkUtils.GetWorld()）。
    /// BGS 系列事件集与 BUS/BPS 同族：一串全局事件挂在世界的 ActorComponent 上，取法一致。</summary>
    public static void TryInit(UObject world)
    {
        if (_subscribed) return;
        try
        {
            var col = BGS_EventCollectionCS.Get(world);
            if (col == null)
            {
                if (!_nullLogged)   // 只提示一次，方便从日志判断"订阅到底成没成"
                {
                    _nullLogged = true;
                    A11yLog.Info("[Cg] 电影事件集暂不可用（BGS_EventCollectionCS.Get 返回空），下轮继续重试");
                }
                return;
            }
            _onBegin = OnMovieBegin;
            _onFinish = OnMovieFinish;
            _onTerminateAll = OnTerminateAllMovies;
            col.Evt_PlayMovieInstance += _onBegin;
            col.Evt_MovieInstanceFinish += _onFinish;
            col.Evt_TerminateAllMovies += _onTerminateAll;
            _events = col;
            _subscribed = true;
            A11yLog.Info("[Cg] ✅ 电影事件订阅完成（CG 开始/结束/全部终止，已取代暂停脉冲判定）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Cg] 电影事件订阅失败: {ex.Message}");
        }
    }

    /// <summary>退订并复位（mod 卸载/热重载）。</summary>
    public static void Stop()
    {
        try
        {
            if (_events != null)
            {
                if (_onBegin != null) _events.Evt_PlayMovieInstance -= _onBegin;
                if (_onFinish != null) _events.Evt_MovieInstanceFinish -= _onFinish;
                if (_onTerminateAll != null) _events.Evt_TerminateAllMovies -= _onTerminateAll;
            }
        }
        catch { }
        _events = null;
        _onBegin = null;
        _onFinish = null;
        _onTerminateAll = null;
        _subscribed = false;
        Reset("mod 卸载");
    }

    /// <summary>CG 开始：最外层进时播报"进入剧情CG"（用户要求保持原样）。</summary>
    static void OnMovieBegin(int sequenceId, MovieInstance instance)
    {
        bool first;
        int activeCount;
        lock (Sync)
        {
            _active.TryGetValue(sequenceId, out int n);
            _active[sequenceId] = n + 1;
            activeCount = _active.Count;
            _lastBeginTick = (long)Environment.TickCount;
            _warnedLong = false;
            first = activeCount == 1;   // 之前没有别的 CG 在放 → 这是第一段（播报时机）
            IsInCg = true;
        }
        if (!first)
        {
            A11yLog.Info($"[Cg] 又一段 CG 开始（seq={sequenceId}，当前 {activeCount} 段在放）");
            return;
        }
        A11yLog.Info($"[Cg] 进入剧情CG（seq={sequenceId}）");
        try { A11yTolk.Speak("进入剧情CG", interrupt: true); }
        catch (Exception ex) { A11yLog.Warning($"[Cg] 播报异常: {ex.Message}"); }
    }

    /// <summary>CG 结束：不播报（用户要求），只在最后一段退出时解除导航静默。
    /// 没收到过开始事件的"野结束"不改状态，只记一行日志。</summary>
    static void OnMovieFinish(int instanceIndex, int sequenceId)
    {
        bool known, last;
        int activeCount;
        lock (Sync)
        {
            known = _active.TryGetValue(sequenceId, out int n);
            if (known)
            {
                if (n <= 1) _active.Remove(sequenceId);
                else _active[sequenceId] = n - 1;
            }
            activeCount = _active.Count;
            last = known && activeCount == 0;
            if (activeCount == 0) { IsInCg = false; _warnedLong = false; }
        }
        if (last) A11yLog.Info($"[Cg] 剧情CG结束（seq={sequenceId}）");
        else if (!known) A11yLog.Info($"[Cg] 收到没有对应开始的 CG 结束（seq={sequenceId}），不影响 CG 状态（当前在放 {activeCount} 段）");
        else A11yLog.Info($"[Cg] 一段 CG 结束（seq={sequenceId}），还剩 {activeCount} 段");
    }

    /// <summary>游戏一次性终止全部电影（切场景/异常收尾）：直接清零，不留残影。</summary>
    static void OnTerminateAllMovies()
    {
        int was;
        lock (Sync) { was = _active.Count; _active.Clear(); IsInCg = false; _lastBeginTick = 0; _warnedLong = false; }
        if (was > 0) A11yLog.Info($"[Cg] 电影全部终止（原有 {was} 段 CG），CG 状态清零");
    }

    /// <summary>复位（切场景 / mod 卸载 / 超时兜底）：直接清零，不播报。</summary>
    public static void Reset(string reason)
    {
        int was;
        lock (Sync) { was = _active.Count; _active.Clear(); IsInCg = false; _lastBeginTick = 0; _warnedLong = false; }
        if (was > 0) A11yLog.Info($"[Cg] CG 状态复位（{reason}，原有 {was} 段）");
    }

    /// <summary>超时兜底（SceneMonitor.OnTick 每轮调用，内部节流）：万一结束事件没来，
    /// 别把导航永久静默在 CG 状态里（只写日志、不播报）。</summary>
    public static void Poll()
    {
        long now = (long)Environment.TickCount;
        if (now - _lastPollMs < PollIntervalMs) return;
        _lastPollMs = now;
        if (!IsInCg) return;
        long begin;
        bool warned;
        lock (Sync) { begin = _lastBeginTick; warned = _warnedLong; }
        if (begin == 0) return;
        long held = now - begin;
        if (held >= 60000 && !warned)
        {
            lock (Sync) _warnedLong = true;
            // 长过场是正常的（章节收尾 CG 能到两三分钟）；这行只是给排查留证据
            A11yLog.Info("[Cg] CG 状态已持续 60 秒（若是长过场属正常；若画面早没在放 CG，请把这行日志反馈）");
        }
        if (held >= MaxCgMs) Reset($"超时 {MaxCgMs / 1000} 秒没收到结束事件");
    }
}
