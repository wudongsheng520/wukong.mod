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
            // 2026-08-12 修复：改用 FindGuidePopbox（GetAllShowingPage）——弹窗与掉落展示
            // 同时打开时栈顶可能是别的页面，原 GetStackTopUIPage 判断恒为"页面不在"，补播/复位全失效
            if (FindGuidePopbox() != null) TryAnnounce();
            else
            {
                _announced = false;
                _retryCount = 0;
            }
        }
        catch { }
    }

    /// <summary>查找正在显示的 UIGuidePopbox 页面实例。
    /// 2026-08-12 修复：原只查 GetStackTopUIPage——弹窗打开时栈顶不一定是它
    /// （掉落展示/其他弹窗可能压在栈顶），改用 GetAllShowingPage 遍历（与 PopupSpeaker 一致）。</summary>
    static GSUIPage? FindGuidePopbox()
    {
        try
        {
            var mgr = GSG.UIMgr;
            if (mgr == null) return null;
            var pages = mgr.GetAllShowingPage();
            if (pages != null)
            {
                foreach (var p in pages)
                {
                    if (p != null && p.GetType().Name == "UIGuidePopbox") return p;
                }
            }
            var top = mgr.GetStackTopUIPage();
            if (top != null && top.GetType().Name == "UIGuidePopbox") return top;
        }
        catch { }
        return null;
    }

    static void TryAnnounce()
    {
        if (_announced) return;
        var text = BuildText();
        if (string.IsNullOrEmpty(text))
        {
            // 页面在但字段全空（激活早于字段赋值）→ 延迟重读（2026-08-12：与 PopupSpeaker 一致，
            // 原逻辑直接放弃——内容晚绑定的弹窗永远读不到）
            ScheduleRetry();
            return;
        }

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
                    if (FindGuidePopbox() != null)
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
            // 2026-08-12 修复：原 GetStackTopUIPage 在弹窗非栈顶时返回别的页面 → 读不到；
            // 与 PopupSpeaker 一致改用 GetAllShowingPage 查找
            var topPage = FindGuidePopbox();
            if (topPage == null) return null;

            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var title = ReadFieldText(topPage, flags, "TxtTitle");
            var guide = ReadFieldText(topPage, flags, "TxtGuide");
            var input = ReadFieldText(topPage, flags, "TxtInputGuide");

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(title)) parts.Add(Clean(title!));
            if (!string.IsNullOrEmpty(guide)) parts.Add(Clean(guide!));
            if (!string.IsNullOrEmpty(input)) parts.Add(Clean(input!));

            // 2026-08-12：去尾部句号——正文常以"。"结尾，原 join 会读出"。。"
            var text = string.Join("。", parts.Select(p => p.TrimEnd('。')));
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

    /// <summary>清理富文本标签（&lt;IA&gt;xxx&lt;/&gt; 等）与多余空白（换行合并为空格）。
    /// 2026-08-12：追加剥离按键动作名（B1HeavyAttack 等 B1+动作名——输入引导富文本里
    /// 按键图标名泄漏进朗读，实测"重棍蓄力"弹窗读成"…棍势。。B1HeavyAttack 按住蓄力积攒棍势"）。</summary>
    static string Clean(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</?[A-Za-z0-9_]*>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\bB\d+[A-Za-z0-9]*\b", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }
}
