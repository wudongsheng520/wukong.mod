using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.A11yMod.Patches;
using WkAccess.BM.Battle;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;
using System.Threading;

namespace WkAccess.BM;

public static partial class SceneMonitor
{
    static Timer? _fallbackTimer;
    static bool _timerStarted;

    // ── §0.3 订阅重试闸（2026-10-12 性能改造）─────────────────────────────────
    // 这些模块的 Subscribe/TryInit 原来是"每 2 秒无条件再来一次 + 引用比对"。现在分两态：
    //   ① 还没订上 → 1/2/4/8/16/30 秒退避重试（覆盖"mod 比世界先起来"那一段）；
    //   ② 订上了 → 停表；只在换图/新世界那几拍被 ResetSubscribeGates() 放行一次做对账
    //      （各模块的 TryInit 本来就是"事件集引用换了才重订"）。
    // ⚠ 失败路径上还干着真活的（CombatGate、AttackAlertMonitor 的全场扫描那类）**不套退避**，
    // 仍旧 2 秒一次——退避只用在"失败 = 只是没订上"的地方。
    static readonly RetryGate _gateMonitor = new();
    static readonly RetryGate _gateBattleDamage = new();
    static readonly RetryGate _gateAttackAlert = new();
    static readonly RetryGate _gateCg = new();
    static readonly RetryGate _gateDefeat = new();
    static readonly RetryGate _gateDefeatBanner = new();   // 击败横幅原生事件（2026-10-13，独立一条闸）
    static readonly RetryGate _gateChapterCard = new();   // 章节开头播报的 UI 事件集订阅（2026-11-03，独立一条闸）
    static readonly RetryGate _gateTipsSpeaker = new();    // 加载小贴士播报的加载屏事件订阅（2026-11-07，独立一条闸）
    static readonly RetryGate _gateLoadingAnnouncer = new();  // 加载中/加载完成播报（2026-12-13，独立一条闸）
    static readonly RetryGate _gateSoundHint = new();
    static readonly RetryGate _gateKeyboard = new();
    static readonly RetryGate _gateMouse = new();
    static readonly RetryGate _gateXInput = new();
    static readonly RetryGate _gateRightKeys = new();   // 右侧键（右Shift/右Ctrl）的按键事件订阅（2026-12-14，独立一条闸）

    /// <summary>一个"订阅重试闸"：到点才允许再试一次；订上了就永久停表。</summary>
    sealed class RetryGate
    {
        const int BaseMs = 1000, MaxMs = 30000;
        long _nextMs;   // TickCount 口径；long.MaxValue/2 = 停表（有符号比较，TickCount 回绕也不影响）
        int _fails;

        /// <summary>到点了吗（<paramref name="nowMs"/> = Environment.TickCount）。</summary>
        public bool Due(long nowMs) => nowMs - _nextMs >= 0;

        /// <summary>订上了：不再周期性重试（对账靠换图那几拍）。</summary>
        public void Ok() { _fails = 0; _nextMs = long.MaxValue / 2; }

        /// <summary>没订上：下一拍延后 1→2→4→8→16→30 秒。</summary>
        public void Fail(long nowMs)
        {
            if (_fails < 6) _fails++;
            _nextMs = nowMs + Math.Min(BaseMs << (_fails - 1), MaxMs);
        }

        /// <summary>换图/新世界/卸载：放行一次对账。</summary>
        public void Reset() { _fails = 0; _nextMs = 0; }
    }

    /// <summary>跑一次订阅尝试（0.3）：订上了停表，没订上按退避再来。</summary>
    static void TrySubscribe(RetryGate gate, long nowMs, UObject? world, string warn,
                             Action<UObject> tryInit, Func<bool> subscribed)
    {
        if (world == null || !gate.Due(nowMs)) return;
        try { tryInit(world); }
        catch (Exception ex) { A11yLog.Warning($"[SceneMonitor] {warn}: {ex.Message}"); }
        GateTick(gate, nowMs, subscribed());
    }

    /// <summary>按"订上了没有"更新闸。</summary>
    static void GateTick(RetryGate gate, long nowMs, bool ok)
    {
        if (ok) gate.Ok();
        else gate.Fail(nowMs);
    }

    /// <summary>换图 / 新世界 / 无缝过渡 / 传送落地：把全部订阅闸放行一次。
    /// 这些时候事件集对象可能换了（TryInit 内部按引用比对会重订），也是"订上之后"
    /// 唯一还会去对账的时机（2026-10-12 §0.3）。</summary>
    internal static void ResetSubscribeGates()
    {
        _gateMonitor.Reset();
        _gateBattleDamage.Reset();
        _gateAttackAlert.Reset();
        _gateCg.Reset();
        _gateDefeat.Reset();
        _gateDefeatBanner.Reset();
        _gateChapterCard.Reset();
        _gateTipsSpeaker.Reset();
        _gateLoadingAnnouncer.Reset();
        _gateSoundHint.Reset();
        _gateKeyboard.Reset();
        _gateMouse.Reset();
        _gateXInput.Reset();
        _gateRightKeys.Reset();
    }

    public static void StartFallbackTimer()
    {
        if (_timerStarted) return;
        _timerStarted = true;
        _fallbackTimer = new Timer(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    // 2026-10-12 性能改造 §0.2：这一拍只取一次 World，往下传
                    // （WkUtils.GetWorld() 内部是 GCHelper.FindRef(FGlobals.GWorld)，没有缓存）
                    var world = WkUtils.GetWorld();
                    // §0.3：这三路（键盘/鼠标/手柄开关键）也改走"订上就停表、没订上退避、换图对账"
                    long gateMs = Environment.TickCount;
                    TrySubscribe(_gateKeyboard, gateMs, world, "键盘按键事件订阅失败",
                        KeyboardPoller.TryInit, () => KeyboardPoller.Subscribed);
                    TrySubscribe(_gateMouse, gateMs, world, "鼠标按键事件订阅失败",
                        MouseHoldKeys.TryInit, () => MouseHoldKeys.Subscribed);
                    TrySubscribe(_gateXInput, gateMs, world, "手柄开关键事件订阅失败",
                        XInputPoller.TryInitKeyEvents, () => XInputPoller.Subscribed);
                    TrySubscribe(_gateRightKeys, gateMs, world, "右侧键事件订阅失败",
                        RightSideKeys.TryInit, () => RightSideKeys.Subscribed);
                    OnTick(1.0f, world);
                });
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[SceneMonitor] 定时器回调异常: {ex.Message}");
            }
        }, null, 5000, 2000);
        A11yLog.Debug("[SceneMonitor] ⏱ 后备定时器已启动 (间隔 2s)");
    }

    static DateTime _lastFsmCheck = DateTime.MinValue;
    /// <summary>全局状态机钩子的命中次数（0 = 一次都没响过 → 每秒巡检照旧跑，绝不出现"没人判场景"）。
    /// 2026-10-12 性能改造 §六·决策 2。</summary>
    static int _fsmHookHits;
    static readonly DateTime _startedAt = DateTime.UtcNow;
    static bool _hookSilentLogged;

    /// <summary>全局状态机"换状态那一刻"（<c>GlobalFsmStatePatch</c> 的后置）→ 当拍重判一次场景。
    /// 这是 2026-10-12 起场景判定的<b>主驱动</b>，替掉原来每秒读一次 FSM 的那支巡检。
    /// <para>还没就绪（事件集/生命期管理器没拿到）时<b>不记命中</b>：让每秒巡检继续兜着，
    /// 直到真的判过一次场景为止。</para></summary>
    public static void NotifyFsmStateChanged()
    {
        if (_lifeTime == null) return;
        ApplyFsmScene();
        if (++_fsmHookHits == 1)
            A11yLog.Info("[SceneMonitor] ✅ 状态机钩子已命中（场景判定改成换状态当拍生效，每秒巡检退居兜底）");
    }

    /// <summary>2 秒心跳。<paramref name="world"/> 由调用方（后备定时器）取一次传进来——
    /// 2026-10-12 性能改造 §0.2：原来这一拍自己直接取 5 次 <c>WkUtils.GetWorld()</c>（无缓存）。</summary>
    public static void OnTick(float deltaTime, UObject? world)
    {
        // 滑块界面检测（亮度调整）：2026-10-10 性能改造删掉这里的 Poll——
        // 改由 UIInitSetting.ShowBriAnim / ShowPbSettingAnim 两个后置补丁驱动（§四.6·6.3）
        // 页面提示检测（用户协议等固定流程页的进入播报）
        PageHintDetector.Poll();

        // 学习天赋页详情播报（进入时朗读面板内容）
        LearnTalentAnnouncer.Poll();

        // 弹窗引导自动朗读：2026-10-10 性能改造删掉这里的 Poll——
        // 改挂 UIGuidePopbox.UpdatePageContent 后置（正文刚写完就念，晚绑定不用再等，§四.6·6.2）

        // 教学/技能习得弹窗朗读（2026-08-10）：2026-10-10 性能改造 §四.6·6.1 把全项目唯一那支
        // 无条件常驻的 200ms 表整支删掉——五件事各自改订阅，通用兜底路径改成"页面激活窗口表"

        // 土地庙商店页朗读（2026-08-11）：2026-10-10 性能改造删掉这里的 Poll——
        // 那支 200ms 表改成订 prop（ShopType/SecTabIdx/确认页 Goods|Num），见 §四.8

        // 土地庙拾遗=精魂收集 / 兵器铸造 / 装备铸造 / 精魂强化 / 根器（2026-10-10 性能改造 §四.6·6.5）：
        // 这五支 Poll 六改后只剩"补登记/收摊"（只比一个类名字符串），登记主线是各自的
        // Evt_UIActived 与页面构造钩子 → 从 2 秒节拍里整支摘掉

        // 种植页朗读（2026-09-10）：2026-10-10 性能改造删掉这里的 Poll——
        // 那支 100 ms 表不读任何 prop，结构自检 + 页名补播已改成进页时的一次性动作（§四.8）

        // 土地庙炼精=精魂强化页朗读（2026-08-16）：2026-10-10 起 Poll 已删（见上一条注释）

        // 炼丹-药方/炼丹主页朗读（2026-08-18）：2026-10-10 性能改造删掉这里的 Poll——
        // 那支 200ms 表改成订 TargetRecipeItem 的 prop（CanInput/ItemId/Num），
        // "属性提升"展示改钩 VIDropSpecial.UpdateContent，见 §四.8

        // 通关结算/章节奖励页朗读（2026-08-14）：⚠ 这一支 2 秒档**必须保留**——
        // 实测该页收不到 Evt_UIActived，位置判断只能靠它（见计划 §四.3 必须保留第 6 条）
        ChapterAwardAnnouncer.Poll();

        // Boss 挑战结算页（复战/连战，2026-10-08 用户报「连战打完停在结算页一声不吭」）
        BossRushSettlementAnnouncer.Poll();

        // 性能测试结果页（页 74，2026-12-07）：热重载后页面早就开着、事件不补发，
        // 这条腿是唯一能补念的通道。每帧只比一个类型名字符串（见 BenchMarkAnnouncer.Poll）。
        BenchMarkAnnouncer.Poll();

        // 根器页朗读（2026-08-15）：2026-10-10 起 Poll 已删（见上一条注释）

        // 通用确认弹窗朗读（热重载兜底，2026-09-30）：重载时弹窗已经开着也能补念
        // 2026-10-12 补接线：选项与题面都改事件驱动后（ConfirmSpeaker.EventDriven）这一拍不再叫它——
        // "弹窗关掉了要复位"改由 ConfirmSpeaker.NotifyPageClosed 在关页那一刻做（最准的时点），
        // 热重载那条腿由 ConfirmSpeaker.Stop() 复位 _eventDriven 之后照旧走这里。
        if (!ConfirmSpeaker.EventDriven) ConfirmSpeaker.Poll();

        // 原生坐标库收集（2026-08-13）：2 秒节流枚举当前场景土地庙坐标入库
        RebirthPointLibrary.PollCollect();

        // 版本谢礼界面格子物品朗读：2026-10-08 五改**移除**（原来这里是 2 秒兜底 Poll，
        // 页内还挂着 120ms 定时器）。现在改挂游戏自己的格子选中回调，见 EditionAwardPatch。

        // 键盘按键事件订阅对账（2026-10-10 §四.7·7.1）：换图/新 GameInstance 后事件集换对象，
        // 靠 TryInit 的引用比对重订；顺带在还没订上时重试（不产生任何引擎往返）

        // 敌人名字表（CardDesc 等）独立尝试加载，内部防重
        try
        {
            EnemyTracker.EnsureNameTables();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] EnemyTracker 初始化失败: {ex.Message}");
        }

        // ── 订阅重试闸（2026-10-12 性能改造 §0.3）──────────────────────────────
        // 这几路的 TryInit 原来每 2 秒无条件再订一次、再做一次引用比对（对象根本没换）。
        // 现在：① 还没订上 → 按 1/2/4/8/16/30 秒退避重试（覆盖"mod 比世界先起来"那一段）；
        // ② 订上了 → 停表，只在"换图/新世界"那几拍被 ResetSubscribeGates() 放行一次做对账
        // （TryInit 内部本来就是"引用换了才重订"）。
        // ⚠ 失败路径上还干着真活的（CombatGate / AttackAlertMonitor 的全场扫描那一类）**不套退避**，
        // 仍旧 2 秒一次——退避只用在"失败=只是没订上"的地方，绝不把兜底路径的节拍拉长。
        long gateNowMs = Environment.TickCount;

        // 战斗伤害事件监听（BBC 事件）独立尝试初始化，内部防重
        // （另有一笔真活：无敌/锁血锁蓝开着时它每拍要按当前 pawn 维护属性钩子，那一档照旧 2 秒直调）
        if (BattleDamageMonitor.LockVitalsEnabled)
        {
            try
            {
                if (world != null) BattleDamageMonitor.TryInit(world);
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[SceneMonitor] BattleDamageMonitor 初始化失败: {ex.Message}");
            }
        }
        else
        {
            TrySubscribe(_gateBattleDamage, gateNowMs, world, "BattleDamageMonitor 初始化失败",
                BattleDamageMonitor.TryInit, () => BattleDamageMonitor.Subscribed);
        }

        // 攻击预警信号探针（Phase 0：全局起手/命中 + 单位级预警事件订阅，纯日志）
        // 2026-10-12 性能改造 §1.2：它自己的 TryInit 里混着"全场枚举找新怪"那笔真活，
        // 所以退避闸只在"事件已订上（EventDriven）"时才停表；没订上照旧 2 秒一次。
        try
        {
            if (world != null && (!AttackAlertMonitor.EventDriven || _gateAttackAlert.Due(gateNowMs)))
            {
                AttackAlertMonitor.TryInit(world);
                GateTick(_gateAttackAlert, gateNowMs, AttackAlertMonitor.EventDriven);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] AttackAlertMonitor 初始化失败: {ex.Message}");
        }

        // 战斗状态轮询（2026-08-21；2026-10-07 起**不再挡任何按键**，只维护"现在算不算一场战斗"）：
        // 内部 1 秒节流，结果供筋斗云闸门（CloudMoveGate）、进/出战斗日志、
        // 战斗追踪（CombatTracker，它自己另有 3 秒定时器，只读 IsActive）三处用
        // （2026-10-08 前还有 NavMenu 那条锁怪雷达，雷达当天撤掉，需求改由战斗追踪承担）
        CombatGate.Poll();

        // 提示音播报（2026-09-27 捞回，原本 2026-09-21）：2026-10-12 性能改造 §3.5 起
        // 经验绑定改由登录/读档/换人三条通知维护；这里订那三条通知（订上就停表、没订上退避），
        // Tick() 保留为兜底（它内部自己判 EventDriven，订上后第一句就早退）
        TrySubscribe(_gateSoundHint, gateNowMs, world, "SoundHintSpeaker 订阅失败",
            SoundHintSpeaker.TryInit, () => SoundHintSpeaker.EventDriven);
        SoundHintSpeaker.Tick();

        // 剧情 CG 状态（2026-09-18）：订阅游戏电影事件（开始/结束）；§0.3 起订上就不再每 2 秒重试
        TrySubscribe(_gateCg, gateNowMs, world, "CgSpeaker 初始化失败",
            CgSpeaker.TryInit, () => CgSpeaker.Subscribed);
        CgSpeaker.Poll();   // 超时兜底（内部 15 秒节流）：结束事件漏发时不至于把导航永久静默

        // 章节开头播报（2026-11-03，计划 docs\屏幕文字播报-章节与成就-实施计划-20261103.md §二）：
        // 这里是**备路**——订 GameInstance 级的 BGW_UIEventCollection.Evt_UI_PlayLoadingAdaptor
        // （代码上"放加载卡"的唯一入口）。主路是页 85 的 Harmony 后置（2026-11-04 起；
        // 那晚这条事件没回调进来，见 ChapterCardAnnouncer 类注释）。
        // §0.3 口径——订上即停表，没订上按退避再来，换图时 Reset 对账一次。
        // 不查任何游戏状态、不扫页面：这里只在"还没订上"时重试。
        TrySubscribe(_gateChapterCard, gateNowMs, world, "ChapterCardAnnouncer 订阅失败",
            ChapterCardAnnouncer.TryInit, () => ChapterCardAnnouncer.Subscribed);

        // 加载小贴士播报（2026-11-07 夜，方案 A）：订 GameInstance 级的加载屏事件
        // （开屏 / 关屏 / 等玩家翻页）。换卡本身没有事件，靠每帧读 GetLastUseTips 那份账本。
        // §0.3 口径——订上即停表，换图时 Reset 对账一次。
        TrySubscribe(_gateTipsSpeaker, gateNowMs, world, "LoadingTipsSpeaker 订阅失败",
            LoadingTipsSpeaker.TryInit, () => LoadingTipsSpeaker.Subscribed);

        // 加载中／加载完成播报（2026-12-13 用户需求）：同一条加载屏事件（开屏 + 关屏），
        // 「完成」那一刻以 SceneMonitor 的 Evt_SetGamePause(LoadingScreen→恢复) 为准（比关屏早 3 秒）。
        TrySubscribe(_gateLoadingAnnouncer, gateNowMs, world, "LoadingAnnouncer 订阅失败",
            LoadingAnnouncer.TryInit, () => LoadingAnnouncer.Subscribed);

        // 击败播报（2026-09-04 事件驱动）：订阅原生被击杀事件；§0.3 起订上就不再每 2 秒重试
        TrySubscribe(_gateDefeat, gateNowMs, world, "DefeatSpeaker 异常",
            DefeatSpeaker.TryInit, () => DefeatSpeaker.Subscribed);

        // 击败横幅（2026-10-13，计划《击败横幅-原生接入-实施计划-20261013》Step 1）：
        // 另订游戏原生 Evt_DefeatedStateChange（横幅真正的上游，载荷 DefeatedId = 横幅查表钥匙）。
        // 独立一条闸，与上面 _gateDefeat（Evt_BGW_BeKilled 那条）互不影响；当前只记日志不出声。
        TrySubscribe(_gateDefeatBanner, gateNowMs, world, "DefeatBannerSpeaker 异常",
            DefeatBannerSpeaker.TryInit, () => DefeatBannerSpeaker.Subscribed);

        // 场景总事件集（本类自己的订阅）：§0.3 起订上就不再每 2 秒重试
        TrySubscribe(_gateMonitor, gateNowMs, world, "OnTick 获取 World 失败",
            TryInit, () => _eventsSubscribed);

        if (!_eventsSubscribed && _lifeTime == null) return;

        var now = DateTime.UtcNow;

        // ── 场景判定（2026-10-12 性能改造 §六·决策 2：改挂"状态切换那一刻"）──
        // 主驱动 = GlobalFsmStatePatch（游戏全局状态机 FreshActiveState 的后置）：
        // 换状态当拍就把新场景写出来，不再等最多 2 秒。
        // 这里的巡检只剩兜底两层：① 钩子没挂上 / 挂上了但一次都没命中 → 保持原来每秒一次；
        // ② 命中过之后 → 退成每 10 秒一次对账（万一哪一版游戏里钩子不再响，最多 10 秒自愈）。
        bool hookAlive = GlobalFsmStatePatch.Mounted && _fsmHookHits > 0;
        if ((now - _lastFsmCheck).TotalSeconds >= (hookAlive ? 10.0 : 1.0))
        {
            _lastFsmCheck = now;
            ApplyFsmScene();
            if (!hookAlive && !_hookSilentLogged && (now - _startedAt).TotalSeconds >= 60.0)
            {
                _hookSilentLogged = true;
                A11yLog.Warning("[SceneMonitor] ⚠ 状态机钩子 60 秒没命中过：场景仍在每秒巡检"
                                + "（挂是挂上了，但那一版游戏里它没响——把日志发我）");
            }
        }

        // 顶页巡检（3 秒）：2026-10-10 性能改造 §四.6·6.4 整支删除——
        // 关页清理改由 Evt_UIActived(active=false) 定向复查，补登记改由
        // GSUIPage 基类私有 OnUIPageConstruct 的后置补丁（GSUIPageConstructPatch）触发
        // （注意不是虚方法 OnUIPageConstructImpl：那个子类不一定会过，见补丁类注释）。
    }

    /// <summary>按当前全局状态机状态判一次场景（原来叫 <c>PollFsmState</c>——它本来就只是"读一次
    /// 状态再映射"，2026-10-12 起由"换状态那一刻"的钩子按需调用，读法一个字没改）。</summary>
    static void ApplyFsmScene()
    {
        try
        {
            if (_lifeTime == null) return;

            if (_lifeTime.IsInFSMState(SGI_Global.MainMenu))
                UpdateScene(GameState.GameScene.MainMenu);
            else if (_lifeTime.IsInFSMState(SGI_Global.InBattleStandAlone))
            {
                UpdateScene(GameState.GameScene.InGame);
                TryBackfillMapName();
            }
            else if (_lifeTime.IsInFSMState(SGI_Global.WaitGameStart))
                UpdateScene(GameState.GameScene.Startup);
            else if (_lifeTime.IsInFSMState(SGI_Global.WXLogin))
                UpdateScene(GameState.GameScene.LogIn);
            else if (_lifeTime.IsInTravelLevel())
                UpdateScene(GameState.GameScene.Loading);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] ApplyFsmScene 异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 后备补地图名：教学关卡（新游戏流程）不触发 PreLoadMap 事件，
    /// 从世界对象直接读关卡包名（如 MGD_PersistentLevel），保证教学守卫（IsTutorialMap）生效。
    /// </summary>
    static void TryBackfillMapName()
    {
        try
        {
            if (!string.IsNullOrEmpty(GameState.CurrentMapName)) return;
            var world = WkUtils.GetWorld();
            if (world == null) return;
            string? name = null;
            try { name = world.GetOutermost()?.GetName(); } catch { }
            if (string.IsNullOrEmpty(name) || name.IndexOf("Transient", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                name = world.GetName();
            }
            if (string.IsNullOrEmpty(name)) return;
            GameState.SetMapName(name);
            A11yLog.Info($"[SceneMonitor] 后备读取地图名: {name}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] 后备地图名读取异常: {ex.Message}");
        }
    }

    // ── 顶页巡检（3 秒）的替代品：事件驱动，2026-10-10 §四.6·6.4 ──

    /// <summary>关页定向复查：这一个 pageId 是不是真的不在台面上了，是就摘账。
    /// 判据与原 3 秒巡检逐字相同（<c>GSUIPageOP.PageGraphRawIsUiPageShowIng</c>），
    /// 只是从"每 3 秒把所有开着的页问一遍"换成"谁关了问谁"。</summary>
    internal static void RecheckPageShowing(int pageId)
    {
        try
        {
            var pageOp = GSG.GSPageOP;
            if (pageOp == null) return;
            if (!pageOp.PageGraphRawIsUiPageShowIng(pageId)) GameState.RemovePageSilent(pageId);
        }
        catch { }
    }

    /// <summary>页面构造完成（<c>GSUIPage.OnUIPageConstruct</c> 后置补丁调用，见
    /// <c>A11yMod\Patches\GSUIPageConstruct.cs</c>）：补登记"热重载/页签切换后
    /// <c>Evt_UIActived</c> 没来"的页面。判据与原 3 秒巡检里那段 B1PageCache 查表逐字相同
    /// （C# 类名 → UE 类名 → B1PageCache），只是触发点从"每 3 秒看一次栈顶"
    /// 换成"这一页刚构造出来"。取的是页面自己的 <c>PageID</c>，比原来的"栈顶页 + 查表"更准。</summary>
    public static void NotifyPageConstructed(GSUIPage? page)
    {
        try
        {
            if (page == null || !_gsgAvailable) return;
            var cn = page.GetType().Name;
            var ueName = cn.StartsWith("UI") ? "BUI_" + cn.Substring(2) + "_C" : cn;
            if (B1PageCache.TryGetPageId(ueName, out var pid) && !GameState.VisiblePages.Contains(pid))
            {
                GameState.SetPageActive(pid, true);
                A11yLog.Debug($"[SceneMonitor] 页面构造补登记: {cn} (ID={pid})");
            }
        }
        catch { }
    }
}
