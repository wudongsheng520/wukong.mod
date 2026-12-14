using System.Reflection;
using ResB1;                                            // UISettingConfigType（游戏 protobuf 生成的那套）
using WkAccess.A11y;
using WkAccess.A11yMod;
using WkAccess.A11yMod.Patches;
using SysCulture = System.Globalization.CultureInfo;   // 游戏也有个 B1UI.GSUI.CultureInfo，避免撞名

namespace WkAccess.BM.UI;

/// <summary>
/// 亮度滑条的**数值朗读 + 存档补写**（页 37 <c>UIBrightnessSetting</c>、页 34 <c>UIInitSetting</c> 里那一步）。
///
/// <para><b>零占用</b>（2026-12-13 用户查出来的结论：往这页上挂任何东西，长按就废）：
/// 不订游戏的 prop、不订页面构造、不占每帧泵、不挂 Harmony、不写任何常驻状态。
/// 全类只有一条输入：本仓自己的按键松开事件 <see cref="KeyboardPoller.OnAnyKeyUp"/>
/// （那套在 v1.6 里本来就跑着；键盘左/右、手柄十字左/右、左摇杆左/右都在里面）。
/// <b>你不按方向键，本类一行代码都不执行。</b></para>
///
/// <para><b>为什么还要补存</b>（2026-12-13 查实）：加载器的 <c>b1cs.ini</c> 里 <c>EnableJit=1</c>
/// 会把游戏的 Mono 从"解释执行"切成 JIT 模式（0.0.7 之后为了支持补丁才这么干，上游自己说这模式
/// 厂商没测过）。JIT 模式下这一页的 <c>OnChangePercent</c> 收到的浮点参数是 <c>0</c>
/// （偶尔是 <c>2.276007E-38</c> 这种垃圾值，见排查记录），于是：
/// 游戏套的 gamma 是 0、存进去的 <c>ScreenBrightness</c> 是 0，而且下次进页它按
/// <c>CalcPercentFromGamma(GetDisplayGamma())</c> 算起点也是 0 —— 越调越 0。
/// 实测：<c>EnableJit=1</c> 时 ini 里永远是 <c>"0"</c>；<c>EnableJit=0</c> 时同样操作存的是 <c>"38"</c>。
/// 关掉 JIT 等于所有 Harmony 补丁失效，所以改成<b>松手那一刻用真值替它存一次</b>。</para>
///
/// <para><b>什么时候做</b>：左/右<b>松开</b>那一下。这时游戏那一格已经落定，
/// 按住期间的连续加速一点都不被打扰；长按到底就是松手时报最终值 / 存最终值。</para>
///
/// <para><b>怎么拿值</b>：松手那一刻问一句"栈顶页是 37 还是 34 的亮度视图"，
/// 是的话读它 <c>DataStore.Num</c>（纯托管字段），换算成 0~100。</para>
/// </summary>
internal static class BrightnessSpeaker
{
    const string TypeBrightnessPage = "UIBrightnessSetting";   // 页 37：设置 → 亮度校准（独立页）
    const string TypeInitSettingPage = "UIInitSetting";        // 页 34：首次启动设置（亮度是其中一步）

    static bool _started;
    static int _lastPct = int.MinValue;
    static bool _greeted;

    /// <summary>页面那个私有 <c>OnChangePercent</c> 的方法句柄（按页面类型缓存，一个类型一次）。</summary>
    static readonly Dictionary<Type, MethodInfo?> _pctMethodCache = new Dictionary<Type, MethodInfo?>();

    /// <summary>起来（<c>ModMain.Init</c> 里调）：只订我们自己那条键盘事件。</summary>
    public static void Init()
    {
        if (_started) return;
        _started = true;
        try
        {
            KeyboardPoller.OnAnyKeyUp += OnKeyUp;
            A11yLog.Info("[亮度朗读] ✅ 已就绪（零订阅：只听自家按键松开事件，键盘左右 / 手柄十字左右 / 左摇杆左右，松手读一次数、补存一次真值）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[亮度朗读] 初始化异常（本功能不生效，其余照旧）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>收工（<c>ModMain.DeInit</c> 里调）。</summary>
    public static void Stop()
    {
        _started = false;
        try { KeyboardPoller.OnAnyKeyUp -= OnKeyUp; } catch { }
        _lastPct = int.MinValue;
        _greeted = false;
        _pctMethodCache.Clear();
    }

    /// <summary>首次设置页（页 34）的进页朗读文本（由 <c>SliderPageDetector</c> 播，本类不插手）。</summary>
    public static string InitSettingEntryText()
        => "场景亮度调整，左右键调整亮度，按 E 继续";

    /// <summary>方向键松开 → 读一次当前值，补存一次，变了就念。</summary>
    static void OnKeyUp(UnrealEngine.InputCore.FKey key)
    {
        try
        {
            if (!IsAdjustKey(key)) return;

            var page = TopBrightnessPage();
            if (page == null) return;
            var ds = ReflectCache.FieldValue(page, "DataStore") as DSSlider;
            if (ds == null) return;

            int pct = DisplayPercent(ds);
            if (pct < 0) return;

            // 每次都存：游戏每改一格都会往存档里写一次 0，所以"值没变"也不能跳过这步。
            Persist(page, ds, pct);

            if (pct == _lastPct && _greeted) return;
            _lastPct = pct;

            string text = _greeted ? $"{pct}%" : $"{pct}%，左右键调";
            _greeted = true;
            A11yLog.Debug($"[亮度朗读] 数值 {pct}%");
            A11yTolk.Speak(text, true);
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[亮度朗读] 播报异常: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    /// <summary>调亮度的那三对键：键盘左/右 + 手柄十字左/右 + 左摇杆左/右（2026-12-15 补手柄）。
    /// 游戏自己的按键事件把这三套都送进来（摇杆方向键名是 Gamepad_LeftStick_Left/Right，
    /// 实机日志已见），原来只认键盘那对，手柄按了既不念也不补存。</summary>
    static bool IsAdjustKey(UnrealEngine.InputCore.FKey key)
        => key.Equals(UnrealEngine.InputCore.EKeys.Left)
        || key.Equals(UnrealEngine.InputCore.EKeys.Right)
        || key.Equals(UnrealEngine.InputCore.EKeys.Gamepad_DPad_Left)
        || key.Equals(UnrealEngine.InputCore.EKeys.Gamepad_DPad_Right)
        || key.Equals(UnrealEngine.InputCore.EKeys.Gamepad_LeftStick_Left)
        || key.Equals(UnrealEngine.InputCore.EKeys.Gamepad_LeftStick_Right);

    /// <summary>
    /// 松手那一刻，用滑条的真值把这一格**补存**一次。
    ///
    /// <para>两步，都是游戏原本该做的事，只是它现在算不对：</para>
    /// <list type="number">
    /// <item>照它自己的 <c>OnChangePercent</c> 走一遍（套 gamma、刷预览图、存盘）——
    /// 这样画面跟着滑条走，下次进页起点也对；</item>
    /// <item>再用<b>我们自己的字符串</b>存一次兜底：这个值不经任何浮点，
    /// 就算第①步的浮点参数还是坏的，存档里也是真值。</item>
    /// </list>
    /// </summary>
    static void Persist(GSUIPage page, DSSlider ds, int pct)
    {
        float percent = pct / 100f;
        var ctx = ContextOf(page);

        // ① 走一遍游戏自己的那条路（套 gamma、刷预览图、存盘）
        try
        {
            var mi = PctMethod(page.GetType());
            if (mi != null)
            {
                float old = 0f;
                try { old = ds.Percent.Value; } catch { }
                mi.Invoke(page, new object[] { ChangeReason.UiClick, old, percent });
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[亮度存盘] 走游戏回调那步异常（下面照样补存）: {ex.GetType().Name}: {ex.Message}");
        }

        // ② 兜底：字符串是我们自己算的，不经任何浮点，存档里一定是真值
        try
        {
            if (ctx == null)
            {
                A11yLog.Warning("[亮度存盘] 拿不到 WorldContext，这次没补上（存档会是游戏写的那个值）");
                return;
            }

            string value = pct.ToString(SysCulture.InvariantCulture);
            BGW_SettingFuncUtil.SaveSettingData(ctx, UISettingConfigType.ScreenBrightness, value);
            A11yLog.Debug($"[亮度存盘] 松手 pct={pct} 存='{value}'");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[亮度存盘] 补存异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>页面那个私有 <c>OnChangePercent(ChangeReason, float, float)</c>（找不到返回 null，第①步就跳过）。</summary>
    static MethodInfo? PctMethod(Type pageType)
    {
        if (_pctMethodCache.TryGetValue(pageType, out var cached)) return cached;
        MethodInfo? mi = null;
        try
        {
            mi = pageType.GetMethod("OnChangePercent",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (mi != null && mi.GetParameters().Length != 3) mi = null;
        }
        catch { mi = null; }
        _pctMethodCache[pageType] = mi;
        return mi;
    }

    /// <summary>页面的 <c>WorldContext</c>（游戏自己存盘时传的就是它）。取不到返回 null。</summary>
    static UObject? ContextOf(GSUIPage page)
    {
        try
        {
            var t = page.GetType();
            for (var b = t; b != null && b != typeof(object); b = b.BaseType)
            {
                const BindingFlags F = BindingFlags.Instance | BindingFlags.Public
                                       | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

                var p = b.GetProperty("WorldContext", F);
                if (p != null && p.GetIndexParameters().Length == 0)
                {
                    try { if (p.GetValue(page) is UObject u && u != null) return u; } catch { }
                }

                var f = b.GetField("WorldContext", F);
                if (f != null)
                {
                    try { if (f.GetValue(page) is UObject u && u != null) return u; } catch { }
                }
            }

            var m = t.GetMethod("GetWorldContext",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (m != null && m.GetParameters().Length == 0)
            {
                try { if (m.Invoke(page, null) is UObject u && u != null) return u; } catch { }
            }

            if (GSGBtl.WorldContext is UObject g && g != null) return g;
        }
        catch { }
        return null;
    }

    /// <summary>栈顶页是不是那两页里的亮度视图（不是就返回 null）。</summary>
    static GSUIPage? TopBrightnessPage()
    {
        try
        {
            var page = GSG.UIMgr?.GetStackTopUIPage();
            if (page == null) return null;
            string n = page.GetType().Name;
            if (n == TypeBrightnessPage) return page;
            if (n == TypeInitSettingPage && SliderPageDetector.IsActive) return page;
            return null;
        }
        catch { return null; }
    }

    /// <summary>滑条 <c>Num</c> → 界面上的 0~100；读不到返回 -1。</summary>
    static int DisplayPercent(DSSlider ds)
    {
        try
        {
            int min = ds.MinNum.Value, max = ds.MaxNum.Value, num = ds.Num.Value;
            int p = max > min ? (int)Math.Round((num - min) / (float)(max - min) * 100f) : num;
            if (p < 0) p = 0;
            if (p > 100) p = 100;
            return p;
        }
        catch { return -1; }
    }
}
