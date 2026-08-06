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
        // Ctrl + Enter → 打印玩家信息
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.ENTER, DebugCommands.PrintPlayerInfo);

        // Ctrl + D1 → 打印当前场景/UI 状态
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D1, SceneMonitor.PrintSummary);

        // Ctrl + D2 → 打印当前顶层页面控件树
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D2, DebugCommands.DumpTopPageWidgetTree);

        // Ctrl + D3 → 地图数据探针（读游戏内置行旅图像素数据：颜色→区域/像素分布）
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D3, NavigationProbe.ProbeMapAreaData);

        // Ctrl + D4 → 传送+寻路组合探针（传送到黑风洞-沙中客 → 等 NavMesh 加载 → 自动寻路测试 → 传回）
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D4, NavigationProbe.ProbeTeleportAndNav);

        // Ctrl + D6 → 点判定探针（GSPathFind IsPointFree/IsPointInStaticBlock 可走性对照——能否当网格判据）
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D6, NavigationProbe.ProbePointWalkability);

        // Ctrl + D7 → NavMesh 实时寻路探针（怪物实际用的 FindPathToLocation——能否实时导航不建图）
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D7, NavigationProbe.ProbeNavMeshPath);

        // Ctrl + D5 → 锁血开关
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D5, NavigationProbe.ToggleHealthLock);

        // Ctrl + D0 → BuffID 探针（读玩家表演状态 BuffID：无法选中/无敌/隐身/暂停AI）
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D0, NavigationProbe.ProbePlayerBuffIds);

        // Ctrl + D9 → 交互物名字探针（dump 采集物候选名字：本地化名/掉落物品名/图鉴名）
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D9, NavigationProbe.ProbeInteractNames);

        // Ctrl + D8 → 阶段1：手动扫描当前区域
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D8, GridScanner.ToggleScan);

        // F1 → 语音播报当前场景
        Utils.RegisterKeyBind(Key.F1, PageSpeaker.DescribeCurrentUI);

        // F2 → 探针：空气墙 Actor 枚举（位置+尺寸）
        Utils.RegisterKeyBind(Key.F2, NavigationProbe.RunAirWallEnum);

        // F3 → 全自动扫图：传送各土地庙 → 落地验证 → 扫描 → 下一个（挂机）
        Utils.RegisterKeyBind(Key.F3, GridScanner.ToggleAutoScan);

        // F4 → 盲区诊断 + 水填补扫（检查土地庙连通性，对盲区补扫）
        Utils.RegisterKeyBind(Key.F4, GridScanner.ToggleBlindSpotRepair);

        // F5 → 断口弥合：跨分量近距断口（<60m）射线直连补边
        Utils.RegisterKeyBind(Key.F5, GridScanner.ToggleGapMerge);

        // F6 → 传送补扫：传送到最近不可达土地庙 → 补扫 → 传回
        Utils.RegisterKeyBind(Key.F6, GridScanner.ToggleTeleportRepair);

        // F7 → 路线跟随：玩家 → 最近 Boss/头目/任务点，实时播报转向/距离
        Utils.RegisterKeyBind(Key.F7, RouteFollower.ToggleFollow);

        // F8 → 传送辅助：循环传送到各土地庙（路线跟随测试用）
        Utils.RegisterKeyBind(Key.F8, NavigationProbe.TeleportNextShrine);

        // Y（手柄）→ 朗读当前聚焦背包物品的描述
        Utils.RegisterGamePadBind(GamePadButton.Y, SpeakCurrentItemDescription);

        // 注意：LT（交互物扫描）/ 下十字（怪物扫描）改由 XInputPoller 轮询处理
        // （加载器手柄绑定对模拟扳机键触发不灵敏，轮询更即时）
    }

    /// <summary>朗读当前聚焦背包物品/装备的描述（实时查询，感知当前界面类型）</summary>
    static void SpeakCurrentItemDescription()
    {
        try
        {
            // 守卫：仅背包类页面打开时才响应 Y 键。
            // 战斗中 Y 键是棍花/技能，必须静默透传（否则会误播"没有物品描述"）。
            // 修行页含子页面"学习页"（LearnTalent，选中天赋后进入），同样支持 Y 键描述。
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
