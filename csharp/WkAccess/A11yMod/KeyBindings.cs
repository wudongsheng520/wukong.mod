using CSharpModBase.Input;
using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Battle;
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

        // Ctrl+H → 锁血开关（2026-08-14 用户需求）：开启后血量受击即回满，不会被秒；
        // 再按关闭恢复正常。默认关闭（教学序章不生效）。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.H, ToggleLockHp);

        // Ctrl+I → 无限隐身开关（2026-08-16 用户需求）：开启后玩家持续隐身（敌人不可感知/不可锁定），
        // 再按关闭恢复正常。默认关闭。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.I, ToggleInvisible);

        // Ctrl+G → 攻击预警提示音开关（2026-08-22）：怪物/Boss 攻击前响铃提醒闪避。默认开启。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.G, ToggleAttackAlert);

        // Ctrl+A → 声呐信标总开关（2026-08-29；2026-09-11 改为"总开关"语义）：总开关开着时，
        // 每次发起导航声呐自动跟着响（每 1 秒一声空间"叮"指向路线前方拐点），导航结束只闭嘴、
        // 总开关仍开着，下次导航自动续上；导航中按 Ctrl+A = 关总开关，声呐彻底退出。战斗自动静默。
        // 默认关闭；Ctrl+F5 热重载会重置回默认关（静态字段清零，2026-09-11 实测）。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.A, ToggleBeacon);

        // Ctrl+S → 技能表同步到开发仓库（2026-08-29 开发工具）：审查游戏目录固化技能表，
        // 有更新自动复制回仓库并 git 提交推送；结果语音播报。仅开发机有效（发布版无仓库路径自动失效）。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.S, SyncLearnedTables);

        // Ctrl+D4 → 地形探针（2026-09-13 新增）：把"当前坐标 + 脚下地形高度 + 坡度 + 最近地标"
        // 打进日志并播报。用途是把离线解出的地形高度场用真实坐标反解归位——站在任意土地庙前
        // 按一下，日志里那行 ★样本行 就是归位所需的配对数据。正常游戏不受影响。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D4, TerrainDebug.Dump);

        // Ctrl+D5 → 行旅图坐标标定（2026-09-13 新增）：站在任意土地庙/地标旁按一下，
        // 日志里打出"玩家世界坐标 + 最近两个地标的世界坐标"。pak 里的行旅图可走格子
        // 用的是像素格号，从格号反推世界坐标差一个平移量（pak 里查不到，精灵图资产
        // 没有属性流），只能靠游戏内真实坐标反解。按一次就能把该章节钉死。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D5, NavCalib.Dump);

        // Ctrl+D6 → 地形快照（2026-09-13 深夜新增）：枚举玩家当前流送区域内的地形 actor，
        // 把每个地形的摆放变换（原点/朝向/缩放）打进日志（★地形行）。用途：77 张离线
        // 瓦片在 pak 里没有摆放信息、后三章又没有 Z 锚点，钉不回世界坐标——运行时读
        // 内存里的真实摆放一按即得。传送到任意土地庙按一次即可，不用走遍每个点。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D6, TerrainDump.Dump);

        // Ctrl+D7 → 自动采样（2026-09-13 深夜新增）：按一次自动瞬移遍历当前章节的空白区
        // 目标点，每点等流送 3 秒后自动打 ★采样行，全部采完自动传送回原地。再按一次取消。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D7, AutoSampler.Toggle);

        // Ctrl+D8 → 轨迹记录（2026-09-13 深夜新增）：每秒记一次玩家坐标到日志，
        // 走完内置路线后把日志发回，离线画轨迹与计划路线对比（偏航/撞墙定位）。再按一次停止。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.D8, TrajectoryRecorder.Toggle);

        // 2026-08-19 稳定版：Ctrl+S/R/M/K（手动记录/录制/标记/清缓存）为开发工具，正式版移除。
        // 路线与跳点提示已全部烘入内置（bundled-paths.json / bundled-marks.json），随包发布。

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
            var text = BattleDamageMonitor.OneHitKillEnabled ? "秒怪已开启，打中即死" : "秒怪已关闭，恢复正常战斗";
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
            var text = InvisibleMonitor.InvisibleEnabled ? "无限隐身已开启，敌人不会发现你" : "隐身已关闭，恢复正常";
            A11yLog.Info($"[Invisible] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleInvisible] 异常: {ex.Message}");
        }
    }

    /// <summary>锁血开关切换（Ctrl+H）：开启/关闭时播报状态。</summary>
    static void ToggleLockHp()
    {
        try
        {
            BattleDamageMonitor.LockHpEnabled = !BattleDamageMonitor.LockHpEnabled;
            var text = BattleDamageMonitor.LockHpEnabled ? "锁血已开启，血量锁定" : "锁血已关闭，恢复正常";
            A11yLog.Info($"[LockHp] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleLockHp] 异常: {ex.Message}");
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

    /// <summary>声呐信标总开关（Ctrl+A，接自大佬 NavigationBeacon）：开关状态跨导航保留——
    /// 开着时每次发起导航声呐自动跟着响，导航结束只闭嘴不改开关（2026-09-11 用户定稿）。</summary>
    static void ToggleBeacon()
    {
        try
        {
            bool on = !NavigationBeacon.IsEnabled;
            NavigationBeacon.SetEnabled(on);
            var text = on ? "声呐已开启，以后每次导航都会跟着响" : "声呐已关闭，导航时也不再响";
            A11yLog.Info($"[Beacon] {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[ToggleBeacon] 异常: {ex.Message}");
        }
    }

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
