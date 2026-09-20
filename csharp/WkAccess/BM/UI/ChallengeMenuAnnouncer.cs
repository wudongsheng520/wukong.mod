using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;

namespace WkAccess.BM.UI;

/// <summary>
/// 土地庙挑战菜单朗读器（2026-09-20 新增）：复战 `UIBossReChallengeMain`(ID 90) /
/// 连战 `UIBossIterationsMain`(ID 91)。
///
/// 背景（用户实测）：这两页的方向键会被 mod 的扫怪播报抢走（已在
/// `EnvironmentScanSpeaker.BlockingPages` 挡掉）；对手名字能读（走 UIFocusBuffer 焦点链路，
/// 条目上有文本控件），但**按 A 点进去（难度/禁制/战绩）一声不响**——因为那几个状态里的
/// 文本不在焦点条目的控件上，而在页面自己的文本控件里，焦点链路提取不到。
///
/// 做法：进页面立刻读一次 + 200ms 轮询页面字段，**只念相对上一次变化的字段**（差分，不是整页重念），
/// 与 PopupSpeaker 同款防重思路。字段名来自 ILSpy 反编译实锤：
///   复战页：RichTxtName(对手名) / RichTxtNameDifficulty(难度名) / TxtBestHistory(最佳战绩)，
///           状态在 MainData.UIState（EBossRushUIState: Main/History/HistoryDetail/Difficulty/Practice）
///   连战页：RichTxtName / TxtGroupDifficulty / RichTxtNameDifficulty / TxtDifficultyDesc /
///           TxtNoneDebuff / TxtNoneDebuffSelected / TxtDebuffDescTitle / TxtBestHistory；
///           光标位置在 MainData.FocusDebuffId / EnemyIdx
///
/// 探针（临时，排查完删）：① 页面在显示却读不到任何文本 → Info 打一条（节流 3s）；
/// ② 挑战页打开期间的焦点事件打 Info（类名 + 提取到的文本/空），用来判断"点进去"时焦点落到哪个
/// 控件类、是否被 UIFocusBuffer 提取到——Debug 级不落盘（ModMain.cs:44 fileMinLevel: Info），
/// 所以探针一律用 Info。
/// </summary>
public static class ChallengeMenuAnnouncer
{
    /// <summary>上次各字段的值（差分朗读用）：字段名 → 文本。页面离开时清空。</summary>
    static readonly Dictionary<string, string> _last = new(StringComparer.Ordinal);
    static string _lastState = "";
    static bool _sawPage;

    /// <summary>高频轮询定时器（游戏线程 200ms）。</summary>
    static System.Threading.Timer? _timer;
    static bool _running;
    static long _lastEmptyDiagTick;   // "页面在但读不到文本"诊断节流（3s）
    static string? _lastFocusLogged;  // 焦点探针去重（类名|文本）

    /// <summary>挑战页文本字段（两页通用的都读，读不到就跳过）。</summary>
    static readonly string[] _textFields =
    {
        "RichTxtName", "RichTxtNameDifficulty", "TxtGroupDifficulty",
        "TxtDifficultyDesc", "TxtBestHistory",
        "TxtNoneDebuff", "TxtNoneDebuffSelected", "TxtDebuffDescTitle",
    };

    /// <summary>状态名（EBossRushUIState → 中文）。</summary>
    static string StateLabel(string? state) => state switch
    {
        "Main" => "挑对手",
        "History" => "战绩",
        "HistoryDetail" => "战绩详情",
        "Difficulty" => "难度",
        "Practice" => "练习",
        _ => "",
    };

    /// <summary>启动轮询（SceneMonitor.Start 调用）。</summary>
    public static void Start()
    {
        if (_running) return;
        _running = true;
        _sawPage = false;
        _last.Clear();
        _lastState = "";
        UIFocusBuffer.OnFocusOutput += OnFocusOutput;   // 焦点探针（临时）
        _timer = new System.Threading.Timer(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try { Tick(); }
                    catch { }
                });
            }
            catch { }
        }, null, 200, 200);
        A11yLog.Info("[Challenge] ⏱ 挑战菜单轮询已启动 (200ms)");
    }

    /// <summary>停止轮询（SceneMonitor.Stop 调用，热重载）。</summary>
    public static void Stop()
    {
        _running = false;
        try { UIFocusBuffer.OnFocusOutput -= OnFocusOutput; } catch { }
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）：立刻读一次。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (!IsChallengePage(pageId)) return;
        try { Tick(); } catch { }
    }

    /// <summary>轮询兜底（SceneMonitor.OnTick 调用；主路径是本类自己的 200ms 定时器）。</summary>
    public static void Poll()
    {
        try { Tick(); } catch { }
    }

    static bool IsChallengePage(EnPageID id)
        => id == EnPageID.BossReChallengeMain || id == EnPageID.BossIterationsMain;

    static bool IsChallengePage(GSUIPage p)
    {
        var n = p.GetType().Name;
        return n == "UIBossReChallengeMain" || n == "UIBossIterationsMain";
    }

    /// <summary>找正在显示的挑战页（AllShowingPage 优先，兜底栈顶）。</summary>
    static GSUIPage? FindPage()
    {
        try
        {
            var mgr = GSG.UIMgr;
            if (mgr == null) return null;
            var pages = mgr.GetAllShowingPage();
            if (pages != null)
            {
                foreach (var p in pages)
                {
                    if (p != null && IsChallengePage(p)) return p;
                }
            }
            var top = mgr.GetStackTopUIPage();
            if (top != null && IsChallengePage(top)) return top;
        }
        catch { }
        return null;
    }

    static void Tick()
    {
        var page = FindPage();
        if (page == null)
        {
            if (_sawPage)
            {
                // 离页：清差分快照，下次进页面重新全量播一次
                _sawPage = false;
                _last.Clear();
                _lastState = "";
            }
            return;
        }
        _sawPage = true;

        var isReChallenge = page.GetType().Name == "UIBossReChallengeMain";
        var pageName = isReChallenge ? "复战" : "连战";

        // 状态（复战页有 UIState；连战页没有这个字段，读不到就是空）
        var ds = ReflectCache.FieldValue(page, "MainData");
        var state = StateLabel(ReflectCache.BiPropValue(ReflectCache.FieldValue(ds, "UIState"))?.ToString());

        var changed = new List<string>();

        // 状态变化：首帧播页面名，之后播状态名（"难度"/"战绩"…）
        if (state != _lastState)
        {
            if (_lastState.Length == 0 && state.Length == 0) changed.Add(pageName);
            else if (_lastState.Length == 0) changed.Add($"{pageName}·{state}");
            else if (state.Length > 0) changed.Add(state);
            _lastState = state;
        }

        int nonEmpty = 0;
        foreach (var fn in _textFields)
        {
            var t = Clean(ReadText(ReflectCache.FieldValue(page, fn)));
            var prev = _last.TryGetValue(fn, out var pv) ? pv : "";
            if (t == prev) continue;
            _last[fn] = t;
            if (t.Length == 0) continue;   // 字段变空（收起）不播
            nonEmpty++;
            changed.Add(t);
        }
        if (nonEmpty == 0 && changed.Count == 0)
        {
            // 页面在显示却什么都没读到：留痕（原来完全静默，无法定位）
            if (Environment.TickCount - _lastEmptyDiagTick >= 3000)
            {
                _lastEmptyDiagTick = Environment.TickCount;
                A11yLog.Info($"[Challenge] 页面 {page.GetType().Name} (ID={page.PageID}) 在显示中但未读到文本（状态={(_lastState.Length == 0 ? "空" : _lastState)}）");
            }
            return;
        }
        if (changed.Count == 0) return;

        var text = string.Join("。", changed.Select(c => c.TrimEnd('。')));
        A11yLog.Info($"[Challenge] 朗读: {text}");
        A11yTolk.Speak(text, interrupt: true);
    }

    /// <summary>焦点探针（临时）：挑战页打开期间把焦点事件打 Info——看清"点进去"时焦点落在哪个控件类、
    /// UIFocusBuffer 有没有提取到文本（提取不到 = 需要给该类加提取器，或者改由本类差分朗读兜住）。</summary>
    static void OnFocusOutput(int gsid, string className, string? text)
    {
        try
        {
            if (!_sawPage) return;
            var key = $"{className}|{text}";
            if (key == _lastFocusLogged) return;
            _lastFocusLogged = key;
            A11yLog.Info($"[Challenge] 焦点 {className}#{gsid} text='{(string.IsNullOrEmpty(text) ? "<空>" : text)}'");
        }
        catch { }
    }

    /// <summary>反射读字段文本（UTextBlock/URichTextBlock/自定义富文本控件通吃）。</summary>
    static string? ReadText(object? v)
    {
        if (v == null) return null;
        try
        {
            if (v is UnrealEngine.UMG.UTextBlock tb) return tb.GetText()?.ToString();
            if (v is UnrealEngine.UMG.UWidget w && w.IsValidLowLevel())
            {
                var m = ReflectCache.Method(w.GetType(), "GetText");
                var s = m?.Invoke(w, null)?.ToString();
                if (!string.IsNullOrEmpty(s)) return s;
                var p = ReflectCache.Prop(w.GetType(), "Text");
                s = p?.GetValue(w)?.ToString();
                if (!string.IsNullOrEmpty(s)) return s;
                var cv = ReflectCache.FieldValue(w, "Content");
                s = cv?.ToString();
                if (!string.IsNullOrEmpty(s) && s != "None") return s;
                return null;
            }
            // 非控件（字符串等直接值）
            if (v is UObject) return null;
            return v.ToString();
        }
        catch { return null; }
    }

    /// <summary>清富文本标签（&lt;IA&gt;xxx&lt;/&gt;、&lt;zhy id=".."&gt;）+ 合并空白。</summary>
    static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = System.Text.RegularExpressions.Regex.Replace(s!, @"</?[A-Za-z0-9_]+(\s+[^>]*)?>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s!, @"\s+", " ").Trim();
        return s;
    }
}
