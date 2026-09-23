using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Battle;

/// <summary>
/// 群殴模式（2026-09-24 用户需求，**只做 A 方案**：只按住毛猴的寿命，不改数值、不做自动补召）：
/// 开着的时候，玩家自己召唤出来的身外身法毛猴不会因为「时间到」而消失，直到关掉开关。
///
/// ── 原理（2026-09-24 反编译 b1.Native / BtlSvr.Main 实锤）──
/// ① 毛猴是游戏「召唤系统」管的普通召唤物：放身外身法 → 技能效果发一条召唤请求 →
///    BGS_SummonManagerSystem 建 FSummonInstance，每只毛猴 = 一个 FServantInstanceBase，
///    身上带「能活多久」= AliveTime（来自数据表 FUStSummonCommDesc.SummonAliveTime，
///    天赋「每级少许增加毛猴的维持时间」/泡酒物加的就是这个数）。
/// ② 「时间到就消失」由 FServantInstanceBase.FServantPhaseProcessor_Unit.TickPhase 判定：
///        CurrentAliveTime += DeltaTime;
///        if (!bCantAliveTimeOver &amp;&amp; AliveTime &gt;= 0f &amp;&amp; CurrentAliveTime &gt;= AliveTime) → 进 LifeOver（消失）
///    所以只要把 bCantAliveTimeOver 按成 true，寿命判定就永远不成立 —— 这正是**游戏自己的**
///    「寿命不许结束」口径：BUS_BeImmobilizedComp 在单位被定身时就是这么把召唤物保住的
///    （解除定身时再置回 false）。
/// ③ 本类的做法：开关开着时每 1 秒在游戏线程把场上毛猴的 bCantAliveTimeOver 按成 true；
///    关掉时置回 false。两个要点：
///    · 关掉后它们为什么「立刻」消失：CurrentAliveTime 在按住期间照常累计（被按住的只是
///      「判定成不成立」），一放开下一帧就满足 CurrentAliveTime &gt;= AliveTime → 走游戏自己的
///      LifeOver/消失动作，**不是我们手动删的**（所以不会有硬删导致的残留/报错）。
///    · 常态零写入：只在「还不是 true」时才写；关着的时候定时器第一行就返回，连游戏线程都不投递。
/// ④ 只认毛猴，不碰别的召唤物：按 resId 白名单过滤 10011 / 10013 —— 游戏单位表里这两条的
///    单位类型都是 PlayerSummon、死亡配置都是
///    /Game/00MainHZ/Characters/Wukong/SummonMonkey/UDDConfig_Wukong_FS_dep01（FS = 分身），
///    就是身外身法吹出来的那几只（第三方「大圣完全体」mod 直呼召唤用的也是 SummonID 1001101）。
///    同族还有 10014（表里没抓到它的死亡配置行，身份**未证实**）→ 先不接管：真机上如果它也是
///    毛猴，日志会打「见到召唤物 resId=10014」，拿到证据往 <see cref="MonkeyResIds"/> 加一行即可。
///    精魄/石蛛/鼠司空那类召唤物（单位表里带 PlayerBar）一律不动。
///
/// ── 为什么不换别的做法 ──
/// 取数据走游戏自己的 API：BGU_DataUtil.GetGameStateReadonlyData&lt;IBGC_SummonData, BGC_SummonData&gt;(player)
/// → GetSummonInstancesBySummoner(玩家 guid) → ServantInstances，全是 public；跟 mod 现有读血条
/// （BUC_UnitBarInfoData）/属性（BUC_AttrContainer）同一个程序集、同一条通道 —— 不需要 Harmony 补丁、
/// 不需要抢组件、不改游戏文件、不碰 pak、不写存档。
///
/// ── 边界（2026-09-24 与用户确认过，本轮明确不做）──
/// · 毛猴**被打死**：管不了（本功能只管「时间到」，不管「被打死」）。要「不死」得另做回血方案。
/// · 传送/换图、读档、土地庙调息、剧情过场、玩家死亡复活：游戏自己会整体清场，常驻随之结束，
///   要重新放一次身外身法（自动补召 = 用户暂缓的 C 方案，本轮不做）。
/// · 场上常驻会不会占住召唤名额导致「再吹一次吹不出来」：待实测（游戏里有召唤数量检查代码
///   BAID_CheckSummonAmount）。两种结果都不影响「一直存续」这个目标。
///
/// ── 性能 ──
/// 每秒 1 次、对象数 = 玩家自己的召唤物（通常 1 条召唤记录 4 只毛猴）、常态零写入；
/// 关着时零成本。对比：游戏自己每帧都在遍历所有召唤物跑 Tick，我们这点是噪声级。
/// </summary>
public static class SummonKeeper
{
    /// <summary>轮询间隔（毫秒）。1 秒足够：毛猴寿命是几十秒量级，晚一秒按住不会掉；
    /// 口径与 2026-08-27 给「无限隐身」做过的优化一致（250ms → 1s 低频兜底）。</summary>
    const int PollIntervalMs = 1000;

    /// <summary>存活心跳日志节流（毫秒）：有毛猴时常驻一条，便于事后从日志核对。</summary>
    const int StatusLogIntervalMs = 10000;

    /// <summary>毛猴 resId 白名单（见类注释 ④）。</summary>
    static readonly int[] MonkeyResIds = { 10011, 10013 };

    static Timer? _pollTimer;
    static volatile bool _started;
    static volatile bool _enabled;

    /// <summary>见过的非毛猴召唤物 resId（只记一次，真机核对用）。只在游戏线程访问。</summary>
    static readonly HashSet<int> _seenOtherResIds = new();

    static int _lastStatusLogTick;
    static int _lastHeldCount = -1;
    static bool _degradeLogged;

    /// <summary>本轮这一趟是干什么的：周期兜底 / 开关打开 / 开关关闭。</summary>
    enum PassReason { Periodic, Enable, Disable }

    /// <summary>群殴模式开关（设置菜单/快捷键共用入口；真值在 SettingsRegistry 那边的 WkConfig）。</summary>
    public static bool Enabled => _enabled;

    /// <summary>mod Init 时调用（热重载会再调一次）。启动 1 秒轮询；若配置里是开着的一开始就接管一次。
    /// 关着的时候定时器回调第一行就返回，不投递游戏线程（零开销，同 InvisibleMonitor 的写法）。</summary>
    public static void TryInit()
    {
        _started = true;
        if (_pollTimer == null)
        {
            _pollTimer = new Timer(_ =>
            {
                try
                {
                    if (!_enabled) return;   // 关着 = 零开销
                    FThreading.RunOnGameThread(() => Pass(PassReason.Periodic));
                }
                catch { }
            }, null, PollIntervalMs, PollIntervalMs);
        }
        A11yLog.Info("[SummonKeeper] 群殴模式轮询已启动（1000ms，关着时不投递游戏线程）");
        if (_enabled) FThreading.RunOnGameThread(() => Pass(PassReason.Enable));
    }

    /// <summary>mod DeInit 时调用。</summary>
    /// <remarks>只停轮询，**不释放**已经按下的标记。原因：热重载（Ctrl+F5）时新实例会立刻重新接管，
    /// 这里若先放开、游戏恰好插一帧 Tick，毛猴就当场消失（用户会以为"热重载把猴子弄没了"）。
    /// 开关关着时本来就没有标记可释放；真卸载 mod 后残留的标记会被游戏自己清场（换图/复活/过场）带走。</remarks>
    public static void Stop()
    {
        _started = false;
        try { _pollTimer?.Dispose(); } catch { }
        _pollTimer = null;
        A11yLog.Info("[SummonKeeper] 群殴模式轮询已停止");
    }

    /// <summary>开关入口（设置菜单与 Ctrl+X 共用，走 SettingsRegistry.SetBool → 这里）。
    /// 改完立刻在游戏线程跑一趟：开 = 当场接管场上已有的毛猴；关 = 当场放开（它们按游戏自己的流程散去）。</summary>
    public static void SetEnabled(bool on)
    {
        if (_enabled == on) return;   // 值没变（冷启动贴配置值 / 菜单里设同值）→ 不重复干活
        _enabled = on;
        try { FThreading.RunOnGameThread(() => Pass(on ? PassReason.Enable : PassReason.Disable)); }
        catch (Exception ex) { A11yLog.Warning($"[SummonKeeper] 切换异常: {ex.Message}"); }
    }

    /// <summary>一趟干活：数出玩家自己的召唤物 → 毛猴按需按住/放开，其余只记一次日志。</summary>
    static void Pass(PassReason reason)
    {
        try
        {
            if (!_started) return;
            if (reason == PassReason.Periodic && !_enabled) return;

            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;

            var data = BGU_DataUtil.GetGameStateReadonlyData<IBGC_SummonData, BGC_SummonData>(player);
            if (data == null)
            {
                if (!_degradeLogged)
                {
                    _degradeLogged = true;
                    A11yLog.Warning("[SummonKeeper] 取不到召唤数据（GameState 的 IBGC_SummonData 为空）"
                                    + "→ 本功能自动跳过，其余功能不受影响");
                }
                return;
            }

            string guid = BGU_DataUtil.GetActorGuid(player);
            if (string.IsNullOrEmpty(guid)) return;

            data.GetSummonInstancesBySummoner(guid, out var instances);
            if (instances == null) return;

            int held = 0;       // 当前被按住的毛猴（含已到点但被拦住没消失的）
            int changed = 0;    // 本轮真正改写标记的只数
            int released = 0;   // 本轮放开的只数

            for (int i = 0; i < instances.Count; i++)
            {
                var inst = instances[i];
                if (inst == null) continue;
                var servants = inst.ServantInstances;
                if (servants == null) continue;

                for (int j = 0; j < servants.Count; j++)
                {
                    var s = servants[j];
                    if (s == null) continue;

                    int res = s.ServantResId;
                    if (!IsMonkey(res))
                    {
                        NoteOtherResId(res);
                        continue;
                    }

                    // 已经在走消失/已死/已销毁的：不碰（按住了也回不来，反而可能打断消失流程）
                    var phase = s.ActualPhase;
                    if (phase == EServantPhase.LifeOver || phase == EServantPhase.Dead || phase == EServantPhase.Destroyed)
                        continue;

                    if (reason == PassReason.Disable)
                    {
                        if (s.bCantAliveTimeOver) { s.bCantAliveTimeOver = false; released++; }
                    }
                    else
                    {
                        if (!s.bCantAliveTimeOver) { s.bCantAliveTimeOver = true; changed++; }
                        if (s.bCantAliveTimeOver) held++;
                    }
                }
            }

            if (reason == PassReason.Enable && held > 0)
                SpeakAfterToggle($"已接管{held}只毛猴");
            else if (reason == PassReason.Disable && released > 0)
                SpeakAfterToggle("毛猴已收回");

            if (changed > 0 || released > 0)
                A11yLog.Info($"[SummonKeeper] 群殴模式{(reason == PassReason.Disable ? "放开" : "按住")}毛猴: "
                             + $"本轮{changed + released}只，当前按住{held}只");

            // 存活心跳（10 秒一条，只在有毛猴时打）：事后能从日志核对「毛猴活过了原版寿命」
            if (held > 0)
            {
                int now = Environment.TickCount;
                if (_lastHeldCount != held || now - _lastStatusLogTick >= StatusLogIntervalMs)
                {
                    _lastStatusLogTick = now;
                    _lastHeldCount = held;
                    A11yLog.Info($"[SummonKeeper] 毛猴常驻中: {held} 只");
                }
            }
            else if (_lastHeldCount > 0)
            {
                _lastHeldCount = 0;
                A11yLog.Info("[SummonKeeper] 场上已无毛猴（被打死或游戏自己清场）");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SummonKeeper] 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static bool IsMonkey(int res)
    {
        for (int i = 0; i < MonkeyResIds.Length; i++)
            if (MonkeyResIds[i] == res) return true;
        return false;
    }

    /// <summary>见过的非毛猴召唤物（每个 resId 只记一次）：真机上核对「哪些召唤物被我们放过了」。</summary>
    static void NoteOtherResId(int res)
    {
        if (res == 0 || _seenOtherResIds.Contains(res)) return;
        _seenOtherResIds.Add(res);
        A11yLog.Info($"[SummonKeeper] 见到召唤物 resId={res}（非毛猴，不接管）");
    }

    /// <summary>开关动作的补充播报：接在设置项自己的「群殴模式：开/关」后面念（interrupt=false，不抢断）。
    /// 只在「真的接管了 / 真的收回了」时才出声——冷启动贴配置值时场上没毛猴，不会出声。</summary>
    static void SpeakAfterToggle(string text)
    {
        try { A11yTolk.Speak(text, interrupt: false); }
        catch (Exception ex) { A11yLog.Warning($"[SummonKeeper] 播报异常: {ex.Message}"); }
    }
}
