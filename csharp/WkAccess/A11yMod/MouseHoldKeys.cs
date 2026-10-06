using System.Runtime.InteropServices;
using System.Threading;
using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘 <c>J</c> / <c>K</c> = 鼠标左键 / 右键的"按住与松开"（2026-10-03 用户键位表）：
/// 按 J 等于按住鼠标左键（轻攻击，按住即蓄力），松手就等于松开；K 同理是右键（重攻击）。
///
/// <para><b>这是往游戏里注入鼠标消息（<c>mouse_event</c>），不是模拟手柄</b>——游戏本来就认鼠标左键/右键，
/// 我们只是替键盘玩家把这两下"代按"出去。之所以要注入而不是找游戏的键盘键位：游戏键盘方案里
/// 轻重攻击本来就绑在鼠标上，没有对应的键盘键可借。</para>
///
/// <para>轮询线程 10ms（与加载器键位同一个量级）：只认"按下沿/松开沿"，按住多久就按住多久。
/// 键盘那边读的是 <c>GetAsyncKeyState</c>（全局状态，与加载器 KeyUtils 的 GetKeyState 各自独立、互不影响）。</para>
///
/// <para><b>注入闸（少了这个会出事）</b>：
/// ①游戏窗口必须是前台窗口（<see cref="GameWindow.IsForeground"/>）——否则 J 会点到别人的窗口上去；
/// ②非游戏内（主菜单/加载）不注入；
/// ③背包/商店/修行/土地庙等输入型页面打开时不注入（那种页面里左键是"点界面"，会被误当成攻击）；
/// ④mod 自己的门（设置菜单/复查门/剧情菜单/传送确认框）开着时不注入；
/// ⑤按住期间闸关了 → 立刻补一个"松开"，绝不把左键卡在按下状态（卡住 = 角色一直蓄力/视角乱转）。</para>
///
/// <para><b>2026-10-06 追加：<c>PageUp</c> / <c>PageDown</c> = 鼠标滚轮上 / 下</b>
/// （用户要求：战斗中换丹药格）。为什么还是注入鼠标而不是走游戏自己的门路：
/// 滚轮在战斗里只干一件事——<c>IA_B1BattleScroll</c>，全游戏只有丹药栏
/// （<c>VIMShortcutItem.OnInputMouseScroll</c>）在听它，所以"替玩家滚一格"跟"替玩家按左键"
/// 是同一种代按，行为跟真滚轮逐字一致（HUD 拉出来、写选中格、挪高亮、切换音全是游戏自己干的）。
/// 与 J/K 不同的两点：①滚轮是"按一下滚一格"，没有按住/松开，所以不走进那个 10ms 轮询线程，
/// 直接挂在加载器键位上（<c>Key.PRIOR</c>/<c>Key.NEXT</c>，即 Win32 的 PageUp/PageDown；
/// 输入表 dump 里这两个键游戏一个都没绑，不会撞）；②多一条闸：只在战斗主界面里注入
/// （<see cref="GameState.IsBattleMainShowing"/>），免得过场/异常界面里滚出一下没人认的轮子。
/// 注入之后由 <c>QuickItemSelectPatch</c>（挂在 <c>BI_ShortcutItemCS.UpdateGrid</c>）念出选中格。</para>
/// </summary>
internal static class MouseHoldKeys
{
    const int VK_J = 0x4A;
    const int VK_K = 0x4B;

    const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    const uint MOUSEEVENTF_LEFTUP = 0x0004;
    const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    /// <summary>滚轮事件标志（<c>mouse_event</c> 的 dwFlags）。</summary>
    const uint MOUSEEVENTF_WHEEL = 0x0800;
    /// <summary>一格滚轮的增量（Windows 固定 120）：正=向上滚（远离用户），负=向下滚。</summary>
    const int WHEEL_DELTA = 120;

    /// <summary>轮询周期（毫秒）：10ms ≈ 加载器键位的响应量级，按住/松开的时差听不出来。</summary>
    const int PollMs = 10;

    static volatile Thread? _thread;
    static volatile bool _running;

    static bool _jKey;      // 上一轮读到 J 按着没有
    static bool _kKey;
    static bool _jDown;     // mod 已经替玩家按下了左键、还没松开
    static bool _kDown;

    public static void Start()
    {
        if (_running) return;
        _running = true;
        _jKey = _kKey = _jDown = _kDown = false;
        _thread = new Thread(Loop) { IsBackground = true, Name = "MouseHoldKeys" };
        _thread.Start();
        A11yLog.Info("[鼠标键] ✅ 启动（J=鼠标左键、K=鼠标右键，按住/松开）");
    }

    public static void Stop()
    {
        _running = false;
        var t = _thread;
        _thread = null;
        // 先等轮询线程退出这一轮，再去"补松开"：否则它可能刚好卡在循环体里，
        // 在下面松开之后又注入一个"按下"（旧线程注入的左键就再也没人松开了——
        // 热重载后新实例的 _jDown 是 false，永远补不上这一下）。Join 带超时：最多等 50ms，
        // 等不到也照常往下走，绝不在卸载路径上卡住游戏线程。
        try { t?.Join(50); } catch { }
        // 卸载/热重载时把按着的键松开，别把游戏的左键留在按下状态
        try
        {
            if (_jDown) { Inject(MOUSEEVENTF_LEFTUP, "左键松开(卸载)"); _jDown = false; }
            if (_kDown) { Inject(MOUSEEVENTF_RIGHTUP, "右键松开(卸载)"); _kDown = false; }
        }
        catch { }
    }

    // ── PageUp / PageDown = 鼠标滚轮上 / 下（战斗中换丹药格，2026-10-06）──────────
    // 不走进上面那个 10ms 轮询线程：滚轮是"按一下滚一格"，没有按住/松开，加载器键位就够了。

    /// <summary>PageUp：替玩家向上滚一格 = 丹药栏往前换一格
    /// （游戏侧 <c>axis1D &gt; 0</c> → 格号 -1，见 <c>VIMShortcutItem.OnInputMouseScroll</c>）。</summary>
    public static void WheelUp() => InjectWheel(WHEEL_DELTA, "滚轮上（PageUp）");

    /// <summary>PageDown：替玩家向下滚一格 = 丹药栏往后换一格（<c>axis1D &lt; 0</c> → 格号 +1）。</summary>
    public static void WheelDown() => InjectWheel(-WHEEL_DELTA, "滚轮下（PageDown）");

    /// <summary>注入一格滚轮（加载器键线程调）。闸里那句"战斗主界面在不在台上"要碰游戏对象，
    /// 按仓库规矩一律排队到游戏线程上做（与 <c>CameraTurnKeys</c> 每一拍同一套做法）；
    /// 滚轮本身不挑线程，但跟闸放一起更省事，也不差这一帧。</summary>
    static void InjectWheel(int delta, string what)
    {
        try { FThreading.RunOnGameThread(() => InjectWheelOnGameThread(delta, what)); }
        catch (Exception ex) { A11yLog.Warning($"[鼠标键] {what} 排队失败: {ex.Message}"); }
    }

    /// <summary>游戏线程上真正干活：过闸 → 注入一格滚轮。
    /// 闸比 J/K 多一条"战斗主界面在台上"（滚轮在战斗里只用来换丹药格，过场或异常界面里滚出一下没人认）；
    /// 过不了闸只写一行日志、不注入。</summary>
    static void InjectWheelOnGameThread(int delta, string what)
    {
        try
        {
            if (!Allowed())
            {
                A11yLog.Info($"[鼠标键] {what} 未注入：此刻不该注入"
                             + "（非游戏内／输入型页面／mod 的门开着／窗口不在前台）");
                return;
            }
            if (!GameState.IsBattleMainShowing)
            {
                A11yLog.Info($"[鼠标键] {what} 未注入：不在战斗主界面");
                return;
            }
            mouse_event(MOUSEEVENTF_WHEEL, 0, 0, (uint)delta, UIntPtr.Zero);
            // Info 级（不是 Debug）：用户报"PageUp 按了没反应"时，有这一行 = 滚轮发出去了、
            // 没有 = 被上面的闸挡了（挡的原因也在日志里）。
            A11yLog.Info($"[鼠标键] {what} 已注入（换丹药格）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[鼠标键] {what} 注入失败: {ex.Message}");
        }
    }

    static void Loop()
    {
        var me = Thread.CurrentThread;
        while (_running && ReferenceEquals(me, _thread))
        {
            try
            {
                bool jNow = KeyDown(VK_J);
                bool kNow = KeyDown(VK_K);
                // 闸只在"真按着键"的时候问：两个键都没按 = 这轮什么都不用管。
                // 为什么要省这一下：Allowed() 会拷一份可见页面快照（GameState.VisiblePages 内部 ToArray+锁），
                // 10ms 一拍地空转会把游戏线程的页面锁白抢 100 次/秒。
                bool active = jNow || kNow;
                bool ok = !active || Allowed();

                // 左键（J）
                if (jNow && !_jKey)
                {
                    if (ok) { Inject(MOUSEEVENTF_LEFTDOWN, "左键按下"); _jDown = true; }
                }
                else if (!jNow && _jKey)
                {
                    if (_jDown) { Inject(MOUSEEVENTF_LEFTUP, "左键松开"); _jDown = false; }
                }
                else if (jNow && _jDown && !ok)
                {
                    Inject(MOUSEEVENTF_LEFTUP, "左键松开(闸关)");
                    _jDown = false;
                }
                _jKey = jNow;

                // 右键（K）
                if (kNow && !_kKey)
                {
                    if (ok) { Inject(MOUSEEVENTF_RIGHTDOWN, "右键按下"); _kDown = true; }
                }
                else if (!kNow && _kKey)
                {
                    if (_kDown) { Inject(MOUSEEVENTF_RIGHTUP, "右键松开"); _kDown = false; }
                }
                else if (kNow && _kDown && !ok)
                {
                    Inject(MOUSEEVENTF_RIGHTUP, "右键松开(闸关)");
                    _kDown = false;
                }
                _kKey = kNow;
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[鼠标键] 轮询异常: {ex.Message}");
            }
            Thread.Sleep(PollMs);
        }
    }

    /// <summary>此刻能不能注入（见类注释里那五条闸）。</summary>
    static bool Allowed()
    {
        if (!GameState.IsInGame) return false;
        if (EnvironmentScanSpeaker.IsInputPageBlocked()) return false;
        if (SettingsMenu.IsOpen || ReviewMode.IsOpen) return false;
        if (NavMenu.CurrentMode != NavMenu.Mode.Idle) return false;
        return GameWindow.IsForeground();
    }

    static bool KeyDown(int vk)
    {
        try { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
        catch { return false; }
    }

    static void Inject(uint flag, string what)
    {
        try
        {
            mouse_event(flag, 0, 0, 0, UIntPtr.Zero);
            // Info 级（不是 Debug）：日志文件最低级别是 Info，用户报"J 按了没反应"时，
            // 有这一行 = 注入成功发出去了、没有 = 被闸挡了（闸的判定在 Allowed 里）。
            A11yLog.Info($"[鼠标键] {what}（J/K 注入鼠标消息）");
        }
        catch (Exception ex) { A11yLog.Warning($"[鼠标键] {what} 注入失败: {ex.Message}"); }
    }

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
}
