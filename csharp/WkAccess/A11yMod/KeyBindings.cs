using CSharpModBase.Input;
using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 快捷键集中注册。所有回调定义为私有方法，不对外暴露。
/// Init() 中调用 RegisterAll() 即可完成全部注册。
/// </summary>
internal static class KeyBindings
{
    public static void RegisterAll()
    {
        // F1 → 语音播报当前场景
        Utils.RegisterKeyBind(Key.F1, PageSpeaker.DescribeCurrentUI);

        // F7 → 路线跟随：玩家 → 最近 Boss/头目/任务点，实时播报转向/距离
        Utils.RegisterKeyBind(Key.F7, RouteFollower.ToggleFollow);

        // Y（手柄）→ 朗读当前聚焦背包物品的描述
        Utils.RegisterGamePadBind(GamePadButton.Y, SpeakCurrentItemDescription);

        // 注意：LT（交互物扫描）/ 下十字（怪物扫描）改由 XInputPoller 轮询处理
        // （加载器手柄绑定对模拟扳机键触发不灵敏，轮询更即时）
        // 2026-08-10：调试探针键（Ctrl+D 系 / F2 / F8 等）已全部清理，仅保留 F1/F7 两个功能键
    }

    /// <summary>朗读当前聚焦背包物品/装备的描述（实时查询，感知当前界面类型）</summary>
    static void SpeakCurrentItemDescription()
    {
        try
        {
            // 守卫：仅背包类页面打开时才响应 Y 键。
            // 战斗中 Y 键是棍花/技能，必须静默透传（否则会误播"没有物品描述"）。
            // 修行页含子页面"学习页"（LearnTalent，选中天赋后进入），同样支持 Y 键描述。
            // 土地庙商店页（Shop/EquipShop）：读商店详情面板（BI_ItemDetail，2026-08-11）。
            if (GameState.IsPageOpen((int)EnPageID.Shop) || GameState.IsPageOpen((int)EnPageID.EquipShop))
            {
                var shopDesc = ShopAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(shopDesc))
                    A11yTolk.Speak(shopDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的商品描述", interrupt: true);
                return;
            }

            if (!GameState.IsPageOpen((int)EnPageID.BagMain) &&
                !GameState.IsPageOpen((int)EnPageID.EquipMain) &&
                !GameState.IsPageOpen((int)EnPageID.TalentMain) &&
                !GameState.IsPageOpen((int)EnPageID.LearnTalent))
            {
                A11yLog.Debug("[SpeakItemDesc] 守卫：非背包页面，Y 键透传");
                return;
            }

            var name = BagItemTracker.ResolveCurrentName();
            if (string.IsNullOrEmpty(name))
            {
                A11yTolk.Speak("当前没有可读描述的物品或装备", interrupt: true);
                return;
            }

            var desc = BagItemTracker.ResolveCurrentDescription();
            if (!string.IsNullOrEmpty(desc))
                A11yTolk.Speak($"{name}。{desc}", interrupt: true);
            else
                A11yTolk.Speak($"{name}。该物品没有描述", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[SpeakItemDesc] 异常: {ex.Message}");
        }
    }
}
