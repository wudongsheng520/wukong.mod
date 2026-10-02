using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘焦点外观（实验，2026-10-02 用户提出"键盘方向键能不能像手柄一样看见焦点"）。
///
/// <para><b>问题（反编译实锤，不是猜）</b>：键盘按方向键时，引擎的焦点确实一格一格在走
/// ——mod 的朗读就是听这个（<c>BUI_Button.OnAddedToFocusPath</c>）。但画面上那个焦点框
/// 是**游戏自己那本账**画的：<c>BUI_Button.CheckHoverFocusStat</c>（paknav 反编译
/// b1.UI.Comm\BUI_Button.cs:2376）里——手柄输入 → <c>GSIsFocused</c> 为真就显示外观；
/// 键鼠输入 → 还要看**每个控件自己的** <c>KeyBoardShowFocusType</c>
/// （<c>EKeyBoardShowFocusType</c>：不显示／仅Hover时显示／永远显示），
/// 而它的类默认值是<b>不显示</b>（<c>BUI_Button.Initialize</c> 里写死 Hide）。
/// 所以键盘玩这游戏，绝大多数按钮拿不到焦点框，看着就像"焦点没动"。</para>
///
/// <para><b>做法</b>：不碰游戏的输入映射、不模拟手柄，只把**当前获得焦点的那个按钮**的
/// 这个自带开关从"不显示"改成"永远显示"，然后让游戏用它自己的算法重算一次外观
/// （反射调它的 <c>CheckHoverFocusStat</c>，而不是我们自己去写 GSIsShowFocused）——
/// 框、动画、焦点音效全部仍由游戏原逻辑产生。</para>
///
/// <para><b>2026-10-02 实机反馈后的第二半</b>：用户发现"用键盘点进设置再返回，焦点就没了，
/// 得先碰一下手柄把焦点叫出来，键盘才能接着走格子；手柄来回进出却正常"。那是同一道闸的另一面——
/// 引擎焦点的补写游戏**只给手柄做了**（<c>GSUIPage.OnCurInputTypeTrigger</c> 里那个
/// <c>InputType == Gamepad</c> 分支）。所以这个开关现在同时管那份键盘回推
/// （<see cref="KeyFocusReclaim"/>，机制/闸/风险见那边的类注释）。</para>
///
/// <para><b>风险边界（用户问"会不会破坏游戏本体"）</b>：只改运行期内存里一个控件实例的
/// **显示属性**，不写任何文件、不碰 pak/存档/游戏安装目录；关掉开关或重启游戏即完全还原。
/// <b>默认开</b>（2026-10-02 起先是默认关，2026-10-03 实机确认可用后按用户要求改成默认开）；
/// 不想要的话在设置菜单 F3 →「界面显示」→「键盘焦点框」里关掉。
/// 唯一"关不干净"的地方：已经改过的老控件要等它所在页面被重建（关页再开）才恢复原样
/// ——不做"改回去"是故意的：快捷栏那几个格子是游戏**故意**设成"永远显示"的，
/// 我们手里没有"哪些是我改的"的可靠记账，乱写会把游戏自己的设置抹掉。</para>
/// </summary>
public static class KeyFocusFrame
{
    /// <summary>总开关（设置菜单 → 界面显示 → 键盘焦点框；<b>默认开</b>，2026-10-03 用户拍板：
    /// 这套东西实机确认可用之后就该人人都有，不必自己去菜单里找）。</summary>
    public static bool Enabled = true;

    /// <summary>与焦点朗读同一份"无意义控件"名单：这类控件每次按键都被游戏重新聚焦，
    /// 给它们画框只会糊屏（<see cref="UIFocusBuffer"/> 里同款名单）。</summary>
    static readonly HashSet<string> _skip = new(StringComparer.Ordinal)
    {
        "BI_InputActionIcon_C",
    };

    /// <summary>开关切换（设置菜单走这里）。打开时顺手把"当前页面正聚焦的那个按钮"也改上，
    /// 这样不用先走一格就能看到效果；关掉时不回滚（理由见类注释的风险边界）。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        A11yLog.Info($"[焦点框] 键盘焦点外观：{(on ? "开" : "关")}");
        if (on) EnsureCurrent();
    }

    /// <summary>聚焦回调入口（<c>Patches/BUI_Button.cs</c> 的 H_FocusEnter 里调）。</summary>
    public static void Ensure(BUI_Button btn)
    {
        try
        {
            if (!Enabled || btn == null) return;
            var cn = WkUtils.GetClassName(btn);
            if (_skip.Contains(cn)) return;
            // 用游戏自己认的"能不能聚焦"当闸：带父按钮（子按钮，外观随父）的、禁用/隐藏的一律不动
            if (!btn.IsCanFocus()) return;

            var old = btn.KeyBoardShowFocusType;
            if (old == EKeyBoardShowFocusType.Always) return;   // 已经是目标值：不重写、不重复触发外观

            btn.KeyBoardShowFocusType = EKeyBoardShowFocusType.Always;
            Recheck(btn);
            A11yLog.Info($"[焦点框] {cn}#{btn.GetGSID()} 键盘焦点外观已打开（原={old}）");
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[焦点框] 处理异常: {ex.Message}");
        }
    }

    /// <summary>打开开关的那一刻，把当前页面正在聚焦的按钮也改上（取不到就等下一次焦点移动）。</summary>
    static void EnsureCurrent()
    {
        try
        {
            var btn = GSG.UIMgr?.GetStackTopUIPage()?.GetFocusWidgetBtn();
            if (btn != null) Ensure(btn);
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[焦点框] 取当前聚焦控件失败（不影响后续）: {ex.Message}");
        }
    }

    /// <summary>让游戏用它自己的算法重算本控件的外观。改完属性必须补这一步，
    /// 否则要等下一次焦点/悬停变化才会重新走 <c>CheckHoverFocusStat</c>（框会"慢一拍"）。</summary>
    static void Recheck(BUI_Button btn)
    {
        var m = ReflectCache.Method(typeof(BUI_Button), "CheckHoverFocusStat", flatten: true);
        if (m == null)
        {
            A11yLog.Warning("[焦点框] 找不到 CheckHoverFocusStat：属性已写入，外观要到下次焦点变化才生效");
            return;
        }
        try { m.Invoke(btn, new object[] { EChangeReason.InputSet }); }
        catch (Exception ex) { A11yLog.Debug($"[焦点框] 重算外观失败: {ex.Message}"); }
    }
}
