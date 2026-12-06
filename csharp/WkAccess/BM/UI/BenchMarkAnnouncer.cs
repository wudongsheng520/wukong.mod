using System.Reflection;
using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;
using UnrealEngine.UMG;

namespace WkAccess.BM.UI;

/// <summary>
/// 性能测试结果页（<c>EnPageID.BenchMark</c>=74，页面类 <c>UIBenchMark</c>／控件 <c>BUI_BenchMark_V2_C</c>）朗读。
///
/// 2026-12-07 立项：用户在设置页按右摇杆跑游戏自带 benchmark，跑完停在结果页，模组一声不吭。
/// 实机日志 <c>07:25:30.051 未知页面激活: BenchMark (ID=74) ← 新弹窗候选</c> 定性：
/// 它和连战/教学窗口一样是**页栈里的普通页**，只是没接朗读器。
///
/// <para><b>2026-12-07 首轮实机（07:37/07:39 两次激活）记下的三条硬事实</b>：</para>
/// <list type="number">
/// <item>页 74 <b>会激活两次</b>：① 开跑前（07:37:26，控件里全是设计占位值
///   <c>Txt_FPSAbs=24</c>、<c>Txt_timeStamp=2024/08/20 08:20</c>、标题 <c>UGSScaleText="Text Block"</c>）；
///   ② 跑完（07:39:52，真数据）。头一版"进页就读一次"把占位值念了出来 ⇒ 现在按
///   <see cref="LooksUnfilled"/> 闸住，填完才念。</item>
/// <item>CPU／GPU 两行的标题游戏<b>自己就不填</b>（<c>TxtTitle_ACL</c>／<c>TxtTitle_AGL</c> 恒为
///   "Text Block"）⇒ 这两个标题用本类的兜底中文名，别照抄控件文本。</item>
/// <item><c>BI_BenchMarkGraphicInfo_n</c>／<c>BI_BenchMarkSystemInfo_n</c> 是嵌套 UUserWidget，
///   <c>WidgetTreeDumper.GetWidgetTreeRoot</c> 对它们返回空（转储里底下没有子节点）⇒ 走
///   <c>GSUIUtil.FindChildWidget</c>（游戏自己的 GetWidgetFromName）直取 <c>Txt_Title</c>/<c>Txt_Content</c>。</item>
/// </list>
///
/// <para><b>为什么不走 OCR</b>：数字全是标准文本控件（<c>Txt_FPSAbs</c>／<c>Txt_FPSMax</c>／
/// <c>Txt_FPSMin</c>／<c>Txt_FPS95</c>／<c>Txt_CPUAbs</c>／<c>Txt_GPUAbs</c>／<c>Txt_VideoMem</c>），
/// 与大设置页同一套机制。</para>
///
/// <para><b>兜底为什么存在</b>：热重载（Ctrl+F5）时页面早就构造完了、<c>Evt_UIActived</c>
/// 不会补发，所以 <see cref="Poll"/> 每帧只比一个类型名字符串（与
/// <c>ChapterAwardAnnouncer.Poll</c> 同款口径）。</para>
/// </summary>
public static class BenchMarkAnnouncer
{
    /// <summary>性能测试结果播报（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static bool _read;              // 本次进页已念过
    static bool _dumped;            // 控件树/信息行转储每个 mod 会话只打一次
    static int _startTick;          // 进页时刻
    static int _lastTryTick;        // 上一次"探内容填没填"的时刻（300ms 节流）
    static bool _warnedUnfilled;    // "20 秒仍是占位"只记一次

    const int SettleMs = 500;       // 进页后先等一会儿再探
    const int RetryMs = 300;        // 探"填了没"的节流间隔
    const int GiveUpMs = 20000;     // 20 秒还填不上就照念（并留一行警告，便于查）
    const int MaxDepth = 16;

    // 标题兜底名：只有游戏自己没填（恒为占位 "Text Block"）时才用
    const string Placeholder = "Text Block";

    static readonly BindingFlags _flags =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    // ── 生命周期 ───────────────────────────────────────────────────────────

    /// <summary>页面激活通知（<c>SceneMonitor.OnEvtUIActived</c> 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.BenchMark) TryStart(GSG.UIMgr?.GetStackTopUIPage());
        else if (_active) StopListening();
    }

    /// <summary>页面关闭通知（<c>SceneMonitor.OnEvtUIActived</c> 的 active=false 分支调用）。</summary>
    public static void NotifyPageClosed(EnPageID pageId)
    {
        if (pageId == EnPageID.BenchMark) StopListening();
    }

    /// <summary>mod 卸载/热重载（<c>ModMain.DeInit</c> 调用）：旧程序集不再开口。</summary>
    public static void Stop()
    {
        _active = false;
        _read = true;
    }

    static void StopListening()
    {
        _active = false;
        _read = true;
    }

    /// <summary>外部轮询兜底（<c>SceneMonitor.OnTick</c> 调用）。
    /// 每帧只做一次"栈顶页面类型名"字符串比较；探内容填没填按 300ms 节流。</summary>
    public static void Poll()
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top == null) { if (_active) StopListening(); return; }

            bool isBench = IsBenchPage(top);
            if (!_active && isBench) TryStart(top);
            if (!_active) return;
            if (!isBench) { StopListening(); return; }
            if (_read) return;

            int now = Environment.TickCount;
            if (now - _startTick < SettleMs) return;
            // 20 秒还填不上就降频到 1 秒一探（页 74 开跑前会先激活一次，那时本来就没数据，
            // 可能要挂在那里好几分钟；301 探一次太浪费，但也绝不能把占位值念出来）
            bool waited = now - _startTick >= GiveUpMs;
            if (waited && !_warnedUnfilled)
            {
                _warnedUnfilled = true;
                A11yLog.Info("[BenchMark] 结果区 20 秒仍是占位值：暂不念，等它填（开跑前那次激活本来就空）");
            }
            if (now - _lastTryTick < (waited ? 1000 : RetryMs)) return;
            _lastTryTick = now;

            var root = PageRoot(top!);
            if (root == null) return;

            // 页 74 开跑前会先激活一次，那时控件里全是设计占位值（24 帧/秒、2024/08/20…）。
            // **填完才念，永远不念占位值**；跑完那次激活会自己填上。
            if (LooksUnfilled(root)) return;

            Read(top!, root);
        }
        catch { }
    }

    static bool IsBenchPage(GSUIPage? page)
        => page != null
           && page.GetType().Name.IndexOf("BenchMark", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>结果区还是设计占位值？（判据：平均帧率的标题仍是 "Text Block"，或数值为空）</summary>
    static bool LooksUnfilled(UWidget root)
    {
        var title = Txt(root, "TxtTitle_AFR");
        if (string.IsNullOrWhiteSpace(title)) return true;
        if (title!.IndexOf(Placeholder, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        var v = Txt(root, "Txt_FPSAbs");
        return string.IsNullOrWhiteSpace(v);
    }

    static void TryStart(GSUIPage? page)
    {
        if (_active || !IsBenchPage(page)) return;
        _active = true;
        _read = false;
        _startTick = Environment.TickCount;
        _lastTryTick = 0;
        _warnedUnfilled = false;
        A11yLog.Info($"[BenchMark] 性能测试结果页监听启动: 页面={page!.GetType().Name}");
    }

    // ── 读结果 ─────────────────────────────────────────────────────────────

    static void Read(GSUIPage page, UWidget root)
    {
        _read = true;

        if (!_dumped)
        {
            _dumped = true;
            try
            {
                var lines = new List<string>();
                DumpTree(root, 0, 14, lines, 240);
                A11yLog.Info("[BenchMark] ── 控件树转储开始 ──");
                foreach (var l in lines) A11yLog.Info("[BenchMark] " + l);
                A11yLog.Info($"[BenchMark] ── 控件树转储结束（{lines.Count} 行）──");
            }
            catch (Exception ex) { A11yLog.Warning($"[BenchMark] 转储异常: {ex.GetType().Name}: {ex.Message}"); }
        }

        try
        {
            var parts = new List<string>();

            // ① 结果区：逐项按"标题 + 数值 + 单位"拼（标题缺就用兜底中文名）
            var res = ReadResults(root);
            if (res.Count > 0) parts.Add(string.Join("，", res));

            // ② 画质信息（16 条：每项画质设置的名字 + 本次用的值）
            var gi = ReadInfoRows(root, "BI_BenchMarkGraphicInfo_", 16);
            if (gi.Count > 0) parts.Add("画质信息。" + string.Join("，", gi));

            // ③ 系统信息（7 条：CPU/显卡/内存/驱动之类）
            var si = ReadInfoRows(root, "BI_BenchMarkSystemInfo_", 7);
            if (si.Count > 0) parts.Add("系统信息。" + string.Join("，", si));

            if (parts.Count == 0)
            {
                A11yLog.Warning("[BenchMark] 结果页一个可念字段都没读到（对照上面的控件树转储找断点）");
                return;
            }

            var text = string.Join("。", parts) + "。";
            A11yLog.Info($"[BenchMark] 结果页朗读: {text}");
            OnAnnounce?.Invoke(text);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BenchMark] 读结果异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>结果区七项 + 时间戳。标题优先读游戏填的，占位/空则用兜底名。</summary>
    static List<string> ReadResults(UWidget root)
    {
        var outp = new List<string>();

        var head = Label(root, "TxtTitle_Results", "性能测试结果");
        var stamp = Txt(root, "Txt_timeStamp");
        var headLine = head;
        if (!string.IsNullOrWhiteSpace(stamp) && stamp!.IndexOf(Placeholder, StringComparison.OrdinalIgnoreCase) < 0)
            headLine += "，" + stamp;
        outp.Add(headLine!);

        AddKV(outp, root, "TxtTitle_AFR", "平均帧率", "Txt_FPSAbs", "TxtUnit_5");
        AddKV(outp, root, "TxtTitle_MaxFR", "最高帧率", "Txt_FPSMax", "TxtUnit");
        AddKV(outp, root, "TxtTitle_MinFR", "最低帧率", "Txt_FPSMin", "TxtUnit_1");
        AddKV(outp, root, "TxtTitle_95", "95% 帧率高于", "Txt_FPS95", "TxtUnit_2");
        // CPU/GPU 两个标题游戏自己不填（恒为 "Text Block"），兜底名顶上
        AddKV(outp, root, "TxtTitle_ACL", "CPU 占用", "Txt_CPUAbs", "TxtUnit_3");
        AddKV(outp, root, "TxtTitle_AGL", "GPU 占用", "Txt_GPUAbs", "TxtUnit_4");
        AddKV(outp, root, "TxtTitle_VRAM", "显存占用", "Txt_VideoMem", "TxtUnit_6");

        // 显卡占用偏低时的提示语（有真文本才念）
        var tip = Txt(root, "Txt_GPULowTips");
        if (!string.IsNullOrWhiteSpace(tip) && tip!.IndexOf(Placeholder, StringComparison.OrdinalIgnoreCase) < 0)
            outp.Add(tip);

        // 除首行标题外，数值一个都没读到 → 退回首版"整块按树序收"的路子
        if (outp.Count <= 1)
        {
            var fallback = Collect(FindIn(root, "ResultsCon"));
            if (fallback.Count > 0) return new List<string> { Join(fallback) };
        }
        return outp;
    }

    static void AddKV(List<string> outp, UWidget root, string titleName, string fallbackLabel,
                      string valueName, string unitName)
    {
        var v = Txt(root, valueName);
        if (string.IsNullOrWhiteSpace(v)) return;
        if (v!.IndexOf(Placeholder, StringComparison.OrdinalIgnoreCase) >= 0) return;

        var label = Label(root, titleName, fallbackLabel);
        var unit = Txt(root, unitName);
        var line = label + " " + v;
        if (!string.IsNullOrWhiteSpace(unit) && unit!.IndexOf(Placeholder, StringComparison.OrdinalIgnoreCase) < 0)
            line += " " + unit;
        outp.Add(line);
    }

    /// <summary>标题文本：游戏填了真文本就用它，占位/空就用兜底名。</summary>
    static string? Label(UWidget root, string name, string fallback)
    {
        var t = Txt(root, name);
        if (string.IsNullOrWhiteSpace(t)) return fallback;
        if (t!.IndexOf(Placeholder, StringComparison.OrdinalIgnoreCase) >= 0) return fallback;
        return t.Trim();
    }

    /// <summary>画质/系统信息那 23 行：每行是 <c>BI_*Info_n</c>（嵌套 UUserWidget，
    /// <c>GetWidgetTreeRoot</c> 对它返回空），所以直取 <c>Txt_Title</c>/<c>Txt_Content</c>。</summary>
    static List<string> ReadInfoRows(UWidget root, string prefix, int count)
    {
        var outp = new List<string>();
        for (int i = 0; i < count; i++)
        {
            var row = FindIn(root, prefix + i);
            if (row == null) continue;

            var title = ChildTxt(row, "Txt_Title");
            var content = ChildTxt(row, "Txt_Content");

            if (!_dumped && i == 0)
                A11yLog.Info($"[BenchMark] 信息行结构: {prefix}0 类={row.GetType().Name} " +
                    $"Txt_Title={(title == null ? "null" : "\"" + title + "\"")} " +
                    $"Txt_Content={(content == null ? "null" : "\"" + content + "\"")}");

            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(content)) continue;

            var line = ((title ?? "").Trim() + " " + (content ?? "").Trim()).Trim();
            if (line.Length == 0) continue;
            if (line.IndexOf(Placeholder, StringComparison.OrdinalIgnoreCase) >= 0) continue;
            outp.Add(line);
        }
        return outp;
    }

    /// <summary>嵌套控件里按名取文本：先走游戏自己的 <c>GSUIUtil.FindChildWidget</c>
    /// （只搜本控件自己的 WidgetTree，对 <c>BI_*Info_n</c> 有效），再退回本类深查找。</summary>
    static string? ChildTxt(UWidget? row, string name)
    {
        if (row == null) return null;
        try
        {
            if (row is UUserWidget uw)
            {
                var w = GSUIUtil.FindChildWidget(uw, name);
                if (w is UTextBlock tb) return tb.GetText()?.ToString();
            }
            var hit = FindIn(row, name);
            if (hit is UTextBlock tb2) return tb2.GetText()?.ToString();
        }
        catch { }
        return null;
    }

    static string? Txt(UWidget? root, string name)
    {
        var w = FindIn(root, name);
        if (w is UTextBlock tb)
        {
            try { return tb.GetText()?.ToString(); } catch { }
        }
        return null;
    }

    static string Join(List<string> texts)
    {
        var sb = new System.Text.StringBuilder();
        string last = "";
        foreach (var t in texts)
        {
            var s = t.Trim();
            if (s.Length == 0 || s == last) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(s);
            last = s;
        }
        return sb.ToString();
    }

    // ── 页面根 / 按名查找 ───────────────────────────────────────────────────

    /// <summary>页面控件树根（页面字段 <c>RootUserWidget</c>；取不到退回框架的 <c>GetRootBUIWidget()</c>）。
    /// 与 <c>BossRushSettlementAnnouncer.Root</c> 同口径。</summary>
    static UWidget? PageRoot(GSUIPage page)
    {
        try
        {
            var f = page.GetType().GetField("RootUserWidget", _flags);
            if (f?.GetValue(page) is UWidget r && r.IsValidLowLevel()) return r;
        }
        catch { }
        try
        {
            var m = page.GetType().GetMethod("GetRootBUIWidget", _flags);
            if (m?.Invoke(page, null) is UWidget v && v.IsValidLowLevel()) return v;
        }
        catch { }
        return null;
    }

    /// <summary>按名字深查找（含嵌套 UUserWidget 自己那棵树）。
    /// ⚠ 顺序要紧：<b>先比自己的 FName，再穿透</b>——<c>BI_BenchMarkGraphicInfo_0</c> 这种名字
    /// 挂在 UUserWidget 上，先 Dereference 到根面板就把名字丢了。</summary>
    static UWidget? FindIn(UWidget? w, string name, int depth = 0)
    {
        if (w == null || depth > MaxDepth) return null;
        try
        {
            if (!w.IsValidLowLevel()) return null;

            string n = "";
            try { n = w.GetFName().ToString(); } catch { }
            if (n == name) return w;

            if (w is UUserWidget uw)
            {
                var root = SafeRoot(uw);
                if (root != null && !ReferenceEquals(root, w))
                {
                    var hit = FindIn(root, name, depth + 1);
                    if (hit != null) return hit;
                }
                try
                {
                    var viaGame = GSUIUtil.FindChildWidget(uw, name);
                    if (viaGame != null && viaGame.IsValidLowLevel()) return viaGame;
                }
                catch { }
                return null;
            }

            if (w is UPanelWidget panel)
            {
                int c = panel.GetChildrenCount();
                for (int i = 0; i < c; i++)
                {
                    UWidget? child = null;
                    try { child = panel.GetChildAt(i); } catch { }
                    var hit = FindIn(child, name, depth + 1);
                    if (hit != null) return hit;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>UUserWidget 的根控件。先问 <c>WidgetTreeDumper</c>（反射 GetRootWidget / WidgetTree 属性），
    /// 再接两条它没覆盖的：<c>WidgetTree</c> 是<b>字段</b>的情况、以及 <c>Root</c> 属性。</summary>
    static UWidget? SafeRoot(UUserWidget uw)
    {
        try
        {
            var r = WidgetTreeDumper.GetWidgetTreeRoot(uw);
            if (r != null) return r;
        }
        catch { }

        try
        {
            object? wt = null;
            var p = uw.GetType().GetProperty("WidgetTree", _flags);
            if (p != null) wt = p.GetValue(uw);
            if (wt == null)
            {
                var f = uw.GetType().GetField("WidgetTree", _flags);
                if (f != null) wt = f.GetValue(uw);
            }
            if (wt != null)
            {
                var rp = wt.GetType().GetProperty("RootWidget", _flags);
                if (rp?.GetValue(wt) is UWidget r2 && r2.IsValidLowLevel()) return r2;
                var rf = wt.GetType().GetField("RootWidget", _flags);
                if (rf?.GetValue(wt) is UWidget r3 && r3.IsValidLowLevel()) return r3;
            }
        }
        catch { }

        try
        {
            var p = uw.GetType().GetProperty("RootWidget", _flags);
            if (p?.GetValue(uw) is UWidget r4 && r4.IsValidLowLevel()) return r4;
        }
        catch { }

        return null;
    }

    // ── 控件树遍历（转储 + 兜底整块收）──────────────────────────────────────

    static List<string> Collect(UWidget? w)
    {
        var outp = new List<string>();
        WalkText(w, 0, MaxDepth, outp);
        return outp;
    }

    static void WalkText(UWidget? w, int depth, int maxDepth, List<string> outp)
    {
        if (w == null || depth > maxDepth) return;
        try
        {
            if (!w.IsValidLowLevel()) return;

            if (w is UTextBlock tb)
            {
                string? t = null;
                try { t = tb.GetText()?.ToString(); } catch { }
                if (!string.IsNullOrWhiteSpace(t)) outp.Add(t!);
                return;
            }

            if (w is UUserWidget uw)
            {
                var root = SafeRoot(uw);
                if (root != null && !ReferenceEquals(root, w)) WalkText(root, depth + 1, maxDepth, outp);
                return;
            }

            if (w is UPanelWidget panel)
            {
                int c = panel.GetChildrenCount();
                for (int i = 0; i < c; i++)
                {
                    UWidget? child = null;
                    try { child = panel.GetChildAt(i); } catch { }
                    if (child != null) WalkText(child, depth + 1, maxDepth, outp);
                }
            }
        }
        catch { }
    }

    /// <summary>诊断转储：<c>名字(类名)="文本"</c>，带缩进，最多 <paramref name="maxNodes"/> 行。</summary>
    static void DumpTree(UWidget? w, int depth, int maxDepth, List<string> outp, int maxNodes)
    {
        if (w == null || depth > maxDepth || outp.Count >= maxNodes) return;
        try
        {
            if (!w.IsValidLowLevel()) return;

            string name = "";
            try { name = w.GetFName().ToString(); } catch { }
            string cls = w.GetType().Name;
            string text = "";
            if (w is UTextBlock tb)
            {
                try { text = tb.GetText()?.ToString() ?? ""; } catch { }
            }

            var indent = new string(' ', Math.Min(depth, 12) * 2);
            string extra = "";
            if (w is UUserWidget && !(w is UPanelWidget))
            {
                // 嵌套 UUserWidget 若穿不进去，标一下，免得看转储的人以为它本来就是空的
                if (SafeRoot((UUserWidget)w) == null) extra = "  [根取不到]";
            }
            outp.Add($"{indent}{name}({cls})" + (text.Length > 0 ? $"=\"{text}\"" : "") + extra);

            if (w is UUserWidget uw)
            {
                var root = SafeRoot(uw);
                if (root != null && !ReferenceEquals(root, w)) DumpTree(root, depth + 1, maxDepth, outp, maxNodes);
                return;
            }

            if (w is UPanelWidget panel)
            {
                int c = panel.GetChildrenCount();
                for (int i = 0; i < c; i++)
                {
                    UWidget? child = null;
                    try { child = panel.GetChildAt(i); } catch { }
                    if (child != null) DumpTree(child, depth + 1, maxDepth, outp, maxNodes);
                }
            }
        }
        catch { }
    }
}
