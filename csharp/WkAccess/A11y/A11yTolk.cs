using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace WkAccess.A11y;

/// <summary>
/// Tolk 屏幕朗读封装（P/Invoke 调用 Tolk.dll，桥接 NVDA/争渡/保益等读屏）。
/// 2026-10-05：发布包**只随带 NVDA 这一份桥**（nvdaControllerClient64.dll）。
/// 保益（BoyCtrl-x64.dll）、争渡（ZDSRAPI_x64.dll）、System Access（SAAPI64.dll）三份
/// 已整体移出发布包、改由玩家按需自备——上游均未声明许可证；争渡官方也建议第三方直接读
/// 它安装目录里那份（它会自更新）；且保益那份实测在游戏进程里崩过（崩栈整条在它自己身上）。
/// 自备方法与取名规则见 runtime\licenses\来源说明.txt 的「自助桥接」一节。
/// （此前 2026-10-04～10-05 三家随包；再之前的 2026-09-22 保益那份曾单独移出过。）
/// Tolk 加载不到某家的桥 DLL 就跳过那家读屏（驱动里每步都判空，不会报错也不会崩）。
/// 桥 DLL 必须放在游戏主程序同级目录，Tolk 是按纯文件名加载的。
/// 参考 sig-a11y/tolk 官方 .NET 封装签名：全部接口使用宽字符 (wchar_t*)。
/// 若 Tolk.dll 加载失败，自动回退为日志输出，不影响 mod 其他功能。
/// </summary>
public static class A11yTolk
{
    const string Prefix = "[TTS]";

    [DllImport("Tolk.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Tolk_Load();

    [DllImport("Tolk.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool Tolk_IsLoaded();

    [DllImport("Tolk.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr Tolk_DetectScreenReader();

    [DllImport("Tolk.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool Tolk_Speak(
        [MarshalAs(UnmanagedType.LPWStr)] string str,
        [MarshalAs(UnmanagedType.I1)] bool interrupt);

    [DllImport("Tolk.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool Tolk_IsSpeaking();

    // 2026-10-04 新增：让读屏"把嘴上/队里的话全停下"。Tolk 里它是转手给当前驱动的 Silence()：
    //   保益 → BoyCtrlStopSpeaking(true)（Tolk 的 BOY 驱动源码 ScreenReaderDriverBOY.cpp:63，
    //          参数 true = 独立通道，跟它说话时用的 withSlave=true 是同一条通道，对得上）
    //   争渡 → StopSpeak()    NVDA → nvdaController_cancelSpeech()
    // 用途只有一个：保益打断类播报前先清队（见 Speak 里的注释），不是全局静音手段。
    [DllImport("Tolk.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool Tolk_Silence();

    static bool _loaded;
    static bool _failedOnce;                      // 是否加载失败过（节流前提，2026-08-11 修复）
    static long _lastFailTick;                    // 加载失败节流（10s 内不重试，防高频播报刷屏）

    // ── 自估"这句还要念到什么时候"（2026-09-22，排队播报用）──────────────────────
    // 由来：NVDA 下 Tolk_IsSpeaking 恒 false（见 IsSpeaking 注释），"念完没有"根本问不到；
    // 排队播报（SpeechQueue）必须知道什么时候轮到它，只能按字数估一个截止时刻。
    // 经验值与 NavMenu 雷达同一套（300ms 基准 + 170ms/字），再加 250ms 余量——估短了会
    // 提前插嘴把上一句尾巴切掉，估长了只是多等一会儿，所以宁松不紧。
    // 2026-10-01：排队线（A11y/SpeechQueue.cs）已按用户要求整体下线，本自估机制**目前没有使用者**；
    // 留着给以后升级 NVDA 读屏后用真实的"是否正在念"重做播报协调时用（到那时按字数估时即可退场）。
    const int EST_BASE_MS = 300;
    const int EST_CHAR_MS = 170;
    const int EST_PAD_MS = 250;
    static int _busyUntilMs;                      // 自估截止时刻（TickCount）
    static bool _spokenOnce;                      // 没开口过就不算"正在念"（TickCount 可为负，不能用 0 当哨兵）

    // ── 抢断留痕（2026-09-23，为"掉落被念一半就没了"定位用）───────────────────
    // 由来：08:43 实机日志里掉落排队线 32.133 刚开口念「获得受蕴×1。获得玲珑内丹×1。获得铁石心×1」，
    // 32.156（=击杀日志 +3.5s）DefeatSpeaker 的延迟"已击败"抢断式开口，把掉落从第 23 毫秒处掐掉，
    // 而且它永不重念 —— 用户只能靠复查记录（F3 → 首页「复查记录」）找回来。日志里当时完全看不出是谁掐的（延迟播报
    // 的开口时刻跟它的日志行差 3.5 秒）。所以这里补两笔留痕：谁抢断、静音闸挡了谁。
    //
    // 2026-09-28 降级：那条"⚡抢断"留痕原来记 Warning，实机日志统计 5251 条 = 全部警告的 83.8%、
    // 整份日志的 29.9%，而同一时段真正有信号的抢断（排队线被掐）只有 40 条（SpeechQueue 那两条：
    // "排回队首补念一次" 33 + "补念又被抢断，放弃" 7）——真信号只占 0.8%。它当初要查的 bug
    // （掉落被念一半就没了）已由 SpeechQueue 的补念机制修掉，这条无差别大喇叭就只剩刷屏，
    // 还会让 5MB 截断提前冲掉真问题的证据。故降为 Debug（fileMinLevel=Info，文件日志不再收录，
    // 需要时把门槛调回 Debug 即可全看见）。
    // ⚠️ 只降级了日志文字：下面那个抢断代际计数器必须保留，SpeechQueue 的"被掐断自动补念"在读它。
    static int _interruptSeq;                     // 抢断代际：每有一次抢断式开口 +1（排队线据此判"我被掐了"）
    static volatile string _lastText = "";        // 上一句文本（只为日志取前 20 字）
    /// <summary>抢断代际（原子读）。排队线开口时读一次，之后变了就说明有人插嘴
    /// （排队线 2026-10-01 已下线，暂无人读）。</summary>
    public static int InterruptSeq => Interlocked.CompareExchange(ref _interruptSeq, 0, 0);
    /// <summary>上一句自估念完的时刻（TickCount）。排队线用它算"还剩多少没念完"（同上，已下线）。</summary>
    public static int EstimatedEndMs => _busyUntilMs;

    /// <summary>日志里只留开头，免得一条抢断日志把整句长文本抄一遍。</summary>
    static string Head(string? t, int n = 20)
        => string.IsNullOrEmpty(t) ? "" : (t!.Length > n ? t.Substring(0, n) + "…" : t);

    /// <summary>全局播报静音闸（设置菜单开门时置 true，其余播报闭嘴；菜单自己的播报走 bypassSuppress）。</summary>
    public static volatile bool Suppressed;

    static void EnsureLoaded()
    {
        if (_loaded) return;
        // 上次失败 10 秒内：不再尝试（Tolk.dll 缺失时每次 Speak 都 Load+Warning 会刷屏，2026-08-11）。
        // 修复：原用 long.MinValue 初始 + TickCount 减法——int - long.MinValue 必然溢出为负，
        // 条件恒成立 → TTS 永远不加载 → 全部播报静默（2026-08-11 事故）。
        if (_failedOnce && Environment.TickCount - _lastFailTick < 10000) return;
        try
        {
            Tolk_Load();
            _loaded = Tolk_IsLoaded();
            if (_loaded)
            {
                _readerName = Marshal.PtrToStringUni(Tolk_DetectScreenReader()) ?? "unknown";
                _readerIsBoy = IsBoyName(_readerName);
                A11yLog.Info($"{Prefix} Tolk loaded. ScreenReader={_readerName}");
                if (_readerIsBoy)
                    A11yLog.Info($"{Prefix} 保益：打断类播报前先 Tolk_Silence 清空排队（2026-10-04）");
            }
            else
            {
                A11yLog.Warning($"{Prefix} Tolk_Load() succeeded but IsLoaded=false. Is NVDA running?");
            }
        }
        catch (Exception e)
        {
            _failedOnce = true;
            _lastFailTick = Environment.TickCount;
            A11yLog.Warning($"{Prefix} Tolk load failed: {e.GetType().Name}: {e.Message} (Tolk.dll 未找到或版本不匹配)");
            _loaded = false;
        }
    }

    // ── 保益"清队"补丁（2026-10-04，用户实机反馈"排队朗读、跳焦点不跟手"）─────────────
    // 问题链：mod 的跳焦点/抢断类播报走 Tolk_Speak(text, interrupt:true)。
    //   · NVDA 的 Tolk 驱动：interrupt 时先 nvdaController_cancelSpeech()，队被清 → 跟手。
    //   · 争渡自家 API 文档（zdsr.com/docs/api/zdsr-api）：Speak(text, TRUE) =「清空排队，立刻打断
    //     朗读」→ 跟手。
    //   · 保益的桥只有"排不排队"这一个开关：Tolk 传下去的是
    //     BoyCtrlSpeak(text, true, !interrupt, ...)，interrupt:true 只等于 append=false（新句子不排队），
    //     **队里已经积的话一句都不扔**；而 mod 从来没调过 Tolk_Silence（保益侧对应
    //     BoyCtrlStopSpeaking）——于是越积越长、越念越晚，跳焦点就不跟手。
    // 改法（最小）：interrupt 类播报开口之前，替保益补一次"停"。只对保益做——另两家自己会清，
    // 给它们多插一次 Stop 反而多一次（可能乱序的）IPC，得不偿失。
    static string _readerName = "";               // 认到的读屏名（懒重认，见 UseBoySilence）
    static bool _readerIsBoy;                     // 认成保益后一直算保益（中途换读屏的代价只是多喊一声停）
    static int _readerCheckTick;                  // 上次重认读屏名的 TickCount

    static bool IsBoyName(string? name)
        => name != null && name.IndexOf("boy", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>这次打断式开口之前，要不要先替读屏"清队"——只有保益需要（原因见上面那段）。</summary>
    static bool UseBoySilence()
    {
        if (_readerIsBoy) return true;
        // 游戏启动那会儿读屏可能还没认出来（实机日志里出现过 ScreenReader=unknown）。
        // 每 10 秒重认一次：认出保益就开补丁；认到 NVDA/争渡就一直是 false（"争渡别动手"）。
        int now = Environment.TickCount;
        if (_readerName.Length != 0 && _readerName != "unknown" && now - _readerCheckTick < 10000) return false;
        _readerCheckTick = now;
        try
        {
            _readerName = Marshal.PtrToStringUni(Tolk_DetectScreenReader()) ?? "";
            _readerIsBoy = IsBoyName(_readerName);
            if (_readerIsBoy)
                A11yLog.Info($"{Prefix} 保益（{_readerName}）：打断类播报前先 Tolk_Silence 清空排队（2026-10-04）");
        }
        catch { }
        return _readerIsBoy;
    }

    /// <summary>当前读屏是不是 NVDA（2026-10-07 加，给 <see cref="PassiveSpeech"/> 那条直连腿判门）。
    ///
    /// 为什么只对 NVDA 判：直连要的两个接口（说 SSML + 哨子回调）只有 NVDA 的桥有，
    /// 保益/争渡/JAWS/System Access/SAPI 都没有——那几家继续一个字不改地走 Tolk。
    /// 名字来自 Tolk 的 NVDA 驱动构造参数 <c>ScreenReaderDriver(L"NVDA", ...)</c>
    /// （sig-a11y/tolk 的 ScreenReaderDriverNVDA.cpp，2026-10-07 核），认不出来时是 "unknown"。
    /// 顺带触发一次 Tolk 懒加载（和 Speak 里那条同一个 EnsureLoaded，不会重复动手）。</summary>
    public static bool IsNvdaReader()
    {
        EnsureLoaded();
        return _loaded && _readerName.StartsWith("NVDA", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>读屏当前是否在朗读（Tolk_IsSpeaking）。
    ///
    /// 用途：长播报（通关结算摘要等）被后续 interrupt:true 播报抢断的防护，见 ChapterAwardAnnouncer。
    /// **注意不能只靠它判断"念完了"**：NVDA 的 Tolk 驱动没实现 IsSpeaking，实测恒返回 false
    /// （只有 SAPI 一类驱动会真返回）——所以调用方必须自带"按字数估时"的兜底下限，
    /// 本函数只用来在它**确实报 true 时延长等待**。</summary>
    public static bool IsSpeaking()
    {
        if (!_loaded) return false;
        try { return Tolk_IsSpeaking(); }
        catch { return false; }
    }

    /// <summary>按字数自估一句要念多久（毫秒，含余量）。</summary>
    public static int EstimateSpeechMs(string? text)
        => EST_BASE_MS + (text == null ? 0 : text.Length) * EST_CHAR_MS + EST_PAD_MS;

    /// <summary>自估"读屏大概还占着嗓子"（离上次开口还没到自估截止时刻）。
    ///
    /// 为什么不用 <see cref="IsSpeaking"/>：NVDA 驱动没实现它，恒 false，问了等于没问。
    /// 用途：判断"上一句念完没有"。排队线 2026-10-01 已下线，暂无使用者，留给以后用真实
    /// IsSpeaking 重做播报协调时用。
    /// 注意：只统计走本类的播报，读屏自己去念别的东西（浏览网页等）不在内。</summary>
    public static bool IsLikelySpeaking
        => _spokenOnce && Environment.TickCount - _busyUntilMs < 0;

    public static void Speak(string text, bool interrupt = false, bool bypassSuppress = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (Suppressed && !bypassSuppress)
        {
            // 2026-09-23：静音闸挡下的播报原来完全没痕迹——日志照写"朗读"，实际一个字没出，
            // 事后查不出"当时到底念没念"。补一条留痕（Info 级，菜单期间最多一条一条列）。
            A11yLog.Info($"{Prefix} 🔇 静音闸挡下（设置菜单开着，未出声）: \"{Head(text)}\"");
            return;
        }

        EnsureLoaded();
        if (!_loaded)
        {
            // 回退：仅日志（Debug 级——无读屏时战斗/焦点高频播报不刷 Warning，2026-08-11）
            A11yLog.Debug($"Tolk.Speak({(interrupt ? "INTERRUPT" : "  QUEUE++")}): \"{text}\"");
            return;
        }

        try
        {
            // 记自估截止时刻（只被排队/让路逻辑读，不改任何现有播报行为）：
            // 抢断式从现在起算；排队式（interrupt=false，NVDA 自己排在后面）接在当前这句之后。
            int now = Environment.TickCount;
            int start = interrupt ? now : Math.Max(now, _busyUntilMs);

            // 抢断留痕（2026-09-23）：抢断式开口时上一句自估还没念完 → 这次的开口就是"截断源"，记名字。
            // 2026-09-28 降为 Debug（详见字段区注释）。整块只有这一行日志；代际计数器在块外，不受影响。
            if (interrupt && _spokenOnce && now - _busyUntilMs < 0)
            {
                A11yLog.Debug($"{Prefix} ⚡抢断：上一句自估还剩 {(_busyUntilMs - now) / 1000.0:F1}s 没念完"
                                + $"（\"{Head(_lastText)}\"）——这次开口会把它截断");
            }

            // 保益：开口之前先替它把嘴上和队里的话停掉（2026-10-04，见 UseBoySilence 的注释）。
            // 清不成只是没清成，照样往下念，所以不看返回值；_lastText 此刻还是上一句。
            if (interrupt && UseBoySilence())
            {
                bool stopped = Tolk_Silence();
                A11yLog.Debug($"{Prefix} ⏹ 保益清队={stopped}，随后开口（上一句\"{Head(_lastText)}\"）");
            }

            _busyUntilMs = start + EstimateSpeechMs(text);
            _spokenOnce = true;
            _lastText = text;
            if (interrupt)
            {
                Interlocked.Increment(ref _interruptSeq);
                // 2026-10-07：告诉被动播报通道"这一下会把正在念的那句掐掉"——哨子因此不响属于
                // 预期内（归因见 PassiveSpeech.SpeakOne），不能记成"哨子通道不灵"。
                // 必须记在下面 Tolk_Speak 之前：NVDA 驱动是"先 cancelSpeech 再开口"，
                // 开口那一刻账就要已经记好（否则归因会慢一拍、漏掉这一次）。
                PassiveSpeech.NotifyActiveInterrupt();
            }

            if (!Tolk_Speak(text, interrupt))
            {
                A11yLog.Warning($"{Prefix} Tolk_Speak returned false: \"{text}\"");
            }
        }
        catch (Exception e)
        {
            A11yLog.Warning($"{Prefix} Speak error: {e.GetType().Name}: {e.Message}");
        }
    }
}
