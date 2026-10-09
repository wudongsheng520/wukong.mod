using CommB1;
using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 版本谢礼界面（<c>UIEditionAward</c> / BUI_EditionAward_C / EnPageID.EditionAward）格子物品朗读。
///
/// <para><b>2026-10-08 五改：删掉 120ms 轮询，改挂游戏自己的回调</b>（用户要求：这一页也不许轮询）。
/// 旧的 120ms 定时器 + 详情面板文本 diff + 2 秒兜底 Poll 全部删除，这一页现在**零定时器**。</para>
///
/// <para><b>"格子选中变了"这个事件游戏本来就有</b>（反编译 B1UI_GSE.Script.dll 的
/// <c>B1UI.GSUI/UIEditionAward.cs</c> 实锤）：
/// <c>OnUIPageConstructImpl</c>（:30）里
/// <c>BindValueToCustom(DataStore.ItemPanelDS.InnerActiveItem, OnChangeActiveItem)</c>（:41），
/// 于是格子焦点/选中变化 → <c>InnerActiveItem</c>（GSUIBiProp：值没真变就不回调）
/// → <c>UIEditionAward.OnChangeActiveItem(ChangeReason, DSRoleItem, DSRoleItem)</c>（:68）
/// → 顺手把详情面板 <c>TxtItemName</c>（TxtItemNameRuby）与 <c>TxtTips</c> 写好。</para>
///
/// <para>所以只挂这一个方法就是"格子焦点事件"，而且它是**写面板那一下**，postfix 里读面板
/// 一定读到的就是刚选中的那件——读的还是旧实现读的同一处文本（<c>物品名，版本提示</c>），
/// 所以播报内容不变，变的只是"什么时候读"：不再有 120ms 延迟、不再空转。
/// 页面构造/销毁另有钩子（<c>UIEditionAward.OnUIPageConstructImpl</c> ＋
/// <c>GSUIPage.OnUIPageDestruct</c> 带类型过滤），挂点在
/// <see cref="WkAccess.A11yMod.Patches.EditionAwardPatch"/>。</para>
///
/// <para>历史坑（为什么以前是轮询）：条目类名没注册提取器、物品名只显示在详情面板，
/// 焦点事件当时没找到，所以退成了"读面板文本 diff"。事件路读的是同一处文本，行为等价。</para>
/// </summary>
public static class EditionAwardSpeaker
{
    /// <summary>选中物品变化时触发（A11yMod 层订阅朗读；跟手一条路，不进被动队列）</summary>
    public static event Action<string>? OnItemChanged;

    /// <summary>当前页面实例（构造钩子写入，销毁钩子清掉；事件里再校验一次，防旧页面残留）。</summary>
    static UIEditionAward? _page;

    /// <summary>去重：游戏一次选中变化可能回调多次，同一段文本只念一次。</summary>
    static string _lastText = "";

    /// <summary>页面构造完成（<c>UIEditionAward.OnUIPageConstructImpl</c> postfix 调用）。</summary>
    public static void NotifyPageBuilt(UIEditionAward page)
    {
        try
        {
            if (page == null) return;
            _page = page;
            _lastText = "";
            A11yLog.Info("[EditionAward] 版本谢礼页面监听启动（事件驱动：挂格子选中回调，零轮询）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[EditionAward] 构造钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>页面销毁（<c>GSUIPage.OnUIPageDestruct</c> postfix 类型过滤后调用）。
    /// 清掉页面实例与去重记忆：下次打开是干净状态。</summary>
    public static void NotifyPageTornDown(UIEditionAward page)
    {
        try
        {
            if (!ReferenceEquals(_page, page)) return;
            _page = null;
            _lastText = "";
        }
        catch { }
    }

    /// <summary>格子选中变化（<c>UIEditionAward.OnChangeActiveItem</c> postfix）。
    /// 此刻游戏刚把 <c>TxtItemNameRuby</c>/<c>TxtTips</c> 写好，读到的就是这一件。</summary>
    public static void NotifyActiveItemChanged(UIEditionAward page, DSRoleItem? newValue)
    {
        try
        {
            if (page == null) return;
            // 兜底：构造钩子万一没跟上（比如热重载时页面已经开着），这里补登记并清去重
            if (!ReferenceEquals(_page, page))
            {
                _page = page;
                _lastText = "";
            }
            if (newValue == null) return;   // 选中被清空（页面收尾）不念

            var name = ReadFieldText(page, "TxtItemName");
            var tips = ReadFieldText(page, "TxtTips");
            if (string.IsNullOrEmpty(name))
            {
                // 兜底（沿用旧实现）：按名找不到时读树内第一个文本（物品名通常在详情面板最前）
                var root = page.GetRootBUIWidget() as UUserWidget;
                if (root != null && root.IsValidLowLevel())
                    name = FindFirstTextRecursive(root, 0, 12) ?? "";
            }
            if (string.IsNullOrEmpty(name)) return;

            var text = string.IsNullOrEmpty(tips) ? name : $"{name}，{tips}";
            if (text == _lastText) return;
            _lastText = text;
            A11yLog.Info($"[EditionAward] 选中物品: {text}");
            OnItemChanged?.Invoke(text);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[EditionAward] 选中变化处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>清状态（ModMain.DeInit / 热重载时调用）。</summary>
    public static void Stop()
    {
        _page = null;
        _lastText = "";
    }

    /// <summary>读页面自身同名字段（控件）里的文本。</summary>
    static string? ReadFieldText(GSUIPage page, string widgetName)
    {
        try
        {
            var w = ReflectCache.FieldValue(page, widgetName) as UWidget;
            if (w == null || !w.IsValidLowLevel()) return null;
            return ReadTextReflect(w);
        }
        catch { return null; }
    }

    /// <summary>递归查找第一个有文本的控件（含 GSRichScaleText 等反射读取）。</summary>
    static string? FindFirstTextRecursive(UWidget widget, int depth, int maxDepth)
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

            if (widget is UPanelWidget panel)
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
