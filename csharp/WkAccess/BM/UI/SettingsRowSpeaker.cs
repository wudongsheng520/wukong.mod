using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11yMod;

namespace WkAccess.BM.UI;

/// <summary>
/// **设置菜单里"能改值"的那几行**的数值播报。
///
/// <para><b>两类行，两条不同的路</b>：</para>
/// <list type="number">
/// <item><b>左右切换行 / 下拉行</b>（<c>BI_SettingFixedItem_C</c>、<c>BI_SettingMenuItem_C</c>）——
/// 走**游戏自己的值变化通知**，按下那一刻就念。<c>DSConfigFixedItemData.CurSelectedItem</c> /
/// <c>DSConfigMenuItemData.CurSelectedItem</c> 都是 <c>GSUIBiProp&lt;ConfigFixedItem&gt;</c>：
/// 按右 → <c>OnSwitch(IsLeft:false)</c> → <c>ChangeCurSelectedItemWithIdx</c> →
/// <c>SetCurItemValue</c> → <c>CurSelectedItem.SetValue(UiClick, 新项)</c>；
/// 游戏自己的行控件（<c>VISettingFixedItem.OnChangeCurSelectedItem</c>）就订着它改 <c>TxtDesc</c>、
/// 放切换音效。<b>我们订的就是这一条</b>——这类行没有长按逻辑，不存在滑条那个坑。</item>
/// <item><b>滑动条行</b>（<c>BI_SettingSliderItem_C</c>，音量/分辨率缩放/色彩浓度这类）——
/// 走<b>松手读一次</b>：不订它的任何 prop，因为 <c>Num</c> 那条多播里排着长按的节奏
/// （详见 <see cref="BrightnessSpeaker"/> 的教训）。</item>
/// </list>
///
/// <para><b>零轮询</b>：订阅在"焦点第一次落进设置页的值行"时做一次（那时数据仓库已经就位），
/// 之后全靠游戏自己的通知；滑条那一路靠自家的按键松开事件（键盘左/右、手柄十字左/右、左摇杆左/右）。
/// 不占每帧泵、不起线程、不定时器。</para>
/// </summary>
internal static class SettingsRowSpeaker
{
    const string SliderPrefix = "BI_SettingSliderItem";
    const string FixedPrefix = "BI_SettingFixedItem";
    const string MenuPrefix = "BI_SettingMenuItem";

    const string KindSlider = "slider";
    const string KindFixed = "fixed";
    const string KindMenu = "menu";

    static bool _started;

    /// <summary>当前焦点所在的行（滑条那一路用）。</summary>
    static UnrealEngine.UMG.UUserWidget? _row;
    static string _kind = "";
    static string _last = "";

    /// <summary>游戏那条通知：<c>CurSelectedItem</c> 上我们挂的那一个（所有行共用同一个委托）。</summary>
    static GSUIBiProp<ConfigFixedItem>.ValueChangedHandler? _handler;
    static readonly HashSet<GSUIBiProp<ConfigFixedItem>> _hookedProps = new();

    public static void Init()
    {
        if (_started) return;
        _started = true;
        try
        {
            KeyboardPoller.OnAnyKeyUp += OnKeyUp;
            A11yLog.Info("[设置数值] ✅ 已就绪（左右切换/下拉行按下即念；滑动条行松手念：键盘左右 / 手柄十字左右 / 左摇杆左右）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[设置数值] 初始化异常（本功能不生效，其余照旧）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static void Stop()
    {
        _started = false;
        try { KeyboardPoller.OnAnyKeyUp -= OnKeyUp; } catch { }
        Unhook();
        _row = null;
        _kind = "";
        _last = "";
    }

    /// <summary>焦点进门（<c>H_FocusEnter</c> 调）。</summary>
    public static void NoteFocus(BUI_Button btn, string className)
    {
        try
        {
            string kind = "";
            if (className.StartsWith(SliderPrefix, StringComparison.Ordinal)) kind = KindSlider;
            else if (className.StartsWith(FixedPrefix, StringComparison.Ordinal)) kind = KindFixed;
            else if (className.StartsWith(MenuPrefix, StringComparison.Ordinal)) kind = KindMenu;

            if (kind.Length == 0)
            {
                _row = null;
                _kind = "";
                _last = "";
                return;
            }

            _row = btn as UnrealEngine.UMG.UUserWidget;
            _kind = kind;
            _last = ReadValue(_row, _kind) ?? "";

            // 左右切换/下拉行靠游戏的通知；第一次进来时把设置页的数据仓库订上
            if (kind != KindSlider) EnsureHooked();
        }
        catch
        {
            _row = null;
            _kind = "";
            _last = "";
        }
    }

    // ── 游戏的值变化通知（按下即念）──

    /// <summary>把设置页所有"左右切换/下拉"项订上（只订一次；换标签页重填的那些也会补订）。</summary>
    static void EnsureHooked()
    {
        try
        {
            var ds = GSG.DStoreSvc?.GetDSSetting();
            if (ds == null) return;
            _handler ??= OnItemChanged;
            HookList(ds.InnerSettingData);
            if (ds.ConfigData != null)
            {
                foreach (var kv in ds.ConfigData) HookList(kv.Value);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[设置数值] 订阅游戏通知失败（退回松手读）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void HookList(List<DSConfigData>? items)
    {
        if (items == null) return;
        for (int i = 0; i < items.Count; i++)
        {
            GSUIBiProp<ConfigFixedItem>? prop = null;
            if (items[i] is DSConfigFixedItemData f) prop = f.CurSelectedItem;
            else if (items[i] is DSConfigMenuItemData m) prop = m.CurSelectedItem;
            if (prop == null || _hookedProps.Contains(prop)) continue;
            try
            {
                prop.OnValueChanged += _handler;
                _hookedProps.Add(prop);
            }
            catch { }
        }
    }

    static void Unhook()
    {
        if (_handler != null)
        {
            foreach (var p in _hookedProps)
            {
                try { p.OnValueChanged -= _handler; } catch { }
            }
        }
        _hookedProps.Clear();
    }

    /// <summary>值变了（游戏线程、游戏那条切换链里）→ 只做一件事：念新值。
    /// 整段兜住：它跑在游戏 <c>GSUIBiProp.SetValue</c> 的多播里，异常会顺着进游戏代码。</summary>
    static void OnItemChanged(ChangeReason reason, ConfigFixedItem oldValue, ConfigFixedItem newValue)
    {
        try
        {
            if (reason == ChangeReason.UiInit) return;          // 进页对账不算"改了"
            if (newValue == null) return;
            if (ReferenceEquals(oldValue, newValue)) return;    // ForceInvoke 同一次：界面上没变化

            // 开关/画质这些项的 ConfigName 有的是本地化 key（实机念出过
            // "FUStUIWordDesc.45.Content"，就是这类）。游戏自己那边是 ToFText() 解的，
            // 这里走本仓同一个口径 ResolveLocKey；解不出来宁可不念，也不把 key 当人话念。
            string text = B1WidgetResolvers.ResolveLocKey(newValue.ConfigName) ?? "";
            if (text.Length == 0) return;
            if (B1WidgetResolvers.LooksLikeLocKey(text)) return;
            if (!GameState.IsPageOpen((int)EnPageID.Setting)) return;

            A11yLog.Debug($"[设置数值] {text}");
            A11yTolk.Speak(text, true);
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[设置数值] 播报异常: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    // ── 滑动条行：松手读一次 ──

    static void OnKeyUp(UnrealEngine.InputCore.FKey key)
    {
        try
        {
            if (!IsAdjustKey(key)) return;
            if (_row == null) return;

            // 只服务滑动条行（它没有"值变了"通知，只能松手读一次）。
            // 左右切换/下拉行一律走游戏那条通知，这里不再兜底。
            if (_kind != KindSlider) return;

            var row = _row;
            try { if (!row.IsValidLowLevel()) { _row = null; return; } } catch { _row = null; return; }

            string? value = ReadValue(row, _kind);
            if (string.IsNullOrEmpty(value)) return;
            if (value == _last) return;
            _last = value!;

            A11yLog.Debug($"[设置数值] {value}");
            A11yTolk.Speak(value!, true);
        }
        catch (Exception ex)
        {
            try { A11yLog.Warning($"[设置数值] 播报异常: {ex.GetType().Name}: {ex.Message}"); } catch { }
        }
    }

    /// <summary>调滑块的那三对键：键盘左/右 + 手柄十字左/右 + 左摇杆左/右（2026-12-15 补手柄）。
    /// 游戏自己的按键事件把这三套都送进来（摇杆方向键名是 Gamepad_LeftStick_Left/Right，
    /// 实机日志已见），原来只认键盘那对，手柄按了也读不到。</summary>
    static bool IsAdjustKey(UnrealEngine.InputCore.FKey key)
        => key.Equals(UnrealEngine.InputCore.EKeys.Left)
        || key.Equals(UnrealEngine.InputCore.EKeys.Right)
        || key.Equals(UnrealEngine.InputCore.EKeys.Gamepad_DPad_Left)
        || key.Equals(UnrealEngine.InputCore.EKeys.Gamepad_DPad_Right)
        || key.Equals(UnrealEngine.InputCore.EKeys.Gamepad_LeftStick_Left)
        || key.Equals(UnrealEngine.InputCore.EKeys.Gamepad_LeftStick_Right);

    /// <summary>这一行界面上显示的值。</summary>
    static string? ReadValue(UnrealEngine.UMG.UUserWidget? row, string kind)
    {
        if (row == null) return null;
        try
        {
            switch (kind)
            {
                case KindSlider:
                {
                    var slider = GSUIUtil.FindChildWidget(row, "BI_Slider") as UnrealEngine.UMG.UUserWidget;
                    if (slider == null) return null;
                    var v = B1WidgetResolvers.FindTextByName(slider, "TxtNum");
                    return string.IsNullOrEmpty(v) ? UIScreenTextProvider.FindAnyText(slider) : v;
                }
                case KindMenu:
                {
                    var biBtn = GSUIUtil.FindChildWidget(row, "BI_Btn") as UnrealEngine.UMG.UUserWidget;
                    if (biBtn == null) return null;
                    return B1WidgetResolvers.FindTextByName(biBtn, "TxtDesc");
                }
                case KindFixed:
                {
                    var v = B1WidgetResolvers.FindTextByName(row, "TxtDesc");
                    if (!string.IsNullOrEmpty(v)) return v;
                    var biBtn = GSUIUtil.FindChildWidget(row, "BI_Btn") as UnrealEngine.UMG.UUserWidget;
                    return biBtn == null ? null : B1WidgetResolvers.FindTextByName(biBtn, "TxtDesc");
                }
                default:
                    return null;
            }
        }
        catch { return null; }
    }
}
