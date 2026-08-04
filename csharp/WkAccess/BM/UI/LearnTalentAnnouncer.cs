using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 学习天赋页（BUI_LearnTalent_C）播报器 — 进入页面时朗读详情面板：
/// 天赋/技能名、类型、冷却、消耗、神力消耗、描述。
/// 双通道：页面激活事件（即时）+ 轮询（兜底，热重载后补播）。
/// 数据源：详情面板文本控件（TxtName/TxtSpellType/TxtCd/TxtCost/TxtEnergyCost/描述滚动区）。
/// </summary>
public static class LearnTalentAnnouncer
{
    /// <summary>学习页详情文本就绪时触发，由 A11yMod 层订阅并朗读</summary>
    public static event Action<string>? OnDetailReady;

    static bool _announced;

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId != EnPageID.LearnTalent) return;
        TryAnnounce();
    }

    /// <summary>轮询兜底（SceneMonitor.OnTick 调用）：热重载后已在页面时补播；离开后复位</summary>
    public static void Poll()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;

            if (topPage.GetType().Name == "BUI_LearnTalent_C")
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
        }
    }

    static void TryAnnounce()
    {
        if (_announced) return;
        _announced = true;

        var text = BuildDetailText();
        if (string.IsNullOrEmpty(text)) return;

        A11yLog.Info($"[LearnTalent] 详情: {text}");
        OnDetailReady?.Invoke(text);
    }

    /// <summary>从学习页详情面板组装播报文本</summary>
    static string? BuildDetailText()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            var root = topPage.GetRootBUIWidget();
            if (root == null || !root.IsValidLowLevel()) return null;

            string name = ReadChildText(root, "TxtName") ?? "";
            string type = ReadChildText(root, "TxtSpellType") ?? "";
            string cd = ReadChildText(root, "TxtCd") ?? "";
            string cost = ReadChildText(root, "TxtCost") ?? "";
            string energy = ReadChildText(root, "TxtEnergyCost") ?? "";
            string desc = ReadDescText(root);

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(name)) parts.Add(name);
            if (!string.IsNullOrEmpty(type)) parts.Add(type);
            if (!string.IsNullOrEmpty(cd)) parts.Add($"冷却{cd}");
            if (!string.IsNullOrEmpty(cost)) parts.Add($"消耗{cost}");
            if (!string.IsNullOrEmpty(energy)) parts.Add($"神力消耗{energy}");

            var head = string.Join("，", parts);
            if (!string.IsNullOrEmpty(desc))
                return $"{head}。{desc}";
            return string.IsNullOrEmpty(head) ? null : head;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按名称读取子文本控件内容</summary>
    static string? ReadChildText(UnrealEngine.UMG.UWidget root, string childName)
    {
        try
        {
            var w = WidgetTreeDumper.FindChildByName(root, childName);
            if (w == null || !w.IsValidLowLevel()) return null;
            return ReadTextReflect(w);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取详情面板描述（DescCon_Spell 滚动区内的文本）</summary>
    static string? ReadDescText(UnrealEngine.UMG.UWidget root)
    {
        try
        {
            var con = WidgetTreeDumper.FindChildByName(root, "DescCon_Spell");
            if (con == null || !con.IsValidLowLevel()) return null;
            return FindFirstTextRecursive(con, depth: 0, maxDepth: 8);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>递归查找第一个有文本的控件（滚动区内的描述文本）</summary>
    static string? FindFirstTextRecursive(UnrealEngine.UMG.UWidget widget, int depth, int maxDepth)
    {
        if (depth > maxDepth || widget == null || !widget.IsValidLowLevel()) return null;
        try
        {
            var deref = WidgetTreeDumper.Dereference(widget);
            if (deref != widget) return FindFirstTextRecursive(deref!, depth + 1, maxDepth);

            var cn = WkUtils.GetClassName(widget);
            if (cn is "TextBlock" or "GSScaleText" or "GSRichScaleText" or "RichTextBlock"
                or "GSInputRichTextBlock" or "UTextBlock")
            {
                var text = ReadTextReflect(widget);
                if (!string.IsNullOrEmpty(text)) return text;
            }

            if (widget is UnrealEngine.UMG.UPanelWidget panel)
            {
                var cc = panel.GetChildrenCount();
                for (int i = 0; i < cc; i++)
                {
                    var found = FindFirstTextRecursive(panel.GetChildAt(i), depth + 1, maxDepth);
                    if (!string.IsNullOrEmpty(found)) return found;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>反射读取文本控件内容</summary>
    static string? ReadTextReflect(UnrealEngine.UMG.UWidget widget)
    {
        try
        {
            var m = widget.GetType().GetMethod("GetText", Type.EmptyTypes);
            var s = m?.Invoke(widget, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
            var p = widget.GetType().GetProperty("Text");
            s = p?.GetValue(widget)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
        }
        catch { }
        return null;
    }
}
