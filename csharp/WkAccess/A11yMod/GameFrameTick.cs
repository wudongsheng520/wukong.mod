using System.Threading;
using WkAccess.A11y;

namespace WkAccess.A11yMod;

/// <summary>
/// 游戏"每帧泵"上的记账台（2026-10-12 性能改造 §第 4 批）。
///
/// <para><b>替掉什么</b>：mod 原来有四支自己的线程在按固定节拍醒来
/// （手柄/声呐 33ms、方向键转镜头 30ms、导航跟人 200ms、扫描"叮"方位跟随 50ms×18）。
/// 它们每一拍都要 <c>FThreading.RunOnGameThread</c> 往游戏线程上投一趟，或者直接读游戏对象。
/// 现在统一挂到游戏自己的每帧回调上（<see cref="Patches.GameFrameTickPatch"/> 挂
/// <c>b1.BGW_EnhancedInputMgrV2.OnTickWithGroup</c>，它由
/// <c>BGWGameInstanceCS.TickAllGameInstComp(DeltaSeconds, 1024)</c> 每帧泵一次），
/// <b>本来就在游戏线程上</b>——投递、往返、线程全部省掉。</para>
///
/// <para><b>节拍不变</b>：每个登记项带自己的间隔（<see cref="Register"/> 的 <c>intervalMs</c>），
/// 到点才跑一次。33ms 那一路照旧是 33ms（声呐响铃节拍、组合静默闸门判定的口径一个字没改），
/// 只是原来落在"<c>Thread.Sleep(33)</c> 醒来那一拍"、现在落在"够 33 毫秒之后的第一帧"。</para>
///
/// <para><b>两条驱动路径，同一张表</b>：钩子挂上了 → 钩子驱动（零线程）；
/// 钩子没挂上、或者挂上了但 10 秒都没响过（将来游戏改了 tick 掩码那种情况）→
/// 起一支 33ms 的兜底泵线程驱动同一张表。<b>不会两边同时跑</b>：
/// 兜底泵只在钩子确认不响之后才起；即使将来两边都跑，登记项自带"到点才跑"的判据，
/// 最坏也只是同一拍被多看两次，不会把节拍翻倍。</para>
///
/// <para><b>热重载</b>：静态字段跨重载保留 → <c>Init</c> 第一件事就是 <see cref="Reset"/>
/// （清表、作废旧实例的表）。另外用一枚 AppDomain 里的令牌认"谁是当前实例"：
/// 旧程序集的 <c>OnFrame</c> 一旦发现令牌不是自己的，立刻闭嘴退场
/// （否则热重载后两个程序集的后置都会把各自那张表泵起来，转镜头会转两倍快）。</para>
/// </summary>
public static class GameFrameTick
{
    /// <summary>一个登记项（一个"每 N 毫秒干一次"的活）。</summary>
    public sealed class Entry
    {
        public string Name = "";
        public int IntervalMs;
        public Action Callback = null!;
        public long NextDueMs;
        /// <summary>第一次真跑过之后留一行日志（实机对账"到底有没有在跑"）。
        /// 短窗口（扫描叮声那类，每次按键都新开一张）留 Quiet=true 不留，免得刷屏。</summary>
        public bool FiredLogged;
        /// <summary>Quiet=true：不留"已接管"那行日志（见 <see cref="FiredLogged"/>）。</summary>
        public bool Quiet;
    }

    const string SlotOwner = "WkAccess.GameFrameTick.Owner";
    /// <summary>兜底泵的节拍：与旧的 <c>Thread.Sleep(33)</c> 同款（只在钩子不可用时才存在）。</summary>
    const int FallbackPumpMs = 33;
    /// <summary>钩子挂上了也要看它到底响不响：这么久一次都没响 → 起兜底泵。</summary>
    const int HookSilenceWatchdogMs = 10000;

    static readonly object _lock = new();
    static readonly List<Entry> _entries = new();
    static readonly object _token = new();
    /// <summary>钩子回调真跑过的次数（0 = 没响过，看门狗据此决定要不要起兜底泵）。</summary>
    static volatile int _hookFires;
    static bool _driverStarted;
    static bool _pumpStarted;
    static volatile bool _pumpRunning;
    static Thread? _pumpThread;

    /// <summary>每帧钩子挂上了没有（<see cref="Patches.GameFrameTickPatch"/> 置位）。</summary>
    public static bool HookMounted { get; internal set; }

    /// <summary>登记一个"每 <paramref name="intervalMs"/> 毫秒干一次"的活。返回值可在
    /// <see cref="Unregister"/> 里还回来（一次性窗口用）。</summary>
    public static Entry Register(string name, int intervalMs, Action callback)
    {
        var e = new Entry
        {
            Name = name,
            IntervalMs = Math.Max(1, intervalMs),
            Callback = callback,
            NextDueMs = Environment.TickCount,   // 第一次立刻跑（与旧线程"起来就干"一致）
        };
        lock (_lock) _entries.Add(e);
        return e;
    }

    /// <summary>摘掉一个登记项（按引用，重复摘无副作用）。</summary>
    public static void Unregister(Entry? e)
    {
        if (e == null) return;
        lock (_lock) _entries.Remove(e);
    }

    /// <summary>登记一个"只活 <paramref name="totalMs"/> 毫秒的窗口"（扫描叮声那类
    /// 900 毫秒内每 50ms 跟一次方位的活）：到点自己摘表，调用方不用管登记项。
    /// 想自己提前收工的（"订上了就收工"那种）用 <see cref="Register"/> 自己记登记项。</summary>
    public static void RegisterWindow(string name, int intervalMs, int totalMs, Action callback)
    {
        Entry? e = null;
        long untilMs = Environment.TickCount + totalMs;
        e = new Entry
        {
            Name = name,
            IntervalMs = Math.Max(1, intervalMs),
            NextDueMs = Environment.TickCount,   // 与旧 Task 循环"起来就先算一次"一致
            Quiet = true,                        // 短窗口不留"已接管"日志（每次按键都新开一张）
            Callback = () =>
            {
                if (Environment.TickCount - untilMs >= 0) { Unregister(e); return; }
                callback();
            },
        };
        lock (_lock) _entries.Add(e);
    }

    /// <summary>热重载/卸载复位：清表、作废旧实例令牌、停兜底泵。</summary>
    public static void Reset()
    {
        lock (_lock) _entries.Clear();
        _hookFires = 0;
        _driverStarted = false;
        StopPump();
        try { AppDomain.CurrentDomain.SetData(SlotOwner, _token); } catch { }
    }

    /// <summary>是不是本实例的表（热重载后旧程序集的那张表必须闭嘴）。</summary>
    static bool IsOwner()
    {
        try { return ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotOwner), _token); }
        catch { return true; }
    }

    /// <summary>游戏每帧回调（游戏线程）。钩子后置直接调它——不走投递、不加锁表遍历。</summary>
    public static void OnFrame()
    {
        if (!IsOwner()) return;   // 热重载：旧程序集的表退场
        if (_hookFires == 0)
            A11yLog.Info("[每帧钩子] ✅ 游戏每帧泵已生效（这是第 1 帧；下面各项第一次跑到时还会各留一行）");
        _hookFires++;
        TickDue();
    }

    /// <summary>到点的登记项各跑一次（游戏线程）。异常按项吞掉，一项出错不影响别项、
    /// 也绝不允许把异常抛回游戏的 tick 里。</summary>
    static void TickDue()
    {
        if (!IsOwner()) return;   // 热重载：旧程序集的表（含它的兜底泵）退场
        int n;
        lock (_lock) n = _entries.Count;
        if (n == 0) return;

        long now = Environment.TickCount;
        for (int i = 0; i < n; i++)
        {
            Entry? e;
            lock (_lock)
            {
                if (i >= _entries.Count) break;
                e = _entries[i];
            }
            if (e == null) continue;
            // 有符号减法：TickCount 约 24.8 天回绕也不影响"到没到点"
            if (now - e.NextDueMs < 0) continue;
            e.NextDueMs = now + e.IntervalMs;
            try
            {
                e.Callback();
                if (!e.FiredLogged && !e.Quiet)
                {
                    e.FiredLogged = true;
                    A11yLog.Info($"[每帧钩子] ✅ 已接管「{e.Name}」（节拍 {e.IntervalMs}ms，"
                                 + "跑在游戏线程上，不再有跨线程投递）");
                }
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[每帧钩子] 「{e.Name}」异常: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    /// <summary>决定谁来驱动这张表（<c>ModMain.Init</c> 把补丁都挂完之后调一次）：
    /// 钩子在 → 什么都不用起；钩子不在 → 起一支兜底泵线程（退化成一支持久线程，
    /// 但功能一个不少）；钩子在但 10 秒没响 → 看门狗补起兜底泵。</summary>
    public static void StartDriver()
    {
        if (_driverStarted) return;
        _driverStarted = true;

        if (HookMounted)
        {
            A11yLog.Info("[每帧钩子] ✅ 游戏每帧泵已接管（手柄/声呐/镜头/导航/方位跟随全部改由它驱动，"
                         + "原来那几支按节拍醒来的线程已撤）");
            StartSilenceWatchdog();
        }
        else
        {
            StartPump("每帧钩子没挂上（游戏类/方法没找到）");
        }
    }

    /// <summary>钩子挂上了也可能不响（游戏改了 tick 掩码）：10 秒静默就补起兜底泵。</summary>
    static void StartSilenceWatchdog()
    {
        try
        {
            var t = new Thread(() =>
            {
                for (int i = 0; i < HookSilenceWatchdogMs / 250; i++)
                {
                    Thread.Sleep(250);
                    if (_hookFires > 0) return;   // 响了，看门狗收工
                }
                if (_hookFires == 0 && _driverStarted)
                    StartPump("每帧钩子挂上了但 10 秒一次都没响（游戏没泵它）");
            })
            { IsBackground = true, Name = "GameFrameTickWatchdog" };
            t.Start();
        }
        catch { }
    }

    /// <summary>起兜底泵（幂等）：33ms 一拍，跑同一张表。只在钩子确认不可用时存在。</summary>
    static void StartPump(string why)
    {
        if (_pumpStarted) return;
        _pumpStarted = true;
        _pumpRunning = true;
        A11yLog.Warning($"[每帧钩子] ⚠ 退化为兜底泵线程（{why}）：功能照旧，节拍 33ms，"
                        + "日志里会看到「已接管」那几行——请把这几行发我");
        _pumpThread = new Thread(() =>
        {
            while (_pumpRunning)
            {
                if (!IsOwner()) return;   // 热重载：新实例已接管，这支旧泵自己收工
                try { TickDue(); } catch { }
                Thread.Sleep(FallbackPumpMs);
            }
        })
        { IsBackground = true, Name = "GameFrameTickPump" };
        _pumpThread.Start();
    }

    /// <summary>停兜底泵（Mod 卸载/热重载）。</summary>
    public static void StopPump()
    {
        _pumpRunning = false;
        _pumpStarted = false;
        _pumpThread = null;
    }
}
