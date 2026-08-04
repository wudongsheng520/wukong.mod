using WkAccess.A11y;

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

    /// <summary>
    /// 聚焦事件入口（UIFocusBuffer 调用）。
    /// 返回 true 表示发生了分类切换（已播报分类名，调用方应跳过本次控件内容朗读）。
    /// </summary>
    public static bool NotifyFocusEnter(string className)
    {
        try
        {
            var tab = ClassToTab(className);
            if (tab == null)
            {
                // 聚焦到非背包分类控件：离开背包界面，复位
                _currentTab = null;
                BagItemTracker.Clear();
                return false;
            }

            if (tab == _currentTab) return false;

            _currentTab = tab;

            // 行囊/披挂支持 Y 键描述；修行/游记/设置暂无描述概念，清除跟踪避免读到残留
            if (tab != "行囊" && tab != "披挂")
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

    /// <summary>聚焦控件类名 → 背包分类（从左到右：修行、披挂、行囊、游记、设置）</summary>
    static string? ClassToTab(string className)
    {
        if (className.StartsWith("BI_InventoryItem")) return "行囊";
        if (className.StartsWith("BI_EquipItem") || className.StartsWith("BI_GearItem")
            || className.StartsWith("BI_QuickItem")) return "披挂";
        if (className.StartsWith("BI_AbilityIcon") || className.StartsWith("BI_SkillIcon")
            || className.StartsWith("BI_TalentItem")) return "修行";
        if (className.StartsWith("BI_TravelNotesMain")) return "游记";
        if (className.StartsWith("BI_SettingTab")) return "设置";
        return null;
    }
}
