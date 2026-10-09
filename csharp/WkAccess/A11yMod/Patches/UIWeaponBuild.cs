using CommB1;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 兵器铸造页（<c>UIWeaponBuild</c>，页 46 兵器铸造 / 47 角色兵器铸造）的**事件钩子**
/// （2026-10-08 六改：把 100ms 轮询换成游戏自己的回调）。
///
/// <para><b>为什么能这么做（反编译 <c>B1UI_GSE.Script.dll</c> 的
/// <c>B1UI.GSUI/UIWeaponBuild.cs</c> 实锤）</b>：这一页本来就把"选中件变了"绑好了——
/// <c>OnUIPageConstructImpl</c>（:128 那一批绑定就在它里面）里
/// <c>BindValueToCustom(DataStore.EquipDetailCompare.SelectEquipDetail.ItemId, OnChangeSelectDetailEquipItemId)</c>（:132）
/// ＝**右侧选中件变了**（列表跳格子、武器树挪光标都会走），
/// <c>DataStore.WeaponBuildPageType → OnChangeWeaponBuildPageType</c>（:130）＝**列表↔武器树切换**。</para>
///
/// <para><b>为什么不挂 <c>SelectEquipDetail.Uid</c> 那个回调</b>（反编译逐行核对过）：
/// 选中件的两次写入都在同一个延迟刷里、且顺序固定——
/// <c>UIWeaponBuild.SetSelectedItem</c>（:585）先 <c>SetSelectedUid</c>（:595）再
/// <c>SetSelectedId</c>（:596），而 <c>DSDetailBase.SetItemId</c>（:289）与 <c>SetUid</c> 都是
/// <c>DelayUpdateDetail.Start(...)</c> 排进同一个队列（FIFO）。也就是说 **Uid 回调先响、
/// 那一刻 <c>ItemId</c> 还是上一件**，在它里面读面板会念出上一件的名字（重影）。
/// 只挂后响的 ItemId 回调，读到的才是刷完的最终值——与旧轮询"每 100ms 采一次稳态"同一个结果。</para>
///
/// <para>Uid/ItemId 都换了但武器 ID 没变（相邻两格同一把武器）时不出声——
/// 旧轮询比的就是这个 ID，口径逐字一致。</para>
///
/// <para>页面销毁不挂钩子：这一页离开后，别的页面激活那一下 <c>SceneMonitor.OnEvtUIActived</c>
/// 会走到 <c>WeaponBuildAnnouncer.NotifyPageActivated</c> 的收摊分支（<c>StopListening</c>），
/// 而事件本身出了这一页就不会再有（挂基类的销毁收尾没必要）。原来这里还写着"与 2 秒兜底 <c>Poll()</c>
/// 会收摊"——那支轮询已于 2026-10-10 §四.6·6.5 删除。</para>
///
/// <para><b>为什么按名字挂、每条自己 try/catch</b>：属性式 <c>[HarmonyPatch]</c> 补丁全在
/// <c>ModMain</c> 那一次 <c>PatchAll()</c> 里一起挂，任何一个目标找不到都会抛出去，连累后面所有
/// 补丁。这里照 <see cref="ChapterAwardPatch"/>/<see cref="BossRushSettlementPatch"/> 那套：
/// 每条自己 try/catch，挂不上只写一行警告、游戏里一切照旧。补丁按固定 owner id 挂，
/// 热重载时被现成的 <c>UnpatchAll(HarmonyId)</c> 摘干净，不会念两遍。</para>
/// </summary>
internal static class WeaponBuildPatch
{
    // 2026-10-11 清理：这里原来有一个 public static bool Mounted（"三条钩子是否都挂上了"），
    // 全仓没有任何一处读它——挂没挂全靠下面那行日志说，已删。

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        bool ok = true;
        ok &= Hook(harmony, "OnUIPageConstructImpl", nameof(H_Construct), "页面构造");
        ok &= Hook(harmony, "OnChangeSelectDetailEquipItemId", nameof(H_SelectChanged), "右侧选中件变化");
        ok &= Hook(harmony, "OnChangeWeaponBuildPageType", nameof(H_PageTypeChanged), "列表↔武器树切换");
        A11yLog.Info(ok
            ? "[WeaponBuild] ✅ 事件钩子全挂上：选中件／视图切换／构造（本页零定时器，不再轮询）"
            : "[WeaponBuild] ⚠ 有事件钩子没挂上（见上面各行）→ 本页已无轮询兜底，"
              + "对应那部分不会念；把上面几行日志发我补挂点");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var target = AccessTools.Method(typeof(UIWeaponBuild), targetName);
            if (target == null)
            {
                A11yLog.Warning($"[WeaponBuild] 找不到 UIWeaponBuild.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(WeaponBuildPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[WeaponBuild] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[WeaponBuild] ✅ 已挂：UIWeaponBuild.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[WeaponBuild] 挂 UIWeaponBuild.{targetName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    // ── 三个 postfix：只做转发，播报逻辑全在 WeaponBuildAnnouncer（保持分层）──

    /// <summary>页面构造完成（DataStore 与那一批绑定刚建好）→ 取基线，不播页名。</summary>
    static void H_Construct(UIWeaponBuild __instance) => WeaponBuildAnnouncer.NotifyPageBuilt(__instance);

    /// <summary>右侧选中件变了（<c>SelectEquipDetail.ItemId</c>，同一延迟刷里最后写入的那个）。</summary>
    static void H_SelectChanged(UIWeaponBuild __instance) => WeaponBuildAnnouncer.NotifySelectionChanged(__instance);

    /// <summary>列表↔武器树切换。</summary>
    static void H_PageTypeChanged(UIWeaponBuild __instance) => WeaponBuildAnnouncer.NotifyPageTypeChanged(__instance);
}
