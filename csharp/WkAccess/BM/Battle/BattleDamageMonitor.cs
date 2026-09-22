using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;

namespace WkAccess.BM.Battle;

/// <summary>
/// 战斗伤害事件监听：订阅 BGW_EventCollection.Evt_BGW_BeHurt（游戏线程回调），
/// 转发给 BattleSpeaker（合并窗口播报）。
/// 信号验证结论（2026-08-04 实测）：BBC 行为卡事件（Evt_BBC_OnMonsterBeHurted /
/// OnPlayerBeHurted）在客户端不触发；Evt_BGW_BeHurt 双向覆盖：
///   被击者=玩家 → 受击；攻击者=玩家 → 打怪。
///
/// 锁血锁蓝锁体力（Ctrl+H）也在这里，2026-09-18 由"轮询"改成"钩子"：
///   血量：受击事件（Evt_BGW_BeHurt）当场回满；
///   气力/体力：游戏对"它们少了"不发任何事件（BGW 事件表里没有属性变化类），改用属性容器
///         自带的变更通知 <c>BUC_AttrContainer.BindOneValueChanged</c>——游戏自己的
///         Boss 血条就是订阅它刷新的（AttrId 变了就重画）。我们挂同一个钩子：
///         三条一变就当场回满，零延迟、零轮询。
///   体力另加一道"闸"（2026-09-18 用户要求）：游戏自带的
///         <c>EBGUSimpleState.StaminaLock</c> 会让所有体力消耗直接失效，
///         这是游戏 GM 指令 b.LockStamina 用的同一个开关。钩子回满只在"值变了之后"补救，
///         而体力归零会当场触发 BUS_StaminaComp.OnStaminaDepleted（骑蟋蟀时等于被甩下来），
///         可能赶不上；加了闸就是"先扣不动"，双保险。
/// </summary>
public static class BattleDamageMonitor
{
    static BGW_EventCollection? _events;
    static bool _subscribed;

    /// <summary>秒怪开关（2026-08-11 用户需求：Ctrl+D 切换）。默认关闭 = 正常游戏；
    /// 开启后命中即秒（小怪/Boss/精英一律），跑图不被战斗耽误；关掉不跳剧情。</summary>
    public static bool OneHitKillEnabled;

    /// <summary>锁血锁蓝锁体力开关（2026-08-14 用户需求锁血；2026-09-18 用户要求扩成"锁血 + 锁蓝"，
    /// 同日再扩加体力）。默认关闭；开启后血/气力/体力一低于上限就当场填满（钩子驱动，不轮询），
    /// 体力另挂游戏自带的 StaminaLock 让消耗直接失效。教学序章不生效。</summary>
    public static bool LockVitalsEnabled;

    // ── 锁血锁蓝锁体力钩子（2026-09-18）───────────────────────────────────────
    // 为什么不轮询：轮询是"每 250ms 主动去问一次"，钩子是"游戏自己变了就叫我们"。
    // 游戏自己的 Boss 血条走的正是 BUC_AttrContainer.BindOneValueChanged，同一个通道。
    static BUC_AttrContainer? _hookedContainer;        // 当前挂着的属性容器（普通 C# 类，不是 UObject）
    static AActor? _hookedPawn;                        // 钩子挂在谁的容器上（换角色/变身/切图会换，要重挂）
    static Action<int, float, float>? _onAttrChanged;  // 强引用保存：取消绑定要传同一个委托实例
    static int _probeLogs;                             // 诊断：钩子回调日志预算（确认"钩子真会响"）
    static int _refillLogs;                            // 诊断：回满日志预算（确认"回满真生效"）

    static readonly int HpId = (int)EBGUAttrFloat.Hp;
    static readonly int MpId = (int)EBGUAttrFloat.Mp;
    static readonly int StaminaId = (int)EBGUAttrFloat.Stamina;

    /// <summary>尝试订阅（与 SceneMonitor/EnemyTracker 同模式：由场景 tick 反复调用，内部防重）。
    /// 注意：本方法在游戏线程被调用（订阅事件、挂钩子都要求游戏线程）。</summary>
    public static void TryInit(UObject context)
    {
        // 锁血锁蓝锁体力：换角色/变身/切图后属性容器会换，先保证钩子挂在当前这只 pawn 上。
        // 没开锁时第一行就 return；开着且没换人时也只做一次引用比对（外加体力那道闸的幂等补挂）。
        EnsureVitalsHook();

        if (_subscribed) return;
        try
        {
            _events = BGW_EventCollection.Get(context);
            if (_events == null) return;

            _events.Evt_BGW_BeHurt += OnBeHurt;
            _subscribed = true;

            A11yLog.Debug("[BattleDamageMonitor] ✅ 伤害事件订阅完成");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BattleDamageMonitor] 订阅失败: {ex.Message}");
        }
    }

    public static void Stop()
    {
        if (_events != null)
        {
            try
            {
                _events.Evt_BGW_BeHurt -= OnBeHurt;
            }
            catch { }
        }
        _events = null;
        _subscribed = false;

        UnhookVitals();

        // 热重载复位（2026-08-16 修复）：B1CSharpLoader 热重载时程序集复用，静态字段跨重载保留，
        // 若不清零，上次开启的秒怪/锁血会在 Ctrl+F5 后静默继续生效（玩家会误以为"没开却秒怪"）。
        // 复位到默认关闭，保证热重载后总是回到正常游戏。
        if (OneHitKillEnabled)
            A11yLog.Info("[BattleDamageMonitor] 热重载复位：秒怪开关已关闭");
        if (LockVitalsEnabled)
            A11yLog.Info("[BattleDamageMonitor] 热重载复位：锁血锁蓝锁体力开关已关闭");
        OneHitKillEnabled = false;
        LockVitalsEnabled = false;
    }

    /// <summary>通用被伤害（主路）：被击者=玩家 → 受击；攻击者=玩家 → 打怪。dmg&lt;=0（格挡/无伤）跳过。</summary>
    static void OnBeHurt(AActor victim, AActor attacker, float dmg)
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            bool hasPlayer = player != null && !player.IsDestroyed;
            if (!hasPlayer) return;

            if (ReferenceEquals(victim, player))
            {
                BattleSpeaker.OnPlayerDamage((int)dmg);
                TryLockVitals(player);
                return;
            }
            if (ReferenceEquals(attacker, player))
            {
                BattleSpeaker.OnMonsterDamage((int)dmg);
                TryOneHitKill(victim);
            }
        }
        catch { }
    }

    // ── 锁血锁蓝锁体力开关 / 钩子管理 ───────────────────────────────────────

    /// <summary>锁血锁蓝锁体力开关切换（Ctrl+H 调用）：开 → 挂属性变化钩子 + 挂体力闸，关 → 全摘。
    /// 按键回调不一定在游戏线程，所以挂/摘这一步丢回游戏线程执行（EnsureVitalsHook 幂等）。</summary>
    public static void SetLockVitals(bool on)
    {
        LockVitalsEnabled = on;
        if (on)
            FThreading.RunOnGameThread(EnsureVitalsHook);
        else
            FThreading.RunOnGameThread(UnhookVitals);
    }

    /// <summary>秒怪开关设置（设置菜单/快捷键共用入口；快捷键切换 = Set(!当前值)）。</summary>
    public static void SetOneHitKill(bool on) => OneHitKillEnabled = on;

    /// <summary>确保钩子挂在当前玩家的属性容器上（换角色/变身/切图后容器会换）。
    /// 幂等：已挂在当前这只 pawn 上就直接返回，只做一次引用比对（顺手补一下体力那道闸，
    /// 游戏在复活/切图后可能把 simpleState 清掉）。调用点都在游戏线程
    /// （场景监视器 tick / 受击回调 / 开关）。</summary>
    static void EnsureVitalsHook()
    {
        if (!LockVitalsEnabled) return;
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            if (ReferenceEquals(player, _hookedPawn) && _hookedContainer != null)
            {
                EnsureStaminaLock();
                return;
            }
            HookVitals(player);
        }
        catch { }
    }

    /// <summary>体力闸（幂等）：挂上游戏自带的 EBGUSimpleState.StaminaLock，
    /// 所有体力消耗（BUACStaminaCost）直接失效，体力根本扣不下去。
    /// 和游戏自己的 GM 指令 b.LockStamina 走同一个通道。</summary>
    static void EnsureStaminaLock()
    {
        try
        {
            var player = _hookedPawn;
            if (player == null || player.IsDestroyed) return;
            if (BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.StaminaLock)) return;
            BGUFunctionLibraryCS.BGUSetUnitSimpleState(player, EBGUSimpleState.StaminaLock, false);
            A11yLog.Info("[LockVitals] 🛡 体力闸已挂上（StaminaLock，体力不再被消耗）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LockVitals] 体力闸挂载失败: {ex.Message}");
        }
    }

    /// <summary>摘体力闸（关锁 / 换人 / 热重载 / 卸载）。只认我们记着的那个人，
     /// 不去查当前 pawn——换人瞬间查到的可能是新 pawn，旧 pawn 上那道闸就摘不掉了。</summary>
    static void RemoveStaminaLock()
    {
        try
        {
            var player = _hookedPawn;
            if (player == null || player.IsDestroyed) return;
            if (!BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.StaminaLock)) return;
            BGUFunctionLibraryCS.BGUSetUnitSimpleState(player, EBGUSimpleState.StaminaLock, true);
            A11yLog.Info("[LockVitals] 体力闸已摘掉（体力恢复正常消耗）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LockVitals] 体力闸摘除失败: {ex.Message}");
        }
    }

    /// <summary>挂钩子：取玩家身上的属性容器，订阅它的"任一属性变化"通知；顺手挂体力闸。</summary>
    static void HookVitals(AActor player)
    {
        UnhookVitals();
        try
        {
            var container = BGU_DataUtil.GetReadOnlyData<BUC_AttrContainer>(player);
            if (container == null)
            {
                A11yLog.Warning("[LockVitals] 属性容器读取失败，钩子没挂上（锁血锁蓝锁体力这次不生效）");
                return;
            }
            _onAttrChanged = OnAttrChanged;
            container.BindOneValueChanged(_onAttrChanged);
            _hookedPawn = player;
            _hookedContainer = container;
            _probeLogs = 0;
            _refillLogs = 0;
            A11yLog.Info("[LockVitals] ✅ 属性变化钩子已挂上（血/气力/体力变化由游戏通知，不再轮询）");
            EnsureStaminaLock();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LockVitals] 挂钩子失败: {ex.Message}");
        }
    }

    /// <summary>摘钩子 + 摘体力闸（关锁 / 换人 / 热重载 / 卸载）。</summary>
    static void UnhookVitals()
    {
        // 先摘闸再清引用：RemoveStaminaLock 要靠 _hookedPawn 才知道去摘谁身上的闸
        RemoveStaminaLock();
        try
        {
            if (_hookedContainer != null && _onAttrChanged != null)
                _hookedContainer.UnBindOneValueChanged(_onAttrChanged);
        }
        catch { }
        _hookedContainer = null;
        _hookedPawn = null;
        _onAttrChanged = null;
    }

    /// <summary>属性变化通知（游戏线程回调）。注意它对"任何属性"都会响（棍势、攻击力、
    /// 体力……），所以第一件事是按 attrId 过滤，只认血/气力/体力三条。
    /// 回调里写回属性会再次触发本回调，但那时新值已等于上限 → 第二次直接返回，不会递归下去。</summary>
    static void OnAttrChanged(int attrId, float oldValue, float newValue)
    {
        try
        {
            // 诊断日志（前几条，确认钩子真的会响）：把 attrId 打出来，和三条的编号对照
            if (_probeLogs < 6)
            {
                _probeLogs++;
                A11yLog.Info($"[LockVitals] 钩子回调: attrId={attrId} {oldValue:F0}→{newValue:F0}（血={HpId} 气力={MpId} 体力={StaminaId}）");
            }

            if (attrId != HpId && attrId != MpId && attrId != StaminaId) return;
            if (!LockVitalsEnabled) return;
            if (GameState.IsTutorialMap) return;

            var player = _hookedPawn;
            if (player == null || player.IsDestroyed) return;
            RestoreVitals(player);
        }
        catch { }
    }

    /// <summary>锁血（受击事件通道）：玩家受击瞬间回满，防被秒。顺带补挂钩子——
    /// 挨打是"玩家确实在场"的时刻，这一下能把换人/切图后没跟上的钩子补上。</summary>
    static void TryLockVitals(AActor player)
    {
        try
        {
            if (!LockVitalsEnabled) return;
            if (GameState.IsTutorialMap) return;
            EnsureVitalsHook();
            RestoreVitals(player);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LockVitals] 异常: {ex.Message}");
        }
    }

    /// <summary>回满血量、气力和体力（钩子回调 + 受击事件共用）：低于上限就设回上限。</summary>
    static void RestoreVitals(AActor player)
    {
        try
        {
            // 血量 = Hp/HpMax；气力 = Mp/MpMax（法术条，X 键状态播报里念的"蓝量"）；
            // 体力 = Stamina/StaminaMax（冲刺翻滚重击那条，158/8）
            RestoreAttr(player, EBGUAttrFloat.Hp, EBGUAttrFloat.HpMax, "血量");
            RestoreAttr(player, EBGUAttrFloat.Mp, EBGUAttrFloat.MpMax, "气力");
            RestoreAttr(player, EBGUAttrFloat.Stamina, EBGUAttrFloat.StaminaMax, "体力");
        }
        catch { }
    }

    /// <summary>单条属性回满：当前值低于上限就设回上限（上限 &lt;= 0 = 属性未就绪，跳过）。</summary>
    static void RestoreAttr(AActor player, EBGUAttrFloat cur, EBGUAttrFloat max, string label)
    {
        try
        {
            var maxValue = BGUFunctionLibraryCS.GetAttrValue(player, max);
            var curValue = BGUFunctionLibraryCS.GetAttrValue(player, cur);
            if (maxValue > 0 && curValue < maxValue)
            {
                BGUFunctionLibraryCS.BGUSetAttrValue(player, cur, maxValue);
                if (_refillLogs < 10)
                {
                    _refillLogs++;
                    A11yLog.Info($"[LockVitals] 回满{label}: {curValue:F0}→{maxValue:F0}");
                }
            }
        }
        catch { }
    }

    /// <summary>一棍秒怪（2026-08-11 用户需求：跑图效率）：命中即把目标血量归零，
    /// 小怪/Boss/精英一律秒（用户定稿"一棍下去就秒了"，不分敌种）。
    /// 原理：BGUSetAttrValue 设 Hp=0 → 游戏血量判定自动触发死亡。教学序章不生效。
    /// Ctrl+D 开关（OneHitKillEnabled）——关闭时完全正常游戏（不跳剧情）。</summary>
    static void TryOneHitKill(AActor victim)
    {
        try
        {
            if (!OneHitKillEnabled) return;
            if (GameState.IsTutorialMap) return;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(victim);
            if (bar == null || bar.IsDead) return;
            BGUFunctionLibraryCS.BGUSetAttrValue(victim, EBGUAttrFloat.Hp, 0f);
            A11yLog.Info($"[OneHitKill] 秒杀: {victim.GetName()}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[OneHitKill] 异常: {ex.Message}");
        }
    }
}
