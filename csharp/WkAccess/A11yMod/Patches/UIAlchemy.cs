using CommB1;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 天上仙丹（44 炼丹主页）格子聚焦钩子（2026-08-30）。
/// 天上仙丹 9 个 BI_ElixirBtn 是固定按钮，走游戏 GS 导航，不触发
/// BUI_Button.OnAddedToFocusPath_Implementation；但它们聚焦时游戏必回调
/// UIAlchemy.OnGSButtonFocused(DSRoleItem)——直接钩这个聚焦回调拿 ItemId，零轮询零延迟。
/// </summary>
[HarmonyPatch(typeof(UIAlchemy), "OnGSButtonFocused")]
static class H_AlchemyElixirFocus
{
    static void Postfix(DSRoleItem OneItem)
    {
        try
        {
            if (OneItem == null) return;
            AlchemyAnnouncer.NotifyElixirFocus(OneItem.ItemId);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[H_AlchemyElixirFocus] {ex.Message}");
        }
    }
}

/// <summary>
/// 炼丹成功后的"生命上限+30点"展示（2026-10-10 性能改造）：原来靠 200ms 轮询读
/// VIDropSpecial.IsShow/AlchemyTxt —— 那是个 private bool 字段，没有 prop 也没有事件。
/// 改钩 <c>VIDropSpecial.UpdateContent()</c> 后置：正文正是在那里写进 AlchemyTxt
/// （_decomp-b1ui\B1UI.GSUI\VIDropSpecial.cs:549/619，调用者 DoAlchemyShowIn :317、
/// DoRefreshContent :453），所以"内容刚写完"就是我们要的通知时刻，零轮询零延迟。
/// </summary>
[HarmonyPatch(typeof(VIDropSpecial), "UpdateContent")]
static class H_AlchemyAttrShow
{
    static void Postfix(VIDropSpecial __instance)
    {
        try
        {
            AlchemyAnnouncer.NotifyDropSpecialContent(__instance);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[H_AlchemyAttrShow] {ex.Message}");
        }
    }
}
