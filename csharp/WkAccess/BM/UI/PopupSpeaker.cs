using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 教学/技能习得弹窗朗读器（2026-08-10 新增）：
/// 覆盖 GuideNormal(65 普通引导，定身法教学弹窗实锤候选)/CommTipsBlock(40)/SimpleTips(50) 等
/// 阻塞式教学弹窗——画面停顿、挡住输入，文本如"定身法/法术/将手一指…/确定"。
/// 读取路径：页面实例字段反射——先按常见命名（TxtTitle/TxtDesc/TxtConfirm 等），
/// 再枚举 UWidget 字段兜底（不依赖具体命名），富文本标签清理。
/// 触发通道：SceneMonitor.OnEvtUIActived（即时）+ Poll（热重载兜底），与 GuidePopboxSpeaker 同款。
/// </summary>
public static class PopupSpeaker
{
    /// <summary>候选教学弹窗页面（画面停顿阻塞输入）。</summary>
    static readonly HashSet<EnPageID> _popupPages = new()
    {
        EnPageID.GuideNormal,     // 65 普通引导（定身法教学弹窗）
        EnPageID.CommTipsBlock,   // 40 阻塞式通用提示
        EnPageID.SimpleTips,      // 50 简单提示
    };

    /// <summary>常见文本字段名（按标题→类型→正文→按钮顺序）。</summary>
    static readonly string[] _fieldNames =
    {
        "TxtTitle", "TxtName", "TxtType", "TxtSubTitle",
        "TxtDesc", "TxtContent", "TxtTips", "TxtGuide", "TxtInputGuide",
        "TxtConfirm", "TxtBtnName",
    };

    static bool _announced;

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (!_popupPages.Contains(pageId)) return;
        TryAnnounce();
    }

    /// <summary>轮询兜底（SceneMonitor.OnTick 调用）：热重载后已在页面时补播；离开后复位。</summary>
    public static void Poll()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;
            if (_popupPages.Contains((EnPageID)topPage.PageID)) TryAnnounce();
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
        A11yLog.Info($"[Popup] 朗读: {text}");
        A11yTolk.Speak(text, interrupt: true);
    }

    /// <summary>组装弹窗文本：按名字读常见字段 → 枚举 UWidget 字段兜底 → 清理富文本拼接。</summary>
    static string? BuildText()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            if (!_popupPages.Contains((EnPageID)topPage.PageID)) return null;

            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var parts = new List<string>();
            var read = new HashSet<string>(StringComparer.Ordinal);

            // 1) 按常见命名读
            foreach (var fn in _fieldNames)
            {
                var t = ReadFieldText(topPage, flags, fn);
                if (!string.IsNullOrEmpty(t) && read.Add(fn)) parts.Add(Clean(t!));
            }

            // 2) 兜底：枚举所有 UWidget 字段读文本（跳过已读字段，防装饰文本刷屏限制长度）
            foreach (var f in topPage.GetType().GetFields(flags))
            {
                if (read.Contains(f.Name)) continue;
                object? v = null;
                try { v = f.GetValue(topPage); } catch { continue; }
                if (v is not UnrealEngine.UMG.UWidget w || w == null || !w.IsValidLowLevel()) continue;
                var t = ReadWidgetText(w);
                if (string.IsNullOrEmpty(t) || t == "None" || t == "Text Block") continue;
                read.Add(f.Name);
                parts.Add(Clean(t!));
            }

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
            if (v is UnrealEngine.UMG.UWidget w && w.IsValidLowLevel()) return ReadWidgetText(w);
            return v?.ToString();
        }
        catch { }
        return null;
    }

    static string? ReadWidgetText(UnrealEngine.UMG.UWidget w)
    {
        try
        {
            if (w is UnrealEngine.UMG.UTextBlock tb)
            {
                var s = tb.GetText()?.ToString();
                if (!string.IsNullOrEmpty(s) && s != "Text Block") return s;
            }
            var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
            var t = m?.Invoke(w, null)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t;
            var p = w.GetType().GetProperty("Text");
            t = p?.GetValue(w)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t;
            // GSScaleText/GSRichScaleText：GetText/Text 属性为空，内容在 Content 字段
            var f = w.GetType().GetField("Content",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance);
            var cv = f?.GetValue(w);
            t = cv?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "None") return t;
        }
        catch { }
        return null;
    }

    /// <summary>清理富文本标签（&lt;IA&gt;xxx&lt;/&gt; 等）与多余空白（换行合并为空格）。</summary>
    static string Clean(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</?[A-Za-z0-9_]*>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }
}
