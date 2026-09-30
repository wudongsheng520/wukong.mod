using System.Threading.Tasks;
using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11yMod;
using WkAccess.A11yMod.Patches;
using WkAccess.BM;
using WkAccess.BM.Battle;
#if !WKA_STABLE
using WkAccess.BM.Diag;   // 战斗捕获（Ctrl+W，开发功能，稳定版整块不编译）
#endif
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess;

public sealed class WkAccess : ICSharpMod
{
    /// <summary>Harmony 标识（按"模块名.版本"）。2026-09-30 提出来单独存一份：
    /// Init 里要用它把**热重载残留**的旧补丁按同一个 Id 摘干净（见 <see cref="Init"/>）。</summary>
    static readonly string HarmonyId = $"{BuildInfo.ModName}.{BuildInfo.ModVersion}";

    static readonly Harmony _harmony = new(HarmonyId);

    // 事件订阅句柄（热重载可拆线：DeInit 时全部 -=，防发布模式订阅叠加）
    static Action<string>? _onEditionItemChanged;
    static Action<string>? _onInputTipsScanned;
    static Action? _onSliderEnter;
    static Action<string>? _onShopAnnounce;
    static Action<string>? _onSoulCollectAnnounce;
    static Action<string>? _onWeaponBuildAnnounce;
    static Action<string>? _onEquipBuildAnnounce;
    static Action<string>? _onFarmAnnounce;
    static Action<string>? _onSoulSkillStrengthAnnounce;
    static Action<string>? _onAlchemyAnnounce;
    static Action<string>? _onChapterAwardAnnounce;
    static Action<string>? _onLearnLegacyAnnounce;
    static Action<string>? _onBagSubTabAnnounce;

    /// <summary>mod 生命周期标志（2026-08-11）：DeInit 置 false，延迟播报任务（学习页详情等）
    /// 据此放弃执行，防 mod 卸载/重载后残留任务开口。</summary>
    static volatile bool _alive = true;

    public string Name => ModName;
    public string ModNameFull => $"{ModName} MOD";
    public string Version => ModVersion;

    public WkAccess()
    {
        A11yLog.Init(fileLogDir: Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName),
            fileMinLevel: A11yLog.LogType.Info);

        // 输出游戏版本信息
        DebugCommands.PrintGameBuildInfo();
        A11yLog.Info($"{ModNameFull} Constructor called @ {DateTime.Now}");
    }

    /// <summary>
    /// 初始化 MOD 模块
    /// </summary>
    /// <remarks>注意：热加载模组，会再次调用此函数！</remarks>
    public void Init()
    {
        A11yLog.Info($"{ModNameFull} Init() Start:");
        DebugCommands.PrintModBuildInfo();
        NoteLeftoverInstance();
        _alive = true;   // 热重载复位生命周期标志

        KeyBindings.RegisterAll();
        SettingsMenu.Stop();          // 热重载复位菜单打开状态与静音闸
        SettingsRegistry.Init();      // 建注册表 + 读 WkConfig.json + 应用持久化设置
        InvisibleMonitor.TryInit();   // 无限隐身轮询兜底（Ctrl+I，2026-08-16）
        SkillCdMonitor.TryInit();     // 技能无冷却轮询兜底（Ctrl+U，2026-09-24 用户需求）
        SummonKeeper.TryInit();       // 群殴模式轮询（Ctrl+X，2026-09-24 用户需求 A 方案：毛猴常驻）
        B1WidgetExtractors.RegisterAll(UIScreenTextProvider.Register);

        // 空间音效引擎（HRTF 数据在 mod 目录 hrtf/ 下）
        var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
        SpatialBeep.TryInit(modDir);
        SpatialBeep.TryLoadSample(Path.Combine(modDir, "ypdh.wav"));   // 声呐信标自定义导航音效（可选，缺失回退合成"叮"，2026-09-03）
#if !WKA_STABLE
        CaptureLog.Init(modDir);   // 战斗捕获日志（Ctrl+W）写 mod 目录，独立文件（2026-09-21 用户需求）
#endif
        // 复查播报记录（Ctrl+L）：读回 mod 目录"复查记录.txt"（热重载/重装 mod 都不丢，
        // 2026-09-21 用户方案）。必须早于下面各处播报，否则开局那几句会记不上。
        SpeechHistory.Init(modDir);
        ReviewMode.Start();
        SpeechQueue.Start();   // 播报排队线（2026-09-22）：走它的是击败/等级提升；掉落 2026-09-23 已退出（改回当场开口）
        EnvironmentScanSpeaker.SetAlive();   // 扫描后台任务存活标志（热重载复位，2026-08-11）
        TalentOverviewSpeaker.SetAlive();    // 灵光点修正任务存活标志（热重载复位，2026-08-11）
        XInputPoller.Start();

        // 剧情导航数据（story.json 剧情表；进度记录已按用户要求移除，2026-08-10）
        StoryData.TryLoad();
        // 原生坐标库（2026-08-13）：跨场景土地庙坐标，替代 areas.json 社区数据兜底
        RebirthPointLibrary.TryLoad();
        // 内置固定路线（2026-08-16）：随 mod 打包，清理/重装不丢（白雾泽↔广谋、沙国王→地狼）
        RouteFollower.LoadBundledPaths();
        // 内置固定标记（2026-08-17）：墙缝跳点提醒等随 mod 发布，重装/换机不丢；同位置去重
        RouteMarks.LoadBundled();
        TeleportHelper.SetAlive();  // 传送延迟任务存活标志（热重载复位，2026-08-18）

        SceneMonitor.Start();
        PageHintDetector.OnPageEnter += OnPageHintEnter;
        BagTabAnnouncer.OnTabEnter += OnBagTabEnter;
        LearnTalentAnnouncer.OnDetailReady += OnLearnTalentDetail;
        _onEditionItemChanged = (text) => A11yTolk.Speak(text, true);
        EditionAwardSpeaker.OnItemChanged += _onEditionItemChanged;
        B1InputTipsScanner.Init();
        _onInputTipsScanned = (text) => A11yTolk.Speak(text, false);
        B1InputTipsScanner.OnInputTipsScanned += _onInputTipsScanned;
        _onSliderEnter = () => A11yTolk.Speak("场景亮度调整，左右键调整亮度，按确定继续", true);
        SliderPageDetector.OnSliderEnter += _onSliderEnter;
        _onShopAnnounce = (text) => A11yTolk.Speak(text, true);
        ShopAnnouncer.OnAnnounce += _onShopAnnounce;
        _onSoulCollectAnnounce = (text) => A11yTolk.Speak(text, true);
        SoulCollectAnnouncer.OnAnnounce += _onSoulCollectAnnounce;
        _onWeaponBuildAnnounce = (text) => A11yTolk.Speak(text, true);
        WeaponBuildAnnouncer.OnAnnounce += _onWeaponBuildAnnounce;
        _onEquipBuildAnnounce = (text) => A11yTolk.Speak(text, true);
        EquipBuildAnnouncer.OnAnnounce += _onEquipBuildAnnounce;
        _onFarmAnnounce = (text) => A11yTolk.Speak(text, true);
        FarmAnnouncer.OnAnnounce += _onFarmAnnounce;
        _onSoulSkillStrengthAnnounce = (text) => A11yTolk.Speak(text, true);
        SoulSkillStrengthAnnouncer.OnAnnounce += _onSoulSkillStrengthAnnounce;
        _onAlchemyAnnounce = (text) => A11yTolk.Speak(text, true);
        AlchemyAnnouncer.OnAnnounce += _onAlchemyAnnounce;
        _onChapterAwardAnnounce = (text) => A11yTolk.Speak(text, true);
        ChapterAwardAnnouncer.OnAnnounce += _onChapterAwardAnnounce;
        _onLearnLegacyAnnounce = (text) => A11yTolk.Speak(text, true);
        LearnLegacyTalentAnnouncer.OnAnnounce += _onLearnLegacyAnnounce;
        _onBagSubTabAnnounce = (text) => A11yTolk.Speak(text, true);
        BagSubTabAnnouncer.OnAnnounce += _onBagSubTabAnnounce;
        InteractMonitor.Start();
        InteractSpeaker.Init();
        UIFocusBuffer.Init();
        UIFocusSpeaker.Init();
        // 热重载防重复挂（2026-09-30）：Mono 卸不掉程序集，若上一份没走完 DeInit（实测 35 次
        // 加载里有 10 次如此），它的补丁还挂在游戏方法上——同一个 Id 就还在补丁链里，
        // 于是同一个焦点事件被处理两遍、"确定/取消"被念两遍（用户 16:06 报告的现象）。
        // 摘干净再挂本份的；失败只留一行警告，不影响启动。
        try { _harmony.UnpatchAll(HarmonyId); }
        catch (Exception ex) { A11yLog.Warning($"[生命周期] 清理热重载残留补丁失败（不影响启动）: {ex.Message}"); }
        _harmony.PatchAll();
        // 棍式切换闸门已于 2026-09-20 按用户要求**整体删除**（StanceSwitchGate.cs 已从仓库移除）：
        // 左/上/右 十字键的切棍式恢复游戏原样（按一下切一下），mod 不再拦、不再复核播报，
        // 也不再向 XInputPoller 领"连按手势"的静默牌子。这里不留任何残留调用。
        // 筋斗云闸门（2026-09-19 用户方案 A，当日三改）：下键只认"连按三下=上云/落云"，
        // 单击扫怪、长按锁怪不受影响（第 2 下起静默，中间那下不掐第 1 下的播报）。
        // 目标同样是 internal 类（b1.BUIAToggleCloudMove），单独按名字挂。
        CloudMoveGate.Apply(_harmony);

        // 大圣模式常驻（2026-10-01 用户需求）：只打一个补丁（开关开着时让游戏那个私有的
        // IsInHGSLevel() 恒回答「在花果山」）。同样按名字挂：挂不上只写日志、开关空转，游戏照旧。
        DaShengModeGate.Apply(_harmony);

#if !WKA_STABLE
        // 战斗捕获的音效入口（Ctrl+W 用）：目标类 internal，PatchAll 挂不上，跟 CloudMoveGate 一样按名字挂
        CaptureProbe.ApplyPatches(_harmony);
#endif

        // 教学提示条（页面 ID=65 UIGuideNormal）朗读：控件树读不到文字，改走官方引导表
        // （组 ID → 节点 ID → GetGuideNodeDesc 的标题/正文）。目标类 internal，同样按名字挂。
        GuideTipSpeaker.Apply(_harmony);

        // HUD 提示音 → 播报含义（经验/游记/灵蕴/物品到手）：2026-09-21 加入、当日 02:09 被 revert，
        // 2026-09-27 按用户要求原样捞回。目标类 B1UI.Script.GSUI.Util.GSUIAudioUtil 是
        // internal（PatchAll 挂不上），跟 CaptureProbe/CloudMoveGate 一样按名字挂。
        SoundHintSpeaker.Apply(_harmony);

        // 界面提示条朗读（2026-09-27 用户需求"技能冷却这种界面播报最好也能适配好"）：
        // 挂 GSB1UIUtil.ShowCommTips —— 游戏所有"闪一下就没"的文字提示都从这一个口子出去
        // （法力/气力不足、消耗不够、酒不够、地图打不开、背包不能用、买不了、炼丹材料不够…54 处调用点），
        // 文案就是参数里那个 FText（游戏已本地化的原话），一个字不用猜。
        CommTipsSpeaker.Apply(_harmony);

        // 物品到手播报（2026-09-28 用户拍板"换回第一个最原始的那个"）：回退到最原始的面板朗读——
        // 读 UIMDropMain 的 DropItemList/DropMiddleItem/SpiritItem，挂在 PopupSpeaker 的轮询里
        // （DropPoll，不用单独接线）。横幅在屏上时把话攒着，等横幅消失再念。
        // 中途用过、现已删除的两版（历史里可取回）：
        //   git show 5736aca:csharp/WkAccess/BM/UI/DropAnnouncer.cs   （数据侧自己开口，09-21~09-27）
        //   git show 4e7749f:csharp/WkAccess/BM/UI/DropLedger.cs      （记账本 + 听锣取便签，09-27~09-28）

        A11yLog.Info($"{ModNameFull} Init END.");
    }

    // ── 热重载残留交接（2026-09-30）──────────────────────────────────────────────
    // 由来：确认弹窗"每个选项被念两遍"排查（用户 2026-09-30 16:06 报告）。查下来两条硬事实：
    //   ① Mono 卸载不掉程序集——探针实测每按一次 Ctrl+F5，进程里就多留一份 WkAccess（1→2→3）；
    //   ② 主日志里 35 次加载只有 25 次干净卸载（有 DeInit() Start + Session end），
    //      也就是**有 10 次是上一份还没收摊就又加载了一份**（其中 14:08/14:10/14:11/14:16
    //      几分钟内连着四次，显然是连续热重载，不可能是重启游戏）。
    // 残留的那一份：定时器可能还活着、事件订阅还在、**Harmony 补丁可能还挂在游戏方法上**，
    // 于是同一个焦点事件被处理两遍、同一个按钮名被念两遍，而它自己的日志句柄早已关掉，
    // 主日志里只剩一遍的痕迹。下面用进程级数据槽给相邻两份做"收摊交接"：Init 占坑、DeInit 放坑，
    // Init 时发现坑还占着就留一行警告（纯留痕）；补丁侧由 Init 里的 UnpatchAll(同 Id) 兜住。
    const string SlotAlive = "WkAccess.Lifecycle.Alive";

    /// <summary>Init 时看一眼上一份有没有收摊，然后自己占坑。</summary>
    static void NoteLeftoverInstance()
    {
        try
        {
            if (AppDomain.CurrentDomain.GetData(SlotAlive) is bool alive && alive)
                A11yLog.Warning("[生命周期] 上一份程序集没走完 DeInit（热重载残留）：已按 Harmony Id 清理其残留补丁；"
                                + "若出现重复播报，请把这一行连同前后日志一起看");
            AppDomain.CurrentDomain.SetData(SlotAlive, true);
        }
        catch { }
    }

    /// <summary>DeInit 第一步就放坑：后面即使某步抛异常，下一份也不会误报"残留"。</summary>
    static void ClearAliveSlot()
    {
        try { AppDomain.CurrentDomain.SetData(SlotAlive, false); } catch { }
    }

    /// <summary>学习天赋页详情就绪时播报（技能名/类型/冷却/消耗/描述）</summary>
    static void OnLearnTalentDetail(string detail)
    {
        try
        {
            // 延迟 500ms 播报：避开学习页打开瞬间的聚焦朗读（否则会被页面标题"气力"等立即打断）
            Task.Run(async () =>
            {
                await Task.Delay(500);
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        if (!_alive) return;   // mod 已卸载/重载：放弃残留播报（2026-08-11）
                        A11yTolk.Speak(detail, interrupt: true);
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[OnLearnTalentDetail] 播报异常: {ex.Message}");
                    }
                });
            });
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[OnLearnTalentDetail] 异常: {ex.Message}");
        }
    }

    /// <summary>背包分类页切换时播报（行囊/披挂等）。修行页额外拼灵光点概览（2026-08-10：盲人玩家需要知道当前灵光点和各分类已用点数）。</summary>
    static void OnBagTabEnter(string tab)
    {
        try
        {
            if (tab == "修行")
            {
                var overview = TalentOverviewSpeaker.BuildOverview();
                if (!string.IsNullOrEmpty(overview))
                {
                    A11yTolk.Speak(overview, interrupt: true);
                    return;
                }
            }
            A11yTolk.Speak(tab, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[OnBagTabEnter] 异常: {ex.Message}");
        }
    }

    /// <summary>特定页面进入时播报无障碍提示</summary>
    static void OnPageHintEnter(EnPageID page)
    {
        try
        {
            if (page == EnPageID.AgreementPolicy)
            {
                A11yTolk.Speak("用户协议界面。这是上下滚动的列表，请向下滚动到底部，然后按确定键同意。", interrupt: true);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[OnPageHintEnter] 异常: {ex.Message}");
        }
    }

    public void DeInit()
    {
        A11yLog.Info($"{ModNameFull} DeInit() Start:");
        ClearAliveSlot();   // 先放坑（热重载残留交接），后面某步抛异常也不会让下一份误报
        _alive = false;   // 延迟播报任务存活标志关闭

        // 拆线全部事件订阅（热重载防重复播报；发布模式下程序集复用，必须 -=）
        PageHintDetector.OnPageEnter -= OnPageHintEnter;
        BagTabAnnouncer.OnTabEnter -= OnBagTabEnter;
        LearnTalentAnnouncer.OnDetailReady -= OnLearnTalentDetail;
        if (_onEditionItemChanged != null) EditionAwardSpeaker.OnItemChanged -= _onEditionItemChanged;
        if (_onInputTipsScanned != null) B1InputTipsScanner.OnInputTipsScanned -= _onInputTipsScanned;
        if (_onSliderEnter != null) SliderPageDetector.OnSliderEnter -= _onSliderEnter;
        if (_onShopAnnounce != null) ShopAnnouncer.OnAnnounce -= _onShopAnnounce;
        if (_onSoulCollectAnnounce != null) SoulCollectAnnouncer.OnAnnounce -= _onSoulCollectAnnounce;
        if (_onWeaponBuildAnnounce != null) WeaponBuildAnnouncer.OnAnnounce -= _onWeaponBuildAnnounce;
        if (_onEquipBuildAnnounce != null) EquipBuildAnnouncer.OnAnnounce -= _onEquipBuildAnnounce;
        if (_onFarmAnnounce != null) FarmAnnouncer.OnAnnounce -= _onFarmAnnounce;
        if (_onSoulSkillStrengthAnnounce != null) SoulSkillStrengthAnnouncer.OnAnnounce -= _onSoulSkillStrengthAnnounce;
        if (_onAlchemyAnnounce != null) AlchemyAnnouncer.OnAnnounce -= _onAlchemyAnnounce;
        if (_onChapterAwardAnnounce != null) ChapterAwardAnnouncer.OnAnnounce -= _onChapterAwardAnnounce;
        if (_onLearnLegacyAnnounce != null) LearnLegacyTalentAnnouncer.OnAnnounce -= _onLearnLegacyAnnounce;
        if (_onBagSubTabAnnounce != null) BagSubTabAnnouncer.OnAnnounce -= _onBagSubTabAnnounce;

        _harmony.UnpatchAll();
        InteractMonitor.Stop();
        // 焦点朗读这条链（2026-09-30 新增 Stop，热重载防"同一个按钮名被念两遍"）：
        // 它是全仓唯一的"纯事件驱动"播报链（补丁→Tracker→Buffer→Speaker，没有定时器），
        // 别的模块靠各自 Stop() 停了，这一条此前没人停 → 旧程序集跟着新程序集一起念。
        // 顺序：先拆末端（谁念），再拆中段（谁转发），最后拆入口（谁收事件）。
        UIFocusSpeaker.Stop();
        UIFocusBuffer.Stop();
        InteractSpeaker.Stop();
        BattleDamageMonitor.Stop();
        AttackAlertMonitor.Stop();   // 攻击预警信号探针（Phase 0）：退订全局+单位级事件
        DefeatSpeaker.Stop();   // 击败播报（2026-09-03）：退订事件 + 清空关注表
        CgSpeaker.Stop();   // 剧情 CG 状态（2026-09-18）：退订游戏电影事件 + 复位（防热重载后残留"CG 中"把导航静默死）
        InvisibleMonitor.Stop();   // 无限隐身轮询（2026-08-16）：停轮询并移除隐身状态
        SkillCdMonitor.Stop();     // 技能无冷却轮询（Ctrl+U，2026-09-24）：停轮询并摘掉 33 号状态
        SummonKeeper.Stop();       // 群殴模式轮询（Ctrl+X，2026-09-24）：只停轮询，不放开已按住的毛猴寿命
                                   // （热重载后新实例会立刻重新接管；放开反而会让毛猴当场消失）
        BattleSpeaker.Stop();
        SceneMonitor.Stop();
        XInputPoller.Stop();
        SpatialBeep.Stop();
        EnvironmentScanSpeaker.Stop();   // 扫描后台任务（叮声循环/延迟播报）存活标志关闭（2026-08-11）
        TalentOverviewSpeaker.Stop();    // 灵光点修正任务存活标志关闭（2026-08-11）
        EditionAwardSpeaker.Stop();
        ShopAnnouncer.Stop();
        SoulCollectAnnouncer.Stop();   // 拾遗=精魂收集页播报（2026-08-13）
        WeaponBuildAnnouncer.Stop();   // 兵器铸造页播报（2026-08-14）
        EquipBuildAnnouncer.Stop();   // 装备铸造=披挂强化页播报（2026-09-10）
        FarmAnnouncer.Stop();   // 种植页播报（2026-09-10）
        SoulSkillStrengthAnnouncer.Stop();   // 土地庙炼精=精魂强化页播报（2026-08-16）
        AlchemyAnnouncer.Stop();   // 炼丹-药方/炼丹主页播报（2026-08-18）
        ChapterAwardAnnouncer.Stop();   // 通关结算/章节奖励页播报（2026-08-14）
        LearnLegacyTalentAnnouncer.Stop();   // 根器页播报（2026-08-15）
        RouteFollower.Stop();   // 关键：mod 重载时必须停路线跟随线程，否则残留线程继续播报偏离循环
        NavigationBeacon.Stop();   // 声呐信标停（2026-09-03）
        TeleportHelper.Stop();  // 传送延迟任务存活标志关闭（2026-08-18）
        RebirthPointLibrary.Save(force: true);   // 原生坐标库落盘（2026-08-13）
#if !WKA_STABLE
        CaptureProbe.Stop();   // 战斗捕获（Ctrl+W）：卸载/热重载时关闭并冲刷捕获文件（2026-09-21）
        TrailRecorder.Stop(speak: false);   // 真实轨迹录制（Ctrl+Y）：卸载/热重载时把缓冲落盘（2026-09-25）
#endif
        GuideTipSpeaker.Stop();   // 教学提示条朗读（ID=65）：卸载后旧代码不再开口（2026-09-21）
        SoundHintSpeaker.Stop();  // 提示音播报（经验/游记/棍势，2026-09-27 捞回）：退订经验绑定 + 作废在途攒稿
        CommTipsSpeaker.Stop();   // 界面提示朗读（2026-09-27）：旧程序集不再开口
        ConfirmSpeaker.Stop();    // 通用确认弹窗朗读（2026-09-30）：停重试定时器
        SpeechQueue.Stop();       // 播报排队线：停轮询 + 作废在队的话（2026-09-22）
        ReviewMode.Stop();        // 复查播报记录：旧程序集不再响应按键回调（记录文件保留）
        SpeechHistory.Stop();     // 复查记录缓存清空（文件已在每条记录时逐条落盘，不会丢）
        SettingsMenu.Stop();      // 设置菜单：复位打开状态 + 解除全局静音闸

        A11yLog.Deinit();
    }
}