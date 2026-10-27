using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 「订页面自己的 <c>IsShowing</c>」三个模块的钩子（2026-10-12 性能改造，任务 3.1/3.2/3.3）。
///
/// <para><b>本文件挂什么</b>：把"页面构造完那一刻"转给 <see cref="GSUIPagePropWatch.PageConstructed"/>，
/// 各页按 <c>page.PageID</c> 认页后订 <c>IsShowing</c>：
/// <list type="bullet">
/// <item>页 62 用户协议（<c>B1GSUIMgr.cs:77</c> <c>IsKeepAlive:false</c>）→ <see cref="PageHintDetector"/>；</item>
/// <item>页 30 学习天赋（<c>B1GSUIMgr.cs:45</c> <c>IsKeepAlive:false</c>）→ <see cref="LearnTalentAnnouncer"/>；</item>
/// <item>页 53 通关结算（<c>B1GSUIMgr.cs:68</c> <c>IsKeepAlive:true</c>）→ <see cref="ChapterAwardAnnouncer"/>。</item>
/// </list></para>
///
/// <para><b>为什么要三份各自挂</b>：构造钩子（基类私有 <c>GSUIPage.OnUIPageConstruct</c>，
/// <c>GSUIPage.cs:406</c>）只能"照单全收"地把每个页面都转出来，转出来之后谁认哪一页是各模块
/// 自己的事；又因为 <c>page.PageID</c> 只有拿到实例才知道，没法在补丁目标上做筛选，
/// 所以三份过滤器长得很像但语义各不相同（3.2 还多两条数据 prop、3.3 多两条交叉校验）。</para>
///
/// <para><b>退订</b>：页 62/30 都在 <c>OnUIPageDestruct</c> 里退（游戏 <c>:437</c> 会先把
/// <c>IsShowing</c> 置 false 再 <c>:438</c> 调 <c>OnUIPageDestructImpl</c>）；页 53 是 keep-alive 页
/// 关页<b>不</b>走销毁（<c>GSUIMgr.cs:234 HideOut</c> / <c>:345-355 ResumeShow</c>），
/// 所以它只靠 <c>IsShowing=false</c> 退订。<b>没有</b>取 <c>GSUIPage</c> 做 Harmony 目标：
/// 那是 game 基类，动它会影响所有页面（本文件只挂 <c>OnUIPageConstruct</c> 与
/// <c>UIChapterAward</c> 自己的两个虚方法）。</para>
///
/// <para>挂法照 <see cref="WeaponBuildPatch"/>：自己 try/catch，挂不上只写一行警告
/// （属性式 <c>[HarmonyPatch]</c> 一个目标找不到会连累 <c>PatchAll</c> 里后面所有补丁）。</para>
/// </summary>

// ══════════════════════════════════════════════════════════════════════════
// 3.1 用户协议页（页 62）→ PageHintDetector
// ══════════════════════════════════════════════════════════════════════════

/// <summary>用户协议页（页 62）<c>IsShowing</c> 订阅的钩子（任务 3.1）。
///
/// <para><b>替掉什么</b>：原来靠 <c>PageHintDetector.Poll</c> 每 2 秒读一次
/// <c>GSUIMgr.GetStackTopUIPage()</c> 比页 ID（<c>GSUIMgr.cs:259-263</c>）。</para>
///
/// <para><b>换成什么</b>：<c>IsShowing</c> —— 声明 <c>_decomp-b1ui\GSE.GSUI\GSUIPage.cs:130</c>，
/// 写点 <c>:326</c>（<c>OnActiveShowingChange</c> 第一句，开/关两向都写；<c>:419</c> 构造时置 true、
/// <c>:437</c> 销毁时置 false、<c>:273 HideOut</c> 与 <c>:709 StartFadeOut</c> 也置 false）。
/// 官方订法：<c>B1UI.GSUI\VIItemPanel.cs:119</c>、<c>VIObserveModel.cs:76</c>。</para>
///
/// <para>页 62 = <c>UIAgreementPolicy</c>（<c>B1GSUIMgr.cs:77</c>），<c>IsKeepAlive:false</c>
/// → 每次进都重新构造，构造钩子必响，实例每次都是新的。</para>
/// </summary>
internal static class PageShowPropPatch
{
    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            // ① 页面构造转发：拿到"任意页面刚构造完"的实例，交给各模块按 PageID 认领。
            var target = AccessTools.Method(typeof(GSUIPage), "OnUIPageConstruct", Type.EmptyTypes);
            if (target == null)
            {
                A11yLog.Warning("[PageProp] 找不到 GSUIPage.OnUIPageConstruct，IsShowing 订阅未挂（轮询兜底照旧）");
                return;
            }
            var postfix = AccessTools.Method(typeof(PageShowPropPatch), nameof(H_Construct));
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[PageProp] ✅ 已挂 GSUIPage.OnUIPageConstruct（转发给 IsShowing 订阅三方）");

            // ② 目标页销毁 → 退订（页 62/30 是 IsKeepAlive:false，关了必走这里）。
            var destruct = AccessTools.Method(typeof(GSUIPage), "OnUIPageDestruct", Type.EmptyTypes);
            if (destruct != null)
            {
                var dpost = AccessTools.Method(typeof(PageShowPropPatch), nameof(H_Destruct));
                harmony.Patch(destruct, postfix: new HarmonyMethod(dpost));
                A11yLog.Info("[PageProp] ✅ 已挂 GSUIPage.OnUIPageDestruct（退订 IsShowing）");
            }
            else
            {
                A11yLog.Warning("[PageProp] 找不到 GSUIPage.OnUIPageDestruct，退订只在关页回调里做（页 53 本来就只靠那条）");
            }

            // ③ 热重载/启动对账（一次性）：Mod 起来时若页已经在页账里，补订上。
            PageHintDetector.ReconcileOnStartup();
            LearnTalentAnnouncer.ReconcileOnStartup();
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[PageProp] 挂 GSUIPage 页面 prop 补丁异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>任意页面构造完 → 转发（<c>GSUIPagePropWatch</c> 里按 PageID 认页）。
    /// <b>每一页都会进来</b>，这里不做任何去重（认页/防重复订阅由 <c>GSUIPagePropWatch.Attach</c>
    /// 按实例挡）。</summary>
    static void H_Construct(GSUIPage __instance)
    {
        try
        {
            GSUIPagePropWatch.FirePageConstructed(__instance);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[PageProp] 页面构造转发异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>任意页面销毁 → 两个"非 keep-alive"页各自判断是不是自己，是就退订。</summary>
    static void H_Destruct(GSUIPage __instance)
    {
        try
        {
            PageHintDetector.NotifyPageTornDown(__instance);
            LearnTalentAnnouncer.NotifyPageTornDown(__instance);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[PageProp] 页面销毁转发异常: {ex.GetType().Name}: {ex.Message}");
        }
    }
}

// ══════════════════════════════════════════════════════════════════════════
// 3.2 学习天赋页（页 30）→ LearnTalentAnnouncer
// ══════════════════════════════════════════════════════════════════════════

/// <summary>学习天赋页（页 30，<c>UILearnTalent</c> / 根控件 <c>BUI_LearnTalent_C</c>）
/// 的 prop 订阅钩子（任务 3.2）。
///
/// <para><b>主订</b>：<c>DSSpellDetail.CurSelectedSpell</c>（声明
/// <c>_decomp-b1ui\B1UI.GSUI\DSSpellDetail.cs:286</c>、写点 <c>:364</c>）与
/// <c>CurSelectedTalent</c>（<c>:284</c> / <c>:358</c>）的 <c>OnValueChanged</c>。
/// 官方 handler（<c>VISpellDetail.cs:804-859</c> 的 <c>OnChangeCurSelectSpell</c>，绑在
/// <c>:213</c>）就是<b>写 mod 要读的那几个控件</b>的地方（<c>:836 TxtName</c>、<c>:837 TxtSpellDesc</c>、
/// <c>:850-890 TxtCost/TxtCd</c>、<c>:868 TxtEnergy</c>），官方在 <c>VISpellDetail</c> 构造时
/// （<c>:212-213</c>，由 <c>UILearnTalent.OnUIPageConstructImpl</c> 的 <c>:57 new VISpellDetail(...)</c>
/// 触发）先注册、mod 在构造后置里后注册 → 回调里读控件，文本一定已经写好。</para>
///
/// <para><b>辅助</b>：<c>DSLearnTalent.CurSelectedSpellId</c>（声明
/// <c>DSLearnTalent.cs:271</c>、写点 <c>:924</c>，带 <c>ForceInvoke:true</c> ——
/// 同一格重复进页也会回调）。<b>只作辅助</b>：<c>VISpellTypePanel.cs:412-416 OnFocusItem</c>
/// 是"先发 id 再写文本"、<c>:214-218 ShowSpellDetail</c> 是"先写文本再发 id"，
/// 单靠它会晚一拍（这是它不能当主订的原因）。</para>
///
/// <para>校验一条就够：页 30 是 <c>IsKeepAlive:false</c>（<c>B1GSUIMgr.cs:45</c>），
/// 每次进都重新构造，构造钩子必响；页面实例的 <c>IsShowing</c> 用来做"进页念一次/离页复位"。</para>
///
/// <para><b>⚠ 现状（2026-10-27 核实）：本类从未被注册。</b><c>ModMain</c> 只调
/// <see cref="PageShowPropPatch.Apply"/>，全源码没有第二处引用本类的 <see cref="Apply"/>；
/// 页 30 实际仍走 <see cref="LearnTalentAnnouncer.Poll"/> 那条 2 秒兜底（每次进页念一次详情，
/// 页内换格不再重念——2026-10-12 之前也是这个行为，不是回退）。要启用：在 <c>ModMain</c> 里补一行
/// <c>LearnTalentPropPatch.Apply(_harmony);</c>，并<b>实机确认</b> <c>DSSpellDetail</c> 那份 store
/// 取得到——取不到时 <c>LearnTalentAnnouncer.NotifyPageBuilt</c> 仍会把 <c>_eventDriven</c> 置 true，
/// 那支兜底会被整支关掉（进页那次还有 <c>IsShowing</c> 兜着，页内换格就再没人说话）。</para>
/// </summary>
internal static class LearnTalentPropPatch
{
    static bool _watching;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。构造转发与页面销毁由
    /// <see cref="PageShowPropPatch"/> 一起挂了，这里只负责把本模块的认领逻辑登记好。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            if (_watching) return;
            _watching = true;
            GSUIPagePropWatch.Subscribe(H_PageConstructed);
            A11yLog.Info("[LearnTalent] ✅ 已登记页面构造订阅（学习天赋页详情改订 DSSpellDetail 的两个选中 prop）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[LearnTalent] 登记页面构造订阅异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>页面构造完 → 是页 30 就订 <c>IsShowing</c>（进页念一次 / 离页复位由它驱动）。</summary>
    static void H_PageConstructed(GSUIPage page)
    {
        try
        {
            if (page == null || page.PageID != (int)EnPageID.LearnTalent) return;
            A11yLog.Info("[LearnTalent] 学习天赋页构造完成，订其 IsShowing");
            LearnTalentAnnouncer.NotifyPageBuilt(page);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnTalent] 页面构造处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }
}

// ══════════════════════════════════════════════════════════════════════════
// 3.3 通关结算页（页 53）→ ChapterAwardAnnouncer
// ══════════════════════════════════════════════════════════════════════════

/// <summary>通关结算页（页 53，<c>UIChapterAward</c>）的 prop 订阅钩子 + 两条交叉校验（任务 3.3）。
///
/// <para><b>关键</b>：这页是 keep-alive 页（<c>B1GSUIMgr.cs:68</c> <c>IsKeepAlive:true</c>）——
/// 关页走 <c>GSUIMgr.cs:234 HideOut()</c>、再开走 <c>GSUIMgr.cs:345-355 ResumeShow()</c>，
/// <b>都不重新构造</b>。所以 <c>A11yMod\Patches\UIChapterAward.cs:40</c> 挂的
/// <c>OnUIPageConstructImpl</c> 只在首次创建来一次、<c>:41</c> 的 <c>OnUIPageDestructImpl</c>
/// 关页<b>永远不来</b> —— "第二次通关"原来就是靠 2 秒轮询那支顶着的。</para>
///
/// <para><b>换成</b>：<c>IsShowing</c>（true → <c>TryStart</c>，false → <c>StopListening</c>），
/// 每次 ResumeShow 都会发 true（<c>GSUIPage.cs:276-285</c>），HideOut 都会发 false（<c>:268-274</c>），
/// 所以"连续两次通关"天然成立。</para>
///
/// <para><b>交叉校验</b>：另挂 <c>UIChapterAward.OnUIPageHideOutImpl</c>
/// （<c>GSUIPage.cs:878</c>，由 <c>:272</c> 调）与 <c>OnUIPageResumeShowImpl</c>（<c>:886</c>，由
/// <c>:281</c> 调）—— 这两条是 keep-alive 页<b>存亡</b>的另一个真值源，万一哪版游戏改了
/// <c>IsShowing</c> 的写法，不至于全瞎。</para>
///
/// <para><b>⚠ 现状（2026-10-27 核实）：本类从未被注册。</b><c>ModMain</c> 没有调本类的
/// <see cref="Apply"/>（全源码也无第二处引用）。页 53 现在由两条腿顶着：
/// <c>A11yMod\Patches\UIChapterAward.cs</c> 的 <c>ChapterAwardPatch</c>（构造/销毁/翻页/格子焦点四条，
/// 已挂）＋ <c>ChapterAwardAnnouncer.Poll</c> 的 2 秒兜底（"第二次通关"就靠它）。
/// 真启用前要承认一件事：本类的交叉校验是**同一页的第二套存亡判据**，与已挂的
/// <c>ChapterAwardPatch</c> 会同时往 <c>ChapterAwardAnnouncer</c> 送构造/销毁（两条 handler 都写成幂等，
/// 但没实机跑过）。</para>
/// </summary>
internal static class ChapterAwardPropPatch
{
    static bool _watching;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            if (_watching) return;
            _watching = true;
            GSUIPagePropWatch.Subscribe(H_PageConstructed);

            // 交叉校验两条（页 53 自己的虚方法，不影响别的页面）。
            bool okHidden = Hook(harmony, "OnUIPageHideOutImpl", nameof(H_HideOut), "关页(HideOut)");
            bool okResume = Hook(harmony, "OnUIPageResumeShowImpl", nameof(H_ResumeShow), "恢复显示(ResumeShow)");
            A11yLog.Info($"[通关结算] ✅ 已登记页面构造订阅（改订 IsShowing）"
                         + $"，交叉校验：HideOut={okHidden} ResumeShow={okResume}");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[通关结算] 登记 IsShowing 订阅异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var target = AccessTools.Method(typeof(UIChapterAward), targetName);
            if (target == null)
            {
                A11yLog.Warning($"[通关结算] 找不到 UIChapterAward.{targetName}，交叉校验「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(AccessTools.Method(typeof(ChapterAwardPropPatch), hookName)));
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[通关结算] 挂 UIChapterAward.{targetName} 异常（交叉校验「{label}」不挂）: "
                            + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>页面构造完 → 是页 53 就订 <c>IsShowing</c> 并跑一次老办法（首次创建）。</summary>
    static void H_PageConstructed(GSUIPage page)
    {
        try
        {
            if (page == null || page.PageID != (int)EnPageID.ChapterAward) return;
            A11yLog.Info("[通关结算] 通关结算页构造完成，订其 IsShowing");
            ChapterAwardAnnouncer.NotifyPageBuilt(page);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[通关结算] 页面构造处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>关页（HideOut）→ 停监听。与 <c>IsShowing=false</c> 那条腿互为保险（幂等）。</summary>
    static void H_HideOut(UIChapterAward __instance) => ChapterAwardAnnouncer.NotifyPageTornDown(__instance);

    /// <summary>恢复显示（ResumeShow）→ 起监听。<b>这才是"第二次通关"的关键那一下</b>：
    /// keep-alive 页不重新构造、<c>OnUIPageConstructImpl</c> 不会再来，只有这里会来。
    /// 只起监听、不碰订阅（订阅在构造那次已经做过，见 <c>ChapterAwardAnnouncer.NotifyResumed</c>）。</summary>
    static void H_ResumeShow(UIChapterAward __instance) => ChapterAwardAnnouncer.NotifyResumed(__instance);
}
