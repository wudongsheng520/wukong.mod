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
