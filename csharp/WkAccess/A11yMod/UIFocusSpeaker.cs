using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 订阅 UIFocusTracker.OnFocusEnter 事件，将 UI 焦点变化转为语音输出。
/// 遵循架构分层：Patch 委托给 UIFocusTracker，A11yMod 负责朗读。
/// </summary>
public static class UIFocusSpeaker
{
    static bool _initialized;   // 热重载防重复订阅

    public static void Init()
    {
        if (_initialized) return;
        _initialized = true;
        UIFocusBuffer.OnFocusOutput += OnFocusEnter;
    }

    static void OnFocusEnter(int gsid, string className, string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            A11yLog.Debug($"[UI.Focus] 聚焦 {className}#{gsid}: {text}");

            // 确认弹窗按钮（2026-09-30）：这一下是不是**真的念出去了**、要不要由本链路念，
            // 一律交给 ConfirmSpeaker 裁决（事件已过 UIFocusBuffer 过滤，所以这里就是"真出声"的判定点）。
            // 三种情形：① 它还没念出整句 → 按住本链路（抢先念会带题面、还会把它踢出局）；
            // ② 它已经念过整句 → 放行，只出按钮名；
            // ③ 它没在管这个弹窗（读不到数据/不是页 27、28）→ 老行为，一个字不改。
            if (className.StartsWith("BI_ReconfirmBtn", StringComparison.Ordinal))
            {
                bool speak = ConfirmSpeaker.OnFocusButton(text!);
                A11yLog.Info(speak
                    ? $"[Confirm] 焦点按钮已念: {className}#{gsid} 文本={text}"
                    : $"[Confirm] 焦点按钮让路: {className}#{gsid} 文本={text}（整句由页面级朗读器负责）");
                if (!speak) return;
            }

            A11yTolk.Speak(text!, interrupt: true);
        }
        else
        {
            A11yLog.Debug($"[UI.Focus] 聚焦 {className}#{gsid}");
        }
    }
}
