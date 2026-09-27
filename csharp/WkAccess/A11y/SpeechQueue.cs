using System.Threading;

namespace WkAccess.A11y;

/// <summary>
/// 播报排队线（2026-09-22 用户拍板"先弄排队看看"）。
///
/// 由来：全 mod 137 个播报点里 114 个是抢断式（<c>interrupt: true</c>），掉落也是
/// （原数据侧 DropAnnouncer，2026-09-27 已整体撤掉）——"获得X"一出口就把正在念的弹窗/教学内容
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
/// 目前走这条线的：击败播报（DefeatSpeaker 延迟 3.5s 那句）、等级提升/灵光点（PopupSpeaker）。
/// 战斗类（受击/预警/闪避/战斗门）保持抢断式——那些必须马上出声。
///
/// 2026-09-23：**掉落播报退出这条线**（用户拍板"恢复一获取就播报那个版本"）。实机听感是
/// 排队 = 晚念甚至丢念（14:48:21 掉的到 14:48:25 才念；14:52:04 补念又被抢断直接放弃），
/// 而掉落是"东西到手"的确认音，晚几秒就等于没播。它当时改成直接抢断式开口（DropAnnouncer，
/// 该类 2026-09-27 已整体撤掉，掉落改由音效版 SoundHintSpeaker 负责）。
///
/// 2026-09-23 补：光排队还不够——别的抢断式播报会把这句从中间掐掉，而掐掉之后就永远没了。
/// 所以加了"被抢断就排回队首补念一次"（<see cref="CheckInterrupted"/>），并且开口前先躲开
/// 静音闸（设置菜单开着时不开口，留在队里等，别"日志写了朗读、耳朵里没声"）。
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

    /// <summary>被抢断后还值得补念的最小剩余量（毫秒）：只被啃掉尾巴一点点就不重复念了。</summary>
    const int MIN_RETRY_REMAIN_MS = 500;

    sealed class Item
    {
        public string Text = "";
        public string Tag = "";
        public int At;          // 入队时刻（TickCount）
        public bool Retried;    // 已经补念过一次了（同一条只补一次，防死循环）
    }

    static readonly object _lock = new object();
    static readonly List<Item> _pending = new List<Item>();
    static Timer? _timer;
    static volatile bool _alive;    // 热重载/卸载后旧程序集闭嘴（与已撤的 DropAnnouncer 同款）

    // ── "我正在念哪一句"（2026-09-23 补念机制）────────────────────────────────
    // 排队线开口时会记下：文本、自估念完时刻、开口时的抢断代际。轮询时若发现代际变了
    // （= 有别的抢断式播报插嘴）而这句自估还没念完 → 说明它被从中间掐掉了，排回队首补念一次。
    // 为什么必须补：掐掉之后它就永远听不到了（只能去复查记录 Ctrl+L 里翻）。
    // 实锤：08:43:32.133 掉落刚开口（23 字，自估 4.5 秒），08:43:32.156 DefeatSpeaker 的
    // 延迟"已击败 佛头山"（日志时间 +3.5 秒）抢断式开口 → 掉落从第 23 毫秒处没了。
    static string? _nowText;
    static string _nowTag = "";
    static int _nowEndMs;       // 自估念完时刻
    static int _nowSeq;         // 开口时的抢断代际
    static bool _nowRetried;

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
            // 静音闸开着（设置菜单）就不开口：以前照样"朗读"进日志、实际没出声，
            // 用户只看到记录里有、耳朵里没有。现在让它留在队里等菜单关（超时会放弃并留痕）。
            speakNow = _pending.Count == 0 && !A11yTolk.Suppressed && !A11yTolk.IsLikelySpeaking;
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
        if (speakNow) SpeakNow(text, tag, retried: false);
        else A11yLog.Info($"{Prefix} 排队({tag})，队里 {Pending()} 条: {text}");
    }

    /// <summary>轮询出队：没人念了就把队首念掉；等超时的丢掉。</summary>
    static void Pump()
    {
        if (!_alive) return;
        try
        {
            int now = Environment.TickCount;
            CheckInterrupted(now);      // 先看上一句有没有被抢断（被掐了就排回队首补念）
            string? text = null, tag = null;
            bool retried = false;
            lock (_lock)
            {
                // 超时清理（队里任何一条等太久都没意义了，不只队首）
                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    if (now - _pending[i].At < WAIT_TIMEOUT_MS) continue;
                    A11yLog.Warning($"{Prefix} 排队超时({WAIT_TIMEOUT_MS / 1000}s)放弃: {_pending[i].Text}");
                    _pending.RemoveAt(i);
                }
                if (_pending.Count > 0 && !A11yTolk.Suppressed && !A11yTolk.IsLikelySpeaking)
                {
                    text = _pending[0].Text;
                    tag = _pending[0].Tag;
                    retried = _pending[0].Retried;
                    _pending.RemoveAt(0);
                }
            }
            if (text != null) SpeakNow(text, tag ?? "", retried);
        }
        catch (Exception e)
        {
            A11yLog.Warning($"{Prefix} 出队异常: {e.Message}");
        }
    }

    /// <summary>上一句被抢断了吗（2026-09-23）：抢断代际变了 + 自估还没念完 → 排回队首补念一次。
    /// 同一条最多补一次（再被掐就放弃并留 Warning，复查记录里那条还在）。</summary>
    static void CheckInterrupted(int now)
    {
        string? text;
        string tag;
        int end, seq;
        bool retried;
        lock (_lock)
        {
            text = _nowText;
            if (text == null) return;
            tag = _nowTag; end = _nowEndMs; seq = _nowSeq; retried = _nowRetried;
            if (A11yTolk.InterruptSeq == seq) return;      // 没人插嘴：正常念着或已念完
            _nowText = null;                               // 这句的事只处理一次
            int remain = end - now;                        // 还剩多少毫秒没念完
            if (remain < MIN_RETRY_REMAIN_MS) return;      // 自估已念完 / 只被啃掉尾巴 → 不重复念
            if (retried)
            {
                A11yLog.Warning($"{Prefix} 补念又被抢断，放弃（复查记录里还在）: {text}");
                return;
            }
            // 排回队首：抢断者还在念，下一轮轮询自然会等它念完再补这句。
            if (_pending.Count >= MAX_PENDING)
            {
                A11yLog.Warning($"{Prefix} 积压超过 {MAX_PENDING} 条，丢掉最老的: {_pending[0].Text}");
                _pending.RemoveAt(0);
            }
            _pending.Insert(0, new Item { Text = text!, Tag = tag, At = now, Retried = true });
        }
        A11yLog.Warning($"{Prefix} 被抢断（还剩 {(end - now) / 1000.0:F1}s 没念完），排回队首补念一次: {text}");
    }

    static void SpeakNow(string text, string tag, bool retried)
    {
        if (!_alive) return;
        A11yLog.Info($"{Prefix} 朗读({tag}){(retried ? "[补念]" : "")}: {text}");
        try { A11yTolk.Speak(text, interrupt: true); } catch { }
        // 记"我正在念这句"。抢断代际必须在开口之后读——否则会把自己这次开口算成抢断。
        lock (_lock)
        {
            _nowText = text;
            _nowTag = tag;
            _nowEndMs = A11yTolk.EstimatedEndMs;
            _nowSeq = A11yTolk.InterruptSeq;
            _nowRetried = retried;
        }
    }

    static int Pending()
    {
        lock (_lock) { return _pending.Count; }
    }
}
