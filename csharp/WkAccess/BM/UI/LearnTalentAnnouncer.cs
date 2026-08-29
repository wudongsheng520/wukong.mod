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
    static int _retryCount;   // 占位重读计数（内容未绑定时延迟重读，最多 4 次，2026-08-11）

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
                _retryCount = 0;
            }
        }
        catch
        {
        }
    }

    /// <summary>2026-08-11 修复：原实现先置 _announced=true 再取文本——页面打开瞬间详情未绑定
    /// 时读空/占位符，本次朗读被永久吞掉（页内无重试）。改为先取文本：空/占位 → 延迟重读
    /// （500ms×4 次，参照 PopupSpeaker），读到真内容才置 _announced。</summary>
    static void TryAnnounce()
    {
        if (_announced) return;

        var text = BuildDetailText();
        if (string.IsNullOrEmpty(text) || IsPlaceholder(text))
        {
            ScheduleRetry();
            return;
        }

        _announced = true;
        _retryCount = 0;
        A11yLog.Info($"[LearnTalent] 详情: {text}");
        OnDetailReady?.Invoke(text);
    }

    /// <summary>占位文本特征：UMG 设计器默认占位（标题/引导文本本本本/Text Block/None）。</summary>
    static bool IsPlaceholder(string text)
    {
        return text.Contains("引导文本") || text.Contains("Text Block")
               || text.Contains("None") || text.Trim() == "标题";
    }

    /// <summary>延迟重读：500ms × 最多 4 次，页面还在就重试；超时放弃防无限重试。</summary>
    static void ScheduleRetry()
    {
        if (_retryCount >= 4)
        {
            _announced = true;   // 超时放弃（内容始终未绑定）
            _retryCount = 0;
            A11yLog.Info("[LearnTalent] 重读超时放弃（内容未绑定）");
            return;
        }
        _retryCount++;
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(500);
                FThreading.RunOnGameThread(() =>
                {
                    var topPage = GSG.UIMgr?.GetStackTopUIPage();
                    if (topPage != null && topPage.GetType().Name == "BUI_LearnTalent_C")
                        TryAnnounce();
                    else
                    {
                        _announced = false;   // 页面已关，复位等下次
                        _retryCount = 0;
                    }
                });
            }
            catch { }
        });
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
            // 描述剥富文本/输入动作 token（棍法描述漏 "B1HeavyAttack" 等英文，2026-08-15）
            string desc = B1WidgetResolvers.CleanRichText(ReadDescText(root)) ?? "";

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
