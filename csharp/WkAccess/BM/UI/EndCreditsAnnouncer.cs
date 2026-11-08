using WkAccess.A11y;
using WkAccess.A11yMod;
using WkAccess.A11yMod.Patches;

namespace WkAccess.BM.UI;

/// <summary>
/// 片尾自动报幕（2026-11-08 用户定稿）：**演职表一出来就念**。
///
/// <para><b>口径（用户原话）</b>：「识别到演职表一出来，就开始念演职表，先播报一句片尾报幕开始，
/// 然后就开始念，别管他能不能念完，念到多少是多少，直到片尾结束」。所以：
/// ① 页 71 一打开就开口，<b>不等</b>结局动画那一分半（会叠着动画声音，用户知道并接受）；
/// ② 从头按「段标题 + 条目」的顺序一条一条喂，念到哪算哪；
/// ③ 片尾一跳过/放完就<b>直接断掉</b>正在念的那句（<see cref="A11yTolk.Silence"/>）。</para>
///
/// <para><b>怎么喂</b>：挂 <see cref="GameFrameTick"/>（游戏线程每帧泵）100ms 一拍，
/// <b>固定每行 <see cref="LinePaceMs"/>（800 毫秒）发一条</b>（2026-11-08 用户拍板：
/// 「改成每 0.8 秒一行」——原来按字数估时，读屏语速快的人会听出一大截空档）。
/// 发出去的是 <c>interrupt: false</c> 排队式：读屏念得比我们发得慢就自己排队，一句接一句不停；
/// 念得快就每行之间留一点点。停的时候一次 Silence 就能把嘴上和队里全清掉。
/// 不另起线程、不一次把几千条塞给读屏。</para>
///
/// <para><b>怎么认页</b>：复用现成的 <see cref="GSUIPagePropWatch.PageConstructed"/>
/// （任意页面构造的后置转发），页号 71 或类型 <c>UIEndCredits</c> 都认。
/// 停止条件只看两样：页不在台上了，或 <c>GetEndingCreditsStat() != Playing</c>
/// ——实测跳过时 0.3 秒内就变，100ms 一拍照样跟得上。</para>
/// </summary>
public static class EndCreditsAnnouncer
{
    const string T = "[片尾报幕]";
    /// <summary>泵的节拍：比发一行的间隔小得多，保证 800ms 那一下不会因为拍子粗而拖成 1 秒。</summary>
    const int TickMs = 100;
    /// <summary>每行之间的固定间隔（毫秒）。2026-11-08 用户拍板「每 0.8 秒一行」——
    /// 不再按字数估时（估时对快语速的人会留一大截空档；发快了只是排队，不会叠字）。</summary>
    const int LinePaceMs = 800;

    static bool _installed;
    static GSUIPage? _page;
    static GameFrameTick.Entry? _tick;
    static List<string>? _lines;
    static int _idx;
    static int _nextDueMs;
    static bool _started;
    static int _speechChars;

    /// <summary>挂订阅（<c>ModMain.Init</c> 里调一次）。</summary>
    public static void Apply()
    {
        if (_installed) return;
        _installed = true;
        GSUIPagePropWatch.Subscribe(OnPageBuilt);
        A11yLog.Info($"{T} 已挂：页 71 一开就念演职表（念不完正常，片尾一结束就断）");
    }

    /// <summary>mod 卸载/热重载：把嘴闭上、把表摘了。</summary>
    public static void Stop()
    {
        if (_page == null && _tick == null) return;
        StopCore("mod 卸载");
    }

    static void OnPageBuilt(GSUIPage page)
    {
        try
        {
            if (page == null) return;
            if (!IsCreditsPage(page)) return;
            if (ReferenceEquals(_page, page)) return;

            _page = page;
            _lines = null;
            _idx = 0;
            _started = false;
            _nextDueMs = 0;
            _speechChars = 0;

            A11yLog.Info($"{T} 片尾页打开（page{Safe(() => page.PageID, -1)}），等第一拍拿数据");
            _tick ??= GameFrameTick.Register($"{T} 自动报幕（{TickMs}ms）", TickMs, Tick);
        }
        catch (Exception ex) { A11yLog.Warning($"{T} 认页异常: {ex.GetType().Name}: {ex.Message}"); }
    }

    static bool IsCreditsPage(GSUIPage? page)
    {
        if (page == null) return false;
        if (page is UIEndCredits) return true;
        return Safe(() => page.PageID, -1) == (int)EnPageID.EndCredits;
    }

    static void Tick()
    {
        if (_page == null) { StopCore("页没了"); return; }
        try
        {
            // 停止：页不在台上 / 状态已经不是 Playing（跳过或放完）
            bool showing = Safe(() => _page!.IsShowing.Value, false);
            bool playing = Safe(() => GSB1UIUtil.GetEndingCreditsStat() == EEndingCreditsStat.Playing, false);
            if (!showing) { StopCore("页不在台上了"); return; }
            if (!playing) { StopCore("片尾结束（跳过或放完）"); return; }

            if (!_started) { TryStart(); return; }

            int now = Environment.TickCount;
            if (now - _nextDueMs < 0) return;
            var lines = _lines;
            if (lines == null || _idx >= lines.Count) { StopCore("念完了"); return; }

            var line = lines[_idx++];
            A11yTolk.Speak(line, interrupt: false);
            _speechChars += line.Length;
            // 固定节拍（用户 2026-11-08 拍板）：每 0.8 秒一行，不看字数。
            // 读屏念得慢 → Tolk 那边自己排队，一句接一句；念得快 → 行间留一点空。
            _nextDueMs = now + LinePaceMs;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} 报幕异常: {ex.GetType().Name}: {ex.Message}");
            StopCore("异常");
        }
    }

    /// <summary>第一拍：拿“页 71 此刻真正在放的那份”，摊平，开口。</summary>
    static void TryStart()
    {
        if (_page == null) return;
        var sections = EndCreditsCatalog.FromRuntimePage(_page);
        if (sections == null || sections.Count == 0) return;   // 数据还没就绪：下一拍再试

        var lines = new List<string>();
        foreach (var s in sections)
        {
            if (!string.IsNullOrWhiteSpace(s.Title)) lines.Add(s.Title);
            lines.AddRange(s.Lines);
        }
        if (lines.Count == 0) { StopCore("表是空的"); return; }

        _lines = lines;
        _idx = 0;
        _started = true;

        const string First = "片尾报幕开始";
        A11yTolk.Speak(First, interrupt: true);
        _nextDueMs = Environment.TickCount + LinePaceMs;   // 开场白也按同一档 0.8 秒

        A11yLog.Info($"{T} 开始：{sections.Count} 段 / {lines.Count} 行，固定每行 {LinePaceMs}ms，"
                     + $"发完约 {lines.Count * LinePaceMs / 60000.0:F0} 分钟（念不完正常）");
    }

    static void StopCore(string reason)
    {
        bool started = _started;
        int sent = _idx;
        int total = _lines?.Count ?? 0;

        if (started)
        {
            // 用户口径：片尾一结束就把正在念的那句直接断掉，不留半句拖尾
            try { A11yTolk.Silence(); } catch { }
        }

        A11yLog.Info($"{T} 停：{reason}（已念 {sent}/{total} 行，约 {_speechChars} 字）");

        var e = _tick;
        _tick = null;
        if (e != null) { try { GameFrameTick.Unregister(e); } catch { } }

        _page = null;
        _lines = null;
        _idx = 0;
        _started = false;
        _nextDueMs = 0;
        _speechChars = 0;
    }

    static T Safe<T>(Func<T> f, T fallback)
    {
        try { return f(); } catch { return fallback; }
    }
}
