using System.Diagnostics;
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
/// ①游戏窗口必须是前台窗口（<see cref="GameForeground"/>）——否则 J 会点到别人的窗口上去；
/// ②非游戏内（主菜单/加载）不注入；
/// ③背包/商店/修行/土地庙等输入型页面打开时不注入（那种页面里左键是"点界面"，会被误当成攻击）；
/// ④mod 自己的门（设置菜单/复查门/剧情菜单/传送确认框）开着时不注入；
/// ⑤按住期间闸关了 → 立刻补一个"松开"，绝不把左键卡在按下状态（卡住 = 角色一直蓄力/视角乱转）。</para>
/// </summary>
internal static class MouseHoldKeys
{
    const int VK_J = 0x4A;
    const int VK_K = 0x4B;

    const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    const uint MOUSEEVENTF_LEFTUP = 0x0004;
    const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    const uint MOUSEEVENTF_RIGHTUP = 0x0010;

    /// <summary>轮询周期（毫秒）：10ms ≈ 加载器键位的响应量级，按住/松开的时差听不出来。</summary>
    const int PollMs = 10;

    static volatile Thread? _thread;
    static volatile bool _running;

    static bool _jKey;      // 上一轮读到 J 按着没有
    static bool _kKey;
    static bool _jDown;     // mod 已经替玩家按下了左键、还没松开
    static bool _kDown;
    /// <summary>本进程 pid（游戏进程 = 本进程，mod 是进程内的）。启动时取一次：
    /// <c>Process.GetCurrentProcess()</c> 每次都新建对象，10ms 一拍地调太浪费。</summary>
    static int _pid;

    public static void Start()
    {
        if (_running) return;
        _running = true;
        _jKey = _kKey = _jDown = _kDown = false;
        try { _pid = Process.GetCurrentProcess().Id; } catch { _pid = 0; }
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
        return GameForeground();
    }

    /// <summary>游戏窗口（UnrealWindow，属于本进程）是不是前台窗口。不是 → 一下都不注入。</summary>
    static bool GameForeground()
    {
        try
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return false;
            GetWindowThreadProcessId(h, out uint pid);
            return _pid != 0 && pid == (uint)_pid;
        }
        catch { return false; }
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

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
