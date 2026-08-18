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

        // Ctrl+S → 手动记录当前导航路径（2026-08-13）：导航中按一下，把这条路线存进缓存
        // （NavMesh 断口/绕远时反向复用）。自动记录已移除（重规划会产生大量重复路径）。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.S, RouteFollower.SaveCurrentPath);

        // Ctrl+R → 手动路线录制开关（2026-08-17 用户要求）：按一下开始记录实际走过的位置
        // （每 500ms 采一点），再按一下停止并入库——录不录、录哪段全由玩家决定。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.R, RouteRecorder.Toggle);

        // Ctrl+M → 在当前位置落一个"跳点"标记（2026-08-17 用户要求）：导航靠近 10m 内
        // 自动播报"前方标记：向前跳跃"（墙缝需跳过去等纯视觉路口，给盲人玩家留提示）。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.M, () => RouteMarks.AddCurrent("向前跳跃"));

        // Ctrl+B → 窄段端点标记（2026-08-19 用户需求：独木桥/黑路防掉）。交替：按一次
        // = 窄段起点，再按 = 终点，可在当前位置落"窄段起/终"标记。导航走到两标记之间的
        // 路线段时自动进入"居中引导"（空间滴答对中线 + 紧纠偏），掉坑救援按用户要求未做。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.B, RouteMarks.AddNarrow);

        // Ctrl+N → 删除当前最近的用户标记（2026-08-18 用户要求）：双按确认（5 秒内），
        // 只删 Ctrl+M 加的 / maps/marks.json 存的用户标记，内置固定标记（bundled）永不动。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.N, RouteMarks.DeleteNearestPrompt);

        // Ctrl+T → 传送到预置点（2026-08-18 用户要求：卧虎寺主线走不通，先传过去往回走逆推路线）。
        // 当前预置：卧虎寺-寺门（黄风岭 HFM02）。同图坐标有效。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.T, TeleportHelper.TeleportToPreset);

        // Ctrl+P → 拼接组合路线（2026-08-18 用户要求：卧虎寺↔沙大狼隔黄风庙双向石缝，
        // NavMesh 不认石缝导航断）。配合三段 Ctrl+S（起→目标 / 半路停点→石缝口 / 缝口→目标）
        // 双按确认后拼成一条带钻缝提示的组合路线存进缓存，导航命中后自动整段走。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.P, RouteFollower.ComposeFromCachePrompt);

        // Ctrl+K → 清空用户路线缓存（2026-08-17 用户要求）：双按确认（5 秒内），
        // 只清 Ctrl+S/Ctrl+R 录的用户路线，内置固定路线保留。
        Utils.RegisterKeyBind(ModifierKeys.Control, Key.K, RouteFollower.ClearPathCachePrompt);

        // Y（手柄）→ 朗读当前聚焦背包物品的描述（2026-08-14 实测：RegisterGamePadBind 有效，
        // 保持加载器绑定通道；勿改 XInputPoller 双通道——会双播报）
        Utils.RegisterGamePadBind(GamePadButton.Y, SpeakCurrentItemDescription);

        // 注意：LT（交互物扫描）/ 下十字（怪物扫描）改由 XInputPoller 轮询处理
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
