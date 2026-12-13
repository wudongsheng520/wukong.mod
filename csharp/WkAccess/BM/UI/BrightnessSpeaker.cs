using WkAccess.A11y;
using WkAccess.A11yMod;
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
    static DSSlider? _slider;          // 订上的那个滑条（打开 CanInput 用）
    static bool _started;

    /// <summary>上一次已经念过的数（0~100）。过滤"同一个数念两遍"：
    /// 值落地那条路（<c>SetNum</c> 后置）和 <c>Percent</c> 那条路会同时到，只念一次。</summary>
    static int _lastPct = int.MinValue;

    /// <summary>本模块认下的那个滑条（<see cref="BrightnessSliderPatch"/> 用它判断"这条是不是亮度那条"）。</summary>
    internal static DSSlider? AttachedSlider => _slider;

    /// <summary>待落地的百分比（0~1）：值在本拍变了先记着，等停手 120ms 再调一次页面自己那套
    /// （gamma+存档）。逐拍落地会把游戏的设置字典整份重写（<c>SetUISettingData</c>），
    /// 长按连发时反而把滑条自己的滚动状态顶掉。</summary>
    static float? _pendingPercent;
    static long _pendingAt;
    static GameFrameTick.Entry? _flushTick;

    /// <summary>停手多久算"这一下改完了"（毫秒）。</summary>
    const int SettleMs = 120;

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
            _flushTick = GameFrameTick.Register("亮度落地（停手后补一次）", 50, FlushPending);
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
        try { GameFrameTick.Unregister(_flushTick); } catch { }
        _flushTick = null;
        Detach();
    }

    /// <summary>首次设置页（页 34）的进页朗读文本：带当前数值；读不到就退回不带数值的那句。
    /// 尾巴那句 2026-12-13 改成「按 E 继续」——游戏的 UI 确认键本来就是 <c>E</c>
    /// （输入映射 <c>IA_GSUIConfirm ← E</c>），原来只说"按确定"，玩家不知道按哪个键。</summary>
    public static string InitSettingEntryText()
        => TryCurrentPercent(out int pct)
            ? $"场景亮度调整，当前 {pct}%，左右键调整亮度，按 E 继续"
            : "场景亮度调整，左右键调整亮度，按 E 继续";

    /// <summary>当前滑条数值（0~100）。没订上/读不到返回 false。
    /// 以滑条自己的 <c>Num</c> 为准（<c>Percent</c> 这台机器上游戏不给同步，见 <see cref="ResyncPercent"/>）。</summary>
    public static bool TryCurrentPercent(out int pct)
    {
        pct = 0;
        var ds = _slider;
        var prop = _prop;
        if (ds == null || prop == null) return false;
        try
        {
            pct = NumToDisplayPercent(BiInt(ds.Num));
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
        _slider = ds;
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
        _lastPct = TryCurrentPercent(out int cur) ? cur : int.MinValue;   // 进页那个数不算"变化"
        A11yLog.Info($"[亮度朗读] 通知链：Percent 上有 {HandlerCount(_prop)} 个订阅，"
                     + $"Num 上有 {HandlerCount(ds.Num)} 个（Num→Percent 那个 DSSlider.UpdatePercent 在不在，看这个数）");

        // 页 37：这份滑条不跟随焦点，键盘左右根本推不动它（实机 15:46 那轮就是：键到了、
        // 值一动不动）。滑条自己的门是 DSQuanController.CanInput —— 只在"按钮被选中"时才被置真，
        // 而这一页没有可被选中的焦点控件。这里替它打开，下面那个 preproc 键盘监听才会真的动数。
        if (kind == TypeBrightnessPage) EnsureSliderInput();

        // 页 37 原来进页面一声不吭（页 34 的进页朗读由 SliderPageDetector 管，别抢）
        if (kind == TypeBrightnessPage)
            A11yTolk.Speak($"亮度校准，当前 {(TryCurrentPercent(out int pct) ? pct + "%" : "?")}，左右键调整", true);
    }

    /// <summary>把这个滑条从"焦点驱动"里解出来：<c>CanInput</c> 置真，键盘左右就能推它。
    /// 同时把现场的四个值记一行日志（排查"念 0%"到底是页面真在 0 还是读错 prop）。</summary>
    static void EnsureSliderInput()
    {
        var ds = _slider;
        if (ds == null) return;
        try
        {
            bool canInput = ds.GetCanInput();
            bool pageCan = true;
            try { pageCan = _page != null && _page.IsCanInputUnderToping(); } catch { }
            string state = $"CanInput={canInput} 页面可输入={pageCan}"
                           + $" Num={BiInt(ds.Num)} 范围={BiInt(ds.MinNum)}~{BiInt(ds.MaxNum)}"
                           + $" 步长={BiInt(ds.NumStep)} 类型={(ds.SliderType == null ? "?" : ds.SliderType.Value.ToString())}";
            if (!canInput)
            {
                ds.SetCanInput(true);
                A11yLog.Info($"[亮度朗读] 滑条原本不收输入（{state}）→ 已替它打开 CanInput");
            }
            else
            {
                A11yLog.Info($"[亮度朗读] 滑条状态：{state}");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[亮度朗读] 打开滑条输入失败: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>页 34 的亮度视图刚露出来时也补一次（那页游戏自己会 SetCanInput，这里只是兜底）。</summary>
    public static void EnsureInitSliderInput()
    {
        if (_kind == TypeInitSettingPage) EnsureSliderInput();
    }

    static int BiInt(GSUIBiProp<int>? prop)
    {
        try { return prop == null ? -1 : prop.Value; } catch { return -1; }
    }

    static void Detach()
    {
        // 页面要换了/关了：把还没落地的那个值先落地（否则"调完立刻按 Esc"会丢）
        try
        {
            if (_pendingPercent != null)
            {
                float want = _pendingPercent.Value;
                _pendingPercent = null;
                if (_page != null) ApplyViaPage(_page, want);
            }
        }
        catch { }

        try { if (_prop != null && _handler != null) _prop.OnValueChanged -= _handler; } catch { }
        _prop = null;
        _handler = null;
        _slider = null;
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
            if (!Speakable()) return;

            // 进页面对账/重置初值那次不念（进页朗读已经报过当前值）
            if (reason == ChangeReason.UiInit) return;

            if (Math.Abs(newValue - oldValue) < 0.0001f) return;

            Announce(ToDisplayPercent(newValue),
                     $"Percent {ToDisplayPercent(oldValue)}→{ToDisplayPercent(newValue)}");
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[亮度朗读] 念数值异常: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    /// <summary>值真正落地那一刻（<see cref="BrightnessSliderPatch"/> 挂的 <c>SetNum</c> 后置调进来）。
    /// <paramref name="num"/> 是滑条自己的 <c>Num</c>（页 37/34 都是 <c>Init(0,100,1,…)</c>，就是界面上那个 0~100）。
    ///
    /// <para><b>两步走</b>：① 立刻念数（这是玩家要的反馈）+ 立刻改 gamma（画面跟着亮）；
    /// ② 把"该存的值"记下来，停手 120ms 后再调页面自己那套 <c>OnChangePercent</c> 把 gamma 与存档一次做完。
    /// 不逐拍做第 ② 步的原因见 <see cref="_pendingPercent"/>：那一步会把设置字典整份重写，
    /// 长按连发时会把滑条自己的滚动状态顶掉，长按就退化成点按了（2026-12-13 用户报的问题）。</para></summary>
    internal static void OnSliderNumSet(DSSlider ds, int num)
    {
        try
        {
            if (!ReferenceEquals(ds, _slider)) return;
            if (!Speakable()) return;
            Announce(NumToDisplayPercent(num), "SetNum");

            float want = NormalizedOf(ds);
            ApplyGamma(want);            // 视觉：立刻
            _pendingPercent = want;      // 存档：停手后
            _pendingAt = Environment.TickCount;
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[亮度朗读] 念数值异常: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    /// <summary>停手 <see cref="SettleMs"/> 之后落地一次（每帧泵每 50ms 叫一次）。</summary>
    static void FlushPending()
    {
        if (_pendingPercent == null) return;
        if (Environment.TickCount - _pendingAt < SettleMs) return;
        float want = _pendingPercent.Value;
        _pendingPercent = null;
        var page = _page;
        if (page == null) return;
        ApplyViaPage(page, want);
    }

    /// <summary>只管画面：按百分比算 gamma 直接设给引擎（跟游戏 <c>OnChangePercent</c> 第一步同一个调用）。
    /// 比整套 <c>OnChangePercent</c> 便宜得多，长按连发时每拍调都没事。</summary>
    static void ApplyGamma(float want)
    {
        try
        {
            var world = WorldContext();
            if (world == null) return;
            UGSE_EngineFuncLib.SetDisplayGamma(world, BGW_ScreenSettingFunUtil.CalGamma(want));
        }
        catch { }
    }

    /// <summary>页面自己的 <c>WorldContext</c>（<c>GSBObject</c> 上的字段，反射取一次）。</summary>
    static UObject? WorldContext()
    {
        var page = _page;
        if (page == null) return null;
        try { return ReflectCache.FieldValue(page, "WorldContext") as UObject; } catch { return null; }
    }

    /// <summary>把游戏漏掉的那一环补上：<c>Num</c> 变了，<c>Percent</c> 却没跟着变。
    ///
    /// <para>实机 16:05 那轮：按右 41→55，<c>SetNum</c> 一个个都到了，可 <c>Percent</c>
    /// 一次没动（我们订着它，一声没响），连带游戏的 <c>OnChangePercent</c> 也没跑——
    /// 于是 gamma 没改、<c>SaveSettingData</c> 没写，退出重进又回到 0%、滑条贴在最左边。</para>
    ///
    /// <para><b>16:21 实机对账</b>：按右 1→57，退出重进读到 55%，完整退游戏再进也是 55%
    /// ——gamma 与存档两条都真的生效了。靠的就是下面这个"直接调页面自己的 <c>OnChangePercent</c>"。
    /// 至于 16:16 那轮游戏自己为什么没走这一步，没查清；现在不再依赖它。</para>
    ///
    /// <para><b>为什么只在停手后调</b>：它里面除了 gamma，还会走
    /// <c>SaveSettingData → SetLocalSetteting → SetUISettingData</c>（把整份设置字典重新序列化）。
    /// 逐拍调等于长按期间每 100 毫秒重写一次设置，会把滑条自己的滚动状态顶掉，
    /// 长按就退化成点按（2026-12-13 用户报的问题，见 <see cref="_pendingPercent"/>）。</para></summary>
    static void ApplyViaPage(GSUIPage page, float want)
    {
        try
        {
            var mi = ReflectCache.Method(page.GetType(), "OnChangePercent");
            if (mi == null)
            {
                A11yLog.Warning($"[亮度朗读] 页 {SafeId(page)} 上找不到 OnChangePercent → 亮度/存档没法替它落地");
                return;
            }
            mi.Invoke(page, new object[] { ChangeReason.UiClick, 0f, want });

            // 顺手把 prop 补齐（游戏自己那条链没跟上时，页面里别的地方还在读它）
            var prop = _prop;
            if (prop != null && Math.Abs(want - prop.Value) >= 0.0005f)
                prop.SetValue(ChangeReason.UiClick, want, false);
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[亮度朗读] 调 OnChangePercent 失败: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    /// <summary>现在这一页该不该出声（订上了 + 页 34 只在滑块视图里才念）。</summary>
    static bool Speakable()
    {
        if (_page == null || _slider == null) return false;
        if (_kind == TypeInitSettingPage && !SliderPageDetector.IsActive) return false;
        return true;
    }

    /// <summary>念一个数（0~100）。同一个数连着来两遍只念一遍（两条取值路径会同时到）。</summary>
    static void Announce(int pct, string src)
    {
        if (pct < 0) pct = 0;
        if (pct > 100) pct = 100;
        if (pct == _lastPct) return;
        _lastPct = pct;
        A11yLog.Info($"[亮度朗读] 数值 {pct}%（{src}）");
        A11yTolk.Speak($"{pct}%", true);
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

    /// <summary>滑条自己的 <c>Num</c> → 界面上的 0~100（<c>Percent=(Num-Min)/(Max-Min)</c> 反着算）。</summary>
    static int NumToDisplayPercent(int num)
    {
        var ds = _slider;
        if (ds == null) return num;
        try
        {
            int min = ds.MinNum.Value, max = ds.MaxNum.Value;
            if (max <= min) return num;
            return ToDisplayPercent((num - min) / (float)(max - min));
        }
        catch { return num; }
    }

    /// <summary>滑条现在的归一化值（0~1），也就是 <c>Percent</c> 本该有的那个数。</summary>
    static float NormalizedOf(DSSlider ds)
    {
        try
        {
            int min = ds.MinNum.Value, max = ds.MaxNum.Value;
            int num = ds.Num.Value;
            if (max <= min) return 0f;
            float p = (num - min) / (float)(max - min);
            if (p < 0f) p = 0f;
            if (p > 1f) p = 1f;
            return p;
        }
        catch { return 0f; }
    }

    /// <summary>某个 <c>GSUIBiProp</c> 上挂了几个值变化订阅（只在进页面时记一行日志，供排查"通知链断在哪"）。</summary>
    static int HandlerCount(object? prop)
    {
        try
        {
            return (ReflectCache.FieldValue(prop, "OnValueChanged") as Delegate)?.GetInvocationList().Length ?? 0;
        }
        catch { return -1; }
    }

    static string SafeId(GSUIPage page)
    {
        try { return page.PageID.ToString(); } catch { return "?"; }
    }
}
