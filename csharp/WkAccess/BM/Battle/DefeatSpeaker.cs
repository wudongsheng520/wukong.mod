using System;
using b1.EventDelDefine;
using WkAccess.A11y;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.BM.Battle;

/// <summary>
/// 击杀登记（2026-09-04 改为事件驱动）：订阅游戏原生 <c>Evt_BGW_BeKilled</c>（被击杀事件），
/// 把"哪只 Boss/头目被打死了"当场转给需要的模块。
///
/// <para><b>2026-10-13 起它不再开口播报</b>（用户拍板："一切按游戏的机制来，游戏说有横幅就有横幅，
/// 没有就不播报……老的那套击败播报撤掉，那个只是不靠谱的猜测"）。原来那句
/// 「已击败 XXX」是拿 <c>EnvironmentScanner.ResolveUnitName</c> 自己猜名字、
/// 再等 3.5 秒避开结算播报潮、最后走被动队列排队——三处都不靠谱：
/// 名字会被词条覆盖（沙二郎→沙国王父子 等 5 行）、屏幕不弹横幅的 26 行也会念、时机靠等。
/// 现在播报整体交给 <see cref="DefeatBannerSpeaker"/>（订横幅自己的事件 + 读横幅控件原文）。</para>
///
/// <para><b>保留的三件事</b>（它们要的是"哪个单位死了"，只有这条事件给得出）：
/// ① 影神图/游记新增提示音要认"最近这次击杀"（<see cref="SoundHintSpeaker.NoteKill"/>，小怪也算）；
/// ② 战斗闸门 <see cref="CombatGate.NotifyUnitKilled"/>；③ 战斗追踪 <see cref="CombatTracker.NotifyUnitKilled"/>。
/// 另外 <see cref="Defeated"/> 事件照发（导航"打完就收工" <c>NavMenu.OnBossDefeated</c> 靠它，
/// 那边按名字比对导航锁，用的正是这个**单位名**（不是横幅上的词条名），所以这里维持原样）。</para>
/// </summary>
public static class DefeatSpeaker
{
    static BGW_EventCollection? _global;
    static Del_Void_ActorActor? _onBeKilled;   // b1.EventDelDefine（cecilprobe 实锤，非嵌套委托）
    static bool _subscribed;

    /// <summary>被击杀事件订上了没有（2026-10-12 性能改造 §0.3：供 2 秒心跳做闸）。</summary>
    public static bool Subscribed => _subscribed;

    /// <summary>订阅原生被击杀事件（SceneMonitor.OnTick 驱动，内部防重）。</summary>
    public static void TryInit(UObject context)
    {
        if (_subscribed) return;
        try
        {
            _global = BGW_EventCollection.Get(context);
            if (_global == null) return;
            _onBeKilled = OnBeKilled;
            _global.Evt_BGW_BeKilled += _onBeKilled;
            _subscribed = true;
            A11yLog.Info("[DefeatSpeaker] ✅ 已订阅 Evt_BGW_BeKilled（击杀登记；播报由 DefeatBannerSpeaker 按横幅负责）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatSpeaker] 订阅失败: {ex.Message}");
        }
    }

    /// <summary>Boss/头目被杀（参数=单位名，未解析出来时为"头目"）。
    /// 导航侧订阅它做"打完就收工"（2026-09-19 第六章王灵官实测：击败只播报不通导航，
    /// 剧情 CG 把玩家挪到下一站后，剧情锁还指着旧竞技场坐标，声呐会把玩家往回带）。</summary>
    public static event Action<string>? Defeated;

    /// <summary>被击杀回调：A=被击杀者，B=击杀者（玩家）。只处理 Boss/头目，小怪静默。</summary>
    static void OnBeKilled(AActor victim, AActor killer)
    {
        try
        {
            if (victim == null || victim.IsDestroyed) return;

            // 提示音播报（2026-09-27 捞回，原本 2026-09-21）：记下"最近这次击杀"的名字——击杀后
            // 约 0.1 秒那声 EVT_ui_hud_hint_travelnote_drop（游记/影神图新增条目）要认它，小怪一样
            // 算名字（图鉴新增多数就是打小怪开出来的）。放在 Boss/头目过滤之前，小怪也记。
            try { SoundHintSpeaker.NoteKill(EnvironmentScanner.ResolveUnitName(victim, out _)); } catch { }

            // 只处理 Boss/头目（BossBar/EliteBar），小怪（EnemyBar）静默
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(victim);
            if (bar == null) return;
            if (bar.BarType != BtlShare.EBGUBloodBarType.BossBar &&
                bar.BarType != BtlShare.EBGUBloodBarType.EliteBar) return;

            // 2026-10-12：把"谁被打死了"当场转给这两个模块——此刻死者本人在手上，是唯一不需要
            // 再去找它的时机。
            //   · 战斗闸门：把死者记进"刚死的别算数"名单并立刻重算（否则尸体在缓存里还报"在交战"，
            //     事件驱动下再没人重算，闸门就挂着"在战斗中"下不来）。
            //   · 战斗追踪：念的正是它 → 当场收工（原来尸体还在缓存里的那 21 秒会一直念它方位）。
            try { CombatGate.NotifyUnitKilled(victim); } catch { }
            try { CombatTracker.NotifyUnitKilled(victim); } catch { }

            string name = EnvironmentScanner.ResolveUnitName(victim, out _);
            // 2026-10-08：名字链不再返回「怪物」，没真名时给的是等级兜底词（妖王/头目/小妖）——
            // 那就照念等级词（跟下键扫怪同一口径），只有 NPC 路径（任务人物没查出来）才退回「头目」。
            if (name == "NPC") name = "头目";

            // 2026-10-13：这里**不再播报**（原来那句 3.5 秒延迟 + 被动队列的「已击败 XXX」已整体撤掉，
            // 理由见类注释）。这一行只留档：它是"单位名"，可以跟 DefeatBannerSpeaker 那几行
            // 记下的"横幅上的词条名"对照（例如这里 沙二郎 / 横幅 沙国王父子）。
            A11yLog.Info($"[DefeatSpeaker] 击杀登记：{name}（Boss/头目；播报走 DefeatBannerSpeaker）");

            try { Defeated?.Invoke(name); } catch (Exception ex) { A11yLog.Warning($"[DefeatSpeaker] 击败通知异常: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatSpeaker] 击杀处理异常: {ex.Message}");
        }
    }

    /// <summary>热重载退订。</summary>
    public static void Stop()
    {
        if (_subscribed && _global != null)
        {
            if (_onBeKilled != null) { try { _global.Evt_BGW_BeKilled -= _onBeKilled; } catch { } }
        }
        _subscribed = false;
        _global = null;
        _onBeKilled = null;
    }
}
