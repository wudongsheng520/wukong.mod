using WkAccess.A11y;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 操作帮助菜单（2026-10-04 用户要求：<b>F1</b> 呼出，顶层三项「手柄操作／键盘操作／其他」，
/// 进去以后用键盘的上下光标逐条查阅，内容分模块引导）。
///
/// <para><b>键位与层次</b>（全部由 <see cref="KeyBindings"/> 分发，本类只管门内的行为）：
/// <c>F1</c> 开／关；顶层 <c>↑↓</c> 在三项之间选、<c>回车</c> 或 <c>→</c> 进入；
/// 列表内 <c>↑↓</c> 逐条念、<c>←→</c> 跳到上／下一个模块的第一条、<c>回车</c> 复读当前条；
/// <c>退格</c> 从列表回顶层、在顶层就是退出；再按 <c>F1</c> 任何一层都直接关掉。</para>
///
/// <para><b>念法</b>（用户 2026-10-04 定的口径）：不要"第几条／共几条"，
/// 就是 <c>序号，正文</c>；换模块的那一条把模块名念在前面当分节引导（同模块内不重复念）。
/// 刚打开时把顶层三项连着念一遍（"1，手柄操作。2，键盘操作。3，其他。"），之后每按一下只念当前那条。</para>
///
/// <para><b>为什么它是一扇"门"</b>：门里 <c>↑↓←→/回车/退格</c> 归它，别的 mod 快捷键一律静默
/// （<see cref="KeyboardHotkeys.ModDoorOpen"/>、<c>CameraTurnKeys</c>、<c>MouseHoldKeys</c> 都把它算进"门"里
/// ——尤其方向键：不挡的话门里按 ↑↓ 会一边翻手册一边转镜头）。开门期间用同一套静音闸
/// （<see cref="A11yTolk.Suppressed"/>）把别的播报压住，免得"获得某某"这类消息插进来把正在念的条目掐断；
/// 本类自己的播报走 <c>bypassSuppress</c>（与设置菜单同款，2026-09-23 那套）。</para>
///
/// <para><b>开不了门的两种情况</b>（都会说一句原因，不装死）：
/// ①输入型页面开着（背包／商店／修行／设置…）——那些页面 ↑↓ 归游戏走焦点，抢过来会两套声音打架；
/// ②mod 自己的另一扇门开着（设置菜单／复查／属性菜单／剧情菜单）——两扇门同时在门里，
/// 玩家不知道在跟谁说话（这是设置菜单 2026-09-22 定的同一条规矩）。</para>
/// </summary>
internal static class HelpMenu
{
    /// <summary>按键防抖（毫秒）：加载器的按键是轮询，按住不放会连响（同 ReviewMode/SettingsMenu）。
    /// **每个键各自计时**——共用一个时间戳会把"按完↑马上按回车"吞掉（设置菜单 2026-09-22 踩过）。</summary>
    const int KEY_GUARD_MS = 120;

    enum Level
    {
        Closed,
        /// <summary>顶层：手柄操作／键盘操作／其他。</summary>
        Top,
        /// <summary>某个分类的条目列表。</summary>
        List,
    }

    static volatile bool _alive = true;
    static Level _level = Level.Closed;
    static int _topIndex;      // 顶层选中项（0=手柄操作 1=键盘操作 2=其他）
    static int _itemIndex;     // 列表内选中条（相对 CurrentItems）
    static int _lastToggleAt;  // F1（防"按住 F1 开关连闪"）
    static int _lastUpAt, _lastDownAt, _lastLeftAt, _lastRightAt, _lastEnterAt, _lastBackAt;

    /// <summary>门开着没有（键位分发、其他模块的守卫都问这一句）。</summary>
    public static bool IsOpen => _level != Level.Closed;

    /// <summary>Init／热重载：复位状态（不播报）。</summary>
    public static void Start()
    {
        _alive = true;
        _level = Level.Closed;
        _topIndex = 0;
        _itemIndex = 0;
        _lastToggleAt = _lastUpAt = _lastDownAt = _lastLeftAt = _lastRightAt = _lastEnterAt = _lastBackAt = 0;
    }

    /// <summary>DeInit／热重载：旧程序集不再响应按键回调，静默复位并解除静音闸。</summary>
    public static void Stop()
    {
        _alive = false;
        _level = Level.Closed;
        A11yTolk.Suppressed = false;
        A11yLog.Info("[帮助] Stop（热重载/卸载）：复位并解除静音闸");
    }

    /// <summary>F1：开门／关门。</summary>
    public static void Toggle()
    {
        if (!_alive) return;
        if (!KeyGate(ref _lastToggleAt)) return;
        try
        {
            if (_level != Level.Closed)
            {
                Close();
                return;
            }
            Open();
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[帮助] 开关异常: {ex.Message}");
        }
    }

    static void Open()
    {
        // ①输入型页面里不开（理由见类注释）：说一句原因比装死强，玩家知道是"场合不对"而不是"键坏了"。
        if (EnvironmentScanSpeaker.IsInputPageBlocked())
        {
            A11yLog.Info("[帮助] F1 忽略: 输入型页面开着");
            Speak("开着界面，先关掉界面再按 F1");
            return;
        }
        // ②mod 自己的另一扇门开着时不开（理由见类注释）。
        if (SettingsMenu.IsOpen || ReviewMode.IsOpen || PlayerAttrMenu.IsOpen
            || NavMenu.CurrentMode != NavMenu.Mode.Idle)
        {
            A11yLog.Info("[帮助] F1 忽略: mod 的另一扇门开着");
            Speak("先把别的菜单关掉，再按 F1");
            return;
        }

        _level = Level.Top;
        _topIndex = 0;
        _itemIndex = 0;
        A11yTolk.Suppressed = true;   // 静音闸 ON（与设置菜单同款）：别的播报别插进来掐断手册
        A11yLog.Info("[帮助] 打开操作帮助（顶层：1 手柄操作 / 2 键盘操作 / 3 其他）");
        // 开一次把三项连着念一遍（用户要的"1，xxxxx、2，xxxxx"口径），顺带把两个键的用法交代掉
        Speak("操作帮助。1，手柄操作。2，键盘操作。3，其他。回车进入，退格退出。");
    }

    /// <summary>关门（F1 或顶层退格）。</summary>
    static void Close()
    {
        if (_level == Level.Closed) return;
        _level = Level.Closed;
        _itemIndex = 0;
        A11yTolk.Suppressed = false;
        A11yLog.Info("[帮助] 关闭");
        Speak("帮助关闭");
    }

    /// <summary>↑：顶层上一项／列表上一条。</summary>
    public static void OnUp()
    {
        if (!_alive || _level == Level.Closed) return;
        if (!KeyGate(ref _lastUpAt)) return;
        Move(-1);
    }

    /// <summary>↓：顶层下一项／列表下一条。</summary>
    public static void OnDown()
    {
        if (!_alive || _level == Level.Closed) return;
        if (!KeyGate(ref _lastDownAt)) return;
        Move(1);
    }

    /// <summary>←：列表里跳到上一个模块的第一条；顶层无功能（静默）。</summary>
    public static void OnLeft()
    {
        if (!_alive || _level != Level.List) return;
        if (!KeyGate(ref _lastLeftAt)) return;
        JumpModule(-1);
    }

    /// <summary>→：顶层进入当前项（同回车）；列表里跳到下一个模块的第一条。</summary>
    public static void OnRight()
    {
        if (!_alive || _level == Level.Closed) return;
        if (!KeyGate(ref _lastRightAt)) return;
        try
        {
            if (_level == Level.Top) { EnterCurrent(); return; }
            JumpModule(1);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[帮助] → 处理异常: {ex.Message}");
        }
    }

    /// <summary>回车：顶层进入当前项；列表里复读当前条。</summary>
    public static void OnEnter()
    {
        if (!_alive || _level == Level.Closed) return;
        if (!KeyGate(ref _lastEnterAt)) return;
        try
        {
            if (_level == Level.Top) { EnterCurrent(); return; }
            A11yLog.Info("[帮助] 回车复读当前条");
            SpeakCurrent();
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[帮助] 回车处理异常: {ex.Message}");
        }
    }

    /// <summary>退格：列表里回顶层；顶层就是退出。</summary>
    public static void OnBack()
    {
        if (!_alive || _level == Level.Closed) return;
        if (!KeyGate(ref _lastBackAt)) return;
        try
        {
            if (_level == Level.List)
            {
                _level = Level.Top;
                _itemIndex = 0;
                A11yLog.Info($"[帮助] 返回顶层（当前 {_topIndex + 1}，{CurrentName}）");
                Speak($"{_topIndex + 1}，{CurrentName}");
                return;
            }
            Close();
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[帮助] 退格处理异常: {ex.Message}");
        }
    }

    static void Move(int delta)
    {
        try
        {
            if (_level == Level.Top)
            {
                int next = _topIndex + delta;
                if (next < 0) { Speak("已经是第一项"); return; }
                if (next >= HelpRegistry.TopNames.Length) { Speak("已经是最后一项"); return; }
                _topIndex = next;
                A11yLog.Info($"[帮助] 顶层选择 {_topIndex + 1}，{CurrentName}");
                Speak($"{_topIndex + 1}，{CurrentName}");
                return;
            }

            var items = CurrentItems;
            if (items.Count == 0) { Speak($"{CurrentName}里还没有内容"); return; }
            int ni = _itemIndex + delta;
            if (ni < 0) { Speak("已经是第一条"); return; }
            if (ni >= items.Count) { Speak("已经是最后一条"); return; }
            _itemIndex = ni;
            SpeakCurrent();
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[帮助] 翻项异常: {ex.Message}");
        }
    }

    /// <summary>←→ 在列表里跨模块跳：跳到相邻模块的第一条（分类引导用；用户没点名要，觉得多余可删）。</summary>
    static void JumpModule(int dir)
    {
        var items = CurrentItems;
        if (items.Count == 0) return;
        string cur = items[_itemIndex].Module;
        if (dir > 0)
        {
            for (int i = _itemIndex + 1; i < items.Count; i++)
                if (items[i].Module != cur) { _itemIndex = i; SpeakCurrent(); return; }
            Speak("已经是最后一个模块");
            return;
        }
        for (int i = _itemIndex - 1; i >= 0; i--)
            if (items[i].Module != cur) { _itemIndex = i; SpeakCurrent(); return; }
        Speak("已经是第一个模块");
    }

    static void EnterCurrent()
    {
        var items = CurrentItems;
        if (items.Count == 0)
        {
            // 「其他」现在就是这一种状态（用户 2026-10-04："等我指示"）
            A11yLog.Info($"[帮助] 「{CurrentName}」还没有内容，不进入");
            Speak($"{CurrentName}，还没有内容");
            return;
        }
        _level = Level.List;
        _itemIndex = 0;
        A11yLog.Info($"[帮助] 进入「{CurrentName}」共 {items.Count} 条");
        SpeakCurrent();
    }

    /// <summary>念当前条：换模块时前面加模块名当分节引导，正文一律是「序号，正文」。</summary>
    static void SpeakCurrent()
    {
        var items = CurrentItems;
        if (items.Count == 0) return;
        var e = items[_itemIndex];
        bool newModule = _itemIndex == 0 || items[_itemIndex - 1].Module != e.Module;
        string prefix = newModule ? e.Module + "。" : "";
        A11yLog.Info($"[帮助] {CurrentName} 第 {_itemIndex + 1}/{items.Count} 条（{e.Module} #{e.Index}）: {e.Text}");
        Speak($"{prefix}{e.Index}，{e.Text}");
    }

    static List<HelpEntry> CurrentItems
        => _topIndex == 0 ? HelpRegistry.Gamepad
         : _topIndex == 1 ? HelpRegistry.Keyboard
         : HelpRegistry.Other;

    static string CurrentName => HelpRegistry.TopNames[_topIndex];

    /// <summary>按键防抖（每个键各自计时）。用 0 当"还没按过"的哨兵时必须配 <c>!= 0</c>——
    /// Environment.TickCount 可为负（机器连续开机超 24.85 天），否则第一个键会被永久判成"太快"
    /// （同 <see cref="SettingsMenu"/> 的写法）。</summary>
    static bool KeyGate(ref int lastAt)
    {
        int now = Environment.TickCount;
        if (lastAt != 0 && now - lastAt < KEY_GUARD_MS) return false;
        lastAt = now;
        return true;
    }

    /// <summary>本类自己的播报：抢断式 + 绕过静音闸（门是自己开的，别被自己闸住）。</summary>
    static void Speak(string text) => A11yTolk.Speak(text, interrupt: true, bypassSuppress: true);
}
