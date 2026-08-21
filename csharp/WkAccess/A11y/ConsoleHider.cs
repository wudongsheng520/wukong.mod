using System.Runtime.InteropServices;

namespace WkAccess.A11y;

/// <summary>
/// 控制台窗口隐藏（2026-08-21 用户需求）：B1CSharpLoader 在 b1cs.ini 里 Console=1 时
/// 会为游戏进程分配一个黑色控制台窗口，玩家开箱即用时弹出来很碍眼。
/// Mod 初始化时把本进程的控制台窗口藏起来（GetConsoleWindow → SW_HIDE），
/// 日志照常写入文件（A11yLog → WkAccess.log），不受影响。
/// 发布包内 b1cs.ini 已默认 Console=0（窗口根本不会出现）；这里作为兜底——
/// 玩家若沿用旧的 Console=1 配置，mod 加载后也会自动把窗口藏掉。
/// </summary>
public static class ConsoleHider
{
    /// <summary>隐藏本进程的控制台窗口（没有控制台时静默跳过）。失败不影响任何功能。</summary>
    public static void HideIfPresent()
    {
        try
        {
            var hwnd = GetConsoleWindow();
            if (hwnd != IntPtr.Zero)
                ShowWindow(hwnd, SW_HIDE);
        }
        catch { /* 控制台隐藏失败不影响任何功能 */ }
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    const int SW_HIDE = 0;
}
