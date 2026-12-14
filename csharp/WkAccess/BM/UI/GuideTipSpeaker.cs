using System.Reflection;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 教学提示条朗读器（页面 ID=65 <c>UIGuideNormal</c>，2026-09-21 新增）。
/// 屏幕上那条挂 6 秒就撤的教学横幅（"连续打出轻棍""锁定敌人"…），显示时把文字念出来。
///
/// 由来：这条提示的文字**从控件树读不到**（<see cref="PopupSpeaker"/> 2.6 那段一直在读，
/// 日志恒为"页面在显示中但未读到文本"，如"重棍蓄力/定身法"教学），但数据侧一查就有——
/// 官方引导表 <c>FUStGuideNodeDesc</c> 就带标题/正文。所以走"组 ID → 节点 ID → 表取正文"，
/// 完全不依赖控件。
///
/// 字段真相（2026-10 实机日志 + pak 全量核对）：运行时这两个字段**不是最终中文，是本地化 key**
/// （<c>FUStGuideNodeDesc.100601.GuideTitle</c>），游戏用 <c>ToFText()</c> 去字符串表
/// <c>StringKVMapDesc</c> 里查；官方同一段文案有"带装饰器"和"不带装饰器（<c>.All</c>）"两个变体
/// （<c>&lt;IA&gt;B1CameraLock&lt;/&gt;锁定敌人</c> / <c>B1CameraLock锁定敌人</c>），实机给的是 <c>.All</c> 那版，
/// 也就是**裸写的图标名 + 中文**。查不到时 UE 把 key 原样吐回来，所以必须过
/// <see cref="B1WidgetResolvers.ResolveLocKey"/>，翻不出来宁可不出声（绝不把 key 念给玩家听）。
///
/// 已知正常，不是故障：官方源表 96 条引导里，标题字段**空着的有 15 条**，其中 13 条带
/// <c>LocalizationTag</c>（运行时会把它换成 key，于是查不到 → 本类会碰到，也就会打日志）：
/// 100101 / 100102 / 100201 / 100601 / 101301 / 101401 / 101601 / 101701 / 200101 / 200401 /
/// 200801 / 400101 / 500101；另外 2 条（101501 切手技、200601 毒伤）没有 LocalizationTag，
/// 字段就是空串（实机日志里从没为它们报过 key 告警），沉默跳过、不留日志。中/英/简体三张表
/// 都没有这 13 条的标题条目（不是"中文没翻、英文有"）。
/// 而且横幅本身只画正文（<c>VIGuideNormal</c> 只 SetText(GuideDesc)，
/// 标题只在图文弹窗 <c>UIGuidePopbox</c>/<c>UIGuideMain</c> 里显示），屏幕上本来就没这一行。
/// 结论：这类节点标题缺失是"官方没写"，mod 修不出来也不该自己编，第一次遇到留一条 Info 备查即可。
///
/// 挂在哪：<c>B1UI.GSUI.UIGuideBase.UpdateGroupContent(int GroupID)</c>（internal 类型，按名字挂）。
/// 为什么是它——这是"这条提示真的要显示了"的唯一入口：
///   <c>UIGuideBase.CheckStateList()</c> 取出待显示组 → <c>UpdateGroupContent(组ID)</c> → <c>OnShowIn()</c>，
///   而那声 <c>EVT_ui_hud_hint_tutorial_tips_show</c> 就在 OnShowIn 里（且只有
///   <c>EGuideGroupType.Normal</c> 的页面才放）。所以补丁点与那声提示音是同一条件、同一时刻。
///   组内全部节点由 UpdateGroupContent 自己排队（NodeStateList）——这里直接读
///   <c>GetGuideGroupDesc(组ID).GuideId</c> 拿节点清单，一条提示一次念完（不会一个节点一句）。
///
/// 过滤：只念 <c>EGuideGroupType.Normal</c>（教学横幅）。Task/Pause 那几类引导走弹窗页
///       （<c>UIGuidePopbox</c>），已有 <see cref="GuidePopboxSpeaker"/> 读控件文本，
///       这里不碰，免得同一段话念两遍。
///
/// 播报用 <c>interrupt:false</c>：教学常在小怪战里冒出来，抢断"敌人在左/攻击预警"这类有时效的
/// 播报不划算，排队念完即可（整条排队，不会被丢）。
/// </summary>
public static class GuideTipSpeaker
{
    const string TargetTypeName = "B1UI.GSUI.UIGuideBase";
    const string TargetMethodName = "UpdateGroupContent";
    const int DEDUP_MS = 1500;   // 同一条提示 1.5 秒内不重念（重复回调/页面重入兜底）

    /// <summary>存活标志：Stop（mod 卸载/热重载）后旧代码不再开口。</summary>
    static volatile bool _active = true;
    static string? _lastText;
    static int _lastAt;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            _active = true;
            _lastText = null;
            lock (_titleKeyNotes) _titleKeyNotes.Clear();
            lock (_descKeyNotes) _descKeyNotes.Clear();
            var type = FindTargetType();
            if (type == null)
            {
                A11yLog.Warning($"[GuideTip] 找不到 {TargetTypeName}，教学提示朗读未启用（游戏里一切照旧）");
                return;
            }
            var target = AccessTools.Method(type, TargetMethodName, new[] { typeof(int) });
            if (target == null)
            {
                A11yLog.Warning($"[GuideTip] 找不到 {TargetTypeName}.{TargetMethodName}(int)，教学提示朗读未启用");
                return;
            }
            var postfix = AccessTools.Method(typeof(GuideTipSpeaker), nameof(PostfixUpdateGroupContent));
            if (postfix == null)
            {
                A11yLog.Warning("[GuideTip] 找不到自身 Postfix，教学提示朗读未启用");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[GuideTip] ✅ 已挂载：教学提示条（ID=65）显示时按官方引导表朗读标题/正文");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[GuideTip] 挂载异常（教学提示朗读未启用）: {ex.Message}");
        }
    }

    /// <summary>找目标类（internal，编译期拿不到）：先按全名，退一步按短名全 AppDomain 找。</summary>
    static Type? FindTargetType()
    {
        try { var t = AccessTools.TypeByName(TargetTypeName); if (t != null) return t; } catch { }
        try { return AccessTools.TypeByName("UIGuideBase"); } catch { return null; }
    }

    /// <summary>教学横幅开始显示（UpdateGroupContent 收尾）→ 念这一组的标题+正文。
    /// 参数用 <c>__args</c> 位置取（与 CaptureProbe 同款，不依赖形参名）。</summary>
    static void PostfixUpdateGroupContent(object[] __args)
    {
        try
        {
            if (!_active) return;
            if (__args == null || __args.Length == 0) return;
            int groupId = Convert.ToInt32(__args[0]);
            if (groupId <= 0) return;

            var text = BuildText(groupId);
            if (string.IsNullOrEmpty(text)) return;

            int now = Environment.TickCount;
            if (text == _lastText && now - _lastAt < DEDUP_MS) return;
            _lastText = text;
            _lastAt = now;

            A11yLog.Info($"[GuideTip] 朗读: {text}");
            SpeechHistory.Add(text);   // 复查记录（Ctrl+L）
            A11yTolk.Speak(text!, interrupt: false);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[GuideTip] 播报异常: {ex.Message}");
        }
    }

    /// <summary>组 ID → 「教学：标题。正文」。非 Normal 组（弹窗类引导）一律返回 null 不念。</summary>
    static string? BuildText(int groupId)
    {
        var g = GameDBRuntime.GetGuideGroupDesc(groupId);
        if (g == null) return null;
        if (g.GuideGroupType.ToString() != "Normal") return null;

        var ids = g.GuideId;
        if (ids == null) return null;

        // 与游戏 UpdateGroupContent 同款排序（SortId），保证念的顺序跟屏幕上从上到下的顺序一致
        var list = ids.ToList();
        list.Sort((X, Y) =>
        {
            var a = GameDBRuntime.GetGuideNodeDesc(X);
            var b = GameDBRuntime.GetGuideNodeDesc(Y);
            return (a != null && b != null) ? (a.SortId - b.SortId) : (X - Y);
        });

        var parts = new List<string>();
        foreach (var id in list)
        {
            var d = GameDBRuntime.GetGuideNodeDesc(id);
            if (d == null) continue;
            string? title = d.GuideTitle;   // 本地化 key（查得到才是中文；官方有 13 条没有条目）
            string? desc = d.GuideDesc;
            AddPart(parts, title, isTitle: true);
            AddPart(parts, desc, isTitle: false);
        }
        if (parts.Count == 0) return null;
        return "教学：" + string.Join("。", parts);
    }

    /// <summary>清洗（复用弹窗朗读器那套装饰器处理：IA 删、KB/GP 翻成中文按键名）+ 去尾句号后入列。
    /// 2026-09-21 实机修正：表字段取出来是**本地化 key**（如 <c>FUStGuideNodeDesc.100601.GuideTitle</c>，
    /// 实机播报过一串英文 key）——必须先走 <see cref="B1WidgetResolvers.ResolveLocKey"/> 翻中文，
    /// 翻不出来宁可不出声（绝不把 key 念给玩家听）。
    ///
    /// 2026-10 分档：标题翻不出来是**已知正常**（官方这 13 条没写标题，见类注释），
    /// 只留一条 Info 备查、不再刷 Warning；正文翻不出来才是真异常（屏幕上会显示 key 本身），
    /// 照旧 Warning。两种都只记一次同一个 key，避免一条横幅刷一屏日志。</summary>
    static void AddPart(List<string> parts, string? raw, bool isTitle)
    {
        try
        {
            if (string.IsNullOrEmpty(raw)) return;
            var resolved = B1WidgetResolvers.ResolveLocKey(raw);
            if (string.IsNullOrEmpty(resolved)) return;
            if (B1WidgetResolvers.LooksLikeLocKey(resolved))
            {
                if (isTitle) NoteMissingTitleOnce(resolved!);
                else NoteMissingDescOnce(resolved!);
                return;
            }
            // 横幅只画正文（VIGuideNormal 只 SetText(GuideDesc)，标题不在屏幕上），所以只给正文
            // 换按键：标题里的标记不补键（游戏没显示，别多念）。正文里的 IA/KB/GP 标记和实机
            // 拿到的裸写动作名/按键名（.All 版）按游戏此刻会显示的键替换（2026-12-15；
            // 查不到就不念，见 InputKeyDisplay）。
            var display = isTitle ? resolved! : InputKeyDisplay.Resolve(resolved!);
            var t = GuidePopboxSpeaker.Clean(display).TrimEnd('。', ' ');
            if (t.Length > 0) parts.Add(t);
        }
        catch { }
    }

    /// <summary>同一个 key 只报一次（标题缺失/正文缺失各自记账；条数封顶防万一）。</summary>
    static readonly HashSet<string> _titleKeyNotes = new();
    static readonly HashSet<string> _descKeyNotes = new();
    const int NOTE_CAP = 64;

    /// <summary>标题翻不出来：官方源表里这个节点本来就没标题（13 条），属正常，Info 备查。</summary>
    static void NoteMissingTitleOnce(string key)
    {
        lock (_titleKeyNotes)
        {
            if (_titleKeyNotes.Count >= NOTE_CAP) _titleKeyNotes.Clear();
            if (!_titleKeyNotes.Add(key)) return;
        }
        A11yLog.Info($"[GuideTip] 该节点官方没有标题文本（横幅只显示正文，属正常，跳过不念）: {key}");
    }

    /// <summary>正文翻不出来：不正常（屏幕上会露出 key 本身），保留 Warning。</summary>
    static void NoteMissingDescOnce(string key)
    {
        lock (_descKeyNotes)
        {
            if (_descKeyNotes.Count >= NOTE_CAP) _descKeyNotes.Clear();
            if (!_descKeyNotes.Add(key)) return;
        }
        A11yLog.Warning($"[GuideTip] 本地化 key 没翻出来，跳过不念: {key}");
    }

    /// <summary>热重载/卸载：旧代码停止开口。</summary>
    public static void Stop()
    {
        _active = false;
        _lastText = null;
        lock (_titleKeyNotes) _titleKeyNotes.Clear();
        lock (_descKeyNotes) _descKeyNotes.Clear();
    }
}
