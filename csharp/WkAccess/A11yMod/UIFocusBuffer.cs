using System;
using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 焦点事件缓冲层 — 在 UIFocusTracker 和 UIFocusSpeaker 之间过滤重复事件。
/// 1) 无意义控件过滤（如按键提示图标 BI_InputActionIcon_C，每次按键都刷新，无朗读价值）
/// 2) 同 gsid 短窗口去重（pointer dedup）
/// 3) 同控件同文本重复抑制：滑块等不参与焦点导航的界面中，旧控件会被反复"聚焦"，
///    若文本未变则视为焦点未真正变化，不重复朗读，避免误导盲人玩家。
///    同时向 SliderPageDetector 发送"焦点被抑制/恢复"信号，用于识别滑块界面。
/// </summary>
public static class UIFocusBuffer
{
    // ── 可调参数 ──
    const int PointerDedupWindowMs = 150;     // 同 gsid 重复合并窗口

    // ── 无朗读价值的控件类（每次按键/输入都会被游戏刷新聚焦，但语义不变）──
    static readonly HashSet<string> _ignoredClasses = new(StringComparer.Ordinal)
    {
        "BI_InputActionIcon_C",   // 按键提示图标（"确认"等键位提示条）
    };

    // ── 输出：经过滤的干净事件 ──
    public static event Action<int, string, string?>? OnFocusOutput;

    // ── 去重状态 ──
    static int _lastGsid = -1;
    static DateTime _lastTime;

    static int _lastSpeakGsid = -1;
    static string? _lastSpeakText;

    public static void Init()
    {
        UIFocusTracker.OnFocusEnter += Enqueue;
    }

    static void Enqueue(int gsid, string className, string? text)
    {
        // 0) 背包分类切换检测：切换时播报分类名并吃掉本次默认聚焦朗读
        bool bagEat = BagTabAnnouncer.NotifyFocusEnter(className);
        if (bagEat) return;

        // 1) 无意义控件过滤
        if (_ignoredClasses.Contains(className)) return;

        // 2) Pointer dedup: 同 gsid 短窗口内重复 → 合并为一次
        if (gsid == _lastGsid
            && (DateTime.Now - _lastTime).TotalMilliseconds < PointerDedupWindowMs)
            return;

        _lastGsid = gsid;
        _lastTime = DateTime.Now;

        // 2.5) 双触发合并：不同 gsid 但同文本 100ms 内（游戏一次按键触发多次聚焦，
        //      如修行页"神通 奇术"的 Left/Right 双图标）→ 只播报一次
        if (string.Equals(text, _lastSpeakText, StringComparison.Ordinal)
            && (DateTime.Now - _lastTime).TotalMilliseconds < 100)
            return;

        // 3) 重复抑制: 同控件同文本 → 焦点未真正变化，不重复朗读。
        //    滑块等不参与焦点导航的界面中，旧控件会被反复"聚焦"；
        //    只有当焦点真正移到其他控件（或文本变化）后，才允许重新朗读。
        if (gsid == _lastSpeakGsid
            && string.Equals(text, _lastSpeakText, StringComparison.Ordinal))
        {
            A11yLog.Debug($"[UI.Focus] 抑制重复 {className}#{gsid}: {text}");

            // 焦点被"卡住"：疑似处于滑块界面（滑块不抢焦点）→ 通知检测器
            SliderPageDetector.NotifyFocusSuppressed();
            return;
        }

        // 焦点正常移动 → 通知检测器复位
        SliderPageDetector.NotifyFocusNormal();

        _lastSpeakGsid = gsid;
        _lastSpeakText = text;

        OnFocusOutput?.Invoke(gsid, className, text);
    }
}
