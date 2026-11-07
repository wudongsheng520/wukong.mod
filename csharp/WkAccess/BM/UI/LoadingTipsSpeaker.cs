using WkAccess.A11y;
using WkAccess.A11yMod;
using b1;
using b1.EventDelDefine;
using b1.Localization;
using ResB1;

namespace WkAccess.BM.UI;

/// <summary>
/// 加载小贴士播报（2026-11-07，方案 A：挂在游戏自己的每帧泵上读游戏账本，零定时器、零线程）。
///
/// <para><b>念什么</b>：加载页上"已经摆出来过哪几则"，游戏自己记在
/// <c>b1.UBGWGameInstance.GetLastUseTips()</c> 里（一串贴士 id，顺序 = 屏幕顺序，只增不减）。
/// 我们每帧读一次这串 id：比上次多出来的，就是屏幕上刚换上去的那张，当场念「标题 + 正文」。
/// 读的是游戏自己的记录，不是估算"几秒会翻"。</para>
///
/// <para><b>为什么只能这样</b>：加载屏上的卡片是原生插件（C++ <c>GSGameMoviePlayer</c> +
/// <c>BUI_LoadingV2</c>）自己画的，托管侧的接口（反编译 <c>b1.UBGWGameInstance</c> 全量核过）
/// 只有"注册/开关屏/问状态/问清单"这几样，<b>没有换卡通知、也没有"现在是第几则"</b>，
/// 控件句柄也拿不到。所以能实时反映屏幕的，只有这串 id。</para>
///
/// <para><b>开销</b>：挂在 <see cref="GameFrameTick"/> 那张表上（游戏自己的
/// <c>BGW_EnhancedInputMgrV2.OnTickWithGroup</c> 后置，游戏线程内），登记项排在最前、间隔 1ms；
/// <c>Environment.TickCount</c> 的粒度约 15.6ms，实际 ≈ 每帧最多一次。
/// <b>加载页不在时第一句就早退</b>，只剩一个布尔判断；不是线程、不是定时器，
/// 也不跨线程读游戏对象（两轮轮询清理清的是那种，见 docs\性能改造-剩余轮询实机底数-20261013.md）。</para>
///
/// <para><b>两种模式同一个规则</b>：
/// <list type="bullet">
/// <item>默认（「自动关闭加载页面」开）：屏幕放第一张，清单从 0 变 1 → 念一次；偶尔游戏自己翻到第二张，
/// 清单变 2 → 立刻念第二张（这正是 2026-11-07 实机抓到的 @22.2s 那次自翻）；</item>
/// <item>关掉自动关闭（等玩家翻页）：每按一次「下一则」清单加一条 → 念一条，按完左键结束加载就停。</item>
/// </list></para>
///
/// <para><b>已知洞</b>：清单只增不减，玩家按 <b>上一则</b> 往回翻时长度不变 → 不会重念
/// （那会儿要重念的是已经念过的内容，不影响"新的一张要出声"）。</para>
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
    static int _spoken;                        // 本轮已经念了几则（= 账本长度里处理到哪）
    static int _gen;                           // 第几次加载（日志对号用）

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
        A11yLog.Info($"[加载贴士] ── 第 {_gen} 次加载屏打开，开始读账本 ──");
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
        _open = false;
        if (_spoken > 0)
            A11yLog.Info($"[加载贴士] 关屏：本次共念 {_spoken} 则");
        else
            A11yLog.Debug("[加载贴士] 关屏：本次加载页没有贴士（没念）");
        _spoken = 0;
    }

    // ───────────────────────── 每帧那一拍 ─────────────────────────

    /// <summary>游戏每帧泵上的一拍（游戏线程）：只在加载页开着时读账本，多出来的就念。</summary>
    static void Tick()
    {
        if (!_alive || !_open) return;
        try
        {
            var gi = GetGameInstance();
            if (gi == null) return;
            var used = gi.GetLastUseTips();
            if (used == null) return;
            int n = used.Count;
            if (n <= _spoken) return;               // 没变化（也覆盖"往回翻"那种只减不增的情况：不会出现）
            for (int i = _spoken; i < n; i++) Announce(used[i], i);
            _spoken = n;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 读账本异常: {ex.GetType().Name}: {ex.Message}");
        }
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
