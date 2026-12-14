using System.Runtime.InteropServices;
using UnrealEngine.InputCore;
using UnrealEngine.SlateCore;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM;

namespace WkAccess.A11yMod;

/// <summary>
/// 右侧 <c>Shift</c> / <c>Ctrl</c> = 左侧 <c>Shift</c>（疾奔）/ 左侧 <c>Ctrl</c>（跳跃）。
/// 2026-12-14 用户需求：游戏的改键界面不收右侧这两个键，玩家想用右手那两个键跑和跳。
///
/// <para><b>做法 = 照 <see cref="MouseHoldKeys"/> 那套</b>（用户指定："直接借鉴 J 键和 K 键的方法"）：
/// 自己订游戏按键事件（<c>Evt_OnKeyDownEvent</c> / <c>Evt_OnKeyUpEvent</c>），
/// 按下右 Shift → 注入一个"左 Shift 按下"；松开 → 注入"左 Shift 松开"。游戏本来就认左 Shift，
/// 我们只是替玩家把这一下"代按"出去。<b>零轮询、零线程、零定时器。</b></para>
///
/// <para><b>为什么不能改绑定表</b>（2026-12-14 实机结论，别再去走这条）：往
/// <c>IMC_SprintAndDodge</c> 里给 <c>IA_B1Sprint_KB</c> 追加 <c>RightShift</c>、再
/// <c>RequestRebuildControlMappings</c> 重编，日志显示映射 3→4 条、引擎也收到了右侧键，
/// <b>但游戏里按右 Shift 就是不疾奔</b>——那条路走不通，已整段删除。</para>
///
/// <para><b>⚠ 按下沿</b>：事件转发处不做过滤，系统长按自动重复会送来一串 KeyDown；
/// 不去重就会每 ~50ms 重发一次"左 Shift 按下"。用 <see cref="_rsKey"/><see cref="_rcKey"/>
/// 认按下沿（与 <see cref="MouseHoldKeys"/> 的 <c>_jKey</c>/<c>_kKey</c> 同一套写法、同一个理由）。</para>
///
/// <para><b>注入闸</b>：与 J/K 完全同一套（直接调 <see cref="MouseHoldKeys.Allowed"/>）——
/// 游戏内、不在输入型页面、mod 的两扇门都关着、窗口在前台，缺一条就不注入。</para>
///
/// <para><b>按住期间闸关了</b>（退到主菜单 / 切窗口出去）→ <see cref="RecheckGates"/> 补一个松开，
/// 绝不把左 Shift 卡在按下状态（卡住 = 角色一直疾奔）。与 J/K 同一条路：由闸的翻转点调用。</para>
/// </summary>
internal static class RightSideKeys
{
    // 注入用的扫描码（UE 最认这个；与玩家那份 lua/ps 脚本同一套值）
    const ushort SC_LSHIFT = 0x2A;
    const ushort SC_LCTRL = 0x1D;

    const uint KEYEVENTF_KEYUP = 0x0002;
    const uint KEYEVENTF_SCANCODE = 0x0008;

    static volatile bool _running;
    static bool _rsKey;     // 事件说右 Shift 还按着（认按下沿用；= J/K 里 _jKey 的位置）
    static bool _rcKey;
    static bool _rsDown;    // mod 已经替玩家按下了左 Shift、还没松开
    static bool _rcDown;

    /// <summary>开关（设置菜单「战斗辅助」→「右侧跳跃翻滚」，默认关闭）。
    /// 关着的时候这个类等于不存在：不注入、也不写任何一行日志。</summary>
    public static bool Enabled { get; private set; }

    public static void SetEnabled(bool on)
    {
        Enabled = on;
        // 关掉的那一刻把正按着的收回（不然会卡在"左Shift 按住" = 角色一直跑）
        if (!on) RecheckGates();
        A11yLog.Info($"[右侧键] 开关：{(on ? "开启" : "关闭")}");
    }

    // ── 游戏事件订阅（自己这一条链，与 KeyboardPoller / MouseHoldKeys 各自独立）──
    static BGW_EventCollection? _events;
    static bool _subscribed;
    static b1.EventDelDefine.Del_Void_FKeyEvent? _onKeyDown;
    static b1.EventDelDefine.Del_Void_FKeyEvent? _onKeyUp;

    /// <summary>进程级槽位：放着"当前活着的那个实例的令牌"（热重载防双响）。</summary>
    const string SlotInstance = "WkAccess.RightSideKeys.Instance";
    static readonly object _token = new();

    static bool IsSlotOwner()
    {
        try { return ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token); }
        catch { return true; }
    }

    public static void Start()
    {
        if (_running) return;
        _running = true;
        _rsKey = _rcKey = _rsDown = _rcDown = false;
        try { AppDomain.CurrentDomain.SetData(SlotInstance, _token); } catch { }
        A11yLog.Info("[右侧键] ✅ 启动（右Shift = 注入左Shift 疾奔、右Ctrl = 注入左Ctrl 跳跃；"
                     + "按住/松开由本类自己订的按键事件驱动，零轮询）");
        try { FThreading.RunOnGameThread(() => TryInit(WkUtils.GetWorld())); } catch { }
    }

    public static void Stop()
    {
        _running = false;
        Unbind();
        _rsKey = _rcKey = false;
        // 卸载/热重载时把按着的键松开，别把游戏的左 Shift 留在按下状态（= 角色一直跑）
        try
        {
            if (_rsDown) { Inject(SC_LSHIFT, false, "左Shift 松开(卸载)"); _rsDown = false; }
            if (_rcDown) { Inject(SC_LCTRL, false, "左Ctrl 松开(卸载)"); _rcDown = false; }
        }
        catch { }
        try
        {
            if (ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token))
                AppDomain.CurrentDomain.SetData(SlotInstance, null);
        }
        catch { }
    }

    /// <summary>按键事件订上了没有（SceneMonitor 的 2 秒对账拿它做闸）。</summary>
    public static bool Subscribed => _subscribed;

    /// <summary>订阅按键事件（SceneMonitor 每 2 秒对账调用）。与 J/K 同款：换事件集就退掉重订。</summary>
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
            A11yLog.Info("[右侧键] ✅ 按键事件订阅完成（右侧键的按下与松开都走本类这一条）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[右侧键] 按键事件订阅失败（下轮重试）: {ex.Message}");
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

    static void OnKeyDown(FKeyEvent e)
    {
        try
        {
            if (!_running) return;
            if (!Enabled) return;   // 开关关着：什么都不做（也不留日志）
            if (!IsSlotOwner())
            {
                Unbind();   // 热重载：槽位已是新实例 → 旧实例立刻摘掉自己
                return;
            }
            var key = UGSE_EngineFuncLib.GetInputKey(e);
            if (key.Equals(EKeys.RightShift))
            {
                if (_rsKey) return;   // 系统长按自动重复：这一按已经处理过
                _rsKey = true;
                if (!Allowed())
                {
                    A11yLog.Info("[右侧键] 右Shift 未注入：此刻不该注入（非游戏内／窗口不在前台）");
                    return;
                }
                Inject(SC_LSHIFT, true, "右Shift 按下 → 注入左Shift（疾奔）");
                _rsDown = true;
            }
            else if (key.Equals(EKeys.RightControl))
            {
                if (_rcKey) return;
                _rcKey = true;
                if (!Allowed())
                {
                    A11yLog.Info("[右侧键] 右Ctrl 未注入：此刻不该注入（非游戏内／窗口不在前台）");
                    return;
                }
                Inject(SC_LCTRL, true, "右Ctrl 按下 → 注入左Ctrl（跳跃）");
                _rcDown = true;
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[右侧键] 按下处理异常: {ex.Message}"); }
    }

    static void OnKeyUp(FKeyEvent e)
    {
        try
        {
            if (!_running) return;
            if (!Enabled) return;   // 开关关着：什么都不做（也不留日志）
            if (!IsSlotOwner())
            {
                Unbind();
                return;
            }
            var key = UGSE_EngineFuncLib.GetInputKey(e);
            if (key.Equals(EKeys.RightShift))
            {
                _rsKey = false;   // 松开沿：下一按才算新一下
                if (_rsDown) { Inject(SC_LSHIFT, false, "右Shift 松开 → 收回左Shift"); _rsDown = false; }
            }
            else if (key.Equals(EKeys.RightControl))
            {
                _rcKey = false;
                if (_rcDown) { Inject(SC_LCTRL, false, "右Ctrl 松开 → 收回左Ctrl"); _rcDown = false; }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[右侧键] 松开处理异常: {ex.Message}"); }
    }

    /// <summary>闸门可能刚关了：替玩家按着的那一下立刻补松开。
    /// 由闸的翻转点调用（与 <see cref="MouseHoldKeys.RecheckGates"/> 同一批位置）；
    /// 没替玩家按着的时候第一句就返回，空闲零开销。</summary>
    public static void RecheckGates()
    {
        try
        {
            if (!_rsDown && !_rcDown) return;
            if (Allowed()) return;
            // 闸关这一下把"事件说还按着"也一起放掉：这里的 KeyUp 多半已经丢了（切窗口出去），
            // 不复位的话下一次按下会被当成自动重复吞掉，这条功能就永久哑了。
            _rsKey = false;
            _rcKey = false;
            if (_rsDown) { Inject(SC_LSHIFT, false, "左Shift 松开(闸关)"); _rsDown = false; }
            if (_rcDown) { Inject(SC_LCTRL, false, "左Ctrl 松开(闸关)"); _rcDown = false; }
        }
        catch { }
    }

    /// <summary>此刻能不能注入：开关开着 + 直接借 <see cref="MouseHoldKeys.Allowed"/> 那五条闸
    /// （游戏内 / 输入型页面 / mod 的两扇门 / 窗口在前台）——用户 2026-12-14 要求
    /// "右侧键和 J/K 同等待遇"，所以两边共用同一个判据，闸变了不会走偏。</summary>
    static bool Allowed() => Enabled && MouseHoldKeys.Allowed();

    /// <summary>注入一个键盘按键（扫描码）。</summary>
    static void Inject(ushort scan, bool down, string what)
    {
        try
        {
            INPUT[] a = new INPUT[1];
            a[0].type = 1;   // INPUT_KEYBOARD
            a[0].U.ki.wScan = scan;
            a[0].U.ki.wVk = 0;
            a[0].U.ki.dwFlags = KEYEVENTF_SCANCODE | (down ? 0u : KEYEVENTF_KEYUP);
            a[0].U.ki.time = 0;
            a[0].U.ki.dwExtraInfo = IntPtr.Zero;
            SendInput(1, a, Marshal.SizeOf(typeof(INPUT)));
            // Info 级：用户报"按了没反应"时，有这一行 = 注入发出去了、没有 = 被闸挡了
            A11yLog.Info($"[右侧键] {what}");
        }
        catch (Exception ex) { A11yLog.Warning($"[右侧键] {what} 注入失败: {ex.Message}"); }
    }

    // ── SendInput 的结构体（cbSize 必须是 40，所以 Mouse/Hardware 那两段也得在）──
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT
    {
        public int dx; public int dy; public uint mouseData; public uint dwFlags;
        public uint time; public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT
    {
        public ushort wVk; public ushort wScan; public uint dwFlags;
        public uint time; public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HARDWAREINPUT
    {
        public uint uMsg; public ushort wParamL; public ushort wParamH;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT
    {
        public uint type;
        public INPUTUNION U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
