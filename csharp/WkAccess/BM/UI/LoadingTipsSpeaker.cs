using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using b1;
using b1.EventDelDefine;
using b1.Plugins.AsyncLoadingScreen;

namespace WkAccess.BM.UI;

/// <summary>
/// 加载小贴士播报（2026-11-07 定稿。只有一条路 = 读屏；零定时器、零线程）。
///
/// <para><b>读屏幕上那两行字</b>（2026-11-07 二改，用户思路"直接看屏幕上显示的是哪张卡"）。
/// 加载卡是 UMG 控件 <c>BUI_LoadingV2</c>，卡里
/// <c>TitleTxt</c>（普通文本）是这一则的标题、<c>TipsTxt</c>（**富文本**）是正文。
/// 我们每帧读这两行字，跟"上次念过的"比：变了就念。**所以往回翻（Q）、来回翻、游戏自己翻都会念**——
/// 文字变了就是换了卡，这比游戏那份只增不减的账本强。</para>
///
/// <para><b>控件名以实机为准</b>（2026-11-07 实机核对）：<c>docs\archive-ue4ss\BUI.WidgetTree\BUI_LoadingV2_C.txt</c>
/// 是旧版本导出的，上面写的 <c>TextTitle</c> / <c>TextDescribe</c> 在当前版本里**已经不存在**（全库检索 0 个），
/// 现名是 <c>TitleTxt</c> / <c>TipsTxt</c>。旧名保留成备选，认不出新名时才用。</para>
///
/// <para><b>开屏先闭嘴 0.3 秒（只护这一局第一次开口）</b>（2026-11-07 20:36 实机）：卡上往往先留着上一屏的旧字
/// （或卡自带的样例字「尽情翻滚」），游戏随后才写本次的贴士——那次只差 6ms，但我们头一拍就读到了旧字。
/// 所以这一局第一次要念之前先等 <see cref="OpenQuietMs"/>；念过一条之后去重就认得旧字，不再等。</para>
///
/// <para><b>连战 / 复战那一屏念的是说书旁白</b>（2026-11-08 实机盘点落地，见 <see cref="TickBossRush"/>）：
/// 游戏自己的加载类型会给出 <c>BossRush</c>，那一屏的卡上显示两块旁白控件——
/// 连战 <c>TxtDifficultyDescIterations</c>（「那三百余精…」）、复战 <c>TxtDifficultyDescRechallenge</c>
/// （「泼怪物…」）。念的是「组名。Boss 名。难度。旁白」（连战）／「Boss 名。难度。旁白」（复战）——
/// 2026-11-08 用户追加：名字、难度、组名也要念，
/// 别的字一律不碰——卡上还有两块一直显示的占位字「名字名字」，扫全卡会念错。
/// 一屏念一次、跨屏不去重：连战每打一场都会重新开屏，旁白每场都要念。</para>
///
/// <para><b>怎么拿到这张卡</b>：<c>UnrealEngine.Runtime.UObjectHash.GetObjectsOfClass&lt;UUserWidget&gt;()</c>
/// 是引擎包装层公开的全库对象枚举（USharp 自己的 <c>TObjectIterator</c> 就包着它），加载卡必然在其中；
/// 按类名 <c>BUI_LoadingV2</c> 认，再在卡里找那两个文本控件缓存起来。
/// 找控件两条腿：先 <c>GSUIUtil.FindChildWidget</c>（游戏的 GetWidgetFromName），不灵就自己扫全库控件、
/// 认"名字对得上且 <c>IsIn(卡)</c>"。只用"找控件"那几下枚举（找不到每 250ms 再试）；找到之后每帧只读两行字。</para>
///
/// <para><b>只有这一条路</b>（2026-11-07 三改，用户口径"自信一点，不用清单兜底"）：
/// 读不到就直说没读到，不再退回"读游戏账本"那套——那套念不出翻回去的页，留着只会让人以为是读屏坏了。</para>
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
    static int _spoken;                        // 本轮已经念了几则（只用于日志与计数）
    static int _gen;                           // 第几次加载（日志对号用）

    // ── 读屏（2026-11-07 二改，用户思路）：直接读加载卡上那两行字 ──────────────────
    // 卡的名字是 BUI_LoadingV2：
    //   TitleTxt  = 这一则的标题（普通文本，实机读到「道行」「尽情翻滚」）
    //   TipsTxt   = 这一则的正文（富文本，带 <LoadingTips_Desc_KW> 染色标记，念之前要剥）
    // 读它比读账本强：往回翻、来回翻、游戏自己翻，字都会变，所以都能念出来。
    static UUserWidget? _card;                 // 加载卡根控件（关屏/失效后自动重找）
    static UWidget? _titleW;                   // 缓存：标题控件（找到一次就不必每帧翻控件树）
    static UWidget? _descW;                    // 缓存：正文控件
    static string _lastScreenText = "";        // 上一次念过的屏幕文字（去重 + 翻回来能重念）
    static long _nextFindMs;                   // 还没找到时，多久再找一次（250ms）
    static long _openMs;                       // 这次开屏的时刻（开屏静默窗 / 找不到时何时报警，都看它）
    static bool _foundLogged;
    static bool _notFoundLogged;
    static bool _nameMismatchLogged;           // 每次开屏一次：卡找到了、但里面的控件名对不上
    static bool _hiddenLogged;                 // 每次开屏一次：卡被藏着时不念（只打 Debug）
    static bool _residualLogged;               // 每次开屏一次：新屏上还是上一张的残影（只打 Debug）
    static bool _spokeEver;                    // 这一局念过贴士没有（开屏静默窗只护第一次；跨加载不清）

    /// <summary>
    /// 开屏后等这么久（毫秒）字还没换，就当"这次真的是同一则"补念。
    /// 残影一般在几百毫秒内就被游戏换掉，3 秒足够；这么定是为了不误伤"连续两次加载恰好同一则"。
    /// </summary>
    const int ResidualGraceMs = 3000;

    /// <summary>
    /// 开屏后先闭嘴这么久（毫秒），只在这一局**还没念过任何贴士**时生效（见 <see cref="_spokeEver"/>）。
    /// 2026-11-07 20:36 实机（选存档进画中世界）：开屏后 21ms 卡上还是上一屏留下的
    /// 「尽情翻滚」长文，再过 6ms 才变成「采集」——头一拍那段旧字被当成新内容念了出去。
    /// 卡上先摆着旧字/设计时样例字、游戏随后才写新贴士，是这屏的常态；等 0.3 秒再读，
    /// 等到的就是真贴士。300 是用户定的（先提 500，用户要更快）。
    /// 念过一条之后就认得"上次念的是哪句"了，旧字靠去重就能挡，所以不再等——
    /// 用户反馈"平常游玩时 0.3 秒延迟明显"，2026-11-07 21:00 收窄到只护第一屏。
    /// </summary>
    const int OpenQuietMs = 300;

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
            _tick = GameFrameTick.Register("[加载贴士] 加载页每帧读屏", 1, Tick);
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
        // 注意：这里**不**清 _lastScreenText（见 OnClose 的说明）——留着挡"新屏上的上一张残影"。
        _nextFindMs = 0;          // 立刻找一次控件
        _openMs = Environment.TickCount;
        _foundLogged = false;
        _notFoundLogged = false;
        _hiddenLogged = false;
        _residualLogged = false;
        _nameMismatchLogged = false;
        _brType = QueryBossRush();
        A11yLog.Info($"[加载贴士] ── 第 {_gen} 次加载屏打开（类型={TypeName()}）{(_brType ? "，连战/复战档" : "")} ──");
    }

    // ── 连战 / 复战：卡上那段说书旁白（2026-11-08 实机盘点后落地） ────────────────
    // 实机（BUI_LoadingV2_C，两张卡长在同一张控件里，按类型显示其中一套）：
    //   连战档显示：TxtGroupDifficulty（组名）/ TxtDifficultyTitleIterations（难度）
    //              / TxtDifficultyDescIterations（旁白：那三百余精…）/ TxtNameIterations（本场 Boss）
    //   复战档显示：TxtNameRechallenge（Boss）/ TxtDifficultyTitleRechallenge（难度）
    //              / TxtDifficultyDescRechallenge（旁白：泼怪物…）
    // 另有 SubfixTxtRuby 两块**一直显示**的设计稿占位字「名字名字」——所以绝不能扫全卡，
    // 只认准这几块认得出名字的控件。
    static bool _brType;                    // 这一屏是不是连战/复战档（游戏自己的加载类型）

    /// <summary>这一屏是不是连战/复战档（游戏自己的加载类型）——两张卡的读法不同，得先问。</summary>
    static bool QueryBossRush()
    {
        try
        {
            var w = _world;
            if (w == null) return false;
            var gi = BGWGameInstanceCS.Get(w);
            return gi != null && gi.GetCurLoadingScreenType() == EGSLoadingScreenType.BossRush;
        }
        catch { return false; }
    }

    /// <summary>类型的可读名（日志用）。</summary>
    static string TypeName()
    {
        try
        {
            var w = _world;
            if (w == null) return "?";
            var gi = BGWGameInstanceCS.Get(w);
            return gi == null ? "?" : gi.GetCurLoadingScreenType().ToString();
        }
        catch { return "?"; }
    }

    /// <summary>
    /// 连战/复战那一屏：念「Boss 名。难度。说书旁白」（用户 2026-11-08 追加：名字和难度也念）。
    /// 别的字一概不碰——卡上还有两块一直显示的占位字「名字名字」。
    /// 一屏只念一次（旁白在同一屏里不会变）；跨屏不去重——连战每打一场都会重新开屏，旁白每场都要念。
    /// </summary>
    static void TickBossRush()
    {
        // 开屏头 0.3 秒先闭嘴——规则与贴士那屏一致：**只在这一局还没念过任何东西时**才等。
        // 念过之后，卡上就算还留着上一场的旁白，那也是同一段该念的话，不必等（用户 2026-11-08 反馈延迟太明显）。
        if (!_spokeEver && Environment.TickCount - _openMs < OpenQuietMs) return;
        if (_spoken > 0) return;                       // 这一屏已经念过了

        var card = _card;
        if (card == null) return;
        // 两套控件长在同一张卡里，游戏按类型只显示其中一套：哪套的旁白在屏上，就用哪套。
        // 复战：TxtNameRechallenge / TxtDifficultyTitleRechallenge / TxtDifficultyDescRechallenge
        // 连战：TxtGroupDifficulty（组名）/ TxtNameIterations / TxtDifficultyTitleIterations
        //      / TxtDifficultyDescIterations
        string text;
        if (TryBossRushFields(card, "Rechallenge", null, out text)) { SpeakBossRush(text); return; }
        if (TryBossRushFields(card, "Iterations", "TxtGroupDifficulty", out text)) { SpeakBossRush(text); return; }
    }

    /// <summary>
    /// 取一套连战/复战字段：旁白必须显示且有字，组名/名字/难度有就带上（去掉屏上的中文引号）。
    /// </summary>
    static bool TryBossRushFields(UUserWidget card, string suffix, string? groupWidget, out string text)
    {
        text = "";
        var desc = Field(card, "TxtDifficultyDesc" + suffix);
        if (desc == null) return false;
        string body = Narration(ReadText(desc));
        if (body.Length == 0) return false;             // 卡还没写字
        string group = groupWidget == null ? "" : Narration(ReadText(Field(card, groupWidget)));
        string name = Narration(ReadText(Field(card, "TxtName" + suffix)));
        string diff = Narration(ReadText(Field(card, "TxtDifficultyTitle" + suffix)));
        text = (group.Length > 0 ? group + "。" : "")
             + (name.Length > 0 ? name + "。" : "")
             + (diff.Length > 0 ? diff + "。" : "")
             + body;
        return true;
    }

    /// <summary>卡里屏上正显示的一块文字控件（藏着的不算）。</summary>
    static UWidget? Field(UUserWidget card, string name)
    {
        var w = FindInside(card, name);
        return w != null && OnScreen(w) ? w : null;
    }

    static void SpeakBossRush(string text)
    {
        _spoken++;
        _spokeEver = true;
        try
        {
            A11yTolk.Speak(text, interrupt: false);
            string brief = text.Length > 30 ? text.Substring(0, 30) + "…" : text;
            A11yLog.Info($"[加载贴士] 连战/复战：{brief}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 连战/复战播报异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 旁白清洗：剥富文本标记、压空白，再去掉屏上那对中文引号（“…”）和首尾的标点空白。
    /// 实机内容形如：<c>“那三百余精，一齐拥上，把行者围在垓心。 好大圣，公然无惧，使一条棒，左冲右撞，后抵前遮。”</c>
    /// </summary>
    static string Narration(string raw)
    {
        string s = Plain(raw);
        if (s.Length == 0) return "";
        s = s.Trim('“', '”', '"', ' ', '　');
        // 屏上是"…围在垓心。 好大圣…"（句号后有个空格），把中文标点两边的空白去掉，念着才顺。
        s = System.Text.RegularExpressions.Regex.Replace(
            s, @"\s+(?=[，。！？：；、])|(?<=[，。！？：；、])\s+", "");
        return s;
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
        // 故意不清 _lastScreenText（2026-11-07 实机反馈"新进加载先念上一张的残影"）：
        // 新开屏那一两拍，游戏还没把新贴士写进那两行字，卡上留着上一张的内容。
        // 留着"上次念过的字"，新屏上仍是那句就直接当残影跳过，等字换成新贴士再念。
        if (_spoken > 0)
            A11yLog.Info($"[加载贴士] 关屏：本次共念 {_spoken} 则");
        else
            A11yLog.Debug("[加载贴士] 关屏：本次加载页没有贴士（没念）");
        _spoken = 0;
    }

    // ───────────────────────── 每帧那一拍 ─────────────────────────

    /// <summary>
    /// 游戏每帧泵上的一拍（游戏线程），只在加载页开着时跑：读加载卡上那两行字，变了就念。
    /// 只有这一条路——读不到就报"没读到"（见下面 2 秒告警），
    /// 不退回读账本（那套念不出翻回去的页）。
    /// </summary>
    static void Tick()
    {
        if (!_alive || !_open) return;
        try
        {
            if (!EnsureCard())
            {
                // 开屏 2 秒还没找到控件：说一声（一次加载只说一次），后面继续每 250ms 再试。
                if (!_notFoundLogged && Environment.TickCount - _openMs >= 2000)
                {
                    _notFoundLogged = true;
                    A11yLog.Warning("[加载贴士] ⚠ 这次没找到加载卡控件（BUI_LoadingV2）——本次加载页不念；"
                                    + "若每次都这样，把日志发我（类名/控件名可能变了）");
                }
                return;
            }
            // 连战/复战那一屏念的是说书旁白，普通屏念的是小贴士——两条读法不一样。
            if (_brType) TickBossRush();
            else TickByScreen();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 每帧异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>读屏：屏幕上那两行字变了就念。文字一样（同一张卡留在屏上）就闭嘴。</summary>
    static void TickByScreen()
    {
        // 开屏头 0.3 秒闭嘴上岗——**只在这一局还没念过任何贴士时**：那会儿卡上多半还是上一屏的旧字
        // （或卡自带的样例字），游戏紧接着才写本次的贴士；而我们手里没有"上次念过什么"可以对照。
        // 念过一条之后去重就认得旧字了，所以之后的加载一律不等（用户 2026-11-07 反馈延迟明显）。
        if (!_spokeEver && Environment.TickCount - _openMs < OpenQuietMs) return;

        // "真显示了才念"（2026-11-07 用户口径）：控件被藏起来/收起来时不念。
        // 开游戏时也会开一次加载屏（读盘进主菜单），那次卡上可能压根没画贴士——靠这一步挡住。
        if (!OnScreen(_descW))
        {
            if (!_hiddenLogged)
            {
                _hiddenLogged = true;
                A11yLog.Debug("[加载贴士] 正文控件这会儿是藏着的（没显示在屏上）——不念，等它真显示再说");
            }
            return;
        }
        string title = OnScreen(_titleW) ? Plain(ReadText(_titleW)) : "";
        string body = Plain(ReadText(_descW));
        if (title.Length == 0 && body.Length == 0) return;   // 卡还没写字（或这一帧在重建）
        string text = (title.Length > 0 ? title + "。" : "") + body;
        if (text == _lastScreenText)
        {
            // 同一句：要么是同一张卡还留在屏上，要么是新开屏时卡上还没换掉上一张（残影）。
            // 残影一律跳过；只有"开屏 3 秒还没换字"才当这次真的是同一则（补念，见下面的宽限）。
            bool residual = _spoken == 0 && Environment.TickCount - _openMs < ResidualGraceMs;
            if (residual || _spoken > 0)
            {
                if (residual && !_residualLogged)
                {
                    _residualLogged = true;
                    A11yLog.Debug("[加载贴士] 屏上还是上一次念过的那句（新屏残影），先跳过，等游戏把新贴士写上来");
                }
                return;
            }
        }
        _lastScreenText = text;
        _spoken++;
        _spokeEver = true;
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

    /// <summary>
    /// 这个控件此刻在屏上吗 = 它自己没被藏（<see cref="Shown"/>）**且**父链上没人被藏（<see cref="HiddenInTree"/>）。
    /// 为什么要往上问：游戏收起来的往往是整块贴士区的根节点，里面的文字控件自己的可见性不会跟着变。
    /// 看得到的：游戏的"画不画"开关；看不到的：被别的东西盖住、透明、挪出屏外。
    /// </summary>
    static bool OnScreen(UWidget? w) => Shown(w) && !HiddenInTree(w);

    /// <summary>控件自己可见吗（Collapsed / Hidden 视为不可见）。</summary>
    static bool Shown(UWidget? w)
    {
        try
        {
            if (w == null || !w.IsValidLowLevel()) return false;
            var v = w.GetVisibility();
            return v != ESlateVisibility.Collapsed && v != ESlateVisibility.Hidden;
        }
        catch { return false; }
    }

    /// <summary>父链上有没有人被藏起来（读不到父级就当"没被藏"——保守，宁可多念一句不误挡）。</summary>
    static bool HiddenInTree(UWidget? w)
    {
        try
        {
            if (w == null || !w.IsValidLowLevel()) return true;
            var parent = w.GetParent();
            for (int i = 0; i < 64 && parent != null; i++)
            {
                if (!parent.IsValidLowLevel()) break;
                var v = parent.GetVisibility();
                if (v == ESlateVisibility.Collapsed || v == ESlateVisibility.Hidden) return true;
                parent = parent.GetParent();
            }
            return false;
        }
        catch { return false; }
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
            if (_card != null && _card.IsValidLowLevel()
                && (_brType || (_descW != null && _descW.IsValidLowLevel())))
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

            // 先认 BUI_LoadingV2（那一张才是贴士卡），再退一步认任何类名带 Loading 的控件。
            foreach (var o in list)
            {
                if (o is not UUserWidget w) continue;
                string cn; try { cn = WkUtils.GetClassName(w); } catch { continue; }
                if (string.IsNullOrEmpty(cn) || cn.IndexOf("LoadingV2", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (TryUseCard(w, cn)) return true;
            }
            foreach (var o in list)
            {
                if (o is not UUserWidget w) continue;
                string cn; try { cn = WkUtils.GetClassName(w); } catch { continue; }
                if (string.IsNullOrEmpty(cn) || cn.IndexOf("Loading", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (TryUseCard(w, cn)) return true;
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[加载贴士] 找控件异常: {ex.GetType().Name}: {ex.Message}");
        }
        return false;
    }

    /// <summary>试着一个候选卡：能拿到正文控件就认它，缓存下来。</summary>
    static bool TryUseCard(UUserWidget w, string cn)
    {
        // 实机名（2026-11-07 核对）：TitleTxt = 标题，TipsTxt = 富文本正文。旧导出里的名字留作备选。
        var title = FindInside(w, "TitleTxt") ?? FindInside(w, "TextTitle");
        var desc = FindInside(w, "TipsTxt")
                   ?? FindInside(w, "TextDescribe")
                   ?? FindInside(w, "TextTips");
        if (desc == null)
        {
            // 连战/复战那一屏读的是另外两块旁白控件（见 TickBossRush）：贴士那两行认不出也能干。
            if (_brType && (FindInside(w, "TxtDifficultyDescIterations") != null
                            || FindInside(w, "TxtDifficultyDescRechallenge") != null))
            {
                _card = w; _titleW = title; _descW = null;
                A11yLog.Debug($"[加载贴士] 找到连战/复战卡（{cn}）：读旁白那块，贴士控件不着也认");
                return true;
            }
            // 卡认出来了、字没认出来：多半是游戏改了控件名，说一声就够（不再倒查控件树）。
            if (!_nameMismatchLogged)
            {
                _nameMismatchLogged = true;
                A11yLog.Warning($"[加载贴士] ⚠ 认出了加载卡（{cn}），但里面的文本控件名对不上"
                                + "（找的是 TitleTxt / TipsTxt）——本次加载页不念；把日志发我");
            }
            return false;
        }
        _card = w; _titleW = title; _descW = desc;
        if (!_foundLogged)
        {
            _foundLogged = true;
            string tn = "无", dn = "?";
            try { if (title != null) tn = title.GetName(); } catch { }
            try { dn = desc.GetName(); } catch { }
            A11yLog.Debug($"[加载贴士] 找到加载卡控件（{cn}）：标题={tn}，正文={dn}");
        }
        return true;
    }

    /// <summary>
    /// 在卡里按名字找一个控件：先用游戏的 <c>GetWidgetFromName</c>（快），不行再自己扫一遍全库控件、
    /// 认"名字对得上、且就在这张卡底下"（<see cref="UObject.IsIn"/>）。两条都走不通才返回 null。
    /// </summary>
    static UWidget? FindInside(UUserWidget card, string name)
    {
        try { var w = GSUIUtil.FindChildWidget(card, name); if (w != null) return w; } catch { }
        return ScanInside(card, name);
    }

    /// <summary>全库扫控件（只在"找控件"那几拍上跑，找到就缓存，不是每帧）。</summary>
    static UWidget? ScanInside(UUserWidget card, string name)
    {
        UObject[]? all;
        try { all = UObjectHash.GetObjectsOfClass<UWidget>(); } catch { return null; }
        if (all == null) return null;
        foreach (var o in all)
        {
            if (o is not UWidget w) continue;
            string n; try { n = w.GetName(); } catch { continue; }
            if (!string.Equals(n, name, StringComparison.Ordinal)) continue;
            bool inside;
            try { inside = w.IsIn(card); } catch { continue; }
            if (inside) return w;
        }
        return null;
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

    /// <summary>
    /// 富文本清洗（2026-11-07 用户反馈"冒出 &lt;LoadingTips_Desc_KW&gt; 这种英文"）：
    /// 正文里用游戏自己的富文本标记把关键词染了色（<c>&lt;LoadingTips_Desc_KW&gt;雷蛰&lt;/&gt;</c>），
    /// 控件读出来仍是带标记的串。这里剥掉标记、留下人话，再把换行/多空格压成一个空格。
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
}
