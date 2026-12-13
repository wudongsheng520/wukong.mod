using b1.EventDelDefine;   // 2026-10-12 §2.3：Del_UnitDead / Del_Void_Actor
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 路标声呐（<b>2026-10-09 用户需求</b>；逐条口径与来龙去脉见 <c>docs/路标声呐-实施计划.md</c>）：
/// 把"刚扫到的那个目标"挂上声呐——<b>不锁定、不规划路线</b>，只是那个目标身上持续响方位声，
/// 跟着玩家转视角走；节拍随"玩家到目标的水平距离"变（<b>100 毫秒 × 1.06^(距离/3)</b>，
/// 约 150 米以外恒定 1.9 秒/声，曲线与两个物理边界见 <see cref="IntervalMs"/>）。
///
/// <para><b>用户原话</b>：「我扫到了一个怪物，注意，此时的我还没有锁定任何目标，只是扫到且停下来而已，
/// 然后我按下键盘的退格键，这个时候，那个被扫到的怪物就会响起这个路标声呐，注意，不需要规划路线，
/// 仅仅是那个被扫到的怪物身上会想起声呐而已……我是打算把这个声呐应用到所有可以被那三个按键扫描的目标」。</para>
///
/// <para><b>它跟回车是两条路</b>：回车（<c>KeyboardHotkeys.LockScannedTarget</c>）是"锁定刚扫到的那个"
/// ——怪走游戏原生锁定、建筑/交互物走 mod 锁槽<b>并规划路线</b>；本条是旁边那条：只挂声呐。</para>
///
/// <para><b>两个开关</b>（用户拍板，计划 §3.2）：
/// <list type="bullet">
/// <item><b>总开关</b>（设置菜单 →「导航辅助」→「路标声呐」，<c>nav.marker</c>，<b>默认关</b>，落盘）：关着时这一路整个不工作，
/// 退格照旧是"返回上一层"；</item>
/// <item><b>暂时开关</b>（运行时状态，不落盘）：退格 / 手柄 LT 短按切换。关着时扫到目标<b>不</b>响，
/// 打开时立刻钉住"最后扫到的那个目标"（没有就待命，下次扫到自动响）。</item>
/// </list>
/// <b>目标没了</b>（怪死/交互物被拿/actor 销毁/换图）→ 停响，<b>暂时开关保持开</b>：下一次扫到目标不用按退格就自动响
/// （用户口径：这是"自动解除"，与"手动关掉"区别对待——手动关掉后扫到目标不响，得再按一次）。</para>
///
/// <para><b>不写常规日志</b>（用户 2026-10-09 口径："也不用写什么日志"）：挂上、改钉、启停、每一次响铃
/// 都不留痕（只有退格那一下会留一行键盘轮询自己的 <c>[键位] 按下: 退格</c>，那是轮询器的通用痕迹，不是本类写的）。
/// 例外只有一处：<see cref="Poll"/> 里异常时留一行 Warning——33ms 一拍的循环里把异常整个吞掉，
/// 出了事就只剩"没声音"这一个线索。</para>
///
/// <para><b>线程</b>：所有对外方法都必须在<b>游戏线程</b>调用（要读 UE 接口：玩家位置、目标坐标、交互数据）。
/// <see cref="Poll"/> 由 <c>XInputPoller</c> 那段"与有没有手柄无关"的每拍记账经 <c>FThreading.RunOnGameThread</c> 驱动，
/// 33ms 一拍（键盘玩家照跑）。</para>
///
/// <para><b>坐标口径（2026-10-12 实机修）</b>：必须与三类扫描<b>同源</b>——走
/// <c>EnvironmentScanner.ResolveLiveTargetPos</c>，不能直接 <c>GetActorLocation</c>。
/// <b>起因</b>：玩家实测"路标声呐和扫描叮声是两个方向"，日志实证两条路对同一目标报出
/// <b>+34.8° / −1.0 m</b> 的常数偏差（六组全同）。根因是建筑（土地庙/打坐点）的 actor 原点
/// ≠ 真实交互点，扫描用 <c>ResolveBuildingPosition</c>（读 <c>BUC_RebirthPointData.RebirthPointRebirthTrans</c>）
/// 换过坐标、声呐没换——按代码公式反解六组数据，两点相距 <b>2.53 米</b>，站在 4 米外折算成约 35°；
/// 怪与交互物没有那份精确坐标，两条路本来就逐位一致（同一轮日志实测重合到 0.05° 以内）。</para>
///
/// <para><b>"目标还在不在"改事件主干 + 1 秒对账（2026-10-12 性能改造 §2.3）</b>：挂在目标上的三条订阅
/// （怪 → 目标自己事件集上的 <c>Evt_UnitDead</c>，声明 <c>b1\BUS_EventCollectionCS.cs:281</c>，
/// 发点 <c>BUS_BeAttackedComp.cs:209/223</c>；交互物 → 目标自己事件集上的 <c>Evt_TriggerFinishInteract</c>，
/// 声明 <c>:840</c>，发点 <c>InteractStepAction.cs:208</c>；交互物 → 目标
/// <c>BUC_InteractData.OnInteractUnitStatePersistentChg</c>，声明 <c>b1\BUC_InteractData.cs:233</c>，
/// setter 发起点 <c>:60-65</c> → <c>:318-322</c>，官方订阅 <c>BIS_PersistentECSDataSystem.cs:83-87</c>）
/// 一到就当场停响。<b>换不掉的</b>只剩"actor 销毁 / 组件没了 / 被挪走 50 米"——销毁标志留在
/// <see cref="Poll"/> 里当拍判（字段读，与改造前同成本；为什么 OnDestroyed 挂不上见 <see cref="Reconcile"/>
/// 的注释），其余几条（组件没了 / 交互计数 / 持久状态 / 挪走 50 米，与事件同一套判据）留给
/// <c>GameFrameTick</c> 上一条 <b>1 秒</b>对账（不是 <see cref="Poll"/> 那一拍；对账表里也再兜一道销毁标志）。
/// 采集物的 <c>Evt_PlayerCollectedV2</c> <b>不订</b>：它只在 <c>CollectiontType == Item</c> 分支发
/// （<c>BUS_CollectiontInteractComp.cs:327-332</c>），而同一拍 <c>Evt_TriggerFinishInteract</c> 已经覆盖
/// 交互完成，还省掉一条"挂玩家身上、换人得重订"的订阅。</para>
/// </summary>
internal static class WaypointSonar
{
    // ── 设置（唯一真相源是 SettingsRegistry，面板/落盘都在那边）──

    /// <summary>总开关（<c>nav.marker</c>，默认开）：关着时这一路整个不工作。
    /// <para>2026-12-13（v1.5.0）从"默认关"改成"默认开"（用户口径：默认设置要和他自己现在用的
    /// 那套一样，他存档里这条是 <c>true</c>）。注意默认开只等于"这一路是通的"——
    /// 真正的响铃还要玩家自己按退格/手柄 LT 打开<b>暂时开关</b>（<see cref="_temporaryOn"/>，不落盘）。</para></summary>
    public static bool Enabled = true;

    /// <summary>音量（<c>nav.markerVolume</c>，0~100，默认 100）：<b>乘在距离衰减之上</b>的系数，
    /// 与三类扫描音量同款做法——这一路响度照旧随距离衰减（每米 −6%，走
    /// <c>SpatialPingProvider.SetTargetCore</c> 那条曲线；玩家口径「音量随距离衰减是空间感的一大因素」），
    /// 但按"远处也要听得见"另调了两处（2026-10-09，都在 <c>SpatialBeep</c> 里）：<b>最轻档
    /// 0.15 → <c>MarkerGainFloor</c>（0.30）</b>、<b>不叠</b> 8 米以外那层"越远越闷"的额外压低
    /// （<c>SpatialPingProvider.ExtraFade = false</c>）。结果：<b>8 米以内一字未变</b>，
    /// 150 米外从近处的 1/11 变 1/3.3（−20.7 → −10.5 dB），远近落差仍在。
    /// 距离由节拍（0.3~1 秒）<b>与</b>响度一起表达，这个音量项是这两样之上的总倍数；
    /// 0 = 彻底静音（此时连播放器都不占，<see cref="SpatialBeep.PlayMarkerDedicated"/> 直接返回 false）。</summary>
    public static int Volume = 100;

    /// <summary>总开关落点（设置菜单/读配置都走它）。关掉 = 暂时开关一起复位、锚点清空、当场停响。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        if (on) return;
        _temporaryOn = false;
        ClearAnchor();
        StopSound();
    }

    /// <summary>音量落点（0~100，越界夹住）。</summary>
    public static void SetVolume(int percent)
    {
        Volume = percent < 0 ? 0 : (percent > 100 ? 100 : percent);
        SpatialBeep.SetMarkerVolume(Volume);
    }

    // ── 运行时状态（不落盘；热重载 = 新程序集 = 静态字段全重置，暂时开关自然回到"关"）──

    /// <summary>暂时开关（退格 / 手柄 LT 短按切换）。</summary>
    static bool _temporaryOn;

    /// <summary>当前钉着的目标（null = 待命：暂时开关开着但还没挂上目标）。</summary>
    static Anchor? _anchor;

    /// <summary>挂上时的地图编号（换图判定用；0=当时判不出，不参与比对）。</summary>
    static int _anchorMapId;

    /// <summary>上一次出声的时刻（UTC 毫秒；0 = 还没响过，第一拍立刻响）。</summary>
    static long _lastPingMs;

    /// <summary>换图判定的节流计数（每 30 拍 ≈1 秒查一次地图编号，不必 33ms 一问）。</summary>
    static int _mapCheckTick;

    /// <summary>最后挂上 / 改钉的时刻（UTC 毫秒；0 = 没挂）。给 <c>\</c> 那条"同级、后挂优先"的比较用（计划 §3.5）。</summary>
    public static long MarkerAttachedAtMs { get; private set; }

    /// <summary>钉着的目标 + 挂上那一刻的快照（判断"它没了"用）。</summary>
    sealed class Anchor
    {
        public ScanTarget Target = null!;
        public ScanKind Kind;
        /// <summary>交互物：挂上时的交互计数（-1 = 读不到）。被开/被捡后计数会变。</summary>
        public int InteractCounter = -1;
        /// <summary>交互物：挂上时的持久状态（null = 读不到）。门/机关这类"计数不变、本体不动"的靠它认出来。</summary>
        public EBGUInteractUnitState? InteractState;
        /// <summary>挂上那一刻这个交互物有没有 <c>BUC_InteractData</c> 组件。**这个标志必须记**：
        /// 交互物扫描的第二路（游戏交互清单 <c>InteractTracker.GetInteractables</c>）明确会给出"无组件但有交互数据"的
        /// 目标；不记的话，这类目标一挂上就会被下面那条"组件没了 = 被交互掉了"当场判死、一声都不响。</summary>
        public bool HadInteractData;
        /// <summary>事件已宣告"这个目标没了"（死 / 交互完成 / 持久状态变化，2026-10-12 §2.3）。
        /// 事件回调跑在游戏线程，只立旗；真正的清锚点仍由 <see cref="Poll"/>（33ms 那一拍）与
        /// <see cref="Reconcile"/>（1 秒对账）统一走，免得两处同时改锚点/停声。</summary>
        public bool GoneByEvent;
    }

    // ── 入口：退格 / 手柄 LT 短按 ─────────────────────────────────

    /// <summary>键盘退格（<see cref="UIActionBack.OnBackspace"/> 调）。返回 true = 这一下归路标声呐，
    /// 调用方<b>就此打住</b>，别再走"返回上一层"。
    /// <para>什么时候归它：总开关开着 + 此刻算"战斗主页面"（<see cref="MenuGate.CanOpenInBattle"/> 那四条判据：
    /// 游戏内 / 战斗主界面在台上 / 无输入型页面 / 游戏没在界面输入态）。<b>其它一切情况返回 false</b>，
    /// 退格照旧走 <see cref="UIActionBack"/> 那条路——一个字不改（用户口径，计划 §1.2 第 1 条）。</para>
    /// <para>这一下<b>不写日志、不播报</b>（计划 §3.3）。</para></summary>
    public static bool HandleBackspace()
    {
        if (!CanOperate()) return false;
        Toggle();
        return true;
    }

    /// <summary>手柄 LT 短按（两档通用；判定在 <c>XInputPoller</c>：按下→松开 ≤400ms 且按住期间没碰别的键）。
    /// 口径与退格完全一致（总开关 + 战斗主页面），区别只是"不吞键"——LT 那一下游戏照旧自己处理。</summary>
    public static void HandleGamepadTap()
    {
        if (!CanOperate()) return;
        Toggle();
    }

    /// <summary>此刻能不能动这一路：总开关开着 + 算"战斗主页面"。</summary>
    static bool CanOperate()
    {
        if (!Enabled) return false;
        return MenuGate.CanOpenInBattle(out _);
    }

    /// <summary>启停切换（两个入口共用这一支，行为必须一字不差）：
    /// 开着 → 关掉（停响、清锚点；之后扫到目标不自动响，得再按一次）；
    /// 关着 → 打开并<b>立刻钉住"最后扫到的那个目标"</b>，没有就待命（下次扫到自动响）。</summary>
    static void Toggle()
    {
        if (_temporaryOn)
        {
            _temporaryOn = false;
            ClearAnchor();
            StopSound();
            return;
        }
        _temporaryOn = true;
        var last = LastSpokenTarget(out var kind);
        if (last != null) Attach(kind, last);
    }

    /// <summary>"最后扫到的那个目标"：按 <see cref="EnvironmentScanner.LastSpokenKind"/> 取对应的那份记录
    /// （三个扫描指针步进各自留下的，空扫描不动它）。这一次会话还没扫过任何东西 → null。</summary>
    static ScanTarget? LastSpokenTarget(out ScanKind kind)
    {
        switch (EnvironmentScanner.LastSpokenKind)
        {
            case ScanKind.Building: kind = ScanKind.Building; return EnvironmentScanner.LastSpokenBuilding;
            case ScanKind.Interact: kind = ScanKind.Interact; return EnvironmentScanner.LastSpokenInteract;
            case ScanKind.Enemy: kind = ScanKind.Enemy; return EnvironmentScanner.LastSpokenEnemy;
            default: kind = ScanKind.Enemy; return null;
        }
    }

    // ── 入口：三类扫描真的念出一个目标 ────────────────────────────

    /// <summary>扫描指针步进真的念出一个目标后由 <see cref="EnvironmentScanner"/> 回调（空扫描不回调）。
    /// <b>暂时开关关着就什么都不做</b>（用户口径：手动关掉后扫到目标不响，得再按一次）；
    /// 开着 = 当场改钉到最新扫到的那个（用户口径，计划 §1.2 第 2 条）。</summary>
    public static void OnTargetSpoken(ScanKind kind, ScanTarget t)
    {
        if (!Enabled || !_temporaryOn) return;
        Attach(kind, t);
    }

    /// <summary>挂上 / 改钉。记下"挂上那一刻"的快照与时刻，并让下一拍立刻先响一声
    /// （不让用户等一个间隔才听见——按退格那一刻手上没有反馈是最难受的）。
    /// 挂上时目标就已经没了的（手动钉回一个早死掉的旧目标）→ 不钉，退回待命。</summary>
    static void Attach(ScanKind kind, ScanTarget t)
    {
        var a = new Anchor { Target = t, Kind = kind };
        if (kind == ScanKind.Interact && t.Actor != null)
        {
            try
            {
                var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(t.Actor);
                if (idata != null)
                {
                    a.HadInteractData = true;
                    a.InteractCounter = idata.InteractCounter;
                    a.InteractState = idata.InteractUnitStatePersistent;
                }
            }
            catch { }
        }
        _anchor = a;
        _anchorMapId = MapBoundsProvider.CurrentMapId();
        _lastPingMs = 0;                 // 立刻响（见上面那句注释）
        MarkerAttachedAtMs = NowMs();
        // 2026-10-12 §2.3：改钉的那一瞬间就把"目标还在不在"的事件订阅挂到新目标上，并起 1 秒对账
        // （换钉一个已经没了的旧目标 → 下面的 IsGone 会当场退回待命，订阅/对账也一并撤掉）。
        if (t.Actor != null) { SubscribeTarget(kind, t.Actor); EnsureReconcile(); }
        // 兜一道：手动按退格"钉回最后扫到的那个"时，那个目标可能早就没了（被打死/被捡走/换了图）。
        // 钉一个已经不存在的目标 = 响一声就停，用户听到的是"按了有反应但位置是错的"，不如干脆不钉
        // ——退回"待命"，下一次扫到目标照样自动响（暂时开关是开着的）。
        if (IsGone(a)) ClearAnchor();
    }

    // ── 每拍（游戏线程，33ms）────────────────────────────────────

    /// <summary>这一拍值不值得跑：声呐开着（或临时开着）且钉着目标。
    /// <b>2026-10-12 性能改造 §0.1</b>：以前不论开关，<c>XInputPoller</c> 每拍都无条件投一趟
    /// <see cref="Poll"/>（关着的时候进去第一句就 return，可跨线程往返已经发生）。
    /// 现在投递方先问这一句——只读 mod 自己的字段，一个 UE 接口都不碰。</summary>
    public static bool NeedsTick => Enabled && _temporaryOn && _anchor != null;

    /// <summary>跟方位、算节拍、响铃、盯"目标还在不在"。由 <c>XInputPoller</c> 每拍调用
    /// （那段"与有没有手柄无关"的记账，键盘玩家照跑）。<b>2026-10-12 §第 4 批</b>起那一拍
    /// 已经跑在游戏线程上（游戏每帧泵按 33ms 节流），所以这里是直调、不再有跨线程投递。</summary>
    public static void Poll()
    {
        try
        {
            if (!Enabled || !_temporaryOn) return;                  // 关着：一拍都不干
            if (!GameState.IsInGame) { ClearAnchor(); return; }      // 离开游戏（主菜单/加载）：目标算没了
            if (Paused()) return;                                    // CG / 菜单 / 输入型页面：暂停（锚点留着，回来继续响）
            var a = _anchor;
            if (a == null) return;                                   // 待命：等下一次扫描

            if (++_mapCheckTick >= 30)                               // ≈1 秒查一次图号
            {
                _mapCheckTick = 0;
                if (MapChanged()) { ClearAnchor(); return; }          // 换图：自动解除
            }
            // 目标还在不在（2026-10-12 §2.3）：主干是挂在目标上的三条事件订阅，这里只剩两条最便宜的判据
            // ——"事件已宣告"（字段读）与"actor 销毁标志"（字段读，成本与改造前 33ms 一拍那份相同）；
            // 组件查询 / 挪走 50 米那两条搬到 1 秒对账表（GameFrameTick），不再每 33ms 摸 UE 接口。
            if (a.GoneByEvent) { ClearAnchor(); return; }             // 死 / 交互完成 / 持久状态变化：当拍停响
            var liveActor = a.Target.Actor;
            if (liveActor != null && liveActor.IsDestroyed) { ClearAnchor(); return; }

            var t = a.Target;
            var player = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (player == null) return;
            // 活体实时跟人（怪在跑，叮声跟着走）。**必须走 ResolveLiveTargetPos**（2026-10-12 实机修）：
            // 建筑（土地庙/打坐点）的 actor 原点 ≠ 真实交互点，CollectBuildings 用的是
            // ResolveBuildingPosition（读 BUC_RebirthPointData.RebirthPointRebirthTrans）——反解实测两点
            // 相距 2.53 米，站 4 米外折算成约 35° 方位差（用户口径"路标声呐和扫描叮声是两个方向"）。
            // 本函数与扫描/锁定/传送同源；怪与交互物没有那份精确坐标，函数原样返回 actor 位置、行为不变。
            var pos = t.Actor != null ? EnvironmentScanner.ResolveLiveTargetPos(t.Actor) : t.Position;
            double dx = pos.X - player.Value.X, dy = pos.Y - player.Value.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy) / 100.0;      // 水平距离（忽略高低差，与三类扫描报距离同一把尺子）
            double az = EnvironmentScanner.RecalcAzimuth(pos);       // 方位口径与扫描/锁定那套同一个（含玩家朝向）

            long now = NowMs();
            if (now - _lastPingMs >= IntervalMs(dist))
            {
                _lastPingMs = now;
                SpatialBeep.PlayMarkerDedicated(az, dist);            // 到点了：响一声新的
            }
            else
            {
                SpatialBeep.UpdateMarkerAzimuth(az, dist);            // 正响着的那一声：方位每拍跟一次（33ms，比计划要的 50ms 还密）
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路标声呐] 巡检异常: {ex.Message}");
        }
    }

    /// <summary>该不该响（暂停判据，计划 §3.2/§3.7）：剧情 CG、mod 自己的门（设置菜单/复查门/剧情站点菜单/传送确认）、
    /// 游戏的输入型页面或界面输入态 → 暂停（<b>锚点留着</b>，回到战斗主页面继续响）。
    /// <para><b>判据本体 2026-10-09 搬到 <see cref="MenuGate.OffBattleMain"/></b>：用户当天要求「声呐信标和路标声呐一样，
    /// 只能在战斗主界面中被触发」，声呐信标（<c>NavigationBeacon</c>）的"响"要用逐字同一份，两处共用一份、不许各写一套
    /// （本方法现在只是那一句的门面，行为一字未变）。</para>
    /// <para>与 <see cref="CanOperate"/> 的区别：那边决定"按键算不算数"（只认战斗主页面）；
    /// 这边决定"已经挂着的那一声还响不响"。</para></summary>
    static bool Paused() => MenuGate.OffBattleMain(out _);

    /// <summary>换图了吗（比对挂上时记的图号）。当时判不出（0）或现在判不出（0）→ 不算换图，别拿读不到当证据。</summary>
    static bool MapChanged()
    {
        int cur = MapBoundsProvider.CurrentMapId();
        return cur != 0 && _anchorMapId != 0 && cur != _anchorMapId;
    }

    /// <summary>响铃节拍（毫秒声呐间隔）——<b>2026-10-12 玩家逐轮算账后的最终口径（方案 B）</b>：
    /// 按<b>比例</b>走的一条指数曲线，<b>100 毫秒 × 1.06^(距离/3)</b>，涨到
    /// <see cref="MaxIntervalMs"/>（1900ms）封顶：
    /// <code>
    /// 0 米 → 100ms    3 米 → 106ms    18 米 → 142ms    45 米 → 240ms
    /// 60 米 → 321ms   100 米 → 697ms  150 米 → 1842ms  约 152 米起一律 1900ms
    /// </code>
    /// 也就是"每靠近 3 米快 6%"（每远 3 米间隔 ×1.06）；摊到每米是 ×1.0196128。
    /// 整条曲线 18.4 倍（100 → 1842），0~150 米内<b>每一米都在变</b>，近端 100 毫秒贴着地板，
    /// 远端写死 ⇒ 同一段距离在任何地图上节拍都一样（旧版远端跟着地图尺寸走，换图就变）。
    /// <para><b>为什么换掉前面那两版</b>（最初版：≤3 米 300ms → 扫建筑半径 80~400 米 1000ms 线性；
    /// 试行版：100ms + 每米 20ms、45 米封顶）。玩家反馈三条："近距离频率还不够快""远近对比不明显"
    /// "不够线性"——算下来是同一个病根，<b>斜率形状不对</b>：最初版每米只涨 <b>4.6 毫秒</b>
    /// （700 毫秒摊在 150 米上）⇒ 3→5 米只差 9ms（听不出）、30 米以后基本就平了、整条只有 3.3 倍；
    /// 试行版斜率够了（160→1000 = 6.25 倍）但 <b>45 米就封顶</b> ⇒ 45~150 米这段"百米开外"和
    /// "眼前 45 米"听到的完全一样。这一版按比例涨、封顶推到约 150 米，两处都补上了。
    /// 定案参数 / 逐格表 / 取舍 / 验收见 <c>docs\路标声呐-实施计划.md</c> §十。</para>
    /// <para><b>两个物理边界（不是没调的空间，是撞墙了）</b>：
    /// ① 驱动它的基础巡检是 <c>XInputPoller</c> 的 <b>33 毫秒</b>一拍，判定是
    /// <c>now - _lastPingMs &gt;= IntervalMs(距离)</c> ⇒ 所有实际间隔只落在 33 的整数倍上。
    /// 响铃后会把 <c>_lastPingMs</c> 重置成当下，所以<b>间隔是稳定的</b>：近端 100 毫秒落地即
    /// <b>99 毫秒（≈10.1 声/秒）</b>，不存在"99/132 交替"（早先这里写过"单次抖 33 毫秒"，
    /// 那是错的，2026-10-12 订正）。再想快就得动整条基础巡检（会牵连锁定巡检、
    /// 方向播报一串东西），不为一个声呐动它。
    /// ② 音频缓冲 150 毫秒（NAudio 300ms 延迟 ÷ 2 块）：间隔再短就是"上一声没放完就掐掉换新的"。
    /// 也就是说近端 100 毫秒已经贴着地板，<b>不要再往下调</b>。</para></summary>
    static int IntervalMs(double distMeters)
    {
        const double NearMs = 100.0, FactorPer3m = 1.06, MetersPerStep = 3.0;
        if (distMeters < 0) distMeters = 0;
        double ms = NearMs * Math.Pow(FactorPer3m, distMeters / MetersPerStep);
        return (int)Math.Round(Math.Min(ms, MaxIntervalMs));
    }

    /// <summary>最慢档（毫秒）：等于"100 毫秒 × 1.06^(距离/3)"涨到<b>约 152 米</b>的那个值
    /// （150 米算得 1842ms，152 米 1915ms ⇒ 实际在 152 米触顶）。
    /// 约 150 米以外节拍不再变慢（继续响，不静音、不自动停）。</summary>
    const double MaxIntervalMs = 1900.0;

    // ── "目标还在不在"的事件主干（2026-10-12 性能改造 §2.3）────────────────

    static BUS_GSEventCollection? _subCol;
    static Del_UnitDead? _onTargetDead;            // 怪：目标自己集子上的 Evt_UnitDead
    static Del_Void_Actor? _onTargetFinished;      // 交互物：目标自己集子上的 Evt_TriggerFinishInteract
    static BUC_InteractData? _subData;
    static Action<EBGUInteractUnitState, EBGUInteractUnitState>? _onTargetStateChg;
    static bool _firstEventLogged;
    static bool _subLogged;                        // 订阅成功的 Info 只写第一行（换钉只留 Debug）
    static GameFrameTick.Entry? _reconcileEntry;   // 1 秒对账（挂上目标才登记，清锚点就摘表）

    /// <summary>把"目标没了"的事件挂到目标自己身上（先退订旧目标）。只订有反编译实锤的两类：
    /// 怪 → <c>Evt_UnitDead</c>（声明 <c>b1\BUS_EventCollectionCS.cs:281</c>，发点在被打者自己的集合上，
    /// <c>BUS_BeAttackedComp.cs:209/223</c>；订阅范式 <c>BUS_DeadComp.cs:99</c>）；
    /// 交互物 → <c>Evt_TriggerFinishInteract</c>（声明 <c>:840</c>，发点 <c>InteractStepAction.cs:208</c>）
    /// + <c>BUC_InteractData.OnInteractUnitStatePersistentChg</c>（声明 <c>BUC_InteractData.cs:233</c>，
    /// setter 发起点 <c>:60-65</c> → <c>:318-322</c>）。建筑（土地庙/打坐点）不会"被拿"，
    /// 只认销毁与换图——交给 1 秒对账与 <see cref="MapChanged"/>。</summary>
    static void SubscribeTarget(ScanKind kind, AActor actor)
    {
        UnsubscribeTarget();
        if (actor == null) return;
        try
        {
            if (kind == ScanKind.Enemy || kind == ScanKind.Interact)
            {
                var col = BUS_EventCollectionCS.Get(actor);
                if (col != null)
                {
                    var target = actor;
                    if (kind == ScanKind.Enemy)
                    {
                        // 载荷里的 EDeadReason 用不上（任何死法都算"目标没了"），lambda 省掉枚举类型名
                        // （该枚举的声明不在现有反编译产物里，见报告），形参类型由 Del_UnitDead 推出。
                        _onTargetDead = (attacker, reason, dmgId, stiff, am, req, isDot, abnormal) => OnTargetGone(target);
                        col.Evt_UnitDead += _onTargetDead;   // 只能 +=（官方 Delegate.Combine）
                    }
                    else
                    {
                        _onTargetFinished = _ => OnTargetGone(target);   // 载荷=玩家，用不上；只认"这个单位交互完成了"
                        col.Evt_TriggerFinishInteract += _onTargetFinished;
                    }
                    _subCol = col;
                }
            }
            if (kind == ScanKind.Interact)
            {
                var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                if (data != null)
                {
                    var target = actor;
                    _onTargetStateChg = (oldValue, newValue) => OnTargetGone(target);
                    data.OnInteractUnitStatePersistentChg += _onTargetStateChg;   // C# event：+= / -= 都行
                    _subData = data;
                }
            }
            if (_subCol != null || _subData != null)
            {
                // 订阅成功一行 Info（只第一行；之后每次换钉只留 Debug——扫目标时指针步进会一路改钉，
                // 每步一行 Info 会把日志刷爆，与用户"这一路不写常规日志"的口径也冲突）。
                string what = $"[路标声呐] ✅ 已订阅目标事件（{KindName(kind)}："
                              + (kind == ScanKind.Enemy ? "Evt_UnitDead" : "Evt_TriggerFinishInteract + 持久状态变化")
                              + "）—— 目标没了当场停响";
                if (_subLogged) A11yLog.Debug(what);
                else { _subLogged = true; A11yLog.Info(what); }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路标声呐] 目标事件订阅失败（1 秒对账照跑）: {ex.Message}");
        }
    }

    static void UnsubscribeTarget()
    {
        try
        {
            if (_subCol != null)
            {
                if (_onTargetDead != null) _subCol.Evt_UnitDead -= _onTargetDead;
                if (_onTargetFinished != null) _subCol.Evt_TriggerFinishInteract -= _onTargetFinished;
            }
            if (_subData != null && _onTargetStateChg != null)
                _subData.OnInteractUnitStatePersistentChg -= _onTargetStateChg;
        }
        catch { }
        _subCol = null;
        _subData = null;
        _onTargetDead = null;
        _onTargetFinished = null;
        _onTargetStateChg = null;
    }

    /// <summary>事件宣告"这个目标没了"。只在它还<b>正是当前钉着的那个</b>时生效
    /// （换钉之后迟到的老订阅回调不许误杀新锚点）。真正的清锚点在 <see cref="Poll"/> 那一拍
    /// ——所有锚点变更只走一个出口，免得事件回调与 33ms 循环两处同时改状态。</summary>
    static void OnTargetGone(AActor target)
    {
        if (!_firstEventLogged)
        {
            _firstEventLogged = true;
            A11yLog.Info("[路标声呐] 📣 首次收到目标事件：目标\"还在不在\"已由事件宣告（1 秒对账只剩换不掉的判据）");
        }
        var a = _anchor;
        if (a == null || target == null) return;
        if (!ReferenceEquals(a.Target.Actor, target)) return;
        a.GoneByEvent = true;
    }

    /// <summary>1 秒对账登记（挂上/改钉目标时调；已在表里就什么都不做）。</summary>
    static void EnsureReconcile()
    {
        if (_reconcileEntry != null) return;
        _reconcileEntry = GameFrameTick.Register("路标声呐-目标对账", 1000, Reconcile);
    }

    static void DropReconcile()
    {
        if (_reconcileEntry == null) return;
        GameFrameTick.Unregister(_reconcileEntry);
        _reconcileEntry = null;
    }

    /// <summary>1 秒对账（游戏线程；挂在这张表上而不是 <see cref="Poll"/> 那一拍）：交互物那条走
    /// <see cref="InteractGone"/> 的<b>全套判据</b>（组件没了 / 计数变了 / 持久状态变了 / 挪走 50 米）
    /// ——事件主干给即时性，这份给覆盖面（事件没覆盖到的支路 1 秒内照样停；组件已经在手，多两次比较零成本）；
    /// 另外兜一道 actor 销毁与事件旗。
    /// <b>为什么销毁也在这张表里</b>（2026-10-12 用反编译器实核）：引擎侧 <c>AActor.OnDestroyed</c>
    /// 挂不上托管处理器——它是只读属性（get 返回缓存的 <c>FActorDestroyedSignature</c>，无 setter，
    /// 写不了 <c>+=</c>），而唯一入口 <c>FDelegateBase&lt;T&gt;.Bind(handler)</c> 要求处理器是某个
    /// UObject 上的原生 UFunction（<c>LookupTable.GetFunctionAddress</c> 里
    /// <c>target = del.Target as UObject</c> + <c>FindFunction</c>），兜底的 <c>BindHook</c> 又只对游戏
    /// 自己 <c>RegisterUIDelegateConvertor</c> 开过口的委托类型生效（<c>b1\BGW_ScriptMgr.cs:70-95</c>，
    /// 全仓没有调用点）。</summary>
    static void Reconcile()
    {
        try
        {
            if (!Enabled || !_temporaryOn) return;          // 关着/待命：零工作
            var a = _anchor;
            if (a == null) return;
            if (a.GoneByEvent) { ClearAnchor(); return; }   // 33ms 那一拍多半已经清了，这里补一道
            var actor = a.Target.Actor;
            if (actor == null) return;                      // 静态坐标目标：只认换图（Poll 里 ≈1 秒查一次图号）
            if (actor.IsDestroyed) { ClearAnchor(); return; }
            if (a.Kind == ScanKind.Interact && InteractGone(a, actor)) ClearAnchor();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路标声呐] 目标对账异常: {ex.Message}");
        }
    }

    /// <summary>扫描类型中文名（只用在订阅日志里）。</summary>
    static string KindName(ScanKind kind) => kind switch
    {
        ScanKind.Building => "建筑",
        ScanKind.Interact => "交互物",
        ScanKind.Enemy => "怪物",
        _ => kind.ToString(),
    };

    // ── "目标没了"的判据 ─────────────────────────────────────────

    /// <summary>钉着的目标是不是没了。<b>2026-10-12 §2.3 起只在"挂上那一刻"用一次</b>
    /// （钉一个早没了的旧目标就不钉）——巡检那条已经改事件主干 + 1 秒对账。
    /// actor 为 null 的静态坐标目标查不出"没了"（真没了的场景——换图——
    /// 由 <see cref="MapChanged"/> 兜住），一律按"还在"算。</summary>
    static bool IsGone(Anchor a)
    {
        var actor = a.Target.Actor;
        if (actor == null) return false;
        if (actor.IsDestroyed) return true;      // 销毁：拾取类被拿走后销毁、换图后旧 actor 销毁都走这一条
        return a.Kind switch
        {
            ScanKind.Interact => InteractGone(a, actor),
            ScanKind.Enemy => EnemyGone(actor),
            _ => false,                          // 建筑（土地庙/打坐点）：不会"被拿"，只认销毁与换图
        };
    }

    /// <summary>交互物"被拿/被开/被触发"了没有（<b>两个调用点</b>：挂上那一刻"先看看还在不在"，
    /// 以及 1 秒对账那一拍保覆盖面；2026-10-12 §2.3 起 33ms 巡检不再调它——即时性由事件主干负责）。
    /// <para><b>口径 = <c>NavMenu.PollSlot</c> 的交互物那一套</b>（2026-08-09 / 08-31 / 09-25 三次实机修出来的）：
    /// 组件没了 / 交互计数变了 / 持久状态变了 / 宝箱采集物被挪走 50 米以上。</para>
    /// <para><b>为什么不用 <see cref="EnvironmentScanner.IsInteractDone"/></b>（计划稿 §3.7 原本那么写）：
    /// 那份口径自己在注释里写明<b>宝箱上是假信号</b>——它认的 <c>BeforeInactive</c> 是"此刻不可交互"的默认桶，
    /// 一份"开局什么都没做"的存档里就有 180 条记录落在这个值上（两个概览为此已改成只认 3）。
    /// 照它判，用户一扫到没开的箱子就会当场"自动解除"、一声都不响。所以这里改用锁定巡检那套实测可靠的判据
    /// ——不另起炉灶，就是搬 <c>NavMenu.PollSlot</c> 已经在用的同一份算法。</para></summary>
    static bool InteractGone(Anchor a, AActor actor)
    {
        var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
        if (idata == null)
        {
            // 挂上时就没有组件（游戏交互清单那一路找来的目标）→ 不能拿"组件没了"当判据，只认销毁那条
            if (!a.HadInteractData) return false;
            return true;                         // 挂上时还在、现在没了 = 被交互掉了（拾取类可能直接销毁，IsDestroyed 那条已覆盖）
        }
        if (a.InteractCounter >= 0 && idata.InteractCounter != a.InteractCounter) return true;
        if (a.InteractState.HasValue && idata.InteractUnitStatePersistent != a.InteractState.Value) return true;
        return InteractMovedFar(a, actor, idata);
    }

    /// <summary>采集物/宝箱被采集/打开后会被挪到远处（偏离挂上时的位置 &gt;50 米）：位置判据单拎出来，
    /// "挂上那一刻"与"1 秒对账"共用一份（与 <c>NavMenu.PollSlot</c> / 慢表那份同口径）。</summary>
    static bool InteractMovedFar(Anchor a, AActor actor, BUC_InteractData idata)
    {
        var type = idata.InteractiveUnitCommDesc?.InteractType;
        if (type is EInteractType.Collection or EInteractType.StandardObj or EInteractType.StrangeBox)
        {
            var p = actor.GetActorLocation();
            double dx = p.X - a.Target.Position.X, dy = p.Y - a.Target.Position.Y;
            if (Math.Sqrt(dx * dx + dy * dy) / 100.0 > 50.0) return true;
        }
        return false;
    }

    /// <summary>怪"没了"了没有（死）。口径与 <see cref="WorldEntityScanner"/> 的活体判定同源：
    /// <list type="bullet">
    /// <item>血条亮着（BarType ≠ None）→ 看血量：归零 = 尸体。血条那个 <c>IsDead</c> 标志<b>不用</b>
    /// （实测误报两次：广智战前状态、玩家死亡重置都会把活怪标成"死"，见 WorldEntityScanner 那段注释）；</item>
    /// <item>血条没点亮（第六章花果山天兵那类：BarType=None、血量恒 0）→ 问游戏自己的死亡判断
    /// <c>BGUIsUnitDead</c>——就是 WorldEntityScanner 补漏那条用的同一个接口。</item>
    /// </list></summary>
    static bool EnemyGone(AActor actor)
    {
        try
        {
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar != null && bar.BarType != BtlShare.EBGUBloodBarType.None)
                return bar.BloodBarPercent <= 0f;
            return actor is BGUCharacterCS c && BGUFunctionLibraryCS.BGUIsUnitDead(c);
        }
        catch { return false; }
    }

    // ── 给 \ / 手柄短按上键 那条路用（计划 §3.5）──────────────────

    /// <summary>把当前钉着的目标包成一个<b>只读</b> <see cref="NavMenu.NavPoint"/> 交给 <c>SpeakTarget</c> 播报：
    /// 不装锁槽、不起导航、不参与"再按一次=解锁"——跟"游戏原生锁"那条（<c>NavMenu.NativeLockPoint</c>）同款，
    /// 于是念的口径与锁定目标<b>一字不差</b>（名字，血量%，方位，距离N米）。
    /// null = 没钉着（暂时开关关着 / 待命 / 目标已没）→ 调用方自然回落到锁定那一根。</summary>
    public static NavMenu.NavPoint? CurrentMarkerPoint()
    {
        var a = _anchor;
        if (a == null || !Enabled || !_temporaryOn) return null;
        var t = a.Target;
        if (t.Actor != null && t.Actor.IsDestroyed) return null;   // 已没（下一拍巡检会清锚点，这里先挡一道）
        return new NavMenu.NavPoint
        {
            Name = t.Name,
            X = t.Position.X, Y = t.Position.Y, Z = t.Position.Z,
            Actor = t.Actor,       // 活体：SpeakTarget 会现取实时坐标与血量
        };
    }

    // ── 收尾 ─────────────────────────────────────────────────────

    /// <summary>清锚点 + 把"最后挂上时刻"抹掉（声呐那一根不再参与 <c>\</c> 的"后挂优先"比较）。
    /// 2026-10-12 §2.3：目标级事件订阅与 1 秒对账表都在这里一起撤——清锚点全 mod 只有一个出口，
    /// 订阅跟着它走，不会漏退。</summary>
    static void ClearAnchor()
    {
        _anchor = null;
        _anchorMapId = 0;
        _lastPingMs = 0;
        MarkerAttachedAtMs = 0;
        UnsubscribeTarget();
        DropReconcile();
    }

    static void StopSound()
    {
        try { SpatialBeep.StopMarkerDedicated(); } catch { }
    }

    /// <summary>卸载 / 总开关关掉时收工：复位所有运行时状态并停掉第三路声道。</summary>
    public static void Stop()
    {
        Enabled = false;
        _temporaryOn = false;
        ClearAnchor();
        StopSound();
    }

    /// <summary>现在（UTC 毫秒）。<b>与 <c>NavMenu.NoteLockAttached</c> 必须用同一个时钟</b>
    /// （两边要比"谁后挂"；Environment.TickCount 会绕圈，跨圈比较会翻车）。</summary>
    static long NowMs() => DateTime.UtcNow.Ticks / 10000;
}
