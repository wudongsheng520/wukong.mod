using System.Runtime.InteropServices;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 手柄输入轮询：直接读 XInput（绕开加载器手柄绑定的触发阈值，响应更即时）。
/// LT（模拟扳机，轻按即触发）→ 交互物扫描；下十字 → 怪物扫描；左十字 → 地标扫描；上键长按 → 剧情导航菜单。
/// 四套按键互不冲突（2026-08-10 定稿）：长按哪个键锁定/开导航，就只有长按同一个键才能解锁/取消，
/// 解锁只停自己发起的导航（owner 判定，见 NavMenu/RouteFollower）；菜单打开期间非菜单键全部忽略（NavMenu 守卫）。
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
    const ushort BTN_LEFT_THUMB = 0x0040;   // 左摇杆按下（L3）：披挂页短按呼出玩家属性菜单
    const ushort BTN_A = 0x1000;
    const ushort BTN_B = 0x2000;
    const ushort BTN_X = 0x4000;
    const ushort BTN_Y = 0x8000;
    const byte LT_THRESHOLD = 40;   // 0-255，轻按即触发
    const long LONG_PRESS_MS = 500;   // 长按阈值（打开/退出导航菜单、锁定）

    static volatile Thread? _thread;
    static volatile bool _running;
    static long _leftDownAt;
    static bool _leftLongFired;
    static long _downDownAt;
    static bool _downLongFired;
    static long _ltDownAt;
    static bool _ltLongFired;
    static long _upDownAt;
    static bool _upLongFired;
    static long _rightDownAt;        // 右十字长按：自动转向开关（2026-08-16）
    static bool _rightLongFired;
    /// <summary>LT+任意键两键组合（定身术 LT+X、法术/技能 LT+方向/A/B/Y 等）：LT 与任一组合键同时按住期间 mod 全部静默透传，避免播报干扰战斗。</summary>
    static bool _ltCombo;
    /// <summary>上一帧组合键位掩码（dpUp=1/dpDown=2/dpLeft=4/dpRight=8/A=0x10/B=0x20/X=0x40/Y=0x80）。</summary>
    static ushort _comboPrevMask;
    /// <summary>锁定目标巡检节拍（每 15 帧 ≈500ms 查四个锁定槽：死亡/被交互自动解锁）。</summary>
    static int _pollTick;
    /// <summary>右摇杆 X/Y（-32768..32767，2026-08-16）：自动寻路"玩家接管"检测——推右摇杆=玩家接管镜头，
    /// 自动寻路直接退出（右十字长按可重开）。跨线程 volatile 短整型读（导航跟随线程），写入只在轮询线程。</summary>
    static volatile short _moveRX, _moveRY;
    public static short MoveStickRX => _moveRX;
    public static short MoveStickRY => _moveRY;
    /// <summary>左摇杆 X/Y（2026-08-16）：推左摇杆=玩家想自己走，自动寻路直接退出（与右摇杆同理）。</summary>
    static volatile short _moveLX, _moveLY;
    public static short MoveStickLX => _moveLX;
    public static short MoveStickLY => _moveLY;
    /// <summary>摇杆触碰锁存（2026-08-16 修复）：推过摇杆即置位（约15%阈值），自动寻路读取后清除——
    /// 锁存保证 120ms 轮询间隔内的快速拨杆也不漏（实测：瞬时拨杆会漏检测）。</summary>
    const short MoveStickTouchThreshold = 5000;
    static volatile bool _moveStickTouched;
    public static bool ConsumeMoveStickTouched()
    {
        if (!_moveStickTouched) return false;
        _moveStickTouched = false;
        return true;
    }
    /// <summary>左摇杆触碰锁存（2026-08-16）：与右摇杆同一套锁存语义，推左摇杆=手动接管退出自动寻路。</summary>
    static volatile bool _leftStickTouched;
    public static bool ConsumeLeftStickTouched()
    {
        if (!_leftStickTouched) return false;
        _leftStickTouched = false;
        return true;
    }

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
        A11yLog.Debug("[XInputPoller] ✅ 启动（四套导航按键轮询）");
    }

    public static void Stop()
    {
        _running = false;
        _thread = null;
    }

    static void Loop()
    {
        // 线程身份校验：热重载/重复 Start 后旧线程检测到被替换，下一轮自己退出（防双线程双播报）
        var me = Thread.CurrentThread;
        var prev = default(XINPUT_STATE);
        bool hasPrev = false;
        while (_running && ReferenceEquals(me, _thread))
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
                    // 摇杆快照 + 触碰锁存（2026-08-16）：自动寻路读这个判断"玩家推摇杆接管"
                    _moveRX = st.Gamepad.sThumbRX;
                    _moveRY = st.Gamepad.sThumbRY;
                    if (Math.Abs(_moveRX) > MoveStickTouchThreshold || Math.Abs(_moveRY) > MoveStickTouchThreshold)
                        _moveStickTouched = true;
                    _moveLX = st.Gamepad.sThumbLX;
                    _moveLY = st.Gamepad.sThumbLY;
                    if (Math.Abs(_moveLX) > MoveStickTouchThreshold || Math.Abs(_moveLY) > MoveStickTouchThreshold)
                        _leftStickTouched = true;

                    // 输入型页面（菜单/背包/设置等）打开时：不拦截任何按键，全部透传给游戏
                    bool inputBlocked = EnvironmentScanSpeaker.IsInputPageBlocked();

                    // 剧情菜单只能在战斗主界面使用：输入型页面打开（背包/修行/设置等）→ 自动退出菜单（2026-08-11）
                    if (NavMenu.CurrentMode == NavMenu.Mode.Selecting && inputBlocked)
                        FThreading.RunOnGameThread(NavMenu.ExitMenuOnUiOpen);

                    // ── 按键状态 ──
                    // LT：长按锁定交互物并导航，短按交互物扫描（菜单中短按忽略）。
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
                    bool dpRightWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_RIGHT) != 0;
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

                    // 输入页面内按住不计长按时长（2026-08-11 修复）：上键按下沿原先带 inputBlocked
                    // 守卫，背包里按下时时间点不记录 → 关背包松手时误按"很久以前"计时 → 长按误触发
                    // （如误呼剧情菜单）。现在按下沿无条件记录，且输入页面内按住期间持续刷新时间点
                    // ——离开输入页面后，长按时长从"离开那一刻"重新起算。
                    if (inputBlocked)
                    {
                        if (dpDown) _downDownAt = Environment.TickCount;
                        if (dpLeft) _leftDownAt = Environment.TickCount;
                        if (dpUp) _upDownAt = Environment.TickCount;
                        if (dpRight) _rightDownAt = Environment.TickCount;
                        if (ltDown) _ltDownAt = Environment.TickCount;
                    }

                    if (ltDown && !ltWas)
                    {
                        _ltDownAt = Environment.TickCount;
                        _ltLongFired = false;
                    }
                    if (ltDown && !_ltLongFired && !_ltCombo && !inputBlocked && Environment.TickCount - _ltDownAt >= LONG_PRESS_MS)
                    {
                        _ltLongFired = true;
                        A11yLog.Debug("[XInputPoller] LT 长按（交互物菜单）");
                        FThreading.RunOnGameThread(NavMenu.OnInteractLongPress);
                    }
                    if (!ltDown && ltWas)
                    {
                        // LT 短按分发：剧情菜单打开中不参与；交互物已锁定 → 播报锁定目标导航；Idle → 交互物循环扫描
                        if (!_ltCombo && !_ltLongFired)
                        {
                            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                            {
                                // 剧情菜单打开中，LT 不参与
                            }
                            else if (NavMenu.IsInteractLocked && !inputBlocked)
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

                    // 下十字：长按锁定怪物（仅追踪播报，不导航——稳定版行为，2026-08-11 恢复），短按怪物扫描（菜单模式下短按下=下移选择）
                    bool dpDownWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_DOWN) != 0;
                    if (dpDown && !dpDownWas)
                    {
                        _downDownAt = Environment.TickCount;
                        _downLongFired = false;
                    }
                    if (dpDown && !_downLongFired && !_ltCombo && !inputBlocked && NavMenu.CurrentMode != NavMenu.Mode.Selecting
                        && !PlayerAttrMenu.IsOpen && Environment.TickCount - _downDownAt >= LONG_PRESS_MS)
                    {
                        _downLongFired = true;
                        A11yLog.Debug("[XInputPoller] 下十字长按（怪物锁定）");
                        FThreading.RunOnGameThread(NavMenu.OnDownLongPress);
                    }
                    if (!dpDown && dpDownWas)
                    {
                        // 下键短按分发：剧情菜单 → 下一站；怪物已锁定 → 播报锁定目标；Idle → 怪物循环扫描
                        // 属性菜单打开时下键只属于属性菜单（松开沿不扫怪，2026-08-11 修复双触发）
                        if (!_ltCombo && !_downLongFired && !PlayerAttrMenu.IsOpen)
                        {
                            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                            {
                                FThreading.RunOnGameThread(NavMenu.OnDown);
                            }
                            else if (NavMenu.IsEnemyLocked && !inputBlocked)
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

                    // 左十字：长按锁定建筑并导航，短按扫建筑（锁定与否都可扫）
                    bool dpLeftWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_LEFT) != 0;
                    if (dpLeft && !dpLeftWas)
                    {
                        _leftDownAt = Environment.TickCount;
                        _leftLongFired = false;
                    }
                    if (dpLeft && !_leftLongFired && !_ltCombo && !inputBlocked && NavMenu.CurrentMode != NavMenu.Mode.Selecting && Environment.TickCount - _leftDownAt >= LONG_PRESS_MS)
                    {
                        _leftLongFired = true;
                        A11yLog.Debug("[XInputPoller] 左十字长按（建筑锁定）");
                        FThreading.RunOnGameThread(NavMenu.OnLeftLongPress);
                    }
                    if (!dpLeft && dpLeftWas)
                    {
                        if (!_ltCombo && !_leftLongFired && !inputBlocked)
                        {
                            A11yLog.Debug("[XInputPoller] 左十字短按");
                            FThreading.RunOnGameThread(NavMenu.OnShortPress);
                        }
                        _leftLongFired = false;
                    }

                    // 右十字：长按 = 自动寻路开关（2026-08-16，替代自动转向）；短按无动作（预留）。
                    if (dpRight && !dpRightWas)
                    {
                        _rightDownAt = Environment.TickCount;
                        _rightLongFired = false;
                    }
                    if (dpRight && !_rightLongFired && !_ltCombo && !inputBlocked && NavMenu.CurrentMode != NavMenu.Mode.Selecting && Environment.TickCount - _rightDownAt >= LONG_PRESS_MS)
                    {
                        _rightLongFired = true;
                        A11yLog.Debug("[XInputPoller] 右十字长按（自动寻路开关）");
                        FThreading.RunOnGameThread(RouteFollower.ToggleAutoWalk);
                    }
                    if (!dpRight && dpRightWas)
                    {
                        _rightLongFired = false;
                    }

                    // 上键：长按 = 剧情路线菜单（NavMenu 内处理锁定/解锁）；短按 = 跟随中方向引导。
                    // 守卫：输入型页面（背包/菜单等）打开时不响应，按键透传给游戏。
                    bool dpUpWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_UP) != 0;

                    // ── 玩家属性菜单（L3，仅披挂页，2026-08-10）──
                    // L3 按下沿开/关菜单（仅披挂分类生效，守卫在 PlayerAttrMenu 内）；
                    // 菜单打开时上下键按下沿逐项播报——此时披挂页 inputBlocked=true，
                    // 下方原按下沿/长按/松开沿逻辑全部被守卫跳过，与四套按键无冲突。
                    bool l3Down = (st.Gamepad.wButtons & BTN_LEFT_THUMB) != 0;
                    bool l3Was = hasPrev && (prev.Gamepad.wButtons & BTN_LEFT_THUMB) != 0;
                    if (l3Down && !l3Was && !_ltCombo)
                    {
                        FThreading.RunOnGameThread(PlayerAttrMenu.Toggle);
                    }
                    if (PlayerAttrMenu.IsOpen)
                    {
                        if (dpUp && !dpUpWas) FThreading.RunOnGameThread(PlayerAttrMenu.OnUp);
                        if (dpDown && !dpDownWas) FThreading.RunOnGameThread(PlayerAttrMenu.OnDown);
                    }

                    if (dpUp && !dpUpWas && !_ltCombo)
                    {
                        _upDownAt = Environment.TickCount;
                        _upLongFired = false;
                    }
                    if (dpUp && !_upLongFired && !_ltCombo && !inputBlocked && !PlayerAttrMenu.IsOpen && Environment.TickCount - _upDownAt >= LONG_PRESS_MS)
                    {
                        _upLongFired = true;
                        A11yLog.Debug("[XInputPoller] 上键长按（剧情导航）");
                        FThreading.RunOnGameThread(NavMenu.OnUpLongPress);
                    }
                    if (!dpUp && dpUpWas)
                    {
                        // 上键短按分发：剧情菜单 → 上一站；导航中 → 方向引导；无导航静默
                        // （探墙已按用户要求移除，2026-08-10；属性菜单打开时上键只属于属性菜单）
                        if (!_ltCombo && !_upLongFired && !inputBlocked && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen)
                        {
                            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                            {
                                FThreading.RunOnGameThread(NavMenu.OnUp);
                            }
                            else if (RouteFollower.IsFollowing)
                            {
                                A11yLog.Debug("[XInputPoller] 上键短按（导航朝向引导）");
                                FThreading.RunOnGameThread(RouteFollower.SpeakHeadingGuide);
                            }
                        }
                        _upLongFired = false;
                    }

                    // A 键：仅剧情菜单确认（进度提示系统已移除，2026-08-10）
                    {
                        bool btnAWas = hasPrev && (prev.Gamepad.wButtons & BTN_A) != 0;
                        if (btnA && !btnAWas && !_ltCombo && !inputBlocked && !GameState.IsTutorialMap &&
                            NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                        {
                            FThreading.RunOnGameThread(NavMenu.OnConfirm);
                        }
                    }

                    // X 键：松开沿 → 查询自己状态（战斗辅助）。
                    // 守卫：LT 组合键（定身术等）静默；输入型页面打开时不响应；教学序章地图不响应；
                    // 剧情菜单打开时不响应（菜单契约：只有上下/A/长按上有效，其余按键全部忽略——2026-08-11 排查补齐）；
                    // 交互守卫在 BattleSpeaker 内（游戏线程）。
                    if (!btnX && btnXWas)
                    {
                        if (_ltCombo)
                        {
                            A11yLog.Debug("[XInputPoller] X 键忽略: LT 组合键");
                        }
                        else if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                        {
                            A11yLog.Debug("[XInputPoller] X 键忽略: 剧情菜单打开");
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

                    // 锁定目标主动巡检（消失/被交互自动解锁）：每 ~500ms
                    if (++_pollTick >= 15)
                    {
                        _pollTick = 0;
                        FThreading.RunOnGameThread(NavMenu.PollLockedTarget);
                    }

                    // 属性菜单自动关闭：离开披挂分类（切页签）或披挂页不在可见页面（关背包）→ 菜单关闭。
                    // 双保险（2026-08-11 修复）：关背包回战斗主界面时焦点事件可能不触发（分类不更新），
                    // 用 EquipMain 页面可见性兜底——任一条件成立即关。
                    if (PlayerAttrMenu.IsOpen &&
                        (BagTabAnnouncer.CurrentTab != "披挂" || !GameState.IsPageOpen((int)EnPageID.EquipMain)))
                        PlayerAttrMenu.Close();
                    // 分类残留复位（2026-08-12）：关背包后 CurrentTab 可能残留"披挂"（清空依赖聚焦事件，
                    // 战斗主界面无聚焦事件）→ L3 误开属性菜单。轮询按页面可见性兜底清空。
                    BagTabAnnouncer.CheckLeaved();

                    // 组合解除判定：LT 与全部组合键都松开才清除（事件判定之后执行，保证依次松手不误触发）
                    if (!ltDown && comboMask == 0) _ltCombo = false;
                    _comboPrevMask = comboMask;

                    prev = st;
                    hasPrev = true;
                }
                else
                {
                    _moveRX = 0;   // 手柄断开/未接：摇杆清零，防旧值误触发接管检测（2026-08-16）
                    _moveRY = 0;
                    _moveLX = 0;
                    _moveLY = 0;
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
