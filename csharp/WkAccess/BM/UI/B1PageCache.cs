using WkAccess.A11y;
using WkAccess.BM.Locale;
namespace WkAccess.BM.UI;

/// <summary>全局唯一页面的缓存引用</summary>
public static class B1PageCache
{
    internal static readonly Dictionary<string, UUserWidget> _pageCache = new();

    /// <summary>缓存的全局唯一页面 → 页面 ID（构造恢复时同步注册打开状态，修复 ReloadMods 后输入型页面守卫失效）</summary>
    static readonly Dictionary<string, int> PageIds = new()
    {
        { "BUI_EquipMain_C",        (int)EnPageID.EquipMain },        // 14
        { "BUI_BagMain_C",          (int)EnPageID.BagMain },          // 15
        { "BUI_TalentMain_C",       (int)EnPageID.TalentMain },       // 29
        { "BUI_LearnTalent_C",      (int)EnPageID.LearnTalent },      // 30
        { "BUI_TravelNotesMain_C",  (int)EnPageID.TravelNotesMain },  // 55
        { "BUI_RoleMain_C",         (int)EnPageID.RoleMain },         // 12
    };

    /// <summary>缓存全局唯一页面引用</summary>
    public static void CachePage(string className, UUserWidget instance)
    {
        _pageCache[className] = instance;
        // 页面构造即视为打开（ReloadMods 恢复时激活事件可能不触发，导致输入守卫失效）
        if (PageIds.TryGetValue(className, out var pid))
        {
            GameState.SetPageActive(pid, true);
        }
        A11yLog.Info($"[PageCache] 缓存页面: {className}");
    }

    /// <summary>获取缓存的全局唯一页面引用</summary>
    public static UUserWidget? GetCachedPage(string className) =>
        _pageCache.TryGetValue(className, out var page) ? page : null;
}
