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
    static bool _dead;          // Stop() 置真：补丁即使还挂着也不再开口（2026-09-30）

    public static void Init()
    {
        if (_initialized) return;
        _initialized = true;
        _dead = false;          // 发布模式程序集复用：DeInit 后再 Init 必须重新武装
        UIFocusBuffer.OnFocusOutput += OnFocusEnter;
    }

    /// <summary>热重载/卸载（2026-09-30 新增）：把焦点朗读这条链**整个拆掉**。
    ///
    /// 由来（实机 2026-09-30 16:06 用户报告）：铸造披挂弹出的确认弹窗里，左右切换时
    /// "确定/取消"每个选项被念两遍。主日志里每次切换只有一行 `<c>[Confirm] 焦点按钮已念</c>`
    /// ——因为**旧程序集**的 A11yLog 句柄已被 DeInit 关掉，它再念也不留痕。
    /// 全仓其它模块（GuideTip/SoundHint/CommTips/各 Announcer）都有 Stop() 让旧程序集闭嘴，
    /// 只有这条焦点链没有：它是**纯事件驱动**（Harmony 补丁 → UIFocusTracker → UIFocusBuffer
    /// → 本类），一个定时器都没有，所以别的模块停了、它还能响。热重载后若旧补丁仍在
    /// （Mono 下 Harmony 的 UnpatchAll 不一定真摘干净），旧副本就会和新副本**同时**把
    /// 同一个按钮名念一遍——用户听到的就是"每个选项两遍"。
    ///
    /// 两道防线：① 退订事件（谁都不听）；② _dead 标志（万一补丁还调进来，进门就返回）。
    /// _initialized 复位是为了发布模式：程序集复用，DeInit 之后再 Init 必须能重新订阅。</summary>
    public static void Stop()
    {
        _dead = true;
        try { UIFocusBuffer.OnFocusOutput -= OnFocusEnter; } catch { }
        _initialized = false;
    }

    static void OnFocusEnter(int gsid, string className, string? text)
    {
        if (_dead) return;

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
