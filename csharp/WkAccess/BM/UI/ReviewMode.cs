using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 复查播报记录（2026-09-21 用户方案）：门内用 <b>上下光标</b> 翻条目，
/// <b>Ctrl+回车</b> 清空（清内存 + 删记录文件）。
///
/// 为什么要有它：掉落/教学/弹窗的播报会被后来的播报抢断（扫周围时突然插一句"获得X"），
/// 事后靠记忆查不回来。记录本身在 <see cref="SpeechHistory"/>（落盘 + 内存环形），这里只管翻看。
///
/// 键位为什么这样定（用户实测 + 代码取证）：
///   - 上下光标在游戏里没绑功能（用户实机确认），可以放心当翻页键；
///   - 记录器是"按键偷看"（加载器的 GetKeyState 轮询），**不抢按键**，所以进门后按上下光标
///     游戏那边也收得到——当前游戏里方向键没功能，不受影响；
///   - 清空要按住 Ctrl 再回车（两道手），且**只在门内生效**：清空不可逆，
///     得防"门内随手回车"和"平时手一抖"把刚打完 boss 的记录洗掉。
///
/// <para><b>2026-10-02 键位变更（用户要求撤掉全部键盘绑定）：</b>本类自己原来的 <c>Ctrl+L</c> /
/// <c>Ctrl+Shift+L</c> 两条绑定已撤。现在<b>开门</b>的唯一入口是设置菜单首页那条「复查记录」
/// （F3 → 回车），<b>关门</b>用 F3（<see cref="A11yMod.KeyBindings.OnMenuKey"/> 在复查门开着时改去关复查），
/// <b>清空</b>改为门内 <b>Ctrl+回车</b>（2026-10-02 用户指定；组合键判断在键位层
/// <see cref="A11yMod.KeyBindings.OnEnterOrClearReview"/>，本类只管"门开着没有"这层状态）。
/// 门内翻条目仍是 ↑↓（那两条绑定留给设置菜单用，分发顺序"复查优先"不变）。</para>
///
/// 念法：进门报「复查，共N条」+ 最新那条；以后每翻一下只念条目本身（用户要求短，
/// 不带时间、不带"被打断"标记——都来复查了，不需要再解释）。
/// </summary>
public static class ReviewMode
{
    /// <summary>翻页最小间隔（毫秒）：防"按住键连响"一次跳好几条。</summary>
    const int NAV_GUARD_MS = 120;

    /// <summary>清空最小间隔（毫秒）：防"按住 Ctrl+回车 连清连念"。</summary>
    const int CLEAR_GUARD_MS = 400;

    static volatile bool _alive = true;
    static volatile bool _open;
    static int _pos;             // 0 = 最旧，Count-1 = 最新
    static int _lastNavAt;
    static int _lastClearAt;

    public static bool IsOpen => _open;

    /// <summary>Init：热重载复位（旧程序集的静态状态由旧实例自己管）。</summary>
    public static void Start()
    {
        _alive = true;
        _open = false;
        _pos = 0;
        _lastNavAt = 0;
        _lastClearAt = 0;
    }

    /// <summary>DeInit：旧程序集不再响应按键回调（热重载后残留绑定兜底）。</summary>
    public static void Stop()
    {
        _alive = false;
        _open = false;
    }

    /// <summary>开门/关门（2026-10-02 起由设置菜单首页「复查记录」条目的回车调用；原先的 Ctrl+L 已撤键）。
    /// <para>原来这里有一条"按着 Shift 不响应"的前置判断，是给 Ctrl+L / Ctrl+Shift+L 两条绑定分工用的；
    /// 两条绑定都撤了（关门现在走 F3），这条判断就只剩坏处：键盘上按着 Shift（跑步一类）时按 F3
    /// 会静默失效。故 2026-10-02 一并删除。</para></summary>
    public static void Toggle()
    {
        if (!_alive) return;
        try
        {
            if (_open)
            {
                _open = false;
                A11yLog.Info("[Review] 关闭复查");
                A11yTolk.Speak("复查关闭", interrupt: true);
                return;
            }

            int n = SpeechHistory.Count;
            if (n == 0)
            {
                A11yTolk.Speak("复查，没有记录", interrupt: true);
                return;
            }

            _open = true;
            _pos = n - 1;   // 最新一条（刚打完 boss 想听的就是它）
            A11yLog.Info($"[Review] 打开复查：共 {n} 条");
            A11yTolk.Speak($"复查，共{n}条。{SpeechHistory.GetAt(_pos)}", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Review] 开关异常: {ex.Message}");
        }
    }

    /// <summary>↑：往旧的翻。</summary>
    public static void Prev()
    {
        if (!_alive || !_open) return;
        if (!NavGate()) return;
        try
        {
            int n = SpeechHistory.Count;
            if (n == 0) { A11yTolk.Speak("复查，没有记录", interrupt: true); return; }
            if (_pos > n - 1) _pos = n - 1;   // 门开着时又进了新记录 → 位置跟着贴到最新
            if (_pos <= 0) { A11yTolk.Speak("已经是最早一条", interrupt: true); return; }
            _pos--;
            SpeakCurrent(n);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Review] 翻页异常: {ex.Message}");
        }
    }

    /// <summary>↓：往新的翻。</summary>
    public static void Next()
    {
        if (!_alive || !_open) return;
        if (!NavGate()) return;
        try
        {
            int n = SpeechHistory.Count;
            if (n == 0) { A11yTolk.Speak("复查，没有记录", interrupt: true); return; }
            if (_pos >= n - 1) { A11yTolk.Speak("已经是最新一条", interrupt: true); return; }
            _pos++;
            SpeakCurrent(n);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Review] 翻页异常: {ex.Message}");
        }
    }

    /// <summary>清空（**只在门内生效**，且要按住 Ctrl 再回车）。清内存 + 删记录文件，念一句确认。
    /// <para>2026-10-02：原 Ctrl+Shift+L 绑定撤掉后，用户指定改挂"复查门内 Ctrl+回车"，
    /// 由 <see cref="A11yMod.KeyBindings.OnEnterOrClearReview"/> 分发。原来那条"必须按着 Shift"
    /// 的前置判断（给 Ctrl+L / Ctrl+Shift+L 分工用的）随之删除——Ctrl 这层改由键位层判断。</para></summary>
    public static void ClearAll()
    {
        if (!_alive) return;
        if (!_open)
        {
            A11yTolk.Speak("要先进复查再清空", interrupt: true);
            return;
        }
        // 防"按住 Ctrl+回车 连清"：加载器的按键是 10ms 轮询、没有边沿检测，
        // 按住不放会每 10ms 调一次（翻页那边的 NAV_GUARD_MS 是同一个道理）。
        int now = Environment.TickCount;
        if (now - _lastClearAt < CLEAR_GUARD_MS) return;
        _lastClearAt = now;
        try
        {
            int n = SpeechHistory.Clear();
            _pos = 0;
            A11yTolk.Speak($"记录已清空，共{n}条", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Review] 清空异常: {ex.Message}");
        }
    }

    static void SpeakCurrent(int n)
    {
        var t = SpeechHistory.GetAt(_pos);
        if (string.IsNullOrEmpty(t)) return;
        A11yLog.Info($"[Review] 第{_pos + 1}/{n}条: {t}");
        A11yTolk.Speak(t!, interrupt: true);
    }

    /// <summary>翻页防抖。</summary>
    static bool NavGate()
    {
        int now = Environment.TickCount;
        if (now - _lastNavAt < NAV_GUARD_MS) return false;
        _lastNavAt = now;
        return true;
    }
}
