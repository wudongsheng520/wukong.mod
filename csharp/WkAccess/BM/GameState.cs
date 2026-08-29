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

    public static GameScene CurrentScene => _currentScene;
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
