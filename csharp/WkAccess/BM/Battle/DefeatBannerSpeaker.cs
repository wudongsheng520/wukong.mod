using b1.EventDelDefine;     // Del_DefeatedStateChange（GSDel_DefeatedStateChange 里包着的那个多播委托）
using b1.Localization;       // ToFText() / ToFTextRemoveRich()——游戏自己那两条取词链
using WkAccess.A11y;         // A11yLog / SpeechHistory / A11yTolk
using WkAccess.A11y.UE;      // WkUtils.GetWorld()

namespace WkAccess.BM.Battle;

/// <summary>
/// 击败横幅（原生）播报 —— 计划 <c>docs\击败横幅-原生接入-实施计划-20261013.md</c>。
///
/// <para><b>一条规则：游戏弹横幅才有声，屏幕上是什么字就念什么字。</b>
/// 老那套"猜名字 + 3.5 秒硬等 + 进被动队列"已按用户 2026-10-13 的要求整体撤掉
/// （<see cref="DefeatSpeaker"/> 只剩"谁死了"的登记，不再开口）。</para>
///
/// <para><b>两条路，同一个判断，同一个 id 2 秒内只开口一次</b>：</para>
/// <list type="number">
/// <item><b>原生事件 <c>Evt_DefeatedStateChange</c>（上游）</b>：游戏自己的
/// <c>b1.BPS_BattleMainInfoComp.OnAttach()</c> 订的就是它，回调里把 <c>ExtendID</c> 写进数据仓并点
/// <c>KillSlowDownState</c> → <c>UIManaged.ShowPage(24)</c> + <c>UI_Defeated.PlayAnimation()</c>。
/// 事件里的 <c>DefeatedId</c> 与横幅查表用的是同一把钥匙。</item>
/// <item><b>横幅控件那一拍</b>（<c>A11yMod\Patches\UIDefeatedPlay.cs</c> 后置 <c>UI_Defeated.PlayAnimation</c>）：
/// 横幅真弹那一刻，直接把控件上两块字读出来 —— 屏幕原文，连"词条覆盖了单位名"都不用我们复现。</item>
/// </list>
///
/// <para><b>谁先到（2026-10-13 想清楚的一条实机顺序）</b>：多播委托按<u>订阅顺序</u>回调，
/// 而游戏那个组件在 PlayerController 挂载时就订了（比本模块早）；更要紧的是它**在自己那个回调体内同步**
/// 就把横幅弹掉了（<c>SetValue(true)</c> → <c>OnKillSlowDownStateChange</c> → <c>PlayAnimation()</c>）。
/// 所以正常情况下<b>先到的是"横幅控件"那条路</b>，它念的就是屏幕原文；事件那条路随后到达时，
/// 因为同一个 id 2 秒内只开口一次，只留一行痕迹（那行同时证明这条事件确实响了）。
/// 先后不影响结果：谁先到谁开口，文字都按屏幕来。</para>
///
/// <para><b>不播报的三种情况</b>（与游戏 <c>UI_Defeated.PlayAnimation</c> 的 <c>HidePage(24)</c> 逐条对齐）：
/// ① 配置表里没这一行；② <c>DefeatUIShowType = None</c>（26 行，屏幕没字）；
/// ③ 连战模式下查不到连战配置。这三种一律只写一行 🔇 日志。</para>
/// </summary>
public static class DefeatBannerSpeaker
{
    /// <summary>同一个 id 这么近再来一次就是同一拍双事件/双通道，只开口一次。</summary>
    const int DedupMs = 2000;

    /// <summary>普通横幅副行 = 控件 <c>BUI_Defeated.TxtCompleted</c> 设计稿写死的「已击败」，
    /// 词表同一条：<c>EUIWordID.END_LEVEL_PASS_BOSS_1</c> = 1236（数值已用 ilspycmd 核过）。
    /// <b>用 static readonly 不用 const</b>：仓库既有约定（见 <c>BM\UI\PageHintDetector.cs:22-25</c>）——
    /// 加载器用 Cecil 读 mod 元数据时，const 若要解析游戏枚举会因程序集藏在 pak 里而报错。</summary>
    static readonly int SubTextWordId = (int)EUIWordID.END_LEVEL_PASS_BOSS_1;

    /// <summary>连战横幅副行 = 代码改写的那条（<c>UI_Defeated.cs:191</c>）：
    /// <c>TxtCompleted?.SetText(GetUIWordDescFText(EUIWordID.BOSS_DEFEATED_COMPLETEDTXT))</c> = 2431「已击破」。
    /// 同样 static readonly，理由见上。</summary>
    static readonly int BossRushSubTextWordId = (int)EUIWordID.BOSS_DEFEATED_COMPLETEDTXT;

    static BPS_GSEventCollection? _col;
    static Del_DefeatedStateChange? _handler;
    static bool _subscribed;
    static bool _firstHitLogged;

    // 同一拍去重 + 校对（游戏线程单线程，不用锁）
    static int _lastId = int.MinValue;
    static int _lastAtMs;
    static string _lastSource = "";
    static string _lastSpokenMain = "";

    /// <summary>原生事件订上了没有（供 SceneMonitor 的订阅闸判"停表还是退避重试"）。</summary>
    public static bool Subscribed => _subscribed;

    /// <summary>订原生击败横幅事件（<c>SceneMonitor.OnTick</c> 驱动；内部防重，事件集换了自动重订）。</summary>
    public static void TryInit(UObject world)
    {
        if (world == null) return;
        try
        {
            var col = BPS_EventCollectionCS.GetLocal(world);
            if (col == null) return;                  // 玩家状态还没就绪：交给订阅闸退避重试
            if (_subscribed && ReferenceEquals(col, _col)) return;
            if (_subscribed) Unsubscribe();           // 换图/换玩家：集子对象换了，先退旧的
            _handler = OnDefeatedStateChange;
            col.Evt_DefeatedStateChange += _handler;  // 只能 +=（官方 Delegate.Combine）
            _col = col;
            _subscribed = true;
            A11yLog.Info("[DefeatBanner] ✅ 已订阅 Evt_DefeatedStateChange（击败横幅原生事件 = 播报主路）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatBanner] 订阅失败: {ex.Message}");
        }
    }

    /// <summary>热重载/卸载退订（<c>ModMain.Stop()</c> 调用）。</summary>
    public static void Stop()
    {
        try { Unsubscribe(); } catch { }
        _firstHitLogged = false;
        _lastId = int.MinValue;
        _lastSource = "";
        _lastSpokenMain = "";
    }

    static void Unsubscribe()
    {
        if (_subscribed && _col != null && _handler != null)
        {
            try { _col.Evt_DefeatedStateChange -= _handler; } catch { }
        }
        _subscribed = false;
        _col = null;
        _handler = null;
    }

    /// <summary>主路：原生事件（横幅还没画，先到）。</summary>
    static void OnDefeatedStateChange(int defeatedId, BtlB1.EDefeatUITriggerType trigger)
    {
        try
        {
            Evaluate(defeatedId, trigger, "事件", null, null);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatBanner] 事件处理异常: {ex.Message}");
        }
    }

    /// <summary>兜底 + 校对：横幅控件刚摆好那一拍（<c>UIDefeatedPlayPatch</c> 后置里调的）。
    /// 钥匙从游戏数据仓拿（游戏自己的处理函数刚写进去的那两个值），文字用控件原文。</summary>
    public static void OnBannerPlayed(string widgetMain, string widgetSub)
    {
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return;
            var store = B1GSUIActorMgr.Get(world)?.GetBattleData<DS_IBPC_BattleMainInfoData>(B1ActorTag.PlayerController);
            if (store == null) return;
            Evaluate(store.GetExtendIDForDefeatedUI(), store.GetDefeatUITriggerType(), "横幅控件", widgetMain, widgetSub);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatBanner] 横幅控件回调异常: {ex.Message}");
        }
    }

    /// <summary>两条路共用的唯一判断 + 唯一开口处。
    /// <paramref name="widgetMain"/>/<paramref name="widgetSub"/> 只有"横幅控件"那条路才给
    /// ——给了就用屏幕原文，没给就按配置表拼（两者本来就该逐字一致，日志里会对着比）。</summary>
    static void Evaluate(int defeatedId, BtlB1.EDefeatUITriggerType trigger, string source,
                         string? widgetMain, string? widgetSub)
    {
        // "这条原生事件到底会不会响"要单独留证：游戏自己的处理函数比我们订得早，
        // 它体内就把横幅弹了（见类注释）⇒ 本方法常常是"横幅控件"那条路先进来，
        // 所以这行必须放在去重判断**之前**，否则首次证据会被去重吃掉。
        if (source == "事件" && !_firstHitLogged)
        {
            _firstHitLogged = true;
            A11yLog.Info("[DefeatBanner] 📣 首次收到原生 Evt_DefeatedStateChange"
                         + "——横幅源头这条事件在实机上确实会响（计划 §八 Step 1 通过判据）");
        }

        int nowMs = Environment.TickCount;
        if (defeatedId == _lastId && nowMs - _lastAtMs < DedupMs)
        {
            // 同一拍两条路都到了（或游戏自己发了两次）：不再开口，但要留痕——
            // ① 带控件原文的（横幅那条路后到）：跟念过的逐字比一行；
            // ② 不带原文的（事件那条路后到）：说明这一拍已经处理过。
            if (!string.IsNullOrEmpty(widgetMain))
            {
                bool same = widgetMain == _lastSpokenMain;
                A11yLog.Info($"[DefeatBanner] 🧾 id={defeatedId} 来源={source} 控件主行原文='{widgetMain}'"
                             + $" 控件副行原文='{widgetSub}'｜本拍已由「{_lastSource}」播报过：{(same ? "逐字一致 ✓" : $"与念过的 '{_lastSpokenMain}' 不一致 ✗")}");
            }
            else if (!string.IsNullOrEmpty(_lastSpokenMain))
            {
                A11yLog.Info($"[DefeatBanner] 🔁 来源={source} id={defeatedId}"
                             + $" {DedupMs / 1000} 秒内重复到达，本拍已由「{_lastSource}」播报过 → 不重复开口");
            }
            else
            {
                A11yLog.Info($"[DefeatBanner] 🔁 来源={source} id={defeatedId}"
                             + " 这一拍已经判过（结论见上一行：没有横幅/不播报）→ 不重复开口");
            }
            return;
        }
        _lastId = defeatedId;
        _lastAtMs = nowMs;
        _lastSource = source;

        bool bossRush = B1Global.GIsBossRushMode && trigger == BtlB1.EDefeatUITriggerType.BossRush;
        string prefix, name, sub, origin, note = "";

        if (bossRush)
        {
            // 连战分支：与 UI_Defeated.cs:140-208 SetDefeatSlowTimeInfoBossRush 同源
            var br = BGW_GameDB.GetBossRushConfigDesc(defeatedId);
            if (br == null)
            {
                A11yLog.Info($"[DefeatBanner] 🔇 来源={source} id={defeatedId} 触发={trigger}({(int)trigger})"
                             + " 连战配置查不到（原生 UI_Defeated 也是 HidePage(24)）→ 不播报");
                return;
            }
            prefix = Text(br.UnitDefeatType);
            name = NameOf(br.UIwordID, br.ExtendID, ref note);
            sub = WordOr(BossRushSubTextWordId, "已击破");
            origin = $"连战 FUStBossRushConfigDesc(ExtendID={br.ExtendID})";
        }
        else
        {
            // 常规分支：与 UI_Defeated.cs:70-131 PlayAnimation 同源
            var d = BGW_GameDB.GetSlowTimeConfigDescByExtendID(defeatedId);
            if (d == null)
            {
                A11yLog.Info($"[DefeatBanner] 🔇 来源={source} id={defeatedId} 触发={trigger}({(int)trigger})"
                             + " 配置表里没有这一行（原生 UI_Defeated 也是 HidePage(24)）→ 不播报");
                return;
            }
            if (d.DefeatUIShowType == BtlB1.EDefeatUIShowType.None)
            {
                A11yLog.Info($"[DefeatBanner] 🔇 来源={source} id={defeatedId} 触发={trigger}({(int)trigger}) 展示=None"
                             + "（原生 HidePage(24)：屏幕上没字）→ 不播报");
                return;
            }
            prefix = Text(d.UnitDefeatedType);
            name = NameOf(d.UIWordId, defeatedId, ref note);
            sub = WordOr(SubTextWordId, "已击败");
            origin = $"配置行 ID={d.ID} 展示={d.DefeatUIShowType} 触发={d.TriggerType}";
        }

        // 文字优先级：屏幕上那两块字（控件原文）> 按同一张表拼。
        bool fromWidget = !string.IsNullOrEmpty(widgetMain);
        string main = fromWidget ? widgetMain! : prefix + name;
        if (!string.IsNullOrEmpty(widgetSub)) sub = widgetSub!;
        string speak = Compose(sub, main);

        A11yLog.Info($"[DefeatBanner] 🔊 来源={source} id={defeatedId} 触发={trigger}({(int)trigger})"
                     + $" 连战模式={(bossRush ? "是" : "否")}｜{origin}"
                     + $"｜前缀='{prefix}' 名字='{name}'{note}"
                     + $"｜屏幕主行='{main}' 副行='{sub}'（文字来源={(fromWidget ? "控件原文" : "配置表")}）"
                     + $"｜{BannerSnapshot()}｜{StoreCrossCheck(defeatedId, source)}"
                     + $"｜已念='{speak}'");

        _lastSpokenMain = main;
        SpeechHistory.Add(speak);      // 复查记录 Ctrl+L：被别的播报掐了还能翻到
        // 2026-10-17：不再直接抢断开口，改走"横幅占用闸"（<see cref="BannerHold"/>）——
        // 横幅开口期间其余播报全被压住，念完（NVDA 哨子回调＝真念完）再按原顺序补念；
        // 拿不到哨子回执时改看"页面 24 收起"事件 + 一支一次性护栏表，全程没有轮询。
        try { BannerHold.SpeakBanner(speak); }
        catch (Exception ex) { A11yLog.Warning($"[DefeatBanner] 开口异常: {ex.Message}"); }
    }

    /// <summary>前缀走游戏那条取词链（<c>UI_Defeated.cs:104</c> 用的同一个 <c>ToFText()</c>）：
    /// 查 StringKVMapDesc / LocalRuntimeStringKVMapDesc，查不到就原样返回字面量
    /// （<c>b1.Localization.GSLocalization.GetLocaliztionalFText</c> 最后一句 <c>FText.FromString(index)</c>）
    /// —— 所以中文客户端上配置里那句「妖王 · 」原样过。</summary>
    static string Text(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        try { return raw!.ToFText().ToString() ?? ""; }
        catch { return raw!; }
    }

    /// <summary>单位名走 <c>ToFTextRemoveRich()</c>（<c>UI_Defeated.cs:116</c> 同一个）。
    /// <b>不能自己写"剥尖括号"顶替</b>：本地化开着时它走的是
    /// <c>(Text + ".All").ToFText(IsRich: true)</c>（<c>GSLocalization.cs:161-173</c>）。</summary>
    static string UnitName(int extendId)
    {
        try
        {
            var u = BGW_GameDB.GetUnitBattleInfoExtendDesc(extendId);
            if (u == null || string.IsNullOrEmpty(u.UnitName)) return "";
            try { return u.UnitName.ToFTextRemoveRich().ToString() ?? ""; }
            catch { return u.UnitName; }
        }
        catch { return ""; }
    }

    /// <summary>名字：<c>UIWordId &gt; 0</c> 取 UI 词表（被覆盖的那几个见计划 §2.6：沙二郎→沙国王父子 等），
    /// 否则取单位名表 —— 与 <c>UI_Defeated.cs:105-118</c> 同一分支。词条取空时按计划 §九回退单位名。</summary>
    static string NameOf(int wordId, int extendId, ref string note)
    {
        if (wordId > 0)
        {
            string w = SafeWord(wordId);
            if (!string.IsNullOrEmpty(w)) { note = $" 词条={wordId}"; return w; }
            note = $" 词条{wordId}取空→回退单位名";
        }
        return UnitName(extendId);
    }

    static string SafeWord(int id)
    {
        try { return GSB1UIUtil.GetUIWordDescFText((EUIWordID)id).ToString() ?? ""; }
        catch (Exception ex) { A11yLog.Warning($"[DefeatBanner] 词条取词失败 id={id}: {ex.Message}"); return ""; }
    }

    static string WordOr(int id, string fallback)
    {
        string w = SafeWord(id);
        return string.IsNullOrEmpty(w) ? fallback : w;
    }

    /// <summary>拼朗读句：屏幕上副行在下、主行在上，先念副行更好懂——「已击败，妖王 · 黄风大圣」。
    /// **只加一个断句逗号，一个字的原文都不改**（用户 2026-10-13 拍板：文字按游戏的来，
    /// 所以原来设想过的"把 · 讲成停顿"那套抛光已删）。</summary>
    static string Compose(string sub, string main)
    {
        if (string.IsNullOrEmpty(main)) return sub;
        if (string.IsNullOrEmpty(sub)) return main;
        return sub + "，" + main;
    }

    /// <summary>这一拍横幅在屏幕上的旁证（只是快照，不作判据）：
    /// ① 页面 24 实例在不在 —— 游戏自己那拍就是这么查的（<c>UIManaged.cs:707</c>；页面隐藏后实例可能仍在）；
    /// ② mod 那本页面账（<c>Evt_UIActived</c> 维护，可能慢一拍）。</summary>
    static string BannerSnapshot()
    {
        string inst;
        try { inst = GSG.GSPageOP?.FindUIPage((int)EnPageID.Defeated) != null ? "页面24实例=有" : "页面24实例=无"; }
        catch { inst = "页面24实例=查不到"; }
        string ledger;
        try { ledger = GameState.IsPageOpen((int)EnPageID.Defeated) ? "页面账=在台上" : "页面账=不在"; }
        catch { ledger = "页面账=查不到"; }
        return inst + " " + ledger;
    }

    /// <summary>对账：游戏自己的处理函数（<c>BPS_BattleMainInfoComp.OnDefeatedStateChange</c>）收到这一拍后，
    /// 会把同一个 <c>ExtendID</c> 写进战斗数据仓 —— 这里读回来比一比：
    /// 相等 ⇒ 我们与游戏看到的是同一封电报、用的是同一把钥匙（横幅一定按这个 id 查表）。
    /// 从"事件"那条路进来时它必然是刚写完的值；从"横幅控件"那条路进来时它就是我们自己的输入。</summary>
    static string StoreCrossCheck(int defeatedId, string source)
    {
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return "数据仓=（世界已没）";
            var store = B1GSUIActorMgr.Get(world)?.GetBattleData<DS_IBPC_BattleMainInfoData>(B1ActorTag.PlayerController);
            if (store == null) return "数据仓=null";
            int storeId = store.GetExtendIDForDefeatedUI();
            if (source != "事件") return $"数据仓ExtendID={storeId}";
            return storeId == defeatedId
                ? $"数据仓ExtendID={storeId}（与事件一致 ✓）"
                : $"数据仓ExtendID={storeId}（与事件不一致 ✗）";
        }
        catch (Exception ex)
        {
            return $"数据仓读取失败({ex.GetType().Name})";
        }
    }
}
