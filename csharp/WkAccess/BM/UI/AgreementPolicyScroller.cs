using System.Reflection;
using WkAccess.A11y;
using WkAccess.A11yMod;
using WkAccess.A11yMod.Patches;

namespace WkAccess.BM.UI;

/// <summary>
/// 用户协议页（页 62 <c>UIAgreementPolicy</c>）的**自动滚动 + 到顶播报**（2026-11-28 第一版，实机验证用）。
///
/// <para><b>为什么要有这个</b>：这页是"两页滚动长文"，游戏规定**必须把列表滚到底，“同意”才生效**
/// （<c>_decomp-b1ui\B1UI.GSUI\UIAgreementPolicy.cs:143-149</c>：没读完按确定只弹一句提示、页面不动）。
/// 滚动这页的输入只有鼠标滚轮（还得先把鼠标悬停在列表上）与手柄右摇杆——键盘上**一个滚它的键都没有**
/// （pak 里 <c>IMC_GSUI</c> 的 <c>IA_GSUIScroll</c> 只绑 <c>MouseWheelAxis</c> 与 <c>Gamepad_Right2D</c>）。
/// 盲人键鼠玩家因此永远滚不到底、永远同意不了，卡死在首次启动流程里。</para>
///
/// <para><b>这一版做什么（用户口径：先别管兜底，改了再看实机）</b>：
/// 页 62 一出来就<b>看得见地往下滚</b>（每 30ms 推一段，整页约 3.6 秒滚完），滚到底就播报
/// “到底了，按 E 键同意”；玩家按 E 后游戏换到第 2 页（偏移归零）→ 再滚一遍、再报一次；
/// 两页都过完、页面关掉时播一句“协议完成了”。</para>
///
/// <para><b>关键未知（这一版就是要把它问出来）</b>：程序把滚动条推到最底，游戏会不会也认作
/// “玩家读完了”（<c>IsRead</c> 置真）。游戏自己只在“玩家滚动”的回调
/// （<c>UIAgreementPolicy.OnUserScrolled</c>，挂 <c>GSScrollBox.OnScrollOffsetChanged</c>）里点灯，
/// 我们这种主动写偏移算不算“玩家滚动”离线证明不了 → 所以<b>到底那一拍把 <c>IsRead</c> 写进日志</b>，
/// 玩家按 E 之后按得住不住，一眼就能从日志里看出来（换页 = 成功；还在第 1 页 = 没点亮）。
/// 这一版**故意不加**“直接调 UpdateRead 强行点灯”的兜底，先拿真实读数。</para>
///
/// <para><b>怎么认页</b>：入口仍是 <see cref="PageHintDetector"/>（页 62 进入即发
/// <c>OnPageEnter</c>，<c>ModMain.OnPageHintEnter</c> 转进来）；进来后用
/// <see cref="GSUIPagePropWatch.FindPage"/> 从游戏页账里取实例（<c>IsKeepAlive:false</c>，
/// 在台上时一定取得到）。控件按游戏自己那份名字拿：<c>BI_ScrollBoxNew</c>
/// （<c>UIAgreementPolicy.cs:45</c> 就是这么取的）。</para>
///
/// <para><b>怎么滚</b>：调滚动条自己的 <c>SetScrollOffset(值, Force:true, WithAnim:false)</c>，
/// 目标上限取 <c>GetScrollOffsetOfEnd()</c>（= 这一页到底时的那条线，页里判断“读完了”用的也是它）。
/// 每拍自己加一段，而不是用游戏那套 <c>StartScroll</c> 缓动——节拍、步长都在我们手里，
/// 日志里 offset 是线性可对账的。（<c>MenuTreeBack.ScrollTop</c> 早就用同样的反射手法推过滚动条，
/// 这条路在本仓不是新东西。）</para>
/// </summary>
public static class AgreementPolicyScroller
{
    const string T = "[协议页]";

    /// <summary>页 62 = <c>EnPageID.AgreementPolicy</c>（注册处 <c>B1GSUIMgr.cs:77</c>）。
    /// 与 <see cref="PageHintDetector.TargetPage"/> 同一个页，这里直接用枚举，免得两处魔数。</summary>
    static readonly int PageId = (int)EnPageID.AgreementPolicy;

    /// <summary>泵的节拍：30ms 一拍 ≈ 33 帧/秒，肉眼看着是连续滚动。</summary>
    const int TickMs = 30;
    /// <summary>整页滚完的大致时长：3.6 秒（太快看不清“在滚”，太慢耽误玩家）。</summary>
    const int TotalScrollMs = 3600;
    /// <summary>这页一共两页（<c>AgreementIdx</c> 从 1 开始 → 1、2；0 号那页 EULA 是死代码）。
    /// 只用来把“第 N 页，共 2 页”说全；页码本身运行时从游戏字段读，不靠这个常量。</summary>
    const int PageCount = 2;
    /// <summary>等布局的上限：约 2 秒还拿不到滚动上限，就当这页没有可滚内容，直接告诉玩家按键。</summary>
    const int WaitFramesMax = 66;

    static GSUIPage? _page;
    static GameFrameTick.Entry? _tick;

    /// <summary>滚动条控件。优先按强类型拿；万一运行期类型对不上（返回 null），退回反射，
    /// 两者都记日志——实机第一眼就能知道走的是哪条。</summary>
    static GSScrollBox? _box;

    /// <summary>反射备用腿的三个方法（强类型那条腿用不了时才看它们）。</summary>
    static object? _boxRaw;
    static MethodInfo? _mSetOffset;
    static MethodInfo? _mGetCur;
    static MethodInfo? _mGetMax;

    static float _max;          // 本拍读到的滚动上限（= 到底那条线）
    static float _lastMax;      // 上一拍的上限（判"布局稳了没有"）
    static int _waitFrames;     // 已经等了几个布局拍
    static bool _waitLogged;
    static bool _showingSeen;   // 见过这页真的在台上（构造钩子可能先于显示一拍到达）
    static int _showWaitFrames; // "还没上屏"能容忍几拍
    static bool _bottomTold;    // 这一页的“到底了”已经报过了
    static bool _introSpoken;   // 这一页的开场白已经报过了
    static int _pctLogged;      // 进度日志打到几成了（防刷屏）
    static int _errorCount;

    /// <summary>页 62 进来了（<c>ModMain.OnPageHintEnter</c> 转进来）。
    /// 找不到页面实例只记一行警告：下一次进入（或 2 秒兜底轮询那一路）还会再叫一次。</summary>
    public static void OnPageEntered()
    {
        if (_tick != null) return;   // 已经在滚（同一页重复通知很正常：构造钩子 + 轮询都会来）
        try
        {
            var page = GSUIPagePropWatch.FindPage(PageId) ?? PageHintDetector.CurrentPage;
            if (page == null)
            {
                A11yLog.Warning($"{T} 页 {PageId} 进来了，但页账与构造钩子两条路都没拿到实例，本次不滚");
                return;
            }
            _page = page;
            _box = null;
            _boxRaw = null;
            _mSetOffset = _mGetCur = _mGetMax = null;
            _max = 0f;
            _lastMax = -1f;
            _waitFrames = 0;
            _waitLogged = false;
            _showingSeen = false;
            _showWaitFrames = 0;
            _bottomTold = false;
            _introSpoken = false;
            _pctLogged = 0;
            _errorCount = 0;
            A11yLog.Info($"{T} 页 {PageId} 打开：开始自动往下滚（{TickMs}ms/拍，整页约 {TotalScrollMs}ms）");
            _tick ??= GameFrameTick.Register($"{T} 自动滚动（{TickMs}ms）", TickMs, Tick);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} 启动异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>mod 卸载/热重载：把定时器摘干净（页面自己会被游戏销毁，不用我们管）。</summary>
    public static void Stop()
    {
        if (_tick == null && _page == null) return;
        StopCore("mod 卸载");
    }

    // ── 每拍本体 ─────────────────────────────────────────────────────────────

    static void Tick()
    {
        var page = _page;
        if (page == null) { StopCore("页没了"); return; }

        try
        {
            // ① 页还在不在台上（关页那一下就收工；两页都过完时从这里走）
            //    注意：进来的那条腿是"页面构造"后置，可能比"上屏"早一拍（IsShowing 还是 false），
            //    所以先给几拍宽限，别把"刚构造好"误当成"已经关掉"。
            bool showing;
            try { showing = page.IsShowing.Value; } catch { showing = false; }
            if (showing)
            {
                _showingSeen = true;
            }
            else if (!_showingSeen)
            {
                if (++_showWaitFrames < WaitFramesMax) return;   // 还在等它上屏
                StopCore("页构造了但一直没上屏");
                return;
            }
            else
            {
                bool read = ReadIsRead(page);
                int idx = ReadIdx(page);
                StopCore($"页不在台上了（AgreementIdx={idx}，IsRead={read}）");
                if (idx >= PageCount) Speak("协议完成了。", interrupt: true);
                else Speak("协议页关掉了。", interrupt: true);
                return;
            }

            // ② 拿控件（第一次进来时找；找不到就一直等——页面刚构造时控件还没绑好是正常的）
            if (!HasBox() && !TryBindBox(page)) return;

            // ③ 这一拍的上限（页面内容随时会换，每拍重读；布局没好的那几拍是 0）
            float max = GetMax();
            _max = max;

            if (max <= 1f)
            {
                if (++_waitFrames >= WaitFramesMax && !_waitLogged)
                {
                    _waitLogged = true;
                    int idx0 = ReadIdx(page);
                    string t0 = ReadTitle(page);
                    A11yLog.Warning($"{T} 等了 {_waitFrames} 拍，滚动上限仍是 0（AgreementIdx={idx0}，标题={t0}）"
                        + " → 按“这页没有可滚内容”处理，直接告诉玩家按键");
                    SpeakIntro(idx0, t0, noScroll: true);
                    SpeakBottom(idx0);
                    _bottomTold = true;
                }
                return;
            }

            float cur = GetCur();

            // ④ 换页了？游戏换内容时会把偏移打回 0（UIAgreementPolicy.UpdateAgreementContent 里
            //    SetScrollOffset(0, Force:true) + UpdateRead(false)）→ 这里据此重开一轮：报新页、接着滚。
            if (_bottomTold && cur < max - 1f)
            {
                _bottomTold = false;
                _introSpoken = false;
                _pctLogged = 0;
                A11yLog.Info($"{T} 内容换页（offset 回到 {cur:F0}，上限 {max:F0}，AgreementIdx={ReadIdx(page)}）→ 重新滚");
            }

            // 布局稳了没有：连续两拍上限不变才算稳（换页那一下内容控件重新挂上，上限会跳一次）。
            bool settled = Math.Abs(max - _lastMax) < 1f;
            _lastMax = max;

            // ⑤ 开场白（一页只说一次；等布局稳了再说，免得报错页名/上限）
            if (!_introSpoken && settled)
            {
                int idx = ReadIdx(page);
                string title = ReadTitle(page);
                _introSpoken = true;
                A11yLog.Info($"{T} 开始滚第 {idx} 页：上限 {max:F0}px，标题《{title}》，IsRead={ReadIsRead(page)}");
                SpeakIntro(idx, title, noScroll: false);
            }

            // ⑥ 到底了？——先把偏移对齐到上限，再报一次“到底了”，然后把 IsRead 写进日志（关键读数）
            if (cur >= max - 1f)
            {
                SetOffset(max);
                if (!_bottomTold)
                {
                    _bottomTold = true;
                    int idx = ReadIdx(page);
                    bool read = ReadIsRead(page);
                    A11yLog.Info($"{T} 到底了：offset={cur:F0} / max={max:F0}，"
                        + $"AgreementIdx={idx}，IsRead={read}"
                        + (read ? " → 游戏已认作读完，按 E 应该能过" : " → ⚠ 游戏还没认作读完（按 E 可能只弹提示）"));
                    SpeakBottom(idx);
                }
                return;
            }

            // ⑦ 没到底：往前推一段（线性，最多推到上限）
            float step = Math.Max(2f, max / Math.Max(1, TotalScrollMs / TickMs));
            float next = Math.Min(cur + step, max);
            SetOffset(next);

            int pct = (int)(next / max * 100f);
            if (pct >= _pctLogged + 25 && pct < 100)
            {
                _pctLogged = pct;
                A11yLog.Info($"{T} 滚到 {pct}%（offset={next:F0} / max={max:F0}）");
            }
        }
        catch (Exception ex)
        {
            if (++_errorCount <= 3) A11yLog.Warning($"{T} 滚动异常（第 {_errorCount} 次）: {ex.GetType().Name}: {ex.Message}");
            if (_errorCount >= 3) StopCore("连续异常，放弃本次滚动");
        }
    }

    // ── 播报 ─────────────────────────────────────────────────────────────────

    /// <summary>开场白（2026-11-28 用户定稿）：“用户协议，第 1 页，《个人信息保护政策》，滚动中，请稍等。”
    /// ——只说“第几页 + 这页叫什么 + 正在滚”，页数总数与“到底了我告诉你”都不要（用户口径：其他的不需要改动）。</summary>
    static void SpeakIntro(int idx, string title, bool noScroll)
    {
        string head = idx >= 1 ? $"用户协议，第 {idx} 页" : "用户协议";
        string name = string.IsNullOrEmpty(title) ? "" : $"，《{title}》";
        string tail = noScroll ? "。这页没有需要滚的内容，直接按 E 键同意。" : "，滚动中，请稍等。";
        Speak(head + name + tail, interrupt: true);
    }

    /// <summary>到底播报（用户口径：滚到底就要提醒他按 E）。第 2 页顺带提一句右键 = 不同意。</summary>
    static void SpeakBottom(int idx)
    {
        string tail = idx >= 2 ? "也可以按鼠标右键表示不同意。" : "";
        Speak("到底了，按 E 键同意。" + tail, interrupt: true);
    }

    static void Speak(string text, bool interrupt)
    {
        try { A11yTolk.Speak(text, interrupt: interrupt); }
        catch (Exception ex) { A11yLog.Warning($"{T} 播报失败: {ex.Message}"); }
    }

    // ── 拿控件 / 读写偏移（强类型优先，反射备用）──────────────────────────────

    static bool HasBox() => _box != null || (_boxRaw != null && _mSetOffset != null);

    static bool TryBindBox(GSUIPage page)
    {
        try
        {
            var w = page.FindChildWidget("BI_ScrollBoxNew");
            if (w == null)
            {
                if (++_waitFrames >= WaitFramesMax && !_waitLogged)
                {
                    _waitLogged = true;
                    A11yLog.Warning($"{T} 找不到控件 BI_ScrollBoxNew（等了 {_waitFrames} 拍）→ 本次不滚");
                }
                return false;
            }

            if (w is GSScrollBox box)
            {
                _box = box;
                A11yLog.Info($"{T} 拿到滚动条：强类型 GSScrollBox（上限 {GetMax():F0}px）");
                return true;
            }

            // 强类型对不上（类型标识不同那种情况）→ 反射备用腿，按名字找方法
            _boxRaw = w;
            var t = w.GetType();
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                var ps = m.GetParameters();
                if (m.Name == "SetScrollOffset" && ps.Length == 3) _mSetOffset = m;
                else if (m.Name == "GetScrollOffset" && ps.Length == 0) _mGetCur = m;
                else if (m.Name == "GetScrollOffsetOfEnd" && ps.Length == 0) _mGetMax = m;
            }
            A11yLog.Warning($"{T} 滚动条不是强类型（真实类型 {t.FullName}）→ 改走反射："
                + $"SetScrollOffset={( _mSetOffset != null )} GetScrollOffset={(_mGetCur != null)} GetScrollOffsetOfEnd={(_mGetMax != null)}");
            return _mSetOffset != null && _mGetMax != null;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} 取滚动条异常: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>当前偏移（滚到哪儿了）。</summary>
    static float GetCur()
    {
        try
        {
            if (_box != null) return _box.GetScrollOffset();
            if (_mGetCur != null) return Convert.ToSingle(_mGetCur.Invoke(_boxRaw, null));
        }
        catch (Exception ex) { if (++_errorCount <= 3) A11yLog.Warning($"{T} 读偏移异常: {ex.Message}"); }
        return 0f;
    }

    /// <summary>滚动上限（= 到底那条线的偏移值；页里判“读完了”也是拿它比）。</summary>
    static float GetMax()
    {
        try
        {
            if (_box != null) return _box.GetScrollOffsetOfEnd();
            if (_mGetMax != null) return Convert.ToSingle(_mGetMax.Invoke(_boxRaw, null));
        }
        catch (Exception ex) { if (++_errorCount <= 3) A11yLog.Warning($"{T} 读上限异常: {ex.Message}"); }
        return 0f;
    }

    /// <summary>把列表推到指定偏移。Force=true 绕开“有没有可滚/有没有焦点/输入是否被挡”那几道闸，
    /// 也不带动画（动画那套会再压一层输入闸，我们不需要）。</summary>
    static void SetOffset(float v)
    {
        try
        {
            if (_box != null) { _box.SetScrollOffset(v, Force: true, WithAnim: false); return; }
            _mSetOffset?.Invoke(_boxRaw, new object[] { v, true, false });
        }
        catch (Exception ex) { if (++_errorCount <= 3) A11yLog.Warning($"{T} 写偏移异常: {ex.Message}"); }
    }

    // ── 读游戏那边的状态（页码 / 读完没读完 / 标题）──────────────────────────

    /// <summary>AgreementIdx：1 = 第一页（隐私和Cookie协议），2 = 第二页（数据储存和处理协议）。</summary>
    static int ReadIdx(GSUIPage page)
    {
        try
        {
            var v = ReflectCache.FieldValue(page, "AgreementIdx", flatten: true);
            return v == null ? -1 : Convert.ToInt32(v);
        }
        catch { return -1; }
    }

    /// <summary>IsRead：游戏自己记的“这一页读完了”。<b>这一版最要紧的读数</b>——我们滚到底之后它翻不翻真，
    /// 决定玩家按 E 能不能过。</summary>
    static bool ReadIsRead(GSUIPage page)
    {
        try
        {
            var v = ReflectCache.FieldValue(page, "IsRead", flatten: true);
            return v is bool b && b;
        }
        catch { return false; }
    }

    /// <summary>屏幕上那个标题（TxtTitle），念的就是玩家眼前那串字，不写死。</summary>
    static string ReadTitle(GSUIPage page)
    {
        try
        {
            if (page.FindChildWidget("TxtTitle") is UTextBlock tb)
            {
                var t = tb.GetText().ToString();
                if (!string.IsNullOrEmpty(t)) return t.Trim();
            }
        }
        catch { }
        return "";
    }

    // ── 收工 ─────────────────────────────────────────────────────────────────

    static void StopCore(string reason)
    {
        A11yLog.Info($"{T} 停：{reason}");
        var e = _tick;
        _tick = null;
        if (e != null) { try { GameFrameTick.Unregister(e); } catch { } }
        _page = null;
        _box = null;
        _boxRaw = null;
        _mSetOffset = _mGetCur = _mGetMax = null;
        _max = 0f;
        _lastMax = -1f;
        _waitFrames = 0;
        _waitLogged = false;
        _showingSeen = false;
        _showWaitFrames = 0;
        _bottomTold = false;
        _introSpoken = false;
        _pctLogged = 0;
        _errorCount = 0;
    }
}
