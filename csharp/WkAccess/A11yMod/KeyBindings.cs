using CSharpModBase.Input;
using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Battle;
#if !WKA_STABLE
using WkAccess.BM.Diag;   // 战斗捕获（Ctrl+W，开发功能，稳定版整块不编译）
#endif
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

        // Ctrl+D → 秒怪开关（2026-08-11 用户需求）：开启后命中即秒（小怪/Boss/精英），
        // 跑图不被战斗耽误；再按关闭恢复正常游戏（不跳剧情）。默认关闭。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D, ToggleOneHitKill);

        // Ctrl+H → 锁血锁蓝锁体力开关（2026-08-14 用户需求锁血；2026-09-18 用户要求扩成"锁血 + 锁蓝"，
        // 同日再扩加体力，仍是这一个键）：开启后血量受击即回满、气力（法术条）也一直回满，
        // 体力（冲刺/翻滚/重击那条）不但回满，还挂游戏自带的 StaminaLock 让消耗直接失效；
        // 再按关闭恢复正常。默认关闭（教学序章不生效）。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.H, ToggleLockVitals);

        // Ctrl+I → 无限隐身开关（2026-08-16 用户需求）：开启后玩家持续隐身（敌人不可感知/不可锁定），
        // 再按关闭恢复正常。默认关闭。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.I, ToggleInvisible);

        // Ctrl+G → 攻击预警提示音开关（2026-08-22）：怪物/Boss 攻击前响铃提醒闪避。默认开启。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.G, ToggleAttackAlert);

        // Ctrl+A → 持续信标开关（2026-08-29）：开启后导航中每 2 秒一声空间"叮"指向路线前方，
        // 战斗自动静默；再按关闭。默认关闭。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.A, ToggleBeacon);

        // Ctrl+S → 技能表同步到开发仓库（2026-08-29 开发工具）：审查游戏目录固化技能表，
        // 有更新自动复制回仓库并 git 提交推送；结果语音播报。仅开发机有效（发布版无仓库路径自动失效）。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.S, SyncLearnedTables);

        // Ctrl+K → 伤害播报开关（2026-09-17 用户需求）：关掉「命中X」「受击X」的实时播报。
        // 起因：蛛海固定扣血 32、每半秒一跳，"受击32/连续受击/共受击128血"每两秒截断一次读屏。
        // 默认开启（行为与之前一致）；击败播报/攻击预警/X 键查状态不受影响。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.K, ToggleDamageSpeech);

        // Ctrl+Q → 环境生物扫描开关（2026-09-21 用户需求）：默认关——下键怪物扫描不念环境生物
        // （兔子/鹤/鹿/鸡/犀牛/乌龟/青蛙那类非敌对小动物：有血条数据所以以前会一个个念，
        // 但游戏里打不了也打不着，跑图时纯噪音）；按一下开 → 下键连它们一起念（也能长按锁定/导航），
        // 再按关。开关状态都语音播报。判据见 EnvironmentScanner.IsAmbientForScan。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.Q, ToggleScanAmbient);

#if !WKA_STABLE
        // Ctrl+W → 战斗捕获开关（2026-09-21 用户需求）：打怪/打 Boss 前按开、打完按关，
        // 期间把"打怪前后的一切"（游戏音效事件名+调用方、教学引导节点、掉落数据、击杀单位、
        // 敌人与玩家快照、界面全字段转储）写进 mod 目录下 WkAccess-capture.log。
        // 目的：搞清"打死怪几秒后那一声游戏音效在提示什么"，以后好让 mod 把内容念出来。
        // 稳定版（-p:Stable=true）不编译这个开发功能，玩家包里没有这个键。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.W, ToggleCapture);

        // Ctrl+E → 路线录制开关（2026-09-21 用户方案）：打开发起导航后，每次 mod 向游戏导航函数问出
        // 并被采纳的路线（发起导航/切换目标/玩家重询/CG 恢复重询/接力换段/走到尽头后的"截断续航"
        // 再规划/偏离重规划）都连路径点一起写进 mod 目录 route-record.jsonl —— 用来在 NavMesh
        // 断口处从"通的那一侧"录一条真实可走路线，事后固化成 bundled-paths.json。
        // Ctrl+Shift+E → 清空录制（计数归零 + 删记录文件）。两条绑定用"按没按着 Shift"区分。
        // 稳定版（-p:Stable=true）同样不编译这组开发功能，玩家包里没有这两个键。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.E, RouteRecorder.Toggle);
        Utils.RegisterKeyBind(ModifierKeys.Control | ModifierKeys.Shift, Key.E, RouteRecorder.Clear);
#endif

        // Ctrl+L → 复查播报记录（2026-09-21 用户方案）：开门/关门。开着的期间拿上下光标翻条目，
        // 被抢断的掉落/教学/弹窗播报都能翻回来听（记录本身落盘在 mod 目录"复查记录.txt"）。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.L, ReviewMode.Toggle);

        // Ctrl+Shift+L → 清空复查记录（清内存 + 删记录文件）。**只在复查门内生效**，
        // 防平时误按把刚打完的记录洗掉；两条 L 绑定用"按没按着 Shift"互相区分，防同时命中。
        var reviewClear = Utils.RegisterKeyBind(ModifierKeys.Control | ModifierKeys.Shift, Key.L, ReviewMode.ClearAll);

        // 上下光标 → 复查门内翻条目（不在门内时静默什么也不做）。
        // 键盘方向键在游戏里没绑功能（用户 2026-09-21 实机确认），可以安全借用。
        var reviewPrev = Utils.RegisterKeyBind(Key.UP, ReviewMode.Prev);
        var reviewNext = Utils.RegisterKeyBind(Key.DOWN, ReviewMode.Next);
        // 注册结果留一行日志：实机若翻页没反应，先看这里有没有注册上
        A11yLog.Info("[Review] 键位已注册: 清空=" + reviewClear.KeyString
                     + " 上一条=" + reviewPrev.KeyString
                     + " 下一条=" + reviewNext.KeyString);

        // 2026-08-19 稳定版：Ctrl+S/R/M（手动记录/录制/标记）为开发工具，正式版移除；
        // Ctrl+K 于 2026-09-17 改作"伤害播报开关"（原为清缓存开发键）。

        // Y（手柄）→ 朗读当前聚焦背包物品的描述（2026-08-14 实测：RegisterGamePadBind 有效，
        // 保持加载器绑定通道；勿改 XInputPoller 双通道——会双播报）
        Utils.RegisterGamePadBind(GamePadButton.Y, SpeakCurrentItemDescription);

        // 注意：右键（交互物扫描）/ 下十字（怪物扫描）改由 XInputPoller 轮询处理
        // （加载器手柄绑定对模拟扳机键触发不灵敏，轮询更即时）
        // 2026-08-11：F7（系统路线导航）已按用户要求整体移除——与锁槽导航重复，多余。
    }

    /// <summary>秒怪开关切换（Ctrl+D）：开启/关闭时播报状态。</summary>
    static void ToggleOneHitKill()
    {
        try
        {
            BattleDamageMonitor.OneHitKillEnabled = !BattleDamageMonitor.OneHitKillEnabled;
            // 2026-09-20 用户要求：播报改短为「开启秒怪」/「关闭秒怪」。
            var text = BattleDamageMonitor.OneHitKillEnabled ? "开启秒怪" : "关闭秒怪";
            A11yLog.Info($"[OneHitKill] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleOneHitKill] 异常: {ex.Message}");
        }
    }

    /// <summary>无限隐身开关切换（Ctrl+I）：开启/关闭时播报状态。</summary>
    static void ToggleInvisible()
    {
        try
        {
            InvisibleMonitor.InvisibleEnabled = !InvisibleMonitor.InvisibleEnabled;
            if (InvisibleMonitor.InvisibleEnabled)
                FThreading.RunOnGameThread(InvisibleMonitor.PollInvisible);
            else
                FThreading.RunOnGameThread(InvisibleMonitor.RemoveInvisible);
            // 2026-09-20 用户要求：播报改短为「开启隐身」/「关闭隐身」。
            var text = InvisibleMonitor.InvisibleEnabled ? "开启隐身" : "关闭隐身";
            A11yLog.Info($"[Invisible] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleInvisible] 异常: {ex.Message}");
        }
    }

    /// <summary>锁血锁蓝锁体力开关切换（Ctrl+H）：开启/关闭时播报状态。</summary>
    static void ToggleLockVitals()
    {
        try
        {
            bool on = !BattleDamageMonitor.LockVitalsEnabled;
            BattleDamageMonitor.SetLockVitals(on);
            // 2026-09-20 用户要求：播报改成「开启无敌模式」/「关闭无敌模式」。
            var text = on
                ? "开启无敌模式"
                : "关闭无敌模式";
            A11yLog.Info($"[LockVitals] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleLockVitals] 异常: {ex.Message}");
        }
    }

    /// <summary>攻击预警提示音开关切换（Ctrl+G）：开启/关闭时播报状态。</summary>
    static void ToggleAttackAlert()
    {
        try
        {
            AttackAlertMonitor.Enabled = !AttackAlertMonitor.Enabled;
            var text = AttackAlertMonitor.Enabled ? "攻击预警提示音已开启" : "攻击预警提示音已关闭";
            A11yLog.Info($"[AttackAlert] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleAttackAlert] 异常: {ex.Message}");
        }
    }

    /// <summary>声呐信标开关切换（Ctrl+A，接自大佬 NavigationBeacon）：开启/关闭时播报状态。</summary>
    static void ToggleBeacon()
    {
        try
        {
            bool on = !NavigationBeacon.IsEnabled;
            NavigationBeacon.SetEnabled(on);
            var text = on ? "声呐导航已开启，导航中前方会有叮声指路" : "声呐导航已关闭";
            A11yLog.Info($"[Beacon] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleBeacon] 异常: {ex.Message}");
        }
    }

    /// <summary>伤害播报开关切换（Ctrl+K，2026-09-17 用户需求）：开启/关闭时播报状态。
    /// 关掉 = 不再播报「命中X」「受击X」（蛛海/毒区这类持续扣血环境不再截断读屏）。</summary>
    static void ToggleDamageSpeech()
    {
        try
        {
            BattleSpeaker.ToggleEnabled();
            var text = BattleSpeaker.Enabled
                ? "伤害播报已开启，会播报命中和受击"
                : "伤害播报已关闭，命中和受击不再播报";
            A11yLog.Info($"[BattleSpeaker] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleDamageSpeech] 异常: {ex.Message}");
        }
    }

    /// <summary>环境生物扫描开关（Ctrl+Q，2026-09-21 用户需求）：开/关时播报当前口径。
    /// 关（默认）= 下键怪物扫描过滤掉环境生物；开 = 连环境生物一起扫（可长按锁定/导航）。</summary>
    static void ToggleScanAmbient()
    {
        try
        {
            EnvironmentScanner.ScanAmbientCreatures = !EnvironmentScanner.ScanAmbientCreatures;
            var text = EnvironmentScanner.ScanAmbientCreatures
                ? "下键扫描：含环境生物"
                : "下键扫描：不含环境生物";
            A11yLog.Info($"[ScanAmbient] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleScanAmbient] 异常: {ex.Message}");
        }
    }

#if !WKA_STABLE
    /// <summary>战斗捕获开关（Ctrl+W，2026-09-21 用户需求）：开/关时播报状态。
    /// 真正的内容采集在 <see cref="CaptureProbe"/>（游戏侧）与 CaptureLog（写盘）。
    /// 稳定版不编译（见 WkAccess.csproj 的 Stable 开关）。</summary>
    static void ToggleCapture()
    {
        try { CaptureProbe.Toggle(); }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleCapture] 异常: {ex.Message}");
        }
    }
#endif

    static volatile bool _syncingTables;

    /// <summary>技能表同步（Ctrl+S，2026-08-29 开发工具）：后台执行不卡游戏，完成后播报结果。
    /// 防重入：同步进行中再按只提示不重复启动。</summary>
    static void SyncLearnedTables()
    {
        try
        {
            if (_syncingTables)
            {
                A11yTolk.Speak("技能表同步进行中，请稍候", interrupt: true);
                return;
            }
            _syncingTables = true;
            // 先落盘再同步（2026-08-29 老师核对）：战斗期间写盘有 5 秒节流，战斗结束没人 flush，
            // 刚打完按 Ctrl+S 时盘上是缺最后几招的旧文件——不先落盘会把缺数据的表同步上仓库。
            // 回调在游戏线程、与 _segments/_timings 写操作同线程，无竞态。
            AttackAlertMonitor.FlushLearned();
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var result = SkillTableSyncer.Run();
                    FThreading.RunOnGameThread(() => A11yTolk.Speak(result, interrupt: true));
                }
                catch (Exception ex)
                {
                    A11yLog.Error($"[SyncTables] 后台异常: {ex.Message}");
                    FThreading.RunOnGameThread(() => A11yTolk.Speak("技能表同步失败", interrupt: true));
                }
                finally { _syncingTables = false; }
            });
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[SyncTables] 启动异常: {ex.Message}");
            _syncingTables = false;
        }
    }

    /// <summary>朗读当前聚焦背包物品/装备的描述（实时查询，感知当前界面类型）</summary>
    static void SpeakCurrentItemDescription()
    {
        try
        {
            // 影神图（游记 → 影神图）：Y 键读当前卡片的「名字。诗：…。故事：…」
            // （2026-09-20 适配，数据链路见 CollectionAnnouncer）。
            // 页面判断是"按下那一刻实时查"，不是轮询/状态订阅；
            // 放在最前：这页也吃方向键选条目，不能被下面申猴/背包等分支抢走 Y 键。
            if (CollectionAnnouncer.IsCurrentPage())
            {
                var cardDesc = CollectionAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(cardDesc))
                    A11yTolk.Speak(cardDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的影神图条目", interrupt: true);
                return;
            }

            // 守卫：仅背包类页面打开时才响应 Y 键。
            // 战斗中 Y 键是棍花/技能，必须静默透传（否则会误播"没有物品描述"）。
            // 修行页含子页面"学习页"（LearnTalent，选中天赋后进入），同样支持 Y 键描述。
            // 土地庙商店页（Shop/EquipShop）：读商店详情面板（BI_ItemDetail，2026-08-11）。
            // 2026-08-13 补充：披挂铸造/装备商店（UIEquipShop）无 BIItemDetail 面板
            // （探针实锤：该页详情是 BIEquipDetailCompare 装备对比面板）→ ShopAnnouncer 读到
            // null → fallback 到背包 tracker（格子聚焦已记录当前装备，走属性+描述播报）。
            if (GameState.IsPageOpen((int)EnPageID.Shop) || GameState.IsPageOpen((int)EnPageID.EquipShop))
            {
                var shopDesc = ShopAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(shopDesc))
                {
                    A11yTolk.Speak(shopDesc!, interrupt: true);
                    return;
                }
                if (GameState.IsPageOpen((int)EnPageID.EquipShop))
                {
                    var fName = BagItemTracker.ResolveCurrentName();
                    if (!string.IsNullOrEmpty(fName))
                    {
                        var fDesc = BagItemTracker.ResolveCurrentDescription();
                        if (!string.IsNullOrEmpty(fDesc))
                            A11yTolk.Speak($"{fName}。{fDesc}", interrupt: true);
                        else
                            A11yTolk.Speak($"{fName}。该物品没有描述", interrupt: true);
                        return;
                    }
                }
                A11yTolk.Speak("当前没有可读的商品描述", interrupt: true);
                return;
            }

            // 兵器铸造页（UIWeaponBuild，2026-08-14 适配）：读 DSEquipDetail 数据链路
            // （武器名+属性+状态+材料清单，材料来自 WeaponBuildDesc 数据表）
            if (GameState.IsPageOpen((int)EnPageID.WeaponBuild) || GameState.IsPageOpen((int)EnPageID.RoleWeaponBuild))
            {
                var wbDesc = WeaponBuildAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(wbDesc))
                {
                    A11yTolk.Speak(wbDesc!, interrupt: true);
                    return;
                }
                A11yTolk.Speak("当前没有可读的武器详情", interrupt: true);
                return;
            }

            // 装备铸造=披挂强化页（UIEquipBuild，2026-09-10 盲写首版）：读 DSEquipDetail
            // 对比链路（名/属性/满级/未解锁/材料/描述），结构自检日志见 [EquipBuild] 结构自检
            if (GameState.IsPageOpen((int)EnPageID.EquipBuild))
            {
                var ebDesc = EquipBuildAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(ebDesc))
                {
                    A11yTolk.Speak(ebDesc!, interrupt: true);
                    return;
                }
                A11yTolk.Speak("当前没有可读的装备详情", interrupt: true);
                return;
            }

            // 种植页（UIFarm，2026-09-10 适配）：Y 键读当前格子物品名+描述（GetItemDesc）
            if (GameState.IsPageOpen((int)EnPageID.Farm))
            {
                var farmDesc = FarmAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(farmDesc))
                {
                    A11yTolk.Speak(farmDesc!, interrupt: true);
                    return;
                }
                A11yTolk.Speak("当前没有可读的种植详情", interrupt: true);
                return;
            }

            // 土地庙修行页（UITalentMain，2026-08-15 适配）：Y 键按当前视图分流——
            // 法术整备(SpellConfig)：法术详情（主动/冷却/消耗/神力消耗 + 描述）；
            // 学习天赋/根基/棍法(LearnTalent)：天赋详情（名字 + 描述，不读法术字段）。
            if (GameState.IsPageOpen((int)EnPageID.TalentMain))
            {
                if (SpellBuildAnnouncer.IsSpellConfigView())
                {
                    var spellDesc = SpellBuildAnnouncer.GetCurrentDescription();
                    if (!string.IsNullOrEmpty(spellDesc))
                    {
                        A11yTolk.Speak(spellDesc!, interrupt: true);
                        return;
                    }
                    A11yTolk.Speak("当前没有可读的法术详情", interrupt: true);
                    return;
                }

                // 天赋树：走天赋描述（已学/未学 + 描述），不读法术的主动/冷却/消耗字段
                var talentName = BagItemTracker.ResolveCurrentName();
                if (!string.IsNullOrEmpty(talentName))
                {
                    var talentDesc = BagItemTracker.ResolveCurrentDescription();
                    if (!string.IsNullOrEmpty(talentDesc))
                        A11yTolk.Speak($"{talentName}。{talentDesc}", interrupt: true);
                    else
                        A11yTolk.Speak($"{talentName}。该技能没有描述", interrupt: true);
                    return;
                }
                A11yTolk.Speak("当前没有可读的技能详情", interrupt: true);
                return;
            }

            // 申猴葫芦/酒升阶页（UIHuluStrength/UIWineStrength）：读详情面板
            // （BI_HuluDetail_C / BI_WineDetail_C，选中格子自动更新，2026-08-13 探针实锤）
            var npcDetail = NpcInteractAnnouncer.GetCurrentDetailText();
            if (!string.IsNullOrEmpty(npcDetail))
            {
                A11yTolk.Speak(npcDetail!, interrupt: true);
                return;
            }

            // 炼丹-药方页 / 炼丹主页（UIMedicineRecipe/UIMedicineRecipe=43/UIAlchemy=44，2026-08-18 适配）：
            // Y 键读"成品名/品质/描述/材料/灵蕴/成功率"（列表态）或"数量/材料/灵蕴"（确认子页态）。
            // 注意：此行在背包守卫之前，炼丹页不必进背包页列表。
            if (GameState.IsPageOpen((int)EnPageID.MedicineRecipe) || GameState.IsPageOpen((int)EnPageID.Alchemy))
            {
                var alchemyDesc = AlchemyAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(alchemyDesc))
                    A11yTolk.Speak(alchemyDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的丹方详情", interrupt: true);
                return;
            }

            // 土地庙炼精=精魂强化页（SoulSkillStrength）：Y 键读详情+数据表综合描述
            // （名字/类型/等级/神力消耗/效果/升级效果/材料，2026-08-16）
            if (GameState.IsPageOpen((int)EnPageID.SoulSkillStrength))
            {
                var soulDesc = SoulSkillStrengthAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(soulDesc))
                    A11yTolk.Speak(soulDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的精魄详情", interrupt: true);
                return;
            }

            // 通关结算/章节奖励页（ChapterAward）：奖励物品页 Y 键读详情面板
            // （名字/品质/数量/描述，2026-08-14；摘要页无聚焦物品→提示无描述）。
            // 注意：该页不走 Evt_UIActived 事件，IsPageOpen(ChapterAward) 恒 false，
            // 必须用页面类型判断（IsCurrentPage，同 ChapterAwardAnnouncer 的 Poll 通道）。
            if (ChapterAwardAnnouncer.IsCurrentPage())
            {
                var awardDesc = ChapterAwardAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(awardDesc))
                    A11yTolk.Speak(awardDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的物品", interrupt: true);
                return;
            }

            // 根器页（LearnLegacyTalent）：Y 键读当前强化选项的"名字。描述"（2026-08-15）
            if (GameState.IsPageOpen((int)EnPageID.LearnLegacyTalent))
            {
                var legacyDesc = LearnLegacyTalentAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(legacyDesc))
                    A11yTolk.Speak(legacyDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的根器选项", interrupt: true);
                return;
            }

            // 土地庙拾遗=精魂收集页（SoulSkillCollect）：无详情面板，Y 键读当前格子
            // 名字+数量（2026-08-13）。
            if (GameState.IsPageOpen((int)EnPageID.SoulSkillCollect))
            {
                var soulText = SoulCollectAnnouncer.GetCurrentRecordText();
                if (!string.IsNullOrEmpty(soulText))
                    A11yTolk.Speak(soulText!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可收集的精魂", interrupt: true);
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
