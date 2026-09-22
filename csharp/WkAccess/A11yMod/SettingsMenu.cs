using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 设置菜单（M1 能听版）：Ctrl+Z 呼出/关闭；菜单门内 ↑↓ 选、←→ 调数值、回车开关/进入/动作、退格返回。
/// 两级：分组（战斗辅助/导航辅助）→ 条目。剧情站点子树与三类扫描音量后续接入。
/// 开门静音其他播报（A11yTolk.Suppressed），关门恢复；与复查记录互斥（谁开门谁拥有 ↑↓）。
///
/// 2026-09-22 用户实机 bug 修复：本文件原来把"拼文本"和"发声"分成了两个函数，但导航各处
/// 只调了拼文本的那个（`SpeakCurrent();` 返回值直接丢掉）→ 菜单能开、条目能选、值能改，
/// **就是一个字都不念**。现在统一成：CurrentText() 只拼、AnnounceCurrent() 拼+念，
/// 所有导航路径一律走 AnnounceCurrent()。教训：读屏软件里"改了状态但没播报" = 功能不存在。
/// </summary>
public static class SettingsMenu
{
    const int KEY_GUARD_MS = 150;   // 按键防抖（同 ReviewMode.NavGate，防按住连响）

    static bool _open;
    static int _level;      // 0=分组，1=条目
    static int _groupIdx;
    static int _itemIdx;

    // 防抖时刻：**每个键各自一个**。原来六个键共用一个 _lastKeyAt，
    // 结果"按完↑马上按回车"会被当成同一次抖动吞掉（也是 2026-09-22 一起修的）。
    static int _lastUpAt, _lastDownAt, _lastLeftAt, _lastRightAt, _lastEnterAt, _lastBackAt;

    public static bool IsOpen => _open;

    public static void Toggle()
    {
        if (_open) Close();
        else Open();
    }

    public static void Open()
    {
        if (_open) return;
        if (ReviewMode.IsOpen) ReviewMode.Close();   // 与复查互斥
        _open = true;
        _level = 0;
        _groupIdx = 0;
        _itemIdx = 0;
        A11yTolk.Suppressed = true;                  // 静音其他播报
        Speak("设置菜单，" + CurrentText());
    }

    public static void Close()
    {
        if (!_open) return;
        _open = false;
        Speak("设置菜单关闭");
        A11yTolk.Suppressed = false;
    }

    /// <summary>卸载/热重载：静默复位（不播报、解除静音闸）。</summary>
    public static void Stop()
    {
        _open = false;
        A11yTolk.Suppressed = false;
    }

    public static void OnUp()
    {
        if (!_open || !KeyGate(ref _lastUpAt)) return;
        if (_level == 0)
            _groupIdx = (_groupIdx - 1 + SettingsRegistry.Groups.Count) % SettingsRegistry.Groups.Count;
        else
        {
            var c = CurrentGroup.Items.Count;
            if (c > 0) _itemIdx = (_itemIdx - 1 + c) % c;
        }
        AnnounceCurrent();
    }

    public static void OnDown()
    {
        if (!_open || !KeyGate(ref _lastDownAt)) return;
        if (_level == 0)
            _groupIdx = (_groupIdx + 1) % SettingsRegistry.Groups.Count;
        else
        {
            var c = CurrentGroup.Items.Count;
            if (c > 0) _itemIdx = (_itemIdx + 1) % c;
        }
        AnnounceCurrent();
    }

    public static void OnLeft()
    {
        if (!_open || !KeyGate(ref _lastLeftAt)) return;
        var d = CurrentItem;
        if (d == null || d.Kind != SettingKind.Int) { AnnounceCurrent(); return; }
        SettingsRegistry.SetInt(d, SettingsRegistry.ReadInt(d) - d.Step);
    }

    public static void OnRight()
    {
        if (!_open || !KeyGate(ref _lastRightAt)) return;
        var d = CurrentItem;
        if (d == null || d.Kind != SettingKind.Int) { AnnounceCurrent(); return; }
        SettingsRegistry.SetInt(d, SettingsRegistry.ReadInt(d) + d.Step);
    }

    public static void OnEnter()
    {
        if (!_open || !KeyGate(ref _lastEnterAt)) return;
        if (_level == 0)
        {
            _level = 1;
            _itemIdx = 0;
            AnnounceCurrent();
            return;
        }
        var d = CurrentItem;
        if (d == null) return;
        switch (d.Kind)
        {
            case SettingKind.Bool: SettingsRegistry.ToggleBool(d); break;   // 自带播报"名称：开/关"
            case SettingKind.Int: SettingsRegistry.SpeakValue(d); break;
            case SettingKind.Action: d.RunAction?.Invoke(); break;
        }
    }

    public static void OnBack()
    {
        if (!_open || !KeyGate(ref _lastBackAt)) return;
        if (_level == 1) { _level = 0; AnnounceCurrent(); return; }
        Close();
    }

    static SettingGroup CurrentGroup => SettingsRegistry.Groups[_groupIdx];

    static SettingDef? CurrentItem
    {
        get
        {
            if (_level != 1) return null;
            var g = CurrentGroup;
            if (_itemIdx < 0 || _itemIdx >= g.Items.Count) return null;
            return g.Items[_itemIdx];
        }
    }

    /// <summary>导航后播报当前选中项。**改选中一律调这个**（不是 CurrentText）。</summary>
    static void AnnounceCurrent()
    {
        var text = CurrentText();
        A11yLog.Info($"[SettingsMenu] {(_level == 0 ? "组" : "项")} → {text}");
        Speak(text);
    }

    /// <summary>只拼"当前选中项"的文本，不发声（开门时的"设置菜单，X/Y，组名"用）。</summary>
    static string CurrentText()
    {
        if (_level == 0)
        {
            var g = SettingsRegistry.Groups[_groupIdx];
            return $"{_groupIdx + 1}/{SettingsRegistry.Groups.Count}，{g.Name}";
        }
        var d = CurrentItem;
        if (d == null) return "";
        var val = SettingsRegistry.ValueText(d);
        var v = d.Kind == SettingKind.Action ? "" : "，" + val;
        return $"{_itemIdx + 1}/{CurrentGroup.Items.Count}，{d.Name}{v}";
    }

    /// <summary>按键防抖（每个键各自计时）。用 0 当"还没按过"的哨兵时必须配 `!= 0`——
    /// Environment.TickCount 可为负（机器连续开机超 24.85 天），否则第一个键会被永久判成"太快"。</summary>
    static bool KeyGate(ref int lastAt)
    {
        int now = Environment.TickCount;
        if (lastAt != 0 && now - lastAt < KEY_GUARD_MS) return false;
        lastAt = now;
        return true;
    }

    static void Speak(string text) => A11yTolk.Speak(text, interrupt: true, bypassSuppress: true);
}
