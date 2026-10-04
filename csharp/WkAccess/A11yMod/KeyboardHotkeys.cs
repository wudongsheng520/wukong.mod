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
/// <para><b>战斗中</b>（<see cref="global::WkAccess.BM.Battle.CombatGate.IsActive"/>）：
/// 与手柄同款 —— 建筑扫描（U）与交互物扫描（O）静默、怪物扫描（I）照常。
/// 理由：手柄那三键战斗静默是为了不让 mod 抢战斗键/抢喇叭，键盘上同样的"战斗中别扫建筑与宝箱"口径
/// 更能对齐用户已有的肌肉记忆；扫怪在战斗里是刚需，所以照手柄下键一样放行。</para>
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

    /// <summary>战斗中"只扫怪"的那道闸（O/U 静默，I 照常）。</summary>
    static bool CombatSilent(string tag)
    {
        if (!global::WkAccess.BM.Battle.CombatGate.IsActive) return false;
        A11yLog.Info($"[键位] {tag} 忽略: 战斗中（扫怪 I 不受影响）");
        return true;
    }

    // ── 三类扫描（正向；反向由 Shift + 同一个键进来）────────────

    /// <summary>O：可交互物正向扫描（宝箱/采集物/NPC，近→远循环）。</summary>
    public static void InteractScan()
    {
        if (!WorldKeyOk("O 交互物扫描")) return;
        if (CombatSilent("O 交互物扫描")) return;
        EnvironmentScanSpeaker.OnInteractScanKey(fromKeyboard: true);
    }

    /// <summary>U：建筑正向扫描（土地庙/打坐点/剧情建筑）。</summary>
    public static void BuildingScan()
    {
        if (!WorldKeyOk("U 建筑扫描")) return;
        if (CombatSilent("U 建筑扫描")) return;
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
        if (CombatSilent("Shift+O 交互物反向扫描")) return;
        EnvironmentScanSpeaker.OnInteractScanKeyBack(fromKeyboard: true);
    }

    /// <summary>Shift+U：建筑反向扫描（往回翻）。</summary>
    public static void BuildingScanBack()
    {
        if (!WorldKeyOk("Shift+U 建筑反向扫描")) return;
        if (CombatSilent("Shift+U 建筑反向扫描")) return;
        EnvironmentScanSpeaker.OnBuildingScanKeyBack(fromKeyboard: true);
    }

    /// <summary>Shift+I：怪物反向扫描（往回翻）。</summary>
    public static void EnemyScanBack()
    {
        if (!WorldKeyOk("Shift+I 怪物反向扫描")) return;
        EnvironmentScanSpeaker.OnEnemyScanKeyBack(fromKeyboard: true);
    }

    // ── 锁定目标的即时播报 ──────────────────────────────────

    /// <summary>\：播报锁定目标的朝向（等价手柄短按上键：导航中报路线朝向，没导航时报实时方位距离）。</summary>
    public static void SpeakLockHeading()
    {
        Fire("\\ 锁定目标朝向");
        if (!WorldKeyOk("\\ 锁定目标朝向")) return;
        NavMenu.OnUpShortPress();
    }

    /// <summary>G：播报锁定目标的血量（与锁定怪雷达同一口径）。</summary>
    public static void SpeakLockVitals()
    {
        Fire("G 锁定目标血量");
        if (!WorldKeyOk("G 锁定目标血量")) return;
        NavMenu.SpeakLockVitals();
    }

    /// <summary>H：播报玩家自身状态（血量/蓝量/棍势/葫芦剩余，与手柄 X 键同一段实现与守卫）。</summary>
    public static void SpeakSelfStatus()
    {
        Fire("H 自身状态");
        if (!WorldKeyOk("H 自身状态")) return;
        BattleSpeaker.OnXKeyShortPress();
    }

    // ── 锁定 / 解锁（Alt + 键，等价手柄长按）────────────────
    // 2026-10-04 起**回车是统一入口**（按最后扫到哪一类分发，见 LockScannedTarget）；
    // 下面这三个 Alt 键**保留**：它们管的是"我就是要锁/解某一个槽"，
    // 不看最后一次扫的是什么（例如刚扫完怪、想解掉之前锁的建筑）。
    // 两条路的差别：回车是"锁的是刚扫到的那个"（锁着别的就换成它）且只报结果；
    // Alt+U/Alt+O 是纯开关（有锁就解）且念"已锁定，XX"。

    /// <summary>Alt+I：锁定/解锁怪物并语音带路（等价手柄长按下键），守卫与 <see cref="ToggleBuildingLock"/>
    /// 同款（<see cref="WorldKeyOk"/>）。
    /// <para><b>2026-10-04 用户要求砍掉"界面里激活当前焦点项"那一支</b>：这个键在界面里不再做任何事。
    /// 那一支（`ActivateFocusedItem`，`GetFocusWidgetBtn` + `TriggerGSClicked`）是照 2026-10-03 键位表
    /// 里"界面内激活当前焦点项"一句写的，用户实际用下来判定为没必要，已整体删除；
    /// 界面里的确认本来就归回车/<c>E</c> 与页面自己的焦点键，这个键插一脚只会抢键。</para></summary>
    public static void AltI()
    {
        Fire("Alt+I 锁定/解锁怪物");
        if (!WorldKeyOk("Alt+I 锁定/解锁怪物")) return;
        NavMenu.OnDownLongPress();
    }

    /// <summary>Alt+U：锁定/解锁建筑并语音带路（等价手柄长按左键）。
    /// 守卫与手柄长按一致：输入型页面开着时不响应（手柄那条路在 XInputPoller 里就是先看 inputBlocked，
    /// 键盘这边少了这一道，在背包里按 Alt+U 会拿"上次扫到的建筑"去锁，用户根本不知道锁了哪座）。</summary>
    public static void ToggleBuildingLock()
    {
        Fire("Alt+U 锁定/解锁建筑");
        if (!WorldKeyOk("Alt+U 锁定/解锁建筑")) return;
        NavMenu.OnLeftLongPress();
    }

    /// <summary>Alt+O：锁定/解锁可交互物并语音带路（等价手柄长按右键，守卫同 Alt+U）。</summary>
    public static void ToggleInteractLock()
    {
        Fire("Alt+O 锁定/解锁可交互物");
        if (!WorldKeyOk("Alt+O 锁定/解锁可交互物")) return;
        NavMenu.OnInteractLongPress();
    }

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
    /// 建筑/交互物那两半的差别（"锁的是刚扫到的那个"而不是纯开关、播报只报结果）写在
    /// <c>NavMenu</c> 那一节注释里，与 <c>Alt+U</c>/<c>Alt+O</c>（纯开关、念"已锁定，XX"）共存不冲突。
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
    /// 这一条**不**加输入型页面守卫：解锁是"收拾局面"，在哪个页面按都应该管用
    /// （用户锁了一堆目标后进了背包，出来前想清干净，这时候按不动才奇怪）。</summary>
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
    /// 与设置菜单里那一项共用 <see cref="NavigationBeacon"/>，两边永远同一个状态。</summary>
    public static void ToggleBeacon()
    {
        Fire("Alt+\\ 声呐信标开关");
        try
        {
            bool on = !NavigationBeacon.IsEnabled;
            NavigationBeacon.SetEnabled(on);
            A11yTolk.Speak(on ? "声呐信标开" : "声呐信标关", interrupt: true);
        }
        catch (Exception ex) { A11yLog.Error($"[键位] Alt+\\ 信标开关异常: {ex.Message}"); }
    }
}
