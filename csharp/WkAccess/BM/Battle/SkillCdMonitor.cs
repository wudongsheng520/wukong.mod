using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Battle;

/// <summary>
/// 技能无冷却开关（2026-09-24 用户需求：Ctrl+U 切换，设置菜单 → 战斗辅助 → 技能无冷却）。
///
/// <para><b>来源：这是游戏自己的"取消技能CD"官方做法，不是我们发明的。</b>
/// 反编译 <c>BtlSvr.Main.dll</c> 拿到两段铁证：</para>
///
/// <para>① 判定点 —— <c>b1.GSSkillCastChecker.CheckCoolDown()</c> 的头 4 条 IL：</para>
/// <code>
///   call   GSSkillCastChecker::get_SimpleStateData()
///   ldc.i4.s 33                                   // EBGUSimpleState.CancelSkillCD
///   callvirt IBUC_SimpleStateData::HasSimpleState(EBGUSimpleState)
///   brfalse.s IL_0011
///   ldc.i4.1 / ret                                // 有 33 号状态 → 直接返回"冷却检查通过"
///   ...（后面才是真正去查 IBUC_SkillInstsData::GetSkillCooldownTime）
/// </code>
/// <para>也就是说：<b>身上挂着 33 号 SimpleState，技能冷却判定当场短路为"没CD"</b>。
/// <c>CheckPreCoolDown()</c> 同样是这 4 行（前置CD一起免疫）。</para>
///
/// <para>② 官方开关 —— <c>b1.BGWConsoleCommands.OnGSCancelSkillCD(IntPtr)</c>（游戏控制台指令，参数默认 1）：
/// <c>UGameplayStatics.GetAllActorsOfClass(GetThis(), UClass.GetClass&lt;BGUPlayerCharacterCS&gt;())</c>
/// 拿到<b>全部玩家角色</b>，逐个 <c>BGUSetUnitSimpleState(actor, 33, arg&lt;=0)</c>。
/// 注意它取的是 <c>BGUPlayerCharacterCS</c> 而<b>不是全部单位</b> —— 官方口径就是"只给玩家免CD，敌人照常"。
/// 另外 <c>b1.GSGameCoustomConfig.CancelSkillCD</c>（dev 配置）走的是另一条路：
/// <c>BUS_UnitStateSystem.OnBeginPlay</c> 里 <c>if (DebugConfig.CancelSkillCD) OnUnitSimpleStateSet(33, false)</c>
/// —— 那是"每个单位出生都挂"，开了敌人也没CD，<b>所以我们不用它，只用它的做法</b>。</para>
///
/// <para>写法照抄 <see cref="InvisibleMonitor"/>（同一条通道、同一个坑）：先 <c>BGUHasUnitSimpleState</c>
/// 查后 <c>BGUSetUnitSimpleState(player, CancelSkillCD, false)</c> 设，保证状态层数恒为 1；
/// 1 秒轮询 + 切场景/传送落地即时重挂，兜住"过场把状态清掉"。</para>
///
/// <para><b>2026-09-24 用户实机实测结论</b>：<b>战斗技能的冷却确实免了</b>——核心目的达成，
/// 用户明确说"够用了"，所以功能就此定稿，不再深挖其他类别（法宝那种走另一条链路
/// <c>IBUC_SkillInstsData::GetSkillCooldownTime</c> / <c>FaBaoCoolDownPercentage</c> 的
/// 是否也免，本次没有逐一验证，<b>不要按"全都免"来宣传</b>）。</para>
///
/// <para><b>只挂当前操控的这只 pawn</b>：变身/换角色后控的是另一只，轮询会自己追上；
/// 关开关时除了当前 pawn，还会把上一次挂过的那只一起清（变身期间按关，原身被收起来
/// 不在 controlled pawn 上，不清的话变回来会"还无CD"）。</para>
/// </summary>
public static class SkillCdMonitor
{
    static Timer? _pollTimer;
    static bool _started;

    /// <summary>上一次确认挂上状态的 pawn（用于①只在换人时打一条日志 ②关开关时连它一起清）。</summary>
    static AActor? _lastApplied;

    /// <summary>技能无冷却开关（设置菜单 / Ctrl+U 共用）。默认关闭。</summary>
    public static bool Enabled;

    /// <summary>技能无冷却开关设置（设置菜单/快捷键共用入口）：开 → 游戏线程挂状态，关 → 摘状态。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        if (on) FThreading.RunOnGameThread(Poll);
        else FThreading.RunOnGameThread(Remove);
    }

    /// <summary>启动轮询兜底定时器（游戏线程重挂状态）。
    /// 低频兜底（1s）：状态被清的时机是过场/切场景，那种时候 <see cref="SceneMonitor"/> 会即时重挂，
    /// 平时的 1s 只是兜"变身/复活换了 pawn"这类没事件的换人。</summary>
    public static void TryInit()
    {
        if (_started) return;
        _started = true;
        _pollTimer = new Timer(_ =>
        {
            try
            {
                if (!Enabled) return;   // 未开启不投递游戏线程（零开销）
                FThreading.RunOnGameThread(Poll);
            }
            catch { }
        }, null, 1000, 1000);
        A11yLog.Debug("[SkillCd] ✅ 技能无冷却轮询已启动 (1000ms)");
    }

    /// <summary>切场景/传送落地后即时重挂（SceneMonitor 事件回调调用，与隐身同一批调用点）。</summary>
    public static void ResumeAfterSceneChange()
    {
        if (!Enabled) return;
        try { FThreading.RunOnGameThread(Poll); } catch { }
    }

    public static void Stop()
    {
        _started = false;
        try { _pollTimer?.Dispose(); } catch { }
        _pollTimer = null;
        // 关闭时摘掉状态，防热重载残留（新实例按 WkConfig 再贴回来）
        try
        {
            if (Enabled)
                FThreading.RunOnGameThread(Remove);
        }
        catch { }
        Enabled = false;
        _lastApplied = null;
    }

    /// <summary>轮询兜底（游戏线程）：开启期间持续确保 33 号状态在玩家身上。</summary>
    public static void Poll()
    {
        try
        {
            if (!Enabled) return;
            if (GameState.IsTutorialMap) return;   // 教学序章没技能，别去碰（与隐身同口径）
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            Apply(player);
        }
        catch { }
    }

    /// <summary>挂状态（先查后设，保证层数恒为 1）。</summary>
    static void Apply(AActor player)
    {
        bool changed = !ReferenceEquals(_lastApplied, player);
        _lastApplied = player;
        if (BGUFunctionLibraryCS.BGUHasUnitSimpleState(player, EBGUSimpleState.CancelSkillCD)) return;
        BGUFunctionLibraryCS.BGUSetUnitSimpleState(player, EBGUSimpleState.CancelSkillCD, false);
        if (changed)
            A11yLog.Info("[SkillCd] ✅ 技能无冷却：已给当前玩家挂上 CancelSkillCD(33)");
    }

    /// <summary>摘状态（先查后删）：当前操控的 pawn + 上一次挂过的那只（覆盖变身期间关开关）。</summary>
    public static void Remove()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            Clear(player);
            if (_lastApplied != null && !ReferenceEquals(_lastApplied, player))
                Clear(_lastApplied);
        }
        catch { }
        _lastApplied = null;
    }

    /// <summary>清掉某只单位身上的 33 号状态（幂等；传 null/已销毁 直接返回）。</summary>
    static void Clear(AActor? unit)
    {
        try
        {
            if (unit == null || unit.IsDestroyed) return;
            if (!BGUFunctionLibraryCS.BGUHasUnitSimpleState(unit, EBGUSimpleState.CancelSkillCD)) return;
            BGUFunctionLibraryCS.BGUSetUnitSimpleState(unit, EBGUSimpleState.CancelSkillCD, true);
        }
        catch { }
    }
}
