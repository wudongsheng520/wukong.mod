using WkAccess.A11y;
using WkAccess.A11y.UE;
namespace WkAccess.BM.UI;

/// <summary>
/// 控件树遍历/转储工具。
/// 各播报器（背包/商店/炼丹/影神图…）与 DebugCommands 共用。
/// 注：原来还供 F1 的 B1InputTipsScanner 用；该扫描器已随 F1 一起从主线删除（2026-10-02）。
/// </summary>
internal static class WidgetTreeDumper
{
    /// <summary>若为 UUserWidget 则穿透到 WidgetTree 根 Panel，否则返回自身</summary>
    public static UWidget? Dereference(UWidget? widget)
    {
        if (widget is UUserWidget uw)
        {
            var root = GetWidgetTreeRoot(uw);
            if (root != null) return root;
        }
        return widget;
    }

    /// <summary>通过反射获取 UUserWidget 的根 Panel，绕过 C# 绑定缺失</summary>
    public static UWidget? GetWidgetTreeRoot(UUserWidget uw)
    {
        try
        {
            // 方法 1：反射 GetRootWidget()
            var m = uw.GetType().GetMethod("GetRootWidget", Type.EmptyTypes);
            if (m != null)
            {
                var root = m.Invoke(uw, null) as UWidget;
                if (root != null) return root;
            }

            // 方法 2：反射 WidgetTree 属性
            var wtProp = uw.GetType().GetProperty("WidgetTree");
            if (wtProp != null)
            {
                var widgetTree = wtProp.GetValue(uw);
                if (widgetTree != null)
                {
                    var rootProp = widgetTree.GetType().GetProperty("RootWidget");
                    var root = rootProp?.GetValue(widgetTree) as UWidget;
                    if (root != null) return root;
                }
            }

            // 方法 3：找任意已知子控件，从它的父节点向上走到根 Panel
            var knownNames = new[] { "InputIcon", "TxtDesc", "InputRight", "InputLeft", "BI_InputRoot", "ImgSdTcBg", "BI_Btn", "BI_ScrollBox", "RootCon", "CanvasPanel_0" };
            foreach (var name in knownNames)
            {
                var child = GSUIUtil.FindChildWidget(uw, name);
                if (child != null)
                {
                    var parent = child.GetParent();
                    while (parent != null && parent.GetParent() != null && parent.GetParent() != uw)
                        parent = parent.GetParent();
                    if (parent is UPanelWidget)
                        return parent;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>递归按名称查找子控件，穿透 UUserWidget.WidgetTree</summary>
    public static UWidget? FindChildByName(UWidget? root, string name)
    {
        if (root == null || !root.IsValidLowLevel())
            return null;

        var deref = Dereference(root);
        if (deref != root) return FindChildByName(deref, name);

        if (root.GetFName().ToString() == name)
            return root;

        if (root is UPanelWidget panel)
        {
            var childCount = panel.GetChildrenCount();
            for (int i = 0; i < childCount; i++)
            {
                var found = FindChildByName(panel.GetChildAt(i), name);
                if (found != null) return found;
            }
        }

        return null;
    }
}
