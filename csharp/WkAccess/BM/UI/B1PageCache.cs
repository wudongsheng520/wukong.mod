using WkAccess.A11y;
namespace WkAccess.BM.UI;

/// <summary>全局唯一页面的构造恢复：页面构造即视为打开（ReloadMods 恢复时激活事件可能不触发，导致输入守卫失效）。</summary>
public static class B1PageCache
{
    /// <summary>缓存的全局唯一页面 → 页面 ID（构造恢复时同步注册打开状态，修复 ReloadMods 后输入型页面守卫失效）</summary>
    static readonly Dictionary<string, int> PageIds = new()
    {
        { "BUI_EquipMain_C",        (int)EnPageID.EquipMain },        // 14
        { "BUI_BagMain_C",          (int)EnPageID.BagMain },          // 15
        { "BUI_TalentMain_C",       (int)EnPageID.TalentMain },       // 29
        { "BUI_LearnTalent_C",      (int)EnPageID.LearnTalent },      // 30
        { "BUI_TravelNotesMain_C",  (int)EnPageID.TravelNotesMain },  // 55
        { "BUI_CollectionMain_C",   (int)EnPageID.CollectionMain },   // 52 影神图（2026-09-21 Y 键详情适配；热重载时靠 3 秒轮询兜底恢复打开状态）
        { "BUI_RoleMain_C",         (int)EnPageID.RoleMain },         // 12
        { "BUI_ChapterAward_C",     (int)EnPageID.ChapterAward },     // 53 通关结算（不走 Evt_UIActived，需轮询兜底注册，2026-08-14）
    };

    /// <summary>页面构造时注册打开状态（修复 ReloadMods 后输入型页面守卫失效）</summary>
    public static void CachePage(string className)
    {
        if (PageIds.TryGetValue(className, out var pid))
        {
            GameState.SetPageActive(pid, true);
        }
        A11yLog.Info($"[PageCache] 缓存页面: {className}");
    }

    /// <summary>UE 类名（BUI_*_C）→ 页面 ID；未注册返回 false（SceneMonitor 轮询兜底补充用，2026-08-10）。</summary>
    public static bool TryGetPageId(string ueClassName, out int pageId)
        => PageIds.TryGetValue(ueClassName, out pageId);
}
