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

            // 确认弹窗按钮（2026-09-30）：这一下是**真的念出去了**（事件已过 UIFocusBuffer 过滤），
            // 而它那句里带着题面 → 通知 ConfirmSpeaker 这次别整句重念（两条通道只响一次）。
            // Info 留痕同时也回答"焦点链路到底有没有触发"。
            // 选项切换这条链路和 ConfirmSpeaker 的探针都会看到（本链路立刻、探针慢半拍），
            // 所以出声前先抢播报权：抢不到 = 探针刚念过同一个选项 → 这一声不出，
            // 免得同一个选项被念两遍（12:55 实测两条留痕只差 2~143ms）。
            if (className.StartsWith("BI_ReconfirmBtn", StringComparison.Ordinal))
            {
                A11yLog.Info($"[Confirm] 焦点按钮已念: {className}#{gsid} 文本={text}");
                ConfirmSpeaker.NotifyFocusSpokeQuestion(text!);
                if (!ConfirmSpeaker.TryClaimOptionSpeech(text!))
                {
                    A11yLog.Info("[Confirm] 焦点按钮: 探针刚念过同一个选项，本链路让路");
                    return;
                }
            }

            A11yTolk.Speak(text!, interrupt: true);
        }
        else
        {
            A11yLog.Debug($"[UI.Focus] 聚焦 {className}#{gsid}");
        }
    }
}
