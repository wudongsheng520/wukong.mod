using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11yMod;
using WkAccess.A11yMod.Patches;
using WkAccess.BM.UI;

namespace WkAccess.BM.Diag;

/// <summary>
/// 片尾演职表探针（2026-11-08，**临时摸底用，摸完整文件删除**）。
///
/// <para><b>为什么要有它</b>：页 71 <c>UIEndCredits</c> 只在真结局末尾由游戏自己拉起来，模拟不了；
/// 而"能不能读、什么时候读得到、滚到哪一屏、屏上到底写了什么、跳过怎么按"这几件事必须实机看一眼。
/// 所以这一版只写日志、一个字不播、不碰游戏状态——玩家正常跑一遍结局，日志里就全有了。</para>
///
/// <para><b>记什么</b>（前缀都是 <c>[片尾]</c>，方便直接 grep）：
/// <list type="bullet">
/// <item><c>[片尾-页流]</c>：整局每个页面构造（含页号），用来看结局前后的流程；</item>
/// <item><c>[片尾] ══ 片尾页第 N 次打开</c>：打开那一刻的页面状态（在不在 CG 里、栈顶是谁、页面账认不认）；</item>
/// <item><c>[片尾] 数据 pNNN|…</c>：**游戏内存里那份**演职表逐页全量文本（不看文件，直接读 <c>Scroll.AllData</c>）；</item>
/// <item><c>[片尾-分段]</c>：按屏上小标题自动切出来的段（标题 + 条数），验证分段的可行性；</item>
/// <item><c>[片尾-页]</c>：滚动器 <c>CurPageIdx</c> 每次切页（相对开屏的时间 + 该页文字）；</item>
/// <item><c>[片尾-屏]</c>：屏上可见文字变化（就是玩家眼睛看到的那一屏，含它停留多久）；</item>
/// <item><c>[片尾-心跳]</c>：每 2 秒的 idx/偏移/播放状态，防"没切页就没日志"；</item>
/// <item><c>[片尾-键]</c>/<c>[片尾-手柄]</c>：按键按下/松开 —— 长按跳过时能反推出**跳过键到底是哪个**；</item>
/// <item><c>[片尾] 跳过被触发</c>：<c>GenAEndCredits.Skip</c> 后置（和上面按键时间一对，跳过键就锁定了）；</item>
/// <item><c>[片尾-跳过页]</c>：页 45 <c>UICommSkip</c> 一出现就把它的控件树（含按键图标纹理名）倒出来；</item>
/// <item><c>[片尾] ── 片尾页销毁</c>：关屏那一刻的状态。</item>
/// </list></para>
///
/// <para><b>开销</b>：全挂游戏每帧泵（<see cref="GameFrameTick"/>）200ms 一拍；屏上扫描 400ms 一次
/// （只看可见控件、最多 80 个）；数据 dump 只在开屏后跑一次（228 页 ≈ 230 行日志）。</para>
/// </summary>
internal static class EndCreditsDiag
{
    const string T = "[片尾]";

    /// <summary>采样节拍（毫秒）。</summary>
    const int TickMs = 200;
    /// <summary>屏上文字扫描节拍（毫秒）。</summary>
    const int ScreenMs = 400;
    /// <summary>心跳节拍（毫秒）。</summary>
    const int HeartbeatMs = 2000;
    /// <summary>开屏这么久还读不到滚动数据，就硬 dump 一次（宁可有半份，也别什么都没有）。</summary>
    const int ForceDumpAfterMs = 8000;
    /// <summary>单行日志里正文最多留多少字（防一页字把日志行撑爆）。</summary>
    const int MaxBodyChars = 1800;
    /// <summary>屏上文字一行最多留多少字。</summary>
    const int MaxScreenChars = 600;

    static readonly Stopwatch Clock = Stopwatch.StartNew();

    // ── 状态 ──
    static bool _installed;
    static GSUIPage? _page;
    static BUI_EndCreditsScroll? _scroll;
    static PageData? _data;
    static GameFrameTick.Entry? _tick;
    static GameFrameTick.Entry? _watch;
    static GSUIPage? _lastWatched;

    static long _openMs;
    static int _openCount;
    static int _lastIdx = int.MinValue;
    static bool _lastPlaying;
    static bool _lastEnding;
    static bool _lastShowing;
    static bool _lastLedger;
    static string _lastStat = "";
    static string _lastScreen = "";
    static long _lastHeartbeatMs;
    static long _lastScreenMs;
    static bool _dataDumped;
    static bool _scrollWarned;
    static bool _skipPageDumped;
    static bool _skipPageSeen;
    static bool _padBroken;
    static bool _treeDumpedOnText;
    static bool _lastUiMode;
    static int _errCount;

    // ── 按键/手柄 ──
    static readonly Dictionary<int, bool> KeyDown = new();
    static bool _padSeen;
    static ushort _prevPadButtons;
    static readonly Dictionary<int, bool> PadDown = new();

    /// <summary>探针挂载（<c>ModMain.Init</c> 里 PatchAll 之后调一次）。</summary>
    public static void Apply(Harmony harmony)
    {
        if (_installed) return;
        _installed = true;
        try
        {
            GSUIPagePropWatch.Subscribe(OnAnyPageBuilt);

            var destruct = AccessTools.Method(typeof(GSUIPage), "OnUIPageDestruct", Type.EmptyTypes);
            var hDestruct = AccessTools.Method(typeof(EndCreditsDiag), nameof(H_PageDestruct));
            if (destruct != null && hDestruct != null)
                harmony.Patch(destruct, postfix: new HarmonyMethod(hDestruct));
            else
                A11yLog.Warning($"{T} 找不到 GSUIPage.OnUIPageDestruct，关屏那条探针没挂上（其余照旧）");

            var skip = AccessTools.Method(typeof(GenAEndCredits), "Skip");
            var hSkip = AccessTools.Method(typeof(EndCreditsDiag), nameof(H_Skip));
            if (skip != null && hSkip != null)
                harmony.Patch(skip, postfix: new HarmonyMethod(hSkip));
            else
                A11yLog.Warning($"{T} 找不到 GenAEndCredits.Skip，跳过那条探针没挂上（其余照旧）");

            A11yLog.Info($"{T} 探针已挂：页面构造/销毁 + 演职表数据 + 滚动进度 + 屏上文字 + 键鼠手柄 + 跳过");

            // 兜底：万一页面构造事件没转发过来（或类型名跟预期不一样），每秒自己找一次页 71。
            // 只在没开着的时候找，找到就按"打开"处理（同一个实例只处理一次）。
            _watch = GameFrameTick.Register($"{T} 找页71（1s）", 1000, WatchForPage);
        }
        catch (Exception ex) { LogError("挂补丁", ex); }
    }

    // ═══════════════════════════════════════════════════════════════════
    // 入口：页面构造 / 销毁
    // ═══════════════════════════════════════════════════════════════════

    /// <summary>任意页面构造出来（<c>GSUIPagePropWatch.PageConstructed</c> 转发）。
    /// 所有页都记一行，片尾页额外做整套采样。</summary>
    static void OnAnyPageBuilt(GSUIPage page)
    {
        try
        {
            if (page == null) return;
            int id = Safe(() => page.PageID, -1);
            A11yLog.Info($"{T}-页流 page{id} {page.GetType().Name}（+{Sec(Clock.ElapsedMilliseconds)}）");
            if (IsCreditsPage(page)) Open(page);
        }
        catch (Exception ex) { LogError("页面构造", ex); }
    }

    /// <summary>页面销毁（基类 <c>GSUIPage.OnUIPageDestruct</c> 后置）。只看片尾页。</summary>
    static void H_PageDestruct(GSUIPage __instance)
    {
        try
        {
            if (!IsCreditsPage(__instance)) return;
            Close("页面销毁");
        }
        catch (Exception ex) { LogError("页面销毁", ex); }
    }

    /// <summary>是不是片尾页：类型名或页号 71 任一命中（防游戏把类型换成别的名字）。</summary>
    static bool IsCreditsPage(GSUIPage? page)
    {
        if (page == null) return false;
        if (page is UIEndCredits) return true;
        return Safe(() => page.PageID, -1) == (int)EnPageID.EndCredits;
    }

    /// <summary>兜底找页：每秒问一次页 71 的实例（构造事件没转发过来时靠它接住）。</summary>
    static void WatchForPage()
    {
        try
        {
            if (_page != null) return;
            var p = GSUIPagePropWatch.FindPage((int)EnPageID.EndCredits);
            if (p == null) { _lastWatched = null; return; }
            if (ReferenceEquals(p, _lastWatched)) return;
            _lastWatched = p;
            A11yLog.Info($"{T} 兜底找页命中：page{Safe(() => p.PageID, -1)} {p.GetType().Name}");
            Open(p);
        }
        catch (Exception ex) { LogError("兜底找页", ex); }
    }

    /// <summary>跳过（<c>GenAEndCredits.Skip</c> 后置）——和"按键按下"那几行一对，就能认出跳过键。</summary>
    static void H_Skip(string __0, ChangeReason __1)
    {
        try
        {
            A11yLog.Info($"{T} 跳过被触发：GenAEndCredits.Skip(source={__0}, reason={__1})"
                         + $"，开屏后 +{Sec(Clock.ElapsedMilliseconds - _openMs)}");
        }
        catch (Exception ex) { LogError("跳过", ex); }
    }

    // ═══════════════════════════════════════════════════════════════════
    // 开屏 / 关屏
    // ═══════════════════════════════════════════════════════════════════

    static void Open(GSUIPage page)
    {
        _page = page;
        _scroll = null;
        _data = null;
        _openCount++;
        _openMs = Clock.ElapsedMilliseconds;
        _dataDumped = false;
        _lastIdx = int.MinValue;
        _lastPlaying = false;
        _lastEnding = false;
        _lastShowing = Safe(() => page.IsShowing.Value, true);
        _lastLedger = false;
        _lastUiMode = Safe(MenuGate.UiInputMode, false);
        _lastStat = "";
        _lastScreen = "";
        _lastHeartbeatMs = 0;
        _lastScreenMs = 0;
        _skipPageDumped = false;
        _skipPageSeen = false;

        A11yLog.Info($"{T} ══ 片尾页第 {_openCount} 次打开（mod 运行 {Sec(_openMs)}）══");
        A11yLog.Info($"{T} 打开时：PageID={Safe(() => page.PageID, -1)} 类型={page.GetType().Name}"
                     + $" IsShowing={Safe(() => page.IsShowing.Value, false)}"
                     + $" 在CG={CgSpeaker.IsInCg} 界面吃输入={MenuGate.UiInputMode()}"
                     + $" 结局B={Safe(GSB1UIUtil.GetIsReachB, false)}"
                     + $" 栈顶={TopPage()} 可见页=[{Pages()}]"
                     + $" 状态={Stat()}");
        A11yLog.Info($"{T} 根控件={RootDesc()}");

        _tick ??= GameFrameTick.Register($"{T} 片尾采样（{TickMs}ms）", TickMs, Tick);

        // 不按着键的基线：开屏那一刻已经按着的键不记（免得一开屏就刷一串"按下"）
        ResetKeyBaseline();
        ResetPadBaseline();

        DumpTree(Safe(() => page.GetRootBUIWidget(), null), "开屏时");
        TryDumpData(force: false);
    }

    static void Close(string why)
    {
        try
        {
            A11yLog.Info($"{T} ── 片尾页{why}（mod 运行 {Sec(Clock.ElapsedMilliseconds)}，"
                         + $"开屏后 +{Sec(Clock.ElapsedMilliseconds - _openMs)}，状态={Stat()}，最后 idx={_lastIdx}）");
            TryDumpData(force: true);

            // 关屏再对一次屏幕（看它是不是切走/黑屏）
            ScanScreen(Clock.ElapsedMilliseconds);
        }
        catch (Exception ex) { LogError("关屏", ex); }

        UnregisterTick();
        _page = null;
        _scroll = null;
    }

    static void UnregisterTick()
    {
        var e = _tick;
        _tick = null;
        if (e != null)
        {
            try { GameFrameTick.Unregister(e); } catch { }
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    // 每拍采样
    // ═══════════════════════════════════════════════════════════════════

    static void Tick()
    {
        if (_page == null) { UnregisterTick(); return; }
        long now = Clock.ElapsedMilliseconds;
        try
        {
            var sc = Scroll();

            TryDumpData(force: now - _openMs >= ForceDumpAfterMs);
            DumpSkipPrompt();

            // ① 页面账认不认这一页（决定后面要不要另找判据）
            bool ledger = Safe(() => GameState.IsPageOpen((int)EnPageID.EndCredits), false);
            if (ledger != _lastLedger)
            {
                _lastLedger = ledger;
                A11yLog.Info($"{T} 页面账 EndCredits IsPageOpen = {ledger}（+{Sec(now - _openMs)}）");
            }

            // ② IsShowing
            bool showing = Safe(() => _page != null && _page.IsShowing.Value, _lastShowing);
            if (showing != _lastShowing)
            {
                _lastShowing = showing;
                A11yLog.Info($"{T} IsShowing = {showing}（+{Sec(now - _openMs)}）");
            }

            // ②b 游戏输入态（决定方向键/确认键是不是被界面吃掉）
            bool uiMode = Safe(MenuGate.UiInputMode, false);
            if (uiMode != _lastUiMode)
            {
                _lastUiMode = uiMode;
                A11yLog.Info($"{T} 界面吃输入 = {uiMode}（+{Sec(now - _openMs)}）");
            }

            // ③ 状态机
            string stat = Stat();
            if (stat != _lastStat)
            {
                if (_lastStat.Length > 0) A11yLog.Info($"{T} 状态 {_lastStat} → {stat}（+{Sec(now - _openMs)}）");
                _lastStat = stat;
            }

            // ④ 滚动器
            if (sc != null)
            {
                int idx = Safe(() => sc.CurPageIdx, -999);
                bool playing = Safe(() => sc.IsPlaying, false);
                bool ending = Safe(() => sc.IsEnding, false);
                float off = Safe(() => sc.ScrollOffset, 0f);
                float speed = Safe(() => sc.ScrollSpeed, 0f);

                if (idx != _lastIdx)
                {
                    A11yLog.Info($"{T} 页切换 → idx={idx}（+{Sec(now - _openMs)}，off={off:F0}，speed={speed:F0}）"
                                 + $" | {PageBrief(idx)}");
                    _lastIdx = idx;
                }
                if (playing != _lastPlaying)
                {
                    _lastPlaying = playing;
                    A11yLog.Info($"{T} IsPlaying = {playing}（idx={idx}，off={off:F0}，+{Sec(now - _openMs)}）");
                }
                if (ending != _lastEnding)
                {
                    _lastEnding = ending;
                    A11yLog.Info($"{T} IsEnding = {ending}（idx={idx}，off={off:F0}，+{Sec(now - _openMs)}）");
                }
                if (now - _lastHeartbeatMs >= HeartbeatMs)
                {
                    _lastHeartbeatMs = now;
                    A11yLog.Info($"{T}-心跳 idx={idx} off={off:F0} playing={playing} ending={ending}"
                                 + $" stat={stat} 屏字数={_lastScreen.Length}");
                }
            }
            else if (now - _lastHeartbeatMs >= HeartbeatMs)
            {
                _lastHeartbeatMs = now;
                A11yLog.Info($"{T}-心跳 滚动控件=null（根控件={RootDesc()}）stat={stat}");
            }

            // ⑤ 屏上文字（玩家眼睛看到的那一屏）
            if (now - _lastScreenMs >= ScreenMs)
            {
                _lastScreenMs = now;
                ScanScreen(now);
            }

            // ⑥ 按键 / 手柄
            ScanKeys(now);
            ScanPad(now);
        }
        catch (Exception ex) { LogError("采样", ex); }
    }

    /// <summary>滚动器（片尾页的根控件就是它，见 <c>UIEndCredits.OnUIPageConstructImpl</c>:42）。</summary>
    static BUI_EndCreditsScroll? Scroll()
    {
        if (_scroll != null) return _scroll;
        try
        {
            _scroll = _page?.GetRootBUIWidget() as BUI_EndCreditsScroll;
            if (_scroll == null)
            {
                // 兜底：页面自己的私有字段 Scroll（反编译 UIEndCredits.cs:18/:42）
                var f = _page?.GetType().GetField("Scroll", BindingFlags.Instance | BindingFlags.NonPublic);
                _scroll = Safe(() => f?.GetValue(_page) as BUI_EndCreditsScroll, null);
                if (_scroll != null)
                    A11yLog.Info($"{T} 根控件强转不成，改用页面私有字段 Scroll 拿到了滚动控件");
            }
            if (_scroll != null)
            {
                var all = AllDataOf(_scroll);
                A11yLog.Info($"{T} 滚动控件=BUI_EndCreditsScroll"
                             + $"，初始 idx={Safe(() => _scroll!.CurPageIdx, -999)}"
                             + $"，AllData={(all == null ? "null" : all.PageList.Count + " 页")}");
            }
            else if (!_scrollWarned)
            {
                _scrollWarned = true;
                A11yLog.Warning($"{T} 根控件不是 BUI_EndCreditsScroll（实际={RootDesc()}），"
                                 + "滚动数据读不到，只能靠数据 dump + 屏上文字");
            }
        }
        catch (Exception ex) { LogError("取滚动控件", ex); }
        return _scroll;
    }

    /// <summary><c>Scroll.AllData</c>（私有字段）：游戏真正塞进滚动器的那份数据。</summary>
    static PageData? AllDataOf(BUI_EndCreditsScroll sc)
    {
        try
        {
            var f = typeof(BUI_EndCreditsScroll).GetField("AllData", BindingFlags.Instance | BindingFlags.NonPublic);
            return f?.GetValue(sc) as PageData;
        }
        catch { return null; }
    }

    static string Stat() => Safe(() => GSB1UIUtil.GetEndingCreditsStat().ToString(), "?");

    static string RootDesc()
    {
        try
        {
            var root = _page?.GetRootBUIWidget();
            if (root == null) return "null";
            return $"{root.GetType().Name}/{Safe(() => root.GetFName().ToString(), "?")}";
        }
        catch { return "?"; }
    }

    static string TopPage()
    {
        try
        {
            var p = GSG.UIMgr?.GetStackTopUIPage();
            return p == null ? "null" : $"page{Safe(() => p.PageID, -1)}/{p.GetType().Name}";
        }
        catch { return "?"; }
    }

    static string Pages()
    {
        try { return string.Join(",", GameState.VisiblePages); }
        catch { return "?"; }
    }

    // ═══════════════════════════════════════════════════════════════════
    // 演职表数据（全量 dump）
    // ═══════════════════════════════════════════════════════════════════

    static void TryDumpData(bool force)
    {
        if (_dataDumped) return;
        var sc = Scroll();
        PageData? data = null;
        string source = "Scroll.AllData";
        try { if (sc != null) data = AllDataOf(sc); } catch { }

        bool ok = data?.PageList != null && data.PageList.Count > 0;
        if (!ok)
        {
            // 每拍都问一次 DataHelper 不划算（缓存没就绪时它会去解 360KB 的 protobuf）：
            // 只在"等到点了"那一次再兜底问它。
            if (!force) return;

            var cached = Safe(() => UIEndCredits.DataHelper.GetCacheData(), null);
            if (cached?.PageList != null && cached.PageList.Count > 0)
            {
                data = cached;
                source = "DataHelper.GetCacheData()";
            }
            else
            {
                A11yLog.Warning($"{T} 到点了还读不到演职表数据（滚动控件={(sc == null ? "null" : "有")}"
                                 + "，AllData 和缓存都空）——先 dump 手上有的");
            }
        }
        _dataDumped = true;
        _data = data;

        var sw = Stopwatch.StartNew();
        string type = Safe(() => UIEndCredits.DataHelper.GetEndCreditsType().ToString(), "?");
        int pageCount = data?.PageList?.Count ?? 0;
        A11yLog.Info($"{T} ══ 演职表数据开始（类型={type}，页数={pageCount}，来源={source}，"
                     + $"开屏后 +{Sec(Clock.ElapsedMilliseconds - _openMs)}）══");

        if (data?.PageList == null || data.PageList.Count == 0)
        {
            A11yLog.Warning($"{T} 数据为空（GetCacheData 也没兜住？）");
            A11yLog.Info($"{T} ══ 演职表数据结束（空）══");
            return;
        }

        var items = new List<(string Name, string Content)>();
        var byName = new Dictionary<string, int>();
        int withText = 0;

        for (int i = 0; i < data.PageList.Count; i++)
        {
            var p = data.PageList[i];
            items.Clear();
            CollectItems(p, items);
            if (items.Count > 0) withText++;
            foreach (var it in items)
            {
                byName.TryGetValue(it.Name, out int n);
                byName[it.Name] = n + 1;
            }

            var sb = new StringBuilder();
            foreach (var it in items)
            {
                if (sb.Length > 0) sb.Append(" § ");
                sb.Append(it.Name).Append('=').Append(it.Content);
            }
            string body = sb.Length == 0 ? "(空)" : Cap(sb.ToString(), MaxBodyChars);
            A11yLog.Info($"{T} 数据 p{i:D3}|{p.PageAction}|spd={(int)p.ScrollSpeed}"
                         + $"|{p.PageName ?? ""}|{body}");
        }

        A11yLog.Info($"{T} 数据合计：有字页={withText}/{data.PageList.Count}，"
                     + $"文本控件={string.Join("，", byName.Select(kv => $"{kv.Key}×{kv.Value}"))}");

        DumpSections(data.PageList);
        A11yLog.Info($"{T} ══ 演职表数据结束（dump 耗时 {sw.ElapsedMilliseconds}ms）══");
    }

    /// <summary>把一页里所有文字按树序摊平（<c>TxtName</c>=人名、<c>TxtPosition</c>=职位/年份、<c>LTextMiddle</c>=屏上小标题）。</summary>
    static void CollectItems(EndCreditsData? node, List<(string Name, string Content)> outp)
    {
        if (node == null) return;
        if (node is EndCreditsWidgetData w)
        {
            if (!string.IsNullOrEmpty(w.Content)) outp.Add((w.WidgetName ?? "?", w.Content));
            return;
        }
        if (node is EndCreditsItemData item && item.Childs != null)
        {
            foreach (var c in item.Childs) CollectItems(c, outp);
        }
    }

    /// <summary>按屏上小标题（<c>LTextMiddle</c>）自动切段——列表的第一层就打算这么来，这里先验证一遍。</summary>
    static void DumpSections(List<EndCreditsPageData> pages)
    {
        var secs = new List<(string Title, int Page, int Count)>();
        string curTitle = "（开头·无标题）";
        int curPage = 0;
        int curCount = 0;
        bool any = false;

        void Flush()
        {
            if (any) secs.Add((curTitle, curPage, curCount));
        }

        var items = new List<(string Name, string Content)>();
        for (int i = 0; i < pages.Count; i++)
        {
            items.Clear();
            CollectItems(pages[i], items);
            foreach (var it in items)
            {
                if (it.Name == "LTextMiddle")
                {
                    Flush();
                    curTitle = it.Content;
                    curPage = i;
                    curCount = 0;
                    any = true;
                }
                else
                {
                    if (!any) { any = true; curPage = i; }
                    curCount++;
                }
            }
        }
        Flush();

        A11yLog.Info($"{T} 分段（按屏上小标题）：共 {secs.Count} 段，其中有条目的 "
                     + $"{secs.Count(s => s.Count > 0)} 段");
        for (int i = 0; i < secs.Count; i++)
        {
            var s = secs[i];
            A11yLog.Info($"{T}-分段 {i + 1:D2}|p{s.Page:D3}|{s.Count}条|{s.Title}");
        }
    }

    /// <summary>某页的简短描述（切页日志用）：页动作 + 该页文字。</summary>
    static string PageBrief(int idx)
    {
        try
        {
            if (_data?.PageList == null || idx < 0 || idx >= _data.PageList.Count) return "（越界）";
            var p = _data.PageList[idx];
            var items = new List<(string Name, string Content)>();
            CollectItems(p, items);
            var sb = new StringBuilder();
            foreach (var it in items)
            {
                if (sb.Length > 0) sb.Append("，");
                sb.Append(it.Content);
            }
            return $"{p.PageAction}：{(sb.Length == 0 ? "(空页)" : Cap(sb.ToString(), 240))}";
        }
        catch { return "?"; }
    }

    // ═══════════════════════════════════════════════════════════════════
    // 屏上文字（visible widgets 那一份）
    // ═══════════════════════════════════════════════════════════════════

    static void ScanScreen(long now)
    {
        try
        {
            var root = _page?.GetRootBUIWidget();
            if (root == null) return;
            var parts = new List<string>();
            WalkVisible(root, 0, 7, parts, 80);
            string s = string.Join(" | ", parts);
            if (s == _lastScreen) return;
            _lastScreen = s;

            int idx = Safe(() => _scroll?.CurPageIdx ?? -1, -1);
            A11yLog.Info($"{T}-屏上文字（+{Sec(now - _openMs)}，idx={idx}）："
                         + $"{(s.Length == 0 ? "(无字)" : Cap(s, MaxScreenChars))}");

            // 第一次真出现字：顺手倒一份"有字时"的控件树（看字到底在哪些控件上、叫什么名字）
            if (!_treeDumpedOnText && s.Length > 0)
            {
                _treeDumpedOnText = true;
                DumpTree(root, "有字时");
            }
        }
        catch (Exception ex) { LogError("扫描屏上文字", ex); }
    }

    static void WalkVisible(UWidget? w, int depth, int maxDepth, List<string> parts, int maxNodes)
    {
        if (w == null || depth > maxDepth || parts.Count >= maxNodes) return;
        try { if (!w.IsValidLowLevel()) return; } catch { return; }

        var deref = WidgetTreeDumper.Dereference(w);
        if (deref != null && !ReferenceEquals(deref, w))
        {
            WalkVisible(deref, depth, maxDepth, parts, maxNodes);
            return;
        }

        bool visible = Safe(() =>
        {
            var v = w.GetVisibility();
            return v != ESlateVisibility.Collapsed && v != ESlateVisibility.Hidden;
        }, false);
        if (!visible) return;

        string t = TextOf(w);
        if (!string.IsNullOrEmpty(t)) parts.Add(t);

        if (w is UPanelWidget panel)
        {
            int n = Safe(() => panel.GetChildrenCount(), 0);
            for (int i = 0; i < n && parts.Count < maxNodes; i++)
                WalkVisible(Safe(() => panel.GetChildAt(i), null), depth + 1, maxDepth, parts, maxNodes);
        }
    }

    static string TextOf(UWidget? w)
    {
        if (w == null) return "";
        try
        {
            if (w is UTextBlock tb)
            {
                var s = tb.GetText().ToString();
                return s == "Text Block" ? "" : s.Trim();
            }
            if (w is URichTextBlock rtb)
            {
                var s = rtb.GetText();
                return string.IsNullOrEmpty(s) ? "" : s.Trim();
            }
        }
        catch { }
        return "";
    }

    /// <summary>控件树转储（名字[类]=文本；图标控件额外读纹理名并翻成中文键名）。</summary>
    static void DumpTree(UWidget? root, string tag)
    {
        try
        {
            if (root == null) { A11yLog.Info($"{T} {tag}控件树：根为 null"); return; }
            var lines = new List<string>();
            WalkAll(root, 0, 7, lines, 120);
            A11yLog.Info($"{T} {tag}控件树（{lines.Count} 节点）");
            for (int i = 0; i < lines.Count; i += 25)
                A11yLog.Info($"{T} 树 {string.Join(" ; ", lines.Skip(i).Take(25))}");
        }
        catch (Exception ex) { LogError("控件树", ex); }
    }

    static void WalkAll(UWidget? w, int depth, int maxDepth, List<string> lines, int maxNodes)
    {
        if (w == null || depth > maxDepth || lines.Count >= maxNodes) return;
        try { if (!w.IsValidLowLevel()) return; } catch { return; }

        var deref = WidgetTreeDumper.Dereference(w);
        if (deref != null && !ReferenceEquals(deref, w))
        {
            WalkAll(deref, depth, maxDepth, lines, maxNodes);
            return;
        }

        string name = Safe(() => w.GetFName().ToString(), "?");
        string cls = w.GetType().Name;
        string text = TextOf(w);
        string extra = "";
        if (cls.IndexOf("Image", StringComparison.OrdinalIgnoreCase) >= 0
            || cls.IndexOf("Icon", StringComparison.OrdinalIgnoreCase) >= 0
            || name.IndexOf("Icon", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            string? raw = null;
            try { raw = GSInputKeyReader.ReadKeyNameFromIcon(w); } catch { }
            if (!string.IsNullOrEmpty(raw))
            {
                string? cn = null;
                try { cn = GSInputKeyReader.TranslateKeyName(raw); } catch { }
                extra = $"{{图标={raw}→{cn ?? "?"}}}";
            }
        }
        string vis = Safe(() => w.GetVisibility().ToString(), "?");
        lines.Add($"{name}[{cls}]({vis}){(text.Length > 0 ? "=" + Cap(text, 80) : "")}{extra}");

        if (w is UPanelWidget panel)
        {
            int n = Safe(() => panel.GetChildrenCount(), 0);
            for (int i = 0; i < n && lines.Count < maxNodes; i++)
                WalkAll(Safe(() => panel.GetChildAt(i), null), depth + 1, maxDepth, lines, maxNodes);
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    // 跳过提示页（页 45）
    // ═══════════════════════════════════════════════════════════════════

    static void DumpSkipPrompt()
    {
        try
        {
            var p = GSUIPagePropWatch.FindPage((int)EnPageID.CommSkip);
            bool showing = p != null && Safe(() => p.IsShowing.Value, false);
            if (showing && !_skipPageDumped)
            {
                _skipPageDumped = true;
                _skipPageSeen = true;
                A11yLog.Info($"{T}-跳过页 页45 UICommSkip 出现（开屏后 +{Sec(Clock.ElapsedMilliseconds - _openMs)}）");
                DumpTree(Safe(() => p!.GetRootBUIWidget(), null), "跳过页");
            }
            else if (!showing && _skipPageSeen && !_skipPageDumpedDismissed)
            {
                _skipPageDumpedDismissed = true;
                A11yLog.Info($"{T}-跳过页 页45 收起（开屏后 +{Sec(Clock.ElapsedMilliseconds - _openMs)}）");
            }
        }
        catch (Exception ex) { LogError("跳过提示页", ex); }
    }

    static bool _skipPageDumpedDismissed;

    // ═══════════════════════════════════════════════════════════════════
    // 按键 / 手柄
    // ═══════════════════════════════════════════════════════════════════

    static readonly int[] Keys = BuildKeys();

    static int[] BuildKeys()
    {
        var l = new List<int> { 0x08, 0x09, 0x0D, 0x1B, 0x20 };
        for (int v = 0x25; v <= 0x28; v++) l.Add(v);           // 方向键
        for (int v = 0x30; v <= 0x39; v++) l.Add(v);           // 0-9
        for (int v = 0x41; v <= 0x5A; v++) l.Add(v);           // A-Z
        for (int v = 0x70; v <= 0x7B; v++) l.Add(v);           // F1-F12
        l.AddRange(new[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5 }); // Shift/Ctrl/Alt（左右）
        return l.ToArray();
    }

    static void ResetKeyBaseline()
    {
        KeyDown.Clear();
        foreach (int vk in Keys) KeyDown[vk] = Down(vk);
    }

    static void ScanKeys(long now)
    {
        try
        {
            foreach (int vk in Keys)
            {
                bool down = Down(vk);
                KeyDown.TryGetValue(vk, out bool was);
                KeyDown[vk] = down;
                if (down == was) continue;
                A11yLog.Info($"{T}-键 {(down ? "按下" : "松开")} {VkName(vk)}（+{Sec(now - _openMs)}）");
            }
        }
        catch (Exception ex) { LogError("扫键盘", ex); }
    }

    static bool Down(int vk)
    {
        try { return (GetAsyncKeyState(vk) & 0x8000) != 0; } catch { return false; }
    }

    static string VkName(int vk)
    {
        switch (vk)
        {
            case 0x08: return "Backspace(0x08)";
            case 0x09: return "Tab(0x09)";
            case 0x0D: return "Enter(0x0D)";
            case 0x1B: return "Esc(0x1B)";
            case 0x20: return "Space(0x20)";
            case 0x25: return "←(0x25)";
            case 0x26: return "↑(0x26)";
            case 0x27: return "→(0x27)";
            case 0x28: return "↓(0x28)";
            case 0xA0: case 0xA1: return "Shift";
            case 0xA2: case 0xA3: return "Ctrl";
            case 0xA4: case 0xA5: return "Alt";
        }
        if (vk >= 0x30 && vk <= 0x39) return $"{(char)vk}(0x{vk:X2})";
        if (vk >= 0x41 && vk <= 0x5A) return $"{(char)vk}(0x{vk:X2})";
        if (vk >= 0x70 && vk <= 0x7B) return $"F{vk - 0x6F}(0x{vk:X2})";
        return $"0x{vk:X2}";
    }

    const ushort PAD_UP = 0x0001, PAD_DOWN = 0x0002, PAD_LEFT = 0x0004, PAD_RIGHT = 0x0008;
    const ushort PAD_START = 0x0010, PAD_BACK = 0x0020, PAD_L3 = 0x0040, PAD_R3 = 0x0080;
    const ushort PAD_LB = 0x0100, PAD_RB = 0x0200, PAD_A = 0x1000, PAD_B = 0x2000, PAD_X = 0x4000, PAD_Y = 0x8000;

    static void ResetPadBaseline()
    {
        _padSeen = false;
        _prevPadButtons = 0;
        PadDown.Clear();
    }

    static void ScanPad(long now)
    {
        if (_padBroken) return;
        try
        {
            int r = XInputGetState(0, out var st);
            if (r != 0) return;   // 没手柄/断线
            ushort cur = st.Gamepad.wButtons;
            if (!_padSeen) { _padSeen = true; _prevPadButtons = cur; return; }
            ushort changed = (ushort)(cur ^ _prevPadButtons);
            if (changed == 0) return;
            _prevPadButtons = cur;
            foreach (var (bit, name) in PadBits)
            {
                if ((changed & bit) == 0) continue;
                bool down = (cur & bit) != 0;
                A11yLog.Info($"{T}-手柄 {(down ? "按下" : "松开")} {name}（+{Sec(now - _openMs)}）");
            }
        }
        catch (Exception ex)
        {
            _padBroken = true;   // 没有 xinput1_4.dll 之类：别每拍都抛一次
            LogError("扫手柄", ex);
        }
    }

    static readonly (ushort Bit, string Name)[] PadBits =
    {
        (PAD_UP, "十字上"), (PAD_DOWN, "十字下"), (PAD_LEFT, "十字左"), (PAD_RIGHT, "十字右"),
        (PAD_START, "Start"), (PAD_BACK, "Back"), (PAD_L3, "L3"), (PAD_R3, "R3"),
        (PAD_LB, "LB"), (PAD_RB, "RB"), (PAD_A, "A"), (PAD_B, "B"), (PAD_X, "X"), (PAD_Y, "Y"),
    };

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("xinput1_4.dll")]
    static extern int XInputGetState(int dwUserIndex, out XINPUT_STATE pState);

    [StructLayout(LayoutKind.Sequential)]
    struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    // ═══════════════════════════════════════════════════════════════════
    // 小工具
    // ═══════════════════════════════════════════════════════════════════

    static T Safe<T>(Func<T> f, T fallback)
    {
        try { return f(); } catch { return fallback; }
    }

    // 全限定：B1UI.GSUI 里也有同名 CultureInfo（全局 using 都引了），裸写会 CS0104
    static string Sec(long ms)
        => (ms / 1000.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "s";

    static string Cap(string s, int max)
        => s.Length <= max ? s : s.Substring(0, max) + $"…（共 {s.Length} 字）";

    static void LogError(string where, Exception ex)
    {
        int n = Interlocked.Increment(ref _errCount);
        if (n <= 10) A11yLog.Warning($"{T} 探针异常（{where}）：{ex.GetType().Name}: {ex.Message}");
    }
}
