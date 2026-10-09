using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 葫芦控件（<c>BI_GourdCS</c>）的属性通知钩子（2026-10-10 性能改造 §四.6·6.1(2)）：
/// 喝葫芦播报原来靠 200ms 轮询读 <c>BloodBottomNum</c> 猜"喝没喝"，现在改成游戏自己那条通知。
///
/// <para><b>游戏自己就是这么用的</b>（反编译实锤 <c>b1.UI\BI_GourdCS.cs</c>）：
/// <c>:37 OnUIConstruct</c> 里 <c>:42-43</c>
/// <c>AttrContainer = B1GSUIActorMgr.Get(this).GetBattleData&lt;DS_IBUC_AttrContainer&gt;(B1ActorTag.CurPlayerActor)</c>、
/// <c>:50 NumBindIdx = AttrContainer.BindFloatAttrsOnSetIdxValue(OnBindOnSetIdxValueChange)</c>，
/// 回调 <c>:167-177</c> 里 <c>186 == AttrId</c> 就是饮数；<c>:183 OnUIDestruct</c> 里
/// <c>:188 UnBindFloatAttrsOnSetIdxValue(NumBindIdx, …)</c> 解除。
/// 通知本身声明在 <c>b1.UI\DS_IBUC_AttrContainer.cs:25</c>、解除 <c>:40</c>。</para>
///
/// <para>容器只能从 UI 侧拿（它的构造要一个 <c>AActor</c>，且 Mod 里没有 <c>B1GSUIActorMgr</c> 的
/// widget 上下文）→ 所以挂在控件构造上：后置里反射取它的私有 <c>AttrContainer</c> 字段，
/// 交给 <see cref="PopupSpeaker.HookGourdContainer"/> 订；控件销毁时退订
/// （<c>PopupSpeaker.ResetGourdBaseline</c> 那条路也会退，换 pawn 时不会订在死对象上）。</para>
///
/// <para><c>BI_GourdCS</c> 是 public 类 → 直接用 <c>typeof</c>。挂法照 <see cref="WeaponBuildPatch"/>：
/// 自己 try/catch，挂不上只写一行警告（本项无兜底）。</para>
/// </summary>
internal static class BIGourdPatch
{
    // 2026-10-11 清理：这里原来有一个 public static bool Mounted，全仓没人读（挂没挂看下面那行日志），已删。

    public static void Apply(Harmony harmony)
    {
        bool ok = Hook(harmony, "OnUIConstruct", nameof(H_Construct), "控件构造");
        ok &= Hook(harmony, "OnUIDestruct", nameof(H_Destruct), "控件销毁");
        A11yLog.Info(ok
            ? "[Gourd] ✅ 已挂 BI_GourdCS 构造/销毁（订游戏自己的属性通知，喝葫芦不再轮询）"
            : "[Gourd] ⚠ 有钩子没挂上 → 喝葫芦不会播（本项无兜底）；把上面几行日志发我");
    }

    static bool Hook(Harmony harmony, string targetName, string hookName, string label)
    {
        try
        {
            var target = AccessTools.Method(typeof(BI_GourdCS), targetName);
            if (target == null) { A11yLog.Warning($"[Gourd] 找不到 BI_GourdCS.{targetName}，钩子「{label}」未挂"); return false; }
            var postfix = AccessTools.Method(typeof(BIGourdPatch), hookName);
            if (postfix == null) { A11yLog.Warning($"[Gourd] 找不到自身 {hookName}，钩子「{label}」未挂"); return false; }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[Gourd] ✅ 已挂：BI_GourdCS.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Gourd] 挂 BI_GourdCS.{targetName} 异常（钩子「{label}」降级为不挂）: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>控件构造完（游戏刚把 AttrContainer 拿好）→ 取它的容器交给我们订。</summary>
    static void H_Construct(BI_GourdCS __instance)
    {
        try
        {
            var container = AccessTools.Field(__instance.GetType(), "AttrContainer")?.GetValue(__instance) as DS_IBUC_AttrContainer;
            PopupSpeaker.HookGourdContainer(container);
        }
        catch (Exception ex) { A11yLog.Warning($"[Gourd] 取 AttrContainer 异常: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>控件销毁 → 退订（幂等；换 pawn / 重进战斗 HUD 时会重建控件）。</summary>
    static void H_Destruct() => PopupSpeaker.UnhookGourdContainer();
}
