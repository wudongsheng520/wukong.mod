using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 设置菜单（M1 能听版）：**F3** 呼出/关闭（2026-10-02 由 Ctrl+Z 改；同日 Mod 的其余键盘绑定已全部撤掉，
/// 键盘上只剩这一套：F3 + ↑↓←→ + 回车 + 退格）；菜单门内 ↑↓ 选、←→ 调数值或选「导航／传送」、
/// 回车开关/进入/执行、退格返回。四层：
///   第 0 层 分组（战斗辅助 / 导航辅助 / 剧情站点 / 复查记录 / 章节宝箱概览 / 打坐点概览）
///   → 第 1 层 条目（或线路/宝箱分类/打坐点）→ 第 2 层 明细列表（站点/箱子/打坐点）→ 第 3 层 该条的动作（导航／传送）。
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
///
/// 2026-09-25 通用化：第 2/3 层原来硬编码成"剧情站点列表"，加「章节宝箱概览」时会变成两套
/// 翻项/进入/返回的按键代码（= 早晚分叉）。现在统一由 <see cref="SettingDef.DetailProvider"/>
/// 提供 <see cref="MenuList"/>：剧情站点、宝箱列表、打坐点列表走同一段按键逻辑，行为天然一致。
///
/// 2026-10-04 晚间用户要求：**序号一律挪到最后一声**（"战斗辅助 1/8"，不再念"1/8，战斗辅助"），
/// 名字与序号之间用空格连读。理由 = 浏览效率：翻条目时头一声必须是名字，位置压尾当附注。
/// 覆盖第 0/1/3 层（组名、条目、动作）；**第 2 层明细不动**——那里的数字是条目自己的编号/计数
/// （"6、浮屠界-下层"、"已开 46/49"），由各列表的 Text() 定稿，不是"第几/共几"的位置提示。
///
/// 2026-10-04 深夜用户追加：**三个"概览"组连序号都不要**（稀罕材料／章节宝箱／打坐点）。
/// 那些条目自带的值就是"分子/分母"（稀罕材料"三冬虫，0/2"= 本章拿到 0 处/共 2 处；
/// 宝箱"已开 46/49，还差 3 个"；打坐点只有一条、位置恒为"1/1"），后面再跟一个"1/4"
/// 就是两个分数连读，听不出谁是谁（用户原话：「三冬虫，0/2 1/4 这个听着太奇怪了」）。
/// 现在由 <see cref="SettingGroup.HideItemIndex"/> 按组声明，那种组翻条目只念「名字 + 值」。
///
/// 2026-10-04 同夜用户追加：**F3 只在战斗页面能呼出**（"和 F2 的主线菜单一样"）——
/// 刚进游戏的主菜单、背包、各种非战斗主页面一律不响应，判据集中在 <see cref="CanOpenHere"/>；
/// 门已经开着时 F3 仍然是退出键。<b>副作用</b>：首页那条「复查记录」入口也一起变成"只在战斗主界面能进"
/// （复查门本身没动，正开着时 F3 照样关得掉）。
/// </summary>
public static class SettingsMenu
{
    const int KEY_GUARD_MS = 150;   // 按键防抖（同 ReviewMode.NavGate，防按住连响）
    const int LEVEL_ACTION = 3;     // 第 3 层：明细项的动作（站点的「导航／传送」、箱子的「导航」）

    static bool _open;
    static int _level;      // 0=分组，1=条目，2=明细列表，3=明细项的动作
    static int _groupIdx;
    static int _itemIdx;

    // 条目缓存：只有动态组（「剧情站点」「章节宝箱概览」「打坐点概览」）是动态的（条目随当前章节变），
    // 进组时算一次，别每次按键都重建一遍 SettingDef。静态组直接用注册表里的 Items。
    static SettingGroup? _itemsGroup;
    static List<SettingDef>? _items;

    // 明细子树（第 2/3 层）：当前列表 + 选中项 + 选中动作
    static MenuList? _list;
    static int _listIdx;
    static int _actionIdx;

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
            Speak("复查记录开着，先按 F3 关掉复查再开设置菜单");
            return;
        }
        // 2026-10-04 深夜用户要求：**F3 只在战斗页面能呼出**（与 F2 剧情菜单同口径），判据见 CanOpenHere。
        // 静默不开口（只留日志）——与 F2 那条、以及 KeyboardHotkeys.WorldKeyOk 那一路完全一致：
        // 键位被闸挡下时不出声，免得"按一下 F3 念一句解释"变成新的噪声源。
        if (!CanOpenHere(out string why))
        {
            A11yLog.Info($"[SettingsMenu] 忽略 F3：{why}（设置菜单只在战斗主界面能开）");
            return;
        }
        _open = true;
        _level = 0;
        _groupIdx = 0;
        _itemIdx = 0;
        _items = null;
        _itemsGroup = null;
        _list = null;
        _listIdx = 0;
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

    /// <summary>此刻能不能开设置菜单（2026-10-04 深夜用户要求：「F3 的设置页面和 F2 的主线菜单一样，
    /// 只有在战斗页面中才能呼出，其他页面——刚进游戏的那个主菜单、背包、各种非战斗主页面——都不能唤出」）。
    ///
    /// <para>四条判据，每条对应一类要挡的页面（<see cref="CameraTurnKeys"/> 那份"能不能转镜头"的闸同族，
    /// 理由也照抄那里的取舍）：
    /// <list type="number">
    /// <item>非游戏内（<see cref="GameState.IsInGame"/>，Unknown/Startup/LogIn/MainMenu/Loading 全算）
    /// —— 挡"刚进游戏的那个主菜单"与加载画面；</item>
    /// <item>战斗主界面（<see cref="GameState.IsBattleMainShowing"/>，即 <see cref="EnPageID.BattleMainCon"/>）
    /// 不在台上 —— 这就是"只在战斗页面"那句的字面落点；</item>
    /// <item>输入型页面开着（<see cref="EnvironmentScanSpeaker.IsInputPageBlocked"/>）
    /// —— 挡背包/土地庙/修行/商店/影神图/铸造那一整串（mod 用了两个月的那份清单）；</item>
    /// <item>游戏自己认的"界面在吃输入"（<c>InputModeTracker.InputMode ≠ GameOnly</c>，见 <see cref="UiInputMode"/>）
    /// —— 挡第 3 条清单里没收录的界面（炼丹页/大地图/拍照模式/确认框/QTE 那类）。</item>
    /// </list></para>
    ///
    /// <para><b>门已经开着时不受这里管</b>：F3 在门内是退出键（<see cref="Toggle"/> 直接走 <see cref="Close"/>），
    /// 闸只拦在 <see cref="Open"/> 里。否则会出现"菜单开在战斗界面 → 顺手进背包 → 菜单跟着进来又关不掉"
    /// （同 F2 那条"门开着时仍然允许 F2，它是退出键"）。</para>
    ///
    /// <para><b>为什么不像 <see cref="CameraTurnKeys"/> 那样再列一张"额外页面"黑名单</b>：代价不对称。
    /// 那边多挡一页最多是"方向键少转两下"；这里多挡一页的后果是**整个设置菜单打不开**——所有战斗开关、
    /// 复查记录、剧情站点导航都在这个门里，门没了 = 这些功能全不存在（<see cref="CameraTurnKeys"/> 里
    /// 被"动画遮挡(49)""剧情(3)"两个常驻页焊死闸的实录就是这个代价）。所以第 4 条只用游戏自己的输入态，
    /// 不猜具体页面 ID；而且<b>读不到输入态时不拿它当判据</b>（同 <c>KeyFocusReclaim.IsUiInputMode</c>）。</para></summary>
    static bool CanOpenHere(out string why)
    {
        why = "";
        if (!GameState.IsInGame) { why = "非游戏内（主菜单/登录/加载）"; return false; }
        if (!GameState.IsBattleMainShowing) { why = "战斗主界面不在台上"; return false; }
        if (EnvironmentScanSpeaker.IsInputPageBlocked()) { why = "输入型页面开着（背包/土地庙/修行/商店那类）"; return false; }
        if (UiInputMode()) { why = "游戏说此刻是界面输入态（InputMode≠GameOnly）"; return false; }
        return true;
    }

    /// <summary>此刻游戏是不是"界面在吃输入"（<c>UIOnly</c> / <c>UIAndGame</c>）。
    /// 与 <c>KeyFocusReclaim.IsUiInputMode</c>、<see cref="CameraTurnKeys"/> 里那句同源
    /// （游戏自己的写法：<c>GSUIPage.cs:199</c> 的 <c>InputMgr.InputModeTracker.InputMode != EGSInputMode.GameOnly</c>）。
    /// <b>取不到（还没初始化/没有世界上下文）一律返回 false</b> = "不拿它当判据"，让别的判据去决定。</summary>
    static bool UiInputMode()
    {
        try
        {
            var ctx = GSG.Context;
            if (ctx == null) return false;
            var mode = BGW_EnhancedInputMgrV2.Get(ctx)?.InputModeTracker?.InputMode;
            return mode == EGSInputMode.UIOnly || mode == EGSInputMode.UIAndGame;
        }
        catch { return false; }
    }

    // ── 第 2 层入口 ─────────────────────────────────────────────

    /// <summary>进入某条线路的站点列表（面板里的「主线／支线X」回车）：包成通用明细列表，
    /// 每站两个动作「导航／传送」（与长按上键那套共用 NavMenu 里的同一段代码）。</summary>
    public static void EnterStations(StoryData.StoryLine line)
    {
        if (!_open) return;
        if (line.Route.Count == 0)
        {
            A11yLog.Warning($"[SettingsMenu] 线路无站点: {line.Name}");
            Speak("该线路没有站点");
            return;
        }
        var list = new MenuList { Title = line.Name };
        for (int i = 0; i < line.Route.Count; i++)
        {
            var st = line.Route[i];
            int idx = i;
            int total = line.Route.Count;
            list.Items.Add(new MenuListItem
            {
                // 与长按上键那套同一个拼法（NavMenu.StationText）：念「序号、站名，距离」（2026-10-03 定稿）。
                // 仍用 Func：距离要现算（解析站点坐标），进列表时不能冻结（所以非 Func 不可）。
                Text = () => NavMenu.StationText(st, idx, total),
                Actions =
                {
                    new MenuAction { Name = "导航", Run = () => RunStationAction(st, teleport: false) },
                    new MenuAction { Name = "传送", Run = () => RunStationAction(st, teleport: true) },
                },
            });
        }
        EnterList(list);
    }

    /// <summary>通用：进入一个明细列表（第 2 层）。空列表不进，只播报它的 <see cref="MenuList.Header"/>
    /// ——那里写着"为什么没有"（如"这一回没有特殊宝箱"）。</summary>
    public static void EnterList(MenuList list)
    {
        if (!_open) return;
        if (list.Items.Count == 0)
        {
            A11yLog.Info($"[SettingsMenu] 列表为空: {list.Title} {list.Header}");
            Speak(string.IsNullOrEmpty(list.Header) ? $"{list.Title}是空的" : list.Header);
            return;
        }
        _list = list;
        _listIdx = 0;
        _level = 2;
        A11yLog.Info($"[SettingsMenu] 进入列表: {list.Title} 共{list.Items.Count}项"
                     + (string.IsNullOrEmpty(list.Header) ? "" : $" ({list.Header})"));
        // 合成一句念：列表名 + 摘要 + 第一项。分两次打断式播报会掐掉前一句（读屏软件里的老坑）。
        var first = CurrentText();
        var msg = string.IsNullOrEmpty(list.Header) ? list.Title : $"{list.Title}，{list.Header}";
        if (!string.IsNullOrEmpty(first)) msg += "，" + first;
        Speak(msg);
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
                if (_list != null && _list.Items.Count > 0)
                    _listIdx = (_listIdx - 1 + _list.Items.Count) % _list.Items.Count;
                break;
            default:
                _actionIdx = 0;   // 多选一：↑/← 选第一个动作（如「导航」）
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
                if (_list != null && _list.Items.Count > 0)
                    _listIdx = (_listIdx + 1) % _list.Items.Count;
                break;
            default:
                _actionIdx = LastActionIndex;   // 多选一：↓/→ 选最后一个动作（如「传送」）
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
        if (_level == LEVEL_ACTION) { _actionIdx = LastActionIndex; AnnounceCurrent(); return; }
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
                    // 动态组在游戏外/剧情表没加载时判不出章节（条目为空）
                    Speak(CurrentGroup.ItemsProvider != null
                          ? (string.IsNullOrEmpty(CurrentGroup.EmptyHint) ? "这一组现在是空的" : CurrentGroup.EmptyHint)
                          : "这一组是空的");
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
                // 「明细列表型」条目（剧情线路 / 宝箱分类）：回车往下钻一层，不执行动作
                if (d.DetailProvider != null)
                {
                    MenuList? detail = null;
                    try { detail = d.DetailProvider(); }
                    catch (Exception ex) { A11yLog.Error($"[SettingsMenu] 明细列表构建异常 {d.Key}: {ex.Message}"); }
                    if (detail == null)
                    {
                        Speak("这一项现在打不开");
                        return;
                    }
                    EnterList(detail);
                    return;
                }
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
                if (_list == null || _list.Items.Count == 0) return;
                _level = LEVEL_ACTION;
                _actionIdx = 0;   // 默认停在第一个动作（「导航」）：误按回车也不会把人传走
                AnnounceCurrent();
                return;
            default:
                RunCurrentAction();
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
                _list = null;
                AnnounceCurrent();
                return;
            default:
                _level = 2;
                AnnounceCurrent();
                return;
        }
    }

    /// <summary>执行当前明细项的选中动作（第 3 层）。先**静默**关门（不念"设置菜单关闭"，
    /// 否则会掐掉执行结果），再交给动作自己（动作负责发声与执行）。</summary>
    static void RunCurrentAction()
    {
        var item = CurrentListItem;
        if (item == null || item.Actions.Count == 0) return;
        var act = item.Actions[Math.Min(_actionIdx, item.Actions.Count - 1)];
        A11yLog.Info($"[SettingsMenu] 执行动作: {act.Name}");
        HandOff();
        try { act.Run(); }
        catch (Exception ex)
        {
            A11yLog.Error($"[SettingsMenu] 动作执行异常 {act.Name}: {ex.Message}");
            Speak("执行失败");
        }
    }

    /// <summary>剧情站点的「导航／传送」（明细列表的动作体，与长按上键那套共用 NavMenu 里的代码）。
    /// 菜单已在 RunCurrentAction 里静默关掉，这里只管执行。</summary>
    static void RunStationAction(StoryData.StoryStation st, bool teleport)
    {
        A11yLog.Info($"[SettingsMenu] 剧情站点{(teleport ? "传送" : "导航")}: {st.Name}");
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

    /// <summary>当前明细列表里选中的那一项（第 2/3 层）。</summary>
    static MenuListItem? CurrentListItem =>
        _list != null && _listIdx >= 0 && _listIdx < _list.Items.Count ? _list.Items[_listIdx] : null;

    /// <summary>当前明细项最后一个动作的下标（只有 1 个动作时 = 0，↑↓ 都落它，不会出现"选了不存在的传送"）。</summary>
    static int LastActionIndex
    {
        get
        {
            var item = CurrentListItem;
            return item == null || item.Actions.Count == 0 ? 0 : item.Actions.Count - 1;
        }
    }

    /// <summary>导航后播报当前选中项。**改选中一律调这个**（不是 CurrentText）。</summary>
    static void AnnounceCurrent()
    {
        var text = CurrentText();
        var what = _level == 0 ? "组" : _level == 1 ? "项" : _level == 2 ? "明细" : "动作";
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

    /// <summary>只拼"当前选中项"的文本，不发声（开门时的"设置菜单，组名 序号"用）。
    /// <para><b>2026-10-04 晚间用户要求：序号一律挪到最后一声念（"战斗辅助 1/8"，不是"1/8，战斗辅助"）。</b>
    /// 理由 = 浏览效率：翻条目时先听见的必须是名字，位置信息压尾（听着像"还有几个"的附注，
    /// 不占头一声）。名字与序号之间**用空格**，不加逗号——用户指定"连读"。
    /// 第 2 层（明细列表）不动：那里的数字是条目自己的编号/计数（"6、浮屠界-下层"），
    /// 不是"第几/共几"的位置提示，由各列表的 Text() 自己定稿。
    /// <b>组可以整个关掉序号</b>：<see cref="SettingGroup.HideItemIndex"/> 为真时第 1 层只念「名字 + 值」
    /// （三个"概览"组 = 值本身就是"0/2"这种分数，见类注释 2026-10-04 深夜那条）。</para></summary>
    static string CurrentText()
    {
        switch (_level)
        {
            case 0:
                var g = SettingsRegistry.Groups[_groupIdx];
                // 入口型组（复查记录）明确告诉用户"回车打开"，否则盲人不知道这一条要不要进去。
                // 提示句压在序号后面：序号仍是"最后一声"之前的那个数字，提示句只是补一句怎么用。
                var hint = g.EnterAction != null ? "，回车打开" : "";
                return $"{g.Name} {_groupIdx + 1}/{SettingsRegistry.Groups.Count}{hint}";
            case 1:
            {
                var d = CurrentItem;
                if (d == null) return "";
                // 明细列表型条目（剧情线路 / 宝箱分类）念它的实时值（如"已开 46/49"），
                // 没有值来源的动作条目照旧不念值（念了会出现"回车"这种多余的半句）。
                string v = "";
                if (d.ValueProvider != null) v = "，" + d.ValueProvider();
                else if (d.Kind != SettingKind.Action) v = "，" + SettingsRegistry.ValueText(d);
                // 位置序号（"1/4"）默认补在最后一声。但**条目自带的值本身就是"分子/分母"形状**时
                // （「本章稀罕材料概览」的「三冬虫，0/2」），再补一个"1/4"就是两个分数连读——
                // 2026-10-04 用户投诉「三冬虫，0/2 1/4 这个听着太奇怪了，这组就不要序号了」。
                // 关掉的组由 SettingGroup.HideItemIndex 声明，翻条目只念「名字 + 值」。
                var pos = CurrentGroup.HideItemIndex ? "" : $" {_itemIdx + 1}/{CurrentItems.Count}";
                return $"{d.Name}{v}{pos}";
            }
            case 2:
            {
                var item = CurrentListItem;
                if (item == null || _list == null) return "";
                // 列表名/摘要只在进列表那一下念（EnterList 里），翻项时只念条目本身，别每项都把摘要重复一遍
                string t = "";
                try { t = item.Text(); } catch (Exception ex) { A11yLog.Warning($"[SettingsMenu] 条目文本异常: {ex.Message}"); }
                return t;
            }
            default:
            {
                var item = CurrentListItem;
                if (item == null || item.Actions.Count == 0) return "";
                int k = Math.Min(_actionIdx, item.Actions.Count - 1);
                // 只有一个动作时不念"1/1"（没得选就别让人以为要左右翻）
                return item.Actions.Count == 1
                    ? item.Actions[0].Name
                    : $"{item.Actions[k].Name} {k + 1}/{item.Actions.Count}";
            }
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
