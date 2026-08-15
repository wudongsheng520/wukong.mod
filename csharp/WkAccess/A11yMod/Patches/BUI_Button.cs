using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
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

            // 商店商品格子 + 装备商店/披挂铸造格子（2026-08-16）：跳过昂贵的文本提取——
            // 播报由 ShopAnnouncer 轮询统一负责（商店含价格、披挂铸造含不可用状态），
            // 聚焦链路不再扒文本；但仍通知 Enqueue，让"背包分类检测"顺带清理
            // 离开背包页时的 tracker 残留（防 ShopAnnouncer 去重误判）。
            var isShopCell = cn.StartsWith("BI_InventoryItem_Shop", StringComparison.Ordinal)
                          || cn.StartsWith("BI_EquipItem_Forge", StringComparison.Ordinal);
            var text = isShopCell ? null : UIScreenTextProvider.Extract(__instance as UnrealEngine.UMG.UUserWidget);
            UIFocusTracker.NotifyEnter(gsid, cn, text);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[H_FocusEnter] {ex.Message}");
        }
    }
}

