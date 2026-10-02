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
    static DateTime _lastSpeakTime;   // 真正播报时刻（双触发合并的时间基准，2026-08-09 修复：原误用 _lastTime 致同文本永远被吞）
    static bool _initialized;   // 热重载防重复订阅
    static bool _dead;          // Stop() 置真：补丁即使还挂着也不再往下走（2026-09-30）

    public static void Init()
    {
        if (_initialized) return;
        _initialized = true;
        _dead = false;          // 发布模式程序集复用：DeInit 后再 Init 必须重新武装
        UIFocusTracker.OnFocusEnter += Enqueue;
    }

    /// <summary>热重载/卸载（2026-09-30 新增）：退订焦点事件入口，旧程序集这条链彻底断掉。
    /// 与 <see cref="UIFocusSpeaker.Stop"/> 同源同因（热重载后旧副本和本副本一起念同一个
    /// 按钮名 → 用户听到"每个选项两遍"），理由与两道防线详见那边的注释。</summary>
    public static void Stop()
    {
        _dead = true;
        try { UIFocusTracker.OnFocusEnter -= Enqueue; } catch { }
        _initialized = false;
    }

    static void Enqueue(int gsid, string className, string? text)
    {
        if (_dead) return;
        // 修行页朗读诊断（临时 2026-10-03，由来见 TalentFocusDiag；验证完连同那个类一起撤）
        bool diag = TalentFocusDiag.Armed(className);
        if (diag) TalentFocusDiag.Note("进入", gsid, className, text);
        // 0) 背包分类切换检测：必须始终执行（RB 切页签时更新 CurrentTab；
        //    若被静默守卫吞掉，属性菜单的自动关闭判定会失效——2026-08-10 修复）
        bool bagEat = BagTabAnnouncer.NotifyFocusEnter(className);
        if (bagEat)
        {
            TalentEntryDedup.Reset();   // 分类切换 → 修行页入口循环去重复位（2026-08-10）
            if (diag) TalentFocusDiag.Note("静默:分类切换", gsid, className, text);
            return;
        }

        // 0.1) 行囊二级分类切换吞首格子（2026-09 修复：切"药品"分类时，首格"避凶药"
        //      聚焦播报会 interrupt 截断刚播的分类名 → 吞掉首个物品格子）
        if (BagSubTabAnnouncer.NotifyFocusEnter(className))
        {
            if (diag) TalentFocusDiag.Note("静默:二级分类切换", gsid, className, text);
            return;
        }

        // 0.5) 玩家属性菜单打开期间：除分类切换外，游戏焦点播报全部静默
        //      （上下键翻属性时游戏焦点同步移动，不静默会双重播报；菜单关闭即恢复）
        if (PlayerAttrMenu.IsOpen)
        {
            if (diag) TalentFocusDiag.Note("静默:属性菜单打开", gsid, className, text);
            return;
        }

        // 1) 无意义控件过滤（2026-08-10 起分类检测在 0 步先行执行——RB 切页签需即时更新
        //    CurrentTab；代价是按键提示图标聚焦可能触发分类复位，由 BagTabAnnouncer 的
        //    "仅离开全部背包页才复位"兜底（2026-08-11 修复））
        if (_ignoredClasses.Contains(className))
        {
            if (diag) TalentFocusDiag.Note("静默:无意义控件", gsid, className, text);
            return;
        }

        // 1.5) 商店商品格子（2026-08-16）：BI_InventoryItem_Shop_C 聚焦事件会提取商品名
        //      （无价格），与 ShopAnnouncer 轮询播报"名字+价格"重复 → 盲人听到名字两遍。
        //      商店播报由 ShopAnnouncer 轮询统一负责（含价格），聚焦链路跳过该格子防双播。
        if (className.StartsWith("BI_InventoryItem_Shop", StringComparison.Ordinal))
        {
            A11yLog.Debug($"[UI.Focus] 商店商品格子跳过（由 ShopAnnouncer 轮询负责）: {className}");
            if (diag) TalentFocusDiag.Note("静默:商店格子", gsid, className, text);
            return;
        }

        // 2) 修行页入口循环去重：同入口双焦点位循环聚焦（提取文本相同）→ 静默（2026-08-10）
        if (TalentEntryDedup.ShouldEat(className, text))
        {
            if (diag) TalentFocusDiag.Note("静默:修行入口同文本", gsid, className, text);
            return;
        }

        // 2) Pointer dedup: 同 gsid 短窗口内重复 → 合并为一次
        if (gsid == _lastGsid
            && (DateTime.Now - _lastTime).TotalMilliseconds < PointerDedupWindowMs)
        {
            if (diag) TalentFocusDiag.Note("静默:同gsid短窗", gsid, className, text);
            return;
        }

        _lastGsid = gsid;
        _lastTime = DateTime.Now;

        // 2.5) 双触发合并：不同 gsid 但同文本 100ms 内（游戏一次按键触发多次聚焦，
        //      如修行页"神通 奇术"的 Left/Right 双图标）→ 只播报一次。
        //      时间基准 = 上次真正播报的时刻（修复：原用 _lastTime 恒为 0ms，同文本永远被吞）
        if (string.Equals(text, _lastSpeakText, StringComparison.Ordinal)
            && (DateTime.Now - _lastSpeakTime).TotalMilliseconds < 100)
        {
            if (diag) TalentFocusDiag.Note("静默:同文本100ms", gsid, className, text);
            return;
        }

        // 3) 重复抑制: 同控件同文本 → 焦点未真正变化，不重复朗读。
        //    滑块等不参与焦点导航的界面中，旧控件会被反复"聚焦"；
        //    只有当焦点真正移到其他控件（或文本变化）后，才允许重新朗读。
        if (gsid == _lastSpeakGsid
            && string.Equals(text, _lastSpeakText, StringComparison.Ordinal))
        {
            A11yLog.Debug($"[UI.Focus] 抑制重复 {className}#{gsid}: {text}");

            // 确认弹窗按钮（2026-09-30）：这一条是"确认弹窗第二次出现却一声不吭"的头号嫌疑——
            // 控件 GSID 是框架稳定 id（同一按钮每回都是它），题面又是同一句时，这里会把整句吃掉。
            // ConfirmSpeaker 已改成页面级直读 DSConfirm，不再受这条影响；留一行 Info 作证据。
            if (className.StartsWith("BI_ReconfirmBtn", StringComparison.Ordinal))
                A11yLog.Info($"[Confirm] 焦点链路被去重吃掉（同控件同文本）: {className}#{gsid} 文本={text}");

            if (diag) TalentFocusDiag.Note("静默:同控件同文本", gsid, className, text);

            // 焦点被"卡住"：疑似处于滑块界面（滑块不抢焦点）→ 通知检测器
            SliderPageDetector.NotifyFocusSuppressed();
            return;
        }

        // 焦点正常移动 → 通知检测器复位
        SliderPageDetector.NotifyFocusNormal();

        _lastSpeakGsid = gsid;
        _lastSpeakText = text;
        _lastSpeakTime = DateTime.Now;

        if (diag) TalentFocusDiag.Note("播报", gsid, className, text);
        OnFocusOutput?.Invoke(gsid, className, text);
    }
}
