using WkAccess.A11y;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 设置菜单（M1 能听版）：Ctrl+Z 呼出/关闭；菜单门内 ↑↓ 选、←→ 调数值或选「导航／传送」、
/// 回车开关/进入/执行、退格返回。四层：
///   第 0 层 分组（战斗辅助 / 导航辅助 / 剧情站点）→ 第 1 层 条目（或线路）
///   → 第 2 层 站点列表 → 第 3 层 该站的「导航／传送」二选一。
/// 开门静音其他播报（<see cref="A11yTolk.Suppressed"/>），关门恢复；与复查记录互斥（谁开门谁拥有 ↑↓）；
/// 开门期间长按上键那套剧情菜单不开门（NavMenu.OnUpLongPress 里挡掉），免两个菜单抢按键。
///
/// 剧情站点这棵子树与长按上键那套**共用 NavMenu 的同一段代码和同一个剧情锁槽**（计划 §2.3①），
/// 搬进面板的只是操作方式：站 → 回车 →「导航／传送」→ 回车直接执行（传送不再二次确认，§2.3②）。
/// 所以"面板锁的站，长按上键那套看得到"，不会出现状态分叉。
///
/// 2026-09-22 用户实机 bug 修复：本文件原来把"拼文本"和"发声"分成了两个函数，但导航各处
/// 只调了拼文本的那个（`SpeakCurrent();` 返回值直接丢掉）→ 菜单能开、条目能选、值能改，
/// **就是一个字都不念**。现在统一成：CurrentText() 只拼、AnnounceCurrent() 拼+念，
/// 所有导航路径一律走 AnnounceCurrent()。教训：读屏软件里"改了状态但没播报" = 功能不存在。
/// </summary>
public static class SettingsMenu
{
    const int KEY_GUARD_MS = 150;   // 按键防抖（同 ReviewMode.NavGate，防按住连响）
    const int LEVEL_ACTION = 3;     // 第 3 层：站点的「导航／传送」

    static bool _open;
    static int _level;      // 0=分组，1=条目，2=站点列表，3=站点的导航/传送
    static int _groupIdx;
    static int _itemIdx;

    // 条目缓存：只有「剧情站点」组是动态的（条目 = 当前章节的线路），进组时算一次，
    // 别每次按键都重建一遍 SettingDef。静态组直接用注册表里的 Items。
    static SettingGroup? _itemsGroup;
    static List<SettingDef>? _items;

    // 站点子树（第 2/3 层）
    static List<StoryData.StoryStation>? _stations;
    static int _stationIdx;
    static int _actionIdx;   // 0=导航，1=传送

    // 防抖时刻：**每个键各自一个**。原来六个键共用一个 _lastKeyAt，
    // 结果"按完↑马上按回车"会被当成同一次抖动吞掉（也是 2026-09-22 一起修的）。
    static int _lastUpAt, _lastDownAt, _lastLeftAt, _lastRightAt, _lastEnterAt, _lastBackAt;

    public static bool IsOpen => _open;

    public static void Toggle()
    {
        if (_open) Close();
        else Open();
    }

    public static void Open()
    {
        if (_open) return;
        // 复查记录开着就不开菜单（2026-09-23 用户明确要求**不要动复查**：原来这里调
        // ReviewMode.Close() 替用户关复查，属于越权改别人的状态。现在改成"你先把复查关了"。
        if (ReviewMode.IsOpen)
        {
            Speak("复查记录开着，先按 Ctrl+L 关掉它再开设置菜单");
            return;
        }
        _open = true;
        _level = 0;
        _groupIdx = 0;
        _itemIdx = 0;
        _items = null;
        _itemsGroup = null;
        _stations = null;
        _stationIdx = 0;
        _actionIdx = 0;
        A11yTolk.Suppressed = true;                  // 静音其他播报
        // 2026-09-23 留痕：以前开/关菜单不写日志，事后没法判断"某句没声"是不是被静音闸挡的
        A11yLog.Info("[SettingsMenu] 打开（静音闸 ON：除菜单自身外的播报全部静音；A11yTolk 会逐条留痕）");
        Speak("设置菜单，" + CurrentText());
    }

    public static void Close()
    {
        if (!_open) return;
        _open = false;
        Speak("设置菜单关闭");
        A11yTolk.Suppressed = false;
        A11yLog.Info("[SettingsMenu] 关闭（静音闸 OFF）");
    }

    /// <summary>卸载/热重载：静默复位（不播报、解除静音闸）。</summary>
    public static void Stop()
    {
        _open = false;
        A11yTolk.Suppressed = false;
        A11yLog.Info("[SettingsMenu] Stop（热重载/卸载）：静音闸复位 OFF");
    }

    /// <summary>静默关门，把话筒让给接下来的动作（剧情导航/传送、复查播报记录）。
    /// 不念"设置菜单关闭"——那句话会掐掉接手功能的播报。**必须解除静音闸**，
    /// 否则接手的功能一开口就被自己人闸掉（菜单开门期间其他播报全静音）。</summary>
    public static void HandOff()
    {
        _open = false;
        A11yTolk.Suppressed = false;
        A11yLog.Info("[SettingsMenu] 静默让位（静音闸 OFF）");
    }

    // ── 第 2 层入口（注册表里线路条目的动作回调）─────────────────

    /// <summary>进入某条线路的站点列表（面板里的「主线／支线X」回车）。</summary>
    public static void EnterStations(StoryData.StoryLine line)
    {
        if (!_open) return;
        if (line.Route.Count == 0)
        {
            A11yLog.Warning($"[SettingsMenu] 线路无站点: {line.Name}");
            Speak("该线路没有站点");
            return;
        }
        _stations = line.Route;
        _stationIdx = 0;
        _level = 2;
        A11yLog.Info($"[SettingsMenu] 进入线路: {line.Name} 共{line.Route.Count}站");
        AnnounceCurrent();
    }

    public static void OnUp()
    {
        if (!_open || !KeyGate(ref _lastUpAt)) return;
        switch (_level)
        {
            case 0:
                _groupIdx = (_groupIdx - 1 + SettingsRegistry.Groups.Count) % SettingsRegistry.Groups.Count;
                break;
            case 1:
                var n = CurrentItems.Count;
                if (n > 0) _itemIdx = (_itemIdx - 1 + n) % n;
                break;
            case 2:
                if (_stations != null && _stations.Count > 0)
                    _stationIdx = (_stationIdx - 1 + _stations.Count) % _stations.Count;
                break;
            default:
                _actionIdx = 0;   // 二选一：↑/← 选「导航」
                break;
        }
        AnnounceCurrent();
    }

    public static void OnDown()
    {
        if (!_open || !KeyGate(ref _lastDownAt)) return;
        switch (_level)
        {
            case 0:
                _groupIdx = (_groupIdx + 1) % SettingsRegistry.Groups.Count;
                break;
            case 1:
                var n = CurrentItems.Count;
                if (n > 0) _itemIdx = (_itemIdx + 1) % n;
                break;
            case 2:
                if (_stations != null && _stations.Count > 0)
                    _stationIdx = (_stationIdx + 1) % _stations.Count;
                break;
            default:
                _actionIdx = 1;   // 二选一：↓/→ 选「传送」
                break;
        }
        AnnounceCurrent();
    }

    public static void OnLeft()
    {
        if (!_open || !KeyGate(ref _lastLeftAt)) return;
        if (_level == LEVEL_ACTION) { _actionIdx = 0; AnnounceCurrent(); return; }
        var d = CurrentItem;
        if (d == null || d.Kind != SettingKind.Int) { AnnounceCurrent(); return; }
        try { SettingsRegistry.SetInt(d, SettingsRegistry.ReadInt(d) - d.Step); }
        catch (Exception ex) { A11yLog.Error($"[SettingsMenu] 调值异常: {ex.Message}"); }
    }

    public static void OnRight()
    {
        if (!_open || !KeyGate(ref _lastRightAt)) return;
        if (_level == LEVEL_ACTION) { _actionIdx = 1; AnnounceCurrent(); return; }
        var d = CurrentItem;
        if (d == null || d.Kind != SettingKind.Int) { AnnounceCurrent(); return; }
        try { SettingsRegistry.SetInt(d, SettingsRegistry.ReadInt(d) + d.Step); }
        catch (Exception ex) { A11yLog.Error($"[SettingsMenu] 调值异常: {ex.Message}"); }
    }

    public static void OnEnter()
    {
        if (!_open || !KeyGate(ref _lastEnterAt)) return;
        switch (_level)
        {
            case 0:
            {
                // 「复查记录」这种"入口型"组：回车直接执行，不往下钻
                if (CurrentGroup.EnterAction != null)
                {
                    A11yLog.Info($"[SettingsMenu] 组动作: {CurrentGroup.Name}");
                    try { CurrentGroup.EnterAction(); }
                    catch (Exception ex) { A11yLog.Error($"[SettingsMenu] 组动作异常 {CurrentGroup.Name}: {ex.Message}"); }
                    return;
                }
                var items = CurrentItems;
                if (items.Count == 0)
                {
                    // 「剧情站点」组在游戏外/剧情表没加载时判不出章节（条目为空）
                    Speak(CurrentGroup.ItemsProvider != null ? "不知道现在在第几章，没法列剧情站点" : "这一组是空的");
                    return;
                }
                _level = 1;
                _itemIdx = 0;
                AnnounceCurrent();
                return;
            }
            case 1:
            {
                var d = CurrentItem;
                if (d == null) return;
                // 模块 setter 出错不许把菜单/静音闸卡死：兜住记日志（设置类模块都是纯字段赋值，正常不会抛）
                try
                {
                    switch (d.Kind)
                    {
                        case SettingKind.Bool: SettingsRegistry.ToggleBool(d); break;   // 自带播报"名称：开/关"
                        case SettingKind.Int: SettingsRegistry.SpeakValue(d); break;
                        case SettingKind.Action: d.RunAction?.Invoke(); break;
                    }
                }
                catch (Exception ex) { A11yLog.Error($"[SettingsMenu] 条目动作异常 {d.Key}: {ex.Message}"); }
                return;
            }
            case 2:
                if (_stations == null || _stations.Count == 0) return;
                _level = LEVEL_ACTION;
                _actionIdx = 0;   // 默认停在「导航」（误按回车也不会把人传走）
                AnnounceCurrent();
                return;
            default:
                RunStoryAction();
                return;
        }
    }

    public static void OnBack()
    {
        if (!_open || !KeyGate(ref _lastBackAt)) return;
        switch (_level)
        {
            case 0:
                Close();
                return;
            case 1:
                _level = 0;
                _items = null;        // 退出动态组就别留着旧条目
                _itemsGroup = null;
                AnnounceCurrent();
                return;
            case 2:
                _level = 1;
                _stations = null;
                AnnounceCurrent();
                return;
            default:
                _level = 2;
                AnnounceCurrent();
                return;
        }
    }

    /// <summary>执行当前站的「导航／传送」：先**静默**关门（不念"设置菜单关闭"，否则会掐掉执行结果），
    /// 再走 NavMenu 里那段与长按上键那套共用的代码。</summary>
    static void RunStoryAction()
    {
        var st = CurrentStation;
        if (st == null) return;
        bool teleport = _actionIdx == 1;
        A11yLog.Info($"[SettingsMenu] 剧情站点{(teleport ? "传送" : "导航")}: {st.Name}");
        HandOff();
        try
        {
            if (teleport) NavMenu.TryTeleportStation(st);
            else NavMenu.TryLockStation(st);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[SettingsMenu] 剧情站点执行异常: {ex.Message}");
            Speak("执行失败");
        }
    }

    // ── 当前选中项 ──────────────────────────────────────────────

    static SettingGroup CurrentGroup => SettingsRegistry.Groups[_groupIdx];

    /// <summary>当前组的条目列表（动态组现算并缓存）。</summary>
    static List<SettingDef> CurrentItems
    {
        get
        {
            var g = CurrentGroup;
            if (g.ItemsProvider == null) return g.Items;
            if (_items == null || !ReferenceEquals(_itemsGroup, g))
            {
                _itemsGroup = g;
                _items = g.ResolveItems();
            }
            return _items;
        }
    }

    static SettingDef? CurrentItem
    {
        get
        {
            if (_level != 1) return null;
            var items = CurrentItems;
            if (_itemIdx < 0 || _itemIdx >= items.Count) return null;
            return items[_itemIdx];
        }
    }

    static StoryData.StoryStation? CurrentStation =>
        _stations != null && _stationIdx >= 0 && _stationIdx < _stations.Count ? _stations[_stationIdx] : null;

    /// <summary>导航后播报当前选中项。**改选中一律调这个**（不是 CurrentText）。</summary>
    static void AnnounceCurrent()
    {
        var text = CurrentText();
        var what = _level == 0 ? "组" : _level == 1 ? "项" : _level == 2 ? "站" : "动作";
        A11yLog.Info($"[SettingsMenu] {what} → {text}");
        Speak(text);

        // 条目自带的"选中即执行"（2026-09-24：查询毛猴数量）。
        // **必须排在 Speak(text) 之后** —— 它负责的是"接在这句后面补一句"，
        // 顺序反了会变成先念数字再念条目名（听起来像两条不相干的消息）。
        // 注意这里只管"什么时候调"，发声方式由条目自己的 FocusAction 决定（那条路是排队念，不抢断）。
        if (_level == 1)
        {
            var d = CurrentItem;
            if (d?.FocusAction != null)
            {
                try { d.FocusAction(); }
                catch (Exception ex) { A11yLog.Error($"[SettingsMenu] 条目聚焦动作异常 {d.Key}: {ex.Message}"); }
            }
        }
    }

    /// <summary>只拼"当前选中项"的文本，不发声（开门时的"设置菜单，X/Y，组名"用）。</summary>
    static string CurrentText()
    {
        switch (_level)
        {
            case 0:
                var g = SettingsRegistry.Groups[_groupIdx];
                // 入口型组（复查记录）明确告诉用户"回车打开"，否则盲人不知道这一条要不要进去
                var hint = g.EnterAction != null ? "，回车打开" : "";
                return $"{_groupIdx + 1}/{SettingsRegistry.Groups.Count}，{g.Name}{hint}";
            case 1:
            {
                var d = CurrentItem;
                if (d == null) return "";
                var v = d.Kind == SettingKind.Action ? "" : "，" + SettingsRegistry.ValueText(d);
                return $"{_itemIdx + 1}/{CurrentItems.Count}，{d.Name}{v}";
            }
            case 2:
            {
                var st = CurrentStation;
                if (st == null || _stations == null) return "";
                // 与长按上键那套同一个拼法（NavMenu.StationText）：站名/类型/标记/方位/距离
                return NavMenu.StationText(st, _stationIdx, _stations.Count);
            }
            default:
                return $"{_actionIdx + 1}/2，{(_actionIdx == 0 ? "导航" : "传送")}";
        }
    }

    /// <summary>按键防抖（每个键各自计时）。用 0 当"还没按过"的哨兵时必须配 `!= 0`——
    /// Environment.TickCount 可为负（机器连续开机超 24.85 天），否则第一个键会被永久判成"太快"。</summary>
    static bool KeyGate(ref int lastAt)
    {
        int now = Environment.TickCount;
        if (lastAt != 0 && now - lastAt < KEY_GUARD_MS) return false;
        lastAt = now;
        return true;
    }

    static void Speak(string text) => A11yTolk.Speak(text, interrupt: true, bypassSuppress: true);
}
