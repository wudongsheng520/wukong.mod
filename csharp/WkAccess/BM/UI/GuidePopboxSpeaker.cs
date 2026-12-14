using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 弹窗引导（BUI_GuidePopbox_C / PageID=67）朗读器（2026-08-10 新增）：
/// 页面激活时自动朗读弹窗内容：标题(TxtTitle) + 正文(TxtGuide) + 按键引导(TxtInputGuide，清理富文本标签)。
/// 读取路径：页面实例字段反射（探针实锤：GSUIUtil/WidgetTree 遍历对弹窗不可达，字段绑定可靠）。
/// 触发通道：SceneMonitor.OnEvtUIActived（即时）+ <b>游戏自己的
/// <c>UIGuidePopbox.UpdatePageContent()</c> 后置补丁</b>（2026-10-10 性能改造 §四.6·6.2：
/// 2 秒轮询已删，正文刚写完那一下就是通知时刻，晚绑定不用再等）。
/// </summary>
public static class GuidePopboxSpeaker
{
    /// <summary>上次朗读/尝试的文本（2026-08-12 与 PopupSpeaker 统一改为内容防重）：
    /// 内容没变不重读；空 = 无内容/未绑定。关页时由 <see cref="NotifyPageClosed"/> 复位，
    /// 保证"同一个引导弹窗再弹一次"还会念。</summary>
    static string? _lastSeenText;

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId != EnPageID.GuidePopbox) return;
        TryAnnounce(null);
    }

    /// <summary>页面关闭（SceneMonitor.OnEvtUIActived 的 active=false 分支调用）：清防重，
    /// 下次同一个弹窗（内容一模一样）还会念。</summary>
    public static void NotifyPageClosed(EnPageID pageId)
    {
        if (pageId == EnPageID.GuidePopbox) _lastSeenText = null;
    }

    /// <summary>正文刚写完（<c>UIGuidePopbox.UpdatePageContent</c> 后置补丁调用，见
    /// <c>A11yMod\Patches\UIGuidePopbox.cs</c>）：拿到的就是那个页面实例，不用再去找。</summary>
    public static void NotifyPageContentUpdated(GSUIPage? page) => TryAnnounce(page);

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

    static void TryAnnounce(GSUIPage? page)
    {
        var text = BuildText(page);
        if (string.IsNullOrEmpty(text))
        {
            // 页面在但字段全空（激活早于字段赋值）→ 不设防重；正文写完那一下会再来一次通知
            _lastSeenText = null;
            return;
        }

        // 内容未绑定：读到处设计器占位符（"标题"/"引导文本本本本"等）→ 不设防重，等正文写完那一下
        // 再来一次通知（2026-10-10 §四.6·6.2：原来那支 2 秒 Poll 已删，本类现在没有重试定时器，
        // 唯一的再入口是 UIInitSetting/UIGuidePopbox 那两处钩子与页面激活/关页事件）。
        if (IsPlaceholder(text))
        {
            _lastSeenText = null;
            return;
        }

        if (text == _lastSeenText) return;   // 内容没变 → 不重读（防同一条反复念）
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

    /// <summary>组装弹窗文本：标题 + 正文 + 按键引导（富文本标签清理）。
    /// <paramref name="page"/> 为 null 时自己去找（页面激活那一刻的那条路）。</summary>
    static string? BuildText(GSUIPage? page)
    {
        try
        {
            // 2026-08-12 修复：原 GetStackTopUIPage 在弹窗非栈顶时返回别的页面 → 读不到；
            // 与 PopupSpeaker 一致改用 GetAllShowingPage 查找
            var topPage = page ?? FindGuidePopbox();
            if (topPage == null) return null;

            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var title = ReadFieldText(topPage, flags, "TxtTitle");
            var guide = ReadFieldText(topPage, flags, "TxtGuide");
            var input = ReadFieldText(topPage, flags, "TxtInputGuide");

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(title)) parts.Add(Clean(title!));
            if (!string.IsNullOrEmpty(guide)) parts.Add(Clean(guide!));
            // 只有 TxtInputGuide 是 GSInputRichTextBlock（游戏把 InputAction 字段里的 IA/KB/GP 标记
            // 或裸写图标名画成当前设备的键图标）；TxtTitle / TxtGuide 是普通 TextBlock，不补键以免多念。
            if (!string.IsNullOrEmpty(input)) parts.Add(Clean(InputKeyDisplay.Resolve(input!)));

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

    /// <summary>清理富文本标签（含属性写法 &lt;zhy id="ia" txt="…"&gt; 与空名写法 &lt;/&gt;）与按键图标，
    /// 换行合并为空格。弹窗引导／教学横幅／确认弹窗共用这一份。
    /// 2026-08-12：原本只剥标签，按键图标名泄漏进朗读（"重棍蓄力"弹窗念成
    /// "…棍势。。B1HeavyAttack 按住蓄力积攒棍势"）。
    /// 2026-09-20：改治本，但当时代只看 &lt;IA&gt;/&lt;KB&gt;/&lt;GP&gt; 三种装饰器，且以为"全表只有这三种写法"。
    /// 2026-10-08：改口——官方引导文案里图标名**裸写的更多**（<c>IA_B1Sprint_GP,… 疾奔</c>、
    /// <c>B1CameraLock锁定敌人</c>），全部交给 <see cref="Locale.KeyNameLocale.ScrubInputIconNames"/>
    /// 一处处理（用户实机反馈："教学播报有莫名其妙的英文"，日志 <c>[GuideTip] 朗读: 教学：IA_B1Sprint_GP,…</c>）。</summary>
    internal static string Clean(string s)
    {
        s = Locale.KeyNameLocale.ScrubInputIconNames(s);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</?[A-Za-z0-9_]*(\s+[^>]*)?>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }
}
