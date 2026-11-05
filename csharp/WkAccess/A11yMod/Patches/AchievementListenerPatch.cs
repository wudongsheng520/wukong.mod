using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 成就"完成"那一拍的钩子（2026-11-04 新增，替代原来只看页 69 的挂法）。
///
/// <para><b>为什么不用页 69 了</b>：首版挂 <c>VIAchieveTips.UpdateContent(int)</c>，赌的是
/// "念的和屏幕上弹出的是同一条"。实机复盘（2026-11-03 夜里整场、2026-11-04 查日志）发现：
/// <c>GSG.OnAchievementCompleted</c> 里有一句
/// <c>if (OnlineSubsystemType == Null) ShowAchievementUI(id)</c>——<b>Steam 在线时页 69 根本不开</b>
/// （日志里 <c>Set type:steam</c>，那一晚页 69 一次没激活、<c>[成就]</c> 一次没响）。
/// 而这个游戏平台上的成就提示本来也就是 Steam 自己的提示，C# 这边没有那张屏。</para>
///
/// <para><b>挂在哪</b>：<c>b1.AchievementListener.OnAchievementCompletedStatusChange(ChangeReason, bool, bool)</c>
/// 后置。成就是 <c>PlayerAchievement</c> 在本地算的（已达成条件数 &gt;= 需要条件数 →
/// <c>IsComplete</c> 置真 → <c>IsCompleteBind</c> 的 OnValueChanged 回调由这个 listener 接住，
/// 再往下才发 <c>Player.OnAchievementCompleted</c>）。所以它<b>跟平台无关、跟 UI 无关</b>，
/// 加载画面里解锁也照样响。列表/guid 条件那次（<c>OnAchievementCompletedListAdd</c>）只是一条条件
/// 凑齐、未必整条完成，不能拿来播。</para>
///
/// <para><b>过滤</b>：<c>UiInit</c> 那一次是 <c>IsCompleteBind</c> 初始化回填（读档时把已完成的
/// 成就刷一遍），不播；只认"上一拍没完成 → 这一拍完成"（<c>__1 == false &amp;&amp; __2 == true</c>）。</para>
///
/// <para>目标类在游戏程序集里是 <b>internal</b>（编译期 typeof 不到），所以按全名在运行期找，
/// 挂法照 <c>ChapterCardPatch</c>：自己 try/catch，挂不上只写一行警告。</para>
/// </summary>
internal static class AchievementListenerPatch
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = AccessTools.TypeByName("b1.AchievementListener");
            if (type == null)
            {
                A11yLog.Warning("[成就] 找不到 b1.AchievementListener，完成钩子未挂（离线页钩子仍在）");
                return;
            }
            var target = AccessTools.Method(type, "OnAchievementCompletedStatusChange",
                new[] { typeof(b1.ChangeReason), typeof(bool), typeof(bool) });
            if (target == null)
            {
                A11yLog.Warning("[成就] 找不到 AchievementListener.OnAchievementCompletedStatusChange，完成钩子未挂"
                                + "（离线页钩子仍在）");
                return;
            }
            var postfix = AccessTools.Method(typeof(AchievementListenerPatch), nameof(H_Completed));
            if (postfix == null)
            {
                A11yLog.Warning("[成就] 找不到自身 H_Completed，完成钩子未挂");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[成就] ✅ 已挂 AchievementListener.OnAchievementCompletedStatusChange（成就完成那一拍）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[成就] 挂完成钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary><c>__0</c> = 变化原因，<c>__1</c> = 旧值，<c>__2</c> = 新值。</summary>
    static void H_Completed(object __instance, b1.ChangeReason __0, bool __1, bool __2)
    {
        try
        {
            if (__0 == b1.ChangeReason.UiInit) return;   // 初始化回填（读档时刷已完成的那批）
            if (__1 || !__2) return;                     // 只认"没完成 → 完成"
            int id = ReadAchievementId(__instance);
            if (id > 0) AchievementAnnouncer.NotifyCompleted(id);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[成就] 完成后置异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>listener 实例上那个 <c>public int AchievementId</c>（字段/属性都试）。</summary>
    static int ReadAchievementId(object instance)
    {
        try
        {
            var t = instance.GetType();
            object? v = t.GetField("AchievementId")?.GetValue(instance);
            if (v == null) v = t.GetProperty("AchievementId")?.GetValue(instance);
            return v is int id ? id : 0;
        }
        catch
        {
            return 0;
        }
    }
}
