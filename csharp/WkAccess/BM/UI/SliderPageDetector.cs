using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 滑块界面（场景亮度调整）检测器。
/// 信号：UIInitSetting 页面持有的 BrightnessCanvas 容器可见性（游戏切换子界面时由游戏控制，可靠区分主菜单/亮度界面）。
/// 行为：进入亮度界面 → 自动播报一次；返回主菜单 → 复位；再进入 → 再次播报。
/// 检测方式：轮询（自动播报，≤2s 延迟）+ 焦点抑制事件（进入后按键立即兜底播报）。
/// </summary>
public static class SliderPageDetector
{
    /// <summary>检测到进入滑块界面（场景亮度调整）时触发，由 A11yMod 层订阅并朗读</summary>
    public static event Action? OnSliderEnter;

    static bool _inSlider;

    /// <summary>轮询检测（SceneMonitor.OnTick 调用）：进入播报、退出复位</summary>
    public static void Poll()
    {
        if (IsBrightnessActive())
        {
            TryEnter();
        }
        else
        {
            _inSlider = false;
        }
    }

    /// <summary>焦点抑制事件（进入亮度界面后按方向键）：若尚未播报则立即兜底播报</summary>
    public static void NotifyFocusSuppressed()
    {
        if (IsBrightnessActive()) TryEnter();
    }

    /// <summary>焦点正常输出（回到可导航的普通界面）：复位状态</summary>
    public static void NotifyFocusNormal() => _inSlider = false;

    static void TryEnter()
    {
        if (_inSlider) return;
        _inSlider = true;
        A11yLog.Info("[SliderPageDetector] 进入滑块界面（场景亮度调整）");
        OnSliderEnter?.Invoke();
    }

    static bool IsBrightnessActive()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return false;

            var field = topPage.GetType().GetField("BrightnessCanvas",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var canvas = field?.GetValue(topPage) as UWidget;
            if (canvas == null || !canvas.IsValidLowLevel()) return false;

            return canvas.IsVisible();
        }
        catch
        {
            return false;
        }
    }
}
