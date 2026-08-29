using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

[HarmonyPatch(typeof(BUI_Widget), "Construct_Implementation")]
static class H_PageConstruct
{
    static readonly string[] _targetPages = {
        "BUI_EquipMain_C", "BUI_BagMain_C", "BUI_TalentMain_C",
        "BUI_LearnTalent_C", "BUI_TravelNotesMain_C", "BUI_RoleMain_C"
    };

    static void Postfix(BUI_Widget __instance)
    {
        // 2026-08-11：补 try/catch（同目录另外两个补丁都有）——UI 构造路径上的异常会沿
        // Harmony 污染游戏原方法 Construct_Implementation，最坏破坏页面构造。
        try
        {
            var cn = __instance.GetClass().GetFName().ToString();
            foreach (var p in _targetPages)
            {
                if (cn == p)
                {
                    B1PageCache.CachePage(cn);
                    return;
                }
            }
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[H_PageConstruct] {ex.Message}");
        }
    }
}
