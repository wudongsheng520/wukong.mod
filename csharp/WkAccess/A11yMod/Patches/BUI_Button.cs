using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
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

            var text = UIScreenTextProvider.Extract(__instance as UnrealEngine.UMG.UUserWidget);
            UIFocusTracker.NotifyEnter(gsid, cn, text);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[H_FocusEnter] {ex.Message}");
        }
    }
}

