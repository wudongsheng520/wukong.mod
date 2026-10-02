using System.Reflection;
using b1.Plugins.GSInput;   // EGSInputType（b1.BGW 里那些方法用的枚举，不在全局 using 里）
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘引擎焦点回推（"键盘焦点框"实验的第二半，2026-10-02 用户实机反馈后补）。
///
/// <para><b>用户报的现象</b>：用手柄点进设置再返回，焦点能保持；用键盘点进设置再返回，
/// 焦点就没了，得先碰一下手柄把焦点"叫出来"，键盘才能接着走格子。</para>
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
/// <para><b>做法</b>：把上面那句手柄专有的补写，按同样的判断、同样那个 API 补一份给键盘
/// （<c>SetFocus()</c> 就是游戏自己用的那一句，不是 mod 另造的通道）。触发点两个：
/// ① 页面重新回到栈顶（<c>PageResetFocus</c> postfix，等于"一返回就把焦点交还"）；
/// ② 任意输入触发（<c>OnCurInputTypeTrigger</c> postfix，手柄那句本来就住在方法里，等于"按键时兜底"）。
/// 两个触发点共用下面同一套闸，任何一条不满足就什么都不做。</para>
///
/// <para><b>闸（为什么不会乱抢焦点）</b>：开关关着不动；手柄在用不动（那条路游戏自己在走）；
/// 不是界面输入态不动（战斗中/HUD 上绝不插手）；栈顶页面不成立不动；页面框架没记着焦点控件不动；
/// <b>引擎焦点已经在它身上不动</b>（正常导航每一格都命中这条，等于空转）；页面自带可编辑文本不动
/// （照抄游戏自己鼠标那条路的 <c>HasEditableText</c> 闸，免得把焦点从输入框里抢走）；
/// 同一个控件 250ms 内不重复回推。任何一步异常只留一行日志，不往外抛。</para>
///
/// <para>开关与外观那一半共用：设置菜单 F3 →「界面显示」→「键盘焦点框」（见 <see cref="KeyFocusFrame"/>）。
/// 挂补丁的地方在 <c>A11yMod/Patches/GSUIPage.cs</c>（手工按名字挂，找不到方法只留日志）。</para>
/// </summary>
public static class KeyFocusReclaim
{
    /// <summary>同一个控件在这个窗口内不重复回推（防"回推没生效"时每次按键都刷一行日志）。</summary>
    const int RepeatWindowMs = 250;

    static int _lastGsid = int.MinValue;
    static int _lastTick;

    /// <summary>引擎焦点读数两个方法都取不到时只警告一次（游戏改 API 的情况）。</summary>
    static bool _noSignalWarned;

    /// <summary>找不到 HasEditableText 时只警告一次。</summary>
    static bool _noEditableProbeWarned;

    /// <summary>回推入口（两个补丁点都把自己的页面实例传进来）。
    /// <paramref name="page"/> 必须是**此刻真正在最上面**的那一页（<c>IsRealTopingUI()</c>）—— 
    /// 游戏那个输入触发事件是所有活着的页面**都收到一遍**的（每页各订阅一次），
    /// 所以这里第一件事就是把"不是在最上面的那一页"挡掉。<paramref name="source"/> 只进日志，
    /// 便于分清是哪条触发点生效。</summary>
    public static void Try(GSUIPage page, string source)
    {
        try
        {
            if (!KeyFocusFrame.Enabled) return;                                      // 与"键盘焦点框"共用一个开关
            if (BGW_EnhancedInputMgrV2.GetCurrentInputType() == EGSInputType.Gamepad) return;  // 手柄那条路游戏自己在走
            if (page == null || !page.IsRealTopingUI()) return;                      // 只认栈顶这一页
            if (!IsUiInputMode(page)) return;                                        // 只认"界面输入态"，战斗中一律不插手
            if (HasEditableText(page)) return;                                       // 输入框页面：不抢

            var btn = page.GetFocusWidgetBtn();
            if (btn == null) return;                                                 // 框架没记着焦点控件，无从回推
            if (EngineFocused(btn)) return;                                          // 引擎焦点已经在它身上 → 空转

            var gsid = btn.GetGSID();
            int now = Environment.TickCount;
            if (gsid == _lastGsid && unchecked(now - _lastTick) < RepeatWindowMs) return;
            _lastGsid = gsid;
            _lastTick = now;

            btn.SetFocus();                                                          // 游戏手柄分支用的就是这一句
            A11yLog.Info($"[焦点回推] {WkUtils.GetClassName(btn)}#{gsid} 键盘焦点已交还引擎"
                         + $"（来源={source}，回推后引擎焦点={EngineFocused(btn)}）");
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[焦点回推] 异常: {ex.Message}");
        }
    }

    /// <summary>此刻是不是"界面输入态"（<c>UIOnly</c> / <c>UIAndGame</c>）。
    /// 战斗中（<c>GameOnly</c>）与读不到一律不算 —— 这条闸是照抄游戏自己的写法
    /// （<c>GSUIPage.cs:199</c> 的 <c>InputMgr.InputModeTracker.InputMode != EGSInputMode.GameOnly</c>），
    /// 用途是**绝不在打斗/HUD 上往界面控件里塞焦点**。</summary>
    static bool IsUiInputMode(GSUIPage page)
    {
        try
        {
            var ctx = GSG.Context;                       // 世界上下文（主菜单/游戏内都指向当前 World）
            if (ctx == null) ctx = page.GetRootBUIWidget();   // 取不到就退一步用页面自己的根控件当上下文
            if (ctx == null) return false;
            var mode = BGW_EnhancedInputMgrV2.Get(ctx)?.InputModeTracker?.InputMode;
            return mode == EGSInputMode.UIOnly || mode == EGSInputMode.UIAndGame;
        }
        catch { return false; }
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

    /// <summary>引擎账：这个控件（或它里面的子控件）此刻是否握着引擎焦点。
    /// 两个读数取或：<c>HasAnyUserFocus</c>（自己或子孙被聚焦）/ <c>HasKeyboardFocus</c>（自己就是键盘焦点）。
    /// 口径来源：<c>BM/UI/ConfirmSpeaker.cs</c> 的"确定/取消"探针注释（2026-09-30 实机：两个读数同步翻转，
    /// 只有一个是真；<c>HasFocusedDescendants</c> 恒否，所以不能用游戏那句 <c>HasRealFocus()</c>）。
    /// 两个读数都取不到（游戏改了 API）→ 返回 true（当作"已经有焦点"）—— 宁可不插手，也不乱推。</summary>
    static bool EngineFocused(BUI_Button btn)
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
}
