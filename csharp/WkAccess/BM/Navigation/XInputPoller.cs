using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 手柄输入轮询：直接读 XInput（绕开加载器手柄绑定的触发阈值，响应更即时）。
/// LT（模拟扳机，轻按即触发）→ 交互物扫描；下十字 → 怪物扫描；左十字 → 地标/坐标菜单。
/// LT+任意键两键组合（定身术 LT+X、法术/技能 LT+方向/A/B/Y 等）：同时按住期间 mod 全部静默透传（战斗零干扰）。
/// 教学序章地图（MGD）：X 状态查询静默（扫描由 EnvScan/NavMenu 守卫拦截）。
/// 边缘检测：仅按下沿触发一次，避免连发。
/// </summary>
public static class XInputPoller
{
    const ushort BTN_DPAD_UP = 0x0001;
    const ushort BTN_DPAD_DOWN = 0x0002;
    const ushort BTN_DPAD_LEFT = 0x0004;
    const ushort BTN_DPAD_RIGHT = 0x0008;
    const ushort BTN_A = 0x1000;
    const ushort BTN_B = 0x2000;
    const ushort BTN_X = 0x4000;
    const ushort BTN_Y = 0x8000;
    const byte LT_THRESHOLD = 40;   // 0-255，轻按即触发
    const long LONG_PRESS_MS = 500;   // 长按阈值（打开/退出导航菜单、锁定）
    const long DoubleClickMs = 400;   // 双击阈值（未锁定双击左键 = 最近建筑直线方位）

    static Thread? _thread;
    static volatile bool _running;
    static long _leftDownAt;
    static bool _leftLongFired;
    static long _lastLeftPressAt = -1;   // 上次左键短按时间（双击检测）
    static long _pendingLeftPressTick = -1;   // 挂起的左键单按时间戳（双击窗口内到达则取消，防叠音）
    static long _downDownAt;
    static bool _downLongFired;
    static long _ltDownAt;
    static bool _ltLongFired;
    static long _upDownAt;
    static bool _upLongFired;
    /// <summary>LT+任意键两键组合（定身术 LT+X、法术/技能 LT+方向/A/B/Y 等）：LT 与任一组合键同时按住期间 mod 全部静默透传，避免播报干扰战斗。</summary>
    static bool _ltCombo;
    /// <summary>上一帧组合键位掩码（dpUp=1/dpDown=2/dpLeft=4/dpRight=8/A=0x10/B=0x20/X=0x40/Y=0x80）。</summary>
    static ushort _comboPrevMask;
    /// <summary>锁定目标巡检节拍（Navigating 时每 15 帧 ≈500ms 查一次死亡/被交互）。</summary>
    static int _pollTick;

    public static void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "XInputPoller",
        };
        _thread.Start();
        A11yLog.Debug("[XInputPoller] ✅ 启动（LT/下十字 轮询）");
    }

    public static void Stop()
    {
        _running = false;
        _thread = null;
    }

    static void Loop()
    {
        var prev = default(XINPUT_STATE);
        bool hasPrev = false;
        while (_running)
        {
            // 省电优化：非游戏内（主菜单/加载）降低轮询频率
            if (!GameState.IsInGame)
            {
                Thread.Sleep(300);
                hasPrev = false;
                continue;
            }

            try
            {
                if (XInputGetState(0, out var st) == 0)
                {
                    // 输入型页面（菜单/背包/设置等）打开时：不拦截任何按键，全部透传给游戏
                    bool inputBlocked = EnvironmentScanSpeaker.IsInputPageBlocked();

                    // ── 按键状态 ──
                    // LT：长按打开可交互物菜单，短按交互物扫描（菜单中短按忽略）。
                    // LT+任意键两键组合（定身术 LT+X、法术/技能 LT+方向/A/B/Y 等）：
                    // 同时按住期间 mod 全部静默（长按/短按/扫描/菜单/状态查询都不触发）。
                    bool ltDown = st.Gamepad.bLeftTrigger >= LT_THRESHOLD;
                    bool ltWas = hasPrev && prev.Gamepad.bLeftTrigger >= LT_THRESHOLD;
                    bool btnX = (st.Gamepad.wButtons & BTN_X) != 0;
                    bool btnXWas = hasPrev && (prev.Gamepad.wButtons & BTN_X) != 0;

                    // 组合键集合：方向四键 + A/B/X/Y（两两组合，非四键同时）
                    bool dpUp = (st.Gamepad.wButtons & BTN_DPAD_UP) != 0;
                    bool dpDown = (st.Gamepad.wButtons & BTN_DPAD_DOWN) != 0;
                    bool dpLeft = (st.Gamepad.wButtons & BTN_DPAD_LEFT) != 0;
                    bool dpRight = (st.Gamepad.wButtons & BTN_DPAD_RIGHT) != 0;
                    bool btnA = (st.Gamepad.wButtons & BTN_A) != 0;
                    bool btnB = (st.Gamepad.wButtons & BTN_B) != 0;
                    bool btnY = (st.Gamepad.wButtons & BTN_Y) != 0;
                    ushort comboMask = (ushort)((dpUp ? 1 : 0) | (dpDown ? 2 : 0) | (dpLeft ? 4 : 0) |
                                                (dpRight ? 8 : 0) | (btnA ? 0x10 : 0) | (btnB ? 0x20 : 0) |
                                                (btnX ? 0x40 : 0) | (btnY ? 0x80 : 0));
                    bool comboRising = hasPrev && (comboMask & ~_comboPrevMask) != 0;

                    // 组合进入判定（顺序无竞态）：LT 按下时已有组合键按住，或组合键按下时 LT 已按住
                    if (ltDown && !ltWas && comboMask != 0) _ltCombo = true;
                    if (comboRising && ltDown) _ltCombo = true;

                    if (ltDown && !ltWas)
                    {
                        _ltDownAt = Environment.TickCount;
                        _ltLongFired = false;
                    }
                    if (ltDown && !_ltLongFired && !_ltCombo && Environment.TickCount - _ltDownAt >= LONG_PRESS_MS)
                    {
                        _ltLongFired = true;
                        A11yLog.Debug("[XInputPoller] LT 长按（交互物菜单）");
                        FThreading.RunOnGameThread(NavMenu.OnInteractLongPress);
                    }
                    if (!ltDown && ltWas)
                    {
                        // LT 短按分发：交互物已锁定 → 播报锁定目标导航；Idle → 交互物循环扫描（菜单 Selecting 中忽略）
                        if (!_ltCombo && !_ltLongFired)
                        {
                            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                            {
                                // 坐标菜单打开中，LT 不参与
                            }
                            else if (NavMenu.IsInteractLocked)
                            {
                                FThreading.RunOnGameThread(NavMenu.SpeakInteractLocked);
                            }
                            else if (!inputBlocked)
                            {
                                FThreading.RunOnGameThread(EnvironmentScanSpeaker.OnInteractScanKey);
                            }
                        }
                        _ltLongFired = false;
                    }

                    // 下十字：长按打开怪物菜单，短按怪物扫描（菜单模式下短按下=下移选择）
                    bool dpDownWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_DOWN) != 0;
                    if (dpDown && !dpDownWas)
                    {
                        _downDownAt = Environment.TickCount;
                        _downLongFired = false;
                    }
                    if (dpDown && !_downLongFired && !_ltCombo && Environment.TickCount - _downDownAt >= LONG_PRESS_MS)
                    {
                        _downLongFired = true;
                        A11yLog.Debug("[XInputPoller] 下十字长按（怪物菜单）");
                        FThreading.RunOnGameThread(NavMenu.OnDownLongPress);
                    }
                    if (!dpDown && dpDownWas)
                    {
                        // 下键短按分发：Selecting（坐标菜单）→ 下移选择；怪物已锁定 → 播报锁定目标；Idle → 怪物循环扫描
                        if (!_ltCombo && !_downLongFired)
                        {
                            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                            {
                                FThreading.RunOnGameThread(NavMenu.OnDown);
                            }
                            else if (NavMenu.IsEnemyLocked)
                            {
                                FThreading.RunOnGameThread(NavMenu.SpeakEnemyLocked);
                            }
                            else if (!inputBlocked)
                            {
                                A11yLog.Debug($"[XInputPoller] 下十字触发 (buttons=0x{st.Gamepad.wButtons:X4})");
                                FThreading.RunOnGameThread(EnvironmentScanSpeaker.OnEnemyScanKey);
                            }
                        }
                        _downLongFired = false;
                    }

                    // 左十字：短按=建筑循环/偏移引导；双击=最近建筑直线方位；长按=锁定/解锁。
                    bool dpLeftWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_LEFT) != 0;
                    if (dpLeft && !dpLeftWas)
                    {
                        _leftDownAt = Environment.TickCount;
                        _leftLongFired = false;
                    }
                    if (dpLeft && !_leftLongFired && !_ltCombo && Environment.TickCount - _leftDownAt >= LONG_PRESS_MS)
                    {
                        _leftLongFired = true;
                        A11yLog.Debug("[XInputPoller] 左十字长按（锁定建筑）");
                        FThreading.RunOnGameThread(NavMenu.OnLeftLongPress);
                    }
                    if (!dpLeft && dpLeftWas)
                    {
                        if (!_ltCombo && !_leftLongFired && !inputBlocked)
                        {
                            bool isDouble = _lastLeftPressAt >= 0 && Environment.TickCount - _lastLeftPressAt <= DoubleClickMs;
                            if (isDouble)
                            {
                                _lastLeftPressAt = -1;
                                _pendingLeftPressTick = -1;   // 取消挂起的单按播报（防旧叮/旧TTS叠音）
                                A11yLog.Info("[XInputPoller] 左十字双击（最近建筑直线方位）");
                                FThreading.RunOnGameThread(NavMenu.OnLeftDoublePress);
                            }
                            else
                            {
                                _lastLeftPressAt = Environment.TickCount;
                                // 单按延迟到双击窗口结束再播：双击窗口内第二下到达会取消本次挂起
                                long tick = Environment.TickCount;
                                _pendingLeftPressTick = tick;
                                A11yLog.Info("[XInputPoller] 左十字短按（挂起）");
                                Task.Run(async () =>
                                {
                                    try
                                    {
                                        await Task.Delay((int)DoubleClickMs + 60);
                                        if (Interlocked.Read(ref _pendingLeftPressTick) == tick)
                                        {
                                            Interlocked.Exchange(ref _pendingLeftPressTick, -1);
                                            FThreading.RunOnGameThread(NavMenu.OnShortPress);
                                        }
                                    }
                                    catch { }
                                });
                            }
                        }
                        _leftLongFired = false;
                    }

                    // 上键：Selecting（坐标菜单）→ 上移选择；短按 = 前方通路判定；长按 = 任务引导（最近任务点）。
                    // 守卫：输入型页面（背包/菜单等）打开时不响应，按键透传给游戏。
                    bool dpUpWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_UP) != 0;
                    if (dpUp && !dpUpWas && !_ltCombo && !inputBlocked)
                    {
                        _upDownAt = Environment.TickCount;
                        _upLongFired = false;
                    }
                    if (dpUp && !_upLongFired && !_ltCombo && !inputBlocked && Environment.TickCount - _upDownAt >= LONG_PRESS_MS)
                    {
                        _upLongFired = true;
                        A11yLog.Debug("[XInputPoller] 上键长按（建筑坐标菜单）");
                        FThreading.RunOnGameThread(NavMenu.OnUpLongPress);
                    }
                    if (!dpUp && dpUpWas)
                    {
                        if (!_ltCombo && !_upLongFired && !inputBlocked)
                        {
                            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                            {
                                FThreading.RunOnGameThread(NavMenu.OnUp);
                            }
                            else if (RouteFollower.IsFollowing)
                            {
                                // 跟随中：短按上 = 相机朝向相对路线方向的引导（偏左/偏右/走反/直行）
                                A11yLog.Debug("[XInputPoller] 上键短按（导航朝向引导）");
                                FThreading.RunOnGameThread(RouteFollower.SpeakHeadingGuide);
                            }
                            else
                            {
                                A11yLog.Debug("[XInputPoller] 上键短按（前方通路判定）");
                                FThreading.RunOnGameThread(ObstacleRadar.ScanForwardAndSpeak);
                            }
                        }
                        _upLongFired = false;
                    }

                    // A 键：仅坐标菜单（Selecting）时确认
                    if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                    {
                        bool btnAWas = hasPrev && (prev.Gamepad.wButtons & BTN_A) != 0;
                        if (btnA && !btnAWas && !_ltCombo) FThreading.RunOnGameThread(NavMenu.OnConfirm);
                    }

                    // X 键：松开沿 → 查询自己状态（战斗辅助）。
                    // 守卫：LT 组合键（定身术等）静默；导航菜单"选择中"拦截（Navigating 锁定导航中放行）；
                    // 输入型页面打开时不响应；教学序章地图不响应；交互守卫在 BattleSpeaker 内（游戏线程）。
                    if (!btnX && btnXWas)
                    {
                        if (_ltCombo)
                        {
                            A11yLog.Debug("[XInputPoller] X 键忽略: LT 组合键");
                        }
                        else if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                        {
                            A11yLog.Debug("[XInputPoller] X 键忽略: 导航菜单选择中");
                        }
                        else if (inputBlocked)
                        {
                            A11yLog.Debug($"[XInputPoller] X 键忽略: 输入型页面 ({string.Join(",", GameState.VisiblePages)})");
                        }
                        else if (GameState.IsTutorialMap)
                        {
                            A11yLog.Debug("[XInputPoller] X 键忽略: 教学序章地图");
                        }
                        else
                        {
                            A11yLog.Debug("[XInputPoller] X 键单击（玩家状态查询）");
                            FThreading.RunOnGameThread(BattleSpeaker.OnXKeyShortPress);
                        }
                    }

                    // 锁定目标主动巡检：每 ~500ms 检查三个锁定槽（怪物死亡/交互物被交互 → 自动解锁）
                    if (++_pollTick >= 15)
                    {
                        _pollTick = 0;
                        FThreading.RunOnGameThread(NavMenu.PollLockedTarget);
                    }

                    // 组合解除判定：LT 与全部组合键都松开才清除（事件判定之后执行，保证依次松手不误触发）
                    if (!ltDown && comboMask == 0) _ltCombo = false;
                    _comboPrevMask = comboMask;

                    prev = st;
                    hasPrev = true;
                }
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[XInputPoller] 轮询异常: {ex.Message}");
            }
            Thread.Sleep(33);
        }
    }

    [DllImport("xinput1_4.dll")]
    static extern int XInputGetState(int dwUserIndex, out XINPUT_STATE pState);

    [StructLayout(LayoutKind.Sequential)]
    struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }
}
