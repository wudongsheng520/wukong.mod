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
    /// <summary>场次号（2026-09-18 修摘要双播）：每次启动/停止 +1。
    /// 延时 1.5s 的任务醒来先对号——页面反复激活时会起多个任务，
    /// 旧任务醒来看到 _active 又是 true 就会照播（2026-09-18 第四章通关日志实锤：
    /// 32.837/33.388 两次启动 → 34.355/34.898 两次播报）。</summary>
    static int _session;
    /// <summary>摘要播报时刻（TickCount）与"摘要占着喇叭"的时长（2026-09-18 修摘要被抢断）。
    /// 日志实锤：摘要 +202ms 就被「物品: 获得金光眼眸」抢断（两条都是 interrupt:true）。
    /// 估时口径：1500ms 起步 + 每字 250ms（保守偏长，宁可晚读奖励格子也不能掐摘要）；
    /// 真正的放行靠 PollItem 里"页面前进到奖励页"那个条件，所以估长一点不会卡住用户。</summary>
    static int _summaryTick;
    static int _summaryMinHoldMs;
    static int _summaryMaxHoldMs;
    /// <summary>"暂缓读奖励格子"只记一次日志（防 200ms 轮询刷屏）。</summary>
    static bool _holdLogged;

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
        _session++;          // 作废在途的延时播报任务
        DisposeTimer();
    }

    static void StopListening()
    {
        _active = false;
        _session++;          // 作废在途的延时播报任务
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
        int mySession = ++_session;   // 记下本场次号，延时任务醒来对号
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
                    if (!_active || mySession != _session) return;   // 已被停止/被新一轮取代 → 静默放弃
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
                            MarkSummarySpeaking(text!);   // 先登记"摘要占着喇叭"，再开口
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

            // 摘要还在念 → 不读奖励格子（2026-09-18 修截断）。
            // 原实现：摘要播完立刻启动物品轮询，200ms 后就播「获得X」把摘要掐了（日志实锤）。
            // 放行条件（任一）：①页面前进到奖励页（pageIdx>=3，用户已经翻页，他要听物品）
            //                  ②估时走完且读屏不再朗读（兜底，防 Page 语义与预期不符时永久不读）
            if (pageIdx < 3 && SummaryStillSpeaking())
            {
                if (!_holdLogged)
                {
                    _holdLogged = true;
                    A11yLog.Info($"[ChapterAward] 摘要播报中（约 {_summaryMinHoldMs / 1000.0:F1}s），暂缓读奖励格子防抢断");
                }
                _lastItemName = null;
                return;
            }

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

    /// <summary>登记摘要播报开始：按字数估一个"占着喇叭"的时长窗。</summary>
    static void MarkSummarySpeaking(string text)
    {
        _summaryTick = Environment.TickCount;
        int hold = 1500 + 250 * text.Length;
        if (hold < 4000) hold = 4000;
        if (hold > 30000) hold = 30000;
        _summaryMinHoldMs = hold;
        _summaryMaxHoldMs = hold + 8000;   // 读屏明确还在念时，最多再多等 8 秒
        _holdLogged = false;
    }

    /// <summary>摘要是否还占着喇叭。
    /// 估时窗内一律算"还在念"；过了估时窗，只有读屏**确实报在朗读**才继续等（最多到 maxHold）。
    /// NVDA 下 IsSpeaking 恒 false（Tolk 的 NVDA 驱动没实现），所以实际就是按估时窗放行。</summary>
    static bool SummaryStillSpeaking()
    {
        // 2026-10-07：摘要已改走被动播报通道（ModMain 里 OnAnnounce → PassiveSpeech.Announce），
        // 所以这里能问到**真话**了——哨子响之前它就是"还在念"，响了立刻就 false。
        if (PassiveSpeech.IsSpeaking) return true;
        // 直连那条腿开着（NVDA + 客户端 2024.1 以上）就到这儿为止：上面那句已经是准的，
        // 不该再叠一层按字数的窗口（那正是本次要替掉的东西）。
        if (NvdaDirect.DirectOn) return false;
        // 回退口径（保益/争渡/老 NVDA）：一个字没改，还是老的自估窗口 + Tolk_IsSpeaking 延长。
        int elapsed = Environment.TickCount - _summaryTick;
        if (elapsed < 0) return false;                 // TickCount 回绕保护
        if (elapsed < _summaryMinHoldMs) return true;
        if (elapsed >= _summaryMaxHoldMs) return false;
        return A11yTolk.IsSpeaking();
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

            // 灵光点（widget 直接填充=本次获得值）。2026-09-18 修：原来值是 "0" 就整段跳过，
            // 用户第四章通关页面明明显示「灵光点 0」却没念（日志实锤）；改成"页面有这段文字就念"，
            // 页面真没这个字段（读不到文本）才跳过。
            var sp = Clean(ReadFieldText(page, "TxtNumSP"));
            if (!string.IsNullOrEmpty(sp)) parts.Add($"灵光点 {sp}");

            // 灵蕴（widget 直接填充=本次获得值）。同上：原 "0" 过滤一并去掉，口径保持一致。
            var res = Clean(ReadFieldText(page, "TxtNumResource"));
            if (!string.IsNullOrEmpty(res)) parts.Add($"灵蕴 {res}");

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
