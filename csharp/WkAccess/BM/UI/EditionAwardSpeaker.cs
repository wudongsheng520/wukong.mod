using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 版本谢礼界面（BUI_EditionAward_C / EnPageID.EditionAward）格子物品朗读。
///
/// 背景（2026-08-07 反编译确认）：格子 = BI_TileView 动态条目（DSBagItem，与背包同款），
/// 但聚焦事件未触发播报（条目类名未注册提取器，且物品名只显示在详情面板）。
/// 游戏自己的 OnChangeActiveItem 回调 = DSRoleItem.ItemId → GetItemDesc(Name) → TxtItemNameRuby.SetText，
/// 即"选中物品变化 → 详情面板自动更新"——详情面板文本就是当前选中物品的权威显示。
///
/// 方案：页面激活期间独立高频定时器（120ms）轮询详情面板（TxtItemNameRuby + TxtTips），
/// 文本变化即播报。不依赖 SceneMonitor.OnTick（其 2s 周期太慢，曾导致 ~1s 播报延迟）。
/// 零焦点依赖，对条目类名免疫。
/// </summary>
public static class EditionAwardSpeaker
{
    /// <summary>选中物品变化时触发（A11yMod 层订阅朗读）</summary>
    public static event Action<string>? OnItemChanged;

    static bool _active;
    static string _lastName = "";
    static string _lastTips = "";
    static int _pollTick;
    const int PollIntervalMs = 120;   // 轮询间隔：格子快速移动时也能及时跟上（详情面板是游戏权威信号）

    static System.Threading.Timer? _timer;

    // 控件引用缓存（2026-08-27 性能优化，老师方案）：页面打开期间控件树稳定，
    // 控件引用直接缓存，不再每次 tick 全树递归搜索；页面重开/控件失效时重新查找。
    static GSUIPage? _cachedPage;
    static UnrealEngine.UMG.UWidget? _nameWidget;
    static UnrealEngine.UMG.UWidget? _tipsWidget;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.EditionAward) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听并释放定时器（mod 重载/卸载时调用）。</summary>
    public static void Stop()
    {
        _active = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>页面关闭 → 停监听并销毁定时器（2026-08-11：原实现只置 _active=false，
    /// 定时器每 120ms 继续向游戏线程投空任务整局空转；关闭即销毁，下次打开重建）。</summary>
    static void StopListening()
    {
        _active = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>外部轮询（SceneMonitor.OnTick 兜底调用，2s 周期太慢，仅作补启动）。</summary>
    public static void Poll()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null)
            {
                if (_active) StopListening();
                return;
            }

            // 兜底：事件通道未触发时，检测到页面直接启动（启动后由独立高频定时器接管）
            bool isEdition = (EnPageID)topPage.PageID == EnPageID.EditionAward;
            if (!_active && isEdition)
            {
                TryStart();
            }
            if (!_active) return;

            if (!isEdition)
            {
                StopListening();   // 页面已关闭：停止监听
                return;
            }

            PollOnce(topPage);
        }
        catch { }
    }

    /// <summary>独立高频轮询体（定时器线程 → 游戏线程）。</summary>
    static void PollOnce(GSUIPage topPage)
    {
        try
        {
            if (Environment.TickCount - _pollTick < PollIntervalMs) return;
            _pollTick = Environment.TickCount;

            // 页面实例变化（重开）→ 控件缓存失效重查
            if (!ReferenceEquals(_cachedPage, topPage))
            {
                _cachedPage = topPage;
                _nameWidget = null;
                _tipsWidget = null;
            }
            var name = ReadTextCached(topPage, "TxtItemNameRuby", ref _nameWidget);
            var tips = ReadTextCached(topPage, "TxtTips", ref _tipsWidget);
            // 兜底：按名找不到时，读树内第一个文本（物品名通常在详情面板最前）
            if (string.IsNullOrEmpty(name))
            {
                var root = topPage.GetRootBUIWidget() as UnrealEngine.UMG.UUserWidget;
                if (root != null && root.IsValidLowLevel())
                    name = FindFirstTextRecursive(root, 0, 12) ?? "";
            }
            if (name != _lastName || tips != _lastTips)
            {
                _lastName = name;
                _lastTips = tips;
                if (!string.IsNullOrEmpty(name))
                {
                    var text = string.IsNullOrEmpty(tips) ? name : $"{name}，{tips}";
                    A11yLog.Info($"[EditionAward] 选中物品: {text}");
                    OnItemChanged?.Invoke(text);
                }
            }
        }
        catch { }
    }

    /// <summary>按名读子控件文本（控件引用缓存：同页面同控件复用引用，不再全树递归；
    /// 页面切换/控件失效时重查，2026-08-27）。</summary>
    static string? ReadTextCached(GSUIPage page, string widgetName, ref UnrealEngine.UMG.UWidget? cached)
    {
        try
        {
            var w = cached;
            if (w == null || !w.IsValidLowLevel())
            {
                var root = page.GetRootBUIWidget() as UnrealEngine.UMG.UUserWidget;
                if (root == null || !root.IsValidLowLevel()) return null;
                w = WidgetTreeDumper.FindChildByName(root, widgetName);
                cached = w;   // 找不到缓存 null（下次重查）
            }
            if (w == null || !w.IsValidLowLevel()) return null;
            // GSScaleText/GSRichScaleText：GetText/Text 属性为空，需读 Content 字段
            return ReadTextReflect(w);
        }
        catch { return null; }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _lastName = "";
        _lastTips = "";
        A11yLog.Info("[EditionAward] 版本谢礼页面监听启动");
        // 独立高频定时器（120ms）：不依赖 SceneMonitor.OnTick 的 2s 周期，消除播报延迟
        if (_timer == null)
        {
            _timer = new System.Threading.Timer(_ =>
            {
                try
                {
                    FThreading.RunOnGameThread(() =>
                    {
                        if (!_active) return;
                        var topPage = GSG.UIMgr?.GetStackTopUIPage();
                        if (topPage == null) { StopListening(); return; }
                        if ((EnPageID)topPage.PageID != EnPageID.EditionAward)
                        {
                            StopListening();   // 页面已关闭：停止监听
                            return;
                        }
                        PollOnce(topPage);
                    });
                }
                catch { }
            }, null, PollIntervalMs, PollIntervalMs);
        }
    }

    /// <summary>递归查找第一个有文本的控件（含 GSRichScaleText 等反射读取）。</summary>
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
                var s = ReadTextReflect(widget);
                if (!string.IsNullOrEmpty(s)) return s;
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

    /// <summary>富文本 txt 属性匹配（预编译，2026-08-27）。</summary>
    static readonly System.Text.RegularExpressions.Regex _richTxtRe =
        new("txt=\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.Compiled);
    /// <summary>富文本标签剥离（预编译，2026-08-27）。</summary>
    static readonly System.Text.RegularExpressions.Regex _tagRe =
        new("<[^>]+>", System.Text.RegularExpressions.RegexOptions.Compiled);

    static string? ReadTextReflect(object txt)
    {
        try
        {
            var m = ReflectCache.Method(txt.GetType(), "GetText");
            var s = m?.Invoke(txt, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;

            var prop = ReflectCache.Prop(txt.GetType(), "Text");
            s = prop?.GetValue(txt)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;

            // GSScaleText/GSRichScaleText：文本在 Content 字段（FText，Content_TextCached）
            var cv = ReflectCache.FieldValue(txt, "Content");
            if (cv != null)
            {
                s = cv.ToString();
                if (!string.IsNullOrEmpty(s) && s != "None")
                {
                    // 富文本标记（GSRichScaleText）：<zhy id="ia" txt="实际文本">占位</> → 取 txt 属性值
                    var m2 = _richTxtRe.Match(s);
                    if (m2.Success && !string.IsNullOrEmpty(m2.Groups[1].Value))
                        return m2.Groups[1].Value;
                    // 剥掉所有 <...> 标记
                    var cleaned = _tagRe.Replace(s, "");
                    if (!string.IsNullOrEmpty(cleaned)) return cleaned;
                    return s;
                }
            }
        }
        catch { }
        return null;
    }
}
