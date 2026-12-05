using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘键位的回调实现（2026-10-03 用户键位表）。
///
/// <para><b>注册一律写在 <see cref="KeyBindings"/></b>（全项目唯一一处 <c>RegisterKeyBind</c>），
/// 本类只负责"按下之后干什么"，以及"什么时候装作没听见"。</para>
///
/// <para><b>守卫口径与手柄那套一致</b>（用户听感上两套输入不该有两套规矩）：
/// ①非游戏内（主菜单/加载）静默；②教学序章地图静默；③背包/设置/修行等输入型页面打开时静默
/// （页面里方向键和字母键都可能属于游戏，扫描/播报插进去只会抢播报）；
/// ④mod 自己的门（设置菜单/复查门/剧情菜单）开着时，除了门内那几个键一律静默
/// —— 这条抄的是手柄的"菜单打开期间非菜单键全部忽略"。</para>
///
/// <para><b>战斗中不再静默</b>（2026-10-07 盲人玩家反馈："移除战斗状态对……扫描建筑和交互物的限制"）：
/// 原先这里照手柄口径把建筑扫描（U）与交互物扫描（O）在战斗中挡掉（<c>CombatSilent</c>），
/// 现在整条删除——战斗里 O/U 与 I 一样照扫，与手柄"短按即扫"新口径对齐。
/// 战斗状态本身（<see cref="global::WkAccess.BM.Battle.CombatGate"/>）仍在跑，它只用来认 Boss 等，
/// 不再用来挡按键。</para>
/// </summary>
internal static class KeyboardHotkeys
{
    // ── 守卫 ────────────────────────────────────────────────

    /// <summary>键盘动作留一行 Info（2026-10-03 诊断）。为什么值得花这一行：
    /// 日志文件的最低级别是 Info（<c>ModMain</c> 里 <c>A11yLog.Init(fileMinLevel: Info)</c>），
    /// 用户报"按了没反应"时，日志里一眼就能分出三种情形 ——
    /// ①<b>没有这一行</b>：键根本没到 mod（加载器没注册上、或焦点不在游戏窗口）；
    /// ②<b>有这一行、后面跟着"忽略"那一行</b>：键到了，但被守卫挡了（守卫理由同样是 Info）；
    /// ③<b>有这一行、后面跟着动作日志</b>：正常执行。
    /// 扫描键不在这里留（那三条由 <c>EnvironmentScanSpeaker.ScanOnce</c> 统一留，还带"手柄/键盘"字样）。</summary>
    static void Fire(string what) => A11yLog.Info($"[键位] {what}");

    /// <summary>mod 自己的门有没有开着（设置菜单 / 复查门 / 剧情菜单 / 传送确认框）。</summary>
    static bool ModDoorOpen => SettingsMenu.IsOpen || ReviewMode.IsOpen || NavMenu.CurrentMode != NavMenu.Mode.Idle;

    /// <summary>世界类按键的通用守卫（扫描/朝向/血量/状态一个口径）。
    /// 返回 false = 这次按键静默，交给游戏，mod 不出声。</summary>
    static bool WorldKeyOk(string tag)
    {
        if (!GameState.IsInGame) { A11yLog.Info($"[键位] {tag} 忽略: 非游戏内"); return false; }
        if (GameState.IsTutorialMap) { A11yLog.Info($"[键位] {tag} 忽略: 教学序章地图"); return false; }
        if (EnvironmentScanSpeaker.IsInputPageBlocked())
        {
            A11yLog.Info($"[键位] {tag} 忽略: 输入型页面 ({string.Join(",", GameState.VisiblePages)})");
            return false;
        }
        if (ModDoorOpen) { A11yLog.Info($"[键位] {tag} 忽略: mod 的门开着"); return false; }
        return true;
    }

    // ── 三类扫描（正向；反向由 Shift + 同一个键进来）────────────
    // 2026-10-07：原先 O/U 各有一道 CombatSilent（战斗中静默）闸，按盲人玩家反馈整条删除；
    // 想恢复就照 git 历史里这一版的前一版把那两行加回来（方法名 CombatSilent）。

    /// <summary>O：可交互物正向扫描（宝箱/采集物/NPC，近→远循环）。</summary>
    public static void InteractScan()
    {
        if (!WorldKeyOk("O 交互物扫描")) return;
        EnvironmentScanSpeaker.OnInteractScanKey(fromKeyboard: true);
    }

    /// <summary>U：建筑正向扫描（土地庙/打坐点/剧情建筑）。</summary>
    public static void BuildingScan()
    {
        if (!WorldKeyOk("U 建筑扫描")) return;
        EnvironmentScanSpeaker.OnBuildingScanKey(fromKeyboard: true);
    }

    /// <summary>I：怪物正向扫描（含 Boss；战斗中照常，同手柄下键）。</summary>
    public static void EnemyScan()
    {
        if (!WorldKeyOk("I 怪物扫描")) return;
        EnvironmentScanSpeaker.OnEnemyScanKey(fromKeyboard: true);
    }

    // ── 三类扫描的反向（Shift + 同一个键）：往回翻上一个念过的目标 ──

    /// <summary>Shift+O：可交互物反向扫描（往回翻）。</summary>
    public static void InteractScanBack()
    {
        if (!WorldKeyOk("Shift+O 交互物反向扫描")) return;
        EnvironmentScanSpeaker.OnInteractScanKeyBack(fromKeyboard: true);
    }

    /// <summary>Shift+U：建筑反向扫描（往回翻）。</summary>
    public static void BuildingScanBack()
    {
        if (!WorldKeyOk("Shift+U 建筑反向扫描")) return;
        EnvironmentScanSpeaker.OnBuildingScanKeyBack(fromKeyboard: true);
    }

    /// <summary>Shift+I：怪物反向扫描（往回翻）。</summary>
    public static void EnemyScanBack()
    {
        if (!WorldKeyOk("Shift+I 怪物反向扫描")) return;
        EnvironmentScanSpeaker.OnEnemyScanKeyBack(fromKeyboard: true);
    }

    // ── 锁定目标的即时播报 ──────────────────────────────────

    /// <summary>\：报**声呐信标此刻指的那个点**（等价手柄短按上键，2026-10-24 起；原来是"报锁定目标方位"）。
    /// 导航中念「右前，14米」——与耳朵里那声"叮"同一个点、同一个数；声呐没信号时退回「前，距离约86米」；
    /// 没在导航时报锁定目标的实时方位距离。三级回退都在 <see cref="NavMenu.OnUpShortPress"/> 那一处。</summary>
    public static void SpeakBeaconHeading()
    {
        Fire("\\ 声呐方位");
        if (!WorldKeyOk("\\ 声呐方位")) return;
        NavMenu.OnUpShortPress();
    }

    /// <summary>]：报**下一个节点的方位 + 沿路线还要走多少**（2026-10-24 从 `\` 挪过来，用户原话
    /// 「移动到】键，就是键盘上反斜杠左边的那个键」）。念「前，距离约86米」，不含声呐——
    /// 声呐那个还在 `\` 上，两条各管各的，都能在「键位设置」里改。</summary>
    public static void SpeakNextNode()
    {
        Fire("] 节点方位");
        if (!WorldKeyOk("] 节点方位")) return;
        NavMenu.OnNextNodeKey();
    }

    /// <summary>Y：播报锁定目标的血量（口径与 <c>NavMenu.SpeakTarget</c> 那条实时播报一字不差）。
    /// <b>2026-10-15 由 <c>G</c> 挪过来</b>：玩家反馈按 <c>G</c> 会同时"召唤筋斗云"
    /// （解包实锤 <c>IMC_Ride</c> 里 <c>G</c> = <c>IA_B1RideMount</c> = 上/下坐骑）；
    /// <c>Y</c> 在游戏世界里没被绑过，界面里那条 <c>IA_GSUITips</c>（提示）由这里的
    /// <see cref="WorldKeyOk"/> 挡在输入型页面之外。键位本身玩家仍可自定义。</summary>
    public static void SpeakLockVitals()
    {
        Fire("Y 锁定目标血量");
        if (!WorldKeyOk("Y 锁定目标血量")) return;
        NavMenu.SpeakLockVitals();
    }

    /// <summary>H：播报玩家自身状态（血量/蓝量/棍势/葫芦剩余，与手柄那一下同一段实现与守卫：
    /// 类型二手柄是 X（交互键）、类型一手柄是 RB（疾奔键短按），2026-10-06 起）。
    /// <para>交互守卫不套：H 不是游戏的交互键（键盘交互是 E）。原来套着是当初它跟手柄 X 共用
    /// 那一段时留下的；用户 2026-10-06 定口径"交互静默只跟交互键走"，键盘这边随之松开
    /// ——站在宝箱跟前按 H 现在也念状态。</para>
    /// <para><b>2026-10-13 起 H 这个物理键上还有一条 Shift+H</b>（气力/神力，见
    /// <see cref="SpeakStaminaEnergy"/>）：本条的出厂要求因此明写 <c>shift: Req.No</c>
    /// （<c>KeyBindings</c> 那份登记注释里解释了为什么必须写），
    /// <b>按着 Shift（疾跑）时按 H 念的是气力/神力</b>，裸按 H 一字未变。</para></summary>
    public static void SpeakSelfStatus()
    {
        Fire("H 自身状态");
        if (!WorldKeyOk("H 自身状态")) return;
        BattleSpeaker.OnStatusKeyShortPress(isInteractKey: false);
    }

    /// <summary>Shift+H：询问一次气力与神力（百分比，"气力45%，神力80%"）——手柄那两下的键盘等价键
    /// （2026-10-13 用户要求的"新热键"，手柄是双击 X / 双击 RB）。
    /// <b>当天先给的 P，同日按用户要求改到 Shift+H</b>（原话："这个按键和游戏的拍照按键冲突了，
    /// 玩家建议改到 shift+h"；P 在 <c>_DS</c>/<c>_MH</c> 两组 IMC 变体里正是拍照键）。
    /// 守卫与 <see cref="SpeakSelfStatus"/> 完全同一套（<see cref="WorldKeyOk"/>）；
    /// 不是游戏的交互键，所以不套交互守卫。神力上限为 0（还没解锁变身/精魄那类能力）时那一段不念，
    /// 只念气力。</summary>
    public static void SpeakStaminaEnergy()
    {
        Fire("Shift+H 气力神力");
        if (!WorldKeyOk("Shift+H 气力神力")) return;
        BattleSpeaker.OnStaminaEnergyKeyShortPress(isInteractKey: false);
    }

    /// <summary>Alt+H：询问一次化身元气与法宝元气（百分比，"化身元气50%，法宝元气30%"）——手柄那三下的
    /// 键盘等价键（2026-11-12 用户要求的新热键：类型二三连 X / 类型一三连 RB）。
    /// <para>只念数字：不加冒号、不念"满了/还差多少"（用户原话"只播报数值类型就行，不用加那些提示"）。
    /// 上限为 0（没精魄/没法宝/新手刚开档）时念 0%，<b>不像神力那样省略那一段</b>
    /// （两条池子的差别见 <see cref="global::WkAccess.BM.Battle.BattleStatusReader.ReadVigorFabao"/> 的注释）。</para>
    /// <para>守卫与 <see cref="SpeakStaminaEnergy"/> 完全同一套（<see cref="WorldKeyOk"/>）；
    /// 不是游戏的交互键，所以不套交互守卫。</para></summary>
    public static void SpeakVigorFabao()
    {
        Fire("Alt+H 元气");
        if (!WorldKeyOk("Alt+H 元气")) return;
        BattleSpeaker.OnVigorFabaoKeyShortPress(isInteractKey: false);
    }

    /// <summary>F1：念当前画面帧率（2026-11-28 用户要求：「加一个按 F1 播报当前画面帧率就可以」）。
    /// 取数与算法全在 <see cref="FpsSpeaker"/>：游戏每帧给的 <c>DeltaTime</c> 攒满半秒算一次，
    /// 按 F1 时拿当前这段（或上一次快照）开口。
    /// <para>守卫只有一道：<b>游戏窗口不在前台就不念</b>（后台是游戏自己降频的不实读数，念了误导人）。
    /// 故意<b>不</b>套 <see cref="WorldKeyOk"/>：主菜单、加载屏、背包里问"现在多少帧"都该答得上来，
    /// 帧率也不像扫描/锁定那样需要"在游戏里"才有意义。</para></summary>
    public static void SpeakFps()
    {
        Fire("F1 帧率");
        if (!GameWindow.IsForeground()) { A11yLog.Info("[键位] F1 帧率 忽略: 游戏窗口不在前台"); return; }
        FpsSpeaker.SpeakCurrent();
    }

    /// <summary>Shift+F1：念 CPU/GPU 的占用与温度（2026-11-28 用户要求：「把这个功能放到 shift+f1 里面，
    /// 按下这个组合键后，就会播报当前cpu的占用/温度和gpu的占用/温度」）。
    /// 取数与念法全在 <see cref="HardwareSpeaker"/>；四项数据的出处与限制见那个类注释
    /// （CPU 占用 = 内核 <c>GetSystemTimes</c>、CPU 温度 = 系统热区计数器、GPU = NVML）。
    /// <para>守卫与 <see cref="SpeakFps"/> 同款：**游戏窗口不在前台就不念**（人在别的窗口打字时
    /// <c>GetAsyncKeyState</c> 照样能收到 Shift+F1，念了就是打搅）；同样不套 <see cref="WorldKeyOk"/>
    /// ——硬件读数和"在不在世界里"无关，背包/设置页里问一句也该答得上来。</para>
    /// <para>念之前要等 <see cref="HardwareSpeaker"/> 那半秒的 CPU 采样窗口，所以按下后约半秒才出声，不是卡了。</para></summary>
    public static void SpeakHardware()
    {
        Fire("Shift+F1 硬件状态");
        if (!GameWindow.IsForeground()) { A11yLog.Info("[键位] Shift+F1 硬件状态 忽略: 游戏窗口不在前台"); return; }
        HardwareSpeaker.SpeakCurrent();
    }

    /// <summary>Alt+F1：实时帧率播报开/关（2026-11-29 用户要求：「长按 f1 可以开启实时帧率播报，
    /// 每 1 秒播报一次当前帧率」→「改成 alt+f1 吧」，改为**按一下就切换**，不要长按）。
    /// <para>开启时念「实时帧率监测开启」，之后每秒念一个整数（那一秒过了多少帧）；再按一下念
    /// 「实时帧率监测关闭」。网格、计数、范围闸全在 <see cref="FpsSpeaker"/>：**只在战斗主界面念**，
    /// 菜单/CG 里静默但开关不停。</para>
    /// <para>守卫：游戏窗口不在前台由 <c>KeyboardPoller</c> 统一挡掉（那一层已经判过），
    /// 这里不重复。开关句与每秒的数字都走"绝对优先"（`interrupt` + `bypassBannerHold`），
    /// 与 F1 / Shift+F1 那两条的"问一句才答"不是一回事。</para></summary>
    public static void ToggleRealtimeFps()
    {
        Fire("Alt+F1 实时帧率播报");
        bool on = !FpsSpeaker.Realtime;
        FpsSpeaker.Realtime = on;
        A11yTolk.Speak(on ? "实时帧率监测开启" : "实时帧率监测关闭",
                       interrupt: true, bypassBannerHold: true);
    }

    /// <summary>F4：性能录制开 / 关（2026-11-29 用户需求：「按下某个按钮后就开始不断收集 MOD 在游戏里的帧率
    /// 和 CPU/GPU 的占用和温度，等我再次按下这个键就停止，然后生成一个文件拿给你评估」）。
    /// <para>开：念「性能录制开始」，之后每秒往 <c>WkAccess.perf-&lt;时间戳&gt;.csv</c> 落一行；
    /// 关：落盘 + 念一句汇总（录了几秒、平均、最低）。一秒一行怎么算、硬件从哪读、
    /// 为什么不是轮询，全在 <see cref="PerfRecorder"/> 的类注释里。</para>
    /// <para>与 F1 / Shift+F1 / Alt+F1 不抢键（那三条在 F1 上，这条是**裸 F4**）；
    /// F4 上原来挂着"主线串链"菜单，同日挪到 <c>Ctrl+F4</c> / <c>Ctrl+Shift+F4</c>
    /// （都是调试版才有的键，稳定包一个都没有）。**这个物理键上的四组修饰键**现在是：
    /// 裸 <c>F4</c> 开/关录制、<c>Shift+F4</c> 清理录制文件（2026-12-05 加）、<c>Ctrl+F4</c> 串链菜单、
    /// <c>Ctrl+Shift+F4</c> 停串链——四条都把三个修饰键写死，SelfCheck 的遮蔽检查会验。</para>
    /// <para>不套 <c>WorldKeyOk</c>：录不录和在不在世界里无关，进背包/土地庙也照录
    /// （那一格会在 CSV 的 <c>note</c> 列标出来）。</para></summary>
#if !WKA_STABLE
    public static void TogglePerfRecord()
    {
        Fire("F4 性能录制");
        PerfRecorder.Toggle();
    }

    /// <summary>Shift+F4：清理全部性能录制记录（2026-12-05 用户要求：「加一个 shift+f4，按下后是清理性能记录」）。
    /// 删的是 mod 目录下所有 <c>WkAccess.perf-*.csv</c>；正在录的那份会先停再删。
    /// 删几个、多大事、为什么挂在 Shift 上，全在 <see cref="PerfRecorder.ClearAll"/> 的注释里。</summary>
    public static void ClearPerfRecords()
    {
        Fire("Shift+F4 清理性能记录");
        PerfRecorder.ClearAll();
    }
#endif

    // ── 锁定 / 解锁（只有一个入口：回车）──────────────────────    // 2026-10-04 用户要求统一入口，分两步走完：
    //   ① 先加回车的三类分发（见 LockScannedTarget）；
    //   ② 当天再追加一句"那个 alt+u/i/o 不要了"→ **Alt+O/U/I 三个键连同回调一起删除**。
    // 于是键盘上锁/解锁只剩两个键：**回车**（锁/解"刚扫到的那个"，按最后一次扫描的类型分发）
    // 与 **Alt+回车**（一次全解开，见 UnlockAllLocks）。
    // 手柄那套长按（左/下/右十字）里，左/右两个字没动（回调仍在 NavMenu.OnLeftLongPress/
    // OnInteractLongPress）；**下键长按 2026-10-04 按用户要求与键盘回车同步**了——
    // 它现在整段转给 GameTargetLock.LockScannedEnemy（原生优先、锁不上退强行锁定），见那个方法。
    // 想解某一个槽、又不是刚扫到的那个：先把那一类扫一下（U/O/I）再按回车，
    // 或者直接 Alt+回车 全解。

    /// <summary>回车（世界里）：锁定"刚扫到的那个目标"——**按最后扫到的是哪一类分发**
    /// （2026-10-04 用户要求把锁定统一到回车上，原话见 <c>docs/键盘键位表-20261003.md</c> §十二）：
    /// <list type="bullet">
    /// <item>最后扫到的是<b>怪</b>（<c>I</c>）→ <see cref="GameTargetLock.LockScannedEnemy"/>：
    /// 优先走<b>游戏自己的锁定</b>（镜头锁定 + 攻击/技能跟着这个目标），锁不上自动转镜头再锁，
    /// 还是不行退到 mod 自己的<b>强行锁定</b>兜底；</item>
    /// <item>最后扫到的是<b>建筑</b>（<c>U</c>）→ <c>NavMenu.ToggleScannedBuilding</c>（强行锁定）；</item>
    /// <item>最后扫到的是<b>交互物</b>（<c>O</c>）→ <c>NavMenu.ToggleScannedInteract</c>（强行锁定）；</item>
    /// <item>这一次会话还没扫过任何东西 → 一句提示（"先按 U、I、O 扫一个目标"）。</item>
    /// </list>
    /// 分发依据是 <see cref="EnvironmentScanner.LastSpokenKind"/>（三个扫描指针步进时各自记的）。
    /// 建筑/交互物那两半的细节（"锁的是刚扫到的那个"、播报只报结果、装锁后留一行 Info）写在
    /// <c>NavMenu</c> 那一节注释里。**这是键盘上唯一的锁定键**（`Alt+O/U/I` 2026-10-04 已删，
    /// 见上面那段注释）。
    ///
    /// <para>守卫：与其它世界键同一套（非游戏内/教学图/输入型页面/mod 的门），另加两条——
    /// CG 中不响应；游戏窗口不在前台不响应（回车在别的窗口里是常用键，绝不能在那边"顺手锁个怪"）。
    /// mod 自己的门里回车仍是"确认"，分发在 <see cref="KeyBindings.OnEnterOrClearReview"/> 里排在前面。</para></summary>
    public static void LockScannedTarget()
    {
        Fire("回车 锁定刚扫到的目标");
        if (!WorldKeyOk("回车 锁定刚扫到的目标")) return;
        if (CgSpeaker.IsInCg) { A11yLog.Info("[键位] 回车 忽略: 剧情 CG 中"); return; }
        if (!GameWindow.IsForeground()) { A11yLog.Info("[键位] 回车 忽略: 游戏窗口不在前台"); return; }

        switch (EnvironmentScanner.LastSpokenKind)
        {
            case ScanKind.Enemy:
                GameTargetLock.LockScannedEnemy();
                return;
            case ScanKind.Building:
                NavMenu.ToggleScannedBuilding();
                return;
            case ScanKind.Interact:
                NavMenu.ToggleScannedInteract();
                return;
            default:
                A11yLog.Info("[键位] 回车 锁定: 这次会话还没扫过任何目标");
                A11yTolk.Speak("先按 U、I、O 扫一个目标", interrupt: true);
                return;
        }
    }

    /// <summary>Alt+Enter：解锁全部锁定目标（2026-10-03 用户键位表）。
    /// 实现在 <see cref="NavMenu.UnlockAll"/>（四个槽 + 导航归属判定都在那边，键位层不碰状态）。
    /// <para>2026-10-05 追加：<b>游戏的原生锁定也算一个</b>（用户要求"Alt+回车能解除所有的锁定目标，
    /// 包括游戏的原生锁定"）——他按回车用游戏原生锁定锁上怪之后，以前这里只数 mod 四个槽，
    /// 数出 0 就报"没有锁定的目标"，锁明明还在。解那把锁的实现在
    /// <see cref="GameTargetLock.ReleaseNativeManualLock"/>。</para>
    /// <para>这一条**不**加输入型页面守卫：解锁是"收拾局面"，在哪个页面按都应该管用
    /// （用户锁了一堆目标后进了背包，出来前想清干净，这时候按不动才奇怪）。</para></summary>
    public static void UnlockAllLocks()
    {
        Fire("Alt+Enter 解锁全部");
        NavMenu.UnlockAll();
    }

    // ── 传送到已锁定的目标（Shift+回车，等价手柄双击，但**免询问直传**）──
    // 2026-10-03 用户要求：组合键本身就是"想清楚了"的动作，不必再学手柄那样弹一轮
    // "是否传送至XX？十字键左右选确认或取消，按A键确定"，所以键盘传 instant: true。
    // 2026-10-04 用户要求**统一入口**："原本的传送统一改到 shift+回车，传送本身就是再锁定的状态下
    // 才生效的"——原来的 Alt+Shift+I/U/O 三个键随之删掉，Shift+回车按"当前锁定的那个目标"分发
    // （取最近锁定的槽，见 NavMenu.OnCurrentLockTeleportRequest）。
    // 存活校验（已死/已消失）、同图校验一条不少，拦下来照样出声；一个锁都没有就直说。

    /// <summary>Shift+回车：传送到"我现在锁着的那个目标"（不弹询问）。
    /// <para>守卫与回车锁定同款（世界键 + CG + 前台窗口）：传送是不可撤销的动作，
    /// 在别的窗口里误按 Shift+回车 不能被当成"传一下"。</para>
    /// <para>守门那几条与"世界键"一致：非游戏内/教学图/输入型页面/mod 的门开着 → 静默；
    /// 一个锁都没有、目标已死/已消失、跨图 → 出声拒绝（<c>NavMenu.OnCurrentLockTeleportRequest</c>）。</para></summary>
    public static void TeleportToLockedTarget()
    {
        Fire("Shift+回车 传送到锁定目标");
        if (!WorldKeyOk("Shift+回车 传送到锁定目标")) return;
        if (CgSpeaker.IsInCg) { A11yLog.Info("[键位] Shift+回车 忽略: 剧情 CG 中"); return; }
        if (!GameWindow.IsForeground()) { A11yLog.Info("[键位] Shift+回车 忽略: 游戏窗口不在前台"); return; }
        NavMenu.OnCurrentLockTeleportRequest();
    }

    // ── 手柄独有功能的对等键（用户 2026-10-03 指定：Tab 重询路线、L 披挂页属性菜单）──

    /// <summary>Tab：导航中向目标主动重询一次路线（手柄是左摇杆双击）——路线断在原地、或者自动续航
    /// 把终点钉死在同一个点上时，就靠这一下让游戏重新规划（用户实机经验：百足虫/罗刹宫那类断口）。
    /// <para>只在<b>真的在导航</b>时响应：不在导航时 Tab 是游戏自己的键
    /// （世界里没绑，界面里是背包/披挂的「对比」、地图的「显示土地庙分组」），mod 绝不抢。</para>
    /// <para>与手柄的一处有意差异：手柄的左摇杆双击**不看**输入型页面（背包里也能按出来），
    /// 键盘这边挡掉了——因为 Tab 在背包里是游戏在用的「对比」，抢了就会一边对比一边重规划路线。</para></summary>
    public static void RepathRoute()
    {
        Fire("Tab 主动重询路线");
        if (!GameState.IsInGame) { A11yLog.Info("[键位] Tab 忽略: 非游戏内"); return; }
        if (!RouteFollower.IsFollowing) { A11yLog.Info("[键位] Tab 忽略: 没在导航"); return; }
        if (EnvironmentScanSpeaker.IsInputPageBlocked())
        {
            A11yLog.Info("[键位] Tab 忽略: 输入型页面（那里 Tab 属于游戏）");
            return;
        }
        if (ModDoorOpen) { A11yLog.Info("[键位] Tab 忽略: mod 的门开着"); return; }
        A11yLog.Info("[键位] Tab 主动重询路线: 执行");
        RouteFollower.RequestRepath();
    }

    /// <summary>L：披挂页的玩家属性菜单开关（手柄是左摇杆单击）。
    /// "只在披挂分类生效"的守卫在 <see cref="PlayerAttrMenu.Toggle"/> 里面，与手柄完全同一条路
    /// （不在披挂页按了会走它自己那句提示），所以这里只挡"非游戏内"和"mod 自己的门开着"。</summary>
    public static void TogglePlayerAttrMenu()
    {
        Fire("L 披挂页属性菜单");
        if (!GameState.IsInGame) { A11yLog.Info("[键位] L 忽略: 非游戏内"); return; }
        if (ModDoorOpen) { A11yLog.Info("[键位] L 忽略: mod 的门开着"); return; }
        PlayerAttrMenu.Toggle();
    }

    // ── 设置类 ──────────────────────────────────────────────

    /// <summary>Shift+\：播报当前坐标（2026-10-03 用户键位表）。
    /// <para>三个数是游戏世界坐标（厘米，与 areas.json / story.json / 打坐点兜底表同一套口径），
    /// 和网上的地图数据、mod 数据表能直接对上——用户报给帮忙的人时不用换算。</para>
    /// <para>守卫比别的世界键松一档：<b>背包/商店/土地庙页开着时也允许</b>（站在土地庙里问坐标是很自然的用法），
    /// 只挡"mod 自己的门开着"这一种，免得跟菜单朗读抢喇叭。不在游戏内（主菜单/加载）静默。</para></summary>
    public static void SpeakCoords()
    {
        Fire("Shift+\\ 播报坐标");
        if (!GameState.IsInGame) { A11yLog.Info("[键位] Shift+\\ 坐标 忽略: 非游戏内"); return; }
        if (ModDoorOpen) { A11yLog.Info("[键位] Shift+\\ 坐标 忽略: mod 的门开着"); return; }
        try
        {
            var pos = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (pos == null) { A11yTolk.Speak("拿不到当前位置", interrupt: true); return; }
            var text = $"坐标 {pos.Value.X:F0}，{pos.Value.Y:F0}，{pos.Value.Z:F0}";
            A11yLog.Info($"[键位] 播报坐标: ({pos.Value.X:F0},{pos.Value.Y:F0},{pos.Value.Z:F0})");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex) { A11yLog.Error($"[键位] Shift+\\ 坐标播报异常: {ex.Message}"); }
    }

    /// <summary>Alt+\：声呐信标开关（原 Ctrl+A，2026-10-02 撤键后只剩设置菜单，这里给键盘留个快捷键）。
    /// 与设置菜单里那一项共用 <see cref="NavigationBeacon"/>，两边永远同一个状态。
    /// <para><b>2026-10-09 用户口径</b>：「声呐信标和路标声呐一样，只能在战斗主界面中被触发」——
    /// 这一下也上了和 <c>F2</c>/<c>F3</c>、退格同一道<b>战斗主界面闸</b>（<see cref="MenuGate.CanOpenInBattle"/>）：
    /// 非战斗主页面里按了一律不生效，<b>开、关两个方向都挡</b>（与路标声呐的退格同款——那一下也不分开关）。
    /// 被挡时<b>不出声</b>，只在日志里留一行 Info；设置菜单那条入口不必另加闸（那扇门本身就只在战斗主界面能开）。</para></summary>
    public static void ToggleBeacon()
    {
        Fire("Alt+\\ 声呐信标开关");
        if (!MenuGate.CanOpenInBattle(out string why))
        {
            A11yLog.Info($"[键位] Alt+\\ 忽略：声呐信标只在战斗主界面能开关（{why}）");
            return;
        }
        try
        {
            bool on = !NavigationBeacon.IsEnabled;
            NavigationBeacon.SetEnabled(on);
            A11yTolk.Speak(on ? "声呐信标开" : "声呐信标关", interrupt: true);
        }
        catch (Exception ex) { A11yLog.Error($"[键位] Alt+\\ 信标开关异常: {ex.Message}"); }
    }
}
