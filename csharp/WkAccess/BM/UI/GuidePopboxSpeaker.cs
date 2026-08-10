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
        _announced = true;
        var text = BuildText();
        if (string.IsNullOrEmpty(text)) return;
        A11yLog.Info($"[GuidePopbox] 朗读: {text}");
        A11yTolk.Speak(text, interrupt: true);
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
