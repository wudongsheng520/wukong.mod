using System.Text.RegularExpressions;
using b1.EventDelDefine;     // Del_DefeatedStateChange（GSDel_DefeatedStateChange 里包着的那个多播委托）
using b1.Localization;       // ToFText() / ToFTextRemoveRich()——游戏自己那两条取词链
using WkAccess.A11y;         // A11yLog / SpeechHistory / A11yTolk
using WkAccess.A11y.UE;      // WkUtils.GetWorld()

namespace WkAccess.BM.Battle;

/// <summary>
/// 击败横幅（原生）接入 —— 计划 <c>docs\击败横幅-原生接入-实施计划-20261013.md</c>。
///
/// <para><b>这条事件就是横幅的源头</b>（2026-10-13 反编译实锤，见计划 §2.4）：
/// 游戏自己的 <c>b1.BPS_BattleMainInfoComp.OnAttach()</c> 订的就是它 ——
/// <c>BPS_EventCollectionCS.GetLocal(Owner).Evt_DefeatedStateChange += new Del_DefeatedStateChange(OnDefeatedStateChange)</c>；
/// 回调里把载荷两件（<c>ExtendID</c> / <c>DefeatUITriggerType</c>）写进战斗数据仓，
/// 再把 <c>KillSlowDownState</c> 置真→假，<c>B1UI.GSUI.UIManaged.OnKillSlowDownStateChange</c>
/// 收到真值就 <c>ShowPage(24)</c> + <c>UI_Defeated.PlayAnimation()</c>。
/// 所以：<b>事件里的 <c>DefeatedId</c> 与屏幕上那块横幅查表用的是同一把钥匙</b>
/// ——名字不用猜、也不必 3.5 秒硬等。</para>
///
/// <para><b>当前阶段（Step 1）</b>：只订、只记日志、<b>不出声</b>；现有
/// <see cref="DefeatSpeaker"/>（<c>Evt_BGW_BeKilled</c> 那条，管导航"打完收工"/战斗闸门/战斗追踪）
/// 一个字没改。等实机日志确认这条事件真会响、且拼出来的字与屏幕逐字一致（Step 2），
/// 再把 <see cref="SpeakEnabled"/> 翻成 true 由它开口（Step 3）。</para>
/// </summary>
public static class DefeatBannerSpeaker
{
    /// <summary>Step 3 的开关：false = 只记日志（Step 1/2）；true = 事件时刻直接开口。
    /// （计划 §八：Step 1「只记日志的探针」→ Step 2 逐字对齐 → Step 3 才翻这里。
    /// 用 static readonly 而不是 const：const 会让编译器把下面的开口块判成"无法访问的代码"。）
    /// 2026-10-13 开工时 = <b>false</b>。</summary>
    static readonly bool SpeakEnabled = false;

    /// <summary>同一 id 这么近再来一次就是同一拍双事件，只认第一次。</summary>
    const int DedupMs = 2000;

    /// <summary>普通横幅副行 = 控件 <c>BUI_Defeated.TxtCompleted</c> 设计稿写死的「已击败」，
    /// 词表同一条：<c>EUIWordID.END_LEVEL_PASS_BOSS_1</c> = 1236（数值已用 ilspycmd 核过）。</summary>
    const int SubTextWordId = (int)EUIWordID.END_LEVEL_PASS_BOSS_1;

    /// <summary>连战横幅副行 = 代码改写的那条（<c>UI_Defeated.cs:191</c>）：
    /// <c>TxtCompleted?.SetText(GetUIWordDescFText(EUIWordID.BOSS_DEFEATED_COMPLETEDTXT))</c> = 2431「已击破」。</summary>
    const int BossRushSubTextWordId = (int)EUIWordID.BOSS_DEFEATED_COMPLETEDTXT;

    static BPS_GSEventCollection? _col;
    static Del_DefeatedStateChange? _handler;
    static bool _subscribed;
    static bool _firstHitLogged;

    // 同一拍双事件去重（游戏线程单线程，不用锁）
    static int _lastId = int.MinValue;
    static int _lastAtMs;

    /// <summary>订上了没有（供 SceneMonitor 的订阅闸判"停表还是退避重试"）。</summary>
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
            A11yLog.Info("[DefeatBanner] ✅ 已订阅 Evt_DefeatedStateChange（击败横幅原生事件）"
                         + (SpeakEnabled ? "" : "——Step 1 探针：只记日志，不出声"));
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

    /// <summary>横幅事件回调（游戏线程；带 <c>DefeatedId</c> = 横幅查表钥匙 + 触发类型）。
    /// Step 1/2 只写日志；Step 3 起由它开口。</summary>
    static void OnDefeatedStateChange(int defeatedId, BtlB1.EDefeatUITriggerType trigger)
    {
        try
        {
            int nowMs = Environment.TickCount;
            if (defeatedId == _lastId && nowMs - _lastAtMs < DedupMs)
            {
                A11yLog.Info($"[DefeatBanner] 🔁 id={defeatedId} {DedupMs / 1000} 秒内重复到达（同一拍双事件）→ 忽略");
                return;
            }
            _lastId = defeatedId;
            _lastAtMs = nowMs;

            if (!_firstHitLogged)
            {
                _firstHitLogged = true;
                A11yLog.Info("[DefeatBanner] 📣 首次收到原生 Evt_DefeatedStateChange"
                             + "——横幅源头这条事件在实机上确实会响（计划 §八 Step 1 通过判据）");
            }

            bool bossRush = B1Global.GIsBossRushMode && trigger == BtlB1.EDefeatUITriggerType.BossRush;
            string prefix, name, sub, origin, note = "";

            if (bossRush)
            {
                // 连战分支：与 UI_Defeated.cs:140-208 SetDefeatSlowTimeInfoBossRush 同源
                var br = BGW_GameDB.GetBossRushConfigDesc(defeatedId);
                if (br == null)
                {
                    A11yLog.Info($"[DefeatBanner] 🔇 id={defeatedId} 触发={trigger}({(int)trigger}) 连战配置查不到"
                                 + "（原生 UI_Defeated 也是 HidePage(24)）→ 不出声");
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
                    A11yLog.Info($"[DefeatBanner] 🔇 id={defeatedId} 触发={trigger}({(int)trigger}) 配置表里没有这一行"
                                 + "（原生 UI_Defeated 也是 HidePage(24)）→ 不出声");
                    return;
                }
                if (d.DefeatUIShowType == BtlB1.EDefeatUIShowType.None)
                {
                    A11yLog.Info($"[DefeatBanner] 🔇 id={defeatedId} 触发={trigger}({(int)trigger}) 展示=None"
                                 + "（原生 HidePage(24)：屏幕上没字）→ 不出声");
                    return;
                }
                prefix = Text(d.UnitDefeatedType);
                name = NameOf(d.UIWordId, defeatedId, ref note);
                sub = WordOr(SubTextWordId, "已击败");
                origin = $"配置行 ID={d.ID} 展示={d.DefeatUIShowType} 触发={d.TriggerType}";
            }

            string main = prefix + name;          // 屏幕上那块主行（未抛光，逐字）
            string speak = Compose(sub, main);    // 朗读句（只抛标点，不改字）
            string screen = BannerSnapshot();
            string store = StoreCrossCheck(defeatedId);

            A11yLog.Info($"[DefeatBanner] 📣 id={defeatedId} 触发={trigger}({(int)trigger})"
                         + $" 连战模式={(bossRush ? "是" : "否")}｜{origin}"
                         + $"｜前缀='{prefix}' 名字='{name}'{note}"
                         + $"｜屏幕主行='{main}' 副行='{sub}'｜{screen}｜{store}"
                         + $"｜整句='{speak}'");

            if (!SpeakEnabled) return;

            // Step 3：事件时刻直接开口（抢断式），不再走 3.5 秒延迟、不进被动队列。
            SpeechHistory.Add(speak);
            A11yLog.Info($"[DefeatBanner] 🔊 已念：{speak}");
            try { A11yTolk.Speak(speak, interrupt: true); }
            catch (Exception ex) { A11yLog.Warning($"[DefeatBanner] 开口异常: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatBanner] 事件处理异常: {ex.Message}");
        }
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

    /// <summary>拼朗读句：先副行后主行（屏幕上副行在下、主行在上，这样更顺耳）——
    /// 「已击败，妖王，黄风大圣」。只动标点、不动字：<c> · </c> 讲成停顿；
    /// 日志里照旧打印未抛光的屏幕原文，供逐字核对（计划 §四）。</summary>
    static string Compose(string sub, string main)
    {
        string m = Polish(main);
        if (string.IsNullOrEmpty(m)) return sub;
        if (string.IsNullOrEmpty(sub)) return m;
        return sub + "，" + m;
    }

    static string Polish(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = Regex.Replace(s, "<[^<>]*>", "");        // 残留富文本标签：屏幕不显示，读屏会念出来
        s = Regex.Replace(s, @"\s*·\s*", "，");       // 「妖王 · 黄风大圣」→「妖王，黄风大圣」
        s = Regex.Replace(s, @"\s+", " ");
        s = Regex.Replace(s, @"\s*，\s*", "，");
        s = Regex.Replace(s, "，{2,}", "，");
        return s.Trim(' ', '，');
    }

    /// <summary>这一拍横幅在屏幕上的旁证（只是快照，不作判据）：
    /// ① 页面 24 实例在不在 —— 游戏自己那拍就是这么查的（<c>UIManaged.cs:707</c>；页面隐藏后实例可能仍在）；
    /// ② mod 那本页面账（<c>Evt_UIActived</c> 维护，可能慢一拍）。
    /// <para>顺序说明：游戏自己的 <c>BPS_BattleMainInfoComp</c> 在 PlayerController 挂载时就订了（比本模块早），
    /// 多播按订阅顺序回调 ⇒ 本回调跑到时，它那句 <c>ShowPage(24)</c> 已经执行过。</para></summary>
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
    /// 相等 ⇒ 我们与游戏看到的是同一封电报、用的是同一把钥匙（横幅一定按这个 id 查表）；
    /// 不等 ⇒ 有问题，按计划 §九排查。整块包在 try 里，读不到就只留一行说明。</summary>
    static string StoreCrossCheck(int defeatedId)
    {
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return " 数据仓=（世界已没）";
            var store = B1GSUIActorMgr.Get(world)?.GetBattleData<DS_IBPC_BattleMainInfoData>(B1ActorTag.PlayerController);
            if (store == null) return " 数据仓=null";
            int storeId = store.GetExtendIDForDefeatedUI();
            return storeId == defeatedId
                ? $" 数据仓ExtendID={storeId}（与事件一致 ✓）"
                : $" 数据仓ExtendID={storeId}（与事件不一致 ✗）";
        }
        catch (Exception ex)
        {
            return $" 数据仓读取失败({ex.GetType().Name})";
        }
    }
}
