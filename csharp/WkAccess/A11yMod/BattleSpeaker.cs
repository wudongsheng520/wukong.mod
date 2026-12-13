using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM;
using WkAccess.BM.Battle;

namespace WkAccess.A11yMod;

/// <summary>
/// 战斗辅助播报编排：
/// 1) X 键单击（键盘上还有 H 键，同一个入口）= 播报自己状态（血量/蓝量/棍势/葫芦剩余）；
///    交互守卫（面前 5 米有交互物）静默透传。
/// 1.5) 手柄双击 X / 双击 RB（键盘上是 Shift+H，2026-10-13 新加；当天先给的 P、同日因撞游戏拍照键改绑）
///    = 只播报气力/神力百分比
///    （<see cref="OnStaminaEnergyKeyShortPress"/>，同一条交互守卫）。
/// 2) 双方伤害实时播报：合并窗口（直接伤害 150ms 累计一次 interrupt；玩家受击同窗口）。
///    玩家受击另加"连续同值"检测（2026-08-13）：中毒/灼烧持续掉血时开头播报"连续受击"、
///    结束后汇总"共受击X血"，逐跳"受击3"不再刷屏；稀疏/异值受击完全走原窗口，手感不变。
/// 敌方血量已由"活物统一格式"覆盖（下十字扫描/怪物菜单/锁定导航）。
/// </summary>
public static class BattleSpeaker
{
    /// <summary>伤害播报开关（Ctrl+K，2026-09-17 用户需求）：关掉后不再播报「命中X」「受击X」
    /// （蛛海那种固定扣血 32、每半秒一跳的环境伤害，连"连续受击"合并都压不住，
    /// 每两秒一轮"受击32/连续受击/共受击128血"把读屏全截断）。
    /// 只管实时伤害播报——击败播报/攻击预警/X 键查状态不受影响。
    /// 默认开启；热重载保持当前状态（静态字段复用，战斗中不该突然恢复刷屏）。
    /// <para><b>2026-12-13（v1.5.0）默认值改成关</b>：用户口径是"正式版的默认设置要和我自己
    /// 现在用的那套一样"，他自己的 <c>WkConfig.json</c> 里这条就是 <c>false</c>。
    /// 只改默认值，开关本身一切照旧（快捷键/菜单照样能开）。</para></summary>
    public static bool Enabled = false;

    /// <summary>伤害合并窗口（战斗事件 → 窗口累计 → 定时播报）────────────
    // 2026-08-11 用户定稿：接受"轻微吞播报"换取跟手（打断式）。
    // 窗口 150ms（探针实锤：连击多段判定间隔 87~133ms、同击双触发 4~24ms——
    // 150ms 窗口把一次连击的多段合并成一句"命中X"（不碎片），独立攻击 150ms 跟手）。
    // 2026-08-11：DOT 合并器（_monsterDot）删除——全工程无数据源喂它（isDot 恒 false），
    // 僵尸功能白占代码并误导"持续伤害有专门播报"。

    static readonly DamageMerger _monsterDirect = new(150, interrupt: true,  v => $"命中{v}");
    static readonly DamageMerger _playerDamage = new(150, interrupt: true, v => $"受击{v}");
    /// <summary>连续同值受击检测（中毒 DOT 专用；接管后不走 150ms 窗口）。</summary>
    static readonly PlayerHitBurstDetector _playerBurst = new();

    /// <summary>停止伤害合并定时器（Mod 卸载时调用，防热重载后残留定时器继续播报）。</summary>
    public static void Stop()
    {
        _monsterDirect.Stop();
        _playerDamage.Stop();
        _playerBurst.Stop();
    }

    // 2026-09-26 清理：删掉 ToggleEnabled()——Ctrl+K 走 SettingsRegistry.ToggleBool(DamageSpeech)
    // → 本类 SetEnabled，全仓库零调用；同一件事留两套入口只会走岔。

    /// <summary>伤害播报开关设置（设置菜单/快捷键共用入口）。关掉时丢弃挂起的合并窗口。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        if (!on) Stop();
    }

    /// <summary>怪物被伤害（我方打怪，游戏线程）。守卫：开关关掉 + 游戏内 + 无输入型页面。</summary>
    public static void OnMonsterDamage(int dmg)
    {
        if (!Enabled) return;
        if (!CanReport()) return;
        _monsterDirect.Add(dmg);
    }

    /// <summary>玩家被伤害（游戏线程）。玩家受击无 DOT 标志，统一走直接窗口；
    /// 连续同值串（中毒等）由 _playerBurst 接管，避免逐跳刷屏。
    /// 2026-08-27 性能优化（老师方案）：每跳 Info 是战斗期磁盘 IO 大头，改 5s 节流汇总。
    /// 2026-09-17：Ctrl+K 伤害播报开关关掉时整段跳过（蛛海固定扣血实测）。</summary>
    public static void OnPlayerDamage(int dmg)
    {
        if (!Enabled) return;
        if (!CanReport()) return;
        if (_playerBurst.Add(dmg))
        {
            LogHit(true);
            return;
        }
        LogHit(false);
        _playerDamage.Add(dmg);
    }

    // ── 受击事件日志聚合（5 秒节流汇总，2026-08-27）──
    static long _aggHitLogMs;
    static int _aggSwallow, _aggNormal;

    static void LogHit(bool swallowed)
    {
        if (swallowed) _aggSwallow++; else _aggNormal++;
        var now = Environment.TickCount;
        if (now - _aggHitLogMs < 5000) return;
        _aggHitLogMs = now;
        int total = _aggSwallow + _aggNormal;
        if (total == 0) return;
        A11yLog.Info($"[BattleSpeaker] 5s 受击事件汇总: 普通 {_aggNormal} / 连续串吞跳 {_aggSwallow}");
        _aggSwallow = _aggNormal = 0;
    }

    static bool CanReport()
    {
        // 守卫日志降频（2026-08-11）：战斗期间页面切换时每次伤害都打 Debug 刷屏，静默返回
        if (!GameState.IsInGame) return false;
        if (EnvironmentScanSpeaker.IsInputPageBlocked()) return false;
        return true;
    }

    /// <summary>
    /// 伤害合并窗口：窗口期内累计，到期一次性播报（游戏线程）。
    /// 避免棍花/多段攻击逐段打断读屏。
    /// </summary>
    sealed class DamageMerger
    {
        readonly object _lock = new();
        readonly int _windowMs;
        readonly bool _interrupt;
        readonly Func<int, string> _format;
        System.Threading.Timer? _timer;
        int _accum;

        public DamageMerger(int windowMs, bool interrupt, Func<int, string> format)
        {
            _windowMs = windowMs;
            _interrupt = interrupt;
            _format = format;
        }

        public void Add(int dmg)
        {
            if (dmg <= 0) return;
            lock (_lock)
            {
                _accum += dmg;
                if (_timer == null)
                {
                    _timer = new System.Threading.Timer(_ => Flush(), null, _windowMs, System.Threading.Timeout.Infinite);
                }
            }
        }

        /// <summary>立即停止定时器（防热重载残留；挂起的累计值丢弃）。</summary>
        public void Stop()
        {
            lock (_lock)
            {
                if (_timer != null)
                {
                    _timer.Dispose();
                    _timer = null;
                }
                _accum = 0;
            }
        }

        void Flush()
        {
            int value;
            lock (_lock)
            {
                if (_timer != null)
                {
                    _timer.Dispose();
                    _timer = null;
                }
                value = _accum;
                _accum = 0;
            }
            if (value <= 0) return;
            Speak(_format(value), _interrupt);
        }
    }

    /// <summary>伤害播报（游戏线程执行；日志 Debug 一条）。</summary>
    static void Speak(string text, bool interrupt)
    {
        A11yLog.Debug($"[BattleSpeaker] {text}");
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                A11yTolk.Speak(text, interrupt);
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[BattleSpeaker] 伤害播报异常: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// 连续同值受击检测（2026-08-13 用户需求：中毒/灼烧持续掉血，"受击3"逐跳刷屏扰民）。
    /// 连续 EnterCount 跳同伤害值且间隔 ≤ MaxGapMs → 进入连续模式：开头播报"连续受击"一次，
    /// 期间吞掉逐跳播报并累计总伤；串结束（无后续同值跳 / 异值跳 / 超 MaxBurstMs 汇总重启）
    /// 播报"共受击X血"。稀疏/异值受击返回 false 走原 150ms 窗口，手感不变。
    /// 游戏线程喂入（Evt_BGW_BeHurt 回调）；结束定时器走线程池，锁保护。
    /// </summary>
    sealed class PlayerHitBurstDetector
    {
        const int EnterCount = 3;      // 连续同值跳达该次数进入连续模式（前两跳仍即时播报，保手感）
        const int MaxGapMs = 2500;     // 两跳间隔超该值判定串结束（2026-08-13 放宽：中毒 tick 实际间隔 >1.5s 时
                                       // 原 1500ms 容差导致串永远断、连续模式永不触发——用户实测仍刷屏）
        const int MaxBurstMs = 15000;  // 串最长持续，超时汇总重启（防长 DOT 全程无反馈）

        readonly object _lock = new();
        System.Threading.Timer? _timer;   // 串结束定时器：最后一跳后 MaxGapMs 触发汇总
        bool _active;
        int _value;                       // 当前串伤害值
        int _count;                       // 同值连续跳数（进入前累计）
        int _total;                       // 串内总伤（含进入前逐跳，汇总口径 = 实际扣血总量）
        int _startMs;                     // 串起始（MaxBurstMs 超时用）
        int _lastMs;                      // 最后一跳时间

        /// <summary>喂入一跳。返回 true = 已纳入连续串（调用方不再走 150ms 窗口）。</summary>
        public bool Add(int dmg)
        {
            if (dmg <= 0) return false;
            int reportTotal;   // 本次需播报的汇总总伤（0 = 无）；锁外播报，见 FlushSummaryLocked 注释
            lock (_lock)
            {
                var now = Environment.TickCount;
                reportTotal = 0;

                // 活跃串：同值且间隔内 → 延续；异值/间隔超时 → 先汇总上一串再按普通跳处理
                if (_active)
                {
                    if (dmg == _value && now - _lastMs <= MaxGapMs)
                    {
                        _total += dmg;
                        _lastMs = now;
                        if (now - _startMs > MaxBurstMs)
                        {
                            // 超长串：汇总一次并重启计时，保持连续模式（继续吞跳）
                            var burstTotal = FlushSummaryLocked();
                            _active = true;
                            _value = dmg;
                            _total = dmg;
                            _startMs = now;
                            reportTotal = burstTotal;
                        }
                        RestartTimerLocked();
                        ReportSummary(reportTotal);   // 游戏线程非阻塞；锁外语义见注释
                        return true;
                    }
                    reportTotal = FlushSummaryLocked();
                }

                // 未激活：统计同值连续跳
                if (dmg == _value && now - _lastMs <= MaxGapMs)
                {
                    _count++;
                    _total += dmg;
                    if (_count >= EnterCount)
                    {
                        _active = true;
                        _startMs = now;
                        RestartTimerLocked();
                        A11yLog.Info($"[BattleSpeaker] 连续受击开始（值={_value}，进入前累计={_total}）");
                        Speak("连续受击", interrupt: true);
                        return true;
                    }
                }
                else
                {
                    _value = dmg;
                    _count = 1;
                    _total = dmg;
                }
                _lastMs = now;
            }
            // 锁外播报（游戏线程调用 → RunOnGameThread 直接执行，不阻塞）
            ReportSummary(reportTotal);
            return false;
        }

        /// <summary>卸载时停止定时器（挂起串丢弃，与 DamageMerger.Stop 同策略）。</summary>
        public void Stop()
        {
            lock (_lock)
            {
                if (_timer != null)
                {
                    _timer.Dispose();
                    _timer = null;
                }
                _active = false;
                _value = 0;
                _count = 0;
                _total = 0;
            }
        }

        /// <summary>串结束汇总（持锁调用）：复位状态并**返回**本次应播报的总伤。
        /// 【不要在本方法里播报】2026-09-28 修死锁：
        /// Speak() 内部走 FThreading.RunOnGameThread(..., waitForComplete:true) —— 阻塞式等游戏线程。
        /// OnTimeout() 是 System.Threading.Timer 回调（**非游戏线程**）持锁调用本方法，若在锁内 Speak，
        /// 就变成"计时器线程持锁等游戏线程"；而同一时刻游戏线程正走在 OnPlayerDamage → _playerBurst.Add()
        /// 排队等同一把锁 → 互等死锁（中毒/灼烧这类连续掉血时两跳恰好撞上汇总时刻即触发，游戏卡死）。
        /// 现在改成"锁内只算账、锁外再喊"，与同文件 DamageMerger.Flush 的写法一致。</summary>
        int FlushSummaryLocked()
        {
            _active = false;
            if (_timer != null)
            {
                _timer.Dispose();
                _timer = null;
            }
            var total = _total;
            _value = 0;
            _count = 0;
            _total = 0;
            return total;
        }

        /// <summary>汇总播报（**必须在锁外调用**：游戏线程调用时非阻塞，计时器线程调用时不许持锁，
        /// 否则与游戏线程的 Add() 构成死锁——见 FlushSummaryLocked 注释）。</summary>
        static void ReportSummary(int total)
        {
            if (total <= 0) return;
            A11yLog.Info($"[BattleSpeaker] 连续受击结束: 共受击{total}血");
            Speak($"共受击{total}血", interrupt: true);
        }

        /// <summary>续期结束定时器（持锁调用）。</summary>
        void RestartTimerLocked()
        {
            if (_timer == null)
                _timer = new System.Threading.Timer(_ => OnTimeout(), null, MaxGapMs, System.Threading.Timeout.Infinite);
            else
                _timer.Change(MaxGapMs, System.Threading.Timeout.Infinite);
        }

        void OnTimeout()
        {
            int total;
            lock (_lock)
            {
                if (!_active) return;
                // 续期竞态：定时器到期瞬间新跳刚进来（Change 后旧回调可能仍在排队），忽略
                if (Environment.TickCount - _lastMs < MaxGapMs) return;
                total = FlushSummaryLocked();
            }
            ReportSummary(total);   // ← 锁外（2026-09-28 修死锁：持锁 Speak 会与游戏线程互等）
        }
    }
    /// <summary>手柄"播报玩家状态"那一下的单击（已在游戏线程）：自己状态播报。
    /// <para>2026-10-06 按输入类型定键：类型二 = X（就是类型二的交互键，原口径）、
    /// 类型一 = RB（疾奔键，且只在短按时进来）；键盘 H 键共用这一段
    /// （当日先把方法名从 <c>OnXKeyShortPress</c> 改成 <c>OnInteractShortPress</c>，
    /// 用户把类型一的键从 RT 定到 RB 之后再改成现在这个）。</para>
    /// <para><paramref name="isInteractKey"/>：这一下按的是不是"游戏当前类型的交互键"。
    /// 是（类型二的 X / 键盘不算）→ 面前有可交互物就静默透传；不是（类型一的 RB）→ 照念。
    /// 用户 2026-10-06 口径：交互静默是交互键（类型一 RT）的事，跟 RB 没关系。</para></summary>
    public static void OnStatusKeyShortPress(bool isInteractKey)
    {
        try
        {
            // 交互守卫：按的就是交互键、且面前有可交互物 → 静默透传（拾取/对话零干扰）。
            // 类型二的状态键 X 本身就是交互键，所以只有它走这条；类型一的 RB 是疾奔键，不走。
            if (isInteractKey && BattleStatusReader.HasInteractableNearby())
            {
                A11yLog.Debug("[BattleSpeaker] 守卫：附近有交互物，交互键透传（状态查询静默）");
                return;
            }

            var st = BattleStatusReader.ReadPlayerStatus();
            if (st == null || !st.Value.IsValid)
            {
                A11yTolk.Speak("无法读取玩家状态", interrupt: true);
                return;
            }

            var s = st.Value;
            int hpPct = (int)System.Math.Round(s.Hp / s.HpMax * 100f);
            int mpPct = (int)System.Math.Round(s.Mp / s.MpMax * 100f);
            // 棍势 = EBGUAttrFloat.Pevalue(191)，0-100 百分比（探针实测：蓄力 56→100，释放 100→0）
            int stancePct = (int)System.Math.Round(s.Stance);
            var text = $"血量{hpPct}%，蓝量{mpPct}%，棍势{stancePct}%";
            // 葫芦剩余饮数（2026-10-03 用户键位表 H 那条写的是「血量、葫芦、状态」）：
            // 与喝葫芦播报（PopupSpeaker.OnGourdAttrChanged → FlushGourdDrink）同源，
            // 取 EBGUAttrFloat.BloodBottomNum（2026-10-10 §四.6·6.1 前那条 GourdDrinkCheck 轮询已删）。
            // 读不到 / 玩家未就绪 → 省略这一段，绝不念成「葫芦-1次」。
            var gourd = ReadGourdLeft();
            if (gourd != null) text += $"，葫芦{gourd}次";
            A11yLog.Debug($"[BattleSpeaker] 玩家状态: {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[BattleSpeaker] 异常: {ex.Message}");
        }
    }

    /// <summary>「双击 X（输入类型二）/ 双击 RB（输入类型一）/ 键盘 Shift+H」这一下：只念气力与神力的百分比。
    /// <para>用户 2026-10-13 原话：「可以像按手柄x键和键盘h键那样询问一次气力和神力，然后播报出来，
    /// 就比如：气力45%这样」。念法 = <c>气力45%，神力80%</c>（两段都有才念两段）。
    /// 键盘那一头当天先给的 <c>P</c>，同日按用户要求改到 <c>Shift+H</c>（"P 和游戏的拍照按键冲突了"）。</para>
    /// <para>守卫与 <see cref="OnStatusKeyShortPress"/> 一字不差：类型二那两下的键就是交互键
    /// （X），面前有可交互物就静默透传；类型一的 RB 与键盘 Shift+H 不套交互守卫。</para>
    /// <para><b>神力上限为 0 就不念那一段</b>（还没解锁变身/精魄那类能力时 <c>TransEnergyMax</c> = 0），
    /// 与葫芦剩余那条同一口径：宁可少一段，绝不念成「神力0%」。两段都读不到才说"无法读取玩家状态"。</para>
    /// <para><b>双击的第一下不拦</b>（用户 2026-10-13 在两个方案里选了"不延迟"）：第一下照走全量状态播报，
    /// 所以双击时会先听到半句状态、随即被这一句打断；换来的是单击状态播报零延迟。</para></summary>
    public static void OnStaminaEnergyKeyShortPress(bool isInteractKey)
    {
        try
        {
            if (isInteractKey && BattleStatusReader.HasInteractableNearby())
            {
                A11yLog.Debug("[BattleSpeaker] 守卫：附近有交互物，交互键透传（气力/神力查询静默）");
                return;
            }

            var st = BattleStatusReader.ReadStaminaEnergy();
            if (st == null)
            {
                A11yTolk.Speak("无法读取玩家状态", interrupt: true);
                return;
            }

            var s = st.Value;
            var parts = new List<string>();
            if (s.StaminaPct is int sp) parts.Add($"气力{sp}%");
            if (s.EnergyPct is int ep) parts.Add($"神力{ep}%");
            if (parts.Count == 0)
            {
                // 两条上限都是 0（气力还没就绪 / 神力还没解锁）：不念空话，也不留静默出口
                A11yLog.Info("[BattleSpeaker] 气力与神力都读不到（上限 ≤ 0），本次只提示读不到");
                A11yTolk.Speak("无法读取玩家状态", interrupt: true);
                return;
            }

            var text = string.Join("，", parts);
            A11yLog.Debug($"[BattleSpeaker] 气力/神力: {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[BattleSpeaker] 气力/神力播报异常: {ex.Message}");
        }
    }

    /// <summary>「Alt+H（键盘）/ 连按三下 X（类型二）/ 连按三下 RB（类型一）」这一下：只念
    /// 化身元气与法宝元气的百分比（2026-11-12 用户要求的"元气热键"）。
    /// <para>念法 = <c>化身元气50%，法宝元气30%</c>——<b>纯数字</b>：不加冒号、不念"满了/还差多少"、
    /// 不乱加提示语（用户原话"只播报数值类型就行，不用加那些提示冗余播报"）。</para>
    /// <para><b>两条都必念</b>：上限为 0（没精魄 / 没法宝 / 新手刚开档）就是 0%，
    /// 与神力那条"上限为 0 就省略"故意不同——理由写在
    /// <see cref="BattleStatusReader.ReadVigorFabao"/> 的注释里。只有"玩家本体读不到"
    /// （切图/未进游戏）才念"无法读取玩家状态"。</para>
    /// <para>守卫与 <see cref="OnStaminaEnergyKeyShortPress"/> 一字不差：类型二那三下的键就是交互键，
    /// 面前有可交互物就静默透传；类型一的 RB 与键盘不套交互守卫。</para>
    /// <para>三连的代价与双击同款：第 1 下念全量状态、第 2 下念气力/神力，第 3 下念元气时把前两句打断
    /// （2026-10-13 定的"第一下不延迟"，用户 2026-11-12 明确接受"漏半句无所谓"）。</para></summary>
    public static void OnVigorFabaoKeyShortPress(bool isInteractKey)
    {
        try
        {
            if (isInteractKey && BattleStatusReader.HasInteractableNearby())
            {
                A11yLog.Debug("[BattleSpeaker] 守卫：附近有交互物，交互键透传（元气查询静默）");
                return;
            }

            var st = BattleStatusReader.ReadVigorFabao();
            if (st == null)
            {
                A11yTolk.Speak("无法读取玩家状态", interrupt: true);
                return;
            }

            var s = st.Value;
            var text = $"化身元气{s.VigorPct}%，法宝元气{s.FabaoPct}%";
            A11yLog.Debug($"[BattleSpeaker] 元气: {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[BattleSpeaker] 元气播报异常: {ex.Message}");
        }
    }

    /// <summary>剩余葫芦饮数（<c>EBGUAttrFloat.BloodBottomNum</c>，与 PopupSpeaker 喝葫芦播报同一口径）。
    /// 读不到、玩家不在（未就绪/正在切图）或读到负数 → 返回 null，调用方省略这一段。
    /// 负数为什么算读不到：切场景时该属性会读到 -1（PopupSpeaker 里同样按"异常读数"处理）。</summary>
    static int? ReadGourdLeft()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return null;
            int n = (int)System.Math.Round(BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.BloodBottomNum));
            return n < 0 ? (int?)null : n;
        }
        catch { return null; }
    }
}
