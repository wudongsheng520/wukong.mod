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

    public static void Init()
    {
        if (_initialized) return;
        _initialized = true;
        InteractMonitor.OnInteractTextChanged += OnInteractTextChanged;
    }

    static void OnInteractTextChanged(string text)
    {
        A11yTolk.Speak(text, interrupt: true);
    }
}
