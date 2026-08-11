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
    /// DropSpecial(17) 技能/物品习得展示弹窗（定身法教学实锤 2026-08-10 日志）。
    /// MDropMain(16)/Award(42) 掉落/获得展示（开宝箱/采集时成对激活，2026-08-11 日志实锤）。</summary>
    static readonly HashSet<EnPageID> _popupPages = new()
    {
        EnPageID.MDropMain,       // 16 掉落主界面（开宝箱/采集获得物品时激活）
        EnPageID.Award,           // 42 获得/奖励展示（与 MDropMain 成对激活）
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
    static long _lastViDiagTick;      // DropSpecial 视图诊断日志节流（5s 一次，2026-08-12 路径实测）
    /// <summary>最近激活的弹窗页 ID（Evt_UIActived 准确信号）。FindPopupPage 优先找它——
    /// 2026-08-12 修复：UIMDropMain/UIAward 常驻显示列表，遍历恒先命中它们，
    /// 真实弹窗（GuideNormal 教学引导等）永远排不上号读不到。</summary>
    static int? _lastActivatedId;

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (!_popupPages.Contains(pageId)) return;
        _lastActivatedId = (int)pageId;   // 记录最近激活（FindPopupPage 优先找它）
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
    /// 遍历所有显示中的页面（探针实锤：弹窗打开时 GetStackTopUIPage 返回 UIBattleMainCon）。
    /// 2026-08-12 修复：优先返回"最近激活"的弹窗页（事件通道的准确信号）——常驻页
    /// UIMDropMain/UIAward 恒在显示列表，按遍历顺序会抢在所有真实弹窗前面，导致读不到。</summary>
    static GSUIPage? FindPopupPage()
    {
        try
        {
            var mgr = GSG.UIMgr;
            if (mgr == null) return null;
            var pages = mgr.GetAllShowingPage();
            if (pages != null)
            {
                // 优先：最近激活的弹窗页（还在显示中才算）
                if (_lastActivatedId.HasValue)
                {
                    foreach (var p in pages)
                    {
                        if (p != null && p.PageID == _lastActivatedId.Value) return p;
                    }
                }
                // 兜底：遍历第一个弹窗页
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

            // 2.5) UIDropSpecial 特例：真实文本在视图（DropSpecial 字段 = VIDropSpecial）的 WidgetTree 里
            //      （2026-08-12 实测修正：视图字段 TxtName/TxtDetail 读的是占位符/上一物品残留——
            //      法术"赤潮"窗口实测读成"名字名字/每秒额外回复2点体力"，字段≠控件实际显示文本；
            //      控件树里的才是窗口真实文字：名字/类型/描述/确定按钮全在树里）
            if (topPage.GetType().Name == "UIDropSpecial")
            {
                try
                {
                    var vi = topPage.GetType().GetField("DropSpecial", flags)?.GetValue(topPage);
                    // 2026-08-12 诊断（路径待实测确认）：dump 视图字段 + 树节点，核对真实窗口文字
                    if (Environment.TickCount - _lastViDiagTick > 5000)
                    {
                        _lastViDiagTick = Environment.TickCount;
                        DumpViewDiag(vi);
                    }
                    if (vi is UnrealEngine.UMG.UUserWidget viw && viw.IsValidLowLevel())
                    {
                        var viRoot = WidgetTreeDumper.GetWidgetTreeRoot(viw);
                        if (viRoot != null && viRoot.IsValidLowLevel())
                            DumpTreeTexts(viRoot, 0, 14, parts, seen);
                    }
                }
                catch (Exception ex) { A11yLog.Warning($"[Popup] 视图树枚举异常: {ex.Message}"); }
            }

            // 2.7) 掉落/获得展示数据读取（2026-08-11 用户需求：拾取/开箱听到"获得XX"）。
            //      探针实锤：掉落展示（UIDropSpecial/UIMDropMain/UIAward）的物品信息在数据字段——
            //      CurItemID/CurItemNum（当前物品）、SpecialItemList/ItemList（多物品列表），
            //      不在控件树（树内文本为空）。激活瞬间数据可能未就绪 → 空文本走 ScheduleRetry 重试。
            // 2026-08-12：UIDropSpecial 的数据/文本在视图（DropSpecial 字段 = VIDropSpecial）上——
            //      页面实例读不到 CurItemID 时补读视图（拾取窗口实测：物品名占位"名字名字"，真名靠数据字段）。
            try
            {
                var pageName = topPage.GetType().Name;
                if (pageName is "UIDropSpecial" or "UIMDropMain")
                {
                    object? vi = pageName == "UIDropSpecial"
                        ? topPage.GetType().GetField("DropSpecial", flags)?.GetValue(topPage)
                        : null;
                    int curId = ReadIntField(topPage, flags, "CurItemID");
                    if (curId <= 0 && vi != null) curId = ReadIntField(vi, flags, "CurItemID");
                    if (curId > 0)
                    {
                        var nm = BagItemTracker.ResolveItemName(curId);
                        if (!string.IsNullOrEmpty(nm))
                        {
                            int num = ReadIntField(topPage, flags, "CurItemNum");
                            if (num <= 0 && vi != null) num = ReadIntField(vi, flags, "CurItemNum");
                            AddPart(parts, seen, num > 1 ? $"获得{nm}×{num}" : $"获得{nm}");
                        }
                    }
                    // 多物品列表（SpecialItemList）——页面实例读不到时补视图
                    var spList = EnumerateFieldList(topPage, flags, "SpecialItemList");
                    if (spList.Count == 0 && vi != null) spList = EnumerateFieldList(vi, flags, "SpecialItemList");
                    foreach (var e in spList)
                    {
                        int id = ReadIntField(e, flags, "ItemId");
                        if (id <= 0) id = ReadIntField(e, flags, "_ItemId");
                        if (id <= 0) id = ReadIntField(e, flags, "Id");
                        if (id > 0)
                        {
                            var nm = BagItemTracker.ResolveItemName(id);
                            if (!string.IsNullOrEmpty(nm)) AddPart(parts, seen, $"获得{nm}");
                        }
                    }
                }
                if (pageName == "UIAward")
                {
                    foreach (var e in EnumerateFieldList(topPage, flags, "ItemList"))
                    {
                        int id = ReadIntField(e, flags, "ItemId");
                        if (id <= 0) id = ReadIntField(e, flags, "_ItemId");
                        if (id <= 0) id = ReadIntField(e, flags, "Id");
                        if (id > 0)
                        {
                            var nm = BagItemTracker.ResolveItemName(id);
                            if (!string.IsNullOrEmpty(nm)) AddPart(parts, seen, $"获得{nm}");
                        }
                    }
                    // AwardData.AwardList（GSUIBiProp 包装，值可能是 List）——解包遍历
                    var award = topPage.GetType().GetField("AwardData", flags)?.GetValue(topPage);
                    var awardList = award?.GetType().GetField("AwardList", flags)?.GetValue(award);
                    var awardListVal = awardList?.GetType().GetProperty("Value")?.GetValue(awardList);
                    if (awardListVal is System.Collections.IEnumerable aen)
                    {
                        foreach (var e in aen)
                        {
                            int id = ReadIntField(e, flags, "ItemId");
                            if (id <= 0) id = ReadIntField(e, flags, "_ItemId");
                            if (id <= 0) id = ReadIntField(e, flags, "Id");
                            if (id > 0)
                            {
                                var nm = BagItemTracker.ResolveItemName(id);
                                if (!string.IsNullOrEmpty(nm)) AddPart(parts, seen, $"获得{nm}");
                            }
                        }
                    }
                }
            }
            catch { }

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
        if (IsPlaceholderPiece(c)) return;   // 2026-08-12：部件级占位符过滤（"名字名字"/"类型"等设计器占位，混在真实文本里也要滤掉）
        if (!seen.Add(c)) return;
        parts.Add(c);
    }

    /// <summary>设计器占位文本部件（不朗读）：控件默认文本/测试占位（2026-08-12 拾取窗口实锤：
    /// 物品名占位"名字名字"、类型占位"类型"、富文本测试"注音测试"）。</summary>
    static bool IsPlaceholderPiece(string c)
    {
        return c == "名字名字" || c == "类型" || c.Contains("注音测试")
            || c == "标题" || c == "引导文本";
    }

    /// <summary>WidgetTree 递归收集文本（穿透 UserWidget.WidgetTree），最多 14 层。</summary>
    static void DumpTreeTexts(UnrealEngine.UMG.UWidget w, int depth, int maxDepth, List<string> parts, HashSet<string> seen)    {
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

    /// <summary>诊断：dump UIDropSpecial 视图（DropSpecial 字段 = VIDropSpecial）的字段文本 + 树文本，
    /// 核对真实窗口文字路径（2026-08-12：字段读的是占位符/残留，树里才是真实文字，待实测确认）。</summary>
    static void DumpViewDiag(object? vi)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            A11yLog.Info($"[Popup] DropSpecial视图诊断: 视图类型={(vi != null ? vi.GetType().Name : "null")}");
            if (vi == null) return;
            // 1) 视图 UWidget 字段逐个读文本
            foreach (var f in vi.GetType().GetFields(flags))
            {
                object? v = null;
                try { v = f.GetValue(vi); } catch { continue; }
                if (v is not UnrealEngine.UMG.UWidget w || w == null || !w.IsValidLowLevel()) continue;
                var t = ReadWidgetText(w);
                A11yLog.Info($"[Popup] 视图字段 {f.Name} ({WkUtils.GetClassName(w)}): {(string.IsNullOrEmpty(t) ? "(空)" : t)}");
            }
            // 2) 视图控件树文本
            if (vi is UnrealEngine.UMG.UUserWidget viw && viw.IsValidLowLevel())
            {
                var root = WidgetTreeDumper.GetWidgetTreeRoot(viw);
                A11yLog.Info($"[Popup] 视图树根: {(root != null ? WkUtils.GetClassName(root) : "null")}");
                var parts = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                if (root != null) DumpTreeTexts(root, 0, 14, parts, seen);
                A11yLog.Info($"[Popup] 视图树文本: {(parts.Count > 0 ? string.Join(" | ", parts) : "(空)")}");
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[Popup] DumpViewDiag 异常: {ex.Message}"); }
    }

    /// <summary>反射读 Int32 字段（含 GSUIBiProp 包装解包）。</summary>
    static int ReadIntField(object? obj, System.Reflection.BindingFlags flags, string name)
    {
        if (obj == null) return 0;
        try
        {
            var f = obj.GetType().GetField(name, flags);
            var v = f?.GetValue(obj);
            if (v is int iv) return iv;
            if (v != null)
            {
                var p = v.GetType().GetProperty("Value");
                if (p?.GetValue(v) is int pv) return pv;
                var m = v.GetType().GetMethod("GetValue", Type.EmptyTypes);
                if (m?.Invoke(v, null) is int mv) return mv;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>枚举对象上的列表字段（字段值可能是 List 或 GSUIBiList 包装）。</summary>
    static List<object> EnumerateFieldList(object? obj, System.Reflection.BindingFlags flags, string name)
    {
        var result = new List<object>();
        if (obj == null) return result;
        try
        {
            var v = obj.GetType().GetField(name, flags)?.GetValue(obj);
            if (v is System.Collections.IEnumerable en && v is not string)
            {
                foreach (var e in en)
                {
                    if (e != null) result.Add(e);
                }
                return result;
            }
            // GSUIBiList`1 包装：取 Value/List/ItemList
            if (v != null)
            {
                foreach (var pn in new[] { "Value", "List", "ItemList" })
                {
                    var inner = v.GetType().GetProperty(pn)?.GetValue(v);
                    if (inner is System.Collections.IEnumerable ien && inner is not string)
                    {
                        foreach (var e in ien)
                        {
                            if (e != null) result.Add(e);
                        }
                        return result;
                    }
                }
            }
        }
        catch { }
        return result;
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

    /// <summary>清理富文本标签（&lt;IA&gt;xxx&lt;/&gt;、&lt;zhy id="ia" txt="..."&gt; 等，含属性）与多余空白（换行合并为空格）。
    /// 2026-08-12 修复：原正则不匹配带属性标签，拾取窗口朗读残留 &lt;zhy id="ia" txt="注音测试"&gt;。</summary>
    static string Clean(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</?[A-Za-z0-9_]+(\s+[^>]*)?>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }
}
