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
    /// <summary>上次朗读/尝试的文本（2026-08-12 与 PopupSpeaker 统一改为内容防重）：
    /// 内容没变不重读；空 = 无内容/未绑定（Poll 每 1s 持续重试直到绑定，不设防重——
    /// 原 500ms×4 重试预算超时即永久防重，内容晚绑定的弹窗显示后永远不读）。</summary>
    static string? _lastSeenText;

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
            else _lastSeenText = null;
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
        var text = BuildText();
        if (string.IsNullOrEmpty(text))
        {
            // 页面在但字段全空（激活早于字段赋值）→ 不设防重，Poll 每 1s 重试到绑定
            // （2026-08-12 与 PopupSpeaker 统一：原 500ms×4 超时后永久防重，晚绑定永远不读）
            _lastSeenText = null;
            return;
        }

        // 内容未绑定：读到处设计器占位符（"标题"/"引导文本本本本"等）→ 不设防重，Poll 重试
        if (IsPlaceholder(text))
        {
            _lastSeenText = null;
            return;
        }

        if (text == _lastSeenText) return;   // 内容没变 → 不重读（防轮询刷屏）
        _lastSeenText = text;
        A11yLog.Info($"[GuidePopbox] 朗读: {text}");
        SpeechHistory.Add(text);   // 复查记录（Ctrl+L）
        A11yTolk.Speak(text, interrupt: true);
    }

    /// <summary>占位文本特征：UMG 设计器默认占位（标题/引导文本本本本/Text Block/None）。</summary>
    static bool IsPlaceholder(string text)
    {
        return text.Contains("引导文本") || text.Contains("Text Block")
               || text.Contains("None") || text.Trim() == "标题";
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

    /// <summary>清理富文本标签与多余空白（换行合并为空格），并把按键图标装饰器翻成人话。
    /// 2026-08-12：追加剥离按键动作名（B1HeavyAttack 等 B1+动作名——输入引导富文本里
    /// 按键图标名泄漏进朗读，实测"重棍蓄力"弹窗读成"…棍势。。B1HeavyAttack 按住蓄力积攒棍势"）。
    /// 2026-09-20：改治本——游戏引导富文本 FUStGuideNodeDesc（pak 官方表全量核对）只有两种按键装饰器：
    ///   &lt;IA&gt;动作名&lt;/&gt;   = 按键图标（动作名是 B1XXX / GSUIStart 这类内部枚举，玩家看到的是图标）
    ///   &lt;KB&gt;W&lt;/&gt; / &lt;GP&gt;Gamepad_FaceButton_Right&lt;/&gt; = 键鼠/手柄的具体按键
    /// 原来只剥标签、再补刀 B1 系动作名，就漏了 GSUI 系：实测"修行·灵光点"弹窗读成
    /// "…灵光点不会随还魂散失。GSUIStart 打开修行参悟天赋"。现在 IA 整段删、KB/GP 翻成中文按键名。</summary>
    /// 2026-09-21：改 internal 供 GuideTipSpeaker（教学横幅朗读）复用同一套装饰器处理。</summary>
    internal static string Clean(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<IA>[A-Za-z0-9_, ]*</>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<KB>([^<>]*)</>",
                m => Locale.KeyNameLocale.TranslateInputKeyName(m.Groups[1].Value));
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<GP>([^<>]*)</>",
                m => Locale.KeyNameLocale.TranslateInputKeyName(m.Groups[1].Value));
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</?[A-Za-z0-9_]*>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\bB\d+[A-Za-z0-9]*\b", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }
}
