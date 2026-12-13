using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 滑块界面（场景亮度调整）检测器。
/// 信号：UIInitSetting 页面持有的 BrightnessCanvas 容器可见性（游戏切换子界面时由游戏控制，可靠区分主菜单/亮度界面）。
/// 行为：进入亮度界面 → 自动播报一次；返回主菜单 → 复位；再进入 → 再次播报。
/// 触发：<b>游戏自己的两个切换回调</b>（<c>UIInitSetting.ShowBriAnim</c> / <c>ShowPbSettingAnim</c>
/// 后置补丁，2026-10-10 性能改造 §四.6·6.3 替掉原来的 2 秒轮询）
/// + 焦点抑制事件（进入后按键立即兜底播报，本来就是事件驱动，保留）。
/// </summary>
public static class SliderPageDetector
{
    /// <summary>检测到进入滑块界面（场景亮度调整）时触发，由 A11yMod 层订阅并朗读</summary>
    public static event Action? OnSliderEnter;

    static bool _inSlider;

    /// <summary>亮度滑块视图现在是否显示着（<see cref="BrightnessSpeaker"/> 用它把页 34 的数值朗读
    /// 限定在"亮度那一步"——那页还管语言/字幕/帧率，别处动了滑条不该出声）。</summary>
    public static bool IsActive => _inSlider;

    /// <summary>进入滑块视图（<c>UIInitSetting.ShowBriAnim</c> 后置补丁调用）：进就念一次
    /// （<c>_inSlider</c> 保证同一次进入只念一遍）。</summary>
    public static void NotifySliderShown() => TryEnter();

    /// <summary>退出滑块视图（<c>UIInitSetting.ShowPbSettingAnim</c> 后置补丁调用）：复位状态，
    /// 下次再进还会念——原来这一步靠 2 秒轮询里"BrightnessCanvas 不可见了"判定，那支表已删。</summary>
    public static void NotifySliderHidden() => _inSlider = false;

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
