using CommB1;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 通关结算页（<c>UIChapterAward</c>）的**事件钩子**（2026-10-08 三改：把轮询换成游戏自己的回调）。
///
/// <para><b>为什么能这么做（反编译 <c>B1UI_GSE.Script.dll</c> 的
/// <c>B1UI.GSUI/UIChapterAward.cs</c> 实锤）</b>：奖励格子的焦点链路本来就是游戏自己带的——
/// 格子按钮 <c>OnGSButtonFocused</c> → <c>GenAChapterAward.SetFocusItem(DSRoleItem, ...)</c>
/// → 写 <c>DataStore.FocusItem</c>（<c>GSUIBiProp.SetValue</c> **只在真变了**时才回调，
/// 见 <c>b1/GSUIBiProp.cs:20</c>）→ <c>OnChangeFocusItem</c>
/// → <c>UIChapterAward.SetFocusItem(DSRoleItem)</c>（<c>UIChapterAward.cs:308</c>）
/// → 写详情面板 <c>TxtItemName/TxtItemQuality/TxtItemDetail</c>。</para>
///
/// <para>所以只需要挂这一个方法就是"格子焦点事件"，而且它是**写面板那一下**，postfix 里读面板
/// 一定读到的就是刚聚焦的那件。翻页另有 <c>OnSwitchPage(int)</c>（<c>UIChapterAward.cs:333</c>，
/// <c>case 3</c>＝奖励页、<c>case 4</c>＝结束页），页面存亡有
/// <c>OnUIPageConstructImpl/OnUIPageDestructImpl</c>。四条一起，这一页自己不建任何定时器
/// （"页面在不在栈顶"仍由 <c>ChapterAwardAnnouncer.Poll</c> 兜——该页实测不发 <c>Evt_UIActived</c>，
/// 那支 2 秒后备表里的入口必须留）。</para>
///
/// <para><b>为什么按名字挂、不用 <c>[HarmonyPatch]</c> 属性走 PatchAll</b>：属性式补丁全在
/// <c>ModMain</c> 那一次 <c>PatchAll()</c> 里一起挂，任何一个目标找不到都会抛出去，连累后面所有
/// 补丁。这里照 <c>QuickItemSelectPatch</c>/<c>CloudMoveGate</c> 那套：每条自己 try/catch，
/// 挂不上只写一行警告、游戏里一切照旧。补丁按固定 owner id 挂，热重载时被现成的
/// <c>UnpatchAll(HarmonyId)</c> 摘干净，不会念两遍。</para>
/// </summary>
internal static class ChapterAwardPatch
{
    // 2026-10-11 清理：这里原来有一个 public static bool Mounted（"四条钩子是否都挂上了"），
    // 全仓没人读（挂没挂看下面那行日志），已删。

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用，与 QuickItemSelectPatch 同批）。</summary>
    public static void Apply(Harmony harmony)
    {
        bool ok = true;
        ok &= Hook(harmony, "OnUIPageConstructImpl", null, nameof(H_Construct), "页面构造");
        ok &= Hook(harmony, "OnUIPageDestructImpl", null, nameof(H_Destruct), "页面销毁");
        ok &= Hook(harmony, "OnSwitchPage", new[] { typeof(int) }, nameof(H_SwitchPage), "翻页");
        ok &= Hook(harmony, "SetFocusItem", new[] { typeof(DSRoleItem) }, nameof(H_FocusItem), "奖励格子焦点");
        A11yLog.Info(ok
            ? "[通关结算] ✅ 事件钩子全挂上：格子焦点／翻页／构造／销毁（本页不自建定时器）"
            : "[通关结算] ⚠ 有事件钩子没挂上（见上面各行），对应那部分不播报（游戏里其余照旧）");
    }

    static bool Hook(Harmony harmony, string targetName, Type[]? argTypes, string hookName, string label)
    {
        try
        {
            var target = argTypes == null
                ? AccessTools.Method(typeof(UIChapterAward), targetName)
                : AccessTools.Method(typeof(UIChapterAward), targetName, argTypes);
            if (target == null)
            {
                A11yLog.Warning($"[通关结算] 找不到 UIChapterAward.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(ChapterAwardPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[通关结算] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[通关结算] ✅ 已挂：UIChapterAward.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[通关结算] 挂 UIChapterAward.{targetName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    // ── 四个 postfix：只做转发，播报逻辑全在 ChapterAwardAnnouncer（保持分层）──

    /// <summary>页面构造完成（游戏 <c>OnUIPageConstructImpl</c> 里刚建好 DataStore 与控件）。</summary>
    static void H_Construct(UIChapterAward __instance) => ChapterAwardAnnouncer.NotifyPageBuilt(__instance);

    /// <summary>页面销毁（离开结算流程）。</summary>
    static void H_Destruct(UIChapterAward __instance) => ChapterAwardAnnouncer.NotifyPageTornDown(__instance);

    /// <summary>翻页（0/1 前奏、2 数据页、3 奖励页、4 结束页）。</summary>
    static void H_SwitchPage(UIChapterAward __instance, int PageIdx)
        => ChapterAwardAnnouncer.NotifyPageSwitched(__instance, PageIdx);

    /// <summary>奖励格子焦点变了（面板文本刚写进去，postfix 里读到的就是这一件）。</summary>
    static void H_FocusItem(UIChapterAward __instance) => ChapterAwardAnnouncer.NotifyFocusChanged(__instance);
}
