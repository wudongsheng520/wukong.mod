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
/// 播报策略（2026-10-08 **三改：焦点/翻页/存亡全改事件驱动，本类不再自建定时器**）：打开页延迟 1.5s 播摘要（等数字动画
/// 滚完）；奖励格子由游戏自己的焦点回调（<c>UIChapterAward.SetFocusItem</c>）驱动，
/// 换一格念一格；翻页由 <c>UIChapterAward.OnSwitchPage</c> 驱动（奖励页念当前件、结束页念提示）；
/// 页面存亡由构造/销毁回调驱动。挂点见 <c>A11yMod/Patches/UIChapterAward.cs</c>。
///
/// <para><b>2026-10-12 存亡口径第二改（任务 3.3）</b>：这页是 keep-alive 页
/// （<c>_decomp-b1ui\B1UI.GSUI\B1GSUIMgr.cs:68</c> 页 53 <c>IsKeepAlive:true</c>）——
/// 关页走 <c>GSE.GSUI\GSUIMgr.cs:234 HideOut()</c>、再开走 <c>:345-355 ResumeShow()</c>，
/// <b>都不重新构造</b>。所以原来那两个"构造/销毁"钩子（<c>UIChapterAward.cs:40/41</c>）
/// 只在首次创建来一次、关页永远不来，第二次通关全靠 2 秒轮询那支顶着。
/// 现在改订页面的 <c>GSUIPage.IsShowing</c>（声明 <c>GSUIPage.cs:130</c>、写点 <c>:326</c>，
/// HideOut 在 <c>:273</c> 置 false、ResumeShow 在 <c>:284</c> 置 true）：
/// true → <see cref="TryStart"/>，false → <see cref="StopListening"/>，每次开关都准。
/// 另挂 <c>OnUIPageHideOutImpl</c>(<c>:878</c>)/<c>OnUIPageResumeShowImpl</c>(<c>:886</c>)
/// 做交叉校验。订法见 <c>A11yMod\Patches\GSUIPagePropWatch.cs</c>。</para>
///
/// （⚠ 本类仍留一个 <see cref="Poll"/> 入口，由 SceneMonitor 那支 2 秒后备表调用：该页**实测不发
/// <c>Evt_UIActived</c>**，而且 <c>IsShowing</c> 与"是不是栈顶"<b>并不等价</b>（页 53 是 Cover 显示
/// 类型，被别的页盖住时 <c>IsShowing</c> 仍是 true）——所以这支 2 秒对账**保留不撤**，
/// 见 <see cref="Poll"/> 的注释。别把"零定时器"读成"没有一个周期性入口"。）
///
/// 页面长相（2026-10-08 用户口述的实机口径 + 反编译 <c>UIChapterAward.OnSwitchPage</c> 对齐）：
/// 这一个结算一共**三个弹窗**——①数据页（章节名/等级/经验/灵光点/灵蕴）②中间那一页（不用管）
/// ③奖励页（一格格物品，手柄十字键在格子之间切换浏览）。**三页共用同一批控件名**（名字一样、
/// 画面不同），所以"读到 TxtItemName 有字"不等于"玩家正看着奖励格子"——这就是
/// <see cref="NotifyFocusChanged"/> 里那道"只在第 3 页（奖励页）开口"的由来。
///
/// 三改的历史（一天里三版，都记在这儿免得后人再踩）：
/// <list type="number">
/// <item>一改修「同一件奖励念到停不下来」（用户实机：第一回通关「获得蚕丝，上品」连念 18 遍、
/// 每遍间隔 **0.800 秒**＝这句话自己念完的时长；29 句播报里 21 句是同一句）。病根是当时轮询里
/// 两处"擦账"：摘要守卫和"读不到名字"都能把"上次念的是哪件"清掉，而擦它的人正是**我们自己
/// 刚念出去的那句话**（它占着被动通道）→ 一停就当新物品再念一遍。</item>
/// <item>二改接用户实机反馈「我在那些格子之间切换，全都变成了排队播报，一点都不跟手」：
/// 奖励格子是玩家十字键按出来的，属**按键触发的反馈** → 改从 <see cref="OnItemChanged"/> 出口
/// （ModMain 接到 <c>A11yTolk.Speak(text, interrupt:true)</c>：打断上一条、不排队）。</item>
/// <item>三改按用户原话「我最讨厌轮询，你就不能找到那个奖励页面的焦点吗？」把**轮询整个删掉**：
/// 反编译找出游戏本来就有的焦点回调（格子 <c>OnGSButtonFocused</c> → <c>DataStore.FocusItem</c>
/// → <c>OnChangeFocusItem</c> → <c>SetFocusItem</c> 写面板），挂它即可——
/// 事件的语义就是"焦点真变了"，<b>连去重都不必靠猜</b>（<c>GSUIBiProp.SetValue</c> 只在真变时回调）。
/// 上一版那个 100ms 定时器是走错了路，已删。</item>
/// </list>
/// </summary>
public static class ChapterAwardAnnouncer
{
    /// <summary>通关结算播报触发（A11yMod 层订阅朗读）。走**被动播报通道**（排队、有哨子保护）：
    /// 摘要 / 结束提示这些"游戏自己说的话"，错过一次没法让游戏再说一遍，绝不能被人掐掉。</summary>
    public static event Action<string>? OnAnnounce;

    /// <summary>奖励格子焦点变化播报（A11yMod 层订阅朗读）。走**跟手**那条路
    /// （<c>A11yTolk.Speak(text, interrupt:true)</c>）：格子是玩家用十字键按出来的，
    /// 属按键触发的反馈，必须立刻打断上一条——2026-10-08 实机反馈"切换格子全变成排队播报"
    /// 就是因为它原来跟摘要共用 <see cref="OnAnnounce"/>（排队）。</summary>
    public static event Action<string>? OnItemChanged;

    static bool _active;
    /// <summary>上一次**真念出口**的物品名。只有 <see cref="TryStart"/>（新一次结算）复位它。
    /// <para>三改之后这笔账基本用不上了——游戏那个焦点回调只在**焦点真变了**时才来
    /// （<c>GSUIBiProp.SetValue</c> 里 <c>GSEquals</c> 把关），所以事件本身就等于"换了一件"。
    /// 留着它是为了挡一种情况：进奖励页那一刻 <see cref="NotifyPageSwitched"/> 先念了当前这件，
    /// 紧接着格子自己的 <c>SetFocusOn()</c> 又可能补一次同件焦点回调 → 那一句不该念第二遍。</para></summary>
    static string? _lastItemName;
    static bool _endAnnounced;      // 结束页"且听下回分解"提示是否已播（防重）
    /// <summary>进奖励页时摘要还在念 → 那件物品先挂着，等通道念空（<see cref="NotifySpeechIdle"/>）
    /// 或玩家自己按键（<see cref="NotifyFocusChanged"/>）再开口。</summary>
    static bool _pendingEntry;
    /// <summary>场次号（2026-09-18 修摘要双播）：每次启动/停止 +1。
    /// 延时 1.5s 的任务醒来先对号——页面反复激活时会起多个任务，
    /// 旧任务醒来看到 _active 又是 true 就会照播（2026-09-18 第四章通关日志实锤：
    /// 32.837/33.388 两次启动 → 34.355/34.898 两次播报）。</summary>
    static int _session;

    // ── 2026-10-12：页面存亡改订 IsShowing（任务 3.3）────────────────────────
    // 反编译实锤：GSUIPage.IsShowing 声明 GSE.GSUI\GSUIPage.cs:130、写点 :326
    // （OnActiveShowingChange 第一句，在 :327-330 那道"值没变就 return"的早退闸之前）；
    // keep-alive 页关/开分别走 GSUIMgr.cs:234 HideOut（→ :273 置 false）与
    // GSUIMgr.cs:345-355 ResumeShow（→ :284 置 true）。

    /// <summary>是否已改由 prop 驱动（页 53 的 <c>IsShowing</c> 订上了）。
    /// <para><b>本类故意恒为 false</b>：页 53 是 keep-alive + Cover 页，"在不在台上"（IsShowing）
    /// 与"是不是栈顶"（<see cref="Poll"/> 用的 <c>GetStackTopUIPage</c>）不等价 —— 被别的页盖住时
    /// IsShowing 仍是 true。播报口径依赖的是<b>栈顶</b>（这是原来就定的口径），所以那支 2 秒对账
    /// 不能撤，这个闸给上层做"要不要把 2 秒心跳整支关掉"的开关时也该读成 false。</para>
    /// <para>留给后续：等实机确认 IsShowing 单独够用（被盖住那一段不会再开口），再把这里改成
    /// <c>=&gt; _eventDriven</c>、并给 <see cref="Poll"/> 加上 <c>if (_eventDriven) return;</c>。</para></summary>
    public static bool EventDriven => false;

    static GSUIPage? _page;
    static GSUIBiProp<bool>? _showingProp;
    static bool _subscribed;
    static readonly GSUIBiProp<bool>.ValueChangedHandler _hShowing = HandleShowingChanged;

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.ChapterAward) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听（mod 重载/卸载时调用）。退订 IsShowing，别让游戏留着 mod 的死回调。</summary>
    public static void Stop()
    {
        StopListening();
        try
        {
            if (_showingProp != null && _hShowing != null) _showingProp.OnValueChanged -= _hShowing;
        }
        catch { }
        _showingProp = null;
        _page = null;
        _subscribed = false;
    }

    static void StopListening()
    {
        _active = false;
        _pendingEntry = false;
        _session++;          // 作废在途的延时播报任务
    }

    /// <summary>外部轮询（SceneMonitor.OnTick 兜底调用）。
    /// <para>这一处**不是**焦点检测，而是"页面在不在栈顶"的兜底闸：
    /// 结算页不发 <c>Evt_UIActived</c>，热重载时补丁还没挂上也能靠它把摘要念出来。
    /// 焦点/翻页/结束提示全部走游戏自己的回调（见 <c>Patches/UIChapterAward.cs</c>），
    /// 它只比一个页面类型名。</para>
    /// <para><b>2026-10-12 保留不撤</b>：即使 <c>IsShowing</c> 已订上，这条腿仍是"栈顶"口径的
    /// 唯一真值源（页 53 被别的页盖住时 IsShowing 仍为 true，而那时不该在听）。
    /// <b>没有</b>加 <c>if (EventDriven) return;</c> —— 与 3.1/3.2 不同，这一处不能撤，
    /// 理由见 <see cref="EventDriven"/>。</para></summary>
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

    // ── 游戏事件入口（补丁转发，全在游戏线程）────────────────────────────

    /// <summary>页面构造好了 / 恢复显示（补丁：<c>UIChapterAward.OnUIPageConstructImpl</c> postfix，
    /// 以及 keep-alive 那条 <c>OnUIPageResumeShowImpl</c> postfix）。2026-10-12 起它多做一件事：
    /// 订页面的 <c>IsShowing</c>。重复调只订一次（<c>_subscribed</c> 闸）。</summary>
    public static void NotifyPageBuilt(GSUIPage page)
    {
        try
        {
            if (page == null) return;
            _page = page;
            EnsureSubscribed();
            TryStart();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[ChapterAward] 订 IsShowing 异常: {ex.GetType().Name}: {ex.Message}");
            TryStart();
        }
    }

    /// <summary>恢复显示（补丁：<c>UIChapterAward.OnUIPageResumeShowImpl</c> postfix，
    /// 由 <c>GSUIPage.cs:281</c> 调 → <c>:284</c> 才把 IsShowing 置 true）。
    /// <b>这才是"第二次通关"的关键那一下</b>：keep-alive 页不重新构造，只有这里会来。
    /// 只起监听、不碰订阅（订阅在 <see cref="NotifyPageBuilt"/> 里做）。</summary>
    public static void NotifyResumed(GSUIPage page) => TryStart();

    /// <summary>页面销毁了 / 关页了（补丁：<c>UIChapterAward.OnUIPageDestructImpl</c> postfix
    /// 与交叉校验的 <c>OnUIPageHideOutImpl</c> postfix）→ 停监听并退订 IsShowing。</summary>
    public static void NotifyPageTornDown(GSUIPage page)
    {
        StopListening();
        try
        {
            if (_showingProp != null && _hShowing != null) _showingProp.OnValueChanged -= _hShowing;
        }
        catch { }
        _showingProp = null;
        _page = null;
        _subscribed = false;
    }

    static void EnsureSubscribed()
    {
        if (_subscribed || _page == null) return;
        _showingProp = _page.IsShowing;
        _showingProp.OnValueChanged += _hShowing;   // 只能 +=（官方用 Delegate.Combine）
        _subscribed = true;
        A11yLog.Info("[ChapterAward] ✅ 已订 page53 的 IsShowing（页面存亡改走游戏自己的 prop，替掉'只有构造钩子'那一条腿）");

        // 坑①：SetValue 值不变不回调（GSUIBiProp.cs:18-34）→ 订上时先读一次 .Value 自己补一次。
        // 此时若页已经在台上（keep-alive 页 ResumeShow 之后重订），会补一次 TryStart。
        if (_page.IsShowing.Value) TryStart();
    }

    /// <summary>IsShowing 变了：true → 起监听；false → 停监听。
    /// <para>⚠ 坑②：<c>StartFadeOut</c>（<c>GSUIPage.cs:700-748</c>）是**先**在 <c>:709</c> 置
    /// <c>IsShowing=false</c>、再播 0.2 秒淡出 —— 所以"已在关"比"已关"早约 0.2 秒，
    /// 这 0.2 秒里的焦点回调不会再开口（可接受：本来就是在关页）。</para>
    /// <para>整体 try/catch：它跑在游戏 <c>SetValue</c> 里，抛出去会把 UI 更新带崩。</para></summary>
    static void HandleShowingChanged(ChangeReason reason, bool oldValue, bool newValue)
    {
        try
        {
            if (newValue) TryStart();
            else StopListening();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[ChapterAward] IsShowing 回调异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>翻页了（补丁：<c>UIChapterAward.OnSwitchPage(int)</c> postfix）。
    /// 反编译实锤的页码：2＝数据页（等级动画）、<b>3＝奖励页</b>（<c>RewardCon</c> 显示、
    /// 奖励格子依次点亮）、4＝结束页。
    /// <para>进奖励页那一下要念当前这件：格子列表是在数据页就填好的
    /// （<c>OnChangeNormalAwardList</c> 里已经 <c>SetFocusItem(ShowItemList[0])</c>），
    /// 而奖励页的 <c>SetFocusOn()</c> 落的往往还是同一件 —— 那一下不会再触发焦点回调
    /// （值没变），所以"进页第一件"必须由翻页事件补上。</para></summary>
    public static void NotifyPageSwitched(GSUIPage page, int pageIdx)
    {
        if (!_active) return;
        A11yLog.Info($"[ChapterAward] 结算页第 {pageIdx} 页（翻页事件）");

        if (pageIdx >= 4)   // 结束页：播提示引导盲人玩家打开行囊查看获得的物品
        {
            if (!_endAnnounced)
            {
                _endAnnounced = true;
                var endText = "本章结束，且听下回分解。可以打开行囊查看获得的物品。按Y键进入下一章。";
                A11yLog.Info($"[ChapterAward] 结束提示: {endText}");
                OnAnnounce?.Invoke(endText);
            }
            return;
        }

        if (pageIdx == 3)   // 奖励页：念当前聚焦的那件
        {
            // 那一刻摘要可能还在念（用户手快，确定按两下就翻到了奖励页）。摘要不能掐
            // （2026-09-18 的教训），但事件路上没有"下一拍"可以等 → 挂起，等通道念空的通知
            // （PassiveSpeech.OnIdle）再补这一句；这中间玩家一按方向键就立刻念（见 NotifyFocusChanged），
            // 跟手优先。
            // 走不了 NVDA 直连的读屏（保益/争渡/老 NVDA）没有 OnIdle 可挂，这里就当"没人在念"直接开口。
            if (SummaryStillSpeaking()) { _pendingEntry = true; return; }
            AnnounceItem(page);
        }
    }

    /// <summary>被动播报念空了（ModMain 把 <c>PassiveSpeech.OnIdle</c> 转过来）：把进奖励页
    /// 那一刻挂起的那一件补上（摘要念完了）。**事件式的"念完了"**，不反复问 <c>IsSpeaking</c>。</summary>
    public static void NotifySpeechIdle()
    {
        if (!_active || !_pendingEntry) return;
        _pendingEntry = false;
        var top = GSG.UIMgr?.GetStackTopUIPage();
        if (top == null || top.GetType().Name != "UIChapterAward") return;
        if (PageIndexOf(top) != 3) return;
        AnnounceItem(top);
    }

    /// <summary>摘要那一句还在不在被动通道里（＝进奖励页那一句要不要先让一下路）。
    /// <para>直连通道上问的是**真话**（哨子没响就是还在念，含排队）；走不了直连的
    /// （Tolk 那条腿）这里恒 false —— 那些读屏退回"跟手优先"，与奖励格子其余行为一致。</para></summary>
    static bool SummaryStillSpeaking() => NvdaDirect.DirectOn && PassiveSpeech.IsSpeaking;

    /// <summary>奖励格子焦点变了（补丁：<c>UIChapterAward.SetFocusItem(DSRoleItem)</c> postfix）。
    /// <para>只在<b>第 3 页（奖励页）</b>开口：三页共用同名控件，数据页那份详情面板可能还留着
    /// 上一次的字（用户 2026-10-08 原话"名字可能是一样的，但画面是不同的"）。</para>
    /// <para>补丁挂在 <c>SetFocusItem</c> 上，它是**写面板那一下**，所以 postfix 里读面板
    /// 一定就是刚聚焦的那件；<c>OnChangeNormalAwardList</c>（数据页填列表）也会调它，
    /// 那种不在第 3 页、按上面的规则自然不开口。</para></summary>
    public static void NotifyFocusChanged(GSUIPage page)
    {
        if (!_active) return;
        if (PageIndexOf(page) != 3) return;
        _pendingEntry = false;   // 玩家自己按键了 → 跟手优先，别再等摘要
        AnnounceItem(page);
    }

    /// <summary>念当前聚焦的奖励（跟手出口）。<c>_lastItemName</c> 只用来挡"同一件连着来两下"，
    /// 不参与"该不该响应"——那由游戏的事件说话。</summary>
    static void AnnounceItem(GSUIPage page)
    {
        var name = Clean(ReadFieldText(page, "TxtItemName"));
        if (string.IsNullOrEmpty(name)) return;                  // 列表还没填好 → 不开口（账也不动）
        if (name == _lastItemName) return;
        _lastItemName = name;

        var quality = Clean(ReadFieldText(page, "TxtItemQuality"));
        var text = string.IsNullOrEmpty(quality) ? $"获得{name}" : $"获得{name}，{quality}";
        A11yLog.Info($"[ChapterAward] 物品: {text}");
        OnItemChanged?.Invoke(text);
    }

    /// <summary>当前结算页页码（<c>DSChapterAward.Page</c>）；读不到给 -1（＝不在任何已知页，不开口）。</summary>
    static int PageIndexOf(GSUIPage page)
    {
        try { return ReadBiPropInt(ReadField(ReadField(page, "DataStore"), "Page")) ?? -1; }
        catch { return -1; }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        int mySession = ++_session;   // 记下本场次号，延时任务醒来对号
        _lastItemName = null;
        _endAnnounced = false;
        _pendingEntry = false;
        A11yLog.Info("[ChapterAward] 通关结算页监听启动");

        // 延迟 1.5s 播摘要（章节名即时、等级/经验有 ~0.75s 数字动画，等滚完读最终值）。
        // 这是一次性的延时任务（不是轮询）；期间页面关闭则 _active=false 静默放弃。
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
                    // 摘要只在仍停留在摘要页（Page<3）时播：热重载时用户可能已在奖励/结束页，
                    // 此时播摘要会与结束提示/格子互相打断抢播（2026-08-15 修复）。
                    if (PageIndexOf(top) >= 3) return;
                    var text = BuildSummaryText(top);
                    if (!string.IsNullOrEmpty(text))
                    {
                        A11yLog.Info($"[ChapterAward] 播报: {text}");
                        OnAnnounce?.Invoke(text!);
                    }
                }
                catch { }
            });
        });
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
