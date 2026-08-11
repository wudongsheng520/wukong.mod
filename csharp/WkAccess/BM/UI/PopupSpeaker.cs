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
    /// <summary>候选教学弹窗页面（画面停顿阻塞输入）。
    /// DropSpecial(17) 技能/物品习得展示弹窗（定身法教学实锤 2026-08-10 日志）。</summary>
    static readonly HashSet<EnPageID> _popupPages = new()
    {
        EnPageID.DropSpecial,     // 17 特殊掉落/习得展示（定身法教学弹窗）
        EnPageID.GuideNormal,     // 65 普通引导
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
    /// <summary>占位重读计数：内容未绑定（读到处设计器占位符）时延迟重读，最多 4 次（~2s）后放弃。</summary>
    static int _retryCount;
    static long _lastNoTextLogTick;   // "未读到文本"日志节流（10s 一次，2026-08-11 防轮询刷屏）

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
            var page = FindPopupPage();
            if (page != null) TryAnnounce();
            else
            {
                _announced = false;
                _retryCount = 0;   // 2026-08-11：离开时同时复位重试计数，防重试预算被上次弹窗耗尽
            }
        }
        catch { }
    }

    /// <summary>查找正在显示的教学弹窗页面实例。
    /// 2026-08-11 修复：DropSpecial 等弹窗不在页面栈（栈顶是战斗主界面），必须用 GetAllShowingPage
    /// 遍历所有显示中的页面（探针实锤：弹窗打开时 GetStackTopUIPage 返回 UIBattleMainCon）。</summary>
    static GSUIPage? FindPopupPage()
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
                    if (p == null) continue;
                    if (_popupPages.Contains((EnPageID)p.PageID)) return p;
                }
            }
            // 兜底：栈顶（普通弹窗在栈内的情况）
            var top = mgr.GetStackTopUIPage();
            if (top != null && _popupPages.Contains((EnPageID)top.PageID)) return top;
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
            // 页面打开但读不到文本：打日志便于排查页面结构（2026-08-10 DropSpecial 实锤：读不到）
            // 节流：弹窗存续期间 Poll 每 2s 重试，10s 内只打一条（2026-08-11）
            if (Environment.TickCount - _lastNoTextLogTick > 10000)
            {
                _lastNoTextLogTick = Environment.TickCount;
                var page = FindPopupPage();
                A11yLog.Info($"[Popup] 页面打开但未读到文本: {(page != null ? page.GetType().Name : "null")} (ID={(page != null ? page.PageID : -1)})");
            }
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
        A11yLog.Info($"[Popup] 朗读: {text}");
        A11yTolk.Speak(text, interrupt: true);
    }

    /// <summary>占位文本特征：UMG 设计器默认占位（标题/引导文本本本本/Text Block/None）。</summary>
    static bool IsPlaceholder(string text)
    {
        return text.Contains("引导文本") || text.Contains("Text Block")
               || text.Contains("None") || text.Trim() == "标题";
    }

    /// <summary>延迟重读：500ms × 最多 4 次，页面还在就重试；超时放弃防无限重试。
    /// 2026-08-11 修复：重读确认改用 FindPopupPage（DropSpecial 不在页面栈，原 GetStackTopUIPage
    /// 恒判"页面不在"→ 重试机制整体空转，只能靠 2s 轮询兜底）。</summary>
    static void ScheduleRetry()
    {
        if (_retryCount >= 4)
        {
            _announced = true;   // 超时放弃（内容始终未绑定）
            _retryCount = 0;
            A11yLog.Info("[Popup] 重读超时放弃（内容未绑定）");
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
                    if (FindPopupPage() != null)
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

    /// <summary>组装弹窗文本：① 按名字读常见字段 → ② 枚举 UWidget 字段兜底 → ③ WidgetTree 递归兜底（文本在深层容器时）。
    /// 清理富文本后拼接；去重（同文本只读一次）。</summary>
    static string? BuildText()
    {
        try
        {
            var topPage = FindPopupPage();
            if (topPage == null) return null;

            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var parts = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            // 1) 按常见命名读
            foreach (var fn in _fieldNames)
            {
                var t = ReadFieldText(topPage, flags, fn);
                if (!string.IsNullOrEmpty(t)) AddPart(parts, seen, t!);
            }

            // 2) 枚举所有 UWidget 字段读文本（跳过已读字段，防装饰文本刷屏限制长度）
            foreach (var f in topPage.GetType().GetFields(flags))
            {
                object? v = null;
                try { v = f.GetValue(topPage); } catch { continue; }
                if (v is not UnrealEngine.UMG.UWidget w || w == null || !w.IsValidLowLevel()) continue;
                var t = ReadWidgetText(w);
                if (string.IsNullOrEmpty(t)) continue;
                AddPart(parts, seen, t!);
            }

            // 2.5) UIDropSpecial 特例：教学弹窗文本在视图（DropSpecial 字段 = VIDropSpecial）的
            //      TxtName/TxtType/TxtDetail 里（探针实锤 2026-08-11：页面实例字段只有数据/容器，
            //      WidgetTree 也在视图内，页面根树为空）
            if (topPage.GetType().Name == "UIDropSpecial")
            {
                try
                {
                    var vi = topPage.GetType().GetField("DropSpecial", flags)?.GetValue(topPage);
                    if (vi != null)
                    {
                        AddPart(parts, seen, ReadFieldText(vi, flags, "TxtName") ?? "");
                        AddPart(parts, seen, ReadFieldText(vi, flags, "TxtType") ?? "");
                        AddPart(parts, seen, ReadFieldText(vi, flags, "TxtDetail") ?? "");
                    }
                }
                catch { }
            }

            // 3) WidgetTree 递归兜底：文本控件可能在页面深层容器里（探针实锤：页面实例字段多为
            //    UCanvasPanel 容器，文本在 WidgetTree 深层——DropSpecial 教学弹窗读不到就是这原因，2026-08-11）
            try
            {
                var root = topPage.GetRootBUIWidget();
                if (root != null && root.IsValidLowLevel())
                    DumpTreeTexts(root, 0, 14, parts, seen);
            }
            catch { }

            var text = string.Join("。", parts);
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    static void AddPart(List<string> parts, HashSet<string> seen, string t)
    {
        var c = Clean(t);
        if (string.IsNullOrEmpty(c) || c == "Text Block" || c == "None") return;
        if (!seen.Add(c)) return;
        parts.Add(c);
    }

    /// <summary>WidgetTree 递归收集文本（穿透 UserWidget.WidgetTree），最多 14 层。</summary>
    static void DumpTreeTexts(UnrealEngine.UMG.UWidget w, int depth, int maxDepth, List<string> parts, HashSet<string> seen)
    {
        if (w == null || !w.IsValidLowLevel() || depth > maxDepth) return;
        try
        {
            var t = ReadWidgetText(w);
            if (!string.IsNullOrEmpty(t)) AddPart(parts, seen, t!);

            if (w is UnrealEngine.UMG.UUserWidget uw)
            {
                var r = WidgetTreeDumper.GetWidgetTreeRoot(uw);
                if (r != null) DumpTreeTexts(r, depth + 1, maxDepth, parts, seen);
            }
            else if (w is UnrealEngine.UMG.UPanelWidget panel)
            {
                int n = panel.GetChildrenCount();
                for (int i = 0; i < n && i < 80; i++)
                    DumpTreeTexts(panel.GetChildAt(i), depth + 1, maxDepth, parts, seen);
            }
        }
        catch { }
    }

    static string? ReadFieldText(object page, System.Reflection.BindingFlags flags, string name)
    {
        try
        {
            var v = page.GetType().GetField(name, flags)?.GetValue(page);
            if (v is UnrealEngine.UMG.UTextBlock tb) return tb.GetText()?.ToString();
            if (v is UnrealEngine.UMG.UWidget w && w.IsValidLowLevel()) return ReadWidgetText(w);
            // UE 对象（未读到文本）：ToString 是类名无意义，不返回（2026-08-10 修复：防类名当文本播）
            if (v is UObject) return null;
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
