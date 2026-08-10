using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Battle;
using WkAccess.BM.Navigation;

namespace WkAccess.A11yMod;

/// <summary>
/// 战斗辅助播报编排：
/// 1) X 键单击 = 播报自己状态（血量/法力/棍势）；交互守卫（面前 5 米有交互物）静默透传。
/// 2) 双方伤害实时播报：合并窗口（直接伤害 250ms 累计一次 interrupt；DOT 1s 累计排队不打断）。
/// 敌方血量已由"活物统一格式"覆盖（下十字扫描/怪物菜单/锁定导航）。
/// </summary>
public static class BattleSpeaker
{
    // ── 伤害合并窗口（战斗事件 → 窗口累计 → 定时播报）────────────
    // 2026-08-11 用户定稿：接受"轻微吞播报"换取跟手（打断式）。
    // 窗口 150ms（探针实锤：连击多段判定间隔 87~133ms、同击双触发 4~24ms——
    // 150ms 窗口把一次连击的多段合并成一句"命中X"（不碎片），独立攻击 150ms 跟手）。

    static readonly DamageMerger _monsterDirect = new(150, interrupt: true,  v => $"命中{v}");
    static readonly DamageMerger _monsterDot = new(1000, interrupt: false, v => $"持续{v}");
    static readonly DamageMerger _playerDamage = new(150, interrupt: true, v => $"受击{v}");

    /// <summary>停止伤害合并定时器（Mod 卸载时调用，防热重载后残留定时器继续播报）。</summary>
    public static void Stop()
    {
        _monsterDirect.Stop();
        _monsterDot.Stop();
        _playerDamage.Stop();
    }

    /// <summary>怪物被伤害（我方打怪，游戏线程）。守卫：游戏内 + 无输入型页面。</summary>
    public static void OnMonsterDamage(int dmg, bool isDot)
    {
        if (!CanReport()) return;
        if (isDot) _monsterDot.Add(dmg);
        else _monsterDirect.Add(dmg);
    }

    /// <summary>玩家被伤害（游戏线程）。玩家受击无 DOT 标志，统一走直接窗口。</summary>
    public static void OnPlayerDamage(int dmg)
    {
        if (!CanReport()) return;
        _playerDamage.Add(dmg);
    }

    static bool CanReport()
    {
        if (!GameState.IsInGame)
        {
            A11yLog.Debug("[BattleSpeaker] 伤害守卫: 非游戏内");
            return false;
        }
        if (EnvironmentScanSpeaker.IsInputPageBlocked())
        {
            A11yLog.Debug($"[BattleSpeaker] 伤害守卫: 输入型页面 ({string.Join(",", GameState.VisiblePages)})");
            return false;
        }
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
            var text = _format(value);
            A11yLog.Debug($"[BattleSpeaker] {text}");
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    A11yTolk.Speak(text, _interrupt);
                }
                catch (Exception ex)
                {
                    A11yLog.Error($"[BattleSpeaker] 伤害播报异常: {ex.Message}");
                }
            });
        }
    }
    /// <summary>X 键单击（已在游戏线程）：自己状态播报。面前有交互物时静默（视为交互）。</summary>
    public static void OnXKeyShortPress()
    {
        try
        {
            // 交互守卫：按 X 时面前有可交互物 → 静默透传（拾取/对话零干扰）
            if (BattleStatusReader.HasInteractableNearby())
            {
                A11yLog.Debug("[BattleSpeaker] 守卫：附近有交互物，X 键透传");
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
            A11yLog.Debug($"[BattleSpeaker] 玩家状态: {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[BattleSpeaker] 异常: {ex.Message}");
        }
    }
}
