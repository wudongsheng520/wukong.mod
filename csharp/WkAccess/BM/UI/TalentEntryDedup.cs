using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 修行页入口循环去重（2026-08-10）：
/// 修行页主界面入口区，手柄焦点在入口图标间循环聚焦——右侧神通区 Left/Right 两个方向图标
/// 是同一个入口（神通）的双焦点位，提取文本相同（Extract_SkillIcon 读页面级 TxtSkillTypeTitle），
/// 焦点"看起来没变"→ 应静默，避免盲人玩家听到重复播报。
/// 左侧根基/棍法图标提取文本不同（根基/棍法）→ 正常播报不受影响。
/// 只在 UITalentMain 为顶层页面时生效；聚焦非入口控件/离开页面自动复位。
/// </summary>
public static class TalentEntryDedup
{
    static string? _lastEntryText;

    /// <summary>聚焦事件入口（UIFocusBuffer 调用）。返回 true = 同入口循环聚焦，调用方应静默。</summary>
    public static bool ShouldEat(string className, string? text)
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top == null || top.GetType().Name != "UITalentMain")
            {
                _lastEntryText = null;
                return false;
            }
            bool isEntry = className.StartsWith("BI_AbilityIcon")
                           || className.StartsWith("BI_SkillIcon")
                           || className.StartsWith("BI_TalentItem");
            if (!isEntry)
            {
                _lastEntryText = null;
                return false;
            }
            if (string.IsNullOrEmpty(text))
            {
                _lastEntryText = null;
                return false;
            }
            // 同入口同文本 → 循环聚焦（焦点未真正变化），静默
            if (string.Equals(text, _lastEntryText, StringComparison.Ordinal))
                return true;
            _lastEntryText = text;
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>分类切换（背包页签变化）时复位，避免跨页残留误伤（UIFocusBuffer 在 BagTabAnnouncer 命中后调用）。</summary>
    public static void Reset()
    {
        _lastEntryText = null;
    }
}
