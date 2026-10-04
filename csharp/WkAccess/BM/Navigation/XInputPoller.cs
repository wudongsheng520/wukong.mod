using System.Runtime.InteropServices;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM;
using WkAccess.BM.Battle;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 手柄输入轮询：直接读 XInput（绕开加载器手柄绑定的触发阈值，响应更即时）。
/// 右十字 → 交互物扫描/锁定导航；下十字 → 怪物扫描；左十字 → 地标扫描；上键长按 → 剧情导航菜单。
/// 四套按键互不冲突（2026-08-10 定稿）：长按哪个键锁定/开导航，就只有长按同一个键才能解锁/取消，
/// 解锁只停自己发起的导航（owner 判定，见 NavMenu/RouteFollower）；菜单打开期间非菜单键全部忽略（NavMenu 守卫）。
/// 双击传送定稿（08.22.5，用户"每键只管自己的传送"）：左/右/下三键松开沿判定双击（两次松开间隔 ≤400ms），
/// 双击对应键只弹"自己锁定的目标"的传送询问（左=建筑锁/右=交互锁/下=怪物锁，NavMenu.OnXxxTeleportRequest）；
/// 无对应锁时双击=两次扫描，静默不打扰。短按一律=扫描（08-21 原契约，锁定/导航中照常扫）；
/// 战斗中左/上/右全部静默透传（08.22.4 战斗窄例外已删除），下键战斗全家桶照常（扫描/锁定/双击传送）。
/// 右十字分模式：Selecting=剧情站传送询问；TeleportConfirm=切选项；Idle 短按=交互物扫描/双击=交互锁传送询问。
/// 2026-09-19 菜单按键（用户方案，含当日二改恢复并清理）：剧情菜单翻站=十字键上/下，
/// 传送询问=十字键右，重播当前项=十字键左，确认框选项=十字键左/右，长按上键=退出/返回。
/// 由来与回收：当日早些时候因第六章十字键"下"是召唤筋斗云、菜单翻站会误触，曾把菜单挑选全挪到左摇杆、
/// 十字键装聋；随后筋斗云闸门（见下）接管了招云，且闸门第一道就是"菜单/确认框开着时一律不放行招云"，
/// 误触风险消失 → 十字键按用户要求恢复原职，左摇杆那套菜单操作同日按用户要求**整段清理**（已无代码）。
/// 2026-09-19 筋斗云闸门（用户方案 A，当日三改）：第六章十字键"下"=召唤筋斗云，与 mod 的扫怪/锁怪抢同一个键 →
/// 下键现在只认"连按三下=上云/落云"（游戏那个招云动作由 A11yMod.Patches.CloudMoveGate 拦着），
/// 单击扫怪 / 长按锁怪 的手感一个字没动；锁着"还活着的怪"时双击仍是怪物传送询问
/// （靠 NavMenu.EnemyLockUsable 分流：锁的目标死了就让位给招云，不然打完一只小怪就飞不起来）。
/// 2026-09-20：左/上/右 的切棍式闸门**整体删除**（用户要求）——这三键恢复游戏原样，按一下切一下，
/// mod 既不拦也不复核播报；"非战斗连按三下才切"那套（含第 2 下起静默、ConsumeStanceGesture 领牌子）
/// 随之作废，左/上/右 的松开沿一律走原来的扫描/引导播报。
/// 2026-10-04：切棍式闸门按用户新规矩**重做**（<see cref="A11yMod.Patches.StanceSwitchGate"/>）——
/// 手柄这三键**非战斗要连按三下**才切（与下键招云同款手势）。当天先从"两下"改成了"三下"：
/// 两下正好和 mod 非战斗双击的"对应锁的传送询问"撞车（用户实测切棍式会顺带弹出传送框）。
/// 这一回轮询侧**不再是"一个字没改"**：手势进行中（已按到第 2 下）与刚切完那一瞬静默（不扫、不弹框，
/// 第 1 下照常播报），左/右双击的传送询问**压后**到手势落地再弹，第三下到了就整条作废。
/// 单击照常扫描、长按照常锁/呼菜单，战斗中恢复游戏原样（短按即切）。
/// 下键招云闸门**不受影响**：仍然只认"连按三下=上云/落云"，牌子由 ConsumeCloudPress 领。
/// LT 已无独立 mod 功能（2026-08-21 交互物扫描/导航迁至右十字，LT 留给战斗组合键），
/// 只保留组合静默：LT+任意键两键组合（定身术 LT+X、法术/技能 LT+方向/A/B/Y 等）
/// 同时按住期间 mod 全部静默透传（战斗零干扰）。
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
    const byte LT_THRESHOLD = 40;   // 0-255，轻按即触发（仅组合静默判定用）
    const long LONG_PRESS_MS = 500;   // 长按阈值（打开/退出导航菜单、锁定）
    const long DOUBLE_PRESS_MS = 400;   // 双击阈值（两次松开间隔 ≤400ms=双击：对应锁的传送询问，08.22.5）
    const long ARM_WINDOW_MS = 900;   // 战斗防误触：武装有效窗口（2026-09-01）
    const long L3_DOUBLE_MS = 500;   // 左摇杆双击窗口（2026-09-16：导航中双击=主动重询路线）

    static volatile Thread? _thread;
    static volatile bool _running;
    static long _leftDownAt;
    static bool _leftLongFired;
    static long _leftReleasedAt;   // 左键最近一次有效松开时刻（双击判定用，08.22.5）
    static long _downDownAt;
    static bool _downLongFired;
    static long _downReleasedAt;   // 下键最近一次有效松开时刻（双击判定用，08.22.5）
    static long _rightDownAt;
    static bool _rightLongFired;
    static long _rightReleasedAt;   // 右键最近一次有效松开时刻（双击判定用，08.22.5）
    static long _upDownAt;
    static bool _upLongFired;
    /// <summary>左摇杆（L3）第一次按下时刻（2026-09-16）：导航中用于双击判定，0=无待判定。</summary>
    static long _l3FirstPressAt;

    // ── 棍式三连手势的轮询侧配合（2026-10-04，见 A11yMod.Patches.StanceSwitchGate）──
    // 非战斗连按三下 左/上/右 = 切棍式。手势进行中与刚切完那一下：不扫、不播报；
    // 左/右双击本该立刻弹的"对应锁的传送询问"压后到这里，第三下（切棍式）到了就作废。
    /// <summary>被压后的"建筑传送询问"时刻（0=没有挂起）。</summary>
    static int _leftInquiryPendingAt;
    /// <summary>被压后的"交互锁传送询问"时刻（0=没有挂起）。</summary>
    static int _rightInquiryPendingAt;
    /// <summary>压后多久还不来第三下，就照旧弹询问（与闸门连按窗口同档）。</summary>
    const int STANCE_DEFER_MS = 400;
    /// <summary>刚切完棍式之后多久内，十字键那一下算"切棍式那下"（不扫、不播报）。</summary>
    const int STANCE_SILENCE_MS = 200;

    // 战斗防误触（2026-09-01）：左/上/右三键战斗中第一次短按只"武装"（静默），
    // 第二次短按(双击)=扫描/方向，紧跟的长按(短+长)=锁定/呼菜单。
    static long _leftArmedAt;   // 左键武装时刻（0=未武装）
    static long _rightArmedAt;  // 右键武装时刻
    static long _upArmedAt;     // 上键武装时刻
    static long _leftDoubleAt;   // 左键双击时刻（供三击判定，0=未双击）
    static long _rightDoubleAt;  // 右键双击时刻
    /// <summary>LT+任意键两键组合（定身术 LT+X、法术/技能 LT+方向/A/B/Y 等）：LT 与任一组合键同时按住期间 mod 全部静默透传，避免播报干扰战斗。
    /// 2026-08-21：LT 本身的 mod 功能（交互物扫描/锁定导航）已迁到右十字，LT 只保留这个组合静默判定。</summary>
    static bool _ltCombo;
    /// <summary>上一帧组合键位掩码（dpUp=1/dpDown=2/dpLeft=4/dpRight=8/A=0x10/B=0x20/X=0x40/Y=0x80）。</summary>
    static ushort _comboPrevMask;
    /// <summary>锁定目标巡检节拍（每 15 帧 ≈500ms 查四个锁定槽：死亡/被交互自动解锁）。</summary>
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
                    // 输入型页面（菜单/背包/设置等）打开时：不拦截任何按键，全部透传给游戏
                    bool inputBlocked = EnvironmentScanSpeaker.IsInputPageBlocked();

                    // 剧情菜单只能在战斗主界面使用：输入型页面打开（背包/修行/设置等）→ 自动退出菜单（2026-08-11）
                    if (NavMenu.CurrentMode == NavMenu.Mode.Selecting && inputBlocked)
                        FThreading.RunOnGameThread(NavMenu.ExitMenuOnUiOpen);

                    // ── 按键状态 ──
                    // LT：mod 已无独立功能（交互物扫描/导航迁至右十字），只参与组合静默判定——
                    // LT+任意键两键组合（定身术 LT+X、法术/技能 LT+方向/A/B/Y 等）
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

                    // 输入页面内按住不计长按时长（2026-08-11 修复）：上键按下沿原先带 inputBlocked
                    // 守卫，背包里按下时时间点不记录 → 关背包松手时误按"很久以前"计时 → 长按误触发
                    // （如误呼剧情菜单）。现在按下沿无条件记录，且输入页面内按住期间持续刷新时间点
                    // ——离开输入页面后，长按时长从"离开那一刻"重新起算。
                    if (inputBlocked)
                    {
                        if (dpDown) _downDownAt = Environment.TickCount;
                        if (dpLeft) _leftDownAt = Environment.TickCount;
                        if (dpRight) _rightDownAt = Environment.TickCount;
                        if (dpUp) _upDownAt = Environment.TickCount;
                    }

                    // ── 战斗闸门（2026-08-21，同日扩展覆盖小怪战）：战斗中（Boss/头目/小怪）
                    // 左/上/右 全部静默透传（右键的交互物扫描/锁定与传送菜单同门禁），
                    // 只保留下键（怪物扫描 + 锁定导航 + 双击传送）与 X 键（战斗状态查询）。
                    // 进入时 NavMenu.OnCombatStarted 只退菜单；锁与导航保留，由 RouteFollower
                    // 看到本闸自行暂停静音，脱战自动续上（2026-08-22 用户需求）。
                    // 08.22.5：08.22.4 战斗窄例外（战中锁怪→右键短按=怪物传送询问）已删除——
                    // 战斗中下键本就不静默，锁怪后直接双击下键弹怪物传送询问，战里战外同一套规矩。
                    // 08.22.6（用户实测修正）：战斗中传送询问框打开时，长按上键（退出）临时解禁，
                    // mod 自己的菜单键归 mod；框一关（确认/取消/退出任一）立即恢复战斗静默。
                    // 2026-09-19 二改：框里的确认/取消选项归十字键左/右（当日早些时候曾改左摇杆，已清理）；
                    // 十字键左/右在框里不看战斗闸门——只要确认框开着就能选，战斗中同理
                    // （右十字的传送询问入口下面带 combatConfirmOpen 例外，左十字同理）。
                    bool combatGate = CombatGate.IsActive;
                    bool combatConfirmOpen = combatGate && NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm;

                    // 下十字：长按锁定怪物并导航（2026-08-17 起，原仅追踪播报），短按怪物扫描
                    // （菜单里=下一站，2026-09-19 二改恢复；招云已由筋斗云闸门接管，菜单里不会误触）
                    bool dpDownWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_DOWN) != 0;
                    if (dpDown && !dpDownWas)
                    {
                        _downDownAt = Environment.TickCount;
                        _downLongFired = false;
                    }
                    if (dpDown && !_downLongFired && !_ltCombo && !inputBlocked && NavMenu.CurrentMode != NavMenu.Mode.Selecting
                        && NavMenu.CurrentMode != NavMenu.Mode.TeleportConfirm   // 2026-08-23：传送确认中不锁怪（补防，对齐左/右长按防护）
                        && !PlayerAttrMenu.IsOpen && Environment.TickCount - _downDownAt >= LONG_PRESS_MS)
                    {
                        _downLongFired = true;
                        A11yLog.Debug("[XInputPoller] 下十字长按（怪物锁定）");
                        FThreading.RunOnGameThread(NavMenu.OnDownLongPress);
                    }
                    if (!dpDown && dpDownWas)
                    {
                        // 下键松开沿分发（08.22.5 增双击）：Idle+已锁怪物+两次松开间隔≤400ms → 怪物传送询问；
                        // 否则单击：剧情菜单 → 下一站（2026-09-19 二改恢复）；传送确认中 → 忽略（防翻站）；怪物已锁定 → 播报锁定目标；Idle → 怪物循环扫描
                        // 属性菜单打开时下键只属于属性菜单（松开沿不扫怪，2026-08-11 修复双触发）
                        // 战斗下键不静默（08-21 定稿）→ 双击判定同战斗外，战里战外同一套传送规矩
                        long nowRel = Environment.TickCount;
                        // 双击下键（2026-09-19 改A方案，三改维持）：锁着"还活着的怪" → 怪物传送询问
                        // （用户 2026-09-19 选的方案 A：这条不改，所以锁怪时三击招云也会被第 2 下弹框挡掉）；
                        // 没有可用的怪锁 → 双击只是"连按三下手势"的前半截，由 CloudMoveGate 拦着，
                        // 满三下那一下才放行招云/落云（见下面的 ConsumeCloudPress）
                        bool downDouble = !_ltCombo && !_downLongFired && !inputBlocked && !PlayerAttrMenu.IsOpen
                                          && NavMenu.CurrentMode == NavMenu.Mode.Idle && NavMenu.EnemyLockUsable
                                          && _downReleasedAt != 0 && nowRel - _downReleasedAt <= DOUBLE_PRESS_MS;
                        // 长按/组合/输入页/菜单/属性页里的松开不参与双击计时（防跨场景误判：长按锁定后紧接单击）
                        if (_downLongFired || _ltCombo || inputBlocked || PlayerAttrMenu.IsOpen || NavMenu.CurrentMode != NavMenu.Mode.Idle)
                            _downReleasedAt = 0;
                        else
                            _downReleasedAt = nowRel;
                        if (!_ltCombo && !_downLongFired && !PlayerAttrMenu.IsOpen)
                        {
                            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                            {
                                // 2026-09-19 二改（用户要求恢复）：招云已由 CloudMoveGate 接管，
                                // 且闸门第一道就是"菜单/确认框开着时一律不招云" → 误触风险消失，下键恢复"下一站"
                                A11yLog.Debug("[XInputPoller] 下十字短按（剧情菜单：下一站）");
                                FThreading.RunOnGameThread(NavMenu.OnDown);
                            }
                            else if (downDouble)
                            {
                                A11yLog.Debug("[XInputPoller] 下十字双击（怪物传送询问）");
                                // 先取消第一下的单击播报（叮声 + 挂起的念词），再弹传送询问（2026-08-30）
                                FThreading.RunOnGameThread(() =>
                                {
                                    EnvironmentScanSpeaker.CancelCurrentScan();
                                    NavMenu.OnEnemyTeleportRequest();
                                });
                            }
                            else if (A11yMod.Patches.CloudMoveGate.ConsumeCloudPress(out bool isCloudFire))
                            {
                                // 连按招云手势（2026-09-19 三改）：云那边已放行/已拦下，这里只掐掉扫怪播报。
                                // 中间那下（第 2 下）**不掐**前一下的播报——用户定的是"只听第 1 下的扫怪 +
                                // 最后一下的上云/落云"，中间那下就掐会把第 1 下掐成半声叮、什么都听不见；
                                // 招云那下（第 3 下）才顺带取消挂起的叮声/念词（承接 2026-08-30 的写法）。
                                A11yLog.Debug($"[XInputPoller] 下十字连按招云（第{(isCloudFire ? "3" : "2")}下）：跳过本次扫怪");
                                if (isCloudFire)
                                    FThreading.RunOnGameThread(EnvironmentScanSpeaker.CancelCurrentScan);
                            }
                            else if (NavMenu.CurrentMode != NavMenu.Mode.TeleportConfirm && NavMenu.IsEnemyLocked && !inputBlocked)
                            {
                                FThreading.RunOnGameThread(NavMenu.SpeakEnemyLocked);
                            }
                            else if (!inputBlocked && NavMenu.CurrentMode != NavMenu.Mode.TeleportConfirm)
                            {
                                A11yLog.Debug($"[XInputPoller] 下十字触发 (buttons=0x{st.Gamepad.wButtons:X4})");
                                FThreading.RunOnGameThread(() => EnvironmentScanSpeaker.OnEnemyScanKey());
                            }
                        }
                        _downLongFired = false;
                    }

                    // 左十字：长按锁定建筑并导航，短按扫建筑（锁定与否都可扫）；传送确认中左短按=切"取消"、长按忽略
                    bool dpLeftWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_LEFT) != 0;
                    if (dpLeft && !dpLeftWas)
                    {
                        _leftDownAt = Environment.TickCount;
                        _leftLongFired = false;
                    }
                    // 战斗防误触：战斗中长按需先"武装"（前面刚短按过一次）
                    bool leftCombatArmed = combatGate && _leftArmedAt != 0 && Environment.TickCount - _leftArmedAt <= ARM_WINDOW_MS;
                    if (dpLeft && !_leftLongFired && !_ltCombo && !inputBlocked && (!combatGate || leftCombatArmed) && NavMenu.CurrentMode != NavMenu.Mode.Selecting
                        && NavMenu.CurrentMode != NavMenu.Mode.TeleportConfirm && Environment.TickCount - _leftDownAt >= LONG_PRESS_MS)
                    {
                        _leftLongFired = true;
                        _leftArmedAt = 0;   // 武装已消费
                        A11yLog.Debug("[XInputPoller] 左十字长按（建筑锁定）");
                        FThreading.RunOnGameThread(NavMenu.OnLeftLongPress);
                    }
                    if (!dpLeft && dpLeftWas)
                    {
                        // ── 战斗防误触拦截（2026-09-01）：Idle+战斗中+非传送确认框 ──
                        // 第一次短按=武装（静默），第二次短按(双击)=建筑扫描
                        bool leftCombatIdle = combatGate && !combatConfirmOpen && NavMenu.CurrentMode == NavMenu.Mode.Idle
                                              && !inputBlocked && !_ltCombo && !_leftLongFired;
                        if (leftCombatIdle)
                        {
                            long nowCombatL = Environment.TickCount;
                            // 三击：已锁建筑 → 传送询问（先取消双击触发的扫描）
                            if (_leftDoubleAt != 0 && nowCombatL - _leftDoubleAt <= DOUBLE_PRESS_MS && NavMenu.IsLandmarkLocked)
                            {
                                _leftDoubleAt = 0;
                                _leftArmedAt = 0;
                                A11yLog.Debug("[XInputPoller] 左十字三击（战斗建筑锁传送询问）");
                                FThreading.RunOnGameThread(() =>
                                {
                                    EnvironmentScanSpeaker.CancelCurrentScan();
                                    NavMenu.OnLandmarkTeleportRequest();
                                });
                            }
                            // 双击：建筑扫描（记录双击时刻，供三击判定）
                            else if (_leftArmedAt != 0 && nowCombatL - _leftArmedAt <= ARM_WINDOW_MS)
                            {
                                _leftArmedAt = 0;
                                _leftDoubleAt = nowCombatL;
                                A11yLog.Debug("[XInputPoller] 左十字双击（战斗建筑扫描）");
                                FThreading.RunOnGameThread(NavMenu.OnShortPress);
                            }
                            // 第一次短按：只武装
                            else
                            {
                                _leftArmedAt = nowCombatL;
                                _leftDoubleAt = 0;
                                A11yLog.Debug("[XInputPoller] 左十字武装（战斗）");
                            }
                        }
                        // 左键松开沿分发（08.22.5 增双击）：Idle+已锁建筑+两次松开间隔≤400ms → 建筑传送询问；
                        // 否则单击：传送确认中左短按=切"取消"；Selecting=重播当前站；其余=建筑扫描（锁定与否都可扫）
                        // 08.22.6：战斗中传送询问框打开时左键解禁（只切选项，框关闭即恢复静默）
                        long nowRelL = Environment.TickCount;
                        bool leftDouble = !_ltCombo && !_leftLongFired && !inputBlocked && !combatGate
                                          && NavMenu.CurrentMode == NavMenu.Mode.Idle && NavMenu.IsLandmarkLocked
                                          && _leftReleasedAt != 0 && nowRelL - _leftReleasedAt <= DOUBLE_PRESS_MS;
                        // 长按/组合/输入页/战斗/菜单里的松开不参与双击计时（防跨场景误判：长按锁定后紧接单击）
                        if (_leftLongFired || _ltCombo || inputBlocked || combatGate || NavMenu.CurrentMode != NavMenu.Mode.Idle)
                            _leftReleasedAt = 0;
                        else
                            _leftReleasedAt = nowRelL;
                        if (!_ltCombo && !_leftLongFired && !inputBlocked && (!combatGate || combatConfirmOpen || NavMenu.CurrentMode == NavMenu.Mode.Selecting))
                        {
                            int nowDecL = Environment.TickCount;
                            if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
                            {
                                // 2026-09-19 二改（用户要求恢复）：十字键左=选"取消"
                                A11yLog.Debug("[XInputPoller] 左十字短按（传送确认：取消）");
                                FThreading.RunOnGameThread(() => NavMenu.OnTeleportChoiceSet(false));
                            }
                            else if (InStanceGesture(nowDecL))
                            {
                                // 2026-10-04：这一下属于"连按三下左键切棍式"手势 → 不扫建筑、不弹框。
                                // 第 2 下原本会立刻弹"建筑传送询问"，改成压后 STANCE_DEFER_MS 等第三下：
                                // 第三下到了（切棍式）→ 整条作废；没等到 → 照旧弹（见 Loop 里的到期判定）。
                                if (leftDouble && A11yMod.Patches.StanceSwitchGate.GestureOpen)
                                {
                                    _leftInquiryPendingAt = nowDecL;
                                    A11yLog.Info("[XInputPoller] 左十字双击（建筑传送询问）→ 压后等第三下");
                                }
                                else
                                {
                                    A11yLog.Debug("[XInputPoller] 左十字属于切棍式手势：跳过本次扫描");
                                }
                            }
                            else if (leftDouble)
                            {
                                A11yLog.Debug("[XInputPoller] 左十字双击（建筑传送询问）");
                                // 先取消第一下的单击播报（叮声 + 挂起的念词），再弹传送询问（2026-08-30）
                                FThreading.RunOnGameThread(() =>
                                {
                                    EnvironmentScanSpeaker.CancelCurrentScan();
                                    NavMenu.OnLandmarkTeleportRequest();
                                });
                            }
                            else
                            {
                                A11yLog.Debug("[XInputPoller] 左十字短按");
                                FThreading.RunOnGameThread(NavMenu.OnShortPress);
                            }
                        }
                        _leftLongFired = false;
                    }

                    // 右十字分模式（2026-08-21 定稿，2026-08-23 增锁定点传送，08.22.5 改双击+恢复扫描）：
                    //   ① Idle：单击=交互物扫描（08-21 原契约恢复，锁定/导航中照扫；2026-08-23 的
                    //      "已锁即弹传送询问"作废）；双击+已锁交互物=交互锁传送询问（08.22.5 用户定稿）；
                    //      长按=锁定/解锁交互物导航（承接原 LT，始终不变）。
                    //   ② Selecting（剧情菜单）：单击选中当前站并询问是否传送（2026-08-18 定稿：原双击上键改单击右键）；
                    //   ③ TeleportConfirm：单击切"确认/取消"。
                    // 长按只在 Idle 生效（菜单/传送确认中不触发锁定）——模块间按 NavMenu 模式分流，互不冲突。
                    // 守卫：输入型页面/教学/Boss 战/属性菜单忽略；战斗中右键全静默
                    // （08.22.4 战斗窄例外已删，传送怪物走双击下键，下键战斗本就不静默）。
                    {
                        bool dpRightWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_RIGHT) != 0;
                        if (dpRight && !dpRightWas)
                        {
                            _rightDownAt = Environment.TickCount;
                            _rightLongFired = false;
                        }
                        // 战斗防误触：战斗中长按需先"武装"（前面刚短按过一次）
                        bool rightCombatArmed = combatGate && _rightArmedAt != 0 && Environment.TickCount - _rightArmedAt <= ARM_WINDOW_MS;
                        if (dpRight && !_rightLongFired && !_ltCombo && !inputBlocked && (!combatGate || rightCombatArmed) && !GameState.IsTutorialMap
                            && !PlayerAttrMenu.IsOpen && NavMenu.CurrentMode == NavMenu.Mode.Idle
                            && Environment.TickCount - _rightDownAt >= LONG_PRESS_MS)
                        {
                            _rightLongFired = true;
                            _rightArmedAt = 0;   // 武装已消费
                            A11yLog.Debug("[XInputPoller] 右十字长按（交互物锁定/解锁）");
                            FThreading.RunOnGameThread(NavMenu.OnInteractLongPress);
                        }
                        if (!dpRight && dpRightWas)
                        {
                            // ── 战斗防误触拦截（2026-09-01）：Idle+战斗中+非传送确认框 ──
                            // 第一次短按=武装（静默），第二次短按(双击)=交互物扫描
                            bool rightCombatIdle = combatGate && !combatConfirmOpen && NavMenu.CurrentMode == NavMenu.Mode.Idle
                                                   && !inputBlocked && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen
                                                   && !_ltCombo && !_rightLongFired;
                            if (rightCombatIdle)
                            {
                                long nowCombatR = Environment.TickCount;
                                // 三击：已锁交互物 → 传送询问（先取消双击触发的扫描）
                                if (_rightDoubleAt != 0 && nowCombatR - _rightDoubleAt <= DOUBLE_PRESS_MS && NavMenu.IsInteractLocked)
                                {
                                    _rightDoubleAt = 0;
                                    _rightArmedAt = 0;
                                    A11yLog.Debug("[XInputPoller] 右十字三击（战斗交互锁传送询问）");
                                    FThreading.RunOnGameThread(() =>
                                    {
                                        EnvironmentScanSpeaker.CancelCurrentScan();
                                        NavMenu.OnInteractTeleportRequest();
                                    });
                                }
                                // 双击：交互物扫描（记录双击时刻，供三击判定）
                                else if (_rightArmedAt != 0 && nowCombatR - _rightArmedAt <= ARM_WINDOW_MS)
                                {
                                    _rightArmedAt = 0;
                                    _rightDoubleAt = nowCombatR;
                                    A11yLog.Debug("[XInputPoller] 右十字双击（战斗交互物扫描）");
                                    FThreading.RunOnGameThread(() => EnvironmentScanSpeaker.OnInteractScanKey());
                                }
                                // 第一次短按：只武装
                                else
                                {
                                    _rightArmedAt = nowCombatR;
                                    _rightDoubleAt = 0;
                                    A11yLog.Debug("[XInputPoller] 右十字武装（战斗）");
                                }
                            }
                            // 右键松开沿分发（08.22.5 用户定稿"每键只管自己的传送"）：
                            // 战斗/输入型页面/教学/属性菜单全静默（08.22.4 战斗窄例外已删除——战斗中
                            // 右键不再有任何口子，传送怪物走双击下键，下键战斗本就不静默）；
                            // 08.22.6：战斗中传送询问框打开时右键解禁（只切选项，框关闭即恢复静默）；
                            // Selecting=剧情站传送确认入口；TeleportConfirm=切"确认/取消"；
                            // Idle 单击=交互物扫描（08-21 原契约恢复，锁定/导航中照扫）；
                            // Idle 双击+已锁交互物=交互锁传送询问（锁空时双击=两次扫描，静默不打扰）。
                            long nowRelR = Environment.TickCount;
                            bool rightDouble = !_ltCombo && !_rightLongFired && !inputBlocked && !combatGate
                                               && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen
                                               && NavMenu.CurrentMode == NavMenu.Mode.Idle && NavMenu.IsInteractLocked
                                               && _rightReleasedAt != 0 && nowRelR - _rightReleasedAt <= DOUBLE_PRESS_MS;
                            // 长按/组合/输入页/战斗/教学/属性/菜单里的松开不参与双击计时（防跨场景误判）
                            if (_rightLongFired || _ltCombo || inputBlocked || combatGate || GameState.IsTutorialMap
                                || PlayerAttrMenu.IsOpen || NavMenu.CurrentMode != NavMenu.Mode.Idle)
                                _rightReleasedAt = 0;
                            else
                                _rightReleasedAt = nowRelR;
                            if (!_ltCombo && !_rightLongFired && !inputBlocked && (!combatGate || combatConfirmOpen || NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                                && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen)
                            {
                                if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                                {
                                    // 2026-09-19 二改（用户要求恢复）：十字键右=传送询问
                                    A11yLog.Debug("[XInputPoller] 右十字短按（剧情菜单：传送询问）");
                                    FThreading.RunOnGameThread(NavMenu.OnTeleportRequest);
                                }
                                else if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
                                {
                                    // 2026-09-19 二改（用户要求恢复）：十字键右=选"确认"
                                    A11yLog.Debug("[XInputPoller] 右十字短按（传送确认：确认）");
                                    FThreading.RunOnGameThread(() => NavMenu.OnTeleportChoiceSet(true));
                                }
                                else if (InStanceGesture(Environment.TickCount))
                                {
                                    // 2026-10-04：这一下属于"连按三下右键切棍式"手势 → 不扫、不弹框。
                                    // 第 2 下原本会立刻弹"交互锁传送询问"，改成压后等第三下；
                                    // 第三下到了（切棍式）→ 整条作废；没等到 → 照旧弹（见 Loop 里的到期判定）。
                                    if (rightDouble && A11yMod.Patches.StanceSwitchGate.GestureOpen)
                                    {
                                        _rightInquiryPendingAt = Environment.TickCount;
                                        A11yLog.Info("[XInputPoller] 右十字双击（交互锁传送询问）→ 压后等第三下");
                                    }
                                    else
                                    {
                                        A11yLog.Debug("[XInputPoller] 右十字属于切棍式手势：跳过本次扫描/复读");
                                    }
                                }
                                else if (rightDouble)
                                {
                                    A11yLog.Debug("[XInputPoller] 右十字双击（交互锁传送询问）");
                                    // 先取消第一下的单击播报（叮声 + 挂起的念词），再弹传送询问（2026-08-30）
                                    FThreading.RunOnGameThread(() =>
                                    {
                                        EnvironmentScanSpeaker.CancelCurrentScan();
                                        NavMenu.OnInteractTeleportRequest();
                                    });
                                }
                                else if (NavMenu.IsInteractLocked)
                                {
                                    // 锁定交互物时短按右键 = 复读锁定目标（到达后重新确认宝箱位置），
                                    // 不再走扫描循环（2026-08-30 方案二）。想扫别的先长按右键解锁。
                                    A11yLog.Debug("[XInputPoller] 右十字短按（锁定交互物复读）");
                                    FThreading.RunOnGameThread(NavMenu.SpeakInteractLocked);
                                }
                                else
                                {
                                    A11yLog.Debug("[XInputPoller] 右十字短按（交互物扫描）");
                                    FThreading.RunOnGameThread(() => EnvironmentScanSpeaker.OnInteractScanKey());
                                }
                            }
                            _rightLongFired = false;
                        }
                    }

                    

                    // 上键：长按 = 剧情路线菜单（NavMenu 内处理锁定/解锁）；短按 = 跟随中方向引导。
                    // 守卫：输入型页面（背包/菜单等）打开时不响应，按键透传给游戏。
                    bool dpUpWas = hasPrev && (prev.Gamepad.wButtons & BTN_DPAD_UP) != 0;

                    // ── 玩家属性菜单（L3，仅披挂页，2026-08-10）／主动重询路线（L3 双击，2026-09-16）──
                    // L3 按下沿开/关菜单（仅披挂分类生效，守卫在 PlayerAttrMenu 内）；
                    // 菜单打开时上下键按下沿逐项播报——此时披挂页 inputBlocked=true，
                    // 下方原按下沿/长按/松开沿逻辑全部被守卫跳过，与四套按键无冲突。
                    // 2026-09-16：导航中 L3 双击 = 主动向目标点重询一次路线（原三连上键方案作废，
                    //   上键短按继续专职方向引导）。只在导航中计时：非导航时 L3 行为完全不变（属性菜单）。
                    bool l3Down = (st.Gamepad.wButtons & BTN_LEFT_THUMB) != 0;
                    bool l3Was = hasPrev && (prev.Gamepad.wButtons & BTN_LEFT_THUMB) != 0;
                    if (l3Down && !l3Was && !_ltCombo)
                    {
                        bool l3Double = RouteFollower.IsFollowing && _l3FirstPressAt != 0
                                        && Environment.TickCount - _l3FirstPressAt <= L3_DOUBLE_MS;
                        if (l3Double)
                        {
                            _l3FirstPressAt = 0;
                            A11yLog.Debug("[XInputPoller] 左摇杆双击（主动重询路线）");
                            FThreading.RunOnGameThread(RouteFollower.RequestRepath);
                        }
                        else
                        {
                            _l3FirstPressAt = RouteFollower.IsFollowing ? Environment.TickCount : 0;
                            FThreading.RunOnGameThread(PlayerAttrMenu.Toggle);
                        }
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
                    // 上键长按（2026-08-22 起带战斗守卫：战斗中静默；08.22.6：传送询问框打开时解禁=退出确认框）
                    // 战斗防误触：战斗中呼菜单需先"武装"（短按+长按）
                    bool upCombatArmed = combatGate && _upArmedAt != 0 && Environment.TickCount - _upArmedAt <= ARM_WINDOW_MS;
                    if (dpUp && !_upLongFired && !_ltCombo && !inputBlocked && (!combatGate || combatConfirmOpen || upCombatArmed || NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                        && !PlayerAttrMenu.IsOpen && Environment.TickCount - _upDownAt >= LONG_PRESS_MS)
                    {
                        _upLongFired = true;
                        _upArmedAt = 0;   // 武装已消费
                        A11yLog.Debug("[XInputPoller] 上键长按（剧情导航）");
                        FThreading.RunOnGameThread(NavMenu.OnUpLongPress);
                    }
                    if (!dpUp && dpUpWas)
                    {
                        // ── 战斗防误触拦截（2026-09-01）：Idle+战斗中+非传送确认框 ──
                        // 第一次短按=武装（静默），第二次短按(双击)=方向引导
                        bool upCombatIdle = combatGate && !combatConfirmOpen && NavMenu.CurrentMode == NavMenu.Mode.Idle
                                            && !inputBlocked && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen
                                            && !_ltCombo && !_upLongFired;
                        if (upCombatIdle)
                        {
                            if (_upArmedAt != 0 && Environment.TickCount - _upArmedAt <= ARM_WINDOW_MS)
                            {
                                _upArmedAt = 0;
                                if (RouteFollower.IsFollowing)
                                {
                                    A11yLog.Debug("[XInputPoller] 上键双击（战斗导航朝向引导）");
                                    FThreading.RunOnGameThread(RouteFollower.SpeakHeadingGuide);
                                }
                            }
                            else
                            {
                                _upArmedAt = Environment.TickCount;   // 第一次短按：只武装
                                A11yLog.Debug("[XInputPoller] 上键武装（战斗）");
                            }
                        }
                        // 上键短按分发：剧情菜单 → 上一站；传送确认中 → 忽略（防翻站干扰确认）；导航中 → 方向引导；无导航静默
                        // （探墙已按用户要求移除，2026-08-10；属性菜单打开时上键只属于属性菜单）
                        if (!_ltCombo && !_upLongFired && !inputBlocked && (!combatGate || NavMenu.CurrentMode == NavMenu.Mode.Selecting) && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen)
                        {
                            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                            {
                                // 2026-09-19 二改（用户要求恢复）：十字键上=上一站（长按上仍是退出菜单，不受影响）
                                A11yLog.Debug("[XInputPoller] 上十字短按（剧情菜单：上一站）");
                                FThreading.RunOnGameThread(NavMenu.OnUp);
                            }
                            else if (NavMenu.CurrentMode != NavMenu.Mode.TeleportConfirm)
                            {
                                if (InStanceGesture(Environment.TickCount))
                                {
                                    // 2026-10-04：这一下属于"连按三下上键切棍式"手势 → 不播朝向/锁定信息
                                    // （上键双击本来只是战斗里的方向引导，这里的冲突只有"扫描/朝向播报"这一面）
                                    A11yLog.Debug("[XInputPoller] 上键属于切棍式手势：跳过本次朝向/锁定播报");
                                }
                                else
                                {
                                    // 导航中 → 路线朝向引导；没在导航（例：问不到路、接力也没落脚点）→
                                    // 播报当前锁定目标的实时方位/距离（2026-09-19 用户要求）
                                    A11yLog.Debug("[XInputPoller] 上键短按（导航朝向引导 / 锁定目标实时播报）");
                                    FThreading.RunOnGameThread(NavMenu.OnUpShortPress);
                                }
                            }
                        }
                        _upLongFired = false;
                    }

                    // A 键：剧情菜单确认锁定导航；传送确认确认最终选择（2026-08-18）
                    {
                        bool btnAWas = hasPrev && (prev.Gamepad.wButtons & BTN_A) != 0;
                        if (btnA && !btnAWas && !_ltCombo && !inputBlocked && !GameState.IsTutorialMap)
                        {
                            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
                                FThreading.RunOnGameThread(NavMenu.OnConfirm);
                            else if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
                                FThreading.RunOnGameThread(NavMenu.OnTeleportConfirm);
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
                        else if (NavMenu.CurrentMode == NavMenu.Mode.Selecting || NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
                        {
                            A11yLog.Debug("[XInputPoller] X 键忽略: 剧情菜单/传送确认打开");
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

                    // 棍式三连手势压后的传送询问（2026-10-04）：等够 STANCE_DEFER_MS 且手势落地，
                    // 才照旧弹"传送到那个锁"的询问；这一串其实是切棍式（第三下到了）→ 直接作废。
                    // 必须在游戏线程外判、在游戏线程弹（与原先"立刻弹"那条同样的调用方式）。
                    if (_leftInquiryPendingAt != 0)
                    {
                        int stL = PendingInquiryState(_leftInquiryPendingAt, Environment.TickCount);
                        if (stL != 0)
                        {
                            _leftInquiryPendingAt = 0;
                            if (stL == 2 && !combatGate && NavMenu.CurrentMode == NavMenu.Mode.Idle
                                && NavMenu.IsLandmarkLocked && !inputBlocked)
                            {
                                A11yLog.Info("[XInputPoller] 左十字双击（建筑传送询问：等过第三下后弹出）");
                                FThreading.RunOnGameThread(() =>
                                {
                                    EnvironmentScanSpeaker.CancelCurrentScan();
                                    NavMenu.OnLandmarkTeleportRequest();
                                });
                            }
                            else if (stL == 1)
                            {
                                A11yLog.Info("[XInputPoller] 左十字双击的传送询问作废（这一串是切棍式手势）");
                            }
                        }
                    }
                    if (_rightInquiryPendingAt != 0)
                    {
                        int stR = PendingInquiryState(_rightInquiryPendingAt, Environment.TickCount);
                        if (stR != 0)
                        {
                            _rightInquiryPendingAt = 0;
                            if (stR == 2 && !combatGate && NavMenu.CurrentMode == NavMenu.Mode.Idle
                                && NavMenu.IsInteractLocked && !inputBlocked && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen)
                            {
                                A11yLog.Info("[XInputPoller] 右十字双击（交互锁传送询问：等过第三下后弹出）");
                                FThreading.RunOnGameThread(() =>
                                {
                                    EnvironmentScanSpeaker.CancelCurrentScan();
                                    NavMenu.OnInteractTeleportRequest();
                                });
                            }
                            else if (stR == 1)
                            {
                                A11yLog.Info("[XInputPoller] 右十字双击的传送询问作废（这一串是切棍式手势）");
                            }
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
                        (BagTabAnnouncer.CurrentTabType != ERoleUIType.Equip || !GameState.IsPageOpen((int)EnPageID.EquipMain)))
                        PlayerAttrMenu.Close();
                    // 一级页签轮询播报（2026-08-29 方案 B）：CheckLeaved 已并入 Poll。
                    // 必须无条件调用（不加"背包页打开才调"的守卫）——关背包后的基线复位靠 Poll
                    // 第一段兜底，加守卫则基线不复位，再开背包同分类不播报（老师方案验证清单第 4 条）。
                    FThreading.RunOnGameThread(BagTabAnnouncer.Poll);

                    // 行囊二级分类播报（2026-08-29 提速）：33ms 高频轮询切分类立即报。
                    // 原挂 SceneMonitor.OnTick（1~2s 周期），实测切页后约 1s 才报——搬到这里，
                    // 有 UE 互操作必须 RunOnGameThread 包住（与上方 NavMenu/PlayerAttrMenu 同款）。
                    FThreading.RunOnGameThread(BagSubTabAnnouncer.Poll);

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

    /// <summary>这一下十字键（松开）是不是落在"连按三下切棍式"手势里 → 是就静默（不扫、不播报）。
    /// 手势进行中（已按到第 2 下）与刚切完那一下都算；第 1 下不算——照常播报，
    /// 与下键招云"只听第 1 下的扫怪结果 + 最后一下"同款口径。</summary>
    static bool InStanceGesture(int now)
    {
        try
        {
            if (A11yMod.Patches.StanceSwitchGate.GestureOpen) return true;
            int sw = A11yMod.Patches.StanceSwitchGate.LastSwitchTick;
            return sw != 0 && unchecked(now - sw) <= STANCE_SILENCE_MS;
        }
        catch { return false; }   // 读不到闸门状态就当没手势（宁可照旧播报，也不静默用户的操作）
    }

    /// <summary>被压后的传送询问到期判定：0=再等等，1=作废（这一串其实是切棍式），2=可以弹了。</summary>
    static int PendingInquiryState(int pendingAt, int now)
    {
        try
        {
            int sw = A11yMod.Patches.StanceSwitchGate.LastSwitchTick;
            if (sw != 0 && unchecked(sw - pendingAt) > 0) return 1;   // 压下之后真切了棍式 → 这次询问作废
            if (unchecked(now - pendingAt) >= STANCE_DEFER_MS && !A11yMod.Patches.StanceSwitchGate.GestureOpen) return 2;
        }
        catch { return 2; }   // 读不到闸门状态就当没手势，照旧弹（不吞用户的操作）
        return 0;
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
