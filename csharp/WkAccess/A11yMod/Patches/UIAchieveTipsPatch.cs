using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 成就提示**页面**的钩子（2026-11-03 新增，2026-11-04 从主路降为"离线兜底"）。
///
/// <para><b>先看这个</b>：页 69 只在"没接平台 / 纯离线"时才会弹
/// （<c>GSG.OnAchievementCompleted</c> 里的 <c>if (OnlineSubsystemType == Null) ShowAchievementUI(id)</c>），
/// Steam 在线时根本不开，所以这条在 Steam 上是死路——2026-11-03 夜里整场页 69 一次没激活就是它。
/// 成就播报的**主路**现在挂"完成"那一拍，见 <c>AchievementListenerPatch</c>。</para>
///
/// <para><b>这条留着干什么</b>：离线/无平台环境里页 69 会真弹，那时"念的和屏幕上的同一条"；
/// 和主路共用"念过的 id"记账，同一条不会念两遍。</para>
///
/// <para><b>首选</b>：<c>VIAchieveTips.UpdateContent(int AchievementID)</c> 后置。
/// 它是队列换条的<b>唯一</b>入口（<c>DoShowIn → UpdateContent() → UpdateContent(list[0])</c>），
/// 后置跑完时 <c>TxtAchievement</c> 刚好写完。</para>
///
/// <para><b>兜底</b>：<c>UIAchieveTips.OnAchievementIDChange(ChangeReason, int, int)</c> 后置
/// （拿到同一个 id）。它比画面早（加载画面里解锁时提示会推迟），所以只在首选挂不上时才挂，
/// 且要过滤 <c>UiInit</c>（页面初始化回填不播）。</para>
///
/// <para>两个目标都是游戏程序集里的 public 类，可以 typeof；挂法照 <c>ChapterAwardPatch</c>
/// （自己 try/catch，挂不上只写一行警告）。</para>
/// </summary>
internal static class UIAchieveTipsPatch
{
    public static void Apply(Harmony harmony)
    {
        if (HookShown(harmony)) return;
        HookUnlockFallback(harmony);
    }

    // ── 首选：这一条开始展示 ────────────────────────────────────────────────

    static bool HookShown(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(VIAchieveTips), "UpdateContent", new[] { typeof(int) });
            if (target == null)
            {
                A11yLog.Warning("[成就] 找不到 VIAchieveTips.UpdateContent(int)，改挂解锁兜底");
                return false;
            }
            var postfix = AccessTools.Method(typeof(UIAchieveTipsPatch), nameof(H_Shown));
            if (postfix == null) return false;
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[成就] ✅ 已挂 VIAchieveTips.UpdateContent（这一条开始展示）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[成就] 挂展示钩子异常: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary><c>__0</c> = 正在展示的成就 id。</summary>
    static void H_Shown(int __0)
    {
        try { AchievementAnnouncer.NotifyShown(__0); }
        catch (Exception ex) { A11yLog.Warning($"[成就] 展示后置异常: {ex.Message}"); }
    }

    // ── 兜底：解锁那一拍（比画面早）──────────────────────────────────────────

    static void HookUnlockFallback(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(UIAchieveTips), "OnAchievementIDChange",
                new[] { typeof(b1.ChangeReason), typeof(int), typeof(int) });
            if (target == null)
            {
                A11yLog.Warning("[成就] 兜底 OnAchievementIDChange 也找不到 —— 成就播报整条不可用");
                return;
            }
            var postfix = AccessTools.Method(typeof(UIAchieveTipsPatch), nameof(H_Unlocked));
            if (postfix == null) return;
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[成就] ✅ 已挂 UIAchieveTips.OnAchievementIDChange（兜底：可能比画面早）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[成就] 挂兜底钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary><c>__0</c> = 变化原因，<c>__2</c> = 新的成就 id。</summary>
    static void H_Unlocked(b1.ChangeReason __0, int __2)
    {
        try
        {
            if (__0 == b1.ChangeReason.UiInit) return;   // 页面初始化回填，不念
            AchievementAnnouncer.NotifyUnlocked(__2);
        }
        catch (Exception ex) { A11yLog.Warning($"[成就] 兜底后置异常: {ex.Message}"); }
    }
}
