using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using b1;
using b1.EventDelDefine;
using b1.Localization;
using ResB1;

namespace WkAccess.BM.UI;

/// <summary>
/// 加载小贴士播报（2026-11-07。主路 = 读屏，兜底 = 读游戏账本；零定时器、零线程）。
///
/// <para><b>主路：读屏幕上那两行字</b>（2026-11-07 二改，用户思路"直接看屏幕上显示的是哪张卡"）。
/// 加载卡是 UMG 控件 <c>BUI_LoadingV2</c>，控件树里
/// <c>MainCon/CanvasPanel_145/TextTitle</c> 是标题、<c>TextDescribe</c> 是正文
/// （树结构见 <c>docs\archive-ue4ss\BUI.WidgetTree\BUI_LoadingV2_C.txt</c>）。
/// 我们每帧读这两行字，跟"上次念过的"比：变了就念。**所以往回翻（Q）、来回翻、游戏自己翻都会念**——
/// 文字变了就是换了卡，这比游戏那份只增不减的账本强。</para>
///
/// <para><b>怎么拿到这张卡</b>：<c>UnrealEngine.Runtime.UObjectHash.GetObjectsOfClass&lt;UUserWidget&gt;()</c>
/// 是引擎包装层公开的全库对象枚举（USharp 自己的 <c>TObjectIterator</c> 就包着它），加载卡必然在其中；
/// 按类名 <c>BUI_LoadingV2</c> 认，再用 <c>GSUIUtil.FindChildWidget</c> 取两个文本控件缓存起来。
/// 只用"找控件"那几下枚举（找不到每 250ms 再试）；找到之后每帧只读两行字。</para>
///
/// <para><b>兜底：读游戏账本</b>。控件找不到（类名/控件名将来改了、卡还没创建）时，退回读
/// <c>b1.UBGWGameInstance.GetLastUseTips()</c>（只增不减，顺序 = 屏幕顺序）：多出来的就念。
/// 这条老路的问题正是"读过一次、翻回来就不念"——只在兜底时才会遇到。</para>
///
/// <para><b>开销</b>：挂在 <see cref="GameFrameTick"/> 那张表上（游戏自己的
/// <c>BGW_EnhancedInputMgrV2.OnTickWithGroup</c> 后置，游戏线程内），登记项间隔 1ms、
/// <c>Environment.TickCount</c> 粒度约 15.6ms → 实际每帧最多一次。<b>加载页不在时第一句就早退</b>；
/// 不是我们自己的线程、不是定时器，也不跨线程读游戏对象
/// （两轮轮询清理清的是那种，见 docs\性能改造-剩余轮询实机底数-20261013.md）。</para>
///
/// <para><b>为什么不能挂"换卡事件"</b>：反编译 <c>b1.UBGWGameInstance</c> 全量核过，加载屏对外只有
/// 注册/开关屏/问状态/问清单这几样，没有换卡通知、也没有"现在是第几则"。
/// 读屏读的是"结果"，不需要游戏给通知。</para>
/// </summary>
public static class LoadingTipsSpeaker
{
    static volatile bool _alive;
    static UObject? _world;                    // 只为查 GameInstance（游戏线程写、游戏线程读）
    static BGW_EventCollection? _events;
    static b1.EventDelDefine.Del_Void? _onOpen;
    static b1.EventDelDefine.Del_Void? _onClose;
    static b1.EventDelDefine.Del_Void? _onWaitBegin;
    static GameFrameTick.Entry? _tick;
    static bool _open;                         // 加载页开着没有（关屏那一拍立刻置 false，停读）
    static int _spoken;                        // 兜底路：本轮已经念了几则（= 账本长度里处理到哪）
    static int _gen;                           // 第几次加载（日志对号用）

    // ── 读屏路（2026-11-07 二改，用户思路）：直接读加载卡上那两行字 ──────────────
    // 卡的名字是 BUI_LoadingV2（控件树见 docs\archive-ue4ss\BUI.WidgetTree\BUI_LoadingV2_C.txt）：
    //   MainCon/CanvasPanel_145/TextTitle      = 这一则的标题
    //   MainCon/CanvasPanel_145/TextDescribe   = 这一则的正文
    // 读它比读账本强：往回翻、来回翻、游戏自己翻，字都会变，所以都能念出来。
    static UUserWidget? _card;                 // 加载卡根控件（关屏/失效后自动重找）
    static UWidget? _titleW;
    static UWidget? _descW;
    static string _lastScreenText = "";        // 上一次念过的屏幕文字（去重 + 翻回来能重念）
    static long _nextFindMs;                   // 找控件的重试节拍（250ms 一次，找到就停）
    static bool _foundLogged;

    /// <summary>事件集订上了没有（供 SceneMonitor 的退避闸"订上即停表"）。</summary>
    public static bool Subscribed => _events != null;

    public static void Start()
    {
        _alive = true;
        _open = false;
        _spoken = 0;
        _gen = 0;
        try
        {
            // 登记项常驻、间隔 1ms（实际 = 每帧最多一次）；加载页不在时 Tick 第一句就 return。
            _tick = GameFrameTick.Register("[加载贴士] 加载页每帧读账本", 1, Tick);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 登记每帧泵失败: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static void Stop()
    {
        _alive = false;
        _open = false;
        try { GameFrameTick.Unregister(_tick); } catch { }
        _tick = null;
        Unsubscribe();
        _world = null;
    }

    static void Unsubscribe()
    {
        try
        {
            if (_events != null)
            {
                if (_onOpen != null) _events.Evt_PostLoadingScreenOpen -= _onOpen;
                if (_onClose != null) _events.Evt_PostLoadingScreenClose -= _onClose;
                if (_onWaitBegin != null) _events.Evt_PostLoadingScreenWaitUserInputBegin -= _onWaitBegin;
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 退订异常: {ex.GetType().Name}: {ex.Message}");
        }
        _events = null;
    }

    /// <summary>SceneMonitor 按退避闸调（订上即停表；换 GameInstance 时引用变了会重订）。</summary>
    public static void TryInit(UObject world)
    {
        try
        {
            var col = BGW_EventCollection.Get(world);
            if (col == null) return;
            _world = world;
            if (ReferenceEquals(col, _events)) return;

            Unsubscribe();
            _onOpen ??= OnOpen;
            _onClose ??= OnClose;
            _onWaitBegin ??= OnWaitBegin;
            col.Evt_PostLoadingScreenOpen += _onOpen;
            col.Evt_PostLoadingScreenClose += _onClose;
            col.Evt_PostLoadingScreenWaitUserInputBegin += _onWaitBegin;
            _events = col;
            A11yLog.Info("[加载贴士] ✅ 已订加载屏事件（开屏 / 关屏 / 等玩家翻页）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 订阅异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ───────────────────────── 游戏事件 ─────────────────────────

    static void OnOpen()
    {
        if (!_alive) return;
        _gen++;
        _spoken = 0;
        _open = true;
        _lastScreenText = "";
        _nextFindMs = 0;          // 立刻找一次控件
        _foundLogged = false;
        A11yLog.Info($"[加载贴士] ── 第 {_gen} 次加载屏打开，开始盯屏幕上那两行字 ──");
    }

    static void OnWaitBegin()
    {
        if (!_alive) return;
        // 走到这一步说明「自动关闭加载页面」是关的：屏幕在等玩家按 E / Q 翻页、按左键结束。
        A11yLog.Info("[加载贴士] 进入「等玩家翻页」（自动关闭是关的）：每翻一页会念一页");
    }

    static void OnClose()
    {
        if (!_alive) return;
        bool hadScreenText = _lastScreenText.Length > 0;
        _open = false;
        _lastScreenText = "";
        if (_spoken > 0)
            A11yLog.Info($"[加载贴士] 关屏：本次共念 {_spoken} 则（{(hadScreenText ? "读屏" : "账本兜底")}）");
        else
            A11yLog.Debug("[加载贴士] 关屏：本次加载页没有贴士（没念）");
        _spoken = 0;
    }

    // ───────────────────────── 每帧那一拍 ─────────────────────────

    /// <summary>
    /// 游戏每帧泵上的一拍（游戏线程），只在加载页开着时跑：
    /// ① 能拿到加载卡 → **读屏**：读 TextTitle / TextDescribe，变了就念（往回翻也会变 → 会念）；
    /// ② 拿不到（枚举失败/控件改名）→ **兜底**：退回读游戏账本 GetLastUseTips，只念新增的。
    /// </summary>
    static void Tick()
    {
        if (!_alive || !_open) return;
        try
        {
            if (EnsureCard())
            {
                TickByScreen();
                return;
            }
            TickByLedger();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 每帧异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>读屏：屏幕上那两行字变了就念。文字一样（同一张卡留在屏上）就闭嘴。</summary>
    static void TickByScreen()
    {
        string title = Plain(ReadText(_titleW));
        string body = Plain(ReadText(_descW));
        if (title.Length == 0 && body.Length == 0) return;   // 卡还没写字（或这一帧在重建）
        string text = (title.Length > 0 ? title + "。" : "") + body;
        if (text == _lastScreenText) return;                 // 同一张，没换
        _lastScreenText = text;
        _spoken++;
        try
        {
            A11yTolk.Speak(text, interrupt: false);
            string brief = body.Length > 24 ? body.Substring(0, 24) + "…" : body;
            A11yLog.Info($"[加载贴士] 读屏（第 {_spoken} 则）：{title}｜{brief}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 播报异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>兜底：老做法——账本比上次多几条就念几条（拿不到控件时才走这里）。</summary>
    static void TickByLedger()
    {
        var gi = GetGameInstance();
        if (gi == null) return;
        var used = gi.GetLastUseTips();
        if (used == null) return;
        int n = used.Count;
        if (n <= _spoken) return;               // 没变化
        for (int i = _spoken; i < n; i++) Announce(used[i], i);
        _spoken = n;
    }

    /// <summary>
    /// 找到加载卡并缓存两个文本控件。找不到就每 250ms 再试（只在加载页开着时）。
    /// 控件的来路：<see cref="UObjectHash.GetObjectsOfClass{T}"/> 是全库对象枚举（引擎包装层公开的），
    /// 加载卡是 UMG 控件，必然在其中；按类名 <c>BUI_LoadingV2</c> 认。
    /// </summary>
    static bool EnsureCard()
    {
        try
        {
            if (_card != null && _card.IsValidLowLevel() && _descW != null && _descW.IsValidLowLevel())
                return true;
        }
        catch { }
        _card = null; _titleW = null; _descW = null;

        long now = Environment.TickCount;
        if (now - _nextFindMs < 0) return false;
        _nextFindMs = now + 250;

        try
        {
            var list = UObjectHash.GetObjectsOfClass<UUserWidget>();
            if (list == null) return false;
            foreach (var o in list)
            {
                if (o is not UUserWidget w) continue;
                string cn;
                try { cn = WkUtils.GetClassName(w); } catch { continue; }
                if (string.IsNullOrEmpty(cn) || !cn.StartsWith("BUI_LoadingV2", StringComparison.Ordinal)) continue;

                UWidget? title = null, desc = null;
                try { title = GSUIUtil.FindChildWidget(w, "TextTitle"); } catch { }
                try { desc = GSUIUtil.FindChildWidget(w, "TextDescribe"); } catch { }
                if (desc == null) { try { desc = GSUIUtil.FindChildWidget(w, "TextTips"); } catch { } }
                if (desc == null) continue;

                _card = w; _titleW = title; _descW = desc;
                if (!_foundLogged)
                {
                    _foundLogged = true;
                    A11yLog.Info($"[加载贴士] ✅ 找到加载卡控件（{cn}）：标题控件={(title != null)}，正文控件=有");
                }
                return true;
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 找控件异常: {ex.GetType().Name}: {ex.Message}");
        }
        return false;
    }

    /// <summary>读一个控件上的字（普通文本/富文本都认），拿不到就空串（绝不让读屏把游戏搞崩）。</summary>
    static string ReadText(UWidget? w)
    {
        if (w == null) return "";
        try
        {
            if (!w.IsValidLowLevel()) return "";
            if (w is UTextBlock tb) return tb.GetText().ToString();
            if (w is URichTextBlock rtb) return rtb.GetText() ?? "";
        }
        catch { }
        return "";
    }

    /// <summary>念一则：标题 + 正文（表里存的是本地化 key，要过游戏那条取词链）。</summary>
    static void Announce(int tipsId, int index)
    {
        try
        {
            var d = GameDBRuntime.GetLoadingTipsDesc(tipsId);
            string title = Plain(TitleOf(d));
            string body = Plain(ContentOf(d));
            // 2026-11-07 用户口径：不加"换一则"这类引导语，直接念这一则的内容。
            string text = (title.Length > 0 ? title + "。" : "") + body;
            if (text.Length == 0) text = "加载页有一则贴士，内容读不到";

            A11yTolk.Speak(text, interrupt: false);
            A11yLog.Info($"[加载贴士] 念第 {index + 1} 则（id={tipsId}）：{title}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 播报异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 富文本清洗（2026-11-07 用户反馈"冒出 &lt;LoadingTips_Desc_KW&gt; 这种英文"）：
    /// 表里的正文用游戏自己的富文本标记把关键词染了色（<c>&lt;LoadingTips_Desc_KW&gt;雷蛰&lt;/&gt;</c>），
    /// <c>ToFTextFillPre</c> 输出的仍是带标记的串。这里剥掉标记、留下人话，再把换行/多空格压成一个空格。
    /// 只剥标记、不做别的改写（不复用 <c>B1WidgetResolvers.CleanRichText</c>：那套会顺带删 PascalCase
    /// 英文词，正文里万一出现 Boss 这类会误伤）。
    /// </summary>
    static string Plain(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        try
        {
            var s = RichTag.Replace(raw, "");
            s = System.Text.RegularExpressions.Regex.Replace(s, "\\s+", " ");
            return s.Trim();
        }
        catch { return raw; }
    }

    static readonly System.Text.RegularExpressions.Regex RichTag =
        new("<[^<>]*>|</>", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>标题：表里存的是本地化 key（<c>LoadingTipsDesc.100019.Title</c>）。</summary>
    static string TitleOf(LoadingTipsDesc? d)
    {
        if (d == null) return "";
        try
        {
            var raw = d.Title;
            if (string.IsNullOrEmpty(raw)) return "";
            var txt = raw.ToFText().ToString();
            return string.IsNullOrEmpty(txt) ? raw : txt;
        }
        catch { try { return d.Title ?? ""; } catch { return ""; } }
    }

    /// <summary>正文：游戏自己注册贴士时用的就是 <c>Content.ToFTextFillPre("LoadingTips_Desc")</c>
    /// （见 <c>BGW_LoadingTipsMgr.OnPreFetchLoadingTips</c>），这里照同一条取词链拿中文。</summary>
    static string ContentOf(LoadingTipsDesc? d)
    {
        if (d == null) return "";
        try
        {
            var raw = d.Content;
            if (string.IsNullOrEmpty(raw)) return "";
            var txt = raw.ToFTextFillPre("LoadingTips_Desc").ToString();
            if (!string.IsNullOrEmpty(txt)) return txt;
            return raw.ToFText().ToString();
        }
        catch { try { return d.Content ?? ""; } catch { return ""; } }
    }

    static BGWGameInstanceCS? GetGameInstance()
    {
        var w = _world;
        if (w == null) return null;
        try { return BGWGameInstanceCS.Get(w); } catch { return null; }
    }
}
