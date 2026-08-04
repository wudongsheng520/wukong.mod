using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Locale;

namespace WkAccess.BM.UI;

/// <summary>
/// 页面提示检测器 — 对特定 UI 页面提供"进入即播报"提示。
/// 双通道：
/// 1) 事件通道（SceneMonitor.OnEvtUIActived 即时通知）→ 立即播报
/// 2) 轮询通道（SceneMonitor.OnTick 兜底）→ 热重载/启动时若已在目标页面，补播
/// 离开目标页面后自动复位，可再次触发。
/// </summary>
public static class PageHintDetector
{
    /// <summary>
    /// 目标页面：用户协议（首次启动流程，滚动阅读后按确定）。
    /// 注意：不能用 const 声明游戏枚举类型的常量 —— CSharpManager 用 Mono.Cecil 读取
    /// mod 元数据时，const 常量必须解析其引用的外部程序集（B1UI_GSE.Script 藏在 pak 中
    /// 磁盘不可见），会导致 mod 加载失败。必须用 static readonly。
    /// </summary>
    public static readonly EnPageID TargetPage = EnPageID.AgreementPolicy;

    /// <summary>进入目标页面时触发，由 A11yMod 层订阅并朗读</summary>
    public static event Action<EnPageID>? OnPageEnter;

    static bool _announced;

    /// <summary>事件通道：页面激活（打开）时由 SceneMonitor 调用</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == TargetPage) TryAnnounce();
    }

    /// <summary>轮询通道：每 2 秒兜底检测（热重载后已在页面时补播；离开后复位）</summary>
    public static void Poll()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;

            if ((EnPageID)topPage.PageID == TargetPage)
            {
                TryAnnounce();
            }
            else
            {
                _announced = false;
            }
        }
        catch
        {
            // 轮询失败不影响其他功能
        }
    }

    static void TryAnnounce()
    {
        if (_announced) return;
        _announced = true;
        A11yLog.Info($"[PageHintDetector] 进入目标页面: {EnumLocale.Page(TargetPage)} ({(int)TargetPage})");
        OnPageEnter?.Invoke(TargetPage);
    }
}
