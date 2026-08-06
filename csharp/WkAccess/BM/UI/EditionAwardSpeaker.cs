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

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.EditionAward) TryStart();
        else if (_active) _active = false;
    }

    /// <summary>停止监听并释放定时器（mod 重载/卸载时调用）。</summary>
    public static void Stop()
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
                if (_active) _active = false;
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
                // 页面已关闭：停止监听
                _active = false;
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

            var name = ReadText(topPage, "TxtItemNameRuby");
            var tips = ReadText(topPage, "TxtTips");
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
                        if (topPage == null) { _active = false; return; }
                        if ((EnPageID)topPage.PageID != EnPageID.EditionAward)
                        {
                            _active = false;   // 页面已关闭：停止监听
                            return;
                        }
                        PollOnce(topPage);
                    });
                }
                catch { }
            }, null, PollIntervalMs, PollIntervalMs);
        }
        // 启动诊断：打印页面结构与文本读取结果（一次性）
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage != null)
            {
                A11yLog.Info($"[EditionAward] 页面ID={(EnPageID)topPage.PageID}({(int)topPage.PageID}) 类={topPage.GetType().Name}");
                var root = topPage.GetRootBUIWidget() as UnrealEngine.UMG.UUserWidget;
                if (root != null && root.IsValidLowLevel())
                {
                    A11yLog.Info($"[EditionAward] RootWidget={WkUtils.GetClassName(root)}");
                    // 1) 按名找
                    var wName = WidgetTreeDumper.FindChildByName(root, "TxtItemNameRuby");
                    var wTips = WidgetTreeDumper.FindChildByName(root, "TxtTips");
                    A11yLog.Info($"[EditionAward] 按名查找: TxtItemNameRuby={(wName != null ? WkUtils.GetClassName(wName) : "未找到")} TxtTips={(wTips != null ? WkUtils.GetClassName(wTips) : "未找到")}");
                    // 2) 递归找第一个文本
                    var any = FindFirstTextRecursive(root, 0, 12);
                    A11yLog.Info($"[EditionAward] 树内首个文本='{any}'");
                    var name = ReadText(topPage, "TxtItemNameRuby");
                    var tips = ReadText(topPage, "TxtTips");
                    A11yLog.Info($"[EditionAward] 详情面板: name='{name}' tips='{tips}'");
                }
                else A11yLog.Info("[EditionAward] RootBUIWidget 为空");
            }
            else A11yLog.Info("[EditionAward] 顶层页面为空");
        }
        catch (Exception ex) { A11yLog.Info($"[EditionAward] 启动诊断异常: {ex.Message}"); }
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

    static string? ReadTextReflect(object txt)
    {
        try
        {
            var m = txt.GetType().GetMethod("GetText", Type.EmptyTypes);
            var s = m?.Invoke(txt, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;

            var prop = txt.GetType().GetProperty("Text");
            s = prop?.GetValue(txt)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;

            // GSScaleText/GSRichScaleText：文本在 Content 字段（FText，Content_TextCached）
            var content = txt.GetType().GetField("Content", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var cv = content?.GetValue(txt);
            if (cv != null)
            {
                s = cv.ToString();
                if (!string.IsNullOrEmpty(s) && s != "None")
                {
                    // 富文本标记（GSRichScaleText）：<zhy id="ia" txt="实际文本">占位</> → 取 txt 属性值
                    var m2 = System.Text.RegularExpressions.Regex.Match(s, "txt=\"([^\"]*)\"");
                    if (m2.Success && !string.IsNullOrEmpty(m2.Groups[1].Value))
                        return m2.Groups[1].Value;
                    // 剥掉所有 <...> 标记
                    var cleaned = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
                    if (!string.IsNullOrEmpty(cleaned)) return cleaned;
                    return s;
                }
            }
        }
        catch { }
        return null;
    }

    static string? ReadText(GSUIPage page, string widgetName)
    {
        try
        {
            var root = page.GetRootBUIWidget() as UnrealEngine.UMG.UUserWidget;
            if (root == null || !root.IsValidLowLevel()) return null;
            var w = WidgetTreeDumper.FindChildByName(root, widgetName);
            if (w == null || !w.IsValidLowLevel()) return null;
            // GSScaleText/GSRichScaleText：GetText/Text 属性为空，需读 Content 字段
            return ReadTextReflect(w);
        }
        catch { return null; }
    }
}
