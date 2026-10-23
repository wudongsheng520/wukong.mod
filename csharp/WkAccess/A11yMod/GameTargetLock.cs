using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Navigation;

namespace WkAccess.A11yMod;

/// <summary>
/// 锁怪的<b>唯一一支实现</b>（2026-10-04 用户需求），走的是<b>游戏自己的锁定系统</b>：
/// 键盘回车（<b>怪物那一类</b>；建筑/交互物那两类由 <c>NavMenu.ToggleScannedBuilding/ToggleScannedInteract</c>
/// 走 mod 自己的锁槽，不到这里来）与手柄下键长按（<c>NavMenu.OnDownLongPress</c>）共用。
/// 两者的差别只有一个参数——手柄那条路原生锁上之后照样把 mod 锁槽装上（它手柄那些功能都挂在锁槽上），
/// 见 <see cref="LockScannedEnemy"/> 的 <c>alwaysForceSlot</c>。
///
/// <para><b>用户要的场景</b>：跑图时按 <c>I</c> 扫到一个怪 → 按回车 → 这个怪被锁上、攻击也对准它。
/// （原先只有两条路：<c>Alt+I</c> 用 mod 自己的锁槽带路、<c>Alt+Shift+I</c> 传送过去
/// ——这两个键都在 2026-10-04 的"统一到回车/Shift+回车"里删掉了，只剩手柄长按那套还在。）</para>
///
/// <para><b>为什么走游戏那条路</b>：游戏里"锁定视角"这个键（默认鼠标中键）走的是
/// <c>BUIACameraLock</c> → <c>BGUFuncLibInput.BGUInputCameraLockTarget(玩家, 优选目标)</c>，
/// 它内部拿游戏自己的选目标函数挑一个怪，然后：写锁定目标、写"带镜头锁定"的目标、
/// 按游戏的 <c>CamLockTurnSpeed</c> 把角色转向怪、最后让镜头组件真的锁住它。
/// 锁上之后镜头跟随、攻击/技能选目标全都读这个锁定目标——**全免费，且和玩家手动锁的手感完全一致**。
/// 参考包（<c>E:\mod\黑神话悟空模组…最终版</c>）里那套是自己每拍往右推鼠标硬掰镜头
/// （<c>TryGetEnemyAimDelta</c> + <c>mouse_event</c>），只有半个功能，而且方位角取模写错、
/// 永远只往一个方向推，所以这里不照抄。</para>
///
/// <para><b>游戏这个函数的两个脾气</b>（都已在代码里处理）：
/// ①它是<b>开关</b>：当前锁着一个手动锁时再调它 = <b>解锁</b>，不是换目标；所以"换成另一只怪"要先摘旧锁；
/// ②选目标有硬条件：怪得是敌人、没死、没挂"不可锁定"、在它自己的 <c>CameraLockDist</c> 内、
/// 而且<b>必须投影在屏幕里（看得见）</b>、视线不被墙挡。盲人玩家没法自己把镜头转过去，
/// 所以被拒绝时用 <see cref="CameraTurnKeys.SeekTo"/> 把镜头自动转过去再锁一次。</para>
///
/// <para><b>锁不上怎么补救</b>（分两级，2026-10-04 第二级是用户追加的想法）：
/// ①游戏挑目标有个硬条件：怪必须投影在屏幕里（看得见）且视线不被墙挡。盲人玩家扫到的怪常在身后，
/// 所以被拒绝时先用 <see cref="CameraTurnKeys.SeekTo"/> 把镜头自动转到这个怪身上，再锁一次。
/// ②还是锁不上就退到 mod 自己的<b>强行锁定</b>兜底（<see cref="ForceLockFallback"/>）——
/// 那半套就是手柄长按下键那套怪物锁（键盘上原来挂在 <c>Alt+I</c>，该键已于 2026-10-04 删除）：
/// 装怪物槽 + 自动带路导航。
/// （原文还写着"战斗中每 3 秒报实时方位/血量"——那条雷达 2026-10-08 撤掉，见 NavMenu 墓碑注释。）
/// 两半的差别（原生锁定镜头跟着怪、攻击/技能自动选它；强行锁定只能"知道它在哪、怎么走过去"、
/// **攻击不会自动对着它**）写在文档和安装说明里，播报里不啰嗦——只有原生确实不干了才退这一手。</para>
///
/// <para><b>播报只留结果</b>（2026-10-04 用户要求："不用搞那么多播报，太冗余了，直接就是：
/// 原生锁定成功，强行锁定成功"）：全过程就这两句结果，加解锁的"已解锁"和出错的短句，
/// 中间过程（转镜头、清旧锁、游戏拒绝）只进日志。</para>
///
/// <para><b>守卫</b>：键盘那条在 <see cref="KeyboardHotkeys.LockScannedTarget"/>（非游戏内/教学图/
/// 输入型页面/mod 的门/CG/前台窗口）；手柄那条在 <c>XInputPoller</c> 的下键长按判定里
/// （输入型页面/菜单/属性页/没按够时长）加 <c>NavMenu.OnDownLongPress</c> 自己的
/// （教学序章地图、非 Idle 态、还没扫过怪）。这里只管"锁定这件事"本身。</para>
/// </summary>
internal static class GameTargetLock
{
    /// <summary>超过这个距离（米）就不自动转向了：怪物扫描半径 60 米，比这更远的怪
    /// 转过去也锁不上（每个怪自己的 <c>CameraLockDist</c> 更小），直接退到强行锁定兜底
    /// （带路导航在远距离照样有用，这是兜底比"直接放弃"多出来的那一半价值）。
    /// 转向要花 1 秒左右、还会把玩家的镜头搅一遍，不值得为一个大概率锁不上的目标做。</summary>
    const double SeekMaxMeters = 60.0;

    /// <summary>锁怪的全部动作：能锁就锁，已锁着这只就解锁，锁不上就先转向再锁，
    /// 还是不行退强行锁定。播报只有结果那一句（见类注释）。
    /// <para><b>两个入口共用这一支</b>（2026-10-04 用户要求"手柄的怪物锁定逻辑和键盘同步"）：
    /// 键盘回车（<see cref="KeyboardHotkeys.LockScannedTarget"/>，只有"最后扫到的是怪"才会调到）
    /// 与手柄下键长按（<c>NavMenu.OnDownLongPress</c>）。</para>
    /// <para><paramref name="alwaysForceSlot"/> = 手柄那条路专用：原生锁上之后**照样把 mod 锁槽装上**
    /// （手柄的短按下键报实时方位、双击下键传送、带路导航全挂在锁槽上，
    /// 原生锁只管镜头与攻击；不装的话手柄这些现有功能会一起丢）。键盘那条路保持"原生成了就不用兜底"，
    /// 所以默认 false。
    /// （2026-10-08：原来这里还列着"战斗中每 3 秒雷达"——那条雷达当天撤掉，它挂在锁槽上是用户
    /// 要撤它的直接原因，见 <c>NavMenu</c> 里那段墓碑注释。）</para></summary>
    public static void LockScannedEnemy(bool alwaysForceSlot = false)
    {
        try
        {
            var enemy = EnvironmentScanner.LastSpokenEnemy;
            if (enemy == null)
            {
                // 兜底（正常到不了这里）：分发已经按"最后扫到的是怪"过滤过一遍（键盘那条），
                // 手柄那条在 NavMenu.OnDownLongPress 里先判过。
                A11yLog.Info("[锁定] 锁怪：还没扫过怪（键盘先按 I / 手柄先短按下键）");
                Speak("先按 I 扫一个怪");
                return;
            }
            string name = DisplayName(enemy.Name);

            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null)
            {
                A11yLog.Info("[锁定] 锁怪：拿不到玩家角色");
                Speak("玩家还没就绪");
                return;
            }
            var target = enemy.Actor;
            if (target == null || target.IsDestroyed)
            {
                A11yLog.Info($"[锁定] 锁怪：{name} 已经消失（静态坐标目标也锁不了）");
                Speak($"{name}已经没了");
                return;
            }

            // 2026-10-23：扫完之后才开打（或扫的时候还是另一阶段）——目标可能已经成了"同一场 boss 战里
            // 还没上场的那具"（白衣秀士两条：人形 / 二阶段身体）。这种情况直接说清楚，**不锁、不转镜头、
            // 不强行锁定**：硬锁只会被游戏拒（看不见/太远/不可锁定），然后白转一秒镜头、再把带路导航
            // 带到一具打不到的身体上。判据见 WorldEntityScanner.IsDormantBossBody（游戏 boss 房间表 +
            // 原生 BGUIsUnitInBattle）。
            if (WorldEntityScanner.IsDormantBossBody(target, out _))
            {
                A11yLog.Info($"[锁定] {name} 还没上场（同一场 boss 战里另一具身体正在战斗）→ 不锁、不转向");
                Speak($"{name}还没上场");
                return;
            }

            var cur = LockedActor(pawn);
            bool nativeOnTarget = ReferenceEquals(cur, target);
            bool forcedOnTarget = NavMenu.IsEnemyLockedOn(target);

            if (nativeOnTarget || forcedOnTarget)
            {
                // 已经在目标上：再按一下 = 解锁，两半一起解（游戏那一半的开关只对手动锁生效，
                // 自动锁/技能锁状态下再调它不会解锁、反而会锁一个它自己挑的目标，所以先判一下）。
                bool manualNative = nativeOnTarget && HasManualLock(pawn);
                if (manualNative) CallLock(pawn, null, $"解除对 {name} 的锁定");
                else if (nativeOnTarget) A11yLog.Info($"[锁定] 解锁：{name} 是游戏自己锁上的（自动锁/技能锁），游戏那一半不硬解");

                bool nativeStill = ReferenceEquals(LockedActor(pawn), target);
                bool forcedStill = forcedOnTarget && !NavMenu.UnlockEnemy();
                A11yLog.Info($"[锁定] 解锁 {name}｜游戏锁定还剩={nativeStill}、强行锁定还剩={forcedStill}");
                if (nativeStill && !manualNative) Speak("游戏自己锁的，解不掉");
                else if (nativeStill || forcedStill) Speak("解不掉");
                else Speak("已解锁");
                return;
            }

            // 换成另一只：先把旧的手动锁摘掉（不摘的话下面那一下会被游戏当成"解锁"）
            ClearForeignLock(pawn, target);

            double meters = DistanceMeters(pawn, target);
            if (TryLock(pawn, target, name))
            {
                A11yLog.Info($"[锁定] 原生锁定成功：{name}（约 {meters:F0} 米）");
                NavMenu.NoteLockAttached();   // 原生锁也是一次"挂上锁定"（路标声呐"后挂优先"比较用，2026-10-09）
                Speak("原生锁定成功");
                // 手柄那条路：原生锁上之后再补装 mod 锁槽（带路导航/短按下键报方位/双击传送
                // 全挂在锁槽上）。装锁失败（例如转向那一秒玩家开了背包）只进日志——"原生锁定成功"
                // 本身是真的，再补一句"锁不了"只会把人绕晕。导航起步播报由跟随线程稍后念（排队式），
                // 不会被上面那句抢断。
                if (alwaysForceSlot)
                    A11yLog.Info($"[锁定] 手柄路：{name} 带路锁槽"
                                  + (InstallForcedSlot(target, name, meters, "原生已锁上，补装带路锁槽", speak: false)
                                     ? "已装（导航+短按方位+双击传送照旧）" : "没装上（原因见上一行）"));
                return;
            }

            // 游戏拒绝时**可能顺手锁上了另一只怪**（它的选目标函数在"优选目标不合格"时会退回
            // 自己打分）：先把这种"不是目标的锁"清掉，免得用户锁A却锁了B，
            // 而且留着它下一次调用会变成"解锁"，越按越乱。
            ClearForeignLock(pawn, target);

            // 绝大多数是"怪不在镜头里"（盲人玩家扫到的怪常在身后/侧面），其次太远、被墙挡。
            if (meters > SeekMaxMeters)
            {
                A11yLog.Info($"[锁定] 游戏拒绝锁定 {name}：约 {meters:F0} 米，超出自动转向范围（{SeekMaxMeters:F0} 米）→ 直接退到强行锁定");
                ForceLockFallback(target, name, meters, "太远");
                return;
            }

            A11yLog.Info($"[锁定] 游戏拒绝锁定 {name}（约 {meters:F0} 米）：不在镜头里/太远/被挡 → 自动转向后重试");
            CameraTurnKeys.SeekTo(target, () => RetryAfterSeek(pawn, target, name, alwaysForceSlot));
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[锁定] 锁怪异常: {ex.Message}");
        }
    }

    /// <summary>自动转向跑完之后的第二次尝试（回调在游戏线程，可以直接碰游戏接口）。</summary>
    static void RetryAfterSeek(AActor pawn, AActor target, string name, bool alwaysForceSlot)
    {
        try
        {
            if (target == null || target.IsDestroyed) { Speak($"{name}已经没了"); return; }

            // 2026-10-23：转向那一秒里这场 boss 战可能刚好换了阶段——目标成了"还没上场的那具"就不再重试
            if (WorldEntityScanner.IsDormantBossBody(target, out _))
            {
                A11yLog.Info($"[锁定] 转向后 {name} 已经成了「还没上场的那具」（同场另一具身体在战斗）→ 放弃重锁");
                Speak($"{name}还没上场");
                return;
            }
            ClearForeignLock(pawn, target);      // 转向期间游戏可能又自己锁上了别的
            double meters = DistanceMeters(pawn, target);
            if (TryLock(pawn, target, name))
            {
                A11yLog.Info($"[锁定] 转向后原生锁定成功：{name}（约 {meters:F0} 米）");
                NavMenu.NoteLockAttached();   // 同上一处：原生锁成功 = 挂上锁定（2026-10-09）
                Speak("原生锁定成功");
                if (alwaysForceSlot)
                    A11yLog.Info($"[锁定] 手柄路：{name} 带路锁槽"
                                  + (InstallForcedSlot(target, name, meters, "转向后原生锁上，补装带路锁槽", speak: false)
                                     ? "已装（导航+短按方位+双击传送照旧）" : "没装上（原因见上一行）"));
                return;
            }

            A11yLog.Info($"[锁定] 转向后仍锁不上 {name}（约 {meters:F0} 米）→ 退到强行锁定");
            ForceLockFallback(target, name, meters, "转过去还是锁不上");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[锁定] 转向后重试异常: {ex.Message}");
        }
    }

    /// <summary>只装 mod 锁槽（不一定出声），返回是否装上。两处共用：
    /// ① 原生锁不上时的兜底（<see cref="ForceLockFallback"/>，要出声）；
    /// ② 手柄那条路"原生锁上了、但锁槽还要装上"（<paramref name="speak"/> = false，结果那句由主流程说）。
    /// 守卫与手柄长按一致：教学序章地图 / mod 的门开着 → <see cref="NavMenu.ForceLockEnemy"/> 直接拒绝。</summary>
    static bool InstallForcedSlot(AActor target, string name, double meters, string why, bool speak)
    {
        if (target == null || target.IsDestroyed) return false;

        // 转向那一秒里玩家可能开了背包/商店：这时候装锁 + 起导航是"在菜单背后偷偷跑"，不能干。
        if (EnvironmentScanSpeaker.IsInputPageBlocked())
        {
            A11yLog.Info($"[锁定] 装锁槽跳过 {name}（{why}，约 {meters:F0} 米）：现在开着界面");
            if (speak) Speak("开着界面，锁不了");
            return false;
        }

        bool ok = NavMenu.ForceLockEnemy();
        bool held = NavMenu.IsEnemyLockedOn(target);
        if (!ok || !held)
        {
            A11yLog.Warning($"[锁定] 锁槽没装上：{name}（{why}，约 {meters:F0} 米）"
                            + $"｜现在强行锁的是 {ActorName(NavMenu.LockedEnemyActor)}");
            if (speak) Speak("强行锁定失败");
            return false;
        }

        A11yLog.Info($"[锁定] 锁槽已装：{name}（{why}，约 {meters:F0} 米）——带路导航已开工");
        return true;
    }

    /// <summary>原生锁定彻底没戏时的兜底（2026-10-04 用户想法）：改用 mod 自己的<b>强行锁定</b>——
    /// 就是手柄长按下键那套（<see cref="NavMenu.ForceLockEnemy"/>：装怪物槽 + 立刻发起自动带路导航；
    /// 键盘上原挂在 <c>Alt+I</c>，该键 2026-10-04 删除）。
    ///
    /// <para><b>为什么放在原生之后</b>：两半能给的差得远——原生锁定镜头跟着怪、攻击/技能自动选它；
    /// 强行锁定只有"它在哪个方向、多少米、怎么走过去"。有原生就绝不用兜底。</para>
    ///
    /// <para><b>播报只留结果</b>（2026-10-04 用户要求："不用搞那么多播报，太冗余了，直接就是：
    /// 原生锁定成功，强行锁定成功"）：中途那几句（"锁不上X，我先把镜头转过去"之类）全部删掉，
    /// 只在最后说一句结果。所以这里是**先装锁、后出声**（装锁那半在 <see cref="InstallForcedSlot"/>）——
    /// 装完知道结果才说话，不会出现"说了成功其实没装上"。导航的起步播报"前往X，全长N米"是排队式
    /// （<c>interrupt: false</c>），一般排在这句后面，两不相干。</para></summary>
    static bool ForceLockFallback(AActor target, string name, double meters, string why)
    {
        if (target == null || target.IsDestroyed) { Speak($"{name}已经没了"); return false; }
        if (!InstallForcedSlot(target, name, meters, why, speak: true)) return false;
        A11yLog.Info($"[锁定] 强行锁定成功：{name}（{why}，约 {meters:F0} 米）——镜头与攻击不会跟着它，但导航带路已开工");
        Speak("强行锁定成功");
        return true;
    }

    /// <summary>把"不是要锁的那个目标"的手动锁清掉：游戏那个入口是开关，留着旧锁会让下一次调用
    /// 变成"解锁"。只清手动锁——自动锁/技能锁硬清会变成"另锁一个"，反而更乱（那种锁本来也会自己走）。
    /// 返回 true = 清掉了。</summary>
    static bool ClearForeignLock(AActor pawn, AActor target)
    {
        var cur = LockedActor(pawn);
        if (cur == null || ReferenceEquals(cur, target)) return false;
        if (!HasManualLock(pawn))
        {
            A11yLog.Info($"[锁定] 现在锁着 {ActorName(cur)}，但那是自动锁/技能锁，不硬清");
            return false;
        }
        A11yLog.Info($"[锁定] 清掉不是目标的锁定：{ActorName(cur)}");
        CallLock(pawn, null, "清掉不对的锁定");
        return !ReferenceEquals(LockedActor(pawn), cur);
    }

    /// <summary>解游戏那把原生锁的结果（调用方据此决定播报，见 <see cref="ReleaseNativeManualLock"/>）。</summary>
    public enum NativeUnlock
    {
        /// <summary>游戏没锁着活体目标（根本没锁 / 锁的是静态点）——无事可做。</summary>
        Nothing,
        /// <summary>确实解开了。</summary>
        Released,
        /// <summary>锁着，但那是游戏自己挂的自动锁/技能锁，不硬解（口径见 <see cref="HasManualLock"/>）。</summary>
        NotManual,
        /// <summary>是手动锁，但这一下没解掉（拿不到玩家的解锁事件等）。</summary>
        Failed,
    }

    /// <summary>解开游戏的原生锁定（2026-10-05 用户需求：Alt+回车 要能解除所有锁定目标，
    /// 包括游戏的原生锁定）。
    ///
    /// <para><b>为什么不用 <see cref="CallLock"/></b>（玩家按锁定键那一下的同一个开关）：那个函数在
    /// 当前不是手动锁时会<b>主动锁一只它自己挑的怪</b>——撤销键变成锁定键，这个后门不能留。
    /// 这里照抄的是那个开关里<b>解锁那一支</b>干的事：<c>BGUFuncLibInput.BGUInputCameraLockTarget</c>
    /// 一旦判到手动锁，唯一动作就是发 <c>Evt_ClearCameraLock</c>（<c>BGUFuncLibInput.cs:293-297</c>）；
    /// 这个信号由玩家的 <c>BUS_PlayerInputActionComp.OnClearCameraLock</c> 接手，做三件事：
    /// 清目标信息（<c>Evt_ClearTargetInfo</c> → <c>BUS_BattleStateComp</c> 把锁定数据置空）、
    /// 清镜头锁、广播锁已解。而且<b>当前没锁时发它也是安全空操作</b>，
    /// 所以不用像那个开关一样先赌一把"现在到底锁没锁"。</para>
    ///
    /// <para>只解手动锁：自动锁/技能锁是游戏按战斗逻辑挂的（定身/变身那类目标跟踪），硬清会打断它；
    /// 播报上也复用既有那句实情「游戏自己锁的，解不掉」（见 <see cref="LockScannedEnemy"/> 解锁分支）。</para>
    ///
    /// <para>只认「锁着活体」（<see cref="LockedActor"/> 非空）——与 <c>NavMenu.NativeLockPoint</c>
    /// 的只读口径一致：G / \ 那几个键也只认这种锁，静态点锁在 mod 这边从来不算数。</para>
    ///
    /// <para>不自己出声：Alt+回车 那边要把 mod 四个锁槽和这把锁合起来数一个总数，所以说什么是它的事。
    /// 返回值只是实情（<see cref="NativeUnlock"/>），每次都在日志里留一行。</para></summary>
    public static NativeUnlock ReleaseNativeManualLock(string why)
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null) return NativeUnlock.Nothing;

            var cur = LockedActor(pawn);
            if (cur == null || cur.IsDestroyed)
            {
                A11yLog.Info($"[锁定] {why}：游戏那把原生锁没锁着活体（没锁 / 锁的是静态点）");
                return NativeUnlock.Nothing;
            }

            if (!HasManualLock(pawn))
            {
                A11yLog.Info($"[锁定] {why}：游戏锁着 {ActorName(cur)}，但锁定方式不是手动锁（自动锁/技能锁），不硬解");
                return NativeUnlock.NotManual;
            }

            var clear = BUS_EventCollectionCS.Get(pawn)?.Evt_ClearCameraLock;
            if (clear == null)
            {
                A11yLog.Warning($"[锁定] {why}：拿不到玩家的解锁事件（Evt_ClearCameraLock 为空），游戏那把锁解不掉");
                return NativeUnlock.Failed;
            }
            clear.Invoke();

            if (ReferenceEquals(LockedActor(pawn), cur))
            {
                A11yLog.Warning($"[锁定] {why}：游戏解锁信号已发出，但 {ActorName(cur)} 还锁着");
                return NativeUnlock.Failed;
            }

            A11yLog.Info($"[锁定] {why}：已解开游戏原生锁 {ActorName(cur)}（手动锁）");
            return NativeUnlock.Released;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[锁定] {why}：解游戏原生锁异常: {ex.Message}");
            return NativeUnlock.Failed;
        }
    }

    /// <summary>调游戏锁定并核对结果（等价玩家按"锁定视角"那一下，只是指定了优选目标）。</summary>
    static bool TryLock(AActor pawn, AActor target, string name)
    {
        CallLock(pawn, target, $"锁定 {name}");
        bool ok = ReferenceEquals(LockedActor(pawn), target);
        if (!ok) A11yLog.Info($"[锁定] 游戏没锁 {name}（现在锁的是 {ActorName(LockedActor(pawn))}）");
        return ok;
    }

    /// <summary>调游戏那一个入口：<paramref name="target"/> 为 null = 不带优选目标
    /// （游戏自己的开关口径：当前是手动锁就解锁，否则锁一个它自己挑的最优目标）。</summary>
    static void CallLock(AActor pawn, AActor? target, string what)
    {
        try
        {
            BGUFuncLibInput.BGUInputCameraLockTarget(pawn, target);
            A11yLog.Info($"[锁定] 调游戏锁定：{what}｜现在锁的是 {ActorName(LockedActor(pawn))}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[锁定] 调游戏锁定异常（{what}）: {ex.Message}");
        }
    }

    /// <summary>游戏此刻锁着谁（<c>GetUnitLockTargetActor</c> = <c>BGUGetTargetInfo</c> 的目标 Actor）。</summary>
    static AActor? LockedActor(AActor pawn)
    {
        try { return BGUFunctionLibraryCS.GetUnitLockTargetActor(pawn); } catch { return null; }
    }

    /// <summary>当前的锁定是不是"手动锁"（玩家/我们锁的）。游戏那个开关只对手动锁生效——
    /// 自动锁/技能锁状态下再调它不会解锁，而是会锁一个它自己挑的目标，所以先判一下再决定怎么说。</summary>
    static bool HasManualLock(AActor pawn)
    {
        try
        {
            var info = BGUFunctionLibraryCS.BGUGetTargetInfo(pawn);
            return info != null && info.LockTargetActor != null && info.LockTargetWayType == ELockTargetWayType.Manual;
        }
        catch { return false; }
    }

    /// <summary>玩家到目标的水平距离（米）。</summary>
    static double DistanceMeters(AActor pawn, AActor target)
    {
        try
        {
            var a = pawn.GetActorLocation();
            var b = target.GetActorLocation();
            double dx = b.X - a.X, dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy) / 100.0;
        }
        catch { return -1; }
    }

    // FmtMeters 已删（2026-10-04）：唯一的用处是"太远了，约X米"那句，现在那种情况直接退到强行锁定，
    // 距离由导航的起步播报"前往X，全长N米"给，播报里不再需要自己格式化米数。

    static string DisplayName(string name) => string.IsNullOrWhiteSpace(name) ? "这个怪" : name;

    static string ActorName(AActor? actor)
    {
        if (actor == null) return "无";
        try { return actor.GetName() ?? "?"; } catch { return "?"; }
    }

    static void Speak(string text)
    {
        try { A11yTolk.Speak(text, interrupt: true); }
        catch (Exception ex) { A11yLog.Warning($"[锁定] 播报异常: {ex.Message}"); }
    }
}
