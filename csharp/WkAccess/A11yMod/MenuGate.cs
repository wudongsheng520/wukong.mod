using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>mod 那两扇"模态门"共用的<b>呼出闸</b>（2026-10-05）：
/// F3 设置菜单、F2 与手柄长按上键的剧情站点菜单。
///
/// <para><b>口径来自用户原话</b>：2026-10-04 深夜——"f3 的设置页面和 f2 的主线菜单一样，
/// 只有在战斗页面中才能呼出，其他页面，比如刚进游戏的那个主菜单页面，背包页面，各种非战斗主页面都不能唤出"；
/// 2026-10-05——"把 f2 和长按上键的那个主/支线站点菜单设定为只有在战斗主界面中才能被呼出，其他页面一律不允许"。
/// 头一天只把 F3 那一半落地了（F2 那条当时只有"输入型页面"一道弱闸：大地图/拍照/炼丹那类没收录的页面仍能开门），
/// 这一天把 F2 与手柄长按上键补齐到**逐字一致**——两扇门共用这一份判据，不许各写一套。</para>
///
/// <para><b>四条判据</b>（顺序即求值顺序，每条对应一类要挡的页面）：
/// <list type="number">
/// <item>非游戏内（主菜单/登录/加载）—— 挡"刚进游戏的那个主菜单"与加载画面；</item>
/// <item>战斗主界面（<see cref="EnPageID.BattleMainCon"/>）不在台上 —— "只在战斗页面"那句的字面落点；</item>
/// <item>输入型页面开着（<see cref="EnvironmentScanSpeaker.IsInputPageBlocked"/>）—— 挡背包/土地庙/修行/商店/影神图/铸造那一整串
/// （mod 用了两个月的那份清单）；</item>
/// <item>游戏自己认的"界面在吃输入"（<c>InputModeTracker.InputMode ≠ GameOnly</c>）—— 挡第 3 条清单没收录的界面
/// （炼丹页/大地图/拍照模式/确认框/QTE 那类）。</item>
/// </list></para>
///
/// <para><b>只管"呼出"，不管"收起"</b>：门已经开着时，各扇门的关闭/退出分支一律不走这里
/// （F3 关设置菜单；F2 与长按上键的"返回线路表 / 退出菜单 / 取消传送"；ESC 那一路）——
/// 否则会出现"菜单开在战斗界面 → 顺手走进背包 → 菜单跟着进来又关不掉"。</para>
///
/// <para><b>为什么不像 <see cref="CameraTurnKeys"/> 那样再列一张"额外页面"黑名单</b>：代价不对称。
/// 那边多挡一页最多是"方向键少转两下"；这里多挡一页的后果是<b>整扇门打不开</b>——所有战斗开关、复查记录、
/// 剧情站点导航、主线/支线站点菜单都在门里。所以第 4 条只用游戏自己的输入态，不猜具体页面 ID；
/// 而且<b>读不到输入态时不拿它当判据</b>（同 <c>KeyFocusReclaim.IsUiInputMode</c>）。</para>
///
/// <para><paramref name="why"/> = 被挡的理由，只进日志。挡下时**静默不开口**（与
/// <c>KeyboardHotkeys.WorldKeyOk</c> 那一路一致）——键位被闸挡下不出声，
/// 免得"按一下念一句解释"变成新的噪声源。想看是哪一条挡的，看日志里那行 Info。</para></summary>
internal static class MenuGate
{
    /// <summary>此刻能不能在战斗主界面呼出 mod 的模态门。四条判据见类注释。</summary>
    public static bool CanOpenInBattle(out string why)
    {
        why = "";
        if (!GameState.IsInGame) { why = "非游戏内（主菜单/登录/加载）"; return false; }
        if (!GameState.IsBattleMainShowing) { why = "战斗主界面不在台上"; return false; }
        if (EnvironmentScanSpeaker.IsInputPageBlocked()) { why = "输入型页面开着（背包/土地庙/修行/商店那类）"; return false; }
        if (UiInputMode()) { why = "游戏说此刻是界面输入态（InputMode≠GameOnly）"; return false; }
        return true;
    }

    /// <summary>此刻游戏是不是"界面在吃输入"（<c>UIOnly</c> / <c>UIAndGame</c>）。
    /// 与 <c>KeyFocusReclaim.IsUiInputMode</c>、<see cref="CameraTurnKeys"/> 里那句同源
    /// （游戏自己的写法：<c>GSUIPage.cs:199</c> 的 <c>InputMgr.InputModeTracker.InputMode != EGSInputMode.GameOnly</c>）。
    /// <b>取不到（还没初始化/没有世界上下文）一律返回 false</b> = "不拿它当判据"，让别的判据去决定。
    /// <para>2026-10-05 由 private 改 public：退格"返回上一层"（<see cref="UIActionBack"/>）拿它当主判据
    /// ——"游戏界面在吃输入"就是"这会儿点鼠标右键会走到 <c>IA_GSUIBack</c>"的同义词。</para></summary>
    public static bool UiInputMode()
    {
        try
        {
            var ctx = GSG.Context;
            if (ctx == null) return false;
            var mode = BGW_EnhancedInputMgrV2.Get(ctx)?.InputModeTracker?.InputMode;
            return mode == EGSInputMode.UIOnly || mode == EGSInputMode.UIAndGame;
        }
        catch { return false; }
    }

    // ── "此刻算不算非战斗主页面"（2026-10-09：两路声呐的"响"共用这一份）──────────────────

    /// <summary>此刻是不是"非战斗主页面"（该让声呐闭嘴）：剧情 CG / 输入型页面开着 / 游戏说界面在吃输入 /
    /// mod 自己的门（设置菜单、复查记录、剧情站点菜单与传送确认）开着。是 → <paramref name="why"/> 给出理由（只进日志）。
    ///
    /// <para><b>2026-10-09 抽出成公共判据</b>：这几条原先只长在 <c>WaypointSonar.Paused()</c> 里（路标声呐"响"的那层闸）。
    /// 用户当天新口径——「声呐信标和路标声呐一样，只能在战斗主界面中被触发」——声呐信标
    /// （<c>NavigationBeacon</c>）的"响"要用<b>逐字同一份</b>判据，于是搬到这里当唯一真相源：
    /// 两路各写一套必然分叉（往门类清单里加一页、改一处忘一处，就会出现"一个响了另一个没响"）。</para>
    ///
    /// <para><b>与 <see cref="CanOpenInBattle"/> 的分工</b>：那份管"能不能<b>开</b>门"（多一条
    /// <c>GameState.IsBattleMainShowing</c>）；这份管"已经开着的那东西该不该<b>响</b>"。两路声呐一律照这个分：
    /// <b>开</b>走 <see cref="CanOpenInBattle"/>，<b>响</b>走这里，别混（这也是"只在战斗主界面"在代码上的两个落点）。</para>
    ///
    /// <para><b>只能在游戏线程调</b>：判据要碰页面清单与游戏输入态（<c>GameState</c> / <c>GSG.Context</c>），
    /// 后台线程读 UE 接口有崩溃风险（<c>EnvironmentScanSpeaker</c> 那句老账）。跟随线程要用的场合，
    /// 由游戏线程那一拍把结果存进 volatile 快照再读（<c>NavigationBeacon.RefreshUiGate</c> 就是这么用的）。</para></summary>
    public static bool OffBattleMain(out string why)
    {
        if (CgSpeaker.IsInCg) { why = "剧情 CG 中"; return true; }
        if (EnvironmentScanSpeaker.IsInputPageBlocked()) { why = "输入型页面开着（背包/土地庙/修行/商店那类）"; return true; }
        if (UiInputMode()) { why = "游戏说此刻是界面输入态（InputMode≠GameOnly）"; return true; }
        if (SettingsMenu.IsOpen) { why = "mod 的设置菜单开着"; return true; }
        if (ReviewMode.IsOpen) { why = "mod 的复查记录开着"; return true; }
        if (NavMenu.CurrentMode != NavMenu.Mode.Idle) { why = "mod 的剧情站点菜单/传送确认开着"; return true; }
        why = "";
        return false;
    }

    // ── 门自动退出（2026-10-05；2026-10-10 性能改造 §四.5·5.4 改成事件触发）────────────────

    /// <summary>触发后隔多久再确认一次（毫秒）：替掉原来"连续两拍 ≈200ms"的去抖。</summary>
    const int ExitConfirmMs = 200;

    /// <summary>一次性确认延时（不是周期表；门没开着时根本不会挂）。</summary>
    static System.Threading.Timer? _exitTimer;

    /// <summary>闸门可能刚变了（<b>事件入口</b>）：玩家切换页面之后，mod 识别到切到了非战斗主页面，
    /// 设置菜单与主/支线站点菜单都要自动退出（2026-10-05 用户原话，见类注释）。
    ///
    /// <para><b>2026-10-10 性能改造</b>：原来这件事挂在 <c>XInputPoller</c> 的 33 ms 循环上
    /// （每 3 拍 ≈100ms 一趟**跨线程阻塞投递**）。现在改由游戏自己的通知触发：
    /// <c>Evt_SetInputMode</c> / <c>Evt_ResetInputMode</c>（输入态变了，判据第 4 条就是它）
    /// 与 <c>Evt_UIActived</c>（页面开/关，判据第 1/2/3 条靠它）——都在
    /// <c>SceneMonitor</c> 那批订阅里，一次投递都不产生。</para>
    ///
    /// <para><b>去抖照旧</b>：判据里有两条读实时状态（页面查询、输入态），瞬时抖一下就把用户
    /// 正在听的菜单抢走最难受 → 改成"事件之后挂一支<b>一次性</b> 200 ms 延时，到点再确认一次"，
    /// 语义与原来的"连续两拍 ≈200ms"一致，但不再需要"每 100 ms 问一次"。
    /// <b>门没开着时零开销</b>：第一句就返回，连延时都不挂。</para>
    ///
    /// <para>退出怎么说由各门自己定：设置菜单走 <see cref="SettingsMenu.Close"/>（念"设置菜单关闭"，
    /// 顺手解除静音闸）；剧情菜单/传送确认走 <c>NavMenu.ExitMenuOnUiOpen</c>。</para></summary>
    public static void OnGateMaybeChanged()
    {
        try
        {
            bool settings = SettingsMenu.IsOpen;
            bool story = NavMenu.CurrentMode != NavMenu.Mode.Idle;
            if (!settings && !story) return;
            if (CanOpenInBattle(out _)) return;
            ScheduleExitCheck();
        }
        catch (Exception ex) { A11yLog.Warning($"[MenuGate] 门自动退出事件处理异常: {ex.Message}"); }
    }

    /// <summary>挂一支一次性 200 ms 延时（已在跑的就重置相位）。</summary>
    static void ScheduleExitCheck()
    {
        try
        {
            if (_exitTimer == null)
                _exitTimer = new System.Threading.Timer(_ =>
                {
                    try { FThreading.RunOnGameThread(ConfirmAutoExit); } catch { }
                }, null, ExitConfirmMs, System.Threading.Timeout.Infinite);
            else
                _exitTimer.Change(ExitConfirmMs, System.Threading.Timeout.Infinite);
        }
        catch (Exception ex) { A11yLog.Warning($"[MenuGate] 挂退出确认延时失败: {ex.Message}"); }
    }

    /// <summary>到点确认：还是不在战斗主界面就真的退（判据一个字没改）。</summary>
    static void ConfirmAutoExit()
    {
        try
        {
            bool settings = SettingsMenu.IsOpen;
            bool story = NavMenu.CurrentMode != NavMenu.Mode.Idle;
            if (!settings && !story) return;
            if (CanOpenInBattle(out string why)) return;

            if (settings)
            {
                A11yLog.Info($"[MenuGate] 切到非战斗主页面（{why}）：设置菜单自动关闭");
                SettingsMenu.Close();
            }
            if (story)
            {
                A11yLog.Info($"[MenuGate] 切到非战斗主页面（{why}）：剧情菜单/传送确认自动退出");
                NavMenu.ExitMenuOnUiOpen("切到非战斗主页面");
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[MenuGate] 门自动退出确认异常: {ex.Message}"); }
    }

    /// <summary>卸载/热重载：把待跑的确认延时放掉。</summary>
    public static void Stop()
    {
        try { _exitTimer?.Dispose(); } catch { }
        _exitTimer = null;
    }
}
