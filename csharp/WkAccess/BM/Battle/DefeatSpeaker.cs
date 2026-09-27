using System;
using b1.EventDelDefine;
using WkAccess.A11y;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.BM.Battle;

/// <summary>
/// 击败播报（2026-09-04 改为事件驱动）：订阅游戏原生 Evt_BGW_BeKilled（被击杀事件），
/// Boss/头目被击败时播报"已击败 xxx"；小怪静默。
/// 换掉轮询血条的原因：轮询会把"玩家死亡导致 Boss 重置"误判成"击败"（假播报）；
/// 原生 BeKilled 只在单位真被击杀时触发，玩家死亡重置不触发——天然免疫假播报。
/// 实测（白衣秀士两阶段）：A=被击杀者(BossBar) B=击杀者(玩家)，A 直接读出名字+类型。
/// 延迟 3.5s 播报：避开击杀瞬间"等级提升/获得灵魄/掉落"播报潮互相抢断（带剧情结算的 Boss 掉落更晚）。
/// </summary>
public static class DefeatSpeaker
{
    // 延迟播报存活/代际：Stop 时作废在途延迟播报（热重载安全）
    static volatile bool _alive = true;
    static int _speechGen;

    static BGW_EventCollection? _global;
    static Del_Void_ActorActor? _onBeKilled;   // b1.EventDelDefine（cecilprobe 实锤，非嵌套委托）
    static bool _subscribed;

    /// <summary>订阅原生被击杀事件（SceneMonitor.OnTick 驱动，内部防重）。</summary>
    public static void TryInit(UObject context)
    {
        _alive = true;   // 热重载复位存活标志
        if (_subscribed) return;
        try
        {
            _global = BGW_EventCollection.Get(context);
            if (_global == null) return;
            _onBeKilled = OnBeKilled;
            _global.Evt_BGW_BeKilled += _onBeKilled;
            _subscribed = true;
            A11yLog.Info("[DefeatSpeaker] ✅ 已订阅 Evt_BGW_BeKilled（事件驱动击败播报）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatSpeaker] 订阅失败: {ex.Message}");
        }
    }

    /// <summary>Boss/头目被击败（参数=击败者名，未解析出来时为"头目"）。
    /// 导航侧订阅它做"打完就收工"（2026-09-19 第六章王灵官实测：击败只播报不通导航，
    /// 剧情 CG 把玩家挪到下一站后，剧情锁还指着旧竞技场坐标，声呐会把玩家往回带）。</summary>
    public static event Action<string>? Defeated;

    /// <summary>被击杀回调：A=被击杀者，B=击杀者（玩家）。只播 Boss/头目，小怪静默。</summary>
    static void OnBeKilled(AActor victim, AActor killer)
    {
        try
        {
            if (victim == null || victim.IsDestroyed) return;

#if !WKA_STABLE
            // 战斗捕获（Ctrl+W）：小怪在正常玩法里是静默的，捕获期间连小怪一起记进捕获文件
            // （名字/ResID/血条类型/距离/是否环境生物），供"打死怪之后发生了什么"复盘（2026-09-21）
            Diag.CaptureProbe.LogKill(victim, killer);
#endif

            // 提示音播报（2026-09-27 捞回，原本 2026-09-21）：记下"最近这次击杀"的名字——击杀后
            // 约 0.1 秒那声 EVT_ui_hud_hint_travelnote_drop（游记/影神图新增条目）要认它，小怪一样
            // 算名字（图鉴新增多数就是打小怪开出来的）。放在 Boss/头目过滤之前，小怪也记。
            try { SoundHintSpeaker.NoteKill(EnvironmentScanner.ResolveUnitName(victim, out _)); } catch { }

            // 只播 Boss/头目（BossBar/EliteBar），小怪（EnemyBar）静默
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(victim);
            if (bar == null) return;
            if (bar.BarType != BtlShare.EBGUBloodBarType.BossBar &&
                bar.BarType != BtlShare.EBGUBloodBarType.EliteBar) return;

            string name = EnvironmentScanner.ResolveUnitName(victim, out _);
            if (name == "怪物" || name == "NPC") name = "头目";   // 名字都没解析出来，退而求其次
            string speakText = $"已击败 {name}";
            A11yLog.Info($"[DefeatSpeaker] 已击败 {name}");
            try { Defeated?.Invoke(name); } catch (Exception ex) { A11yLog.Warning($"[DefeatSpeaker] 击败通知异常: {ex.Message}"); }

            // 延迟 3.5s 播报：避开击杀瞬间的结算播报潮（等级提升/获得灵魄/掉落互相抢断）
            // 2026-09-23 改走排队线（原来 interrupt:true 抢断）：实机日志 08:43:32.133 掉落排队线
            // 刚开口念「获得受蕴×1。获得玲珑内丹×1。获得铁石心×1」（自估 4.5 秒），
            // 32.156（=本行日志 +3.5s）这句抢断式开口，把掉落从第 23 毫秒处掐掉——用户"最后几个
            // 播报全没了"就是这个。现在它排队等掉落念完，不会掐别人；被抢也由排队线补念。
            int gen = ++_speechGen;
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(3500);
                    if (gen != _speechGen || !_alive) return;   // 被新播报顶替 / mod 卸载 → 放弃
                    FThreading.RunOnGameThread(() => SpeechQueue.Say(speakText, "击败"));
                }
                catch { }
            });
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DefeatSpeaker] 播报异常: {ex.Message}");
        }
    }

    /// <summary>热重载退订 + 作废延迟播报。</summary>
    public static void Stop()
    {
        if (_subscribed && _global != null)
        {
            if (_onBeKilled != null) { try { _global.Evt_BGW_BeKilled -= _onBeKilled; } catch { } }
        }
        _subscribed = false;
        _global = null;
        _onBeKilled = null;
        _alive = false;    // 作废挂起的延迟播报（防卸载后残留开口）
        _speechGen++;      // 代际 +1：所有在途延迟播报据此放弃
    }
}