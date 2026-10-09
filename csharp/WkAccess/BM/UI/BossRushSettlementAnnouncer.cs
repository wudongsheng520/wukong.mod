using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommB1;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// Boss 挑战结算页（<c>UIBossRushSettlement</c>／<c>EnPageID.BossRushSettlement</c> = 92）朗读。
///
/// 2026-10-08 用户报：「刚挑战了连战模式，现在是结算页面，没有播报」。
/// 日志实锤（WkAccess.log 07:31:47~07:31:56）：击败二郎显圣真君 → 两声
/// <c>EVT_ui_bossrush_fightrecord_show_p1/p2</c> → <c>MDropMain</c> 激活，之后整段静默；
/// 复查记录.txt 的最后一条正是「已击败 二郎显圣真君」。
/// **为什么整页静默**：全仓搜 <c>BossRushSettlement</c> 只有三处——输入黑名单
/// （<see cref="WkAccess.A11yMod.EnvironmentScanSpeaker"/>，防光标键变扫怪键）、
/// <c>SceneMonitor._knownPages</c>、页面中文名（EnumLocale），**没有任何一行读它的内容**；
/// 复战/连战的既有适配只做到「挑战菜单（90/91）+ 子菜单退层 + 禁制勾选」。
/// 「当时确实停在结算页」的铁证是那两声音效：<c>fightrecord_show_p1/p2</c> 在整个反编译里
/// 只出现在 <c>UIBossRushSettlement.OnUIAniSequenceImpl</c>（ShowP1/ShowP2），分别对应
/// 「耗时新纪录／难度新纪录」（<c>DataStoreComm.IsBetterTime/IsBetterScore</c>，用词见下）。
///
/// 页面结构（反编译 <c>_decomp-b1ui/B1UI.GSUI/</c> 的 UIBossRushSettlement /
/// BossRushSettlementInfoHelper / VIBossRushBattleInfoList / VIBossRushAward 实锤）：
///   ① 状态机 <c>DataStore.CurrentDisplayPageState</c>：Start → Award（有奖励时）→
///      BattleInfo（战绩）→ FuncSelect（功能菜单：再战/重新选择/装备/法术/丹药/泡制/退出）；
///      结算类型 <c>DataStoreComm.SettlementType</c>：Success / Failed / TimeOut。
///   ② 摘要：<c>TxtWinTime_Info/Referee</c>（耗时，形如 <c>5'38"42</c>）、
///      <c>RichTxtName_Info/Referee</c> 与 <c>TxtGroup_Info/Referee</c>（复战=对手名、
///      连战=组名）、难度面板 <c>BI_DifficultyCore_Info</c> 里的 <c>TxtDifficultyTitle</c>
///      （复战连战共用同一条标题「难度」，<c>GSB1UIUtil.GetBossIterationsDifficulty</c> 填的）。
///   ③ 奖励：奖励视图的详情面板 <c>TxtItemName</c>/<c>TxtItemQuality</c>/<c>TxtItemDetail</c>
///      （跟随格子焦点实时改）；数量取 <c>DataStoreComm.DisplayAwardList.Awards</c>（Id+Num）。
///   ④ 战绩：<c>BI_BossRushBattleInfo_List</c> 下 20 多个固定格子——<c>BI_BRInfo_A_0..4</c> 角色、
///      <c>B_0..4</c> 伤害、<c>C_0..4</c> 消耗、<c>BI_BRSkill_1..4</c> 法术、<c>BI_BRTreasure</c> 法宝、
///      <c>BI_BRRZD</c> 精魄；每格是 <c>TxtTitle</c>＋<c>TxtValue</c>（＋<c>TxtValuePercent</c>）。
///
/// 播报策略（2026-10-08 定稿：**第一页保持"跟手念"的原样，第二页（数据页）做适配**）：
///   ① 第一页（奖励页 Award）：进页面念摘要 → **奖励格子跟手念**（焦点换到哪一件就念哪一件：
///      「奖励 名字，品质」）。游戏揭奖动画会把焦点在几件奖励之间来回刷，所以同一件会被念好几遍
///      ——这是原样行为；2026-10-08 当天先做成"每件只念一次"，用户随即要求恢复
///      （原话「恢复到原来的改动，仅限于奖励页面」）。要听完整详情（名字/品质/数量/描述）按 Y。
///   ② 第二页（数据页 BattleInfo）：进页面自动念页头（目标/难度/耗时）＋ 15 项数据
///      ＋ 使出法术/法宝/化身技。数据取页面自己的 <c>SettlementInfoHelper</c>——就是
///      <c>VIBossRushBattleInfoList</c> 往格子里填数的那个对象，标题也是游戏自己的 UIWord 文案
///      （等级/攻击/累计造成伤害/取用丹药…）；拿不到时才回落读格子控件文本。
///   ③ 数据页先等摘要念完再开口（<see cref="SummaryStillSpeaking"/>）：摘要刚开口就被数据页抢断，
///      是 2026-09-18 在通关结算页踩过的坑。奖励页不设这道门（跟手念优先，与恢复前的行为一致）。
///   Y 键随时重听：奖励阶段=当前奖励的完整详情，数据页=整页数据，其余=摘要。
///
/// 2026-10-08 四改（用户原话「连战那个结算奖励页面也是，是不是又用的轮询？」）：**触发方式全部改成
/// 游戏自己的回调**，本类不再有"每 200ms 看一眼"那套——挂点见
/// <c>A11yMod/Patches/UIBossRushSettlement.cs</c>：
///   构造/销毁 → <c>OnUIPageConstructImpl/OnUIPageDestructImpl</c>；
///   摘要 → <c>OnSettlementInitInfoChange</c>（游戏刚把摘要控件填好那一下）；
///   数据页/功能菜单 → <c>DSBossRushSettlement.EndSwitchPageState</c>（阶段动画收尾那一下）；
///   奖励格子 → <c>VIBossRushAward.SetFocusItem</c>（揭奖每换一件都会来的那一下）。
/// 上面那套 200ms 轮询代码**原样留着当保底**：五条钩子只要有一条没挂上，
/// <c>BossRushSettlementPatch</c> 就调 <see cref="SetEventHooks"/>(false)，本类退回轮询（日志写明）。
/// 两条路互斥——定时器只在 <c>_eventsOk == false</c> 时启动，不会重复播报。
/// </summary>
public static class BossRushSettlementAnnouncer
{
    /// <summary>结算页播报（ModMain 接到被动播报通道）。</summary>
    public static event Action<string>? OnAnnounce;

    const string PageType = "UIBossRushSettlement";
    const int FirstDelayMs = 500;      // 页面构造/数据填充要几帧，第一拍稍等
    const int PollMs = 200;
    const int StopAfterMisses = 3;     // 连续几拍找不到页面才认为已离开（防一时取不到就复位重念）

    static bool _active;
    static Timer? _timer;
    static int _misses;

    /// <summary>事件钩子是否全挂上（2026-10-08 四改，由 <c>Patches/UIBossRushSettlement.cs</c> 在挂完补丁后告诉本类）。
    /// <para>true＝全走游戏自己的回调（构造／销毁／数据就位／阶段收尾／奖励焦点），
    /// <b>定时器根本不启动</b>；false＝有钩子没挂上 → 退回上面这套 200ms 轮询兜底。
    /// 两条路的<em>行为</em>是一致的，只是触发方式不同，所以不会重复播报（定时器只在 false 时起）。</para></summary>
    static bool _eventsOk;

    // ── 每场结算的去重状态（TryStart 复位）──
    static bool _diagLogged;
    static bool _summarySpoken;
    static string _state = "";
    /// <summary>上一次念的奖励（名字＋品质，见 <see cref="AnnounceAward"/>）：和它一样就不再开口。
    /// 揭奖动画会把焦点在几件奖励之间来回刷，用"跟上一件比变了没有"当下手判据
    /// ——连续两拍是同一件就不重复念，焦点离开又回来算变了、会再念一遍（原样行为）。</summary>
    static string _lastAwardKey = "";
    static bool _battleSpoken;
    static bool _funcLogged;
    /// <summary>数据页在等摘要念完（事件路上的"挂起"，等 <see cref="NotifySpeechIdle"/> 或一次性兜底到点）。</summary>
    static bool _battlePending;

    // ── "摘要占着喇叭"的窗口（口径同 ChapterAwardAnnouncer：直连通道问真话，其余按字数估）──
    static int _summaryTick;
    static int _summaryMinHoldMs;
    static int _summaryMaxHoldMs;

    // ── 对外 ──

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.BossRushSettlement) TryStart();
    }

    /// <summary>外部轮询（SceneMonitor.OnTick 兜底调用）：热重载后事件通道缺失时补启动。</summary>
    public static void Poll()
    {
        try { if (!_active && FindPage() != null) TryStart(); }
        catch { }
    }

    /// <summary>补丁挂完把结果告诉本类（<c>Patches/UIBossRushSettlement.cs</c> 调）。
    /// 全挂上 → 定时器不启动，全走游戏回调；有没挂上的 → 退回 200ms 轮询。</summary>
    public static void SetEventHooks(bool mounted) => _eventsOk = mounted;

    // ── 游戏事件入口（补丁转发，全在游戏线程）────────────────────────────

    /// <summary>页面构造好了（补丁：<c>UIBossRushSettlement.OnUIPageConstructImpl</c> postfix）。</summary>
    public static void NotifyPageBuilt() => TryStart();

    /// <summary>页面销毁了（补丁：<c>UIBossRushSettlement.OnUIPageDestructImpl</c> postfix）。</summary>
    public static void NotifyPageTornDown()
    {
        if (!_active) return;
        A11yLog.Info("[BossRushSettle] 结算页已销毁，停止监听");
        StopListening();
    }

    /// <summary>结算数据就位（补丁：<c>UIBossRushSettlement.OnSettlementInitInfoChange</c> postfix，
    /// 游戏的处理器里刚把摘要那几个控件填好）→ 念摘要。
    /// <para>奖励页那一路会**更早**来（焦点事件在 <c>InitPage_Award</c> 里就触发，见
    /// <see cref="NotifyAwardFocusChanged"/> 里那句先补摘要），所以这里只做"该念就念"，
    /// <c>_summarySpoken</c> 保证一场结算只念一遍。</para></summary>
    public static void NotifyDataMaybeReady()
    {
        if (!_active) return;
        try { TryAnnounceSummary(); }
        catch (Exception ex) { A11yLog.Info($"[BossRushSettle] 摘要处理异常: {ex.Message}"); }
    }

    /// <summary>阶段切换**收尾**（补丁：<c>DSBossRushSettlement.EndSwitchPageState</c> postfix
    /// ——动画播完、<c>CurrentDisplayPageState</c> 刚写进目标态）：数据页/功能菜单在这里开口。</summary>
    public static void NotifyPageStateSettled()
    {
        if (!_active) return;
        try
        {
            var page = FindPage();
            if (page == null) return;
            var ds = ReflectCache.FieldValue(page, "DataStore");
            var dsc = ReflectCache.FieldValue(page, "DataStoreComm");
            if (dsc == null) return;
            string stype = EnumName(ReflectCache.FieldValue(dsc, "SettlementType"));
            if (string.IsNullOrEmpty(stype) || stype == "None") return;   // 数据层还没填

            DiagOnce(page, ds, dsc, stype);
            TryAnnounceSummary();     // 摘要没念过就先补上（顺序：摘要 → 数据页）
            HandleState(page, ds, dsc);
        }
        catch (Exception ex) { A11yLog.Info($"[BossRushSettle] 阶段处理异常: {ex.Message}"); }
    }

    /// <summary>奖励格子焦点变了（补丁：<c>VIBossRushAward.SetFocusItem</c> postfix；揭奖动画
    /// 每换一件都会来一次——这是**原样行为**，用户 2026-10-08 明确要求保留）。</summary>
    public static void NotifyAwardFocusChanged()
    {
        if (!_active) return;
        try
        {
            // 先补摘要：焦点事件在 InitPage_Award 里就来了（比 OnSettlementInitInfoChange 的
            // postfix 更早），不先开口就会"先念奖励、再念摘要"，顺序反了。
            TryAnnounceSummary();

            var page = FindPage();
            if (page == null) return;
            var ds = ReflectCache.FieldValue(page, "DataStore");
            if (EnumName(ReflectCache.FieldValue(ds, "CurrentDisplayPageState")) != "Award") return;
            AnnounceAward(Root(page));
        }
        catch (Exception ex) { A11yLog.Info($"[BossRushSettle] 奖励处理异常: {ex.Message}"); }
    }

    /// <summary>被动播报念空了（ModMain 把 <c>PassiveSpeech.OnIdle</c> 转过来）：
    /// 等摘要的那句数据页在这里补上。**事件式的"念完了"**，不去反复问 <c>IsSpeaking</c>。</summary>
    public static void NotifySpeechIdle()
    {
        if (!_active || !_battlePending) return;
        _battlePending = false;
        TrySpeakBattleInfo();
    }

    /// <summary>热重载/卸载停止（ModMain.DeInit 调用）。页面还在也不管，本份程序集不再开口。</summary>
    public static void Stop() => StopListening();

    /// <summary>当前是否停在结算页（Y 键用；实时查 UIMgr，不依赖 Evt_UIActived 的开关状态）。</summary>
    public static bool IsCurrentPage() => FindPage() != null;

    /// <summary>Y 键详情：奖励阶段=当前奖励物品名/品质/数量/描述；战绩阶段=完整战绩；其余=摘要。</summary>
    public static string? GetCurrentDetail()
    {
        try
        {
            var page = FindPage();
            if (page == null) return null;
            var ds = ReflectCache.FieldValue(page, "DataStore");
            var dsc = ReflectCache.FieldValue(page, "DataStoreComm");
            var root = Root(page);
            string state = EnumName(ReflectCache.FieldValue(ds, "CurrentDisplayPageState"));

            if (state == "Award")
            {
                var name = ChildText(root, "TxtItemName");
                if (string.IsNullOrEmpty(name)) return null;
                var parts = new List<string> { name! };
                var q = ChildText(root, "TxtItemQuality");
                if (!string.IsNullOrEmpty(q)) parts.Add(q!);
                int num = AwardNumByName(dsc, name!);
                if (num > 1) parts.Add($"{num}个");
                var head = string.Join("，", parts);
                var desc = B1WidgetResolvers.CleanRichText(ChildText(root, "TxtItemDetail"));
                return string.IsNullOrEmpty(desc) ? head : $"{head}。{desc}";
            }

            if (state == "BattleInfo")
            {
                var battle = BuildBattleInfo(root, ds, page);
                if (!string.IsNullOrEmpty(battle)) return battle;
            }

            string stype = EnumName(ReflectCache.FieldValue(dsc, "SettlementType"));
            return BuildSummary(ds, dsc, stype, TargetText(root), SpeakTime(TimeText(root)), root);
        }
        catch { return null; }
    }

    // ── 生命周期 ──

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _misses = 0;
        _diagLogged = false;
        _summarySpoken = false;
        _state = "";
        _lastAwardKey = "";
        _battleSpoken = false;
        _funcLogged = false;
        _summaryTick = 0;
        _summaryMinHoldMs = 0;
        _summaryMaxHoldMs = 0;
        _battlePending = false;
        A11yLog.Info("[BossRushSettle] 结算页监听启动");
        if (_eventsOk)
        {
            // 事件路：构造/数据就位/阶段收尾/奖励焦点都由游戏回调进来，这里不起任何表
            A11yLog.Info("[BossRushSettle] 事件驱动：不起定时器（钩子见 Patches/UIBossRushSettlement.cs）");
            return;
        }
        A11yLog.Info("[BossRushSettle] 兜底：事件钩子没挂全，退回 200ms 轮询");
        try { _timer = new Timer(_ => Tick(), null, FirstDelayMs, PollMs); }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BossRushSettle] 定时器启动失败: {ex.Message}");
            _active = false;
        }
    }

    static void StopListening()
    {
        if (!_active && _timer == null) return;
        _active = false;
        _battlePending = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>轮询兜底那一拍（**只在事件钩子没挂全时才会跑**）。</summary>
    static void Tick()
    {
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    if (!_active || _eventsOk) return;
                    var page = FindPage();
                    if (page == null)
                    {
                        if (++_misses >= StopAfterMisses)
                        {
                            A11yLog.Info("[BossRushSettle] 结算页已离开，停止监听");
                            StopListening();
                        }
                        return;
                    }
                    _misses = 0;
                    PollPage(page);
                }
                catch (Exception ex) { A11yLog.Info($"[BossRushSettle] 轮询异常: {ex.Message}"); }
            });
        }
        catch { }
    }

    // ── 主逻辑 ──

    /// <summary>轮询兜底用的每拍入口（事件路走 <see cref="NotifyPageStateSettled"/> 等回调）。</summary>
    static void PollPage(GSUIPage page)
    {
        var ds = ReflectCache.FieldValue(page, "DataStore");
        var dsc = ReflectCache.FieldValue(page, "DataStoreComm");
        if (dsc == null) return;

        string stype = EnumName(ReflectCache.FieldValue(dsc, "SettlementType"));
        if (string.IsNullOrEmpty(stype) || stype == "None") return;   // 数据层还没填（页面刚构造）

        DiagOnce(page, ds, dsc, stype);
        TryAnnounceSummary();
        HandleState(page, ds, dsc);
    }

    /// <summary>首次拿到数据时打一遍控件树转储（排查用，一场结算一次）。</summary>
    static void DiagOnce(GSUIPage page, object? ds, object? dsc, string stype)
    {
        if (_diagLogged) return;
        _diagLogged = true;
        try { DumpOnce(page, ds, dsc, stype); } catch { }
    }

    /// <summary>摘要：等目标或用时就位再念（<c>InitPage_Common/Success</c> 两个填充点都在状态切换前）。
    /// <para>事件路和轮询路共用这一个入口，<c>_summarySpoken</c> 保证一场结算只念一遍；
    /// 奖励焦点事件会先调它一次，免得"奖励先出声、摘要后出声"。</para></summary>
    static void TryAnnounceSummary()
    {
        if (_summarySpoken) return;

        var page = FindPage();
        if (page == null) return;
        var ds = ReflectCache.FieldValue(page, "DataStore");
        var dsc = ReflectCache.FieldValue(page, "DataStoreComm");
        if (dsc == null) return;

        string stype = EnumName(ReflectCache.FieldValue(dsc, "SettlementType"));
        if (string.IsNullOrEmpty(stype) || stype == "None") return;

        var root = Root(page);
        var target = TargetText(root);
        var time = SpeakTime(TimeText(root));
        if (string.IsNullOrEmpty(target) && string.IsNullOrEmpty(time)) return;   // 还没填

        var summary = BuildSummary(ds, dsc, stype, target, time, root);
        if (string.IsNullOrEmpty(summary)) return;

        _summarySpoken = true;
        A11yLog.Info($"[BossRushSettle] 结算摘要: {summary}");
        MarkSummarySpeaking(summary!);   // 先登记"摘要占着喇叭"，再开口
        Speak(summary!);
    }

    /// <summary>阶段分流（事件路与轮询路共用）。</summary>
    static void HandleState(GSUIPage page, object? ds, object? dsc)
    {
        var root = Root(page);

        // ② 阶段
        string state = EnumName(ReflectCache.FieldValue(ds, "CurrentDisplayPageState"));
        if (state != _state)
        {
            _state = state;
            A11yLog.Info($"[BossRushSettle] 阶段 -> {(string.IsNullOrEmpty(state) ? "?" : state)}");
        }

        if (state == "Award")
        {
            // 阶段就位时补一次"当前聚焦的那一件"：奖励列表在数据页就聚焦过第 0 件
            // （InitPage_Award → UpdateAward → SetFocusItem(item0)），揭奖动画收尾的
            // ResetFocus() 落的往往还是同一件——焦点值没变就**不会有焦点回调**，
            // 所以这一下只能由阶段收尾事件补（老轮询也是每拍这么看的，去重在 AnnounceAward 里）。
            AnnounceAward(root);
        }
        else if (state == "BattleInfo")
        {
            if (!_battleSpoken)
            {
                if (!SummaryStillSpeaking())
                {
                    TrySpeakBattleInfo();
                }
                else if (_eventsOk)
                {
                    DeferBattleInfo();   // 事件路没有"下一拍"，挂起等摘要念完（OnIdle 或一次性兜底）
                }
                // 轮询路：什么都不做，下一拍自然再看（原样）
            }
        }
        else if (state == "FuncSelect" && !_funcLogged)
        {
            _funcLogged = true;
            LogFuncMenu(root);
        }
    }

    /// <summary>念数据页（整页战绩）。一场结算只念一次（读不到也算念过，与轮询路口径一致）。</summary>
    static void TrySpeakBattleInfo()
    {
        if (_battleSpoken) return;
        var page = FindPage();
        if (page == null) return;
        var ds = ReflectCache.FieldValue(page, "DataStore");
        var root = Root(page);

        _battleSpoken = true;
        var battle = BuildBattleInfo(root, ds, page);
        if (string.IsNullOrEmpty(battle))
        {
            A11yLog.Info("[BossRushSettle] 数据页读不到内容（对照上面的控件树转储找断点）");
            return;
        }
        A11yLog.Info($"[BossRushSettle] 数据页: {battle}");
        Speak(battle!);
    }

    /// <summary>数据页要等摘要念完（2026-09-18 通关结算页踩过的坑），但事件路上没有"下一拍"可等：
    /// <list type="number">
    /// <item>主力：<see cref="PassiveSpeech.OnIdle"/>——直连通道由哨子确认念完，最准（<see cref="NotifySpeechIdle"/>）；</item>
    /// <item>兜底：**一次性**延时到摘要的估时窗（只在通道不是直连、OnIdle 不会来时用得上）。
    /// 这是一次性延时，不是轮询。</item>
    /// </list></summary>
    static void DeferBattleInfo()
    {
        if (_battlePending) return;
        _battlePending = true;

        int elapsed = Environment.TickCount - _summaryTick;
        int wait = _summaryMinHoldMs - elapsed;
        if (wait < 200) wait = 200;

        var mySession = _summaryTick;   // 用摘要时刻当"这一场"的代号：换场/停听即作废
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(wait);
                FThreading.RunOnGameThread(() =>
                {
                    if (!_active || !_battlePending || mySession != _summaryTick) return;
                    _battlePending = false;
                    TrySpeakBattleInfo();
                });
            }
            catch { }
        });
    }

    /// <summary>摘要文本：模式 + 结果 + 目标 + 耗时 + 难度 + 新纪录 + 禁制。
    /// 用词一律取游戏自己的（FUStUIWordDesc 实锤）：目标 2284 / 难度 2285 / 耗时 2286；
    /// 「难度」是那张数值面板的正式标题（<c>BOSS_SETTLEMENT_TITLE_DIFFICULTY</c>，复战连战共用），
    /// 所以复战、连战都说「难度」——2026-10-08 之前连战念的「评分」在游戏文案表里根本不存在。</summary>
    static string? BuildSummary(object? ds, object? dsc, string stype, string? target, string? time, UWidget? root)
    {
        string mode = ModeName(EnumName(ReflectCache.FieldValue(ds, "RealBossRushType")));
        var parts = new List<string> { mode + ResultSuffix(stype) };
        if (!string.IsNullOrEmpty(target)) parts.Add((mode == "复战" ? "对手 " : "目标 ") + target);
        if (!string.IsNullOrEmpty(time)) parts.Add("耗时 " + time);

        var diff = DifficultyText(root);
        if (!string.IsNullOrEmpty(diff)) parts.Add("难度 " + diff);

        if (BoolProp(ReflectCache.FieldValue(dsc, "IsBetterTime"))) parts.Add("耗时新纪录");
        if (BoolProp(ReflectCache.FieldValue(dsc, "IsBetterScore"))) parts.Add("难度新纪录");

        var debuff = BuildDebuffText(ds);
        if (!string.IsNullOrEmpty(debuff)) parts.Add("禁制 " + debuff);

        return "Boss战结算。" + string.Join("。", parts) + "。";
    }

    /// <summary>连战禁制名（`BossRushBattleData.DebuffList` → `GetBossRushDebuffDesc(id).DebuffName`，
    /// 表字段是本地化 key，必须过 ResolveLocKey；与 BossIterationsDebuffAnnouncer 同链路）。</summary>
    static string? BuildDebuffText(object? ds)
    {
        try
        {
            var bd = ReflectCache.FieldValue(ds, "BossRushBattleData");
            if (ReflectCache.FieldValue(bd, "DebuffList") is not System.Collections.IEnumerable list) return null;
            var names = new List<string>();
            foreach (var o in list)
            {
                if (o is not int id || id <= 0) continue;
                var n = B1WidgetResolvers.ResolveLocKey(GameDBRuntime.GetBossRushDebuffDesc(id)?.DebuffName);
                if (!string.IsNullOrEmpty(n)) names.Add(n!);
            }
            return names.Count > 0 ? string.Join("、", names) : null;
        }
        catch { return null; }
    }

    /// <summary>难度名（复战=行者/入圣…，连战=说难也难/却难却难…；同一张面板，游戏标题词都是「难度」）。
    /// 注意 <c>BI_DifficultyCore_Info/Referee</c> 是嵌套 UUserWidget，<c>TxtDifficultyTitle</c> 在它
    /// **自己那棵树**里——普通深搜穿不进去（2026-10-08 修：摘要里这句一直是哑的），
    /// 得靠 <see cref="FindChildDeep"/> 里那口原生 GetWidgetFromName。</summary>
    static string? DifficultyText(UWidget? root)
        => ChildText(FindChild(root, "BI_DifficultyCore_Info"), "TxtDifficultyTitle")
           ?? ChildText(FindChild(root, "BI_DifficultyCore_Referee"), "TxtDifficultyTitle");

    /// <summary>奖励格子念一件（「奖励 名字，品质」）。2026-10-08 四改：触发方由 200ms 轮询
    /// 换成游戏自己的 <c>VIBossRushAward.SetFocusItem</c> 回调（见
    /// <c>Patches/UIBossRushSettlement.cs</c>），本方法只管念。
    /// <para><b>下手判据</b>：与上一次念的那件比有没有变（<see cref="_lastAwardKey"/>）。
    /// 游戏揭奖动画（<c>VIBossRushAward.PlayAwardAnim</c>）会把焦点在几件奖励之间来回刷，
    /// 所以连续同一件不重复开口、来回跳一次就念一次——<b>原样行为</b>
    /// （2026-10-08 当天做过"每件只念一次"，用户要求恢复，见类注释）。</para>
    /// <para><b>数量不在这里念</b>（原样如此）：数量只在按 Y 看详情时说，
    /// 见 <see cref="GetCurrentDetail"/>。</para></summary>
    static void AnnounceAward(UWidget? root)
    {
        var name = ChildText(root, "TxtItemName");
        if (string.IsNullOrEmpty(name)) return;

        var quality = ChildText(root, "TxtItemQuality");
        var key = name + "|" + quality;
        if (key == _lastAwardKey) return;
        _lastAwardKey = key;

        var text = string.IsNullOrEmpty(quality) ? $"奖励 {name}" : $"奖励 {name}，{quality}";
        A11yLog.Info($"[BossRushSettle] 奖励条目: {text}");
        Speak(text);
    }

    /// <summary>奖励清单（`DataStoreComm.DisplayAwardList` = GSUIBiProp&lt;AwardList&gt;；
    /// <c>Awards</c> 是 protobuf 生成的**属性**，早先只按字段读，所以「奖励件数」一直是 0）。</summary>
    static AwardList? AwardListOf(object? dsc)
    {
        try { return ReflectCache.BiPropValue(ReflectCache.FieldValue(dsc, "DisplayAwardList")) as AwardList; }
        catch { return null; }
    }

    /// <summary>奖励数量：清单里按名字对上那一件。</summary>
    static int AwardNumByName(object? dsc, string name)
    {
        try
        {
            var al = AwardListOf(dsc);
            if (al?.Awards == null) return 0;
            foreach (var it in al.Awards)
            {
                if (it == null || it.Id <= 0) continue;
                if (BagItemTracker.ResolveItemName(it.Id) == name) return it.Num;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>数据页（结算第二页）文本：页头（目标/难度/耗时）＋ 15 项数据
    /// ＋ 使出法术/使出法宝/使出化身技。
    ///
    /// 数据源优先 <c>UIBossRushSettlement.SettlementInfoHelper</c>（<c>BossRushSettlementInfoHelper</c>）：
    /// 它就是 <c>VIBossRushBattleInfoList</c> 往 <c>BI_BRInfo_A_0..C_4</c> 格子里填数的那个对象，
    /// 每个 <c>GetXxx(out FText 标题)</c> 返回的标题正是格子上的游戏 UIWord 文案
    /// （等级/攻击/生命/气力/法力/累计造成伤害/单次最高伤害/暴击伤害/造成持续伤害/累计承受伤害/
    /// 取用丹药/饮酒/闪身/化解攻击/使出四段棍——2026-10-08 用户 OCR 与 FUStUIWordDesc 表逐条对齐）。
    /// 拿不到这个对象时才回落去读格子控件文本（见 <see cref="BattleStatsFromWidgets"/>）。
    /// </summary>
    static string? BuildBattleInfo(UWidget? root, object? ds, GSUIPage page)
    {
        var parts = new List<string>();

        // 页头：目标 + 难度 + 耗时（都取屏幕上那份文本）
        var target = TargetText(root);
        if (!string.IsNullOrEmpty(target)) parts.Add("目标 " + target);
        var diff = DifficultyText(root);
        if (!string.IsNullOrEmpty(diff)) parts.Add("难度 " + diff);
        var time = SpeakTime(TimeText(root));
        if (!string.IsNullOrEmpty(time)) parts.Add("耗时 " + time);

        // 15 项数据
        var stats = BattleStats(page);
        if (stats.Count == 0)
        {
            stats = BattleStatsFromWidgets(root);
            if (stats.Count > 0)
                A11yLog.Info("[BossRushSettle] 数据项走控件文本兜底（SettlementInfoHelper 取不到）");
        }
        parts.AddRange(stats);

        var skill = SkillLine(page, ds);
        if (!string.IsNullOrEmpty(skill)) parts.Add(skill!);

        if (parts.Count == 0) return null;
        return string.Join("。", parts) + "。";
    }

    /// <summary>数据页 15 项数据（helper 的 GetXxx，顺序＝屏幕上从左上到右下的格子顺序）。
    /// 一页只读一次，反射句柄走 ReflectCache 缓存。</summary>
    static readonly string[] StatGetters =
    {
        "GetLevel", "GetATK", "GetMaxHp", "GetMaxStamina", "GetMaxMp",
        "GetTotalDamage", "GetHightestDamage", "GetCriticalDmg", "GetElemDotDmg", "GetTotalBeDamaged",
        "GetItemCount", "GetWineCount", "GetRollCount", "GetDefuseCount", "GetFourPeCount",
    };

    /// <summary>这两项格子后面还有一个占比（TxtValuePercent），其余没有。</summary>
    static readonly HashSet<string> PercentStats = new() { "GetCriticalDmg", "GetElemDotDmg" };

    static List<string> BattleStats(GSUIPage page)
    {
        var parts = new List<string>();
        try
        {
            var helper = ReflectCache.FieldValue(page, "SettlementInfoHelper");
            if (helper == null) return parts;
            foreach (var method in StatGetters)
                AddStat(parts, helper, method, PercentStats.Contains(method));
        }
        catch (Exception ex) { A11yLog.Warning($"[BossRushSettle] 数据项读取异常: {ex.Message}"); }
        return parts;
    }

    /// <summary>一项数据：`GetXxx(out FText 标题)` → 「标题 数值」，暴击/持续伤害再带占比
    /// （占比是伤害占比，形如 25.7，游戏页面上显示成 `22216(25.7%)`）。</summary>
    static void AddStat(List<string> parts, object helper, string method, bool percent)
    {
        var mi = ReflectCache.Method(helper.GetType(), method);
        if (mi == null) return;
        var args = new object?[mi.GetParameters().Length];
        object? value;
        try { value = mi.Invoke(helper, args); } catch { return; }

        var title = TextOf(args.Length > 0 ? args[0] : null);
        var v = TextOf(value);
        if (string.IsNullOrEmpty(v)) return;
        var line = string.IsNullOrEmpty(title) ? v! : $"{title} {v}";

        if (percent && args.Length > 1)
        {
            var pct = TextOf(args[1]);
            if (!string.IsNullOrEmpty(pct)) line += $"，占百分之 {pct}";
        }
        parts.Add(line);
    }

    /// <summary>数据页兜底：直接读格子控件文本（`BI_BRInfo_A/B/C_0..4` 的 TxtTitle/TxtValue）。</summary>
    static List<string> BattleStatsFromWidgets(UWidget? root)
    {
        var parts = new List<string>();
        if (root == null) return parts;
        foreach (var prefix in new[] { "BI_BRInfo_A_", "BI_BRInfo_B_", "BI_BRInfo_C_" })
        {
            var g = GroupText(root, prefix, 5);
            if (!string.IsNullOrEmpty(g)) parts.AddRange(g!.Split('。'));
        }
        return parts;
    }

    /// <summary>一组战绩格子（`前缀{0..count-1}`），每格读 `TxtTitle`＋`TxtValue`（＋`TxtValuePercent`）。</summary>
    static string? GroupText(UWidget? root, string prefix, int count)
    {
        var items = new List<string>();
        for (int i = 0; i < count; i++)
        {
            var cell = FindChild(root, prefix + i);
            if (cell == null) continue;
            var title = ChildText(cell, "TxtTitle");
            var value = ChildText(cell, "TxtValue");
            if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(value)) continue;
            var s = string.IsNullOrEmpty(title) ? (value ?? "") : $"{title} {value}";
            var pct = ChildText(cell, "TxtValuePercent");
            if (!string.IsNullOrEmpty(pct)) s += $"，占百分之 {pct}";
            items.Add(s);
        }
        return items.Count > 0 ? string.Join("。", items) : null;
    }

    /// <summary>法术（`BattleStyleInfo.SpellList`：CastId+CastCount，名字走物品表，类型走 SpellDesc.Type）
    /// 与法宝/精魄（`FabaoInfo`/`SoulInfo`）。格子本身只有图标＋次数，没有文字名，只能查表补。</summary>
    static string? SkillText(object? ds)
    {
        try
        {
            var style = ReflectCache.FieldValue(ReflectCache.FieldValue(ds, "BossRushBattleData"), "BattleStyleInfo");
            if (style == null) return null;
            var items = new List<string>();

            if (ReflectCache.FieldValue(style, "SpellList") is System.Collections.IEnumerable spells)
            {
                foreach (var sp in spells)
                {
                    int id = IntField(sp, "CastId");
                    if (id <= 0) continue;
                    int cnt = IntField(sp, "CastCount");
                    var nm = SpellName(id);
                    items.Add(string.IsNullOrEmpty(nm) ? $"{SpellTypeName(id)} {cnt}次" : $"{nm} {cnt}次");
                }
            }

            var fabao = ReflectCache.FieldValue(style, "FabaoInfo");
            if (fabao != null)
            {
                int id = IntField(fabao, "CastId");
                if (id > 0)
                {
                    var nm = BagItemTracker.ResolveEquipName(id) ?? BagItemTracker.ResolveItemName(id);
                    items.Add((string.IsNullOrEmpty(nm) ? "法宝" : $"法宝 {nm}") + $" {IntField(fabao, "CastCount")}次");
                }
            }

            var soul = ReflectCache.FieldValue(style, "SoulInfo");
            if (soul != null)
            {
                int id = IntField(soul, "CastId");
                if (id > 0)
                {
                    var nm = BagItemTracker.ResolveSoulSkillName(id) ?? BagItemTracker.ResolveItemName(id);
                    items.Add((string.IsNullOrEmpty(nm) ? "精魄" : $"精魄 {nm}") + $" {IntField(soul, "CastCount")}次");
                }
            }

            return items.Count > 0 ? string.Join("，", items) : null;
        }
        catch { return null; }
    }

    /// <summary>使出法术/使出法宝/使出化身技：格子只有图标＋次数（<c>VIBossRushBattleSkillInfo</c>
    /// 只往 ImgIcon/TxtNum 里填），名字只能查物品表补。取数走 helper 的
    /// <c>GetSpellInfo1..4</c>（1..4 = 奇术/身法/毫毛/变身，与游戏同一套 <c>SpellType</c> 过滤）／
    /// <c>GetFaBaoInfo</c>／<c>GetSoulInfo</c>；helper 取不到时回落 <see cref="SkillText"/>。
    /// 三个组名都是游戏自己的 UIWord（FUStUIWordDesc：使出法术 2292 / 使出法宝 2293 / 使出化身技 2294）。</summary>
    static string? SkillLine(GSUIPage page, object? ds)
    {
        var helper = ReflectCache.FieldValue(page, "SettlementInfoHelper");
        if (helper == null) return SkillText(ds);

        var groups = new List<string>();

        var spells = new List<string>();
        foreach (var m in new[] { "GetSpellInfo1", "GetSpellInfo2", "GetSpellInfo3", "GetSpellInfo4" })
        {
            SkillOf(helper, m, out int sid, out int scnt);
            if (sid <= 0) continue;
            var snm = BagItemTracker.ResolveItemName(sid);
            spells.Add(string.IsNullOrEmpty(snm) ? $"{scnt}次" : $"{snm} {scnt}次");
        }
        if (spells.Count > 0) groups.Add("使出法术：" + string.Join("，", spells));

        SkillOf(helper, "GetFaBaoInfo", out int fid, out int fcnt);
        if (fid > 0)
        {
            var fnm = BagItemTracker.ResolveEquipName(fid) ?? BagItemTracker.ResolveItemName(fid);
            groups.Add("使出法宝：" + (string.IsNullOrEmpty(fnm) ? $"{fcnt}次" : $"{fnm} {fcnt}次"));
        }

        SkillOf(helper, "GetSoulInfo", out int kid, out int kcnt);
        if (kid > 0)
        {
            var knm = BagItemTracker.ResolveSoulSkillName(kid) ?? BagItemTracker.ResolveItemName(kid);
            groups.Add("使出化身技：" + (string.IsNullOrEmpty(knm) ? $"{kcnt}次" : $"{knm} {kcnt}次"));
        }

        return groups.Count > 0 ? string.Join("。", groups) : null;
    }

    /// <summary>`GetSpellInfoX/GetFaBaoInfo/GetSoulInfo`(out int 物品id, out int 次数) → id/次数。</summary>
    static void SkillOf(object helper, string method, out int id, out int count)
    {
        id = 0;
        count = 0;
        var mi = ReflectCache.Method(helper.GetType(), method);
        if (mi == null) return;
        var args = new object?[] { 0, 0 };
        try
        {
            var ok = mi.Invoke(helper, args);
            if (ok is bool b && !b) return;
        }
        catch { return; }
        id = ToInt(args[0]);
        count = ToInt(args[1]);
    }

    /// <summary>法术名：物品表 `GetItemDesc(CastId).Name`（游戏填充法术名同源，已本地化）。</summary>
    static string? SpellName(int spellId)
    {
        try { return BagItemTracker.ResolveItemName(spellId); }
        catch { return null; }
    }

    /// <summary>法术类型：`SpellDesc.Type`（QiShu/ShenFa/HaoMao/BianShen，与游戏
    /// `GetSpellInfo1..4` 用的同一套枚举；取不到就叫「法术」）。</summary>
    static string SpellTypeName(int spellId)
    {
        try
        {
            var t = ReflectCache.PropValue(GameDBRuntime.GetSpellDesc(spellId), "Type")?.ToString();
            switch (t)
            {
                case "QiShu": return "奇术";
                case "ShenFa": return "身法";
                case "HaoMao": return "毫毛";
                case "BianShen": return "变身";
            }
        }
        catch { }
        return "法术";
    }

    /// <summary>功能菜单：只写诊断（菜单项是普通按钮，走通用焦点通道念；这里留一行便于核对）。</summary>
    static void LogFuncMenu(UWidget? root)
    {
        var parts = new List<string>();
        foreach (var cname in new[] { "BI_BossRushFuncFirMenu", "BI_BossRushFuncSecMenu" })
        {
            var con = FindChild(root, cname);
            if (con == null) { parts.Add($"{cname}=没找到"); continue; }
            var texts = new List<string>();
            CollectTexts(con, 0, 6, texts, 40);
            parts.Add($"{cname}[{string.Join("/", texts)}]");
        }
        A11yLog.Info($"[BossRushSettle] 功能菜单: {string.Join(" ", parts)} 提示='{ChildText(root, "TxtTips") ?? ""}'");
    }

    // ── 诊断转储（每场一次，Info 级；正式结论都靠它对照） ──

    static void DumpOnce(GSUIPage page, object? ds, object? dsc, string stype)
    {
        try
        {
            A11yLog.Info($"[BossRushSettle] 页面={page.GetType().Name} 结算类型={stype}"
                + $" 模式={EnumName(ReflectCache.FieldValue(ds, "RealBossRushType"))}"
                + $" 阶段={EnumName(ReflectCache.FieldValue(ds, "CurrentDisplayPageState"))}"
                + $" 新纪录用时={(BoolProp(ReflectCache.FieldValue(dsc, "IsBetterTime")) ? "是" : "否")}"
                + $" 新纪录评分={(BoolProp(ReflectCache.FieldValue(dsc, "IsBetterScore")) ? "是" : "否")}"
                + $" 奖励件数={AwardCount(dsc)}");

            var lines = new List<string>();
            DumpTree(Root(page), 0, 8, lines, 60, new HashSet<string>());
            A11yLog.Info($"[BossRushSettle] 控件树文本({lines.Count}): " + string.Join(" | ", lines));
        }
        catch (Exception ex) { A11yLog.Info($"[BossRushSettle] 转储异常: {ex.Message}"); }
    }

    static int AwardCount(object? dsc)
    {
        try
        {
            var al = AwardListOf(dsc);
            return al?.Awards?.Count ?? 0;
        }
        catch { return 0; }
    }

    /// <summary>控件树转储（`名字=文本`，只看有名字的节点，最多 maxNodes 条）。</summary>
    static void DumpTree(UWidget? w, int depth, int maxDepth, List<string> outp, int maxNodes, HashSet<string> seen)
    {
        if (w == null || depth > maxDepth || outp.Count >= maxNodes) return;
        try { if (!w.IsValidLowLevel()) return; } catch { return; }

        var deref = WidgetTreeDumper.Dereference(w);
        if (deref != null && !ReferenceEquals(deref, w))
        {
            DumpTree(deref, depth, maxDepth, outp, maxNodes, seen);
            return;
        }

        string name = "", text = "";
        try { name = w.GetFName().ToString(); } catch { }
        try { text = WidgetText(w) ?? ""; } catch { }
        if (!string.IsNullOrEmpty(name))
        {
            var line = string.IsNullOrEmpty(text) ? name : $"{name}={text}";
            if (seen.Add(line)) outp.Add(line);
        }

        if (w is UPanelWidget panel)
        {
            int n = 0;
            try { n = panel.GetChildrenCount(); } catch { }
            for (int i = 0; i < n && outp.Count < maxNodes; i++)
                DumpTree(panel.GetChildAt(i), depth + 1, maxDepth, outp, maxNodes, seen);
        }
    }

    /// <summary>只收文本（诊断菜单/容器用）。</summary>
    static void CollectTexts(UWidget? w, int depth, int maxDepth, List<string> outp, int maxNodes)
    {
        if (w == null || depth > maxDepth || outp.Count >= maxNodes) return;
        try { if (!w.IsValidLowLevel()) return; } catch { return; }

        var deref = WidgetTreeDumper.Dereference(w);
        if (deref != null && !ReferenceEquals(deref, w))
        {
            CollectTexts(deref, depth, maxDepth, outp, maxNodes);
            return;
        }

        var t = WidgetText(w);
        if (!string.IsNullOrEmpty(t) && !outp.Contains(t!)) outp.Add(t!);

        if (w is UPanelWidget panel)
        {
            int n = 0;
            try { n = panel.GetChildrenCount(); } catch { }
            for (int i = 0; i < n && outp.Count < maxNodes; i++)
                CollectTexts(panel.GetChildAt(i), depth + 1, maxDepth, outp, maxNodes);
        }
    }

    // ── 读取工具 ──

    static GSUIPage? FindPage()
    {
        try
        {
            var mgr = GSG.UIMgr;
            if (mgr == null) return null;
            var pages = mgr.GetAllShowingPage();
            if (pages != null)
                foreach (var p in pages)
                    if (p != null && p.GetType().Name == PageType) return p;
            var top = mgr.GetStackTopUIPage();
            if (top != null && top.GetType().Name == PageType) return top;
        }
        catch { }
        return null;
    }

    /// <summary>页面控件树根（页面字段 `RootUserWidget`；取不到退回框架的 `GetRootBUIWidget()`）。</summary>
    static UWidget? Root(GSUIPage page)
    {
        try
        {
            if (ReflectCache.FieldValue(page, "RootUserWidget") is UWidget r && r.IsValidLowLevel()) return r;
        }
        catch { }
        try
        {
            var m = ReflectCache.Method(page.GetType(), "GetRootBUIWidget");
            if (m?.Invoke(page, null) is UWidget v && v.IsValidLowLevel()) return v;
        }
        catch { }
        return null;
    }

    /// <summary>按名字找控件（含嵌套 UUserWidget 内部，见 <see cref="FindChildDeep"/>）。
    /// 只走 <c>WidgetTreeDumper.FindChildByName</c> 时，`BI_DifficultyCore_Info` 里的
    /// `TxtDifficultyTitle`、`BI_BossRushBattleInfo_List` 里的 `BI_BRInfo_A_0` 这类控件找不到
    /// （它们是嵌套 UUserWidget 自己那棵树里的孩子，普通深搜穿不进去）。</summary>
    static UWidget? FindChild(UWidget? root, string name) => FindChildDeep(root, name, 0);

    /// <summary>深查找：① 常规深搜整棵树；② 把当前 UUserWidget 当根，用游戏那口
    /// <c>GSUIUtil.FindChildWidget</c>（= 原生 <c>GetWidgetFromName</c>，只搜本控件自己的 WidgetTree）再搜一次；
    /// ③ 递归每个孩子（面板里可能还挂着别的 UUserWidget）。</summary>
    static UWidget? FindChildDeep(UWidget? root, string name, int depth)
    {
        if (root == null || depth > 6) return null;
        try { if (!root.IsValidLowLevel()) return null; } catch { return null; }

        try
        {
            var hit = WidgetTreeDumper.FindChildByName(root, name);
            if (hit != null) return hit;
        }
        catch { }

        if (root is UUserWidget uw)
        {
            try
            {
                var hit = GSUIUtil.FindChildWidget(uw, name);
                if (hit != null && hit.IsValidLowLevel()) return hit;
            }
            catch { }
        }

        if (root is UPanelWidget panel)
        {
            int n = 0;
            try { n = panel.GetChildrenCount(); } catch { }
            for (int i = 0; i < n; i++)
            {
                var hit = FindChildDeep(panel.GetChildAt(i), name, depth + 1);
                if (hit != null) return hit;
            }
        }
        return null;
    }

    static string? ChildText(UWidget? parent, string name)
        => parent == null ? null : WidgetText(FindChild(parent, name));

    static string? TargetText(UWidget? root)
        => FirstText(root, "RichTxtName_Info", "TxtGroup_Info", "RichTxtName_Referee", "TxtGroup_Referee");

    static string? TimeText(UWidget? root)
        => FirstText(root, "TxtWinTime_Info", "TxtWinTime_Referee");

    static string? FirstText(UWidget? root, params string[] names)
    {
        if (root == null) return null;
        foreach (var n in names)
        {
            var t = ChildText(root, n);
            if (!string.IsNullOrEmpty(t)) return t;
        }
        return null;
    }

    /// <summary>控件/值 → 文本（UTextBlock / 通用 GetText / Text 属性 / 裸字符串）。</summary>
    static string? WidgetText(object? v)
    {
        if (v == null) return null;
        try
        {
            if (v is UTextBlock tb) return CleanWs(tb.GetText()?.ToString());
            if (v is UWidget uw && uw.IsValidLowLevel())
            {
                var s = ReflectCache.Method(uw.GetType(), "GetText")?.Invoke(uw, null)?.ToString();
                if (!string.IsNullOrEmpty(s)) return CleanWs(s);
                s = ReflectCache.Prop(uw.GetType(), "Text")?.GetValue(uw)?.ToString();
                if (!string.IsNullOrEmpty(s)) return CleanWs(s);
            }
            if (v is string str) return CleanWs(str);
        }
        catch { }
        return null;
    }

    /// <summary>用时 `5'38"42` → 「5分38秒42」（读不出来原样返回）。</summary>
    static string? SpeakTime(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        try
        {
            var m = Regex.Match(s!, @"^(\d+)\D(\d+)\D(\d+)$");
            if (m.Success) return $"{m.Groups[1].Value}分{m.Groups[2].Value}秒{m.Groups[3].Value}";
        }
        catch { }
        return s;
    }

    static string ModeName(string t) => t switch
    {
        "Rechallenge" => "复战",
        "BossIterations" => "连战",
        "IterationsPractise" => "连战练习",
        _ => "挑战",
    };

    static string ResultSuffix(string stype) => stype switch
    {
        "Success" => "，挑战成功",
        "Failed" => "，挑战失败",
        "TimeOut" => "，挑战超时",
        _ => "",
    };

    /// <summary>GSUIBiProp 包装的枚举/值 → 名字（`Value` 属性 → `MValue` 字段兜底）。</summary>
    static string EnumName(object? raw)
    {
        try { return (ReflectCache.BiPropValue(raw) ?? raw)?.ToString() ?? ""; }
        catch { return ""; }
    }

    static bool BoolProp(object? raw)
    {
        try { return (ReflectCache.BiPropValue(raw) ?? raw) is bool b && b; }
        catch { return false; }
    }

    static int IntField(object? obj, string name)
    {
        if (obj == null) return 0;
        try
        {
            var v = ReflectCache.FieldValue(obj, name) ?? ReflectCache.PropValue(obj, name);
            if (v is int i) return i;
            if (v != null) return Convert.ToInt32(v);
        }
        catch { }
        return 0;
    }

    static int ToInt(object? v) => v is int i ? i : 0;

    /// <summary>FText／裸值 → 可念文本（FText.ToString() 就是那句本地化好的中文）。</summary>
    static string? TextOf(object? v)
    {
        if (v == null) return null;
        try { return v is string s ? CleanWs(s) : CleanWs(v.ToString()); }
        catch { return null; }
    }

    // ── "摘要占着喇叭"（口径抄 ChapterAwardAnnouncer：直连通道问真话，其余按字数估）──

    /// <summary>登记摘要开口：按字数估一个"占着喇叭"的时长窗。</summary>
    static void MarkSummarySpeaking(string text)
    {
        _summaryTick = Environment.TickCount;
        int hold = 1500 + 250 * text.Length;
        if (hold < 4000) hold = 4000;
        if (hold > 30000) hold = 30000;
        _summaryMinHoldMs = hold;
        _summaryMaxHoldMs = hold + 8000;
    }

    /// <summary>摘要是否还占着喇叭（没念过摘要＝不挡）。
    /// 被动播报通道（<see cref="PassiveSpeech.IsSpeaking"/>）能问真话；NVDA 直连那条腿开着就以它为准，
    /// 其余（保益/争渡/老 NVDA）退回"按字数估的窗口 + Tolk_IsSpeaking 延长"。</summary>
    static bool SummaryStillSpeaking()
    {
        if (!_summarySpoken) return false;
        if (PassiveSpeech.IsSpeaking) return true;
        if (NvdaDirect.DirectOn) return false;
        int elapsed = Environment.TickCount - _summaryTick;
        if (elapsed < 0) return false;
        if (elapsed < _summaryMinHoldMs) return true;
        if (elapsed >= _summaryMaxHoldMs) return false;
        return A11yTolk.IsSpeaking();
    }

    static string? CleanWs(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        try
        {
            var r = Regex.Replace(s!, @"\s+", "");
            if (r.Length == 0) return null;
            // 空文本控件的 USharp ToString 会吐 "TextBlock"/"None"（2026-10-08 实机日志里
            // 摘要念过一次「目标 TextBlock」）——这类哨兵值一律当"没读到"。
            if (r == "TextBlock" || r == "None") return null;
            return r;
        }
        catch { return s; }
    }

    static void Speak(string text)
    {
        try { OnAnnounce?.Invoke(text); }
        catch (Exception ex) { A11yLog.Warning($"[BossRushSettle] 播报失败: {ex.Message}"); }
    }
}
