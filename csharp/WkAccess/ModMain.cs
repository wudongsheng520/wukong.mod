using System.Threading;
using System.Threading.Tasks;
using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11yMod;
using WkAccess.A11yMod.Patches;
using WkAccess.A11yMod.Loot;
using WkAccess.BM;
using WkAccess.BM.Battle;
#if !WKA_STABLE
using WkAccess.BM.Diag;   // 真实轨迹录制（Ctrl+Z，开发功能，稳定版整块不编译）
#endif
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess;

public sealed class WkAccess : ICSharpMod
{
    /// <summary>Harmony 标识（**固定值，不再跟版本号走**，2026-10-03 改）：
    /// 它只用来把**热重载残留**的旧补丁按同一个 Id 摘干净（见 <see cref="Init"/>）。
    /// 原先是 <c>"WkAccess." + ModVersion</c>，于是每次发版改版本号，跨版本热重载时新实例
    /// 就认不出上一份挂的补丁（Id 不同）→ 摘不干净 → 又回到"同一个事件处理两遍、播报念两遍"。
    /// 现在固定成 <c>WkAccess.harmony</c>，并把历史用过的 Id 一并列进
    /// <see cref="LegacyHarmonyIds"/>（老实例若没走完 DeInit，靠它兜底摘除）。</summary>
    static readonly string HarmonyId = $"{BuildInfo.ModName}.harmony";

    /// <summary>历史 Harmony 标识（只增不减）：<c>WkAccess.08.22.6</c> 是 2026-10-03 之前
    /// 所有版本用的那一个；今天起本 mod 的 Id 固定，但玩家机上的旧补丁仍可能是它挂的。</summary>
    static readonly string[] LegacyHarmonyIds = { $"{BuildInfo.ModName}.08.22.6" };

    static readonly Harmony _harmony = new(HarmonyId);

    // 事件订阅句柄（热重载可拆线：DeInit 时全部 -=，防发布模式订阅叠加）
    static Action<string>? _onEditionItemChanged;
    static Action? _onSliderEnter;
    static Action<string>? _onShopAnnounce;
    static Action<string>? _onSoulCollectAnnounce;
    static Action<string>? _onWeaponBuildAnnounce;
    static Action<string>? _onEquipBuildAnnounce;
    static Action<string>? _onEquipChangeAnnounce;
    static Action<string>? _onFarmAnnounce;
    static Action<string>? _onSoulSkillStrengthAnnounce;
    static Action<string>? _onAlchemyAnnounce;
    static Action<string>? _onChapterAwardAnnounce;
    static Action<string>? _onBenchMarkAnnounce;
    static Action<string>? _onChapterAwardItemChanged;
    static Action? _onPassiveIdle;
    static Action<string>? _onBossRushSettleAnnounce;
    static Action<string>? _onLearnLegacyAnnounce;
    static Action<string>? _onBagSubTabAnnounce;
    static Action<string>? _onGuidePopboxAnnounce;
    static Action<string>? _onDropAnnounce;
    static Action<string>? _onProgressAnnounce;
    static Action<string>? _onPopupAnnounce;
    static Action<string, SpeechTicket>? _onEndCreditsAnnounce;
    static Action<string>? _onCombatTrackerAnnounce;
    static Action<string>? _onLearnTalentDetail;

    /// <summary>mod 生命周期标志（2026-08-11）：DeInit 置 false，延迟播报任务（学习页详情等）
    /// 据此放弃执行，防 mod 卸载/重载后残留任务开口。</summary>
    static volatile bool _alive = true;
    // 每轮 Init/DeInit 换一个编号。旧延时任务不能只靠全局 _alive 判断：
    // 同一程序集再次 Init 会把 _alive 复位为真，旧任务就会把新轮误认成自己。
    static int _lifecycleVersion;

    public string Name => ModName;
    public string ModNameFull => $"{ModName} MOD";
    public string Version => ModVersion;

    public WkAccess()
    {
        A11yLog.Init(fileLogDir: Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName),
            fileMinLevel: A11yLog.LogType.Info);

        // 构造期间只初始化日志，避免在引擎就绪前访问游戏版本对象。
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
        var lifecycleVersion = BeginLifecycle();   // 热重载复位生命周期标志并认领本轮编号
        // 2026-10-12 性能改造 §第 4 批：每帧泵的登记表清空并认领本实例（热重载后旧表作废，
        // 否则两个程序集各泵一张表 —— 转镜头会转两倍快）。必须早于下面各处 Start/Register。
        GameFrameTick.Reset();
        global::WkAccess.A11yMod.Features.Page.PageComposition.Install();
        global::WkAccess.A11yMod.Features.Reward.RewardComposition.Install();
        global::WkAccess.A11yMod.Features.Control.ControlAlertSound.Install();
        global::WkAccess.A11yMod.Features.Page.PageGuidePopboxPresenter.Connect();

        KeyTable.Init();              // 装配键位表（内部调 KeyBindings.RegisterAll）；
                                      // "搬家"后全部键盘键位的唯一真相源，2026-10-11。
                                      // 玩家改过的键位不在这里贴：配置文件是 SettingsRegistry.Init
                                      // 里才读进来的（读了之后由它调 KeyConfig.Apply 贴一次）。
        SettingsMenu.Stop();          // 热重载复位菜单打开状态与静音闸
        PassiveSpeech.Start();       // 重用程序集时重新接收被动消息，早于所有来源接线
        StoryCueMenu.Bind(new StoryCuePort());
        SettingsRegistry.Init();      // 建注册表 + 读 WkConfig.json + 应用持久化设置
        // AD659-04 第40项：先按设置贴回的明确选择校验既有额度，再把本次生命周期交给口述反馈桥。
        NarrationFeedback.Start(Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName));
        NarrationFeedbackBridge.Start();
#if !WKA_STABLE
        InvisibleMonitor.TryInit();   // 无限隐身轮询兜底（开关在 F3 设置菜单 → 战斗辅助，2026-08-16）
                                      // 正式版 v1.0.0 起不编译（整份 InvisibleMonitor.cs 进同一道闸）
#endif
        SkillCdMonitor.TryInit();     // 技能无冷却轮询兜底（开关在设置菜单 → 战斗辅助，2026-09-24 用户需求）
#if !WKA_STABLE
        SummonKeeper.TryInit();       // 群殴模式轮询（开关在设置菜单 → 战斗辅助，2026-09-24 用户需求 A 方案：毛猴常驻）
                                      // 正式版 v1.0.0 起不编译（整份 SummonKeeper.cs 进同一道闸）
#endif
        // 战斗追踪统一播报入口（第三阶段第 3 项第七批）：CombatTracker.Poll 通过全部闸门后只发布整句，
        // 这里固定按 CombatTracker 来源交给 SpeechRouter。订阅必须早于 TryInit，避免 3 秒定时器首跳早到；
        // 重复 Init 用同一保存委托先摘再订。
        var combatTrackerAnnounce = _onCombatTrackerAnnounce
            ??= (text) => SpeechRouter.Submit(SpeechSource.CombatTracker, text);
        CombatTracker.OnAnnounce -= combatTrackerAnnounce;
        CombatTracker.OnAnnounce += combatTrackerAnnounce;

        CombatTracker.TryInit();      // 战斗追踪定时器（开关在设置菜单 → 战斗辅助，2026-10-08 用户需求：战斗中每 3 秒报 Boss 方位距离）
        B1WidgetExtractors.RegisterAll(UIScreenTextProvider.Register);

        // 空间音效引擎（HRTF 数据在 mod 目录 hrtf/ 下）
        var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
        SpatialBeep.TryInit(modDir);
        // 声呐音色两档（2026-10-27 用户需求，设置菜单「导航辅助 → 声呐音色」自己切）：
        //   低沉 = SpatialBeep.BuildBeaconTone 在 TryInit 里拼的那颗「扫建筑」闷咚（2026-10-23 换上，默认档）；
        //   高亢 = 2026-10-23 之前信标一直读的 ypdh.wav（老玩家点名要回来）——就是下面这一行加载的。
        // 两档共用同一条声道、同一套音量与响铃间隔；文件缺失时回退合成叮声，不会哑成一档。
        SpatialBeep.TryLoadBeaconHighSample(Path.Combine(modDir, "ypdh.wav"));
        // 路标声呐音效（可选，缺失回退合成尖嘀，2026-10-09 用户需求）：文件名 lubiao.wav，
        // 内容 = 用户在 12 个候选里选定的第 9 个（0.800 秒）；以后换音效丢同名文件覆盖即可，不用改代码。
        // 少了这一行不会报错，但声呐会退回合成音——所以"响的不是这个音"时先看日志里有没有这一行成功。
        SpatialBeep.TryLoadMarkerSample(Path.Combine(modDir, "lubiao.wav"));
        // 攻击预警音效（2026-10-13 用户需求，计划 docs\攻击预警提示音-实施计划.md）：文件名 1224.wav，
        // 内容 = 用户给的素材砍掉拖尾只留 0.5 秒（保持原始电平；+15 dB 那档增益写在代码里，
        // 音量条 50 档 = 用户听着正好的响度）。缺失时回退合成"躲"音——"响的不是这个音"时先看日志有没有这一行。
        SpatialBeep.TryLoadDodgeSample(Path.Combine(modDir, "1224.wav"));
        // AD659 第三批第 50 项：读完设置并备好原音频后启独立击杀提示声道；只接 DefeatSpeaker 的原事件，不加订阅/轮询。
        KillCueRuntime.Start(modDir);
        // AD659 第四批 36：读入两份独立剧情音；此时设置已从 WkConfig 贴回。
        StorySounds.Init(modDir);
        EnemyHealthAlerts.Init(modDir);
        ResidentAudio.Start();
        // 复查记录（AD659 第21项）：只在本次进程内存留最近200条、同进程热重载沿用、退出即空；
        // 不读写旧 复查记录.txt 或清空。必须早于下面各处播报，否则开局那几句会记不上。
        SpeechHistory.Init(modDir);
        ReviewMode.Start();
        PageHelpFacts.Install(_harmony);
        BindingInput.Start();
        EnvironmentScanSpeaker.SetAlive();   // 扫描后台任务存活标志（热重载复位，2026-08-11）
        TalentOverviewSpeaker.SetAlive();    // 灵光点修正任务存活标志（热重载复位，2026-08-11）
        // AD659-42：先接策略订阅，再启动事实观察；只订成功事件，不建计时器/线程。
        global::WkAccess.A11yMod.Features.Control.StanceSwitchSpeech.Start();
        XInputPoller.Start();
        MouseHoldKeys.Start();   // 键盘 J/K = 鼠标左/右键按住松开（2026-10-03 用户键位表）
        CameraTurnKeys.Start();  // 方向键 = 转镜头（只在游戏内战斗主界面生效，2026-10-04 用户需求）
        KeyboardPoller.Start();  // 键盘所有"按一下"类键位（2026-10-10 §四.7·7.1 起订游戏按键事件，不再轮询，2026-10-06 用户要求）
        RightSideKeys.Start();   // 注册模拟左 Shift 和左 Ctrl，按玩家绑定触发

        // 剧情导航数据（story.json 剧情表；进度记录已按用户要求移除，2026-08-10）
        StoryData.TryLoad();
        // 原生坐标库（2026-08-13）：跨场景土地庙坐标，替代 areas.json 社区数据兜底
        RebirthPointLibrary.TryLoad();
        // 内置固定路线（2026-08-16）：随 mod 打包，清理/重装不丢（白雾泽↔广谋、沙国王→地狼）
        RouteFollower.LoadBundledPaths();
        // 内置固定标记（2026-08-17）：墙缝跳点提醒等随 mod 发布，重装/换机不丢；同位置去重
        RouteMarks.LoadBundled();
        TeleportHelper.SetAlive();  // 传送延迟任务存活标志（热重载复位，2026-08-18）

        // 统一播报入口试点（第三阶段第 2 项，2026-12-21）：引导弹窗只生成文本并发布
        // GuidePopboxSpeaker.OnAnnounce，这里接线到 A11y 层的 SpeechRouter；路由和通道由
        // 统一入口决定。先摘再订，热重载即使没走完上一轮 DeInit 也不会叠加一份订阅。
        GuidePopboxSpeaker.Start();
        var guidePopboxAnnounce = _onGuidePopboxAnnounce
            ??= (text) => SpeechRouter.Submit(SpeechSource.GuidePopbox, text);
        GuidePopboxSpeaker.OnAnnounce -= guidePopboxAnnounce;
        GuidePopboxSpeaker.OnAnnounce += guidePopboxAnnounce;

        // 物品掉落、开箱、采集统一播报入口（第三阶段第 3 项第一批）：PopupSpeaker 只发布整批文本，
        // 这里固定按 ItemDrop 来源交给 SpeechRouter。与引导弹窗相同，先摘再订，重复 Init 不叠加。
        var dropAnnounce = _onDropAnnounce
            ??= (text) => SpeechRouter.Submit(SpeechSource.ItemDrop, text);
        PopupSpeaker.OnDropAnnounce -= dropAnnounce;
        PopupSpeaker.OnDropAnnounce += dropAnnounce;

        // 性能测试结果页（页 74，2026-12-07 立项）：一整段结果只发布一次。
        // 第三阶段第 3 项第二批：来源交给统一入口，通道仍由 PassiveSpeech 决定。
        // 与引导/掉落相同，先摘再订，重复 Init 不叠加。
        var benchMarkAnnounce = _onBenchMarkAnnounce
            ??= (text) => SpeechRouter.Submit(SpeechSource.BenchMarkResult, text);
        BenchMarkAnnouncer.OnAnnounce -= benchMarkAnnounce;
        BenchMarkAnnouncer.OnAnnounce += benchMarkAnnounce;
        BenchMarkAnnouncer.Start();
        // 打坐与升级奖励统一播报入口（第三阶段第 3 项第三批）：PopupSpeaker.FlushProgress
        // 只发布已经合并好的整句，这里固定按 ProgressReward 来源交给 SpeechRouter。
        // 与引导、掉落、性能结果相同，先摘再订，重复 Init 不叠加。
        var progressAnnounce = _onProgressAnnounce
            ??= (text) => SpeechRouter.Submit(SpeechSource.ProgressReward, text);
        PopupSpeaker.OnProgressAnnounce -= progressAnnounce;
        PopupSpeaker.OnProgressAnnounce += progressAnnounce;

        // 通用弹窗统一播报入口（第三阶段第 3 项第四批）：PopupSpeaker.TryAnnounce
        // 只发布整段文本，这里固定按 GeneralPopup 来源交给 SpeechRouter。
        // 与前面各批相同，先摘再订，重复 Init 不叠加。
        var popupAnnounce = _onPopupAnnounce
            ??= (text) => SpeechRouter.Submit(SpeechSource.GeneralPopup, text);
        PopupSpeaker.OnPopupAnnounce -= popupAnnounce;
        PopupSpeaker.OnPopupAnnounce += popupAnnounce;

        // 通关结算摘要/结束提示（第三阶段第 3 项第五批）：ChapterAwardAnnouncer 只发布整句，
        // 这里固定按 ChapterAward 来源交给 SpeechRouter。订阅早于 SceneMonitor.Start 和
        // ChapterAwardPatch.Apply，避免首条事件早到；重复 Init 用同一保存委托先摘再订。
        // 奖励格子仍是玩家十字键触发的跟手反馈，保留独立 A11yTolk.Speak(text, true)，不进被动队列。
        var chapterAwardAnnounce = _onChapterAwardAnnounce
            ??= (text) => SpeechRouter.Submit(SpeechSource.ChapterAward, text);
        ChapterAwardAnnouncer.OnAnnounce -= chapterAwardAnnounce;
        ChapterAwardAnnouncer.OnAnnounce += chapterAwardAnnounce;
        var chapterAwardItemChanged = _onChapterAwardItemChanged
            ??= (text) => A11yTolk.Speak(text, true);
        ChapterAwardAnnouncer.OnItemChanged -= chapterAwardItemChanged;
        ChapterAwardAnnouncer.OnItemChanged += chapterAwardItemChanged;

        // 被动播报念空后的共享通知（第八批复用，ModMain 只保留这一份）：
        //   · 通关结算：进奖励页时摘要还在念 -> ChapterAwardAnnouncer.NotifySpeechIdle()
        //   · Boss 挑战结算：数据页等摘要念完 -> BossRushSettlementAnnouncer.NotifySpeechIdle()
        // 重复 Init 用同一保存委托先摘再订，保留其他旁听者。
        var passiveIdle = _onPassiveIdle
            ??= () =>
            {
                ChapterAwardAnnouncer.NotifySpeechIdle();
                BossRushSettlementAnnouncer.NotifySpeechIdle();
            };
        PassiveSpeech.OnIdle -= passiveIdle;
        PassiveSpeech.OnIdle += passiveIdle;

        LoginNoticeAnnouncer.Start();   // 热重载后解除上一轮的停止闸，登录公告延时可重新判定
        B1WidgetExtractors.Stop();
        TalentSpellLayout.Stop();
        SceneMonitor.Start();
        // 章节开头播报（2026-11-03，计划 docs\屏幕文字播报-章节与成就-实施计划-20261103.md §二）：
        // 主路是页 85 的后置补丁（2026-11-04 起），事件订阅只是备路；这里只置存活标志，
        // 备路订阅由 SceneMonitor 的退避闸调 TryInit 完成（零轮询）。
        ChapterCardAnnouncer.Start();
        // 加载小贴士播报（2026-11-07 夜，方案 A）：加载页上每摆出一张就念一张。
        // 信号 = 游戏自己那份 GetLastUseTips 账本（每帧读一次，挂游戏每帧泵，零定时器、零线程）；
        // 事件订阅由 SceneMonitor 的退避闸调 TryInit 完成（订上即停表）。
        LoadingTipsSpeaker.Start();
        // 加载中／加载完成播报（2026-12-13 用户需求）：开屏念「加载中」，解除加载暂停念「加载完成」。
        LoadingAnnouncer.Start();
        // 成就播报（2026-11-04 改挂"完成"那一拍，同批完成的几条攒成一句）：复位记账和攒稿。
        AchievementAnnouncer.Start();
        PageHintDetector.OnPageEnter -= OnPageHintEnter;
        PageHintDetector.OnPageEnter += OnPageHintEnter;
        BagTabAnnouncer.OnTabEnter -= OnBagTabEnter;
        BagTabAnnouncer.OnTabEnter += OnBagTabEnter;
        // 详情回调带本轮编号：卸载/重启后，上一轮的 500ms 任务不能借新的 _alive 出声。
        var previousLearnTalent = _onLearnTalentDetail;
        if (previousLearnTalent != null) LearnTalentAnnouncer.OnDetailReady -= previousLearnTalent;
        _onLearnTalentDetail = detail => OnLearnTalentDetail(detail, lifecycleVersion);
        LearnTalentAnnouncer.OnDetailReady += _onLearnTalentDetail;
        var editionItemChanged = _onEditionItemChanged;
        if (editionItemChanged != null) EditionAwardSpeaker.OnItemChanged -= editionItemChanged;
        editionItemChanged ??= (text) => A11yTolk.Speak(text, true);
        _onEditionItemChanged = editionItemChanged;
        EditionAwardSpeaker.OnItemChanged += _onEditionItemChanged;
        var sliderEnter = _onSliderEnter;
        if (sliderEnter != null) SliderPageDetector.OnSliderEnter -= sliderEnter;
        sliderEnter ??= () => A11yTolk.Speak(BrightnessSpeaker.InitSettingEntryText(), true);
        _onSliderEnter = sliderEnter;
        SliderPageDetector.OnSliderEnter += _onSliderEnter;
        // 亮度数值朗读 + 设置菜单数值行朗读（2026-12-13）：都只在自家的键盘事件上跑，
        // 松开左/右那一刻读一次界面上的值。零订阅、零每帧、零写入。
        BrightnessSpeaker.Init();
        SettingsRowSpeaker.Init();
        KeyboardPoller.OnAnyKeyUp -= SettingsRowSpeaker.OnKeyUp;
        KeyboardPoller.OnAnyKeyUp += SettingsRowSpeaker.OnKeyUp;
        var shopAnnounce = _onShopAnnounce;
        if (shopAnnounce != null) ShopAnnouncer.OnAnnounce -= shopAnnounce;
        shopAnnounce ??= (text) => A11yTolk.Speak(text, true);
        _onShopAnnounce = shopAnnounce;
        ShopAnnouncer.OnAnnounce += _onShopAnnounce;
        var soulCollectAnnounce = _onSoulCollectAnnounce;
        if (soulCollectAnnounce != null) SoulCollectAnnouncer.OnAnnounce -= soulCollectAnnounce;
        soulCollectAnnounce ??= (text) => A11yTolk.Speak(text, true);
        _onSoulCollectAnnounce = soulCollectAnnounce;
        SoulCollectAnnouncer.OnAnnounce += _onSoulCollectAnnounce;
        var weaponBuildAnnounce = _onWeaponBuildAnnounce;
        if (weaponBuildAnnounce != null) WeaponBuildAnnouncer.OnAnnounce -= weaponBuildAnnounce;
        weaponBuildAnnounce ??= (text) => A11yTolk.Speak(text, true);
        _onWeaponBuildAnnounce = weaponBuildAnnounce;
        WeaponBuildAnnouncer.OnAnnounce += _onWeaponBuildAnnounce;
        var equipBuildAnnounce = _onEquipBuildAnnounce;
        if (equipBuildAnnounce != null) EquipBuildAnnouncer.OnAnnounce -= equipBuildAnnounce;
        equipBuildAnnounce ??= (text) => A11yTolk.Speak(text, true);
        _onEquipBuildAnnounce = equipBuildAnnounce;
        EquipBuildAnnouncer.OnAnnounce += _onEquipBuildAnnounce;
        // AD659 05：换装成功后的套装档位变化走同一主读屏出口；排队接在正在播的话后，不抢断，
        // 后续焦点/操作仍是它们的抢断式播报，可以打断这句。先把本轮状态与订阅接好，再挂结算钩子。
        var equipChangeAnnounce = _onEquipChangeAnnounce
            ??= (text) => A11yTolk.Speak(text, interrupt: false);
        EquipChangeAnnouncer.OnAnnounce -= equipChangeAnnounce;
        EquipChangeAnnouncer.OnAnnounce += equipChangeAnnounce;
        _onEquipChangeAnnounce = equipChangeAnnounce;
        var farmAnnounce = _onFarmAnnounce;
        if (farmAnnounce != null) FarmAnnouncer.OnAnnounce -= farmAnnounce;
        farmAnnounce ??= (text) => A11yTolk.Speak(text, true);
        _onFarmAnnounce = farmAnnounce;
        FarmAnnouncer.OnAnnounce += _onFarmAnnounce;
        var soulSkillStrengthAnnounce = _onSoulSkillStrengthAnnounce;
        if (soulSkillStrengthAnnounce != null) SoulSkillStrengthAnnouncer.OnAnnounce -= soulSkillStrengthAnnounce;
        soulSkillStrengthAnnounce ??= (text) => A11yTolk.Speak(text, true);
        _onSoulSkillStrengthAnnounce = soulSkillStrengthAnnounce;
        SoulSkillStrengthAnnouncer.OnAnnounce += _onSoulSkillStrengthAnnounce;
        var alchemyAnnounce = _onAlchemyAnnounce;
        if (alchemyAnnounce != null) AlchemyAnnouncer.OnAnnounce -= alchemyAnnounce;
        alchemyAnnounce ??= (text) => A11yTolk.Speak(text, true);
        _onAlchemyAnnounce = alchemyAnnounce;
        AlchemyAnnouncer.OnAnnounce += _onAlchemyAnnounce;
        // Boss 挑战结算统一播报入口（第三阶段第 3 项第八批）：摘要/奖励格/数据页仍共用 OnAnnounce，
        // 这里固定按 BossRushSettlement 来源交给 SpeechRouter；重复 Init 用同一保存委托先摘再订。
        var bossRushSettleAnnounce = _onBossRushSettleAnnounce
            ??= (text) => SpeechRouter.Submit(SpeechSource.BossRushSettlement, text);
        BossRushSettlementAnnouncer.OnAnnounce -= bossRushSettleAnnounce;
        BossRushSettlementAnnouncer.OnAnnounce += bossRushSettleAnnounce;
        var learnLegacyAnnounce = _onLearnLegacyAnnounce;
        if (learnLegacyAnnounce != null) LearnLegacyTalentAnnouncer.OnAnnounce -= learnLegacyAnnounce;
        learnLegacyAnnounce ??= (text) => A11yTolk.Speak(text, true);
        _onLearnLegacyAnnounce = learnLegacyAnnounce;
        LearnLegacyTalentAnnouncer.OnAnnounce += _onLearnLegacyAnnounce;
        var bagSubTabAnnounce = _onBagSubTabAnnounce;
        if (bagSubTabAnnounce != null) BagSubTabAnnouncer.OnAnnounce -= bagSubTabAnnounce;
        bagSubTabAnnounce ??= (text) => A11yTolk.Speak(text, true);
        _onBagSubTabAnnounce = bagSubTabAnnounce;
        BagSubTabAnnouncer.OnAnnounce += _onBagSubTabAnnounce;
        InteractMonitor.Start();
        InteractSpeaker.Init();
        UIFocusBuffer.Init();
        UIFocusSpeaker.Init();
        // 热重载防重复挂（2026-09-30）：Mono 卸不掉程序集，若上一份没走完 DeInit（实测 35 次
        // 加载里有 10 次如此），它的补丁还挂在游戏方法上——同一个 Id 就还在补丁链里，
        // 于是同一个焦点事件被处理两遍、"确定/取消"被念两遍（用户 16:06 报告的现象）。
        // 摘干净再挂本份的；失败只留一行警告，不影响启动。
        // 2026-10-03：本份的 Id 固定（见 HarmonyId），另外把历史 Id 逐个摘一遍——
        // 跨版本热重载（旧补丁挂在 "WkAccess.08.22.6" 上）也能收干净。
        try
        {
            _harmony.UnpatchAll(HarmonyId);
            foreach (var legacyId in LegacyHarmonyIds) _harmony.UnpatchAll(legacyId);
        }
        catch (Exception ex) { A11yLog.Warning($"[生命周期] 清理热重载残留补丁失败（不影响启动）: {ex.Message}"); }
        _harmony.PatchAll();
        RewardOptions.Start(_harmony);
        // 必须在热重载清理之后挂位置回调，先接好雷达再接收原生锁定初值。
        EnemyRadar.Start(modDir, _harmony);
        // 只登记启动动作。由本轮读档的三个条件共同放行，切图时退订。
        SceneMonitor.SetPlayerStartup(() =>
        {
            StatusOnset.Start(() => new StatusOnsetPolicy());
            PlayerStanceFacts.Start();
            EquipChangeAnnouncer.Start();
            NativeLockObserver.Start(new global::WkAccess.A11yMod.Features.Control.LockHealthPolicy());
        });
        // 棍式切换闸门（左/上/右 十字键的切棍式）：2026-09-20 首版按用户要求**整体删除**，
        // 2026-10-04 照筋斗云闸门重做了一版（非战斗连按三下才切），**同日按用户要求再撤掉**——
        // 实机反馈：闸门按住了棍式，却把"非战斗双击问传送"的手感改坏了（询问被压后 0.4 秒、
        // 手势中间两下静默）。代码、静默牌子与压后判定一并清干净（StanceSwitchGate.cs 已从仓库移除），
        // 这三键恢复游戏原样（按一下切一下），这里不留任何残留调用。由来见 docs/键盘键位表 §十五。
        // 筋斗云闸门（2026-09-19 用户方案 A，当日三改）：下键只认"连按三下=上云/落云"，
        // 单击扫怪、长按锁怪不受影响（第 2 下起静默，中间那下不掐第 1 下的播报）。
        // 目标同样是 internal 类（b1.BUIAToggleCloudMove），单独按名字挂。
        // 2026-11-28 补：`IMC_Ride` 里键盘 G 与十字键下是同一个动作 → 闸门原来把键盘也拦了
        // （玩家反馈"键盘要连按三次才上云"）。现在闸门按游戏自己的"最近一次输入设备"分流，
        // **只管手柄**，键鼠按一下就放行（播报照旧）。细节见 CloudMoveGate 类注释。
        CloudMoveGate.Apply(_harmony);
        // AD659-42：单独的原生棍式动作闸门；目标类型 internal，按名挂基类唯一 override。
        StanceGestureGate.Apply(_harmony);

        // 大圣模式常驻（2026-10-01 用户需求）：只打一个补丁（开关开着时让游戏那个私有的
        // IsInHGSLevel() 恒回答「在花果山」）。同样按名字挂：挂不上只写日志、开关空转，游戏照旧。
        DaShengModeGate.Apply(_harmony);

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

        // 战斗里"当前选中哪一格丹药"播报（2026-10-06 用户需求 J）：挂 HUD 挪选中框的那一下
        // （BI_ShortcutItemCS.UpdateGrid），滚轮换格即念，不轮询。同样按名字挂：
        // 挂不上只写一行警告，游戏照旧（见 QuickItemSelectPatch 类注释）。
        QuickItemSelectPatch.Apply(_harmony);
        QuickItemResultPatch.Apply(_harmony);
        QuickSlotUsePatch.Apply(_harmony);

        // 通关结算页（章节奖励）**事件钩子**（2026-10-08 三改，用户原话「我最讨厌轮询，你就不能找到
        // 那个奖励页面的焦点吗？」）：反编译找出游戏自己的焦点回调（UIChapterAward.SetFocusItem）＋
        // 翻页（OnSwitchPage）＋ 构造/销毁，挂上之后这一页不再自建定时器（"页面在不在栈顶"仍由
        // SceneMonitor 那支 2 秒后备表里的 ChapterAwardAnnouncer.Poll 兜一道——该页实测不发
        // Evt_UIActived，那条必须留）。挂点与实锤见补丁类注释。
        ChapterAwardPatch.Apply(_harmony);

        // Boss 挑战结算页（复战/连战）同类改造（2026-10-08 四改）：奖励格子焦点
        // （VIBossRushAward.SetFocusItem）＋ 构造/销毁 ＋ 数据就位 ＋ 阶段收尾。
        // 五条钩子只要有一条没挂上，它会让 BossRushSettlementAnnouncer 退回原来的 200ms 轮询。
        BossRushSettlementPatch.Apply(_harmony);

        // 版本谢礼页（EnPageID.EditionAward）同类改造（2026-10-08 五改，用户原话「谢礼页面也不要轮询」）：
        // 原来 120ms 轮询详情面板文本 diff + SceneMonitor 2 秒兜底 Poll，全删；改挂游戏自己的
        // 格子选中回调（UIEditionAward.OnChangeActiveItem，BindValueToCustom(InnerActiveItem)）+ 构造/销毁。
        EditionAwardPatch.Apply(_harmony);

        // 兵器铸造/角色兵器铸造（页 46/47）六改（2026-10-08）：原来 100ms 轮询"详情区选中件变了没"，
        // 改挂游戏自己的选中件回调（SelectEquipDetail 的 Uid/ItemId 绑定）+ 列表↔武器树切换 + 构造。
        WeaponBuildPatch.Apply(_harmony);
        EquipChangeResultPatch.Apply(_harmony);   // AD659 05：仅 ActorWearEquip / ActorUnWearEquip 结算回调

        // 行囊页（页 15）二级分类（2026-10-10 性能改造 §四.5·5.2）：原来由 XInputPoller 的
        // 33ms 循环每拍取栈顶页 + 反射读 DSBagMain.WorkingTab，现改挂页面构造后置、订那个 prop。
        // 该页类型是 internal，补丁在运行期按全名找（见补丁类注释）。
        BagMainPatch.Apply(_harmony);

        // 手柄「输入类型」档位（2026-10-10 性能改造 §四.5·5.3）：原来 XInputPoller 每 1 秒投一趟
        // 读权威档位，现改挂游戏自己的 FGamepadTracker.Apply() 后置——两个写路径都过它，
        // 切档当拍换口径（见补丁类注释）。
        InputSettingTrackerPatch.Apply(_harmony);
        // AD659-04 第26项：原生键盘改键页只补 Delete 单项清空；挂载和卸载均在本轮明确配对。
        NativeKeySettingsPatch.Apply(_harmony);
        // AD659-05 第27项：原生控制器页末尾入口、两份只读表与第三入口的编辑器交接。
        PadTablePatch.Apply(_harmony);
        // AD659-06 改键编辑器：键鼠页独立入口、录入宿主与控制器第三入口交接。
        BindingEditorPatch.Apply(_harmony);

        // 弹窗引导条（页 65/67）与亮度滑块视图（2026-10-10 性能改造 §四.6·6.2 / 6.3）：
        // 前者的 2 秒轮询改挂 UIGuidePopbox.UpdatePageContent（正文写完即念），
        // 后者的 2 秒轮询改挂 UIInitSetting.ShowBriAnim / ShowPbSettingAnim。
        // 两个页面类型都是 internal，补丁在运行期按全名找。
        GuidePopboxPatch.Apply(_harmony);
        InitSettingPatch.Apply(_harmony);

        // 亮度滑条的数值朗读与存档补写**不在这里挂钩子**（2026-12-13 定）：见 BrightnessSpeaker，
        // 只在本仓自己的键盘事件里、松开方向键那一刻读一次值、补存一次真值，不挂补丁、不订阅、不写状态。
        // （原因：加载器 EnableJit=1 下这一页的回调收到的是 0，游戏自己存进去永远是 0；详见该类注释。）

        // 设置 → 语言列表（15 项）朗读（2026-12-09）：这一页只有国旗没有文字，15 行文本全是
        // 蓝图模板占位值。钩 VIModeBtnItem.InitDataStore（建行，一页 15 次＝"这个按钮是第几项"）
        // + VISettingMenuPage.InitDataStore 前缀（重开这页时清表），焦点时按行号去游戏自己的
        // 语言表取真名字。不轮询、不改设置、不动其它下拉列表。详见补丁类注释。
        VIModeBtnItemInitPatch.Apply(_harmony);

        // 页面构造补登记（2026-10-10 性能改造 §四.6·6.4）：原来 SceneMonitor 有一支 3 秒"顶页巡检"
        // 负责把漏登记的页面补进页面账（不补则输入守卫失效，例如修行页方向键误触发扫怪）。
        // 那支巡检已删，改挂基类私有的 GSUIPage.OnUIPageConstruct（每个页面构造必过）。
        GSUIPageConstructPatch.Apply(_harmony);

        // 页面"在不在台上"改订 GSUIPage.IsShowing（2026-10-12 性能改造 §3.1/3.2/3.3）：
        // 用户协议页补播、学习天赋页详情、通关结算页三处的"页在不在台上"原来靠 2 秒档轮询，
        // 现在订页面自己的 IsShowing（写点在"值没变就 return"的早退闸之前，开/关两向都写）。
        // 页 53（通关结算）是 keep-alive 页、关页不重新构造，订 IsShowing 正是"连续两次通关"的正解。
        PageShowPropPatch.Apply(_harmony);

        // 场景判定改挂"全局状态机换状态那一刻"（2026-10-12 性能改造 §六·决策 2，用户拍板）：
        // 原来 SceneMonitor 每秒读一次 BGW_GameLifeTimeMgr.IsInFSMState 判场景（全项目唯一决定
        // GameState.Scene 的地方），现在挂 FSMRuntimeInstance_GI_Global.FreshActiveState 后置——
        // 全局状态机每次换状态（直接触发/子图返回/启动/条件连锁）都必然过它，换状态当拍生效。
        // 兜底：钩子没挂上或没命中过 → 那支每秒巡检照旧；命中过之后退成每 10 秒对账一次。
        GlobalFsmStatePatch.Apply(_harmony);

        // 片尾演职表逐行统一播报（第三阶段第 3 项第六批）：EndCreditsAnnouncer.Tick 在直连排队模式下只发布整行，
        // 这里固定按 EndCredits 来源交给 SpeechRouter，并原样转交本行凭据。订阅必须先于 Apply；无直连时的
        // 0.8 秒备用节奏仍在模块内部直接走 Tolk(interrupt:false)。
        var endCreditsAnnounce = _onEndCreditsAnnounce
            ??= (text, ticket) => SpeechRouter.Submit(SpeechSource.EndCredits, text, ticket);
        EndCreditsAnnouncer.OnAnnounce -= endCreditsAnnounce;
        EndCreditsAnnouncer.OnAnnounce += endCreditsAnnounce;

        // 片尾自动报幕（2026-11-08 定稿）：页 71 一开就念演职表，片尾一结束就断。
        // 只读游戏内存里的表，不写控件、不改页面；浏览入口在设置菜单最后一组「片尾报幕」。
        EndCreditsAnnouncer.Apply();

        // 通用确认弹窗题面（2026-10-10 性能改造 §四.6·6.6）：挂 internal 的 UIConfirm 页面构造后置，
        // 订 DSConfirm.Title / Info 两个 prop——题面一写进来就念，不再每 200ms 反射读一次。
        // 选项探针照旧保留（DSConfirm 里没有"当前选中项"这个 prop）。
        UIConfirmPatch.Apply(_harmony);

        // 确认弹窗选项的焦点事件 + 弹窗族页面"晚显示先试读一次"（2026-10-12 性能改造 §3.4 / §3.6）：
        // 前者挂 GSUIPage.SetFocusWidget（本页焦点账的唯一写点）/ BUI_Button.OnGSButtonFocused，
        // 后者挂 GSUIPage.OnUILateShowImpl。两个钩子各自 try/catch，挂不上只写一行警告、互不影响。
        GSUIPageFocusAndLateShowPatch.Apply(_harmony);

        // 弹窗朗读的五页正文（2026-10-10 性能改造 §四.6·6.1·(4)）：各页构造/晚显示后置拿实例，
        // 订各自的数据 prop 或挂游戏自己的回调——内容一就位就念，不再靠 200ms 快检。
        BIGourdPatch.Apply(_harmony);        // 喝葫芦：订 BI_GourdCS 的属性通知
        UIDropSpecialPatch.Apply(_harmony);  // 特殊掉落/习得
        UIAwardPatch.Apply(_harmony);        // 获得/奖励展示
        UICommTipsPatch.Apply(_harmony);     // 阻塞式通用提示（页 39/40/98）
        UISimpleTipsPatch.Apply(_harmony);   // 简单提示
        UIGuideNormalPatch.Apply(_harmony);  // 普通引导（DSGuide 两支状态 prop）

        // 章节开头播报（2026-11-03，2026-11-04 主备对调）：现在**主路**是这条后置
        // VILocalizationName.UpdateChapterName（页 85 淡入那一拍必调，拿得到章节号）；
        // 事件订阅 Evt_UI_PlayLoadingAdaptor 只作备路（那晚没回调进来，见补丁类注释）。
        ChapterCardPatch.Apply(_harmony);

        // 加载小贴士播报（2026-11-07 夜）不需要补丁：只读 GetLastUseTips 那份账本，
        // 原探针用来数注册条数的两条 Harmony 钩子已随探针一起撤掉。

        // 开场与着色器编译播报（AD659 第 33/35 项）：公告子画面、标题状态写入点、
        // 着色器页自身回调均只读转发。标题零轮询、不自动按键；存档标记仍走原 LoginNoticeAnnouncer。
        NativeLockInputPatch.Apply(_harmony);   // AD659-48：只标玩家原生锁定/换敌动作边界，不改输入或返回值
        StartupAccessPatch.Apply(_harmony);
        StoryEvents.Apply(_harmony);            // AD659-36：原电影/媒体/操作权事实，固定入集；无轮询
        SubtitleSpeaker.Apply(_harmony);        // AD659-37：只订原生字幕完成与页面销毁，下一帧合并一次

        // 成就播报（2026-11-03，2026-11-04 换钩子，计划 §三）：
        // 主路挂"成就完成"那一拍（AchievementListener，跟平台/UI 无关，Steam 在线也响）；
        // 页 69 那条只留给离线/无平台（那种环境才弹成就提示框）。
        AchievementListenerPatch.Apply(_harmony);
        UIAchieveTipsPatch.Apply(_harmony);

        // 击败横幅"真弹了"那一拍（2026-10-13）：挂 UI_Defeated.PlayAnimation 后置，
        // 兜底 + 照读控件上那两块字（横幅播报主路是原生事件 Evt_DefeatedStateChange，见补丁类注释）。
        UIDefeatedPlayPatch.Apply(_harmony);

        // 根器页（页 31）六改（2026-10-08）：原来 200ms 轮询"选中根器/参悟选项光标变了没"，
        // 改挂游戏自己的回调（SelectedLegacyItemIdx / IsActiveDisplayMode / VILegacyDetail.CustomWidgetNav）。
        // 这两个页面类型是游戏程序集里的 internal 类，补丁按全名在运行期找（见补丁类注释）。
        LearnLegacyPatch.Apply(_harmony);

        // 行旅图（大地图）切图播报（2026-12-02）：四个事件钩子（开图/关图/换图幅/换图集），
        // 名字读游戏自己写进 TxtNameList 的图集名，换图幅念张数——本页零轮询，挂点与实锤见补丁类注释。
        MapAtlasPatch.Apply(_harmony);

        // 键盘引擎焦点回推（实验"键盘焦点框"的第二半，2026-10-02 用户实机反馈后补）：
        // 用键盘点进设置再返回时，游戏框架的 SetFocusOn() 会被"账上已聚焦"挡回来，引擎焦点停在空中
        // ——手柄有游戏自己那句只对手柄生效的补写，键盘没有，于是"必须碰一下手柄才能接着走"。
        // 这里把同一句话按同样判断补给键盘。目标类 GSUIPage 是游戏框架基类，按名字手工挂：
        // 找不到方法只写日志、触发点不挂，绝不影响启动。开关挂在「界面显示 → 键盘焦点框」上，
        // 机制/闸/风险见 KeyFocusReclaim 类注释。
        KeyFocusReclaimPatch.Apply(_harmony);

        // 普通 GS 滚动框为键鼠开启手柄同款焦点跟随，滚动时机和距离交给游戏。
        KeyboardScrollPatch.Apply(_harmony);

        // 修行页方向键桥接（2026-10-03，同一实验的第三半）：实机日志证明方向键**进了**游戏的 UI 导航，
        // 只是游戏算出来的落点全在被折叠的手柄那棵树上（OnCustomWidgetNav 只查 GPItemDic），
        // 焦点过去不了。这里把落点换成同格的键盘侧控件 —— 方向仍由游戏自己算，不模拟手柄、不注入按键。
        // 闸与由来见 TalentNavBridge / KeyFocusReclaim.TranslateNavTarget 的类注释。
        TalentNavBridge.Apply(_harmony);

        // 法术整备页"键盘进不去法术列表"（2026-10-05 用户实机反馈后补）：
        // 土地庙 → 修行 → 法术整备这一页，游戏给手柄和键盘各准备了一棵平行的控件树，
        // 而"进列表"（手柄按面键）和"列表里互跳"（导航组件 BI_NavigationCS）只给手柄那棵树做了
        // —— ActiveButton 里键盘直接 return，那本导航账（UpdateWidgetList）也只在手柄分支被调用。
        // 这里只挂一个后置补丁：大格子被"确定"时照手柄那一句把焦点送进法术列表；
        // 列表里互跳 / 外侧方向进列表由 KeyFocusReclaim 的键盘侧导航委托 + TalentSpellLayout
        // 按游戏同一套 API 补上（不模拟手柄、不注入按键）。机制、闸、日志见 TalentSpellLayout 类注释。
        TalentSpellLayoutBridge.Apply(_harmony);

        // 物品到手播报（2026-09-28 用户拍板"换回第一个最原始的那个"）：回退到最原始的面板朗读——
        // 读 UIMDropMain 的 DropItemList/DropMiddleItem/SpiritItem，入口是 PopupSpeaker 的 DropKnock
        // （2026-10-10 §四.6·6.1 起由"掉落面板数据 prop 变化 + 页面激活窗口表每拍"驱动，原来挂在
        // PopupSpeaker 那支常驻轮询里、叫 DropPoll，那个方法已随轮询一起删）。横幅在屏上时把话攒着，
        // 等横幅消失再念。
        // 2026-10-10 补一路敲门（实机实锤：光靠数据 prop 会漏采集/开箱这类不弹页面的获得）：
        // 挂三个部件"把字写进槽位"的方法后置——数据 prop 那一下比写字早 0.1 秒（小件）/1.4 秒（精魄），
        // 早读＝读个空，而窗口表没页面激活时根本不存在。三路敲门共用同一套读取与去重（见补丁类注释）。
        // 中途用过、现已删除的两版（历史里可取回）：
        //   git show 5736aca:csharp/WkAccess/BM/UI/DropAnnouncer.cs   （数据侧自己开口，09-21~09-27）
        //   git show 4e7749f:csharp/WkAccess/BM/UI/DropLedger.cs      （记账本 + 听锣取便签，09-27~09-28）
        DropWidgetsPatch.Apply(_harmony);

        // 游戏自己的"每帧泵"（2026-10-12 性能改造 §第 4 批）：挂 BGW_EnhancedInputMgrV2.OnTickWithGroup
        // ——它由 BGWGameInstanceCS.TickAllGameInstComp(DeltaSeconds, 1024) 每帧泵一次。
        // 手柄/声呐的 33ms 节拍、方向键转镜头 30ms、导航跟人 200ms、扫描"叮"方位跟随 50ms
        // 全部登记到这张表上，各自那支线程整支撤掉。必须在 StartDriver 之前挂。
        GameFrameTickPatch.Apply(_harmony);

#if !WKA_STABLE
        // 行旅图调研用（2026-12-02）：把全部 IMC 的「键 → 输入动作」一次性导到 mod 目录 imc-dump.txt。
        // 只是让 pak 里那份 Oodle 压缩的 IMC 借游戏的解压能力读出来，导出一次就退表，不是轮询。
        ImcDumpOnce.Arm();
#endif

        // AD659 第38/39项：在学生1已提供同签名剧情/字幕通知之后接单向只读端口，
        // 同步影片状态、跳转和角色对白标记（即使关闭字幕也能让出旁白）。
        NarrationStoryWiring.Install();
        AudioDescriptionHandler.Apply(_harmony, modDir);

        // 谁来驱动那张表：钩子在 → 它驱动（零线程）；挂不上/10 秒不响 → 自动起一支
        // 33ms 兜底泵线程（功能一个不少，只是没省下线程）。放在全部补丁挂完之后。
        GameFrameTick.StartDriver();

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

    /// <summary>本轮开始：先换编号再允许旧任务之外的新任务出声。</summary>
    static int BeginLifecycle()
    {
        int version = Interlocked.Increment(ref _lifecycleVersion);
        _alive = true;
        return version;
    }

    /// <summary>本轮结束：先关存活标志，再换编号，使旧任务在任一处检查都失效。</summary>
    static void EndLifecycle()
    {
        _alive = false;
        Interlocked.Increment(ref _lifecycleVersion);
    }

    static bool IsLifecycleCurrent(int version)
        => _alive && Volatile.Read(ref _lifecycleVersion) == version;

    /// <summary>学习天赋页详情就绪时播报（技能名/类型/冷却/消耗/描述）</summary>
    static void OnLearnTalentDetail(string detail, int lifecycleVersion)
    {
        try
        {
            if (!IsLifecycleCurrent(lifecycleVersion)) return;
            // 延迟 500ms 播报：避开学习页打开瞬间的聚焦朗读（否则会被页面标题"气力"等立即打断）
            int pageVersion = LearnTalentAnnouncer.PageVersion;
            Task.Run(async () =>
            {
                await Task.Delay(500);
                // 按键排队/删延时/换轮都可能发生在这 500ms 里；投递游戏线程前先核对。
                if (!IsLifecycleCurrent(lifecycleVersion) || LearnTalentAnnouncer.PageVersion != pageVersion) return;
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        // 真正执行前再核对一次：投递后仍可能经过卸载和重启。
                        if (!IsLifecycleCurrent(lifecycleVersion) || LearnTalentAnnouncer.PageVersion != pageVersion) return;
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
                // 2026-11-28：用户协议页不再只念一句“请向下滚动到底部”——键盘上根本没有滚它的键，
                // 盲人玩家滚不动就永远同意不了。改由 AgreementPolicyScroller 接管：真把列表滚到底，
                // 到底了再报“按 E 键同意”。
                AgreementPolicyScroller.OnPageEntered();
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[OnPageHintEnter] 异常: {ex.Message}");
        }
    }

    public void DeInit()
    {
        PassiveSpeech.BeginStop();   // 先作废旧队列，不能等横幅回调、退订和落盘都结束才停播
        A11yLog.Info($"{ModNameFull} DeInit() Start:");
        RewardOptions.Stop();
        ClearAliveSlot();   // 先放坑（热重载残留交接），后面某步抛异常也不会让下一份误报
        EndLifecycle();   // 旧延时任务的本轮编号立即失效，之后才拆线
        NarrationFeedbackBridge.Stop();
        NarrationFeedback.Stop();
        NarrationStoryWiring.Remove();
        AudioDescriptionHandler.Stop();
        StoryCueMenu.Bind(null);
        SubtitleSpeaker.Stop();
        StoryEvents.Stop();
        NativeKeySettings.Stop();   // 第26项：先关清空适配并撤销临时空值范围，再拆 Harmony 补丁
        BindingInput.Stop();
        QuickSlotUsePatch.Stop();
        PadTableRuntime.Stop();     // AD659-05 第27项：关表、释放页面屏蔽、撤三行入口和编辑器委托；随后才拆补丁
        EnemyRadar.Stop();
        NativeLockObserver.Stop();   // AD659-48/49：先关轮次/活门，退目标属性、玩家目标通知与换角通知；无延时任务
        QuickItemResultPatch.Stop();
        KillCueRuntime.Stop();
        ResidentAudio.Stop();    // 停止并释放本轮各路 WaveOut。
        StatusOnset.Stop();   // 第43/45项：先作废旧轮并逐项退订角色/换角/场景通知，重复调用安全

        // 拆线全部事件订阅（热重载防重复播报；发布模式下程序集复用，必须 -=）
        PageHintDetector.OnPageEnter -= OnPageHintEnter;
        BagTabAnnouncer.OnTabEnter -= OnBagTabEnter;
        var learnTalentDetail = _onLearnTalentDetail;
        if (learnTalentDetail != null) LearnTalentAnnouncer.OnDetailReady -= learnTalentDetail;
        _onLearnTalentDetail = null;
        if (_onEditionItemChanged != null)
        {
            EditionAwardSpeaker.OnItemChanged -= _onEditionItemChanged;
            _onEditionItemChanged = null;
        }
        if (_onSliderEnter != null)
        {
            SliderPageDetector.OnSliderEnter -= _onSliderEnter;
            _onSliderEnter = null;
        }
        BrightnessSpeaker.Stop();     // 亮度数值朗读（2026-12-13）：摘掉自家键盘事件订阅
        KeyboardPoller.OnAnyKeyUp -= SettingsRowSpeaker.OnKeyUp;
        SettingsRowSpeaker.Stop();    // 设置菜单数值行朗读（2026-12-13）：同上
        if (_onShopAnnounce != null)
        {
            ShopAnnouncer.OnAnnounce -= _onShopAnnounce;
            _onShopAnnounce = null;
        }
        if (_onSoulCollectAnnounce != null)
        {
            SoulCollectAnnouncer.OnAnnounce -= _onSoulCollectAnnounce;
            _onSoulCollectAnnounce = null;
        }
        if (_onWeaponBuildAnnounce != null)
        {
            WeaponBuildAnnouncer.OnAnnounce -= _onWeaponBuildAnnounce;
            _onWeaponBuildAnnounce = null;
        }
        if (_onEquipBuildAnnounce != null)
        {
            EquipBuildAnnouncer.OnAnnounce -= _onEquipBuildAnnounce;
            _onEquipBuildAnnounce = null;
        }
        if (_onFarmAnnounce != null)
        {
            FarmAnnouncer.OnAnnounce -= _onFarmAnnounce;
            _onFarmAnnounce = null;
        }
        if (_onSoulSkillStrengthAnnounce != null)
        {
            SoulSkillStrengthAnnouncer.OnAnnounce -= _onSoulSkillStrengthAnnounce;
            _onSoulSkillStrengthAnnounce = null;
        }
        if (_onAlchemyAnnounce != null)
        {
            AlchemyAnnouncer.OnAnnounce -= _onAlchemyAnnounce;
            _onAlchemyAnnounce = null;
        }
        var chapterAwardAnnounce = _onChapterAwardAnnounce;
        if (chapterAwardAnnounce != null) ChapterAwardAnnouncer.OnAnnounce -= chapterAwardAnnounce;
        _onChapterAwardAnnounce = null;
        var chapterAwardItemChanged = _onChapterAwardItemChanged;
        if (chapterAwardItemChanged != null) ChapterAwardAnnouncer.OnItemChanged -= chapterAwardItemChanged;
        _onChapterAwardItemChanged = null;
        var passiveIdle = _onPassiveIdle;
        if (passiveIdle != null) PassiveSpeech.OnIdle -= passiveIdle;
        _onPassiveIdle = null;
        var endCreditsAnnounce = _onEndCreditsAnnounce;
        if (endCreditsAnnounce != null) EndCreditsAnnouncer.OnAnnounce -= endCreditsAnnounce;
        _onEndCreditsAnnounce = null;
        var combatTrackerAnnounce = _onCombatTrackerAnnounce;
        if (combatTrackerAnnounce != null) CombatTracker.OnAnnounce -= combatTrackerAnnounce;
        _onCombatTrackerAnnounce = null;
        var bossRushSettleAnnounce = _onBossRushSettleAnnounce;
        if (bossRushSettleAnnounce != null) BossRushSettlementAnnouncer.OnAnnounce -= bossRushSettleAnnounce;
        _onBossRushSettleAnnounce = null;
        var benchMarkAnnounce = _onBenchMarkAnnounce;
        if (benchMarkAnnounce != null) BenchMarkAnnouncer.OnAnnounce -= benchMarkAnnounce;
        _onBenchMarkAnnounce = null;
        if (_onLearnLegacyAnnounce != null)
        {
            LearnLegacyTalentAnnouncer.OnAnnounce -= _onLearnLegacyAnnounce;
            _onLearnLegacyAnnounce = null;
        }
        if (_onBagSubTabAnnounce != null)
        {
            BagSubTabAnnouncer.OnAnnounce -= _onBagSubTabAnnounce;
            _onBagSubTabAnnounce = null;
        }
        var guidePopboxAnnounce = _onGuidePopboxAnnounce;
        if (guidePopboxAnnounce != null) GuidePopboxSpeaker.OnAnnounce -= guidePopboxAnnounce;
        _onGuidePopboxAnnounce = null;
        var dropAnnounce = _onDropAnnounce;
        if (dropAnnounce != null) PopupSpeaker.OnDropAnnounce -= dropAnnounce;
        _onDropAnnounce = null;
        var progressAnnounce = _onProgressAnnounce;
        if (progressAnnounce != null) PopupSpeaker.OnProgressAnnounce -= progressAnnounce;
        _onProgressAnnounce = null;
        var popupAnnounce = _onPopupAnnounce;
        if (popupAnnounce != null) PopupSpeaker.OnPopupAnnounce -= popupAnnounce;
        _onPopupAnnounce = null;
        if (_onEquipChangeAnnounce != null)
        {
            EquipChangeAnnouncer.OnAnnounce -= _onEquipChangeAnnounce;
            _onEquipChangeAnnounce = null;
        }
        EquipChangeAnnouncer.Stop();   // AD659 05：先关活门/换轮次，已排队的旧回调不再播报

        StartupAccessAnnouncer.Stop();    // 第 33/35 项：先停策略并退订事实，旧页面回调不得借新轮复活
        _harmony.UnpatchAll(HarmonyId);   // 只清理本模组注册的补丁，不能误删其他模组的补丁
        AgreementPolicyScroller.Stop();   // 用户协议页自动滚动（2026-11-28）：摘定时器
        LoginNoticeAnnouncer.Stop();      // 登录公告页「存档标记」播报（2026-11-28）：摘待判定的延时
        FpsSpeaker.Stop();                // Ctrl+F1 实时帧率播报（2026-11-29）：关开关、清整秒网格计数
#if !WKA_STABLE || WKA_DEV_PERF
        HardwareStats.Stop();             // F4 性能录制的硬件读数层（2026-12-09 起只服务录制）：关 PDH 与 NVML
        PerfRecorder.Stop();              // F4 性能录制（2026-11-29，调试版专有）：停录 + 落盘（不念）
#endif
        InteractMonitor.Stop();
        // 焦点朗读这条链（2026-09-30 新增 Stop，热重载防"同一个按钮名被念两遍"）：
        // 它是全仓唯一的"纯事件驱动"播报链（补丁→Tracker→Buffer→Speaker，没有定时器），
        // 别的模块靠各自 Stop() 停了，这一条此前没人停 → 旧程序集跟着新程序集一起念。
        // 顺序：先拆末端（谁念），再拆中段（谁转发），最后拆入口（谁收事件）。
        UIFocusSpeaker.Stop();
        UIFocusBuffer.Stop();
        InteractSpeaker.Stop();
        PageHintDetector.Stop();
        LearnTalentAnnouncer.Stop();
        BagTabAnnouncer.Unbind();
        BagSubTabAnnouncer.Unbind();
        B1WidgetExtractors.Stop();
        TalentSpellLayout.Stop();
        CloudMoveGate.Stop();
        // AD659-42：先作废手势/捕获的原生调用，再退播报订阅与成功事件观察。
        StanceGestureGate.Stop();
        global::WkAccess.A11yMod.Features.Control.StanceSwitchSpeech.Stop();
        PlayerStanceFacts.Stop();
        DaShengMode.Stop();
        BattleDamageMonitor.Stop();
        AttackAlertMonitor.Stop();   // 攻击预警信号探针（Phase 0）：退订全局+单位级事件
        DefeatSpeaker.Stop();   // 击败播报（2026-09-03）：退订事件 + 清空关注表
        DefeatBannerSpeaker.Stop();   // 击败横幅原生事件探针（2026-10-13）：退订 Evt_DefeatedStateChange
        BannerHold.Stop();   // 击败横幅占用闸（2026-10-17）：废止在飞的哨子/护栏回调 + 丢掉压着的播报
        CgSpeaker.Stop();   // 剧情 CG 状态（2026-09-18）：退订游戏电影事件 + 复位（防热重载后残留"CG 中"把导航静默死）
        ChapterCardAnnouncer.Stop();   // 章节开头播报（2026-11-03）：退订 Evt_UI_PlayLoadingAdaptor
        LoadingTipsSpeaker.Stop();     // 加载小贴士播报（2026-11-07）：摘每帧泵登记项 + 退订加载屏事件
        LoadingAnnouncer.Stop();       // 加载中/加载完成播报（2026-12-13）：退订加载屏事件
        AchievementAnnouncer.Stop();   // 成就播报（2026-11-04）：作废在途攒稿，旧程序集不再开口
#if !WKA_STABLE
        InvisibleMonitor.Stop();   // 无限隐身轮询（2026-08-16）：停轮询并移除隐身状态
                                   // 正式版 v1.0.0 起不编译（整份 InvisibleMonitor.cs 进同一道闸）
#endif
        SkillCdMonitor.Stop();     // 技能无冷却轮询（设置菜单 → 战斗辅助，2026-09-24）：停轮询并摘掉 33 号状态
#if !WKA_STABLE
        SummonKeeper.Stop();       // 群殴模式轮询（设置菜单 → 战斗辅助，2026-09-24）：只停轮询，不放开已按住的毛猴寿命
                                   // （热重载后新实例会立刻重新接管；放开反而会让毛猴当场消失）
                                   // 正式版 v1.0.0 起不编译（整份 SummonKeeper.cs 进同一道闸）
#endif
        CombatTracker.Stop();      // 战斗追踪定时器（设置菜单 → 战斗辅助，2026-10-08）：停定时器，旧程序集不再开口
        FollowLock.Stop();         // 跟随锁定怪物（设置菜单 → 战斗辅助，2026-10-27）：退订玩家/目标/换 pawn 三条订阅，
                                   // 清跟。热重载后新实例照 WkConfig.json 把开关贴回来（开关本身也归假）
        CombatGate.Stop();         // 战斗判定的事件订阅退订（2026-10-12 §1.1/1.5：Boss 血条增删 + 进出战斗边沿）
        BattleSpeaker.Stop();
        SceneMonitor.Stop();
        XInputPoller.Stop();
        MouseHoldKeys.Stop();   // J/K 鼠标注入停（2026-10-10 §四.7·7.2 起是事件驱动，停时会把按着的左/右键松开，2026-10-03）
        CameraTurnKeys.Stop();  // 方向键转镜头（2026-10-12 §4.1 起挂在游戏每帧泵上：摘表即可，2026-10-04）
        // 2026-10-12 性能改造 §第 4 批：停掉兜底泵（如果它在跑）并放掉本实例的表——
        // 下一个实例（热重载）会自己 Reset 认领，这里只是让旧的那张表立刻安静。
        GameFrameTick.StopPump();
        KeyboardPoller.Stop();   // 键盘键位退订停（2026-10-10 §四.7·7.1 起是事件驱动；这一路只认按下沿，不需要补松开）
        MenuGate.Stop();         // 门自动退出的一次性确认延时放掉（2026-10-10 改事件触发后新增）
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
        BossRushSettlementAnnouncer.Stop();   // Boss挑战结算（复战/连战）播报（2026-10-08）
        BenchMarkAnnouncer.Stop();   // 性能测试结果页播报（2026-12-07）
        LearnLegacyTalentAnnouncer.Stop();   // 根器页播报（2026-08-15）
        RouteFollower.Stop();   // 关键：mod 重载时必须停路线跟随线程，否则残留线程继续播报偏离循环
        NavigationBeacon.Stop();   // 声呐信标停（2026-09-03）
        WaypointSonar.Stop();   // 路标声呐停（2026-10-09）：复位运行时状态 + 停第三路声道，旧程序集不再出声
        TeleportHelper.Stop();  // 传送延迟任务存活标志关闭（2026-08-18）
        TeleportPreloader.Abort("mod 卸载");   // 预加载挂着的流送源撤掉（2026-10-03）
        RebirthPointLibrary.Save(force: true);   // 原生坐标库落盘（2026-08-13）
        // 2026-10-12 性能改造第 2 批：第 2 批四处订阅 + 各自的 GameFrameTick 兜底表的退订
        // （NavMenu 那条锁事件、交互清单增量订阅、土地庙/Boss 两支兜底表）
        try { InteractTracker.Stop(); } catch { }
        try { NavMenu.Stop(); } catch { }
        try { RebirthPointLibrary.Stop(); } catch { }
#if !WKA_STABLE
        TrailRecorder.Stop(speak: false);   // 真实轨迹录制（Ctrl+Z，2026-10-06 从归档分支捞回）：卸载/热重载时把缓冲落盘
        MainLineChainRecorder.Stop();       // 主线串链录制（F4，2026-10-15）：旧程序集不许再往下传送玩家
#endif
        GuidePopboxSpeaker.Stop();   // 统一播报入口试点：停止提交并清掉旧订阅（2026-12-21）
        GuideTipSpeaker.Stop();   // 教学提示条朗读（ID=65）：卸载后旧代码不再开口（2026-09-21）
        SoundHintSpeaker.Stop();  // 提示音播报（经验/游记/棍势，2026-09-27 捞回）：退订经验绑定 + 作废在途攒稿
        CommTipsSpeaker.Stop();   // 界面提示朗读（2026-09-27）：旧程序集不再开口
        ConfirmSpeaker.Stop();    // 通用确认弹窗朗读（2026-09-30）：停重试定时器
        ReviewMode.Stop();        // 复查门：旧程序集静默、游标复位（内存历史留给同域新程序集）
        // 开始卸载时已停收并清队列。横幅等模块停下后再释放看门狗、清空原生哨子回调槽。
        PassiveSpeech.Stop();
        SpeechHistory.Stop();     // 复查记录：只释放本程序集所有权；不删共享内存、不碰旧文件
        SettingsMenu.Stop();      // 设置菜单：复位打开状态 + 解除全局静音闸
        EndCreditsAnnouncer.Stop();   // 片尾自动报幕（2026-11-08）：热重载/卸载时把喂播循环停掉
        MapAtlasAnnouncer.Stop();     // 行旅图切图播报（2026-12-02）：放掉待跑的攒稿延时
        LanguageListReader.Reset();   // 设置 → 语言列表的"按钮→行号"表（2026-12-09）：清了，旧程序集不留残留
        RightSideKeys.Stop();         // 右侧键（2026-12-14）：热重载/卸载时把正替玩家按着的左Shift/左Ctrl 松开

        A11yLog.Deinit();
    }
}
