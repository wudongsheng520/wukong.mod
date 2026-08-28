using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 背包一级页签播报（2026-08-29 方案 B + 同日延迟修复，双路触发）。
/// 快速路径：新页签格子聚焦即播报——诊断实测游戏提交 WorkingTab 比肩键按下晚约
/// 250-300ms（切换动画后才提交），而新页签格子聚焦几乎立即到达，聚焦触发恢复
/// 原机制的低延迟，轮询不再等 WorkingTab。
/// 兜底路径：轮询 DSRoleMain.WorkingTab（ERoleUIType）变化驱动——覆盖无默认聚焦的
/// 页签切换/子页退回主页/进背包基线；快速路径播报后置 600ms 静默窗口，WorkingTab
/// 追赶期间轮询只跟踪不重播。
/// 名字：从 DSRoleMain.TabData 读游戏本地化 FText，读不到兜底词条 ID（735/736/737/739/1639）。
/// 吞格子：播报后置单次标记（600ms 超时），NotifyFocusEnter 保留为"吞首格子"钩子。
/// 时序安全：切页签是聚焦先到 → WorkingTab 后提交，快速路径先播报、轮询静默追赶，
/// 不存在先轮询后聚焦的竞争（两种情况都有去重）。
/// </summary>
public static class BagTabAnnouncer
{
    /// <summary>进入背包分类页时触发，参数为分类名（游戏本地化名）</summary>
    public static event Action<string>? OnTabEnter;

    /// <summary>吞格子标记最长存活：超过则作废（新页签无默认聚焦时的防漏）。</summary>
    const int EatMaxAgeMs = 600;

    /// <summary>快速路径播报后的轮询静默窗口：覆盖 WorkingTab 追赶延迟（实测 ~250-300ms）+ 轮询周期余量。</summary>
    const int PollQuietMs = 600;

    static ERoleUIType _currentTab;          // 当前一级页签（供 PlayerAttrMenu 等判定"是否披挂"）
    static int _lastWorkingTab = -1;         // WorkingTab 基线（-1 = 未建立，下次必报）
    static bool _eatNextFocus;               // 吞首个格子标记
    static DateTime _eatSetAt;               // 标记置位时刻
    static ERoleUIType _eatTabType;          // 标记对应的分类（限定吞的范围）
    static int _pollQuietUntilTick;          // 轮询静默截止时刻（快速路径播报后置位，Environment.TickCount）

    /// <summary>当前一级页签类型（ERoleUIType；不在背包界面时为 None）。
    /// 替代原字符串 CurrentTab，供 PlayerAttrMenu / XInputPoller 判定"披挂"——
    /// 枚举比较语言无关，英文版不失效（2026-08-29 方案 B）。</summary>
    public static ERoleUIType CurrentTabType => _currentTab;

    /// <summary>轮询入口（游戏线程调用，XInputPoller 33ms 循环）。</summary>
    public static void Poll()
    {
        try
        {
            // 1) 离开全部背包页 → 复位基线（下次进入必报）+ 清当前分类 + 作废吞标记。
            //    注意：这步要求轮询在背包关闭时也执行——XInputPoller 侧不能加
            //    "仅页面打开才调用"的守卫，否则关背包后基线不复位，再开背包同分类不播报
            //    （老师方案点 6 的守卫与验证清单第 4 条的衔接，2026-08-29 实现时修正）。
            if (!IsAnyBagPageOpen())
            {
                if (_lastWorkingTab != -1 || _currentTab != ERoleUIType.None)
                {
                    _lastWorkingTab = -1;
                    _currentTab = ERoleUIType.None;
                    BagItemTracker.Clear();
                }
                _eatNextFocus = false;
                _pollQuietUntilTick = 0;   // 快速路径静默窗口跨会话作废
                return;
            }

            var ds = GSG.DStoreSvc?.GetDSRoleMain();
            if (ds == null) return;

            int tab = Convert.ToInt32(ds.WorkingTab.Value);   // 装箱枚举必须 Convert
            if (tab <= 0) return;                             // ERoleUIType.None

            // 2) 变化检测（基线 -1 保证每次进入必报一次）
            if (tab == _lastWorkingTab) return;
            _lastWorkingTab = tab;

            // 快速路径已播报的静默窗口（2026-08-29）：聚焦先于 WorkingTab 提交，切换后
            // WorkingTab 追赶期间轮询只跟踪不播报，防重复（窗口含追赶延迟 + 轮询周期余量）。
            if (Environment.TickCount < _pollQuietUntilTick) return;

            // 3) 只对顶层 5 页签播报；子页签（奇术/身法/根器/炼丹/商店…）静默，交给各自 Announcer
            if (!IsTopLevelTab((ERoleUIType)tab)) return;

            // 4) 同步页面注册/注销 + 游记/设置清描述跟踪
            if (_currentTab != (ERoleUIType)tab)
            {
                UnregisterPageForTab(_currentTab);
                _currentTab = (ERoleUIType)tab;
                RegisterPageForTab(_currentTab);
            }
            if (_currentTab == ERoleUIType.TravelNotes || _currentTab == ERoleUIType.Setting)
                BagItemTracker.Clear();

            // 5) 播报（名字来自游戏 FText）
            var name = ResolveTabName(tab);
            if (string.IsNullOrEmpty(name)) name = $"分类{tab}";
            A11yLog.Info($"[BagTabAnnouncer] 进入背包分类: {name} (tab={tab})");
            OnTabEnter?.Invoke(name);

            // 6) 置吞格子标记（首格子聚焦时由 NotifyFocusEnter 消费）
            _eatNextFocus = true;
            _eatSetAt = DateTime.Now;
            _eatTabType = (ERoleUIType)tab;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BagTabAnnouncer] 轮询异常: {ex.Message}");
        }
    }

    /// <summary>聚焦入口（UIFocusBuffer 调用）。返回 true = 吞掉本次格子朗读（仅吞首格子，不负责播报）。</summary>
    public static bool NotifyFocusEnter(string className)
    {
        try
        {
            // 非背包分类概念页面守卫（2026-08-29 保留）：
            // 拾遗/泡制页格子复用背包格子类名，但无背包分类概念，聚焦走各自提取链路——
            // 且泡制页在行囊之上打开时吞标记可能仍存活（600ms 窗口内），不守卫会被误吞首格
            // （历史 2026-08-13/14 同款问题，重构不丢这些钩子）。
            if (GameState.IsPageOpen((int)EnPageID.SoulSkillCollect)
                || GameState.IsPageOpen((int)EnPageID.SoakingMain))
                return false;
            // 炼精/炼丹页：格子聚焦走正常提取链路（精魄名/药方名），但打开瞬间的首个聚焦要吞掉——
            // 否则会打断页面名"精魂强化/炼丹"播报（历史 2026-08-16/18 修复）。
            if (GameState.IsPageOpen((int)EnPageID.SoulSkillStrength))
                return SoulSkillStrengthAnnouncer.EatFirstFocus();
            if (GameState.IsPageOpen((int)EnPageID.MedicineRecipe)
                || GameState.IsPageOpen((int)EnPageID.Alchemy))
                return AlchemyAnnouncer.EatFirstFocus();

            // 快速路径（2026-08-29 顶页签延迟修复）：诊断实测游戏提交 WorkingTab 比肩键
            // 按下晚约 250-300ms（切换动画后才提交），而新页签格子聚焦几乎立即到达——
            // 页签切换以聚焦类名为准即时播报，不等 WorkingTab；轮询降级为兜底
            // （无默认聚焦的页签切换/子页退回主页/进背包基线）。
            // 时序：聚焦先到 → 快速路径播报并置静默窗口；WorkingTab 后提交 → 轮询静默追赶。
            // 反向（轮询先报、聚焦后到）由吞格子标记处理，两种情况都不会重复播报。
            var ft = ClassToTabType(className);
            if (ft.HasValue && IsAnyBagPageOpen() && ft.Value != _currentTab)
            {
                // 离开上一分类：立即注销其输入型页面注册（防旧页残留 VisiblePages，2026-08-11）
                UnregisterPageForTab(_currentTab);
                _currentTab = ft.Value;
                RegisterPageForTab(_currentTab);

                // 游记/设置无描述概念，清除跟踪避免读到残留（2026-08-12 修复语义保留）
                if (_currentTab == ERoleUIType.TravelNotes || _currentTab == ERoleUIType.Setting)
                    BagItemTracker.Clear();

                var name = ResolveTabName((int)_currentTab);
                if (string.IsNullOrEmpty(name)) name = $"分类{(int)_currentTab}";
                A11yLog.Info($"[BagTabAnnouncer] 进入背包分类: {name} (tab={(int)_currentTab}, 焦点即时)");   // "焦点即时"=快速路径，临时标注便于确认
                OnTabEnter?.Invoke(name);

                _pollQuietUntilTick = Environment.TickCount + PollQuietMs;   // 轮询静默，防 WorkingTab 追赶时重播
                return true;   // 吞掉本次格子（它就是切页签后的首格子，UIFocusBuffer 跳过其内容朗读）
            }

            if (!_eatNextFocus) return false;

            // 标记过期：新页签无默认聚焦（或焦点从未落到格子）→ 作废，防止误吞用户后续导航
            if ((DateTime.Now - _eatSetAt).TotalMilliseconds > EatMaxAgeMs)
            {
                _eatNextFocus = false;
                return false;
            }
            // 非背包页 / 非当前分类格子 → 不吞（保留标记，等真正的首格子）
            if (!IsAnyBagPageOpen()) { _eatNextFocus = false; return false; }
            if (ClassToTabType(className) != _eatTabType) return false;

            _eatNextFocus = false;   // 单次消费
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>是否有任意背包页面打开（行囊/披挂/修行/游记/设置，含学习天赋页、装备商店页）。
    /// 学习页（LearnTalent）漏算历史坑：学习页打开约 3s 后轮询摘掉 TalentMain → 误判"已离开
    /// 背包页"清空跟踪 → 每次聚焦重播"修行"（2026-08-12 修复）；
    /// 装备商店（EquipShop）漏算历史坑：每次聚焦误清 tracker → Y 键无描述（2026-08-13 修复）。</summary>
    static bool IsAnyBagPageOpen()
    {
        return GameState.IsPageOpen((int)EnPageID.BagMain)
            || GameState.IsPageOpen((int)EnPageID.EquipMain)
            || GameState.IsPageOpen((int)EnPageID.TalentMain)
            || GameState.IsPageOpen((int)EnPageID.LearnTalent)
            || GameState.IsPageOpen((int)EnPageID.TravelNotesMain)
            || GameState.IsPageOpen((int)EnPageID.Setting)
            || GameState.IsPageOpen((int)EnPageID.EquipShop);
    }

    /// <summary>顶层 5 页签白名单；子页签（奇术/身法/根器/炼丹/商店…）静默，交给各自 Announcer。
    /// 根器（GenQi）是真实存在的第 6 个一级页签，但按现状不播（由 LearnLegacyTalentAnnouncer 处理），
    /// 本次重构保持行为不变（老师方案定稿）。</summary>
    static bool IsTopLevelTab(ERoleUIType t) => t is
        ERoleUIType.Practice or ERoleUIType.Equip or ERoleUIType.Bag
        or ERoleUIType.TravelNotes or ERoleUIType.Setting;

    /// <summary>分类类型 → 输入型页面 ID（与 BlockingPages 对应；切页签时页面实例复用、激活事件不触发，需即时补注册）</summary>
    static int? PageIdForTab(ERoleUIType t) => t switch
    {
        ERoleUIType.Bag         => (int)EnPageID.BagMain,        // 15
        ERoleUIType.Equip       => (int)EnPageID.EquipMain,      // 14
        ERoleUIType.Practice    => (int)EnPageID.TalentMain,     // 29
        ERoleUIType.TravelNotes => (int)EnPageID.TravelNotesMain,// 55
        ERoleUIType.Setting     => (int)EnPageID.Setting,        // 33
        _ => null,
    };

    static void RegisterPageForTab(ERoleUIType t)
    {
        var pid = PageIdForTab(t);
        if (pid.HasValue) GameState.SetPageActive(pid.Value, true);
    }

    /// <summary>离开分类时注销其输入型页面注册（2026-08-11）。</summary>
    static void UnregisterPageForTab(ERoleUIType t)
    {
        var pid = PageIdForTab(t);
        if (pid.HasValue) GameState.SetPageActive(pid.Value, false);
    }

    /// <summary>聚焦控件类名 → 一级页签类型（仅用于吞格子范围判定，不再用于播报）。
    /// 排除规则保留：商店商品格子（BI_InventoryItem_Shop）、披挂铸造/装备商店格子
    /// （BI_EquipItem_Forge/BI_GearItem_Forge）复用背包类名前缀但非背包页，先排除防误吞
    /// （2026-08-11/13 修复）。</summary>
    static ERoleUIType? ClassToTabType(string className)
    {
        if (className.StartsWith("BI_InventoryItem_Shop")) return null;   // 商店商品格子（土地庙商店）
        if (className.StartsWith("BI_EquipItem_Forge")) return null;      // 披挂铸造/装备商店格子
        if (className.StartsWith("BI_GearItem_Forge")) return null;       // 葫芦/酒升阶格子（申猴页，非背包）
        if (className.StartsWith("BI_InventoryItem")) return ERoleUIType.Bag;
        if (className.StartsWith("BI_EquipItem") || className.StartsWith("BI_GearItem")
            || className.StartsWith("BI_QuickItem")) return ERoleUIType.Equip;
        if (className.StartsWith("BI_AbilityIcon") || className.StartsWith("BI_SkillIcon")
            || className.StartsWith("BI_TalentItem")) return ERoleUIType.Practice;
        if (className.StartsWith("BI_TravelNotesMain")) return ERoleUIType.TravelNotes;
        if (className.StartsWith("BI_SettingTab")) return ERoleUIType.Setting;
        return null;
    }

    /// <summary>从 DSRoleMain.TabData 读分类本地化名（老师方案：GetAllTabList 返回全量扁平表，
    /// 不受 WorkingGroup 切换影响——切到修行子组后 GetTabDataById 可能查不到"行囊"）；
    /// 读不到兜底词条 ID（修行1639/披挂735/行囊736/游记737/设置739，反编译实锤）。</summary>
    static string? ResolveTabName(int tab)
    {
        try
        {
            var ds = GSG.DStoreSvc?.GetDSRoleMain();
            if (ds != null)
                foreach (var item in ds.TabData.GetAllTabList())
                    if (item.Id.Value == tab)
                        return item.Name.Value?.ToString();
        }
        catch { }
        var wordId = (ERoleUIType)tab switch
        {
            ERoleUIType.Practice    => EUIWordID.ROLE_MAIN_TAB_PRACTICE,
            ERoleUIType.Equip       => EUIWordID.ROLE_MAIN_TAB_EQUIP,
            ERoleUIType.Bag         => EUIWordID.ROLE_MAIN_TAB_BAG,
            ERoleUIType.TravelNotes => EUIWordID.ROLE_MAIN_TAB_TRAVEL_NOTES,
            ERoleUIType.Setting     => EUIWordID.ROLE_MAIN_TAB_SETTING,
            _ => (EUIWordID)0,
        };
        try { return GSB1UIUtil.GetUIWordDescFText(wordId).ToString(); } catch { return null; }
    }
}
