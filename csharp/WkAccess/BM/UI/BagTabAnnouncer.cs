using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 背包一级页签播报（2026-08-29 重构为轮询驱动，老师方案）。
/// 触发：轮询 DSRoleMain.WorkingTab（ERoleUIType），变化即播报——去掉"等焦点"的延迟；
/// 名字：从 DSRoleMain.TabData 读游戏本地化 FText，读不到兜底词条 ID（735/736/737/739/1639/1138，
/// 1138=根器，2026-08-29 纳入）。
/// 吞格子：轮询播报后置单次标记（600ms 超时），NotifyFocusEnter 保留为"吞首格子"钩子——
/// 播报全部由 Poll 负责，聚焦入口只吞不播。
/// 时序安全：切页签是 WorkingTab 先变 → 播放切换动画（约 300ms）→ 动画结束才聚焦新页签首格子，
/// 轮询 33ms 在 WorkingTab 变后几个 tick 内就报完并置标记，首格子聚焦永远晚于标记。
/// </summary>
public static class BagTabAnnouncer
{
    /// <summary>进入背包分类页时触发，参数为分类名（游戏本地化名）</summary>
    public static event Action<string>? OnTabEnter;

    /// <summary>吞格子标记最长存活：超过则作废（新页签无默认聚焦时的防漏）。</summary>
    const int EatMaxAgeMs = 600;

    static ERoleUIType _currentTab;          // 当前一级页签（供 PlayerAttrMenu 等判定"是否披挂"）
    static int _lastWorkingTab = -1;         // WorkingTab 基线（-1 = 未建立，下次必报）
    static bool _eatNextFocus;               // 吞首个格子标记
    static DateTime _eatSetAt;               // 标记置位时刻
    static ERoleUIType _eatTabType;          // 标记对应的分类（限定吞的范围）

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
                return;
            }

            var ds = GSG.DStoreSvc?.GetDSRoleMain();
            if (ds == null) return;

            int tab = Convert.ToInt32(ds.WorkingTab.Value);   // 装箱枚举必须 Convert
            if (tab <= 0) return;                             // ERoleUIType.None

            // 2) 变化检测（基线 -1 保证每次进入必报一次）
            if (tab == _lastWorkingTab) return;
            _lastWorkingTab = tab;

            // 3) 只对顶层 6 页签播报；子页签（奇术/身法/炼丹/商店…）静默，交给各自 Announcer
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
            || GameState.IsPageOpen((int)EnPageID.LearnLegacyTalent)   // 根器页签（2026-08-29 纳入：
            //   不加则切到根器时被第一段误判"已离开背包页"→ 基线复位 → 根器永远不播）
            || GameState.IsPageOpen((int)EnPageID.TravelNotesMain)
            || GameState.IsPageOpen((int)EnPageID.Setting)
            || GameState.IsPageOpen((int)EnPageID.EquipShop);
    }

    /// <summary>顶层 6 页签白名单；子页签（奇术/身法/炼丹/商店…）静默，交给各自 Announcer。
    /// 根器（GenQi）2026-08-29 纳入：切到根器页签由本类播报页签名"根器"；
    /// 格子内容播报仍由 LearnLegacyTalentAnnouncer 负责，二者互不冲突。</summary>
    static bool IsTopLevelTab(ERoleUIType t) => t is
        ERoleUIType.Practice or ERoleUIType.Equip or ERoleUIType.Bag
        or ERoleUIType.TravelNotes or ERoleUIType.Setting or ERoleUIType.GenQi;

    /// <summary>分类类型 → 输入型页面 ID（与 BlockingPages 对应；切页签时页面实例复用、激活事件不触发，需即时补注册）</summary>
    static int? PageIdForTab(ERoleUIType t) => t switch
    {
        ERoleUIType.Bag         => (int)EnPageID.BagMain,        // 15
        ERoleUIType.Equip       => (int)EnPageID.EquipMain,      // 14
        ERoleUIType.Practice    => (int)EnPageID.TalentMain,     // 29
        ERoleUIType.TravelNotes => (int)EnPageID.TravelNotesMain,// 55
        ERoleUIType.Setting     => (int)EnPageID.Setting,        // 33
        ERoleUIType.GenQi       => (int)EnPageID.LearnLegacyTalent, // 31 根器页（2026-08-29 纳入）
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
    /// 读不到兜底词条 ID（修行1639/披挂735/行囊736/游记737/设置739/根器1138，反编译实锤）。</summary>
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
            ERoleUIType.GenQi       => EUIWordID.ROLE_MAIN_TAB_GENQI,   // 1138（2026-08-29 纳入）
            _ => (EUIWordID)0,
        };
        try { return GSB1UIUtil.GetUIWordDescFText(wordId).ToString(); } catch { return null; }
    }
}
