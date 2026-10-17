using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WkAccess.A11y;

/// <summary>
/// 直连 NVDA 的那一条腿（2026-10-07，用户拍板的"路线 B"）：只做"SSML + 句尾哨子"这一件事。
///
/// ── 为什么非要自己伸手 ────────────────────────────────────────────────
/// Tolk 的 NVDA 驱动只找 4 个老函数（nvdaController_speakText / _brailleMessage /
/// _cancelSpeech / _testIfRunning——本机 Tolk.dll 的字节串里就这几个名字，已核）。所以 Tolk
/// 给不了两样东西：① 说 SSML 的能力；② "这句念到哪儿了"的实时回调。我们要的只是 ②：
/// 在句尾挂一个 <c>&lt;mark /&gt;</c>，NVDA 念到那一处会回调我们注册的函数——**那一刻就是真的念完了**，
/// 不用再按字数猜（自估口径见 <see cref="A11yTolk.EstimateSpeechMs"/> 的注释）。
///
/// ── 官方依据（2026-10-07 取自 2026.3beta4 的 controllerClient 包：x64\nvdaController.h + readme.md）──
/// · <c>nvdaController_speakSsml(const wchar_t* ssml, SYMBOL_LEVEL, SPEECH_PRIORITY, boolean asynchronous)</c>
/// · <c>onSsmlMarkReachedFuncType = error_status_t (__stdcall*)(const wchar_t* mark)</c>
/// · readme 明写新函数「only support NVDA 2024.1 and above」，更老的 NVDA 上调用回 1717
///   （RPC_S_UNKNOWN_IF）——所以**版本不用猜**，调一次看返回码就行（见 <see cref="Probe"/>）。
/// · 2026.2/2026.3 的官方变更日志明写哨子「is called in synchronous mode」＝必须
///   <c>asynchronous = false</c> 才会回调；官方 C#/Python 示例也都是"注册回调 → 同步说 → 注销回调"，
///   本类照抄这个顺序（示例在 extras\controllerClient\examples\）。
/// · 同一份日志还记着同步模式的坑（#20220）：被 speechCanceled 掐掉时**可能永久阻塞**，
///   该修复已进 2026.2。所以本类只给 <see cref="PassiveSpeech"/> 的专职后台线程调用（绝不占游戏线程），
///   那边还有"卡住就退回 Tolk"的看门狗——不把游戏和播报押在"这个调用一定会返回"上。
/// · 返回码要分开看（2026-10-07 实机教训）：**1223 = ERROR_CANCELLED 是"这一句没开口就被掐了"**，
///   属于句子级事件、重发即可，跟"接口不可用"（1717 = RPC_S_UNKNOWN_IF 之类）完全是两码事；
///   把它当接口坏掉的后果就是第一次实机上线时一句就整条停用（详见 <see cref="ErrorCancelled"/>）。
///
/// ── 桥 DLL 是哪一份 ──────────────────────────────────────────────────
/// 就用随包那一份（runtime\nvdaControllerClient64.dll，2026-10-07 从 v1.0 换成官方 3.0 版）。
/// 名字与 Tolk 找的**同一个文件**，所以两边绑到的是同一个已加载模块、同一条 NVDA 连接，
/// 不会出现"两份桥各自记账"。3.0 版里 4 个老函数一个不少（已用 PE 导出表核过），Tolk 不受影响。
/// </summary>
public static class NvdaDirect
{
    const string Prefix = "[被动播报]";

    /// <summary>桥 DLL 文件名（必须与 Tolk 加载的那一份同名同文件，见类注释）。</summary>
    const string DllName = "nvdaControllerClient64.dll";

    /// <summary>句尾哨子的名字。我们只认自己挂的那一个（防别的来源混进来）。</summary>
    public const string EndMarkName = "wka-end";

    /// <summary>同步说完之后还等哨子多久（毫秒）。正常情况下哨子在阻塞期间就回调完了，
    /// 这里是"回调比返回晚一点"的余量，不是"等它念完"的时间。</summary>
    const int MarkGraceMs = 400;

    /// <summary>
    /// ERROR_CANCELLED（1223）：**这一句在开口前被 <c>cancelSpeech</c> 掐掉了**，
    /// 一个字都没念出来，15~16 毫秒就返回。
    ///
    /// 2026-10-07 实测（真 NVDA 2026.3beta4 + 本目录这份 3.0 桥 DLL，见 docs/被动播报哨子-20261007.md §7.2）：
    /// · 紧接一次 <c>nvdaController_cancelSpeech()</c> 之后开口 → 必中 1223，且没声音；
    /// · 中间隔 50 毫秒以上 → 正常（说明是"取消刚落地"的极短窗口，不是接口坏）；
    /// · 紧接着再发一次 → 正常（所以重发就能救）；
    /// · **光凭返回码会误判**：实机上哨子响了、返回码却是 1223 的组合也出现过，所以
    ///   "哨子响 = 念完"永远优先于返回码（见 <see cref="TrySpeakOnce"/>）。
    ///
    /// 游戏里第一次实机就栽在这儿：第二句被动播报（"等级提升，灵光点 +1"）被这个窗口命中，
    /// 当时把它当成"通道坏了"整条停用，后面一小时全退回 Tolk —— 而这一句也被静默丢掉。
    /// </summary>
    const int ErrorCancelled = 1223;

    /// <summary>碰到 1223 时，隔多久重发（毫秒）。取 150 是因为实测"隔 50 毫秒就没事"，
    /// 留三倍余量；这点延迟对流水线式的被动播报无所谓。</summary>
    const int RetryDelayMs = 150;

    /// <summary>一句话最多开口几次（首发 + 2 次重发）。只有 1223 会触发重发。</summary>
    const int MaxAttempts = 3;

    // 官方枚举值（nvdaController.h）：SYMBOL_LEVEL_UNCHANGED = -1，SPEECH_PRIORITY_NOW = 2。
    const int SYMBOL_LEVEL_UNCHANGED = -1;
    const int SPEECH_PRIORITY_NOW = 2;

    // ── P/Invoke ────────────────────────────────────────────────────────
    // MIDL 侧：error_status_t = unsigned long（32 位，这里用 int 接，返回码都是小数值）；
    // boolean = unsigned char（1 字节，所以用 I1，**不能用** 默认的 4 字节 BOOL）。
    // 导出名没有 A/W 后缀（PE 导出表已核），故 ExactSpelling = true，不做名字探测。

    [DllImport(DllName, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    static extern int nvdaController_testIfRunning();

    [DllImport(DllName, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    static extern int nvdaController_getProcessId(out uint pid);

    [DllImport(DllName, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    static extern int nvdaController_isSpeaking([MarshalAs(UnmanagedType.I1)] out bool speaking);

    [DllImport(DllName, ExactSpelling = true, CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
    static extern int nvdaController_speakSsml(
        [MarshalAs(UnmanagedType.LPWStr)] string ssml,
        int symbolLevel,
        int priority,
        [MarshalAs(UnmanagedType.I1)] bool asynchronous);

    /// <summary>哨子回调的函数指针类型（官方：error_status_t __stdcall (*)(const wchar_t*)）。</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    public delegate int OnSsmlMarkReached(string mark);

    [DllImport(DllName, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    static extern int nvdaController_setOnSsmlMarkReachedCallback(OnSsmlMarkReached? callback);

    /// <summary>掐掉当前朗读（同一个桥 DLL 的导出，Tolk 的 NVDA 驱动内部用的也是它，见类注释）。
    /// 击败横幅抢断用（<see cref="BannerHold"/>）：横幅要"立刻出声"，不能排在正在念的那句后面。</summary>
    [DllImport(DllName, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    static extern int nvdaController_cancelSpeech();

    // ── 能力探测（只在被动播报的后台线程上跑一次）──────────────────────────
    static readonly object _probeLock = new object();
    static bool _probed;

    /// <summary>直连现在可用吗（探测通过且没被降级）。<see cref="PassiveSpeech"/> 每次开口前读它。</summary>
    static volatile bool _directOn;
    /// <summary>探测结论（一行，给日志用）。</summary>
    static string _probeNote = "还没探测";

    /// <summary>直连当前可用吗。</summary>
    public static bool DirectOn => _directOn;
    // 2026-10-11 清理：这里原来还有一个 ProbeNote 属性（`=> _probeNote`），全仓没人读
    // （探测结论只在下面那行日志里用，读的是 _probeNote 字段本身），已删。
    /// <summary>isSpeaking 可用吗（3.0 / NVDA 2026.3 起；不可用不影响哨子）。</summary>
    static bool _isSpeakingOk;

    /// <summary>
    /// 探一次（幂等）：DLL 能载吗 → NVDA 在跑吗 → 客户端支持 speakSsml 吗。
    /// 三条都不猜版本：testIfRunning 回 0 才算在跑，getProcessId 回 0 才算有 2.0 能力
    /// （readme 明写老 NVDA 回 1717），isSpeaking 只当额外信息。
    /// </summary>
    public static void Probe()
    {
        lock (_probeLock)
        {
            if (_probed) return;
            _probed = true;
            try
            {
                int running = nvdaController_testIfRunning();
                if (running != 0)
                {
                    _probeNote = $"NVDA 没在跑（testIfRunning={running}）";
                    return;
                }
                int rc = nvdaController_getProcessId(out uint pid);
                if (rc != 0)
                {
                    _probeNote = $"NVDA 在跑，但桥不支持 speakSsml（getProcessId={rc}"
                                 + (rc == 1717 ? " = RPC_S_UNKNOWN_IF，即 NVDA 低于 2024.1" : "") + "）";
                    return;
                }
                int spRc = nvdaController_isSpeaking(out _);
                _isSpeakingOk = spRc == 0;
                _directOn = true;
                _probeNote = $"NVDA 在跑（PID {pid}）；speakSsml+哨子=可用；"
                             + $"isSpeaking={(_isSpeakingOk ? "可用" : $"不可用（{spRc}，需 NVDA 2026.3）")}";
            }
            catch (Exception e)
            {
                // 桥 DLL 缺失/架构不符/入口点找不到，都落这里（玩家侧就是"退回 Tolk"，不影响发声）
                _probeNote = $"载入 {DllName} 失败：{e.GetType().Name}: {e.Message}";
            }
        }
        A11yLog.Info($"{Prefix} 直连通道探测：{_probeNote}"
                     + (_directOn ? " → 被动播报启用哨子" : " → 被动播报照旧走 Tolk"));
    }

    /// <summary>把直连关掉（降级）。由 <see cref="PassiveSpeech"/> 判断通道不灵时调用。</summary>
    public static void Disable(string reason)
    {
        if (!_directOn) return;
        _directOn = false;
        _probeNote = $"已停用（{reason}）";
    }

    /// <summary>立刻掐掉 NVDA 正在念的那句（击败横幅抢断用，2026-10-17）。
    /// 没直连时返回 false，调用方走 Tolk 老路（老路的 interrupt 自己会清队）。</summary>
    public static bool CancelSpeech()
    {
        if (!_directOn) return false;
        try { return nvdaController_cancelSpeech() == 0; }
        catch { return false; }
    }

    /// <summary>有一条"最高优先"的话正在抢（击败横幅，见 <see cref="BannerHold"/>）。
    /// 别人正卡在"被掐了就重发"的循环里时它置真 → **立刻放弃重发**：
    /// 否则横幅开口后 150 毫秒，那一句的重发就会把横幅掐掉（2026-10-17 实机前推演出的唯一一个洞）。</summary>
    public static volatile bool YieldToPriority;

    /// <summary>把原生回调槽清空（热重载/卸载时调，别让旧程序集的回调还挂在桥里）。</summary>
    public static void ClearCallback()
    {
        try { nvdaController_setOnSsmlMarkReachedCallback(null); } catch { }
    }

    // ── 哨子 ───────────────────────────────────────────────────────────
    // ★ 这个委托必须是**常驻静态字段**：注册给原生侧之后如果被 GC 收走，NVDA 回调时就会跳进
    //   已释放的委托上——那是一次必崩。所以不 new、不做局部变量、不给它加任何捕获。
    static readonly OnSsmlMarkReached _markCallback = MarkReached;
    static readonly ManualResetEventSlim _markEvent = new(false);
    // 2026-10-11 清理：这里原来还有一个 _lastMark（把哨子带上来的 mark 记下来），
    // 只在回调里赋值、全仓没人读——"这句念完了没"全靠 _markEvent 的信号量，mark 文本本身没人用，已删。

    /// <summary>哨子回调（NVDA 的线程上调用）：**只做一件最轻的事**（置位信号量），其它一律不碰，
    /// 免得在原生回调里抛出异常或堵住 NVDA 的说话线程。返回值必须是 0。
    /// <paramref name="mark"/> 是 SSML 里的哨子名，本类用不到（念没念完只看信号量）。</summary>
    static int MarkReached(string mark)
    {
        try
        {
            _markEvent.Set();
        }
        catch { }
        return 0;
    }

    /// <summary>一次"说了但没等到哨子"的补充判断：NVDA 是不是还在说话。
    /// 只有在 isSpeaking 可用的 NVDA（2026.3 起）上才问得到；问不到时返回 null（= 不知道）。</summary>
    public static bool? StillSpeaking()
    {
        if (!_isSpeakingOk) return null;
        try { return nvdaController_isSpeaking(out bool s) == 0 ? s : (bool?)null; }
        catch { return null; }
    }

    public enum SpeakResult
    {
        /// <summary>哨子响了 —— 这句话念到了结尾（真念完）。</summary>
        Marked,
        /// <summary>同步调用正常返回，但哨子没响 —— 多半是中途被掐断（也可能是通道不灵，由调用方归因）。</summary>
        NoMark,
        /// <summary>
        /// 这一句**在开口前就被掐掉了**（返回码 1223 = ERROR_CANCELLED，实测 15~16 毫秒就返回，
        /// 一个字都没念出来）。这是"这一句黄了"，**不是通道坏了**；隔一下重发就好，
        /// 所以本类内部先自己重发，重发完还是 1223 才把这个结果交给调用方（见 <see cref="ErrorCancelled"/>）。
        /// </summary>
        Cancelled,
        /// <summary>接口本身失败（返回码在 <c>errorCode</c> 里）——这种才是"通道坏了"。</summary>
        Failed,
    }

    /// <summary>
    /// 同步说一句 SSML（句尾挂哨子），阻塞到这句说完（或被掐断、或哨子通道出问题）才返回。
    ///
    /// ⚠ 会阻塞：**只能在 <see cref="PassiveSpeech"/> 的专职后台线程上调用**，绝不能在游戏线程上调。
    /// 这一条是官方 API 的设计（哨子只在 synchronous mode 回调），官方变更日志也记过它"可能永久阻塞"
    /// 的历史坑（#20220，2026.2 已修）——那边的看门狗管这件事。
    ///
    /// 内部对 1223（见 <see cref="ErrorCancelled"/>）自己重发，最多 <see cref="MaxAttempts"/> 次；
    /// 返回 <see cref="SpeakResult.Cancelled"/> 表示"重发过还是被掐"，调用方该把这一句交给 Tolk
    /// （这一句一个字都没念出来，不补就是静默丢失）——但**通道没坏，不许停用**。
    /// </summary>
    /// <param name="text">纯文本（本方法负责转义 + 包 &lt;speak&gt; 根 + 挂句尾哨子）。</param>
    /// <param name="elapsedMs">这句在位时长（毫秒，给日志/调参用）。</param>
    /// <param name="errorCode">最后一次开口的原生返回码（0 = 没失败）。</param>
    /// <param name="attempts">实际开口了几次（1 = 没重发）。</param>
    public static SpeakResult SpeakWithEndMark(string text, out int elapsedMs, out int errorCode, out int attempts)
    {
        int t0 = Environment.TickCount;
        elapsedMs = 0;
        errorCode = 0;
        attempts = 0;
        string ssml = BuildSsml(text);

        SpeakResult r;
        while (true)
        {
            attempts++;
            r = TrySpeakOnce(ssml, out errorCode);
            if (r != SpeakResult.Cancelled || attempts >= MaxAttempts) break;
            // 横幅正在抢（见 YieldToPriority）：这一句不再重发，免得把横幅掐掉。
            if (YieldToPriority)
            {
                A11yLog.Debug($"{Prefix} 弃重发：击败横幅正在占用喇叭（返回码 {errorCode}），这一句交给调用方处理");
                break;
            }
            LogRetry(attempts, errorCode);
            Thread.Sleep(RetryDelayMs);
        }

        elapsedMs = Environment.TickCount - t0;
        return r;
    }

    /// <summary>重发留痕（Debug：这是预期内的重发，不是问题；文件日志门槛 Info，需要时调门槛能全看见）。</summary>
    static void LogRetry(int attempt, int err)
    {
        try { A11yLog.Debug($"{Prefix} 开口被掐（返回码 {err}）→ 隔 {RetryDelayMs}ms 重发第 {attempt + 1} 次"); }
        catch { }
    }

    /// <summary>开口一次：注册哨子 → 同步说 → 注销哨子。**不重发**，重发在 <see cref="SpeakWithEndMark"/>。</summary>
    static SpeakResult TrySpeakOnce(string ssml, out int err)
    {
        err = 0;
        try
        {
            _markEvent.Reset();

            err = nvdaController_setOnSsmlMarkReachedCallback(_markCallback);
            if (err != 0) return SpeakResult.Failed;

            // asynchronous = false：官方示例的写法，念完（或被掐断）才返回，哨子在期间回调。
            // priority = NOW：和今天 Tolk 那条路（interrupt:true → 先 cancelSpeech 再开口）口径一致。
            err = nvdaController_speakSsml(ssml, SYMBOL_LEVEL_UNCHANGED, SPEECH_PRIORITY_NOW, false);

            // 哨子响 = 念到了结尾，这是唯一的"真念完"判据——**优先于返回码**：
            // 离线实测出现过"哨子响了、返回码却是 1223"的组合（静音 SSML 上复现），
            // 那种情况这句确实念到了尾，再重发就成了念两遍。
            if (_markEvent.IsSet) return SpeakResult.Marked;

            // 返回码非 0 = 这句根本没念出去，不用再等哨子的余量（白等 400ms）
            if (err != 0)
                return err == ErrorCancelled ? SpeakResult.Cancelled : SpeakResult.Failed;

            // 正常情况：回调已经在阻塞期间跑过，事件已置位，这里立即返回。
            return _markEvent.Wait(MarkGraceMs) ? SpeakResult.Marked : SpeakResult.NoMark;
        }
        catch (Exception e)
        {
            A11yLog.Warning($"{Prefix} 直连开口异常：{e.GetType().Name}: {e.Message}");
            err = -1;
            return SpeakResult.Failed;
        }
        finally
        {
            // 注销回调：官方示例的顺序（下次开口前再注册）
            try { nvdaController_setOnSsmlMarkReachedCallback(null); } catch { }
        }
    }

    /// <summary>把一句纯文本变成 SSML：包 &lt;speak&gt; 根 + 转义 XML 特殊字符 + 句尾挂哨子。
    /// 控制字符换成空格——NVDA 的 SSML 是拿 XML 解析器解的，串里混进非法字符会让整句直接报错。</summary>
    static string BuildSsml(string text)
    {
        var sb = new StringBuilder(text.Length + 48);
        sb.Append("<speak>");
        foreach (char ch in text)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\n':
                case '\r':
                case '\t': sb.Append(' '); break;
                default:
                    // XML 1.0 不允许的控制字符（0x00-0x1F 里除上面三个、以及 0xFFFE/0xFFFF）
                    if (ch < 0x20 || ch == '\uFFFE' || ch == '\uFFFF') sb.Append(' ');
                    else sb.Append(ch);
                    break;
            }
        }
        sb.Append("<mark name=\"").Append(EndMarkName).Append("\"/>");
        sb.Append("</speak>");
        return sb.ToString();
    }
}
