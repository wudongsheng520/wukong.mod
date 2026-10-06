using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Navigation;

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

    // ── 门自动退出（2026-10-05）────────────────────────────────

    /// <summary>连续"不在战斗主界面"的节拍数（见 <see cref="PollAutoExit"/>，连续两拍才动手）。</summary>
    static int _outTicks;

    /// <summary>每 ~100ms 一拍的门自动退出巡检（2026-10-05 用户要求：<b>玩家切换页面、mod 识别到切到了
    /// 非战斗主页面之后，设置菜单与主/支线站点菜单都自动退出</b>。用户原话："直接改成玩家在切换页面后，
    /// 也就是 Mod 识别到玩家切换到了非战斗主页面后，设置菜单和主/支线站点菜单都会自动退出就好"）。
    ///
    /// <para><b>为什么拿 <see cref="CanOpenInBattle"/> 的反面当判据</b>：那句就是"此刻算不算在战斗主界面"
    /// 的同一份答案（不在游戏内 / 战斗主界面不在台上 / 输入型页面 / 游戏说界面在吃输入）。
    /// 分叉成两套判据就会出现"能开的地方自己关、不能开的地方赖着不走"这种谁也说不清的组合——
    /// 而且 mod 那份"输入型页面"清单只认背包/土地庙/修行那一串，大地图/拍照/炼丹页它根本不认，
    /// 所以要靠第 4 条（游戏自己的输入态）兜住。</para>
    ///
    /// <para><b>连续两拍才动手</b>：判据里有两条读的是实时状态（页面查询、输入态），瞬时抖一下就把
    /// 用户正在听的菜单抢走是最难受的失败方式；两拍 ≈200ms，这点延迟换稳当值得。</para>
    ///
    /// <para><b>门没开着时一拍都不碰</b>（常态就是一个 bool 判断）：本方法挂在 <c>XInputPoller</c>
    /// 那段"与有没有手柄无关"的记账里（每 3 拍 ≈100ms），键盘玩家也照跑。</para>
    ///
    /// <para>退出怎么说由各门自己定：设置菜单走 <see cref="SettingsMenu.Close"/>（念"设置菜单关闭"，
    /// 顺手解除静音闸）；剧情菜单/传送确认走 <c>NavMenu.ExitMenuOnUiOpen</c>
    /// ——与 2026-08-11 那条"输入页面打开就自动退"共用同一支，这里只是把判据放宽了一个数量级。</para></summary>
    public static void PollAutoExit()
    {
        try
        {
            bool settings = SettingsMenu.IsOpen;
            bool story = NavMenu.CurrentMode != NavMenu.Mode.Idle;
            if (!settings && !story) { _outTicks = 0; return; }

            if (CanOpenInBattle(out string why)) { _outTicks = 0; return; }
            if (++_outTicks < 2) return;      // 连续两拍都不在战斗主界面才动手（≈200ms）
            _outTicks = 0;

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
        catch (Exception ex) { A11yLog.Warning($"[MenuGate] 门自动退出巡检异常: {ex.Message}"); }
    }
}
