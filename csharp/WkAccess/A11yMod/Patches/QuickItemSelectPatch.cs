using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 「当前选中丹药格」事件钩子（2026-10-06 用户需求 J，事件驱动，不轮询）。
///
/// <para><b>挂在哪</b>：<c>BI_ShortcutItemCS.UpdateGrid(bool IsInit, int OldIdx, int NewIdx)</c>
/// —— HUD 挪选中框的那一下（旧格 <c>SwitchState(IsSelected:false)</c>、新格 <c>true</c>，
/// 顺手写自己那份 <c>SelectIdx</c>）。反编译核过：全游戏只有 <c>VIMShortcutItem.OnSectedChange</c>
/// 会调它，而 <c>OnSectedChange</c> 只有两个来源 —— 控件构造时的 <c>UiInit</c>（本补丁跳过）
/// 与鼠标滚轮换格（<c>VIMShortcutItem.OnSwitchDefaultItem</c>）。
/// 再往上，写"当前选中格"的 <c>BattleLogicSvc.UpdateDefaultShortcutsPosition</c> 也只有那一个调用者
/// —— 所以这个口子只有键盘滚轮能进来，不会混进手柄（手柄十字键是写死的格子号，当场就吃，不经过这里）
/// 也不会混进"物品数量变了刷新 HUD"那种刷新（那种走的是 <c>UpdateItemDesc/UpdateContent</c>，不是 UpdateGrid）。</para>
///
/// <para><b>为什么按名字挂、不用 <c>[HarmonyPatch]</c> 属性走 PatchAll</b>：
/// 属性式补丁全在 ModMain 那一次 <c>PatchAll()</c> 里一起挂，任何一个目标找不到都会抛出去，
/// 一旦抛了就轮到 Init 后半段（其他 <c>Apply</c> 全在它后面）全都不跑。这里照
/// <c>CloudMoveGate</c>/<c>SoundHintSpeaker</c> 那套：自己 try/catch 挂、挂不上只写一行警告，
/// 游戏里一切照旧，也不连累别的补丁。补丁按固定 owner id 挂，热重载时被现成的
/// <c>UnpatchAll(HarmonyId)</c> 摘干净，不会念两遍。</para>
///
/// <para><b>只做转发</b>：闸门、取名字、出声都在 <see cref="QuickItemSelectAnnouncer"/>（保持分层，
/// 与连战禁制那个补丁同一个写法）。</para>
/// </summary>
internal static class QuickItemSelectPatch
{
    const string TargetType = "BI_ShortcutItemCS";
    const string TargetMethod = "UpdateGrid";

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用，与 CloudMoveGate/SoundHintSpeaker 同批）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(BI_ShortcutItemCS), TargetMethod,
                new[] { typeof(bool), typeof(int), typeof(int) });
            if (target == null)
            {
                A11yLog.Warning($"[快捷丹药] 找不到 {TargetType}.{TargetMethod}，选中格播报未启用（游戏里一切照旧）");
                return;
            }
            var postfix = AccessTools.Method(typeof(QuickItemSelectPatch), nameof(Postfix));
            if (postfix == null)
            {
                A11yLog.Warning("[快捷丹药] 找不到自身 Postfix，选中格播报未启用");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[快捷丹药] ✅ 已挂载：滚轮换格 → 念当前选中格（{TargetType}.{TargetMethod}）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[快捷丹药] 挂载异常（选中格播报未启用）: {ex.Message}");
        }
    }

    /// <summary>HUD 挪完焦点之后。参数名与游戏方法一致（<c>IsInit/OldIdx/NewIdx</c>）。
    /// <c>IsInit=true</c> 是"控件刚建好时把焦点摆到当前格"，不是玩家换格 —— 跳过，
    /// 否则每次进战斗/重载 HUD 都会白念一句（那时念的也不是"玩家刚选的"）。</summary>
    static void Postfix(bool IsInit, int NewIdx)
    {
        try
        {
            if (IsInit) return;
            QuickItemSelectAnnouncer.NotifySelected(NewIdx);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[快捷丹药] 补丁回调异常: {ex.Message}");
        }
    }
}
