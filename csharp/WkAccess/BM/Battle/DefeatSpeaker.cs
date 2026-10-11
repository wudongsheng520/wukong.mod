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
/// 2026-10-01：不再走排队线（已整体下线），改回抢断式直接开口——排队线的自动补念会把同一句
/// 念两遍，详见 <see cref="OnBeKilled"/> 里的实机记录。
/// </summary>
public static class DefeatSpeaker
{
    // 延迟播报存活/代际：Stop 时作废在途延迟播报（热重载安全）
    static volatile bool _alive = true;
    static int _speechGen;

    static BGW_EventCollection? _global;
    static Del_Void_ActorActor? _onBeKilled;   // b1.EventDelDefine（cecilprobe 实锤，非嵌套委托）
    static bool _subscribed;

    /// <summary>被击杀事件订上了没有（2026-10-12 性能改造 §0.3：供 2 秒心跳做闸）。</summary>
    public static bool Subscribed => _subscribed;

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

            // 提示音播报（2026-09-27 捞回，原本 2026-09-21）：记下"最近这次击杀"的名字——击杀后
            // 约 0.1 秒那声 EVT_ui_hud_hint_travelnote_drop（游记/影神图新增条目）要认它，小怪一样
            // 算名字（图鉴新增多数就是打小怪开出来的）。放在 Boss/头目过滤之前，小怪也记。
            try { SoundHintSpeaker.NoteKill(EnvironmentScanner.ResolveUnitName(victim, out _)); } catch { }

            // 只播 Boss/头目（BossBar/EliteBar），小怪（EnemyBar）静默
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
            string speakText = $"已击败 {name}";
            A11yLog.Info($"[DefeatSpeaker] 已击败 {name}");
            // 复查记录 Ctrl+L（2026-10-01）：排队线下线后这句再没有"被掐自动补念"兜底，
            // 万一被别的即时播报掐掉，用户仍能在复查记录里翻到。
            SpeechHistory.Add(speakText);
            try { Defeated?.Invoke(name); } catch (Exception ex) { A11yLog.Warning($"[DefeatSpeaker] 击败通知异常: {ex.Message}"); }

            // 延迟 3.5s 播报：避开击杀瞬间的结算播报潮（等级提升/获得灵魄/掉落互相抢断）
            // 2026-09-23 曾改走排队线（A11y/SpeechQueue.cs），2026-10-01 按用户要求**整条排队线下线**：
            // 排队线那句"被抢断就排回队首补念一次"会让同一句话在耳朵里念两遍——实机 06:33:27.802
            //「已击败 地狼」开口 0.14 秒后被精魄自动收取「地狼，收取」抢断，06:33:29.403 整句又补念
            // 一遍；06:23 的「已击败 浪里个波」同样被导航"点3 右转"抢断后补念。用户拍板「不排队了」
            // （计划升级 NVDA 读屏后再用真实"是否正在念"重做播报协调），故本句回到抢断式直接开口：
            // 一次就是一次，绝不再重念。代价是被掐掉就没了 —— 所以上面补了 SpeechHistory.Add，
            // 复查记录 Ctrl+L 里仍翻得到这句。
            int gen = ++_speechGen;
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(3500);
                    if (gen != _speechGen || !_alive) return;   // 被新播报顶替 / mod 卸载 → 放弃
                    // 2026-10-07 改走被动播报通道：这句正是"掉落被念一半"的元凶（延迟 3.5 秒开口，
                    // 抢断后永不重念）。走哨子后它和掉落会**排队**念，不再互相掐。
                    FThreading.RunOnGameThread(() => PassiveSpeech.Announce(speakText));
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