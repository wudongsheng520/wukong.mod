using System.Runtime.InteropServices;
using CSharpModBase.Input;
using UnrealEngine.InputCore;
using UnrealEngine.SlateCore;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.A11yMod;

/// <summary>一条键位对某个修饰键的要求（<see cref="KeyboardPoller.Bind"/> 用）。</summary>
internal enum KeyMod
{
    /// <summary>不关心：按着也认、没按也认。裸键的默认值——这是本次修复的核心。</summary>
    Any = -1,
    /// <summary>必须没按着。</summary>
    No = 0,
    /// <summary>必须按着。</summary>
    Yes = 1,
}

/// <summary>
/// 键盘"按一下"类键位的统一入口（2026-10-06 深夜新建；<b>2026-10-10 性能改造 §四.7·7.1：
/// 10ms 轮询线程整支删掉，改成订游戏自己的按键事件</b>）。
///
/// <para><b>为什么不是轮询</b>：原来本类自己起一个线程，10ms 一拍读
/// <c>GetAsyncKeyState</c>（二十几个键 + 3 个修饰键 = 每拍 24 次 Win32 调用、每秒 100 次线程唤醒）。
/// 现在走游戏自己搭好的那条链：原生 <c>UGSInputPreProc</c> → 托管零过滤转发
/// <c>UInputPreProcEvent</c> → <c>BGW_EventCollection.Evt_OnKeyDownEvent</c> /
/// <c>Evt_OnKeyUpEvent</c>（反编译实锤 <c>b1\UInputPreProcEvent.cs:161-173</c>：两个回调各自只有一句
/// <c>EventCollection.Evt_OnKeyXXXEvent(InKeyEvent)</c>）。取键用游戏自己的写法
/// <c>UGSE_EngineFuncLib.GetInputKey(FKeyEvent)</c>（先例 <c>b1\BGW_ExceptionUIMgr.cs:377-378</c>）。</para>
///
/// <para><b>修饰键怎么判</b>：事件只给主键 → 在<b>派发那一瞬间</b>读一次
/// <c>GetAsyncKeyState(VK_SHIFT/VK_CONTROL/VK_MENU)</c>。裸键默认 <see cref="KeyMod.Any"/>——
/// 根本不看修饰键，按住 Shift 疾跑时按 G/H/Tab/F3/回车…照样认；只有"同一个键上有好几个动作"
/// 的地方才写死要求（回车那三条、O/U/I 的正反向、反斜杠那三个）。</para>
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
    const int VK_SHIFT = 0x10;
    const int VK_CONTROL = 0x11;
    const int VK_MENU = 0x12;   // Alt

    /// <summary>多久没有按键事件就清一次"按键账"（毫秒）：切窗口出去再回来时，
    /// 收不到的 KeyUp 会留成脏账，用它兜掉（见类注释）。</summary>
    const int StaleClearMs = 2000;

    /// <summary>一个动作（同一按键上可以挂几条，靠修饰键区分）。
    /// 2026-10-11 清理：原来这里还有一个 <c>FKey Key</c> 字段（旧轮询时代留下的、老名字叫 Vk），
    /// 键本身就是 <see cref="_byKey"/> 的字典键，那个副本从来没人读，已删。</summary>
    sealed class Binding
    {
        public string Name = "";
        public Action Fn = delegate { };
        public KeyMod Shift = KeyMod.Any;
        public KeyMod Ctrl = KeyMod.Any;
        public KeyMod Alt = KeyMod.Any;
    }

    static readonly object _lock = new();
    static readonly List<Binding> _all = new();                       // 只为开机那行汇总日志
    static readonly Dictionary<FKey, List<Binding>> _byKey = new();    // 键 → 该键上的所有绑定
    static readonly Dictionary<FKey, bool> _down = new();              // 键 → 此刻是否按着（true=按着，认边沿用）
    static readonly List<string> _unmapped = new();                    // 映射不到游戏键的（开机点名）
    static readonly HashSet<FKey> _upSeen = new();                     // "首次收到松开"取证行，每键一次
    static bool _repeatLogged;                                          // "自动重复已丢弃"取证行，一次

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

    /// <summary>Win32 键码 → 游戏键（<c>EKeys</c>）。<b>宁缺勿错</b>：映射不到的一律不登记，
    /// 开机那行日志点名（见 <see cref="_unmapped"/>）——绝不猜一个键上去。</summary>
    static FKey? ToFKey(Key key) => key switch
    {
        Key.F2 => EKeys.F2,
        Key.F3 => EKeys.F3,
        Key.UP => EKeys.Up,
        Key.DOWN => EKeys.Down,
        Key.LEFT => EKeys.Left,
        Key.RIGHT => EKeys.Right,
        Key.ENTER => EKeys.Enter,
        Key.BACK => EKeys.BackSpace,
        Key.ESCAPE => EKeys.Escape,
        Key.TAB => EKeys.Tab,
        Key.O => EKeys.O,
        Key.U => EKeys.U,
        Key.I => EKeys.I,
        Key.G => EKeys.G,
        Key.H => EKeys.H,
        Key.E => EKeys.E,
        Key.N => EKeys.N,
        Key.L => EKeys.L,
        Key.Y => EKeys.Y,
        // 2026-10-11 清理：原来这里还有 Key.J / Key.K 两条，注释写着"J/K 用同一张映射表"——那句不成立：
        // J/K 本体在 MouseHoldKeys 里直接比 EKeys.J / EKeys.K，本表所有 Bind 调用点一处都没传过 J/K，
        // 这两条永远走不到。已删（万一以后真有键位走这张表传 J/K，会落进 _unmapped 并在开机日志点名，
        // 不会静默失效）。
        Key.OEM_5 => EKeys.Backslash,
        Key.PRIOR => EKeys.PageUp,
        Key.NEXT => EKeys.PageDown,
        _ => null,
    };

    /// <summary>登记一条"按一下"键位。<b>只在 <see cref="Start"/> 之前调用</b>
    /// （<see cref="KeyBindings.RegisterAll"/> 里那一批）。
    /// 同一个键可以登记多条，靠 <paramref name="shift"/>/<paramref name="ctrl"/>/<paramref name="alt"/> 区分，
    /// 派发时从上往下取第一条匹配的。</summary>
    /// <param name="key">加载器那套 Win32 键码枚举（值就是 VK，如 <c>Key.F3</c>=114、<c>Key.OEM_5</c>=220）。</param>
    /// <param name="name">日志里怎么称呼它（"回车"／"Shift+回车"）。</param>
    /// <param name="fn">动作（会被排队到游戏线程执行）。</param>
    public static void Bind(Key key, string name, Action fn,
                            KeyMod shift = KeyMod.Any, KeyMod ctrl = KeyMod.Any, KeyMod alt = KeyMod.Any)
    {
        var fk = ToFKey(key);
        if (fk == null)
        {
            if (!_unmapped.Contains(key.ToString())) _unmapped.Add(key.ToString());
            return;
        }

        lock (_lock)
        {
            if (!_byKey.TryGetValue(fk.Value, out var list))
            {
                list = new List<Binding>();
                _byKey[fk.Value] = list;
            }
            var b = new Binding { Name = name, Fn = fn, Shift = shift, Ctrl = ctrl, Alt = alt };
            list.Add(b);
            _all.Add(b);
        }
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

        // 开机留一行：绑了哪些键、几路绑定（实机若某个键没反应，先看这里有没有它）
        var sb = new System.Text.StringBuilder();
        foreach (var b in _all)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(b.Name);
        }
        A11yLog.Info($"[键位] ✅ 键盘事件订阅启动：{_byKey.Count} 个键 / {_all.Count} 路绑定，"
                     + "Evt_OnKeyDownEvent/Evt_OnKeyUpEvent 驱动（自己认按下沿、系统自动重复直接丢；"
                     + "加载器键位已全部撤掉，不会双触发）");
        A11yLog.Info("[键位] 事件绑定: " + sb);
        if (_unmapped.Count > 0)
            A11yLog.Warning($"[键位] ⚠ 这些键在本表里<b>没有登记</b>（映射不到游戏键，按了不会响）: "
                            + string.Join(" ", _unmapped));

        // 立刻订一次（世界还没起来就等 SceneMonitor 的 2 秒对账重试）
        try { FThreading.RunOnGameThread(() => TryInit(WkUtils.GetWorld())); } catch { }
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

    /// <summary>此刻物理按住的 Ctrl（复查门内"Ctrl+回车=清空"要问的就是这一下）。</summary>
    public static bool CtrlHeld() => KeyDown(VK_CONTROL);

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

            if (!_byKey.TryGetValue(key, out var list)) return;   // 没绑过这个键：静默（与旧口径一致）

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
                    A11yLog.Info($"[键位] 游戏窗口不在前台，键盘键位一律不响应（被挡下的那一下是 {list[0].Name}）");
                }
                return;
            }

            Dispatch(list, key, KeyDown(VK_SHIFT), KeyDown(VK_CONTROL), KeyDown(VK_MENU));
        }
        catch (Exception ex) { A11yLog.Warning($"[键位] 按下处理异常: {ex.Message}"); }
    }

    /// <summary>松开：把键从"按着"表里摘掉（把值置回 <c>false</c>——下一次按下才算新一下）。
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
            if (!_down.ContainsKey(key)) return;
            _down[key] = false;
            if (_upSeen.Add(key))
                A11yLog.Info($"[键位] ✅ 首次收到按键松开事件: {key}（自动重复判定靠它复位）");
        }
        catch { }
    }

    static void Dispatch(List<Binding> list, FKey key, bool shift, bool ctrl, bool alt)
    {
        Binding? hit = null;
        for (int i = 0; i < list.Count; i++)
        {
            var b = list[i];
            if (Ok(b.Shift, shift) && Ok(b.Ctrl, ctrl) && Ok(b.Alt, alt)) { hit = b; break; }
        }

        if (hit == null)
        {
            // 老那套在这里是"悄悄丢掉"（不匹配就不响、也不记），用户报"按了没反应"时查不出来。
            // 现在一律留痕：这一行出现 = 键到 mod 了，只是这个修饰键组合没绑动作。
            A11yLog.Info($"[键位] {key} 按下但修饰键组合没有绑定（{Mods(shift, ctrl, alt)}），按设计什么都不做");
            return;
        }

        A11yLog.Info($"[键位] 按下: {hit.Name}（{Mods(shift, ctrl, alt)}）");
        // 动作照旧排队到游戏线程；跑完顺带让 J/K 那支复检一次闸门——
        // 这一下要是把 mod 自己的门开出来了（F3 设置菜单 / F2 剧情菜单），
        // 正按着的左键必须立刻补松开（§四.7·7.2 的"闸关那一刻"）。
        try
        {
            Utils.TryRunOnGameThread(() =>
            {
                try { hit.Fn(); }
                finally { MouseHoldKeys.RecheckGates(); }
            });
        }
        catch (Exception ex) { A11yLog.Error($"[键位] {hit.Name} 排队到游戏线程失败: {ex.Message}"); }
    }

    static bool Ok(KeyMod want, bool held) => want == KeyMod.Any || (want == KeyMod.Yes) == held;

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
