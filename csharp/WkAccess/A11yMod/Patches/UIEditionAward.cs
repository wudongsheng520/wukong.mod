using CommB1;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 版本谢礼页（<c>UIEditionAward</c>）的**事件钩子**（2026-10-08 五改：把 120ms 轮询换成游戏自己的回调）。
///
/// <para><b>为什么能这么做（反编译 <c>B1UI_GSE.Script.dll</c> 的
/// <c>B1UI.GSUI/UIEditionAward.cs</c> 实锤）</b>：格子"选中变了"这个事件游戏本来就有——
/// <c>OnUIPageConstructImpl</c>（:30）里
/// <c>BindValueToCustom(DataStore.ItemPanelDS.InnerActiveItem, OnChangeActiveItem)</c>（:41），
/// 所以格子焦点/选中变化 → <c>InnerActiveItem</c>（<c>GSUIBiProp.SetValue</c> 只在真变了时回调，
/// 见 <c>b1/GSUIBiProp.cs:20</c>）→ <c>OnChangeActiveItem(ChangeReason, DSRoleItem, DSRoleItem)</c>
/// （:68），并且它在这一句里就把详情面板 <c>TxtItemName</c>(TxtItemNameRuby)/<c>TxtTips</c> 写好了。</para>
///
/// <para>所以 postfix 里读面板，读到的必然就是刚选中的那一件——与旧轮询读的是同一处文本，
/// 但不再有 120ms 延迟。页面存亡：构造用 <c>UIEditionAward.OnUIPageConstructImpl</c>；
/// 销毁因为 <c>UIEditionAward</c> **没有**覆写 <c>OnUIPageDestructImpl</c>，所以挂框架基类
/// <c>GSUIPage.OnUIPageDestruct()</c>（所有页面共用的那条私有收尾，<c>GSUIPage.cs:426</c>），
/// 在 postfix 里用 <c>is UIEditionAward</c> 过滤——只有谢礼页会走到我们的处理，其余页面白过一眼类型。
/// 这一页现在**零定时器**。</para>
///
/// <para><b>为什么按名字挂、每条自己 try/catch</b>：属性式 <c>[HarmonyPatch]</c> 补丁全在
/// <c>ModMain</c> 那一次 <c>PatchAll()</c> 里一起挂，任何一个目标找不到都会抛出去，连累后面所有补丁。
/// 这里照 <see cref="QuickItemSelectPatch"/>/<see cref="ChapterAwardPatch"/> 那套：每条自己 try/catch，
/// 挂不上只写一行警告、游戏里一切照旧。补丁按固定 owner id 挂，热重载时被现成的
/// <c>UnpatchAll(HarmonyId)</c> 摘干净，不会念两遍。</para>
/// </summary>
internal static class EditionAwardPatch
{
    /// <summary>三条钩子是否都挂上了（有没挂上的 → 日志里写明是哪条）。</summary>
    public static bool Mounted { get; private set; }

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用，与该批手工补丁同批）。</summary>
    public static void Apply(Harmony harmony)
    {
        bool ok = true;
        ok &= Hook(harmony, typeof(UIEditionAward), "OnUIPageConstructImpl", null, nameof(H_Construct), "页面构造");
        ok &= Hook(harmony, typeof(UIEditionAward), "OnChangeActiveItem", null, nameof(H_ActiveItem), "格子选中变化");
        ok &= Hook(harmony, typeof(GSUIPage), "OnUIPageDestruct", null, nameof(H_Destruct), "页面销毁（基类，带类型过滤）");
        Mounted = ok;
        A11yLog.Info(ok
            ? "[EditionAward] ✅ 事件钩子全挂上：格子选中／构造／销毁（本页零定时器，不再轮询）"
            : "[EditionAward] ⚠ 有事件钩子没挂上（见上面各行）→ 本页**没有轮询兜底**（按用户要求已全删），"
              + "格子不会念；把上面几行日志发我补挂点");
    }

    static bool Hook(Harmony harmony, Type targetType, string targetName, Type[]? argTypes,
                     string hookName, string label)
    {
        try
        {
            var target = argTypes == null
                ? AccessTools.Method(targetType, targetName)
                : AccessTools.Method(targetType, targetName, argTypes);
            if (target == null)
            {
                A11yLog.Warning($"[EditionAward] 找不到 {targetType.Name}.{targetName}，钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(EditionAwardPatch), hookName);
            if (postfix == null)
            {
                A11yLog.Warning($"[EditionAward] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[EditionAward] ✅ 已挂：{targetType.Name}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[EditionAward] 挂 {targetType.Name}.{targetName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    // ── 三个 postfix：只做转发，播报逻辑全在 EditionAwardSpeaker（保持分层）──

    /// <summary>页面构造完成（DataStore 与详情面板控件刚建好）。</summary>
    static void H_Construct(UIEditionAward __instance) => EditionAwardSpeaker.NotifyPageBuilt(__instance);

    /// <summary>格子选中变化。第三个参数 <c>NewValue</c> 按位置取（<c>__2</c>＝方法第 3 个入参），
    /// 不依赖参数名。</summary>
    static void H_ActiveItem(UIEditionAward __instance, DSRoleItem __2)
        => EditionAwardSpeaker.NotifyActiveItemChanged(__instance, __2);

    /// <summary>框架基类的页面销毁收尾（所有页面共用）→ 过滤出谢礼页。</summary>
    static void H_Destruct(GSUIPage __instance)
    {
        if (__instance is UIEditionAward page) EditionAwardSpeaker.NotifyPageTornDown(page);
    }
}
