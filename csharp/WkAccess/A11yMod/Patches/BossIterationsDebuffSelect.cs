using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 连战禁制「勾选/取消」事件钩子（2026-09-20，事件驱动，不轮询）。
///
/// 反编译实锤（UIBossIterationsMain.OnUIPageConstructImpl + GenABossIterationsMain）：
///   条目的 `GetBUIButton().OnGSButtonActived` / `OnGSButtonLockActived`
///     → `CrossData.UpdateBossIterationsDebuffList(ChangeReason.UiClick, Desc.Id)`
///     → `GSUIBiList.OnAdd/OnRemove` → 页面私有方法 `OnAddDebuffList` / `OnRemoveDebuffList`
/// 页面打开时回填上次已选禁制走 `ChangeReason.UiInit`（同一对方法）→ 必须过滤，否则进页面刷一串。
/// 播报在 A11yMod 之外（BossIterationsDebuffAnnouncer），本文件只做转发，保持分层。
///
/// 为什么不用焦点事件兜这一下：焦点只覆盖"光标移到某项"，原地按 A 勾选没有焦点变化。
/// </summary>
[HarmonyPatch(typeof(UIBossIterationsMain), "OnAddDebuffList")]
static class H_BossIterationsDebuffAdd
{
    static void Postfix(b1.ChangeReason Reason, int DebuffID)
    {
        if (Reason != b1.ChangeReason.UiClick) return;   // UiInit=页面初始化回填，不播
        BossIterationsDebuffAnnouncer.NotifySelected(DebuffID, selected: true);
    }
}

/// <summary>连战禁制取消勾选（同上，Remove 侧）。</summary>
[HarmonyPatch(typeof(UIBossIterationsMain), "OnRemoveDebuffList")]
static class H_BossIterationsDebuffRemove
{
    static void Postfix(b1.ChangeReason Reason, int DebuffID)
    {
        if (Reason != b1.ChangeReason.UiClick) return;
        BossIterationsDebuffAnnouncer.NotifySelected(DebuffID, selected: false);
    }
}
