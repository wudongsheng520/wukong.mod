using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 导航锁定与剧情路线菜单（2026-08-10 定稿）：
/// 长按上键 → 弹出剧情路线菜单：当前章节全部站点按主线顺序列出（第X站/共Y站/类型/标记/方位距离），
/// 上下键翻站，A 键锁定并自动导航，再长按上键退出。
/// 不做任何进度记录/死亡判定（血条"死"信号不可靠，玩家自己掌握进度，乱跳站自行承担路线断裂）。
/// 四个独立锁定槽（左键建筑/下键怪物/LT 交互/上键剧情），互不读写：
/// 长按哪个键锁定，就只有长按同一个键才能解锁；解锁只停自己发起的导航（RouteFollower.StopIfOwner）。
/// 剧情菜单（Selecting）打开期间：只有上/下键挑选、A 键确认、上键长按退出有效，其余按键全部忽略。
/// </summary>
public static class NavMenu
{
    /// <summary>模式机：Selecting = 剧情路线菜单（长按上键打开）。</summary>
    public enum Mode { Idle, Selecting }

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
                    if (owner != null) UnlockSlot(owner);
                }
                catch { }
            });
        };
        // 断头找缝（2026-08-17 入口雷达）：导航路径到头仍离目标远 → 找"朝目标方向"的缝/门/洞入口，
        // 找到 → 锁定并切换导航（返回 true，RouteFollower 不再播兜底提示）。
        RouteFollower.RouteTruncated += OnRouteTruncated;
    }

    public class NavPoint
    {
        public string Name = "";
        public float X, Y, Z;
        public AActor? Actor;   // 动态目标（怪物/Boss）实时跟踪用
        public int InteractCounterAtLock = -1;   // 交互物锁定时的交互计数（-1=非交互物锁定）
    }

    // ── 剧情路线菜单状态 ──
    static int _menuCount;                        // 当前章节站点数（菜单翻站/播报用）
    static int _sel;
    static int _lastMenuIndex;                   // 会话内记住上次选中的站（菜单定位用，非进度记录）
    static StoryData.StoryChapter? _menuChapter; // 当前菜单的章节表

    // ── 四个独立锁定槽（互不冲突：长按哪里锁定，就长按哪里解锁）──
    static NavPoint? _landmarkLock;   // 左键：坐标（土地庙/打坐等）
    static NavPoint? _enemyLock;      // 下键：怪物/Boss（2026-08-17 起锁定即导航，同建筑/交互槽）
    static NavPoint? _interactLock;   // LT：交互物
    static NavPoint? _storyLock;      // 上键：剧情菜单 A 确认的剧情站（2026-08-10 独立槽，不再复用建筑槽）

    public static bool IsEnemyLocked => _enemyLock != null;
    public static bool IsInteractLocked => _interactLock != null;

    // ── XInputPoller 事件入口（均已在游戏线程）─────────────────

    /// <summary>教学序章地图（打二郎神）：导航全部静默透传，不干扰教学引导。</summary>
    static bool TutorialBlocked()
    {
        if (!GameState.IsTutorialMap) return false;
        A11yLog.Debug("[NavMenu] 守卫: 教学序章地图，导航静默");
        return true;
    }

    /// <summary>长按左光标（只管建筑锁）：菜单中→忽略（菜单只有上键长按能退出）；
    /// 建筑已锁定→解锁（仅当导航由建筑锁发起才停，不误伤别人导航）；否则锁定刚播报的建筑（土地庙/打坐点）。</summary>
    public static void OnLeftLongPress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode == Mode.Selecting) return;   // 菜单中装聋：不退出菜单、不锁建筑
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
    /// Idle→呼出剧情路线菜单。不碰建筑/怪物/交互锁。</summary>
    public static void OnUpLongPress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode == Mode.Selecting)
        {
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
        OpenStoryMenu();
    }

    /// <summary>
    /// 剧情路线菜单（2026-08-10 定稿）：列出当前章节全部站点（主线顺序），上下键翻站、A 键锁定导航。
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
            if (_menuChapter == null || _menuChapter.Route.Count == 0)
            {
                A11yLog.Warning($"[NavMenu] 剧情表未加载（chapter={chapter}），无法推荐剧情站点");
                Speak("剧情数据加载失败");
                return;
            }
            _menuCount = _menuChapter.Route.Count;
            _sel = _lastMenuIndex >= 0 && _lastMenuIndex < _menuCount ? _lastMenuIndex : 0;
            CurrentMode = Mode.Selecting;
            A11yLog.Info($"[NavMenu] 剧情路线菜单: 第{chapter}章 {_menuChapter.Name} 共{_menuCount}站");
            // 合并成一句播报：两次打断式连发第二句会掐掉第一句（2026-08-10 修复）
            var first = SpeakCurrentText();
            var msg = $"剧情路线菜单，{_menuChapter.Name}，共{_menuCount}站";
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

    /// <summary>拼装当前菜单项播报文本：第X站/共Y站，名字，类型，标记，方位，距离（站解析失败则只报名称）。</summary>
    static string SpeakCurrentText()
    {
        if (CurrentMode != Mode.Selecting || _menuCount == 0 || _menuChapter == null) return "";
        var st = _menuChapter.Route[_sel];
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();

        var sb = new System.Text.StringBuilder();
        sb.Append("第").Append(_sel + 1).Append("站，共").Append(_menuCount).Append("站，").Append(st.Name);
        sb.Append('，').Append(st.Kind == "boss" ? "Boss" : "土地庙");
        if (st.Optional) sb.Append("，可打可不打");
        if (st.Hidden) sb.Append('，').Append(string.IsNullOrEmpty(st.Note) ? "隐藏站" : st.Note);
        if (st.Final) sb.Append("，最后一站");

        if (playerPos != null)
        {
            try
            {
                var res = StoryData.ResolveStation(st, playerPos.Value.X, playerPos.Value.Y, playerPos.Value.Z);
                if (res != null)
                {
                    double dx = res.Pos.X - playerPos.Value.X, dy = res.Pos.Y - playerPos.Value.Y;
                    double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                    double az = CalcAzimuth(playerPos.Value, res.Pos.X, res.Pos.Y);
                    sb.Append('，').Append(EnvironmentScanner.AzimuthToWord(az))
                      .Append('，').Append((int)System.Math.Round(dist)).Append('米');
                    if (res.CoordsFallback) sb.Append("，坐标可能不准");
                }
                else
                {
                    A11yLog.Info($"[NavMenu] 剧情点未匹配（菜单播报）: {st.Name}");
                }
            }
            catch { }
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
        var st = _menuChapter.Route[_sel];
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        StoryData.StationResolve? res = null;
        if (playerPos != null)
        {
            try { res = StoryData.ResolveStation(st, playerPos.Value.X, playerPos.Value.Y, playerPos.Value.Z); }
            catch { }
        }
        if (res == null || playerPos == null)
        {
            A11yLog.Warning($"[NavMenu] 剧情点未匹配: {st.Name} (chapter={_menuChapter.ChapterId})");
            Speak($"未找到{st.Name}，走到附近再试");
            return;
        }

        // 剧情锁独立槽（2026-08-10：不再复用建筑槽——剧情导航只能由长按上键解锁）
        _storyLock = new NavPoint
        {
            Name = st.Name,
            X = res.Pos.X, Y = res.Pos.Y, Z = res.Pos.Z,
            Actor = res.Actor,
        };
        _lastMenuIndex = _sel;   // 会话内记住菜单位置（下次打开定位到这里）
        CurrentMode = Mode.Idle;
        _menuCount = 0;
        var menuChapter = _menuChapter;
        _menuChapter = null;

        A11yLog.Info($"[NavMenu] 锁定剧情第{menuChapter.ChapterId}章站点: {st.Name} ({(res.Actor != null ? "实时目标" : "静态坐标兜底")})");

        double dx = res.Pos.X - playerPos.Value.X;
        double dy = res.Pos.Y - playerPos.Value.Y;
        double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
        double az = CalcAzimuth(playerPos.Value, res.Pos.X, res.Pos.Y);
        var dir = EnvironmentScanner.AzimuthToWord(az);

        var sb = new System.Text.StringBuilder();
        sb.Append("已锁定，").Append(st.Name).Append('，').Append(dir)
          .Append('，').Append((int)System.Math.Round(dist)).Append('米');
        if (st.Optional) sb.Append("，可打可不打");
        if (st.Hidden) sb.Append('，').Append(string.IsNullOrEmpty(st.Note) ? "隐藏站" : st.Note);
        if (st.Final) sb.Append("，最后一站");
        if (res.CoordsFallback) sb.Append("，坐标可能不准");
        Speak(sb.ToString());

        // 近距（<100m）HRTF 方位"叮"
        if (SpatialBeep.IsReady && dist < 100)
            PlayNearBeep(new FVector(res.Pos.X, res.Pos.Y, res.Pos.Z), az, dist);

        StealNavigation(_storyLock);   // 导航归别人 → 撕旧票（锁与导航一一对应）
        // backup = 备用坐标（areas.json 岸边点）：主坐标（Boss 实测水面位置）寻路失败时重试用（2026-08-14）
        RouteFollower.StartFollowTo(st.Name, res.Pos.X, res.Pos.Y, res.Pos.Z, _storyLock, res.BackupPos);
    }

    /// <summary>退出菜单（可带提示语）。</summary>
    static void Exit(string msg)
    {
        CurrentMode = Mode.Idle;
        _menuCount = 0;
        _menuChapter = null;
        if (!string.IsNullOrEmpty(msg)) Speak(msg);
    }

    /// <summary>输入型页面打开时自动退出剧情菜单（剧情菜单只能在战斗主界面使用，2026-08-11）。
    /// 场景：呼出菜单后开背包/修行页，菜单若不退出，上下键会继续翻站。</summary>
    public static void ExitMenuOnUiOpen()
    {
        if (CurrentMode != Mode.Selecting) return;
        A11yLog.Info("[NavMenu] 输入型页面打开，剧情菜单自动退出");
        Exit("");
    }

    /// <summary>锁定刚播报的建筑（长按左十字）。</summary>
    static void LockBuilding()
    {
        var t = EnvironmentScanner.LastSpokenBuilding;
        if (t == null)
        {
            Speak("没有可锁定的建筑");
            return;
        }
        _landmarkLock = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X,
            Y = t.Position.Y,
            Z = t.Position.Z,
            Actor = t.Actor,
        };
        A11yLog.Debug($"[NavMenu] 锁定建筑: {t.Name}");
        Speak($"已锁定，{t.Name}");
        // 锁定即启动 AI 完整跟随（弯道/进度/偏离/到达，起步播全长），owner=建筑锁（只有左键长按能停）
        StealNavigation(_landmarkLock);   // 导航归别人 → 撕旧票（锁与导航一一对应）
        RouteFollower.StartFollowTo(t.Name, t.Position.X, t.Position.Y, t.Position.Z, _landmarkLock);
    }

    /// <summary>长按下光标（只管怪物锁）：菜单中→忽略；怪物已锁定→解锁（仅当导航由怪物锁发起才停）；
    /// 否则锁定刚播报的怪物/Boss 并立即导航（2026-08-17 用户要求：怪物锁由仅追踪播报改为锁定即导航）。</summary>
    public static void OnDownLongPress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode == Mode.Selecting) return;   // 菜单中装聋
        if (_enemyLock != null)
        {
            RouteFollower.StopIfOwner(_enemyLock);   // 解锁只停自己发起的导航（2026-08-17）
            _enemyLock = null;
            Speak("已解锁");
            return;
        }
        LockEnemy();
    }

    /// <summary>长按 LT（只管交互锁）：菜单中→忽略；交互物已锁定→解锁（仅当导航由交互锁发起才停）；否则锁定刚播报的交互物。</summary>
    public static void OnInteractLongPress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode == Mode.Selecting) return;   // 菜单中装聋
        if (_interactLock != null)
        {
            RouteFollower.StopIfOwner(_interactLock);
            _interactLock = null;
            Speak("已解锁");
            return;
        }
        LockInteract();
    }

    /// <summary>锁定刚播报的怪物/Boss（长按下十字），2026-08-17 起锁定即导航：
    /// 怪物是动态目标，导航到锁定时刻的位置（同剧情 Boss 行为——Boss 拉怪后会冲向玩家，
    /// 8m 到达判定在接敌时自然触发）；怪移动/死亡导致的偏差由巡检自动解锁兜底。</summary>
    static void LockEnemy()
    {
        var t = EnvironmentScanner.LastSpokenEnemy;
        if (t == null)
        {
            Speak("请先短按选择目标");
            return;
        }
        var actor = t.Actor;
        if (actor != null && actor.IsDestroyed)
        {
            Speak("目标已消失");
            return;
        }
        _enemyLock = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X, Y = t.Position.Y, Z = t.Position.Z,
            Actor = actor,
        };
        A11yLog.Debug($"[NavMenu] 锁定怪物: {_enemyLock.Name}");
        Speak("已锁定");
        // 2026-08-17 用户要求：怪物锁改为锁定即导航（原仅追踪播报）。
        // 锁定即启动 AI 完整跟随（弯道/进度/偏离/到达，起步播全长），owner=怪物锁（只有下键长按能停）
        StealNavigation(_enemyLock);   // 导航归别人 → 撕旧票（锁与导航一一对应）
        RouteFollower.StartFollowTo(t.Name, t.Position.X, t.Position.Y, t.Position.Z, _enemyLock);
    }

    /// <summary>锁定刚播报的交互物（长按 LT）。</summary>
    static void LockInteract()
    {
        var t = EnvironmentScanner.LastSpokenInteract;
        if (t == null)
        {
            Speak("请先短按选择目标");
            return;
        }
        var actor = t.Actor;
        if (actor != null && actor.IsDestroyed)
        {
            Speak("目标已消失");
            return;
        }
        _interactLock = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X, Y = t.Position.Y, Z = t.Position.Z,
            Actor = actor,
        };
        // 记录锁定时的交互计数：打开/拾取后计数变化 → 自动解锁
        try
        {
            var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (idata != null) _interactLock.InteractCounterAtLock = idata.InteractCounter;
        }
        catch { }
        A11yLog.Debug($"[NavMenu] 锁定交互物: {_interactLock.Name} (InteractCounter={_interactLock.InteractCounterAtLock})");
        Speak("已锁定");
        // 锁定即启动 AI 完整跟随（弯道/进度/偏离/到达，起步播全长），owner=交互锁（只有 LT 长按能停）
        StealNavigation(_interactLock);   // 导航归别人 → 撕旧票（锁与导航一一对应）
        RouteFollower.StartFollowTo(t.Name, t.Position.X, t.Position.Y, t.Position.Z, _interactLock);
    }

    // ── 断头找缝（2026-08-17 入口雷达）────────────────────────

    /// <summary>RouteFollower.RouteTruncated 回调（跟随线程）：切回游戏线程执行扫描与锁定。</summary>
    static bool OnRouteTruncated(FVector playerPos, FVector goalPos)
    {
        bool handled = false;
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                handled = TryLockPassage(playerPos, goalPos);
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[NavMenu] 断头找缝异常: {ex.Message}");
            }
        });
        return handled;
    }

    /// <summary>断头处找入口：缝/门/洞需在"玩家→目标"路径上（比玩家更接近目标）且距玩家 >5m。
    /// 评分 = 距玩家 + 距目标×0.5，取最优；目标 25m 内（近在眼前）不找缝。返回是否已锁定接管。</summary>
    static bool TryLockPassage(FVector playerPos, FVector goalPos)
    {
        if (TutorialBlocked()) return false;
        if (CurrentMode == Mode.Selecting) return false;   // 菜单中不抢导航
        double playerToGoal = Math.Sqrt(
            (goalPos.X - playerPos.X) * (goalPos.X - playerPos.X) +
            (goalPos.Y - playerPos.Y) * (goalPos.Y - playerPos.Y)) / 100.0;
        if (playerToGoal <= 25.0) return false;   // 目标就在眼前：正常走，不找缝

        var passages = EnvironmentScanner.ScanPassages(400.0);
        if (passages.Count == 0) return false;

        ScanTarget? best = null;
        double bestScore = double.MaxValue;
        foreach (var p in passages)
        {
            if (p.Distance < 5.0) continue;   // 已在脚下：不是要找的
            double toGoal = Math.Sqrt(
                (goalPos.X - p.Position.X) * (goalPos.X - p.Position.X) +
                (goalPos.Y - p.Position.Y) * (goalPos.Y - p.Position.Y)) / 100.0;
            if (toGoal >= playerToGoal) continue;   // 缝不比玩家更接近目标 = 不在路上
            double score = p.Distance + toGoal * 0.5;   // 近 + 朝目标优先
            if (score < bestScore) { bestScore = score; best = p; }
        }
        if (best == null) return false;

        LockPassage(best);
        return true;
    }

    /// <summary>锁定入口并切换导航（断头找缝用）：走交互锁槽（LT 长按解锁，同 LockInteract）。</summary>
    static void LockPassage(ScanTarget t)
    {
        if (t.Actor != null && t.Actor.IsDestroyed) return;
        _interactLock = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X, Y = t.Position.Y, Z = t.Position.Z,
            Actor = t.Actor,
        };
        // 记录锁定时的交互计数：钻入后计数变化 → 自动解锁
        try
        {
            var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(t.Actor);
            if (idata != null) _interactLock.InteractCounterAtLock = idata.InteractCounter;
        }
        catch { }
        var dir = EnvironmentScanner.AzimuthToWord(t.Azimuth);
        Speak($"路线已断，发现入口：{t.Name}，{dir}{t.Distance:F0}米，已切换导航");
        A11yLog.Info($"[NavMenu] 断头找缝锁定: {t.Name} ({t.Distance:F0}m {dir})");
        StealNavigation(_interactLock);   // 导航归别人 → 撕旧票（锁与导航一一对应）
        RouteFollower.StartFollowTo(t.Name, t.Position.X, t.Position.Y, t.Position.Z, _interactLock);
    }

    /// <summary>锁定目标主动巡检（XInputPoller 周期性调用，游戏线程）：四个锁定槽各自检查死亡/被交互 → 自动解锁。</summary>
    public static void PollLockedTarget()
    {
        try
        {
            PollSlot(_landmarkLock, kind: "坐标");
            PollSlot(_enemyLock, kind: "怪物");
            PollSlot(_interactLock, kind: "交互物");
            PollSlot(_storyLock, kind: "剧情");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 锁定巡检异常: {ex.Message}");
        }
    }

    static void PollSlot(NavPoint? t, string kind)
    {
        if (t == null || t.Actor == null) return;   // 静态坐标目标：无自动解锁
        try
        {
            var actor = t.Actor;
            if (actor.IsDestroyed)
            {
                AutoUnlock(t, $"{t.Name}已消失");
                return;
            }
            // 2026-08-10：不再用血条"死"做自动解锁——该信号不可靠（玩家死亡重置/战前状态都会标"死"，
            // 实测广智战前即标死，会导致锁定被 500ms 自动解除）。玩家自己掌握进度。
            // 仅交互物槽保留"被交互/被捡走"判定（LT 锁定，拾取类物品用）。
            if (kind == "交互物")
            {
                // "被交互/被捡走"判定只对 LT 交互物槽生效（2026-08-09 修复：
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
                    AutoUnlock(t, "该物品已交互，解锁");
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
        Speak(msg);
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

    /// <summary>锁定中短按 LT：导航由交互锁发起 → 路线偏移引导；否则（锁在但导航被别人切走/无导航）→ 播报锁定目标方位。</summary>
    public static void SpeakInteractLocked()
    {
        if (_interactLock != null && RouteFollower.CurrentOwner == _interactLock)
            RouteFollower.SpeakHeadingGuide();
        else
            SpeakTarget(_interactLock);
    }

    /// <summary>锁定中短按下键（2026-08-17 怪物锁改导航后，与交互锁同款）：
    /// 导航由怪物锁发起 → 路线方向引导；否则（锁在但导航被切走/无导航）→ 播报锁定目标方位血量。</summary>
    public static void SpeakEnemyLocked()
    {
        if (_enemyLock != null && RouteFollower.CurrentOwner == _enemyLock)
            RouteFollower.SpeakHeadingGuide();
        else
            SpeakTarget(_enemyLock);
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

        // 近距播 HRTF 方位"叮"（靠近目标时听声辩位；远处只播报文字）
        if (SpatialBeep.IsReady && dist < 100)
        {
            PlayNearBeep(new FVector((float)tx, (float)ty, (float)tz), az, dist);
        }

        // 停顿后播报文字（游戏线程）
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(300);
                FThreading.RunOnGameThread(() => Speak(text));
            }
            catch { }
        });
    }

    /// <summary>近距 HRTF 方位"叮"：900ms 内跟随目标方位刷新（<100m 听声辩位用）。</summary>
    static void PlayNearBeep(FVector targetPos, double az, double dist)
    {
        SpatialBeep.Play(az, dist);
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 900)
                {
                    double a = 0;
                    // UE 接口只能在游戏线程调用（2026-08-09 修复：后台线程碰 UE API 有崩溃风险）
                    FThreading.RunOnGameThread(() => a = EnvironmentScanner.RecalcAzimuth(targetPos));
                    SpatialBeep.UpdateAzimuth(a, dist);
                    System.Threading.Thread.Sleep(50);
                }
            }
            catch { }
        });
    }

    static double CalcAzimuth(FVector playerPos, float tx, float ty)
    {
        double dx = tx - playerPos.X;
        double dy = ty - playerPos.Y;
        double az = System.Math.Atan2(dy, dx) * 180.0 / System.Math.PI;
        double yaw = GetPlayerYaw();
        double rel = az - yaw;
        rel = ((rel % 360) + 360) % 360;
        return rel;
    }

    static double GetPlayerYaw()
    {
        try
        {
            var world = WkUtils.GetWorld();
            var controller = UGSE_EngineFuncLib.GetFirstLocalPlayerController(world);
            if (controller == null) return 0;
            return controller.GetControlRotation().Yaw;
        }
        catch { return 0; }
    }

    static void Speak(string text)
    {
        try
        {
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[NavMenu] 播报异常: {ex.Message}");
        }
    }
}
