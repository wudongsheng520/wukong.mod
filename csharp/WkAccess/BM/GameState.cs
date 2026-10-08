using WkAccess.A11y;

namespace WkAccess.BM;

/// <summary>
/// 游戏场景状态容器：持有当前场景、地图、UI 页面等只读状态，
/// 通过事件和查询 API 对外暴露。写操作通过 internal 方法由 SceneMonitor 驱动。
/// </summary>
public static class GameState
{
    public enum GameScene
    {
        Unknown,
        Startup,
        LogIn,
        MainMenu,
        Loading,
        InGame,
    }

    static GameScene _currentScene = GameScene.Unknown;
    static string _currentMapName = "";
    static int _currentLevelId = -1;
    static int _currentChapter = -1;   // Evt_NextChapterTravelBegin 原始值（制式实机确认，StoryData 交叉验证用）
    static readonly HashSet<int> _visiblePages = new();
    // 页面清单锁（2026-08-11 高危修复）：XInputPoller 专用线程每 33ms 遍历 VisiblePages，
    // 游戏线程同时 Add/Remove——裸 HashSet 跨线程读写是数据竞争，偶发守卫失真/枚举异常。
    static readonly object _pagesLock = new();

    // ── 公开只读属性 ──

    // 2026-10-08 清理：CurrentScene 这个只读口随 F1 场景播报下线后无人读（判定一律走
    // IsInGame / SceneChanged 事件），已删；场景枚举本身照旧。
    public static string CurrentMapName => _currentMapName;
    public static int CurrentLevelId => _currentLevelId;
    public static int CurrentChapter => _currentChapter;
    public static bool IsInGame => _currentScene == GameScene.InGame;

    /// <summary>页面是否打开（跨线程安全：锁内查询）。</summary>
    public static bool IsPageOpen(int pageId)
    {
        lock (_pagesLock) return _visiblePages.Contains(pageId);
    }

    /// <summary>教学序章地图标识（打二郎神 MGD）。教学场景禁用附近扫描/状态查询，避免干扰教学引导。</summary>
    const string TutorialMapToken = "MGD";

    /// <summary>当前是否在教学序章地图（进入正式章节后自动恢复全部功能）。</summary>
    public static bool IsTutorialMap => _currentMapName.IndexOf(TutorialMapToken, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>战斗主界面（<see cref="EnPageID.BattleMainCon"/> 这页 HUD）此刻在不在台上。
    /// 优先用本类那本由事件 + 3 秒轮询维护的可见页面账；账里查不到再问游戏一次
    /// —— 热重载后 HUD 页可能没走过激活事件，只靠账本会把"人在战斗主界面"误判成"不在"。
    ///
    /// <para><b>为什么提到这里</b>：这句判据原先只是 <c>CameraTurnKeys.BattleMainShowing</c> 的私有方法
    /// （2026-10-04 下午，方向键转镜头的闸）。2026-10-04 深夜 F3 设置菜单也要"只在战斗主界面能开"
    /// （用户要求与 F2 剧情菜单同口径），两处必须逐字一致——分叉了就会出现"方向键能转但菜单打不开"
    /// 这种谁也说不清的组合，所以由本类出这一份公共答案。</para></summary>
    public static bool IsBattleMainShowing
    {
        get
        {
            if (IsPageOpen((int)EnPageID.BattleMainCon)) return true;
            try
            {
                var pageOp = GSG.GSPageOP;
                if (pageOp == null) return false;
                return pageOp.PageGraphRawIsUiPageShowIng((int)EnPageID.BattleMainCon);
            }
            catch { return false; }
        }
    }

    /// <summary>披挂（装备）页此刻在不在台上（<see cref="EnPageID.EquipMain"/>）。
    /// 与 <see cref="IsBattleMainShowing"/> 同一套双判：先看本类那本账，账里查不到再直接问游戏一次。
    ///
    /// <para><b>为什么提到这里</b>：玩家属性菜单（<c>PlayerAttrMenu</c>）"只在披挂页活着"这条，
    /// 原先只用 <c>BagTabAnnouncer.CurrentTabType</c>（分类账）一半判据，2026-10-05 实机踩到
    /// 切到根器页菜单不自动关（账里的披挂页已摘、但那本分类账没来得及更新）。两处口径统一到这一句。</para></summary>
    public static bool IsEquipPageShowing
    {
        get
        {
            if (IsPageOpen((int)EnPageID.EquipMain)) return true;
            try
            {
                var pageOp = GSG.GSPageOP;
                if (pageOp == null) return false;
                return pageOp.PageGraphRawIsUiPageShowIng((int)EnPageID.EquipMain);
            }
            catch { return false; }
        }
    }

    // ── internal 写方法（由 SceneMonitor 调用） ──

    internal static void SetScene(GameScene newScene)
    {
        if (_currentScene == newScene) return;
        var old = _currentScene;
        _currentScene = newScene;
        A11yLog.Warning($"[SceneMonitor] 🔔 === 场景切换: {old} -> {newScene} ===");
        A11yLog.Info($"[SceneMonitor]     Map={_currentMapName}, LevelId={_currentLevelId}");
    }

    internal static void SetMapName(string mapName) => _currentMapName = mapName;

    internal static void SetCurrentLevel(int levelId) => _currentLevelId = levelId;

    internal static void SetChapter(int chapterId) => _currentChapter = chapterId;

    internal static void SetPageActive(int pageId, bool active)
    {
        lock (_pagesLock)
        {
            if (active)
                _visiblePages.Add(pageId);
            else
                _visiblePages.Remove(pageId);
        }
    }

    /// <summary>轮询一致性清理用：移除页面但不触发任何事件。</summary>
    internal static void RemovePageSilent(int pageId)
    {
        lock (_pagesLock) _visiblePages.Remove(pageId);
    }

    internal static void Clear()
    {
        _currentScene = GameScene.Unknown;
        _currentMapName = "";
        _currentLevelId = -1;
        _currentChapter = -1;
        lock (_pagesLock) _visiblePages.Clear();
    }

    /// <summary>可见页面快照（跨线程安全：锁内拷贝数组，枚举遍历不锁——供守卫/轮询只读使用）。</summary>
    internal static int[] VisiblePages
    {
        get { lock (_pagesLock) return _visiblePages.ToArray(); }
    }
}
