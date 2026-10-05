using System.Collections;
using System.Reflection;
using b1.Plugins.GSInput;   // EGSInputType（b1.BGW 里那些方法用的枚举，不在全局 using 里）
using UnrealEngine.SlateCore;   // EUINavigation（补导航规则时要用）
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘引擎焦点回推（"键盘焦点框"实验的第二半，2026-10-02 用户实机反馈后补；
/// 2026-10-03 加修行页 GP/KB 双树翻译，判据按当天的实机日志修正过）。
///
/// <para><b>用户报的现象</b>：用手柄点进设置再返回，焦点能保持；用键盘点进设置再返回，
/// 焦点就没了，得先碰一下手柄把焦点"叫出来"，键盘才能接着走格子。
/// 修行页（<c>UITalentMain</c>）更彻底：手柄能找到焦点，一按键盘焦点就没了，
/// 之后键盘再也找不到（方向键没有起点、读屏也没有事件）。</para>
///
/// <para><b>为什么（反编译实锤，不是猜）</b>：页面重新回到栈顶时，游戏框架的收尾是
/// <c>GSUIPage.PageResetFocus</c>（<c>_decomp-b1ui/GSE.GSUI/GSUIPage.cs:592</c>）→
/// <c>GetFocusWidgetBtn()?.SetFocusOn()</c>。而 <c>BUI_Button.SetFocusOn</c>
/// （paknav 反编译 <c>b1.UI.Comm/BUI_Button.cs:2125</c>）第一句就是 <c>if (!GSIsFocused.Value)</c>
/// —— 游戏那本聚焦账**已经是"聚焦"状态**时它直接返回，只重算外观，**不碰引擎焦点**。
/// 于是出现这个错位：游戏账上这页还记着"焦点在谁身上"（所以手柄一按就能接着走），
/// 但引擎（UMG/Slate）那边的焦点在子页面关掉时已经丢了，键盘方向键没有起点、按了没反应。
/// 手柄能救回来，靠的是 <c>GSUIPage.OnCurInputTypeTrigger</c>（<c>GSUIPage.cs:197-207</c>）
/// 里那句**只对手柄生效**的补写：
/// <c>if (InputType == Gamepad &amp;&amp; GetFocusWidgetBtn() != null &amp;&amp; !GetFocusWidgetBtn().HasRealFocus())
/// GetFocusWidgetBtn()?.SetFocus();</c> —— 键盘输入根本走不到这个分支。</para>
///
/// <para><b>为什么修行页单独要一层"孪生翻译"</b>：这一页给手柄和鼠标各准备了一棵平行控件树
/// （GP / KB），<c>UITalentMain.OnChangeInputType</c>（<c>_decomp-b1ui/B1UI.GSUI/UITalentMain.cs:1091</c>）
/// 在键盘输入时把 GP 那两棵根（<c>AbilityRoot_GP</c>、<c>SkillRoot_GP</c>，:1096-1099）
/// 整棵 <c>Collapsed</c>、把 KB 两棵露出来；而这一页**键盘分支里完全没有"设置焦点"的代码**，
/// 游戏对键盘的预期就是"用鼠标点"。于是引擎焦点留在已经折叠的 GP 控件上，
/// 方向键从一个看不见的控件出发走不动。该页自己的 <c>GPItemDic</c>/<c>KBItemDic</c>
/// （键＝法术类型）正好给出"同一格的键盘侧控件是谁"，这里就把它接过来：
/// **走到哪一格仍由游戏自己的导航图决定，mod 只把落点"翻译"成键盘能用的那一棵。**</para>
///
/// <para><b>2026-10-03 实机日志查出来的两个判据错误（这一版改的就是这两处）</b>：
/// ① 老代码只看控件**自己**的可见性，而游戏折叠的是 GP 的**根节点**，子控件自己的
/// <c>GetVisibility()</c> 一个字都没改 —— 于是一个被藏起来的 GP 控件被误判成"可见、焦点健康"，
/// 代码主动不插手；现在连父级一起看（<see cref="HiddenInTree"/>）。
/// ② 框架账本里没记焦点控件时老代码直接 <c>return</c>；可实机日志（04:59）在修行页读到的正是
/// "框架焦点=无 引擎焦点=无"，于是孪生翻译一次都没轮到；现在这种情形下用页面自己的
/// <c>CurFocusType</c>（当前类型）定位到键盘那棵（只对自带双树映射表的页面生效）。</para>
///
/// <para><b>2026-10-03 的第三步：方向键为什么还是不动</b>：焦点、朗读、回车都通了以后，
/// 实机日志（`[导航诊断]`，当天那条只写日志的临时探针，已撤）证明方向键**确实进到了游戏的 UI 导航里**，可游戏给回来的落点
/// 全在被折叠的手柄那棵树上（<c>OnCustomWidgetNav</c> 只查 <c>GPItemDic</c>，见
/// <c>_decomp-b1ui/B1UI.GSUI/UITalentMain.cs:651</c>），焦点过去不了 → "按了跟没按一样"。
/// 于是加第三个入口 <see cref="TranslateNavTarget"/>：**只把落点换成同格的键盘侧控件**
/// （<c>KBItemDic</c> 同一个键，严格版查找 <c>StrictTwin</c>），方向仍由游戏自己算。
/// 挂在 <c>A11yMod/Patches/TalentNavBridge.cs</c>（<c>BUI_Button.OnCustomWidgetNavigation</c> 的后置）。</para>
///
/// <para><b>闸（为什么不会乱抢焦点）</b>：开关关着不动；手柄在用不动（那条路游戏自己在走）；
/// 不是界面输入态不动（战斗中/HUD 上绝不插手）；不是栈顶本页不动；页面框架没记着焦点控件时
/// 只在双树页面上按页面自己的类型定位；**焦点控件可见、且引擎焦点已经在上头不动**
/// （正常导航每一格都命中这条，等于空转）；页面自带可编辑文本不动（照抄游戏自己鼠标那条路的
/// <c>HasEditableText</c> 闸）；孪生翻译只发生在"落点看不见"且页面自带 GP/KB 字典时；
/// 翻译过程中或控件焦点进入事件里不重入（<see cref="_translating"/>，防两棵树互相踢）；
/// 同一个控件 250ms 内不重复回推。任何一步异常只留一行日志，不往外抛。</para>
///
/// <para><b>两个开关</b>：父开关＝设置菜单 F3 →「界面显示」→「键盘焦点框」（<see cref="KeyFocusFrame"/>，
/// 管焦点外观 + 本类回推）；子开关＝同一组里的「修行页键盘焦点」（<see cref="TwinEnabled"/>，
/// 只管这页的双树翻译）——留着它是因为修行页这一套还在观察期，出怪状态可以一句话关掉、
/// 不影响别的页面。触发点见 <c>A11yMod/Patches/GSUIPage.cs</c>（页面回栈顶、输入触发）、
/// <c>A11yMod/Patches/BUI_Button.cs</c>（焦点进入）与 <c>A11yMod/Patches/TalentNavBridge.cs</c>
/// （方向键落点桥接）——三个入口共用这两个开关。</para>
///
/// <para><b>第四层：法术整备页的"下一层"（2026-10-05 加）</b>：同一页的**法术整备**视图里，
/// 四个大类格子下面还有一层法术小图标（挑一个穿上），而游戏只给手柄那棵树做了"进列表"和"列表里互跳"
/// —— 本类的孪生字典只装四个大格子，翻译不了小图标。那一步交给
/// <see cref="TalentSpellLayout"/>（照抄游戏手柄那三句：`SetFocusOn` 已装备那格、
/// `NavigationCS.UpdateWidgetList` 填账、`GetCustomWidgetNav` 换基准点问落点）。
/// 本类只让两处：<see cref="KbNavSource.Nav"/> 在游戏算不出落点时问一次键盘树
/// （<see cref="TranslateNavTarget"/> 之外的第二条路），以及 <see cref="TranslateNavTarget"/>
/// 里那句"落点本来就在看得见的树上 → 不用翻译"的早退（避免给小图标白写一行"未改"日志）。</para>
/// </summary>
public static class KeyFocusReclaim
{
    /// <summary>同一个控件在这个窗口内不重复回推（防"回推没生效"时每次按键都刷一行日志）。</summary>
    const int RepeatWindowMs = 250;

    /// <summary>向上找"被藏起来的祖先"最多走几层（防控件树成环时走不出来）。</summary>
    const int MaxParentHops = 16;

    static int _lastGsid = int.MinValue;
    static int _lastTick;

    /// <summary>引擎焦点读数两个方法都取不到时只警告一次（游戏改 API 的情况）。</summary>
    static bool _noSignalWarned;

    /// <summary>找不到 HasEditableText 时只警告一次。</summary>
    static bool _noEditableProbeWarned;

    /// <summary>正在做孪生翻译（防"翻译→焦点进入→又翻译"两棵树互相踢）。</summary>
    [ThreadStatic] static bool _translating;

    /// <summary>「修行页键盘焦点」子开关（默认开）。父开关 <see cref="KeyFocusFrame.Enabled"/> 关着时整个实验都不动。</summary>
    public static bool TwinEnabled { get; private set; } = true;

    public static void SetTwinEnabled(bool on) => TwinEnabled = on;

    // ── 入口 1：页面回到栈顶 / 任意输入触发（两个补丁点都调这里）───────────────────

    /// <summary>回推入口（两个补丁点都把自己的页面实例传进来）。
    /// <paramref name="page"/> 必须是**此刻真正在最上面**的那一页（<c>IsRealTopingUI()</c>）——
    /// 游戏那个输入触发事件是所有活着的页面**都收到一遍**的（每页各订阅一次），
    /// 所以这里第一件事就是把"不是在最上面的那一页"挡掉。<paramref name="source"/> 只进日志，
    /// 便于分清是哪条触发点生效。</summary>
    public static void Try(GSUIPage page, string source)
    {
        try
        {
            if (!KeyFocusFrame.Enabled) return;                                      // 实验总开关
            if (BGW_EnhancedInputMgrV2.GetCurrentInputType() == EGSInputType.Gamepad) return;  // 手柄那条路游戏自己在走
            if (page == null || !page.IsRealTopingUI()) return;                      // 只认栈顶这一页
            if (!IsUiInputMode(page)) return;                                        // 只认"界面输入态"，战斗中一律不插手
            if (HasEditableText(page)) return;                                       // 输入框页面：不抢

            // 入口 4（2026-10-03 第三轮实机后补）：这一页的键盘侧**技能图标**游戏漏了自定义导航，
            // 得先把它补上，否则方向键在那几个格子上走的是 Slate 的默认几何导航（会跑到顶部标签栏去）。
            // 幂等、只在双树页面上做，详见 EnsureKbNavRules。
            if (TwinEnabled && IsTwinPage(page)) EnsureKbNavRules(page);

            var btn = page.GetFocusWidgetBtn();

            if (btn == null)
            {
                // 判据②：框架账本里没记焦点控件。修行页实机就是这种状态（日志"框架焦点=无 引擎焦点=无"），
                // 老代码在这里就回去了，所以那一页永远轮不到翻译。双树页面用页面自己的当前类型定位。
                if (IsTwinPage(page)) ReclaimTwin(page, null, source);
                return;
            }

            if (!Shown(btn) || HiddenInTree(btn))
            {
                // 判据①：落点在"看不见的那棵树"上（GP 根被折叠，子控件自己还报"可见"）。
                // 双树页面：换成同格的键盘侧控件，换完就结束（别再去推那个看不见的）。
                if (IsTwinPage(page))
                {
                    ReclaimTwin(page, btn, source);
                    return;
                }
                // 非双树页面：维持老行为，落到下面原有那条路上
            }

            if (EngineFocused(btn)) return;                                          // 引擎焦点已经在它身上 → 空转
            Focus(btn, source);                                                      // 可见控件、引擎没焦点 → 交还给它
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[焦点回推] 异常: {ex.Message}");
        }
    }

    // ── 入口 2：引擎焦点进入某个控件（Patches/BUI_Button.cs 的 H_FocusEnter 里调）────

    /// <summary>引擎焦点刚落到某个控件上时调。正常情况什么都不做；**当这个控件落在看不见的那棵树上时**
    /// （修行页的 GP 树），立刻换成同格的键盘侧控件 —— 这样按一次方向键就能当场停在键盘那一格里。</summary>
    public static void OnFocusEnter(BUI_Button btn)
    {
        try
        {
            if (!KeyFocusFrame.Enabled || !TwinEnabled || btn == null) return;
            if (_translating) return;                                                // 自己翻译出来的焦点，不再处理
            if (BGW_EnhancedInputMgrV2.GetCurrentInputType() == EGSInputType.Gamepad) return;
            if (Shown(btn) && !HiddenInTree(btn)) return;                            // 看得见 → 游戏自己的事，一概不插手

            var page = FindTwinPage();
            if (page == null) return;
            // 输入态这条闸必须**拿页面当上下文**再读：这一页实机（2026-10-03）里 GSG.Context 取不到，
            // 传 null 会把"界面输入态"读成否 —— 于是焦点进入这一条入口一次都没生效过，
            // 全靠"输入触发"补上（日志里只有 来源=输入触发，没有 来源=焦点进入）。
            if (!IsUiInputMode(page)) return;

            _translating = true;
            try { ReclaimTwin(page, btn, "焦点进入"); }
            finally { _translating = false; }
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[焦点回推] 焦点进入处理异常: {ex.Message}");
        }
    }

    // ── 入口 3：游戏问"这个方向往哪走"（Patches/TalentNavBridge.cs 的 Post 里调）─────

    /// <summary>把游戏自己那条导航图算出来的落点，从"折叠的手柄树"翻译成"看得见的键盘树"
    /// （2026-10-03 实机日志定的案，见 <c>docs/键盘焦点框实验-20261002.md</c> 第十节）。
    ///
    /// <para><b>为什么需要这一步</b>：这一页给两棵树注册的是**同一个**导航委托
    /// （<c>UITalentMain.SetCustomNav</c>，<c>_decomp-b1ui/B1UI.GSUI/UITalentMain.cs:638</c>），
    /// 而委托本体 <c>OnCustomWidgetNav</c>（<c>:651</c>）算目标时**只查 <c>GPItemDic</c>**
    /// （<c>:653</c>）—— 于是键盘那棵上的控件按方向键，游戏算出来的落点全在已折叠的手柄树上，
    /// 焦点过去不了，方向键等于没反应（实机日志：<c>方向=Right → 目标=BI_SkillIcon_GP_Left_C</c>，
    /// 之后再无任何焦点事件）。<b>这里只把落点换成"同一个键在 <c>KBItemDic</c> 里的那一项"</b>
    /// —— 方向的判定仍然完全由游戏自己的 <c>SpellTypeNavDic</c> 做，不注入按键、不模拟手柄。</para>
    ///
    /// <para><b>闸（为什么不会乱改别的页面）</b>：两个开关关着不动；出发点必须**是这一页键盘字典
    /// 里的控件**（手柄那棵当出发点时一律不插手）；落点必须**不在**键盘字典里（游戏没指错就不动）；
    /// 栈顶页必须带 GP/KB 双字典；找不到同格项、或同格项自己不可用（被藏/不能聚焦）就原样返回。
    /// <paramref name="why"/> 只在"没改"时给一句原因进日志，便于下一次实机分辨是哪条闸挡的。</summary>
    public static BUI_Button? TranslateNavTarget(BUI_Button? source, BUI_Button? target, out string why)
    {
        why = "";
        try
        {
            if (!KeyFocusFrame.Enabled) { why = "总开关关着"; return null; }
            if (!TwinEnabled) { why = "修行页开关关着"; return null; }
            if (source == null || target == null) { why = "这一方向游戏本来就没邻居"; return null; }
            if (source == target) { why = "落点就是自己"; return null; }

            var page = GSG.UIMgr?.GetStackTopUIPage();
            if (page == null) { why = "读不到栈顶页面"; return null; }
            if (!IsTwinPage(page)) { why = "栈顶页不是双树页"; return null; }

            var kb = Dict(page, "KBItemDic");
            if (kb == null || kb.Count == 0) { why = "页面键盘字典是空的"; return null; }
            if (!InDict(kb, source)) { why = "出发点不在页面键盘字典里"; return null; }

            // 落点本来就在**看得见**的树上 → 不用翻译（2026-10-05 加，法术整备那一层）：
            // 那一页的法术小图标现在由 TalentSpellLayout 直接用键盘树的基准点算落点，
            // 算出来的落点本身就是看得见的键盘侧控件；再往下走只会白写一行
            // "未改：键盘字典里没有同格的项"（那本字典只装四个大格子，装不下小图标）。
            // 位置放在"出发点必须在键盘字典里"之后：手柄那棵树当出发点时仍旧走上面那句原话，
            // 手柄侧日志口径一个字不变。
            if (Shown(target) && !HiddenInTree(target)) { why = "落点本来就在看得见的树上"; return null; }

            if (InDict(kb, target)) { why = "落点本来就在键盘那棵上"; return null; }

            var twin = StrictTwin(page, target);
            if (twin == null) { why = "键盘字典里没有同格的项"; return null; }
            if (!Usable(twin))
            {
                why = $"同格项不可用（可见={Shown(twin)}，被藏={HiddenInTree(twin)}，可聚焦={CanFocus(twin)}）";
                return null;
            }
            return twin;
        }
        catch (Exception ex)
        {
            why = $"异常: {ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }

    // ── 入口 4：给"游戏漏掉自定义导航"的键盘侧控件补上（修行页技能图标）───────────────

    /// <summary>四个方向各设一次规则（与游戏自己 <c>SetCustomNav</c> 里那四句同序同义）。</summary>
    static readonly EUINavigation[] Directions =
        { EUINavigation.Up, EUINavigation.Down, EUINavigation.Left, EUINavigation.Right };

    static bool _noNavApiWarned;

    /// <summary>给这一页键盘字典里"游戏没给自定义导航"的控件补上（2026-10-03 第三轮实机日志定的案）。
    ///
    /// <para><b>为什么</b>：<c>UITalentMain</c> 建这一页时，<b>手柄侧</b>的技能图标调了
    /// <c>SetCustomNav</c>（<c>_decomp-b1ui/B1UI.GSUI/UITalentMain.cs:310</c>），而<b>键盘侧</b>那一段
    /// （<c>:340-382</c>，建 <c>vISpellItemV4</c> 到 <c>KBItemDic.Add</c>）<b>漏了这一次调用</b>
    /// —— 于是键盘侧技能图标的四个方向没有任何规则，走的是 Slate 的默认几何导航：
    /// 实机表现就是"焦点看着在，方向键按了不动、也不播报"，偶尔还会被扔到顶部标签栏去
    /// （05:25:58 那次 <c>进入背包分类: 根器</c> 就是这么来的；同一段时间
    /// <c>[导航桥接]</c> 一条都没有，因为那条自定义导航压根没被挂上）。</para>
    ///
    /// <para><b>判据</b>：只认"这一项的 <c>OnGSCustomWidgetNavigationDelegate</c> 还是空的"——
    /// 游戏自己给过的（能力图标、以及手柄侧全部）都非空，一律不碰；补过的也非空，所以天然幂等。
    /// 补的动作与游戏 <c>SetCustomNav</c> 一字不差：先 <c>InitCustomWidgetNavigationDelegate()</c>、
    /// 再往委托链上接一个"问页面自己的 <c>OnCustomWidgetNav</c>"的委托、最后四个方向各设一次规则。
    /// <b>方向怎么算仍然完全由游戏自己的 <c>SpellTypeNavDic</c> 决定</b>，这里只是把"缺的那一次注册"补上。</para></summary>
    static void EnsureKbNavRules(GSUIPage page)
    {
        try
        {
            var kb = Dict(page, "KBItemDic");
            if (kb == null || kb.Count == 0) return;

            var fld = ReflectCache.Field(typeof(BUI_Button), "OnGSCustomWidgetNavigationDelegate");
            var navOf = ReflectCache.Method(page.GetType(), "OnCustomWidgetNav", flatten: true);
            if (fld == null || navOf == null)
            {
                if (!_noNavApiWarned)
                {
                    _noNavApiWarned = true;
                    A11yLog.Warning("[导航桥接] 找不到 BUI_Button.OnGSCustomWidgetNavigationDelegate"
                                    + " 或页面的 OnCustomWidgetNav，键盘侧技能图标的导航补不上（其余照旧）");
                }
                return;
            }

            int fixedCount = 0;
            foreach (DictionaryEntry e in kb)
            {
                var btn = ButtonOf(e.Value);
                if (btn == null || HasGSNavDelegate(fld, btn)) continue;    // 游戏给过了 / 我们补过了
                if (InstallCustomNav(page, btn, e.Key, navOf, fld)) fixedCount++;
            }

            if (fixedCount > 0)
            {
                A11yLog.Info($"[导航桥接] 已给 {fixedCount} 个键盘侧控件补上自定义导航"
                             + "（游戏只给了手柄那棵：UITalentMain.cs:310 有、:340-382 漏了）");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[导航桥接] 补导航异常: {ex.Message}");
        }
    }

    /// <summary>把游戏 <c>SetCustomNav</c> 那三件事照做一遍（**不看** <c>Navigation == null</c> 那个闸，
    /// 因为设计器里可能已经给了规则、而那种规则正是要覆盖掉的）。成功返回 true。</summary>
    static bool InstallCustomNav(GSUIPage page, BUI_Button btn, object? spellType, MethodInfo navOf, FieldInfo fld)
    {
        bool hadRules = false;
        try { hadRules = btn.Navigation != null; } catch { }

        btn.InitCustomWidgetNavigationDelegate();       // 游戏自己的公开方法：把 UMG 那个委托绑到 OnCustomWidgetNavigation

        var src = new KbNavSource(page, spellType, navOf);
        var mine = Delegate.CreateDelegate(fld.FieldType, src, nameof(KbNavSource.Nav), ignoreCase: false, throwOnBindFailure: false);
        if (mine == null)
        {
            if (!_noNavApiWarned)
            {
                _noNavApiWarned = true;
                A11yLog.Warning($"[导航桥接] 造不出 {fld.FieldType.Name} 委托，键盘侧技能图标的导航补不上（其余照旧）");
            }
            return false;
        }
        fld.SetValue(btn, Delegate.Combine(fld.GetValue(btn) as Delegate, mine));

        foreach (var dir in Directions) btn.SetCustomWidgetNavigation(dir);

        A11yLog.Info($"[导航桥接] 补导航：{WkUtils.GetClassName(btn)}#{SafeGsid(btn)} 类型={spellType}"
                     + $"（原 Navigation={hadRules}）");
        return true;
    }

    /// <summary>这一项是不是已经有"按类型算方向"的那个委托（游戏给过、或我们补过）。</summary>
    static bool HasGSNavDelegate(FieldInfo fld, BUI_Button btn)
    {
        try { return fld.GetValue(btn) != null; } catch { return false; }
    }

    /// <summary>补上去的那个委托本体：把方向原样交给**页面自己的** <c>OnCustomWidgetNav(Type, Navigation)</c>
    /// —— 与游戏 <c>SetCustomNav</c> 里那句 lambda 一模一样（落点的手柄树→键盘树翻译由
    /// <c>TalentNavBridge</c> 的后置统一做，这里不重复）。</summary>
    sealed class KbNavSource
    {
        readonly GSUIPage _page;
        readonly object? _spellType;
        readonly MethodInfo _navOf;

        public KbNavSource(GSUIPage page, object? spellType, MethodInfo navOf)
        {
            _page = page;
            _spellType = spellType;
            _navOf = navOf;
        }

        public UWidget? Nav(EUINavigation navigation, bool repeated)
        {
            try
            {
                var r = _navOf.Invoke(_page, new[] { _spellType, (object)navigation }) as UWidget;
                if (r == null)
                {
                    // 游戏自己算不出落点（2026-10-05 补，法术整备的四个"外侧"方向就是这种）：
                    // 键盘模式下它拿的是**已折叠的手柄树**当基准点，而且那本导航账只有手柄模式会填
                    // （见 TalentSpellLayout 类注释）。这里**不把落点交回 Slate** ——
                    // 实机日志证明交回去焦点也不会动（键盘 19:49:48、手柄 19:33:48 两场都一样），
                    // 改成像手柄按确定键那样程序化送焦点（SetFocusOn），由 TalentSpellLayout 负责。
                    // 非"法术整备"视图 / 手柄在用 / 开关关着时，它自己会空转。
                    TalentSpellLayout.EnterByDirection(_page, _spellType, navigation, "方向键进法术列表");
                    return null;
                }
                return r;
            }
            catch (Exception ex)
            {
                A11yLog.Debug($"[导航桥接] 键盘侧导航委托异常: {ex.Message}");
                return null;
            }
        }
    }

    // ── 孪生翻译：看不见的 GP 控件 → 同格的 KB 控件 ──────────────────────────────

    /// <summary>这一页是不是"自带 GP/KB 双树映射表"的页面（修行页）。</summary>
    static bool IsTwinPage(GSUIPage page)
    {
        var kb = Dict(page, "KBItemDic");
        return kb != null && kb.Count > 0;
    }

    /// <summary>把落在"看不见"控件上的焦点换成页面自己的 GP/KB 映射表里同格的键盘侧控件。
    /// <paramref name="from"/> 为 null = 框架账本里根本没记焦点（用页面自己的当前类型定位）。
    /// 找不到孪生就什么都不做。</summary>
    static void ReclaimTwin(GSUIPage page, BUI_Button? from, string source)
    {
        if (!TwinEnabled) return;

        var kb = Dict(page, "KBItemDic");
        if (kb == null || kb.Count == 0) return;

        var twin = TwinOf(page, Dict(page, "GPItemDic"), kb, from);
        if (twin == null || twin == from) return;
        if (Shown(twin) && !HiddenInTree(twin) && EngineFocused(twin)) return;        // 已经停在孪生身上 → 空转
        FocusTwin(twin, source, from);
    }

    /// <summary>同格孪生怎么找：① GP 字典里按 GSID 认出"这一格是哪一格"，再用同一个键取 KB 项
    /// （最准，等于"用户刚才在哪一格就落到哪一格"）；② 退一步按页面自己的 <c>CurFocusType</c>（当前类型）；
    /// ③ 再退一步取 KB 字典里第一个可见可聚焦的。三步都不成 → 返回 null，什么都不做。</summary>
    static BUI_Button? TwinOf(GSUIPage page, IDictionary? gp, IDictionary kb, BUI_Button? from)
    {
        if (from != null && gp != null)
        {
            int gsid = SafeGsid(from);
            if (gsid >= 0)
            {
                foreach (DictionaryEntry e in gp)
                {
                    var b = ButtonOf(e.Value);
                    if (b == null || SafeGsid(b) != gsid) continue;
                    var twin = ButtonOf(SafeIndex(kb, e.Key));      // 同一个键 = 同一格的键盘侧
                    if (Usable(twin)) return twin;
                    break;
                }
            }
        }

        var cur = ReflectCache.FieldValue(page, "CurFocusType");
        if (cur != null)
        {
            var byCur = ButtonOf(SafeIndex(kb, cur));
            if (Usable(byCur)) return byCur;
        }

        foreach (DictionaryEntry e in kb)
        {
            var b = ButtonOf(e.Value);
            if (Usable(b)) return b;
        }
        return null;
    }

    /// <summary>严格版孪生查找（导航桥接专用）：**只认**"在 GP 字典里按 GSID 认出这一格、再用同一个键取
    /// KB 项"这一步 —— <see cref="TwinOf"/> 后面那两级兜底（当前类型、字典里第一个可用的）是给
    /// "找回丢掉的焦点"用的，当**导航落点**用会跳到不相干的格子上去，所以这里一级都不要。</summary>
    static BUI_Button? StrictTwin(GSUIPage page, BUI_Button gpBtn)
    {
        var gp = Dict(page, "GPItemDic");
        var kb = Dict(page, "KBItemDic");
        if (gp == null || kb == null) return null;

        int gsid = SafeGsid(gpBtn);
        if (gsid < 0) return null;

        foreach (DictionaryEntry e in gp)
        {
            var b = ButtonOf(e.Value);
            if (b == null || SafeGsid(b) != gsid) continue;
            return ButtonOf(SafeIndex(kb, e.Key));      // 同一个键 = 同一格的键盘侧
        }
        return null;
    }

    /// <summary>这个控件是不是字典里那一项（按 GSID 认）。</summary>
    static bool InDict(IDictionary dict, BUI_Button btn)
    {
        int gsid = SafeGsid(btn);
        if (gsid < 0) return false;
        foreach (DictionaryEntry e in dict)
        {
            var b = ButtonOf(e.Value);
            if (b != null && SafeGsid(b) == gsid) return true;
        }
        return false;
    }

    /// <summary>当前栈顶链上"带 GP/KB 双树映射表"的那一页（修行页）。找不到就返回 null。</summary>
    static GSUIPage? FindTwinPage()
    {
        try
        {
            var pages = GSG.UIMgr?.GetAllShowingPage();
            if (pages == null) return null;
            foreach (var p in pages)
            {
                if (p == null || !IsTwinPage(p)) continue;
                if (!IsOnTopChain(p)) continue;
                var root = p.GetRootBUIWidget();
                if (root != null && (!Shown(root) || HiddenInTree(root))) continue;
                return p;
            }
        }
        catch { }
        return null;
    }

    // ── 真正把焦点交出去 ────────────────────────────────────────────────────────

    /// <summary>可见控件这条路：与 2026-10-02 实机确认过的那版一字不差（游戏手柄分支用的就是这一句
    /// <c>SetFocus()</c>）。</summary>
    static void Focus(BUI_Button btn, string source)
    {
        var gsid = btn.GetGSID();
        int now = Environment.TickCount;
        if (gsid == _lastGsid && unchecked(now - _lastTick) < RepeatWindowMs) return;
        _lastGsid = gsid;
        _lastTick = now;

        btn.SetFocus();
        A11yLog.Info($"[焦点回推] {WkUtils.GetClassName(btn)}#{gsid} 键盘焦点已交还引擎"
                     + $"（来源={source}，回推后引擎焦点={EngineFocused(btn)}）");
    }

    /// <summary>孪生那条路：先走游戏自己的 <c>SetFocusOn()</c>（手柄分支同一句，会顺带把游戏那本账、
    /// 详情面板、焦点外观都带上），框架不认（例如焦点账已经记着别的控件，<c>SetFocusOn</c> 会早退）
    /// 时再用引擎的 <c>SetFocus()</c> 兜底 —— 后者保证键盘真的能从这一格继续走。</summary>
    static void FocusTwin(BUI_Button twin, string source, BUI_Button? from)
    {
        var gsid = SafeGsid(twin);
        int now = Environment.TickCount;
        if (gsid == _lastGsid && unchecked(now - _lastTick) < RepeatWindowMs) return;
        _lastGsid = gsid;
        _lastTick = now;

        try { twin.SetFocusOn(); } catch (Exception ex) { A11yLog.Debug($"[焦点回推] 孪生 SetFocusOn 异常: {ex.Message}"); }
        if (!EngineFocused(twin))
        {
            try { twin.SetFocus(); } catch (Exception ex) { A11yLog.Debug($"[焦点回推] 孪生 SetFocus 异常: {ex.Message}"); }
        }

        string fromText = from == null
            ? "框架账本无焦点 → "
            : $"落点={WkUtils.GetClassName(from)}#{SafeGsid(from)} 看不见 → ";
        A11yLog.Info($"[焦点回推] {fromText}{WkUtils.GetClassName(twin)}#{gsid} 键盘侧孪生"
                     + $"（来源={source}，回推后引擎焦点={EngineFocused(twin)}，框架账本={LedgerText()}）");
    }

    /// <summary>此刻游戏那本聚焦账记的是哪个控件（回推有没有把游戏账也带走，靠这一行看）。
    /// 2026-10-03 加：只进日志，不参与任何判断。</summary>
    static string LedgerText()
    {
        try
        {
            var btn = GSG.UIMgr?.GetStackTopUIPage()?.GetFocusWidgetBtn();
            return btn == null ? "无" : $"{WkUtils.GetClassName(btn)}#{SafeGsid(btn)}";
        }
        catch { return "?"; }
    }

    // ── 读数与闸 ────────────────────────────────────────────────────────────────

    /// <summary>此刻是不是"界面输入态"（<c>UIOnly</c> / <c>UIAndGame</c>）。
    /// 战斗中（<c>GameOnly</c>）与读不到一律不算 —— 这条闸是照抄游戏自己的写法
    /// （<c>GSUIPage.cs:199</c> 的 <c>InputMgr.InputModeTracker.InputMode != EGSInputMode.GameOnly</c>），
    /// 用途是**绝不在打斗/HUD 上往界面控件里塞焦点**。</summary>
    static bool IsUiInputMode(GSUIPage? page)
    {
        try
        {
            var ctx = GSG.Context;                       // 世界上下文（主菜单/游戏内都指向当前 World）
            if (ctx == null && page != null) ctx = page.GetRootBUIWidget();   // 取不到就退一步用页面自己的根控件
            if (ctx == null) return false;
            var mode = BGW_EnhancedInputMgrV2.Get(ctx)?.InputModeTracker?.InputMode;
            return mode == EGSInputMode.UIOnly || mode == EGSInputMode.UIAndGame;
        }
        catch { return false; }
    }

    /// <summary>这一页是不是"当前界面的那一页"：栈顶本页，或栈顶页声明的依赖页
    /// （游戏自己的判据 <c>GSUIPage.IsTopingUI()</c>）。</summary>
    static bool IsOnTopChain(GSUIPage page)
    {
        try { return page.IsTopingUI(); } catch { return false; }
    }

    /// <summary>页面自己认的"这页有可编辑文本"闸（游戏鼠标那条路也用同一句，见 <c>GSUIPage.cs:517</c>）。
    /// 有 → 不插手，免得把焦点从输入框里抢走。取不到就当"没有"（照常回推），并留一次警告。</summary>
    static bool HasEditableText(GSUIPage page)
    {
        try
        {
            var m = ReflectCache.Method(typeof(GSUIPage), "HasEditableText", flatten: true);
            if (m == null)
            {
                if (!_noEditableProbeWarned)
                {
                    _noEditableProbeWarned = true;
                    A11yLog.Warning("[焦点回推] 找不到 GSUIPage.HasEditableText，输入框页面的保护闸失效（其余照旧）");
                }
                return false;
            }
            return m.Invoke(page, null) is bool b && b;
        }
        catch { return false; }
    }

    /// <summary>控件此刻可见吗（Collapsed/Hidden 视为不可见）—— 注意这只看**控件自己**，
    /// "祖先被折叠"要用 <see cref="HiddenInTree"/>。</summary>
    static bool Shown(UWidget? w)
    {
        try
        {
            if (w == null || !w.IsValidLowLevel()) return false;
            var v = w.GetVisibility();
            return v != ESlateVisibility.Collapsed && v != ESlateVisibility.Hidden;
        }
        catch { return false; }
    }

    /// <summary>控件是不是"躲在被折叠的祖先底下"（判据①，2026-10-03 修正）。
    /// 游戏折叠的是修行页 GP 的**根节点**（<c>UITalentMain.cs:1096-1099</c>），
    /// 子控件自己的可见性不会跟着变，所以必须顺着父链一路看到顶。
    /// 读不到（拿不到父级）就当"没被藏"——保守，宁可不插手。</summary>
    static bool HiddenInTree(UWidget? w)
    {
        try
        {
            if (w == null || !w.IsValidLowLevel()) return true;
            var parent = w.GetParent();
            for (int i = 0; i < MaxParentHops && parent != null; i++)
            {
                if (!parent.IsValidLowLevel()) break;
                var v = parent.GetVisibility();
                if (v == ESlateVisibility.Collapsed || v == ESlateVisibility.Hidden) return true;
                parent = parent.GetParent();
            }
            return false;
        }
        catch { return false; }
    }

    static bool CanFocus(BUI_Button btn)
    {
        try { return btn.IsCanFocus(); } catch { return false; }
    }

    /// <summary>引擎账：这个控件（或它里面的子控件）此刻是否握着引擎焦点。
    /// 两个读数取或：<c>HasAnyUserFocus</c>（自己或子孙被聚焦）/ <c>HasKeyboardFocus</c>（自己就是键盘焦点）。
    /// 口径来源：<c>BM/UI/ConfirmSpeaker.cs</c> 的"确定/取消"探针注释（2026-09-30 实机：两个读数同步翻转，
    /// 只有一个是真；<c>HasFocusedDescendants</c> 恒否，所以不能用游戏那句 <c>HasRealFocus()</c>）。
    /// 两个读数都取不到（游戏改了 API）→ 返回 true（当作"已经有焦点"）—— 宁可不插手，也不乱推。</summary>
    internal static bool EngineFocused(BUI_Button btn)
    {
        var t = btn.GetType();
        var mAny = ReflectCache.Method(t, "HasAnyUserFocus", flatten: true);
        var mKey = ReflectCache.Method(t, "HasKeyboardFocus", flatten: true);
        if (mAny == null && mKey == null)
        {
            if (!_noSignalWarned)
            {
                _noSignalWarned = true;
                A11yLog.Warning("[焦点回推] 引擎焦点读数（HasAnyUserFocus/HasKeyboardFocus）都取不到，本实验不插手");
            }
            return true;
        }
        return Read(mAny, btn) || Read(mKey, btn);
    }

    static bool Read(MethodInfo? m, object target)
    {
        if (m == null) return false;
        try { return m.Invoke(target, null) is bool b && b; }
        catch { return false; }
    }

    /// <summary>控件可不可用（整条父链上没被藏起来 + 游戏自己认的"能聚焦"）：孪生翻译的验收标准。</summary>
    static bool Usable(BUI_Button? btn)
        => btn != null && Shown(btn) && !HiddenInTree(btn) && CanFocus(btn);

    /// <summary>能不能当**落点**（2026-10-05 加，法术整备的法术小图标用）：口径比 <see cref="Usable"/>
    /// 松一档 —— **只要求看得见**（整条父链没被折叠），与游戏自己的口径一致
    /// （<c>BI_NavigationCS.GetCustomWidgetNav</c> 只挡 <c>ButtonUIStat.Disable</c>/<c>Hide</c> 两种状态，
    /// 从不看 <c>IsCanFocus</c>）。理由：这一页的格子是**程序化聚焦**的（手柄那句
    /// <c>SetFocusOn()</c> 直接点名），<c>IsCanFocus</c> 这个读数在这里不一定代表真闸，
    /// 用它当硬闸可能把本来能落的格子挡掉；所以那个读数只写进日志当参考。</summary>
    internal static bool Landable(BUI_Button? btn, out string detail)
    {
        if (btn == null) { detail = "控件为空"; return false; }
        bool shown = Shown(btn), hidden = HiddenInTree(btn), canFocus = CanFocus(btn);
        detail = $"可见={shown}，被藏={hidden}，可聚焦={canFocus}";
        return shown && !hidden;
    }

    static int SafeGsid(BUI_Button btn)
    {
        try { return btn.GetGSID(); } catch { return -1; }
    }

    /// <summary>页面字段里那本字典（键＝法术类型等游戏内部 enum；调用方按 object 传键）。
    /// <c>internal</c>：法术整备那一层（<see cref="TalentSpellLayout"/>）共用同一套读写。</summary>
    internal static IDictionary? Dict(GSUIPage page, string field)
    {
        try { return ReflectCache.FieldValue(page, field) as IDictionary; } catch { return null; }
    }

    internal static object? SafeIndex(IDictionary? dict, object? key)
    {
        if (dict == null || key == null) return null;
        try { return dict.Contains(key) ? dict[key] : null; } catch { return null; }
    }

    /// <summary>字典里的"项"（VISpellItemV2/VISpellChild 这类包装）→ 它包着的按钮。</summary>
    internal static BUI_Button? ButtonOf(object? item)
    {
        if (item == null) return null;
        try
        {
            var m = ReflectCache.Method(item.GetType(), "GetBUIButton", flatten: true);
            return m?.Invoke(item, null) as BUI_Button;
        }
        catch { return null; }
    }
}
