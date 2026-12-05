using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod.Patches;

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
/// <c>BI_ReconfirmBtn_C</c> 的**焦点**提取器（Lua 时代移植的 `Extract_ReconfirmBtn`，把题面拼在
/// 「确定」按钮名后面；2026-09-30 已退役，原代码留档在
/// <c>docs/archive-ue4ss/确认弹窗朗读-老焦点提取器.md</c>）。它有两个致命点：
/// 一是"用户按了键才出声"，弹窗刚弹出来时一个字都没有；二是**通不通不由 mod 决定**
/// （12:50 那次弹窗在屏上待了 5 分钟、一条焦点留痕都没有，12:55 同一个弹窗上焦点事件又正常触发）。
/// 焦点链路本身还只走 Debug 日志，所以失败是**静默**的，事后查不出任何痕迹。
///
/// 方案（不去猜游戏焦点，直接读数据）：页面激活事件（即时）+ 200ms 轮询兜底（管热重载时弹窗已开着）
/// → 反射读 DSConfirm → **只念题面**（<see cref="Poll"/> 的读取部分；选项列表不念，
/// 2026-09-30 用户拍板"播报问题就好，切换选项能播报就可以"）。
/// 念完之后**同一个 200ms 轮询继续跑**，盯选项按钮谁被选中（<see cref="ProbeOptions"/>），
/// 玩家左右切换时把当前选项单独念一声（用户 2026-09-30 追加要求：切换要有反馈）。
/// **只读不写**：不碰游戏焦点、不改任何游戏状态；探针只调 Has 系方法，读不到就整个不吭声。
///
/// ⚠ <b>2026-10-12 性能改造：那支 200ms 选项探针已从"轮询"改成"事件"</b>（本项最后一支高频表）。
/// 两条路都订上了（见 <see cref="NotifyPageBuilt"/> / <see cref="OnFocusWidgetChanged"/>）：
/// ① <c>BUI_Button.OnGSButtonFocused</c>（<c>b1.UI.Comm\BUI_Button.cs:1426</c> 声明、
///    <c>:1758</c> 唯一 invoke，由 <c>CheckHoverFocusStat</c> 写 <c>GSIsShowFocused</c> 触发）；
/// ② <c>GSUIPage.SetFocusWidget</c> 后置（<c>_decomp-b1ui\GSE.GSUI\GSUIPage.cs:1083</c>）——
///    它是"本页当前焦点控件"这本账的**唯一写点**，形参直接带 <c>Widget</c>。
/// 订上之后 <see cref="_eventDriven"/> 置真：老的 200ms 探测路径（<see cref="ProbeOptions"/>）
/// 不再逐拍跑——那张表只剩"念题面那一句（+ 读不到时重试几拍）"的用处，念出去就自撤
/// （<see cref="Tick"/> 首句；2026-10-12 修：原来这里是"订上就整支不起表"，
/// 而整句朗读只在 Tick 里，结果题面一句都不念）；<c>SetFocusWidget</c> 是全局后置，
/// 热重载时弹窗已开着也管用。
/// 撤不掉的：**"弹窗开出来游戏一次都没给过焦点"这件事本身没有事件**
/// （<c>DefaultBtnId</c> 值没变 → <c>GSUIBiProp.SetValue</c> 不回调 → <c>SetFocusOn</c> 一次都不发），
/// 那个基线只能继续由 <c>DefaultBtnId</c> 静态推（<see cref="ReadDialog"/> 里那一套，一个字没改）；
/// 顺带丢掉的还有"框架账 vs 引擎账"的一致性告警日志（纯诊断，可接受）。
///
/// 两条通道不打架（各管一段，见 <see cref="OnFocusButton"/> / <see cref="TryClaimOptionSpeech"/>）：
/// ① **整句（题面）**：本类一激活就念，不靠焦点；念出来之前先把焦点链路按住，
///    免得弹窗刚开就冒出一声孤零零的按钮名（退出到桌面那个弹窗弹出后 1 毫秒焦点就响）。
/// ② **选项切换**：两条都看得见，谁先看到谁出声（600ms 同名回声去重）。
///    焦点链路念过某一次切换后，说明它对这个弹窗是活的 → 探针**就地退休**，不再每 200ms 轮询
///    （<see cref="ProbeOptions"/> 里的"选项探针退休"）；它要是压根不响，探针就继续兜着。
/// ③ **基线不猜**（2026-09-30 反编译 + 日志两边对上）：探针"当前选中是谁"的初始值不再靠
///    "开头三拍看引擎读到谁"去猜，而是照抄游戏自己的规则：读 <c>DSConfirm.DefaultBtnId</c>
///    （<c>UIConfirm.OnChangeDefaultBtnId</c> 实锤：值 == 确定的 Id(0) → 焦点给确定，否则给取消；
///    而 <c>GSUIBiProp.SetValue</c> 值没变**根本不回调**）。所以"同一个页面实例再开一次同样的弹窗"
///    （值一直是 0）时游戏一次都不会给焦点，弹窗开出来**没有任何按钮被选中**——
///    升阶弹窗（实例复用，按钮号 #7301 两次相同）哑、退出弹窗（每次新实例，-1→0 算变化，
///    激活后 1 毫秒焦点就位）能读，都是这一条决定的，跟"游戏抽风"无关。
///    另外每拍对照"框架账"（<c>GSUIPage.GetFocusWidgetBtn</c>，框架自己记的本页焦点控件）与
///    "引擎账"（<c>HasAnyUserFocus</c>/<c>HasKeyboardFocus</c>）并留日志：实测两本账完全一致
///    （2026-09-30 14:09~14:19，8/8，含"焦点丢失"那一拍），故定案"引擎账为主判据、
///    框架账兜底与交叉核对"，理由见 <see cref="ProbeOptions"/> 里的注释。
/// ④ **兜底**：本类读不到数据时把 <c>_handling</c> 放下，恢复"焦点链路报按钮名"（题面这次听不到）。
/// 注意"念没念出去"只能由 <see cref="A11yMod.UIFocusSpeaker"/> 判定：
/// 提取器跑在 <see cref="A11yMod.UIFocusBuffer"/> 过滤**之前**，它拿到的文本有可能随后被去重吃掉。
///
/// ⚠ 2026-10-07 试过"同一页面实例换了题面也重念"（删存档二次确认），**两轮实机全败，已整体回滚**
/// （提交 <c>f9df4e6</c> + 一轮未提交的补丁，一并归档在分支 <c>keep/pre-rollback-20261007</c>）。
/// 根因不在本类：**任何选项播报都是抢断式**（<c>Speak(..., interrupt: true)</c> 对 NVDA = 先
/// cancelSpeech 再开口），而第二问题面刚出来时**游戏自己**会把焦点从玩家上一问按过的选项挪回它
/// 声明的默认项 —— 那一声就把题面掐了（实测题面开口后 33ms / 298ms / 1466ms / 1499ms）。
/// 要重做先读 <c>docs/LESSONS-确认弹窗题面抢断.md</c>：口径（题面期间选项播报要不要压后）
/// 得先定，光在这个类里加判据堵不住。
///
/// <para><b>2026-12-05 按那条 LESSONS 的说法重做，这次口径先定了（用户拍板 A）</b>：
/// 用户原话「收到来自同一个窗口的文字变化回调时，直接当一个新窗口来念」——对，第二问题面
/// 本来就该像新弹窗：先念整句、选项等念完。之前的漏洞是**探针那条腿没有"题面还没念完"这道闸**
/// （焦点链路 <see cref="OnFocusButton"/> 有），于是换文字时 <see cref="Tick"/> 念完题面、同一拍
/// <see cref="ProbeOptions"/> 就把上一问残留的「确定」报了出去，题面被掐。修法只有一条：
/// 题面开口时立一道闸（<see cref="SpeechActive"/>，判据见那里的三段），闸开着时**没人按键的**
/// 选项变化一律只立基线不出声；玩家真按了方向键（键盘 / 手柄十字键 / 左摇杆）则由
/// <see cref="NotifyPlayerNav"/> 立刻清闸，以玩家为准。零轮询、零新增订阅
/// （读屏在不在念只在"选项真的变了"那一拍问一句，不另起表）。</para>
/// </summary>
public static class ConfirmSpeaker
{
    // ── 页面 ID（B1GSUIMgr.RegUIPage 实锤）──
    // 全游戏**只有四个**页面类会造「确定/取消」按钮（反编译 grep FindChildUserWidget("Btn_Confirm") 穷举），
    // 也就是"确认弹窗"这个领域的全部成员，本类把这四个全管上：
    //   27 = BUI_Reconfirm                        （UIConfirm，数据 DSConfirm）
    //   28 = BUI_ReconfirmThree                   （UIConfirm，同一套数据/字段，多一个「返回」）
    //   86 = BUI_ShaderCompilingConfirm           （UIShaderCompilingConfirm，数据也是 DSConfirm）
    //   97 = BUI_GM_Reconfirm                     （UIGMConfirm，数据 DSGMConfirm，只有确定/取消）
    // 第 5 个造 Btn_Confirm 的是 89 = BUI_MusicExport（博物馆音乐导出页）——那**不是弹窗**，
    // 是页面自己的两个普通按钮，按弹窗读法读它反而会念错，故不收。
    const int PageConfirm = 27;
    const int PageConfirmThree = 28;
    const int PageShaderConfirm = 86;
    const int PageGMConfirm = 97;

    /// <summary>是不是"确认弹窗"这四个页面之一。</summary>
    static bool IsConfirmPage(int id)
        => id == PageConfirm || id == PageConfirmThree || id == PageShaderConfirm || id == PageGMConfirm;

    // ── 轮询参数 ──
    const int FirstDelayMs = 200;       // 首次读取延迟：先让游戏把默认焦点落到「确定」上
    const int PollIntervalMs = 200;     // 读取重试 + 选项探针共用这一拍
    const int RetryMaxTicks = 12;       // 约 2.4 秒（跨"页面显示 → 动作派发 → 富文本绑定"）

    static System.Threading.Timer? _timer;
    static GSUIPage? _dialog;           // 正在处理的弹窗实例
    static bool _handling;              // 本类在管这个弹窗（题面由本类念，切换双通道）
    static bool _announced;             // 本类念过了
    static string? _lastText;           // 本类念过的那句（同一实例同一句不重念）
    static int _tries;

    // ── 选项探针状态 ──
    static string? _confirmName;        // 确定 的按钮名（读 DSConfirm 得来）
    static string? _cancelName;         // 取消 的按钮名
    static string? _backName;           // 返回 的按钮名（三选一那页 = 页 28）
    static int _selIndex = -1;          // 探针认定当前选中：0=确定 1=取消 2=返回 -1=判不出来
    static bool _selObserved;           // 已经真的读到过一次焦点（引擎账或框架账）
    static int _openedTick;             // 念完整句的时刻（判"第一拍算不算刚开"用，见 FreshWindowMs）
    static bool _probeWarned;           // "取不到按钮引用"只警告一次

    // ── 默认项与账本对照 ──
    static int _defaultBtnId = -1;      // DSConfirm.DefaultBtnId 原样读数（0=确定 1=取消 2=返回 -1=没声明）
    static int _fwLast = -1;            // 框架账上一次读数（变化才打日志，防每 200ms 刷屏）
    static bool _bookLogged;            // "弹窗刚开"那行账本对照只打一次

    // ── 事件驱动（2026-10-12）──
    /// <summary>那支 200ms 选项探针已由事件接管（见类头注）。为真时：
    /// ① 老探测路径 <see cref="ProbeOptions"/> 不再跑（<see cref="StartWatch"/> 只放一支
    ///    "只响一次"的表，用来念题面那一句，念完即停）；
    /// ② 上层那支 2 秒心跳跳过本类的 <see cref="Poll"/>
    ///    （接线已在 SceneMonitor.Polling.cs 做，2026-10-12 补）。</summary>
    static bool _eventDriven;
    /// <summary>2 秒心跳的闸（SceneMonitor.Polling.cs 读它）：事件接管了 → 那支 2 秒兜底不再每拍问一次；
    /// 关页复位改由 <see cref="NotifyPageClosed"/> 在关页那一刻做。</summary>
    public static bool EventDriven => _eventDriven;
    /// <summary>三个选项按钮各自的 BUI_Button 实例（订 <c>OnGSButtonFocused</c> 用）。
    /// 只在页面构造那一刻抓一次；页面关闭就退订清空（见 <see cref="NotifyPageClosed"/>）。</summary>
    static BUI_Button? _btnW1, _btnW2, _btnW3;
    /// <summary>三个按钮的 GSID（读不到为 -1；-1 的按钮不订阅）。</summary>
    static int _gsid1 = -1, _gsid2 = -1, _gsid3 = -1;
    static DelButtonFocused? _hBtnFocus;   // 三支订阅共用同一个处理函数
    /// <summary>当前订阅挂在哪一页上（页面构造时记下，退订时对账；-1 = 没挂着）。
    /// 2026-10-12：<see cref="NotifyPageClosed"/> 会被四个确认页的任意一个触发，没有它就分不清
    /// "关的是我这一页"还是"别的确认页关了"。</summary>
    static int _boundPageId = -1;

    // 2026-10-08 清理：IsDialogOpen 只读口（UIFocusBuffer 留痕用）随删存档弹窗那轮回滚
    // （f9df4e6 归档在 keep/pre-rollback-20261007）失去唯一调用者，已删；
    // _handling 仍是本类"我正在管这个弹窗"的真值。

    /// <summary>焦点链路看到确认弹窗按钮了（<see cref="A11yMod.UIFocusSpeaker"/> 调用）。
    /// 返回 true = 这一声该由焦点链路出；false = 让路。
    ///
    /// 两种情形：
    /// ① 本类还没念出整句（<c>!_announced</c>）→ **按住**：弹窗刚开就有焦点事件的地方
    ///    （退出到桌面那个弹窗弹出后 1 毫秒焦点就响）会先冒出一声孤零零的按钮名，
    ///    听着像"抢话"；等本类把整句念了再放行。
    /// ② 本类已经念过整句 → 放行（这一声就是切换反馈，只出按钮名），
    ///    顺手记下"这条切换是焦点链路念的"，探针那边据此退休。
    /// 本类没在管这个弹窗（读不到数据、或压根不是那四页）时 <c>_handling</c> 为假 → 直接放行。</summary>
    public static bool OnFocusButton(string text)
    {
        if (_handling && !_announced) return false;
        // 题面念着、没人按键：游戏自己挪焦点（上一问残留 → 默认项）不算切换，别出声抢断。
        // 玩家真按键时 NotifyPlayerNav 已经把闸清掉，这里自然放行（口径 A：以玩家为准）。
        if (_handling && SpeechActive) return false;
        return TryClaimOptionSpeech(text, byFocus: true);
    }

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        var id = (int)pageId;
        if (!IsConfirmPage(id)) return;
        A11yLog.Info($"[Confirm] 确认弹窗激活: {pageId} (ID={id})");
        MaybeWatch();
    }

    /// <summary>轮询兜底（SceneMonitor.OnTick 调用，2 秒一拍），管两条：
    /// ① 热重载时弹窗已经开着——本类静态状态是新的，激活事件早过去了；
    /// ② 弹窗关掉了要复位，否则题面让路会一直生效。
    /// （弹窗存续期间的细活由本类自己的 200ms 定时器做。）
    /// <para>2026-10-12：选项那一半已改事件驱动（<see cref="EventDriven"/>）——
    /// 事件接管后上面那两条都由别的地方管了（① <see cref="Stop"/> 里复位、② <see cref="NotifyPageClosed"/>），
    /// 所以 <c>SceneMonitor.Polling.cs</c> 现在只在 <see cref="EventDriven"/> 为假时才叫本方法；
    /// 本方法本身签名与行为一个字没改（没订上事件时照旧每 2 秒兜着）。</para></summary>
    public static void Poll()
    {
        try
        {
            if (FindConfirmPage() == null) { Reset(); return; }
            MaybeWatch();
        }
        catch { }
    }

    // ── 题面订阅（2026-10-10 性能改造 §四.6·6.6：题面从"每 200ms 读一次"改成"游戏发通知"）──
    // 反编译实锤：DSConfirm.Title/Info 是 GSUIBiProp<FText>（B1UI.GSUI\DSConfirm.cs:175/177），
    // 写点 :248/249（AShowConfirm）与 :281/282（AShowConfirmThree），另有 UIConfirm.cs:120 直写 Info。
    // 一律 OnValueChanged += —— BindValueToCustom 是 protected，Mod 从外部调不到。
    // ⚠ 选项探针**保留**：DSConfirm 里没有"当前选中项"这个 prop（只有 :189 DefaultBtnId），
    // 那 200ms 表缩到"念完题面之后的探针期"，判据一个字不改。

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    // 2026-10-11 清理：这里原来还存了一份"当前订着的弹窗页实例"（_dlgPage），只写不读——
    // 订/退订全都靠下面两个 prop 句柄就够（见 UnbindDialogProps），那份页面快照已删。
    static GSUIBiProp<FText>? _titleProp;
    static GSUIBiProp<FText>? _infoProp;
    static GSUIBiProp<FText>.ValueChangedHandler? _hDialogText;

    /// <summary>页面构造钩子调用（<c>A11yMod\Patches\UIConfirm.cs</c> 挂 UIConfirm.OnUIPageConstructImpl）：
    /// 订这一页的题面 prop，并按当前值对账一次（值相等不发，不对账会漏"题面早就绑好了"那种）。
    /// <para>2026-10-12 起还在这里订<b>选项聚焦事件</b>（三个按钮的 <c>OnGSButtonFocused</c>）——
    /// 页面构造时 <c>BtnConfirmRef/BtnCancelRef/BtnBackRef</c> 刚 <c>FindChildUserWidget</c> 出来
    /// （<c>_decomp-b1ui\B1UI.GSUI\UIConfirm.cs:32/35/40</c>），是拿它们底层 <c>BUI_Button</c> 的唯一时机。</para></summary>
    public static void NotifyPageBuilt(GSUIPage? page)
    {
        try
        {
            if (page == null) return;
            _boundPageId = (int)page.PageID;   // 退订时只认这一页（页 27/28/86/97 各是一个 id，见 NotifyPageClosed）
            var ds = ReflectCache.FieldValue(page, "DataStore");
            var title = ds?.GetType().GetField("Title", _flags)?.GetValue(ds) as GSUIBiProp<FText>;
            var info = ds?.GetType().GetField("Info", _flags)?.GetValue(ds) as GSUIBiProp<FText>;

            UnbindDialogProps();
            _titleProp = title;
            _infoProp = info;
            _hDialogText ??= OnDialogTextChanged;
            if (title != null) title.OnValueChanged += _hDialogText;
            if (info != null) info.OnValueChanged += _hDialogText;
            A11yLog.Info($"[Confirm] 已订题面: Title={title != null} Info={info != null}");

            // 选项按钮名与"默认项"基线：DSConfirm 里 Title/Info/Confirm/Cancel/Back/DefaultBtnId
            // 都是构造时就 new 好的 readonly GSUIBiProp（DSAward.cs:54 同款写法）→ 这里读得到。
            // 顺便把三个按钮名填上，免得事件来的第一下因为名字还没读而静默（老 200ms 探针的第一拍
            // 本来就在 Tick 里读过 ReadDialog，这里只是把它提到订阅这一刻）。
            ReadDialog(page);
            SubscribeOptionButtons(page);

            MaybeWatch();   // 订阅那一刻对账一次（题面已经写好的情况）

            // 订上那一刻按老办法跑一次（"先订事件，再当场对一次账"）：
            // 这一下既能把"游戏构造时就已经把焦点放在某个按钮上"的情况立成基线
            // （写入 _selObserved，免得后面第一下切换被当成"刚开那一拍"静默掉），
            // 也不起表——它就是老探针函数本身，只是调用点从 200ms 定时器换成"订阅这一刻"。
            if (_eventDriven) ProbeOptions(page);
        }
        catch (Exception ex) { A11yLog.Warning($"[Confirm] 订题面失败: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>页面关闭（SceneMonitor.OnEvtUIActived 的 active=false 分支调用）：退订题面 + 退订选项按钮
    /// + <b>放下"我正在管这个弹窗"的账</b>（<see cref="Reset"/>）。
    /// 2026-10-12：这条通道是最准的关页时刻，复位就放在这里；原来靠每 2 秒 <see cref="Poll"/>
    /// 发现"弹窗没了"再复位，现在那一拍只在事件没接管时才叫（见 SceneMonitor.Polling.cs 的接线）。
    /// ⚠ <see cref="_eventDriven"/> <b>不复位</b>：它代表"事件这条路已经证明可用"，
    /// 复位会让 2 秒心跳把老探针又接回来（本项要的就是把它撤掉）。</summary>
    public static void NotifyPageClosed(EnPageID pageId)
    {
        if (!IsConfirmPage((int)pageId)) return;
        // 只认"我正在管的那一页"关门：四个确认页各是一个 id，别页关门不该退掉本页的订阅
        // （2026-10-12：脏页 86/97 与页 27/28 是同一个 DSConfirm 家族，交叉很常见）。
        if (_boundPageId >= 0 && _boundPageId != (int)pageId) return;
        _boundPageId = -1;
        UnbindDialogProps();
        UnbindOptionButtons();
        Reset();
    }

    static void UnbindDialogProps()
    {
        try { if (_titleProp != null && _hDialogText != null) _titleProp.OnValueChanged -= _hDialogText; } catch { }
        try { if (_infoProp != null && _hDialogText != null) _infoProp.OnValueChanged -= _hDialogText; } catch { }
        _titleProp = null;
        _infoProp = null;
    }

    /// <summary>题面/正文刚变（游戏 SetValue 里回调）→ 走原来那套"读一次、拼句、念"。
    /// 整体 try/catch：它跑在游戏的 SetValue 里，抛出去会把游戏 UI 更新带崩。</summary>
    static void OnDialogTextChanged(ChangeReason reason, FText oldValue, FText newValue)
    {
        try { MaybeWatch(); }
        catch (Exception ex) { A11yLog.Warning($"[Confirm] 题面回调异常: {ex.Message}"); }
    }

    /// <summary>热重载/卸载：停轮询并让旧程序集闭嘴。</summary>
    public static void Stop()
    {
        UnbindDialogProps();
        UnbindOptionButtons();
        _boundPageId = -1;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
        _eventDriven = false;   // 热重载复位：新实例重新按"先订事件"那条路走一遍
        _dialog = null;
        _handling = false;
        _announced = false;
        _lastText = null;
        _confirmName = null;
        _cancelName = null;
        _backName = null;
        _selIndex = -1;
        _selObserved = false;
        _defaultBtnId = -1;
        _openedTick = 0;
        _fwLast = -1;
        _bookLogged = false;
        _probeWarned = false;
        _optionSpokenName = null;
        _optionSpokenTick = 0;
        _optionSpokenByFocus = false;
        ClearTitleGate();
        _optionHeldLogged = false;
        _tries = 0;
    }

    // ── 内部 ──

    /// <summary>要不要开读：换实例就开；同一实例已经念过就不念。
    /// 同一实例内容换了也重念——防同一实例被复用于新弹窗
    /// （正常流程 IsKeepAlive=false，关一次就销毁换新实例）。</summary>
    static void MaybeWatch()
    {
        var page = FindConfirmPage();
        if (page == null) return;
        if (ReferenceEquals(page, _dialog) && _announced) return;
        if (ReferenceEquals(page, _dialog))
        {
            var now = ReadDialog(page);
            if (string.IsNullOrEmpty(now) || string.Equals(now, _lastText, StringComparison.Ordinal)) return;
        }
        StartWatch();
    }

    /// <summary>开始盯这个弹窗：清状态 + 起表（已在跑的就重置相位）。
    /// 2026-10-12：选项已改事件驱动（<see cref="_eventDriven"/>）时**不再起周期表**——
    /// 选项靠焦点事件；但题面那一次朗读仍在 <see cref="Tick"/> 里，所以放的是一支
    /// <b>只响一次</b>的表（原来这里整支不起表，题面因此一句都不念，见方法内注释）。</summary>
    static void StartWatch()
    {
        _dialog = null;
        _handling = true;
        _announced = false;
        _lastText = null;
        _confirmName = null;
        _cancelName = null;
        _backName = null;
        _selIndex = -1;
        _selObserved = false;
        _defaultBtnId = -1;
        _openedTick = 0;
        _fwLast = -1;
        _bookLogged = false;
        _probeWarned = false;
        _optionSpokenName = null;
        _optionSpokenTick = 0;
        _optionSpokenByFocus = false;
        ClearTitleGate();
        _optionHeldLogged = false;
        _tries = 0;
        // 2026-10-12 修：事件接管的是"**每 200ms 重复探**选项"，不是"这一次朗读"——
        // 整句题面只在 Tick 里念（本文件唯一的整句 Speak）。所以表照起，
        // 由 Tick 在"题面已经念出去"之后自己把表停掉（见 Tick 首句）。
        // 原来这里直接 return，结果选项事件一订上就再也不起表 → 弹窗题面一句都不念（静默弹窗）。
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
        _lastText = null;
        _confirmName = null;
        _cancelName = null;
        _backName = null;
        _selIndex = -1;
        _selObserved = false;
        _defaultBtnId = -1;
        _openedTick = 0;
        _fwLast = -1;
        _bookLogged = false;
        _probeWarned = false;
        _optionSpokenName = null;
        _optionSpokenTick = 0;
        _optionSpokenByFocus = false;
        ClearTitleGate();
        _optionHeldLogged = false;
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
        // 2026-10-12 修：事件接管后这张表只为"念题面那一句 + 读不到时重试"活着——
        // 念出去了就撤表（决策 2026-09-30：选项切换由事件/焦点链路管，不再每 200ms 探）。
        // ⚠ 原来这里是无条件 <c>StopTimer()</c>：题面还没读到（构造后文本晚绑）时第一拍就把表杀了，
        // 连重试机会都没有 → 改成"念过才停"。读不到文本时 Tick 里那条 RetryMaxTicks 兜底照旧
        // （放弃时 _handling=false + StopTimer，不会把焦点链路的"让路"永久挂住）。
        if (_eventDriven && _announced) { StopTimer(); return; }
        if (!_handling) { StopTimer(); return; }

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
                // 读不到（字段没绑上/结构变了）：留一条痕并放下 _handling——
                // 让焦点链路照常报按钮名（切换还有反馈），只是这一句题面这次听不到。
                if (_tries >= RetryMaxTicks)
                {
                    A11yLog.Warning("[Confirm] 确认弹窗在显示但读不到文本（DSConfirm 字段空）：题面这次听不到，切换仍由焦点链路报按钮名");
                    _handling = false;
                    StopTimer();
                }
                return;
            }

            if (string.Equals(text, _lastText, StringComparison.Ordinal))
            {
                _announced = true;   // 同一实例同一句：已经念过（相位被打断又重来时走到这里）
                _openedTick = Environment.TickCount;
            }
            else
            {
                _announced = true;
                _openedTick = Environment.TickCount;   // "刚开"基准：第一拍读数算不算默认焦点，看它
                _lastText = text;
                A11yLog.Info($"[Confirm] 弹窗朗读: {text}");
                try { SpeechHistory.Add(text!); } catch { }   // 复查记录（Ctrl+L）：弹窗挡住流程，没听清还能翻回来
                A11yTolk.Speak(text!, interrupt: true);
                // 题面优先（2026-12-05）：从这一刻起压住"没人按的"选项变化，读屏念完（或最多到兜底上限）
                // 立刻放行。判据与由来见 SpeechActive / 上面那段注释。
                _titleAt = Environment.TickCount;
                // 兜底上限按"最慢合理语速"算（不是平均语速）：慢语速玩家也不能在标题没念完时被放行
                _titleCapMs = TitleCapPadMs + text!.Length * TitleCapCharMs;
                _navByPlayer = false;          // 新的一段题面：让路状态重新算（"同窗换文字"也走这里）
                _optionHeldLogged = false;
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
    // 三个按钮都盯（页 28 三选一的「返回」= BtnBackRef，字段实锤存在；它 Collapsed 时永远读不到焦点，
    // 不会误判）。本通道与焦点链路是同一条"谁被选中"的信息源，所以：
    //   焦点链路念过同一次切换 → 本实例探针**就地退休**（常态下只跑开头一两秒）；
    //   焦点链路一直不响 → 探针继续每 200ms 兜着。
    // **只读**：只调 Has 系方法 / GetFocusWidgetBtn / GetGSID，不碰任何 Set/开关；读不到就返回
    // "判不出来"，一切照旧。

    /// <summary>选项回声去重（焦点链路 ⇄ 本探针）：同一个"选项换人"两条通道都会看到——
    /// 焦点链路是事件驱动（立刻出声），探针 200ms 一拍（慢半拍）。谁先看到谁出声，
    /// 另一个在窗口内看到**同名**就闭嘴。没有它用户会听到同一个选项被念两遍
    /// （12:55 日志里两条留痕只差 2~143ms，第二声是抢断重念、听感像卡了一下）。</summary>
    const int OptionEchoWindowMs = 600;
    static string? _optionSpokenName;   // 最近一次真的念出去的选项名
    static int _optionSpokenTick;       // 那次念的时刻（Environment.TickCount）
    static bool _optionSpokenByFocus;   // 那次是不是焦点链路念的（探针据此判断能不能退休）

    // ── 题面优先（2026-12-05："同一窗口换文字"当新窗口念，选项等题面念完）──
    // 用户原话（12-05）：「收到来自同一个窗口的文字变化回调时，直接当一个新窗口来念」。
    // 口径（用户拍板 A）：玩家自己按方向键 → 题面立刻让路、照给切换反馈；
    // 没人按、游戏自己把焦点挪回默认项的那一下 → 压着不出声。
    //
    // 2026-12-05 晚（用户报「升级披挂弹窗里，念完标题后很久才念选项」）——第一版把闸门设成
    // `开口时刻 + 自估念完`（300 + 170/字 + 250），**两个坑**：
    //   ① 自估天生偏长（「要穿戴新升阶的披挂吗？」12 字 = 2.59 秒，NVDA 实际约 1.8 秒），
    //      标题念完之后还压着 0.7~0.9 秒；
    //   ② 让路只认键盘方向键（`NotifyPlayerNav`），**手柄十字键/左摇杆的翻选项 mod 不知道**，
    //      于是手柄玩家在标题念着时按的每一下都被当成"游戏自己挪焦点"吞掉，要等闸门到点才出声。
    //      实机日志（12-05 11:19:16 / 11:19:53 两个披挂弹窗）：16.327 念题面 → 16.8/17.2/17.7/18.4
    //      四次焦点变化全被压住（只有"账本对照"，没有一声播报）→ 18.877 才第一声「取消」，
    //      正好 = 16.327 + 2590ms 的自估到点。
    // 现在改成三段判据（见 <see cref="SpeechActive"/>）：刚开口 400ms 一律压（防同一拍的残留探测），
    // 之后**按读屏真实状态**（Tolk 2.0 + NVDA 2026.3+ 能答 "IsSpeaking"，本机探测为"可用"），
    // 念完立刻放行；答不了的读屏就只压这 400ms。手柄十字键/左摇杆也接上了让路（见 XInputPoller）。
    //
    // 2026-12-05 夜二改（用户追问「是否念完标题只能用时长闸门来挡？那读屏语速慢的玩家呢？」）——
    // 对，时长只能当兜底：真实判据是读屏自己的 IsSpeaking（念完即放行，跟语速无关）。
    // 但兜底那道"最多压到自估"原来用的是 170ms/字的**平均**语速，**慢语速玩家会提前放行**（标题还在
    // 念就放进选项）。现在兜底改成按"最慢合理语速 600ms/字 + 3 秒"算（12 字 → 10.2 秒），
    // 慢语速也罩得住；读屏状态正常时这段根本用不上（一报"念完"就放行）。
    // 兜底再长也不会把玩家憋住：玩家一按方向键（键盘/手柄）就由 NotifyPlayerNav 立刻让路。
    //
    // 为什么**不**接"念完回调"（2026-12-05 夜第三次追问「新 Tolk 念完没回调吗？」）：
    //   · Tolk 本身**没有**——26 个导出全是 `Tolk_*` / `Java_*`（2026-11-29 用 PE 导出表逐个核过），
    //     跟"念完没"有关的只有 `Tolk_IsSpeaking` 这种**问状态**，没有注册回调的入口。
    //   · NVDA **有**（`nvdaController_setOnSsmlMarkReachedCallback`），本项目的 `A11y/NvdaDirect`
    //     「哨子」就在用它（被动播报"哨子响了=真念完"）。但它是**进程级唯一一个回调槽**，而且那套只能
    //     "同步说 → 注册哨子 → 阻塞等 → 注销"，跑在**后台线程**上；本类念题面是在**游戏线程**（Tick）里
    //     `A11yTolk.Speak`，阻塞等 2 秒就是卡游戏。再加上题面走 Tolk 才吃得到静音闸/横幅闸/复查记录/
    //     读屏选择那一整套，改走 NvdaDirect 等于给一句话分叉出第二条发声路径，还会跟被动播报抢回调槽。
    //   · 结论：这里用 `IsSpeaking` **现问一句**最省事——只在"选项真的变了"这一拍问，不需要定时器，
    //     效果上就是"念完才放行"，语速慢也准确。
    static int _titleAt;                // 题面开口时刻（TickCount；0 = 没在念）
    static int _titleCapMs;             // 兜底上限：按"最慢合理语速"算的时长，到点一律放行（防读屏状态卡在 true）
    static bool _navByPlayer;           // 玩家自己翻过选项 → 本段题面的闸门到此为止
    static bool _optionHeldLogged;      // "题面念着，选项先不出声"每段题面只留一条痕

    /// <summary>题面刚开口这 400ms 一律压着：同一拍里游戏自己挪默认焦点、或上一问的残留探针
    /// 都落在这个窗口里（实机 12-05 删存档第二问的那声「确定」与题面同毫秒）。</summary>
    const int TitleMinHoldMs = 400;

    /// <summary>兜底上限的算法参数（2026-12-05 夜）：按字的<b>最慢合理语速</b>600ms/字，再留 3 秒。
    /// 为什么不用 <see cref="A11yTolk.EstimateSpeechMs"/> 那个 170ms/字的平均值当上限：
    /// 那是"排队播报别插嘴"的偏松口径，对**慢语速**读屏反而偏紧——标题还没念完就放行了。
    /// 这里只求"正常朗读永远到不了"，读屏状态卡死时才由它收尾；玩家按键永远优先（见 NotifyPlayerNav）。</summary>
    const int TitleCapCharMs = 600;
    const int TitleCapPadMs = 3000;

    /// <summary>第一拍读数在多久之内算"刚开"：用它区分"游戏给的默认焦点"（跟数据声明的默认项
    /// 一致 → 静默，免得刚念完整句又重复报一遍默认项）和"玩家自己按键才出现的焦点"
    /// （读数晚到或者跟声明不符 → 播报，宁可多报不漏报）。</summary>
    const int FreshWindowMs = 600;

    /// <summary>题面还"占着"（此刻的选项变化不该出声）。三段：
    /// ① 开口后 <see cref="TitleMinHoldMs"/> 内一律算（不依赖读屏能不能报状态）；
    /// ② 之后按 <see cref="A11yTolk.IsSpeaking"/>：真在念就继续压，念完立刻放行
    ///    ——**念完的判据是读屏自己的状态，不是时长**，所以语速快慢都不影响；
    ///    **不是轮询**，只在"选项真的变了"这一拍问一句；
    /// ③ 最多压到 <see cref="_titleCapMs"/>（按最慢合理语速算）：读屏状态卡在 true 时也能收尾。
    /// 玩家自己翻过（<see cref="_navByPlayer"/>）就一律不算。</summary>
    static bool SpeechActive
    {
        get
        {
            if (_titleAt == 0 || _navByPlayer) return false;
            int age = unchecked(Environment.TickCount - _titleAt);
            if (age < 0) return false;                      // TickCount 绕回那一下：当没在念
            if (age >= _titleCapMs) return false;
            if (age < TitleMinHoldMs) return true;
            return A11yTolk.IsSpeaking();
        }
    }

    /// <summary>玩家真的按了菜单导航键（键盘 ↑↓←→，<see cref="A11yMod.KeyBindings"/> 那四个
    /// 回调一进来就调这里；手柄十字键/左摇杆见 <c>BM/Navigation/XInputPoller</c>）。
    /// 语义（2026-12-05 用户拍板 A）：<b>以玩家为准</b>——题面正在念也立刻让路，这一次切换照常报；
    /// 反过来"没人按、自己冒出来"的那一下由 <see cref="SpeechActive"/> 压住。只清闸，不开口。</summary>
    public static void NotifyPlayerNav()
    {
        if (!_handling) return;
        if (SpeechActive) A11yLog.Info("[Confirm] 玩家自己翻选项：题面让路（这一下照常报）");
        _navByPlayer = true;
    }

    /// <summary>本类此刻正在管一个确认弹窗（给输入侧问"要不要让题面让路"用，见
    /// <c>XInputPoller</c> 的左摇杆那一条；不涉及任何状态改写）。</summary>
    public static bool IsHandling => _handling;

    /// <summary>清掉题面优先那道闸（开新弹窗 / 关弹窗 / 热重载都走这里）。</summary>
    static void ClearTitleGate()
    {
        _titleAt = 0;
        _titleCapMs = 0;
        _navByPlayer = false;
    }

    /// <summary>抢这条选项名的播报权：抢到 → 可以出声；没抢到（窗口内同名刚念过）→ 闭嘴。
    /// 只按"同名"去重：左右来回切时名字是交替的，不会误伤真正的新切换。</summary>
    /// <param name="byFocus">true=焦点链路来抢，false=探针来抢（只影响记账，见探针退休逻辑）</param>
    public static bool TryClaimOptionSpeech(string name, bool byFocus = false)
    {
        if (string.IsNullOrEmpty(name)) return false;
        int now = Environment.TickCount;
        if (string.Equals(name, _optionSpokenName, StringComparison.Ordinal)
            && unchecked(now - _optionSpokenTick) < OptionEchoWindowMs) return false;
        _optionSpokenName = name;
        _optionSpokenTick = now;
        _optionSpokenByFocus = byFocus;
        return true;
    }

    /// <summary>探针刚看到的这次切换，是不是焦点链路刚刚念出去的那一次。
    /// 是 → 说明这条通道在这个弹窗上是活的：可以让它接管、探针就地退休（不再每 200ms 打扰游戏线程）。
    /// 判据用"同一个选项名 + 600ms 窗口"，和回声去重共用一本账。</summary>
    static bool JustSpokenByFocus(string name)
        => _optionSpokenByFocus
           && string.Equals(name, _optionSpokenName, StringComparison.Ordinal)
           && unchecked(Environment.TickCount - _optionSpokenTick) < OptionEchoWindowMs;

    /// <summary>按钮此刻是否被选中（两条状态 API 任一为真；两条实测同步，取或只是为了不挑食）。
    /// 这是**引擎账**：UMG/Slate 自己的键盘焦点状态，游戏的 SetFocusOn() 写的就是它。</summary>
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
        // 第三个按钮（页 28 三选一的「返回」）读不到就不参与判断——那个按钮不可见时本来也抢不到焦点
        var btnBack = ReflectCache.FieldValue(page, "BtnBackRef") as UUserWidget;

        bool fc = Focused(btnConfirm), fx = Focused(btnCancel);
        bool fb = btnBack != null && Focused(btnBack);
        int eng = -1;
        if (fc && !fx && !fb) eng = 0;
        else if (fx && !fc && !fb) eng = 1;
        else if (fb && !fc && !fx) eng = 2;
        // 都选中/都没选中/两个以上同时选中 → 引擎账判不出来，留给框架账兜（见下）

        // ── 账本对照（只读、只打日志）：框架账 vs 引擎账 ──
        // 框架账 = GSUIPage.GetFocusWidgetBtn()，游戏框架自己记的"本页当前焦点控件"
        // （反编译实锤：SetFocusWidget 维护它，页面隐藏时清空，PageResetFocus 也用它）。
        // 只在"弹窗刚开"和"框架账读数变化"时各打一行，不做每 200ms 刷屏。
        int fw = FrameworkSel(page, btnConfirm, btnCancel, btnBack);
        bool firstBook = !_bookLogged;
        if (firstBook || fw != _fwLast)
        {
            LogBooks(fw, eng, firstBook);
            _bookLogged = true;
            _fwLast = fw;
        }

        // 引擎账优先；引擎判不出来时（升阶弹窗那种"谁都没被选中"）用框架账填。
        // 2026-09-30 实测结论（热重载后 14:09 / 14:16 / 14:19 三个弹窗、8 次对照）：
        // 两本账**完全一致**——确定/确定、取消/取消，连"焦点丢失"那一拍都是 无/无。
        // 一致就说明"换主判据"在行为上是等价的；而框架账多一类风险：引擎真丢了焦点
        // （鼠标/输入模式切换等）但 FocusWidget 里还留着旧值时，以它为主会念出一个其实并不亮的选项。
        // 所以定案：**主判据保持引擎账（UMG 真实焦点），框架账做兜底 + 每拍交叉核对**，
        // 两者一旦不一致日志里会带 ⚠ 标记——那时再拿日志来调整。
        int sel = eng >= 0 ? eng : fw;
        AnnounceSelection(sel);
    }

    /// <summary>2026-10-12：从 <c>GSUIPage.SetFocusWidget</c> 的后置（<see cref="ConfirmFocusPatch"/>）进来的
    /// "框架刚把本页焦点控件换成这个了"。它是那本焦点账的**唯一写点**，所以这里的 <paramref name="widget"/>
    /// 就是权威答案（<c>GSUIPage.cs:1101 FocusWidget = Widget</c>）。
    ///
    /// <para>为什么还要在方法体内自查两道闸：<c>SetFocusWidget</c> 前置有
    /// ①输入模式 <c>GameOnly</c> 直接 return（<c>:1085</c>）、②<c>Widget == FocusWidget</c> 不进分支（<c>:1095</c>）——
    /// 后置是"方法跑完了"才进，可这两条闸都不能替我们回答"这一页是哪个页面/这个控件是谁"，
    /// 所以照样用<b>页面实例比对</b>而不是 GSID 去锚（换图/换实例后 GSID 可能重号）。</para>
    ///
    /// <para>本项确实<b>撤不掉</b>的那一条（见类头注）：弹窗开出来游戏一次都没给过焦点时，
    /// 这里一次都不会被叫到——那个基线只能继续由 <c>DefaultBtnId</c> 静态推。</para></summary>
    public static void OnFocusWidgetChanged(GSUIPage? page, object? widget)
    {
        try
        {
            if (page == null || widget == null) return;
            if (!IsConfirmPage(page.PageID)) return;
            var dlg = _dialog ?? FindConfirmPage();
            if (dlg == null || !ReferenceEquals(page, dlg)) return;   // 不是我们正在管的这一页实例
            _dialog = dlg;

            int idx = SelOfWidget(widget);
            if (idx < 0) return;   // 焦点落在别的控件上（对我们判断选项没意义）

            // 框架账（权威）+「框架账变化才打一行」的账本对照：这里不再去读引擎账——
            // 事件驱动的意义就是"问一次游戏，不是每 200ms 问一遍 Has 系方法"。
            bool firstBook = !_bookLogged;
            if (firstBook || idx != _fwLast)
            {
                LogBooks(idx, idx, firstBook);
                _bookLogged = true;
                _fwLast = idx;
            }

            _selObserved = true;    // 框架账给了权威答案 → 不再走"第一拍算不算刚开"那套猜测
            AnnounceSelection(idx);
        }
        catch (Exception ex) { A11yLog.Warning($"[Confirm] 焦点事件处理异常: {ex.Message}"); }
    }

    /// <summary>焦点控件是不是本页三个选项按钮之一（按<b>控件引用</b>比对，不靠 GSID）：
    /// 返回 0=确定 1=取消 2=返回 -1=不是。
    /// 框架给回来的可能是包一层包装的实例（<c>GetFocusWidgetBtn()</c> 那本是 <c>BUI_Button</c>，
    /// 页面字段里是 <c>UUserWidget</c>），所以包装不同名时退一步用 GSID 比
    /// （只在这个弹窗自己的按钮之间比，不会跨页误判）。</summary>
    static int SelOfWidget(object widget)
    {
        try
        {
            if (widget is not UUserWidget w) return -1;
            var page = _dialog;
            if (page == null) return -1;
            var c = ReflectCache.FieldValue(page, "BtnConfirmRef") as UUserWidget;
            var x = ReflectCache.FieldValue(page, "BtnCancelRef") as UUserWidget;
            var b = ReflectCache.FieldValue(page, "BtnBackRef") as UUserWidget;

            if (ReferenceEquals(w, c)) return 0;
            if (ReferenceEquals(w, x)) return 1;
            if (b != null && ReferenceEquals(w, b)) return 2;

            int g = Gsid(w);
            if (g < 0) return -1;
            if (c != null && g == Gsid(c)) return 0;
            if (x != null && g == Gsid(x)) return 1;
            if (b != null && g == Gsid(b)) return 2;
        }
        catch { }
        return -1;
    }

    /// <summary>"当前选中是谁"变了的收尾：<b>判据一个字没改</b>（原来是 <see cref="ProbeOptions"/> 里的那一段），
    /// 只是把两条通道（200ms 探针 / 焦点事件）收进同一个函数——
    /// 谁先看到谁出声，600ms 同名回声去重照旧（<see cref="TryClaimOptionSpeech"/>）。</summary>
    static void AnnounceSelection(int sel)
    {
        if (sel < 0) return;

        // 题面念着、而且没人按键（玩家按键会先走 NotifyPlayerNav 把这个闸清掉）：
        // 这一下多半是游戏自己把焦点从上一问的残留挪回默认项 —— 只立基线，不出声。
        // 第二问"同一实例换文字"时，这一条让它和新弹窗一样：先把整句念完，选项等念完再报。
        if (SpeechActive)
        {
            _selObserved = true;
            _selIndex = sel;
            if (!_optionHeldLogged)
            {
                _optionHeldLogged = true;
                var held = sel == 0 ? _confirmName : (sel == 1 ? _cancelName : _backName);
                A11yLog.Info($"[Confirm] 题面还在念，选项先不出声（基线={held ?? "?"}）");
            }
            return;
        }

        // 基线由 ReadDialog 按 DefaultBtnId 算好（照抄游戏规则：0 → 确定，其余 → 取消），
        // 所以这里不再"开头三拍看引擎读到谁"去猜。四种收尾：
        bool fresh = unchecked(Environment.TickCount - _openedTick) < FreshWindowMs;
        if (!_selObserved)
        {
            _selObserved = true;
            // ① 刚开这一拍读到、且与数据声明的默认项一致 → 游戏确实把默认焦点给了它：
            //    静默确认（刚念完整句，不再重复报一遍默认项）
            if (sel == _selIndex && fresh) return;
            // ② 数据没给出默认项（DefaultBtnId 读不到/没声明），又是刚开那一拍 → 静默立基线
            if (_selIndex < 0 && fresh) { _selIndex = sel; return; }
            // ③ 其余一律播报：读数晚到（升阶弹窗那种"谁都没给焦点，玩家按键后焦点才第一次出现"，
            //    这时哪怕落在声明过的默认项上也要出声——不然玩家按了键却听不到任何反馈）
            //    或跟声明不符（游戏自己改了默认）→ 宁可多报，不漏报
        }
        else if (sel == _selIndex)
        {
            return;   // ④ 没换人
        }

        _selIndex = sel;

        var name = sel == 0 ? _confirmName : (sel == 1 ? _cancelName : _backName);
        if (string.IsNullOrEmpty(name)) return;

        // 焦点链路刚念的正是这一次切换 → 这条通道在这个弹窗上是活的：交给它，探针就地退休。
        // （退休只影响"还要不要每 200ms 盯"，整句朗读与让路状态一律不动。）
        if (JustSpokenByFocus(name!))
        {
            A11yLog.Info($"[Confirm] 选项探针退休：焦点通道已接管本次切换（{name}），不再轮询");
            StopTimer();
            return;
        }

        if (!TryClaimOptionSpeech(name!))
        {
            // 窗口内同名刚念过（多是本类上一拍重复读到，或焦点链路没走 OnFocusButton 那条路）
            A11yLog.Info($"[Confirm] 选项切换: {name}（窗口内刚念过，本类让路）");
            return;
        }
        A11yLog.Info($"[Confirm] 选项切换: {name}");
        A11yTolk.Speak(name!, interrupt: true);
    }

    // ── 选项聚焦事件订阅（2026-10-12，替掉那支 200ms 探针）────────────────────────
    // 依据（全部去反编译源码核过）：
    //   · BUI_Button.OnGSButtonFocused 声明 b1.UI.Comm\BUI_Button.cs:1426（DelButtonFocused(int GSID)，
    //     委托本体 b1.UI.Comm\DelButtonFocused.cs:3）；唯一 invoke 在 :1758——
    //     GSIsShowFocused.OnValueChanged 里，由 CheckHoverFocusStat(:2376) → :2415
    //     GSIsShowFocused.SetValue(...) 触发。也就是说它天然只在"焦点框真显示出来"时才响。
    //   · 页面自己去调 SetFocusOn 的地方：_decomp-b1ui\B1UI.GSUI\UIConfirm.cs:89-102
    //     OnChangeDefaultBtnId（值变了才发，见 ReadDialog 里那条"值没变不回调"）。
    // ⚠ 拿按钮实例只能在页面构造那一刻：UIConfirm.cs:32/35/40 FindChildUserWidget 出来的
    //   UUserWidget 就是 BtnConfirmRef 等；底层 BUI_Button 走 GetBUIButton()（拿不到就直接当
    //   BUI_Button 试一次——两种都失败说明这一版游戏换了包装，退回 ② 那条框架事件即可）。
    // 读 GSID 读不到（-1）的按钮不订阅：那种情况下按 0/1/2 的固定号去认反而会认错。

    /// <summary>订三个选项按钮的聚焦事件（页面构造时调）。全成功才算事件接管
    /// （<see cref="_eventDriven"/>），否则继续走老 200ms 探针——"能撤的撤、撤不掉的留兜底"。</summary>
    static void SubscribeOptionButtons(GSUIPage page)
    {
        UnbindOptionButtons();
        try
        {
            _hBtnFocus ??= OnOptionButtonFocused;
            int got = 0, tried = 0;
            _gsid1 = BindButton(AsButton(ReflectCache.FieldValue(page, "BtnConfirmRef")), 0, ref _btnW1, ref got, ref tried);
            _gsid2 = BindButton(AsButton(ReflectCache.FieldValue(page, "BtnCancelRef")), 1, ref _btnW2, ref got, ref tried);
            _gsid3 = BindButton(AsButton(ReflectCache.FieldValue(page, "BtnBackRef")), 2, ref _btnW3, ref got, ref tried);

            if (tried > 0 && got == tried)
            {
                _eventDriven = true;
                A11yLog.Info($"[Confirm] ✅ 已订选项聚焦事件（OnGSButtonFocused ×{got}，GSID="
                             + $"{_gsid1}/{_gsid2}/{_gsid3}）→ 200ms 选项探针停用，改由焦点事件驱动");
            }
            else if (got > 0)
            {
                // 只订上一部分：不置 _eventDriven（老探针继续兜着），但已订上的照样出声
                // （回声去重会挡住重复播报，见 AnnounceSelection）。
                A11yLog.Warning($"[Confirm] 选项聚焦事件只订上 {got}/{tried} 个（GSID 读不到的那几个不订），"
                                + "200ms 探针继续兜底");
            }
            else
            {
                A11yLog.Warning("[Confirm] 选项聚焦事件一个都没订上（取不到 BtnConfirmRef/BtnCancelRef 或它们不是 BUI_Button）"
                                + "→ 选项切换仍走 200ms 探针");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Confirm] 订选项聚焦事件失败（选项切换仍走 200ms 探针）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>订一个按钮的聚焦事件。返回它的 GSID（-1 = 没订）。
    /// <paramref name="got"/><paramref name="tried"/> 用 ref 累加：只有"该有的按钮全订上"才关掉老探针。</summary>
    static int BindButton(BUI_Button? btn, int idx, ref BUI_Button? slot, ref int got, ref int tried)
    {
        if (btn == null) return -1;
        tried++;
        int gsid = Gsid(btn);
        if (gsid < 0) return -1;   // 读不到 GSID：不订（宁可让老探针兜，也别按序号猜）
        try
        {
            btn.OnGSButtonFocused += _hBtnFocus;
            slot = btn;
            got++;
            A11yLog.Info($"[Confirm] ✅ 已订按钮聚焦事件: {NameOf(idx)} GSID={gsid}");
            return gsid;
        }
        catch { return -1; }
    }

    /// <summary>退订三个选项按钮（关页 / 卸载 / 重订前；幂等）。</summary>
    static void UnbindOptionButtons()
    {
        try { if (_btnW1 != null && _hBtnFocus != null) _btnW1.OnGSButtonFocused -= _hBtnFocus; } catch { }
        try { if (_btnW2 != null && _hBtnFocus != null) _btnW2.OnGSButtonFocused -= _hBtnFocus; } catch { }
        try { if (_btnW3 != null && _hBtnFocus != null) _btnW3.OnGSButtonFocused -= _hBtnFocus; } catch { }
        _btnW1 = _btnW2 = _btnW3 = null;
        _gsid1 = _gsid2 = _gsid3 = -1;
    }

    /// <summary>页面字段是 <c>UUserWidget</c>，聚焦事件在它的底层 <c>BUI_Button</c> 上
    /// （<c>UIConfirm.cs:33 BtnConfirm = new VIButtonBaseV2(BtnConfirmRef, …)</c> 那一层）。
    /// 先试 <c>GetBUIButton()</c>，拿不到就直接当 <c>BUI_Button</c> 用一次（两种都失败返回 null）。</summary>
    static BUI_Button? AsButton(object? v)
    {
        if (v is not UUserWidget w) return null;
        if (v is BUI_Button b0) return b0;
        try
        {
            var mi = ReflectCache.Method(v.GetType(), "GetBUIButton") ?? ReflectCache.Method(v.GetType(), "GetBUIButton", flatten: true);
            if (mi != null && mi.GetParameters().Length == 0) return mi.Invoke(v, null) as BUI_Button;
        }
        catch { }
        return null;
    }

    /// <summary>某个选项按钮刚被聚焦（<c>OnGSButtonFocused(int GSID)</c>，游戏线程）。
    /// 三个按钮共用这一个处理函数——按 GSID 认，所以不用把"哪个按钮对应哪一声"记在订阅里
    /// （页面实例复用、按钮重建都不会认错）。</summary>
    static void OnOptionButtonFocused(int gsid)
    {
        try
        {
            if (!_handling) return;   // 本类没在管这个弹窗（读不到数据/不是那四页）→ 什么都不做
            var page = _dialog ?? FindConfirmPage();
            if (page == null) return;
            _dialog = page;
            int idx = gsid >= 0 && gsid == _gsid1 ? 0
                    : gsid >= 0 && gsid == _gsid2 ? 1
                    : gsid >= 0 && gsid == _gsid3 ? 2 : -1;
            if (idx < 0) return;
            _selObserved = true;   // 事件就是"焦点真的过去了"的实锤 → 不走"第一拍算不算刚开"那套猜测
            AnnounceSelection(idx);
        }
        catch (Exception ex) { A11yLog.Warning($"[Confirm] 按钮聚焦事件处理异常: {ex.Message}"); }
    }

    /// <summary>选项序号 → 中文（只用于日志）。</summary>
    static string NameOf(int sel)
        => sel == 0 ? "确定" : (sel == 1 ? "取消" : (sel == 2 ? "返回" : "无"));

    /// <summary>账本对照日志：框架账（GSUIPage.GetFocusWidgetBtn）vs 引擎账（Has 系）。
    /// 实测两本账一致 → 以后可以把探针主判据换成框架账（更"官方"）；
    /// 不一致 / 框架账恒"无" → 保持引擎账，并按日志把原因记下来。</summary>
    static void LogBooks(int fw, int eng, bool open)
    {
        var sb = new System.Text.StringBuilder("[Confirm] 账本对照");
        if (open) sb.Append("（弹窗刚开）");
        sb.Append($": 框架={NameOf(fw)} 引擎={NameOf(eng)}");
        if (open) sb.Append($" 数据默认={NameOf(_selIndex)}（DefaultBtnId={_defaultBtnId}）");
        if (fw >= 0 && eng >= 0 && fw != eng) sb.Append(" ⚠两本账不一致");
        A11yLog.Info(sb.ToString());
    }

    /// <summary>框架账：调 <c>GSUIPage.GetFocusWidgetBtn()</c> 拿游戏框架自己记的"本页当前焦点控件"，
    /// 再用 GSID 与三个按钮引用比对（不靠引用相等——框架返回的是 BUI_Button，与 FindChildUserWidget
    /// 拿到的包装对象未必是同一个 C# 代理）。读不到就返回 -1，绝不猜、绝不改状态。</summary>
    static int FrameworkSel(GSUIPage page, UUserWidget confirm, UUserWidget cancel, UUserWidget? back)
    {
        try
        {
            var mi = ReflectCache.Method(page.GetType(), "GetFocusWidgetBtn")
                     ?? ReflectCache.Method(page.GetType(), "GetFocusWidgetBtn", flatten: true);
            var fw = mi?.Invoke(page, null) as UUserWidget;
            if (fw == null) return -1;
            int g = Gsid(fw);
            if (g < 0) return -1;
            if (g == Gsid(confirm)) return 0;
            if (g == Gsid(cancel)) return 1;
            if (back != null && g == Gsid(back)) return 2;
            return -1;   // 焦点在别的控件上 → 对我们判断选项没意义
        }
        catch { return -1; }
    }

    /// <summary>控件的 GSID（游戏方法，反射拿；拿不到返回 -1）。与聚焦链路日志里的 #NNNN 同源。</summary>
    static int Gsid(UUserWidget w)
    {
        try
        {
            var v = ReflectCache.Method(w.GetType(), "GetGSID")?.Invoke(w, null);
            return v is int i ? i : -1;
        }
        catch { return -1; }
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
    /// 与 <see cref="PopupSpeaker"/> / <see cref="GuidePopboxSpeaker"/> 同款 GetAllShowingPage 遍历）。
    /// 四个确认页都认（见页面 ID 区）。</summary>
    static GSUIPage? FindConfirmPage()
    {
        try
        {
            var pages = GSG.UIMgr?.GetAllShowingPage();
            if (pages == null) return null;
            foreach (var p in pages)
            {
                if (p == null) continue;
                if (IsConfirmPage(p.PageID)) return p;
            }
        }
        catch { }
        return null;
    }

    /// <summary>组句：**只念题面**（Title + Info + ItemName，逗号连）。
    /// 选项列表不再拼进整句（2026-09-30 用户拍板"播报问题就好"，念列表跟切换播报重复）；
    /// 按钮名只用于切换时逐个报（见 <see cref="_confirmName"/> 等）。题面全空时退回只念选项。
    /// 数据源 DSConfirm（反编译）：Title/Info 是 <c>GSUIBiProp&lt;FText&gt;</c>，
    /// Confirm/Cancel/Back 是 <c>GSUIBiProp&lt;DSButtonBase&gt;</c>（按钮名在 DSButtonBase.Name），
    /// ShowCancel/ShowBack 决定后两个按钮在不在，DefaultBtnId 是游戏声明的默认按钮。</summary>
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
        bool showCancel = PropBoolOrNull(ds, "ShowCancel") != false;   // 读不到当"有"（老行为）
        bool showBack = PropBoolOrNull(ds, "ShowBack") == true;
        if (showCancel)
        {
            var cancel = ButtonText(ds, "Cancel");
            if (!string.IsNullOrEmpty(cancel)) opts.Add(cancel!);
        }
        if (showBack)
        {
            var back = ButtonText(ds, "Back");
            if (!string.IsNullOrEmpty(back)) opts.Add(back!);
        }

        // 探针要用的按钮名（选项切换时单独念）：确定 / 取消 / 返回。
        // 隐藏的按钮不记名字：Collapsed 按钮理论上抢不到焦点，但游戏对 Collapsed 按钮调
        // SetFocusOn 是可能的（UIConfirm 就是"不是确定就调取消"），那时探针会念出一个
        // 玩家根本看不见的选项——宁可不念。
        _confirmName = CleanOne(confirm);
        _cancelName = showCancel ? CleanOne(ButtonText(ds, "Cancel")) : null;
        _backName = showBack ? CleanOne(ButtonText(ds, "Back")) : null;

        // ── 默认项：读游戏自己声明的 DefaultBtnId，不再"开头三拍看引擎读到谁"去猜 ──────────
        // 反编译实锤（UIConfirm.OnChangeDefaultBtnId + GSUIBiProp.SetValue）：
        //   ① 这页给默认焦点只有一条路——DefaultBtnId 在运行期**发生一次变化**时，
        //      值 == 确定的 Id(0) → 焦点给确定，否则给取消（所以我们照抄这条规则算基线）；
        //   ② 值没变**根本不回调**（GSEquals 相等就 return）→ 同一个页面实例再开一次同样的弹窗
        //      （值一直是 0）时一次都不给焦点 → 弹窗开出来没有任何按钮被选中 → 只听焦点事件的
        //      老方案必然哑。这就是"升阶弹窗时好时坏、退出弹窗一直能读"的机制层原因。
        // 只读数据，不改游戏任何状态（铁律）。
        _defaultBtnId = PropIntOrNull(ds, "DefaultBtnId") ?? -1;
        _selIndex = !showCancel ? 0
                  : (_defaultBtnId < 0 ? -1 : (_defaultBtnId == 0 ? 0 : 1));

        // 复用弹窗朗读器那套装饰器处理（<KB>/<GP> 翻中文按键名、剥富文本标签）
        var bodyText = Join(body, "，");
        var optText = Join(opts, "、");
        // 2026-09-30 用户拍板：第一次**只念"问什么"，选项列表不念**——选项等玩家按键时逐个报
        // （用户原话："播报问题就好，我切换选项的时候能播报就可以了"；念列表跟切换播报重复）。
        // 题面本身什么都没有时（极少见）才退回只念选项：宁可念得干巴，也不能整句为空、
        // 让这页又变成没声（读不到文本会被当作"这页读不了"处理）。
        if (bodyText == null) return optText == null ? null : $"选项：{optText}";
        return bodyText;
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

    /// <summary>GSUIBiProp&lt;int&gt; → 值；读不到返回 null（DefaultBtnId 用，见 ReadDialog）。</summary>
    static int? PropIntOrNull(object ds, string name)
    {
        var v = ReflectCache.BiPropValue(ReflectCache.FieldValue(ds, name));
        return v is int i ? i : (int?)null;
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
