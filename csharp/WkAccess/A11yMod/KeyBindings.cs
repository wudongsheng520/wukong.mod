using CSharpModBase.Input;
using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 快捷键集中注册。所有回调定义为私有方法，不对外暴露。
/// Init() 中调用 RegisterAll() 即可完成全部注册。
///
/// <para><b>2026-10-02 用户要求：Mod 的键盘绑定全部撤掉，键盘上只留设置菜单这一套。</b>
/// 入口 <c>F3</c>（原 Ctrl+Z），门内 <c>↑↓</c> 选、<c>←→</c> 调数值或选「导航／传送」、
/// <c>回车</c> 开关/进入/执行、<c>退格</c> 返回/退出；<b>复查门内</b> <c>Ctrl+回车</c> 清空记录（见下）。</para>
///
/// <para>撤掉的键（不再注册，按了 mod 什么都不做）：
/// <c>Ctrl+D</c> 秒怪 / <c>Ctrl+H</c> 无敌 / <c>Ctrl+I</c> 隐身 / <c>Ctrl+U</c> 技能无冷却 /
/// <c>Ctrl+X</c> 群殴 / <c>Ctrl+G</c> 攻击预警 / <c>Ctrl+A</c> 信标 / <c>Ctrl+K</c> 伤害播报 /
/// <c>Ctrl+Q</c> 环境生物扫描——这 9 个功能都还在，只是入口统一到设置菜单里
/// （见 <see cref="SettingsRegistry"/>）；<c>Ctrl+L</c>/<c>Ctrl+Shift+L</c> 复查开关与清空（开=F3 菜单首页
/// 「复查记录」，关=F3，清空=门内 Ctrl+回车）；<c>Ctrl+Z</c> 设置菜单（现为 F3）。
/// <c>Ctrl+S</c> 技能表同步与 <c>Ctrl+W/E/Y</c> 开发功能是**整块移出主线**，见下。</para>
///
/// <para><b>F1（场景/页面状态播报）是唯一"删功能"而不是"换入口"的一条</b>（用户 2026-10-02：
/// 页面状态播报不准，不要了）：<c>A11yMod/PageSpeaker.cs</c> 与它专用的按键提示扫描器
/// <c>BM/UI/B1InputTipsScanner.cs</c>（F1 顺手念页面底部那些"确认/返回"提示的半截）连同
/// <c>ModMain</c> 里的初始化与事件订阅，已一并从主线删除，菜单里也不加入口。
/// 想看回原实现：<c>git show bc9d45a:csharp/WkAccess/A11yMod/PageSpeaker.cs</c> 之类即可。</para>
///
/// <para>开发功能（战斗捕获 / 全量单位清单导出 / 路线录制 / 真实轨迹录制 / 技能表同步）已于同日
/// **整块移出主线源码**——不再是"靠 -p:Stable=true 编译期排除"，而是文件与调用点都从主线删掉了，
/// 代码留档在分支 <c>archive/dev-features-20261002</c>。</para>
///
/// <para>手柄那套一字未动：XInputPoller（右/下/左十字、上键长按、L3 双击、左摇杆双击）
/// 与加载器手柄绑定 <c>Y</c>（读当前聚焦物品描述）。</para>
/// </summary>
internal static class KeyBindings
{
    public static void RegisterAll()
    {
        // F3 → 设置菜单呼出/关闭（2026-10-02 由 Ctrl+Z 改为 F3，用户指定键位）。
        // 复查门开着时这一下改去关复查门，理由见 OnMenuKey 的注释。
        var menuKey = Utils.RegisterKeyBind(Key.F3, OnMenuKey);

        // 上下光标 → 复查门内翻条目（不在门内时静默什么也不做）。
        // 键盘方向键在游戏里没绑功能（用户 2026-09-21 实机确认），可以安全借用。
        // 2026-09-23 定下的顺序是"复查优先"：复查门开着就翻记录，只有复查关着、设置菜单开着时才归菜单
        // （两个门不会同时开，见 SettingsMenu.Open 的互斥）。
        var reviewPrev = Utils.RegisterKeyBind(Key.UP, OnUpOrReviewPrev);
        var reviewNext = Utils.RegisterKeyBind(Key.DOWN, OnDownOrReviewNext);

        // 设置菜单门内：回车 开关/进入/动作、退格 返回/退出、←→ 调数值
        // 回车在复查门开着时改去"清空记录"（要按住 Ctrl，2026-10-02 用户指定），见 OnEnterOrClearReview
        Utils.RegisterKeyBind(Key.ENTER, OnEnterOrClearReview);
        Utils.RegisterKeyBind(Key.BACK, SettingsMenu.OnBack);
        Utils.RegisterKeyBind(Key.LEFT, SettingsMenu.OnLeft);
        Utils.RegisterKeyBind(Key.RIGHT, SettingsMenu.OnRight);

        // 注册结果留一行日志：实机若按 F3 没反应，先看这里有没有注册上
        A11yLog.Info("[键位] 已注册: 设置菜单=" + menuKey.KeyString
                     + " 上一条=" + reviewPrev.KeyString
                     + " 下一条=" + reviewNext.KeyString
                     + " 清空复查=Ctrl+回车"
                     + "（2026-10-02 起键盘上只剩这一套，其余键盘绑定已全部撤掉）");

        // Y（手柄）→ 朗读当前聚焦背包物品的描述（2026-08-14 实测：RegisterGamePadBind 有效，
        // 保持加载器绑定通道；勿改 XInputPoller 双通道——会双播报）
        Utils.RegisterGamePadBind(GamePadButton.Y, SpeakCurrentItemDescription);

        // 注意：右键（交互物扫描）/ 下十字（怪物扫描）改由 XInputPoller 轮询处理
        // （加载器手柄绑定对模拟扳机键触发不灵敏，轮询更即时）
        // 2026-08-11：F7（系统路线导航）已按用户要求整体移除——与锁槽导航重复，多余。
    }

    /// <summary>F3：复查门开着 → 关复查门；否则 → 开/关设置菜单。
    /// <para>为什么这一个键要管复查门：2026-10-02 撤掉 Ctrl+L 之后，设置菜单首页那条「复查记录」
    /// （<see cref="SettingsRegistry"/> 里 EnterAction 调 ReviewMode.Toggle）是**唯一**的开门入口，
    /// 而菜单自己在复查门开着时是拒绝打开的（互斥，<see cref="SettingsMenu.Open"/>）。
    /// 不放这一手，进了复查就只能靠热重载（Ctrl+R）或重启游戏出来。</para>
    /// <para>口径：这一下是"关一眼复查"，会语音播报"复查关闭"，不会静默改状态；
    /// 复查记录本身（内存 + 复查记录.txt）一条不丢。</para></summary>
    static void OnMenuKey()
    {
        try
        {
            if (ReviewMode.IsOpen) { ReviewMode.Toggle(); return; }
            SettingsMenu.Toggle();
        }
        catch (Exception ex) { A11yLog.Error($"[键位] F3 处理异常: {ex.Message}"); }
    }

    /// <summary>↑：复查门开着 → 复查上一条（与加设置菜单之前一致）；否则设置菜单开着 → 菜单上一项。</summary>
    static void OnUpOrReviewPrev()
    {
        if (ReviewMode.IsOpen) ReviewMode.Prev();
        else if (SettingsMenu.IsOpen) SettingsMenu.OnUp();
    }

    /// <summary>↓：复查门开着 → 复查下一条；否则设置菜单开着 → 菜单下一项。</summary>
    static void OnDownOrReviewNext()
    {
        if (ReviewMode.IsOpen) ReviewMode.Next();
        else if (SettingsMenu.IsOpen) SettingsMenu.OnDown();
    }

    /// <summary>回车：复查门开着 → <b>Ctrl+回车</b> 清空记录（不按 Ctrl 则静默不动作）；
    /// 否则 → 交给设置菜单（开关/进入/执行）。
    /// <para>为什么清空藏在"Ctrl+回车"里：清空不可逆，而回车是门内最顺手的键，单按回车就清太容易误清；
    /// 加一个 Ctrl 等于"两道手"，且只在复查门内有效（<see cref="ReviewMode.ClearAll"/> 自己还会再核一遍门开着没有）。</para>
    /// <para>为什么不在 <see cref="ReviewMode"/> 里判断 Ctrl：那层只管"门"的状态，组合键归键位层管
    /// （2026-10-02 撤 Ctrl+L 时把原来藏在 ReviewMode 里的 Shift 判断移到了这里）。</para></summary>
    static void OnEnterOrClearReview()
    {
        try
        {
            if (ReviewMode.IsOpen)
            {
                if (HeldCtrl()) ReviewMode.ClearAll();
                return;
            }
            SettingsMenu.OnEnter();
        }
        catch (Exception ex) { A11yLog.Error($"[键位] 回车处理异常: {ex.Message}"); }
    }

    /// <summary>此刻物理按住的修饰键里有没有 Ctrl（加载器的 GetKeyState 轮询，读"此刻按住"）。</summary>
    static bool HeldCtrl()
    {
        try { return (KeyUtils.Modifiers & ModifierKeys.Control) != 0; }
        catch { return false; }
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
