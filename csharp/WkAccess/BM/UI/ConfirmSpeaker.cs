using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 通用确认弹窗朗读（2026-09-30 新增）：UIConfirm = <c>EnPageID.Confirm</c>(27) /
/// <c>EnPageID.ConfirmThree</c>(28)，蓝图 BUI_Reconfirm / BUI_ReconfirmThree，
/// 数据在页面私有字段 <c>DataStore</c>(<c>DSConfirm</c>) 里（反编译实锤）。
///
/// 现象（用户 2026-09-30 原话）：披挂升阶满品阶后游戏弹出「要穿戴新升阶的披挂吗? / 取消 / 确定」，
/// 一个字都听不到；热重载一次 Mod 又能听到一次，再升一件又哑了。
///
/// 根因（静态考证 + 实机日志）：**这页以前根本没有页面级朗读器**——全仓唯一沾它的地方是
/// <c>BI_ReconfirmBtn_C</c> 的**焦点**提取器（<see cref="B1WidgetExtractors.Extract_ReconfirmBtn"/>，
/// Lua 时代移植），把题面拼在「确定」按钮名后面；焦点链路本身走 Debug 日志，这页又不像别的页面
/// 那样一开就报一句，于是"没听见"是**静默失败**，事后查不出任何痕迹。
/// 12:50 那次日志里连按钮的焦点留痕都没有（当时据此误以为这页不走 UMG 焦点），
/// 12:55 热重载后在同一个弹窗上左右切换，`BI_ReconfirmBtn_C#7301/#7302` 的焦点事件其实**是正常触发的**
/// → 焦点通道能用，但**不能把题面押在它身上**：它是"用户按了键才出声"，弹窗刚弹出来时一个字都没有。
///
/// 方案（不去猜游戏焦点，直接读数据）：页面激活事件（即时）+ 200ms 轮询兜底（管热重载时弹窗已开着）
/// → 反射读 DSConfirm → 念「题面，选项：确定、取消」（<see cref="Poll"/> 的读取部分）。
/// 念完之后**同一个 200ms 轮询继续跑**，盯两个选项按钮谁被选中（<see cref="ProbeOptions"/>），
/// 玩家左右切换时把当前选项单独念一声（用户 2026-09-30 追加要求：切换要有反馈）。
/// **只读不写**：不碰游戏焦点、不改任何游戏状态；探针只调 Has 系方法，读不到就整个不吭声。
///
/// 两条通道不打架（谁先念谁算数）：焦点链路先念了整句（<see cref="A11yMod.UIFocusSpeaker"/> 确认真的
/// 念出去后调 <see cref="NotifyFocusSpokeQuestion"/>），本类这一次就整句让路、也不再做选项探针；
/// 本类先念了，按钮提取器此后只报按钮名（<see cref="ShouldButtonCarryQuestion"/> 为假）。
/// 选项**切换**两条通道都会看到，靠 <see cref="TryClaimOptionSpeech"/> 做同名回声去重（见探针区注释）。
/// 注意"念没念出去"只能由 <see cref="A11yMod.UIFocusSpeaker"/> 判定：
/// 提取器（<see cref="B1WidgetExtractors.Extract_ReconfirmBtn"/>）跑在
/// <see cref="A11yMod.UIFocusBuffer"/> 过滤**之前**，它拿到的文本有可能随后被去重吃掉。
/// </summary>
public static class ConfirmSpeaker
{
    // ── 页面 ID（B1GSUIMgr.RegUIPage 实锤：27 = BUI_Reconfirm，28 = BUI_ReconfirmThree）──
    const int PageConfirm = 27;
    const int PageConfirmThree = 28;

    // ── 轮询参数 ──
    const int FirstDelayMs = 200;       // 首次读取延迟：先让游戏把默认焦点落到「确定」上
    const int PollIntervalMs = 200;     // 读取重试 + 选项探针共用这一拍
    const int RetryMaxTicks = 12;       // 约 2.4 秒（跨"页面显示 → 动作派发 → 富文本绑定"）

    static System.Threading.Timer? _timer;
    static GSUIPage? _dialog;           // 正在处理的弹窗实例
    static bool _handling;              // 本类在管这个弹窗（题面由本类或焦点链路念）
    static bool _announced;             // 本类念过了
    static bool _covered;               // 焦点链路先念了（本类不重复念）
    static string? _lastText;           // 本类念过的那句（同一实例同一句不重念）
    static GSUIPage? _focusDialog;      // 焦点链路念题面时，屏上那个确认弹窗实例（归属判定）
    static string? _focusText;          // 焦点链路念过的那句（留痕用）
    static int _tries;

    // ── 选项探针状态 ──
    static string? _confirmName;        // 确定 的按钮名（读 DSConfirm 得来）
    static string? _cancelName;         // 取消 的按钮名
    static int _selIndex = -1;          // 探针认定当前选中：0=确定 1=取消 -1=还没基线
    static int _probeTicks;             // 探针拍数（开头几拍只记基线）
    static bool _probeWarned;           // "取不到按钮引用"只警告一次

    /// <summary>有确认弹窗、本类正在管（<see cref="A11yMod.UIFocusBuffer"/> 留痕用）。</summary>
    public static bool IsDialogOpen => _handling;

    /// <summary>焦点提取器（<c>BI_ReconfirmBtn_C</c>）该不该把题面拼在按钮名后面：
    /// 本类还没整句念过 → 照旧拼（老行为，一个字不改）；本类已经念过 → 只报按钮名。</summary>
    public static bool ShouldButtonCarryQuestion => !_announced;

    /// <summary>焦点链路**真的念出去了**含题面的一句（<see cref="A11yMod.UIFocusSpeaker"/> 调用——
    /// 必须是"真的念了"：提取器跑在 <see cref="A11yMod.UIFocusBuffer"/> 过滤之前）。
    /// 记下归属的弹窗实例，本类就不重复念这一句。按实例归属、不按时间窗：
    /// 披挂升阶每次问的都是同一句话，时间窗会把下一回误伤成"已念过"。</summary>
    public static void NotifyFocusSpokeQuestion(string text)
    {
        _focusText = text;
        // 优先按"此刻屏上那个确认弹窗"归属（_dialog 可能是上一个弹窗的残留——轮询两秒才复位一次）；
        // 焦点事件发生时弹窗必在屏上，所以 GetAllShowingPage 一定找得到它。
        _focusDialog = FindConfirmPage() ?? _dialog;
    }

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        var id = (int)pageId;
        if (id != PageConfirm && id != PageConfirmThree) return;
        A11yLog.Info($"[Confirm] 确认弹窗激活: {pageId} (ID={id})");
        MaybeWatch();
    }

    /// <summary>轮询兜底（SceneMonitor.OnTick 调用，2 秒一拍），管两条：
    /// ① 热重载时弹窗已经开着——本类静态状态是新的，激活事件早过去了；
    /// ② 弹窗关掉了要复位，否则题面让路会一直生效。
    /// （弹窗存续期间的细活由本类自己的 200ms 定时器做。）</summary>
    public static void Poll()
    {
        try
        {
            if (FindConfirmPage() == null) { Reset(); return; }
            MaybeWatch();
        }
        catch { }
    }

    /// <summary>热重载/卸载：停轮询并让旧程序集闭嘴。</summary>
    public static void Stop()
    {
        try { _timer?.Dispose(); } catch { }
        _timer = null;
        _dialog = null;
        _handling = false;
        _announced = false;
        _covered = false;
        _lastText = null;
        _focusDialog = null;
        _focusText = null;
        _confirmName = null;
        _cancelName = null;
        _selIndex = -1;
        _probeTicks = 0;
        _probeWarned = false;
        _optionSpokenName = null;
        _optionSpokenTick = 0;
        _tries = 0;
    }

    // ── 内部 ──

    /// <summary>要不要开读：换实例就开；同一实例已经念过（或已被焦点链路覆盖）就不念。
    /// 同一实例内容换了也重念——防同一实例被复用于新弹窗
    /// （正常流程 IsKeepAlive=false，关一次就销毁换新实例）。</summary>
    static void MaybeWatch()
    {
        var page = FindConfirmPage();
        if (page == null) return;
        if (ReferenceEquals(page, _dialog) && (_announced || _covered)) return;
        if (ReferenceEquals(page, _dialog))
        {
            var now = ReadDialog(page);
            if (string.IsNullOrEmpty(now) || string.Equals(now, _lastText, StringComparison.Ordinal)) return;
        }
        StartWatch();
    }

    /// <summary>开始盯这个弹窗：清状态 + 起轮询定时器（已在跑的就重置相位）。</summary>
    static void StartWatch()
    {
        _dialog = null;
        _handling = true;
        _announced = false;
        _covered = false;
        _lastText = null;
        _confirmName = null;
        _cancelName = null;
        _selIndex = -1;
        _probeTicks = 0;
        _probeWarned = false;
        _optionSpokenName = null;
        _optionSpokenTick = 0;
        _tries = 0;
        if (_timer == null)
            _timer = new System.Threading.Timer(_ => OnTick(), null, FirstDelayMs, PollIntervalMs);
        else
            _timer.Change(FirstDelayMs, PollIntervalMs);
    }

    static void Reset()
    {
        if (_handling || _dialog != null)
            A11yLog.Debug("[Confirm] 确认弹窗已关闭，状态复位");
        _dialog = null;
        _handling = false;
        _announced = false;
        _covered = false;
        _lastText = null;
        _focusDialog = null;   // 焦点链路的归属判定只对"当前这个弹窗"有效
        _focusText = null;
        _confirmName = null;
        _cancelName = null;
        _selIndex = -1;
        _probeTicks = 0;
        _probeWarned = false;
        _optionSpokenName = null;
        _optionSpokenTick = 0;
        _tries = 0;
        StopTimer();
    }

    static void StopTimer()
    {
        try { _timer?.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite); } catch { }
    }

    static void OnTick()
    {
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                try { Tick(); } catch { }
            });
        }
        catch { }
    }

    static void Tick()
    {
        if (!_handling) { StopTimer(); return; }
        if (_covered) { StopTimer(); return; }   // 焦点链路负责这个弹窗，本类不再掺和

        var page = _dialog ?? FindConfirmPage();
        if (page == null)
        {
            if (++_tries >= RetryMaxTicks) Reset();
            return;
        }
        _dialog = page;

        if (!_announced)
        {
            _tries++;
            var text = ReadDialog(page);
            if (string.IsNullOrEmpty(text))
            {
                // 读不到（字段没绑上/结构变了）：留一条痕，并把"题面让路"撤掉——
                // 退回焦点链路原来的「按钮名 + 题面」兜底，不至于整句话没了。
                if (_tries >= RetryMaxTicks)
                {
                    A11yLog.Warning("[Confirm] 确认弹窗在显示但读不到文本（DSConfirm 字段空），交回焦点链路兜底");
                    _handling = false;
                    StopTimer();
                }
                return;
            }

            if (string.Equals(text, _lastText, StringComparison.Ordinal))
            {
                _announced = true;   // 同一实例同一句：已经念过（相位被打断又重来时走到这里）
            }
            else if (ReferenceEquals(_focusDialog, page))
            {
                // 这个弹窗的题面已经由焦点链路念出去了 → 本类不再整句念，也不再做选项探针
                // （切换反馈交给焦点链路）。
                _covered = true;
                A11yLog.Info($"[Confirm] 题面已由焦点链路念出（{_focusText}），本次页面级朗读让路");
                StopTimer();
                return;
            }
            else
            {
                _announced = true;
                _lastText = text;
                A11yLog.Info($"[Confirm] 弹窗朗读: {text}");
                try { SpeechHistory.Add(text!); } catch { }   // 复查记录（Ctrl+L）：弹窗挡住流程，没听清还能翻回来
                A11yTolk.Speak(text!, interrupt: true);
            }
        }

        ProbeOptions(page);   // 念过之后每一拍都看一眼选项有没有被切走
    }

    // ── 选项切换探针（用户 2026-09-30：左右切换要有反馈）────────────────────────
    // 实机日志实锤（2026-09-30 12:55，热重载后在同一个弹窗上左右切了四次）：
    //   确定[HasFocusedDescendants=否 HasAnyUserFocus=否 IsHovered=否 HasKeyboardFocus=否 焦点框=Visible/1.00 按钮透明=1.00 按钮缩放=-1.00]
    //   取消[HasFocusedDescendants=否 HasAnyUserFocus=是 IsHovered=否 HasKeyboardFocus=是 焦点框=Visible/1.00 按钮透明=1.00 按钮缩放=-1.00]
    // → 能把两个按钮区分开的只有 HasAnyUserFocus / HasKeyboardFocus（两个永远同步翻转、且只有一个是真）；
    //   HasFocusedDescendants 恒否、IsHovered 恒否；焦点框可见性/透明度、按钮透明度/缩放四个视觉读数
    //   全程恒定（缩放那个还读不出来）——**视觉兜底实测无效，已删**，只留这条实锤通道。
    // **只读**：只调 Has 系方法，不碰任何 Set/开关；读不到就返回"判不出来"，一切照旧。

    /// <summary>选项回声去重（焦点链路 ⇄ 本探针）：同一个"选项换人"两条通道都会看到——
    /// 焦点链路是事件驱动（立刻出声），探针 200ms 一拍（慢半拍）。谁先看到谁出声，
    /// 另一个在窗口内看到**同名**就闭嘴。没有它用户会听到同一个选项被念两遍
    /// （12:55 日志里两条留痕只差 2~143ms，第二声是抢断重念、听感像卡了一下）。</summary>
    const int OptionEchoWindowMs = 600;
    static string? _optionSpokenName;   // 最近一次真的念出去的选项名
    static int _optionSpokenTick;       // 那次念的时刻（Environment.TickCount）

    /// <summary>抢这条选项名的播报权：抢到 → 可以出声；没抢到（窗口内同名刚念过）→ 闭嘴。
    /// 只按"同名"去重：左右来回切时名字是交替的，不会误伤真正的新切换。</summary>
    public static bool TryClaimOptionSpeech(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        int now = Environment.TickCount;
        if (string.Equals(name, _optionSpokenName, StringComparison.Ordinal)
            && unchecked(now - _optionSpokenTick) < OptionEchoWindowMs) return false;
        _optionSpokenName = name;
        _optionSpokenTick = now;
        return true;
    }

    /// <summary>按钮此刻是否被选中（两条状态 API 任一为真；两条实测同步，取或只是为了不挑食）。</summary>
    static bool Focused(UUserWidget w)
        => Signal(w, "HasAnyUserFocus") == 1 || Signal(w, "HasKeyboardFocus") == 1;

    static void ProbeOptions(GSUIPage page)
    {
        var btnConfirm = ReflectCache.FieldValue(page, "BtnConfirmRef") as UUserWidget;
        var btnCancel = ReflectCache.FieldValue(page, "BtnCancelRef") as UUserWidget;
        if (btnConfirm == null || btnCancel == null)
        {
            if (!_probeWarned)
            {
                _probeWarned = true;
                A11yLog.Warning("[Confirm] 选项探针: 取不到 BtnConfirmRef/BtnCancelRef，切换没有单独播报");
            }
            return;
        }

        bool fc = Focused(btnConfirm), fx = Focused(btnCancel);
        int sel = fc == fx ? -1 : (fc ? 0 : 1);   // 都选中/都没选中 → 判不出来，等下一拍

        // 开头三拍（约 600ms）只记基线不吭声：刚念完题面，再把默认选项念一遍是噪音；
        // 也容得下探针晚一拍才读出来的情况（基线若是 -1，下一拍读出来仍算基线）。
        if (++_probeTicks <= 3)
        {
            if (sel >= 0) _selIndex = sel;
            return;
        }

        if (sel < 0 || sel == _selIndex) return;
        _selIndex = sel;

        var name = sel == 0 ? _confirmName : _cancelName;
        if (string.IsNullOrEmpty(name)) return;
        if (!TryClaimOptionSpeech(name!))
        {
            // 焦点链路刚刚念过同一个选项（它比探针快半拍）——让路，不重复念
            A11yLog.Info($"[Confirm] 选项切换: {name}（焦点链路刚念过，本类让路）");
            return;
        }
        A11yLog.Info($"[Confirm] 选项切换: {name}");
        A11yTolk.Speak(name!, interrupt: true);
    }

    /// <summary>单个 Has 系状态 API 的读数（1=真 0=假 -1=这个方法不存在/调用失败）。</summary>
    static int Signal(UUserWidget w, string method)
    {
        try
        {
            var mi = ReflectCache.Method(w.GetType(), method) ?? ReflectCache.Method(w.GetType(), method, flatten: true);
            if (mi == null || mi.GetParameters().Length != 0) return -1;
            var v = mi.Invoke(w, null);
            return v is bool b ? (b ? 1 : 0) : -1;
        }
        catch { return -1; }
    }

    /// <summary>找正在显示的确认弹窗实例（弹窗可能不在栈顶——掉落/教学弹窗会压在它上面，
    /// 与 <see cref="PopupSpeaker"/> / <see cref="GuidePopboxSpeaker"/> 同款 GetAllShowingPage 遍历）。</summary>
    static GSUIPage? FindConfirmPage()
    {
        try
        {
            var pages = GSG.UIMgr?.GetAllShowingPage();
            if (pages == null) return null;
            foreach (var p in pages)
            {
                if (p == null) continue;
                var id = p.PageID;
                if (id == PageConfirm || id == PageConfirmThree) return p;
            }
        }
        catch { }
        return null;
    }

    /// <summary>组句：「题面（Title + Info + ItemName），选项：确定、取消」。
    /// 数据源 DSConfirm（反编译）：Title/Info 是 <c>GSUIBiProp&lt;FText&gt;</c>，
    /// Confirm/Cancel/Back 是 <c>GSUIBiProp&lt;DSButtonBase&gt;</c>（按钮名在 DSButtonBase.Name）。
    /// 按钮名带「选项：」前缀，是为了不让"确定，取消"跟题面尾巴连成一句、听不出是选项
    /// （与 <see cref="Navigation.NavMenu"/> 传送确认那句"…？十字键左右选确认或取消"同款口径）。</summary>
    static string? ReadDialog(GSUIPage page)
    {
        var ds = ReflectCache.FieldValue(page, "DataStore");
        if (ds == null) return null;

        var body = new List<string>();
        var title = PropText(ds, "Title");
        var info = PropText(ds, "Info");
        if (!string.IsNullOrEmpty(title)) body.Add(title!);
        if (!string.IsNullOrEmpty(info) && !string.Equals(info, title, StringComparison.Ordinal)) body.Add(info!);
        var item = PropText(ds, "ItemName");   // 购买确认（同一页面的另一种用法）
        if (!string.IsNullOrEmpty(item)) body.Add(item!);

        var opts = new List<string>();
        var confirm = ButtonText(ds, "Confirm");
        if (!string.IsNullOrEmpty(confirm)) opts.Add(confirm!);
        if (PropBoolOrNull(ds, "ShowCancel") != false)
        {
            var cancel = ButtonText(ds, "Cancel");
            if (!string.IsNullOrEmpty(cancel)) opts.Add(cancel!);
        }
        if (PropBoolOrNull(ds, "ShowBack") == true)
        {
            var back = ButtonText(ds, "Back");
            if (!string.IsNullOrEmpty(back)) opts.Add(back!);
        }

        // 探针要用的两个按钮名（选项切换时单独念）
        _confirmName = CleanOne(confirm);
        _cancelName = CleanOne(ButtonText(ds, "Cancel"));

        // 复用弹窗朗读器那套装饰器处理（<KB>/<GP> 翻中文按键名、剥富文本标签）
        var bodyText = Join(body, "，");
        var optText = Join(opts, "、");
        if (bodyText == null && optText == null) return null;
        if (bodyText == null) return $"选项：{optText}";
        if (optText == null) return bodyText;
        // 题面自带句末标点（"…吗？"）就别再塞逗号，读起来是"…吗？选项：…"
        bool endPunct = "。？！?!…".IndexOf(bodyText[bodyText.Length - 1]) >= 0;
        return endPunct ? $"{bodyText}选项：{optText}" : $"{bodyText}，选项：{optText}";
    }

    /// <summary>清理 + 用指定分隔符拼接；全空返回 null。</summary>
    static string? Join(List<string> parts, string sep)
    {
        var cleaned = parts.Select(p => GuidePopboxSpeaker.Clean(p))
                           .Where(p => !string.IsNullOrEmpty(p)).ToList();
        return cleaned.Count == 0 ? null : string.Join(sep, cleaned);
    }

    /// <summary>单个字符串的清理（装饰器处理），空则 null。</summary>
    static string? CleanOne(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        var c = GuidePopboxSpeaker.Clean(s!);
        return string.IsNullOrEmpty(c) ? null : c;
    }

    /// <summary>GSUIBiProp&lt;FText&gt; 字段 → 文本。</summary>
    static string? PropText(object ds, string name)
        => Text(ReflectCache.BiPropValue(ReflectCache.FieldValue(ds, name)));

    /// <summary>GSUIBiProp&lt;DSButtonBase&gt; 字段 → 按钮名（DSButtonBase.Name 是 GSUIBiProp&lt;FText&gt;）。</summary>
    static string? ButtonText(object ds, string name)
    {
        var btn = ReflectCache.BiPropValue(ReflectCache.FieldValue(ds, name));
        if (btn == null) return null;
        return Text(ReflectCache.BiPropValue(ReflectCache.FieldValue(btn, "Name")));
    }

    /// <summary>GSUIBiProp&lt;bool&gt; → 值；读不到返回 null（调用方按"没读到就别自作主张"处理）。</summary>
    static bool? PropBoolOrNull(object ds, string name)
    {
        var v = ReflectCache.BiPropValue(ReflectCache.FieldValue(ds, name));
        return v is bool b ? b : (bool?)null;
    }

    /// <summary>FText → 文本（照抄 <see cref="CommTipsSpeaker"/> 的口径：FText 是引用还是值类型
    /// 不确定，一律走 ToString；空串/纯空白当没有）。</summary>
    static string? Text(object? o)
    {
        try
        {
            if (o == null) return null;
            var s = o.ToString();
            return string.IsNullOrEmpty(s) || s!.Trim().Length == 0 ? null : s.Trim();
        }
        catch { return null; }
    }
}
