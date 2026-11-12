using System.Collections.Generic;
using b1.EventDelDefine;   // 2026-10-12 §2.2：Del_UnitDead / Del_Void_Actor / Del_EnterInteractActiveArea / Del_Param_APawn
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 导航锁定与剧情路线菜单（2026-08-10 定稿）：
/// 长按上键 → 弹出剧情路线菜单：当前章节全部站点按主线顺序列出（念「序号、站名、距离」，见 StationText），
/// 十字键上下翻站，A 键锁定并自动导航，再长按上键退出。
/// 不做任何进度记录/死亡判定（血条"死"信号不可靠，玩家自己掌握进度，乱跳站自行承担路线断裂）。
/// 四个独立锁定槽（左键建筑/下键怪物/右键交互/上键剧情），互不读写：
/// 长按哪个键锁定，就只有长按同一个键才能解锁；解锁只停自己发起的导航（RouteFollower.StopIfOwner）。
/// 剧情菜单（Selecting）打开期间有效按键：十字键上/下=翻站、右=传送询问、左=重播当前项、
/// A 键确认、上键长按退出（2026-09-19 恢复十字键；当日早些时候因第六章十字键"下"会召唤筋斗云
/// 曾临时改到左摇杆，后由 CloudMoveGate 接管招云——菜单/确认框开着时闸门一律不放行招云，
/// 误触风险消失，摇杆那套菜单操作已按用户要求清理）。
/// 传送确认（TeleportConfirm）两来源（2026-08-23；08.22.5 入口改双击）：剧情菜单选定站（菜单传送）
/// + 锁定点双击对应键（左=建筑锁/右=交互锁/下=怪物锁，_teleportPending 非空=锁定点来源）；
/// 十字键左右选确认/取消，A 键定，长按上键退出，
/// 传送完成自动解除导航与四个锁定槽（OnTeleportArrived）。
/// </summary>
public static class NavMenu
{
    /// <summary>
    /// 模式机：Selecting = 剧情路线菜单（长按上键打开）；
    /// TeleportConfirm = 传送确认（两来源，2026-08-23；08.22.5 入口改双击：剧情菜单选定某站后单击右键进入；
    /// 或锁定点双击对应键进入——左=建筑锁/右=交互锁/下=怪物锁，_teleportPending 非空即锁定点来源，左右切确认/取消，A键定）。
    /// </summary>
    public enum Mode { Idle, Selecting, TeleportConfirm }

    public static Mode CurrentMode { get; private set; } = Mode.Idle;

    static NavMenu()
    {
        // 到达目标 → 自动解锁对应锁定槽。
        // 按导航发起者（owner）引用解锁，不按名字比对（重名目标不会误清别的槽）。
        // 2026-08-11：Arrived 由跟随线程触发，切回游戏线程再改锁槽（锁槽平时由游戏线程
        // 按键处理读写，跨线程直写是竞态隐患——引用赋值原子≠状态一致）。
        // 系统导航（无 owner）已移除：所有导航都由锁槽发起，必有 owner。
        RouteFollower.Arrived += name =>
        {
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    var owner = RouteFollower.CurrentOwner as NavPoint;
                    // 交互物锁（右键）：到达后保留锁定，不在此解锁。
                    // 之后由"开箱/采集自动解锁"（PollLockedTarget）或"长按右键手动解锁"解除。
                    if (owner != null && !ReferenceEquals(owner, _interactLock))
                        UnlockSlot(owner);
                }
                catch { }
            });
        };

        // Boss 被击败 → 若正是当前锁定目标，就地收工（2026-09-19 王灵官：详见 OnBossDefeated）
        Battle.DefeatSpeaker.Defeated += OnBossDefeated;

        // 剧情把玩家挪走了（CG 里被演出送到下一站）→ 导航侧已自行停止，这里把锁槽也解开，
        // 免得锁槽一直挂着"已锁定"、下次短按上键还提示在导航（2026-09-19）
        RouteFollower.AutoStopped += reason =>
        {
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    var owner = RouteFollower.CurrentOwner as NavPoint;
                    if (owner != null) UnlockSlot(owner);
                }
                catch { }
            });
        };
    }

    /// <summary>Boss 被击败 → 若它正是当前锁定的导航目标，就地收工（2026-09-19 第六章王灵官实测）。
    /// 由来：剧情站多为"静态坐标兜底"（锁槽 Actor=空），巡检的自动解锁对静态坐标目标直接跳过；
    /// "已击败"又只播报不通导航 → 打完 Boss、剧情 CG 把玩家挪到下一站后，锁还指着旧竞技场坐标，
    /// CG 结束的"自动重询"接力出一个落脚点、声呐朝反方向响，要把玩家带回空场地。
    /// 现在击败谁就只收谁那一趟（按名字比对，收工按 owner 引用停，不误停别的锁）。</summary>
    static void OnBossDefeated(string defeatedName)
    {
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                if (NameHits(_storyLock, defeatedName))
                {
                    A11yLog.Info($"[NavMenu] {defeatedName} 已击败：剧情锁收工");
                    // 名字不重复念：交给 DefeatSpeaker.Defeated 的那句只是"目标已击败，导航结束"，
                    // 击败横幅那句由 DefeatBannerSpeaker 按游戏横幅播（2026-10-13 起）
                    AutoUnlock(_storyLock, "目标已击败，导航结束");
                }
                if (NameHits(_enemyLock, defeatedName))
                {
                    A11yLog.Info($"[NavMenu] {defeatedName} 已击败：怪物锁收工");
                    AutoUnlock(_enemyLock, "目标已击败，导航结束");
                }
            }
            catch (Exception ex) { A11yLog.Warning($"[NavMenu] 击败收工异常: {ex.Message}"); }
        });
    }

    /// <summary>锁定目标名与击败名是不是同一个目标：归一化后整名相等，或去掉区域前缀（"·" 前）后相等
    /// （兼容"灰烬林-火燎一关" vs 单位名"火燎一关"、"王灵官" vs "王灵官·真身"）。</summary>
    static bool NameHits(NavPoint? t, string defeatedName)
    {
        if (t == null || string.IsNullOrEmpty(t.Name) || string.IsNullOrEmpty(defeatedName)) return false;
        var a = AreasData.NormalizeName(t.Name);
        var b = AreasData.NormalizeName(defeatedName);
        if (a == "" || b == "") return false;
        if (a == b) return true;
        int ia = a.LastIndexOf('·'), ib = b.LastIndexOf('·');
        if (ia >= 0 && a.Substring(ia + 1) == b) return true;
        if (ib >= 0 && b.Substring(ib + 1) == a) return true;
        return false;
    }

    public class NavPoint
    {
        public string Name = "";
        public float X, Y, Z;
        public AActor? Actor;   // 动态目标（怪物/Boss）实时跟踪用
        public StoryData.StoryStation? Station;   // 剧情站（2026-09-19）：短按上键实时播报时重新解析，Boss 出生后能拿到真身
        public int InteractCounterAtLock = -1;   // 交互物锁定时的交互计数（-1=非交互物锁定）
        public EBGUInteractUnitState? InteractStateAtLock;   // 锁定时的持久状态（null=未记录；2026-08-31 门解锁修复）
        /// <summary>重捕次数（2026-09-19 锁定自愈）：目标销毁后自动找同名的重捕了几次。
        /// 0 = 从没丢过。用在日志和"重捕上限"判断上。</summary>
        public int ReacquireCount;
        /// <summary>上次尝试重捕的时刻（TickCount）。节流用，别每 500ms 巡检都全量枚举。</summary>
        public int LastReacquireMs;
        /// <summary>丢了多少次（含"这次又丢了"）。到上限就不再重捕，免得永久卡着一个死目标。</summary>
        public int LostCount;
    }

    /// <summary>最近锁定的那个槽（2026-09-19）：同时锁了多个时，短按上键优先报"刚锁的那个"。</summary>
    static NavPoint? _lastLockSlot;

    /// <summary>锁定机制最近一次"挂上目标"的时刻（UTC 毫秒；0 = 这次会话还没挂过）。
    /// <para>用途只有一个（2026-10-09 路标声呐，计划 §3.5）：<c>\</c>／手柄短按上键那一下要在
    /// "锁定的目标"与"声呐钉着的目标"这两根<b>同级</b>的钩子之间挑一个——用户口径"看谁后挂"。
    /// 声呐那边的时刻是 <c>WaypointSonar.MarkerAttachedAtMs</c>，<b>两边必须用同一个时钟</b>
    /// （Environment.TickCount 会绕圈，跨圈比较会翻车，所以都用 UTC 毫秒）。</para>
    /// <para>什么时候记：四个锁槽挂上／改挂那一下（<see cref="NoteLockAttached"/> 的四个调用点），
    /// 外加游戏<b>原生锁</b>成功那两处（键盘回车锁怪走原生锁时不装槽，不记的话"先挂声呐、
    /// 后来用回车锁了怪"会被判成声呐后挂——与用户口径反了）。</para></summary>
    public static long LastLockAttachedMs { get; private set; }

    /// <summary>记一次"刚挂上锁定"（见 <see cref="LastLockAttachedMs"/> 那段注释）。</summary>
    public static void NoteLockAttached() => LastLockAttachedMs = DateTime.UtcNow.Ticks / 10000;

    // ── 剧情路线菜单状态（两级菜单 2026-08-31：线路表 + 站点表）──
    static int _menuCount;                        // 当前列表项数（线路表=线路数；站点表=当前线路站数）
    static int _sel;                              // 当前列表选中下标
    static int _lastMenuIndex;                   // 会话内记住上次选中的站（菜单定位用，非进度记录）
    static int _lastLineSel;                     // 会话内记住上次选中的线路（两级菜单）
    static StoryData.StoryChapter? _menuChapter; // 当前菜单的章节表
    static List<StoryData.StoryLine>? _lines;    // 当前章节线路列表（两级菜单）
    static int _lineSel;                         // 当前线路下标（站点表态用）
    static bool _inStations;                     // false=在线路表选线路；true=在站点表选站点

    // ── 传送确认状态（2026-08-18；锁定点来源 2026-08-23）──
    /// <summary>传送确认当前选中的选项：true=确认，false=取消（十字键左右指定，2026-09-19 二改恢复十字键）。</summary>
    static bool _teleportChoice;
    /// <summary>待传送的锁定目标（2026-08-23）：非 null = 传送确认来自"锁定点短按右键"（锁定点传送；
    /// 剧情来源时此值为 null，走 _menuChapter/_sel）。所有退出确认的路径（A键/长按上/开背包/战斗开始）
    /// 都必须清空，防止下次剧情传送误判来源。</summary>
    static NavPoint? _teleportPending;
    /// <summary>本次锁定点传送是否来自"下键怪物锁"（2026-09-19）：为 true 即按怪物传送处理 ——
    /// **不预载、2 米落点**（2026-10-20 起落点不再退 5 米，见 <see cref="LockedTargetOffsetCm"/>）。
    /// 与 _teleportPending 同生命周期。</summary>
    static bool _teleportPendingFar;

    // ── 四个独立锁定槽（互不冲突：长按哪里锁定，就长按哪里解锁）──
    static NavPoint? _landmarkLock;   // 左键：坐标（土地庙/打坐等）
    static NavPoint? _enemyLock;      // 下键：怪物/Boss（2026-08-17 起锁定即导航，同建筑/交互槽）
    static NavPoint? _interactLock;   // 右键：交互物（原 LT，2026-08-21 迁移）
    static NavPoint? _storyLock;      // 上键：剧情菜单 A 确认的剧情站（2026-08-10 独立槽，不再复用建筑槽）

    // 2026-10-08 清理：IsEnemyLocked（只问"锁了没有"）全仓无人调，判定一律走 IsEnemyLockedOn；已删。

    /// <summary>怪物锁此刻锁着谁（null = 没锁）。回车锁定（<c>A11yMod/GameTargetLock</c>）用它判断
    /// "强行锁定这一半是不是已经在目标上"——原生锁定与强行锁定是两套独立的东西（2026-10-04）。</summary>
    public static AActor? LockedEnemyActor => _enemyLock?.Actor;

    /// <summary>这个目标是不是正被强行锁定（2026-10-04 回车兜底用）。</summary>
    public static bool IsEnemyLockedOn(AActor? actor)
        => actor != null && _enemyLock != null && ReferenceEquals(_enemyLock.Actor, actor);

    /// <summary>怪物锁"还活着、还能用"吗（2026-09-19 招云手势分流用）：锁在 + 目标没消失没判死 = true。
    /// 只在游戏线程刷新（PollLockedTarget 每 ~500ms 一次），其它线程只读这个结果
    /// —— UE 接口不能从轮询线程摸（同款教训见 InvisibleMonitor/RouteFollower）。</summary>
    public static volatile bool EnemyLockUsable;

    /// <summary>刷新 EnemyLockUsable（游戏线程）。锁的目标已消失/已判死 → false，
    /// 让"双击下键"从"怪物传送询问"让位给"招云"（不然打完一只小怪就飞不起来了）。</summary>
    static void RefreshEnemyLockUsable()
    {
        var t = _enemyLock;
        if (t == null) { EnemyLockUsable = false; return; }
        if (t.Actor == null) { EnemyLockUsable = true; return; }   // 静态坐标锁：没有活体可查，按能用算
        try
        {
            if (t.Actor.IsDestroyed) { EnemyLockUsable = false; return; }
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(t.Actor);
            EnemyLockUsable = !(bar != null && bar.IsDead);
        }
        catch { EnemyLockUsable = true; }
    }

    // ── 游戏原生锁的读口（2026-10-05）──────────────────────────
    // 起因（用户实测）：键盘回车锁怪时，原生锁成功之后 mod 这边**故意不装锁槽**
    // （GameTargetLock.LockScannedEnemy 的 alwaysForceSlot，键盘那条路传的是 false），
    // 而 G（血量）、\（朝向）、手柄短按下键这几个"查锁定目标"的入口以前**只看四个锁槽**，
    // 于是原生锁成功那一刻它们全报"没有锁定目标"/"未在导航中"——用户听到的就是这句假话。
    // 改法：这些只读入口改成"锁槽优先，四个槽都空就认游戏此刻锁着的那只"（NativeLockPoint）。
    // 只读、不装槽、不起导航：原生锁自己解了或目标没了，下一拍现读就是 null，不用记账。

    /// <summary>游戏自己（原生锁定）此刻锁着谁（null = 没锁）。UE 接口，只能在游戏线程调。</summary>
    public static AActor? NativeLockedActor()
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            return pawn == null ? null : BGUFunctionLibraryCS.GetUnitLockTargetActor(pawn);
        }
        catch (Exception ex) { A11yLog.Warning($"[NavMenu] 读游戏原生锁异常: {ex.Message}"); return null; }
    }

    /// <summary>游戏原生锁此刻锁着"玩家自己手动锁的那只"吗（游戏线程刷新，其它线程只读；下键短按分流用）。
    /// <para>为什么只认手动锁（<c>ELockTargetWayType.Manual</c>）：下键短按是手柄扫怪的主力键，
    /// 游戏自己挂的自动锁/技能锁要是也算数，那玩家在战斗里想扫怪时会一直被"报那只怪的方位"顶掉
    /// ——那是功能倒退。G / \ 那两个键盘键不做这个限制（都是玩家主动按的，报镜头锁着谁都有用）。</para></summary>
    public static volatile bool NativeManualLockPresent;

    /// <summary>刷新 NativeManualLockPresent（游戏线程，跟锁定巡检 ~500ms 一拍）。</summary>
    static void RefreshNativeLockPresence()
    {
        try
        {
            var a = NativeLockedActor();
            NativeManualLockPresent = a != null && !a.IsDestroyed && IsNativeLockManual();
        }
        catch { NativeManualLockPresent = false; }
    }

    /// <summary>游戏那把锁是不是"手动锁"（玩家/我们锁的），与 <c>GameTargetLock.HasManualLock</c> 同口径。
    /// 自动锁/技能锁状态下游戏那个锁定开关不好惹（再调一下会去锁它自己挑的目标），所以只读它的类型。</summary>
    static bool IsNativeLockManual()
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            var info = pawn == null ? null : BGUFunctionLibraryCS.BGUGetTargetInfo(pawn);
            return info != null && info.LockTargetActor != null && info.LockTargetWayType == ELockTargetWayType.Manual;
        }
        catch { return false; }
    }

    /// <summary>下键短按该走"播报锁定目标"还是"扫怪"：怪物槽锁着 → 播报；
    /// 槽空但游戏**手动原生锁**着 → 也播报（2026-10-05 用户要求"手柄也这么改"）。
    /// 读的是游戏线程刷好的标志，轮询线程上不碰 UE 接口。</summary>
    public static bool HasEnemyLockOrNative => _enemyLock != null || NativeManualLockPresent;

    /// <summary>是否已锁定建筑（左键双击传送询问入口判断用，08.22.5）。</summary>
    public static bool IsLandmarkLocked => _landmarkLock != null;

    /// <summary>是否已锁定交互物（右键双击传送询问入口判断用，08.22.5）。</summary>
    public static bool IsInteractLocked => _interactLock != null;

    // ── XInputPoller 事件入口（均已在游戏线程）─────────────────

    /// <summary>教学序章地图（打二郎神）：导航全部静默透传，不干扰教学引导。</summary>
    static bool TutorialBlocked()
    {
        if (!GameState.IsTutorialMap) return false;
        A11yLog.Debug("[NavMenu] 守卫: 教学序章地图，导航静默");
        return true;
    }

    /// <summary>长按左光标（只管建筑锁）：菜单/传送确认中→忽略（菜单只有上键长按能退出）；
    /// 建筑已锁定→解锁（仅当导航由建筑锁发起才停，不误伤别人导航）；否则锁定刚播报的建筑（土地庙/打坐点）。</summary>
    public static void OnLeftLongPress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode != Mode.Idle) return;   // 仅空闲态可锁定（Selecting/TeleportConfirm 装聋，2026-08-23 防传送确认中误触发）
        if (_landmarkLock != null)
        {
            RouteFollower.StopIfOwner(_landmarkLock);
            _landmarkLock = null;
            Speak("已解锁");
            return;
        }
        LockBuilding();
    }

    /// <summary>长按上光标（只管剧情锁+菜单）：菜单中→退出；剧情已锁定→解锁（仅当导航由剧情锁发起才停）；
    /// Idle→呼出剧情路线菜单。不碰建筑/怪物/交互锁。2026-08-18/08-23：传送确认态长按上键→按来源退回
    /// （剧情来源回剧情菜单，锁定点来源回空闲并保留导航），再长按上键退出。</summary>
    public static void OnUpLongPress()
    {
        if (TutorialBlocked()) return;
        // 设置菜单开着 → 不开这一套剧情菜单（2026-09-22）：两套菜单同时在门里会各认一半按键、
        // 玩家不知道自己在跟谁说话。设置菜单里的「剧情站点」是同一个 _storyLock 槽，
        // 关掉设置菜单再长按上键，看到的还是它锁的那个站（状态不分叉）。
        if (SettingsMenu.IsOpen) return;
        if (CurrentMode == Mode.TeleportConfirm)
        {
            A11yLog.Info("[NavMenu] 传送确认长按上键：回剧情菜单");
            ExitTeleportConfirm();
            Speak("已取消传送");
            return;
        }
        if (CurrentMode == Mode.Selecting)
        {
            // 站点表态：长按上键返回线路表；线路表态：退出菜单
            if (_inStations)
            {
                _inStations = false;
                _sel = _lineSel;
                _menuCount = _lines?.Count ?? 0;
                Speak("返回线路列表，" + SpeakCurrentText());
                return;
            }
            Exit("退出导航");
            return;
        }
        if (_storyLock != null)
        {
            RouteFollower.StopIfOwner(_storyLock);
            _storyLock = null;
            Speak("已解锁");
            return;
        }
        // 呼出闸（2026-10-05 用户要求）：主/支线站点菜单**只在战斗主界面能呼出，其他页面一律不允许**
        // （与 F3 设置菜单同一道闸，判据在 MenuGate 里）。放在最后这一行之前 = 只拦"要开门"那一下；
        // 上面那些分支（回线路表/退出菜单/取消传送/解剧情锁）一个字都不受影响——
        // 门开着时人可能已经走进背包/土地庙，那时候长按上键必须还能退出（2026-08-11 那条口径不变）。
        // 手柄那条路以前只被 XInputPoller 的 inputBlocked 挡着，mod 清单没收录的页面（大地图/拍照/炼丹）
        // 照样开得出来；键盘走 KeyBindings.OnStoryMenuKey 也是同一个洞。这一天两处一起堵上。
        if (!MenuGate.CanOpenInBattle(out string menuWhy))
        {
            A11yLog.Info($"[NavMenu] 长按上键：不开剧情站点菜单（只在战斗主界面能呼出，{menuWhy}）");
            return;
        }
        OpenStoryMenu();
    }

    /// <summary>
    /// 剧情路线菜单（2026-08-10 定稿）：列出当前章节全部站点（主线顺序），十字键上下翻站、A 键锁定导航。
    /// 不做任何进度记录——玩家自己掌握进度，乱跳站自行承担路线断裂。
    /// </summary>
    static void OpenStoryMenu()
    {
        try
        {
            int chapter = StoryData.GetCurrentChapter();
            if (chapter <= 0)
            {
                Speak("不知道现在在第几章，无法推荐剧情站点");
                return;
            }
            _menuChapter = StoryData.GetChapter(chapter);
            if (_menuChapter == null)
            {
                A11yLog.Warning($"[NavMenu] 剧情表未加载（chapter={chapter}）");
                Speak("剧情数据加载失败");
                return;
            }
            _lines = StoryData.GetLines(_menuChapter);
            if (_lines.Count == 0)
            {
                A11yLog.Warning($"[NavMenu] 剧情表无线路（chapter={chapter}）");
                Speak("剧情数据加载失败");
                return;
            }
            _inStations = false;
            _lineSel = _lastLineSel >= 0 && _lastLineSel < _lines.Count ? _lastLineSel : 0;
            _sel = _lineSel;
            _menuCount = _lines.Count;
            CurrentMode = Mode.Selecting;
            A11yLog.Info($"[NavMenu] 剧情菜单: 第{chapter}章 {_menuChapter.Name} 共{_lines.Count}条线路");
            // 合并成一句播报：两次打断式连发第二句会掐掉第一句（2026-08-10 修复）
            var first = SpeakCurrentText();
            var msg = $"剧情菜单，{_menuChapter.Name}，共{_lines.Count}条线路";
            if (!string.IsNullOrEmpty(first)) msg += "，" + first;
            Speak(msg);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[NavMenu] 打开剧情菜单异常: {ex.Message}");
            Exit("菜单打开失败");
        }
    }

    /// <summary>播报当前菜单项。</summary>
    static void SpeakCurrent() => Speak(SpeakCurrentText());

    /// <summary>当前选中的线路（站点表态用）；null=无效。</summary>
    static StoryData.StoryLine? CurrentLine =>
        _lines != null && _lineSel >= 0 && _lineSel < _lines.Count ? _lines[_lineSel] : null;

    /// <summary>当前选中的站点（站点表态用）；null=无效。</summary>
    static StoryData.StoryStation? CurrentStation
    {
        get
        {
            var line = CurrentLine;
            if (line == null || _sel < 0 || _sel >= line.Route.Count) return null;
            return line.Route[_sel];
        }
    }

    /// <summary>拼装当前菜单项播报文本：**只念「序号、名字」**——线路表「1、主线」，站点表「6、浮屠界-下层」。
    /// 2026-10-03 用户要求精简（原话「第6站，共49站，浮屠界-下层，土地庙，右后方，175米，不要播报这么冗长，
    /// 直接6、浮屠界下层就好」；这条精简在 docs/设置菜单-实施计划.md §11 遗留问题第 1 条挂了很久）。
    /// 砍掉的信息都有别处接着说：类型/可选/隐藏/最后一站/坐标可能不准在**锁定那一刻**由
    /// <see cref="LockStationCore"/> 一并念（「已锁定，名字，方位，N米，…」）；线路条数与每线站数在
    /// 开菜单（"共N条线路"）和进线路（"进入主线，共49站"）时各报一次，浏览时不必重复。
    /// 2026-10-03 当天追加（用户原话「那个6、浮屠戒，后面也带上距离吧」）：**站点行末尾把距离加回来**
    /// （「6、浮屠界-下层，175米」），方位仍不念（锁定那一刻会念）。距离要解析站点坐标，
    /// 所以翻站又走一次 <see cref="StoryData.ResolveStation"/>（含全场景交互物枚举 + 坐标校准记录），
    /// 这是用户点名要的代价；解析不到（没走到附近/actor 没出生）就只念序号与站名。</summary>
    static string SpeakCurrentText()
    {
        if (CurrentMode != Mode.Selecting || _menuCount == 0 || _menuChapter == null) return "";

        // 线路表态：报"1、主线"（原来的"第1条，共4条，主线，共49站"与开菜单那句"共4条线路"重复；
        // 线路行不带距离——线路没有自己的坐标，用户要的是站点行）
        if (!_inStations)
        {
            if (_lines == null || _sel < 0 || _sel >= _lines.Count) return "";
            var line = _lines[_sel];
            return $"{_sel + 1}、{line.Name}";
        }

        var st = CurrentStation;
        if (st == null) return "";
        return StationText(st, _sel, _menuCount);
    }

    /// <summary>站点播报文本（菜单与设置面板共用，2026-09-22 从 SpeakCurrentText 抽出）：
    /// 「6、浮屠界-下层，175米」＝序号 + 站名 +（解析得到时）距离。两套入口念法必须一致，否则同一个站两个说法。
    /// 2026-10-03 定稿：类型/可选/隐藏/最后一站/方位/坐标可能不准都不再念（精简），
    /// 只有距离按用户要求留在行尾；方位与类型在锁定那一刻由 <see cref="LockStationCore"/> 念。
    /// total：只为了不改两处调用方的签名而留着，播报里不再念（原来念的是"共N站"）。</summary>
    public static string StationText(StoryData.StoryStation st, int index, int total)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(index + 1).Append('、').Append(st.Name);
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        if (playerPos != null)
        {
            try
            {
                var res = StoryData.ResolveStation(st, playerPos.Value.X, playerPos.Value.Y, playerPos.Value.Z);
                if (res != null)
                {
                    double dx = res.Pos.X - playerPos.Value.X, dy = res.Pos.Y - playerPos.Value.Y;
                    double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                    sb.Append('，').Append((int)System.Math.Round(dist)).Append('米');
                }
                else
                {
                    A11yLog.Info($"[NavMenu] 剧情点未匹配（菜单播报）: {st.Name}");
                }
            }
            catch (Exception ex) { A11yLog.Warning($"[NavMenu] 菜单播报解析站点异常: {ex.Message}"); }
        }
        return sb.ToString();
    }

    /// <summary>菜单上键：上一站（仅 Selecting）。</summary>
    public static void OnUp()
    {
        if (CurrentMode != Mode.Selecting || _menuCount == 0) return;
        _sel = (_sel - 1 + _menuCount) % _menuCount;
        SpeakCurrent();
    }

    /// <summary>菜单下键：下一站（仅 Selecting）。</summary>
    public static void OnDown()
    {
        if (CurrentMode != Mode.Selecting || _menuCount == 0) return;
        _sel = (_sel + 1) % _menuCount;
        SpeakCurrent();
    }

    /// <summary>菜单确认键（仅 Selecting）：锁定当前站并启动导航。</summary>
    public static void OnConfirm()
    {
        if (CurrentMode != Mode.Selecting || _menuCount == 0 || _menuChapter == null) return;

        // 线路表态：A 键进入站点表
        if (!_inStations)
        {
            if (_lines == null || _sel < 0 || _sel >= _lines.Count) return;
            _lineSel = _sel;
            _lastLineSel = _sel;
            _inStations = true;
            var line = _lines[_lineSel];
            _menuCount = line.Route.Count;
            _sel = _lastMenuIndex >= 0 && _lastMenuIndex < _menuCount ? _lastMenuIndex : 0;
            if (_menuCount == 0)
            {
                A11yLog.Warning($"[NavMenu] 线路无站点: {line.Name}");
                _inStations = false;
                _menuCount = _lines.Count;
                Speak("该线路没有站点");
                return;
            }
            A11yLog.Info($"[NavMenu] 进入线路: {line.Name} 共{_menuCount}站");
            Speak($"进入{line.Name}，共{_menuCount}站，" + SpeakCurrentText());
            return;
        }

        var st = CurrentStation;
        if (st == null) return;
        _lastMenuIndex = _sel;   // 会话内记住菜单位置（下次打开定位到这里）
        var menuChapter = _menuChapter;
        ExitMenuState();         // 先收菜单再锁站（原逻辑：锁定播报时菜单已经不在门里）
        LockStationCore(st, menuChapter);
    }

    /// <summary>收菜单态（不播报、不动锁与导航）。</summary>
    static void ExitMenuState()
    {
        CurrentMode = Mode.Idle;
        _menuCount = 0;
        _menuChapter = null;
        _lines = null;
        _inStations = false;
    }

    /// <summary>锁定剧情站并开始导航：菜单 A 键与设置面板「剧情站点 → 导航」共用（2026-09-22 抽出）。
    /// 两套入口必须是同一段代码——不然同一个站会念出两种说法、锁定行为也会各写一份。
    /// 站点解析不到 → 已播报原因并返回 false。</summary>
    static bool LockStationCore(StoryData.StoryStation st, StoryData.StoryChapter? chapter)
    {
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        StoryData.StationResolve? res = null;
        if (playerPos != null)
        {
            try { res = StoryData.ResolveStation(st, playerPos.Value.X, playerPos.Value.Y, playerPos.Value.Z); }
            catch { }
        }
        if (res == null || playerPos == null)
        {
            A11yLog.Warning($"[NavMenu] 剧情点未匹配: {st.Name} (chapter={chapter?.ChapterId ?? 0})");
            Speak($"未找到{st.Name}，走到附近再试");
            return false;
        }

        // 剧情锁独立槽（2026-08-10：不再复用建筑槽——剧情导航只能由长按上键解锁）
        _storyLock = new NavPoint
        {
            Name = st.Name,
            X = res.Pos.X, Y = res.Pos.Y, Z = res.Pos.Z,
            Actor = res.Actor,
            Station = st,   // 短按上键实时播报时重新解析用（Boss 出生后能拿到真身坐标，2026-09-19）
        };
        _lastLockSlot = _storyLock;
        NoteLockAttached();   // 锁定挂上时刻（路标声呐"后挂优先"比较用，2026-10-09）

        A11yLog.Info($"[NavMenu] 锁定剧情第{chapter?.ChapterId ?? 0}章站点: {st.Name} ({(res.Actor != null ? "实时目标" : "静态坐标兜底")})");

        double dx = res.Pos.X - playerPos.Value.X;
        double dy = res.Pos.Y - playerPos.Value.Y;
        double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
        double az = CalcAzimuth(playerPos.Value, res.Pos.X, res.Pos.Y);
        var dir = EnvironmentScanner.AzimuthToWord(az);

        var sb = new System.Text.StringBuilder();
        sb.Append("已锁定，").Append(st.Name).Append('，').Append(dir)
          .Append('，').Append((int)System.Math.Round(dist)).Append('米');
        if (st.Optional) sb.Append("，可打可不打");
        if (st.Hidden) sb.Append("，隐藏站");
        if (st.Final) sb.Append("，最后一站");
        if (res.CoordsFallback) sb.Append("，坐标可能不准");
        // 备注播报（2026-08-19 移除：与菜单播报一致，剧情站备注不再念，统一简洁格式）
        Speak(sb.ToString());

        // 近距（<100m）HRTF 方位"叮"
        if (SpatialBeep.IsReady && dist < 100)
            PlayNearBeep(new FVector(res.Pos.X, res.Pos.Y, res.Pos.Z), az, dist);

        StealNavigation(_storyLock);   // 导航归别人 → 撕旧票（锁与导航一一对应）
        // backup = 备用坐标（areas.json 岸边点）：主坐标（Boss 实测水面位置）寻路失败时重试用（2026-08-14）
        // arriveRadius = 本站到达半径覆盖（story.json，米）：坐标压在过场触发盒正中的站收紧到达判定，
        // 免得"已到达"落在盒子外面、人停下却触发不了剧情（2026-09-29 铁球路，见站点的 arriveRadius 字段）
        RouteFollower.StartFollowTo(st.Name, res.Pos.X, res.Pos.Y, res.Pos.Z, _storyLock, res.BackupPos, st.ArriveRadius);
        return true;
    }

    /// <summary>面板路径（设置菜单 →「剧情站点」→ 导航）：等价于在剧情菜单里对当前站按 A 键。
    /// 与长按上键那套**共用同一个 _storyLock 槽和同一段锁定代码**，两套看到的是同一个状态（计划 §2.3①）。</summary>
    public static bool TryLockStation(StoryData.StoryStation st)
        => LockStationCore(st, StoryData.GetChapter(StoryData.GetCurrentChapter()));

    /// <summary>面板路径（设置菜单 →「剧情站点」→ 传送）：**直接传送，不再二次确认**（计划 §2.3②）。
    /// 同图才传（MapBoundsProvider.IsSameMap）；跨图/解析不到 → 已播报原因并返回 false。
    /// 传送本身不动锁定与导航（与菜单路径口径一致，传送落地由 OnTeleportArrived 收尾）。</summary>
    public static bool TryTeleportStation(StoryData.StoryStation st)
    {
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        StoryData.StationResolve? res = null;
        if (playerPos != null)
        {
            try { res = StoryData.ResolveStation(st, playerPos.Value.X, playerPos.Value.Y, playerPos.Value.Z); }
            catch { }
        }
        if (res == null || playerPos == null || !MapBoundsProvider.IsSameMap(res.Pos, st.Name, res.Actor != null, trustedCoords: st.Pos.HasValue))
        {
            A11yLog.Warning($"[NavMenu] 传送执行失败（解析不到/跨图）: {st.Name}");
            Speak("该站传送不了，走过去吧");
            return false;
        }
        A11yLog.Info($"[NavMenu] 传送执行: {st.Name}");
        // 活体落脚点现搜（2026-11-12，只给写了 autoLand 的站）：地名/坐标都不再当落点，
        // 改成在他身边用游戏射线量一圈，落到"脚下真有地、四邻不滑、离他最近"的那块（见 BossLanding）。
        // 找不到就**不传**：这块地形站不住的时候，硬传过去就是摔死，播报说清楚比摔一次有用。
        var landPos = res.Pos;
        bool autoLanded = false;
        if (st.AutoLand)
        {
            string why = "";
            if (TryFindBossLanding(st, res.Actor, res.Pos, out var land, out why))
            {
                landPos = land;
                autoLanded = true;
                A11yLog.Info($"[NavMenu] {st.Name} 落脚点已定: ({land.X:F0},{land.Y:F0},{land.Z:F0}) —— {why}");
            }
            else
            {
                A11yLog.Warning($"[NavMenu] {st.Name} 周围没找到能站的地面 —— {why}");
                Speak($"{st.Name}周围没有能站的地面，这次先不过去");
                return false;
            }
        }
        // 交互点锚点落点（2026-09-24 用户要求"所有传送都改交互点锚点"）：把解析到的土地庙/活体 actor
        // 一并交给 TeleportHelper 统一算落点（带交互数据走游戏自己的锚点，拿不到才退回 2 米固定偏移），
        // 落地后还会自动转向它；跨图判定已在上面的 IsSameMap 做过，这里不再重复。
        // 现搜到落点的站 offset 写 0：距离已经由射线量好了，再退 2 米只会又退出平台。
        TeleportHelper.StartTeleport(st.Name, landPos.X, landPos.Y, landPos.Z,
                                     offsetCm: autoLanded ? 0f : st.TeleportOffsetCm, interactTarget: res.Actor);
        return true;
    }

    // ── 面板路径：交互物（宝箱）导航/传送（2026-09-25 章节宝箱概览）────────────

    /// <summary>面板路径（设置菜单 →「章节宝箱概览」→ 导航）：锁定该交互物并立即开始导航。
    /// 与右键扫描那套**共用同一个 _interactLock 槽、同一段跟随代码和同一套开箱自动解锁巡检**，
    /// 所以"面板锁的箱子，长按右键能解开"，两套入口看到的是同一个状态，不会分叉。
    /// actor=null（这张图里暂时枚举不到它）也允许锁定：按静态坐标导航，只是没有自动解锁。</summary>
    public static bool TryLockInteractPoint(string name, float x, float y, float z, AActor? actor)
    {
        if (actor != null && actor.IsDestroyed) actor = null;
        var t = new NavPoint { Name = name, X = x, Y = y, Z = z, Actor = actor };
        ApplyInteractLock(t, actor);
        long distM = -1; double az = 0;
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        if (playerPos != null)
        {
            double dx = x - playerPos.Value.X, dy = y - playerPos.Value.Y;
            double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
            distM = (long)System.Math.Round(dist);
            az = CalcAzimuth(playerPos.Value, x, y);
        }
        A11yLog.Info($"[NavMenu] 面板锁定交互物: {name} ({(actor != null ? "实时目标" : "静态坐标兜底")}"
                     + $" InteractCounter={t.InteractCounterAtLock} 状态={t.InteractStateAtLock?.ToString() ?? "null"})");
        // 面板路径要说清"锁的是哪个、多远"：右键那套刚扫过所以只念"已锁定"，这里没有上下文
        if (distM >= 0)
            Speak($"已锁定，{name}，{EnvironmentScanner.AzimuthToWord(az)}，{distM}米");
        else
            Speak($"已锁定，{name}");
        if (playerPos != null && SpatialBeep.IsReady && distM >= 0 && distM < 100)
            PlayNearBeep(new FVector(x, y, z), az, distM);

        StealNavigation(t);
        RouteFollower.StartFollowTo(name, x, y, z, t);
        return true;
    }

    /// <summary>面板路径（设置菜单 →「章节宝箱概览」→ 传送）：**直接传送，不再二次确认**（与剧情站口径一致）。
    /// 同图才传（MapBoundsProvider.IsSameMap）；跨图不瞬移——本作没有跨关卡加载，坐标瞬移只会把人丢到
    /// 本图的同名坐标上。传送本身不动锁定与导航（落地由 OnTeleportArrived 收尾）。
    /// <paramref name="trustedCoords"/>（2026-10-01 追加，打坐点坐标兜底要用）：调用方**已经自己按关卡图号
    /// 核对过同图**时置 true——此时目标点没有活体、点名也不在 areas.json 里（如"春秋寨崖像前"），
    /// IsSameMap 认不出图号会退回老边界框逻辑乱判；标成可信即放行"图号判不出"这一步，
    /// **不放宽"确知跨图"的拦截**（判得出编号且确实不同图时照样拒绝）。</summary>
    public static bool TryTeleportInteractPoint(string name, float x, float y, float z, AActor? actor,
                                               bool trustedCoords = false)
    {
        if (!MapBoundsProvider.IsSameMap(new FVector(x, y, z), name, actor != null, trustedCoords))
        {
            A11yLog.Info($"[NavMenu] 宝箱传送：{name} 跨图（不在当前地图），不瞬移");
            Speak("它不在当前地图，传送不了，用剧情站点过去");
            return false;
        }
        A11yLog.Info($"[NavMenu] 宝箱传送执行: {name} @ ({x:F0},{y:F0},{z:F0})");
        // interactTarget：让 TeleportHelper 用游戏自己的交互锚点算落点并落地转向（和剧情站传送同源）
        TeleportHelper.StartTeleport(name, x, y, z, interactTarget: actor);
        return true;
    }

    /// <summary>把一个交互物装进交互锁槽（右键锁定 与 面板宝箱导航 共用）：
    /// 记录交互计数 + 持久状态快照（开箱/拾取后计数或状态变化 → PollLockedTarget 自动解锁，2026-08-31）。
    /// 已有旧锁先收自己那趟导航（StopIfOwner，不误停别人发起的）。</summary>
    static void ApplyInteractLock(NavPoint t, AActor? actor)
    {
        if (_interactLock != null)
        {
            RouteFollower.StopIfOwner(_interactLock);
            _interactLock = null;
        }
        _interactLock = t;
        _lastLockSlot = t;
        NoteLockAttached();   // 锁定挂上时刻（路标声呐"后挂优先"比较用，2026-10-09）
        try
        {
            var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (idata != null)
            {
                t.InteractCounterAtLock = idata.InteractCounter;
                t.InteractStateAtLock = idata.InteractUnitStatePersistent;
            }
        }
        catch { }
    }

    /// <summary>退出菜单（可带提示语）。也清空锁定点传送目标（2026-08-23：开背包等公共清理路径）。</summary>
    static void Exit(string msg)
    {
        ExitMenuState();
        _teleportPending = null;
        if (!string.IsNullOrEmpty(msg)) Speak(msg);
    }

    /// <summary>退出传送确认态（按来源分流，2026-08-23）：锁定点来源 → 回空闲（Idle），锁定与导航全部保留；
    /// 剧情菜单来源 → 回剧情菜单（Selecting，保留当前选站）。</summary>
    static void ExitTeleportConfirm()
    {
        if (CurrentMode != Mode.TeleportConfirm) return;
        if (_teleportPending != null)
        {
            _teleportPending = null;
            CurrentMode = Mode.Idle;
            A11yLog.Info("[NavMenu] 锁定点传送退出确认，回空闲（导航保留）");
        }
        else
        {
            CurrentMode = Mode.Selecting;
            A11yLog.Info("[NavMenu] 退出传送确认，回剧情菜单");
        }
    }

    // ── 传送确认（2026-08-18 剧情菜单来源；2026-08-23 增锁定点来源）──

    /// <summary>
    /// 剧情菜单传送确认入口（单击右十字，2026-08-18 用户定稿——原双击上键改为单击右键）：
    /// 从剧情菜单进入"是否传送到XX"确认态；锁定点传送走三键双击入口（2026-08-23 起，08.22.5 改双击）。
    /// 守护：仅 Selecting 态可用；需同图（MapBoundsProvider.IsSameMap，2026-09-18 图编号判定）。
    /// </summary>
    public static void OnTeleportRequest()
    {
        if (CurrentMode != Mode.Selecting || _menuCount == 0 || _menuChapter == null) return;
        if (!_inStations)
        {
            // 2026-09-19：菜单里十字键右=传送询问，线路表上还没有选中站点 → 给句提示，别让玩家摸黑
            Speak("先选线路（十字键上/下），按A键进入");
            return;
        }
        var st = CurrentStation;
        if (st == null) return;
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        StoryData.StationResolve? res = null;
        if (playerPos != null)
        {
            try { res = StoryData.ResolveStation(st, playerPos.Value.X, playerPos.Value.Y, playerPos.Value.Z); }
            catch { }
        }
        if (res == null || playerPos == null)
        {
            A11yLog.Warning($"[NavMenu] 传送：剧情点未匹配: {st.Name}");
            Speak($"未找到{st.Name}，走到附近再试");
            return;
        }
        // 同图判定（2026-09-18 重做：比"图编号"，不再只看边界框——第 5 章地图资产加载不到，
        // 老边界框会拿别章地图的框硬套，把同图的春秋寨判成"不在当前地图"。详见 MapBoundsProvider.IsSameMap）
        // 2026-10-01：站点自带实测坐标（story.json 写了 x/y/z）多传一个 trustedCoords——
        // 第 6 章「识蕴（石敢当身上）」坐标取自剧情触发盒，三个信息源都不认识它，
        // 退回边界框时又撞上"第 6 章地图资产加载失败 → 拿黑风山的框硬套"，被误判跨图。
        if (!MapBoundsProvider.IsSameMap(res.Pos, st.Name, res.Actor != null, trustedCoords: st.Pos.HasValue))
        {
            A11yLog.Info($"[NavMenu] 传送：{st.Name} 跨图（不在当前地图），不瞬移");
            Speak($"{st.Name}不在当前地图，传送不了，走过去吧");
            return;
        }
        A11yLog.Info($"[NavMenu] 传送确认: {st.Name}");
        _teleportChoice = true;
        CurrentMode = Mode.TeleportConfirm;
        Speak($"是否传送至{st.Name}？十字键左右选确认或取消，按A键确定");
    }

    /// <summary>直接指定传送选项（十字键左=取消 / 右=确认；2026-09-19 二改由十字键调用，
    /// 当日早些时候曾是左摇杆左右推的入口，摇杆那套已按用户要求清理）。
    /// 每次都播报一次，听得见当前选的是哪个；A 键仍然定夺。</summary>
    public static void OnTeleportChoiceSet(bool confirm)
    {
        if (CurrentMode != Mode.TeleportConfirm) return;
        _teleportChoice = confirm;
        Speak(confirm ? "确认" : "取消");
        A11yLog.Debug($"[NavMenu] 传送确认选项: {(confirm ? "确认" : "取消")}");
    }

    /// <summary>A 键：确认当前传送选项（确认→执行传送；取消→按来源退回）。
    /// 2026-08-23：锁定点来源（_teleportPending 非空）取消回空闲且导航保留、确认传送到锁定目标
    /// （动态目标取确认时刻实时位置 + 存活二次校验 + 同图二次校验）；剧情菜单来源逻辑不变。</summary>
    public static void OnTeleportConfirm()
    {
        if (CurrentMode != Mode.TeleportConfirm) return;

        // ── 锁定点传送来源（2026-08-23 用户需求）──
        var pending = _teleportPending;
        if (pending != null)
        {
            bool farLanding = _teleportPendingFar;   // 下键怪物锁 → 怪物传送（不预载、2 米落点，2026-10-20）
            _teleportPending = null;   // 先清：确认态必定退出（无论取消/确认/失败）
            _teleportPendingFar = false;
            if (!_teleportChoice)
            {
                // 取消：回空闲，锁定与导航全部保留（只有传送完成才解除导航）
                A11yLog.Info("[NavMenu] 锁定点传送取消（回空闲，导航保留）");
                _teleportChoice = true;   // 复位默认选项
                CurrentMode = Mode.Idle;
                Speak("已取消");
                return;
            }
            CurrentMode = Mode.Idle;   // 确认传送：先离态，防确认期间多次触发
            var playerPosNow = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (playerPosNow == null)
            {
                Exit("无法获取玩家位置");
                return;
            }
            // 目标坐标：动态目标（怪物/Boss）取确认时刻的实时位置（不传锁定时旧坐标，2026-08-23）
            float tx = pending.X, ty = pending.Y, tz = pending.Z;
            if (pending.Actor != null)
            {
                if (pending.Actor.IsDestroyed)
                {
                    Speak("目标已消失，传送不了");
                    return;
                }
                var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(pending.Actor);
                if (bar != null && bar.IsDead)
                {
                    Speak("目标已被击败，传送不了");
                    return;
                }
                var p = EnvironmentScanner.ResolveLiveTargetPos(pending.Actor);
                tx = p.X; ty = p.Y; tz = p.Z;
            }
            // 二次校验（与入口一致）：同图判定（2026-09-18 图编号规则）
            if (!MapBoundsProvider.IsSameMap(new FVector(tx, ty, tz), pending.Name, pending.Actor != null))
            {
                A11yLog.Warning($"[NavMenu] 锁定点传送执行失败（跨图）: {pending.Name}");
                Exit($"{pending.Name}传送不了，走过去吧");
                return;
            }
            StartLockTeleport(pending, farLanding, tx, ty, tz);
            return;
        }

        // ── 剧情菜单来源（原逻辑不变，目标改为 CurrentStation）──
        if (_menuCount == 0 || _menuChapter == null || !_inStations) return;
        var st = CurrentStation;
        if (st == null) return;
        if (!_teleportChoice)
        {
            // 取消：回剧情菜单（保留 _menuCount/_menuChapter 和当前选中站）。
            // 2026-08-19 修复：原来先置 Mode=Idle → ExitTeleportConfirm 的守卫提前返回，
            // 导致菜单直接消失要重新呼出（用户实测反馈），这里改为直接回 Selecting。
            A11yLog.Info("[NavMenu] 传送取消（回剧情菜单）");
            _teleportChoice = true;   // 复位默认选项
            CurrentMode = Mode.Selecting;
            Speak("已取消");
            return;
        }
        CurrentMode = Mode.Idle;   // 确认传送：先离态，防确认期间多次触发
        // 执行体与设置面板「剧情站点 → 传送」共用同一个 TryTeleportStation（2026-09-22 抽出）：
        // 里面的"解析不到/跨图"二次校验与播报口径完全一致，别再抄一份。
        if (!TryTeleportStation(st)) ExitMenuState();
    }

    /// <summary>锁定点传送执行体（2026-10-03 从 <see cref="OnTeleportConfirm"/> 抽出，供两处调用：
    /// ① 手柄询问后确认（原来的唯一调用点）；② 键盘免询问直传（<see cref="OnCurrentLockTeleportRequest"/>，
    /// 2026-10-03 是 Alt+Shift+I/U/O，2026-10-04 统一成 Shift+回车，见 <see cref="RequestLockTeleport"/>）。
    /// 校验已在调用方做完（存活/同图），这里只管落点与发动：
    /// <para>落点偏移（2026-10-20 改）：**一律 2 米**，怪物传送也一样（见 <see cref="LockedTargetOffsetCm"/>）；
    /// 这个值只在拿不到交互锚点时生效，有锚点的目标照旧按游戏配置算。</para>
    /// <para>怪物传送额外走"快通道"（2026-10-20）：不预载、不等 0.8 秒——它就在同一片已加载的战斗区里，
    /// 预载那 2 秒是给跨区传送防摔虚空用的（见 <see cref="TeleportHelper.StartTeleport"/> 的 monsterTeleport）。</para>
    /// <para>历史：2026-09-19 曾因为凤翅将军（第六章巨型蟋蟀）贴 2 米卡在它身上，把所有活体一律推到 5 米；
    /// 2026-10-20 用户拍板改回 2 米——落点自 2026-09-24 起已统一走"交互锚点 + 游戏配置"那套算法，
    /// 不再是"从模型原点硬退固定米数"，而 5 米让普攻够不着（"传到了却打不着"）。</para>
    /// <para>交互落点（2026-09-19 二改，2026-09-24 统一）：目标带交互数据时用游戏自己的"交互锚点 + 范围 R×0.8"
    /// 算落点，比从模型原点退固定米数准（R 小的时候原方案反而站范围外），且落空会自动改保底落点。
    /// 该计算已收进 TeleportHelper.StartTeleport（所有传送入口共用），这里只要把 actor 传下去。</para>
    /// <para>交互点不走怪物快通道（2026-11-08 用户实机判定：蟋蟀击杀点不弹提示是**加载**问题）：
    /// 它身上带交互数据（游戏单独摆了交互锚点、能互动距离 2 米），属于"交互点"，
    /// 要跟宝箱一样先把目的地加载出来再搬人；按怪物"不预载、按下就搬"过去，
    /// 人落在还没加载好的背甲/地面上就会滑走（21:09~21:15 五次：0.41 秒后到锚点外 4.5~7.6 米，
    /// 补踢后钉在锚点下方 8.3 米，一次提示都没有）。只改"要不要预载/等多久"，
    /// 落空兜底仍按活体算（它的目标原点就是它自己身体，踢过去会卡住）。</para></summary>
    static void StartLockTeleport(NavPoint pending, bool farLanding, float tx, float ty, float tz)
    {
        A11yLog.Info($"[NavMenu] 锁定点传送执行: {pending.Name} ({(pending.Actor != null ? "实时目标" : "静态坐标")})");
        float offsetCm = LockedTargetOffsetCm(pending, farLanding, out bool monster);
        // 站点自带落点偏移（2026-11-12）：**只有「石子」写 0**（精确钉在写死坐标上），
        // 其余站不写、继续 200cm＝2 米（落点要跟目标留距离，防贴进模型）。
        // 石子为什么必须 0：那台子只有两三米宽，2 米偏移沿"目标→玩家来向"一退就落到崖外
        // （实测落点 (-24264,70338) 没地板，1 秒后掉到 1980，再坠 43.7 米摔死）。
        if (pending.Station != null) offsetCm = pending.Station.TeleportOffsetCm;
        // 现搜落脚点（2026-11-12）：写了 autoLand 的站，锁定点传送也走同一套射线搜索，
        // 免得"剧情菜单传不过去、锁定传送却照样摔"两条路两个结果。
        if (pending.Station != null && pending.Station.AutoLand)
        {
            var center = new FVector(tx, ty, tz);
            string why = "";
            if (TryFindBossLanding(pending.Station, pending.Actor, center, out var land, out why))
            {
                tx = land.X; ty = land.Y; tz = land.Z;
                offsetCm = 0f;
                A11yLog.Info($"[NavMenu] {pending.Name} 锁定点落脚点已定: ({tx:F0},{ty:F0},{tz:F0}) —— {why}");
            }
            else
            {
                A11yLog.Warning($"[NavMenu] {pending.Name} 周围没找到能站的地面 —— {why}");
                Speak($"{pending.Name}周围没有能站的地面，这次先不过去");
                return;
            }
        }
        // 怪物传送（2026-10-20 用户拍板）：不预载、不停顿、落在它 2 米内（见 TeleportHelper 的 monsterTeleport）。
        // 别的锁（建筑/交互物/NPC/静态坐标）照旧走预载那条老路。
        // 2026-11-08：带交互数据的（=交互点，蟋蟀击杀点就是）一律按"交互点"走加载路，见上面那段。
        bool mustLoad = HasInteractData(pending.Actor);
        if (monster && mustLoad)
            A11yLog.Info($"[NavMenu] {pending.Name} 带交互数据（是交互点）→ 先加载再搬人，不走怪物秒传");
        TeleportHelper.StartTeleport(pending.Name, tx, ty, tz, offsetCm, pending.Actor,
                                     monsterTeleport: monster && !mustLoad, liveTarget: monster);
    }

    /// <summary>现搜落脚点（2026-11-12，只给写了 <c>autoLand</c> 的站用；实现见 <see cref="BossLanding"/>）。
    /// 圆心优先用**活体此刻的位置**（他可能被挪过）：调用方给的 actor 是活体就用它，
    /// 否则按站名再认一次（<see cref="StoryData.FindBossActor"/>），还认不到才退回站点坐标。
    /// 成功返回 true 并给出落点；失败给出原因（调用方决定播什么）。</summary>
    static bool TryFindBossLanding(StoryData.StoryStation st, AActor? actor, FVector fallbackCenter,
                                   out FVector land, out string why)
    {
        land = fallbackCenter;
        why = "";
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            var boss = (actor != null && !actor.IsDestroyed) ? actor : StoryData.FindBossActor(st);
            bool live = boss != null && !boss.IsDestroyed;
            var center = live ? boss!.GetActorLocation() : fallbackCenter;
            A11yLog.Info($"[NavMenu] {st.Name} 现搜落脚点：圆心=({center.X:F0},{center.Y:F0},{center.Z:F0})"
                         + $" 来源={(live ? "活体" : "站点坐标")}");
            if (pawn == null) { why = "读不到玩家角色"; return false; }
            return BossLanding.TryFindStand(pawn, center, out land, out why);
        }
        catch (Exception ex)
        {
            why = $"异常 {ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>目标身上有没有交互数据（<c>BUC_InteractData</c>）= 它是不是一个"交互点"（2026-11-08 加）。
    /// 判据跟落点计算同源（<see cref="InteractLanding.TryReadInfo"/>），不新建数据源。</summary>
    static bool HasInteractData(AActor? a)
    {
        try { return a != null && !a.IsDestroyed && BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(a) != null; }
        catch { return false; }
    }

    /// <summary>锁定点传送的落点偏移（厘米）：**一律 200 = 2 米**（2026-10-20 改），
    /// 同时把"这是不是一次怪物传送"交出去（它决定要不要预载、要不要停 0.8 秒）。
    /// <para>历史（为什么以前是 5 米）：2026-09-19 凤翅将军（第六章巨型蟋蟀）锁它传送到 2 米，
    /// 人直接落在它背上卡死、交互键无反应——活体目标的坐标是它的身体中心 + 它所在的高度，
    /// 大个子身体半径远超 2 米。当时的办法是把所有活体一律推到 5 米外。
    /// 2026-10-20 用户拍板改回 2 米，理由是那之后落点已经统一走
    /// <see cref="InteractLanding"/> 那套"交互锚点 + 游戏配置"的算法（2026-09-24 统一），
    /// 不再是"从模型原点硬退固定米数"；而且 5 米让普攻够不着——"传到了却打不着"的直接原因。</para>
    /// <para>判定"是不是怪物"沿用老口径（任一满足）：① 下键怪物锁来的（farLanding）；
    /// ② 目标身上挂着血条数据（怪物/Boss 的指纹，防别的入口锁到怪时当成静态点）。</para></summary>
    static float LockedTargetOffsetCm(NavPoint p, bool farLanding, out bool monster)
    {
        monster = farLanding;
        try
        {
            if (!monster && p.Actor != null && !p.Actor.IsDestroyed &&
                BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(p.Actor) != null)
                monster = true;
        }
        catch { }
        return 200f;
    }

    // ── 锁定点传送询问（2026-08-23 用户需求；08.22.5 改入口：三键双击各管各的锁）──

    /// <summary>
    /// 建筑锁传送询问入口（双击左十字，08.22.5 用户定稿"每键只管自己的传送"）：
    /// 只认建筑锁（_landmarkLock）；锁空/非空闲态忽略（锁空时双击=两次扫描，静默不打扰）。
    /// 进入传送确认态后左右切确认/取消、A键定、长按上键退出（与剧情菜单传送同款）。
    /// 守护：仅 Idle 态可进入；动态目标已死/已消失不给传；
    /// 坐标必须同图（MapBoundsProvider.IsSameMap，跨图不瞬移）。
    /// <para>键盘那条免询问直传 2026-10-04 起不再走这里（改成 <see cref="OnCurrentLockTeleportRequest"/>）：
    /// 这条回到"只有手柄双击"一个入口，`instant` 形参随之删掉（原来只为键盘那三键存在），
    /// 锁空时也就回到"静默不打扰"——手柄双击锁空 = 两次扫描。</para>
    /// </summary>
    public static void OnLandmarkTeleportRequest()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode != Mode.Idle)   // 菜单/传送确认中装聋
        {
            A11yLog.Info($"[NavMenu] 建筑锁传送忽略：当前非空闲态（{CurrentMode}）");
            return;
        }
        if (_landmarkLock == null)
        {
            A11yLog.Debug("[NavMenu] 双击左键：建筑锁已空，忽略（当两次扫描）");
            return;
        }
        A11yLog.Debug("[NavMenu] 建筑锁传送询问");
        RequestLockTeleport(_landmarkLock);
    }

    /// <summary>
    /// 交互物锁传送询问入口（双击右十字，08.22.5 用户定稿"每键只管自己的传送"）：
    /// 只认交互物锁（_interactLock）；锁空/非空闲态忽略（锁空时双击=两次扫描，静默不打扰）。
    /// 进入传送确认态后左右切确认/取消、A键定、长按上键退出（与剧情菜单传送同款）。
    /// 守护：仅 Idle 态可进入；动态目标已死/已消失不给传；
    /// 坐标必须同图（MapBoundsProvider.IsSameMap，跨图不瞬移）。
    /// （键盘那条免询问直传 2026-10-04 起走 <see cref="OnCurrentLockTeleportRequest"/>，同建筑锁那条。）
    /// </summary>
    public static void OnInteractTeleportRequest()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode != Mode.Idle)   // 菜单/传送确认中装聋
        {
            A11yLog.Info($"[NavMenu] 交互物锁传送忽略：当前非空闲态（{CurrentMode}）");
            return;
        }
        if (_interactLock == null)
        {
            A11yLog.Debug("[NavMenu] 双击右键：交互物锁已空，忽略（当两次扫描）");
            return;
        }
        A11yLog.Debug("[NavMenu] 交互物锁传送询问");
        RequestLockTeleport(_interactLock);
    }

    /// <summary>
    /// 怪物锁传送询问入口（双击下十字，08.22.5 用户定稿"每键只管自己的传送"；
    /// 原 08.22.4"战斗窄例外"右十字入口已删除——战斗中下键本就活着，统一用双击下键）。
    /// 只认怪物锁（_enemyLock）；锁空/非空闲态忽略（锁空时双击=两次扫描，静默不打扰）。
    /// 传送目标取怪物实时位置；确认后直接闪现到怪身边继续战斗。
    /// （键盘那条免询问直传 2026-10-04 起走 <see cref="OnCurrentLockTeleportRequest"/>，同建筑锁那条。）
    /// </summary>
    public static void OnEnemyTeleportRequest()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode != Mode.Idle)
        {
            A11yLog.Info($"[NavMenu] 怪物锁传送忽略：当前非空闲态（{CurrentMode}）");
            return;
        }
        if (_enemyLock == null)
        {
            A11yLog.Debug("[NavMenu] 双击下键：怪物锁已空，忽略（当两次扫描）");
            return;
        }
        A11yLog.Debug("[NavMenu] 怪物传送询问");
        // 怪物传送（2026-10-20 用户拍板）：落点 2 米、不预载、按下就搬人（见 TeleportHelper 的 monsterTeleport）。
        RequestLockTeleport(_enemyLock, farLanding: true);
    }

    /// <summary>
    /// 键盘 <c>Shift+回车</c>：传送到"我现在锁着的那个目标"（2026-10-04 用户要求：
    /// "原本的传送统一改到 shift+回车，传送本身就是再锁定的状态下才生效的"）。
    ///
    /// <para><b>取哪个锁</b>：<see cref="CurrentLock"/> = **最近锁定的那个槽**（同时锁着好几个时，
    /// 就是刚锁的那个——用户刚按完回车锁上什么，Shift+回车就去那儿）。
    /// 一个锁都没有 → 明确出声"没有锁定的目标，先按回车锁定"（用户要的"只在锁定状态下生效"）。</para>
    ///
    /// <para><b>免询问直传</b>：与原 Alt+Shift+I/U/O 同款（<c>instant: true</c>），
    /// 校验一条不少（已消失/已击败/跨图 → 出声拦下）。怪物槽落点 2 米、且不预载（2026-10-20）。</para>
    ///
    /// <para><b>剧情站不一样</b>：锁的是剧情站（<c>_storyLock</c>）时走 <see cref="TryTeleportStation"/>
    /// ——那条路会**重新解析站点**（Boss 出生后能拿到真身坐标）并按 <c>st.Pos</c> 的可信度做同图判定，
    /// 比锁定时刻那份快照准。剧情站点菜单里那条 <c>→</c> 传送路径**一字未动**，也不要求任何锁定状态
    /// （用户原话："剧情站点的传送不受锁定状态影响"）；这里只是把"已经锁着的剧情站"也接上同一个键。</para>
    /// </summary>
    public static void OnCurrentLockTeleportRequest()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode != Mode.Idle)   // 菜单/传送确认中装聋（同三个旧入口）
        {
            A11yLog.Info($"[NavMenu] Shift+回车 传送忽略：当前非空闲态（{CurrentMode}）");
            return;
        }
        var t = CurrentLock();
        if (t == null)
        {
            A11yLog.Info("[NavMenu] Shift+回车 传送：一个锁都没有");
            Speak("没有锁定的目标，先按回车锁定");
            return;
        }
        if (ReferenceEquals(t, _storyLock) && t.Station != null)
        {
            A11yLog.Info($"[NavMenu] Shift+回车 传送（剧情站）: {t.Name}");
            TryTeleportStation(t.Station);
            return;
        }
        A11yLog.Info($"[NavMenu] Shift+回车 传送: {t.Name}"
                     + $"（{(ReferenceEquals(t, _enemyLock) ? "怪物锁" : ReferenceEquals(t, _landmarkLock) ? "建筑锁" : "交互物锁")}）");
        RequestLockTeleport(t, farLanding: ReferenceEquals(t, _enemyLock), instant: true);
    }

    /// <summary>传送询问共用逻辑（2026-08-23 初版，08.22.4 抽取复用）：存活校验 → 实时坐标 → 同图判定 → 进入传送确认态。
    /// farLanding（2026-09-19 加，2026-10-20 改口径）= 怪物传送（2 米落点 + 不预载），否则按目标类型自动判（见 LockedTargetOffsetCm）。
    /// instant（2026-10-03）= 免询问直传（键盘专用，原 Alt+Shift+I/U/O，2026-10-04 起统一为 Shift+回车
    /// 走 <see cref="OnCurrentLockTeleportRequest"/>）：同样的校验照做，过了就直接
    /// <see cref="StartLockTeleport"/>，不进入 <see cref="Mode.TeleportConfirm"/>——组合键本身就是"想清楚了"的动作，
    /// 不必再学手柄那样选一轮确认。手柄路径（instant=false）行为完全不变。</summary>
    static void RequestLockTeleport(NavPoint? target, bool farLanding = false, bool instant = false)
    {
        if (target == null) return;
        // 动态目标存活校验（已死/已消失不给传；槽位清理由 PollLockedTarget 巡检负责）
        if (target.Actor != null)
        {
            if (target.Actor.IsDestroyed)
            {
                Speak("目标已消失，传送不了");
                return;
            }
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(target.Actor);
            if (bar != null && bar.IsDead)
            {
                Speak("目标已被击败，传送不了");
                return;
            }
        }
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        if (playerPos == null)
        {
            Speak("无法获取玩家位置");
            return;
        }
        // 目标坐标：动态目标取当前实时位置（同 SpeakTarget 惯例，怪跑了不传旧坐标）；
        // 土地庙取重生/交互点而非模型原点（2026-09-17，与剧情菜单同源）
        float tx = target.X, ty = target.Y, tz = target.Z;
        if (target.Actor != null && !target.Actor.IsDestroyed)
        {
            var p = EnvironmentScanner.ResolveLiveTargetPos(target.Actor);
            tx = p.X; ty = p.Y; tz = p.Z;
        }
        // 同图判定（与剧情传送入口一致，2026-09-18 图编号规则）：跨图不瞬移
        if (!MapBoundsProvider.IsSameMap(new FVector(tx, ty, tz), target.Name, target.Actor != null && !target.Actor.IsDestroyed))
        {
            A11yLog.Info($"[NavMenu] 锁定点传送：{target.Name} 跨图（不在当前地图），不瞬移");
            Speak($"{target.Name}不在当前地图，传送不了");
            return;
        }
        // 键盘免询问直传（2026-10-03 用户要求）：上面的存活/同图校验一条不少，照样会拦下来并出声。
        if (instant)
        {
            A11yLog.Info($"[NavMenu] 锁定点传送（键盘直传，免询问）: {target.Name} ({(target.Actor != null ? "实时目标" : "静态坐标")})");
            Speak($"传送至{target.Name}");
            StartLockTeleport(target, farLanding, tx, ty, tz);
            return;
        }
        _teleportPending = target;
        _teleportPendingFar = farLanding;
        _teleportChoice = true;
        CurrentMode = Mode.TeleportConfirm;
        A11yLog.Info($"[NavMenu] 锁定点传送确认: {target.Name} ({(target.Actor != null ? "实时目标" : "静态坐标")})");
        Speak($"是否传送至{target.Name}？十字键左右选确认或取消，按A键确定");
    }

    /// <summary>
    /// 传送完成回调（TeleportHelper 调用）：解除导航/解锁 + 退出全部菜单态。
    /// 用户已确认"传送到坐标点后导航自动解除"——传送完不管有没有正在导航都停掉、四个锁槽解锁。
    /// </summary>
    public static void OnTeleportArrived()
    {
        try
        {
            A11yLog.Info("[NavMenu] 传送完成：解除导航");
            RouteFollower.StopIfOwner(_landmarkLock);
            RouteFollower.StopIfOwner(_enemyLock);
            RouteFollower.StopIfOwner(_interactLock);
            RouteFollower.StopIfOwner(_storyLock);
            _landmarkLock = null;
            _enemyLock = null;
            _interactLock = null;
            _storyLock = null;
            _teleportPending = null;   // 2026-08-23：锁定点传送目标一并清空
            CurrentMode = Mode.Idle;
            _menuCount = 0;
            _menuChapter = null;
            _lines = null;
            _inStations = false;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 传送完成清理异常: {ex.Message}");
        }
    }

    /// <summary>页面切换后自动退出剧情菜单（原"输入型页面打开时自动退出"，2026-08-11）。
    /// 场景：呼出菜单后开背包/修行页，菜单若不退出，摇杆会继续翻站。
    /// 2026-08-18：传送确认态同样退出（确认状态回到空闲，防误触发）。
    /// <para>2026-10-05 判据放宽：从"mod 那份输入页面清单"扩到"任何非战斗主页面"
    /// （入口在 <see cref="A11yMod.MenuGate.OnGateMaybeChanged"/>，用的是那道呼出闸的反面——
    /// 大地图/拍照/炼丹那类清单外的页面从此也会让菜单自动退出；2026-10-10 §四.5·5.4 之前
    /// 由 <c>MenuGate.PollAutoExit</c> 每 ~100ms 巡一遍，那支巡检已删，改事件触发 + 一次性 200ms 确认）。
    /// <paramref name="why"/> 只进日志，默认值保持手柄那一拍原来那句说法。</para></summary>
    public static void ExitMenuOnUiOpen(string why = "输入型页面打开")
    {
        if (CurrentMode == Mode.Selecting)
        {
            A11yLog.Info($"[NavMenu] {why}，剧情菜单自动退出");
            Exit("");
        }
        else if (CurrentMode == Mode.TeleportConfirm)
        {
            A11yLog.Info($"[NavMenu] {why}，传送确认自动退出");
            Exit("已取消");
        }
    }

    // 2026-10-07：原 <c>OnCombatStarted()</c>（战斗一开始就退掉剧情菜单/传送确认）**已删除**——
    // 盲人玩家反馈"不要战斗闸门"，战斗中四个十字键都能按了，菜单留着也能操作，没人再需要替玩家退菜单。
    // 想恢复旧行为：照 git 历史里 2026-10-07 之前那版把那个方法加回来，并在 CombatGate.SetActive 里调用。

    // ── 回车统一入口（2026-10-04 用户要求：锁定都放到回车上）────────────────
    //
    // 用户原话："alt+u/i/o 是锁定建筑/怪物/交互物，我现在想直接统一入口，都放到回车上。比如我在跑图的时候，
    // 按 u 键扫到一个建筑，直接按回车就能锁定上，用的是强行锁定的模块；如果是按 i 键扫到一个怪物，
    // 那就是优先原生锁定，不行就强行锁定；如果是 o 键扫到的交互物，也是强行锁定模块。"
    //
    // 所以回车按"最后扫到的是哪一类"分发（EnvironmentScanner.LastSpokenKind，分发在
    // KeyboardHotkeys.LockScannedTarget）：怪物那一半在 A11yMod/GameTargetLock.cs（原生优先 + 强行兜底），
    // 建筑/交互物这两半就是这里 —— 它们本来就只有"强行锁定"一种，用的还是左/右十字长按那同一套锁槽。
    // （用户当天二次追加："那个 alt+u/i/o 不要了"→ 键盘上那三个 Alt 锁定键当晚删除，
    //  NavMenu 这边只有手柄长按还在调 OnLeftLongPress/OnInteractLongPress，本节的入口就只剩回车。）
    //
    // 与手柄长按那一套的两点差别（有意）：
    //   ①语义是"锁的是刚扫到的那个"：已经锁着它才解锁，锁着别的就**直接换成它**
    //     （长按那套是纯开关：有锁就解，不看锁的是谁）；
    //   ②播报只留结果（"强行锁定成功"/"已解锁"，与回车锁怪那一套一个口径），
    //     不像长按那样念"已锁定，XX"——名字刚扫描时已经念过了。

    /// <summary>回车：锁定/解锁"刚扫到的建筑"（<see cref="EnvironmentScanner.LastSpokenBuilding"/>）。
    /// 守卫与长按一致：教学序章地图、菜单/传送确认中（非 Idle）→ 装聋。</summary>
    public static void ToggleScannedBuilding()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode != Mode.Idle)
        {
            A11yLog.Info($"[NavMenu] 回车锁建筑忽略：当前非空闲态（{CurrentMode}）");
            return;
        }
        var t = EnvironmentScanner.LastSpokenBuilding;
        if (t == null)
        {
            Speak("先按 U 扫一个建筑");
            return;
        }
        if (IsLockedOn(_landmarkLock, t))
        {
            RouteFollower.StopIfOwner(_landmarkLock);
            _landmarkLock = null;
            A11yLog.Info($"[NavMenu] 回车解锁建筑: {t.Name}");
            Speak("已解锁");
            return;
        }
        if (LockBuilding(speak: false))
        {
            // 留一行 Info：回车那条路的"锁上了哪座建筑"在日志里必须查得到
            // （共享的 LockBuilding 只留 Debug，文件里最低级别是 Info）
            A11yLog.Info($"[NavMenu] 回车锁定建筑: {t.Name}（强行锁定：装槽 + 带路导航）");
            Speak("强行锁定成功");
        }
    }

    /// <summary>回车：锁定/解锁"刚扫到的可交互物"（<see cref="EnvironmentScanner.LastSpokenInteract"/>）。
    /// 与 <see cref="ToggleScannedBuilding"/> 同款（含"锁着别的就换成它"与只报结果）。</summary>
    public static void ToggleScannedInteract()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode != Mode.Idle)
        {
            A11yLog.Info($"[NavMenu] 回车锁交互物忽略：当前非空闲态（{CurrentMode}）");
            return;
        }
        var t = EnvironmentScanner.LastSpokenInteract;
        if (t == null)
        {
            Speak("先按 O 扫一个可交互物");
            return;
        }
        if (IsLockedOn(_interactLock, t))
        {
            RouteFollower.StopIfOwner(_interactLock);
            _interactLock = null;
            A11yLog.Info($"[NavMenu] 回车解锁交互物: {t.Name}");
            Speak("已解锁");
            return;
        }
        if (LockInteract(speak: false))
        {
            A11yLog.Info($"[NavMenu] 回车锁定交互物: {t.Name}（强行锁定：装槽 + 带路导航）");
            Speak("强行锁定成功");
        }
        else
        {
            // 到这里的失败只有一种：扫描到的那一刻还在、装锁那一刻已经消失了（LockInteract 里判的）
            A11yLog.Info($"[NavMenu] 回车锁交互物失败: {t.Name} 已消失");
            Speak("目标已消失");
        }
    }

    /// <summary>锁槽是不是正锁着这个扫描目标（回车"再按一次 = 解锁"判断用）。
    /// <para>扫描每次都新建 <see cref="ScanTarget"/> 对象，所以不能比对象：有活体就比 Actor 引用
    /// （与 <see cref="IsEnemyLockedOn"/> 同一口径）；静态坐标目标（Actor 为空）比名字 + 坐标
    /// （1 米内算同一个点——同名土地庙在扫描半径里可能出现两座）。</para></summary>
    static bool IsLockedOn(NavPoint? slot, ScanTarget t)
    {
        if (slot == null) return false;
        if (t.Actor != null) return ReferenceEquals(slot.Actor, t.Actor);
        if (slot.Actor != null) return false;
        if (slot.Name != t.Name) return false;
        float dx = slot.X - t.Position.X, dy = slot.Y - t.Position.Y, dz = slot.Z - t.Position.Z;
        return dx * dx + dy * dy + dz * dz <= 100f * 100f;
    }

    /// <summary>锁定刚播报的建筑（长按左十字 / 回车共用）。<paramref name="speak"/> = false 时由调用方出声
    /// （回车那边要的是"先装锁、后出声"，且只说一句结果）。
    /// 返回 true = 锁装上了。</summary>
    static bool LockBuilding(bool speak = true)
    {
        var t = EnvironmentScanner.LastSpokenBuilding;
        if (t == null)
        {
            if (speak) Speak("没有可锁定的建筑");
            return false;
        }
        _landmarkLock = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X,
            Y = t.Position.Y,
            Z = t.Position.Z,
            Actor = t.Actor,
        };
        _lastLockSlot = _landmarkLock;
        NoteLockAttached();   // 锁定挂上时刻（路标声呐"后挂优先"比较用，2026-10-09）
        A11yLog.Debug($"[NavMenu] 锁定建筑: {t.Name}");
        if (speak) Speak($"已锁定，{t.Name}");
        // 锁定即启动 AI 完整跟随（弯道/进度/偏离/到达，起步播全长），owner=建筑锁（只有左键长按能停）
        StealNavigation(_landmarkLock);   // 导航归别人 → 撕旧票（锁与导航一一对应）
        RouteFollower.StartFollowTo(t.Name, t.Position.X, t.Position.Y, t.Position.Z, _landmarkLock);
        return true;
    }

    /// <summary>长按下光标（只管怪物锁）：菜单/传送确认中→忽略；否则把"刚扫到的怪"锁上
    /// （2026-08-17 用户要求：怪物锁由仅追踪播报改为锁定即导航）。
    ///
    /// <para><b>2026-10-04 用户要求"手柄的怪物锁定逻辑和键盘同步"</b>：这一支整段交给
    /// <see cref="GameTargetLock.LockScannedEnemy"/> —— 就是键盘回车锁怪那一套：
    /// **先试游戏自己的原生锁定**（镜头跟着怪、攻击/技能自动选它），锁不上先自动转镜头再试，
    /// 还是不行才退到 mod 自己的强行锁定（带路导航）。已锁着这只时那套里就是解锁（见下一段）。</para>
    ///
    /// <para><b>手柄与键盘的唯一差别</b>：手柄这条路传 <c>alwaysForceSlot: true</c> ——
    /// 原生锁上之后 mod 锁槽**照样装上**。理由：手柄的短按下键报实时方位/血量、双击下键传送、
    /// 带路导航全都挂在锁槽上（<c>_enemyLock</c>），原生锁只管镜头与攻击；
    /// 原生成功就不装锁槽的话，手柄这些现有功能会一起丢。键盘那条路没有这个顾虑，
    /// 所以它是"原生成了就不用兜底"。</para>
    ///
    /// <para><b>再长按一次 = 解锁</b>（手柄的操作方式不变）：那套里已经锁着这只（原生或强行）时就解锁，
    /// 两半一起解——手动原生锁会被放掉，自动锁/技能锁解不掉会直说"游戏自己锁的，解不掉"。</para></summary>
    public static void OnDownLongPress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode != Mode.Idle) return;   // 仅空闲态可锁定（Selecting/TeleportConfirm 装聋，2026-08-23 补防传送确认中误锁怪）
        if (EnvironmentScanner.LastSpokenEnemy == null)
        {
            // 手柄这条路的说法（那套里那句"先按 I 扫一个怪"是键盘口径，不能照搬给手柄）
            Speak("请先短按选择目标");
            return;
        }
        GameTargetLock.LockScannedEnemy(alwaysForceSlot: true);
    }

    /// <summary>长按右十字（只管交互锁）：菜单/传送确认中→忽略；交互物已锁定→解锁（仅当导航由交互锁发起才停）；否则锁定刚播报的交互物。</summary>
    public static void OnInteractLongPress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode != Mode.Idle) return;   // 仅空闲态可锁定（Selecting/TeleportConfirm 装聋，2026-08-23 防传送确认中误触发）
        if (_interactLock != null)
        {
            RouteFollower.StopIfOwner(_interactLock);
            _interactLock = null;
            Speak("已解锁");
            return;
        }
        LockInteract();
    }

    /// <summary>锁定刚播报的怪物/Boss（长按下键 + 回车兜底都走这里），2026-08-17 起锁定即导航：
    /// 怪物是动态目标，导航到锁定时刻的位置（同剧情 Boss 行为——Boss 拉怪后会冲向玩家，
    /// 3m 到达判定在接敌时自然触发）；怪移动/死亡导致的偏差由巡检自动解锁兜底。
    /// <paramref name="speak"/> = false 时由调用方负责出声（回车兜底只要一句结果"强行锁定成功"，
    /// 过程不啰嗦，见 <see cref="ForceLockEnemy"/>）。
    /// 返回 true = 锁装上了。</summary>
    static bool LockEnemy(bool speak = true)
    {
        var t = EnvironmentScanner.LastSpokenEnemy;
        if (t == null)
        {
            if (speak) Speak("请先短按选择目标");
            return false;
        }
        var actor = t.Actor;
        if (actor != null && actor.IsDestroyed)
        {
            if (speak) Speak("目标已消失");
            return false;
        }
        _enemyLock = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X, Y = t.Position.Y, Z = t.Position.Z,
            Actor = actor,
        };
        _lastLockSlot = _enemyLock;
        NoteLockAttached();   // 锁定挂上时刻（路标声呐"后挂优先"比较用，2026-10-09）
        A11yLog.Debug($"[NavMenu] 锁定怪物: {_enemyLock.Name}");
        if (speak) Speak("已锁定");
        // 2026-08-17 用户要求：怪物锁改为锁定即导航（原仅追踪播报）。
        // 锁定即启动 AI 完整跟随（弯道/进度/偏离/到达，起步播全长），owner=怪物锁（只有下键长按能停）
        StealNavigation(_enemyLock);   // 导航归别人 → 撕旧票（锁与导航一一对应）
        RouteFollower.StartFollowTo(t.Name, t.Position.X, t.Position.Y, t.Position.Z, _enemyLock);
        return true;
    }

    /// <summary>强行锁定"刚扫到的怪"（2026-10-04 用户想法：回车锁怪的第二半）。
    /// 动作与长按下键**完全同一套**（装怪物槽 + 立刻发起 AI 完整跟随导航），
    /// 唯一的区别是**不做开关语义**：已经锁着这只也照样重装，不会变成"解锁"
    /// ——长按下键那套是开关（<see cref="OnDownLongPress"/>），回车兜底要的是"无论如何给老子锁上"。
    /// 守卫与手柄一致：教学序章地图、mod 的门开着 → 直接拒绝（返回 false）。
    /// <para><paramref name="speak"/> 默认 false：调用方（<c>GameTargetLock</c>）自己说结果那一句
    /// （2026-10-04 用户要求播报只留"原生锁定成功/强行锁定成功"，过程全进日志）。
    /// 装完锁后导航的起步播报是**排队式**（<c>interrupt: false</c>），不会掐掉结果那一句。</para></summary>
    public static bool ForceLockEnemy(bool speak = false)
    {
        if (TutorialBlocked()) return false;
        if (CurrentMode != Mode.Idle) return false;
        return LockEnemy(speak);
    }

    /// <summary>解除怪物锁（长按下键与回车兜底共用一支；只停"怪物锁自己发起的导航"——不误伤别的槽，
    /// 这条规矩是 2026-08-17 定的）。返回 true = 原本确实锁着（调用方据此决定播报）。</summary>
    public static bool UnlockEnemy()
    {
        if (_enemyLock == null) return false;
        RouteFollower.StopIfOwner(_enemyLock);
        _enemyLock = null;
        return true;
    }

    /// <summary>锁定刚播报的交互物（长按右十字 / 回车共用）。<paramref name="speak"/> = false 时由调用方出声
    /// （回车那边只要一句结果）。返回 true = 锁装上了。</summary>
    static bool LockInteract(bool speak = true)
    {
        var t = EnvironmentScanner.LastSpokenInteract;
        if (t == null)
        {
            if (speak) Speak("请先短按选择目标");
            return false;
        }
        var actor = t.Actor;
        if (actor != null && actor.IsDestroyed)
        {
            if (speak) Speak("目标已消失");
            return false;
        }
        var lockPoint = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X, Y = t.Position.Y, Z = t.Position.Z,
            Actor = actor,
        };
        // 记录锁定时的交互计数 + 持久状态快照：打开/拾取后计数或状态变化 → 自动解锁
        // （状态快照 2026-08-31：门/机关等"计数不变、本体不动"的交互物靠状态变化识别）
        // 2026-09-25：装槽这段与「章节宝箱概览」面板路径共用 ApplyInteractLock，两套入口行为必须一字不差。
        ApplyInteractLock(lockPoint, actor);
        A11yLog.Debug($"[NavMenu] 锁定交互物: {lockPoint.Name} (InteractCounter={lockPoint.InteractCounterAtLock} 状态={lockPoint.InteractStateAtLock?.ToString() ?? "null"})");
        if (speak) Speak("已锁定");
        // 锁定即启动 AI 完整跟随（弯道/进度/偏离/到达，起步播全长），owner=交互锁（只有右键长按能停）
        StealNavigation(lockPoint);   // 导航归别人 → 撕旧票（锁与导航一一对应）
        RouteFollower.StartFollowTo(t.Name, t.Position.X, t.Position.Y, t.Position.Z, lockPoint);
        return true;
    }

    public static void PollLockedTarget()
    {
        try
        {
            if (!_eventDriven) TryInitLockEvents();

            if (!_eventDriven)
            {
                // 事件订不上（玩家 pawn / 事件集没就绪）：老路径原样兜底（≈500ms 一趟全量判据）
                PollAllSlots();
                return;
            }

            SyncTargetSubs();   // 每拍纯引用比对（零 UE 调用）：槽换了/清了就换订/退订

            long now = Environment.TickCount;
            if (now - _lastSlowMs < SLOW_INTERVAL_MS) return;   // 1 秒慢表：其余判据全归事件
            _lastSlowMs = now;
            SlowCheck();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 锁定巡检异常: {ex.Message}");
        }
    }

    // ════════════════ 锁定目标巡检：事件主干 + 1 秒慢表（2026-10-12 性能改造 §2.2）════════════
    // 替掉什么：原来只有一支 ≈500ms 的巡检（XInputPoller 每 15 拍 → PollLockedTarget），判据全是
    // "再查一遍"（销毁 / 交互组件没了 / 交互计数 / 持久状态 / 挪走 50 米）。
    // 现在：锁定那一刻起给目标挂"没了就叫我"的事件，事件一到当场解锁；换不掉的判据留给 1 秒慢表
    // （XInputPoller 那一行本次不动，慢表仍由它驱动，只是节流到 1 秒）。
    // 订了什么（反编译实锤见各订阅点注释）：
    //   · 怪物槽 → 目标**自己**事件集上的 Evt_UnitDead（死亡即解锁）；
    //   · 交互物槽 → 目标自己事件集上的 Evt_TriggerFinishInteract（被开/被交互完成）+
    //     目标 BUC_InteractData.OnInteractUnitStatePersistentChg（门/机关/宝箱的持久状态变化）；
    //   · 玩家 pawn 事件集上的 Evt_LeaveActiveArea（交互物走远出可交互区、或交互组件销毁）；
    //   · 玩家集子上的 Evt_BPS_OnControlledPawnChange（换人/变身 → 玩家级订阅重挂）。
    // 换不掉的（留 1 秒慢表）：RefreshEnemyLockUsable（招云手势分流）、RefreshNativeLockPresence
    //   （下键短按分流）、目标销毁 → 怪先"重捕同名怪"（锁定自愈，凤翅将军换壳）其余就地解锁、
    //   采集物/宝箱被挪走 50 米。
    // 坑（2026-10-12 用反编译器实核，见报告）：引擎侧 AActor.OnDestroyed <b>挂不上 mod 的托管处理器</b>——
    //   ① 它是**只读属性**（get 返回缓存的 FActorDestroyedSignature，无 setter，写不了 `+=`）；
    //   ② 唯一入口 FDelegateBase<T>.Bind(handler) 里 LookupTable.GetFunctionAddress 要求
    //      `del.Target as UObject` + FindFunction（即处理器必须是某个 UObject 上的原生 UFunction），
    //      mod 的静态类不是；兜底的 BindHook 只对游戏自己
    //      RegisterUIDelegateConvertor<Signature,Wrapper> 开过口的委托类型生效（b1\BGW_ScriptMgr.cs:70-95，
    //      全仓没有调用点）。
    //   ⇒ "被销毁但没死"（换图清场 / OnlyDestroyUnit）仍由慢表兜（≤1 秒）。
    //   要即时就只有一条路：在 A11yMod\Patches\ 里给 AActor.OnDestroyed/OnEndPlay 挂一个 Harmony 后置
    //   把"某 actor 没了"广播出来（那是别的文件的活，本次未做）。

    /// <summary>锁定巡检是否已改事件主干（给 SceneMonitor 那支 2 秒心跳做闸用）。</summary>
    public static bool EventDriven => _eventDriven;
    static bool _eventDriven;
    static bool _firstEventLogged;
    /// <summary>慢表间隔（毫秒）：事件主干接管后，那一拍 1 秒才真跑一次判据。</summary>
    const int SLOW_INTERVAL_MS = 1000;
    static long _lastSlowMs;

    /// <summary>一个锁槽的"目标级"订阅（怪物槽 / 交互物槽各一份；按 actor 引用比对自动换订）。
    /// 委托存字段里是为了退订时能还回同一个实例。</summary>
    sealed class SlotSub
    {
        public AActor? Actor;
        public BUS_GSEventCollection? Col;
        /// <summary>怪：单位级 Evt_UnitDead（声明 BUS_EventCollectionCS.cs:281）。</summary>
        public Del_UnitDead? OnDead;
        /// <summary>交互物：单位级 Evt_TriggerFinishInteract（声明 BUS_EventCollectionCS.cs:840）。</summary>
        public Del_Void_Actor? OnFinishInteract;
        /// <summary>交互物：BUC_InteractData 的持久状态变化（声明 BUC_InteractData.cs:233，
        /// 官方订阅范式 BIS_PersistentECSDataSystem.cs:83-87）。</summary>
        public BUC_InteractData? Data;
        public Action<EBGUInteractUnitState, EBGUInteractUnitState>? OnStateChg;
    }
    static readonly SlotSub _enemySub = new();
    static readonly SlotSub _interactSub = new();

    // 玩家 pawn 级订阅（交互物"走远/组件销毁"那一条）
    static BUS_GSEventCollection? _playerPawnCol;
    static AActor? _subPawn;
    static Del_EnterInteractActiveArea? _onLeaveActiveArea;
    static BPS_GSEventCollection? _playerCol;
    static Del_Param_APawn? _onPawnChange;

    /// <summary>老巡检那一趟（全量判据）：既是"事件订不上"的兜底路径，也是"订上那一刻立刻按老办法跑一次"。</summary>
    static void PollAllSlots()
    {
        RefreshEnemyLockUsable();    // 招云手势分流用（2026-09-19）：怪物锁是否还活着可用
        RefreshNativeLockPresence(); // 原生锁标志（2026-10-05）：下键短按分流用
        PollSlot(_landmarkLock, kind: "坐标");
        PollSlot(_enemyLock, kind: "怪物");
        PollSlot(_interactLock, kind: "交互物");
        PollSlot(_storyLock, kind: "剧情");
    }

    /// <summary>补订事件（幂等；订不上就整支走老路径）。订上那一刻立刻按老办法跑一趟全量巡检
    /// （老巡检能发现的问题这一拍就处理掉，不必等第一发事件）。</summary>
    static void TryInitLockEvents()
    {
        if (_eventDriven) return;
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed) return;
            var pawnCol = BUS_EventCollectionCS.Get(pawn);
            if (pawnCol == null) return;   // 玩家事件集没就绪：下一拍再试（老路径兜着）

            _onLeaveActiveArea ??= OnPlayerLeaveActiveArea;
            pawnCol.Evt_LeaveActiveArea += _onLeaveActiveArea;   // 只能 +=（官方 Delegate.Combine）
            _playerPawnCol = pawnCol;
            _subPawn = pawn;
            SubscribePawnChange();
            _eventDriven = true;
            A11yLog.Info("[NavMenu] ✅ 已订阅 Evt_LeaveActiveArea（玩家 pawn 事件集：交互物走远/组件销毁当场解锁）");
            PollAllSlots();   // 订上那一刻立刻按老办法跑一次
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 锁定事件订阅失败（≈500ms 老巡检照跑）: {ex.Message}");
        }
    }

    /// <summary>订玩家集子上的"换 pawn"通知（声明 BPS_EventCollectionCS.cs:102，发点
    /// BGUFuncLibPlayer.cs:43/72）：换人/变身当拍把玩家级那条订阅搬到新 pawn 的集子上。</summary>
    static void SubscribePawnChange()
    {
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return;
            var col = BPS_EventCollectionCS.GetLocal(world);
            if (col == null) return;
            _onPawnChange ??= OnControlledPawnChange;
            col.Evt_BPS_OnControlledPawnChange += _onPawnChange;   // 只能 +=
            _playerCol = col;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 换 pawn 订阅失败（交互物列表事件跟着老 pawn，慢表兜底）: {ex.Message}");
        }
    }

    /// <summary>换人/变身：把玩家 pawn 级订阅重挂到新 pawn（目标级订阅由 SyncTargetSubs 每拍比对自动跟）。</summary>
    static void OnControlledPawnChange(APawn pawn)
    {
        try
        {
            var actor = pawn as AActor;
            if (actor == null || actor.IsDestroyed || ReferenceEquals(actor, _subPawn)) return;
            try
            {
                if (_playerPawnCol != null && _onLeaveActiveArea != null)
                    _playerPawnCol.Evt_LeaveActiveArea -= _onLeaveActiveArea;
            }
            catch { }
            _playerPawnCol = null;
            _subPawn = null;
            var col = BUS_EventCollectionCS.Get(actor);
            if (col == null) return;
            _onLeaveActiveArea ??= OnPlayerLeaveActiveArea;
            col.Evt_LeaveActiveArea += _onLeaveActiveArea;
            _playerPawnCol = col;
            _subPawn = actor;
            A11yLog.Info("[NavMenu] 🔄 操控 pawn 变了：Evt_LeaveActiveArea 已重挂到新 pawn");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 换 pawn 重挂异常: {ex.Message}");
        }
    }

    /// <summary>按当前锁槽同步"目标级"订阅（每拍纯引用比对，零 UE 调用；只在真换目标时才碰 UE 接口）。</summary>
    static void SyncTargetSubs()
    {
        SyncEnemySub(_enemyLock);
        SyncInteractSub(_interactLock);
    }

    /// <summary>玩家 pawn 级订阅的安全网：只在 1 秒慢表那一拍问 UE（换 pawn 的即时路径是那条事件）。
    /// 换 pawn <b>或集子实例被换掉</b>（回主菜单再进游戏那种）都要重挂，所以这里连集子一起比对。</summary>
    static void SlowRebindPlayerPawn()
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed) return;
            var col = BUS_EventCollectionCS.Get(pawn);
            if (col == null) return;
            if (ReferenceEquals(pawn, _subPawn) && ReferenceEquals(col, _playerPawnCol)) return;   // 同 pawn 同集子：不动
            try
            {
                if (_playerPawnCol != null && _onLeaveActiveArea != null)
                    _playerPawnCol.Evt_LeaveActiveArea -= _onLeaveActiveArea;
            }
            catch { }
            _onLeaveActiveArea ??= OnPlayerLeaveActiveArea;
            col.Evt_LeaveActiveArea += _onLeaveActiveArea;
            _playerPawnCol = col;
            _subPawn = pawn;
        }
        catch { }
    }

    /// <summary>怪物槽：订目标自己事件集上的 Evt_UnitDead（声明 BUS_EventCollectionCS.cs:281，
    /// 发点在**被打者自己**的集合上，见 BUS_BeAttackedComp.cs:209/223；订阅范式 BUS_DeadComp.cs:99）。</summary>
    static void SyncEnemySub(NavPoint? t)
    {
        var actor = t?.Actor;
        var s = _enemySub;
        if (ReferenceEquals(s.Actor, actor)) return;   // 没换（含两边都为空）
        UnhookSlotSub(s);
        if (actor == null || actor.IsDestroyed) return;
        try
        {
            var col = BUS_EventCollectionCS.Get(actor);
            if (col == null) return;
            s.OnDead = (attacker, reason, dmgId, stiff, am, req, isDot, abnormal) => OnLockedUnitDead(reason.ToString());
            col.Evt_UnitDead += s.OnDead;   // 只能 +=（官方 Delegate.Combine）
            s.Col = col;
            s.Actor = actor;
            A11yLog.Info($"[NavMenu] ✅ 已订阅 Evt_UnitDead（怪物槽目标 {t!.Name}：死了当场解锁）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 怪物槽订阅失败（1 秒慢表照跑）: {ex.Message}");
        }
    }

    /// <summary>交互物槽：订目标自己事件集上的 Evt_TriggerFinishInteract（声明 BUS_EventCollectionCS.cs:840，
    /// 发点 InteractStepAction.cs:208，载荷=玩家）+ 目标 BUC_InteractData 的持久状态变化
    /// （声明 BUC_InteractData.cs:233，setter 发起点 :60-65 → :318-322；官方订阅 BIS_PersistentECSDataSystem.cs:83-87）。
    /// 组件读不到时只订前者（老口径：挂上时就没组件的目标不拿"组件没了"当判据）。</summary>
    static void SyncInteractSub(NavPoint? t)
    {
        var actor = t?.Actor;
        var s = _interactSub;
        if (ReferenceEquals(s.Actor, actor)) return;
        UnhookSlotSub(s);
        if (actor == null || actor.IsDestroyed) return;
        try
        {
            var col = BUS_EventCollectionCS.Get(actor);
            if (col != null)
            {
                s.OnFinishInteract = OnLockedInteractFinished;
                col.Evt_TriggerFinishInteract += s.OnFinishInteract;   // 只能 +=
                s.Col = col;
            }
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data != null)
            {
                s.OnStateChg = OnLockedInteractStateChanged;
                data.OnInteractUnitStatePersistentChg += s.OnStateChg;   // 这是 C# event：+= / -= 都行
                s.Data = data;
            }
            s.Actor = actor;
            if (col != null || data != null)
                A11yLog.Info($"[NavMenu] ✅ 已订阅交互物事件（{t!.Name}：Evt_TriggerFinishInteract"
                             + (data != null ? " + 持久状态变化" : "（无 BUC_InteractData 组件）") + "）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 交互物槽订阅失败（1 秒慢表照跑）: {ex.Message}");
        }
    }

    /// <summary>退一个槽的订阅（换订/解锁/停机都走它）。</summary>
    static void UnhookSlotSub(SlotSub s)
    {
        try
        {
            if (s.Col != null)
            {
                if (s.OnDead != null) s.Col.Evt_UnitDead -= s.OnDead;
                if (s.OnFinishInteract != null) s.Col.Evt_TriggerFinishInteract -= s.OnFinishInteract;
            }
            if (s.Data != null && s.OnStateChg != null)
                s.Data.OnInteractUnitStatePersistentChg -= s.OnStateChg;
        }
        catch { }
        s.Col = null;
        s.Data = null;
        s.OnDead = null;
        s.OnFinishInteract = null;
        s.OnStateChg = null;
        s.Actor = null;
    }

    /// <summary>1 秒慢表：只剩换不掉的判据（其余全归事件主干）。</summary>
    static void SlowCheck()
    {
        RefreshEnemyLockUsable();     // 招云手势分流：换不掉（锁槽状态 + 血条标志）
        RefreshNativeLockPresence();  // 下键短按分流：换不掉（游戏原生锁）
        SlowRebindPlayerPawn();       // 玩家级订阅的安全网（换 pawn 的即时路径是那条事件）

        // 目标销毁 → 怪先试"重捕同名怪"（锁定自愈：凤翅将军换壳，2026-09-19），其余就地解锁。
        // 这一条留在慢表是因为引擎侧 AActor.OnDestroyed 挂不上托管处理器（三条实核见本区段顶部注释），
        // 1 秒内兜住。
        SlowCheckDestroyed(_landmarkLock, isEnemySlot: false);
        SlowCheckDestroyed(_enemyLock, isEnemySlot: true);
        SlowCheckDestroyed(_interactLock, isEnemySlot: false);
        SlowCheckDestroyed(_storyLock, isEnemySlot: false);

        // 采集物/宝箱：被采集/打开后 actor 移到远处（偏离锁定点 >50 米），其余信号不变——老口径照搬
        SlowCheckInteractMoved(_interactLock);
    }

    static void SlowCheckDestroyed(NavPoint? t, bool isEnemySlot)
    {
        var actor = t?.Actor;
        if (t == null || actor == null) return;   // 静态坐标目标：无自动解锁（老口径）
        try
        {
            if (!actor.IsDestroyed) return;
            if (isEnemySlot && TryReacquireEnemy(t)) return;
            AutoUnlock(t, $"{t.Name}已消失");
        }
        catch { }
    }

    /// <summary>交互物"被挪走 50 米"（宝箱/采集物被开走后 actor 被藏到远处）。
    /// 组件没了 / 计数变了 / 持久状态变了那三条已经改事件，这里不再重复判。</summary>
    static void SlowCheckInteractMoved(NavPoint? t)
    {
        var actor = t?.Actor;
        if (t == null || actor == null) return;
        try
        {
            if (actor.IsDestroyed) return;   // 销毁那条在上面管
            var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (idata == null) return;       // 组件没了：Evt_TriggerFinishInteract 已覆盖
            var type = idata.InteractiveUnitCommDesc?.InteractType;
            if (type == EInteractType.Collection || type == EInteractType.StandardObj || type == EInteractType.StrangeBox)
            {
                var p = actor.GetActorLocation();
                double dx = p.X - t.X, dy = p.Y - t.Y;
                if (System.Math.Sqrt(dx * dx + dy * dy) / 100.0 > 50.0)
                {
                    A11yLog.Info($"[NavMenu] 交互物自动解锁: {t.Name}（已被挪走 >50 米）");
                    AutoUnlock(t, "已解锁");
                }
            }
        }
        catch { }
    }

    /// <summary>怪死了（目标自己集子上的 Evt_UnitDead）。
    /// <para>口径：<b>不算 "OnlyDestroyUnit"</b>——那一条是"销毁但没死"（换图清场 / 凤翅将军换壳，
    /// 发点见 BGW_CricketBattleMgr.cs:450、BIS_ResetActorManager.cs:394），
    /// 前者交给慢表的"销毁→解锁"，后者交给慢表的"重捕同名怪"（锁定自愈，2026-09-19），这里不抢。
    /// 为什么用字符串比而不是 <c>EDeadReason.OnlyDestroyUnit</c>：该枚举的声明不在现有反编译产物里
    /// （BtlSvr.Main 只导出到一个文件），名字空间核实不到；成员名有发点实锤，故按名字比对
    /// （lambda 的形参类型由 Del_UnitDead 推出，不写枚举类型名）。</para></summary>
    static void OnLockedUnitDead(string reason)
    {
        NoteFirstLockEvent("Evt_UnitDead");
        // 用 Contains 而不是整串相等：这个枚举的 C# 侧 ToString 格式没法离线核实（声明不在反编译产物里），
        // 万一它带类型前缀（"EDeadReason.OnlyDestroyUnit" 之类），整串比对会失手 → 蟋蟀换壳那一拍
        // 会把锁放掉（锁定自愈白做）。Contains 不会误伤别的死因（没有第二个死因含这个名字）。
        if (reason.Contains("OnlyDestroyUnit")) return;
        var t = _enemyLock;
        if (t?.Actor == null) return;
        if (!ReferenceEquals(t.Actor, _enemySub.Actor)) return;   // 迟到的老订阅回调不许误杀新锁
        A11yLog.Info($"[NavMenu] 怪物锁自动解锁: {t.Name} 已死亡（{reason}）");
        EnemyLockUsable = false;   // 招云手势分流标志当场落地，不必等慢表
        AutoUnlock(t, "目标已击败，导航结束");
    }

    /// <summary>交互完成（目标自己集子上的 Evt_TriggerFinishInteract，载荷=玩家）。</summary>
    static void OnLockedInteractFinished(AActor player)
    {
        NoteFirstLockEvent("Evt_TriggerFinishInteract");
        var t = _interactLock;
        if (t?.Actor == null) return;
        if (!ReferenceEquals(t.Actor, _interactSub.Actor)) return;
        var idata = _interactSub.Data;
        A11yLog.Info($"[NavMenu] 交互物自动解锁: {t.Name}（交互完成事件，类型={idata?.InteractiveUnitCommDesc?.InteractType}）");
        AutoUnlock(t, "已解锁");
    }

    /// <summary>交互物持久状态变了（开门/机关触发/收集完成）。老口径：与锁定那一刻的快照不同即解锁。</summary>
    static void OnLockedInteractStateChanged(EBGUInteractUnitState oldValue, EBGUInteractUnitState newValue)
    {
        NoteFirstLockEvent("BUC_InteractData.OnInteractUnitStatePersistentChg");
        var t = _interactLock;
        if (t?.Actor == null) return;
        if (!ReferenceEquals(t.Actor, _interactSub.Actor)) return;
        A11yLog.Info($"[NavMenu] 交互物自动解锁: {t.Name}（持久状态 {oldValue}→{newValue}）");
        AutoUnlock(t, "已解锁");
    }

    /// <summary>交互物走出可交互区（发点 BUS_InteractCompImpl.cs:475-476），或交互组件 OnEndPlay 销毁
    /// （发点 :300-301）。<b>这是本次新增的解锁时机</b>：改造前右键锁只有"被交互/被挪走"会解锁，
    /// 走远不解锁（用户 2026-10-12 口径：怪死、箱子被开、走远三种都要即时解锁）。</summary>
    static void OnPlayerLeaveActiveArea(AActor unit, EInteractType type)
    {
        NoteFirstLockEvent("Evt_LeaveActiveArea");
        var t = _interactLock;
        if (t?.Actor == null || unit == null) return;
        if (!ReferenceEquals(t.Actor, unit)) return;
        A11yLog.Info($"[NavMenu] 交互物自动解锁: {t.Name}（离开可交互区/交互组件销毁，类型={type}）");
        AutoUnlock(t, "已解锁");
    }

    /// <summary>第一次真收到事件留一行 Info（订阅成功 ≠ 事件真在来；只一行）。</summary>
    static void NoteFirstLockEvent(string name)
    {
        if (_firstEventLogged) return;
        _firstEventLogged = true;
        A11yLog.Info($"[NavMenu] 📣 首次收到 {name}：锁定目标改事件驱动，1 秒慢表只剩换不掉的判据");
    }

    /// <summary>热重载/卸载退订（2026-10-12 §2.2）。
    /// <b>待接线</b>：<c>ModMain.Stop()</c> 里补一行 <c>NavMenu.Stop();</c>（那个文件不在本次改造范围）。</summary>
    public static void Stop()
    {
        UnhookSlotSub(_enemySub);
        UnhookSlotSub(_interactSub);
        try
        {
            if (_playerPawnCol != null && _onLeaveActiveArea != null)
                _playerPawnCol.Evt_LeaveActiveArea -= _onLeaveActiveArea;
            if (_playerCol != null && _onPawnChange != null)
                _playerCol.Evt_BPS_OnControlledPawnChange -= _onPawnChange;
        }
        catch { }
        _playerPawnCol = null;
        _playerCol = null;
        _onLeaveActiveArea = null;
        _onPawnChange = null;
        _subPawn = null;
        _eventDriven = false;
        _firstEventLogged = false;
        _lastSlowMs = 0;
    }

    // ── 锁定怪实时位置雷达：2026-09-22 加，2026-10-08 撤 ────────────────────
    // 撤掉的是"战斗中每 3 秒自动念一次锁定目标"这一路（TickEnemyTracker + AnnounceEnemyLive
    // + 两个字段和一个间隔常量 + 本地估时函数 EstimateSpeechMs），以及 LockEnemy 里给它起拍的那一行。
    // 为什么撤（用户 2026-10-08 需求）：它绑在 <c>_enemyLock</c> 锁槽上，而锁槽就是"锁定即导航"
    // 那一套的门票——只想听方位/距离也得先锁一只怪，一锁上 RouteFollower 立刻开始带路导航，
    // 不值当；怪被销毁重建时锁还会断，雷达跟着哑。
    // **按键那一路一行没动**：\（<see cref="OnUpShortPress"/>）、Y（<see cref="SpeakLockVitals"/>，
    // 2026-10-15 由 G 挪到 Y——G 撞游戏的召唤筋斗云/上下坐骑）、
    // 手柄短按上键/下键（<see cref="SpeakCurrentLockLive"/> / <see cref="SpeakEnemyLocked"/>）
    // 照旧按需念方位/距离/血量；<see cref="SpeakTarget"/> 与 <see cref="PollLockedTarget"/> 的
    // 巡检/自动解锁也原样保留。
    // 那个需求改由「战斗追踪」承担（设置菜单 → 战斗辅助 → 战斗追踪，2026-10-08 当天做好，
    // 见 BM\Battle\CombatTracker.cs）：只读扫战场、不装锁槽、不起导航。

    static void PollSlot(NavPoint? t, string kind)
    {
        if (t == null || t.Actor == null) return;   // 静态坐标目标：无自动解锁
        try
        {
            var actor = t.Actor;
            if (actor.IsDestroyed)
            {
                // 锁定自愈（2026-09-19）：目标销毁 ≠ 它走了。凤翅将军（巨型蟋蟀）飞到第三个点会
                // 销毁重建，一重建锁定就断——而它一圈要 45 秒，锁不住就没法"长按锁定跟一圈"。
                // 先试着重捕同名活体，捕到就悄悄换壳继续锁，不播报不打断。
                if (kind == "怪物" && TryReacquireEnemy(t)) return;
                AutoUnlock(t, $"{t.Name}已消失");
                return;
            }
            // 2026-08-10：不再用血条"死"做自动解锁——该信号不可靠（玩家死亡重置/战前状态都会标"死"，
            // 实测广智战前即标死，会导致锁定被 500ms 自动解除）。玩家自己掌握进度。
            // 仅交互物槽保留"被交互/被捡走"判定（右键锁定，拾取类物品用）。
            if (kind == "交互物")
            {
                // "被交互/被捡走"判定只对右键交互物槽生效（2026-08-09 修复：
                // 土地庙/Boss 槽误套用会因无交互数据组件被 0.5 秒自动解锁）
                var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                bool interacted = false;
                if (idata == null)
                {
                    // 交互物：被交互后数据组件消失（拾取类可能直接销毁，已在上方 IsDestroyed 覆盖）
                    interacted = true;
                }
                else if (t.InteractCounterAtLock >= 0 && idata.InteractCounter != t.InteractCounterAtLock)
                {
                    // 宝箱/常驻类：打开后组件还在，靠交互计数变化识别
                    interacted = true;
                }
                else if (t.InteractStateAtLock.HasValue
                         && idata.InteractUnitStatePersistent != t.InteractStateAtLock.Value)
                {
                    // 门/机关/佛目珠等：计数不变、本体不动，但持久状态变了（开门/机关触发/收集）。
                    // 对全部交互物生效，不加类型限制（2026-08-31 门解锁修复，实测确认状态变化链路）
                    interacted = true;
                }
                else
                {
                    // 采集物/宝箱：被采集/打开后 Actor 被隐藏到远处（位置偏离锁定点），其余信号不变
                    var type = idata.InteractiveUnitCommDesc?.InteractType;
                    if (type is EInteractType.Collection or EInteractType.StandardObj or EInteractType.StrangeBox)
                    {
                        var p = actor.GetActorLocation();
                        double dx = p.X - t.X, dy = p.Y - t.Y;
                        if (System.Math.Sqrt(dx * dx + dy * dy) / 100.0 > 50.0) interacted = true;
                    }
                }
                if (interacted)
                {
                    A11yLog.Info($"[NavMenu] 交互物自动解锁: {t.Name} (类型={(idata?.InteractiveUnitCommDesc?.InteractType).ToString()})");
                    AutoUnlock(t, "已解锁");
                }
            }
        }
        catch { }
    }

    /// <summary>自动解锁：清锁定槽 + 仅当导航由该锁发起才停止（2026-08-09 修复：解锁后导航空跑；
    /// 2026-08-10 改 owner 引用判定：不误停别人发起的导航）。</summary>
    static void AutoUnlock(NavPoint? t, string msg)
    {
        RouteFollower.StopIfOwner(t);
        UnlockSlot(t);
        Speak(msg, interrupt: false);   // 排队，不打断"获得物品"播报
    }

    // ── 锁定自愈（2026-09-19）───────────────────────────────────────────────

    /// <summary>重捕节流（毫秒）：两次尝试之间至少隔这么久，别让 500ms 的巡检每次都全量枚举。
    /// 最坏情况（目标一直捕不到）也只多花 2 秒才自动解锁，人感觉不出来。</summary>
    const int ReacquireIntervalMs = 2000;

    /// <summary>重捕总次数上限：兜底，防止"目标反复销毁重建"时无限重捕。
    /// 蟋蟀一圈最多销毁一次，给 20 次足够跑完十几圈。</summary>
    const int ReacquireMax = 20;

    /// <summary>目标销毁后，重新找一只同名的活体把锁接过去（静默：不播报、不打断导航）。
    /// 判据：世界全量枚举里，单位名归一化后完全相等（蟋蟀击杀点 → 蟋蟀击杀点）。
    /// 找不到 / 节流中 / 超上限 → false，交回给 AutoUnlock 走正常解锁。</summary>
    static bool TryReacquireEnemy(NavPoint t)
    {
        try
        {
            if (t.ReacquireCount >= ReacquireMax) return false;

            long now = Environment.TickCount;
            if (t.LastReacquireMs != 0 && now - t.LastReacquireMs < ReacquireIntervalMs) return true;   // 节流中：先不解锁，等下一轮
            t.LastReacquireMs = (int)now;

            var want = AreasData.NormalizeName(t.Name);
            if (string.IsNullOrEmpty(want)) return false;

            AActor? found = null;
            var world = WkUtils.GetWorld();
            if (world == null) return false;
            foreach (var u in world.GetAllActorsOfClassList<AActor>())
            {
                try
                {
                    if (u == null || u.IsDestroyed) continue;
                    // 判据和怪物扫描一致（有血条数据才算"单位"），省掉全图无关 actor 的名字解析
                    if (BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(u) == null) continue;
                    var n = AreasData.NormalizeName(EnvironmentScanner.ResolveUnitName(u, out _));
                    if (n == want) { found = u; break; }
                }
                catch { }
            }
            if (found == null) return false;

            // 换壳：锁还是那把锁（导航 owner 引用不变，RouteFollower 不用重启），只换 Actor 和坐标
            var p = found.GetActorLocation();
            t.Actor = found;
            t.X = p.X; t.Y = p.Y; t.Z = p.Z;
            t.ReacquireCount++;
            t.LostCount++;

            // 静默换壳：不播报、不启动导航——玩家只是要"锁还在"，不需要每次都被打断
            A11yLog.Info($"[NavMenu] 🔄 锁定自愈: {t.Name} 换壳成功（第 {t.ReacquireCount} 次），新位置=({p.X / 100:F0},{p.Y / 100:F0},{p.Z / 100:F0})");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 锁定自愈异常: {ex.Message}");
            return false;
        }
    }

    /// <summary>按引用解锁对应锁定槽（四个槽互不干扰）。</summary>
    static void UnlockSlot(NavPoint? t)
    {
        if (t == null) return;
        if (_landmarkLock == t) _landmarkLock = null;
        if (_enemyLock == t) _enemyLock = null;
        if (_interactLock == t) _interactLock = null;
        if (_storyLock == t) _storyLock = null;
    }

    /// <summary>键盘 Alt+Enter：把四个锁定槽 + 游戏的原生锁定一次性全解开
    /// （2026-10-03 用户键位表；2026-10-05 追加后半——用户实测"用游戏原生锁定锁上的怪，
    /// 按 Alt+回车 却报没有锁定目标"，要求"Alt+回车能解除所有的锁定目标，包括游戏的原生锁定"）。
    /// <para>与单键解锁同一套规矩：先 <see cref="RouteFollower.StopIfOwner"/>——只停"这个锁自己发起的导航"，
    /// 不误伤别人（这条规则是 2026-08-17 定的，Alt+Enter 不该破例）。最后兜一道
    /// "导航还在跑但已经没有任何锁持有它" → 也停掉，免得留下一个谁都关不掉的导航。</para>
    /// <para>游戏那把原生锁交给 <see cref="GameTargetLock.ReleaseNativeManualLock"/>（为什么不是顺手再调
    /// 一次玩家那个锁定开关，见那边的注释）：解掉了就算一个名额，和四个锁槽一起数进"共N个"。</para>
    /// <para>播报：mod 四个槽一个都没锁、游戏那边也没锁着 → 直说"没有锁定的目标"——按了键必须有回音；
    /// 游戏那把锁解不掉的两种情况（自动锁/技能锁、信号没生效）单独补一句实情
    /// ——不补的话"已全部解锁"就是句假话，跟这次要修的病一个性质。</para>
    /// <para>传送确认框开着时顺手把框关掉（锁都没了，确认下去会往一个已经解锁的目标跳）。</para></summary>
    public static void UnlockAll()
    {
        if (TutorialBlocked()) return;
        try
        {
            // 2026-10-28：锁全解了，就把"强行锁定之后替玩家转镜头 / 还没做的两次原生重试"一起收掉
            // ——不收的话镜头还往那只怪转，转完还会把原生锁重新挂回去（刚说完"已全部解锁"又自己锁上）。
            CameraTurnKeys.CancelSeek("Alt+回车 解锁全部");
            int n = 0;
            var slots = new[] { _storyLock, _enemyLock, _landmarkLock, _interactLock };
            foreach (var t in slots)
            {
                if (t == null) continue;
                RouteFollower.StopIfOwner(t);
                n++;
            }
            _storyLock = null;
            _enemyLock = null;
            _landmarkLock = null;
            _interactLock = null;
            _lastLockSlot = null;
            if (RouteFollower.IsFollowing)
            {
                RouteFollower.Stop();
                A11yLog.Info("[NavMenu] Alt+Enter 解锁全部：导航还在跑但已无锁持有，一并停掉");
            }
            if (CurrentMode == Mode.TeleportConfirm) ExitTeleportConfirm();

            // 游戏那把原生锁（2026-10-05）：键盘回车原生锁怪时 mod 故意不装槽（见上面"游戏原生锁的读口"那一节），
            // 以前这里只数四个槽、数出 0 就报"没有锁定的目标"——锁明明还在，用户听到的是句假话。
            var native = GameTargetLock.ReleaseNativeManualLock("Alt+Enter 解锁全部");
            if (native == GameTargetLock.NativeUnlock.Released)
                NativeManualLockPresent = false;   // 手柄下键短按的分流标志，不用等下一拍巡检

            int total = n + (native == GameTargetLock.NativeUnlock.Released ? 1 : 0);
            string? extra =
                native == GameTargetLock.NativeUnlock.NotManual ? "游戏自己锁的，解不掉"
                : native == GameTargetLock.NativeUnlock.Failed ? "游戏那把锁没解开"
                : null;
            A11yLog.Info($"[NavMenu] Alt+Enter 解锁全部：mod 锁槽 {n} 个，游戏原生锁={native}，合计 {total} 个");
            if (total > 0)
                Speak(extra == null ? $"已全部解锁，共{total}个" : $"已全部解锁，共{total}个，{extra}", true);
            else
                Speak(extra ?? "没有锁定的目标", true);
        }
        catch (Exception ex) { A11yLog.Warning($"[NavMenu] Alt+Enter 解锁全部异常: {ex.Message}"); }
    }

    /// <summary>抢导航前撕旧票（2026-08-10）：当前导航归别人的锁 → 旧锁当场自动解除。
    /// 规则：导航归谁，锁就跟谁——锁与导航严格一一对应，导航被新锁抢走时旧锁不再挂空。
    /// 四个锁定槽（建筑/交互/剧情/怪物）均可发起导航，均会被撕票/被撕（2026-08-17 怪物槽加入）。</summary>
    static void StealNavigation(NavPoint? newOwner)
    {
        var old = RouteFollower.CurrentOwner as NavPoint;
        if (old != null && !ReferenceEquals(old, newOwner)) UnlockSlot(old);
    }

    /// <summary>短按左光标：菜单中→重播当前项；其余情况→建筑扫描（土地庙/打坐点，锁定与否都可用，
    /// 2026-08-10 定稿：锁定后原"方向引导/目标播报"分支移除，扫建筑功能不随锁定状态丢失）。
    /// 导航中的方向引导走短按上键；目标方位距离由导航自动播报。</summary>
    public static void OnShortPress()
    {
        if (CurrentMode == Mode.Selecting)
        {
            SpeakCurrent();
            return;
        }
        EnvironmentScanSpeaker.OnBuildingScanKey();
    }

    /// <summary>锁定中短按下键（2026-08-17 怪物锁改导航后，与交互锁同款）：
    /// 导航由怪物锁发起 → 方向引导；否则（锁在但导航被切走/无导航）→ 播报锁定目标方位血量。
    /// <para>2026-10-24：导航中的方向引导改走 <see cref="SpeakNavHeading"/>（先声呐点，声呐没信号才老那句）。</para>
    /// <para>2026-10-05：槽空但游戏原生锁着时也走播报（<see cref="NativeLockPoint"/>）——
    /// 以前那种情况直接掉到"扫怪"，用户按一下想听这只怪在哪、结果又扫了一遍。</para></summary>
    public static void SpeakEnemyLocked()
    {
        // 2026-11-07 修（用户实机：短下念的是行什，长下却报「炎赫赫已经没了」）：
        // 短下报的是「现在锁着谁」（锁槽优先，槽空认游戏原生锁），长下锁的是「刚扫到谁」——
        // 两个变量以前不通气，而这一支**并不重扫**，于是长按会拿更早那条老记录去锁。
        // 现在：报的是哪只，就把它记进「刚扫到的怪」，长按跟耳朵走。只记活着的（静态点不记）。
        var t = _enemyLock ?? NativeLockPoint("手柄短按下键");
        if (t?.Actor != null && !t.Actor.IsDestroyed)
            EnvironmentScanner.NoteEnemySpoken(t.Actor, t.Name);
        if (_enemyLock != null && RouteFollower.CurrentOwner == _enemyLock)
        {
            SpeakNavHeading();
            return;
        }
        SpeakTarget(t);
    }

    /// <summary>锁定中短按右键（2026-08-30 方案二）：导航中→方向引导；到达/无导航→播报锁定交互物实时方位距离。
    /// <para>2026-10-24：导航中的方向引导改走 <see cref="SpeakNavHeading"/>（先声呐点，声呐没信号才老那句）。</para></summary>
    public static void SpeakInteractLocked()
    {
        if (_interactLock != null && RouteFollower.CurrentOwner == _interactLock)
            SpeakNavHeading();
        else
            SpeakTarget(_interactLock);
    }
    // （2026-08-23）SpeakInteractLocked 曾移除：锁定中短按右键恢复"交互物扫描"，导航方向引导统一走短按上键。
    // 2026-08-30 方案二重新启用：导航到达后交互锁保留，短按右键 = 复读锁定宝箱实时方位/距离，
    // 不再走扫描循环（XInputPoller 锁定时分流到本方法）。

    /// <summary>键盘 Y：只念锁定目标的血量（2026-10-03 用户键位表；**2026-10-15 由 `G` 挪到 `Y`**
    /// ——玩家反馈 `G` 撞游戏的"召唤筋斗云/上下坐骑"，见 `KeyBindings.RegisterAll` 那一段）。
    /// 血量口径与 <see cref="SpeakTarget"/> 那条实时播报路一字不差（血条被游戏点亮时用血条字段，
    /// 第六章花果山那类没点亮的走属性 Hp/HpMax）；锁的是静态目标（土地庙/剧情站）没有活体就直说
    /// "没有血量"，读不到就直说"读不到"——按了键必须有回音，静默会被当成键坏了。
    /// 一个锁都没有时那句由 <see cref="Speak"/> 出声。
    /// <para>2026-10-05 修：四个锁槽都空时改认**游戏原生锁**（<see cref="NativeLockPoint"/>）——
    /// 键盘回车锁怪原生成功时 mod 不装槽，以前这里会报"没有锁定目标"，用户实测就是这个问题。
    /// 口径上"你自己装的槽"优先于"游戏锁的那只"：两个都锁着且不是同一只时，报你要求装的那只。</para>
    /// <para>为什么和"\"（短按上键那套）分开：上键那套是方位+距离为主（导航中还是路线引导），
    /// Y 只管血条这一个数，打 Boss 时要的是"还剩多少"，不该夹带方位词。</para></summary>
    public static void SpeakLockVitals()
    {
        try
        {
            var t = CurrentLock() ?? NativeLockPoint("Y 键血量");
            if (t == null) { Speak("没有锁定的目标", true); return; }
            var actor = t.Actor;
            if (actor == null || actor.IsDestroyed) { Speak($"{t.Name}，没有血量", true); return; }
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            float hpPct = bar != null ? bar.BloodBarPercent * 100f : -1f;
            if (bar == null || bar.BarType == BtlShare.EBGUBloodBarType.None)
                hpPct = WorldEntityScanner.ReadHpPercent(actor);
            if (hpPct < 0) Speak($"{t.Name}，血量读不到", true);
            else Speak($"{t.Name}，血量{hpPct:F0}%", true);
        }
        catch (Exception ex) { A11yLog.Warning($"[NavMenu] Y 键血量播报异常: {ex.Message}"); }
    }

    /// <summary>短按上键（Idle）：导航中 → 报**声呐所指的那个点**；没在导航 → 播报当前锁定目标的实时方位/距离。
    /// 2026-09-19 用户要求：问不到路（接力也没找到落脚点）时导航根本起不来，短按上键照样要知道
    /// 目标此刻在哪、多远，好朝那儿走几步重新锁。
    /// <para><b>2026-10-24 改（用户口径）</b>：以前导航中念的是"下一个路线节点"的方向与沿路线剩余里程
    /// （「前，距离约86米」），可耳朵里"叮"指的却是十几米外那一点，两边方向常常对不上，玩家会懵。
    /// 现在导航中先问 <see cref="RouteFollower.TrySpeakBeaconPoint"/>：念「右前，14米」，
    /// **与"叮"同一个点、同一个数**；声呐没信号（在背包/土地庙页里、刚换图重锚定、路线挂起）才退回老口径
    /// <see cref="RouteFollower.SpeakHeadingGuide"/>。原来那句挪到 `]` 键（<see cref="OnNextNodeKey"/>）。
    /// 没在导航时行为**一字未改**（路标声呐 / 锁定目标 / 那句"未在导航中"）。</para>
    /// <para>2026-10-09 那格（路标声呐钉着目标、且比锁定后挂 → 报声呐那个）现在只在**没在导航**时生效
    /// ——导航中按键答复的唯一依据是导航的声呐（2026-10-24 用户口径）；两者真同时存在时，
    /// 想听路标那个就先停下导航再按。</para></summary>
    public static void OnUpShortPress()
    {
        if (RouteFollower.IsFollowing)
        {
            SpeakNavHeading();
            return;
        }
        if (TrySpeakSonarMarker()) return;
        SpeakCurrentLockLive();
    }

    /// <summary>导航中"问方向"的**统一出口**（2026-10-24 用户口径：四个入口一个说法）：
    /// 先报声呐指的那个点（<see cref="RouteFollower.TrySpeakBeaconPoint"/>，「右前，14米」），
    /// 声呐没信号才退回老那句（<see cref="RouteFollower.SpeakHeadingGuide"/>，「前，距离约86米」）。
    /// <para>四个入口：`\` 与手柄上十字（<see cref="OnUpShortPress"/>）、锁着怪按手柄下十字
    /// （<see cref="SpeakEnemyLocked"/>）、锁着交互物按手柄右十字（<see cref="SpeakInteractLocked"/>）。
    /// 用户原话「不要让玩家再懵逼了」——同一个导航里不能两套方向。</para></summary>
    static void SpeakNavHeading()
    {
        if (RouteFollower.TrySpeakBeaconPoint()) return;
        RouteFollower.SpeakHeadingGuide();
    }

    /// <summary>`]` 键（键盘，2026年10月24日用户定的新键位，"反斜杠左边那个键"）：
    /// 报**下一个节点的方位 + 沿路线还要走多少**——就是原来 `\` 那句，用户原话
    /// 「查看下一个节点的方位的这个播报也不要彻底删掉，而是移动到】键」。
    /// <see cref="RouteFollower.SpeakHeadingGuide"/> 一字未改，照旧念「前，距离约86米」。</summary>
    /// <para>没在导航时按用户口径：**有锁** → 报锁定目标的实时方位距离（<see cref="SpeakCurrentLockLive"/>）；
    /// **没锁** → 那句「未在导航中」由同一个方法补上（两句话都在那一处，别在这里再写一遍）。</para>
    public static void OnNextNodeKey()
    {
        if (RouteFollower.IsFollowing)
        {
            RouteFollower.SpeakHeadingGuide();
            return;
        }
        SpeakCurrentLockLive();
    }

    /// <summary>这一下该不该报"路标声呐钉着的那个"（2026-10-09 用户口径，计划 §3.5）。是 → 已经报完（返回 true）。
    ///
    /// <para><b>两根同级钩子谁后挂谁说话</b>：比较声呐最后挂上／改钉的时刻
    /// （<c>WaypointSonar.MarkerAttachedAtMs</c>）与锁定最后挂上的时刻（<see cref="LastLockAttachedMs"/>），
    /// 取新的那根。先锁 B 导航着、后来给 A 挂声呐 → 报 A（路线朝向这一下让位）；先挂声呐再锁 B → 报 B（老口径）。
    /// 声呐目标没了（自动解除）→ <c>CurrentMarkerPoint()</c> 返回 null，自然回落到锁定那根。</para>
    ///
    /// <para><b>声呐那一支是只读快照</b>：不装锁槽、不起导航、不参与"再按一次=解锁"、
    /// 不动游戏锁定状态——与"游戏原生锁"那条（<see cref="NativeLockPoint"/>）同款，
    /// 于是念的口径（<see cref="SpeakTarget"/>）与锁定目标<b>一字不差</b>。</para>
    ///
    /// <para><b>两条各跑各的</b>：这里只是"按键报谁"的分支——锁定那条的路线导航照旧跑、
    /// 声呐照旧响，互不停、互不改任何状态（不是"挂声呐就把导航顶掉"）。</para></summary>
    static bool TrySpeakSonarMarker()
    {
        var p = WaypointSonar.CurrentMarkerPoint();
        if (p == null) return false;                                              // 没钉着：老口径
        if (WaypointSonar.MarkerAttachedAtMs <= LastLockAttachedMs) return false; // 锁定是后挂的：老口径报锁定
        SpeakTarget(p);
        return true;
    }

    /// <summary>播报当前锁定目标"此刻"的方位/距离（复用各锁定槽短按时的同款播报）。
    /// 剧情站先重新解析一次：Boss 出生/挪窝后能拿到真身坐标，顺手把锁更新成实时目标，
    /// 之后锁定巡检也能接管（消失即自动解锁）。没有锁定目标才说"未在导航中"。
    /// <para>2026-10-05：锁槽全空时认游戏原生锁（<see cref="NativeLockPoint"/>）——
    /// 键盘回车的原生锁以前在这里也会被念成"未在导航中"。</para></summary>
    public static void SpeakCurrentLockLive()
    {
        var t = CurrentLock() ?? NativeLockPoint("\\ 锁定目标朝向");
        if (t == null)
        {
            Speak("未在导航中", true);
            return;
        }
        // 剧情站 + 目标不是活体（静态坐标兜底）：重新解析一次，尽量换成实时目标
        if (t.Station != null && (t.Actor == null || t.Actor.IsDestroyed))
        {
            try
            {
                var ppos = WkUtils.GetControlledPawn()?.GetActorLocation();
                if (ppos != null)
                {
                    var res = StoryData.ResolveStation(t.Station, ppos.Value.X, ppos.Value.Y, ppos.Value.Z);
                    if (res != null)
                    {
                        t.X = res.Pos.X; t.Y = res.Pos.Y; t.Z = res.Pos.Z;
                        if (res.Actor != null) t.Actor = res.Actor;
                        A11yLog.Info($"[NavMenu] 上键实时播报：{t.Name} 重新解析 ({t.X:F0},{t.Y:F0},{t.Z:F0})，"
                                     + $"活体={(res.Actor != null)}");
                    }
                }
            }
            catch (Exception ex) { A11yLog.Warning($"[NavMenu] 上键实时播报解析异常: {ex.Message}"); }
        }
        // 日志留坐标：排查"报的距离不对"时能直接对账（用户听不到坐标，纯给开发看）
        try
        {
            var ppos = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (ppos != null)
            {
                double dx = t.X - ppos.Value.X, dy = t.Y - ppos.Value.Y;
                A11yLog.Info($"[NavMenu] 上键实时播报: {t.Name} @ ({t.X:F0},{t.Y:F0},{t.Z:F0})"
                             + $" 距 {System.Math.Sqrt(dx * dx + dy * dy) / 100.0:F0}m 活体={(t.Actor != null && !t.Actor.IsDestroyed)}");
            }
        }
        catch { }
        SpeakTarget(t);
    }

    /// <summary>当前锁定槽：优先"最近锁定的那个"（还锁着才算），否则按剧情/怪物/建筑/交互顺序取第一个。</summary>
    static NavPoint? CurrentLock()
    {
        if (_lastLockSlot != null &&
            (ReferenceEquals(_lastLockSlot, _storyLock) || ReferenceEquals(_lastLockSlot, _enemyLock) ||
             ReferenceEquals(_lastLockSlot, _landmarkLock) || ReferenceEquals(_lastLockSlot, _interactLock)))
            return _lastLockSlot;
        return _storyLock ?? _enemyLock ?? _landmarkLock ?? _interactLock;
    }

    /// <summary>游戏原生锁那只怪，临时包成一个 NavPoint 给"只读播报"用（2026-10-05）。
    /// <para><b>什么时候用</b>：四个锁槽全空、但游戏自己锁着人（键盘回车原生锁成功时就是这种局面，
    /// 见 <see cref="NativeLockedActor"/> 那段注释）。G（血量）、\（朝向）、手柄短按下键都走它。</para>
    /// <para><b>它不是什么</b>：不装槽、不起导航、不进巡检、不参与"再按一次=解锁"——
    /// 是个一次性的只读快照（名字 + Actor，坐标由 <see cref="SpeakTarget"/> 现取）。所以原生锁
    /// 被游戏自己放掉、怪死了、换锁了，下一次按键现读就是 null 或新目标，**没有状态要维护**。</para>
    /// <para><paramref name="why"/> = 哪个入口来的，只进日志：日志里那句带上"锁定方式"
    /// （Manual/自动锁/技能锁），排查"Y 报的到底是不是我锁的那只"时一眼能看出来。
    /// 游戏没锁人 / 锁的那只已经没了 → null（调用方照旧报"没有锁定目标"）。</para></summary>
    static NavPoint? NativeLockPoint(string why)
    {
        try
        {
            var actor = NativeLockedActor();
            if (actor == null || actor.IsDestroyed) return null;
            string name = NameOfNativeTarget(actor);
            string way = "?";
            try
            {
                var pawn = WkUtils.GetControlledPawn();
                var info = pawn == null ? null : BGUFunctionLibraryCS.BGUGetTargetInfo(pawn);
                if (info != null) way = info.LockTargetWayType.ToString();
            }
            catch { }
            var p = actor.GetActorLocation();
            A11yLog.Info($"[NavMenu] {why}：mod 锁槽空着，改认游戏原生锁（{name}，锁定方式={way}）");
            return new NavPoint { Name = name, Actor = actor, X = p.X, Y = p.Y, Z = p.Z };
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] {why}：读游戏原生锁异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>原生锁那一只念什么名字：正好是刚扫到的那只 → 直接用扫描时定好的名字（最准、也最省）；
    /// 否则现查（与扫描同一口径：影神图卡表 → 交互真名 → 地图登记点兜底，见
    /// <see cref="EnvironmentScanner.ResolveUnitName"/>）。查不出来照实念"目标"。</summary>
    static string NameOfNativeTarget(AActor actor)
    {
        var scanned = EnvironmentScanner.LastSpokenEnemy;
        if (scanned?.Actor != null && ReferenceEquals(scanned.Actor, actor) && !string.IsNullOrWhiteSpace(scanned.Name))
            return scanned.Name;
        try { return EnvironmentScanner.ResolveUnitName(actor, out _); }
        catch { return "目标"; }
    }

    /// <summary>导航播报：锁定目标的方向/距离/血量（近距 HRTF 叮）。各锁定槽短按各自键调用。</summary>
    static void SpeakTarget(NavPoint? target)
    {
        if (target == null) return;
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        if (playerPos == null)
        {
            Speak("无法获取玩家位置");
            return;
        }

        // 动态目标（怪物/Boss）：实时取位置，死亡/消失则提示（解锁由 PollLockedTarget 巡检处理）
        double tx = target.X, ty = target.Y, tz = target.Z;
        float hpPct = -1f;
        if (target.Actor != null)
        {
            if (target.Actor.IsDestroyed)
            {
                Speak("目标已消失");
                return;
            }
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(target.Actor);
            if (bar != null)
            {
                if (bar.IsDead)
                {
                    Speak("目标已被击败");
                    return;
                }
                hpPct = bar.BloodBarPercent * 100f;
            }
            var p = target.Actor.GetActorLocation();
            tx = p.X; ty = p.Y; tz = p.Z;
        }

        double dx = tx - playerPos.Value.X;
        double dy = ty - playerPos.Value.Y;
        double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
        double az = CalcAzimuth(playerPos.Value, (float)tx, (float)ty);
        var dir = EnvironmentScanner.AzimuthToWord(az);
        var text = EnvironmentScanner.FormatAliveTarget(target.Name, hpPct, dir, dist);

        // 高差提示（2026-09-26）：这里的"距离"是平面的（dx/dy，见上面日志那行），
        // 叠层地图上"右方 2 米"可能实际是正上方 20 米——盘丝洞-底层实测就是这样：
        // 用户按上键听到"底层土地庙，右方，2 米"，走过去人却在土地庙的正上方/正下方。
        double dzM = (tz - playerPos.Value.Z) / 100.0;
        if (System.Math.Abs(dzM) >= 3.0)
            text += $"，目标在你正{(dzM > 0 ? "上方" : "下方")}约{System.Math.Abs(dzM):F0}米";

        // 近距播 HRTF 方位"叮"（靠近目标时听声辩位；远处只播报文字）
        if (SpatialBeep.IsReady && dist < 100)
        {
            PlayNearBeep(new FVector((float)tx, (float)ty, (float)tz), az, dist);
        }

        // 停顿后播报文字（游戏线程）。捕获代际：双击会递增 SpeechGen 作废（防与传送询问打架，2026-08-30）
        int gen = EnvironmentScanSpeaker.SpeechGen;
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(300);
                if (gen != EnvironmentScanSpeaker.SpeechGen) return;
                FThreading.RunOnGameThread(() => Speak(text));
            }
            catch { }
        });
    }

    /// <summary>近距 HRTF 方位"叮"：900ms 内跟随目标方位刷新（<100m 听声辩位用）。
    /// 2026-09-23 M2（计划 §5.4）：音色改用**尖嘀**（与"扫怪"同一个音），牵动下面四处一起变——
    /// 锁定剧情站 / 按键播报锁定目标（\ / 手柄短按那两条路） / 接近目标 / 传送落点（用户已确认可接受）。
    /// <para>2026-10-08：原来这里还兼着"锁怪雷达"那一声，雷达撤掉后这条注释跟着改口径
    /// ——四个场景一个没变，只是"播报锁定目标"指的是按键那一路。</para></summary>
    internal static void PlayNearBeep(FVector targetPos, double az, double dist)
    {
        int gen = EnvironmentScanSpeaker.SpeechGen;   // 捕获代际（2026-08-30：双击取消后旧循环不再盘方向）
        SpatialBeep.PlayRadar(az, dist);
        // 2026-10-12 性能改造 §4.4：原来是 Task.Run 里一支"900 毫秒 / 每 50ms"的循环，
        // 每一拍还要投一趟游戏线程——现在登记到游戏每帧泵上按 50ms 节流（本来就在游戏线程上），
        // 窗口 900 毫秒到点自动摘表。代际判据原样保留（旧叮不许劫持新方位）。
        GameFrameTick.RegisterWindow("[近距叮声] 方位跟随（50ms，窗口 900ms）", 50, 900, () =>
        {
            if (gen != EnvironmentScanSpeaker.SpeechGen) return;
            double a = EnvironmentScanner.RecalcAzimuth(targetPos);
            SpatialBeep.UpdateAzimuth(a, dist);
        });
    }

    static double CalcAzimuth(FVector playerPos, float tx, float ty)
    {
        double dx = tx - playerPos.X;
        double dy = ty - playerPos.Y;
        double az = System.Math.Atan2(dy, dx) * 180.0 / System.Math.PI;
        double yaw = PathGuidance.GetPlayerYaw();   // 统一方向基准（2026-08-21 合并三处重复实现）
        double rel = az - yaw;
        rel = ((rel % 360) + 360) % 360;
        return rel;
    }

    static void Speak(string text, bool interrupt = true)
    {
        try
        {
            A11yTolk.Speak(text, interrupt: interrupt);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[NavMenu] 播报异常: {ex.Message}");
        }
    }
}
