using System;
using System.Runtime.InteropServices;

namespace WkAccess.A11y;

/// <summary>
/// Tolk 屏幕朗读封装（P/Invoke 调用 Tolk.dll，桥接 NVDA/争渡/保益等读屏）。
/// 2026-09-22：发布包只随 NVDA 那条桥（nvdaControllerClient64.dll）——保益的
/// BoyCtrl-x64.dll 已按用户要求移出（上游没声明许可证，合规上不干净）。Tolk 加载不到
/// 某家的桥 DLL 就跳过那家读屏（驱动里每步都判空，不会报错也不会崩），要恢复就补回 DLL，
/// 详见 csharp\WkAccess\runtime\licenses\来源说明.txt。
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

    static bool _loaded;
    static bool _failedOnce;                      // 是否加载失败过（节流前提，2026-08-11 修复）
    static long _lastFailTick;                    // 加载失败节流（10s 内不重试，防高频播报刷屏）

    // ── 自估"这句还要念到什么时候"（2026-09-22，排队播报用）──────────────────────
    // 由来：NVDA 下 Tolk_IsSpeaking 恒 false（见 IsSpeaking 注释），"念完没有"根本问不到；
    // 排队播报（SpeechQueue）必须知道什么时候轮到它，只能按字数估一个截止时刻。
    // 经验值与 NavMenu 雷达同一套（300ms 基准 + 170ms/字），再加 250ms 余量——估短了会
    // 提前插嘴把上一句尾巴切掉，估长了只是多等一会儿，所以宁松不紧。
    const int EST_BASE_MS = 300;
    const int EST_CHAR_MS = 170;
    const int EST_PAD_MS = 250;
    static int _busyUntilMs;                      // 自估截止时刻（TickCount）
    static bool _spokenOnce;                      // 没开口过就不算"正在念"（TickCount 可为负，不能用 0 当哨兵）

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
                string sr = Marshal.PtrToStringUni(Tolk_DetectScreenReader()) ?? "unknown";
                A11yLog.Info($"{Prefix} Tolk loaded. ScreenReader={sr}");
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
    /// 用途：<see cref="SpeechQueue"/> 排队时判断"能不能轮到我"。
    /// 注意：只统计走本类的播报，读屏自己去念别的东西（浏览网页等）不在内。</summary>
    public static bool IsLikelySpeaking
        => _spokenOnce && Environment.TickCount - _busyUntilMs < 0;

    public static void Speak(string text, bool interrupt = false, bool bypassSuppress = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (Suppressed && !bypassSuppress) return;   // 菜单开门：非菜单播报静音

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
            _busyUntilMs = start + EstimateSpeechMs(text);
            _spokenOnce = true;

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
