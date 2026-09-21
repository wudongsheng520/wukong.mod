using System.Threading;

namespace WkAccess.A11y;

/// <summary>
/// 播报排队线（2026-09-22 用户拍板"先弄排队看看"）。
///
/// 由来：全 mod 137 个播报点里 114 个是抢断式（<c>interrupt: true</c>），掉落也是
/// （<see cref="WkAccess.BM.UI.DropAnnouncer"/>）——"获得X"一出口就把正在念的弹窗/教学内容
/// 从中间截断（复查记录 Ctrl+L 就是为这个善后）。这里给"不急、但要念完整"的那一类播报
/// 单开一条排队线：
///   · 现在没人念 → 立刻念；
///   · 正在念（按字数自估，见 <see cref="A11yTolk.IsLikelySpeaking"/>）→ 排队等它念完；
///   · 轮到了 → 用抢断式开口（保证从干净的地方起头，不接在别人尾巴上）。
///
/// 排队不等于丢：被别的抢断式播报顶到后面只是"晚点念"。只有两种情况下放弃——
/// 队首等了 <see cref="WAIT_TIMEOUT_MS"/> 还没轮到（前面压着一大段长内容，再念也没意义了），
/// 或积压超过 <see cref="MAX_PENDING"/> 条（战斗里掉落潮堆成山）。放弃都写 Warning 留痕，
/// 而且复查记录里那条还在，翻得回来。
///
/// 目前只有掉落走这条线（用户要求"先弄排队看看"，别的播报点先不动）：掉落不再抢弹窗，
/// 但弹窗/焦点朗读这类抢断式播报仍可能截断"正在念的掉落"——那是下一轮的事。
/// </summary>
public static class SpeechQueue
{
    const string Prefix = "[SpeechQueue]";

    /// <summary>队里等太久就放弃（毫秒）：等这么久说明前面压着长内容（长教学/结算摘要）。</summary>
    const int WAIT_TIMEOUT_MS = 15000;

    /// <summary>最多积压几条，超了丢最老的（防战斗掉落潮）。</summary>
    const int MAX_PENDING = 6;

    /// <summary>出队轮询间隔（毫秒）。</summary>
    const int PUMP_MS = 100;

    sealed class Item
    {
        public string Text = "";
        public string Tag = "";
        public int At;          // 入队时刻（TickCount）
    }

    static readonly object _lock = new object();
    static readonly List<Item> _pending = new List<Item>();
    static Timer? _timer;
    static volatile bool _alive;    // 热重载/卸载后旧程序集闭嘴（与 DropAnnouncer 同款）

    /// <summary>开机/热重载：起轮询、清空队列。</summary>
    public static void Start()
    {
        _alive = true;
        lock (_lock) { _pending.Clear(); }
        try
        {
            if (_timer == null) _timer = new Timer(_ => Pump(), null, PUMP_MS, PUMP_MS);
        }
        catch (Exception e)
        {
            A11yLog.Warning($"{Prefix} 定时器创建失败，排队播报不可用（掉落回到抢断式）: {e.Message}");
        }
    }

    /// <summary>热重载/卸载：停轮询、作废在队的话。</summary>
    public static void Stop()
    {
        _alive = false;
        lock (_lock) { _pending.Clear(); }
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>排队念一句（不抢断）。线程无要求：调用方在自己线程上调即可。</summary>
    public static void Say(string text, string tag)
    {
        if (string.IsNullOrEmpty(text) || !_alive) return;

        bool speakNow;
        string? overflow = null;
        lock (_lock)
        {
            speakNow = _pending.Count == 0 && !A11yTolk.IsLikelySpeaking;
            if (!speakNow)
            {
                if (_pending.Count >= MAX_PENDING)
                {
                    overflow = _pending[0].Text;
                    _pending.RemoveAt(0);
                }
                _pending.Add(new Item { Text = text, Tag = tag, At = Environment.TickCount });
            }
        }
        if (overflow != null)
            A11yLog.Warning($"{Prefix} 积压超过 {MAX_PENDING} 条，丢掉最老的: {overflow}");
        if (speakNow) SpeakNow(text, tag);
        else A11yLog.Info($"{Prefix} 排队({tag})，队里 {Pending()} 条: {text}");
    }

    /// <summary>轮询出队：没人念了就把队首念掉；等超时的丢掉。</summary>
    static void Pump()
    {
        if (!_alive) return;
        try
        {
            int now = Environment.TickCount;
            string? text = null, tag = null;
            lock (_lock)
            {
                // 超时清理（队里任何一条等太久都没意义了，不只队首）
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    if (now - _pending[i].At < WAIT_TIMEOUT_MS) continue;
                    A11yLog.Warning($"{Prefix} 排队超时({WAIT_TIMEOUT_MS / 1000}s)放弃: {_pending[i].Text}");
                    _pending.RemoveAt(i);
                }
                if (_pending.Count > 0 && !A11yTolk.IsLikelySpeaking)
                {
                    text = _pending[0].Text;
                    tag = _pending[0].Tag;
                    _pending.RemoveAt(0);
                }
            }
            if (text != null) SpeakNow(text, tag ?? "");
        }
        catch (Exception e)
        {
            A11yLog.Warning($"{Prefix} 出队异常: {e.Message}");
        }
    }

    static void SpeakNow(string text, string tag)
    {
        if (!_alive) return;
        A11yLog.Info($"{Prefix} 朗读({tag}): {text}");
        try { A11yTolk.Speak(text, interrupt: true); } catch { }
    }

    static int Pending()
    {
        lock (_lock) { return _pending.Count; }
    }
}
