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
/// 而且<b>必须投影在屏幕里（看得见）</b>、视线不被墙挡。盲人玩家扫到的怪常在身后，所以经常被拒。</para>
///
/// <para><b>锁不上怎么补救</b>（2026-10-28 用户定稿，按距离分两档）：
/// 游戏拒锁（怪不在视口里/太远/被挡）→ 先退到 mod 自己的<b>强行锁定</b>兜底
/// （<see cref="ForceLockFallback"/>：装怪物槽 + 自动带路导航）——然后：
/// <list type="bullet">
/// <item><b>怪在 10 米以内</b>：<b>不转镜头、也不再试原生锁</b>。这么近还在画面外，拧一下也来不及打，
/// 直接给带路就够。</item>
/// <item><b>怪在 10 米以外</b>：不管在哪个方位，把准心转过去对准它（最多 2 秒），转好之后再
/// <b>连试两次原生锁定</b>（第一次就成了不试第二次）——成了就是游戏自己的镜头锁定 + 攻击自动选它。</item>
/// </list>
/// 那半套就是手柄长按下键那套怪物锁（键盘上原来挂在 <c>Alt+I</c>，该键已于 2026-10-04 删除）。</para>
///
/// <para><b>为什么拿 10 米当分界</b>（玩家 2026-10-28 定的口径）：10 米内基本是贴身缠斗，
/// 镜头一拧就天旋地转，而且那种距离本来也不靠"看见"；10 米外才是"还够得着、但不在你画面里"的距离
/// ——也正是盲人玩家最难自己把镜头转准的那一档。</para>
///
/// <para><b>花屏这笔账必须记着</b>（历史，别重犯）：2026-10-27 曾把"自动转过去再锁一次"整段撤掉，
/// 因为那一步专挑"怪根本不在画面里"的时机拧镜头，跟游戏自己的锁定镜头叠在一起就是玩家报的
/// <b>打 boss 花屏</b>（巨物镜头 <c>interpSpeed=0</c> 每帧硬掰；普通锁定镜头"怪在背后"那条分支
/// 把相机参考点推 2 倍距离、不做过渡）。撤掉之后实机确认<b>花屏没再出现</b>，所以 2026-10-28
/// 按新口径装回时加了三道保险：① 只有 10 米以外才转；② 此刻游戏已经锁着别的目标（自动锁/技能锁）
/// <b>就不转</b>——那正是两套镜头打架的高危现场；③ 页闸、玩家按方向键、2 秒超时，任何一条都立刻
/// 收手（<c>CameraTurnKeys.SeekTo</c>）。**要是花屏回来了，第一个要查的就是这一支。**</para>
///
/// <para><b>转镜头这一段全程静默</b>（用户 2026-10-28 要求）：转镜头、重试原生锁、升级成功，
/// 全都只写日志，<b>一句播报都不加</b>；「自动转视角」那支在整段里既不抢镜头也不出声
/// （装锁前落的闸 <see cref="AutoPath.NoteMonsterForcedLock"/> 已经把它按住，等玩家按 Tab 才接回）。</para>
///
/// <para><b>锁完还要"等 Tab"</b>：强行锁定会立刻起导航，而「自动转视角」会在 100~200 毫秒内自己接管
/// （日志实锤）。所以装锁前先落闸 <see cref="AutoPath.NoteMonsterForcedLock"/>，这一段导航里
/// 任何重算都不接回镜头，只有玩家按 Tab 重询（<c>RouteFollower.RequestRepath</c>）才接回。
/// <b>只管锁怪</b>：锁建筑/交互物走 <c>NavMenu.ToggleScannedBuilding/ToggleScannedInteract</c>，不经过这里。</para>
///
/// <para>两半的差别（原生锁定镜头跟着怪、攻击/技能自动选它；强行锁定只能"知道它在哪、怎么走过去"、
/// **攻击不会自动对着它**）写在文档和安装说明里，播报里不啰嗦——只有原生确实不干了才退这一手。</para>
///
/// <para><b>播报只留结果</b>（2026-10-04 用户要求："不用搞那么多播报，太冗余了，直接就是：
/// 原生锁定成功，强行锁定成功"）：全过程就这两句结果，加解锁的"已解锁"和出错的短句，
/// 中间过程（转镜头、第二次重试、清旧锁、游戏拒绝）只进日志。<b>2026-10-28 加的那一段
/// （转身 + 两次重试）也一句新播报都没有。</b></para>
///
/// <para><b>守卫</b>：键盘那条在 <see cref="KeyboardHotkeys.LockScannedTarget"/>（非游戏内/教学图/
/// 输入型页面/mod 的门/CG/前台窗口）；手柄那条在 <c>XInputPoller</c> 的下键长按判定里
/// （输入型页面/菜单/属性页/没按够时长）加 <c>NavMenu.OnDownLongPress</c> 自己的
/// （教学序章地图、非 Idle 态、还没扫过怪）。这里只管"锁定这件事"本身。</para>
/// </summary>
internal static class GameTargetLock
{
    /// <summary><b>由距离决定"强行锁定之后要不要替玩家把准心转过去"</b>（2026-10-28 玩家定的口径，
    /// 单位：米，三维量法）。<b>超过</b>这个数才转；10 米以内不转、也不再试原生锁。
    /// <para>为什么不设上限：玩家要的是"不论方位"，80 米外照样把镜头对着它——哪怕那一下游戏仍锁不上，
    /// 走路/后退时镜头朝向是对的（攻击方向跟着镜头）。</para></summary>
    const double TurnCameraMinMeters = 10.0;

    /// <summary>转好镜头之后<b>最多试几次</b>原生锁（用户 2026-10-28：「接两次，第一次就成了就不用第二次」）。
    /// 这是"就怕万一"的保险，不是重试风暴：两次都不成就停在强行锁定。</summary>
    const int NativeRetryAttempts = 2;

    /// <summary>两次重试之间隔多久（毫秒）：控制器朝向是我们刚写的，相机的视口投影要慢几帧才跟上，
    /// 同一帧连调两次等于只调一次。300 毫秒 ≈ 10 帧，够相机弹簧臂跟上来。</summary>
    const int NativeRetryGapMs = 300;

    /// <summary>锁怪的全部动作：能锁就锁，已锁着这只就解锁，锁不上就退<b>强行锁定 + 规划路线</b>
    /// （10 米以外再替玩家把准心转过去、连试两次原生锁；见类注释）。播报只有结果那一句。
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
            // 2026-11-07 修（用户实机：短下念的是行什，长下却报「炎赫赫已经没了」）：
            // 「刚扫到的怪」是纯 mod 侧缓存，怪死了/人传送走了都没人告诉它。以前长按只认它，
            // 于是拿一条两分钟前、隔着 336 米、早被打死的老记录去锁，还念出它的名字。
            // 现在先验一次：作废（Actor 没了/死了/超出扫描半径）→ **重扫，改锁身边最近的活怪**，
            // 一句多余的话都不加（成功那句照旧是「原生锁定成功/强行锁定成功」，导航起步会念名字）；
            // 连一只活怪都没有才说一句实话。
            if (EnvironmentScanner.IsStaleEnemy(enemy))
            {
                string old = DisplayName(enemy.Name);
                enemy = EnvironmentScanner.NearestLiveEnemy();
                if (enemy == null)
                {
                    A11yLog.Info($"[锁定] 锁怪：上次扫到的 {old} 已经作废（没了/死了/离太远），重扫也没扫到活怪");
                    Speak("附近没有活着的怪");
                    return;
                }
                A11yLog.Info($"[锁定] 锁怪：上次扫到的 {old} 已经作废（没了/死了/离太远）→ 重扫，改锁最近的 {DisplayName(enemy.Name)}");
                EnvironmentScanner.NoteEnemySpoken(enemy.Actor, enemy.Name);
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
                // 上面刚验过，正常到不了这里：只留一句实话，不再念旧名字。
                A11yLog.Info($"[锁定] 锁怪：{name} 刚验完又没了 → 放弃");
                Speak("目标没了");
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

            if (forcedOnTarget)
            {
                // 已经在目标上：再按一下 = 解锁，两半一起解（游戏那一半的开关只对手动锁生效，
                // 自动锁/技能锁状态下再调它不会解锁、反而会锁一个它自己挑的目标，所以先判一下）。
                // 2026-10-28：先把"正在转过去的镜头"和"还没做的重试"一起取消——不然刚说完"已解锁"，
                // 转完那一拍又会替你把原生锁挂回去（见 CameraTurnKeys.CancelSeek）。
                CameraTurnKeys.CancelSeek("再按一次回车＝解锁");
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

            // 2026-11-07（只走手柄那条路）：游戏已经手动锁着它、mod 槽还没装 —— 这一下按"锁定"算：
            // 补装带路锁槽（短按报方位、双击传送、带路导航全挂在槽上），说一句「已锁定」；
            // 再说一次才走上面那个解锁。这种局面（跟随锁定回锁、或我们上次没装成）以前会直接掉进
            // "解锁"分支——用户长按想锁，结果锁被解掉了。
            if (nativeOnTarget && alwaysForceSlot && HasManualLock(pawn))
            {
                double m = DistanceMeters(pawn, target);
                bool ok = InstallForcedSlot(target, name, m, "游戏已锁着它，补装带路锁槽", speak: false);
                A11yLog.Info($"[锁定] 手柄路：游戏已经手动锁着 {name}（约 {m:F0} 米）→ 补装带路锁槽"
                              + (ok ? "成功" : "失败"));
                Speak(ok ? "已锁定" : "锁不了");
                return;
            }

            if (nativeOnTarget)
            {
                // 键盘那条路（回车原生锁上了就不装槽）：再按一下 = 解锁；自动锁/技能锁不硬解。
                CameraTurnKeys.CancelSeek("再按一次回车＝解锁");
                bool manualNative = HasManualLock(pawn);
                if (manualNative) CallLock(pawn, null, $"解除对 {name} 的锁定");
                else A11yLog.Info($"[锁定] 解锁：{name} 是游戏自己锁上的（自动锁/技能锁），游戏那一半不硬解");
                bool nativeStill = ReferenceEquals(LockedActor(pawn), target);
                A11yLog.Info($"[锁定] 解锁 {name}｜游戏锁定还剩={nativeStill}、强行锁定还剩=False");
                if (nativeStill && !manualNative) Speak("游戏自己锁的，解不掉");
                else if (nativeStill) Speak("解不掉");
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
                // 全挂在锁槽上）。装锁失败（例如玩家刚开了背包）只进日志——"原生锁定成功"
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
            // 2026-10-28 用户口径：先退到强行锁定 + 规划路线；**10 米以外**再把镜头转过去、
            // 转好连试两次原生锁（10 米以内不转也不重试）。这一段一句播报都不加。
            A11yLog.Info($"[锁定] 游戏拒绝锁定 {name}（约 {meters:F0} 米）：不在镜头里/太远/被挡 → 强行锁定 + 规划路线");
            ForceLockFallback(pawn, target, name, meters, "游戏不认");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[锁定] 锁怪异常: {ex.Message}");
        }
    }

    /// <summary>只装 mod 锁槽（不一定出声），返回是否装上。两处共用：
    /// ① 原生锁不上时的兜底（<see cref="ForceLockFallback"/>，要出声）；
    /// ② 手柄那条路"原生锁上了、但锁槽还要装上"（<paramref name="speak"/> = false，结果那句由主流程说）。
    /// 守卫与手柄长按一致：教学序章地图 / mod 的门开着 → <see cref="NavMenu.ForceLockEnemy"/> 直接拒绝。</summary>
    static bool InstallForcedSlot(AActor target, string name, double meters, string why, bool speak)
    {
        if (target == null || target.IsDestroyed) return false;

        // 玩家可能刚开了背包/商店：这时候装锁 + 起导航是"在菜单背后偷偷跑"，不能干。
        // （2026-10-27 前这里写的是"转向那一秒里"，那段自动转向已撤，只剩"按下去到装锁之间"这一瞬。）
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
    /// （<c>interrupt: false</c>），一般排在这句后面，两不相干。</para>
    ///
    /// <para><b>2026-10-27：装锁前先给自动转视角落闸</b>（<see cref="AutoPath.NoteMonsterForcedLock"/>）。
    /// 为什么要抢在装锁之前：<see cref="NavMenu.ForceLockEnemy"/> 会**同步**装槽 + 起导航，导航一起来
    /// 就触发一次路线重算、本类那 30ms 的泵下一拍就会接管镜头（实机日志：装锁到接管只隔 97 毫秒）。
    /// 落闸之后再装，那一次重算就不算恢复；玩家按 Tab 重询才接回（用户口径）。
    /// 装锁失败（教学图/门开着/界面开着）→ 撤回这道闸，别把下一段导航的镜头也焊死。</para>
    ///
    /// <para><b>2026-10-28：装完按距离决定要不要转镜头</b>。10 米以外 → <see cref="BeginTurnThenRetryNative"/>
    /// （转过去 + 连试两次原生锁）；10 米以内 → 不转也不重试，就停在强行锁定。
    /// 这一段全程静默：装锁那句「强行锁定成功」照旧，转镜头与重试一句新播报都没有。</para></summary>
    static bool ForceLockFallback(AActor pawn, AActor target, string name, double meters, string why)
    {
        if (target == null || target.IsDestroyed) { Speak($"{name}已经没了"); return false; }
        AutoPath.NoteMonsterForcedLock();          // 必须先落闸：下面装锁会同步起导航并触发重算
        if (!InstallForcedSlot(target, name, meters, why, speak: true))
        {
            AutoPath.ReleaseMonsterForcedLock();   // 没装上：把闸还回去（装锁失败前不会起导航）
            return false;
        }
        A11yLog.Info($"[锁定] 强行锁定成功：{name}（{why}，约 {meters:F0} 米）——镜头与攻击不会跟着它，但导航带路已开工");
        Speak("强行锁定成功");

        if (meters > TurnCameraMinMeters)
            BeginTurnThenRetryNative(pawn, target, name, meters);
        else
            A11yLog.Info($"[锁定] {name} 只有约 {meters:F1} 米（{TurnCameraMinMeters:F0} 米以内）→ 不转镜头、也不再试原生锁");
        return true;
    }

    /// <summary>强行锁定之后、把准心转过去对准它，转好再连试两次原生锁定（2026-10-28 用户口径）。
    ///
    /// <para><b>为什么先查"游戏此刻锁没锁别人"</b>：我们这支只在"游戏拒绝了原生锁"之后才走到，
    /// 但那一刻游戏可能挂着一把<b>自动锁/技能锁</b>（被打锁攻击者、定身跟踪那类，清不掉也不该清）。
    /// 两套东西同时拧镜头正是 2026-10-27 花屏的现场，所以这种时候<b>宁可不转</b>——玩家手上已经有一把
    /// 游戏锁了。<b>手动锁</b>在更早的 <see cref="ClearForeignLock"/> 里已经清掉，到这儿只剩自动/技能锁。</para>
    ///
    /// <para><b>镜头别转歪</b>：转向用的还是"方向键那一档"速度的闭环（<c>CameraTurnKeys.SeekTo</c>：
    /// 每 30 毫秒量一次误差、按比例喂、容差 2.5°/3°、最多 2 秒），玩家一按方向键立刻交还控制。</para></summary>
    static void BeginTurnThenRetryNative(AActor pawn, AActor target, string name, double meters)
    {
        try
        {
            if (target == null || target.IsDestroyed) return;

            var cur = LockedActor(pawn);
            if (cur != null && !ReferenceEquals(cur, target))
            {
                A11yLog.Info($"[锁定] {name} 约 {meters:F0} 米：游戏此刻锁着 {ActorName(cur)}（自动锁/技能锁），"
                             + "不转镜头（两套镜头一起拧就是花屏的现场）→ 就停在强行锁定");
                return;
            }

            A11yLog.Info($"[锁定] {name} 约 {meters:F0} 米（超过 {TurnCameraMinMeters:F0} 米）→ 把准心转过去，转好连试两次原生锁");
            CameraTurnKeys.SeekTo(target, aimed =>
            {
                if (!aimed)
                {
                    A11yLog.Info($"[锁定] 镜头没转到 {name}（超时/被闸拦下/没拿到控制器）→ 不再试原生锁");
                    return;
                }
                RetryNativeLock(target, name, 1);
            });
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[锁定] 转镜头补救异常: {ex.Message}");
        }
    }

    /// <summary>转好镜头之后的原生锁重试（最多两次，<paramref name="attempt"/> = 1 或 2；第一次成了就不试第二次）。
    /// <para><b>为什么两次之间要隔一会儿</b>：控制器朝向是我们刚写进去的，相机的视口投影要慢几帧才跟上，
    /// 同一帧连调两次等于只调了一次。所以第一次立刻试，没成隔 <see cref="NativeRetryGapMs"/> 再试
    /// （由 <c>CameraTurnKeys.RunAfter</c> 在这支现成的 30ms 泵上补一次，不新起定时器）。</para>
    /// <para>每次调用之前都先 <see cref="ClearForeignLock"/>：上一次失败时游戏可能顺手锁了另一只，
    /// 留着它这一次调用就会变成"解锁"。</para>
    /// <para><b>成了也不出声</b>（用户 2026-10-28：「不用加播报」）：只写日志；带路锁槽照旧留着
    /// （短按下键报方位、双击传送都还挂在上面）。</para></summary>
    static void RetryNativeLock(AActor target, string name, int attempt)
    {
        try
        {
            if (target.IsDestroyed) { A11yLog.Info($"[锁定] 重试原生锁：{name} 已经没了 → 放弃"); return; }
            if (WorldEntityScanner.IsDormantBossBody(target, out _))
            {
                A11yLog.Info($"[锁定] 重试原生锁：{name} 已经成了「还没上场的那具」（同场另一具在战斗）→ 放弃");
                return;
            }
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null) { A11yLog.Info("[锁定] 重试原生锁：拿不到玩家角色 → 放弃"); return; }

            // 玩家可能已经在这几百毫秒里把锁解了（回车再按一次 / Alt+回车 全解）：锁槽没了就不许再挂回去。
            if (!NavMenu.IsEnemyLockedOn(target))
            {
                A11yLog.Info($"[锁定] 重试原生锁：{name} 的强行锁定已经被解掉了 → 不重试（玩家刚解锁）");
                return;
            }

            ClearForeignLock(pawn, target);
            double meters = DistanceMeters(pawn, target);
            if (TryLock(pawn, target, name))
            {
                A11yLog.Info($"[锁定] 转镜头后原生锁定成功（第 {attempt} 次，约 {meters:F0} 米）：{name}"
                             + "——镜头与攻击现在都跟着它了；带路锁槽照旧留着");
                NavMenu.NoteLockAttached();
                return;
            }

            if (attempt < NativeRetryAttempts)
            {
                A11yLog.Info($"[锁定] 第 {attempt} 次重试原生锁没成（约 {meters:F0} 米）→ {NativeRetryGapMs} 毫秒后再试一次");
                CameraTurnKeys.RunAfter(NativeRetryGapMs, () => RetryNativeLock(target, name, attempt + 1));
                return;
            }
            A11yLog.Info($"[锁定] {NativeRetryAttempts} 次重试原生锁都没成（约 {meters:F0} 米）→ 就停在强行锁定");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[锁定] 重试原生锁异常: {ex.Message}");
        }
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
    /// （游戏自己的开关口径：当前是手动锁就解锁，否则锁一个它自己挑的最优目标）。
    /// <para><b>2026-10-27 起 <c>internal</c></b>：跟随锁定怪物（<c>BM\Battle\FollowLock.cs</c>）回锁时
    /// 复用这一个入口（同一行日志），两处不必各写一份。</para></summary>
    internal static void CallLock(AActor pawn, AActor? target, string what)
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

    /// <summary>玩家到目标的<b>三维</b>距离（米）。<b>为什么带高度差</b>（2026-10-28）：
    /// "10 米以内不转镜头"这条判据必须跟游戏"能不能锁"用同一把尺子（<c>IsCameraLockTargetTooFar</c>
    /// 量的是三维），不然站在台阶正下方 8 米、怪在头顶 15 米的场合会被判成"很近"，该转的不转。</summary>
    static double DistanceMeters(AActor pawn, AActor target)
    {
        try
        {
            var a = pawn.GetActorLocation();
            var b = target.GetActorLocation();
            double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0;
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
