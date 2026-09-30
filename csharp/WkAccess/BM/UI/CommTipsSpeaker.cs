using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 通用提示条朗读（2026-09-27）：游戏「界面播报」的总闸。
///
/// 由来（用户需求原话："技能冷却这种界面播报最好也能适配好"）：游戏在屏幕中央闪一条 3 秒就消失的
/// 文字提示——法力不足、酒不够、地图打不开、东西买不了、材料不够……盲人玩家看不见，而这些提示
/// 恰恰是"我刚才那一下为什么没成功"的唯一解释。以前 mod 一个字都不念（既没有音效名单可挂，也没有
/// 页面事件：这条提示条不进页面栈、不触发 Evt_UIActived）。
///
/// 静态考证（2026-09-27，B1UI_GSE.Script.dll 反编译 + 官方数据表）：
///   · 所有提示条都从 <c>GSB1UIUtil.ShowCommTips(FText, ETipsType, bool, float, bool)</c> 这一个口子出去
///     （全量反编译里 54 处调用点，覆盖战斗/背包/地图/商店/炼丹/登录/手柄断线……），
///     它内部按 <c>IsBlockInput</c> 走 40（阻塞）或 39（不阻塞）页，再 <c>GenACommTips.SetTipsData</c>。
///     <c>GenACommTips.SetTipsData/SetBlockTipsData</c> 在游戏里只有它一个调用方 —— 挂这一个方法即可全覆盖，
///     比绑 <c>DSCommTips.TipsData</c>（拿不到 ResetTips/GM 那两路、还要管订阅生命周期）更省更全。
///   · <b>文案直接来自 FText 参数本身</b>，是游戏已经本地化好的中文原话，一个字都不用我们猜。
///     实锤例：<c>UIManaged.OnAttrInsuff</c> → <c>FText.Format(UIWord(COST_ATTR_TIPS), UIWord(914+CostType))</c>；
///     <c>FUStUIWordDesc</c> 表里 <c>COST_ATTR_TIPS = "{0}不足，无法施展"</c>、ID 916 = 「法力」、
///     917 = 「气力」→ 玩家施法失败时屏幕上写的是<b>「法力不足，无法施展」</b>，
///     同时响的正是 <c>EVT_ui_hud_hint_fashu_unfull</c>（见 <see cref="SoundHintSpeaker"/>）。
///
/// 播报口径：<c>interrupt:false</c>（排队念，不抢断战斗播报——这是"信息"，不是"警报"，与提示音族一致）；
/// 同一条文字 2 秒内只念一遍（按键连按会连发同一条提示，防刷屏）；写进复查记录（Ctrl+L），
/// 没听清还能翻回来。
///
/// 与 <see cref="PopupSpeaker"/> 的分工：阻塞式提示（ID=40）屏幕上还带"确定"按钮，PopupSpeaker 一直在读
/// 页面控件树；这里先念了它就别念第二遍 → <see cref="WasJustAnnounced"/> 给它去重（PopupSpeaker 调用）。
/// </summary>
public static class CommTipsSpeaker
{
    /// <summary>同一条提示 2 秒内只念一遍（连按施法键会连发同一条）。</summary>
    const int DedupMs = 2000;

    static readonly object _lock = new object();

    /// <summary>挂上了没有：本类 Prefix 的守卫（没挂上就整个不响应）。
    /// 原来是公开给 <see cref="SoundHintSpeaker"/> 判断"要不要拿我们猜的词兜底"的，
    /// 2026-09-27 用户拍板"我们自己加字的一律不念"之后那条让路逻辑已删，现在只有类内用。</summary>
    public static volatile bool Ready;

    static string? _lastText;
    static int _lastAt = int.MinValue;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。挂不上只记警告：
    /// 界面提示继续静默，mod 其它功能照常。</summary>
    public static void Apply(Harmony harmony)
    {
        Ready = false;
        try
        {
            // GSB1UIUtil 是 public static class，能直接用类型；不写签名只给名字，
            // 免得依赖 FText 这个引擎类型的引用（别名/命名空间变了也不会连带挂不上）。
            var m = AccessTools.Method(typeof(GSB1UIUtil), "ShowCommTips");
            if (m == null)
            {
                A11yLog.Warning("[CommTips] 找不到 GSB1UIUtil.ShowCommTips，界面提示朗读未启用");
                return;
            }
            var prefix = AccessTools.Method(typeof(CommTipsSpeaker), nameof(PrefixShowCommTips));
            if (prefix == null)
            {
                A11yLog.Warning("[CommTips] 找不到自身 Prefix，界面提示朗读未启用");
                return;
            }
            harmony.Patch(m, prefix: new HarmonyMethod(prefix));
            Ready = true;
            _lastText = null;
            _lastAt = int.MinValue;
            A11yLog.Info("[CommTips] ✅ 界面提示朗读已挂钩（GSB1UIUtil.ShowCommTips：法力/气力不足、消耗不够、地图打不开、买不了…）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[CommTips] 挂载异常（界面提示朗读未启用）: {ex.Message}");
        }
    }

    /// <summary>热重载/卸载：旧程序集不再开口，去重状态清空。</summary>
    public static void Stop()
    {
        Ready = false;
        lock (_lock) { _lastText = null; _lastAt = int.MinValue; }
    }

    /// <summary>提示条前置：只取第一个参数（FText 文案）。用 <c>__args</c> 位置取参，
    /// 不按形参名绑定（与 CaptureProbe 同款理由：形参名对不上会整批挂不上）。</summary>
    static void PrefixShowCommTips(object[] __args)
    {
        try
        {
            if (!Ready || __args == null || __args.Length == 0) return;
            var text = Text(__args[0]);
            if (string.IsNullOrEmpty(text)) return;

            // 类型：ResetTips（洗点确认）走的是带参数的确认弹窗（UIConfirm=页 27），
            // 文字在页面的 DSConfirm 里、由 ConfirmSpeaker 整句念（2026-09-30 起；此前
            // 这里是"由 PopupSpeaker 读"的假设，但 PopupSpeaker 的候选页里压根没有 27/28），
            // 这里不掺和（否则同一次操作会听见两遍）。
            if (__args.Length > 1 && __args[1] is ETipsType t && t == ETipsType.ResetTips) return;

            int now = Environment.TickCount;
            lock (_lock)
            {
                if (text == _lastText && now - _lastAt <= DedupMs) return;   // 连按同一条提示：只念一次
                _lastText = text;
                _lastAt = now;
            }

            A11yLog.Info($"[CommTips] 界面提示: {text}");
            try { SpeechHistory.Add(text!); } catch { }   // 复查记录（Ctrl+L）
            A11yTolk.Speak(text!, interrupt: false);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[CommTips] 提示朗读异常: {ex.Message}");
        }
    }

    /// <summary>读 FText 文案。<c>FText</c> 在本工程里是引用类型还是值类型不确定（游戏侧
    /// <c>DSSimTipsData.Equals</c> 就是拿 <c>.Value.ToString()</c> 比文本的），所以不写 <c>as FText</c>，
    /// 统一走 <c>ToString()</c>；空串/纯空白当没有。</summary>
    static string? Text(object? o)
    {
        try
        {
            if (o == null) return null;
            var s = o.ToString();
            return string.IsNullOrEmpty(s) || s!.Trim().Length == 0 ? null : s.Trim();
        }
        catch { return null; }
    }

    /// <summary>刚刚是不是念过这一句（<see cref="PopupSpeaker"/> 用来防"阻塞提示念两遍"）。</summary>
    /// <remarks>原来还有一个配套的 <c>SpokeWithin(ms)</c> + <c>LastTipTick</c>（"最近念过界面提示吗"），
    /// 是给 <see cref="SoundHintSpeaker"/> 那套"我们猜的词给文案让路"用的；2026-09-27 用户拍板
    /// "我们自己加字的一律不念"之后没人调了，同日删除（本文件当时还没进仓库，无处可取回；
    /// 被删的就是一个记时刻的属性 + 一个只读它的方法）。</remarks>
    public static bool WasJustAnnounced(string? text, int windowMs = 2500)
    {
        if (string.IsNullOrEmpty(text)) return false;
        lock (_lock)
        {
            return text == _lastText && _lastAt != int.MinValue
                   && Environment.TickCount - _lastAt <= windowMs;
        }
    }
}
