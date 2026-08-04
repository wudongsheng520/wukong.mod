using b1.ECS;
using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Navigation;

namespace WkAccess.A11yMod.Patches;

[HarmonyPatch(typeof(BPS_PlayerInteractComp), "TickForInteractiveActor")]
static class H_TickForInteractiveActor
{
    static readonly AccessTools.FieldRef<BPS_PlayerInteractComp, InteractContext>
        _getContext = AccessTools.FieldRefAccess<BPS_PlayerInteractComp, InteractContext>("Context");

    static void Postfix(BPS_PlayerInteractComp __instance)
    {
        try
        {
            var context = _getContext(__instance);
            if (context?.PlayerInteractData == null) return;

            // 全量交互列表 → 扫描器（游戏维护的 InteractiveActors）
            InteractTracker.UpdateFrom(context.PlayerInteractData.InteractiveActors);

            InteractMonitor.OnBestInteractChanged(context.PlayerInteractData.BestInteractEntityRef);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[H_TickForInteractiveActor] {ex.Message}");
        }
    }
}
