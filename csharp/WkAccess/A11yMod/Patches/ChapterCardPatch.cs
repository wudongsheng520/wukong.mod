using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 章节卡的钩子（2026-11-03 新增为"兜底"，<b>2026-11-04 起是主路</b>）：
/// 挂 <c>VILocalizationName.UpdateChapterName(int, bool)</c> 后置。
///
/// <para>为什么它转正：2026-11-03 夜里过第四章进第五章，主路事件 <c>Evt_UI_PlayLoadingAdaptor</c>
/// <b>回调没进来</b>（日志只有订阅那句、没有回调那句），是这条把播报救回来的
/// （<c>[章节卡] 页面兜底：章节=50</c>）。它为什么能用：<c>UILoadingAdaptor.OnInfoChange</c>
/// 在淡入那一拍会连着调两次（先章名 <c>IsPreName=false</c>、再"第X回" <c>IsPreName=true</c>）；
/// 中文客户端虽然因为 <c>IsNeedShow()</c> 不往控件里写字，**方法本身照样跑**，后置照样拿得到章节号。
/// 事件订阅那条留着不碍事，两条走同一套 3 秒去重。</para>
///
/// <para>挂法照 <c>ChapterAwardPatch</c>：自己 try/catch，挂不上只写一行警告、游戏照旧。
/// 目标类 <c>VILocalizationName</c> 在游戏程序集里是 <b>internal</b>（编译期引用不到，typeof 会报
/// CS0122，2026-11-03 首编实测），所以和 <c>CloudMoveGate</c>/<c>GuideTipSpeaker</c> 一样
/// <b>按全名在运行期找</b>。</para>
/// </summary>
internal static class ChapterCardPatch
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = AccessTools.TypeByName("B1UI.GSUI.VILocalizationName");
            if (type == null)
            {
                A11yLog.Warning("[章节卡] 找不到 B1UI.GSUI.VILocalizationName，章节钩子未挂"
                                + "（只剩事件备路，那晚它没响过）");
                return;
            }
            var target = AccessTools.Method(type, "UpdateChapterName", new[] { typeof(int), typeof(bool) });
            if (target == null)
            {
                A11yLog.Warning("[章节卡] 找不到 VILocalizationName.UpdateChapterName，章节钩子未挂"
                                + "（只剩事件备路，那晚它没响过）");
                return;
            }
            var postfix = AccessTools.Method(typeof(ChapterCardPatch), nameof(H_UpdateChapterName));
            if (postfix == null)
            {
                A11yLog.Warning("[章节卡] 找不到自身 H_UpdateChapterName，章节钩子未挂");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[章节卡] ✅ 已挂 VILocalizationName.UpdateChapterName（主路）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[章节卡] 挂章节钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary><c>__0</c> = 章节号，<c>__1</c> = 是不是"第X回"那一次。</summary>
    static void H_UpdateChapterName(int __0, bool __1)
    {
        try { ChapterCardAnnouncer.NotifyChapterNameSet(__0, __1); }
        catch (Exception ex) { A11yLog.Warning($"[章节卡] 兜底后置异常: {ex.Message}"); }
    }
}
