using System.Collections;
using System.Threading.Tasks;
using b1.Plugins.GSInput;      // EGSInputType
using UnrealEngine.SlateCore;  // EUINavigation
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;          // WidgetTreeDumper

namespace WkAccess.A11yMod;

/// <summary>
/// 法术整备页（土地庙 → 修行 → 法术整备，<c>UITalentMain</c> 的 <c>SpellConfig</c> 视图）
/// "键盘进不去法术列表"的修法（2026-10-05 用户实机反馈后补，同日第二版）。
///
/// <para><b>用户报的现象</b>：这一页用键盘时，方向键只能在奇术/身法/毫毛/变身四个大格子之间转，
/// 进不到下一层（每一类自己的法术小图标）；用手柄能进去、能挑、能穿上。</para>
///
/// <para><b>为什么（反编译实锤，不是猜）</b>：这一页给手柄和键盘各准备了一棵平行的控件树，
/// 而"进列表"和"列表里互跳"这两件事，游戏**只给手柄那棵树做了**：
/// <list type="number">
/// <item>进列表（手柄按面键）：<c>UITalentMain.ActiveButton</c>
/// （<c>_decomp-b1ui/B1UI.GSUI/UITalentMain.cs:1061</c>）第一句就是"只认手柄"，
/// 键盘这一支 <c>return</c>，一个动作都不做。</item>
/// <item>列表里互跳：靠导航组件 <c>BI_NavigationCS</c>（画菱形导航线那个）的账；而全游戏**只有一句**
/// 往这本账里写 —— <c>UITalentMain.UpdateLayoutFoldState</c> 里的
/// <c>NavigationCS.UpdateWidgetList(list)</c>（<c>:909</c>），这句在**键盘分支里根本走不到**：
/// 键盘分支（<c>:838-881</c>）填完折叠状态就 <c>return</c> 了。</item>
/// <item>"外侧方向进列表"（<c>:657-693</c>）：它拿的是**手柄树那一格**当基准点（<c>:687-690</c>），
/// 键盘模式下那棵树是折叠的、位置不可信。</item>
/// </list></para>
///
/// <para><b>2026-10-05 第二版：第一版的做法被实机日志证伪</b>。第一版把"算出来的小格子"
/// 当成方向键的**导航落点**交回给 Slate（本文件当时的 <c>AskKbOutward</c>）。实测（键盘 19:49:48、
/// 手柄 19:33:48 两场都一样）：游戏/我们都算出了落点 <c>BI_SkillChildNew_C#…</c>，
/// 但**焦点根本没进去** —— 下一拍按键的出发点仍然是那个大类格子
/// （日志：<c>19:49:53.983 BI_SkillIcon_KB_C#3205 方向=Up …</c>）。
/// 也就是说"外侧方向进列表"这条路**在两种输入下都不成立**（游戏自己那半段也是死的），
/// 手柄真正靠的是**确定键那一句 <c>SetFocusOn()</c>**（程序化送焦点，不走 Slate 导航）。
/// 这一版就照那一句做：算出目标 → 直接 <c>SetFocusOn()</c>（引擎焦点用 <c>SetFocus()</c> 兜底）
/// → 方向键那条路**不再返回落点**。</para>
///
/// <para><b>做法（照抄，不发明）</b>：三件事都按游戏自己的 API 给键盘补一份 ——
/// 一次都不模拟手柄、不注入按键、不改输入映射：
/// <list type="bullet">
/// <item><see cref="EnterLayout"/>＝游戏手柄那句 <c>GetSettingSpellChild()?.GetBUIButton().SetFocusOn()</c>
/// 的键盘版（字典换成 <c>KeyboardLayoutDic</c>），挂在 <c>ActiveButton</c> 后置上；</item>
/// <item><see cref="EnterByDirection"/>＝外侧方向键也走同一句 <c>SetFocusOn()</c>：
/// 先用游戏自己的几何（<c>NavigationCS.GetCustomWidgetNav</c>，基准点换成键盘树上那一格）挑目标，
/// 挑不到就落到"这一类已装备的那一格"，再不行"列表首格"。
/// <b>延迟 30ms 再送</b>：这个入口是站在 Slate 的导航回调里被调用的，当场改焦点会被引擎的导航收尾覆盖，
/// 挪到下一拍最稳（与 <c>B1WidgetExtractors.ScheduleSpellChildCorrection</c> 同一个套路）；</item>
/// <item><see cref="FillNavigationCs"/>＝把 <c>UpdateLayoutFoldState</c> 手柄那半段（<c>:883-909</c>）
/// 照做一遍，只把 GP 字典换成 KB 字典，让**列表内部互跳**那本账有内容。</item>
/// </list></para>
///
/// <para><b>闸（只碰法术整备这一页、只碰键盘）</b>：父开关「键盘焦点框」+ 子开关「修行页键盘焦点」
/// 都开着；输入类型必须是键盘鼠标（手柄那条路游戏自己在走，绝不插手）；页面必须是
/// <c>UITalentMain</c> 且 <c>ShowType == SpellConfig</c>（天赋树视图一个字都不碰）；
/// 任何一步异常只留一行日志，绝不往外抛。</para>
///
/// <para><b>会不会弄坏手柄</b>：会动到那本导航账（<c>WidgetDic</c>），但只在键盘模式、只在法术整备页；
/// 手柄一按，游戏自己的 <c>UpdateLayoutFoldState</c> 会把整本账重建（<c>OnReset</c> + 重新 AddWidget，
/// <c>:909</c>），所以两边不会互相污染。</para>
///
/// <para><b>日志口径</b>：填账 → <c>[法术整备] 已按键盘树填导航账：QiShu 共 N 格（来源=…）</c>
/// （同一个页面同一类只写一次）；送焦点 → <c>[法术整备] …：焦点送进 … → BI_SkillChildNew_C#…</c>；
/// 小格子拿到焦点 → <c>[法术整备] 法术小格子拿到引擎焦点：…（可见=…，被藏=…，可聚焦=…）</c>；
/// 哪条闸挡住 → 同一行末尾带一句原因。</para>
/// </summary>
static class TalentSpellLayout
{
    /// <summary>游戏找"焦点基准点"用的子控件名（<c>BI_NavigationCS.AddWidget</c> 里那句
    /// <c>GetWidgetFromName(Button, B1GlobalFNames.FocusWidget)</c>）。</summary>
    const string FocusWidgetName = "FocusWidget";

    /// <summary>方向键进列表时的延迟（毫秒）：这个入口站在 Slate 的导航回调里，当场改焦点会被收尾覆盖。</summary>
    const int DeferMs = 30;

    /// <summary>"播报预演"的延迟（毫秒）：朗读链是聚焦后 150ms 去读详情面板，我们比它再晚一点，
    /// 读到的就是它读到的那句（只写日志，不出声）。</summary>
    const int PreviewMs = 200;

    static bool _noApiWarned;

    /// <summary>填账日志去重键（同一个页面同一类只写一行，免得每按一下方向键刷一行）。</summary>
    static string _lastFillKey = "";

    // ── 总闸 ────────────────────────────────────────────────────────────────────

    /// <summary>这一页此刻是不是"法术整备"视图（<c>UITalentMain</c> + <c>ShowType=SpellConfig</c>）。</summary>
    public static bool IsSpellConfigPage(GSUIPage? page)
    {
        try
        {
            if (page == null) return false;
            if (page.GetType().Name != "UITalentMain") return false;
            var ds = ReflectCache.FieldValue(page, "DataStore");
            var showType = ReflectCache.FieldValue(ds, "ShowType");
            return showType != null && showType.ToString() == "SpellConfig";
        }
        catch { return false; }
    }

    /// <summary>此刻的输入类型是不是键盘鼠标（手柄那条路游戏自己会走，我们一律不插手）。</summary>
    public static bool IsKeyboard()
    {
        try { return BGW_EnhancedInputMgrV2.GetCurrentInputType() == EGSInputType.KeyboardMouse; }
        catch { return false; }
    }

    /// <summary>三个开关 + 视图 + 输入类型，全过才算"这一页现在轮得到我们动手"。</summary>
    public static bool Ready(GSUIPage? page)
        => KeyFocusFrame.Enabled && KeyFocusReclaim.TwinEnabled && IsKeyboard() && IsSpellConfigPage(page);

    // ── ① 进列表：确定键（照抄游戏手柄那一句，同步送焦点）─────────────────────────

    /// <summary>确定键（回车）在大格子上按下之后：照手柄那一句，把焦点送到"这一类当前已装备的那个法术"上。
    /// 这一类没有已装备的（未装备）时退一步用列表里第一个看得见的小格子。</summary>
    public static void EnterLayout(GSUIPage? page, object? spellType, string why)
    {
        if (spellType == null || !Ready(page)) return;
        try
        {
            var layout = Slot(page!, "KeyboardLayoutDic", spellType);

            // ① 照手柄那一句：这一类**当前已装备**的那一格。
            var child = SettingChild(layout);
            string via = "这一类已装备的那格";
            if (child != null && !KeyFocusReclaim.Landable(child, out var detail))
            {
                A11yLog.Info($"[法术整备] {why}：{spellType} 这一类「已装备」的那一格暂时不可落（{detail}），改用列表首格");
                child = null;
            }

            // ② 没装备 / 装的那格落不下 → 退一步用列表里第一个看得见的小格子。
            if (child == null)
            {
                child = FirstLandableChild(layout, spellType, why);
                via = "列表首格";
            }
            if (child == null)
            {
                A11yLog.Info($"[法术整备] {why}：{spellType} 这一类没有可落的小格子（未解锁/全被藏），不送焦点");
                return;
            }

            // 进去以后方向键要用那本导航账（游戏只给手柄填过），先把账补上再送焦点；
            // 列表内部的键盘移动也要一起补（Slate 的落点进不去这些小格子，见 EnsureChildNav）。
            FillNavigationCs(page, spellType, why);
            EnsureChildNav(page, spellType, why);
            FocusOnNow(child, why, $"{spellType} 的法术列表（{via}）");
        }
        catch (Exception ex) { A11yLog.Debug($"[法术整备] 进列表异常: {ex.Message}"); }
    }

    // ── ①' 进列表：外侧方向键（同一句 SetFocusOn，但延迟一拍）────────────────────

    /// <summary>四个"外侧"方向（奇术按左、变身按右、身法按上、毫毛按下 —— 也就是游戏自己那张
    /// <c>SpellTypeNavDic</c> 在这一页指不出邻居的那四个方向）被按下时：
    /// 挑一个目标小格子（游戏自己的几何落点 → 这一类已装备的那格 → 列表首格），
    /// **延迟 <see cref="DeferMs"/> 毫秒后用游戏手柄同一句 <c>SetFocusOn()</c> 把焦点送进去**。</summary>
    public static void EnterByDirection(GSUIPage? page, object? spellType, EUINavigation nav, string why)
    {
        if (spellType == null || !Ready(page)) return;
        try
        {
            // 先把导航账按键盘树填上：既是几何落点的候选来源，也是**进了列表以后**方向键互跳要用的那本账。
            FillNavigationCs(page, spellType, why);
            EnsureChildNav(page, spellType, why);      // 列表内部的键盘移动也补上（程序化送焦点）

            var target = PickTarget(page!, spellType, nav, why, out var via);
            if (target == null)
            {
                A11yLog.Info($"[法术整备] {why}：方向={nav} {spellType} 这一类没有可落的小格子，不送焦点");
                return;
            }
            ScheduleFocus(target, why, $"{spellType} 的法术列表（方向={nav}，{via}）");
        }
        catch (Exception ex) { A11yLog.Debug($"[法术整备] 外侧方向进列表异常: {ex.Message}"); }
    }

    /// <summary>延迟一拍再送焦点：这个入口多半是站在 Slate 的导航回调里被调用的，
    /// 当场改焦点会被引擎这次导航的收尾覆盖，挪到下一拍最稳
    /// （与 <c>B1WidgetExtractors.ScheduleSpellChildCorrection</c> 同一个套路）。</summary>
    static void ScheduleFocus(BUI_Button target, string why, string desc)
    {
        var pageRef = GSG.UIMgr?.GetStackTopUIPage();
        var targetRef = target;
        A11yLog.Info($"[法术整备] {why}：准备送焦点到 {Name(target)}（{desc}）");

        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(DeferMs);
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        if (targetRef == null || !targetRef.IsValidLowLevel()) return;   // 页面关了/控件重建了
                        if (!Ready(pageRef)) return;                                     // 已经切走/手柄接手了
                        FocusOnNow(targetRef, why, desc);
                    }
                    catch (Exception ex) { A11yLog.Debug($"[法术整备] 延迟送焦点异常: {ex.Message}"); }
                });
            }
            catch (Exception ex) { A11yLog.Debug($"[法术整备] 延迟任务异常: {ex.Message}"); }
        });
    }

    /// <summary>挑"外侧方向"要落到哪一格：① 游戏自己的几何落点（手柄那半用的就是它，
    /// 键盘树基准点再问一次 <c>BI_NavigationCS</c>；实机只有"毫毛+下"算得出来）；
    /// ② 这一类**当前已装备**的那一格（与确定键同一格，最稳）；③ 列表里第一个看得见的。</summary>
    static BUI_Button? PickTarget(GSUIPage page, object spellType, EUINavigation nav, string why, out string via)
    {
        var layout = Slot(page, "KeyboardLayoutDic", spellType);

        var geo = GeometryTarget(page, spellType, nav);
        if (geo != null && KeyFocusReclaim.Landable(geo, out _)) { via = "游戏的几何落点"; return geo; }

        var set = SettingChild(layout);
        if (set != null && KeyFocusReclaim.Landable(set, out _)) { via = "这一类已装备的那格"; return set; }

        via = "列表首格";
        return FirstLandableChild(layout, spellType, why);
    }

    /// <summary>用**键盘树那一格的基准点**向游戏的导航组件问一次落点（与游戏 <c>:687-690</c>
    /// 同一个 API、同一个算法，只换基准点）。算不出/算回自己 → null。</summary>
    static BUI_Button? GeometryTarget(GSUIPage page, object spellType, EUINavigation nav)
        => GeometryFrom(page, spellType, KbIcon(page, spellType), nav);

    /// <summary>同上，但基准点自己指定（列表内部互跳要用"当前那一格"当基准点）。</summary>
    static BUI_Button? GeometryFrom(GSUIPage page, object spellType, BUI_Button? from, EUINavigation nav)
    {
        try
        {
            if (from == null) return null;
            var cs = ReflectCache.FieldValue(page, "NavigationCS");
            if (cs == null) { Warn("读不到 UITalentMain.NavigationCS，法术列表的键盘导航补不上（其余照旧）"); return null; }

            var m = ReflectCache.Method(cs.GetType(), "GetCustomWidgetNav", flatten: true);
            if (m == null) { Warn("找不到 BI_NavigationCS.GetCustomWidgetNav，外侧方向进不了法术列表（其余照旧）"); return null; }

            var target = m.Invoke(cs, new object[] { FocusWidgetOf(from), nav }) as BUI_Button;
            return ReferenceEquals(target, from) ? null : target;
        }
        catch (Exception ex) { A11yLog.Debug($"[法术整备] 问键盘侧落点异常: {ex.Message}"); return null; }
    }

    // ── ② 填导航账（照抄游戏手柄那半段）─────────────────────────────────────────

    /// <summary>照手柄那半，把键盘那棵树的格子填进游戏的导航账（<c>BI_NavigationCS.WidgetDic</c>）。
    /// 内容与游戏 <c>:883-909</c> 一字不差，只把 <c>GamepadLayoutDic</c>/<c>GPItemDic</c>
    /// 换成 <c>KeyboardLayoutDic</c>/<c>KBItemDic</c>。幂等（游戏那句 <c>UpdateWidgetList</c>
    /// 自己会先 <c>OnReset</c> 清账再重填）。</summary>
    public static bool FillNavigationCs(GSUIPage? page, object? spellType, string why)
    {
        if (spellType == null || !Ready(page)) return false;
        try
        {
            var cs = ReflectCache.FieldValue(page, "NavigationCS");
            if (cs == null) { Warn("读不到 UITalentMain.NavigationCS，法术列表的键盘导航补不上（其余照旧）"); return false; }

            var list = new List<BUI_Button>();
            foreach (var b in ShowChildren(page!, spellType))
                if (b != null && !list.Contains(b)) list.Add(b);

            // 游戏手柄那半把大类那一格也放进账里（:891-901）：小格子往上/往左走出列表时要落回它。
            var icon = KbIcon(page, spellType);
            if (icon != null && !list.Contains(icon)) list.Add(icon);

            if (list.Count == 0) return false;

            var upd = ReflectCache.Method(cs.GetType(), "UpdateWidgetList", flatten: true);
            if (upd == null) { Warn("找不到 BI_NavigationCS.UpdateWidgetList，法术列表的键盘导航补不上（其余照旧）"); return false; }
            upd.Invoke(cs, new object[] { list });

            string key = $"{spellType}|{list.Count}|{Gsid(icon)}";
            if (key != _lastFillKey)
            {
                _lastFillKey = key;
                A11yLog.Info($"[法术整备] 已按键盘树填导航账：{spellType} 共 {list.Count} 格（来源={why}）");
            }
            return true;
        }
        catch (Exception ex) { A11yLog.Debug($"[法术整备] 填导航账异常: {ex.Message}"); return false; }
    }

    // ── ③ 列表**内部**的键盘移动（同一套程序化送焦点）────────────────────────────

    static readonly EUINavigation[] AllDirs =
        { EUINavigation.Up, EUINavigation.Down, EUINavigation.Left, EUINavigation.Right };

    /// <summary>给这一类键盘侧的小格子挂上我们自己的方向委托 —— 只在"游戏自己已经挂过委托"的格子上挂
    /// （也就是 <c>Navigation == null</c>、由 <c>BI_NavigationCS.InitCustomWidgetNavigation</c> 注册过的那些；
    /// 设计器自带规则的格子一律不碰，免得改动手柄那边的行为）。
    ///
    /// <para>为什么连列表内部也要自己送焦点：与外侧方向同一条实机结论 —— 把小格子当 Slate 的导航落点
    /// 交回去，焦点根本不会动（它们不是引擎意义上的可聚焦控件，游戏自己是靠 <c>SetFocusOn()</c>
    /// 程序化送进去的）。所以键盘这条路上：目标仍优先用游戏自己的几何（账已按键盘树填好），
    /// 几何算不出来时退化成"列表里的上一格/下一格"（上/左＝前一格，下/右＝后一格），
    /// 然后统一走 <see cref="ScheduleFocus"/> 送焦点。手柄那条路把游戏自己的返回值原样交回去，一个字不改。</para></summary>
    public static int EnsureChildNav(GSUIPage? page, object? spellType, string why)
    {
        if (spellType == null || !Ready(page)) return 0;
        try
        {
            var fld = ReflectCache.Field(typeof(BUI_Button), "OnGSCustomWidgetNavigationDelegate");
            if (fld == null)
            {
                Warn("找不到 BUI_Button.OnGSCustomWidgetNavigationDelegate，列表内部的键盘移动补不上（其余照旧）");
                return 0;
            }

            int n = 0;
            foreach (var btn in ShowChildren(page!, spellType))
            {
                if (btn == null) continue;
                var prev = fld.GetValue(btn) as Delegate;
                if (prev == null) continue;          // 设计器给了规则（游戏没注册过）→ 不碰
                if (HasOurs(prev)) continue;         // 已经挂过（幂等）

                var src = new ChildNavSource(page!, btn, prev, spellType);
                var mine = Delegate.CreateDelegate(fld.FieldType, src, nameof(ChildNavSource.Nav),
                                                   ignoreCase: false, throwOnBindFailure: false);
                if (mine == null)
                {
                    Warn("造不出小格子的方向委托，列表内部的键盘移动补不上（其余照旧）");
                    return n;
                }
                fld.SetValue(btn, Delegate.Combine(prev, mine));
                foreach (var dir in AllDirs) btn.SetCustomWidgetNavigation(dir);
                n++;
            }
            if (n > 0) A11yLog.Info($"[法术整备] 已给 {n} 个小格子挂上键盘侧移动（{spellType}，来源={why}）");
            return n;
        }
        catch (Exception ex) { A11yLog.Debug($"[法术整备] 挂小格子移动异常: {ex.Message}"); return 0; }
    }

    /// <summary>这条委托链里已经有我们挂的那个了没有（幂等判据）。</summary>
    static bool HasOurs(Delegate chain)
    {
        try
        {
            foreach (var d in chain.GetInvocationList())
                if (d.Target is ChildNavSource) return true;
        }
        catch { }
        return false;
    }

    /// <summary>挂在每个小格子上的方向委托：键盘→自己算目标并程序化送焦点（返回 null）；
    /// 手柄→把游戏自己那条链的返回值原样交回去（什么都不改）。</summary>
    sealed class ChildNavSource
    {
        readonly GSUIPage _page;
        readonly BUI_Button _self;
        readonly Delegate _prev;
        readonly object _spellType;

        public ChildNavSource(GSUIPage page, BUI_Button self, Delegate prev, object spellType)
        {
            _page = page;
            _self = self;
            _prev = prev;
            _spellType = spellType;
        }

        public UWidget? Nav(EUINavigation navigation, bool repeated)
        {
            try
            {
                if (!IsKeyboard()) return _prev.DynamicInvoke(navigation, repeated) as UWidget;   // 手柄：照旧
                if (!Ready(_page)) return null;

                var target = GeometryFrom(_page, _spellType, _self, navigation);
                string via = "游戏的几何落点";
                if (target == null || !KeyFocusReclaim.Landable(target, out _))
                {
                    target = Sibling(_page, _spellType, _self, navigation);
                    via = "列表里相邻的一格（几何没算出来）";
                }
                if (target == null) return null;
                ScheduleFocus(target, "列表内移动", $"方向={navigation}（{via}）");
                return null;
            }
            catch (Exception ex)
            {
                A11yLog.Debug($"[法术整备] 小格子方向委托异常: {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>几何算不出来时的兜底：列表里相邻的一格（上/左＝前一格，下/右＝后一格，到头就停）。
    /// 顺序就是游戏自己的 <c>VISpellLayout.GetShowSpellChild()</c> 顺序。</summary>
    static BUI_Button? Sibling(GSUIPage page, object spellType, BUI_Button self, EUINavigation nav)
    {
        try
        {
            int step = (nav == EUINavigation.Up || nav == EUINavigation.Left) ? -1
                     : (nav == EUINavigation.Down || nav == EUINavigation.Right) ? 1 : 0;
            if (step == 0) return null;

            var list = ShowChildren(page, spellType);
            int idx = list.FindIndex(b => b != null && ReferenceEquals(b, self));
            if (idx < 0) return null;
            int next = idx + step;
            if (next < 0 || next >= list.Count) return null;
            return KeyFocusReclaim.Landable(list[next], out _) ? list[next] : null;
        }
        catch { return null; }
    }

    // ── ④ 只读留痕：小格子到底有没有拿到引擎焦点（分辨"没进去"和"进去了没朗读"）──

    /// <summary>法术小格子拿到引擎焦点时：留一行，并把详情面板切到这一格
    /// （由 <c>Patches/BUI_Button.cs</c> 的焦点进入钩子调）。只看法术整备视图里
    /// <c>BI_SkillChildNew*</c> 的控件 —— 一次进列表就一行，不刷屏。
    ///
    /// <para><b>2026-10-05 第三版（用户报"现在能进下一层了，但下一层焦点播报的内容都是错的"）</b>：
    /// 根因在反编译里一眼可见，不是猜 —— 这一页念出来的"名字"只有一个来源：详情面板
    /// <c>TxtName</c>（<c>_decomp-b1ui/B1UI.GSUI/VISpellDetail.cs:213/836</c> 由
    /// <c>DataStore.CurSelectedSpell</c> 变化时填入），而往那个值里写字的
    /// <c>VISpellChild.ShowDetail()</c>（<c>_decomp-b1ui/B1UI.GSUI/VISpellChild.cs:35-42, 90-96</c>）
    /// **只挂在"瞄准"事件 <c>OnGSButtonAimingChange</c> 上**。而"瞄准"是什么，
    /// <c>BUI_Button.CheckIsAimingStat</c>（<c>paknav/out/lockon/all/b1.UI.Comm/BUI_Button.cs:2364-2374</c>）
    /// 写得很白：<b>手柄 ＝ 焦点</b>，<b>键盘鼠标 ＝ 鼠标悬停</b>。
    /// 键盘走的是焦点、没有悬停，所以这一路上 <c>ShowDetail()</c> <b>永远不会被调</b>，
    /// 详情面板（以及靠它朗读的那条链）始终停在上一次被写进去的那个法术上 ——
    /// 于是每一格念出来的都是同一个错名字（这正是用户听到的"内容全是错的"）。
    /// 手柄没人报这个问题，也正是因为手柄的"焦点＝瞄准"，游戏自己把这一步做了。</para>
    ///
    /// <para><b>这一版就补这一步</b>：焦点进小格子时，替它调一次 <c>ShowDetail()</c>（照抄，不发明）。
    /// 调用时机与手柄完全一致 —— 手柄那一下也是在焦点变化的同一个回调里、同一条焦点路径上发生的。
    /// <b>只调这一句</b>，不调同一个委托里的 <c>SetEnterLayout</c>（那是折叠布局状态，
    /// 键盘这条路已经能进能走，不碰它，免得把已经好了的东西改坏）。</para>
    ///
    /// <para><b>顺带的好处</b>：详情面板切对之后，"Y 键详情"（<c>SpellBuildAnnouncer.GetCurrentDescription</c>
    /// 读的也是面板上的 <c>TxtName</c>/<c>TxtCd</c>/<c>TxtCost</c>）在键盘下才跟着一起对；
    /// 在这之前它同样是旧的。</para></summary>
    public static void NoteFocusEnter(BUI_Button? btn)
    {
        try
        {
            if (btn == null) return;
            var page = GSG.UIMgr?.GetStackTopUIPage();
            if (!IsSpellConfigPage(page)) return;
            var cn = WkUtils.GetClassName(btn);
            if (!cn.StartsWith("BI_SkillChildNew", StringComparison.Ordinal)) return;
            KeyFocusReclaim.Landable(btn, out var detail);
            A11yLog.Info($"[法术整备] 法术小格子拿到引擎焦点：{Name(btn)}（{detail}，游戏账={LedgerIs(btn)}）");

            // 手柄在看这一页时游戏自己会做（焦点就是瞄准），一个字都不碰。
            if (!Ready(page)) return;
            ShowDetailFor(page!, btn);
        }
        catch { }
    }

    // ── ④.1 把详情面板切到这一格（键盘缺的那一下"瞄准"）──────────────────────────

    /// <summary>照手柄"瞄准"那一下，把详情面板切到这一格：找到这一格自己的游戏包装
    /// （<c>VISpellChild</c>）→ 调它自己的 <c>ShowDetail()</c>。找不到/调不动只留一行（只报一次）。</summary>
    static void ShowDetailFor(GSUIPage page, BUI_Button btn)
    {
        var child = FindChild(page, btn);
        if (child == null)
        {
            Warn("这一格没找到对应的 VISpellChild，详情面板没切（朗读可能还是旧名字）");
            return;
        }
        int spellId = SpellIdOf(child);
        var m = ReflectCache.Method(child.GetType(), "ShowDetail", flatten: true);
        if (m == null)
        {
            Warn("VISpellChild.ShowDetail 没找到，详情面板没切（朗读可能还是旧名字）");
            return;
        }
        try { m.Invoke(child, null); }
        catch (Exception ex) { A11yLog.Debug($"[法术整备] ShowDetail 调用异常: {ex.Message}"); return; }

        A11yLog.Info($"[法术整备] 已照手柄那一下把详情面板切到这一格（spellId={spellId}）");
        ScheduleSpeechPreview(spellId);
    }

    /// <summary>这一格控件对应的游戏包装对象（<c>VISpellChild</c>）：在页面键盘字典的四个布局里按控件找。
    /// 有了它才拿得到这一格**自己**的法术 id —— 不靠详情面板（那正是会错的那个源）。</summary>
    static object? FindChild(GSUIPage page, BUI_Button btn)
    {
        try
        {
            var dict = KeyFocusReclaim.Dict(page, "KeyboardLayoutDic");
            if (dict == null) return null;
            int want = Gsid(btn);
            if (want < 0) return null;
            foreach (var key in dict.Keys)
            {
                var layout = KeyFocusReclaim.SafeIndex(dict, key);
                if (layout == null) continue;
                var m = ReflectCache.Method(layout.GetType(), "GetShowSpellChild", flatten: true);
                if (!(m?.Invoke(layout, null) is IEnumerable children)) continue;
                foreach (var item in children)
                    if (item != null && Gsid(KeyFocusReclaim.ButtonOf(item)) == want) return item;
            }
        }
        catch { }
        return null;
    }

    /// <summary>这一格自己的法术 id（<c>VISpellChild.SpellID</c>，私有字段；0＝这一格没法术）。</summary>
    static int SpellIdOf(object child)
    {
        try { return ReflectCache.FieldValue(child, "SpellID") is int i ? i : 0; }
        catch { return 0; }
    }

    /// <summary>延迟 <see cref="PreviewMs"/> 把这句"等下会被念出来的话"预演一遍写进日志
    /// （比朗读链那 150ms 稍晚，读到的就是它读到的那句）。只写日志、不出声：
    /// 作用是把"用户到底听到了什么"直接落到日志里，下一轮实机不必再靠猜。</summary>
    static void ScheduleSpeechPreview(int spellId)
    {
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(PreviewMs);
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        if (!SpellBuildAnnouncer.IsSpellConfigView()) return;
                        var said = SpellBuildAnnouncer.GetChildText();
                        var byId = SpellBuildAnnouncer.ResolveSpellName(spellId);
                        A11yLog.Info($"[法术整备] 播报预演：这句话={said ?? "（空）"}"
                                     + $"｜这一格自己的数据表名字={byId ?? "（空）"}");
                    }
                    catch (Exception ex) { A11yLog.Debug($"[法术整备] 播报预演异常: {ex.Message}"); }
                });
            }
            catch { }
        });
    }

    // ── 真正把焦点交出去（游戏手柄那句的同一套）─────────────────────────────────

    /// <summary>把焦点送到某一格：先走游戏自己的 <c>SetFocusOn()</c>（手柄分支同一句，会把游戏那本账、
    /// 详情面板、焦点外观都带上），框架不认（焦点账已经记着它、<c>SetFocusOn</c> 会早退）时再用引擎的
    /// <c>SetFocus()</c> 兜底 —— 与 <c>KeyFocusReclaim.FocusTwin</c> 同款。</summary>
    static void FocusOnNow(BUI_Button target, string why, string desc)
    {
        try
        {
            target.SetFocusOn();
            if (!KeyFocusReclaim.EngineFocused(target))
            {
                try { target.SetFocus(); }
                catch (Exception ex) { A11yLog.Debug($"[法术整备] 小格子 SetFocus 异常: {ex.Message}"); }
            }
            A11yLog.Info($"[法术整备] {why}：焦点送进 {desc} → {Name(target)}"
                         + $"（游戏账={LedgerIs(target)}，引擎焦点={KeyFocusReclaim.EngineFocused(target)}）");
        }
        catch (Exception ex) { A11yLog.Debug($"[法术整备] 送焦点异常: {ex.Message}"); }
    }

    /// <summary>游戏那本聚焦账现在记的是不是这一格。</summary>
    static bool LedgerIs(BUI_Button target)
    {
        try
        {
            var b = GSG.UIMgr?.GetStackTopUIPage()?.GetFocusWidgetBtn();
            return b != null && Gsid(b) == Gsid(target);
        }
        catch { return false; }
    }

    // ── 读数 ────────────────────────────────────────────────────────────────────

    /// <summary>这一类在页面键盘字典里的那一格（<c>KBItemDic[type]</c> 包着的按钮）。</summary>
    public static BUI_Button? KbIcon(GSUIPage? page, object? spellType)
    {
        if (page == null || spellType == null) return null;
        try { return KeyFocusReclaim.ButtonOf(Slot(page, "KBItemDic", spellType)); }
        catch { return null; }
    }

    /// <summary>这一类键盘侧布局里"当前已装备"的那一格（游戏 <c>VISpellLayout.GetSettingSpellChild</c>）。
    /// 只负责取到手，可落性由调用方判（要写日志）。</summary>
    static BUI_Button? SettingChild(object? layout)
    {
        if (layout == null) return null;
        try
        {
            var m = ReflectCache.Method(layout.GetType(), "GetSettingSpellChild", flatten: true);
            return KeyFocusReclaim.ButtonOf(m?.Invoke(layout, null));
        }
        catch { return null; }
    }

    /// <summary>布局里第一个看得见的小格子（"未装备"或已装备那格落不下时的兜底）。</summary>
    static BUI_Button? FirstLandableChild(object? layout, object spellType, string why)
    {
        if (layout == null) return null;
        try
        {
            var m = ReflectCache.Method(layout.GetType(), "GetShowSpellChild", flatten: true);
            if (m?.Invoke(layout, null) is IEnumerable children)
            {
                int n = 0;
                string firstDetail = "";
                foreach (var item in children)
                {
                    var btn = KeyFocusReclaim.ButtonOf(item);
                    if (btn == null) continue;
                    n++;
                    if (KeyFocusReclaim.Landable(btn, out var d)) return btn;
                    if (firstDetail.Length == 0) firstDetail = d;
                }
                if (n > 0)
                    A11yLog.Info($"[法术整备] {why}：{spellType} 列表里 {n} 格一个都落不下（首格：{firstDetail}），不送焦点");
            }
        }
        catch { }
        return null;
    }

    /// <summary>这一类键盘侧布局里所有显示中的小格子（游戏 <c>VISpellLayout.GetShowSpellChild</c>）。</summary>
    static List<BUI_Button?> ShowChildren(GSUIPage page, object spellType)
    {
        var list = new List<BUI_Button?>();
        try
        {
            var layout = Slot(page, "KeyboardLayoutDic", spellType);
            if (layout == null) return list;
            var m = ReflectCache.Method(layout.GetType(), "GetShowSpellChild", flatten: true);
            if (m?.Invoke(layout, null) is IEnumerable children)
                foreach (var item in children) list.Add(KeyFocusReclaim.ButtonOf(item));
        }
        catch { }
        return list;
    }

    /// <summary>页面字段里那本字典（键＝法术类型。SpellType 是游戏内部的 enum，这里一律按 object 传）。</summary>
    static object? Slot(GSUIPage page, string field, object key)
        => KeyFocusReclaim.SafeIndex(KeyFocusReclaim.Dict(page, field), key);

    /// <summary>这一格的"焦点基准点"：与游戏 <c>BI_NavigationCS.AddWidget</c> 同一句
    /// （找名为 <c>FocusWidget</c> 的子控件，找不到就用按钮自己）。</summary>
    static UWidget FocusWidgetOf(BUI_Button btn)
    {
        try
        {
            var w = WidgetTreeDumper.FindChildByName(btn, FocusWidgetName);
            if (w != null && w.IsValidLowLevel()) return w;
        }
        catch { }
        return btn;
    }

    static int Gsid(BUI_Button? b)
    {
        if (b == null) return -1;
        try { return b.GetGSID(); } catch { return -1; }
    }

    static string Name(BUI_Button? b)
        => b == null ? "无" : $"{WkUtils.GetClassName(b)}#{Gsid(b)}";

    static void Warn(string text)
    {
        if (_noApiWarned) return;
        _noApiWarned = true;
        A11yLog.Warning($"[法术整备] {text}");
    }
}
