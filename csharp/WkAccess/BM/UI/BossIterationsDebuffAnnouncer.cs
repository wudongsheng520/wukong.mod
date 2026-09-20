using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 连战（UIBossIterationsMain）禁制「勾选/取消」播报（2026-09-20）。
///
/// 用户需求：光标停在禁制上要念禁制本体，末尾再念「已选中/未选中」；
/// 按 A 勾上/取消时也要立刻听到结果 —— 焦点事件本身不覆盖"原地按键"，
/// 所以这里挂游戏自己的数据回调，不轮询、跟手度就是游戏本身。
///
/// 反编译实锤（UIBossIterationsMain.OnUIPageConstructImpl）：
///   vIBossIterationsDebuffItem.GetBUIButton().OnGSButtonActived / OnGSButtonLockActived
///     → CrossData.UpdateBossIterationsDebuffList(ChangeReason.UiClick, Desc.Id)
///     → GSUIBiList.OnAdd / OnRemove → 页面私有方法 OnAddDebuffList / OnRemoveDebuffList
///   （页面初始化回填上次已选禁制走 ChangeReason.UiInit，由补丁过滤掉，不会一进页面刷一串）
///
/// 禁制名：`GameDBRuntime.GetBossRushDebuffDesc(DebuffID).DebuffName`（id 是游戏的
/// BossRushDebuffDesc 主键 = 条目 Desc.Id）；查不到退回页面 TxtDebuffDescTitle（游戏聚焦时写的就是它）。
/// </summary>
public static class BossIterationsDebuffAnnouncer
{
    /// <summary>禁制勾选状态变化播报（reason 已在补丁里确认为 UiClick）。</summary>
    public static void NotifySelected(int debuffId, bool selected)
    {
        try
        {
            // 表字段 DebuffName 是本地化 key（BossRushDebuffDesc.3.DebuffName）→ 必须解析成中文；
            // 万一本机解析不出来（还是 key），退回页面 TxtDebuffDescTitle（游戏 ToFText 过，必是中文）
            var name = debuffId > 0
                ? B1WidgetResolvers.ResolveLocKey(GameDBRuntime.GetBossRushDebuffDesc(debuffId)?.DebuffName)
                : null;
            if (string.IsNullOrEmpty(name) || B1WidgetResolvers.LooksLikeLocKey(name))
                name = B1WidgetExtractors.BossRushPageText("UIBossIterationsMain", "TxtDebuffDescTitle") ?? name;

            var state = selected ? "已选中" : "已取消";
            var text = string.IsNullOrEmpty(name) ? $"禁制{state}" : $"禁制：{name}，{state}";
            A11yLog.Info($"[BossIterations] 勾选: id={debuffId} {state} name='{name}'");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex) { A11yLog.Info($"[BossIterations] 勾选播报异常: {ex.Message}"); }
    }
}
