using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using b1;
using b1.EventDelDefine;
using b1.Localization;
using b1.Plugins.AsyncLoadingScreen;
using ResB1;
using UnrealEngine.SlateCore;

namespace WkAccess.BM.UI;

/// <summary>
/// 加载小贴士"到底怎么放"的探针（2026-11-07，**只写日志、不出声**）。
///
/// <para><b>结论一：默认模式永远只放一张，不自己翻。</b>
/// 「自动关闭加载页面」开着时，<c>GetLastUseTips()</c> 从头到尾只有 <b>1 条</b>；
/// 13:24–13:44 与 14:49–14:52 两轮实机里，屏幕停过 9.6 / 20.1 / 21.2 / 21.4 / 30.8 / 31.0 / 34.1 秒，
/// 全程 500 ms 采样盯着，清单一次都没长过。所以「它到点会自己翻」这个说法可以彻底划掉。</para>
///
/// <para><b>结论二：这份清单是实时的，而且顺序 = 屏幕顺序。</b>
/// 采样实测它在加载过程中就会变（@15 ms / @6953 ms / @8203 ms / @11500 ms 各一次），
/// 而且每次都是那一批（<c>FetchLoadingTipsV2</c> 最多 7 条）的<b>前缀</b>：
/// 第 1 条必定是批次的第 0 条，第 2 条必定是第 1 条……所以「屏幕现在显示第几张」
/// = 清单长度（<c>GetLastUseTips().Count</c>），是查表不是估算。</para>
///
/// <para><b>结论三：卡片切换没有任何通知，控件也拿不到。</b>
/// 加载屏是原生插件（C++ <c>GSGameMoviePlayer</c>）自己画的 UMG（<c>BUI_LoadingV2</c>），
/// 托管侧既没有它的对象句柄（不在页面栈、不在控件树、引擎包装层也没开对象遍历），
/// 插件也不往外发"换卡了"的事件。能实时读到的只有那份清单。</para>
///
/// <para><b>还剩的一个洞</b>：清单只增不减，所以玩家按 <b>Q 往回翻</b>时长度不变 → 收不到信号。
/// 向前翻（E）没问题。三版加的「加载中按键/鼠标」日志就是验这个：加载页锁着输入，
/// 原始按键不一定给到托管侧；给到了就能靠 Q/E 自己记当前第几张，两头都跟手。</para>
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
    static b1.EventDelDefine.Del_Void_FKeyEvent? _onKeyDown;
    static b1.EventDelDefine.Del_Void_FPointerEvent? _onMouseDown;
    static int _registered;                    // 本批注册条数（补丁回调累加）
    static int _gen;                           // 第几次加载（日志里好对上号）
    static long _openTick;
    static bool _haveOpen;
    static string _batch = "（没拿到这一批）";   // FetchLoadingTipsV2 的有序列表，人读的一行

    /// <summary>事件集订上了没有（供 SceneMonitor 的退避闸"订上即停表"）。</summary>
    public static bool Subscribed => _events != null;

    /// <summary>本批注册条数（补丁每调一次 +1；开屏清零）。</summary>
    public static int RegisteredCount => _registered;

    public static void Start()
    {
        _alive = true;
        _registered = 0;
        _gen = 0;
        _haveOpen = false;
        _batch = "（没拿到这一批）";
    }

    public static void Stop()
    {
        _alive = false;
        StopSampler();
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
                if (_onKeyDown != null) _events.Evt_OnKeyDownEvent -= _onKeyDown;
                if (_onMouseDown != null) _events.Evt_OnMouseButtonDownEvent -= _onMouseDown;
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
            _onKeyDown ??= OnKeyDown;
            _onMouseDown ??= OnMouseDown;
            col.Evt_OnKeyDownEvent += _onKeyDown;
            col.Evt_OnMouseButtonDownEvent += _onMouseDown;
            _events = col;
            A11yLog.Info("[贴士探针] ✅ 已订加载屏 5 个事件 + 键盘/鼠标按下（只记加载页期间）");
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

    /// <summary>补丁抓到这一批的有序列表（<c>FetchLoadingTipsV2</c> 后置）。</summary>
    public static void NoteBatch(List<LoadingTipsDesc>? list, string source)
    {
        if (!_alive) return;
        try
        {
            if (list == null) { _batch = "（null）"; return; }
            var parts = new List<string>(list.Count);
            int i = 0;
            foreach (var d in list)
            {
                parts.Add(d == null ? $"{i}:null" : $"{i}:{d.Id}「{TitleOf(d)}」");
                i++;
            }
            _batch = $"{list.Count} 条 → {string.Join("，", parts)}";
            A11yLog.Info($"[贴士探针] 抽到这一批（{source}）：{_batch}");
        }
        catch (Exception ex)
        {
            _batch = $"（整理这一批时出错: {ex.GetType().Name}）";
        }
    }

    static void OnOpen()
    {
        if (!_alive) return;
        try
        {
            _gen++;
            _registered = 0;
            _batch = "（没拿到这一批）";
            _openTick = Environment.TickCount;
            _haveOpen = true;
            _lastUsedKey = "";
            StartSampler();
            A11yLog.Info($"[贴士探针] ── 第 {_gen} 次加载屏打开 ── {ScreenInfo(true)}");
        }
        catch (Exception ex) { A11yLog.Warning($"[贴士探针] 开屏异常: {ex.Message}"); }
    }

    // ── 2026-11-07 夜 二版：加载屏期间每 500ms 问一次 GetLastUseTips ────────────────
    // 目的：默认模式下屏幕上到底会不会自己翻、什么时候翻。只读一个整数列表，不改任何游戏状态；
    // 关屏/等待阶段结束即摘表（不常驻）。走 GameFrameTick 每帧泵，自带 500ms 节流。
    static GameFrameTick.Entry? _sampler;
    static string _lastUsedKey = "";

    static void StartSampler()
    {
        try
        {
            StopSampler();
            _sampler = GameFrameTick.Register("[贴士探针] 加载中每 500ms 采样", 500, Sample);
        }
        catch (Exception ex) { A11yLog.Warning($"[贴士探针] 采样器起不来: {ex.GetType().Name}: {ex.Message}"); }
    }

    static void StopSampler()
    {
        try { GameFrameTick.Unregister(_sampler); } catch { }
        _sampler = null;
    }

    // ── 2026-11-07 夜 三版：加载页期间把按键/鼠标也记下来 ─────────────────────────
    // 为什么：默认模式不自动翻已经铁了；剩下的问题是「关掉自动关闭后，玩家按 Q/E 翻页」时
    // 我们能不能实时知道。向前翻会让 GetLastUseTips 变长（能读到），**往回翻（Q）大概率不变**，
    // 所以得看按键事件在加载页里到底收不收得到（那会儿游戏锁着输入，不一定给）。
    static bool IsLoadingUp()
    {
        try
        {
            var gi = GetGameInstance();
            return gi != null && gi.GetCurLoadingScreenState() != EGSLoadingScreenState.Idle;
        }
        catch { return false; }
    }

    static void OnKeyDown(FKeyEvent e)
    {
        if (!_alive || !IsLoadingUp()) return;
        try
        {
            var key = UGSE_EngineFuncLib.GetInputKey(e);
            A11yLog.Info($"[贴士探针] 加载中按键：{key}（@{Elapsed()} ms，清单={UsedCount()}）");
        }
        catch (Exception ex) { A11yLog.Warning($"[贴士探针] 记按键失败: {ex.GetType().Name}"); }
    }

    static void OnMouseDown(FPointerEvent e)
    {
        if (!_alive || !IsLoadingUp()) return;
        A11yLog.Info($"[贴士探针] 加载中鼠标按下（@{Elapsed()} ms，清单={UsedCount()}）");
    }

    static int UsedCount()
    {
        try
        {
            var gi = GetGameInstance();
            var used = gi?.GetLastUseTips();
            return used?.Count ?? -1;
        }
        catch { return -1; }
    }

    static void Sample()
    {
        if (!_alive) { StopSampler(); return; }
        try
        {
            var gi = GetGameInstance();
            if (gi == null) return;
            var used = gi.GetLastUseTips();
            if (used == null || used.Count == 0) return;
            var key = string.Join(",", used);
            if (key == _lastUsedKey) return;      // 没变，不出声
            _lastUsedKey = key;
            A11yLog.Info($"[贴士探针] 采样 @{Elapsed()} ms：GetLastUseTips={UsedInfo()}");
        }
        catch { }
    }

    static void OnPostFetch()
    {
        if (!_alive) return;
        try
        {
            A11yLog.Info($"[贴士探针] 预取完成：注册计数={_registered}；这一批={_batch}；"
                         + $"GetLastUseTips={UsedInfo()}{ScreenInfo(false)}");
        }
        catch (Exception ex) { A11yLog.Warning($"[贴士探针] 预取完成异常: {ex.Message}"); }
    }

    static void OnWaitBegin()
    {
        if (!_alive) return;
        A11yLog.Info($"[贴士探针] ⚠ 进入「等玩家按键」阶段（说明「自动关闭加载页面」是关的）"
                     + $"——距开屏 {Elapsed()} ms");
    }

    static void OnWaitEnd()
    {
        if (!_alive) return;
        A11yLog.Info($"[贴士探针] 「等玩家按键」结束——一共等了 {Elapsed()} ms");
    }

    static void OnClose()
    {
        if (!_alive) return;
        try
        {
            StopSampler();
            A11yLog.Info($"[贴士探针] 第 {_gen} 次关屏：屏幕共存在 {Elapsed()} ms"
                         + "（关屏后 GetLastUseTips 会清空，以「预取完成」那行为准）");
        }
        catch (Exception ex) { A11yLog.Warning($"[贴士探针] 关屏异常: {ex.Message}"); }
    }

    static long Elapsed() => _haveOpen ? Environment.TickCount - _openTick : -1;

    /// <summary>当前加载类型 / 状态 / 已存在毫秒数（拿不到就写"查不到"，不抛）。</summary>
    static string ScreenInfo(bool includeMs)
    {
        try
        {
            var gi = GetGameInstance();
            if (gi == null) return "（拿不到 GameInstance）";
            var state = gi.GetCurLoadingScreenState();
            var text = $"（类型={gi.GetCurLoadingScreenType()}，状态={state}";
            // Idle 时这个毫秒数是无效大数（第一版日志里出现过 6.39e13），别记它
            if (includeMs && state != EGSLoadingScreenState.Idle)
                text += $"，已存在 {gi.GetTimeInMSSinceLoadingOpen()} ms";
            return text + "）";
        }
        catch (Exception ex) { return $"（读加载状态失败: {ex.GetType().Name}）"; }
    }

    /// <summary>游戏记账的"这轮用过的贴士"——id 列表 + 标题。</summary>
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
                    if (d != null) title = TitleOf(d);
                }
                catch { }
                parts.Add(string.IsNullOrEmpty(title) ? id.ToString() : $"{id}「{title}」");
            }
            return $"{n} 条 [{string.Join("、", parts)}]";
        }
        catch (Exception ex) { return $"（读 GetLastUseTips 失败: {ex.GetType().Name}: {ex.Message}）"; }
    }

    /// <summary>标题：表里存的是本地化 key（<c>LoadingTipsDesc.100019.Title</c>），要过游戏那条取词链。</summary>
    static string TitleOf(LoadingTipsDesc d)
    {
        try
        {
            var raw = d.Title;
            if (string.IsNullOrEmpty(raw)) return "";
            var txt = raw.ToFText().ToString();
            return string.IsNullOrEmpty(txt) ? raw : txt;
        }
        catch { try { return d.Title ?? ""; } catch { return ""; } }
    }

    static BGWGameInstanceCS? GetGameInstance()
    {
        var w = _world;
        if (w == null) return null;
        return BGWGameInstanceCS.Get(w);
    }
}
