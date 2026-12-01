using System.Threading;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 行旅图（大地图，<c>EnPageID.Map</c> = 87）的「切到哪张图」播报（2026-12-02 用户需求）。
///
/// <para><b>用户原话</b>：「还有就是切换到哪一张地图，这个也要适配一下，但播报不用太冗长」，
/// 两个待定项由用户当天拍板：①切图时<b>名字变了念名字、名字没变念「第2张，共3张」</b>；
/// ②<b>打开地图的那一下也念一句当前图名</b>。</para>
///
/// <para><b>名字从哪来（反编译 <c>B1UI_GSE.Script.dll</c> 的 IL 实锤，不用进游戏猜）</b>：
/// <c>UIMap.OnUIPageConstructImpl</c> 里按名字建了两个文本控件
/// （<c>ldstr "TxtNameList" / "TxtNameArea"</c> → <c>GSUIView.FindChildWidget</c> → <c>UTextBlock</c>）：
/// <list type="bullet">
/// <item><c>TxtNameList</c> ← <c>MapAtlasConfigDesc.AtlasName</c>，写点在
/// <c>UIMap.OnChangeSubActiveTab</c>（<c>GameDBRuntime.GetMapAtlasConfigDesc(tab.Id).AtlasName</c>
/// → <c>GSLocalization.ToFText</c> → <c>UTextBlock.SetText</c>）——<b>图集名</b>，即"哪一张地图"。
/// 它已经是游戏本地化好的原文，一个字都不用我们编。</item>
/// <item><c>TxtNameArea</c> ← <c>FUStRebirthAreaDesc.Name</c>，写点在
/// <c>UIMap.OnChangeSelectedAreaId</c>——<b>区域名</b>，跟着光标位置走（<c>UpdateAreaId</c> 在页面 tick
/// 里按光标算），所以<b>不能拿它当"切到哪张图"的答案</b>（会慢一拍、还会随光标乱变）；
/// 这里只当"图集名读不到"时的兜底。</item>
/// </list>
/// 图幅本身没有名字：<c>MapSpriteConfigDesc</c> 只有 <c>Id/MapAtlasId/ChapterId/Scale/Offset</c>
/// （同一图集里的几块图共用同一个图集名），所以"同图集内换图幅"只能念张数——
/// <c>DSMap.MapSpriteIdx</c>（0 基，<c>SetMapSpriteIdx</c> 里 <c>Clamp(idx, 0, MapSpriteList.Count-1)</c>
/// 实锤）＋ <c>MapSpriteCount</c>（= <c>MapSpriteList.Count</c>，该子页签下<b>已解锁</b>的图幅数）。</para>
///
/// <para><b>「未解锁」（2026-12-02 用户追加）</b>：「还没解锁的地图，我切过去后，除了正常播报外，
/// 后面要带一句未解锁」。判据用游戏自己的 <c>UIMap.GetWorkingMapUnlock()</c>（反编译实锤：
/// <c>= GetChapterMapUnlock(GetMapSpriteConfigDesc(WorkingMapSprite).ChapterId)</c>，
/// 而 <c>GetChapterMapUnlock</c> = 背包里有这一章的行旅图道具
/// （<c>ChapterId2MapItemId[章节]</c> → <c>PlayerBag.GetBagItemNum &gt; 0</c>）。
/// <b>它正是游戏画"未解锁"那块面板的开关</b>：<c>ChangeWorkingMapSpriteTrue</c> 第一句就按它分支——
/// 假 → 显示 <c>NoneMapRoot</c>（未解锁提示面板），真 → 隐藏它并播解锁动画。所以这句话不是我们猜的，
/// 是跟画面同一个判据。</para>
///
/// <para><b>事件源（零轮询）</b>：游戏换图那一下本来就走
/// <c>UIMap.OnChangeMapSpriteIdx</c>（<c>DSMap.OnSwitchMapSpriteIdx</c> ← <c>OnInputSwitchMapAtlasPre/Next</c>，
/// 即 <c>W</c>/<c>S</c> 与十字键上下）；跨图集时它还会把子页签刷到新图集，同步走
/// <c>OnChangeSubActiveTab</c>（写 <c>TxtNameList</c> 的那一段）。页面存亡另有
/// <c>DoUIAsTopingImpl</c> / <c>OnHideStart</c>。四个钩子都在
/// <c>A11yMod\Patches\UIMap.cs</c>，本类自己不建任何周期任务。</para>
///
/// <para><b>为什么要等 <see cref="SettleMs"/> 毫秒</b>：一次换图的几个回调有先后（先 <c>OnChangeMapSpriteIdx</c>、
/// 后子页签 → 名字），当场读会读到旧名字、先念一句"第2张"再念一句新图名。所以两个回调都只是
/// "记一笔 + 重新挂一支<b>一次性</b>延时"，到点再读当前值、跟上次念过的比：
/// 名字变了念名字＞否则张数变了念「第x张，共y张」＞都没变就闭嘴。连按几下只会念最后一下
/// （每次都重置同一支延时），不会排队念一串。</para>
///
/// <para><b>与守卫的关系</b>：同一批改动里 <c>EnvironmentScanSpeaker.BlockingPages</c> 加了
/// <c>EnPageID.Map</c>（地图页开着时 mod 的扫怪/扫建筑/朝向引导整段静默，键盘手柄一起）。
/// 本类不走那个闸——它只念图名，不碰世界扫描。</para>
/// </summary>
internal static class MapAtlasAnnouncer
{
    /// <summary>换图之后等多久再念（毫秒）。100 ms 是一次切图里几个回调的最长间隔的经验值
    /// （跨图集时 子页签 → 名字 在同一拍里同步走完；这里留一帧余量给迟到的那个回调）。</summary>
    const int SettleMs = 100;

    /// <summary>一次性延时（不是周期表；页面没开时根本不挂）。</summary>
    static System.Threading.Timer? _settle;

    /// <summary>最近一次在台上的地图页实例（延时到点后拿它读值）。</summary>
    static GSUIPage? _page;

    /// <summary>地图页此刻是不是开着（<c>DoUIAsTopingImpl</c> 置真、<c>OnHideStart</c> 置假）。
    /// 兜底弹窗盖上来时会走 <c>DoUIRemoveFromTopingImpl</c>（页面没关），那条不改这个标志——
    /// 否则关掉确认框回到地图会再念一遍图名。</summary>
    static bool _visible;

    /// <summary>上次念过的图集名 / 图幅序号（0 基，-1=不知道）／这一张解锁没。</summary>
    static string _lastName = "";
    static int _lastIdx = -1;
    static bool _lastLocked;

    // ── 四个入口（都由 UIMap 的补丁转发，游戏线程）────────────────────────

    /// <summary>地图页回到台上：开图（或关掉压在上面的弹窗后回来）。只在"从没显示过"那一次念图名。</summary>
    public static void NotifyShown(GSUIPage page)
    {
        try
        {
            bool reopening = _visible && ReferenceEquals(_page, page);
            _page = page;
            _visible = true;
            if (reopening) return;   // 弹窗关掉回到地图：不是"开图那一拍"，不重复念

            var state = Read(page);
            _lastName = state.Name;
            _lastIdx = state.Idx;
            _lastLocked = state.Locked;
            if (state.Name.Length == 0)
            {
                // 名字读不到但这一张确实没解锁：至少说清"为什么地图是空的"
                if (state.Locked) Speak("地图未解锁");
                else A11yLog.Debug("[行旅图] 开图：图集名读不到（TxtNameList/TxtNameArea 都空），本次不念");
                return;
            }
            Speak(state.Name, state.Locked);
        }
        catch (Exception ex) { A11yLog.Warning($"[行旅图] 开图播报异常（不影响游戏）: {ex.Message}"); }
    }

    /// <summary>地图页开始隐藏（关图）。只复位"开着"标志，不开口。</summary>
    public static void NotifyHidden(GSUIPage page)
    {
        if (!ReferenceEquals(_page, page)) return;
        _visible = false;
    }

    /// <summary>换图幅 / 换图集：只记一笔并重挂一次性延时，到点再决定念什么。</summary>
    public static void NotifyMaybeChanged(GSUIPage page)
    {
        try
        {
            if (!_visible) return;   // 页面构造期的数据驱动不算"切图"（那时开图那一句还没念）
            _page = page;
            if (_settle == null)
                _settle = new System.Threading.Timer(_ =>
                {
                    try { FThreading.RunOnGameThread(Settle); } catch { }
                }, null, SettleMs, System.Threading.Timeout.Infinite);
            else
                _settle.Change(SettleMs, System.Threading.Timeout.Infinite);
        }
        catch (Exception ex) { A11yLog.Warning($"[行旅图] 换图攒稿异常（不影响游戏）: {ex.Message}"); }
    }

    /// <summary>热重载/卸载：把待跑的延时放掉（旧程序集不许再开口）。</summary>
    public static void Stop()
    {
        try { _settle?.Dispose(); } catch { }
        _settle = null;
        _visible = false;
        _page = null;
        _lastName = "";
        _lastIdx = -1;
        _lastLocked = false;
    }

    // ── 延时到点：读当前值 → 跟上次比 → 念 ────────────────────────────

    /// <summary>一次性延时到点（游戏线程）：读当前值 → 跟上一次念过的比 → 决定念什么。</summary>
    static void Settle()
    {
        try
        {
            var page = _page;
            if (page == null || !_visible) return;

            var state = Read(page);
            if (state.Name.Length == 0)
            {
                if (state.Locked && !_lastLocked)
                {
                    Speak("地图未解锁");
                    _lastLocked = true;
                }
                return;
            }

            if (state.Name != _lastName)
            {
                Speak(state.Name, state.Locked);
            }
            else if (state.Count > 1 && state.Idx >= 0 && state.Idx != _lastIdx)
            {
                Speak($"第{state.Idx + 1}张，共{state.Count}张", state.Locked);
            }
            else
            {
                A11yLog.Debug($"[行旅图] 换图未变（{state.Name} 第{state.Idx + 1}/{state.Count} 张"
                              + $"{(state.Locked ? "，未解锁" : "")}），不念");
            }

            // 不管念没念，基线一律更新成"此刻这一张"：下一次比较才是对的
            _lastName = state.Name;
            _lastIdx = state.Idx;
            _lastLocked = state.Locked;
        }
        catch (Exception ex) { A11yLog.Warning($"[行旅图] 换图播报异常（不影响游戏）: {ex.Message}"); }
    }

    // ── 读值 ───────────────────────────────────────────────────────

    /// <summary>一行要念的东西：图集名（读不到退回区域名）＋ 图幅序号/总数（读不到给 -1）＋ 这一张解锁没。</summary>
    readonly struct PageState
    {
        public readonly string Name;
        public readonly int Idx;
        public readonly int Count;
        public readonly bool Locked;
        public PageState(string name, int idx, int count, bool locked)
        {
            Name = name; Idx = idx; Count = count; Locked = locked;
        }
    }

    static PageState Read(GSUIPage page)
    {
        var name = ReadText(page, "TxtNameList");
        if (name.Length == 0) name = ReadText(page, "TxtNameArea");

        var ds = ReflectCache.FieldValue(page, "DataStore");
        return new PageState(name, ReadBiInt(ds, "MapSpriteIdx"), ReadBiInt(ds, "MapSpriteCount"),
                             !ReadWorkingMapUnlock(page));
    }

    /// <summary>当前这一张解锁没（<c>UIMap.GetWorkingMapUnlock()</c>，反编译实锤＝
    /// <c>GetChapterMapUnlock(<b>当前图幅所属章节</b>)</c>，即"这一章节的行旅图道具拿到没"——
    /// 游戏自己就是拿它分支到"未解锁"那块面板的（<c>ChangeWorkingMapSpriteTrue</c> 第一句：
    /// 假 → 显示 <c>NoneMapRoot</c>、真 → 隐藏它并播解锁动画）。
    /// <para><b>读不到一律当"已解锁"</b>（返回 true）：宁可不加那句话，也不能对着能看的地图说"未解锁"。</para></summary>
    static bool ReadWorkingMapUnlock(GSUIPage page)
    {
        try
        {
            var m = ReflectCache.Method(page.GetType(), "GetWorkingMapUnlock");
            if (m == null) return true;
            return m.Invoke(page, null) is bool b && b;
        }
        catch { return true; }
    }

    /// <summary>读页面上的文本控件（<c>TxtNameList</c>/<c>TxtNameArea</c> 都是 <c>UTextBlock</c>，反编译实锤）。</summary>
    static string ReadText(object page, string fieldName)
    {
        try
        {
            if (ReflectCache.FieldValue(page, fieldName) is not UTextBlock tb) return "";
            return tb.GetText()?.ToString()?.Trim() ?? "";
        }
        catch { return ""; }
    }

    /// <summary>读 <c>GSUIBiProp&lt;int&gt;</c> 的值（<see cref="ReflectCache.BiPropValue"/> 已封好 Value/MValue 两条路）。</summary>
    static int ReadBiInt(object? ds, string fieldName)
    {
        try { return ReflectCache.BiPropValue(ReflectCache.FieldValue(ds, fieldName)) is int v ? v : -1; }
        catch { return -1; }
    }

    /// <summary>念一句：<paramref name="locked"/> = 这一张还没解锁 → 后面补一句「未解锁」。</summary>
    static void Speak(string core, bool locked = false)
    {
        string text = locked ? core + "，未解锁" : core;
        A11yLog.Info($"[行旅图] 播报：{text}");
        A11yTolk.Speak(text, interrupt: true);
    }
}
