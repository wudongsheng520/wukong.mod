using WkAccess.A11y;
using WkAccess.A11yMod.Patches;

namespace WkAccess.BM.UI;

/// <summary>
/// 亮度校准页（页 37 <c>UIBrightnessSetting</c>）与首次设置页（页 34 <c>UIInitSetting</c>，
/// 亮度是流程里的一步）的**滑条数值朗读**（2026-12-13 用户需求：左右调的时候要能听到数）。
///
/// <para><b>订的是什么</b>：两页的滑条值都是 <c>DSSlider.Percent</c>（<c>GSUIBiProp&lt;float&gt;</c>，
/// 归一化 0~1；界面上按 0~100 显示、每按一下 1）。游戏自己也订这条：
/// <c>UIBrightnessSetting.OnUIPageConstructImpl</c> 里 <c>BindValueToCustom(DataStore.Percent, OnChangePercent)</c>
/// → 按左右改 → <c>Percent</c> 变 → <c>OnChangePercent</c> 改显示 gamma。我们订同一条 prop，
/// 拿到 <c>(reason, old, now)</c> 只念数，**不碰游戏逻辑**。</para>
///
/// <para><b>为什么不用键盘/输入钩子</b>：滑条是游戏运行时建的 <c>VISlider</c>（不在蓝图控件树里），
/// 方向键被它自己的 input action 吃掉，没有可读的焦点控件——只有这个 prop 是唯一可靠的"变了一下"信号。
/// 同理「恢复默认」跳回默认值也会经过这里，不必单独接。</para>
///
/// <para><b>认页</b>：两个页面类都是 <c>internal</c>，按类型名认（<see cref="GSUIPage"/> 所在程序集里），
/// 页 ID（34/37，见 <c>EnPageID.InitSetting</c> / <c>EnPageID.BrightnessSetting</c>）只写进日志便于对账。
/// 订阅入口是 <see cref="GSUIPagePropWatch.PageConstructed"/>（游戏基类 <c>GSUIPage.OnUIPageConstruct</c>
/// 的后置，本仓长期在用），不新挂 Harmony 补丁。</para>
///
/// <para><b>两条闸</b>：① 页 34 只在亮度滑块视图显示时才念（<see cref="SliderPageDetector.IsActive"/>，
/// 首次设置流程里那页还管着语言/字幕等别的项）；② <c>ChangeReason.UiInit</c> 那次（进页面对账/重置初值）
/// 不念——进页的当前值由进页朗读一次说清，避免"念了开头又立刻蹦一个数"。</para>
/// </summary>
internal static class BrightnessSpeaker
{
    const string TypeBrightnessPage = "UIBrightnessSetting";   // 页 37：设置 → 亮度校准（独立页）
    const string TypeInitSettingPage = "UIInitSetting";        // 页 34：首次启动设置（亮度是其中一步）

    static GSUIPage? _page;
    static string _kind = "";
    static GSUIBiProp<float>? _prop;
    static GSUIBiProp<float>.ValueChangedHandler? _handler;
    static bool _started;

    /// <summary>订上（ModMain.Init 里 <see cref="SliderPageDetector.OnSliderEnter"/> 订阅之后调）。</summary>
    public static void Init()
    {
        if (_started) return;
        _started = true;
        try
        {
            GSUIPagePropWatch.Subscribe(OnPageBuilt);
            // 热重载：本份起来时页面可能已经开着 → 立刻补订一次（两页都试）
            TryAttachOpen((int)EnPageID.BrightnessSetting, TypeBrightnessPage);
            TryAttachOpen((int)EnPageID.InitSetting, TypeInitSettingPage);
            A11yLog.Info("[亮度朗读] ✅ 已订阅页 37/页 34 的滑条数值（左右键改一次念一次）");
        }
        catch (Exception ex)
        {
            A11yLog.Error("[亮度朗读] 订阅异常（本功能不生效，其余照旧）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>退订（ModMain.DeInit 里调，热重载防重复播报）。</summary>
    public static void Stop()
    {
        _started = false;
        try { GSUIPagePropWatch.Unsubscribe(OnPageBuilt); } catch { }
        Detach();
    }

    /// <summary>首次设置页（页 34）的进页朗读文本：带当前数值；读不到就退回不带数值的那句。
    /// 尾巴那句 2026-12-13 改成「按 E 继续」——那一步的键盘确定键由
    /// <see cref="WkAccess.A11yMod.KeyBindings"/> 的 E 顶（原来只说"按确定"，键盘上其实没入口）。</summary>
    public static string InitSettingEntryText()
        => TryCurrentPercent(out int pct)
            ? $"场景亮度调整，当前 {pct}%，左右键调整亮度，按 E 继续"
            : "场景亮度调整，左右键调整亮度，按 E 继续";

    /// <summary>当前滑条数值（0~100）。没订上/读不到返回 false。</summary>
    public static bool TryCurrentPercent(out int pct)
    {
        pct = 0;
        var prop = _prop;
        if (prop == null) return false;
        try
        {
            pct = ToDisplayPercent(prop.Value);
            return true;
        }
        catch { return false; }
    }

    // ── 认页 / 订退 ──

    static void OnPageBuilt(GSUIPage? page)
    {
        // ⚠ 这是"页面构造"多播事件的一个订阅者：本方法抛异常会把排在后面的别的模块一起带走
        // （PageConstructed 的调用方是整段 try），所以这里自己兜住，绝不外泄。
        try
        {
            if (page == null) return;
            var t = page.GetType();
            if (t.Name == TypeBrightnessPage) { Attach(page, TypeBrightnessPage); return; }
            if (t.Name == TypeInitSettingPage) { Attach(page, TypeInitSettingPage); return; }
            // 别的页面构造：什么都不做。**不能**在这里按 IsShowing 判"我们那页关了没有"——
            // 弹窗（比如页 37 的「恢复默认」二次确认）压上来时下层页会 OnUITempHide，那一刻判会误退订，
            // 正好把确认后那次数值变化漏掉。旧页实例留到下次重进时 Attach 里换掉即可（一页引用，无所谓）。
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[亮度朗读] 认页异常（本页数值不念，其余照旧）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void TryAttachOpen(int pageId, string kind)
    {
        try
        {
            var page = GSUIPagePropWatch.FindPage(pageId);
            if (page != null && page.GetType().Name == kind) Attach(page, kind);
        }
        catch { }
    }

    static void Attach(GSUIPage page, string kind)
    {
        if (ReferenceEquals(_page, page) && _prop != null) return;
        Detach();

        var ds = ReflectCache.FieldValue(page, "DataStore") as DSSlider;
        if (ds == null)
        {
            A11yLog.Warning($"[亮度朗读] 页 {SafeId(page)}（{kind}）拿不到 DataStore → 本页数值不念");
            return;
        }

        _page = page;
        _kind = kind;
        _prop = ds.Percent;
        _handler = OnPercentChanged;
        try
        {
            _prop.OnValueChanged += _handler;   // 只能 +=（官方用 Delegate.Combine）
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[亮度朗读] 页 {SafeId(page)}（{kind}）订 Percent 失败: "
                            + $"{ex.GetType().Name}: {ex.Message}");
            Detach();
            return;
        }

        A11yLog.Info($"[亮度朗读] ✅ 已订页 {SafeId(page)}（{kind}）的滑条"
                     + $"（当前 {(TryCurrentPercent(out int p) ? p + "%" : "?")}）");

        // 页 37 原来进页面一声不吭（页 34 的进页朗读由 SliderPageDetector 管，别抢）
        if (kind == TypeBrightnessPage)
            A11yTolk.Speak($"亮度校准，当前 {(TryCurrentPercent(out int pct) ? pct + "%" : "?")}，左右键调整", true);
    }

    static void Detach()
    {
        try { if (_prop != null && _handler != null) _prop.OnValueChanged -= _handler; } catch { }
        _prop = null;
        _handler = null;
        _page = null;
        _kind = "";
    }

    // ── 数值变化 → 念 ──

    static void OnPercentChanged(ChangeReason reason, float oldValue, float newValue)
    {
        // ⚠ 这个回调是在游戏 GSUIBiProp.SetValue 的多播里跑的：抛异常会顺着进游戏代码
        // （轻则这一下改值失败，重则 UI 异常），所以整段兜住。
        try
        {
            var page = _page;
            if (page == null) return;

            // 首次设置页：只在「亮度滑块视图」显示时才念（那页还管语言/字幕/帧率等别的项）
            if (_kind == TypeInitSettingPage && !SliderPageDetector.IsActive) return;

            // 进页面对账/重置初值那次不念（进页朗读已经报过当前值）
            if (reason == ChangeReason.UiInit) return;

            if (Math.Abs(newValue - oldValue) < 0.0001f) return;

            A11yTolk.Speak($"{ToDisplayPercent(newValue)}%", true);
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[亮度朗读] 念数值异常: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    // ── 小工具 ──

    /// <summary>归一化 0~1 → 界面上的 0~100（游戏 <c>DSSlider.Init(0,100,1,…)</c> 的显示口径）。</summary>
    static int ToDisplayPercent(float normalized)
    {
        int p = (int)Math.Round(normalized * 100f);
        if (p < 0) p = 0;
        if (p > 100) p = 100;
        return p;
    }

    static string SafeId(GSUIPage page)
    {
        try { return page.PageID.ToString(); } catch { return "?"; }
    }
}
