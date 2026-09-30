using WkAccess.A11y;
using WkAccess.BM;

namespace WkAccess.A11yMod;

/// <summary>
/// 订阅 InteractMonitor.OnInteractTextChanged 事件，将可交互目标变化转为语音输出。
/// 遵循架构分层：BM 发布事件，A11yMod 负责朗读。
/// </summary>
public static class InteractSpeaker
{
    static bool _initialized;   // 热重载防重复订阅
    static bool _dead;          // Stop() 置真：旧程序集不再开口（2026-09-30）

    public static void Init()
    {
        if (_initialized) return;
        _initialized = true;
        _dead = false;          // 发布模式程序集复用：DeInit 后再 Init 必须重新武装
        InteractMonitor.OnInteractTextChanged += OnInteractTextChanged;
    }

    /// <summary>热重载/卸载（2026-09-30 新增，与 UIFocusSpeaker.Stop 同一次清理）：
    /// 拆掉事件订阅，旧程序集不再开口；_initialized 复位供发布模式程序集复用后重新订阅。</summary>
    public static void Stop()
    {
        _dead = true;
        try { InteractMonitor.OnInteractTextChanged -= OnInteractTextChanged; } catch { }
        _initialized = false;
    }

    static void OnInteractTextChanged(string text)
    {
        if (_dead) return;
        A11yTolk.Speak(text, interrupt: true);
    }
}
