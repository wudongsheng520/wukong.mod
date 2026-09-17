using System;
using System.Runtime.InteropServices;

namespace WkAccess.A11y;

/// <summary>
/// Tolk 屏幕朗读封装（P/Invoke 调用 Tolk.dll，桥接 NVDA/保益/争渡等读屏）。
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

    public static void Speak(string text, bool interrupt = false)
    {
        if (string.IsNullOrEmpty(text)) return;

        EnsureLoaded();
        if (!_loaded)
        {
            // 回退：仅日志（Debug 级——无读屏时战斗/焦点高频播报不刷 Warning，2026-08-11）
            A11yLog.Debug($"Tolk.Speak({(interrupt ? "INTERRUPT" : "  QUEUE++")}): \"{text}\"");
            return;
        }

        try
        {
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
