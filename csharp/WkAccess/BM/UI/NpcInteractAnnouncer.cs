using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 申猴 NPC 页面朗读（2026-08-13 探针实锤）：
/// - UINpcInteract (ID=51) 申猴菜单：TxtNpcName="申猴"，项类 BI_ShrineMenuParent/Child_C
/// - UIHuluStrength (ID=75) 葫芦升阶 / UIWineStrength (ID=76) 酒品升阶：
///   ConfigTxtDesc 页面说明，格子 BI_GearItem_Forge_C，详情 BI_HuluDetail_C / BI_WineDetail_C
/// - UISoakingMain (ID=41) 泡制：TxtTitle_Main="更换仙酿，放入泡酒物"，
///   仙酿描述 BI_WineDescItem_V2_C，泡酒物槽 BI_MaterialListItem_V2_C
///
/// 职责：页面打开播报（抢在首个聚焦控件之前出声）+ 打开瞬间的首聚焦静默
/// （先播页面名再播格子/菜单项，2026-08-13 同 ShopAnnouncer 静默基线理念）。
/// </summary>
public static class NpcInteractAnnouncer
{
    /// <summary>页面打开播报（A11yMod 层订阅朗读）</summary>
    public static event Action<string>? OnAnnounce;

    static string? _lastPageClass;
    static int _pollTick;
    static long _eatUntil;          // 首聚焦静默窗口终点（TickCount）
    static string _eatPrefix = "";  // 窗口内静默的聚焦控件类前缀
    const int PollIntervalMs = 250;
    const int EatWindowMs = 800;    // 页面打开后首个聚焦静默窗口

    /// <summary>外部轮询（SceneMonitor.OnTick 调用）。</summary>
    public static void Poll()
    {
        try
        {
            if (Environment.TickCount - _pollTick < PollIntervalMs) return;
            _pollTick = Environment.TickCount;

            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top == null) return;
            var cn = top.GetType().Name;

            if (cn != "UINpcInteract" && cn != "UIHuluStrength" && cn != "UIWineStrength" && cn != "UISoakingMain")
            {
                _lastPageClass = null;
                return;
            }
            if (cn == _lastPageClass) return;
            _lastPageClass = cn;

            var text = BuildOpenText(top);
            if (string.IsNullOrEmpty(text)) return;

            // 打开瞬间游戏的默认聚焦（菜单首项/首格子）会被静默，页面名先出声
            SetEatWindow(cn);
            A11yLog.Info($"[NpcInteractAnnouncer] 页面打开: {text}");
            OnAnnounce?.Invoke(text!);
        }
        catch { }
    }

    /// <summary>
    /// 首聚焦静默（UIFocusBuffer 调用）：页面打开窗口内吞掉默认聚焦控件，
    /// 先播页面名，用户开始移动焦点后正常播报。
    /// </summary>
    public static bool EatNextFocus(string className)
    {
        if (Environment.TickCount >= _eatUntil) return false;
        return className.StartsWith(_eatPrefix, StringComparison.Ordinal);
    }

    /// <summary>升阶页/泡制页 Y 键详情。
    /// 升阶页：详情面板（BI_HuluDetail_C / BI_WineDetail_C）树内全部文本；
    /// 泡制页：无详情面板，读当前仙酿描述项（BI_WineDescItem_V2 前缀，跟随选中更新），
    /// tracker 当前泡酒物兜底（2026-08-14）。</summary>
    public static string? GetCurrentDetailText()
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top == null) return null;
            var cn = top.GetType().Name;
            if (cn == "UISoakingMain") return ReadSoakingDetail(top);
            string? target = cn == "UIHuluStrength" ? "BI_HuluDetail"
                           : cn == "UIWineStrength" ? "BI_WineDetail" : null;
            if (target == null) return null;

            UWidget? root = null;
            try { root = top.GetRootBUIWidget() as UWidget; } catch { }
            if (root == null) return null;

            var found = WidgetTreeDumper.FindChildByName(root, target);
            if (!(found is UUserWidget detail)) return null;
            var inner = WidgetTreeDumper.GetWidgetTreeRoot(detail);
            if (inner == null) return null;

            var parts = new List<string>();
            CollectTexts(inner, parts, 0);
            if (parts.Count == 0) return null;
            return string.Join("。", parts);
        }
        catch { return null; }
    }

    /// <summary>
    /// 泡制页 Y 键详情：优先读当前仙酿描述项（页面权威显示，跟随选中更新）；
    /// 无面板内容时读 tracker 当前泡酒物（名字+描述）。
    /// </summary>
    static string? ReadSoakingDetail(GSUIPage top)
    {
        // 方案 1：仙酿描述项面板文本（与商店读 BI_ItemDetail 同思路）
        try
        {
            UWidget? root = null;
            try { root = top.GetRootBUIWidget() as UWidget; } catch { }
            if (root != null)
            {
                var found = FindChildByPrefix(root, "BI_WineDescItem_V2");
                if (found != null)
                {
                    var inner = found is UUserWidget uw
                        ? WidgetTreeDumper.GetWidgetTreeRoot(uw) ?? found
                        : found;
                    var parts = new List<string>();
                    CollectTexts(inner, parts, 0);
                    if (parts.Count > 0) return string.Join("。", parts);
                }
            }
        }
        catch { }

        // 方案 2：tracker 当前泡酒物（聚焦槽位时由提取器记录）
        try
        {
            var name = BagItemTracker.ResolveCurrentName();
            if (string.IsNullOrEmpty(name)) return null;
            var desc = BagItemTracker.ResolveCurrentDescription();
            return string.IsNullOrEmpty(desc) ? name : $"{name}。{desc}";
        }
        catch { }
        return null;
    }

    /// <summary>在控件树中按名称前缀查找控件（实例名带序号时精确匹配失效，2026-08-14）。</summary>
    static UWidget? FindChildByPrefix(UWidget? root, string prefix)
    {
        if (root == null || !root.IsValidLowLevel()) return null;
        var deref = WidgetTreeDumper.Dereference(root);
        if (deref != root) return FindChildByPrefix(deref, prefix);
        if (root.GetFName().ToString().StartsWith(prefix, StringComparison.Ordinal)) return root;
        if (root is UPanelWidget panel)
        {
            var n = panel.GetChildrenCount();
            for (int i = 0; i < n; i++)
            {
                var found = FindChildByPrefix(panel.GetChildAt(i), prefix);
                if (found != null) return found;
            }
        }
        return null;
    }

    /// <summary>打开播报文本（页面根静态文本控件，探针实锤控件名）。</summary>
    static string? BuildOpenText(GSUIPage top)
    {
        try
        {
            UWidget? root = null;
            try { root = top.GetRootBUIWidget() as UWidget; } catch { }
            if (root == null) return null;

            var cn = top.GetType().Name;
            string? title = null, desc = null;
            switch (cn)
            {
                case "UINpcInteract":
                    title = FindText(root, "TxtNpcName");        // "申猴"
                    return !string.IsNullOrEmpty(title) ? title : "申猴";
                case "UIHuluStrength":
                    title = "葫芦升阶";
                    desc = FindText(root, "ConfigTxtDesc");      // "提升已有葫芦的品阶"
                    break;
                case "UIWineStrength":
                    title = "酒品升阶";
                    desc = FindText(root, "ConfigTxtDesc");      // "在酒中放入三冬虫，增加回复功效"
                    break;
                case "UISoakingMain":
                    title = "泡制";
                    desc = FindText(root, "TxtTitle_Main");      // "更换仙酿，放入泡酒物"
                    break;
            }
            if (!string.IsNullOrEmpty(desc)) return $"{title}，{desc}";
            return title;
        }
        catch { return null; }
    }

    /// <summary>设置首聚焦静默窗口（按页面类型定吞哪个控件类）。</summary>
    static void SetEatWindow(string cn)
    {
        _eatUntil = Environment.TickCount + EatWindowMs;
        _eatPrefix = cn switch
        {
            "UINpcInteract"  => "BI_ShrineMenu",
            "UIHuluStrength" => "BI_GearItem_Forge",
            "UIWineStrength" => "BI_GearItem_Forge",
            "UISoakingMain"  => "BI_MaterialListItem",   // 泡酒物槽（仙酿描述项也一并静默，双触发）
            _ => "",
        };
    }

    /// <summary>在控件树中按名查找文本控件内容（富文本剥标记）。</summary>
    static string? FindText(UWidget root, string childName)
    {
        try
        {
            var w = WidgetTreeDumper.FindChildByName(root, childName);
            if (w == null || !w.IsValidLowLevel()) return null;
            var s = ReadWidgetTextValue(w);
            if (string.IsNullOrEmpty(s)) return null;
            return CleanRichText(s);
        }
        catch { return null; }
    }

    /// <summary>反射读取文本控件内容（GetText 方法 / Text 属性 / Content 字段）。</summary>
    static string? ReadWidgetTextValue(object w)
    {
        try
        {
            var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
            var s = m?.Invoke(w, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
            var p = w.GetType().GetProperty("Text");
            s = p?.GetValue(w)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
        }
        catch { }
        return null;
    }

    /// <summary>富文本清理：取 txt="..." 属性，剥掉 <...> 标记（同 ShopAnnouncer）。</summary>
    static string CleanRichText(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s, "txt=\"([^\"]*)\"");
        if (m.Success && !string.IsNullOrEmpty(m.Groups[1].Value))
            return m.Groups[1].Value;
        var cleaned = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
        return !string.IsNullOrEmpty(cleaned) ? cleaned : s;
    }

    /// <summary>递归收集树内全部文本（详情面板 Y 键用，深度/条数受限防刷屏）。</summary>
    static void CollectTexts(UWidget? node, List<string> parts, int depth)
    {
        if (node == null || !node.IsValidLowLevel() || depth > 8 || parts.Count >= 10) return;
        try
        {
            var s = ReadWidgetTextValue(node);
            if (!string.IsNullOrEmpty(s))
            {
                var c = CleanRichText(s);
                if (!string.IsNullOrEmpty(c)) parts.Add(c);
            }
        }
        catch { }
        if (node is UPanelWidget panel)
        {
            var n = panel.GetChildrenCount();
            for (int i = 0; i < n; i++)
            {
                try { CollectTexts(panel.GetChildAt(i), parts, depth + 1); }
                catch { }
            }
        }
    }
}
