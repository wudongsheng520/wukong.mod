namespace WkAccess.A11yMod;

/// <summary>
/// UI 焦点追踪 — 挂钩 BUI_Button 的聚焦事件（OnAddedToFocusPath）。
/// 外部通过 OnFocusEnter 订阅；失焦事件（OnFocusLeave）从未实现（2026-08-11 注释修正）。
/// </summary>
public static class UIFocusTracker
{
    public static event Action<int, string, string?>? OnFocusEnter;

    public static void NotifyEnter(int gsid, string className, string? text) =>
        OnFocusEnter?.Invoke(gsid, className, text);
}
