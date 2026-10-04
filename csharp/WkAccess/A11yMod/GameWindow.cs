using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WkAccess.A11yMod;

/// <summary>
/// 游戏窗口的小工具（2026-10-04 抽出）：目前只有一件事 —— "前台窗口是不是本进程的游戏窗口"。
///
/// <para><b>为什么这件事值得单独一个类</b>：键盘那三套（<see cref="MouseHoldKeys"/> 注入鼠标按键、
/// <see cref="CameraTurnKeys"/> 转镜头、<see cref="GameTargetLock"/> 回车锁定）都要这一道闸，
/// 原先各自抄了一份一模一样的 <c>GameForeground()</c>。三份同样的 P/Invoke 没有意义，
/// 合成一份，闸的语义只有一处可改。</para>
///
/// <para><b>为什么要这道闸</b>：mod 读的是 <c>GetAsyncKeyState</c>（全局键状态），
/// 玩家在别的窗口里按 J / 方向键 / 回车，mod 一样能看见。少了这道闸就会出现
/// "在浏览器里按回车，游戏里锁了个怪"这种事。判据用 pid 相等：mod 是进程内的，
/// 本进程 = 游戏进程。</para>
/// </summary>
internal static class GameWindow
{
    /// <summary>本进程 pid。<c>Process.GetCurrentProcess()</c> 每次都新建对象，
    /// 而这道闸是按拍问的（30ms 一次），所以懒取一次就缓存住。</summary>
    static int _pid;

    /// <summary>前台窗口是不是本进程的（本进程 = 游戏进程）。取不到一律返回 false（保守：不动作）。</summary>
    public static bool IsForeground()
    {
        try
        {
            if (_pid == 0)
            {
                try { _pid = Process.GetCurrentProcess().Id; } catch { return false; }
            }
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return false;
            GetWindowThreadProcessId(h, out uint pid);
            return pid != 0 && pid == (uint)_pid;
        }
        catch { return false; }
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
