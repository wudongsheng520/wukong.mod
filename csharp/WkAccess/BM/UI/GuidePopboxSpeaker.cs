using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 弹窗引导（BUI_GuidePopbox_C / PageID=67）朗读器（2026-08-10 新增）：
/// 页面激活时自动朗读弹窗内容：标题(TxtTitle) + 正文(TxtGuide) + 按键引导(TxtInputGuide，清理富文本标签)。
/// 读取路径：页面实例字段反射（探针实锤：GSUIUtil/WidgetTree 遍历对弹窗不可达，字段绑定可靠）。
/// 触发通道：SceneMonitor.OnEvtUIActived（即时）+ Poll（热重载兜底），与 LearnTalentAnnouncer 同款。
/// </summary>
public static class GuidePopboxSpeaker
{
    static bool _announced;
    /// <summary>占位重读计数：内容未绑定（读到处设计器占位符）时延迟重读，最多 4 次（~2s）后放弃。</summary>
    static int _retryCount;

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId != EnPageID.GuidePopbox) return;
        TryAnnounce();
    }

    /// <summary>轮询兜底（SceneMonitor.OnTick 调用）：热重载后已在页面时补播；离开后复位</summary>
    public static void Poll()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;
            if (topPage.GetType().Name == "UIGuidePopbox") TryAnnounce();
            else _announced = false;
        }
        catch { }
    }

    static void TryAnnounce()
    {
        if (_announced) return;
        var text = BuildText();
        if (string.IsNullOrEmpty(text)) return;

        // 内容未绑定：读到处设计器占位符（"标题"/"引导文本本本本"等）→ 延迟重读（2026-08-10 修复：
        // 页面激活事件触发早于内容绑定，直接播会读占位符+控件类名）
        if (IsPlaceholder(text))
        {
            ScheduleRetry();
            return;
        }

        _announced = true;
        _retryCount = 0;
        A11yLog.Info($"[GuidePopbox] 朗读: {text}");
        A11yTolk.Speak(text, interrupt: true);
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
            A11yLog.Info("[GuidePopbox] 重读超时放弃（内容未绑定）");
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
                    var top = GSG.UIMgr?.GetStackTopUIPage();
                    if (top != null && top.GetType().Name == "UIGuidePopbox")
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

    /// <summary>组装弹窗文本：标题 + 正文 + 按键引导（富文本标签清理）</summary>
    static string? BuildText()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            if (topPage.GetType().Name != "UIGuidePopbox") return null;

            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var title = ReadFieldText(topPage, flags, "TxtTitle");
            var guide = ReadFieldText(topPage, flags, "TxtGuide");
            var input = ReadFieldText(topPage, flags, "TxtInputGuide");

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(title)) parts.Add(Clean(title!));
            if (!string.IsNullOrEmpty(guide)) parts.Add(Clean(guide!));
            if (!string.IsNullOrEmpty(input)) parts.Add(Clean(input!));

            var text = string.Join("。", parts);
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    static string? ReadFieldText(object page, System.Reflection.BindingFlags flags, string name)
    {
        try
        {
            var v = page.GetType().GetField(name, flags)?.GetValue(page);
            if (v is UnrealEngine.UMG.UTextBlock tb) return tb.GetText()?.ToString();
            if (v is UnrealEngine.UMG.UWidget w)
            {
                var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
                var s = m?.Invoke(w, null)?.ToString();
                if (!string.IsNullOrEmpty(s)) return s;
            }
            // UE 对象（未读到文本）：ToString 是类名无意义，不返回（2026-08-10 修复：
            // 富文本控件未绑定时 GetText 为空，兜底曾把 UGSInputRichTextBlock 类名当文本播）
            if (v is UObject) return null;
            return v?.ToString();
        }
        catch { }
        return null;
    }

    /// <summary>清理富文本标签（&lt;IA&gt;xxx&lt;/&gt; 等）与多余空白（换行合并为空格）</summary>
    static string Clean(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</?[A-Za-z0-9_]*>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }
}
