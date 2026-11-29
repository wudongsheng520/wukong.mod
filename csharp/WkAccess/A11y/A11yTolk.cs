using System;
using System.Runtime.InteropServices;

namespace WkAccess.A11y;

/// <summary>
/// Tolk 屏幕朗读封装（P/Invoke 调用 Tolk.dll，桥接 NVDA/争渡/保益等读屏）。
/// 2026-11-29：用户拿到大佬给的《优化版tolk3.22》后拍板**整套换成 Tolk 2.0 的 x64 版**
/// （原话："全套整个替换，一切以这个新 Tolk 为准"）。旧版是 2025-08-21 的 sig-a11y/tolk 构建，
/// 新版多了 UIA / OneCore 兜底引擎、之多云（ZDCloud）驱动、PC-Talker / Sense Reader。
/// <para>**本类的打断逻辑一个字没动**（用户明确要求"不要改动原来的打断逻辑"）：
/// <c>Tolk_Speak(text, interrupt)</c> 的语义、保益开口前先 <c>Tolk_Silence</c> 清队
/// （见 <see cref="UseBoySilence"/>）、静音闸、击败横幅占用闸、自估念完时刻，全部照旧。
/// 依据：新旧 Tolk 的导出表完全一致（26 个，全是 <c>Tolk_*</c> + <c>Java_*</c>，
/// 2026-11-29 用 PE 导出表逐个核过），<c>Tolk_Load/IsLoaded/DetectScreenReader/Speak/
/// Silence/IsSpeaking</c> 的签名也没变，所以这次是**纯换 DLL**，调用点一个没改。</para>
/// <para>2026-10-05 那条"发布包只随带 NVDA 这一份桥"已随本次替换作废：保益（byctrl-x64.dll）、
/// 争渡（ZDSRAPI_x64.dll）、之多云（ZDCloudAPI.dll + TTSHelper*.dll）、System Access
/// （SAAPI64.dll）、SuperNova（dolapi32/ibmeci）、PC-Talker（PCTKUSR）都重新随包，
/// 另加两份配置（byctrl.conf / ZDSRAPI.ini）。**桥的文件名变了**（保益不再是 BoyCtrl-x64.dll，
/// SuperNova 由 dolapi64 变 dolapi32），详见 runtime\licenses\来源说明.txt。</para>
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
    // 经验值与 NavMenu 那条 3 秒雷达同一套（300ms 基准 + 170ms/字），再加 250ms 余量——估短了会
    // 提前插嘴把上一句尾巴切掉，估长了只是多等一会儿，所以宁松不紧。
    // （2026-10-08：雷达连同它自己那份同款估时一起撤了，这里就是全项目唯一一份。）
    // 2026-10-01：排队线（A11y/SpeechQueue.cs）已按用户要求整体下线，本自估机制一度没有使用者；
    // 2026-10-08 起由「战斗追踪」（BM/Battle/CombatTracker.cs）通过 IsLikelySpeaking 读它——
    // 那条 3 秒定时播报开口前要问一句"现在有没有人在念"，NVDA 下只有这个自估值问得到。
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
    // 2026-10-08 清账：排队线那会儿给外部读的两个口随排队线下线了——抢断代际
    // （InterruptSeq）与自估结束时刻（EstimatedEndMs）全仓再无人读，已删；那个代际计数器
    // 也没有读者，连自增一起去掉（日志文字照旧，只是不再记账）。
    static volatile string _lastText = "";        // 上一句文本（只为日志取前 20 字）

    /// <summary>日志里只留开头，免得一条抢断日志把整句长文本抄一遍。</summary>
    static string Head(string? t, int n = 20)
        => string.IsNullOrEmpty(t) ? "" : (t!.Length > n ? t.Substring(0, n) + "…" : t);

    /// <summary>全局播报静音闸（设置菜单开门时置 true，其余播报闭嘴；菜单自己的播报走 bypassSuppress）。</summary>
    public static volatile bool Suppressed;

    // ── 击败横幅"占用闸"（2026-10-17，用户要求：任何播报都得先给击败横幅让路）──────────
    // 口径：横幅开口那一拍关闸 → 横幅**真念完**才放行。占用期间别人的播报一律**压着**（不是丢掉），
    // 放行时按原顺序补念（用户 2026-10-17 选的是"全等"：连「躲」也等，不设豁免）。
    // 开闸/放闸的判据全部是事件：哨子回调（真念完）／页面 24 收起（游戏事件）/ 一支一次性护栏表，
    // **没有任何轮询**。关闸的编排在 A11y\BannerHold.cs，本类只负责"压住 + 放行"。
    //
    // 为什么闸装在这里：全 Mod 的 Tolk 开口只有 Speak 这一个出口（Tolk_Speak 全仓只在本类调），
    // 抓这里等于把 124 处抢断式开口一网打尽——只在 DefeatBannerSpeaker 里删掉某一句，
    // 只能治那一个症状（2026-10-13 撤「进入剧情CG」就是这么治的）。
    static volatile bool _holdActive;
    static readonly List<HeldLine> _heldLines = new();
    static readonly object _heldLock = new();
    const int HeldCap = 20;      // 压着的上限：万一放行事件永远不来，别把内存撑爆
    static int _heldDropped;     // 因上限被丢掉的条数（诊断）

    /// <summary>压住的一条：原样记住，补念时按原顺序、按原来的静音豁免口径放出去。</summary>
    readonly struct HeldLine
    {
        public readonly string Text;
        public readonly bool BypassSuppress;
        public HeldLine(string text, bool bypassSuppress) { Text = text; BypassSuppress = bypassSuppress; }
    }

    // 2026-11-08 清理：这里原来还有 HoldActive / HeldCount 两个"诊断/别的模块问话用"的公开只读属性，
    // 全仓逐处核过**无人读**（日志与判据都直接用 _holdActive 字段、_heldLines.Count），已删。
    // 要诊断"闸关了没、压着几条"，读日志/RunOnGameThread 里现成的那几条 Info 就够。

    /// <summary>关闸（<see cref="BannerHold"/> 在横幅开口前调）。</summary>
    public static void BeginHold() => _holdActive = true;

    /// <summary>放闸：占用期间压住的按原顺序补念——<b>第一条抢断式、其余排队式</b>，
    /// 否则一串补念会互相掐掉，只剩最后一句听得见。</summary>
    public static void EndHold(string reason)
    {
        List<HeldLine> batch;
        int dropped;
        lock (_heldLock)
        {
            _holdActive = false;
            batch = new List<HeldLine>(_heldLines);
            _heldLines.Clear();
            dropped = _heldDropped;
            _heldDropped = 0;
        }
        A11yLog.Info($"{Prefix} 🔓 放闸（{reason}）"
                     + (batch.Count == 0
                        ? "：占用期间没有播报被压住"
                        : $"：补念压住的 {batch.Count} 条" + (dropped > 0 ? $"（另有 {dropped} 条因上限被丢）" : "")));
        // Tolk 那条路一直是游戏线程在用（见 PassiveSpeech.SpeakViaTolk 的注释）；
        // 而放闸的触发点有三个不在游戏线程（哨子回调线程 / 两张一次性表，只有页面事件那条在），
        // 所以整批补念先挪回游戏线程再开口。
        try { FThreading.RunOnGameThread(() => FlushHeld(batch)); }
        catch { FlushHeld(batch); }
    }

    /// <summary>把压住的一批按原顺序补念（第一条抢断式、其余排队式）。</summary>
    static void FlushHeld(List<HeldLine> batch)
    {
        for (int i = 0; i < batch.Count; i++)
        {
            try { Speak(batch[i].Text, interrupt: i == 0, bypassSuppress: batch[i].BypassSuppress); }
            catch { }
        }
    }

    /// <summary>丢掉压着的、不放念（mod 卸载/热重载用：旧程序集不再开口）。</summary>
    public static void AbandonHold(string reason)
    {
        int n;
        lock (_heldLock) { _holdActive = false; n = _heldLines.Count; _heldLines.Clear(); _heldDropped = 0; }
        if (n > 0) A11yLog.Info($"{Prefix} 🔓 放弃放闸（{reason}）：丢掉压住的 {n} 条");
    }

    /// <summary>压住一条（占用期内 <see cref="Speak"/> 的入口）。</summary>
    static void HoldLine(string text, bool bypassSuppress)
    {
        bool dropped;
        lock (_heldLock)
        {
            dropped = false;
            if (_heldLines.Count >= HeldCap) { _heldLines.RemoveAt(0); _heldDropped++; dropped = true; }
            _heldLines.Add(new HeldLine(text, bypassSuppress));
        }
        A11yLog.Info($"{Prefix} ⏸ 横幅占用中，压住不念{(dropped ? $"（已达上限 {HeldCap}，最旧一条被丢）" : "")}: \"{Head(text)}\"");
    }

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
    /// **注意不能只靠它判断"念完了"**：调用方必须自带"按字数估时"的兜底下限，
    /// 本函数只用来在它**确实报 true 时延长等待**。
    /// <para>2026-11-29 换 Tolk 2.0 后这条**真的通了**（实测见下），但兜底下限不许撤——
    /// 保益/争渡/老 NVDA 仍然报 false。实机核对（本机 NVDA 2026.3.1rc1，
    /// 独立 64 位探针进程、同一份 Tolk.dll + nvdaControllerClient64.dll）：
    /// <code>
    /// 旧 Tolk(2025-08-21)：连念 4 秒，每 300ms 采样 → False ×12（恒 false，和换之前一模一样）
    /// 新 Tolk(2.0)      ：同样的句子      → True ×9 然后 False ×3（念完自己就落回 false）
    /// </code>
    /// 机制：新版 NVDA 驱动会去取 <c>nvdaController_isSpeaking</c>（NVDA 2026.3 起才有），
    /// 拿到就真报状态；老版本 NVDA 上这一步取不到，驱动照旧报 false，不报错。</para>
    /// 影响面（**只影响"等多久"，不影响"谁打断谁"**）：<c>ChapterAwardAnnouncer</c>、
    /// <c>BossRushSettlementAnnouncer</c> 这类"念着就多等一会儿"的地方，
    /// 在 NVDA 2026.3+ 上会真的等到念完（以前只能靠估时）。</summary>
    public static bool IsSpeaking()
    {
        if (!_loaded) return false;
        try { return Tolk_IsSpeaking(); }
        catch { return false; }
    }

    /// <summary>按字数自估一句要念多久（毫秒，含余量）。</summary>
    public static int EstimateSpeechMs(string? text)
        => EST_BASE_MS + (text == null ? 0 : text.Length) * EST_CHAR_MS + EST_PAD_MS;

    /// <summary>立刻让读屏把嘴上和队里的话全停下（<c>Tolk_Silence</c>）。
    ///
    /// <para>公开版：原来它只在 <see cref="Speak"/> 里给保益清队用（2026-10-04）。现在多一个使用者——
    /// 片尾自动报幕（<c>BM/UI/EndCreditsAnnouncer</c>）：片尾一被跳过/放完，用户要求
    /// <b>直接把正在念的那句断掉</b>，不留半句拖尾。别处不要随手调它（那是"掐别人嘴"，
    /// 不是静音开关；静音另有 <see cref="Suppressed"/>）。</para></summary>
    public static void Silence()
    {
        EnsureLoaded();
        if (!_loaded) return;
        try
        {
            Tolk_Silence();
            _busyUntilMs = Environment.TickCount;   // 自估截止时刻归零：别再让 IsLikelySpeaking 挡着别人
        }
        catch (Exception e)
        {
            A11yLog.Warning($"{Prefix} Tolk_Silence error: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>自估"读屏大概还占着嗓子"（离上次开口还没到自估截止时刻）。
    ///
    /// 为什么不用 <see cref="IsSpeaking"/>：**2026-11-29 之前** NVDA 驱动没实现它、恒 false，
    /// 问了等于没问（换 Tolk 2.0 后 NVDA 2026.3+ 能真报，但保益/争渡/老 NVDA 仍然报 false，
    /// 而这里要一个"对哪家读屏都成立"的判据，所以这套自估留着当通用口径）。
    /// 用途：判断"上一句念完没有"。排队线 2026-10-01 已下线；2026-10-08 起的使用者是
    /// <c>BM/Battle/CombatTracker</c>（「战斗追踪」每 3 秒开口前问一句，有人在念就跳过这一跳、不抢断）。
    /// 注意：只统计走本类的播报，读屏自己去念别的东西（浏览网页等）不在内。</summary>
    public static bool IsLikelySpeaking
        => _spokenOnce && Environment.TickCount - _busyUntilMs < 0;

    public static void Speak(string text, bool interrupt = false, bool bypassSuppress = false, bool bypassBannerHold = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (Suppressed && !bypassSuppress)
        {
            // 2026-09-23：静音闸挡下的播报原来完全没痕迹——日志照写"朗读"，实际一个字没出，
            // 事后查不出"当时到底念没念"。补一条留痕（Info 级，菜单期间最多一条一条列）。
            A11yLog.Info($"{Prefix} 🔇 静音闸挡下（设置菜单开着，未出声）: \"{Head(text)}\"");
            return;
        }

        // 击败横幅占用闸（2026-10-17）：占用期间别人的播报一律压着不念，放行时补念。
        // 横幅自己那一句不走这里（BannerHold 走直连哨子通道），真走 Tolk 老路时带 bypassBannerHold。
        // 位置在静音闸**之后**：设置菜单开着时照旧"挡下 + 留痕"，不改成压着（行为与改动前一致）。
        if (_holdActive && !bypassBannerHold)
        {
            HoldLine(text, bypassSuppress);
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
            // 2026-09-28 降为 Debug（详见字段区注释）。整块只有这一行日志。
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
