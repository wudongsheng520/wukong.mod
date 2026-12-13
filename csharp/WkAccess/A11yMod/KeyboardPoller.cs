using System.Runtime.InteropServices;
using UnrealEngine.InputCore;
using UnrealEngine.SlateCore;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘按键的统一入口：<b>订游戏自己的按键事件，按 <see cref="KeyTable"/> 那张表派发</b>。
///
/// <para><b>2026-10-11"搬家"后的样子</b>：本类只剩三件事——① 订/退订游戏事件；
/// ② 认按下沿（系统自动重复丢掉）；③ 拿"键 + 修饰键状态"问 <see cref="KeyTable.Match"/>，
/// 匹配上就把动作排队到游戏线程。<b>键位本身（ID、默认键、修饰键、动作、守卫）全在
/// <see cref="KeyTable"/> 里</b>，本类不再认识任何一个具体键；"按住型"的 <c>J</c>/<c>K</c>
/// 也从 <c>MouseHoldKeys</c> 自己订的那条链并到这一条（同一对事件、同一份按下沿，少一份重复订阅）。</para>
///
/// <para><b>为什么不是轮询</b>（2026-10-10 性能改造 §四.7·7.1）：原来本类自己起一个线程，
/// 10ms 一拍读 <c>GetAsyncKeyState</c>（二十几个键 + 3 个修饰键 = 每拍 24 次 Win32 调用、
/// 每秒 100 次线程唤醒）。现在走游戏自己搭好的那条链：原生 <c>UGSInputPreProc</c> → 托管零过滤转发
/// <c>UInputPreProcEvent</c> → <c>BGW_EventCollection.Evt_OnKeyDownEvent</c> /
/// <c>Evt_OnKeyUpEvent</c>（反编译实锤 <c>b1\UInputPreProcEvent.cs:161-173</c>：两个回调各自只有一句
/// <c>EventCollection.Evt_OnKeyXXXEvent(InKeyEvent)</c>）。取键用游戏自己的写法
/// <c>UGSE_EngineFuncLib.GetInputKey(FKeyEvent)</c>（先例 <c>b1\BGW_ExceptionUIMgr.cs:377-378</c>），
/// <b>拿到的就是游戏键 <c>FKey</c></b>。</para>
///
/// <para><b>收键口凭什么是"什么键都收"</b>：搬家之前这里收的是加载器的 Win32 键码枚举，再经一张
/// 22 条的 <c>ToFKey</c> 映射换成游戏键——<b>映射不到的一律不登记</b>（开机日志点名）。
/// 玩家随便改个键就会落进那份死名单外，表现为"改完按了没反应"。而事件里本来就是 <c>FKey</c>，
/// 所以现在直接把 <c>FKey</c> 当键收，那一层整个铲掉；"能不能绑"改由
/// <see cref="KeyTable.KeyNames"/> 这张可读的名字表回答（认不出时给玩家一句提示，不静默）。</para>
///
/// <para><b>修饰键怎么判</b>：事件只给主键 → 在<b>派发那一瞬间</b>读一次
/// <c>GetAsyncKeyState(VK_SHIFT/VK_CONTROL/VK_MENU)</c>（<see cref="KeyTable.Match"/> 的判据）。</para>
///
/// <para><b>按下沿与自动重复</b>：转发处<b>一句过滤都没有</b>（游戏自己在
/// <c>b1\UGSKeyEvent.cs:240</c> 用 <c>UGSE_UINavigationFuncLib.IsRepeatAction</c> 过滤，我们订的是
/// <c>UInputPreProcEvent</c> 那条零过滤的转发，抄不到那层）→ 系统长按自动重复会照样送进来。
/// 自己一张 <c>_down</c> 表认边沿，<b>判据是"值"不是"在不在表里"</b>：
/// 值 <c>true</c> = 这个键此刻还按着 = 自动重复，丢；值 <c>false</c> 或没有这条 = 新按下，派发。
/// 键松开由 <c>Evt_OnKeyUpEvent</c> 把值置回 <c>false</c>——这条链上 KeyUp 一定会来：游戏自己就把
/// 原生 <c>InputPreProc.OnKeyUpEvent</c> 绑到了 <c>UInputPreProcEvent.OnKeyUpEvent</c>
/// （反编译 <c>b1\FInputPreProcTracker.cs:22</c>，<c>:37</c> 解绑；另有
/// <c>UGSInputSettingsPreProcEvent.cs:89-102</c> 拿它做按键重绑）。</para>
///
/// <para><b>⚠ 2026-10-11 修的那个 bug（实机表现 = "只有按的第一下生效"）</b>：原来判据写的是
/// <c>_down.ContainsKey(key)</c>（"这个键来没来过"），而 <c>OnKeyUp</c> 只把值置 <c>false</c>、
/// <b>不把键删掉</b> → 任何一个键在<b>第一下之后</b>就永远被当成"自动重复"丢掉；只有
/// "距上一次按键事件超过 <see cref="StaleClearMs"/> 毫秒"那条陈旧判定碰巧整表清空时才又能响一下。
/// 改成看值以后"按下 → 松开 → 再按下"才真的成立。</para>
///
/// <para><b>丢一次 KeyUp 怎么办</b>（切窗口出去时可能发生：游戏收不到 up，而它自己在失焦时
/// flush 出来的是 Completed 而不是 KeyUp）→ 表里的值会停在"按着"。这里不另起看门狗，而是用一条
/// 廉价的"陈旧判定"：<b>距上一次按键事件超过 <see cref="StaleClearMs"/> 就把整张表清掉</b>。
/// 代价是"长按某键静默超过 2 秒后，那一次自动重复会被当成新按下"（人体不可能做到：系统重复
/// 间隔是几十毫秒）；换来的是"切窗口回来第一下不会被吞"。</para>
///
/// <para><b>前台闸</b>：游戏窗口不在前台时一律不响应（与加载器当年的 <c>IsProgramFocused()</c>
/// 同口径）。事件式下这道闸天然成立（窗口不在前台游戏收不到键），但照旧留着挡意外，
/// 且被挡时只留一行日志（每个"失焦段"一行，不刷屏）。</para>
///
/// <para><b>改键态</b>：玩家在「键位设置」里进了编辑态时，每一个按下<b>先送给
/// <see cref="KeyCapture"/></b>；它说"这一下归我"（返回真）就到此为止——<b>所有功能键静默</b>，
/// 不然玩家想绑 <c>O</c>，一按 <c>O</c> 扫描先响了。</para>
///
/// <para><b>日志</b>：每一下都留一行 Info —— <c>[键位] 按下: O（Shift=否 Ctrl=否 Alt=否）</c>；
/// "键有绑定但修饰键组合没匹配上"也留一行。诊断口径不变：没有 <c>[键位]</c> 行 = 这一下没到 mod；
/// 有行 + "忽略" = 到了但被守卫挡了；有行 + 动作 = 正常。
/// 另有两条<b>每次启动各只出一次</b>的取证行，专治"按下沿到底认没认对"：
/// <c>✅ 首次收到按键松开事件: …</c>（这条链上 KeyUp 确实会来）与
/// <c>系统自动重复已丢弃（首次: …）</c>（边沿判定真的在干活）。</para>
///
/// <para><b>热重载</b>：Mono 卸不掉旧程序集，旧实例的委托可能还挂在游戏事件字段上
/// （<c>BGW_EventCollection.OnShutdown</c> 只在 CoreCLR 下清字段）→ 回调第一句先看
/// "进程级槽位里还是不是我"：不是就<b>立刻退订自己</b>并返回，防"按一下响两下"。</para>
/// </summary>
internal static class KeyboardPoller
{
    /// <summary>任一键松开（游戏自己的 <c>Evt_OnKeyUpEvent</c>，什么键都广播）。
    /// 用途：亮度滑条数值播报——按住期间一声不响，松手那一下才报最终值。</summary>
    public static event Action<FKey>? OnAnyKeyUp;

    const int VK_SHIFT = 0x10;
    const int VK_CONTROL = 0x11;
    const int VK_MENU = 0x12;   // Alt

    /// <summary>多久没有按键事件就清一次"按键账"（毫秒）：切窗口出去再回来时，
    /// 收不到的 KeyUp 会留成脏账，用它兜掉（见类注释）。</summary>
    const int StaleClearMs = 2000;

    static readonly object _lock = new();
    static readonly Dictionary<FKey, bool> _down = new();   // 键 → 此刻是否按着（true=按着，认边沿用）
    static readonly HashSet<FKey> _upSeen = new();          // "首次收到松开"取证行，每键一次
    static bool _repeatLogged;                               // "自动重复已丢弃"取证行，一次

    static volatile bool _running;
    static bool _warnedUnfocused;
    static long _lastEventAt;

    // ── 游戏事件订阅（2026-10-10 起本类的唯一输入来源）──
    static BGW_EventCollection? _events;
    static bool _subscribed;
    static b1.EventDelDefine.Del_Void_FKeyEvent? _onKeyDown;
    static b1.EventDelDefine.Del_Void_FKeyEvent? _onKeyUp;

    /// <summary>进程级槽位：放着"当前活着的那个实例的令牌"（热重载防双响，见类注释）。</summary>
    const string SlotInstance = "WkAccess.KeyboardPoller.Instance";
    static readonly object _token = new();

    static bool IsSlotOwner()
    {
        try { return ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token); }
        catch { return true; }   // 取不到槽位（异常）时按"还是我"处理，绝不误杀
    }

    public static void Start()
    {
        if (_running) return;
        lock (_lock) { _down.Clear(); }
        _upSeen.Clear();
        _repeatLogged = false;
        _warnedUnfocused = false;
        _running = true;
        try { AppDomain.CurrentDomain.SetData(SlotInstance, _token); } catch { }

        // 开机留一行：表里有多少条、几个物理键（实机若某个键没反应，先看这里有没有它）。
        // "映射不到的键被静默丢弃"那行警告随收键口改收 FKey 一并删除（2026-10-11）。
        var seenKeys = new HashSet<FKey>();
        foreach (var e in KeyTable.Entries) seenKeys.Add(e.Key);
        A11yLog.Info($"[键位] ✅ 键盘事件订阅启动：{seenKeys.Count} 个键 / {KeyTable.Entries.Count} 条键位，"
                     + "Evt_OnKeyDownEvent/Evt_OnKeyUpEvent 驱动（自己认按下沿、系统自动重复直接丢；"
                     + "键位表在 KeyTable、收键口收游戏键 FKey，不再有\"映射不到就丢\"那份死名单）");
        A11yLog.Info("[键位] 事件绑定: " + string.Join(" ", KeyTable.Entries.Select(e => Title(e))));

        // 立刻订一次（世界还没起来就等 SceneMonitor 的 2 秒对账重试）
        try { FThreading.RunOnGameThread(() => TryInit(WkUtils.GetWorld())); } catch { }
    }

    /// <summary>日志里怎么称呼一条键位（"O" / "Shift+O" / "F3"）——沿用历史口径。</summary>
    static string Title(KeyTable.Entry e)
    {
        var s = "";
        if (e.Shift == KeyTable.Req.Yes) s += "Shift+";
        if (e.Ctrl == KeyTable.Req.Yes) s += "Ctrl+";
        if (e.Alt == KeyTable.Req.Yes) s += "Alt+";
        return s + KeyTable.KeyName(e.Key);
    }

    public static void Stop()
    {
        _running = false;
        Unbind();
        try
        {
            if (ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token))
                AppDomain.CurrentDomain.SetData(SlotInstance, null);
        }
        catch { }
    }

    /// <summary>按键事件订上了没有（2026-10-12 性能改造 §0.3：供 2 秒心跳做闸）。</summary>
    public static bool Subscribed => _subscribed;

    /// <summary>订阅按键事件（SceneMonitor 每 2 秒对账调用；world = <c>WkUtils.GetWorld()</c>）。
    /// 拿到的事件集换了对象（换图 / 新 GameInstance）就退掉重订——与 <c>CgSpeaker.TryInit</c> 同款。</summary>
    public static void TryInit(UObject? world)
    {
        if (!_running || world == null) return;
        try
        {
            var col = BGW_EventCollection.Get(world);
            if (col == null) return;
            if (_subscribed)
            {
                if (ReferenceEquals(col, _events)) return;
                Unbind();
            }
            _onKeyDown ??= OnKeyDown;
            _onKeyUp ??= OnKeyUp;
            col.Evt_OnKeyDownEvent += _onKeyDown;
            col.Evt_OnKeyUpEvent += _onKeyUp;
            _events = col;
            _subscribed = true;
            A11yLog.Info("[键位] ✅ 按键事件订阅完成（KeyDown/KeyUp 都在；失焦丢 KeyUp 由陈旧判定兜）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[键位] 按键事件订阅失败（下轮重试）: {ex.Message}");
        }
    }

    static void Unbind()
    {
        try
        {
            if (_events != null)
            {
                if (_onKeyDown != null) _events.Evt_OnKeyDownEvent -= _onKeyDown;
                if (_onKeyUp != null) _events.Evt_OnKeyUpEvent -= _onKeyUp;
            }
        }
        catch { }
        _events = null;
        _subscribed = false;
    }

    /// <summary>按下（每个键只认一次：自动重复由 <see cref="_down"/> 表丢掉）。</summary>
    static void OnKeyDown(FKeyEvent e)
    {
        try
        {
            if (!_running) return;
            if (!IsSlotOwner())
            {
                // 热重载：槽位已经是新实例的 → 旧实例立刻摘掉自己，防"按一下响两下"
                Unbind();
                return;
            }

            var key = UGSE_EngineFuncLib.GetInputKey(e);
            long now = Environment.TickCount;
            if (now - _lastEventAt > StaleClearMs) _down.Clear();   // 陈旧账（切窗口丢 KeyUp）一次性清掉
            _lastEventAt = now;

            // 改键态：每一个按下先归它（返回真 = 这一下归改键管，别的键位一律静默）
            if (KeyCapture.TryKeyDown(key)) return;

            // 边沿判定看的是**值**（此刻是否真按着），不是"这个键在不在表里"。
            // 2026-10-11 修：原来写 ContainsKey + OnKeyUp 只置 false 不删键 → 每个键在"第一下"
            // 之后就永远被当成自动重复吞掉，实机表现就是"只有按的第一下生效"。
            if (_down.TryGetValue(key, out var held) && held)
            {
                if (!_repeatLogged)
                {
                    _repeatLogged = true;
                    A11yLog.Info($"[键位] 系统自动重复已丢弃（首次: {key}）—— 按住不放只算一下");
                }
                return;
            }
            _down[key] = true;

            if (!GameWindow.IsForeground())
            {
                if (!_warnedUnfocused)
                {
                    _warnedUnfocused = true;
                    A11yLog.Info("[键位] 游戏窗口不在前台，键盘键位一律不响应");
                }
                return;
            }

            bool shift = KeyDown(VK_SHIFT), ctrl = KeyDown(VK_CONTROL), alt = KeyDown(VK_MENU);

            // 固定键「回车 = 门内确认」先问一句（2026-12-13 从 kb.world.lock 里拆出来）：
            // 返回真 = 这一下已经被某一扇门吃掉；返回假 = 门都没开，往下交给表里的「锁定目标」。
            if (KeyBindings.TryFixedMenuEnter(key, shift, ctrl, alt))
            {
                A11yLog.Info($"[键位] 按下: 菜单确认（{Mods(shift, ctrl, alt)}）");
                return;
            }

            var hit = KeyTable.Match(key, shift, ctrl, alt);
            if (hit == null)
            {
                // 没绑过的键在这里静默（旧口径一致）；绑过但修饰键组合没配上的，留一行痕
                if (KeyTable.IsBound(key))
                    A11yLog.Info($"[键位] {key} 按下但修饰键组合没有绑定（{Mods(shift, ctrl, alt)}），"
                                 + "按设计什么都不做");
                return;
            }

            A11yLog.Info($"[键位] 按下: {Title(hit)}（{Mods(shift, ctrl, alt)}）");
            Run(hit.Fn, Title(hit));
        }
        catch (Exception ex) { A11yLog.Warning($"[键位] 按下处理异常: {ex.Message}"); }
    }

    /// <summary>松开：把键从"按着"表里摘掉（值置回 <c>false</c>——下一次按下才算新一下），
    /// 并让"按住型"（<c>J</c>/<c>K</c>）补一个松开动作。
    /// 只对<b>绑过的键</b>记账：没绑的键根本不进表，省掉"全键盘每个键都写一次字典"。</summary>
    static void OnKeyUp(FKeyEvent e)
    {
        try
        {
            if (!_running) return;
            if (!IsSlotOwner())
            {
                Unbind();   // 热重载：与 OnKeyDown 同款，旧实例立刻摘掉自己
                return;
            }
            var key = UGSE_EngineFuncLib.GetInputKey(e);
            // 账本先复位（改键态里按下的那些键也要复位，不然改键结束后"第一下"会被当成自动重复吞掉）
            if (_down.ContainsKey(key)) _down[key] = false;
            // 广播"某个键松开了"（亮度滑条的数值播报用它：按住期间一声不响，松手才报最终值）
            try { OnAnyKeyUp?.Invoke(key); } catch { }
            if (KeyCapture.IsActive) { KeyCapture.ClearPress(); return; }   // 改键态：松开只复位提示
            if (!_upSeen.Add(key)) return;   // 没绑过/没记过账的键：静默（与按下那条同口径）
            A11yLog.Info($"[键位] ✅ 首次收到按键松开事件: {key}（自动重复判定靠它复位）");

            var hold = KeyTable.MatchUp(key);
            if (hold?.FnUp != null) Run(hold.FnUp, Title(hold) + "（松开）");
        }
        catch { }
    }

    /// <summary>把动作排队到游戏线程执行。跑完顺带让 <c>J</c>/<c>K</c> 那支复检一次闸门——
    /// 这一下要是把 mod 自己的门开出来了（<c>F3</c> 设置菜单 / <c>F2</c> 剧情菜单），
    /// 正按着的左键必须立刻补松开（§四.7·7.2 的"闸关那一刻"）。</summary>
    static void Run(Action fn, string what)
    {
        try
        {
            Utils.TryRunOnGameThread(() =>
            {
                try { fn(); }
                finally { MouseHoldKeys.RecheckGates(); }
            });
        }
        catch (Exception ex) { A11yLog.Error($"[键位] {what} 排队到游戏线程失败: {ex.Message}"); }
    }

    static string Mods(bool shift, bool ctrl, bool alt)
        => $"Shift={(shift ? "是" : "否")} Ctrl={(ctrl ? "是" : "否")} Alt={(alt ? "是" : "否")}";

    static bool KeyDown(int vk)
    {
        try { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
        catch { return false; }
    }

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);
}
