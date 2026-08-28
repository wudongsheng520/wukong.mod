using WkAccess.A11y;
using B1UI.GSUI;

namespace WkAccess.BM.UI;

/// <summary>
/// 背包分类页检测器 — 基于"聚焦控件类名"识别背包分类切换（行囊/披挂/天赋等）。
/// 原理：切换分类时游戏会立即聚焦该分类的默认控件（物品格/装备槽/天赋项），
/// 通过聚焦控件类名即可零延迟识别分类切换，并把切换瞬间的默认聚焦朗读"吃掉"
/// （先报分类名，物品/装备名等用户移动光标后再报）。
/// </summary>
public static class BagTabAnnouncer
{
    /// <summary>进入背包分类页时触发，参数为分类名</summary>
    public static event Action<string>? OnTabEnter;

    static string? _currentTab;

    /// <summary>当前背包分类（行囊/披挂/修行/游记/设置；不在背包界面时为 null）。供 PlayerAttrMenu 判定"仅披挂页生效"。</summary>
    public static string? CurrentTab => _currentTab;

    /// <summary>
    /// 聚焦事件入口（UIFocusBuffer 调用）。
    /// 返回 true 表示发生了分类切换（已播报分类名，调用方应跳过本次控件内容朗读）。
    /// </summary>
    public static bool NotifyFocusEnter(string className)
    {
        try
        {
            // 2026-08-13：土地庙拾遗=精魂收集页（SoulSkillCollect）不是背包页，但格子聚焦
            // 会被 ClassToTab 误判为"披挂"（用户实测：打开拾遗页播报"进入背包分类: 披挂"）。
            // 拾遗页格子类名 = BI_EquipItem_C（与背包披挂页复用同一格子类，探针实锤）→
            // 不能靠类名排除（会误伤披挂页），必须按页面守卫；拾遗页无背包分类概念，
            // 格子朗读走 SoulCollectAnnouncer。
            // 2026-08-14 再修：泡制页更换子视图（WineConfig/MatConfig）格子同样被误判
            // "披挂"（用户实测：进入更换页面播报"进入背包分类: 披挂"且格子朗读被吞），
            // 泡制页无背包分类概念，格子朗读走正常提取链路。
            // 2026-08-16 再修：土地庙炼精=精魂强化页（SoulSkillStrength）格子复用
            // BI_EquipItem 系类名 → 同被误判"披挂"（用户实测：进炼精页播报"披挂"），
            // 炼精页无背包分类概念，格子朗读走聚焦提取链路（精魄名），Y 键走 SoulSkillStrengthAnnouncer。
            // 2026-08-18 再修：炼丹页（MedicineRecipe=43 药方格子 / Alchemy=44 炼丹主页）格子
            // 复用 BI_InventoryItem 系类名 → 同被误判"行囊"（用户实测：进炼丹页播"行囊"，
            // 且 43/44 不在 IsAnyBagPageOpen → CheckLeaved 每 33ms 清 _currentTab → 每移一格
            // 重播"行囊"）。炼丹页无背包分类概念，格子朗读走聚焦提取链路（药方名），
            // Y 键走 AlchemyAnnouncer。打开瞬间的首个格子聚焦要吞掉——否则会打断页面名
            // "炼丹"播报（首个聚焦 interrupt:true 覆盖页面名，2026-08-18）。
            if (GameState.IsPageOpen((int)EnPageID.SoulSkillCollect)
                || GameState.IsPageOpen((int)EnPageID.SoakingMain))
                return false;

            // 炼精页：格子聚焦走正常提取链路（精魄名），但打开瞬间的首个聚焦要吞掉——
            // 否则会打断页面名"精魂强化"播报（首个聚焦 interrupt:true 覆盖页面名）。
            if (GameState.IsPageOpen((int)EnPageID.SoulSkillStrength))
                return SoulSkillStrengthAnnouncer.EatFirstFocus();

            // 炼丹页：同炼精页策略——格子朗读走聚焦提取链路（药方名），
            // 打开瞬间的首个聚焦吞掉防打断页面名"炼丹"（2026-08-18）。
            if (GameState.IsPageOpen((int)EnPageID.MedicineRecipe)
                || GameState.IsPageOpen((int)EnPageID.Alchemy))
                return AlchemyAnnouncer.EatFirstFocus();

            // 炼精页：格子聚焦走正常提取链路（精魄名），但打开瞬间的首个聚焦要吞掉——
            // 否则会打断页面名"精魂强化"播报（首个聚焦 interrupt:true 覆盖页面名）。
            if (GameState.IsPageOpen((int)EnPageID.SoulSkillStrength))
                return SoulSkillStrengthAnnouncer.EatFirstFocus();

            var tab = ClassToTab(className);
            if (tab == null)
            {
                // 仅当离开所有背包页面（无任何背包页打开）才复位跟踪；
                // 背包页内聚焦非分类控件（翻页条/按钮等）不算离开，清空会误杀 Y 键跟踪
                // （聚焦物品时被路过的非物品控件清掉 → Y 键报"没有可读描述"，2026-08-11 修复）
                if (!IsAnyBagPageOpen())
                {
                    _currentTab = null;
                    BagItemTracker.Clear();
                }
                return false;
            }

            if (tab == _currentTab) return false;

            // 离开上一分类：立即注销其输入型页面注册（防旧页残留 VisiblePages 需等 3s 轮询，
            // 2026-08-11 修复）
            if (_currentTab != null) UnregisterPageForTab(_currentTab);

            _currentTab = tab;

            // 分类切换 → 同步注册对应输入型页面（2026-08-10 修复：热重载/页签切换后 Evt_UIActived
            // 可能不触发，VisiblePages 缺页导致方向键在修行页误触发怪物扫描"附近没有怪物"）
            RegisterPageForTab(tab);

            // 行囊/披挂/修行支持 Y 键描述（修行天赋/技能；2026-08-12 修复：原条件把修行
            // 一并清空，而清空发生在提取器记录之后——进入修行页时默认聚焦的天赋刚被
            // Extract_TalentItem 记入就被抹掉 → 不移动焦点直接按 Y 报"没有可读描述"）。
            // 仅游记/设置无描述概念，清除跟踪避免读到残留
            if (tab == "游记" || tab == "设置")
                BagItemTracker.Clear();

            A11yLog.Info($"[BagTabAnnouncer] 进入背包分类: {tab}");
            OnTabEnter?.Invoke(tab);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>是否有任意背包页面打开（行囊/披挂/修行/游记/设置，含学习天赋页、装备商店页）。
    /// 2026-08-12 修复：学习页（LearnTalent）漏算 → 学习页打开约 3s 后轮询摘掉
    /// TalentMain → CheckLeaved 误判"已离开背包页"清空 _currentTab/BagItemTracker →
    /// 学习页每次聚焦都重播"进入背包分类: 修行"且 Y 键偶发报"没有可读描述"。
    /// 2026-08-13 再修：装备商店/披挂铸造页（EquipShop）漏算 → 每次聚焦都被 CheckLeaved
    /// 清空 tracker → Y 键无描述；且格子聚焦时误清会连累其他页。</summary>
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

    /// <summary>轮询检测：离开全部背包页后复位分类跟踪（2026-08-12 修复 CurrentTab 残留——
    /// 原清空依赖聚焦事件，战斗主界面无聚焦事件时残留"披挂"，L3 误开属性菜单播"无法读取"）。
    /// XInputPoller 周期调用（与属性菜单自动关闭巡检同节奏）。</summary>
    public static void CheckLeaved()
    {
        if (_currentTab == null) return;
        if (!IsAnyBagPageOpen())
        {
            _currentTab = null;
            BagItemTracker.Clear();
        }
    }

    /// <summary>分类名 → 输入型页面 ID（与 BlockingPages 对应；切页签时页面实例复用、激活事件不触发，需即时补注册）</summary>
    static int? PageIdForTab(string tab) => tab switch
    {
        "行囊" => (int)EnPageID.BagMain,        // 15
        "披挂" => (int)EnPageID.EquipMain,      // 14
        "修行" => (int)EnPageID.TalentMain,     // 29
        "游记" => (int)EnPageID.TravelNotesMain,// 55
        "设置" => (int)EnPageID.Setting,        // 33
        _ => null,
    };

    static void RegisterPageForTab(string tab)
    {
        var pid = PageIdForTab(tab);
        if (pid.HasValue) GameState.SetPageActive(pid.Value, true);
    }

    /// <summary>离开分类时注销其输入型页面注册（2026-08-11）。</summary>
    static void UnregisterPageForTab(string tab)
    {
        var pid = PageIdForTab(tab);
        if (pid.HasValue) GameState.SetPageActive(pid.Value, false);
    }

    /// <summary>聚焦控件类名 → 背包分类（从左到右：修行、披挂、行囊、游记、设置）。
    /// 注意：商店商品格子 BI_InventoryItem_Shop_C 也以 BI_InventoryItem 开头，
    /// 必须先排除（商店不是背包页，误判会播报"行囊"并吞掉商店播报，2026-08-11 修复）。
    /// 2026-08-13 再修：披挂铸造/装备商店格子 BI_EquipItem_Forge_C 也以 BI_EquipItem 开头，
    /// 且是聚焦型格子（与商店商品格子的纯轮询不同），排除后走通用提取链路即时播报
    /// （探针实测：误判"披挂"会吞掉格子朗读并反复重播分类名）。
    /// 2026-08-29（老师方案 A）：分类名改读游戏本地化词条（DSRoleMain.AddTab 存 DSTabBase.Name，
    /// 词条 ID 735/736/737/739/1639 反编译实锤），中文字符串从代码消失，切语言自动跟随；
    /// 触发机制（聚焦驱动）原样不动，排除规则不受影响。</summary>
    static string? ClassToTab(string className)
    {
        if (className.StartsWith("BI_InventoryItem_Shop")) return null;   // 商店商品格子（土地庙商店）
        if (className.StartsWith("BI_EquipItem_Forge")) return null;      // 披挂铸造/装备商店格子
        if (className.StartsWith("BI_GearItem_Forge")) return null;       // 葫芦/酒升阶格子（申猴页，非背包）
        if (className.StartsWith("BI_InventoryItem")) return TabName(ERoleUIType.Bag);
        if (className.StartsWith("BI_EquipItem") || className.StartsWith("BI_GearItem")
            || className.StartsWith("BI_QuickItem")) return TabName(ERoleUIType.Equip);
        if (className.StartsWith("BI_AbilityIcon") || className.StartsWith("BI_SkillIcon")
            || className.StartsWith("BI_TalentItem")) return TabName(ERoleUIType.Practice);
        if (className.StartsWith("BI_TravelNotesMain")) return TabName(ERoleUIType.TravelNotes);
        if (className.StartsWith("BI_SettingTab")) return TabName(ERoleUIType.Setting);
        return null;
    }

    /// <summary>顶层页签中文名（2026-08-29 老师方案 A）：读游戏本地化词条，
    /// 词条 ID 实锤：Practice=1639 / Equip=735 / Bag=736 / TravelNotes=737 / Setting=739。
    /// 读不到返回 null（降级为不播报分类，不破坏现有状态机）。</summary>
    static string? TabName(ERoleUIType t)
    {
        var wordId = t switch
        {
            ERoleUIType.Practice    => EUIWordID.ROLE_MAIN_TAB_PRACTICE,
            ERoleUIType.Equip       => EUIWordID.ROLE_MAIN_TAB_EQUIP,
            ERoleUIType.Bag         => EUIWordID.ROLE_MAIN_TAB_BAG,
            ERoleUIType.TravelNotes => EUIWordID.ROLE_MAIN_TAB_TRAVEL_NOTES,
            ERoleUIType.Setting     => EUIWordID.ROLE_MAIN_TAB_SETTING,
            _ => (EUIWordID)0,
        };
        try { return GSB1UIUtil.GetUIWordDescFText(wordId).ToString(); }
        catch { return null; }
    }
}
