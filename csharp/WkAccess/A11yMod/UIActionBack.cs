using System.Runtime.InteropServices;
using System.Threading;
using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Navigation;   // WaypointSonar（路标声呐，2026-10-09）
using WkAccess.BM.UI;   // ReviewMode（复查门）
#if !WKA_STABLE
using WkAccess.BM.Diag;   // 主线串链录制（F4 菜单，开发功能，稳定版整块不编译）
#endif

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘「返回上一层」= <b>退格</b>（Backspace）（2026-10-05 用户要求）。
///
/// <para><b>用户原话</b>：「ok那我现在想让键盘有返回上一层的案件，设置为退格，你看看能做吗？」
/// （上一轮的背景：「手柄的b键是游戏的返回上一层…esc键不算，因为这个键好像是直接退出整个页面来着」）。</para>
///
/// <para><b>为什么只能"替游戏点一下鼠标右键"</b>：游戏自己的界面输入上下文
/// （<c>IMC_GSUI</c>，资产 <c>b1/Content/00Main/DataAsset/Input/InputMappingContext_V2/IMC_GSUI.uasset</c>）里，
/// 「返回上一层」这个动作 <c>IA_GSUIBack</c> 只绑了两个键——<b>手柄 B</b>（<c>Gamepad_FaceButton_Right</c>）
/// 和<b>鼠标右键</b>（<c>RightMouseButton</c>），<b>键盘一个键都没有</b>（全部 37 个 IMC、345 条映射筛过，
/// 见 <c>docs/键盘键位表-20261003.md</c> §十九），而且这条映射 <c>bIsPlayerMappable=False</c>，
/// 游戏设置里的"自定义按键"页也绑不上它。所以让键盘有这一下只有两条路：注入一次鼠标右键
/// （游戏眼里就是"鼠标玩家按了右键"，走的是同一个 <c>IA_GSUIBack</c>），或者直接调游戏的
/// <c>GenAGPage.BackLayer</c>（不是所有页面按 B 都走这条路）。这里选前者——**口径与按 B 完全一致**。</para>
///
/// <para><b>但"注入右键"比手柄 B 少一层（2026-10-06 实机后修，用户选定"方案A"）</b>：土地庙这类页面里
/// "一个页面套着几层菜单"，手柄 B 退一层、鼠标右键（以及本类注入的那一下）却把整个菜单关掉。
/// 根因在游戏代码里：<c>FMenuHelper.TryBack()</c>（<c>_decomp-b1ui/B1UI.GSUI/FMenuHelper.cs:577</c>）
/// 第一句就是 <c>if (FInputTypeTracker.CurInputType != EGSInputType.Gamepad) return false;</c>
/// —— 这层"退子菜单"游戏只给手柄做；键鼠输入时 <c>UIShrineMain.OnUIActionBack</c>（<c>:705</c>）
/// 拿到的恒是 false，直接掉进"关掉整个土地庙"那一支（<c>:710-712</c>）。注入右键改不了这一点
/// （那一下本身就把当前输入设备记成"键鼠"），所以顺序改成两步：<b>先试 mod 自己那份键盘版
/// "菜单树退一层"</b>（<see cref="MenuTreeBack"/>，照抄游戏那段循环、只去掉手柄闸），
/// <b>退不动再照旧发右键</b>（= 游戏自己的返回）。</para>
///
/// <para><b>闸（绝不在世界里发右键）</b>：世界里鼠标右键是重攻击（<c>IMC_Skill</c> 的 <c>IA_B1HeavyAttack</c>），
/// 所以只在"游戏内 + 窗口前台 + 游戏说界面在吃输入（<see cref="MenuGate.UiInputMode"/>，兜底再认
/// <see cref="EnvironmentScanSpeaker.IsInputPageBlocked"/> 那份输入型页面清单）"时才发。
/// 注意这道闸与 <see cref="MouseHoldKeys"/> 正好相反：那边是"输入型页面里**不**注入"（页面里左键是点界面、
/// 右键是返回），这边只在页面里注入。</para>
///
/// <para><b>两扇 mod 门走老路</b>：设置菜单开着 → 原来的"逐层退"（<see cref="SettingsMenu.OnBack"/>，一个字节不改）；
/// 复查门开着 → 关复查门（与 F3/ESC 同口径的"门开着就退"，本级新增：以前在复查门里按退格是没反应的）。</para>
///
/// <para><b>2026-12-05 起剧情站点菜单也接这一下</b>（用户原话：「我有几次在操作剧情站点表的时候，
/// 我习惯性想按退格键返回，结果没能返回上级」）：<c>NavMenu</c> 开着（Selecting / TeleportConfirm）时
/// 退格 = 返回上一级，与设置菜单同一套逐层退——站点表 → 线路表 → 退出菜单，传送确认框 → 取消。
/// <b>这一条必须排在路标声呐之前</b>：以前菜单开着时这一下被声呐接走，菜单没退、声呐反而被打开
/// （用户就是因此以为"两扇门的守卫逻辑不一样"，其实呼出闸 2026-10-05 起就是同一份）。
/// 属性菜单（L）仍不接：它有 L 这个开关。</para>
///
/// <para><b>2026-10-09 起，世界里那一格归"路标声呐"</b>（用户需求，计划
/// <c>docs/路标声呐-实施计划.md</c>）：<b>总开关开着且此刻算战斗主页面</b>时，退格是那个声呐的启停开关
/// （<c>WaypointSonar.HandleBackspace</c>，这一下不写日志、不播报）；其余一切情况——总开关关着、
/// 或者不在战斗主页面（界面里/非游戏内）——照旧走本类原来的两条（mod 门 → 返回上一层），
/// <b>一个字不改</b>。用户口径原话：「只有战斗主页面退格才能开启声呐，其他页面都是返回上一层，
/// 而且也不用写什么日志」。</para></summary>
internal static class UIActionBack
{
    const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    const uint MOUSEEVENTF_RIGHTUP = 0x0010;

    /// <summary>按下→松开的间隔（毫秒）：真鼠标一下 click 就是"按下再松开"。
    /// 不睡游戏线程——松开那一下丢给线程池（<c>ThreadPool</c>），当前线程立刻返回。</summary>
    const int UpDelayMs = 40;

    /// <summary>连按节流（毫秒）：加载器键位只有按下沿，但按住不放有可能被判定成连续触发；
    /// 这一下是"退一层"，一秒退好几层会很晕。</summary>
    const int MinIntervalMs = 250;
    static long _lastAt;

    /// <summary>退格键入口（加载器键位 <c>Key.BACK</c> = VK_BACK = 8）。</summary>
    public static void OnBackspace()
    {
        try
        {
#if !WKA_STABLE
            // ⓪ 串链菜单（开发功能，F4，2026-10-15）：开着时退格 = 取消这个菜单
            //    （规划 §4.4.1 的键位口径：回车开跑 / 退格取消 / ESC 关门 / Ctrl+Shift+F4 停止）。
            //    排在"mod 自己的门"之前：它一开门就整表归它，别的门这时本来也开不了（互斥）。
            if (MainLineChainRecorder.HandleBackspace()) return;
#endif
            // ① mod 自己的门
            if (ReviewMode.IsOpen) { A11yLog.Info("[返回键] 退格 关复查门"); ReviewMode.Toggle(); return; }
            if (SettingsMenu.IsOpen) { SettingsMenu.OnBack(); return; }   // 设置菜单自己的"逐层退"，行为不变
            // ② 剧情站点菜单 / 传送确认框（2026-12-05 用户要求）：退格 = 返回上一级，
            //    与设置菜单同一套逐层退（站点表 → 线路表 → 退出菜单；传送确认 → 取消）。
            //    **必须排在路标声呐之前**：以前这一下落到声呐上——用户在站点表里按退格，
            //    菜单没退、声呐反而被打开了（用户实测报的就是这一条）。
            if (NavMenu.OnBackspace()) return;
            // ③ 世界里那一格：路标声呐（2026-10-09 用户需求）
            //    只在"总开关开着 + 此刻算战斗主页面"时归它（判据在 WaypointSonar 里），
            //    返回 true = 这一下它接管了，**不写日志、不播报**（用户口径）。
            //    其余一切情况返回 false，照旧往下走"返回上一层"——下面这条一个字不改。
            if (WaypointSonar.HandleBackspace()) return;
            // ④ 游戏界面里：当手柄 B 用
            BackOneLayer();
        }
        catch (Exception ex) { A11yLog.Error($"[返回键] 退格 处理异常: {ex.Message}"); }
    }

    /// <summary>退回上一层。两步走：① 页面里有"子菜单正开着"就按游戏手柄那套退一层
    /// （<see cref="MenuTreeBack"/>，键盘版 <c>FMenuHelper.TryBack()</c>）；② 没得退才发一下鼠标右键
    /// （游戏自己的 <c>IA_GSUIBack</c>）。判定与日志都在这儿，调用方只管按没按。</summary>
    static void BackOneLayer()
    {
        if (!CanSendBack(out string why)) { A11yLog.Info($"[返回键] 退格：不送右键（{why}）"); return; }
        long now = Environment.TickCount;
        if (_lastAt != 0L && now - _lastAt < MinIntervalMs) return;   // 连按：这一下不重复退层
        _lastAt = now;
        // ① 子菜单退一层（只有土地庙/申猴/复战结算这三处页面有菜单树，其余页面这一步空转）
        if (MenuTreeBack.TryBack(out string detail))
        {
            A11yLog.Info($"[返回键] 退格：{detail}（手柄 B 那层，键盘版）");
            return;
        }
        // ② 没得退：发右键（游戏自己的返回 = 关页面 / 退一层）
        InjectRightClick();
        A11yLog.Info("[返回键] 退格：注入鼠标右键（游戏自己的 IA_GSUIBack = 手柄B 返回上一层）");
    }

    /// <summary>此刻能不能替玩家"点右键"（见类注释那道闸）。</summary>
    static bool CanSendBack(out string why)
    {
        why = "";
        if (!GameState.IsInGame) { why = "非游戏内（主菜单/登录/加载）"; return false; }
        if (!GameWindow.IsForeground()) { why = "游戏窗口不在前台"; return false; }
        // 界面输入态是主判据（大地图/拍照/炼丹那些没进 mod 清单的页面也认）；
        // 输入型页面清单作兜底（输入态偶尔读不到时，背包/土地庙这类仍然认得出）。
        if (!MenuGate.UiInputMode() && !EnvironmentScanSpeaker.IsInputPageBlocked())
        {
            why = "没在游戏界面上（世界里右键是重攻击，不发）";
            return false;
        }
        return true;
    }

    /// <summary>注入"点一下鼠标右键"（按下 + 延时松开）。<c>mouse_event</c> 与
    /// <see cref="MouseHoldKeys"/> 同一个 API、同一个理由：游戏本来就把右键绑在 <c>IA_GSUIBack</c> 上，
    /// 不是模拟手柄、不是改键位，只是替键盘玩家把这一下按出去。</summary>
    static void InjectRightClick()
    {
        try
        {
            EnsureCursorInside();
            mouse_event(MOUSEEVENTF_RIGHTDOWN, 0, 0, 0, UIntPtr.Zero);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Thread.Sleep(UpDelayMs); mouse_event(MOUSEEVENTF_RIGHTUP, 0, 0, 0, UIntPtr.Zero); }
                catch { }
            });
        }
        catch (Exception ex) { A11yLog.Warning($"[返回键] 右键注入失败: {ex.Message}"); }
    }

    /// <summary>把光标挪进游戏窗口里（只在"光标本来不在窗口内"时动它）。
    /// <para>由来：鼠标消息是发给**光标底下那个窗口**的（不是发给前台窗口的）。世界里游戏把鼠标锁在窗口内，
    /// 所以 <see cref="MouseHoldKeys"/> 的 J/K 没这个毛病；界面态游戏把光标交还给系统，玩家（键盘党）的
    /// 光标可能停在副屏或别的窗口上——那一下右键就点给别人了，游戏这边一点反应都没有。
    /// 所以点之前先看一眼：不在窗口里就挪到窗口正中（这一刻玩家用的是键盘，动光标没有副作用）。</para></summary>
    static void EnsureCursorInside()
    {
        try
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return;
            if (!GetClientRect(h, out RECT r)) return;
            var tl = new POINT { X = r.Left, Y = r.Top };
            if (!ClientToScreen(h, ref tl)) return;
            int w = r.Right - r.Left, ht = r.Bottom - r.Top;
            if (w <= 0 || ht <= 0) return;
            if (!GetCursorPos(out POINT cur)) return;
            if (cur.X >= tl.X && cur.X < tl.X + w && cur.Y >= tl.Y && cur.Y < tl.Y + ht) return;   // 已经在窗口里
            SetCursorPos(tl.X + w / 2, tl.Y + ht / 2);
            A11yLog.Info("[返回键] 鼠标不在游戏窗口里：先把光标挪到窗口正中再点（否则这一下会点到别的窗口上）");
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    static extern bool SetCursorPos(int X, int Y);
}
