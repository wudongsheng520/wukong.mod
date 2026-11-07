using WkAccess.A11y;
using b1;
using b1.EventDelDefine;

namespace WkAccess.BM.UI;

/// <summary>
/// 加载小贴士"到底怎么放"的探针（2026-11-07 夜，**只写日志、不出声**）。
///
/// <para><b>要回答的问题</b>：默认设置（「自动关闭加载页面」开着）下，一次加载挑出来的一批贴士里，
/// 屏幕上到底只放了一张，还是按每张约 6 秒自己往后翻？这决定播报该"念一张"还是"跟着翻"。</para>
///
/// <para><b>怎么答</b>：原生侧不逐张通知托管层，只能从两头夹：</para>
/// <list type="number">
/// <item>「注册了几条」——补丁 <c>LoadingTipsProbePatch</c> 数 <c>RegisterLoadingTipsInfo</c> 的调用次数
/// （一次加载 = 一批，最多 7 条）；</item>
/// <item>「用掉了几条」——关屏那拍问 <c>GetLastUseTips()</c>，游戏自己记账"这轮真正用过的贴士 id"。</item>
/// </list>
/// <para>两条一比就有答案：注册 7 条、关屏只报 1 条 → 整段只放了一张（不翻）；
/// 报了好几条 → 确实在翻。再对上关屏时的"加载屏存在了多久"，还能反推每张是不是 6 秒。</para>
///
/// <para>顺带记：加载类型（<c>Full</c> / <c>BossRush</c>）、有没有"等玩家按键"那一段
/// （<c>BeginToggleLoadingTips</c>，也就是「自动关闭加载页面」到底开没开）。</para>
/// </summary>
public static class LoadingTipsProbe
{
    static volatile bool _alive = true;
    static UObject? _world;                    // 只为查 GameInstance（游戏线程写、游戏线程读）
    static BGW_EventCollection? _events;
    static b1.EventDelDefine.Del_Void? _onOpen;
    static b1.EventDelDefine.Del_Void? _onClose;
    static b1.EventDelDefine.Del_Void? _onWaitBegin;
    static b1.EventDelDefine.Del_Void? _onWaitEnd;
    static b1.EventDelDefine.Del_Void? _onPostFetch;
    static int _registered;                    // 本批注册条数（补丁回调累加）
    static int _gen;                           // 第几次加载（日志里好对上号）
    static long _openTick;

    /// <summary>事件集订上了没有（供 SceneMonitor 的退避闸"订上即停表"）。</summary>
    public static bool Subscribed => _events != null;

    /// <summary>本批注册条数（补丁每调一次 +1；开屏清零）。</summary>
    public static int RegisteredCount => _registered;

    public static void Start()
    {
        _alive = true;
        _registered = 0;
        _gen = 0;
    }

    public static void Stop()
    {
        _alive = false;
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
                if (_onWaitEnd != null) _events.Evt_PostLoadingScreenWaitUserInputEnd -= _onWaitEnd;
                if (_onPostFetch != null) _events.Evt_BGW_PostFecthLoadingTipsFinish -= _onPostFetch;
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[贴士探针] 退订异常: {ex.GetType().Name}: {ex.Message}");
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
            _onWaitEnd ??= OnWaitEnd;
            _onPostFetch ??= OnPostFetch;
            col.Evt_PostLoadingScreenOpen += _onOpen;
            col.Evt_PostLoadingScreenClose += _onClose;
            col.Evt_PostLoadingScreenWaitUserInputBegin += _onWaitBegin;
            col.Evt_PostLoadingScreenWaitUserInputEnd += _onWaitEnd;
            col.Evt_BGW_PostFecthLoadingTipsFinish += _onPostFetch;
            _events = col;
            A11yLog.Info("[贴士探针] ✅ 已订加载屏 5 个事件（开屏/关屏/等按键起止/预取完成）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[贴士探针] 订阅异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>补丁每注册一条贴士就喊一声（只数，不去碰那个结构体）。</summary>
    public static void NoteRegistered()
    {
        if (!_alive) return;
        _registered++;
    }

    static void OnOpen()
    {
        if (!_alive) return;
        try
        {
            _gen++;
            _registered = 0;
            _openTick = Environment.TickCount;
            A11yLog.Info($"[贴士探针] ── 第 {_gen} 次加载屏打开 ── {ScreenInfo()}");
        }
        catch (Exception ex) { A11yLog.Warning($"[贴士探针] 开屏异常: {ex.Message}"); }
    }

    static void OnPostFetch()
    {
        if (!_alive) return;
        try
        {
            A11yLog.Info($"[贴士探针] 预取完成：本批共注册 {_registered} 条贴士；"
                         + $"此刻 GetLastUseTips = {UsedInfo()}");
        }
        catch (Exception ex) { A11yLog.Warning($"[贴士探针] 预取完成异常: {ex.Message}"); }
    }

    static void OnWaitBegin()
    {
        if (!_alive) return;
        A11yLog.Info($"[贴士探针] ⚠ 进入「等玩家按键」阶段（说明「自动关闭加载页面」是关的）"
                     + $"——距开屏 {Environment.TickCount - _openTick} ms");
    }

    static void OnWaitEnd()
    {
        if (!_alive) return;
        A11yLog.Info($"[贴士探针] 「等玩家按键」结束——一共等了 {Environment.TickCount - _openTick} ms");
    }

    static void OnClose()
    {
        if (!_alive) return;
        try
        {
            A11yLog.Info($"[贴士探针] 第 {_gen} 次关屏：屏幕共存在 {Environment.TickCount - _openTick} ms，"
                         + $"注册 {_registered} 条，用过 {UsedInfo()}{ScreenInfo()}");
        }
        catch (Exception ex) { A11yLog.Warning($"[贴士探针] 关屏异常: {ex.Message}"); }
    }

    /// <summary>当前加载类型 / 状态 / 已存在毫秒数（拿不到就写"查不到"，不抛）。</summary>
    static string ScreenInfo()
    {
        try
        {
            var gi = GetGameInstance();
            if (gi == null) return "（拿不到 GameInstance）";
            return $"（类型={gi.GetCurLoadingScreenType()}，状态={gi.GetCurLoadingScreenState()}，"
                   + $"已存在 {gi.GetTimeInMSSinceLoadingOpen()} ms）";
        }
        catch (Exception ex) { return $"（读加载状态失败: {ex.GetType().Name}）"; }
    }

    /// <summary>游戏记账的"这轮用过的贴士"——id 列表 + 标题（查不到标题只给 id）。</summary>
    static string UsedInfo()
    {
        try
        {
            var gi = GetGameInstance();
            if (gi == null) return "（拿不到 GameInstance）";
            var used = gi.GetLastUseTips();
            if (used == null) return "null";
            int n = used.Count;
            if (n == 0) return "0 条";
            var parts = new List<string>(n);
            foreach (var id in used)
            {
                string title = "";
                try
                {
                    var d = GameDBRuntime.GetLoadingTipsDesc(id);
                    if (d != null) title = d.Title;
                }
                catch { }
                parts.Add(string.IsNullOrEmpty(title) ? id.ToString() : $"{id}「{title}」");
            }
            return $"{n} 条 [{string.Join("、", parts)}]";
        }
        catch (Exception ex) { return $"（读 GetLastUseTips 失败: {ex.GetType().Name}: {ex.Message}）"; }
    }

    static BGWGameInstanceCS? GetGameInstance()
    {
        var w = _world;
        if (w == null) return null;
        return BGWGameInstanceCS.Get(w);
    }
}
