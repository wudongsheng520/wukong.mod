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
    private static extern void Tolk_Unload();

    [DllImport("Tolk.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr Tolk_DetectScreenReader();

    [DllImport("Tolk.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool Tolk_Speak(
        [MarshalAs(UnmanagedType.LPWStr)] string str,
        [MarshalAs(UnmanagedType.I1)] bool interrupt);

    [DllImport("Tolk.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool Tolk_Silence();

    static bool _loaded;

    static void EnsureLoaded()
    {
        if (_loaded) return;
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
            A11yLog.Warning($"{Prefix} Tolk load failed: {e.GetType().Name}: {e.Message} (Tolk.dll 未找到或版本不匹配)");
            _loaded = false;
        }
    }

    public static void Speak(string text, bool interrupt = false)
    {
        if (string.IsNullOrEmpty(text)) return;

        EnsureLoaded();
        if (!_loaded)
        {
            string interruptText = interrupt ? "INTERRUPT" : "  QUEUE++";
            A11yLog.Warning($"Tolk.Speak({interruptText}): \"{text}\"");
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

    public static void Silence()
    {
        if (!_loaded) return;
        try
        {
            Tolk_Silence();
        }
        catch (Exception e)
        {
            A11yLog.Warning($"{Prefix} Silence error: {e.GetType().Name}: {e.Message}");
        }
    }

    public static bool IsAvailable()
    {
        EnsureLoaded();
        return _loaded;
    }
}
