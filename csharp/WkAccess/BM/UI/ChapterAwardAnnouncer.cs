using System.Threading;
using System.Threading.Tasks;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 通关结算/章节奖励页（UIChapterAward / EnPageID.ChapterAward=53）朗读。
///
/// 2026-08-14 摸底（反编译 B1UI_GSE.Script.dll 实锤 + 用户 OCR）：
/// - 页面 UIChapterAward，DataStore=DSChapterAward，内部有分页（DSChapterAward.Page）：
///   摘要页（章节名/等级/经验/灵光点/灵蕴）与奖励物品页（格子 + 详情面板）。
/// - 摘要字段：TxtPreChapterName("第一回")/TxtChapterName("火照黑云")/TxtLevel/TxtNumExp/
///   TxtNumSP/TxtNumResource；数据 store 有最终值 NewLvExpAnim(Lv,Exp)/AddExp/TalentPoint/Spirit。
/// - 奖励物品：格子 = VIBagItem&lt;DSRoleItem&gt; 网格（GSUIView.UpdateGrid），聚焦时
///   OnChangeFocusItem → SetFocusItem → 详情面板 TxtItemName(名)/TxtItemQuality(品质)/TxtItemDetail(描述)。
///   格子聚焦不走注册 extractor（GSUI 自定义网格无 CurEntryItemObj 链路），改读详情面板文本。
///
/// 播报策略：打开页延迟 1.5s 播摘要（等数字动画滚完）；之后 200ms 轮询详情面板 TxtItemName，
/// 变化即播"获得XX，品质"（覆盖格子导航，弥补格子聚焦不读的问题）。
/// </summary>
public static class ChapterAwardAnnouncer
{
    /// <summary>通关结算播报触发（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static string? _lastItemName;   // 详情面板当前物品名（变化触发播报）
    static bool _endAnnounced;      // 结束页"且听下回分解"提示是否已播（防重）
    static Timer? _timer;

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.ChapterAward) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听（mod 重载/卸载时调用）。</summary>
    public static void Stop()
    {
        _active = false;
        DisposeTimer();
    }

    static void StopListening()
    {
        _active = false;
        DisposeTimer();
    }

    static void DisposeTimer()
    {
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>外部轮询（SceneMonitor.OnTick 兜底调用，热重载后事件通道缺失时补启动）。</summary>
    public static void Poll()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) { if (_active) StopListening(); return; }
            bool isChapter = topPage.GetType().Name == "UIChapterAward";
            if (!_active && isChapter) TryStart();
            if (!_active) return;
            if (!isChapter) StopListening();
        }
        catch { }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _lastItemName = null;
        _endAnnounced = false;
        A11yLog.Info("[ChapterAward] 通关结算页监听启动");

        // 延迟 1.5s 播摘要（章节名即时、等级/经验有 ~0.75s 数字动画，等滚完读最终值），
        // 摘要播完再启动物品轮询（避免两者抢播）。期间页面关闭则 _active=false 静默放弃。
        Task.Run(async () =>
        {
            await Task.Delay(1500);
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    if (!_active) return;
                    var top = GSG.UIMgr?.GetStackTopUIPage();
                    if (top == null || top.GetType().Name != "UIChapterAward") return;
                    // 摘要只在仍停留在摘要页（Page<3）时播：热重载时用户可能已在物品/结束页，
                    // 此时播摘要会与结束提示/物品互相打断抢播（2026-08-15 修复）。
                    int pageIdx = ReadBiPropInt(ReadField(ReadField(top, "DataStore"), "Page")) ?? 0;
                    if (pageIdx < 3)
                    {
                        var text = BuildSummaryText(top);
                        if (!string.IsNullOrEmpty(text))
                        {
                            A11yLog.Info($"[ChapterAward] 播报: {text}");
                            OnAnnounce?.Invoke(text!);
                        }
                    }
                    StartItemPolling();
                }
                catch { }
            });
        });
    }

    /// <summary>奖励物品轮询（摘要播完后启动）：读详情面板 TxtItemName，变化即播。</summary>
    static void StartItemPolling()
    {
        if (!_active || _timer != null) return;
        _timer = new Timer(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        if (!_active) { DisposeTimer(); return; }
                        var top = GSG.UIMgr?.GetStackTopUIPage();
                        if (top == null || top.GetType().Name != "UIChapterAward") { StopListening(); return; }
                        PollItem(top);
                    }
                    catch { }
                });
            }
            catch { }
        }, null, 200, 200);
    }

    static void PollItem(GSUIPage page)
    {
        try
        {
            // 结束页检测（Page>=4）：奖励物品页之后的"本章结束"页，播提示引导盲人玩家
            // 打开行囊查看获得的物品（2026-08-15：结算流程最后一页，F1 实测"确认；查看行囊；且听下回分解"）。
            var ds = ReadField(page, "DataStore");
            int pageIdx = ReadBiPropInt(ReadField(ds, "Page")) ?? 0;
            if (pageIdx >= 4)
            {
                if (!_endAnnounced)
                {
                    _endAnnounced = true;
                    var endText = "本章结束，且听下回分解。可以打开行囊查看获得的物品。按Y键进入下一章。";
                    A11yLog.Info($"[ChapterAward] 结束提示: {endText}");
                    OnAnnounce?.Invoke(endText);
                }
                return;   // 结束页始终跳过物品读取（防残留物品名"获得妖核"抢播，2026-08-15 修复）
            }

            var name = Clean(ReadFieldText(page, "TxtItemName"));
            if (string.IsNullOrEmpty(name))
            {
                // 无物品（回到摘要页/列表未加载）→ 复位基线
                _lastItemName = null;
                return;
            }
            if (name == _lastItemName) return;
            _lastItemName = name;

            var quality = Clean(ReadFieldText(page, "TxtItemQuality"));
            var text = string.IsNullOrEmpty(quality) ? $"获得{name}" : $"获得{name}，{quality}";
            A11yLog.Info($"[ChapterAward] 物品: {text}");
            OnAnnounce?.Invoke(text);
        }
        catch { }
    }

    /// <summary>是否当前正在通关结算页（用页面类型判断，非 IsPageOpen——该页不走
    /// Evt_UIActived 事件，SetPageActive 从未触发，IsPageOpen 恒 false）。</summary>
    public static bool IsCurrentPage()
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            return top != null && top.GetType().Name == "UIChapterAward";
        }
        catch { return false; }
    }

    /// <summary>Y 键：奖励物品页当前物品完整描述（名字/品质/数量/描述）。
    /// 读详情面板 TxtItemName/TxtItemQuality/TxtItemDetail + 数据 store FocusItem.Num 数量。</summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top == null || top.GetType().Name != "UIChapterAward") return null;

            var name = Clean(ReadFieldText(top, "TxtItemName"));
            if (string.IsNullOrEmpty(name)) return null;

            var head = new List<string> { name! };
            var quality = Clean(ReadFieldText(top, "TxtItemQuality"));
            if (!string.IsNullOrEmpty(quality)) head.Add(quality!);

            int num = ReadFocusItemNum(top);
            if (num > 1) head.Add($"{num}个");

            var desc = Clean(ReadFieldText(top, "TxtItemDetail"));
            var headText = string.Join("，", head);
            return string.IsNullOrEmpty(desc) ? headText : $"{headText}。{desc}";
        }
        catch { return null; }
    }

    /// <summary>当前聚焦奖励物品数量：DSChapterAward.FocusItem(GSUIBiProp&lt;DSRoleItem&gt;).Value.Num。</summary>
    static int ReadFocusItemNum(GSUIPage page)
    {
        try
        {
            var ds = ReadField(page, "DataStore");
            var focus = ReadField(ds, "FocusItem");
            var item = focus?.GetType().GetProperty("Value")?.GetValue(focus);
            if (item == null) return 0;
            var p = item.GetType().GetProperty("Num");
            return p?.GetValue(item) is int num ? num : 0;
        }
        catch { return 0; }
    }

    /// <summary>组装摘要文本：章节名 + 等级 + 经验 + 灵光点 + 灵蕴。</summary>
    static string? BuildSummaryText(GSUIPage page)
    {
        try
        {
            var parts = new List<string>();

            // 章节名（widget 即时填充）
            var pre = Clean(ReadFieldText(page, "TxtPreChapterName"));
            var chapterName = Clean(ReadFieldText(page, "TxtChapterName"));
            var chapter = JoinNonEmpty(" ", pre, chapterName);
            if (!string.IsNullOrEmpty(chapter)) parts.Add(chapter);

            // 数据 store（最终值，动画期间 widget 显示旧/中间值）
            var ds = ReadField(page, "DataStore");

            // 等级：数据 NewLvExpAnim.Lv 优先，widget TxtLevel 兜底
            int level = ReadLvFromData(ds);
            if (level <= 0)
                int.TryParse(Clean(ReadFieldText(page, "TxtLevel")), out level);
            if (level > 0) parts.Add($"等级 {level}");

            // 经验：数据 AddExp 优先，widget TxtNumExp 兜底（剥 "+" 前缀）
            int addExp = ReadBiPropInt(ReadField(ds, "AddExp")) ?? 0;
            if (addExp <= 0)
                int.TryParse(Clean(ReadFieldText(page, "TxtNumExp"))?.TrimStart('+', '＋'), out addExp);
            if (addExp > 0) parts.Add($"获得经验 {addExp}");

            // 灵光点（widget 直接填充=本次获得值）
            var sp = Clean(ReadFieldText(page, "TxtNumSP"));
            if (!string.IsNullOrEmpty(sp) && sp != "0") parts.Add($"灵光点 {sp}");

            // 灵蕴（widget 直接填充=本次获得值）
            var res = Clean(ReadFieldText(page, "TxtNumResource"));
            if (!string.IsNullOrEmpty(res) && res != "0") parts.Add($"灵蕴 {res}");

            if (parts.Count == 0) return null;
            return "通关结算。" + string.Join("。", parts);
        }
        catch { return null; }
    }

    /// <summary>数据 store 最终等级：NewLvExpAnim(GSUIBiProp&lt;LvExpAnimParam&gt;).Value.Lv。</summary>
    static int ReadLvFromData(object? ds)
    {
        try
        {
            var lvAnim = ReadField(ds, "NewLvExpAnim");
            var param = lvAnim?.GetType().GetProperty("Value")?.GetValue(lvAnim);
            return ReadIntField(param, "Lv");
        }
        catch { return 0; }
    }

    static string JoinNonEmpty(string sep, params string?[] vals)
        => string.Join(sep, vals.Where(v => !string.IsNullOrEmpty(v)));

    // ── 反射工具 ──

    static object? ReadField(object? obj, string name)
    {
        try { return obj?.GetType().GetField(name, _flags)?.GetValue(obj); }
        catch { return null; }
    }

    /// <summary>读页面实例上的 UTextBlock 字段文本。</summary>
    static string? ReadFieldText(object owner, string name)
    {
        try
        {
            var v = owner.GetType().GetField(name, _flags)?.GetValue(owner);
            if (v is UnrealEngine.UMG.UTextBlock tb) return tb.GetText()?.ToString();
            if (v is UnrealEngine.UMG.UWidget w && w.IsValidLowLevel())
            {
                var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
                var t = m?.Invoke(w, null)?.ToString();
                if (!string.IsNullOrEmpty(t)) return t;
            }
            return null;
        }
        catch { return null; }
    }

    /// <summary>GSUIBiProp&lt;int&gt; 包装取值（Value 属性 → MValue 字段）。</summary>
    static int? ReadBiPropInt(object? prop)
    {
        if (prop == null) return null;
        try
        {
            object? v = null;
            var p = prop.GetType().GetProperty("Value");
            if (p != null) { try { v = p.GetValue(prop); } catch { } }
            if (v == null)
            {
                var f = prop.GetType().GetField("MValue", _flags);
                if (f != null) { try { v = f.GetValue(prop); } catch { } }
            }
            if (v is int i) return i;
            return null;
        }
        catch { return null; }
    }

    /// <summary>读字段/属性的 Int32（LvExpAnimParam.Lv 等）。</summary>
    static int ReadIntField(object? obj, string name)
    {
        if (obj == null) return 0;
        try
        {
            var f = obj.GetType().GetField(name, _flags);
            if (f?.GetValue(obj) is int fi) return fi;
            var p = obj.GetType().GetProperty(name, _flags);
            if (p?.GetValue(obj) is int pi) return pi;
        }
        catch { }
        return 0;
    }

    static string? Clean(string? s) => B1WidgetResolvers.CleanRichText(s);
}
