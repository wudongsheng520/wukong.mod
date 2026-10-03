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

    /// <summary>Alt+I：一个键管两个场景（2026-10-03 用户键位表原话「游戏内解锁/锁定怪物并语音带路，
    /// 界面内激活当前焦点项」）：
    /// <list type="bullet">
    /// <item>界面内（背包/商店/修行/土地庙等输入型页面打开）→ <b>激活当前焦点项</b>；</item>
    /// <item>世界里 → 锁定/解锁怪物并语音带路（等价手柄长按下键）。</item>
    /// </list>
    /// mod 自己的门（设置菜单/复查门）开着时什么都不做——那两扇门的"确认"是回车/E，
    /// 让这个键去点游戏界面会点到底下那个页面，用户根本不知道点了什么。</summary>
    public static void AltI()
    {
        Fire("Alt+I 世界里锁怪 / 界面里激活焦点项");
        if (SettingsMenu.IsOpen || ReviewMode.IsOpen)
        {
            A11yLog.Info("[键位] Alt+I 忽略: mod 自己的门开着");
            return;
        }
        if (EnvironmentScanSpeaker.IsInputPageBlocked()) { ActivateFocusedItem(); return; }
        NavMenu.OnDownLongPress();
    }

    /// <summary>激活游戏界面里当前聚焦的那一项：拿页面框架自己记的焦点控件
    /// （<c>GSUIPage.GetFocusWidgetBtn</c>，键盘焦点那一套已经在往它身上搬焦点），
    /// 调它自己的 <c>BUI_Button.TriggerGSClicked()</c>
    /// —— 这正是游戏手柄 A 键 / 鼠标点击走的那条路（<c>DoGSClicked</c>：能点就触发
    /// <c>OnGSButtonActived</c>，"当前不可用"的按钮则走它自带的那条锁定分支），
    /// 所以不涉及任何输入模拟。取不到焦点控件就出声说明，别让用户以为键坏了。</summary>
    static void ActivateFocusedItem()
    {
        try
        {
            var page = GSG.UIMgr?.GetStackTopUIPage();
            var btn = page?.GetFocusWidgetBtn();
            if (btn == null)
            {
                A11yLog.Info("[键位] Alt+I 激活：本页没有框架焦点控件");
                A11yTolk.Speak("这个界面没有可激活的焦点项", interrupt: true);
                return;
            }
            A11yLog.Info($"[键位] Alt+I 激活界面焦点: {WkUtils.GetClassName(btn)}#{btn.GetGSID()} 可点={btn.IsCanClick()}");
            btn.TriggerGSClicked();
        }
        catch (Exception ex) { A11yLog.Warning($"[键位] Alt+I 激活界面焦点异常: {ex.Message}"); }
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

    /// <summary>Alt+Enter：解锁全部锁定目标（2026-10-03 用户键位表）。
    /// 实现在 <see cref="NavMenu.UnlockAll"/>（四个槽 + 导航归属判定都在那边，键位层不碰状态）。
    /// 这一条**不**加输入型页面守卫：解锁是"收拾局面"，在哪个页面按都应该管用
    /// （用户锁了一堆目标后进了背包，出来前想清干净，这时候按不动才奇怪）。</summary>
    public static void UnlockAllLocks()
    {
        Fire("Alt+Enter 解锁全部");
        NavMenu.UnlockAll();
    }

    // ── 传送到已锁定的目标（Alt+Shift + 键，等价手柄双击，但**免询问直传**）──
    // 2026-10-03 用户要求：组合键本身就是"想清楚了"的动作，不必再学手柄那样弹一轮
    // "是否传送至XX？十字键左右选确认或取消，按A键确定"。三键组合键盘这边不会误触，
    // 而手柄双击容易手滑，所以手柄路径保持原样（询问 + A 键确认），键盘传 instant: true。
    // 存活校验（已死/已消失）、同图校验一条不少，拦下来照样出声。

    /// <summary>Alt+Shift+I：直接传送到当前锁定的怪物（不弹询问）。</summary>
    public static void TeleportToEnemyLock()
    {
        Fire("Alt+Shift+I 传送到怪物");
        if (!WorldKeyOk("Alt+Shift+I 传送到怪物")) return;
        NavMenu.OnEnemyTeleportRequest(instant: true);
    }

    /// <summary>Alt+Shift+U：直接传送到当前锁定的建筑（不弹询问）。</summary>
    public static void TeleportToBuildingLock()
    {
        Fire("Alt+Shift+U 传送到建筑");
        if (!WorldKeyOk("Alt+Shift+U 传送到建筑")) return;
        NavMenu.OnLandmarkTeleportRequest(instant: true);
    }

    /// <summary>Alt+Shift+O：直接传送到当前锁定的可交互物（不弹询问）。</summary>
    public static void TeleportToInteractLock()
    {
        Fire("Alt+Shift+O 传送到可交互物");
        if (!WorldKeyOk("Alt+Shift+O 传送到可交互物")) return;
        NavMenu.OnInteractTeleportRequest(instant: true);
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
