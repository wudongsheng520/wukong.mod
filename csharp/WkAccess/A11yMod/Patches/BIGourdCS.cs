using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 葫芦控件（<c>BI_GourdCS</c>）的构造/销毁钩子（2026-10-10 建，2026-10-12 改用途）：
/// 喝葫芦播报靠游戏自己的属性通知（饮数 = <c>BloodBottomNum</c>，判据见
/// <c>b1.UI\BI_GourdCS.cs:169</c> 的 <c>186 == AttrId</c>）。
///
/// <para><b>为什么还留着这两个钩子，而不是去订控件手里的容器</b>：控件手上的那个
/// <c>AttrContainer</c>（<c>b1.UI\BI_GourdCS.cs:50</c> 从 <c>B1GSUIActorMgr</c> 取
/// <c>GetBattleData&lt;DS_IBUC_AttrContainer&gt;(B1ActorTag.CurPlayerActor)</c>）实机上订了不响——
/// 六个会话的日志里那条回调一次都没来过（详见 <c>PopupSpeaker</c> 里那段注释）；
/// 而<b>玩家 pawn 的属性容器</b>（锁血订的那条）实机证到会响。两个钩子现在只当"时机"用：
/// 控件构造 = 战斗 HUD 刚重建、玩家本体就在手边，此刻让播报侧去订 pawn 的容器；
/// 控件销毁 = 退订。</para>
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
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Gourd] 挂 BI_GourdCS.{targetName} 异常（钩子「{label}」降级为不挂）: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>控件构造完（战斗 HUD 刚重建、玩家本体在手边）→ 让播报侧去订玩家属性容器。</summary>
    static void H_Construct()
    {
        try { PopupSpeaker.HookGourdContainer(); }
        catch (Exception ex) { A11yLog.Warning($"[Gourd] 订葫芦属性异常: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>控件销毁 → 退订（幂等；换 pawn / 重进战斗 HUD 时会重建控件）。</summary>
    static void H_Destruct() => PopupSpeaker.UnhookGourdContainer();
}
