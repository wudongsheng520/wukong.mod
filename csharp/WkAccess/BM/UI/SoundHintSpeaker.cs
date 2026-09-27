using System;
using System.Threading.Tasks;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 游戏 HUD 提示音 → 播报含义（2026-09-21 Ctrl+W 捕获实测定性）。
///
/// 起因：玩家打死小怪后听见一声"叮"，看不见 HUD 上的对应动效，不知道在提示什么。
/// 新存档连杀两只狼妖的捕获实锤（两次击杀完全一致）：
///   击杀 +0.04s  <c>EVT_ui_hud_hint_xp_gain</c>          经验到账
///   击杀 +0.10s  <c>EVT_ui_hud_hint_travelnote_drop</c>  游记（影神图）新增条目
///   击杀 +1.4s   <c>EVT_ui_hud_hint_lingyun_drop</c>     灵蕴掉落到账
///
/// 为什么必须按"运行时事件名"认：这一族 <c>EVT_ui_hud_hint_*</c> 只有教学提示/地图名/大件展示
/// 写在 C# UI 层里（B1UI_GSE.Script 反编译：UIGuideBase → <c>tutorial_tips_show</c>；
/// 全部 <c>hint_</c> 字面量 19 处），上面三个名字在**游戏全部 C# 程序集里都查不到字面量**
/// （逐 dll 找 UTF-16 字面量为证）——是别处（数据/原生侧）把字符串交给
/// <c>GSUIAudioUtil.PlayUISound</c> 的，静态枚举不出来，只能挂钩入口认名字。
///
/// 播报策略：同一瞬的多个提示音**合并成一句**。三个提示音里前两个只差 60ms，
/// 逐条播报会互相抢断（interrupt 下只会听见最后一条）；攒 250ms 一起念，
/// 用 queue 模式（interrupt:false）不抢断战斗播报——提示音是"信息"，不是"警报"。
///
/// 2026-09-21 02:09 曾被整体 revert（<c>b44e3db</c>，提交信息里没写原因），2026-09-27 按用户
/// 要求原样捞回（原文见 <c>git show 577d53a:csharp/WkAccess/BM/UI/SoundHintSpeaker.cs</c>）。
/// 同一天用户拍板"只留音效版"：数据侧的 <c>DropAnnouncer</c>（挂 DSDropMain.DoASetDropItem）
/// 整体撤掉、连文件一起移出仓库（历史里可取回：<c>git show 5736aca:csharp/WkAccess/BM/UI/DropAnnouncer.cs</c>）。
/// 于是原文里"灵蕴只做兜底"的那套去重（<c>NoteDropAnnounced</c> + 2 秒窗口）失去了来源，
/// 一并删除：现在听到那声提示音就直接念"获得灵蕴"（代价是拿不到数量）。
/// </summary>
static class SoundHintSpeaker
{
    /// <summary>攒稿窗口：这期间内的提示音合成一句念。</summary>
    const int MergeWindowMs = 250;

    /// <summary>游记条目认"最近这次击杀"的名字，超过这个时间就不敢认了。</summary>
    const int KillWindowMs = 3000;

    /// <summary>订经验绑定的节流（每帧的 Tick 内部节流到 1 秒一次）。</summary>
    const int TickMs = 1000;

    const string EvtXpGain = "EVT_ui_hud_hint_xp_gain";
    const string EvtTravelNoteDrop = "EVT_ui_hud_hint_travelnote_drop";
    const string EvtLingyunDrop = "EVT_ui_hud_hint_lingyun_drop";

    static readonly object _lock = new();
    static readonly List<string> _pending = new();
    static int _mergeGen;
    static volatile bool _alive = true;
    static int _tickAt;

    static string? _lastKillName;
    static int _lastKillTick;

    static GSUIBiProp<int>? _xpBind;
    static GSUIBiProp<int>.ValueChangedHandler? _xpHandler;

    // ───────────────────────────── 挂钩 ─────────────────────────────

    /// <summary>挂游戏 UI 音效入口。目标类是 internal（PatchAll 挂不上），跟 CloudMoveGate/
    /// CaptureProbe 一样按名字挂；挂不上只记警告，不影响 mod 其它功能。</summary>
    public static void Apply(Harmony harmony)
    {
        _alive = true;
        int n = 0;
        try
        {
            var t = AccessTools.TypeByName("B1UI.Script.GSUI.Util.GSUIAudioUtil");
            if (t == null)
            {
                A11yLog.Warning("[SoundHint] 找不到 GSUIAudioUtil，提示音播报未启用");
                return;
            }
            var prefix = new HarmonyMethod(AccessTools.Method(typeof(SoundHintSpeaker), nameof(H_PlayUISound)));
            foreach (var name in new[] { "PlayUISound", "PlayUISoundNotPersistent" })
            {
                try
                {
                    var m = AccessTools.Method(t, name, new[] { typeof(string) });
                    if (m == null) continue;
                    harmony.Patch(m, prefix: prefix);
                    n++;
                }
                catch (Exception ex) { A11yLog.Warning($"[SoundHint] 挂 {name} 失败: {ex.Message}"); }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 音效入口挂载异常: {ex.Message}"); }
        A11yLog.Info($"[SoundHint] ✅ 提示音播报挂钩完成：音效入口 {n} 个（经验 / 游记 / 灵蕴）");
    }

    /// <summary>热重载/卸载：退订经验绑定 + 作废在途攒稿。</summary>
    public static void Stop()
    {
        _alive = false;
        _mergeGen++;
        lock (_lock) _pending.Clear();
        UnhookXpBind();
        _lastKillName = null;
    }

    /// <summary>音效入口前置：按事件名分支，未命中立刻返回（每次 UI 音效都走这里，保持零开销）。</summary>
    static void H_PlayUISound(object[] __args)
    {
        try
        {
            if (__args == null || __args.Length == 0 || __args[0] is not string e || e.Length == 0) return;
            switch (e)
            {
                case EvtXpGain:
                    // 经验主路径是 XpBind 变更回调（带精确增量）；这里只在绑定还没订上时兜底
                    if (_xpBind == null) Queue("获得经验");
                    break;
                case EvtTravelNoteDrop:
                    QueueTravelNote();
                    break;
                case EvtLingyunDrop:
                    // 灵蕴到账。原文这里是"只做兜底"——掉落文本路径（面板/DropAnnouncer）念过
                    // "获得灵蕴×N"就不重复；2026-09-27 用户拍板只留音效版、把数据侧那条整个撤掉，
                    // 兜底去重的来源没了，这里就直说（代价：拿不到数量，只说"获得灵蕴"）。
                    Queue("获得灵蕴");
                    break;
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 提示音处理异常: {ex.Message}"); }
    }

    // ───────────────────────────── 外部喂进来的事实 ─────────────────────────────

    /// <summary>击杀事实（DefeatSpeaker 调，含小怪）：游记条目要认最近这次击杀的名字。</summary>
    public static void NoteKill(string name)
    {
        _lastKillName = name;
        _lastKillTick = Environment.TickCount;
    }

    /// <summary>每帧调用（内部 1 秒节流）：维持经验绑定订阅。</summary>
    public static void Tick()
    {
        try
        {
            if (!GameState.IsInGame) return;
            int now = Environment.TickCount;
            if (now - _tickAt < TickMs) return;
            _tickAt = now;
            HookXpBind();
        }
        catch { }
    }

    // ───────────────────────────── 经验：订游戏自己的绑定 ─────────────────────────────

    /// <summary>订经验绑定。游戏自己就是这么用的（B1UI_GSE.Script 反编译实锤：
    /// <c>UIMDropMain.OnExpProgMgr</c> → <c>BindValueToCustom(GSG.GamePlayer.Actor.Progress.XpBind, OnExpChange)</c>，
    /// 回调带 (原因, 旧值, 新值)）——直接拿精确增量，不用自己存基线猜。
    /// 换角色/读档后 GamePlayer 换实例、绑定跟着换 → 每次对不上就重订（先退旧的，
    /// 防旧实例上残留回调指向已卸载的程序集）。</summary>
    static void HookXpBind()
    {
        try
        {
            var b = GSG.GamePlayer?.Actor?.Progress?.XpBind;
            if (b == null || ReferenceEquals(b, _xpBind)) return;
            UnhookXpBind();
            _xpHandler ??= OnXpChanged;
            b.OnValueChanged += _xpHandler;
            _xpBind = b;
            A11yLog.Info($"[SoundHint] ✅ 已订经验变更（当前经验 {b.Value}）");
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 订经验变更失败: {ex.Message}"); }
    }

    static void UnhookXpBind()
    {
        try { if (_xpBind != null && _xpHandler != null) _xpBind.OnValueChanged -= _xpHandler; } catch { }
        _xpBind = null;
    }

    /// <summary>经验到账。过滤两种"不算获得经验"的原因码（沿用游戏自己的判断）：
    /// 206 = 绑定初始化/读档回填（一进游戏就把存档经验当"获得"报一遍），
    /// 114 = 打坐（打坐奖励由 PopupSpeaker 单独播报，别重复念）。
    /// 新值不升（升级清零一类）也不当获得播。整个回调裹 try/catch——它跑在游戏的
    /// SetValue 里，抛出去会把游戏 UI 更新带崩。</summary>
    static void OnXpChanged(ChangeReason reason, int oldValue, int newValue)
    {
        try
        {
            if (!_alive) return;
            int r = reason?.Value ?? 0;
            if (r == 206 || r == 114) return;
            if (newValue <= oldValue) return;
            Queue($"获得经验{newValue - oldValue}，共{newValue}");
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 经验播报异常: {ex.Message}"); }
    }

    // ───────────────────────────── 攒稿 + 播报 ─────────────────────────────

    static void QueueTravelNote()
    {
        string text = Environment.TickCount - _lastKillTick <= KillWindowMs && !string.IsNullOrEmpty(_lastKillName)
            ? $"游记新增：{_lastKillName}"
            : "游记有新条目";
        Queue(text);
    }

    static void Queue(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (_lock) _pending.Add(text);
        int gen = ++_mergeGen;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(MergeWindowMs);
                if (gen != _mergeGen || !_alive) return;   // 被后来的提示音续上 / mod 已卸载
                Flush();
            }
            catch { }
        });
    }

    static void Flush()
    {
        string text;
        lock (_lock)
        {
            if (_pending.Count == 0) return;
            text = string.Join("。", _pending);
            _pending.Clear();
        }
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                if (!_alive) return;
                A11yLog.Info($"[SoundHint] 播报: {text}");
                A11yTolk.Speak(text, interrupt: false);
            }
            catch (Exception ex) { A11yLog.Warning($"[SoundHint] 播报异常: {ex.Message}"); }
        });
    }
}
