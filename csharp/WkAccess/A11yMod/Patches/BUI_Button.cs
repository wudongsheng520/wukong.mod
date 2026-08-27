using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM;
using WkAccess.BM.UI;
namespace WkAccess.A11yMod.Patches;

[HarmonyPatch(typeof(BUI_Button), "OnAddedToFocusPath_Implementation")]
static class H_FocusEnter
{
    static void Postfix(BUI_Button __instance)
    {
        try
        {
            var gsid = __instance.GetGSID();
            if (gsid < 0) return;
            var cn = WkUtils.GetClassName(__instance);

            // 商店商品格子 + 装备商店/披挂铸造格子（2026-08-16 起跳过昂贵文本提取；
            // 2026-08-27 改造：商品朗读从轮询改为聚焦事件驱动——ShopAnnouncer.NotifyCellFocus
            // 直接读 CurEntryItemObj → 商品名/价格/行列（GetIndexForItem 权威索引），
            // 聚焦链路不扒文本防双播；仍通知 Enqueue 让"背包分类检测"清理 tracker 残留）。
            // 炼丹格子（2026-08-18）：43 药方页格子 = BI_InventoryItem 前缀（BagTabAnnouncer 误判
            // "行囊"实锤）、44 炼丹主页格子 = BI_ElixirBtn 前缀（UIAlchemy.InitItem IL 实锤）——
            // 播报由 AlchemyAnnouncer 轮询统一负责（药方名+灰色"不可炼制"状态），
            // 聚焦链路跳过防双播（用户实测：跳格子重复播报，2026-08-18）。
            var isAlchemyCell = (GameState.IsPageOpen((int)EnPageID.MedicineRecipe)
                                 || GameState.IsPageOpen((int)EnPageID.Alchemy))
                                && (cn.StartsWith("BI_InventoryItem", StringComparison.Ordinal)
                                    || cn.StartsWith("BI_ElixirBtn", StringComparison.Ordinal));
            var isShopCell = cn.StartsWith("BI_InventoryItem_Shop", StringComparison.Ordinal)
                          || cn.StartsWith("BI_EquipItem_Forge", StringComparison.Ordinal);
            if (isShopCell)
                ShopAnnouncer.NotifyCellFocus(__instance as UnrealEngine.UMG.UUserWidget);
            var text = (isShopCell || isAlchemyCell) ? null : UIScreenTextProvider.Extract(__instance as UnrealEngine.UMG.UUserWidget);
            UIFocusTracker.NotifyEnter(gsid, cn, text);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[H_FocusEnter] {ex.Message}");
        }
    }
}

